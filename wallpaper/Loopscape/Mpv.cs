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
    // ---------------- mpv ----------------
    // The wallpaper players, one per surface (see SurfaceLayout). The first one is the main player: the widgets, the
    // tray and the Settings panel show what it plays.
    static readonly List<MpvPlayer> Players = new List<MpvPlayer>();
    static bool AnyPlayerRunning { get { foreach (var p in Players) if (p.Running) return true; return false; } }
    // Players and Surfaces are only created, moved and removed on the main loop's thread. Other threads (Quit, the
    // process-exit handler) only take a copy under the lock to stop the mpv processes.
    static void StopPlayers()
    {
        lock (Players)
        {
            foreach (var p in Players) { p.Stop(); p.Surface.Destroy(); }
            Players.Clear();
        }
        mainBounds = null;
    }
    static void KillPlayers()
    {
        MpvPlayer[] all;
        lock (Players) all = Players.ToArray();
        foreach (var p in all) p.Stop();
    }

    // One surface and player per rectangle of SurfaceLayout, inside the current WorkerW
    static void CreatePlayers()
    {
        IntPtr parent = FindWallpaperHost();
        if (parent == IntPtr.Zero) return;
        displaysChanged = false;   // the layout below is the current one
        var layout = SurfaceLayout(Displays());
        for (int i = 0; i < layout.Count; i++)
        {
            var s = Surface.Create(parent, layout[i]);
            if (s == null) { StopPlayers(); return; }
            lock (Players) Players.Add(new MpvPlayer(s, i));
        }
        var b = layout[0];
        mainBounds = new[] { b.L, b.T, b.R - b.L, b.B - b.T };
    }

    // The monitors changed: move the windows to the new layout. mpv keeps playing and follows its window's size. If
    // the number of surfaces changed, start over with new ones.
    static void FitSurfaces()
    {
        displaysChanged = false;
        if (Players.Count == 0) return;
        var layout = SurfaceLayout(Displays());
        if (layout.Count != Players.Count) { Log("monitor layout changed; restarting the wallpaper"); StopPlayers(); return; }
        for (int i = 0; i < layout.Count; i++)
        {
            var p = Players[i];
            if (SameRect(layout[i], p.Surface.Bounds)) continue;
            p.Surface.Move(layout[i]);
            // another resolution may want the style in another size: stop it, the main loop starts it again (fading in).
            // A live renderer follows its window's size by itself.
            if (p.Running && !p.IsLive && p.Playing != null && !string.Equals(p.VideoFor(p.Playing), p.PlayingFile, StringComparison.OrdinalIgnoreCase))
            {
                Log("monitor resized; changing to " + p.VideoFor(p.Playing));
                p.Stop();
            }
        }
        var b = layout[0];
        mainBounds = new[] { b.L, b.T, b.R - b.L, b.B - b.T };
    }

    // The mpv that comes with Loopscape (the installer puts it here)
    static string BundledMpv { get { return Path.Combine(ExeDir, "mpv", "mpv.exe"); } }

    // Options that keep mpv to what a wallpaper needs. They go before mpvArgs, so mpvArgs can still turn any back on.
    // - config=no: mpv doesn't read the user's own mpv.conf, input.conf or scripts folder, which are set up for
    //   watching films (a heavy shader or upscaler, or a script, would run behind the desktop all day). It also
    //   stops the configuration's automatic profiles. Options for the wallpaper go in mpvArgs in Loopscape.ini.
    // - stop-screensaver=no: mpv otherwise tells Windows that the screen and the PC are in use for as long as the
    //   video plays, so a PC showing the desktop would never turn its screen off or go to sleep.
    // - ytdl, stats, console, select, commands, positioning: mpv's built-in scripts for streaming, the stats page,
    //   the console and menus. The wallpaper has no keys or menus to open them, but each would still start its own
    //   Lua script when mpv starts. Their switches differ between mpv versions and mpv quits on one it doesn't know,
    //   so they are only passed to the bundled mpv, whose version is fixed in build\deps.json.
    static string WallpaperMpvOptions(string mpvPath)
    {
        string options = " --config=no --stop-screensaver=no";
        bool bundled;
        try { bundled = string.Equals(Path.GetFullPath(mpvPath), Path.GetFullPath(BundledMpv), StringComparison.OrdinalIgnoreCase); }
        catch { bundled = false; }
        if (bundled)
            options += " --ytdl=no --load-stats-overlay=no --load-console=no --load-select=no --load-commands=no" +
                       " --load-positioning=no";
        return options;
    }

    static string FindMpv()
    {
        string cfg = Get("mpv", "");
        if (cfg.Length > 0 && File.Exists(cfg)) return cfg;
        string[] candidates = {
            BundledMpv,
            Path.Combine(ExeDir, "mpv.exe"),
            Path.Combine(Dir, "mpv.exe"),
            @"C:\Program Files\MPV Player\mpv.exe",
            @"C:\Program Files\mpv\mpv.exe",
        };
        foreach (string c in candidates) if (File.Exists(c)) return c;
        return "mpv.exe"; // rely on PATH
    }

    // Copies the current Windows wallpaper next to us as static.jpg (what the crossfade blends with)
    static bool PrepareStatic()
    {
        try
        {
            string src = Environment.ExpandEnvironmentVariables(@"%APPDATA%\Microsoft\Windows\Themes\TranscodedWallpaper");
            if (!File.Exists(src)) return false;
            File.Copy(src, Path.Combine(Dir, "static.jpg"), true);
            return true;
        }
        catch (Exception e) { Log("static copy failed: " + e.Message); return false; }
    }

    static string Num(double d) { return d.ToString("0.###", CultureInfo.InvariantCulture); }

    // Video filter that blends the static wallpaper over the video. opacity 1 = only the wallpaper, 0 = only the video.
    // videoLut: colour table of the video (ColorVariants), applied in the blend; "" = its own colours.
    static string BlendFilter(int[] size, double opacity, string videoLut)
    {
        return BlendGraph("movie=static.jpg", ",scale=out_color_matrix=bt709:out_range=tv", size, opacity, "", videoLut);
    }

    // Colour options (ColorVariants) and the blend: mpv applies a colour table to everything it draws, so while a blend
    // filter runs it would recolour both layers alike. So during a fade mpv's table is off and the blend recolours each
    // layer itself on the CPU (ffmpeg's lut3d, with the same table: the two match to about 1/255). The fade's end hands
    // over to mpv's table (HandOff). An empty string = no table.
    static string LutChain(string cube)
    {
        if (string.IsNullOrEmpty(cube)) return "";
        string rel = RelativeToDir(cube);
        if (rel == null) { Log("colors: table outside our folder, can't blend with it: " + cube); return ""; }
        return ",format=gbrp,lut3d=file=" + rel;
    }

    // The blend filters of the fade-in and the crossfade: [s] (an image or the previous video, decoded by the filter
    // itself) over [in] (the new video). Both are fill-cropped to the screen's shape, like mpv shows the video
    // (--panscan=1.0). The blend runs on the CPU, so it happens at the smaller of the video's and the surface's
    // resolution (BlendSize), and mpv scales the result up on the GPU as it does for the video alone: at 4K the 1080p
    // styles blend a quarter of the pixels, and nothing changes on screen when the filter is dropped at the end of
    // the fade.
    // The new video's frames are in GPU memory when the graphics chip decodes it, and in normal memory when mpv falls
    // back to the CPU (a format the chip can't decode, or hwdec turned off in mpvArgs). mpv's own format filter
    // (@xfdl) copies GPU frames back and passes CPU frames on unchanged, so the blend works either way; an hwdownload
    // inside the lavfi graph only accepts GPU frames, and mpv dropped the whole blend on CPU-decoded videos.
    // The two filters are added and removed together (BlendLabels).
    const string BlendLabels = "@xf,@xfdl";
    static string BlendGraph(string source, string sourceExtra, int[] size, double opacity, string sourceLut, string videoLut)
    {
        string wh = size[0] + ":" + size[1];
        string fill = "scale=" + wh + ":force_original_aspect_ratio=increase,crop=" + wh;
        return "@xfdl:format=fmt=yuv420p," +
               "@xf:lavfi=[" + source + "," + fill + sourceExtra + LutChain(sourceLut) + ",format=yuv420p[s];" +
               "[in]" + fill + LutChain(videoLut) + ",format=yuv420p[v];" +
               "[s][v]blend=all_mode=normal:all_opacity=" + Num(opacity) + ":shortest=0:repeatlast=1[out]]";
    }

    // Size the blend filters work at: the surface's shape (sw x sh), as many lines as the part of the video that is
    // shown (or as the surface, if that has fewer). Surface size if the video's size can't be read. Even numbers, for
    // yuv420p. Using the surface and not the main screen keeps the blend the same shape as the video mpv shows, so
    // nothing jumps when the filter is dropped, also when one surface spans several monitors.
    static int[] BlendSize(string video, int sw, int sh)
    {
        int[] v = Mp4.VideoSize(video);
        if (v == null || sw <= 0 || sh <= 0) return new[] { sw, sh };
        double shownLines = Math.Min(v[1], v[0] * (double)sh / sw);   // the video's height after cropping to the screen's shape
        int h = (int)Math.Min(sh, shownLines) & ~1;
        int w = (int)Math.Round(h * (double)sw / sh) & ~1;
        return h < 2 || w < 2 ? new[] { sw, sh } : new[] { w, h };
    }

    // Sizes a style comes in besides its own styles\NAME.mp4 (1080p): styles\<height>p\NAME.mp4, e.g. 1440p\NAME.mp4,
    // which make_style.py writes for a 1440p monitor. In subfolders they stay out of the style list, the rotation and
    // the downloads, which only look at styles\*.mp4. Each surface plays the smallest size that still fills it without
    // scaling up (mpv fills the surface, --panscan=1.0, so a wide one needs the width), or the largest there is.
    // Looked up when a video starts or the monitors change, never on the main loop's tick.
    static readonly Regex VariantFolder = new Regex(@"^[1-9][0-9]{2,3}p$", RegexOptions.IgnoreCase);
    static string VideoFor(string video, int sw, int sh)
    {
        if (string.IsNullOrEmpty(video) || sw <= 0 || sh <= 0) return video;
        try
        {
            string styles = Path.GetFullPath(Path.Combine(Dir, "styles"));
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(video)), styles, StringComparison.OrdinalIgnoreCase))
                return video;
            int[] own = Mp4.VideoSize(video);
            double vw = own != null ? own[0] : 1920, vh = own != null ? own[1] : 1080;
            double need = Math.Ceiling(Math.Max(sh, sw * vh / vw));
            string best = video; double bestH = vh;
            foreach (string d in Directory.GetDirectories(styles))
            {
                string folder = Path.GetFileName(d);
                if (!VariantFolder.IsMatch(folder)) continue;
                int h = int.Parse(folder.Substring(0, folder.Length - 1), CultureInfo.InvariantCulture);
                string f = Path.Combine(d, Path.GetFileName(video));
                // still too small: any larger size is better; big enough: the smallest one that is
                if ((bestH < need ? h > bestH : h >= need && h < bestH) && File.Exists(f)) { best = f; bestH = h; }
            }
            return best;
        }
        catch (Exception e) { Log("video size pick: " + e.Message); return video; }
    }

    // Quit holds MpvGate while it stops mpv, and Start while it starts one, so no mpv starts once Quit has begun
    static readonly object MpvGate = new object();
    static volatile bool quitting;

    // Sharp upscaling: on a surface that is an exact multiple of the 1920x1080 style videos (4K = 2x), styles made of
    // square cells look the same as a native render when every pixel just becomes a 2x2 block, while mpv's usual
    // smooth scaler would soften them. Styles with round, anti-aliased dots (riso, halftone, moon, rain, nebula; see
    // Frame in styles\Render.cs) keep the smooth scaler: nearest would make their edges jagged. Other videos (the
    // shore loop, your own files) are unchanged. sharpScaling=false in Loopscape.ini turns it off.
    static readonly HashSet<string> SquareCellStyles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "spectrum", "bluesky", "pixelclouds", "nightclouds", "aurora", "sunset", "dunes", "shore", "lake", "pastel",
        "crt", "embers", "deepsea", "bounce" };
    static bool SharpScaling(string video, int w, int h)
    {
        if (string.IsNullOrEmpty(video) || !GetBool("sharpScaling", true)) return false;
        string dir = Path.GetDirectoryName(Path.GetFullPath(video));
        if (!string.Equals(dir, Path.GetFullPath(Path.Combine(Dir, "styles")), StringComparison.OrdinalIgnoreCase)) return false;
        if (!SquareCellStyles.Contains(StyleName(video))) return false;
        return w >= 3840 && w % 1920 == 0 && h % 1080 == 0 && w / 1920 == h / 1080;
    }

    // First frame (.png) of the style being crossfaded in on the main surface, while a crossfade runs; null otherwise
    // (WidgetThemes)
    internal static volatile string IncomingStill;

    // Path relative to our folder with forward slashes (safe inside an ffmpeg filter string), or null
    static string RelativeToDir(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        string full = Path.GetFullPath(path), dir = Path.GetFullPath(Dir);
        if (!full.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) return null;
        string rel = full.Substring(dir.Length).TrimStart('\\').Replace('\\', '/');
        foreach (char c in rel) if (c == ':' || c == '\'' || c == ',' || c == ';' || c == '[' || c == ']' || c == '%') return null;
        return rel;
    }

    // An mpv left playing by an earlier Loopscape that was force-closed (or crashed) still serves our pipe and would
    // keep playing behind the new one: ask whatever answers on the pipe to quit until nothing does.
    // An mpv started by an earlier version listens on LegacyPipeName, which another session's mpv may use too, so it
    // is only asked to quit when it runs in this session.
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool WaitNamedPipe(string name, uint timeoutMs);
    const int ErrorFileNotFound = 2;
    static void QuitStrayMpv()
    {
        QuitStrayMpv(PipeName, false);
        for (int i = 1; i < 16; i++) QuitStrayMpv(PipeName + "-" + i, false);   // the other monitors' players
        QuitStrayMpv(LegacyPipeName, true);
    }
    static void QuitStrayMpv(string pipeName, bool onlyThisSession)
    {
        for (int i = 0; i < 10; i++)
        {
            // No pipe by that name: no mpv is left over. Connect would wait its whole 300 ms for one to appear, on
            // each of the two names at every start, so ask Windows first; it answers at once. A pipe that exists
            // but is busy still gets the full Connect below.
            if (!WaitNamedPipe(@"\\.\pipe\" + pipeName, 1) && Marshal.GetLastWin32Error() == ErrorFileNotFound) return;
            try
            {
                using (var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut))
                {
                    pipe.Connect(300);
                    if (onlyThisSession)
                    {
                        uint pid;
                        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out pid)) return;
                        using (var server = Process.GetProcessById((int)pid))
                            if (server.SessionId != Process.GetCurrentProcess().SessionId) return;
                    }
                    var w = new StreamWriter(pipe); w.AutoFlush = true;
                    w.Write("{\"command\":[\"quit\"]}\n");
                }
                Log("asked a leftover mpv to quit");
                Thread.Sleep(500);
            }
            catch { return; }   // no pipe server: nothing left over
        }
    }

    static bool Ok(string reply) { return reply != null && reply.Contains("\"error\":\"success\""); }
    static string Q(string s) { return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""; }

    // One mpv playing into one surface's window, steered over its own IPC pipe
    class MpvPlayer
    {
        public readonly Surface Surface;
        public readonly bool IsMain;
        readonly string pipeName;
        Process proc;
        DateTime started;
        bool? lastPaused;

        public MpvPlayer(Surface surface, int index)
        {
            Surface = surface;
            IsMain = index == 0;
            // the main player keeps the pipe name earlier versions used, so QuitStrayMpv still finds a leftover one
            pipeName = index == 0 ? PipeName : PipeName + "-" + index;
        }

        string playingHere;
        // What this player shows. The main player's choice is also Loopscape.Playing, which tells the widgets.
        public string Playing
        {
            get { return playingHere; }
            set { playingHere = value; if (IsMain) Loopscape.Playing = value; }
        }

        // The live renderer drawing this surface instead of mpv (LiveRenderer.cs), or null when mpv plays it
        LiveLaunch live;
        public bool IsLive { get { return live != null; } }
        // a stopped mpv that didn't exit in time may still hold the window: the surface is made again
        bool hostInDoubt;
        // a live renderer ended here without letting go of the window (killed, crashed, or couldn't attach): Windows
        // refuses the next renderer on it, so it is renewed before one starts here. mpv doesn't mind (its own child window).
        bool hostTainted;
        bool renewFailed;   // the last try to renew this window failed: until one works, its video plays (SyncColors)

        public bool Running
        {
            get
            {
                if (live != null) return !live.Exited;
                try { return proc != null && !proc.HasExited; } catch { return false; }
            }
        }

        // The live renderer ended by itself: note why (LiveRenderer.cs) and forget it. Returns its exit code, or -1
        // when there is nothing to note. Called by the main loop before it starts anything new here.
        public int TakeLiveEnd()
        {
            if (live == null || !live.Exited || live.Intentional) return -1;
            int code = NoteLiveEnd(live, this);
            if (LiveEndTaintsWindow(live, code)) hostTainted = true;
            live = null;
            return code;
        }

        // The video can be "playing" yet invisible: the surface's window or its WorkerW got hidden or replaced, or
        // mpv's window never attached to it
        public bool HostProblem()
        {
            if (Surface.Broken || hostInDoubt) return true;
            if (live != null) return false;   // the renderer draws into the surface's window itself; no child window
            if ((DateTime.Now - started).TotalSeconds > 8 && FindWindowEx(Surface.Host, IntPtr.Zero, "mpv", null) == IntPtr.Zero)
            { Log("mpv window not inside the wallpaper window; re-attaching"); return true; }
            return false;
        }

        // The file mpv actually plays: Playing in the size that suits this surface (VideoFor). Playing stays the style's
        // own path, which the colour options, widgets and style comparisons go by.
        public string PlayingFile { get; private set; }
        public string VideoFor(string video) { return Loopscape.VideoFor(video, Surface.Width, Surface.Height); }
        int[] BlendSize(string file) { return Loopscape.BlendSize(file, Surface.Width, Surface.Height); }
        // sharp 2x scaling is for the 1080p videos only
        bool SharpScaling(string video, string file)
        {
            return string.Equals(video, file, StringComparison.OrdinalIgnoreCase) && Loopscape.SharpScaling(video, Surface.Width, Surface.Height);
        }
        // loadfile options for a video (mpv drops them again when the next file loads)
        string FileOptions(string video, string file) { return SharpScaling(video, file) ? "scale=nearest" : ""; }

        // The colour table mpv applies now (its image-lut, "" = none), and the one to hand over to when the fade-in ends
        string lutHere = "", lutAfterFade = "";

        public void Start(string video, bool startOnWallpaper)
        {
            Stop();
            string data = LiveDataFor(video);
            if (data != null && hostTainted)
            {
                renewFailed = !Surface.Renew();
                if (!renewFailed) hostTainted = false;
                else data = null;   // no fresh window: the video, which doesn't mind
            }
            if (data != null && StartLive(video, data)) return;
            Playing = video;
            string file = PlayingFile = VideoFor(video);
            string lut = LutFor(video);
            lutHere = startOnWallpaper ? "" : lut;
            lutAfterFade = startOnWallpaper ? lut : "";
            string mpvPath = FindMpv();
            string args = "--wid=" + Surface.Host.ToInt64() +
                          " --loop-file=inf --no-audio --no-osc --no-input-default-bindings --input-cursor=no" +
                          " --hwdec=auto-safe --panscan=1.0 --really-quiet --idle=no" +
                          " --media-controls=no" +   // keep the wallpaper out of Windows' media flyout (SMTC)
                          // Plain bilinear for the half-size color planes. mpv's default runs them through its
                          // high-quality scaler even when the video already fits the screen, which cost about a
                          // third more GPU time on an AMD laptop iGPU and looks the same on these styles. The
                          // brightness detail keeps mpv's normal scaler for screens larger than the video.
                          " --cscale=bilinear" +
                          // Colour options (ColorVariants): the .cube tables map the video's RGB colours to new ones
                          // ("normalized"); mpv applies them on the GPU. Screenshots (Cover) are uncompressed PNGs: quick
                          // to write and read back.
                          " --image-lut-type=normalized --screenshot-png-compression=0" +
                          " --input-ipc-server=\\\\.\\pipe\\" + pipeName;
            args += WallpaperMpvOptions(mpvPath);
            if (lutHere != "") args += " \"--image-lut=" + lutHere + "\"";
            if (startOnWallpaper) args += " \"--vf=" + BlendFilter(BlendSize(file), 1, lutAfterFade) + "\"";
            args += " " + Get("mpvArgs", "");
            args += SharpScaling(video, file) ? " --{ --scale=nearest \"" + file + "\" --}" : " \"" + file + "\"";
            var psi = new ProcessStartInfo(mpvPath, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WorkingDirectory = Dir; // so the filter finds static.jpg
            lock (MpvGate)
            {
                if (quitting) return;
                proc = Process.Start(psi);
            }
            try { proc.EnableRaisingEvents = true; proc.Exited += delegate { Wake.Set(); }; } catch { }   // restart it right away
            started = DateTime.Now;
            lastPaused = null;
            Log("started mpv pid=" + proc.Id + " on " + Describe(Surface.Bounds) + (file != video ? " playing " + file : "") +
                (startOnWallpaper ? " (fade in)" : ""));
        }

        // The live renderer instead of mpv. No fade: it shows its first frame about a fifth of a second after it starts.
        // False if it couldn't be started (mpv plays instead).
        bool StartLive(string video, string data)
        {
            LiveLaunch l;
            try { l = LiveLaunch.Start(data, StyleName(video), Surface.Host); }
            catch (Exception e)
            {
                // the video from now on: SyncColors would otherwise try live again on every pass
                lock (LiveFailed) LiveFailed.Add(StyleName(video));
                Log("live: could not start the renderer: " + e.Message);
                return false;
            }
            if (l == null) return true;   // quitting: start nothing at all
            live = l;
            Playing = video;
            PlayingFile = VideoFor(video);   // what FitSurfaces compares; the renderer itself fits any size
            lutHere = lutAfterFade = "";
            started = DateTime.Now;
            lastPaused = null;
            if (IsMain) IncomingStill = null;
            Log("started live renderer pid=" + l.Proc.Id + " on " + Describe(Surface.Bounds) + " drawing " + StyleName(video));
            return true;
        }

        public void Stop()
        {
            if (live != null && live.Exited && !live.Intentional) TakeLiveEnd();   // ended by itself: still note why
            if (live != null)
            {
                // killed rather than quit: the window can't take another renderer (LiveLaunch.Stop)
                if (!live.Stop()) { hostTainted = true; Log("live renderer didn't quit when asked; its window is renewed before the next one"); }
                live = null;
            }
            try
            {
                if (proc != null && !proc.HasExited)
                {
                    proc.Kill();
                    if (!proc.WaitForExit(2000)) { hostInDoubt = true; Log("mpv didn't exit; making the wallpaper window again"); }
                }
            }
            catch { }
            proc = null;
        }

        // Live crossfade between two videos, both moving the whole time:
        // the next video is loaded as the main (hardware-decoded) stream, and for this one file the current
        // video keeps playing on top of it through a blend filter, picked up from where it was. Its opacity
        // then ramps 1 -> 0 and the filter is dropped, leaving only the new video.
        // manual = picked by the user (Loopscape.ini just changed): use the short manualFadeMs instead of switchFadeMs
        public void SwitchTo(string next, bool fade, bool manual = false)
        {
            // to or from a live style: a cut (the renderer and mpv can't blend into each other). The new one shows
            // its first frame within a fraction of a second; the window keeps the last frame until then.
            if (live != null || LiveDataFor(next) != null)
            {
                Start(next, false);
                if (Running) Log("switched to " + next + " (cut, live)");
                if (IsMain) WidgetThemes.Kick();
                return;
            }
            bool crossfaded = false;
            if (IsMain) IncomingStill = null;
            string rel = fade ? RelativeToDir(PlayingFile) : null;
            string nextFile = VideoFor(next);
            string lutOld = lutHere, lutNew = LutFor(next);
            if (rel != null)
            {
                int ms = manual ? Math.Max(200, GetInt("manualFadeMs", 1000)) : Math.Max(500, GetInt("switchFadeMs", 5000));
                lastPaused = null; SetPaused(false);
                double pos = GetNum("time-pos"), dur = GetNum("duration");
                if (!double.IsNaN(pos) && !double.IsNaN(dur) && dur > 0)
                {
                    // Don't start a crossfade that would run past the end of the current loop
                    double need = ms / 1000.0 + 1.0;
                    if (dur - pos < need)
                    {
                        Thread.Sleep((int)((dur - pos + 0.3) * 1000));
                        pos = GetNum("time-pos");
                        if (double.IsNaN(pos)) pos = 0;
                    }
                    // The old video has mpv's colour table on: the blend recolours it itself (LutChain), so mpv's is
                    // turned off, behind a picture of the screen so the old video never shows its own colours
                    bool covered = false;
                    if (lutOld != "")
                    {
                        SetPausedNow(true);
                        covered = Cover();
                        pos = GetNum("time-pos");
                        if (double.IsNaN(pos)) pos = 0;
                        SetLut("");
                        SetPausedNow(false);
                    }
                    double seek = Math.Max(0, pos + 0.25); // ~time mpv takes to open the next file
                    // The old video is decoded on the CPU for the blend. One decoder thread keeps up easily with a
                    // 1080p24 style. FFmpeg's default thread pool keeps a set of frames per thread and spends extra
                    // time syncing them: measured during a 5 s fade, one thread used ~90 MB less memory at peak and
                    // ~20% less CPU.
                    // movie= starts at the first keyframe at or after seek_point, up to a keyframe interval later than
                    // asked (2 s in Loopscape's own styles, 4 s in make_style.py's): start a little more than that
                    // before, and drop the frames up to the moment wanted (trim; about half a second of decoding)
                    double from = Math.Max(0, seek - 4.5);
                    string graph = BlendGraph("movie=" + rel + ":seek_point=" + Num(from) + ":dec_threads=1,trim=start=" + Num(seek) +
                                              ",setpts=PTS-STARTPTS", "", BlendSize(nextFile), 1, lutOld, lutNew);
                    string opt = "vf=%" + Encoding.UTF8.GetByteCount(graph) + "%" + graph;
                    if (FileOptions(next, nextFile) != "") opt = FileOptions(next, nextFile) + "," + opt;
                    if (Ok(Cmd("{\"command\":[\"loadfile\"," + Q(nextFile) + ",\"replace\",-1," + Q(opt) + "]}")))
                    {
                        if (IsMain)
                        {
                            // widgets moving for this style get their colours from its first frame (the new video
                            // starts there), since the screen shows a blend of both until the fade ends
                            string still = IncomingFirstFrame(next);
                            IncomingStill = File.Exists(still) ? still : null;
                            holdPublish = true;
                        }
                        PlayingFile = nextFile;
                        try { Playing = next; } finally { if (IsMain) holdPublish = false; }
                        Thread.Sleep(300);          // let the old file's frame counter reset
                        WaitForFrames(2, 5000);
                        if (covered) { Thread.Sleep(50); Uncover(); }
                        // the blend is on screen and the ramp starts now: tell the widgets, so they move with it
                        if (IsMain) PublishStyle(next, ms);
                        if (IsMain) WidgetThemes.Kick(800);     // sample right away for the widgets' destinations (moveto.txt)
                        crossfaded = Ramp(1, 0, ms);
                        Thread.Sleep(150);
                        if (lutNew != "") HandOff(lutNew); else RemoveFilter();
                        if (IsMain) IncomingStill = null;
                    }
                    else if (lutOld != "")
                    {
                        // the old video plays on: give it its colours back
                        SetLut(lutOld);
                        if (covered) Uncover();
                    }
                }
            }
            if (!crossfaded && !string.Equals(Playing, next, StringComparison.OrdinalIgnoreCase))
            {
                // A cut. If the colour table changes, the old frame (still on screen while the next file opens) would
                // show in the new table's colours: cover it until the new video is there.
                bool covered = false;
                if (lutNew != lutHere)
                {
                    covered = Cover();
                    SetLut(lutNew);
                }
                // tell the widgets only once the new frame is on screen, so they move together with the wallpaper
                LoadAndWaitForFrame(next, nextFile, 2000);
                if (covered) { Thread.Sleep(50); Uncover(); }
                PlayingFile = nextFile;
                Playing = next;
            }
            Log("switched to " + next + (crossfaded ? " (live crossfade)" : ""));
            if (IsMain) WidgetThemes.Kick();   // re-sample the widget backgrounds now instead of on the next 1-3 s poll
        }

        // First frame of a style for the widgets' colours during a crossfade: in its colour option's colours if it has one
        static string IncomingFirstFrame(string video)
        {
            string id = ColorOption(video);
            string still = id != null ? ColorVariants.ReadyStill(StyleName(video), id) : null;
            return still ?? Path.ChangeExtension(video, ".png");
        }

        // loadfile, then wait (on the same pipe) for mpv's playback-restart event: the first frame of the new file is shown,
        // paused or not
        void LoadAndWaitForFrame(string video, string file, int timeoutMs)
        {
            string opt = FileOptions(video, file);
            CmdAndWaitForFrame("{\"command\":[\"loadfile\"," + Q(file) + ",\"replace\"" + (opt != "" ? ",-1," + Q(opt) : "") + "]}", timeoutMs);
        }

        // Sends a command, then waits (on the same pipe) for mpv's playback-restart event: a new frame is shown. Also
        // after a filter change, for which mpv decodes the current frame again (~170 ms when paused).
        void CmdAndWaitForFrame(string json, int timeoutMs)
        {
            try
            {
                using (var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut))
                {
                    pipe.Connect(500);
                    var w = new StreamWriter(pipe); w.AutoFlush = true;
                    var r = new StreamReader(pipe);
                    w.Write(json + "\n");
                    var sw = Stopwatch.StartNew();
                    var read = r.ReadLineAsync();
                    while (sw.ElapsedMilliseconds < timeoutMs)
                    {
                        if (!read.Wait(Math.Max(1, timeoutMs - (int)sw.ElapsedMilliseconds))) break;
                        string line = read.Result;
                        if (line == null || line.Contains("\"playback-restart\"")) break;
                        read = r.ReadLineAsync();
                    }
                }
            }
            catch (Exception e) { Log("mpv: " + e.Message); }
        }

        // ---- colour options (ColorVariants) ----
        bool SetLut(string lut)
        {
            if (!Ok(Cmd("{\"command\":[\"set_property\",\"image-lut\"," + Q(lut) + "]}"))) { Log("colors: mpv refused " + lut); return false; }
            lutHere = lut;
            return true;
        }

        // Other colours picked while this style plays: switch mpv's table right away (no fade; the change is wanted)
        public void SyncColors()
        {
            if (live != null)
            {
                // a colour option picked (or liveStyles turned off) while it is live: its video takes over
                if (!live.Exited && LiveDataFor(Playing) == null) { Log("live: " + StyleName(Playing) + " now plays its video"); Start(Playing, false); }
                return;
            }
            if (!Running || lutAfterFade != "") return;
            // a live style mpv plays although it could be drawn live now (its colour option removed, liveStyles turned
            // on, a graphics device usable again): the renderer takes over (in a renewed window if need be). Not after
            // renewing the window here failed: Start would only stop the video and play it again.
            if (!renewFailed && LiveDataFor(Playing) != null)
            {
                Log("live: " + StyleName(Playing) + " is drawn live again");
                Start(Playing, false);
                return;
            }
            if (coverFile != null) Uncover();   // an earlier Uncover got no answer
            // new colours whose table is still being made (custom colours take a second or two): keep the colours on
            // screen until it is there, rather than showing the video's own colours in between. The table is looked
            // up once (this runs on every pass of the main loop, and each lookup reads the table's header from disk),
            // so whether it is ready and which file to use always agree.
            string id = ColorOption(Playing);
            string cube = id == null ? null : ColorVariants.ReadyCube(StyleName(Playing), id);
            bool pending = id != null && cube == null;
            if (pending) ColorVariants.PrepareSoon();
            string want = cube ?? "";
            if (want == "" && lutHere != "" && pending) return;
            if (want != lutHere && SetLut(want))
                Log("colors: " + StyleName(Playing) + " now " + (want == "" ? "in its own colours" : Path.GetFileNameWithoutExtension(want)));
        }

        bool PausedNow() { string r = Cmd("{\"command\":[\"get_property\",\"pause\"]}"); return r != null && r.Contains("\"data\":true"); }
        void SetPausedNow(bool paused) { Cmd("{\"command\":[\"set_property\",\"pause\"," + (paused ? "true" : "false") + "]}"); }

        // Puts a picture of what the window shows now over it: an OSD overlay, which mpv draws after the video and its
        // colour table, so changes underneath don't show until Uncover. Takes a fraction of a second (more on large
        // screens). False if that failed: the change then shows for a moment, nothing worse.
        const int CoverId = 63;
        string coverFile;
        bool Cover()
        {
            string png = Path.Combine(State, "cover-" + pipeName + ".png"), raw = Path.ChangeExtension(png, ".bgra");
            try
            {
                Directory.CreateDirectory(State);
                try { File.Delete(png); } catch { }
                if (!Ok(Cmd("{\"command\":[\"screenshot-to-file\"," + Q(png) + ",\"window\"]}")) || !File.Exists(png)) { Log("cover: no screenshot"); return false; }
                int w, h, stride;
                byte[] px;
                using (var fs = new FileStream(png, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var img = new System.Drawing.Bitmap(fs))
                {
                    w = img.Width; h = img.Height;
                    var d = img.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly,
                                         System.Drawing.Imaging.PixelFormat.Format32bppPArgb);   // mpv's "bgra" is premultiplied
                    stride = d.Stride;
                    px = new byte[stride * h];
                    Marshal.Copy(d.Scan0, px, 0, px.Length);
                    img.UnlockBits(d);
                }
                try { File.Delete(png); } catch { }
                File.WriteAllBytes(raw, px);
                if (!Ok(Cmd("{\"command\":[\"overlay-add\"," + CoverId + ",0,0," + Q(raw) + ",0,\"bgra\"," + w + "," + h + "," + stride + "]}")))
                { Log("cover: overlay refused"); try { File.Delete(raw); } catch { } return false; }
                coverFile = raw;
                return true;
            }
            catch (Exception e) { Log("cover: " + e.Message); return false; }
        }

        // If mpv didn't answer, coverFile stays set and SyncColors tries again: the picture must not stay over the video
        void Uncover()
        {
            if (!Ok(Cmd("{\"command\":[\"overlay-remove\"," + CoverId + "]}")))
            {
                Thread.Sleep(100);
                if (!Ok(Cmd("{\"command\":[\"overlay-remove\"," + CoverId + "]}"))) { Log("cover: overlay not removed yet"); return; }
            }
            if (coverFile != null) { try { File.Delete(coverFile); } catch { } coverFile = null; }
        }

        // End of a fade into a recoloured video: the blend shows it recoloured on the CPU, and mpv's table takes over.
        // mpv applies a new table at once, also to the frame already on screen, while the unfiltered frame takes a
        // moment: done in one go, two or three frames would show the colours applied twice (measured). So pause, cover
        // the window with a picture of itself, swap underneath, wait until mpv has drawn the paused frame again
        // (both ways of colouring match to ~1/255), uncover and play on. The video stands still for about half a second.
        void HandOff(string lut)
        {
            bool wasPaused = PausedNow();
            if (!wasPaused) SetPausedNow(true);
            bool covered = Cover();
            // mpv refused the table: keep the blend, which recolours on the CPU (RemoveStrayFilter tries again later)
            if (SetLut(lut)) CmdAndWaitForFrame("{\"command\":[\"vf\",\"remove\"," + Q(BlendLabels) + "]}", 1500);
            if (covered) { Thread.Sleep(50); Uncover(); }
            if (!wasPaused) SetPausedNow(false);
        }

        double GetNum(string prop)
        {
            string r = Cmd("{\"command\":[\"get_property\",\"" + prop + "\"]}");
            int i = r == null ? -1 : r.IndexOf("\"data\":", StringComparison.Ordinal);
            if (i < 0) return double.NaN;
            string rest = r.Substring(i + 7); int end = rest.IndexOfAny(new[] { ',', '}' });
            double v;
            return double.TryParse(rest.Substring(0, end < 0 ? rest.Length : end), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : double.NaN;
        }

        void RemoveFilter() { Cmd("{\"command\":[\"vf\",\"remove\"," + Q(BlendLabels) + "]}"); }

        // Safety net: the blend filters should only exist during a fade. If one is left over, drop them.
        // "label":"xf matches both xf and xfdl.
        public void RemoveStrayFilter()
        {
            if (live != null) return;
            string r = Cmd("{\"command\":[\"get_property\",\"vf\"]}");
            if (r != null && r.Contains("\"label\":\"xf"))
            {
                Log("removing leftover blend filter");
                // it may be recolouring the video (LutChain): hand that over to mpv's table
                string lut = LutFor(Playing);
                if (lut != "") HandOff(lut); else RemoveFilter();
            }
        }

        // Sends one JSON IPC command to mpv and returns its reply line (or null).
        string Cmd(string json)
        {
            try
            {
                using (var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut))
                {
                    pipe.Connect(500);
                    var w = new StreamWriter(pipe); w.AutoFlush = true;
                    var r = new StreamReader(pipe);
                    w.Write(json + "\n");
                    for (int i = 0; i < 50; i++)
                    {
                        string line = r.ReadLine();
                        if (line == null) return null;
                        if (line.IndexOf("\"event\"", StringComparison.Ordinal) < 0) return line;
                    }
                }
            }
            catch { }
            return null;
        }

        public void SetPaused(bool paused)
        {
            if (live != null) { live.SetPaused(paused); return; }   // its watcher passes it on
            if (lastPaused.HasValue && lastPaused.Value == paused) return;
            if (Ok(Cmd("{\"command\":[\"set_property\",\"pause\"," + (paused ? "true" : "false") + "]}")))
                lastPaused = paused;
        }

        bool WaitForFrames(int minFrames, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs && Running)
            {
                string r = Cmd("{\"command\":[\"get_property\",\"estimated-frame-number\"]}");
                int i = r == null ? -1 : r.IndexOf("\"data\":", StringComparison.Ordinal);
                if (i >= 0)
                {
                    int n; string rest = r.Substring(i + 7); int end = rest.IndexOfAny(new[] { ',', '}' });
                    if (int.TryParse(rest.Substring(0, end < 0 ? rest.Length : end), out n) && n >= minFrames) return true;
                }
                Thread.Sleep(50);
            }
            return false;
        }

        // Animates the blend opacity from 'from' to 'to' with ease-in-out.
        // Returns false (and stops early) if the filter isn't accepting commands, e.g. it failed to start.
        bool Ramp(double from, double to, int ms)
        {
            var sw = Stopwatch.StartNew();
            int failures = 0;
            while (true)
            {
                double t = Math.Min(1.0, sw.ElapsedMilliseconds / (double)Math.Max(1, ms));
                double e = t * t * (3 - 2 * t);
                if (!Ok(Cmd("{\"command\":[\"vf-command\",\"xf\",\"all_opacity\"," + Q(Num(from + (to - from) * e)) + ",\"blend\"]}")))
                {
                    if (++failures >= 5) { Log("fade: blend filter not responding, dropping it"); return false; }
                }
                else failures = 0;
                if (t >= 1.0) return true;
                Thread.Sleep(33);
            }
        }

        // mpv was started showing only the wallpaper: fade into the video, then drop the filter
        public void FadeIn(int ms)
        {
            if (live != null) return;   // started without a fade
            if (!WaitForFrames(3, 5000)) { Log("fade-in: mpv not ready"); }
            lastPaused = null; SetPaused(false);
            Ramp(1, 0, ms);
            Thread.Sleep(150);
            if (lutAfterFade != "") HandOff(lutAfterFade); else RemoveFilter();
            lutAfterFade = "";
        }
    }
}
