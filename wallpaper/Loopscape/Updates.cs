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
    // ---------------- Update ----------------
    // "Update Loopscape" (tray menu, Settings panel > Look, or "update" in wallcmd.txt). Runs only when asked: nothing
    // checks for updates in the background.
    // A copy installed with the setup program gets the update window in InstallerUpdate.cs, which downloads, checks and
    // runs the newest installer. Any other copy (one built from a clone with sync.ps1, or copied by hand) can't update
    // itself: it says so and offers the Releases page, which has the installer. A clone is updated with git pull and
    // .\sync.ps1.
    const string ReleasesUrl = "https://github.com/choco-mazapan/loopscape/releases/latest";

    // Which build this Loopscape.exe is (build\build.ps1 compiles it in): the release tag ("v1.2.0") for a release,
    // otherwise git describe ("v1.1.0-14-g2c5102c", "-dirty" with uncommitted changes). "unknown" for a build made
    // some other way.
    static string buildId;
    internal static string BuildId()
    {
        if (buildId != null) return buildId;
        string id = null;
        try
        {
            using (var s = typeof(Loopscape).Assembly.GetManifestResourceStream("BuildId.txt"))
                if (s != null) using (var r = new StreamReader(s)) id = r.ReadToEnd().Trim();
        }
        catch { }
        return buildId = string.IsNullOrEmpty(id) ? "unknown" : id;
    }
    // True when this exe is the release the setup program installed: a dev build copied over it by sync.ps1 has
    // another build ID, though Settings > Apps still lists the installed version
    internal static bool IsReleaseBuildOf(Version installed)
    {
        Version v = ParseVersion(BuildId());
        return v != null && installed != null && CompareVersions(v, installed) == 0;
    }

    // What the last Update Loopscape found (%LOCALAPPDATA%\Loopscape\updatestatus.txt, written by InstallerUpdate.cs).
    // It describes the copy installed on this PC, so it's shown until the next Update Loopscape. null when there's no
    // file or it can't be read.
    internal class UpdateInfo
    {
        public bool UpToDate;
        public string Version = "", Latest = "", CheckedText = "";
    }
    static UpdateInfo UpdateStatus()
    {
        try
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            ReadIni(Path.Combine(State, "updatestatus.txt"), d);
            string st, v;
            if (!d.TryGetValue("state", out st) || (st != "uptodate" && st != "available")) return null;
            var info = new UpdateInfo();
            info.UpToDate = st == "uptodate";
            if (d.TryGetValue("version", out v)) info.Version = v;
            if (d.TryGetValue("latest", out v)) info.Latest = v;
            // available: names the new release
            if (!info.UpToDate && info.Latest.Length == 0) return null;
            DateTime when;
            if (d.TryGetValue("checked", out v) && DateTime.TryParseExact(v, "yyyy-MM-dd HH:mm",
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out when))
            {
                string time = when.ToString("t");
                info.CheckedText = when.Date == DateTime.Today ? "today at " + time
                                 : when.Date == DateTime.Today.AddDays(-1) ? "yesterday at " + time
                                 : "on " + when.ToString("d MMM") + (when.Year != DateTime.Today.Year ? when.ToString(" yyyy") : "");
            }
            else info.CheckedText = "earlier";
            return info;
        }
        catch { return null; }
    }
    static void StartUpdate(string from)
    {
        try
        {
            Version installedVer = InstalledVersion();
            if (installedVer != null)
            {
                Log(from + ": update: installed copy " + installedVer + ", checking the releases");
                ShowInstallerUpdate(installedVer);
                return;
            }
            Log(from + ": update: not installed by the setup program");
            var answer = System.Windows.Forms.MessageBox.Show(
                "This copy of Loopscape wasn't installed with the setup program, so it can't update itself.\n\n" +
                "If you built it from a clone of the source code, run git pull and then .\\sync.ps1 in that folder. " +
                "Otherwise, install the newest release: its setup program keeps your settings, widgets and styles.\n\n" +
                "Open the Releases page?",
                "Update Loopscape", System.Windows.Forms.MessageBoxButtons.YesNo, System.Windows.Forms.MessageBoxIcon.Information);
            if (answer == System.Windows.Forms.DialogResult.Yes)
                using (Process.Start(new ProcessStartInfo(ReleasesUrl) { UseShellExecute = true })) { }
        }
        catch (Exception e) { Log(from + ": update: " + e.Message); }
    }

    // Is the Settings panel open? (Rainmeter.ini: [Loopscape\Settings] Active=1)
    static bool SettingsPanelOpen()
    {
        try
        {
            string f = RainmeterIniPath();
            bool inSection = false;
            foreach (string raw in File.ReadAllLines(f))
            {
                string l = raw.Trim();
                if (l.StartsWith("[")) inSection = l.Equals(@"[Loopscape\Settings]", StringComparison.OrdinalIgnoreCase);
                else if (inSection && l.StartsWith("Active=", StringComparison.OrdinalIgnoreCase)) return l.Substring(7).Trim() != "0";
            }
        }
        catch { }
        return false;
    }
    // Same as a tile in the Settings panel: the choice goes into Settings.inc (WallpaperMode), which Loopscape watches and
    // which the panel shows. Without the widgets installed it goes into Loopscape.ini instead.
    static void PickStyle(string name)
    {
        ThreadPool.QueueUserWorkItem(delegate { PickStyleNow(name); });   // keep the menu thread free
    }
    static void PickStyleNow(string name)
    {
        Log("tray: style " + name);
        string inc = Path.Combine(Res, "Settings.inc");
        if (File.Exists(inc)) SetLine(inc, "WallpaperMode", name, false);
        else
        {
            string err = SaveWallpaperModeInIni(name);
            if (err != null) Log("tray: couldn't save wallpaper: " + err);
        }
        // an open panel shows the new pick after a refresh
        string rm = RainmeterExe();
        if (rm != null && SettingsPanelOpen())
            try { Process.Start(rm, "!Refresh \"Loopscape\\Settings\""); } catch { }
    }

    // Without Settings.inc, the tray and settings window both pick a wallpaper through the video and rotation keys.
    static string SaveWallpaperModeInIni(string name)
    {
        string ini = Path.Combine(Dir, "Loopscape.ini");
        lock (SettingsFileGate)
        {
            if (name == "rotate")
            {
                string darkError = SetLineChecked(ini, "rotateDark", string.Join(",", KnownStyles(true).ToArray()), true);
                if (darkError != null) return darkError;
                return SetLineChecked(ini, "rotate", string.Join(",", KnownStyles(false).ToArray()), true);
            }
            string video = name == "gradient" ? Path.Combine(Dir, "loop.mp4") : Path.Combine(Dir, "styles", name + ".mp4");
            string err = SetLineChecked(ini, "video", video, true);
            return err ?? SetLineChecked(ini, "rotate", "", true);
        }
    }
}
