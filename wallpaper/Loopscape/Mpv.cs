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
    // tray and the settings window show what it plays.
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
        // stills from a fade cut short when Loopscape last stopped (FadeToLive, FadeFromLive)
        DeleteFadeStills(Dir, ".bmp");
        DeleteFadeStills(State, ".png");
        var displays = Displays();
        var layout = SurfaceLayout(displays);
        UpdateSpanCanvas(displays, layout);
        for (int i = 0; i < layout.Count; i++)
        {
            var s = Surface.Create(parent, layout[i]);
            if (s == null) { StopPlayers(); return; }
            lock (Players) Players.Add(new MpvPlayer(s, i));
        }
        var b = layout[0];
        mainBounds = new[] { b.L, b.T, b.R - b.L, b.B - b.T };
    }

    static void DeleteFadeStills(string folder, string extension)
    {
        string prefix = "fade-" + PipeName;
        // The main monitor uses the pipe name alone; the others add -1, -2, and so on.
        string pattern = @"\A" + Regex.Escape(prefix) + @"(?:-[1-9][0-9]*)?" + Regex.Escape(extension) + @"\z";
        try
        {
            foreach (string file in Directory.GetFiles(folder, prefix + "*" + extension))
                if (Regex.IsMatch(Path.GetFileName(file), pattern)) try { File.Delete(file); } catch { }
        }
        catch { }
    }

    // The monitors changed: move the windows to the new layout. mpv keeps playing and follows its window's size. If
    // the number of surfaces changed, start over with new ones.
    static void FitSurfaces()
    {
        displaysChanged = false;
        if (Players.Count == 0) return;
        var displays = Displays();
        var layout = SurfaceLayout(displays);
        if (layout.Count != Players.Count) { Log("monitor layout changed; restarting the wallpaper"); StopPlayers(); return; }
        UpdateSpanCanvas(displays, layout);
        for (int i = 0; i < layout.Count; i++)
        {
            var p = Players[i];
            // spanning monitors of another density now (or no longer): start again with the new shader (or none)
            if (p.Running && !p.IsLive && p.SpanShader != SpanShaderFor(layout[i], p.PlayingFile ?? p.Playing))   // (the file: a panorama lays out otherwise)
            {
                if (!SameRect(layout[i], p.Surface.Bounds)) p.Surface.Move(layout[i]);
                Log("monitor sizes changed; starting the wallpaper again");
                p.Stop();
                continue;
            }
            if (SameRect(layout[i], p.Surface.Bounds)) continue;
            p.Surface.Move(layout[i]);
            // another resolution may want the style in another size: stop it, the main loop starts it again (fading in).
            // A live renderer follows its window's size by itself.
            if (!p.Running || p.IsLive || p.Playing == null) continue;
            string want = p.VideoFor(p.Playing);
            if (!string.Equals(want, p.PlayingFile, StringComparison.OrdinalIgnoreCase))
            {
                Log("monitor resized; changing to " + want);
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

    // Video filter that blends a picture over the video: the static wallpaper, or (picture, relative to our folder) a
    // still of a live style faded from. opacity 1 = only the picture, 0 = only the video.
    // videoLut: color table of the video (ColorVariants), applied in the blend; "" = its own colors.
    static string BlendFilter(int[] size, double opacity, string videoLut, string picture = "static.jpg")
    {
        return BlendGraph("movie=" + picture, ",scale=out_color_matrix=bt709:out_range=tv", size, opacity, "", videoLut);
    }

    // Color options (ColorVariants) and the blend: mpv applies a color table to everything it draws, so while a blend
    // filter runs it would recolor both layers alike. So during a fade mpv's table is off and the blend recolors each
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
            string wide = WideVideoFor(styles, Path.GetFileName(video), sw, sh);
            if (wide != null) return wide;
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

    // Panorama versions for one picture spanned over two monitors side by side: styles\32x9-<height>p\NAME.mp4
    // (5120x1440 for two 1440p monitors, or a 1440p and a 1080p one of the same size; 3840x1080 for two 1080p). A wide
    // surface (at least 2.5 times as wide as high) plays the smallest that fills it, or the largest there is, and asks
    // for the one styles.json lists for it if that isn't here yet (StyleDownloads.RequestWide). Null: none, the surface
    // isn't wide, or the style shows whole on each monitor. They're used as found: the 16:9 rules above don't apply.
    internal static readonly Regex WideFolder = new Regex(@"^32x9-([1-9][0-9]{2,3})p$", RegexOptions.IgnoreCase);
    static int WideHeight(string folder)
    {
        var m = WideFolder.Match(folder);
        return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
    }
    static bool IsWide(int sw, int sh) { return sw >= 2.5 * sh; }
    // Of these heights, the smallest that fills a sw x sh surface with a 32:9 picture, else the largest; 0 if none
    static int PickHeight(IEnumerable<int> heights, int sw, int sh)
    {
        double need = Math.Ceiling(Math.Max(sh, sw * 9.0 / 32));
        int best = 0;
        foreach (int h in heights)
            if (h > 0 && (best == 0 || (best < need ? h > best : h >= need && h < best))) best = h;
        return best;
    }
    // The panoramas the wide surfaces would fetch (styles.json lists them, they aren't here), and their size
    static List<string> MissingWide(out long bytes)
    {
        var keys = new List<string>();
        bytes = 0;
        MpvPlayer[] all;
        lock (Players) all = Players.ToArray();
        foreach (var p in all)
        {
            long b;
            foreach (string k in StyleDownloads.MissingWide(p.Surface.Width, p.Surface.Height, out b))
                if (!keys.Contains(k)) keys.Add(k);
        }
        foreach (string k in keys) bytes += StyleDownloads.SizeOf(k);
        return keys;
    }
    static string WideVideoFor(string styles, string file, int sw, int sh)
    {
        string name = StyleName(file);
        if (!IsWide(sw, sh) || WholePictureOnly(name)) return null;   // (those show whole on each monitor)
        StyleDownloads.RequestWide(name, sw, sh);
        var found = new Dictionary<int, string>();
        foreach (string d in Directory.GetDirectories(styles))
        {
            int h = WideHeight(Path.GetFileName(d));
            string f = Path.Combine(d, file);
            if (h > 0 && File.Exists(f)) found[h] = f;
        }
        int pick = PickHeight(found.Keys, sw, sh);
        return pick > 0 ? found[pick] : null;
    }

    // Pictures Loopscape makes itself: one frame of a video each, taken by mpv in the background. At start, after a
    // download, and when a video is added to the styles folder (CheckPictures).
    //   - a style's still (styles\<style>.png, its first frame) if it has none. The full installer brings the stills; an
    //     update and a download bring only videos. A still that is there is never replaced, except one Loopscape brought
    //     for an older video of the style (StyleDownloads.OldStill).
    //   - a picture of each panorama (styles\32x9-<h>p\<style>.jpg), for the settings window's monitor setup, if it has
    //     none or is newer than its own
    static readonly object picturesGate = new object();
    static bool picturesBusy, picturesAgain;
    static int picturesMade;        // made since start (in wallstatus.txt: the settings window shows them then)
    static Process pictureProc;     // the mpv making one now (stopped at quit: StopPicture)
    static void MakePicturesSoon()
    {
        lock (picturesGate)
        {
            if (picturesBusy) { picturesAgain = true; return; }   // (the pass running looks again when it's done)
            picturesBusy = true;
        }
        ThreadPool.QueueUserWorkItem(delegate
        {
            while (true)
            {
                try { MakeStyleStills(); }
                catch (Exception e) { Log("style pictures: " + e.Message); }
                try { MakeWideStills(); }
                catch (Exception e) { Log("panorama pictures: " + e.Message); }
                lock (picturesGate)
                {
                    if (!picturesAgain || quitting) { picturesBusy = false; return; }
                    picturesAgain = false;
                }
            }
        });
    }

    // Every pass of the main loop: look for missing pictures when something in the styles folder changed (at first,
    // always), and 10 s later when one is still to be made (picturesLeft)
    static DateTime stylesChanged, picturesChecked;
    static volatile bool picturesLeft;   // a video was still being copied, or a picture failed and is to be tried again
    static void CheckPictures()
    {
        DateTime changed, now = DateTime.UtcNow;
        try { changed = Directory.GetLastWriteTimeUtc(Path.Combine(Dir, "styles")); } catch { return; }
        if (changed == stylesChanged && !(picturesLeft && now - picturesChecked > TimeSpan.FromSeconds(10))) return;
        stylesChanged = changed; picturesChecked = now;
        picturesLeft = false;
        MakePicturesSoon();
    }

    // Videos no picture could be made of: how often it was tried, and when last. Tried again after 10 s and after
    // another minute (the PC may have been busy), then not until the video changes or Loopscape starts again.
    static readonly Dictionary<string, KeyValuePair<int, DateTime>> pictureFailures = new Dictionary<string, KeyValuePair<int, DateTime>>(StringComparer.OrdinalIgnoreCase);
    static bool PictureFailedLately(string version)
    {
        KeyValuePair<int, DateTime> f;
        if (!pictureFailures.TryGetValue(version, out f)) return false;
        if (f.Key >= 3) return true;
        if (DateTime.UtcNow - f.Value >= TimeSpan.FromSeconds(f.Key == 1 ? 10 : 60)) return false;
        picturesLeft = true;
        return true;
    }
    static void PictureFailed(string version)
    {
        KeyValuePair<int, DateTime> f;
        pictureFailures.TryGetValue(version, out f);
        pictureFailures[version] = new KeyValuePair<int, DateTime>(f.Key + 1, DateTime.UtcNow);
        picturesLeft = true;
    }
    // A video as it is now: another one under the same name is another version
    static string VideoVersion(string video) { try { return video + "|" + File.GetLastWriteTimeUtc(video).Ticks; } catch { return video; } }

    static void MakeStyleStills()
    {
        bool made = false;
        // an old still whose style isn't downloaded: out of the way (the settings window shows the style's preview then)
        foreach (string png in Directory.GetFiles(Path.Combine(Dir, "styles"), "*.png"))
            try
            {
                if (quitting) return;
                if (File.Exists(Path.ChangeExtension(png, ".mp4")) || !TakeOldStill(StyleName(png), png)) continue;
                Log("took away the picture of an older video " + png);
                made = true;
            }
            catch (Exception e) { Log("picture " + png + ": " + e.Message); }
        foreach (string v in Directory.GetFiles(Path.Combine(Dir, "styles"), "*.mp4"))
        {
            if (quitting) return;
            string png = Path.ChangeExtension(v, ".png"), style = StyleName(v), design;
            string version = VideoVersion(v);
            try
            {
                bool old = File.Exists(png);
                if (old && !StyleDownloads.OldStill(style, png, out design)) continue;
                // an older video the current one is about to replace: the picture is made of that one, once it's here
                if (StyleDownloads.OldVideo(style)) continue;
                if (PictureFailedLately(version)) continue;
                byte[] pic;
                FileStream whole;
                // one still being copied here (open for writing) waits until it is whole; held open, so nothing writes to
                // it while mpv reads it (it can still be renamed or deleted)
                try { whole = new FileStream(v, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
                catch (IOException) { picturesLeft = true; continue; }
                // (as the shipped stills are: full size, 8 bits a color, no color profile)
                using (whole) pic = TakePicture(v, "--vo-image-format=png --vo-image-high-bit-depth=no --vo-image-tag-colorspace=no");
                if (quitting) return;
                if (version != VideoVersion(v)) { picturesLeft = true; continue; }   // another video by now
                if (pic == null) { PictureFailed(version); continue; }
                // (not while the Colors tab's previews are being made: one made of the old still now would count as newer)
                if (old) lock (ColorVariants.Gate) { if (!PutPicture(pic, png, () => TakeOldStill(style, png))) continue; }
                else if (!PutPicture(pic, png, null)) continue;   // (one was put there meanwhile: it stays)
                if (old) StillMadeAgain(png);
                Log((old ? "made the picture of the current video " : "made the missing picture ") + png);
                made = true;
                Interlocked.Increment(ref picturesMade);
            }
            catch (Exception e) { PictureFailed(version); Log("picture of " + v + ": " + e.Message); }
        }
        if (made) ColorVariants.PrepareSoon();   // (the Colors tab's previews are made from the stills)
    }
    // Takes a style's still from an older video out of its place: to the style that has that design now, if one does and
    // has no still yet. False (and nothing changed) if it isn't one: checked after the move, so a picture put there this
    // very moment is put back.
    static bool TakeOldStill(string style, string png)
    {
        string design, unused;
        if (!StyleDownloads.OldStill(style, png, out design)) return false;
        string to = design.Length > 0 ? Path.Combine(Path.GetDirectoryName(png), design + ".png") : "";
        bool keep = to.Length > 0 && !File.Exists(to);
        if (!keep) { to = png + "." + PipeName + ".old"; File.Delete(to); }
        File.Move(png, to);
        if (!StyleDownloads.OldStill(style, to, out unused)) { File.Move(to, png); return false; }
        if (!keep) File.Delete(to);
        return true;
    }
    static void MakeWideStills()
    {
        foreach (string d in Directory.GetDirectories(Path.Combine(Dir, "styles")))
        {
            if (!WideFolder.IsMatch(Path.GetFileName(d))) continue;
            foreach (string v in Directory.GetFiles(d, "*.mp4"))
            {
                if (quitting) return;
                string jpg = Path.ChangeExtension(v, ".jpg");
                DateTime made = File.GetLastWriteTimeUtc(v);
                if (File.Exists(jpg) && File.GetLastWriteTimeUtc(jpg) >= made) continue;
                string version = VideoVersion(v);
                if (PictureFailedLately(version)) continue;
                try
                {
                    byte[] pic = TakePicture(v, "--start=3 --vo-image-format=jpg --vo-image-jpeg-quality=85 --vf=scale=1600:-2");
                    if (quitting) return;
                    if (pic == null) { PictureFailed(version); continue; }
                    // (only for the video it was made from: not one removed or replaced meanwhile, StyleDownloads.RemoveWide)
                    lock (StyleDownloads.WideFilesGate)
                    {
                        if (!File.Exists(v) || File.GetLastWriteTimeUtc(v) != made) continue;
                        PutPicture(pic, jpg, () => { File.Delete(jpg); return true; });
                    }
                    Interlocked.Increment(ref picturesMade);
                }
                catch (Exception e) { PictureFailed(version); Log("panorama picture: " + e.Message); }
            }
        }
    }

    // One frame of a video as a picture file's bytes, taken by mpv with these options; null if it couldn't (logged) or
    // Loopscape is quitting
    static byte[] TakePicture(string video, string options)
    {
        string tmp = Path.Combine(State, "picture-" + PipeName);   // (the same each time: one left by a quit halfway goes at the next picture)
        try
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            Directory.CreateDirectory(tmp);
            var psi = new ProcessStartInfo(FindMpv(), "--no-config --really-quiet --no-audio --frames=1 --vo=image " + options +
                                                      " --vo-image-outdir=\"" + tmp + "\" \"" + video + "\"");
            // (its input and output its own: with Loopscape's, which has no console, mpv waits)
            psi.UseShellExecute = false; psi.CreateNoWindow = true;
            psi.RedirectStandardInput = psi.RedirectStandardOutput = psi.RedirectStandardError = true;
            Process p;
            lock (MpvGate)
            {
                if (quitting) return null;
                p = pictureProc = Process.Start(psi);
            }
            using (p)
            {
                try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }   // (it may have finished already)
                p.StandardInput.Close();
                p.OutputDataReceived += delegate { }; p.ErrorDataReceived += delegate { };
                p.BeginOutputReadLine(); p.BeginErrorReadLine();
                bool done = p.WaitForExit(20000);
                if (!done) { try { p.Kill(); } catch { } p.WaitForExit(5000); }
                lock (MpvGate) pictureProc = null;
                if (quitting) return null;
                if (!done) { Log("picture: mpv took too long for " + video); return null; }
            }
            var pics = Directory.GetFiles(tmp);
            if (pics.Length == 0) { Log("picture: mpv made none of " + video); return null; }
            return File.ReadAllBytes(pics[0]);
        }
        finally { try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { } }
    }
    // Puts a picture in place in one step, so there is never half of one under its name (it wouldn't be made again).
    // makeRoom takes away the one there once the new one is ready (null: it stays). False if there is one still. Throws
    // if the picture can't be opened.
    static bool PutPicture(byte[] pic, string path, Func<bool> makeRoom)
    {
        using (var ms = new MemoryStream(pic)) using (System.Drawing.Image.FromStream(ms)) { }
        string part = path + "." + PipeName + ".part";   // (its own: Loopscape may run in another Windows session too)
        try
        {
            using (var f = new FileStream(part, FileMode.Create)) { f.Write(pic, 0, pic.Length); f.Flush(true); }
            if (File.Exists(path) && (makeRoom == null || !makeRoom())) return false;
            File.Move(part, path);   // (refuses to replace one that came this very moment)
            return true;
        }
        finally { try { File.Delete(part); } catch { } }
    }
    // At quit (with MpvGate held): the mpv taking a picture, if one is
    static void StopPicture()
    {
        try { if (pictureProc != null && !pictureProc.HasExited) pictureProc.Kill(); } catch { }
    }

    // Quit holds MpvGate while it stops mpv, and Start while it starts one, so no mpv starts once Quit has begun
    static readonly object MpvGate = new object();
    static volatile bool quitting;

    // Sharp upscaling: on a surface that is an exact multiple of the 1920x1080 style videos (4K = 2x), styles made of
    // square cells look the same as a native render when every pixel just becomes a 2x2 block, while mpv's usual
    // smooth scaler would soften them. Styles with round, anti-aliased dots (riso, halftone, moon, rain, nebula, and the ones drawn like them: pond, radar, city, balloons, risowaves, halftoneglow; see
    // Frame in styles\Render.cs) keep the smooth scaler: nearest would make their edges jagged. Other videos (the
    // shore loop, your own files) are unchanged. sharpScaling=false in Loopscape.ini turns it off.
    static readonly HashSet<string> SquareCellStyles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "spectrum", "bluesky", "pixelclouds", "nightclouds", "aurora", "sunset", "dunes", "shore", "lake", "pastel",
        "crt", "embers", "deepsea", "bounce", "rings", "eclipse", "hills", "street",
        "spectrumglow", "tealclouds" };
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
            var l = live;
            if (l == null || !l.Exited || l.Intentional) return -1;
            if (Interlocked.CompareExchange(ref live, null, l) != l) return -1;   // Stop took it meanwhile
            int code = NoteLiveEnd(l, this);
            if (LiveEndTaintsWindow(l, code)) hostTainted = true;
            l.Release();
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
        // own path, which the color options, widgets and style comparisons go by.
        public string PlayingFile { get; private set; }
        public string VideoFor(string video) { return Loopscape.VideoFor(video, Surface.Width, Surface.Height); }
        // The span shader this mpv started with (SpanCanvas), null if none
        public string SpanShader { get; private set; }
        // Changes the span shader (SpanCanvas) on the running mpv: the shader and the shape mpv shows the video in
        // False if mpv refused: the caller starts it again, with the right one from the start
        bool SetSpanShader(string shader)
        {
            bool ok = Ok(Cmd("{\"command\":[\"set_property\",\"glsl-shaders\"," + Q(shader != null ? SpanShaderFile(shader) : "") + "]}")) &&
                      Ok(Cmd("{\"command\":[\"set_property\",\"video-aspect-override\"," + Q(shader != null ? Surface.Width + ":" + Surface.Height : "no") + "]}"));
            if (ok) SpanShader = shader;
            else Log("span: mpv didn't take the shader change; starting it again");
            return ok;
        }
        // The fades blend at the surface's shape, as mpv shows the video; with the span shader, at the video's own
        // shape, which the shader then lays out over the monitors like the video itself
        int[] BlendSize(string file)
        {
            int[] v = SpanShader != null ? Mp4.VideoSize(file) : null;
            return v != null ? Loopscape.BlendSize(file, v[0], v[1]) : Loopscape.BlendSize(file, Surface.Width, Surface.Height);
        }
        // sharp 2x scaling is for the 1080p videos only
        bool SharpScaling(string video, string file)
        {
            return string.Equals(video, file, StringComparison.OrdinalIgnoreCase) && Loopscape.SharpScaling(video, Surface.Width, Surface.Height);
        }
        // loadfile options for a video (mpv drops them again when the next file loads)
        string FileOptions(string video, string file) { return SharpScaling(video, file) ? "scale=nearest" : ""; }

        // The color table mpv applies now (its image-lut, "" = none), and the one to hand over to when the fade-in ends
        string lutHere = "", lutAfterFade = "";

        public void Start(string video, bool startOnWallpaper) { Start(video, startOnWallpaper, null); }

        // fadeFrom: with startOnWallpaper, the picture (relative to our folder) mpv starts on instead of the wallpaper
        void Start(string video, bool startOnWallpaper, string fadeFrom)
        {
            Stop();
            SpanShader = null;   // (until mpv starts with it below; a live renderer fits any size by itself)
            string data = LiveDataFor(video);
            if (data != null && hostTainted)
            {
                renewFailed = !Surface.Renew();
                if (!renewFailed) hostTainted = false;
                else data = null;   // no fresh window: the video, which doesn't mind
            }
            // a live style fades in from the desktop picture too: the renderer starts showing it (FadeIn)
            string wallpaper = Path.Combine(Dir, "static.jpg");
            if (data != null && StartLive(video, data, startOnWallpaper && File.Exists(wallpaper) ? wallpaper : null)) return;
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
                          // Color options (ColorVariants): the .cube tables map the video's RGB colors to new ones
                          // ("normalized"); mpv applies them on the GPU. Screenshots (Cover) are uncompressed PNGs: quick
                          // to write and read back.
                          " --image-lut-type=normalized --screenshot-png-compression=0" +
                          " --input-ipc-server=\\\\.\\pipe\\" + pipeName;
            args += WallpaperMpvOptions(mpvPath);
            SpanShader = SpanShaderFor(Surface.Bounds, file);   // (the file it plays: a panorama or not)
            if (SpanShader != null)
                args += " \"--glsl-shaders=" + SpanShaderFile(SpanShader) + "\" --video-aspect-override=" + Surface.Width + ":" + Surface.Height;
            if (lutHere != "") args += " \"--image-lut=" + lutHere + "\"";
            if (startOnWallpaper) args += " \"--vf=" + BlendFilter(BlendSize(file), 1, lutAfterFade, fadeFrom ?? "static.jpg") + "\"";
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
                (fadeFrom != null ? " (fade from live)" : startOnWallpaper ? " (fade in)" : ""));
        }

        // The live renderer instead of mpv. It shows its first frame about a fifth of a second after it starts; with
        // fadeFrom, that picture first, until FadeIn. False if it couldn't be started (mpv plays instead).
        bool StartLive(string video, string data, string fadeFrom)
        {
            LiveLaunch l;
            string lut = LutFor(video);
            double speed = LiveSpeedFor(StyleName(video));
            try { l = LiveLaunch.Start(data, StyleName(video), Surface.Host, lut, fadeFrom, speed); }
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
            PlayingFile = video;   // (the renderer fits any size: FitSurfaces leaves live players alone)
            lutHere = lut; lutAfterFade = "";
            speedHere = speed;
            started = DateTime.Now;
            lastPaused = null;
            if (IsMain) IncomingStill = null;
            Log("started live renderer pid=" + l.Proc.Id + " on " + Describe(Surface.Bounds) + " drawing " + StyleName(video) +
                (lut != "" ? " in " + Path.GetFileNameWithoutExtension(lut) : "") + (fadeFrom != null ? " (fade in)" : ""));
            return true;
        }

        // How long a fade waits for a new renderer's first frame: its watcher gives up on it within about this long
        const int LiveFirstFrameWaitMs = 5500;

        // Video -> live as a fade. mpv is paused and a still taken of what it shows; the renderer starts showing that
        // still in the same window, under mpv's own window, so nothing changes on screen. Once it draws, mpv goes and
        // the renderer fades the still away. False (nothing changed, the video plays on) if it can't be done: the
        // caller then cuts.
        bool FadeToLive(string next, int ms)
        {
            string data = LiveDataFor(next);
            if (data == null || hostTainted || proc == null || !Running) return false;
            string png = Path.Combine(State, "fade-" + pipeName + ".png");
            try { Directory.CreateDirectory(State); File.Delete(png); } catch { }
            SetPausedNow(true);
            lastPaused = null;   // the main loop's next SetPaused sends it again if it needs to
            if (!Ok(Cmd("{\"command\":[\"screenshot-to-file\"," + Q(png) + ",\"window\"]}")) || !File.Exists(png))
            {
                Log("fade to live: no still of the video");
                SetPausedNow(false);
                try { File.Delete(png); } catch { }   // a half-written one
                return false;
            }
            string lut = LutFor(next);
            double speed = LiveSpeedFor(StyleName(next));
            LiveLaunch l;
            try { l = LiveLaunch.Start(data, StyleName(next), Surface.Host, lut, png, speed); }
            catch (Exception e)
            {
                lock (LiveFailed) LiveFailed.Add(StyleName(next));
                Log("live: could not start the renderer: " + e.Message);
                SetPausedNow(false);
                try { File.Delete(png); } catch { }
                return false;
            }
            if (l == null) return true;   // quitting
            if (!l.WaitUntilDrawing(LiveFirstFrameWaitMs))
            {
                // mpv is still on top. Treat an early exit just like one during playback, and one the watcher gave
                // up on too, once it is gone (its retry rules apply: NoteLiveEnd)
                bool gone = l.Exited;
                if (!gone && l.FailReason != null) try { gone = l.Proc.WaitForExit(2000); } catch { gone = true; }
                if (gone)
                {
                    int code = NoteLiveEnd(l, this);
                    if (LiveEndTaintsWindow(l, code)) hostTainted = true;
                }
                else
                {
                    Log("fade to live: the renderer didn't draw; staying with the video");
                    if (!l.Stop()) hostTainted = true;
                    lock (LiveFailed) LiveFailed.Add(StyleName(next));
                }
                l.Release();
                SetPausedNow(false);
                try { File.Delete(png); } catch { }
                return false;
            }
            StopMpv();
            live = l;
            if (IsMain) { holdPublish = true; IncomingStill = null; }
            try { Playing = next; } finally { if (IsMain) holdPublish = false; }
            PlayingFile = next;
            lutHere = lut; lutAfterFade = "";
            speedHere = speed;
            started = DateTime.Now;
            Log("started live renderer pid=" + l.Proc.Id + " on " + Describe(Surface.Bounds) + " drawing " + StyleName(next) +
                (lut != "" ? " in " + Path.GetFileNameWithoutExtension(lut) : "") + " (fade from video)");
            if (IsMain) PublishStyle(next, ms);
            if (!l.AskOk("\"cmd\":\"fade\",\"ms\":" + ms, 3000)) Log("fade to live: the renderer didn't take the fade");
            try { File.Delete(png); } catch { }
            return true;
        }

        // Live -> video as a fade. The renderer draws one more frame, saves it and stands still; mpv starts blending
        // from that still in a fresh window just under the renderer's (Surface.SlideUnder), where its first moments
        // (no picture at all) can't be seen. Once mpv shows frames the old window is put away and the renderer quits:
        // nothing changes on screen, and the still fades into the video (FadeIn). False (still live) if it can't be
        // done: the caller then cuts.
        bool FadeFromLive(string next, int ms)
        {
            var old = live;
            if (old == null || old.Exited || old.DrewAt == null || LiveDataFor(next) != null) return false;
            // spanning monitors of different density: the renderer's still is laid out over the monitors already, and
            // the span shader would lay it out again (a cut instead)
            if (SpanShaderFor(Surface.Bounds, VideoFor(next)) != null) return false;
            // mpv's filter reads it relative to our folder (its working folder)
            string bmp = Path.Combine(Dir, "fade-" + pipeName + ".bmp");
            string rel = RelativeToDir(bmp);
            if (rel == null) return false;
            try { File.Delete(bmp); } catch { }
            if (!old.AskOk("\"cmd\":\"freeze\",\"path\":" + LiveLaunch.PathJson(bmp), 4000) || !File.Exists(bmp))
            {
                Log("fade from live: no still of the renderer");
                old.SetPaused(false);   // the main loop pauses it again if it should be
                try { File.Delete(bmp); } catch { }   // a half-written one
                return false;
            }
            var front = Surface.SlideUnder();
            if (front == null)
            {
                Log("fade from live: no window to start the video in");
                old.SetPaused(false);
                try { File.Delete(bmp); } catch { }
                return false;
            }
            // taken (so Start leaves it running until mpv shows), unless Quit's thread stopped it meanwhile
            if (Interlocked.CompareExchange(ref live, null, old) != old) { front.Destroy(); try { File.Delete(bmp); } catch { } return false; }
            try
            {
                if (IsMain) holdPublish = true;
                try { Start(next, true, rel); } finally { if (IsMain) holdPublish = false; }
                // slow to show (a busy PC): the window changes anyway, so a renderer doesn't stay frozen on screen
                if (Running && !WaitForFrames(2, 5000)) Log("fade from live: mpv slow to show its first frames");
            }
            catch (Exception e)
            {
                // mpv couldn't be started: the main loop starts the video again (Running is false)
                Log("fade from live: " + e.Message);
                try { File.Delete(bmp); } catch { }
                return false;
            }
            finally
            {
                // mpv shows the still now (or didn't start: the main loop starts it again). The renderer's window goes
                // away whatever happens, so a renderer that had to be killed leaves no window behind for the next one.
                front.Hide();
                if (!old.Stop()) Log("live renderer didn't quit when asked");
                old.Release();
                front.Destroy();
            }
            if (IsMain) PublishStyle(next, ms);
            if (Running) FadeIn(ms);
            try { File.Delete(bmp); } catch { }
            return Running;
        }

        public void Stop()
        {
            if (live != null && live.Exited && !live.Intentional) TakeLiveEnd();   // ended by itself: still note why
            // taken first, in one step: Quit's thread may stop the players at the same time (KillPlayers), and only
            // the one that takes it releases it
            var l = Interlocked.Exchange(ref live, null);
            if (l != null)
            {
                // killed rather than quit: the window can't take another renderer (LiveLaunch.Stop)
                if (!l.Stop()) { hostTainted = true; Log("live renderer didn't quit when asked; its window is renewed before the next one"); }
                l.Release();
            }
            StopMpv();
        }

        void StopMpv()
        {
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
        // then ramps 1 -> 0 and the filter is dropped, leaving only the new video. (SwitchTo, below.)

        // How long a switch fades: manualFadeMs (picked by the user) or switchFadeMs, kept to what the live renderer
        // takes (up to a minute), which would otherwise refuse the fade and keep showing the still it started on
        static int FadeMs(bool manual)
        {
            int ms = manual ? Math.Max(200, GetInt("manualFadeMs", 1000)) : Math.Max(500, GetInt("switchFadeMs", 5000));
            return Math.Min(60000, ms);
        }

        // manual = picked by the user (Loopscape.ini just changed): use the short manualFadeMs instead of switchFadeMs
        public void SwitchTo(string next, bool fade, bool manual = false)
        {
            // to or from a live style: the incoming side starts on a still of the outgoing one and fades it away
            // (FadeToLive, FadeFromLive). Between two live styles, or when that can't be done, a cut: the new one shows
            // its first frame within a fraction of a second, and the window keeps the last frame until then.
            if (live != null || LiveDataFor(next) != null)
            {
                int fadeMs = FadeMs(manual);
                bool faded = false;
                if (fade && live == null) faded = FadeToLive(next, fadeMs);
                else if (fade && live != null) faded = FadeFromLive(next, fadeMs);
                if (!faded) Start(next, false);
                if (Running) Log("switched to " + next + (faded ? " (fade, live)" : " (cut, live)"));
                if (IsMain) WidgetThemes.Kick();
                return;
            }
            bool crossfaded = false;
            if (IsMain) IncomingStill = null;
            // a style laid out another way while spanning (whole on each monitor, or one picture over all): a cut,
            // since one shader lays out both sides of a crossfade
            string nextFile = VideoFor(next);
            string spanNext = SpanShaderFor(Surface.Bounds, nextFile);
            string rel = fade && spanNext == SpanShader ? RelativeToDir(PlayingFile) : null;
            string lutOld = lutHere, lutNew = LutFor(next);
            if (rel != null)
            {
                int ms = FadeMs(manual);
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
                    // The old video has mpv's color table on: the blend recolors it itself (LutChain), so mpv's is
                    // turned off, behind a picture of the screen so the old video never shows its own colors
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
                            // widgets moving for this style get their colors from its first frame (the new video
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
                        PublishScreens(ms, true);               // (the settings window's monitor map fades with it)
                        crossfaded = Ramp(1, 0, ms);
                        Thread.Sleep(150);
                        if (lutNew != "") HandOff(lutNew); else RemoveFilter();
                        if (IsMain) IncomingStill = null;
                    }
                    else if (lutOld != "")
                    {
                        // the old video plays on: give it its colors back
                        SetLut(lutOld);
                        if (covered) Uncover();
                    }
                }
            }
            // (the same style in another file too: its panorama just downloaded)
            if (!crossfaded && (!string.Equals(Playing, next, StringComparison.OrdinalIgnoreCase) ||
                                !string.Equals(PlayingFile, nextFile, StringComparison.OrdinalIgnoreCase)))
            {
                // A cut. If the color table changes, the old frame (still on screen while the next file opens) would
                // show in the new table's colors: cover it until the new video is there.
                bool covered = false;
                if (lutNew != lutHere || spanNext != SpanShader)
                {
                    covered = Cover();
                    if (lutNew != lutHere) SetLut(lutNew);
                    if (spanNext != SpanShader && !SetSpanShader(spanNext))
                    {
                        if (covered) Uncover();
                        Start(next, false);
                        Log("switched to " + next + " (restart)");
                        if (IsMain) WidgetThemes.Kick();
                        return;
                    }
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

        // First frame of a style for the widgets' colors during a crossfade: in its color option's colors if it has one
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

        // ---- color options (ColorVariants) ----
        bool SetLut(string lut)
        {
            if (!Ok(Cmd("{\"command\":[\"set_property\",\"image-lut\"," + Q(lut) + "]}"))) { Log("colors: mpv refused " + lut); return false; }
            lutHere = lut;
            return true;
        }

        // Other colors picked while this style plays: switch mpv's table right away (no fade; the change is wanted)
        public void SyncColors()
        {
            if (live != null)
            {
                // liveStyles turned off (or the style failed) while it is live: its video takes over
                if (!live.Exited && LiveDataFor(Playing) == null) { Log("live: " + StyleName(Playing) + " now plays its video"); Start(Playing, false); return; }
                if (live.Exited) return;
            }
            else if (!Running || lutAfterFade != "") return;
            // a live style mpv plays although it could be drawn live now (its color option removed, liveStyles turned
            // on, a graphics device usable again): the renderer takes over (in a renewed window if need be). Not after
            // renewing the window here failed: Start would only stop the video and play it again.
            if (live == null && !renewFailed && LiveDataFor(Playing) != null)
            {
                Log("live: " + StyleName(Playing) + " is drawn live again");
                Start(Playing, false);
                return;
            }
            if (coverFile != null) Uncover();   // an earlier Uncover got no answer
            // new colors whose table is still being made (custom colors take a second or two): keep the colors on
            // screen until it is there, rather than showing the video's own colors in between. The table is looked
            // up once (this runs on every pass of the main loop, and each lookup reads the table's header from disk),
            // so whether it is ready and which file to use always agree.
            string id = ColorOption(Playing);
            string cube = id == null ? null : ColorVariants.ReadyCube(StyleName(Playing), id);
            bool pending = id != null && cube == null;
            if (pending) ColorVariants.PrepareSoon();
            string want = cube ?? "";
            if (want == "" && lutHere != "" && pending) return;
            if (want == lutHere) return;
            if (live != null)
            {
                // the renderer takes the same table. No answer (busy, or ending): try again on the next pass. Refused
                // (an unreadable table): it shows the style's own colors, and isn't asked again for this table.
                string reply = live.Ask("\"cmd\":\"set\",\"name\":\"lut\",\"value\":" + LiveLaunch.PathJson(want), 3000);
                if (reply == null) return;
                lutHere = want;
                if (!reply.Contains("\"ok\":true")) { Log("colors: the live renderer couldn't read " + want + ": " + reply); return; }
            }
            else if (!SetLut(want)) return;
            Log("colors: " + StyleName(Playing) + " now " + (want == "" ? "in its own colors" : Path.GetFileNameWithoutExtension(want)));
        }

        // How fast the renderer moves: the speed tried or saved in the settings window (LiveSpeedFor). No answer (busy,
        // or ending): tried again on the next pass.
        double speedHere = 1;
        public void SyncSpeed()
        {
            var l = live;
            if (l == null || l.Exited || l.DrewAt == null || Playing == null) return;
            double want = LiveSpeedFor(StyleName(Playing));
            if (want == speedHere) return;
            string reply = l.Ask("\"cmd\":\"set\",\"name\":\"speed\",\"value\":" + SpeedText(want), 3000);
            if (reply == null) return;
            speedHere = want;
            if (!reply.Contains("\"ok\":true")) Log("live: the renderer refused speed " + SpeedText(want) + ": " + reply);
        }

        bool PausedNow() { string r = Cmd("{\"command\":[\"get_property\",\"pause\"]}"); return r != null && r.Contains("\"data\":true"); }
        void SetPausedNow(bool paused) { Cmd("{\"command\":[\"set_property\",\"pause\"," + (paused ? "true" : "false") + "]}"); }

        // Puts a picture of what the window shows now over it: an OSD overlay, which mpv draws after the video and its
        // color table, so changes underneath don't show until Uncover. Takes a fraction of a second (more on large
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

        // End of a fade into a recolored video: the blend shows it recolored on the CPU, and mpv's table takes over.
        // mpv applies a new table at once, also to the frame already on screen, while the unfiltered frame takes a
        // moment: done in one go, two or three frames would show the colors applied twice (measured). So pause, cover
        // the window with a picture of itself, swap underneath, wait until mpv has drawn the paused frame again
        // (both ways of coloring match to ~1/255), uncover and play on. The video stands still for about half a second.
        void HandOff(string lut)
        {
            bool wasPaused = PausedNow();
            if (!wasPaused) SetPausedNow(true);
            bool covered = Cover();
            // mpv refused the table: keep the blend, which recolors on the CPU (RemoveStrayFilter tries again later)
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
                // it may be recoloring the video (LutChain): hand that over to mpv's table
                string lut = LutFor(Playing);
                if (lut != "") HandOff(lut); else RemoveFilter();
            }
        }

        const int CmdTimeoutMs = 3000;

        // Sends one JSON IPC command to mpv and returns its reply line (or null, also when it takes over CmdTimeoutMs).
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
                    // mpv answers within milliseconds; one that hangs mustn't hold up the main loop (or a fade) for good
                    var sw = Stopwatch.StartNew();
                    for (int i = 0; i < 50; i++)
                    {
                        var read = r.ReadLineAsync();
                        if (!read.Wait(Math.Max(1, CmdTimeoutMs - (int)sw.ElapsedMilliseconds))) { Log("mpv: no answer to " + json); return null; }
                        string line = read.Result;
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
            if (live != null)
            {
                // the renderer started on the desktop picture (StartLive): once it draws, fade that away
                if (live.WaitUntilDrawing(LiveFirstFrameWaitMs) && !live.AskOk("\"cmd\":\"fade\",\"ms\":" + ms, 3000))
                    Log("fade-in: the live renderer didn't take the fade");
                return;
            }
            if (!WaitForFrames(3, 5000)) { Log("fade-in: mpv not ready"); }
            lastPaused = null; SetPaused(false);
            Ramp(1, 0, ms);
            Thread.Sleep(150);
            if (lutAfterFade != "") HandOff(lutAfterFade); else RemoveFilter();
            lutAfterFade = "";
        }
    }
}
