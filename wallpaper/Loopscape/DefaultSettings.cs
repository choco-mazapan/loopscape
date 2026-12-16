// Adds the settings a newer Loopscape introduced to the user's own files, keeping every value already there:
//   %USERPROFILE%\Loopscape\Loopscape.ini                         (template: wallpaper\Loopscape.ini)
//   Documents\Rainmeter\Skins\Loopscape\@Resources\Settings.inc   (template: rainmeter\Loopscape\@Resources\Settings.inc)
// Both templates are compiled into Loopscape.exe (build\build.ps1, /resource), so the defaults always match this
// version. A key the user's file lacks is added at the end, with the comment lines just above it in the template;
// keys are never changed or removed. A missing Loopscape.ini is created from its template, and so is a missing
// Settings.inc when the widgets are installed.
// Runs at every start, and on its own with "Loopscape.exe --merge-settings": the installer and sync.ps1 run that
// before they refresh the widgets, so the widgets see the new settings at once.
// Build: build\build.ps1. C# 5 syntax only.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

static partial class Loopscape
{
    // "key=" (not a comment, section or blank line); the key is group 1
    static readonly Regex SettingKey = new Regex(@"^\s*([^;#\[\s][^=]*?)\s*=");

    internal static void MergeDefaultSettings()
    {
        MigrateWallSettings();   // (the wallpaper settings out of Settings.inc, once: WallSettings.cs)
        MergeTemplate("Loopscape.ini", Path.Combine(Dir, "Loopscape.ini"));
        // only where the widgets are installed (their @Resources folder exists)
        if (Directory.Exists(Res)) MergeTemplate("Settings.inc", Path.Combine(Res, "Settings.inc"));
    }

    static string TemplateText(string name)
    {
        using (var s = typeof(Loopscape).Assembly.GetManifestResourceStream(name))
        {
            if (s == null) return null;
            using (var r = new StreamReader(s, new UTF8Encoding(false), true)) return r.ReadToEnd();
        }
    }

    static void MergeTemplate(string template, string path)
    {
        string busy = WithSettingsFiles(delegate { MergeTemplateLocked(template, path); return null; });
        if (busy != null) Log("settings: couldn't update " + path + ": " + busy);
    }
    static void MergeTemplateLocked(string template, string path)
    {
        try
        {
            string tpl = TemplateText(template);
            if (tpl == null) { Log("settings: no " + template + " template in Loopscape.exe"); return; }
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                WriteSettingsFile(path, tpl.Replace("\r\n", "\n").Replace("\n", "\r\n"), false);
                Log("settings: created " + path);
                return;
            }
            bool bom;
            string text = ReadSettingsFile(path, out bom);
            string added = NewKeys(tpl, text);
            if (added == null) return;
            WriteSettingsFile(path, text.TrimEnd('\r', '\n') + "\r\n" + added, bom);
            Log("settings: added new keys to " + path);
        }
        catch (Exception e) { Log("settings: couldn't update " + path + ": " + e.Message); }
    }

    // The template's keys that text lacks, each with the comment lines just above it, as lines ending in CRLF;
    // null when there are none. Keys compare without regard to case, as Loopscape and Rainmeter read them.
    internal static string NewKeys(string template, string text)
    {
        var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in text.Replace("\r\n", "\n").Split('\n'))
        {
            var m = SettingKey.Match(line);
            if (m.Success) have.Add(m.Groups[1].Value);
        }
        var add = new StringBuilder();
        var comments = new List<string>();
        foreach (string line in template.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.TrimStart().StartsWith(";")) { comments.Add(line); continue; }
            var m = SettingKey.Match(line);
            if (m.Success && have.Add(m.Groups[1].Value))
            {
                foreach (string c in comments) add.Append(c).Append("\r\n");
                add.Append(line).Append("\r\n");
            }
            comments.Clear();
        }
        return add.Length > 0 ? add.ToString() : null;
    }

    static string ReadSettingsFile(string path, out bool bom)
    {
        byte[] b = File.ReadAllBytes(path);
        bom = b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;
        return new UTF8Encoding(false).GetString(b, bom ? 3 : 0, b.Length - (bom ? 3 : 0));
    }

    // Written next to the file and swapped in, so Loopscape and the widgets never read half of it
    static void WriteSettingsFile(string path, string text, bool bom)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(bom));
        if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
    }
}
