using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

// ---------------- the wallpaper's own settings file ----------------
// Wallpaper.ini in the data folder holds what the settings window and the tray set for the wallpaper (the style or
// playlist, rotation, colors, pausing), so it works without the widgets. They used to live in the widgets'
// Settings.inc: at start the ones there are copied over once (MigrateWallSettings), each key on its own, and left in
// Settings.inc as they were (an older Loopscape still finds them). From then on Wallpaper.ini wins: readers take
// Settings.inc, then Wallpaper.ini over it (ReadPanel).
static partial class Loopscape
{
    static string WallFile { get { return Path.Combine(Dir, "Wallpaper.ini"); } }

    static readonly HashSet<string> WallKeyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "WallpaperMode", "WallExclude", "WallColors", "WallCustomColors", "WallRotateMinutes", "WallNight", "WallWeather",
        "WallOnBattery", "WallPauseCovered", "WallAlwaysAnimate", "WallPlaylist" };
    // the yes/no ones: 1 or 0 here, where Loopscape.ini may say true / false / yes / no
    static readonly HashSet<string> OnOffKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "WallPauseCovered", "WallAlwaysAnimate", "WallWeather" };
    static readonly Regex WallPlaylistKey = new Regex("^WallPlaylist([1-9]|1[0-9]|20)$", RegexOptions.IgnoreCase);
    // A key that belongs in Wallpaper.ini (the playlists too: WallPlaylist1 ... WallPlaylist20)
    static bool IsWallKey(string key) { return key != null && (WallKeyNames.Contains(key) || WallPlaylistKey.IsMatch(key)); }

    // Settings files are written by Loopscape, the settings window (when Loopscape isn't running) and the installer's
    // --merge-settings run: one at a time, across processes
    static readonly Mutex SettingsFilesMutex = new Mutex(false, @"Local\Loopscape-settings-files");
    // f returns null when done, else why not; "busy" when another program held the files too long.
    // Always this lock first, then SettingsFileGate (never the other way round: two threads would wait on each other).
    // Nothing slow inside it: no Rainmeter, no pipe.
    static string WithSettingsFiles(Func<string> f)
    {
        bool mine = false;
        try
        {
            try { mine = SettingsFilesMutex.WaitOne(5000); } catch (AbandonedMutexException) { mine = true; }
            if (!mine) return "the settings files are busy";
            lock (SettingsFileGate) return f();
        }
        finally { if (mine) SettingsFilesMutex.ReleaseMutex(); }
    }

    // Settings.inc, then Wallpaper.ini over it. wallHas: the keys Wallpaper.ini itself holds (an empty value there
    // means "default", not "whatever Settings.inc or Loopscape.ini says")
    static Dictionary<string, string> ReadPanel(out HashSet<string> wallHas)
    {
        var panel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try { ReadIni(Path.Combine(Res, "Settings.inc"), panel); } catch { }
        var wall = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try { ReadIni(WallFile, wall); } catch { }
        wallHas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in wall)
            if (IsWallKey(kv.Key)) { panel[kv.Key] = kv.Value; wallHas.Add(kv.Key); }
        return panel;
    }
    static Dictionary<string, string> ReadPanel() { HashSet<string> unused; return ReadPanel(out unused); }

    // Saves wallpaper settings in Wallpaper.ini (made, and moved over first, when it isn't there yet); null when done
    static string SetWallKeys(IDictionary<string, string> values)
    {
        return WithSettingsFiles(delegate
        {
            try
            {
                string err = MigrateWallSettingsLocked();
                if (err != null) return err;
                var lines = new List<string>(File.ReadAllLines(WallFile));
                foreach (var kv in values)
                {
                    if (!IsWallKey(kv.Key)) return "not a wallpaper setting: " + kv.Key;
                    bool done = false;
                    for (int i = 0; i < lines.Count; i++)
                        if (IsKeyLine(lines[i], kv.Key)) { lines[i] = kv.Key + "=" + kv.Value; done = true; }
                    if (!done) lines.Add(kv.Key + "=" + kv.Value);
                }
                WriteWhole(WallFile, string.Join("\r\n", lines.ToArray()) + "\r\n", new UTF8Encoding(false));
                return null;
            }
            catch (Exception e) { return e.Message; }
        });
    }
    static string SetWallKey(string key, string value)
    {
        return SetWallKeys(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { key, value } });
    }

    // The move from Settings.inc, at start and before the first write. Done once (Migrated=1); a key Wallpaper.ini
    // already has (set by the settings window before Loopscape ever ran) is kept. Null when done or nothing to do.
    static string MigrateWallSettings() { return WithSettingsFiles(MigrateWallSettingsLocked); }
    static string MigrateWallSettingsLocked()
    {
        try
        {
            var wall = new List<string>();
            var has = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(WallFile))
            {
                // (read strictly: a file that can't be read now must not be taken for an empty one)
                foreach (string raw in File.ReadAllLines(WallFile))
                {
                    wall.Add(raw);
                    var m = Regex.Match(raw.TrimStart('\uFEFF'), @"^\s*([A-Za-z0-9_]+)\s*=");
                    if (m.Success) has.Add(m.Groups[1].Value);
                }
                if (has.Contains("Migrated")) return null;
            }
            else wall.Add("; Loopscape's wallpaper settings (the settings window and the tray write them)");

            // What was in effect: Settings.inc's values, and where one is empty or missing (it then left the choice to
            // Loopscape.ini, as LoadConfig did) what the tray and the settings window saved into Loopscape.ini (the
            // PanelKeys names), and the wallpaper from its video / rotate keys
            var from = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string inc = Path.Combine(Res, "Settings.inc");
            bool hasInc = File.Exists(inc);
            if (hasInc)
                foreach (string raw in File.ReadAllLines(inc))
                {
                    var m = Regex.Match(raw.TrimStart('\uFEFF'), @"^\s*([A-Za-z0-9_]+)\s*=(.*)$");
                    if (m.Success && IsWallKey(m.Groups[1].Value)) from[m.Groups[1].Value] = m.Groups[2].Value.Trim();
                }
            var ini = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string iniPath = Path.Combine(Dir, "Loopscape.ini");
            if (File.Exists(iniPath)) { File.ReadAllLines(iniPath); ReadIni(iniPath, ini); }
            string v, was;
            foreach (var k in PanelKeys)
                if ((!from.TryGetValue(k[0], out was) || was.Length == 0) && ini.TryGetValue(k[1], out v) && v.Length > 0)
                    from[k[0]] = OnOffKeys.Contains(k[0]) ? (IsTrue(v) ? "1" : "0") : v;
            if ((!from.TryGetValue("WallAlwaysAnimate", out was) || was.Length == 0) && ini.TryGetValue("alwaysAnimate", out v) && v.Length > 0)
                from["WallAlwaysAnimate"] = IsTrue(v) ? "1" : "0";
            if (!from.TryGetValue("WallpaperMode", out was) || was.Length == 0)
            {
                string mode = ModeFromIni(ini, !hasInc);
                if (mode != null) from["WallpaperMode"] = mode;
            }
            foreach (var kv in from)
                if (!has.Contains(kv.Key)) { wall.Add(kv.Key + "=" + kv.Value); has.Add(kv.Key); }
            wall.Add("Migrated=1");
            WriteWhole(WallFile, string.Join("\r\n", wall.ToArray()) + "\r\n", new UTF8Encoding(false));
            Log("wallpaper settings: " + from.Count + " moved to Wallpaper.ini");
            return null;
        }
        catch (Exception e) { Log("wallpaper settings: not moved yet: " + e.Message); return e.Message; }
    }

    // The wallpaper Loopscape.ini plays, as a WallpaperMode: "rotate", a style's name, "gradient", or null for a
    // video of the user's own (Loopscape.ini keeps playing it) or nothing to say. On a new install without the
    // widgets (noWidgets, and Loopscape never ran: no status file yet) the first-run Loopscape.ini's gradient counts
    // as the rotation, Loopscape's own default; else the gradient was picked.
    static string ModeFromIni(Dictionary<string, string> ini, bool noWidgets)
    {
        string v;
        if (ini.TryGetValue("rotate", out v) && v.Trim().Length > 0) return "rotate";
        bool fresh = noWidgets && !File.Exists(Path.Combine(State, "wallstatus.txt"));
        if (!ini.TryGetValue("video", out v) || v.Trim().Length == 0) return fresh ? "rotate" : null;
        string video;
        try { video = Path.GetFullPath(Environment.ExpandEnvironmentVariables(v.Trim())); } catch { return null; }
        if (string.Equals(video, Path.GetFullPath(Path.Combine(Dir, "loop.mp4")), StringComparison.OrdinalIgnoreCase)) return fresh ? "rotate" : "gradient";
        string styles = Path.GetFullPath(Path.Combine(Dir, "styles"));
        if (string.Equals(Path.GetDirectoryName(video), styles, StringComparison.OrdinalIgnoreCase))
            return Path.GetFileNameWithoutExtension(video).ToLowerInvariant();
        return null;
    }
}
