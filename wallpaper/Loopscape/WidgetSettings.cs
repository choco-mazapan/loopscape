using System;
using System.Linq;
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
        return SaveWindowSettings(where, new[] { new KeyValuePair<string, string>(key, value) });
    }

    // Saves settings from the window that belong together, in one write of one file (the pipe's setmany: a color
    // and its custom colors, a playlist and the wallpaper mode, a city and where the weather is for). Settings that
    // live in different files are refused, not split. Null when done, else why not.
    static string SaveWindowSettings(string where, IList<KeyValuePair<string, string>> pairs)
    {
        if (pairs.Count == 0) return "nothing to save";
        var values = new List<KeyValuePair<string, string>>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in pairs)
        {
            string v = kv.Value.Trim();
            if (!SettingValueOk(v)) return "that value can't be saved";
            if (!seen.Add(kv.Key)) return kv.Key + " given twice";
            if (where == "panel" ? !PanelSettingKeys.Contains(kv.Key) : where == "ini" ? !IniSettingKeys.Contains(kv.Key) : true)
                return where == "panel" || where == "ini" ? "unknown setting " + kv.Key : "unknown file " + where;
            values.Add(new KeyValuePair<string, string>(kv.Key, v));
        }
        string said = string.Join(", ", values.Select(kv => kv.Key + "=" + kv.Value).ToArray());
        if (where == "panel")
        {
            int wall = values.Count(kv => IsWallKey(kv.Key));
            if (wall > 0 && wall < values.Count) return "those settings are kept in different files";
            string inc = Path.Combine(Res, "Settings.inc");
            if (wall > 0)
            {
                var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in values) d[kv.Key] = kv.Value;
                string err = SetWallKeys(d);   // (the wallpaper's own file: WallSettings.cs)
                if (err != null) return err;
                Log("settings window: " + said);
            }
            else if (!File.Exists(inc)) return values[0].Key + " needs the widgets, which aren't installed";
            else
            {
                // (one change told to the widgets at a time, in the order saved; the files' lock is let go first)
                lock (WidgetApplyGate)
                {
                    string err = SetLinesChecked(inc, values, false);
                    if (err != null) return err;
                    Log("settings window: " + said);
                    foreach (var kv in values)
                        try { ApplyWidgetSetting(kv.Key, kv.Value); } catch (Exception e) { Log("settings window: couldn't tell the widgets: " + e.Message); }
                }
            }
        }
        else
        {
            string ini = Path.Combine(Dir, "Loopscape.ini");
            if (!File.Exists(ini)) return "no Loopscape.ini";
            string err = SetLinesChecked(ini, values, true);
            if (err != null) return err;
            Log("settings window: " + said + " (Loopscape.ini)");
        }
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
    // [Profile] Name, Saved; [Settings] every Settings.inc value; [Views] each widget's view (from its layout file);
    // [Layout] each widget's place, size and what it's stacked on (Clock.SnapPlace=...; snap.lua's saveLayout keys,
    // empty ones too: not stacked on anything is kept as such). A profile without [Layout] (saved before) leaves
    // the widgets where they are.

    // what a layout value may hold (snap.lua: savePlace, the size saved, attach peer|rel)
    static readonly Dictionary<string, Regex> LayoutValueRx = new Dictionary<string, Regex>(StringComparer.OrdinalIgnoreCase) {
        { "SnapPlace", new Regex(@"^(spot:[A-Za-z]{2}|free:[LCR],-?[0-9]{1,6},[TMB],-?[0-9]{1,6})?$") },
        { "SnapSize", new Regex(@"^([0-9]{1,5},[0-9]{1,5})?$") },
        { "SnapAttach", new Regex(@"^(Loopscape\\[A-Za-z]{1,20}\|(above|below|leftT|leftB|rightT|rightB))?$") },
    };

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

    static readonly object WidgetApplyGate = new object();

    static string SaveProfile(int i, string name)
    {
        name = CleanProfileName(name);
        if (name.Length == 0) return "the name is empty";
        return WithSettingsFiles(delegate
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
                sb.Append("\n[Layout]\n");
                foreach (string w in WidgetNames)
                {
                    Dictionary<string, string> lv;
                    try { if (!File.Exists(LayoutPath(w)) || !ReadSections(LayoutPath(w)).TryGetValue("Variables", out lv)) continue; }
                    catch { continue; }
                    // (a key not there is saved empty: not stacked on anything is kept as such)
                    foreach (var rx in LayoutValueRx)
                    {
                        string v;
                        if (!lv.TryGetValue(rx.Key, out v)) v = "";
                        if (rx.Value.IsMatch(v.Trim())) sb.Append(w + "." + rx.Key + "=" + v.Trim() + "\n");
                    }
                }
                WriteWhole(ProfilePath(i), sb.ToString(), new UTF8Encoding(false));
                Log("settings window: saved profile " + i + " (" + name + ")");
                return null;
            }
            catch (Exception e) { return e.Message; }
        });
    }

    static string CleanProfileName(string name)
    {
        name = Regex.Replace(name ?? "", @"[^\p{L}\p{N} ,.'\-]", "");
        name = Regex.Replace(name, @"\s+", " ").Trim();
        return name.Length > 32 ? name.Substring(0, 32).Trim() : name;
    }

    // (the whole load one change to the widgets: no other widget setting is saved or told to them in between)
    static string LoadProfile(int i)
    {
        lock (WidgetApplyGate) return LoadProfileGated(i);
    }
    static string LoadProfileGated(int i)
    {
        string path = ProfilePath(i), incPath = Path.Combine(Res, "Settings.inc");
        if (!File.Exists(path)) return "that profile is empty";
        Dictionary<string, Dictionary<string, string>> p;
        try { p = ReadSections(path); } catch (Exception e) { return e.Message; }
        Dictionary<string, string> settings, views, layout;
        if (!p.TryGetValue("Settings", out settings)) return "that profile has no settings";
        if (!p.TryGetValue("Views", out views)) views = new Dictionary<string, string>();
        if (!p.TryGetValue("Layout", out layout)) layout = null;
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
        string incErr = WithSettingsFiles(delegate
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
            return null;
        });
        if (incErr != null) return incErr;
        // each widget's view, place, size and what it's stacked on, in its layout file (where snap.lua keeps them),
        // for the widgets this profile names. ProfileStyle: the wallpaper playing now, which the widgets don't arrange
        // themselves for (Arrange widgets per wallpaper): the profile's places stay until the wallpaper changes.
        string playingNow = "";
        try { playingNow = (File.ReadAllLines(Path.Combine(State, "wallstyle.txt")).FirstOrDefault() ?? "").Trim(); } catch { }
        if (!Regex.IsMatch(playingNow, "^[a-z0-9][a-z0-9-]{0,40}$")) playingNow = "";
        var failed = new List<string>();
        string layoutErr = WithSettingsFiles(delegate
        {
            foreach (string w in WidgetNames)
            {
                var vals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                string v;
                foreach (var kv in views)
                    if (string.Equals(kv.Key, w, StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(kv.Value.Trim(), "^[0-9]{1,2}$")) vals["View"] = kv.Value.Trim();
                if (layout != null)
                {
                    foreach (var rx in LayoutValueRx)
                        if (layout.TryGetValue(w + "." + rx.Key, out v) && rx.Value.IsMatch(v.Trim())) vals[rx.Key] = v.Trim();
                    // (never stacked on itself)
                    if (vals.TryGetValue("SnapAttach", out v) && v.StartsWith("Loopscape\\" + w + "|", StringComparison.OrdinalIgnoreCase)) vals["SnapAttach"] = "";
                    if (vals.ContainsKey("SnapPlace") || vals.ContainsKey("SnapAttach")) vals["ProfileStyle"] = playingNow;
                }
                if (vals.Count == 0) continue;
                try
                {
                    Directory.CreateDirectory(Path.Combine(Res, "Layout"));
                    foreach (var kv in vals)
                        if (!WritePrivateProfileString("Variables", kv.Key, kv.Value, LayoutPath(w))) { failed.Add(w); break; }
                }
                catch { failed.Add(w); }
            }
            return null;
        });
        if (layoutErr != null) failed.Add("the widgets (" + layoutErr + ")");
        if (failed.Count > 0) Log("settings window: profile " + i + ": couldn't place " + string.Join(", ", failed.ToArray()));
        Log("settings window: loaded profile " + i);
        var after = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try { ReadIni(incPath, after); } catch { }
        ApplyWidgetProfile(before, after);
        Wake.Set();
        return failed.Count == 0 ? null : "loaded, but couldn't place " + string.Join(", ", failed.ToArray());
    }

    static string RenameProfile(int i, string name)
    {
        name = CleanProfileName(name);
        if (name.Length == 0) return "the name is empty";
        string path = ProfilePath(i);
        return WithSettingsFiles(delegate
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
        });
    }

    static string DeleteProfile(int i)
    {
        return WithSettingsFiles(delegate
        {
            try { File.Delete(ProfilePath(i)); Log("settings window: deleted profile " + i); return null; }
            catch (Exception e) { return e.Message; }
        });
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool WritePrivateProfileString(string section, string key, string value, string path);
}
