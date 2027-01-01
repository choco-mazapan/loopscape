// Update Loopscape for a copy installed with the setup program (Loopscape-Setup-<version>.exe). Other copies can't
// update themselves (see StartUpdate in Updates.cs); a clone is updated with git pull and sync.ps1.
// Runs when asked (tray menu, Settings > About). In the background only with checkUpdates=true in Loopscape.ini, which
// is off unless you turn it on (AutoUpdateCheck below): that only asks which version is newest. Update opens a window
// that:
//   1. asks the GitHub API for this project's releases and picks the newest published one tagged v<version> that has
//      an installer and SHA256SUMS.txt. Drafts and pre-releases are skipped: the release workflow makes a draft, and
//      a release reaches this PC only after someone looked at it and published it by hand. The installer is
//      Loopscape-Update-<version>.exe when the release has it (the program and widgets without the videos, a much
//      smaller download), otherwise the full Loopscape-Setup-<version>.exe
//   2. compares it with the installed version (DisplayVersion in the setup program's Settings > Apps entry)
//   3. after you press Update, downloads the installer into %LOCALAPPDATA%\Loopscape\updates and checks it: the
//      size GitHub lists, the SHA-256 in the release's SHA256SUMS.txt, and the product name and version the
//      installer carries. Anything that doesn't match is deleted and nothing is installed
//   4. runs the installer with /SILENT, which shows only its progress bar, keeps Loopscape.ini, Settings.inc, the
//      styles and Start with Windows as they are, quits Loopscape and starts the new one
// The next start notices the finished update (FinishInstallerUpdate) and says so from the tray icon.
// The result goes into %LOCALAPPDATA%\Loopscape\updatestatus.txt, for the tray menu and the panel.
// Build: build\build.ps1. C# 5 syntax only.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

static partial class Loopscape
{
    const string ReleasesApi = "https://api.github.com/repos/choco-mazapan/loopscape/releases?per_page=100";
    // every download must come from this project's releases (GitHub then redirects to its file storage)
    const string DownloadPrefix = "https://github.com/choco-mazapan/loopscape/releases/download/";
    // the setup program's Settings > Apps entry: AppId in installer\Loopscape.iss plus "_is1"; per-user (HKCU)
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{6B3E2F1C-8A4D-4E57-9C1B-2D7F4A9E0C53}_is1";
    const long MaxInstallerBytes = 2L * 1024 * 1024 * 1024;   // a sanity cap, well above the real size (a few hundred MB)

    static string UpdatesDir { get { return Path.Combine(State, "updates"); } }

    // The installed version, when this Loopscape.exe is the copy the setup program installed; null otherwise (a copy
    // built from a clone, or one copied somewhere by hand), which keeps the old behaviour: open the Releases page.
    internal static Version InstalledVersion()
    {
        try
        {
            using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey))
            {
                if (k == null) return null;
                string where = k.GetValue("InstallLocation") as string;
                string ver = k.GetValue("DisplayVersion") as string;
                if (string.IsNullOrEmpty(where) || string.IsNullOrEmpty(ver)) return null;
                string a = Path.GetFullPath(where).TrimEnd('\\'), b = Path.GetFullPath(ExeDir).TrimEnd('\\');
                if (!a.Equals(b, StringComparison.OrdinalIgnoreCase)) return null;
                return ParseVersion(ver);
            }
        }
        catch { return null; }
    }

    // "1.2.0" or "v1.2.0" -> 1.2.0; null for anything else (tags like styles-v1 aren't app releases)
    static Version ParseVersion(string s)
    {
        if (s == null) return null;
        s = s.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
        if (!System.Text.RegularExpressions.Regex.IsMatch(s, @"^\d+(\.\d+){1,3}$")) return null;
        Version v;
        return Version.TryParse(s, out v) ? v : null;
    }
    // 1.2 and 1.2.0 are the same version
    static int CompareVersions(Version a, Version b)
    {
        return new Version(a.Major, a.Minor, Math.Max(a.Build, 0), Math.Max(a.Revision, 0))
            .CompareTo(new Version(b.Major, b.Minor, Math.Max(b.Build, 0), Math.Max(b.Revision, 0)));
    }
    static string Short(Version v) { return v.Revision > 0 ? v.ToString(4) : v.ToString(v.Build >= 0 ? 3 : 2); }

    class Release
    {
        public Version Version;
        public string Tag = "", Notes = "", SetupName = "", SetupUrl = "", SumsUrl = "";
        public long SetupSize;
    }

    // A failure Loopscape describes itself, in words the update window can show. Any other exception's message is
    // only logged: it's written for programmers and can be in any language Windows is set to.
    class UpdateProblem : Exception
    {
        public UpdateProblem(string message) : base(message) { }
    }

    // The release notes as plain text for the update window: the "## Highlights" section, written by hand before a
    // release is published. Without one, the pull requests' titles: release.yml writes a line about downloading the
    // installer, then GitHub's generated notes, "## What's Changed" with one "* <title> by @<user> in <PR URL>" line per
    // pull request, "## New Contributors" and a "**Full Changelog**" link. Notes in any other shape are shown whole,
    // without the Markdown marks.
    static string ReleaseNotesText(string body)
    {
        string[] lines = System.Text.RegularExpressions.Regex.Replace(body ?? "", "<!--.*?-->", "",
            System.Text.RegularExpressions.RegexOptions.Singleline).Replace("\r\n", "\n").Split('\n');
        string highlights = PlainLines(Section(lines, "Highlights"));
        if (highlights.Length > 0) return highlights;

        var changes = new List<string>();
        bool inChanges = false;
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.StartsWith("#")) { inChanges = line.TrimStart('#').Trim() == "What's Changed"; continue; }
            var m = System.Text.RegularExpressions.Regex.Match(line,
                @"^[*-]\s+(.+?)(?:\s+by\s+@[\w.-]+(?:\[bot\])?)?(?:\s+in\s+https?://\S+)?$");
            if (inChanges && m.Success) changes.Add("\u2022 " + PlainMarkdown(m.Groups[1].Value));
        }
        if (changes.Count > 0) return string.Join("\r\n", changes);

        string result = PlainLines(lines);
        return result.Length > 0 ? result : "No release notes.";
    }
    // The lines under a heading, up to the next heading of its level or above; none without that heading
    static List<string> Section(string[] lines, string heading)
    {
        var found = new List<string>();
        int level = 0;   // the heading's number of #s, once it's found
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            int marks = HeadingLevel(line);
            if (level > 0 && marks > 0 && marks <= level) break;
            if (level > 0) found.Add(raw);
            else if (marks > 0 && line.TrimStart('#').Trim().Equals(heading, StringComparison.OrdinalIgnoreCase)) level = marks;
        }
        return found;
    }
    // "## Words" is 2; 0 for a line that isn't a heading, "#95 is fixed" too
    static int HeadingLevel(string line)
    {
        int marks = line.Length - line.TrimStart('#').Length;
        return marks > 0 && marks < line.Length && line[marks] == ' ' ? marks : 0;
    }
    // Markdown lines as plain text: headings as words, lists with bullets
    static string PlainLines(IEnumerable<string> lines)
    {
        var text = new List<string>();
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            // the download instructions from release.yml: the window does the downloading
            if (line.StartsWith("Download **Loopscape-Setup-") || line.StartsWith("**Full Changelog**")) continue;
            if (HeadingLevel(line) > 0) line = line.TrimStart('#').Trim();
            else if (line.StartsWith("* ") || line.StartsWith("- ")) line = "\u2022 " + line.Substring(2);
            if (line.Length > 0 || (text.Count > 0 && text[text.Count - 1].Length > 0)) text.Add(PlainMarkdown(line));
        }
        return string.Join("\r\n", text).Trim();
    }
    // **bold**, __bold__, *italic*, `code` and [text](url) -> their text
    static string PlainMarkdown(string s)
    {
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\[([^\]]+)\]\([^)]*\)", "$1");
        s = s.Replace("**", "").Replace("__", "").Replace("`", "");
        // only a pair of stars around words, so "v*" and "*.mp4" keep theirs
        return System.Text.RegularExpressions.Regex.Replace(s, @"(?<![\w*])\*(\w[^*]*)\*(?![\w*]|\.\w)", "$1");
    }

    static HttpWebRequest NewRequest(string url)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.UserAgent = "Loopscape";
        req.Accept = url.StartsWith("https://api.github.com/") ? "application/vnd.github+json" : "*/*";
        req.Timeout = 30000;
        req.ReadWriteTimeout = 60000;
        return req;
    }
    static string GetText(string url, int maxBytes)
    {
        using (var resp = NewRequest(url).GetResponse())
        using (var s = resp.GetResponseStream())
        using (var ms = new MemoryStream())
        {
            var buf = new byte[16384];
            int n;
            while ((n = s.Read(buf, 0, buf.Length)) > 0)
            {
                ms.Write(buf, 0, n);
                if (ms.Length > maxBytes) throw new UpdateProblem("the answer from GitHub is too large");
            }
            return System.Text.Encoding.UTF8.GetString(ms.ToArray());
        }
    }

    // The newest published release with an installer, or null when there is none
    static Release LatestRelease() { return PickRelease(GetText(ReleasesApi, 4 * 1024 * 1024)); }
    static Release PickRelease(string json)
    {
        var list = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 }.DeserializeObject(json) as object[];
        if (list == null) throw new UpdateProblem("GitHub sent an answer Loopscape doesn't understand");
        Release best = null;
        foreach (object o in list)
        {
            var r = o as Dictionary<string, object>;
            if (r == null || IsTrue(r, "draft") || IsTrue(r, "prerelease")) continue;
            string tag = Str(r, "tag_name");
            Version v = ParseVersion(tag);
            if (v == null || !tag.StartsWith("v")) continue;
            if (best != null && CompareVersions(v, best.Version) <= 0) continue;
            string ver = tag.Substring(1);
            var rel = new Release { Version = v, Tag = tag, Notes = Str(r, "body") };
            var assets = r.ContainsKey("assets") ? r["assets"] as object[] : null;
            if (assets == null) continue;
            // the update installer first, the full one if the release has no update installer
            foreach (string want in new[] { "Loopscape-Update-" + ver + ".exe", "Loopscape-Setup-" + ver + ".exe" })
            {
                foreach (object ao in assets)
                {
                    var a = ao as Dictionary<string, object>;
                    if (a == null || Str(a, "name") != want) continue;
                    string url = Str(a, "browser_download_url");
                    long size = Num(a, "size");
                    if (!url.StartsWith(DownloadPrefix + tag + "/", StringComparison.Ordinal) || size <= 0 || size >= MaxInstallerBytes) continue;
                    rel.SetupName = want; rel.SetupUrl = url; rel.SetupSize = size;
                    break;
                }
                if (rel.SetupUrl.Length > 0) break;
            }
            foreach (object ao in assets)
            {
                var a = ao as Dictionary<string, object>;
                if (a != null && Str(a, "name") == "SHA256SUMS.txt" && Str(a, "browser_download_url").StartsWith(DownloadPrefix + tag + "/", StringComparison.Ordinal))
                    rel.SumsUrl = Str(a, "browser_download_url");
            }
            if (rel.SetupUrl.Length > 0 && rel.SumsUrl.Length > 0) best = rel;
        }
        return best;
    }
    static string Str(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v is string ? (string)v : ""; }
    static bool IsTrue(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v is bool && (bool)v; }
    static long Num(Dictionary<string, object> d, string k)
    {
        object v;
        if (!d.TryGetValue(k, out v) || v == null) return 0;
        try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); } catch { return 0; }
    }

    // The SHA-256 that SHA256SUMS.txt lists for the installer ("<hex>  <file name>" lines)
    static string ExpectedSha256(Release rel)
    {
        foreach (string raw in GetText(rel.SumsUrl, 64 * 1024).Split('\n'))
        {
            var m = System.Text.RegularExpressions.Regex.Match(raw.Trim(), @"^([0-9a-fA-F]{64})\s+\*?(.+)$");
            if (m.Success && m.Groups[2].Value.Trim() == rel.SetupName) return m.Groups[1].Value.ToLowerInvariant();
        }
        throw new UpdateProblem("SHA256SUMS.txt has no checksum for " + rel.SetupName);
    }

    // Saves what was found for the tray menu and the settings window
    static readonly object statusLock = new object();   // (the weekly check and Update Loopscape both write the file)
    static void SaveUpdateStatus(string state, Version here, Version latest)
    {
        lock (statusLock)
        try
        {
            Directory.CreateDirectory(State);
            string f = Path.Combine(State, "updatestatus.txt"), tmp = f + ".tmp";
            File.WriteAllLines(tmp, new[] {
                "state=" + state, "version=" + (here != null ? Short(here) : ""), "latest=" + (latest != null ? Short(latest) : ""),
                "checked=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) });
            if (File.Exists(f)) File.Replace(tmp, f, null); else File.Move(tmp, f);
        }
        catch (Exception e) { Log("update: couldn't save the status: " + e.Message); }
    }

    // At start, after the tray icon is up: an update this program started has finished (or not). Tells the user from
    // the tray icon and deletes the downloaded installer.
    internal static void FinishInstallerUpdate(System.Windows.Forms.NotifyIcon icon)
    {
        try
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            ReadIni(Path.Combine(State, "updatestatus.txt"), d);
            string st, latestText;
            if (d.TryGetValue("state", out st) && st == "installing" && d.TryGetValue("latest", out latestText))
            {
                Version now = InstalledVersion(), latest = ParseVersion(latestText);
                if (now != null && latest != null && CompareVersions(now, latest) >= 0)
                {
                    SaveUpdateStatus("uptodate", now, now);
                    Log("update: now on " + Short(now));
                    if (icon != null) icon.ShowBalloonTip(8000, "Loopscape is updated", "This PC now runs version " + Short(now) + ".", System.Windows.Forms.ToolTipIcon.Info);
                }
                else
                {
                    // the installer was cancelled or failed: the update is still waiting
                    SaveUpdateStatus("available", now, latest);
                    Log("update: the installer didn't finish (this PC: " + (now != null ? Short(now) : "?") + ")");
                }
            }
            if (Directory.Exists(UpdatesDir))
                foreach (string f in Directory.GetFiles(UpdatesDir))
                    try { File.Delete(f); } catch { }
        }
        catch (Exception e) { Log("update: " + e.Message); }
    }

    // ---------------- automatic check (opt-in) ----------------
    // checkUpdates=true in Loopscape.ini (Settings > About > Check for updates every week): at most once a week, a
    // background thread asks GitHub the same question Update Loopscape asks and saves the answer in updatestatus.txt,
    // where the tray menu and Settings show it. A new version is announced once, from the tray icon; clicking the notice
    // opens Update Loopscape. Nothing is downloaded or installed until you press Update there.
    static readonly TimeSpan AutoCheckEvery = TimeSpan.FromDays(7);
    static string AnnouncedFile { get { return Path.Combine(State, "updateannounced.txt"); } }

    internal static void StartAutoUpdateCheck()
    {
        var t = new Thread(delegate ()
        {
            Thread.Sleep(TimeSpan.FromMinutes(2));   // not while the wallpaper and widgets are starting
            while (true)
            {
                try { AutoUpdateCheck(); }
                catch (UpdateProblem e) { Log("update check: " + e.Message); }
                catch (Exception e) { Log("update check failed: " + e.Message); }
                Thread.Sleep(TimeSpan.FromHours(6));   // checkUpdates may have been turned on since; a failed check is tried again then
            }
        });
        t.IsBackground = true;
        t.Priority = ThreadPriority.BelowNormal;
        t.Start();
    }

    static void AutoUpdateCheck()
    {
        if (!GetBool("checkUpdates", false)) return;
        Version here = InstalledVersion();
        if (here == null) return;   // not the copy the setup program installed: there's nothing it could update
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        ReadIni(Path.Combine(State, "updatestatus.txt"), d);
        string st, stamp;
        if (d.TryGetValue("state", out st) && st == "installing") return;   // an update is going on, or just went
        DateTime last;
        if (d.TryGetValue("checked", out stamp) && DateTime.TryParseExact(stamp, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out last) && last <= DateTime.Now && DateTime.Now - last < AutoCheckEvery)
            return;   // checked this week, here or with Update Loopscape
        Release r = LatestRelease();
        bool newer = r != null && CompareVersions(r.Version, here) > 0;
        lock (statusLock)
        {
            // an update may have started while GitHub was asked: its "installing" stays, for the next start to find
            d.Clear();
            ReadIni(Path.Combine(State, "updatestatus.txt"), d);
            if (d.TryGetValue("state", out st) && st == "installing") return;
            SaveUpdateStatus(newer ? "available" : "uptodate", here, newer ? r.Version : here);
        }
        if (!newer) { Log("update check: up to date (" + Short(here) + ")"); return; }
        string v = Short(r.Version);
        Log("update check: version " + v + " is available (this PC: " + Short(here) + ")");
        string told = "";
        try { if (File.Exists(AnnouncedFile)) told = File.ReadAllText(AnnouncedFile).Trim(); } catch { }
        if (told == v) return;   // said once; the tray menu and Settings keep showing it
        if (ShowTrayNotice("Loopscape " + v + " is available", "Click here, or Update Loopscape in the tray menu, to see what's new and install it.", true))
            try { File.WriteAllText(AnnouncedFile, v); } catch { }   // (no tray icon yet: said at the next check)
    }

    // ---------------- window ----------------
    static UpdateWindow updateWindow;   // one at a time; Update Loopscape again brings it to the front
    static readonly object updateWindowGate = new object();

    static void ShowInstallerUpdate(Version here)
    {
        lock (updateWindowGate)
        {
            if (updateWindow != null)
            {
                var w = updateWindow;
                try { w.BeginInvoke(new Action(delegate { w.Activate(); })); } catch { }
                return;
            }
            var t = new Thread(delegate ()
            {
                try
                {
                    var form = new UpdateWindow(here);
                    lock (updateWindowGate) updateWindow = form;
                    System.Windows.Forms.Application.Run(form);
                }
                catch (Exception e) { Log("update window: " + e.Message); }
                finally { lock (updateWindowGate) updateWindow = null; }
            });
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
    }

    class UpdateWindow : System.Windows.Forms.Form
    {
        readonly Version here;
        Release rel;
        readonly System.Windows.Forms.Label title, versions, status;
        readonly System.Windows.Forms.TextBox notes;
        readonly System.Windows.Forms.ProgressBar bar;
        readonly System.Windows.Forms.Button primary, cancel;
        readonly System.Windows.Forms.LinkLabel releasesLink;
        string step = "check";   // check, confirm, download, end
        Action retry;            // what Try again does after a failure; null when there's nothing to retry
        volatile bool cancelled;
        readonly float scale;
        static readonly System.Drawing.Color Dim = System.Drawing.Color.FromArgb(96, 96, 96);
        static readonly System.Drawing.Color Bad = System.Drawing.Color.FromArgb(176, 0, 32);

        // sizes are for 96 DPI and scaled by hand (Loopscape is DPI aware; WinForms' AutoScaleMode isn't used)
        int S(int v) { return (int)Math.Round(v * scale); }

        public UpdateWindow(Version installed)
        {
            here = installed;
            using (var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
            SuspendLayout();
            AutoScaleMode = System.Windows.Forms.AutoScaleMode.None;
            Text = "Update Loopscape";
            Font = new System.Drawing.Font("Segoe UI", 9.75f);
            FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen;
            BackColor = System.Drawing.SystemColors.Window;
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location); } catch { }

            title = AddLabel(20, 16, 480, 30, new System.Drawing.Font("Segoe UI Semibold", 14f));
            versions = AddLabel(22, 50, 476, 22, null);
            versions.ForeColor = Dim;
            notes = new System.Windows.Forms.TextBox();
            notes.SetBounds(S(22), S(80), S(476), S(190));   // the other controls move with the step: see Arrange
            notes.Multiline = true; notes.ReadOnly = true; notes.ScrollBars = System.Windows.Forms.ScrollBars.Vertical;
            notes.BackColor = System.Drawing.SystemColors.Window; notes.Visible = false;
            Controls.Add(notes);
            bar = new System.Windows.Forms.ProgressBar();
            bar.SetBounds(S(22), 0, S(476), S(18));
            bar.MarqueeAnimationSpeed = 30;
            Controls.Add(bar);
            status = AddLabel(22, 0, 476, 40, null);
            primary = AddButton("Update", 290);
            cancel = AddButton("Cancel", 398);
            AcceptButton = primary; CancelButton = cancel;
            primary.Click += delegate
            {
                if (step == "confirm") BeginDownload();
                else if (step == "end" && retry != null) retry();
                else Close();
            };
            cancel.Click += delegate { Close(); };
            releasesLink = new System.Windows.Forms.LinkLabel();
            releasesLink.Text = "Open the releases page";
            releasesLink.AutoSize = true;
            releasesLink.Visible = false;
            releasesLink.LinkClicked += delegate
            {
                try { using (Process.Start(new ProcessStartInfo(ReleasesUrl) { UseShellExecute = true })) { } }
                catch (Exception e) { Log("update window: couldn't open " + ReleasesUrl + ": " + e.Message); }
            };
            Controls.Add(releasesLink);
            FormClosing += delegate { cancelled = true; };
            versions.Text = here != null ? "This PC: " + HereText() : "";
            StartCheck();
            ResumeLayout(false);

            Shown += delegate
            {
                TopMost = true; Activate(); TopMost = false;   // started from the tray: come to the front
                ThreadPool.QueueUserWorkItem(delegate { Check(); });
            };
        }

        // The check, up-to-date and error steps have a line or two to say, so the window is short for them and grows
        // when there are release notes to show. It keeps its centre as its height changes.
        void Arrange(bool withNotes)
        {
            int h = withNotes ? 400 : 200;
            int before = Height;
            ClientSize = new System.Drawing.Size(S(520), S(h));
            if (IsHandleCreated) Top += (before - Height) / 2;
            notes.Visible = withNotes;
            bar.Top = S(withNotes ? 282 : 84);
            status.Top = S(withNotes ? 306 : bar.Visible ? 110 : 84);
            primary.Top = cancel.Top = S(h - 46);
            releasesLink.Location = new System.Drawing.Point(S(22), S(h - 38));
        }

        // Puts the buttons and colors back after End, for the first check and for Try again
        void Reset(string heading)
        {
            retry = null;
            title.Text = heading;
            title.ForeColor = System.Drawing.SystemColors.ControlText;
            status.Text = "";
            status.ForeColor = Dim;
            primary.Text = "Update"; primary.Enabled = false; primary.Visible = true; primary.Left = S(290);
            cancel.Text = "Cancel"; cancel.Enabled = true; cancel.Visible = true;
            releasesLink.Visible = false;
        }

        // "1.1.0", or "1.1.0 (dev build v1.1.0-14-g2c5102c)" when sync.ps1 put a development build over the installed copy
        string HereText()
        {
            return Short(here) + (IsReleaseBuildOf(here) ? "" : " (dev build " + BuildId() + ")");
        }

        void StartCheck()
        {
            step = "check";
            Reset("Checking for updates…");
            bar.Style = System.Windows.Forms.ProgressBarStyle.Marquee; bar.Visible = true;
            Arrange(false);
        }
        System.Windows.Forms.Label AddLabel(int x, int y, int w, int h, System.Drawing.Font f)
        {
            var l = new System.Windows.Forms.Label();
            l.SetBounds(S(x), S(y), S(w), S(h));
            if (f != null) l.Font = f;
            Controls.Add(l);
            return l;
        }
        System.Windows.Forms.Button AddButton(string text, int x)
        {
            var b = new System.Windows.Forms.Button();
            b.Text = text;
            b.SetBounds(S(x), S(354), S(100), S(30));
            b.UseVisualStyleBackColor = true;
            Controls.Add(b);
            return b;
        }
        void OnUi(Action a)
        {
            if (cancelled || IsDisposed) return;
            try { BeginInvoke(a); } catch { }
        }
        // The last step: a heading and a sentence. A failure colors only the heading, and offers Try again (when
        // again) and the releases page, where the installer can be downloaded by hand.
        void End(string heading, string text, bool failed, Action again = null)
        {
            step = "end";
            retry = failed ? again : null;
            title.Text = heading;
            title.ForeColor = failed ? Bad : System.Drawing.SystemColors.ControlText;
            bar.Visible = false;
            status.Text = text;
            status.ForeColor = failed ? System.Drawing.SystemColors.ControlText : Dim;
            Arrange(false);
            releasesLink.Visible = failed;
            if (retry != null)
            {
                primary.Text = "Try again"; primary.Enabled = true; primary.Left = S(290);
                cancel.Text = "Close"; cancel.Enabled = true; cancel.Visible = true;
            }
            else
            {
                primary.Text = "Close"; primary.Enabled = true; primary.Left = cancel.Left;
                cancel.Visible = false;
            }
            primary.Focus();
            Activate();
        }

        // ---- 1. ask GitHub (worker thread) ----
        void Check()
        {
            Release r = null;
            string error = null;
            try { r = LatestRelease(); }
            catch (WebException e)
            {
                var resp = e.Response as HttpWebResponse;
                int code = resp != null ? (int)resp.StatusCode : 0;
                error = code == 403 || code == 429 ? "GitHub limits how often it can be asked. Try again in an hour."
                      : "Couldn't reach GitHub. Check your internet connection and try again.";
                Log("update: " + e.Message);
            }
            catch (Exception e)
            {
                error = e is UpdateProblem ? "Couldn't read the list of releases: " + e.Message + "."
                                           : "GitHub sent a list of releases Loopscape couldn't read. Try again later.";
                Log("update: " + e);
            }
            OnUi(delegate { ShowFound(r, error); });
        }

        // ---- 2. show what's new and wait for Update ----
        void ShowFound(Release r, string error)
        {
            if (error != null) { End("Couldn't check for updates", error, true, StartCheckAgain); return; }
            if (r == null)
            {
                // not "up to date": GitHub answered, but none of its newest releases has an installer this window can use
                Log("update: no release with an installer and SHA256SUMS.txt among the newest 100");
                End("Couldn't find a release", "GitHub lists no published release with an installer Loopscape can check. " +
                    "The releases page may have one to download by hand.", true, StartCheckAgain);
                return;
            }
            if (CompareVersions(r.Version, here) <= 0)
            {
                Log("update: up to date (" + Short(here) + ", latest release " + r.Tag + ", build " + BuildId() + ")");
                SaveUpdateStatus("uptodate", here, here);
                End("Loopscape is up to date", "There's no newer version on GitHub.", false);
                return;
            }
            rel = r;
            Log("update: " + r.Tag + " is available (this PC: " + Short(here) + ")");
            SaveUpdateStatus("available", here, r.Version);
            step = "confirm";
            title.Text = "Loopscape " + Short(r.Version) + " is available";
            versions.Text = "This PC: " + HereText() + "     →     Latest: " + Short(r.Version);
            notes.Text = ReleaseNotesText(r.Notes);
            bar.Visible = false;
            Arrange(true);
            status.Text = "Downloads " + (r.SetupSize / (1024 * 1024)) + " MB. Setup then installs it and restarts Loopscape; your settings, " +
                          "widgets and styles stay as they are.";
            primary.Enabled = true;
            notes.Select(0, 0);   // a TextBox selects all its text when it gets focus; the button should have it
            primary.Focus();
            Activate();
        }

        void StartCheckAgain()
        {
            StartCheck();
            ThreadPool.QueueUserWorkItem(delegate { Check(); });
        }

        // ---- 3. download and check the installer (worker thread), then 4. run it ----
        void BeginDownload()
        {
            step = "download";
            Reset("Downloading Loopscape " + Short(rel.Version) + "…");
            bar.Style = System.Windows.Forms.ProgressBarStyle.Continuous; bar.Value = 0; bar.Visible = true;
            Arrange(true);
            var r = rel;
            ThreadPool.QueueUserWorkItem(delegate { Download(r); });
        }

        void Download(Release r)
        {
            string dest = Path.Combine(UpdatesDir, r.SetupName), part = dest + ".part";
            try
            {
                Directory.CreateDirectory(UpdatesDir);
                string want = ExpectedSha256(r);
                Log("update: downloading " + r.SetupUrl);
                using (var resp = NewRequest(r.SetupUrl).GetResponse())
                using (var s = resp.GetResponseStream())
                using (var f = File.Create(part))
                using (var sha = SHA256.Create())
                {
                    var buf = new byte[81920];
                    int n;
                    long got = 0;
                    DateTime shown = DateTime.MinValue;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0)
                    {
                        if (cancelled) throw new OperationCanceledException();
                        f.Write(buf, 0, n);
                        sha.TransformBlock(buf, 0, n, null, 0);
                        got += n;
                        if (got > r.SetupSize) throw new UpdateProblem("the download is bigger than GitHub says");
                        if ((DateTime.Now - shown).TotalMilliseconds > 200)
                        {
                            shown = DateTime.Now;
                            int pct = (int)(got * 100 / r.SetupSize);
                            string text = (got / (1024 * 1024)) + " of " + (r.SetupSize / (1024 * 1024)) + " MB";
                            OnUi(delegate { bar.Value = Math.Min(100, pct); status.Text = text; });
                        }
                    }
                    sha.TransformFinalBlock(buf, 0, 0);
                    if (got != r.SetupSize) throw new UpdateProblem("the download ended early");
                    string hex = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                    if (hex != want) throw new UpdateProblem("its checksum doesn't match SHA256SUMS.txt");
                }
                // what the installer says about itself (Inno Setup's VersionInfo*): a mislabelled file is refused too
                var info = FileVersionInfo.GetVersionInfo(part);
                Version fileVer = ParseVersion(info.FileVersion);
                string product = (info.ProductName ?? "").Trim();
                if (product != "Loopscape" || fileVer == null || CompareVersions(fileVer, r.Version) != 0)
                    throw new UpdateProblem("the file isn't the Loopscape " + Short(r.Version) + " installer");
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(part, dest);
                Log("update: " + r.SetupName + " checked (SHA-256, size, version)");
                OnUi(delegate { RunInstaller(dest); });
            }
            catch (OperationCanceledException) { Log("update: download cancelled"); try { File.Delete(part); } catch { } }
            catch (Exception e)
            {
                Log("update: download failed: " + e);
                try { File.Delete(part); } catch { }
                string why =
                    e is WebException ? "The download from GitHub failed. Check your internet connection and try again."
                  : e is UpdateProblem ? "The downloaded installer was refused: " + e.Message + ". Nothing was installed."
                  : e is IOException || e is UnauthorizedAccessException
                        ? "Couldn't save the installer in " + UpdatesDir + ". Check that the drive has free space. Nothing was installed."
                  : "The download stopped because of an unexpected error. Nothing was installed. Loopscape's log has the details.";
                OnUi(delegate { End("The update didn't finish", why, true, BeginDownload); });
            }
        }

        void RunInstaller(string setup)
        {
            step = "download";
            Reset("Installing Loopscape " + Short(rel.Version) + "…");
            bar.Style = System.Windows.Forms.ProgressBarStyle.Continuous; bar.Value = 100; bar.Visible = true;
            Arrange(true);
            status.Text = "Setup closes Loopscape, installs the new version and starts it again.";
            try
            {
                SaveUpdateStatus("installing", here, rel.Version);
                // /SILENT: no wizard pages, only Setup's progress window. The installer keeps the settings, widgets and
                // styles, and leaves Start with Windows alone when it runs silently (installer\Loopscape.iss).
                var psi = new ProcessStartInfo(setup, "/SILENT /SUPPRESSMSGBOXES /NORESTART /NOCANCEL");
                psi.UseShellExecute = true;
                psi.WorkingDirectory = UpdatesDir;
                using (Process.Start(psi)) { }
                Log("update: started " + setup);
                // Setup's PrepareToInstall runs "Loopscape.exe --quit", which ends this process with the window
                step = "end";
                primary.Enabled = false; cancel.Enabled = false;
            }
            catch (Exception e)
            {
                Log("update: couldn't start the installer: " + e);
                SaveUpdateStatus("available", here, rel.Version);
                // 1223 (ERROR_CANCELLED): No was pressed when Windows asked whether Setup may make changes
                var w = e as System.ComponentModel.Win32Exception;
                string why = (w != null && w.NativeErrorCode == 1223 ? "Setup didn't start because Windows' permission prompt was cancelled."
                                                                       : "Windows couldn't start Setup.") +
                             " The installer is saved in " + UpdatesDir + " if you'd rather run it yourself.";
                End("The update didn't finish", why, true, delegate { RunInstaller(setup); });
            }
        }
    }
}
