using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

static partial class Loopscape
{
    // ---------------- the settings window ----------------
    // LoopscapeSettings.exe (wallpaper\Settings), beside Loopscape.exe, is the settings window: the tray icon, its menu
    // and the widgets' "Settings..." open it. It reads the settings files itself and sends each change here, over the
    // pipe \\.\pipe\loopscape-settings-<session>: one line per command, one reply line each ("ok", "ok <text>", or
    // "error <why>"). We are the only ones who write the files while we run (SetLineChecked), and we pass changes on
    // to the widgets (WidgetSettings.cs).
    //   hello                        "ok <pid>": we're here (the window checks it's talking to Loopscape)
    //   speed <style> <x>            try a live style's speed (0.05-8) while its slider moves: shown at once, not saved
    //   save speed <style> <x>       keep it: liveSpeed.<style>=x in Loopscape.ini
    //   save live <true|false>       liveStyles= in Loopscape.ini
    //   set panel <Key> <value>      a setting in Settings.inc (WidgetSettings.cs PanelSettingKeys); value may be empty
    //   set ini <key> <value>        a setting in Loopscape.ini (IniSettingKeys)
    //   next                         the next wallpaper
    //   update                       check for an update (as the tray menu's Update Loopscape)
    //   download <style>             download a style without playing it (the Wallpaper page); "error ..." if it can't be
    //   download all                 download every style that isn't here yet, and the panoramas a wide surface
    //                                would play ("ok <how many>")
    //   remove <style>               delete a downloaded style's video (the Wallpaper page: right-click > Remove); "error ..." if it's in use
    //   profile save <1-3> <name>    the widget settings as a profile (as the old panel's Profiles tab)
    //   profile load <1-3>
    //   profile rename <1-3> <name>
    //   profile delete <1-3>
    // Only this user's programs can open the pipe.
    static readonly string SettingsPipeName = "loopscape-settings-" + Process.GetCurrentProcess().SessionId;

    // speeds being tried in the settings window (style -> speed), until Loopscape.ini is next reloaded
    static readonly Dictionary<string, double> LiveSpeedTried = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

    // How fast a live style moves: being tried, else liveSpeed.<style>= in Loopscape.ini, else 1
    static double LiveSpeedFor(string style)
    {
        lock (LiveSpeedTried) { double t; if (LiveSpeedTried.TryGetValue(style, out t)) return t; }
        double v;
        return ParseSpeed(Get("liveSpeed." + style, ""), out v) ? v : 1;
    }
    static bool ParseSpeed(string s, out double v)
    {
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= 0.05 && v <= 8;
    }
    static string SpeedText(double v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }

    // Waits for windows to connect, each on its own thread: an open window that sits idle doesn't keep another out
    static void StartSettingsPipe()
    {
        var t = new Thread(delegate ()
        {
            string lastError = null;
            while (true)
            {
                NamedPipeServerStream s = null;
                try
                {
                    var sec = new PipeSecurity();
                    sec.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow));
                    s = new NamedPipeServerStream(SettingsPipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                                                  PipeTransmissionMode.Byte, PipeOptions.None, 4096, 4096, sec);
                    s.WaitForConnection();
                    var conn = s;
                    s = null;
                    var h = new Thread(delegate () { ServeSettingsWindow(conn); });
                    h.IsBackground = true;
                    h.Start();
                    lastError = null;
                }
                catch (Exception e)
                {
                    if (s != null) try { s.Dispose(); } catch { }
                    // the pipe can't be made: logged once, tried again
                    if (e.Message != lastError) Log("settings pipe: " + e.Message);
                    lastError = e.Message;
                    Thread.Sleep(1000);
                }
            }
        });
        t.IsBackground = true;
        t.Start();
    }

    static void ServeSettingsWindow(NamedPipeServerStream s)
    {
        try
        {
            using (s)
            {
                var enc = new UTF8Encoding(false);
                var r = new StreamReader(s, enc);
                var w = new StreamWriter(s, enc);
                w.AutoFlush = true;
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    string reply;
                    try { reply = SettingsCommand(line); }
                    catch (Exception e) { reply = "error " + e.Message; }
                    w.WriteLine(reply.Replace("\r", " ").Replace("\n", " "));
                }
            }
        }
        catch (Exception) { }   // the window closed mid-reply
    }

    static readonly Regex StyleNameRx = new Regex("^[a-z0-9][a-z0-9-]{0,40}$");

    // What each Settings.inc setting may hold (anything else is refused); keys not listed take a short plain word
    static readonly Dictionary<string, Regex> PanelValueRx = new Dictionary<string, Regex>(StringComparer.OrdinalIgnoreCase) {
        { "WallpaperMode", new Regex("^[a-z0-9][a-z0-9-]{0,40}$") },
        { "WallExclude", new Regex("^([a-z0-9][a-z0-9-]{0,40}(,[a-z0-9][a-z0-9-]{0,40})*)?$") },
        { "WallColors", new Regex("^([a-z0-9-]{1,40}:[a-z0-9-]{1,80}(,[a-z0-9-]{1,40}:[a-z0-9-]{1,80})*)?$") },
        { "WallCustomColors", new Regex("^([a-z0-9-]{1,40}:[a-z0-9-]{1,80}(,[a-z0-9-]{1,40}:[a-z0-9-]{1,80})*)?$") },
        // a city ends up on WeatherFetch's command line: letters, digits, spaces and , . ' - only
        { "WeatherCity", new Regex(@"^[\p{L}\p{N} ,.'\-]{0,80}$") },
        { "DateFormat", new Regex(@"^%a, (%#d %B|%m/%d/%y|%d/%m/%y|%m/%d/%Y|%d/%m/%Y)$") },
        // the playlist playing (empty: Day & night), and the playlists (Playlists.cs; empty: deleted)
        { "WallPlaylist", new Regex("^([1-9]|1[0-9]|20)?$") },
    };
    static readonly Regex PlainValueRx = new Regex(@"^[A-Za-z0-9.]{0,20}$");
    // monitor2= ... monitor9=: same, different or a style's name (MonitorVideo)
    static readonly Regex MonitorKeyRx = new Regex("^monitor[2-9]$", RegexOptions.IgnoreCase), MonitorValueRx = new Regex("^([a-z0-9][a-z0-9-]{0,40})?$");
    static readonly Regex TrueFalseRx = new Regex("^(true|false)$");

    // Null when the window may save this value for this key, else why not
    static string CheckWindowValue(string where, string key, string value)
    {
        Regex rx;
        if (where == "panel" && PlaylistKeyRx.IsMatch(key)) { if (value.Length > 0 && !PlaylistValueRx.IsMatch(value)) return "that playlist can't be saved"; }
        else if (where == "panel" && !(PanelValueRx.TryGetValue(key, out rx) ? rx : PlainValueRx).IsMatch(value)) return "that value isn't allowed for " + key;
        if (where == "ini" && !(MonitorKeyRx.IsMatch(key) ? MonitorValueRx : key.Equals("spanMonitors", StringComparison.OrdinalIgnoreCase) ? TrueFalseRx : PlainValueRx).IsMatch(value))
            return "that value isn't allowed for " + key;
        return null;
    }

    static string SettingsCommand(string line)
    {
        line = line.Trim();
        string[] a = line.Split(' ');
        string ini = Path.Combine(Dir, "Loopscape.ini");
        double x;
        if (line == "hello") return "ok " + Process.GetCurrentProcess().Id;
        if (a.Length == 3 && a[0] == "speed" && StyleNameRx.IsMatch(a[1]) && ParseSpeed(a[2], out x))
        {
            lock (LiveSpeedTried) LiveSpeedTried[a[1]] = x;
            Wake.Set();
            return "ok";
        }
        if (a.Length == 4 && a[0] == "save" && a[1] == "speed" && StyleNameRx.IsMatch(a[2]) && ParseSpeed(a[3], out x))
        {
            if (!File.Exists(ini)) return "error no Loopscape.ini";
            string err = SetLineChecked(ini, "liveSpeed." + a[2], SpeedText(x), true);
            if (err != null) return "error " + err;
            lock (LiveSpeedTried) LiveSpeedTried[a[2]] = x;
            Log("settings window: " + a[2] + " speed " + SpeedText(x));
            Wake.Set();
            return "ok";
        }
        if (a.Length == 3 && a[0] == "save" && a[1] == "live" && (a[2] == "true" || a[2] == "false"))
        {
            if (!File.Exists(ini)) return "error no Loopscape.ini";
            string err = SetLineChecked(ini, "liveStyles", a[2], true);
            if (err != null) return "error " + err;
            Log("settings window: live styles " + (a[2] == "true" ? "on" : "off"));
            Wake.Set();
            return "ok";
        }
        if (a.Length >= 3 && a[0] == "set" && (a[1] == "panel" || a[1] == "ini"))
        {
            // the value is the rest of the line (it may hold spaces, or be empty)
            string key = a[2];
            int at = a[0].Length + 1 + a[1].Length + 1 + key.Length;
            string value = line.Length > at ? line.Substring(at + 1).Trim() : "";
            string bad = CheckWindowValue(a[1], key, value);
            if (bad != null) return "error " + bad;
            string err = SaveWindowSetting(a[1], key, value);
            return err == null ? "ok" : "error " + err;
        }
        // several settings in one write: setmany panel|ini key=value<tab>key=value...
        if (a.Length >= 3 && a[0] == "setmany" && (a[1] == "panel" || a[1] == "ini"))
        {
            var pairs = new List<KeyValuePair<string, string>>();
            foreach (string part in line.Substring(a[0].Length + 1 + a[1].Length + 1).Split('\t'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) return "error that can't be saved";
                string key = part.Substring(0, eq).Trim(), value = part.Substring(eq + 1).Trim();
                string bad = CheckWindowValue(a[1], key, value);
                if (bad != null) return "error " + bad;
                pairs.Add(new KeyValuePair<string, string>(key, value));
            }
            string err = SaveWindowSettings(a[1], pairs);
            return err == null ? "ok" : "error " + err;
        }
        if (line == "next") { nextRequested = true; Wake.Set(); Log("settings window: next wallpaper"); return "ok"; }
        if (a.Length == 2 && a[0] == "download")
        {
            if (a[1] == "all")
            {
                int n = 0;
                foreach (string s in StyleDownloads.Missing()) if (StyleDownloads.Request(s)) n++;
                long bytes;
                foreach (string k in MissingWide(out bytes)) if (StyleDownloads.Request(k)) n++;   // (and the panoramas the wide surfaces use)
                Log("settings window: download all (" + n + ")");
                return "ok " + n;
            }
            if (!Regex.IsMatch(a[1], "^[a-z0-9][a-z0-9-]{0,40}$")) return "error no such style";
            if (StyleDownloads.Request(a[1])) { Log("settings window: download " + a[1]); return "ok"; }
            return "error " + (File.Exists(Path.Combine(Dir, "styles", a[1] + ".mp4")) ? "it's already downloaded" : "it can't be downloaded now");
        }
        if (a.Length == 2 && a[0] == "remove")
        {
            string err = RemoveStyle(a[1]);
            return err == null ? "ok" : "error " + err;
        }
        if (line == "update")
        {
            // Like the tray menu, keep the source build's prompt off the calling thread.
            ThreadPool.QueueUserWorkItem(delegate { StartUpdate("settings window"); });
            return "ok";
        }
        if (a.Length >= 3 && a[0] == "profile")
        {
            int i;
            if (!int.TryParse(a[2], out i) || i < 1 || i > 3) return "error no such profile";
            string name = a.Length > 3 ? line.Substring(line.IndexOf(a[2], a[0].Length + a[1].Length + 1, StringComparison.Ordinal) + a[2].Length).Trim() : "";
            string err;
            if (a[1] == "save") err = SaveProfile(i, name.Length > 0 ? name : "Profile " + i);
            else if (a[1] == "load") err = LoadProfile(i);
            else if (a[1] == "rename") err = RenameProfile(i, name);
            else if (a[1] == "delete") err = DeleteProfile(i);
            else return "error unknown command";
            return err == null ? "ok" : "error " + err;
        }
        return "error unknown command";
    }

    // Opens the settings window, or brings it forward if it is open
    static Process settingsWindow;
    static readonly object settingsWindowGate = new object();
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    static void OpenSettingsWindow()
    {
        lock (settingsWindowGate)
        {
            try
            {
                if (settingsWindow != null)
                {
                    settingsWindow.Refresh();
                    if (!settingsWindow.HasExited)
                    {
                        if (settingsWindow.MainWindowHandle != IntPtr.Zero)
                        {
                            const int SW_RESTORE = 9;
                            if (IsIconic(settingsWindow.MainWindowHandle)) ShowWindow(settingsWindow.MainWindowHandle, SW_RESTORE);
                            SetForegroundWindow(settingsWindow.MainWindowHandle);
                        }
                        return;   // (still opening otherwise)
                    }
                    settingsWindow.Dispose();
                    settingsWindow = null;
                }
                string exe = Path.Combine(ExeDir, "LoopscapeSettings.exe");
                if (!File.Exists(exe)) { Log("settings window: " + exe + " is missing"); return; }
                settingsWindow = Process.Start(exe);
            }
            catch (Exception e) { Log("settings window: " + e.Message); }
        }
    }
}
