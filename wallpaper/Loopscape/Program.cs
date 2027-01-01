// Loopscape - tiny launcher that plays a looping video as the desktop wallpaper via mpv.
// - Attaches mpv behind the desktop icons (Windows 11 24H2+ layout and the older WorkerW layout)
// - On battery: switches straight to a still wallpaper and closes mpv entirely (zero cost)
// - Plugged in: starts mpv showing that same wallpaper and crossfades into the video
// - Pauses while a window covers the whole screen (maximized / fullscreen)
// - alwaysAnimate=true (tray: "Always animate") keeps the video playing on battery and behind covering windows
// - Re-attaches if Explorer restarts
// - Sleeps between checks: Windows wakes it when the power source, the active window or a settings file changes
// - Tray icon: opens the settings window, skips or picks a wallpaper, updates Loopscape, quits
// Build: build\build.ps1 (uses the C# compiler that ships with Windows). C# 5 syntax only.
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Collections.Generic;

static partial class Loopscape
{
    // ---------------- Start with Windows (HKCU\...\Run, listed in Task Manager > Startup apps) ----------------
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "Loopscape";
    static bool StartsWithWindows()
    {
        try { using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(RunName) != null; }
        catch { return false; }
    }
    static void SetStartWithWindows(bool on)
    {
        try
        {
            using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(RunName, "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\"");
                else if (k.GetValue(RunName) != null) k.DeleteValue(RunName);
            }
            Log("start with Windows: " + (on ? "on" : "off"));
        }
        catch (Exception e) { Log("start with Windows: " + e.Message); }
    }

    // ---------------- Quitting (tray, or "Loopscape.exe --quit" from the installer / uninstaller) ----------------
    const string QuitEventName = "Local\\LoopscapeQuit";
    static EventWaitHandle quittingNow;
    static void Quit(string why)
    {
        Log("quit: " + why);
        // there while this copy stops: a window opened meanwhile waits for it to go, then starts Loopscape again
        // (LoopscapeSettings.cs StartWallpaper)
        try { quittingNow = new EventWaitHandle(true, EventResetMode.ManualReset, "Local\\LoopscapeQuitting"); } catch { }
        try { if (tray != null) tray.Visible = false; } catch { }
        // Quit runs on the tray or quit-watch thread while the main loop keeps going: without the flag, the loop could
        // see mpv gone and start a new one before Exit, which would then play on with nobody to stop it
        lock (MpvGate) { quitting = true; KillPlayers(); StopWideStill(); }
        Environment.Exit(0);
    }

    // ---------------- Main loop ----------------
    static volatile bool downloadedAny;   // a style or panorama finished downloading (the main loop checks what plays)
    [STAThread]
    static void Main(string[] argv)
    {
        bool quitArg = Array.Exists(argv, delegate (string a) { return a.Equals("--quit", StringComparison.OrdinalIgnoreCase); });
        // "--merge-settings": add the settings this version introduced to Loopscape.ini and Settings.inc, then exit
        // (the installer and sync.ps1 run it before they refresh the widgets; see DefaultSettings.cs)
        if (Array.Exists(argv, delegate (string a) { return a.Equals("--merge-settings", StringComparison.OrdinalIgnoreCase); }))
        {
            MergeDefaultSettings();
            return;
        }
        // "--quit": ask the running copy to stop (it stops mpv and exits), wait up to 10 s for it to go
        if (quitArg)
        {
            EventWaitHandle ev;
            if (EventWaitHandle.TryOpenExisting(QuitEventName, out ev)) using (ev) ev.Set();
            for (int i = 0; i < 100; i++)
            {
                Mutex m;
                if (!Mutex.TryOpenExisting("Local\\LoopscapeLauncher", out m)) return;
                m.Dispose();
                Thread.Sleep(100);
            }
            return;
        }
        bool created;
        using (var mutex = new Mutex(true, "Local\\LoopscapeLauncher", out created))
        {
            if (!created) return; // already running
            EnableDpiAwareness();
            Log("Loopscape " + BuildId() + " starting");
            try { Directory.CreateDirectory(Path.Combine(Dir, "styles")); } catch { }
            try { Directory.CreateDirectory(State); } catch { }
            RemoveOldStateFiles();
            QuitStrayMpv();
            AppDomain.CurrentDomain.ProcessExit += delegate { KillPlayers(); };
            var quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);
            var quitWatch = new Thread(delegate () { quitEvent.WaitOne(); Quit("asked by Loopscape.exe --quit"); });
            quitWatch.IsBackground = true;
            quitWatch.Start();
            StyleDownloads.Changed += delegate { Wake.Set(); };   // switch to a finished style, show progress
            // a downloaded style may need color previews. Only once it is in: Changed also comes about once a second
            // while a style downloads, and each preparation pass checks every style's color tables on disk.
            StyleDownloads.Downloaded += delegate { ColorVariants.PrepareSoon(); MakeWideStillsSoon(); downloadedAny = true; Wake.Set(); };
            MakeWideStillsSoon();             // (pictures of the panoramas for the monitor setup, if any are missing)

            MergeDefaultSettings();           // settings a new version added (cheap when there are none)
            LoadConfig();
            ColorVariants.PrepareSoon();      // color tables and previews for the Colors tab (only what is missing)
            StyleDownloads.CleanUp();
            StyleDownloads.QueueFromFile();   // styles picked in the installer
            StyleDownloads.CheckFormats();    // styles on disk in another format than the wanted one
            // onBattery: static = fade to your Windows wallpaper and close mpv; pause = freeze video; play = keep animating
            string onBattery = Get("onBattery", "static").ToLowerInvariant();
            bool pauseWhenCovered = GetBool("pauseWhenCovered", true);
            // alwaysAnimate: ignore the battery and covering-window rules (the tray's Pause still works)
            bool alwaysAnimate = GetBool("alwaysAnimate", false);
            int fadeMs = Math.Min(60000, Math.Max(0, GetInt("fadeMs", 1500)));
            int interval = Math.Max(250, GetInt("pollMs", 1500));

            int failures = 0;
            long tick = 0;
            bool hadMpv = false;
            // Adaptive widget text colors run on their own thread (interval depends on the chosen mode)
            WidgetThemes.Start();
            StartHotkey();
            StartTray();
            StartAutoUpdateCheck();   // does nothing unless checkUpdates=true
            StartSettingsPipe();
            StartWakeSources();
            long iniStamp = ConfigStamp();
            DateTime nextStamp = NextFileStamp();
            DateTime manualUntil = DateTime.MinValue;   // a style change shortly after a settings change was picked by the user
            while (true)
            {
                tick++;
                ForgetStyleLists();   // styles may have been downloaded, added or deleted since the last pass
                try
                {
                    // Settings changed (e.g. a new style picked in the settings window): reload them in place.
                    // The video switch then happens below with the usual live crossfade - no restart, no flash.
                    long stamp = ConfigStamp();
                    if (stamp != iniStamp)
                    {
                        iniStamp = stamp;
                        manualUntil = DateTime.Now.AddSeconds(10);
                        Thread.Sleep(40);    // let the writer finish (the files are tiny)
                        LoadConfig();
                        lock (LiveSpeedTried) LiveSpeedTried.Clear();   // saved now, or given up
                        onBattery = Get("onBattery", "static").ToLowerInvariant();
                        pauseWhenCovered = GetBool("pauseWhenCovered", true);
                        alwaysAnimate = GetBool("alwaysAnimate", false);
                        fadeMs = Math.Min(60000, Math.Max(0, GetInt("fadeMs", 1500)));
                        Log("settings reloaded");
                        // spanMonitors changed: lay the surfaces out again (FitSurfaces)
                        if (Players.Count > 0 && SurfaceLayout(Displays()).Count != Players.Count) NoteDisplayChange();
                        ColorVariants.PrepareSoon();   // stills for newly picked colors
                        StyleDownloads.CheckFormats();
                    }
                    // Skip to the next style (hotkey, or State\wallnext.txt touched by a widget / the panel)
                    DateTime ns = NextFileStamp();
                    if (ns != nextStamp)
                    {
                        // Writing the file changes its time twice (opened and emptied, then written): we can be woken
                        // between the two. Read it again once the writer is done, or the second change would skip again.
                        Thread.Sleep(100);
                        ns = NextFileStamp();
                    }
                    if (nextRequested || ns != nextStamp)
                    {
                        nextRequested = false; nextStamp = ns;
                        Next();
                        manualUntil = DateTime.Now.AddSeconds(10);
                        long s2 = ConfigStamp();
                        if (s2 != iniStamp) { iniStamp = s2; LoadConfig(); }   // Next() may have saved a new single style
                    }
                    // Now Showing's buttons (previous / next / pause / play / keep this style)
                    if (CommandsWaiting() && RunCommands())
                    {
                        manualUntil = DateTime.Now.AddSeconds(10);
                        long s3 = ConfigStamp();
                        if (s3 != iniStamp) { iniStamp = s3; LoadConfig(); }
                    }

                    bool battery = OnBattery();
                    // Always animate: behave as if onBattery=play and pauseWhenCovered=false (skips the window check too)
                    string batteryMode = alwaysAnimate ? "play" : onBattery;
                    // paused by the user: the video is frozen like under a covering window (style changes swap instantly)
                    bool windowCovers = !alwaysAnimate && pauseWhenCovered && DesktopCovered();
                    bool covered = windowCovers || userPaused;
                    bool wantVideo = !battery || batteryMode != "static";

                    if (wantVideo)
                    {
                        // Monitors were added, removed or moved: once they have settled, fit the windows to them
                        if (DisplaysSettled()) FitSurfaces();
                        // A live renderer that ended by itself: its style (or every style, without a usable graphics
                        // chip) plays its video from now on, which starts below at once. That is no mpv failure, so it
                        // doesn't count towards the 60 s wait. Exit code 4: its window went away; make the surface again.
                        bool liveEnded = false, liveLostWindow = false;
                        foreach (var p in Players)
                        {
                            if (p.IsLive && !p.Running) liveEnded = true;   // even one whose exit isn't final yet
                            int code = p.TakeLiveEnd();
                            if (code == -1) continue;
                            liveEnded = true;
                            if (code == 4) liveLostWindow = true;
                        }
                        bool broken = Players.Count == 0 || liveLostWindow || Players.Exists(p => p.Surface.Broken) ||
                                      (tick % 3 == 0 && Players.Exists(p => p.Running && p.HostProblem()));
                        bool allRunning = Players.Count > 0 && Players.TrueForAll(p => p.Running);
                        if (broken || !allRunning)
                        {
                            if (hadMpv && !allRunning && !broken && !liveEnded && ++failures > 5)
                            {
                                // don't quit for good (the wallpaper would never come back until the next sign-in): wait, then retry
                                Log("mpv keeps exiting; retrying in 60 s");
                                Thread.Sleep(60000); failures = 0;
                            }
                            if (broken) StopPlayers();
                            if (Players.Count == 0) CreatePlayers();
                            if (Players.Count > 0)
                            {
                                // replacing a failed live renderer: show the video at once, not a fade from the desktop picture
                                bool fade = fadeMs > 0 && !covered && !liveEnded && PrepareStatic();
                                string video = CurrentVideo();
                                var starting = Players.FindAll(p => !p.Running);
                                foreach (var p in starting) p.Start(MonitorVideo(Players.IndexOf(p), video), fade);
                                hadMpv = true;
                                if (fade) OnAllPlayers(starting, p => p.FadeIn(fadeMs));
                            }
                        }
                        else
                        {
                            failures = 0;
                            // what each monitor should show: the main one CurrentVideo, the others MonitorVideo
                            string main = CurrentVideo();
                            var wants = new Dictionary<MpvPlayer, string>();
                            for (int i = 0; i < Players.Count; i++) wants[Players[i]] = MonitorVideo(i, main);
                            var behind = Players.FindAll(p => !string.Equals(wants[p], p.Playing, StringComparison.OrdinalIgnoreCase));
                            if (behind.Count > 0)
                            {
                                bool manual = DateTime.Now < manualUntil;
                                // A frozen frame (on battery / covered) picked by hand: swap it instantly, no crossfade
                                bool frozen = covered || (battery && batteryMode == "pause");
                                bool fadeIt = fadeMs > 0 && !covered && !(manual && frozen);
                                OnAllPlayers(behind, p => p.SwitchTo(wants[p], fadeIt, manual));
                                manualUntil = DateTime.MinValue;
                            }
                            // a download finished: a style playing in its 16:9 version on a wide surface switches to the
                            // panorama that just arrived (VideoFor picks it now)
                            if (downloadedAny)
                            {
                                downloadedAny = false;
                                var better = Players.FindAll(p => !behind.Contains(p) && p.Running && p.Playing != null
                                    && !string.Equals(p.VideoFor(p.Playing), p.PlayingFile, StringComparison.OrdinalIgnoreCase));
                                if (better.Count > 0) OnAllPlayers(better, p => p.SwitchTo(p.Playing, fadeMs > 0 && !covered));
                            }
                            foreach (var p in Players)
                            {
                                if (behind.Contains(p)) continue;
                                if (tick % Math.Max(1, 30000 / interval) == 0) p.RemoveStrayFilter();
                                p.SyncColors();   // other colors picked in the settings window: show them right away
                                p.SyncSpeed();    // a live speed moved in the settings window
                            }
                        }

                        foreach (var p in Players) p.SetPaused(covered || (battery && batteryMode == "pause"));
                    }
                    else if (AnyPlayerRunning)
                    {
                        Log("on battery: switching to static wallpaper");
                        StopToStill();
                        hadMpv = false; failures = 0;
                    }
                    else UpdateBatteryStill();   // hourly still rotation while on battery
                    PublishStatus(battery, batteryMode, windowCovers);
                    WidgetThemes.SetWallpaperMoving(wantVideo && AnyPlayerRunning && !covered && !(battery && batteryMode == "pause"));
                }
                catch (Exception e) { Log("error: " + e.Message); }

                // Sleep until the next check, or until one of the wake-up sources (StartWakeSources) has news:
                // plugging in or unplugging, another window becoming active, a settings change, a widget button,
                // a skip, mpv exiting or a download moving on. The checks above still run every pollMs as a
                // fallback, so a missed notification only delays a change.
                Wake.WaitOne(interval);
            }
        }
    }
    public static void LogLine(string m) { Log(m); }

    // Runs act on these players all at once, so the monitors fade together: a fade blocks for its whole length, and
    // one after another each monitor would wait for the last. The first runs on this thread; returns when all are done.
    static void OnAllPlayers(List<MpvPlayer> players, Action<MpvPlayer> act)
    {
        var threads = new List<Thread>();
        for (int i = 1; i < players.Count; i++)
        {
            var p = players[i];
            var t = new Thread(delegate ()
            {
                try { act(p); } catch (Exception e) { Log("monitor " + (Players.IndexOf(p) + 1) + ": " + e.Message); }
            });
            t.IsBackground = true;
            t.Start();
            threads.Add(t);
        }
        try { if (players.Count > 0) act(players[0]); }
        finally { foreach (var t in threads) t.Join(); }
    }
}
