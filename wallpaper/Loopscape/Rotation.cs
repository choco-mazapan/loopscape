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
    // ---------------- Rotation ----------------
    static string playing;
    // Setting Playing also tells the widgets which style is on screen (State\wallstyle.txt), so they can move to
    // that style's recommended spot (Settings > Move widgets with wallpaper).
    static string Playing
    {
        get { return playing; }
        set { playing = value; if (!holdPublish) PublishStyle(value, 0); }
    }
    // Set while a crossfade is being prepared: SwitchTo publishes the style itself once the blend is on screen, with
    // the crossfade's length as the second line of wallstyle.txt ("fade=<ms>"), so the widgets fade out, move at the
    // crossfade's midpoint and fade back in. Publishing it when the next file starts loading made the widgets move
    // before the wallpaper visibly changed, because loading a video can take a second or more.
    static bool holdPublish;
    static string lastPublished;
    static void PublishStyle(string video, int fadeMs)
    {
        try
        {
            string name = string.IsNullOrEmpty(video) ? "" : Path.GetFileNameWithoutExtension(video).ToLowerInvariant();
            if (name == lastPublished) return;
            if (!Directory.Exists(Res)) return;   // no widgets
            File.WriteAllText(Path.Combine(State, "wallstyle.txt"), name + "\nfade=" + Math.Max(0, fadeMs) + "\n");
            lastPublished = name;
            WidgetThemes.Push("PlaceNow()");   // widgets move (or start their fade) now, not on their next 1 s read
        }
        catch (Exception e) { Log("wallstyle.txt: " + e.Message); }
    }

    // rotate=a,b,c (style names from .\styles or full paths) switches every rotateMinutes,
    // aligned to the clock (60 = on the hour). Empty rotate = always play 'video'.
    // rotateDark=x,y (optional) replaces the rotate list between darkFrom and darkTo (HH:mm, may wrap past midnight).
    // exclude=a,b (settings window: right-click a style) leaves styles out of the rotation. If that would empty a list,
    // the exclusions are ignored for it.
    static string StyleName(string path) { return Path.GetFileNameWithoutExtension(path).ToLowerInvariant(); }
    static HashSet<string> Excluded()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string s in Get("exclude", "").Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries)) set.Add(s.Trim());
        return set;
    }
    static IReadOnlyList<string> StyleList(string key) { return StyleList(key, true); }

    // StyleList checks every listed style on disk, and one pass of the main loop asks for the same lists several times
    // (playback, the night window, the status for the widgets). Each list is worked out once per pass and reused until
    // ForgetStyleLists, which the main loop calls at the start of every pass and LoadConfig calls after a settings
    // change, so a style that was downloaded, added or deleted counts from the next pass on. The cached list itself is
    // handed out, read-only (ForgetStyleLists drops lists, it never changes one).
    static readonly Dictionary<string, List<string>> styleLists = new Dictionary<string, List<string>>();
    static void ForgetStyleLists() { lock (styleLists) styleLists.Clear(); }
    static IReadOnlyList<string> StyleList(string key, bool applyExclude)
    {
        string id = key + (applyExclude ? "|x" : "|all");
        List<string> known;
        lock (styleLists)
            if (styleLists.TryGetValue(id, out known)) return known;
        var found = FindStyles(key, applyExclude);
        lock (styleLists) styleLists[id] = found;
        return found;
    }
    static List<string> FindStyles(string key, bool applyExclude)
    {
        var vids = new List<string>();
        foreach (string item in Get(key, "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string s = Environment.ExpandEnvironmentVariables(item.Trim());
            if (s.Length == 0) continue;
            if (File.Exists(s)) vids.Add(s);
            else if (s.Equals("gradient", StringComparison.OrdinalIgnoreCase)) { string loop = Path.Combine(Dir, "loop.mp4"); if (File.Exists(loop)) vids.Add(loop); }
            else
            {
                string p = Path.Combine(Dir, "styles", s + ".mp4");
                if (File.Exists(p)) vids.Add(p);
            }
        }
        if (!applyExclude || Get("rotateExclude", "1") == "0") return vids;   // (a playlist of the user's: its own picks)
        var ex = Excluded();
        var kept = vids.FindAll(delegate (string p) { return !ex.Contains(StyleName(p)); });
        return kept.Count > 0 ? kept : vids;
    }

    // ----- weather (weathernow.txt from WeatherFetch.exe: date, fetched, code, isday, sunrise, sunset, sunrise2, utcoffset) -----
    static Dictionary<string, string> weather = new Dictionary<string, string>();
    static DateTime weatherStamp = DateTime.MinValue;
    static Dictionary<string, string> Weather()
    {
        string f = Path.Combine(State, "weathernow.txt");
        try
        {
            DateTime s = File.Exists(f) ? File.GetLastWriteTimeUtc(f) : DateTime.MinValue;
            if (s != weatherStamp)
            {
                weatherStamp = s;
                var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (File.Exists(f)) ReadIni(f, d);
                weather = d;
            }
        }
        catch { }
        return weather;
    }
    static double WeatherAgeMinutes()
    {
        string v; DateTime t;
        if (!Weather().TryGetValue("fetched", out v) || !DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) return 1e9;
        return (DateTime.Now - t).TotalMinutes;
    }
    static bool TimeKey(string key, out TimeSpan t)
    {
        string v; t = TimeSpan.Zero;
        return Weather().TryGetValue(key, out v) && TimeSpan.TryParse(v, CultureInfo.InvariantCulture, out t);
    }

    // The clock the night window is read on. Sun times are local to the weather location (utcoffset= gives its
    // offset from UTC), which can be in another time zone than this PC; darkFrom..darkTo are this PC's times.
    static DateTime WindowNow(bool sun)
    {
        string v; int seconds;
        if (sun && Weather().TryGetValue("utcoffset", out v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds))
            return DateTime.UtcNow.AddSeconds(seconds);
        return DateTime.Now;
    }

    // Night window: nightMode=sun uses today's sunset and sunrise (from the weather helper, at most 3 days old);
    // otherwise (or without sun times) darkFrom..darkTo.
    static bool DarkWindow(out TimeSpan from, out TimeSpan to, out bool sun)
    {
        sun = false;
        if (Get("nightMode", "fixed").ToLowerInvariant() == "sun" && WeatherAgeMinutes() < 3 * 24 * 60 &&
            TimeKey("sunset", out from) && TimeKey("sunrise", out to) && from != to) { sun = true; return true; }
        return TimeSpan.TryParse(Get("darkFrom", "19:00"), CultureInfo.InvariantCulture, out from) &
               TimeSpan.TryParse(Get("darkTo", "07:00"), CultureInfo.InvariantCulture, out to) && from != to;
    }
    static bool IsDarkTime()
    {
        TimeSpan from, to; bool sun;
        if (!DarkWindow(out from, out to, out sun)) return false;
        TimeSpan now = WindowNow(sun).TimeOfDay;
        return from < to ? (now >= from && now < to) : (now >= from || now < to);
    }
    // Next time the day/night list flips, or null
    static DateTime? NextDarkFlip()
    {
        TimeSpan from, to; bool sun;
        if (!DarkWindow(out from, out to, out sun) || StyleList("rotateDark").Count == 0) return null;
        // found on the window's clock, returned on this PC's
        DateTime now = WindowNow(sun), best = DateTime.MaxValue;
        foreach (TimeSpan t in new[] { from, to })
            for (int d = 0; d <= 1; d++) { DateTime c = now.Date.AddDays(d) + t; if (c > now && c < best) best = c; }
        return best == DateTime.MaxValue ? (DateTime?)null : best - (now - DateTime.Now);
    }

    // weatherMode=1: rain/drizzle/showers/storms -> rain, a clear night -> moon, overcast/fog -> clouds (night or day).
    // Only while rotating, only with a reading under 90 minutes old, and never a style left out of the rotation.
    static string WeatherStyle(bool dark, out string why)
    {
        why = null;
        if (!GetBool("weatherMode", false) || WeatherAgeMinutes() > 90) return null;
        string v; int code;
        if (!Weather().TryGetValue("code", out v) || !int.TryParse(v, out code)) return null;
        string style = null;
        if ((code >= 51 && code <= 67) || (code >= 80 && code <= 82) || code >= 95) { style = "rain"; why = code >= 95 ? "storm" : (code < 60 ? "drizzle" : "rain"); }
        else if (dark && code <= 1) { style = "moon"; why = "clear night"; }
        else if (code == 3 || code == 45 || code == 48) { style = dark ? "nightclouds" : "pixelclouds"; why = code == 3 ? "overcast" : "fog"; }
        if (style == null || Excluded().Contains(style)) return null;
        string p = Path.Combine(Dir, "styles", style + ".mp4");
        return File.Exists(p) ? p : null;
    }

    // ----- skipping (Win+Alt+N, a widget's "Next wallpaper", the panel's Skip button) -----
    static long skipOffset = ReadSkip();
    static long weatherSkippedSlot = -1;
    static long ReadSkip() { try { long v; return long.TryParse(File.ReadAllText(Path.Combine(Dir, "skip.txt")).Trim(), out v) ? v : 0; } catch { return 0; } }

    static string Reason = "", NextChange = "";
    // The rotation CurrentVideo last picked from and its step (MonitorVideo's "different"); null when one style plays
    static IReadOnlyList<string> activeStyles;
    static long activeStep;

    // ----- a style per monitor -----
    // monitor2=, monitor3=, ... in Loopscape.ini: what the 2nd, 3rd, ... monitor shows (in the order of Displays: the
    // main monitor, then left to right). same (or nothing): what the main monitor shows. different: another style from
    // the same rotation, moving on with it (with one style playing: the next style of the same kind, day or night).
    // A style's name: that style, always. Not on disk yet: it's downloaded, and the monitor shows the main one's meanwhile.
    // index: the player's place in Players (1 = the 2nd monitor); main: what the main monitor shows.
    static string MonitorVideo(int index, string main)
    {
        if (index <= 0 || string.IsNullOrEmpty(main)) return main;
        string pick = Get("monitor" + (index + 1), "same").Trim().ToLowerInvariant();
        if (pick.Length == 0 || pick == "same") return main;
        if (pick == "different")
        {
            // the styles in order from where the rotation (or the one style playing) is now, without the main
            // monitor's: the 2nd monitor gets the first, the 3rd the next, and so on, so no two show the same
            var order = new List<string>();
            var list = activeStyles;
            if (list != null && list.Count > 1)
            {
                int n = list.Count;
                for (int k = 0; k < n; k++) order.Add(list[(int)(((activeStep + k) % n + n) % n)]);
            }
            else
            {
                var group = SameKind(StyleName(main));
                int at = group.FindIndex(p => StyleName(p) == StyleName(main));
                for (int k = 0; k < group.Count; k++) order.Add(group[(at + 1 + k) % group.Count]);
            }
            // taken: the main monitor's style and those other monitors always show. rank: how many monitors before
            // this one are on "different" too (each takes the next style left)
            var taken = new List<string> { main };
            int rank = 0;
            for (int m = 1; m < Math.Max(Players.Count, index + 1); m++)
            {
                string other = Get("monitor" + (m + 1), "same").Trim().ToLowerInvariant();
                if (other == "different") { if (m < index) rank++; }
                else { string f = FixedVideo(other); if (f != null) taken.Add(f); }
            }
            var others = new List<string>();
            foreach (string v in order)
                if (!taken.Exists(o => SameFile(o, v)) && !others.Exists(o => SameFile(o, v))) others.Add(v);
            if (others.Count == 0)   // (every style is taken: then at least not the main monitor's)
                foreach (string v in order) if (!SameFile(v, main) && !others.Exists(o => SameFile(o, v))) others.Add(v);
            return others.Count == 0 ? main : others[rank % others.Count];
        }
        string file = FixedVideo(pick);
        if (file != null) return file;
        if (pick != "gradient" && Regex.IsMatch(pick, "^[a-z0-9][a-z0-9-]{0,40}$")) StyleDownloads.Request(pick);
        return main;
    }

    // A monitor's own style (monitorN=<style>): its video if it's on disk, else null (also for same and different)
    static string FixedVideo(string pick)
    {
        if (pick == "same" || pick == "different" || !Regex.IsMatch(pick, "^[a-z0-9][a-z0-9-]{0,40}$")) return null;
        string file = pick == "gradient" ? Path.Combine(Dir, "loop.mp4") : Path.Combine(Dir, "styles", pick + ".mp4");
        return File.Exists(file) ? file : null;
    }

    // The same video, also when one path is written another way (a rotation can list full paths)
    static bool SameFile(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    // Deletes a downloaded style's video (the settings window: right-click a style > Remove). Only one styles.json lists, so it
    // can be downloaded again, and only the video Loopscape downloaded (not one of the user's own under that name).
    // Never one in use: on a monitor now, the style picked to play, one a monitor always shows (those would only be
    // downloaded again), or the last day or night style left in a rotation. Its still (styles\<name>.png) stays: a
    // download brings back only the video. Null when done, else why not.
    static string RemoveStyle(string name)
    {
        if (!Regex.IsMatch(name ?? "", "^[a-z0-9][a-z0-9-]{0,40}$")) return "no such style";
        if (!StyleDownloads.Listed(name)) return "it can't be downloaded again";
        string file = Path.Combine(Dir, "styles", name + ".mp4");
        if (!File.Exists(file)) return "it isn't downloaded";
        if (StyleDownloads.Busy(name)) return "it's downloading";
        if (!StyleDownloads.Ours(name)) return "it's your own video";
        LoadConfig();   // (a style picked a moment ago counts, before the main loop reads the settings again)
        MpvPlayer[] all;
        lock (Players) all = Players.ToArray();
        foreach (var p in all) if (p.Playing != null && StyleName(p.Playing) == name) return "it's playing";
        if (StyleList("rotate").Count == 0 && StyleName(Get("video", "")) == name) return "it's the wallpaper you picked";
        for (int m = 2; m <= 9; m++)
            if (Get("monitor" + m, "").Trim().ToLowerInvariant() == name) return "Monitor " + m + " shows it";
        foreach (string key in new[] { "rotate", "rotateDark" })
        {
            var list = StyleList(key, false);
            if (list.Count == 1 && StyleName(list[0]) == name) return key == "rotate" ? "it's your last day wallpaper" : "it's your last night wallpaper";
        }
        try { File.Delete(file); }
        catch (Exception e) { Log("remove " + name + ": " + e.Message); return "it's in use"; }
        StyleDownloads.RemoveWide(name);   // (its panoramas too)
        ForgetStyleLists();
        Log("settings window: removed " + name);
        Wake.Set();
        return null;
    }

    // The styles on disk of the same kind as this one (night styles are those in rotateDark, or with no rotation the
    // built-in night styles; day styles the rest),
    // without those left out of the rotation (but with this one), sorted by name
    static List<string> SameKind(string name)
    {
        var darkNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string p in StyleList("rotateDark", false)) darkNames.Add(StyleName(p));
        if (darkNames.Count == 0) foreach (string n in KnownStyles(true)) darkNames.Add(n);
        bool isDark = darkNames.Contains(name);
        var ex = Excluded();
        var group = new List<string>();
        try
        {
            foreach (string p in Directory.GetFiles(Path.Combine(Dir, "styles"), "*.mp4"))
                if (darkNames.Contains(StyleName(p)) == isDark && (!ex.Contains(StyleName(p)) || StyleName(p) == name)) group.Add(p);
        }
        catch { }
        group.Sort(StringComparer.OrdinalIgnoreCase);
        return group;
    }
    static DateTime? NextAt;   // when the rotation next changes style (null: one style, no rotation)
    static string CurrentVideo() { long slot; int count; return CurrentVideo(out slot, out count); }
    // slot = rotation step number (changes every rotateMinutes), count = styles in the active list (1 = no rotation)
    static string CurrentVideo(out long slot, out int count)
    {
        int minutes = Math.Max(1, GetInt("rotateMinutes", 60));
        DateTime epoch = new DateTime(2000, 1, 1);
        slot = (long)Math.Floor((DateTime.Now - epoch).TotalMinutes / minutes);
        count = 1;
        string single = Environment.ExpandEnvironmentVariables(Get("video", Path.Combine(Dir, "loop.mp4")));
        RequestPlaylistDownloads();
        var vids = StyleList("rotate");
        // (a playlist whose day styles aren't on this PC yet: its night styles meanwhile, day and night)
        if (vids.Count == 0 && StyleList("rotateDark").Count > 0) vids = StyleList("rotateDark");
        activeStyles = null; activeStep = 0;
        if (vids.Count == 0) { Reason = "One wallpaper"; NextChange = ""; NextAt = null; return Available(single); }
        bool dark = IsDarkTime();
        bool sun; TimeSpan f, t; DarkWindow(out f, out t, out sun);
        Reason = dark ? "Night rotation" : "Day rotation";
        if (dark)
        {
            var darkList = StyleList("rotateDark");
            if (darkList.Count > 0) vids = darkList; else Reason = "Rotation";
        }
        else if (StyleList("rotateDark").Count == 0) Reason = "Rotation";
        DateTime next = epoch.AddMinutes((slot + 1) * (double)minutes);
        DateTime? flip = NextDarkFlip();
        if (flip.HasValue && flip.Value < next) next = flip.Value;
        NextAt = next;
        NextChange = next.ToString("HH:mm", CultureInfo.InvariantCulture) + (flip.HasValue && flip.Value == next ? (dark ? (sun ? " (sunrise)" : " (day)") : (sun ? " (sunset)" : " (night)")) : "");
        // a playlist of the user's says its name ("Cozy", "Cozy · night" while its night styles play)
        string pl = Get("playlistName", "");
        if (pl.Length > 0) Reason = Reason == "Rotation" ? pl : pl + (dark ? " · night" : " · day");
        count = vids.Count;
        int pos;
        var order = RotationOrder(vids, slot + skipOffset, out pos);
        activeStyles = order; activeStep = pos;
        string why = null;
        string w = weatherSkippedSlot == slot ? null : WeatherStyle(dark, out why);
        if (w != null) { Reason = "Weather: " + why; return w; }
        return order[pos];
    }

    // The chosen video if it's on disk. If not, ask for it to be downloaded (when styles.json lists it) and keep playing
    // what is on screen now, or loop.mp4, or any style on disk, until it arrives.
    static string Available(string video)
    {
        if (File.Exists(video)) return video;
        string name = StyleName(video);
        if (StyleDownloads.Request(name)) Reason = "Downloading " + Pretty(name);
        if (!string.IsNullOrEmpty(Playing) && File.Exists(Playing)) return Playing;
        string loop = Path.Combine(Dir, "loop.mp4");
        if (File.Exists(loop)) return loop;
        try { foreach (string f in Directory.GetFiles(Path.Combine(Dir, "styles"), "*.mp4")) return f; } catch { }
        return video;
    }

    // Skip to the next style (dir 1) or back to the previous one (dir -1): in a rotation move one step (or drop a
    // weather pick, either way); with one style, play the next / previous style of the same kind (day or night) and
    // save it as the chosen style.
    static void Next() { Step(1); }
    static void Step(int dir)
    {
        long slot; int count;
        string cur = CurrentVideo(out slot, out count);
        if (StyleList("rotate").Count > 0)
        {
            bool step = true;
            if (Reason.StartsWith("Weather"))
            {
                weatherSkippedSlot = slot;
                // back to the rotation's own pick, unless that is the same style (then step on from it)
                step = string.Equals(CurrentVideo(), cur, StringComparison.OrdinalIgnoreCase);
            }
            if (step)
            {
                skipOffset += dir;
                try { File.WriteAllText(Path.Combine(Dir, "skip.txt"), skipOffset.ToString(CultureInfo.InvariantCulture)); } catch { }
            }
            Log("skip: " + (dir > 0 ? "next" : "previous") + " style in the rotation");
            return;
        }
        string name = StyleName(cur);
        var group = SameKind(name);
        if (group.Count < 2) return;
        int i = group.FindIndex(delegate (string p) { return StyleName(p) == name; });
        if (i < 0 && dir < 0) i = 0;   // not in the list (e.g. the gradient): "previous" lands on the last one
        string nextVid = group[((i + dir) % group.Count + group.Count) % group.Count];
        SetLine(Path.Combine(Dir, "Loopscape.ini"), "video", nextVid, true);
        string err = SetWallKey("WallpaperMode", StyleName(nextVid));
        if (err != null) Log("skip: couldn't save the wallpaper: " + err);
        Log("skip: " + StyleName(nextVid));
    }

    // Replaces key=value in a simple ini file (adds it if missing), keeping its encoding style
    static void SetLine(string path, string key, string value, bool bom)
    {
        string err = SetLineChecked(path, key, value, bom);
        if (err != null) Log("could not update " + path + ": " + err);
    }

    // A key=value line for this key, read as the readers read it (spaces around the key, a BOM before it)
    static bool IsKeyLine(string line, string key)
    {
        string l = line.TrimStart('\uFEFF').Trim();
        int eq = l.IndexOf('=');
        return eq > 0 && !l.StartsWith(";") && !l.StartsWith("#") && !l.StartsWith("[") &&
               string.Equals(l.Substring(0, eq).Trim(), key, StringComparison.OrdinalIgnoreCase);
    }

    // Every change to Loopscape.ini and Settings.inc goes through here, one at a time (the main loop, the tray menu
    // and the settings pipe all write them), so two changes can't undo each other. The file is written whole to a
    // temporary file first and then swapped in, so a reader (or a crash) never sees half of it. Null when done, else why not.
    static readonly object SettingsFileGate = new object();
    static string SetLineChecked(string path, string key, string value, bool bom)
    {
        return SetLinesChecked(path, new[] { new KeyValuePair<string, string>(key, value) }, bom);
    }
    // Several keys in one file, in one write (none of them, if it fails)
    static string SetLinesChecked(string path, IList<KeyValuePair<string, string>> values, bool bom)
    {
        // (the lock every program takes first, then this program's own: WithSettingsFiles)
        return WithSettingsFiles(delegate
        {
            try
            {
                if (!File.Exists(path)) return "the file isn't there";
                var lines = new List<string>(File.ReadAllLines(path));
                foreach (var kv in values)
                {
                    bool done = false;
                    for (int i = 0; i < lines.Count; i++)
                        if (IsKeyLine(lines[i], kv.Key)) { lines[i] = kv.Key + "=" + kv.Value; done = true; }
                    if (!done) lines.Add(kv.Key + "=" + kv.Value);
                }
                WriteWhole(path, string.Join("\r\n", lines.ToArray()) + "\r\n", new UTF8Encoding(bom));
                return null;
            }
            catch (Exception e) { return e.Message; }
        });
    }

    // Writes a settings file in one step: a temporary file beside it, then swapped in
    static void WriteWhole(string path, string text, Encoding enc)
    {
        string tmp = path + "." + Process.GetCurrentProcess().Id + ".new";   // (its own: another program may be saving too)
        File.WriteAllText(tmp, text, enc);
        if (File.Exists(path)) File.Replace(tmp, path, null, true);
        else File.Move(tmp, path);
    }

    // State\wallstatus.txt for the settings window's "Playing now"
    static string lastStatus, wideLine = "";
    static DateTime wideAt;
    static void PublishStatus(bool battery, string onBattery, bool covered)
    {
        try
        {
            CurrentVideo();
            string state = battery ? (onBattery == "pause" ? "paused (on battery)" : onBattery == "static" ? "still image (on battery)" : "")
                                   : (covered ? "paused (window covers the desktop)" : "");
            if (userPaused && state.Length == 0) state = "paused";
            string dl = StyleDownloads.Status();   // e.g. "downloading Aurora 42%" or "download failed: Aurora"
            if (dl.Length > 0) state = state.Length > 0 ? dl + "; " + state : dl;
            string style = string.IsNullOrEmpty(Playing) ? "" : StyleName(Playing);
            // name / paused / rotating / nextat are for the Now Showing widget (nextat: Unix time of the next change)
            long nextAt = NextAt.HasValue ? (long)(NextAt.Value.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds : 0;
            string text = "style=" + style + "\r\nreason=" + Reason +
                          "\r\nnext=" + NextChange + "\r\nstate=" + state +
                          "\r\nname=" + (style == "loop" ? "Gradient" : Pretty(style)) + "\r\npaused=" + (userPaused ? "1" : "0") +
                          "\r\nrotating=" + (StyleList("rotate").Count > 0 ? "1" : "0") + "\r\nnextat=" + nextAt + "\r\n";
            // wide: how many panoramas the wide surfaces would fetch, and their size in bytes (the settings window's Download all)
            if (DateTime.Now - wideAt > TimeSpan.FromSeconds(3))   // (checked every few seconds: it looks at the disk)
            {
                long wideBytes;
                int wideCount = MissingWide(out wideBytes).Count;
                wideLine = wideCount > 0 ? "wide=" + wideCount + " " + wideBytes + "\r\n" : "";
                wideAt = DateTime.Now;
            }
            text += wideLine;
            PublishScreens(0, false);
            if (picturesMade > 0) text += "pictures=" + picturesMade + "\r\n";   // (stills and panorama pictures made: Mpv.cs)
            if (text == lastStatus) return;
            File.WriteAllText(Path.Combine(State, "wallstatus.txt"), text);
            lastStatus = text;
            statusError = null;
        }
        catch (Exception e)
        {
            // (said once, not on every pass: the widgets and the settings window go by this file)
            if (statusError != e.Message) Log("status: " + e.GetType().Name + ": " + e.Message + " " + (e.StackTrace ?? "").Replace("\r\n", " | "));
            statusError = e.Message;
        }
    }
    static string statusError;

    // wallscreens.txt: what each monitor's player shows, in Players' order (screens=), for the settings window's monitor
    // setup, and how long the fade to it lasts (fade=, ms; 0: a cut). Written as a crossfade starts, so the settings
    // window's map fades with the wallpaper; else when it changed.
    static readonly object screensGate = new object();
    static string lastScreens;
    static void PublishScreens(int fadeMs, bool always)
    {
        try
        {
            lock (screensGate)
            {
                var shown = new List<string>();
                foreach (var p in Players.ToArray()) shown.Add(string.IsNullOrEmpty(p.Playing) ? "" : StyleName(p.Playing));
                string list = string.Join(",", shown.ToArray());
                if (!always && list == lastScreens) return;
                lastScreens = list;
                File.WriteAllText(Path.Combine(State, "wallscreens.txt"), "screens=" + list + "\r\nfade=" + Math.Max(0, fadeMs) + "\r\n");
            }
        }
        catch { }
    }

    // ----- global hotkey (nextHotkey=win+alt+n; empty = none) -----
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
    static volatile bool nextRequested;
    static void StartHotkey()
    {
        string spec = Get("nextHotkey", "win+alt+n").ToLowerInvariant();
        if (spec == "none" || spec.Length == 0) return;
        uint mods = 0x4000 /*MOD_NOREPEAT*/, vk = 0;
        foreach (string part in spec.Split('+'))
        {
            string p = part.Trim();
            if (p == "ctrl" || p == "control") mods |= 2; else if (p == "alt") mods |= 1; else if (p == "shift") mods |= 4;
            else if (p == "win") mods |= 8;
            else if (p.Length == 1) vk = (uint)char.ToUpperInvariant(p[0]);
            else if (p.StartsWith("f")) { int n; if (int.TryParse(p.Substring(1), out n) && n >= 1 && n <= 24) vk = (uint)(0x6F + n); }
        }
        if (vk == 0) { Log("nextHotkey: can't read '" + spec + "'"); return; }
        var t = new Thread(delegate ()
        {
            if (!RegisterHotKey(IntPtr.Zero, 1, mods, vk)) { Log("nextHotkey " + spec + " is taken by another app"); return; }
            Log("next-style hotkey: " + spec);
            MSG m;
            while (GetMessage(out m, IntPtr.Zero, 0, 0) > 0)
                if (m.message == 0x0312 /*WM_HOTKEY*/) { nextRequested = true; Wake.Set(); }
        });
        t.IsBackground = true;
        t.Start();
    }
    static DateTime NextFileStamp()
    {
        try { string f = Path.Combine(State, "wallnext.txt"); return File.Exists(f) ? File.GetLastWriteTimeUtc(f) : DateTime.MinValue; }
        catch { return DateTime.MinValue; }
    }

    // ----- commands from the widgets (Now Showing's buttons): State\wallcmd.txt, one per line, appended by the
    // widget and deleted once read: next, prev, pause, play, pick <style|rotate>, update (from the settings window),
    // settings (the old panel loaded: give it a taskbar button) and window (open the settings window). Pausing (also from the tray) freezes the video until play is
    // pressed or Loopscape restarts; the rotation still moves on, as a frozen frame.
    static volatile bool userPaused;
    static string CmdFile { get { return Path.Combine(State, "wallcmd.txt"); } }
    static bool CommandsWaiting() { try { return File.Exists(CmdFile); } catch { return false; } }
    // Runs the queued commands; true if one may have changed the style
    static bool RunCommands()
    {
        string[] lines;
        try { if (!File.Exists(CmdFile)) return false; lines = File.ReadAllLines(CmdFile); File.Delete(CmdFile); }
        catch { return false; }
        bool changed = false;
        foreach (string raw in lines)
        {
            string c = raw.Trim().ToLowerInvariant();
            if (c == "next" || c == "prev") { Step(c == "next" ? 1 : -1); changed = true; }
            else if (c == "pause" || c == "play") { userPaused = c == "pause"; Log("widget: " + c); }
            else if (c == "update") StartUpdate("widget");
            else if (c == "window") OpenSettingsWindow();        // a widget's Settings... (snap.lua OpenSettings)
            else if (c.StartsWith("pick "))
            {
                string name = c.Substring(5).Trim();
                if (Regex.IsMatch(name, "^[a-z0-9-]{1,40}$") && (name == "rotate" || name == "gradient" || Names.ContainsKey(name)))
                { PickStyleNow(name); changed = true; }
            }
        }
        return changed;
    }
}
