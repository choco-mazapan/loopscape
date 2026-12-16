// The Widgets page on a PC without the widgets: Get widgets installs Rainmeter (which runs them; Windows asks for
// permission) and the widgets, from the copies the setup program left in the program folder (redist\, widgets\:
// installer\Loopscape.iss), as the setup program does when "Install Rainmeter" is ticked. Then the widget pages come in.
// Build: build\build.ps1. C# 5 syntax only.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

partial class SettingsForm
{
    static string WidgetsSource { get { return Path.Combine(Files.ExeDir, "widgets"); } }
    static string RainmeterSetup { get { return Path.Combine(Files.ExeDir, @"redist\Rainmeter-setup.exe"); } }
    bool gettingWidgets;

    // What each widget shows (README "Widgets"), with its picture from the widgets' copy
    static readonly string[][] WidgetTour = {
        new[] { "Clock", "Clock", "Time and date, the weather now and a three-day forecast. Battery left on laptops." },
        new[] { "WiFi", "Network", "Wi-Fi or Ethernet details, live ping, and download and upload speed." },
        new[] { "NowShowing", "Now showing", "The wallpaper's name, with buttons to go back, pause or skip." },
        new[] { "SunMoon", "Sun & moon", "The sun's path today, the next sunrise or sunset, and the moon's phase." },
        new[] { "Rain", "Rain", "Rain or snow in the next 3 hours, in 15-minute steps." },
        new[] { "System", "System", "Processor and memory use, and free space on drive C:." },
        new[] { "Calendar", "Calendar", "This month with today circled. Scroll for other months." },
    };

    void BuildGetWidgets()
    {
        PageTitle("Widgets");
        bool needRainmeter = Files.RainmeterExe() == null;
        var get = Button(gettingWidgets ? "Getting widgets..." : "Get widgets", delegate { GetWidgets(); });
        get.Name = "btn:Widgets:Get";
        Row("Desktop widgets", needRainmeter ? "Installs Rainmeter too; Windows asks for permission" : "Seven small panels for your desktop", get, null);
        get.Enabled = !gettingWidgets;   // (after Row, which turns its control on)
        if (!Directory.Exists(WidgetsSource)) { AddText("Reinstall Loopscape to get the widgets.", Theme.Warn); return; }
        y += Theme.Px(8);

        // a card for each: its picture, its name and what it shows
        int picW = Theme.Px(190), picH = Theme.Px(98), pad = Theme.Px(12);
        foreach (var w in WidgetTour)
        {
            var card = new CardPanel { Location = new Point(x0, y), Size = new Size(width, picH + 2 * pad) };   // (rounded, as the other cards)
            card.AccessibleName = w[1] + ": " + w[2];
            var pic = new PictureBox { Location = new Point(pad, pad), Size = new Size(picW, picH), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Theme.Card };
            try
            {
                string path = Path.Combine(WidgetsSource, @"@Resources\WidgetPreviews\" + w[0] + ".png");
                if (File.Exists(path))
                    using (var fs = File.OpenRead(path)) using (var img = Image.FromStream(fs)) pic.Image = new Bitmap(img);   // (no lock on the file)
            }
            catch { }
            pic.Disposed += delegate { if (pic.Image != null) pic.Image.Dispose(); };
            card.Controls.Add(pic);
            int tx = pad + picW + Theme.Px(18), tw = width - tx - pad;
            var name = new Label { Text = w[1], Font = Theme.Head, ForeColor = Theme.Text, BackColor = Theme.Card, AutoSize = true, Location = new Point(tx, pad + Theme.Px(10)) };
            card.Controls.Add(name);
            var about = new Label { Text = w[2], Font = Theme.Body, ForeColor = Theme.Sub, BackColor = Theme.Card, Location = new Point(tx, name.Bottom + Theme.Px(6)) };
            about.Size = new Size(tw, TextRenderer.MeasureText(w[2], about.Font, new Size(tw, 1000), TextFormatFlags.WordBreak).Height + Theme.Px(4));
            card.Controls.Add(about);
            card.Height = Math.Max(card.Height, about.Bottom + pad);   // (a long description: the card grows, nothing cut)
            content.Controls.Add(card);
            y = card.Bottom + Theme.Px(8);
        }
    }

    void GetWidgets()
    {
        if (gettingWidgets) return;
        if (!Directory.Exists(WidgetsSource)) { Say("Reinstall Loopscape to get the widgets", true); return; }
        if (Files.RainmeterExe() == null && !File.Exists(RainmeterSetup))
        {
            // (an install from before this version: no copy of Rainmeter's installer)
            try { using (Process.Start("https://www.rainmeter.net/")) { } } catch { }
            Say("Install Rainmeter, then press Get widgets again", true);
            return;
        }
        gettingWidgets = true;
        Say("Getting widgets...", false);
        RebuildSoon();
        var t = new Thread(delegate ()
        {
            string err = null;
            try { err = InstallWidgets(); }
            catch (Exception e) { err = e.Message; }
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    gettingWidgets = false;
                    if (err != null) { Say(err, true); RebuildSoon(); return; }
                    widgets = Files.WidgetsInstalled();
                    RedoSide();
                    Say("Widgets are on", false);
                    ShowPage("Widgets");
                });
            }
            catch { }   // (the window was closed meanwhile)
        });
        t.IsBackground = true;
        t.Start();
    }

    // Null when done, else what went wrong (for the status line). Off the window's thread.
    static string InstallWidgets()
    {
        // 1. Rainmeter, silently and starting with Windows (its installer asks for administrator permission itself)
        if (Files.RainmeterExe() == null)
        {
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(RainmeterSetup, "/S /AUTOSTARTUP=1") { UseShellExecute = true }))
                    if (p != null && !p.WaitForExit(10 * 60 * 1000)) return "Rainmeter's installer is taking too long";
            }
            catch (Win32Exception e) { return e.NativeErrorCode == 1223 ? "Rainmeter wasn't installed" : "Rainmeter couldn't be installed: " + e.Message; }
            if (Files.RainmeterExe() == null) return "Rainmeter wasn't installed";
        }

        // 2. the widgets' files. The user's choices and layouts, and the fonts (Rainmeter locks them), only if missing.
        string skin = Path.GetDirectoryName(Files.Res);
        // (Clock.ini last: with it in, the window takes the widgets for installed)
        var all = new List<string>(Directory.GetFiles(WidgetsSource, "*", SearchOption.AllDirectories));
        all.Sort((a, b) => (a.EndsWith(@"\Clock\Clock.ini", StringComparison.OrdinalIgnoreCase) ? 1 : 0) - (b.EndsWith(@"\Clock\Clock.ini", StringComparison.OrdinalIgnoreCase) ? 1 : 0));
        foreach (string from in all)
        {
            string rel = from.Substring(WidgetsSource.Length).TrimStart('\\');
            string to = Path.Combine(skin, rel);
            bool keep = rel.Equals(@"@Resources\Settings.inc", StringComparison.OrdinalIgnoreCase)
                     || rel.StartsWith(@"@Resources\Layout\", StringComparison.OrdinalIgnoreCase)
                     || rel.StartsWith(@"@Resources\Fonts\", StringComparison.OrdinalIgnoreCase);
            if (keep && File.Exists(to)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            File.Copy(from, to, true);
        }

        // 3. the settings this version added (as the setup program does)
        string lw = Path.Combine(Files.ExeDir, "Loopscape.exe");
        if (File.Exists(lw))
            using (var p = Process.Start(new ProcessStartInfo(lw, "--merge-settings") { UseShellExecute = false, CreateNoWindow = true }))
                if (p != null) p.WaitForExit(30000);

        // 4. the widgets on: a running Rainmeter rescans its skins and opens them; else they're marked in Rainmeter.ini,
        // and Rainmeter starts
        var panel = Files.ReadPairs(Files.Inc);
        var show = new List<string>();
        foreach (string w in new[] { "Clock", "WiFi", "NowShowing", "SunMoon", "Rain", "System", "Calendar" })
        {
            string v;
            bool def = w == "Clock" || w == "WiFi" || w == "NowShowing";
            if (panel.TryGetValue("Show" + w, out v) ? v != "0" : def) show.Add(w);
        }
        string rm = Files.RainmeterExe();
        if (Files.RainmeterRunning())
        {
            using (var p = Process.Start(new ProcessStartInfo(rm, "!RefreshApp") { UseShellExecute = false })) if (p != null) p.WaitForExit(10000);
            Thread.Sleep(1500);
            foreach (string w in show) Files.ShowWidget(w, true);
        }
        else
        {
            string ini = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Rainmeter\Rainmeter.ini");
            if (!File.Exists(ini)) { Directory.CreateDirectory(Path.GetDirectoryName(ini)); File.WriteAllText(ini, "[Rainmeter]\r\n\r\n"); }
            foreach (string w in show) Files.ShowWidget(w, true);
            using (Process.Start(new ProcessStartInfo(rm) { UseShellExecute = false })) { }
            for (int i = 0; i < 40 && !Files.RainmeterRunning(); i++) Thread.Sleep(250);
            if (!Files.RainmeterRunning()) return "Rainmeter didn't start";
        }
        if (!File.Exists(Path.Combine(skin, @"Clock\Clock.ini"))) return "The widgets weren't copied";
        return null;
    }

    // The sidebar again (the widget pages came in)
    void RedoSide()
    {
        side.SuspendLayout();
        var old = new List<Control>();
        foreach (Control c in side.Controls) old.Add(c);
        side.Controls.Clear();
        foreach (Control c in old) c.Dispose();
        navs.Clear();
        searchIndex = null;
        BuildSide();
        foreach (var kv in navs) ((NavButton)kv.Value).Current = kv.Key == NavOf(page);
        side.ResumeLayout();
    }
}
