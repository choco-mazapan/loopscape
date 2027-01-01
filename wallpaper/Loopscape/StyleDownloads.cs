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
    // ---------------- Style downloads ----------------
    // styles.json next to Loopscape.exe lists the styles that can be fetched and baseUrl, the project's own GitHub
    // release that holds them (stylesUrl= in Loopscape.ini overrides it; https only). Each style comes in several video
    // formats (name, format, file, size, sha256 per entry); whichever is downloaded is saved as styles\<name>.mp4, so the
    // rest of Loopscape doesn't care about the format. A download goes to styles\<name>.mp4.part, must match the listed
    // size and SHA-256, and only then replaces the file.
    // Format: videoFormat= in Loopscape.ini (auto, av1, hevc, h264). auto = the smallest one the graphics chip decodes in
    // hardware (GpuDecode), so playing the wallpaper costs next to no CPU. A style on disk in another listed format is
    // replaced in the background (e.g. after the setting changes); files that match no listed entry are left alone,
    // except a style's video from an earlier styles release: styles.json lists those as { "retired": <style>, "size",
    // "sha256" } (build\make-styles-release.ps1), and one found on disk is replaced by the current version. (Older
    // copies of Loopscape skip those entries: they have no file to fetch.)
    // Their stills are listed too: { "oldStill": <style>, "size", "sha256", "design" }. Updates leave the pictures alone,
    // so one of those can still be beside the current video; Loopscape then makes the right one, and the old one goes to
    // the style that has that design now, if one does ("design": Mpv.cs MakeStyleStills).
    // Panorama versions (Mpv.cs WideVideoFor) are listed as { "wide": <style>, "folder": "32x9-<height>p", "format",
    // "file", "size", "sha256" } and saved as styles\<folder>\<style>.mp4. One is fetched when a wide surface plays the
    // style (RequestWide), only in a format the graphics chip decodes in hardware. Inside this class they go by the key
    // "<style>@<folder>". (No "name": older copies of Loopscape and the settings window's style list skip them.)
    static class StyleDownloads
    {
        class Entry
        {
            public string Name = "", Folder = "", Format = "", File = "", Sha256 = ""; public long Size;
            public string Key { get { return Folder.Length > 0 ? Name + "@" + Folder : Name; } }
        }
        static Dictionary<string, Dictionary<string, Entry>> manifest;   // style -> format -> entry
        static Dictionary<string, Dictionary<string, Entry>> wide;       // style@folder -> format -> entry (panoramas)
        static Dictionary<string, List<Entry>> retired;                   // style -> its videos from earlier releases
        static Dictionary<string, List<Entry>> oldStills;                 // style -> its stills from earlier releases (Name: the style with that design now, or "")
        static readonly Dictionary<string, string> hashed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // path|size|time -> sha256
        static string baseUrl = "";
        static readonly object gate = new object();
        static readonly Queue<string> queue = new Queue<string>();
        static readonly Dictionary<string, DateTime> failedAt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        static string current = "", failed = "", lastPreferred = "";
        static long got, total;
        static Thread worker;
        public static event Action Changed;   // a download started, made progress, finished or failed
        public static event Action Downloaded;   // a style finished downloading and is in the styles folder
        public static readonly string[] Formats = { "av1", "hevc", "h264" };

        static string Field(string obj, string key)
        {
            var m = Regex.Match(obj, "\"" + key + "\"\\s*:\\s*\"?([^\",}]*)\"?");
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }
        static Dictionary<string, Dictionary<string, Entry>> Manifest()
        {
            lock (gate)
            {
                if (manifest != null) return manifest;
                var m = new Dictionary<string, Dictionary<string, Entry>>(StringComparer.OrdinalIgnoreCase);
                var old = new Dictionary<string, List<Entry>>(StringComparer.OrdinalIgnoreCase);
                var pano = new Dictionary<string, Dictionary<string, Entry>>(StringComparer.OrdinalIgnoreCase);
                var pics = new Dictionary<string, List<Entry>>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    string path = Path.Combine(ExeDir, "styles.json");
                    if (System.IO.File.Exists(path))
                    {
                        string json = System.IO.File.ReadAllText(path);
                        baseUrl = Field(json, "baseUrl");
                        foreach (Match o in Regex.Matches(json, "\\{[^{}]*\\}"))
                        {
                            var e = new Entry { Name = Field(o.Value, "name"), Format = Field(o.Value, "format").ToLowerInvariant(),
                                                File = Field(o.Value, "file"), Sha256 = Field(o.Value, "sha256").ToLowerInvariant() };
                            if (e.Format.Length == 0) e.Format = "h264";
                            long.TryParse(Field(o.Value, "size"), out e.Size);
                            string gone = Field(o.Value, "retired"), still = Field(o.Value, "oldStill");
                            if (gone.Length > 0 || still.Length > 0)
                            {
                                string style = gone.Length > 0 ? gone : still, design = still.Length > 0 ? Field(o.Value, "design") : "";
                                if (e.Sha256.Length != 64 || e.Size <= 0 || (style + design).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
                                var lists = gone.Length > 0 ? old : pics;
                                List<Entry> list;
                                if (!lists.TryGetValue(style, out list)) lists[style] = list = new List<Entry>();
                                list.Add(new Entry { Name = gone.Length > 0 ? gone : design, Size = e.Size, Sha256 = e.Sha256 });
                                continue;
                            }
                            string w = Field(o.Value, "wide");
                            if (w.Length > 0)
                            {
                                e.Name = w; e.Folder = Field(o.Value, "folder");
                                if (!WideFolder.IsMatch(e.Folder) || !Regex.IsMatch(w, "^[a-z0-9][a-z0-9-]{0,40}$") || e.Sha256.Length != 64 || e.Size <= 0
                                    || !e.File.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || e.File.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                                    continue;
                                Dictionary<string, Entry> f;
                                if (!pano.TryGetValue(e.Key, out f)) pano[e.Key] = f = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
                                f[e.Format] = e;
                                continue;
                            }
                            if (e.Name.Length == 0 || !e.File.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || e.Sha256.Length != 64
                                || e.File.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || e.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                                continue;
                            Dictionary<string, Entry> byFormat;
                            if (!m.TryGetValue(e.Name, out byFormat)) m[e.Name] = byFormat = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
                            byFormat[e.Format] = e;
                        }
                    }
                }
                catch (Exception ex) { Log("styles.json: " + ex.Message); }
                manifest = m;
                retired = old;
                wide = pano;
                oldStills = pics;
                return m;
            }
        }
        // A style's file, or a panorama's ("<style>@<folder>")
        static string Target(string key)
        {
            int at = key.IndexOf('@');
            return at < 0 ? Path.Combine(Dir, "styles", key + ".mp4") : Path.Combine(Dir, "styles", key.Substring(at + 1), key.Substring(0, at) + ".mp4");
        }
        // The listed formats of a style or panorama (null: not listed)
        static Dictionary<string, Entry> Listing(string key)
        {
            var m = Manifest();
            Dictionary<string, Entry> byFormat;
            lock (gate) return (key.IndexOf('@') < 0 ? m : wide).TryGetValue(key, out byFormat) ? byFormat : null;
        }
        // "Aurora", or "wide Aurora" for a panorama
        static string Label(string key)
        {
            int at = key.IndexOf('@');
            return at < 0 ? Pretty(key) : "wide " + Pretty(key.Substring(0, at));
        }

        // The format to download: videoFormat= in Loopscape.ini, or (auto) what the graphics chip decodes
        public static string Preferred()
        {
            string f = Get("videoFormat", "auto").Trim().ToLowerInvariant();
            return Array.IndexOf(Formats, f) >= 0 ? f : GpuDecode.Best();
        }
        // The entry to fetch for a style: the preferred format, else the cheapest one to play that is listed
        // (a panorama only in AV1 or HEVC that the graphics chip decodes: one that wide is too much for the processor)
        static Entry Pick(string key)
        {
            var byFormat = Listing(key);
            if (byFormat == null) return null;
            Entry e;
            if (key.IndexOf('@') >= 0)
            {
                foreach (string f in new[] { Preferred(), "av1", "hevc" })
                    if (f != "h264" && GpuDecode.Has(f) && byFormat.TryGetValue(f, out e)) return e;
                return null;
            }
            foreach (string f in new[] { Preferred(), "hevc", "h264", "av1" })
                if (byFormat.TryGetValue(f, out e)) return e;
            return null;
        }
        // The listed format of the style's file on disk (matched by size), "" if it isn't on disk or isn't a listed file
        static string LocalFormat(string name)
        {
            var byFormat = Listing(name);
            if (byFormat == null) return "";
            try
            {
                var fi = new FileInfo(Target(name));
                if (!fi.Exists) return "";
                foreach (var e in byFormat.Values) if (e.Size == fi.Length) return e.Format;
            }
            catch { }
            return "";
        }
        static bool NeedsDownload(string name)
        {
            Entry want = Pick(name);
            if (want == null) return false;
            if (!System.IO.File.Exists(Target(name))) return true;
            string have = LocalFormat(name);
            if (have.Length > 0) return have != want.Format;
            return name.IndexOf('@') < 0 && IsRetired(name);
        }

        // The style's video on disk is one an earlier styles release had (same size, then same SHA-256): a newer version
        // is listed now. A file of your own under that name never matches, so it stays.
        static bool IsRetired(string name)
        {
            if (!OldVideo(name)) return false;
            Log("style " + name + ": an older version is on disk; getting the current one");
            return true;
        }
        public static bool OldVideo(string name)
        {
            Manifest();
            List<Entry> old;
            if (retired == null || !retired.TryGetValue(name, out old)) return false;
            try { return Match(Target(name), old) != null; }
            catch (Exception e) { Log("style " + name + ": couldn't check its video: " + e.Message); }
            return false;
        }
        // This still of a style is the one an earlier styles release had for its older video. design: the style that has that
        // older design now ("" if none does). A picture of your own never matches.
        public static bool OldStill(string name, string png, out string design)
        {
            design = "";
            Manifest();
            List<Entry> old;
            if (oldStills == null || !oldStills.TryGetValue(name, out old)) return false;
            var e = Match(png, old);
            if (e == null) return false;
            design = e.Name;
            return true;
        }
        // The entry a file is (same size, then same SHA-256), or null
        static Entry Match(string path, List<Entry> list)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || !list.Exists(e => e.Size == fi.Length)) return null;
            string key = fi.FullName + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks, sha;
            lock (hashed)
                if (!hashed.TryGetValue(key, out sha))
                {
                    // (mpv may be playing it: share it for reading and writing)
                    using (var f = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var h = SHA256.Create())
                        sha = BitConverter.ToString(h.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
                    hashed[key] = sha;
                }
            return list.Find(e => e.Size == fi.Length && e.Sha256 == sha);
        }

        // Styles that styles.json can fetch and that aren't on disk yet
        // The style's video on disk is one Loopscape downloaded (its size matches a listed or retired video), not a
        // video of the user's own saved under that name
        public static bool Ours(string name)
        {
            if (LocalFormat(name).Length > 0) return true;
            List<Entry> old;
            Manifest();
            try
            {
                var fi = new FileInfo(Target(name));
                lock (gate)
                    if (fi.Exists && retired != null && retired.TryGetValue(name, out old))
                        foreach (var e in old) if (e.Size == fi.Length) return true;
            }
            catch { }
            return false;
        }

        // styles.json lists it (so it can be downloaded again)
        public static bool Listed(string name) { return Manifest().ContainsKey(name); }
        // being downloaded now, or waiting to be (the style, or one of its panoramas)
        public static bool Busy(string name)
        {
            string n = name.ToLowerInvariant(), pano = n + "@";
            lock (gate)
            {
                if (current.Equals(n, StringComparison.OrdinalIgnoreCase) || current.StartsWith(pano, StringComparison.OrdinalIgnoreCase)) return true;
                foreach (string q in queue) if (q == n || q.StartsWith(pano, StringComparison.Ordinal)) return true;
                return false;
            }
        }

        public static List<string> Missing()
        {
            var list = new List<string>();
            foreach (string n in Manifest().Keys) if (!System.IO.File.Exists(Target(n))) list.Add(n);
            return list;
        }

        // Queue a style for download. True while it is queued or downloading; false if there's nothing to fetch (not in
        // styles.json, already on disk in the wanted format) or it failed in the last 10 minutes.
        public static bool Request(string name)
        {
            lock (gate)
            {
                if (current.Equals(name, StringComparison.OrdinalIgnoreCase) || queue.Contains(name.ToLowerInvariant())) return true;
            }
            if (!NeedsDownload(name)) return false;
            lock (gate)
            {
                DateTime t;
                if (failedAt.TryGetValue(name, out t) && DateTime.Now - t < TimeSpan.FromMinutes(10)) return false;
                if (failed.Equals(name, StringComparison.OrdinalIgnoreCase)) failed = "";
                queue.Enqueue(name.ToLowerInvariant());
                if (worker == null)
                {
                    worker = new Thread(Run);
                    worker.IsBackground = true;
                    worker.Start();
                }
            }
            return true;
        }

        // At start and when the format setting changes: styles on disk in another listed format get the wanted one
        public static void CheckFormats()
        {
            string pref = Preferred();
            if (pref == lastPreferred) return;
            lastPreferred = pref;
            int n = 0;
            var keys = new List<string>(Manifest().Keys);
            lock (gate) keys.AddRange(wide.Keys);
            foreach (string name in keys)
                if (System.IO.File.Exists(Target(name)) && NeedsDownload(name) && Request(name)) n++;
            Log("video format: " + pref + (n > 0 ? " (" + n + " styles to replace)" : ""));
        }

        // "downloading Aurora 42%", "download failed: Aurora", or ""
        public static string Status()
        {
            lock (gate)
            {
                if (current.Length > 0) return "downloading " + Label(current) + (total > 0 ? " " + (got * 100 / total) + "%" : "");
                if (failed.Length > 0) return "download failed: " + Label(failed);
                return "";
            }
        }

        static void Fire() { Fire(Changed); }
        static void Fire(Action handlers) { if (handlers != null) try { handlers(); } catch { } }

        static void Run()
        {
            while (true)
            {
                string name;
                Entry e = null;
                lock (gate)
                {
                    if (queue.Count == 0) { current = ""; worker = null; break; }
                    name = queue.Dequeue();
                    current = name; got = 0; total = 0;
                }
                try
                {
                    if (NeedsDownload(name))
                    {
                        e = Pick(name);
                        lock (gate) total = e.Size;
                        Fire();
                        Download(e);
                        Fire(Downloaded);
                    }
                }
                catch (Exception ex)
                {
                    Log("download " + (e != null ? e.File : name) + " failed: " + ex.Message);
                    try { System.IO.File.Delete(Target(name) + ".part"); } catch { }
                    lock (gate) { failedAt[name] = DateTime.Now; failed = name; }
                }
            }
            Fire();
        }

        static void Download(Entry e)
        {
            string url = Get("stylesUrl", baseUrl);
            if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) throw new Exception("no https download address");
            if (!url.EndsWith("/")) url += "/";
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            string dest = Target(e.Key), part = dest + ".part";
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            Log("downloading " + url + e.File);
            var req = (HttpWebRequest)WebRequest.Create(url + Uri.EscapeDataString(e.File));
            req.UserAgent = "Loopscape";
            req.Timeout = 30000;
            req.ReadWriteTimeout = 60000;
            using (var resp = req.GetResponse())
            using (var s = resp.GetResponseStream())
            using (var f = System.IO.File.Create(part))
            using (var sha = SHA256.Create())
            {
                var buf = new byte[81920];
                int n;
                DateTime lastFire = DateTime.Now;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    f.Write(buf, 0, n);
                    sha.TransformBlock(buf, 0, n, null, 0);
                    long sofar;
                    lock (gate) { got += n; sofar = got; }
                    if (e.Size > 0 && sofar > e.Size) throw new Exception("file is bigger than styles.json says");
                    if (DateTime.Now - lastFire > TimeSpan.FromSeconds(1)) { lastFire = DateTime.Now; Fire(); }
                }
                sha.TransformFinalBlock(buf, 0, 0);
                string hex = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                if (hex != e.Sha256) throw new Exception("checksum mismatch");
            }
            // Replacing a style in another format: mpv may be playing the old file. Windows lets us rename it while it's
            // open; mpv keeps playing it until it next loads a file, and the renamed copy is deleted then (or at start).
            // (only if what's there is still Loopscape's own: a video you put there during the download stays)
            if (System.IO.File.Exists(dest) && LocalFormat(e.Key).Length == 0 && (e.Folder.Length > 0 || !IsRetired(e.Name)))
                throw new Exception("the video on disk changed during the download; it was left as it is");
            if (System.IO.File.Exists(dest))
            {
                string old = dest + ".old";
                try { System.IO.File.Delete(old); } catch { }
                System.IO.File.Move(dest, old);
                try { System.IO.File.Delete(old); } catch { }
            }
            System.IO.File.Move(part, dest);
            Log("downloaded " + e.File);
            PruneListFile();
        }

        // Leftovers of an interrupted download or a replaced file
        public static void CleanUp()
        {
            try
            {
                string styles = Path.Combine(Dir, "styles");
                var dirs = new List<string> { styles };
                foreach (string d in Directory.GetDirectories(styles)) if (WideFolder.IsMatch(Path.GetFileName(d))) dirs.Add(d);   // (panoramas)
                foreach (string d in dirs)
                    foreach (string f in Directory.GetFiles(d, "*.mp4.*"))
                        if (f.EndsWith(".old", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                            try { System.IO.File.Delete(f); } catch { }
            }
            catch { }
        }

        // ---- panoramas ----
        // The panorama of a style for a surface this size: the smallest listed that fills it, else the largest
        // (Mpv.cs WideHeight); null if it's no wide surface, the style shows whole on each monitor, or none can be fetched
        static string WideKey(string name, int sw, int sh)
        {
            if (!IsWide(sw, sh) || WholePictureOnly(name)) return null;
            var heights = new Dictionary<int, string>();
            Manifest();
            lock (gate)
                foreach (string key in wide.Keys)
                {
                    int at = key.IndexOf('@');
                    if (at < 0 || !key.Substring(0, at).Equals(name, StringComparison.OrdinalIgnoreCase) || Pick(key) == null) continue;
                    heights[WideHeight(key.Substring(at + 1))] = key;
                }
            int h = PickHeight(heights.Keys, sw, sh);
            return h > 0 ? heights[h] : null;
        }
        public static long SizeOf(string key) { var e = Pick(key); return e != null ? e.Size : 0; }
        // Fetch the style's panorama for this surface if it isn't here (false: nothing to fetch)
        public static bool RequestWide(string name, int sw, int sh)
        {
            string key = WideKey(name, sw, sh);
            return key != null && Request(key);
        }
        // The panoramas a surface this size would fetch, and their size; with these styles too if they're here
        public static List<string> MissingWide(int sw, int sh, out long bytes)
        {
            var list = new List<string>();
            bytes = 0;
            foreach (string name in Manifest().Keys)
            {
                string key = WideKey(name, sw, sh);
                if (key == null || !NeedsDownload(key)) continue;
                list.Add(key);
                bytes += Pick(key).Size;
            }
            return list;
        }
        // Remove: a style's panoramas Loopscape downloaded (a video of your own there stays). False if one is in use.
        public static bool RemoveWide(string name)
        {
            var keys = new List<string>();
            Manifest();
            lock (gate)
                foreach (string key in wide.Keys)
                    if (key.StartsWith(name + "@", StringComparison.OrdinalIgnoreCase)) keys.Add(key);
            bool ok = true;
            lock (WideFilesGate)   // (not while a picture of it is being put in place: Mpv.cs MakeWideStills)
                foreach (string key in keys)
                {
                    if (System.IO.File.Exists(Target(key)) && LocalFormat(key).Length > 0)
                        try { System.IO.File.Delete(Target(key)); Log("removed " + Target(key)); }
                        catch (Exception e) { Log("remove " + key + ": " + e.Message); ok = false; }
                    // its picture, even when the video went earlier
                    string jpg = Path.ChangeExtension(Target(key), ".jpg");
                    if (!System.IO.File.Exists(Target(key)))
                        try { if (System.IO.File.Exists(jpg)) System.IO.File.Delete(jpg); } catch { }
                }
            return ok;
        }
        public static readonly object WideFilesGate = new object();   // panorama videos removed / their pictures put in place

        // download-styles.txt in the data folder: styles the installer was asked to fetch (one name per line). They
        // are queued at every start until they're on disk, so an interrupted or offline first run finishes later.
        static string ListFile { get { return Path.Combine(Dir, "download-styles.txt"); } }
        static List<string> ListedStyles()
        {
            var names = new List<string>();
            try
            {
                if (System.IO.File.Exists(ListFile))
                    foreach (string l in System.IO.File.ReadAllLines(ListFile))
                        if (l.Trim().Length > 0 && !l.TrimStart().StartsWith(";")) names.Add(l.Trim());
            }
            catch { }
            return names;
        }
        public static void QueueFromFile()
        {
            var names = ListedStyles();
            if (names.Count == 0) return;
            int queued = 0;
            foreach (string n in names) if (Request(n)) queued++;
            Log("download-styles.txt: " + queued + " of " + names.Count + " styles queued");
            PruneListFile();
        }
        // drop styles that are on disk now (or not downloadable at all); delete the file once nothing is left
        static void PruneListFile()
        {
            try
            {
                if (!System.IO.File.Exists(ListFile)) return;
                var left = new List<string>();
                foreach (string n in ListedStyles())
                    if (Manifest().ContainsKey(n) && !System.IO.File.Exists(Target(n))) left.Add(n);
                if (left.Count == 0) System.IO.File.Delete(ListFile);
                else System.IO.File.WriteAllLines(ListFile, left.ToArray());
            }
            catch { }
        }
    }
}
