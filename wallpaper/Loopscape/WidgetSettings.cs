using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

static partial class Loopscape
{
    // ---------------- settings changed in the settings window ----------------
    // The settings window (LoopscapeSettings.exe) sends each change here over the settings pipe (SettingsPipe.cs). We
    // write it (one writer, so two changes can't undo each other) and show it: the wallpaper settings reach the players
    // through the usual reload (Settings.inc and Loopscape.ini are watched); the widgets' settings are passed to the
    // running widgets with Rainmeter bangs, as the old Rainmeter settings window did (its settings.lua apply()).

    // The Settings.inc keys the window may set (Rainmeter variables the widgets and Loopscape read)
    static readonly HashSet<string> PanelSettingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "WallpaperMode", "WallExclude", "WallColors", "WallCustomColors", "AutoPlace",
        "WallRotateMinutes", "WallNight", "WallWeather", "WallOnBattery", "WallPauseCovered", "WallAlwaysAnimate",
        "ClockFormat", "DateFormat", "WeatherUnit", "WeatherLocation", "WeatherCity",
        "SnapEnabled", "SnapRadius", "SnapGrid", "SnapGridSize", "MatchWidths", "SnapBottomMargin", "TopBarBuffer",
        "PanelAlpha", "TextPills", "TextColorMode", "TextBoost", "TextEffect", "WidgetScale", "AnimateWeather",
        "ShowClock", "ShowWiFi", "ShowNowShowing", "ShowSunMoon", "ShowRain", "ShowSystem", "ShowCalendar",
        "WallPlaylist",   // (and WallPlaylist1 ... WallPlaylist20, added below: the playlists themselves)
    };
    static readonly bool PlaylistKeysAdded = AddPlaylistKeys();
    static bool AddPlaylistKeys()
    {
        for (int i = 1; i <= MaxPlaylists; i++) PanelSettingKeys.Add("WallPlaylist" + i);
        return true;
    }
    // The Loopscape.ini keys it may set
    static readonly HashSet<string> IniSettingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "liveStyles", "nextHotkey", "fadeMs", "switchFadeMs", "manualFadeMs", "checkUpdates", "spanMonitors",
        "monitor2", "monitor3", "monitor4", "monitor5", "monitor6", "monitor7", "monitor8", "monitor9",
    };

    // The widgets, in the order the old panel listed them (config name = folder = ini name)
    static readonly string[] WidgetNames = { "Clock", "WiFi", "NowShowing", "SunMoon", "Rain", "System", "Calendar" };

    // A value Settings.inc / Loopscape.ini can hold as one line, and a Rainmeter bang can carry in """quotes"""
    static bool SettingValueOk(string v)
    {
        return v != null && v.Length <= 2000 && v.IndexOf('\r') < 0 && v.IndexOf('\n') < 0 && v.IndexOf("\"\"\"", StringComparison.Ordinal) < 0;
    }

    // Saves one setting from the window; null when done, else why not
    static string SaveWindowSetting(string where, string key, string value)
    {
        value = value.Trim();
        if (!SettingValueOk(value)) return "that value can't be saved";
        if (where == "panel")
        {
            if (!PanelSettingKeys.Contains(key)) return "unknown setting " + key;
            string inc = Path.Combine(Res, "Settings.inc");
            if (IsWallKey(key))
            {
                string err = SetWallKey(key, value);   // (the wallpaper's own file: WallSettings.cs)
                if (err != null) return err;
                Log("settings window: " + key + "=" + value);
            }
            else if (!File.Exists(inc)) return key + " needs the widgets, which aren't installed";
            else
            {
                lock (SettingsFileGate)
                {
                    string err = SetLineChecked(inc, key, value, false);
                    if (err != null) return err;
                    Log("settings window: " + key + "=" + value);
                    try { ApplyWidgetSetting(key, value); } catch (Exception e) { Log("settings window: couldn't tell the widgets: " + e.Message); }
                }
            }
        }
        else if (where == "ini")
        {
            if (!IniSettingKeys.Contains(key)) return "unknown setting " + key;
            string ini = Path.Combine(Dir, "Loopscape.ini");
            if (!File.Exists(ini)) return "no Loopscape.ini";
            string err = SetLineChecked(ini, key, value, true);
            if (err != null) return err;
            Log("settings window: " + key + "=" + value + " (Loopscape.ini)");
        }
        else return "unknown file " + where;
        Wake.Set();
        return null;
    }

    // ---- passing a change to the running widgets (settings.lua apply(), ported) ----

    static string Q3(string v) { return "\"\"\"" + v + "\"\"\""; }   // Rainmeter's quotes for any text
    static string Config(string widget) { return "\"Loopscape\\" + widget + "\""; }

    // Same per-user file the installer uses.
    static string RainmeterIniPath()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rainmeter", "Rainmeter.ini");
    }

    // Widgets that are switched on (Rainmeter.ini Active=<n>, 0 = off): bangs to one that is off only add warnings to
    // Rainmeter's log. If Rainmeter.ini can't be read, every widget counts as on.
    static HashSet<string> RunningWidgets()
    {
        var on = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string section = null;
            foreach (string raw in File.ReadAllLines(RainmeterIniPath()))   // UTF-16 with a byte order mark: ReadAllLines detects it
            {
                string line = raw.Trim();
                if (line.StartsWith("[") && line.EndsWith("]")) { section = line.Substring(1, line.Length - 2); continue; }
                var m = Regex.Match(line, @"^Active\s*=\s*(\d+)", RegexOptions.IgnoreCase);
                if (section != null && m.Success && m.Groups[1].Value != "0") on.Add(section);
            }
        }
        catch
        {
            on.Clear();
            foreach (string w in WidgetNames) on.Add("Loopscape\\" + w);
        }
        return on;
    }

    // Runs a bang in Rainmeter the way Rainmeter.exe "[!Bang]" does, without starting a process for each one:
    // WM_COPYDATA to Rainmeter's message window, with the bang as text and dwData 1. Rainmeter queues the bang and
    // answers at once. False if Rainmeter isn't running.
    [StructLayout(LayoutKind.Sequential)] struct COPYDATASTRUCT { public IntPtr dwData; public int cbData; public IntPtr lpData; }
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeout")]
    static extern IntPtr SendCopyDataTimeout(IntPtr h, uint m, IntPtr w, ref COPYDATASTRUCT l, uint f, uint t, out IntPtr r);
    internal static bool RainmeterBang(string bang)
    {
        IntPtr rm = FindWindow("DummyRainWClass", null);
        if (rm == IntPtr.Zero) return false;
        IntPtr text = Marshal.StringToHGlobalUni(bang);
        try
        {
            var data = new COPYDATASTRUCT();
            data.dwData = (IntPtr)1;
            data.cbData = (bang.Length + 1) * 2;
            data.lpData = text;
            IntPtr result;
            const uint WM_COPYDATA = 0x004A, SMTO_ABORTIFHUNG = 0x2;
            if (SendCopyDataTimeout(rm, WM_COPYDATA, IntPtr.Zero, ref data, SMTO_ABORTIFHUNG, 1000, out result) == IntPtr.Zero)
                Log("Rainmeter didn't answer a bang in time (busy or hung)");
            return true;
        }
        finally { Marshal.FreeHGlobal(text); }
    }

    static void AppendWidgetVisibility(StringBuilder b, string widget, bool show, bool isOn)
    {
        if (show) b.Append("[!ActivateConfig " + Config(widget) + " \"" + widget + ".ini\"]");
        else
        {
            // Tell the others first: Rainmeter drops the widget from its list before its fade-out finishes.
            if (isOn) b.Append("[!CommandMeasure MeasureSnap \"Closing()\" " + Config(widget) + "]");
            b.Append("[!DeactivateConfig " + Config(widget) + "]");
        }
    }

    static void ApplyWidgetSetting(string key, string value)
    {
        // Loopscape's own: it watches Settings.inc
        if (key.StartsWith("Wall", StringComparison.OrdinalIgnoreCase) || key.Equals("TextColorMode", StringComparison.OrdinalIgnoreCase)) return;
        var on = RunningWidgets();
        Func<string, bool> isOn = w => on.Contains("Loopscape\\" + w);
        var b = new StringBuilder();
        if (key.StartsWith("Show", StringComparison.OrdinalIgnoreCase))
        {
            string w = Array.Find(WidgetNames, n => string.Equals("Show" + n, key, StringComparison.OrdinalIgnoreCase));
            if (w == null) return;
            bool show = value == "1";
            AppendWidgetVisibility(b, w, show, isOn(w));
            if (!RainmeterBang(b.ToString()))
            {
                // Rainmeter isn't running: it starts the widgets that Rainmeter.ini marks active, so mark it there
                string path = RainmeterIniPath();
                if (File.Exists(path) && !WritePrivateProfileString("Loopscape\\" + w, "Active", show ? "1" : "0", path))
                    Log("couldn't save " + key + " in Rainmeter.ini");
            }
            return;
        }
        if (key.Equals("WidgetScale", StringComparison.OrdinalIgnoreCase))
        {
            // the widgets work their sizes out when they load (Scale.inc); each keeps its snap spot
            foreach (string w in WidgetNames) if (isOn(w)) b.Append("[!Refresh " + Config(w) + "]");
            if (b.Length > 0) RainmeterBang(b.ToString());
            return;
        }
        // Everything else is a variable the widgets use with DynamicVariables: set it and redraw (twice: their panel
        // and pills come before the text they wrap)
        if (key.Equals("DateFormat", StringComparison.OrdinalIgnoreCase) && isOn("Clock"))
            b.Append("[!SetOption MeasureDate Format " + Q3(value) + " " + Config("Clock") + "][!UpdateMeasure MeasureDate " + Config("Clock") + "]");
        foreach (string w in WidgetNames)
        {
            if (!isOn(w)) continue;
            string c = Config(w);
            b.Append("[!SetVariable " + key + " " + Q3(value) + " " + c + "]");
            b.Append("[!UpdateMeasure MeasureNaturalWidth " + c + "][!UpdateMeter * " + c + "][!UpdateMeter * " + c + "]");
            if (w == "Clock") b.Append("[!UpdateMeter Pill_MeterAmPm " + c + "]");
            b.Append("[!Redraw " + c + "]");
        }
        if (key.Equals("AnimateWeather", StringComparison.OrdinalIgnoreCase) && isOn("Clock"))
            b.Append("[!CommandMeasure MeasureWeather \"Animate()\" " + Config("Clock") + "]");
        if (key.Equals("SnapBottomMargin", StringComparison.OrdinalIgnoreCase) || key.Equals("TopBarBuffer", StringComparison.OrdinalIgnoreCase))
            foreach (string w in WidgetNames) if (isOn(w)) b.Append("[!CommandMeasure MeasureSnap \"Resnap()\" " + Config(w) + "]");
        if (key.StartsWith("Weather", StringComparison.OrdinalIgnoreCase))
        {
            // fetch again for the new unit / place (a unit change reuses WeatherFetch's cache)
            if (isOn("Clock")) b.Append("[!UpdateMeasure MeasureWeatherRun " + Config("Clock") + "][!CommandMeasure MeasureWeatherRun Run " + Config("Clock") + "]");
            if (isOn("SunMoon")) b.Append("[!UpdateMeasure MeasureSunRun " + Config("SunMoon") + "][!CommandMeasure MeasureSunRun Run " + Config("SunMoon") + "]");
            if (isOn("Rain")) b.Append("[!UpdateMeasure MeasureRainRun " + Config("Rain") + "][!CommandMeasure MeasureRainRun Run " + Config("Rain") + "]");
        }
        if (key.Equals("ClockFormat", StringComparison.OrdinalIgnoreCase))
        {
            if (isOn("SunMoon")) b.Append("[!UpdateMeasure MeasureSunMoon " + Config("SunMoon") + "]");
            if (isOn("Rain")) b.Append("[!UpdateMeasure MeasureRain " + Config("Rain") + "]");
        }
        if (b.Length > 0) RainmeterBang(b.ToString());
    }

    // After a profile is loaded (Settings.inc rewritten as a whole): switch widgets on or off to match, and refresh
    // the ones that stay on so they read everything again
    static void ApplyWidgetProfile(Dictionary<string, string> before, Dictionary<string, string> after)
    {
        var on = RunningWidgets();
        var b = new StringBuilder();
        foreach (string w in WidgetNames)
        {
            string was, now;
            bool wasOn = before.TryGetValue("Show" + w, out was) ? was != "0" : on.Contains("Loopscape\\" + w);
            bool nowOn = after.TryGetValue("Show" + w, out now) ? now != "0" : wasOn;
            if (nowOn != wasOn) ApplyWidgetSetting("Show" + w, nowOn ? "1" : "0");
            else if (nowOn && on.Contains("Loopscape\\" + w)) b.Append("[!Refresh " + Config(w) + "]");
        }
        if (b.Length > 0) RainmeterBang(b.ToString());
    }
    // ---- profiles: the widget settings saved under a name (@Resources\Profile<1-3>.ini), as the old panel kept them ----
    // [Profile] Name, Saved; [Settings] every Settings.inc value; [Views] each widget's view (from its layout file).

    static string ProfilePath(int i) { return Path.Combine(Res, "Profile" + i + ".ini"); }
    static string LayoutPath(string widget) { return Path.Combine(Res, "Layout", widget + ".inc"); }

    // Settings the old panel saved with a default when Settings.inc (from an older version) lacked them, so loading the
    // profile later puts them back
    static readonly string[][] ProfileDefaults = {
        new[] { "TopBarBuffer", "0" }, new[] { "AnimateWeather", "0" }, new[] { "WidgetScale", "0" },
        new[] { "TextColorMode", "off" }, new[] { "DateFormat", "%a, %#d %B" } };

    // { section -> { key -> value } } of a plain ini file
    static Dictionary<string, Dictionary<string, string>> ReadSections(string path)
    {
        var t = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> sec = null;
        foreach (string raw in File.ReadAllLines(path))
        {
            string line = raw.TrimStart('﻿').Trim();
            if (line.StartsWith("[") && line.EndsWith("]"))
            {
                string name = line.Substring(1, line.Length - 2);
                if (!t.TryGetValue(name, out sec)) t[name] = sec = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                continue;
            }
            if (sec == null || line.StartsWith(";")) continue;
            int eq = line.IndexOf('=');
            if (eq > 0) sec[line.Substring(0, eq).Trim()] = line.Substring(eq + 1);
        }
        return t;
    }

    static string WidgetView(string widget)
    {
        foreach (string path in new[] { LayoutPath(widget), Path.Combine(Path.GetDirectoryName(Res), widget, widget + ".ini") })
        {
            try
            {
                Dictionary<string, string> v;
                string view;
                if (File.Exists(path) && ReadSections(path).TryGetValue("Variables", out v) && v.TryGetValue("View", out view) && view.Trim().Length > 0)
                    return view.Trim();
            }
            catch { }
        }
        return null;
    }

    static string SaveProfile(int i, string name)
    {
        name = CleanProfileName(name);
        if (name.Length == 0) return "the name is empty";
        lock (SettingsFileGate)
        {
            try
            {
                var inc = ReadPanel();   // (widget and wallpaper settings both: WallSettings.cs)
                foreach (var d in ProfileDefaults) if (!inc.ContainsKey(d[0])) inc[d[0]] = d[1];
                if (!inc.ContainsKey("WallAlwaysAnimate")) inc["WallAlwaysAnimate"] = GetBool("alwaysAnimate", false) ? "1" : "0";
                var keys = new List<string>(inc.Keys);
                keys.Sort(StringComparer.Ordinal);
                var sb = new StringBuilder();
                sb.Append("; Loopscape widget profile (Loopscape settings > Profiles). Load it from there.\n[Profile]\n");
                sb.Append("Name=" + name + "\nSaved=" + DateTime.Now.ToString((inc.ContainsKey("ClockFormat") ? inc["ClockFormat"] : "") == "12" ? "d MMM, h:mm tt" : "d MMM, HH:mm", CultureInfo.InvariantCulture) + "\n\n[Settings]\n");
                foreach (string k in keys) sb.Append(k + "=" + inc[k] + "\n");
                sb.Append("\n[Views]\n");
                foreach (string w in WidgetNames) { string v = WidgetView(w); if (v != null) sb.Append(w + "=" + v + "\n"); }
                WriteWhole(ProfilePath(i), sb.ToString(), new UTF8Encoding(false));
                Log("settings window: saved profile " + i + " (" + name + ")");
                return null;
            }
            catch (Exception e) { return e.Message; }
        }
    }

    static string CleanProfileName(string name)
    {
        name = Regex.Replace(name ?? "", @"[^\p{L}\p{N} ,.'\-]", "");
        name = Regex.Replace(name, @"\s+", " ").Trim();
        return name.Length > 32 ? name.Substring(0, 32).Trim() : name;
    }

    static string LoadProfile(int i)
    {
        string path = ProfilePath(i), incPath = Path.Combine(Res, "Settings.inc");
        if (!File.Exists(path)) return "that profile is empty";
        Dictionary<string, Dictionary<string, string>> p;
        try { p = ReadSections(path); } catch (Exception e) { return e.Message; }
        Dictionary<string, string> settings, views;
        if (!p.TryGetValue("Settings", out settings)) return "that profile has no settings";
        if (!p.TryGetValue("Views", out views)) views = new Dictionary<string, string>();
        var before = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // its wallpaper settings into Wallpaper.ini (WallSettings.cs; only those it has: an older profile without
        // playlists keeps the ones there are), the rest into Settings.inc
        var wallPart = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in settings) if (IsWallKey(kv.Key) && SettingValueOk(kv.Value)) wallPart[kv.Key] = kv.Value;
        if (wallPart.Count > 0)
        {
            string werr = SetWallKeys(wallPart);
            if (werr != null) return "the wallpaper settings weren't loaded: " + werr;
        }
        foreach (string k in wallPart.Keys) settings.Remove(k);
        lock (SettingsFileGate)
        {
            try
            {
                ReadIni(incPath, before);
                // the values replaced in place (keeping Settings.inc's comments and order), new keys at the end. Only
                // plain one-line keys: a profile file is the user's, and could have been edited
                var lines = new List<string>(File.ReadAllLines(incPath));
                var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int n = 0; n < lines.Count; n++)
                {
                    var m = Regex.Match(lines[n].TrimStart('﻿'), @"^([A-Za-z0-9_]+)=");
                    string v;
                    if (m.Success && settings.TryGetValue(m.Groups[1].Value, out v) && SettingValueOk(v)) { lines[n] = m.Groups[1].Value + "=" + v; done.Add(m.Groups[1].Value); }
                }
                while (lines.Count > 0 && lines[lines.Count - 1].Length == 0) lines.RemoveAt(lines.Count - 1);
                foreach (var kv in settings)
                    if (!done.Contains(kv.Key) && Regex.IsMatch(kv.Key, "^[A-Za-z0-9_]{1,60}$") && SettingValueOk(kv.Value)) lines.Add(kv.Key + "=" + kv.Value);
                WriteWhole(incPath, string.Join("\r\n", lines.ToArray()) + "\r\n", new UTF8Encoding(false));
            }
            catch (Exception e) { return e.Message; }
        }
        // each widget's view, in its layout file (where snap.lua keeps it), for the widgets this profile names
        foreach (var kv in views)
        {
            string w = Array.Find(WidgetNames, n => string.Equals(n, kv.Key, StringComparison.OrdinalIgnoreCase));
            if (w == null || !Regex.IsMatch(kv.Value.Trim(), "^[0-9]{1,2}$")) continue;
            try
            {
                Directory.CreateDirectory(Path.Combine(Res, "Layout"));
                WritePrivateProfileString("Variables", "View", kv.Value.Trim(), LayoutPath(w));
            }
            catch { }
        }
        Log("settings window: loaded profile " + i);
        var after = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try { ReadIni(incPath, after); } catch { }
        ApplyWidgetProfile(before, after);
        Wake.Set();
        return null;
    }

    static string RenameProfile(int i, string name)
    {
        name = CleanProfileName(name);
        if (name.Length == 0) return "the name is empty";
        string path = ProfilePath(i);
        lock (SettingsFileGate)
        {
            try
            {
                if (!File.Exists(path)) return "that profile is empty";
                string text = File.ReadAllText(path);
                text = new Regex(@"(^|\n)Name=[^\r\n]*").Replace(text, m => m.Groups[1].Value + "Name=" + name, 1);
                WriteWhole(path, text, new UTF8Encoding(false));
                return null;
            }
            catch (Exception e) { return e.Message; }
        }
    }

    static string DeleteProfile(int i)
    {
        try { File.Delete(ProfilePath(i)); Log("settings window: deleted profile " + i); return null; }
        catch (Exception e) { return e.Message; }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool WritePrivateProfileString(string section, string key, string value, string path);
}
