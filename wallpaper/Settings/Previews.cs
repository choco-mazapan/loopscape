using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

// Short animated previews of the styles, for the Browse tab (styles you haven't downloaded yet). The styles release has
// <style>.preview.jpg for each style: 48 frames of 320x180 in an 8 x 6 sheet, the first 8 seconds at 6 frames a second
// (build\make-styles-release.ps1), played here at 12 a second. styles.json lists each as { "preview": <style>, "file",
// "size", "sha256" }. A sheet is fetched the first time it's shown, must match that size and SHA-256, and is kept in
// %LOCALAPPDATA%\Loopscape\previews under its hash (a new styles release's sheet is fetched again).
static class Previews
{
    public const int Frames = 48, Across = 8, Down = 6, Fps = 12;
    class Entry { public string File = "", Sha256 = ""; public long Size; }
    static Dictionary<string, Entry> list;
    static string baseUrl = "";
    static readonly object gate = new object();
    static readonly Dictionary<string, Bitmap[]> frames = new Dictionary<string, Bitmap[]>(StringComparer.OrdinalIgnoreCase);
    static readonly List<string> recent = new List<string>();   // styles with frames in memory, last used last (6 kept)
    static readonly Dictionary<string, Bitmap> firsts = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);   // kept: a still for styles without one
    static readonly HashSet<string> busy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, DateTime> failedAt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
    static string Folder { get { return Path.Combine(Files.State, "previews"); } }
    public static Control Owner;   // told to redraw when a preview is ready

    static Dictionary<string, Entry> List()
    {
        lock (gate)
        {
            if (list != null) return list;
            list = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string json = File.ReadAllText(Path.Combine(Files.ExeDir, "styles.json"));
                var m = Regex.Match(json, "\"baseUrl\"\\s*:\\s*\"([^\"]*)\"");
                if (m.Success) baseUrl = m.Groups[1].Value;
                foreach (Match o in Regex.Matches(json, "\\{[^{}]*\\}"))
                {
                    string style = Field(o.Value, "preview");
                    var e = new Entry { File = Field(o.Value, "file"), Sha256 = Field(o.Value, "sha256").ToLowerInvariant() };
                    long.TryParse(Field(o.Value, "size"), out e.Size);
                    if (Regex.IsMatch(style, "^[a-z0-9][a-z0-9-]{0,40}$") && Regex.IsMatch(e.File, "^[a-z0-9][a-z0-9.-]{0,60}\\.jpg$")
                        && e.Sha256.Length == 64 && e.Size > 0 && e.Size < 8 << 20)
                        list[style] = e;
                }
            }
            catch { }
            // stylesUrl= in Loopscape.ini moves the downloads elsewhere (as it does Loopscape's own: StyleDownloads.cs)
            string over;
            if (Files.ReadPairs(Files.Ini).TryGetValue("stylesUrl", out over) && over.Length > 0) baseUrl = over;
            return list;
        }
    }
    static string Field(string obj, string key)
    {
        var m = Regex.Match(obj, "\"" + key + "\"\\s*:\\s*\"?([^\",}]*)\"?");
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

    public static bool Has(string style) { return List().ContainsKey(style); }

    // Frame i of a style's preview, or null while it loads (asking starts the loading)
    public static Bitmap Frame(string style, int i)
    {
        lock (gate)
        {
            Bitmap[] f;
            if (frames.TryGetValue(style, out f))
            {
                recent.Remove(style); recent.Add(style);
                return f[((i % Frames) + Frames) % Frames];
            }
        }
        Load(style, true);
        return null;
    }
    // The first frame: a picture for a style whose still isn't on this PC. Kept once loaded.
    // (only if it's here already: nothing is fetched)
    public static Bitmap FirstIfHere(string style)
    {
        lock (gate) { Bitmap b; return firsts.TryGetValue(style, out b) ? b : null; }
    }
    public static Bitmap First(string style)
    {
        lock (gate) { Bitmap b; if (firsts.TryGetValue(style, out b)) return b; }
        Load(style, false);   // (only the first frame is cut from the sheet: a still needs no more)
        return null;
    }
    // the frame to show now: every preview plays on the same clock, so one doesn't restart when the page is drawn again
    public static int Now { get { return (int)(((uint)Environment.TickCount / (1000 / Fps)) % Frames); } }

    static void Load(string style, bool all)
    {
        Entry e;
        if (!List().TryGetValue(style, out e)) return;
        lock (gate)
        {
            DateTime t;
            if (failedAt.TryGetValue(style, out t) && DateTime.Now - t < TimeSpan.FromMinutes(5)) return;
            if ((all ? frames.ContainsKey(style) : firsts.ContainsKey(style)) || !busy.Add(style)) return;   // (loaded meanwhile, or loading)
        }
        ThreadPool.QueueUserWorkItem(delegate
        {
            Bitmap[] got = null;
            Bitmap first = null;
            try
            {
                string path = Path.Combine(Folder, style + "-" + e.Sha256.Substring(0, 16) + ".jpg");
                if (!File.Exists(path) || new FileInfo(path).Length != e.Size) Fetch(e, path);
                try
                {
                    if (all) { got = Split(path, Frames); first = new Bitmap(got[0]); }
                    else first = Split(path, 1)[0];
                }
                catch
                {
                    // (a sheet of the right size that won't open: fetched again next time)
                    try { File.Delete(path); } catch { }
                    throw;
                }
            }
            catch
            {
                if (got != null) foreach (var b in got) if (b != null) b.Dispose();
                if (first != null) first.Dispose();
                got = null; first = null;
            }
            var drop = new List<Bitmap[]>();
            lock (gate)
            {
                busy.Remove(style);
                if (first == null) { failedAt[style] = DateTime.Now; return; }
                if (got != null) frames[style] = got;
                if (!firsts.ContainsKey(style)) firsts[style] = first; else first.Dispose();
                if (got != null) { recent.Remove(style); recent.Add(style); }
                while (recent.Count > 6)
                {
                    Bitmap[] old;
                    if (frames.TryGetValue(recent[0], out old)) { frames.Remove(recent[0]); drop.Add(old); }
                    recent.RemoveAt(0);
                }
            }
            // frames let go of are freed on the window's thread, between paints (one may be being drawn right now)
            var o = Owner;
            if (o != null && o.IsHandleCreated)
                try
                {
                    o.BeginInvoke((MethodInvoker)delegate
                    {
                        foreach (var set in drop) foreach (var b in set) b.Dispose();
                        o.Invalidate(true);
                        var also = Thumbs.Also;   // (the Wallpaper page's pinned header, outside it)
                        if (also != null && !also.IsDisposed && also.Visible) also.Invalidate(true);
                    });
                }
                catch { }
        });
    }

    static void Fetch(Entry e, string path)
    {
        string url = baseUrl;
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) throw new Exception("no https address");
        if (!url.EndsWith("/")) url += "/";
        Directory.CreateDirectory(Folder);
        // older sheets of this style (an earlier styles release)
        string style = Path.GetFileName(path);
        style = style.Substring(0, style.Length - 21);   // "-<16 hex>.jpg"
        foreach (string f in Directory.GetFiles(Folder, style + "-*.jpg"))
            if (!f.Equals(path, StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(Path.GetFileName(f), "^" + Regex.Escape(style) + "-[0-9a-f]{16}\\.jpg$"))
                try { File.Delete(f); } catch { }   // (not another style's: "code-rain-..." isn't one of "code"'s)
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var req = (HttpWebRequest)WebRequest.Create(url + Uri.EscapeDataString(e.File));
        req.UserAgent = "Loopscape";
        req.Timeout = 20000;
        req.ReadWriteTimeout = 30000;
        string part = path + ".part";
        using (var resp = req.GetResponse())
        using (var s = resp.GetResponseStream())
        using (var ms = new MemoryStream())
        {
            var buf = new byte[65536];
            int n;
            while ((n = s.Read(buf, 0, buf.Length)) > 0)
            {
                ms.Write(buf, 0, n);
                if (ms.Length > e.Size) throw new Exception("bigger than styles.json says");
            }
            if (ms.Length != e.Size) throw new Exception("size doesn't match styles.json");
            using (var h = SHA256.Create())
                if (BitConverter.ToString(h.ComputeHash(ms.ToArray())).Replace("-", "").ToLowerInvariant() != e.Sha256) throw new Exception("checksum mismatch");
            File.WriteAllBytes(part, ms.ToArray());
        }
        if (File.Exists(path)) File.Delete(path);
        File.Move(part, path);
    }

    static Bitmap[] Split(string path, int count)
    {
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var sheet = Image.FromStream(fs))
        {
            int w = sheet.Width / Across, h = sheet.Height / Down;
            if (w < 16 || h < 9) throw new Exception("not a preview sheet");
            var all = new Bitmap[count];
            for (int i = 0; i < count; i++)
            {
                var b = new Bitmap(w, h);
                using (var g = Graphics.FromImage(b))
                {
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(sheet, new Rectangle(0, 0, w, h), new Rectangle((i % Across) * w, (i / Across) * h, w, h), GraphicsUnit.Pixel);
                }
                all[i] = b;
            }
            return all;
        }
    }

    // Playing: a control that drew a frame asks to be drawn again at the next one (it stops when it no longer asks)
    static readonly HashSet<Control> again = new HashSet<Control>();
    static System.Windows.Forms.Timer timer;
    public static void Again(Control c)
    {
        again.Add(c);
        if (timer == null)
        {
            timer = new System.Windows.Forms.Timer { Interval = 1000 / Fps };
            timer.Tick += delegate
            {
                var now = new List<Control>(again);
                again.Clear();
                foreach (var x in now) if (!x.IsDisposed && x.Visible) x.Invalidate();
                if (again.Count == 0 && now.Count == 0) timer.Stop();
            };
        }
        if (!timer.Enabled) timer.Start();
    }
}
