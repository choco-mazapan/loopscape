using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

// LoopscapeSettings.exe: Loopscape's settings window. The tray icon, its menu and each widget's "Settings..." open it
// (Loopscape.exe starts it: SettingsPipe.cs OpenSettingsWindow). It replaces the old Rainmeter settings window and holds
// every setting: the wallpaper (any style on this PC, including your own, like the postcards), its colors, the
// rotation, the live styles, the widgets and how they look, profiles, and updates.
// It reads the settings files itself and sends each change to Loopscape (LoopscapeLink, Link.cs), which saves it and
// passes it to the wallpaper and the widgets. Only while Loopscape isn't running does it write the files itself.
static class LoopscapeSettings
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);

    [STAThread]
    static void Main(string[] args)
    {
        bool first;
        using (var one = new Mutex(true, "Local\\LoopscapeSettingsWindow", out first))
        {
            if (!first) { BringBackOther(); return; }
            // each monitor's own scale (Windows 10 1703 on: moved to a monitor at another scale, the window is drawn
            // again at it, WM_DPICHANGED); before that, the main monitor's for all of them
            bool perMonitor = false;
            try { perMonitor = SetProcessDpiAwarenessContext((IntPtr)(-4)); } catch { }   // PER_MONITOR_AWARE_V2
            if (!perMonitor) try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) Theme.Scale = Theme.SystemScale = g.DpiX / 96f;
            Theme.MakeFonts();
            // --page <name>: open on that page (e.g. --page Colors)
            string start = args.Length == 2 && args[0] == "--page" ? args[1] : null;
            Application.Run(new SettingsForm(start));
            GC.KeepAlive(one);
        }
    }

    // Already open (started twice): bring that window forward instead
    static void BringBackOther()
    {
        try
        {
            var me = Process.GetCurrentProcess();
            foreach (var p in Process.GetProcessesByName(me.ProcessName))
                if (p.Id != me.Id && p.MainWindowHandle != IntPtr.Zero)
                {
                    if (IsIconic(p.MainWindowHandle)) ShowWindow(p.MainWindowHandle, 9);
                    SetForegroundWindow(p.MainWindowHandle);
                }
        }
        catch { }
    }
}

// What the window knows about the styles on this PC
static class StyleInfo
{
    // Loopscape's own styles, in the order the tiles show them (Loopscape.exe Tray.cs Names and DarkStyles)
    public static readonly string[] Day = { "spectrum", "halftone", "bluesky", "pixelclouds", "hills", "sunset", "riso", "city", "balloons", "dunes", "lake", "pastel", "crt", "shore" };
    public static readonly string[] Night = { "nightclouds", "aurora", "nebula", "rings", "eclipse", "moon", "pond", "radar", "embers", "deepsea", "rain", "street", "bounce" };
    static readonly Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
        { "rotate", "Rotate day/night" }, { "gradient", "Gradient" },
        { "spectrum", "Orbit" }, { "halftone", "Halftone ripples" }, { "bluesky", "Blue sky" }, { "pixelclouds", "Pixel clouds" },
        { "sunset", "Sunset strata" }, { "riso", "Riso mountains" }, { "dunes", "Dunes" }, { "lake", "Lake" }, { "pastel", "Pastel aurora" },
        { "crt", "CRT test card" }, { "shore", "Shore" }, { "nightclouds", "Night clouds" }, { "aurora", "Aurora" }, { "nebula", "Nebula" },
        { "moon", "Halftone moon" }, { "embers", "Embers" }, { "deepsea", "Deep sea" }, { "rain", "Rainy window" }, { "bounce", "Bouncing logo" },
        { "hills", "Misty hills" }, { "city", "Riso city" }, { "balloons", "Riso balloons" }, { "rings", "Ringed planet" }, { "eclipse", "Eclipse" },
        { "pond", "Pond rain" }, { "radar", "Radar" }, { "street", "Rainy street" },
        { "code-rain", "Code rain" } };

    public static bool Builtin(string s) { return Array.IndexOf(Day, s) >= 0 || Array.IndexOf(Night, s) >= 0; }

    // ---- tags (the Wallpaper page's search and tag pills) ----
    // What a style looks like; day and night come from the lists above, and whether it's downloaded or in the
    // rotation from this PC (StyleTags)
    static readonly Dictionary<string, string[]> looks = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase) {
        { "halftone", new[] { "halftone" } }, { "moon", new[] { "halftone", "space" } },
        { "riso", new[] { "riso" } }, { "city", new[] { "riso" } }, { "balloons", new[] { "riso" } },
        { "pixelclouds", new[] { "pixel", "clouds" } }, { "bluesky", new[] { "clouds" } }, { "nightclouds", new[] { "clouds" } },
        { "crt", new[] { "retro" } }, { "code-rain", new[] { "retro" } }, { "bounce", new[] { "retro" } }, { "radar", new[] { "retro" } },
        { "rain", new[] { "rainy" } }, { "pond", new[] { "rainy", "water" } }, { "street", new[] { "rainy" } },
        { "nebula", new[] { "space" } }, { "rings", new[] { "space" } }, { "eclipse", new[] { "space" } },
        { "lake", new[] { "water" } }, { "shore", new[] { "water" } }, { "deepsea", new[] { "water" } } };
    // The tags offered as pills, in this order (status tags last)
    public static readonly string[] TagOrder = { "light", "dark", "wide", "postcard", "rainy", "space", "water", "clouds", "retro", "pixel", "riso", "halftone", "custom", "downloaded", "not downloaded" };
    // A style's own tags (not the ones about this PC)
    public static List<string> LookTags(string s)
    {
        var t = new List<string>();
        if (Array.IndexOf(Day, s) >= 0 || s == "gradient") t.Add("light");
        if (Array.IndexOf(Night, s) >= 0) t.Add("dark");
        if (Wide().Contains(s)) t.Add("wide");
        if (s.StartsWith("postcard", StringComparison.OrdinalIgnoreCase)) t.Add("postcard");
        string[] l;
        if (looks.TryGetValue(s, out l)) t.AddRange(l);
        if (!Builtin(s) && s != "gradient" && !Catalogue().Contains(s)) t.Add("custom");
        return t;
    }

    public static string Pretty(string s)
    {
        string n;
        if (names.TryGetValue(s, out n)) return n;
        s = s.Replace('-', ' ').Replace('_', ' ');
        return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
    }

    public static bool OnDisk(string s)
    {
        if (s == "gradient") return File.Exists(Path.Combine(Files.Dir, "loop.mp4"));
        return File.Exists(Path.Combine(Files.Styles, s + ".mp4"));
    }

    // Styles styles.json (beside Loopscape.exe) can download
    static HashSet<string> catalogue;
    // The wallpapers with a wide version (one picture across monitors side by side): styles.json lists each as
    // { "wide": <name>, "folder": "32x9-<height>p", ... }; one made on this PC counts too (styles\32x9-<h>p\<name>.mp4)
    static HashSet<string> wide;
    public static HashSet<string> Wide()
    {
        if (wide != null) return wide;
        wide = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string json = File.ReadAllText(Path.Combine(Files.ExeDir, "styles.json"));
            foreach (Match m in Regex.Matches(json, "\"wide\"\\s*:\\s*\"([a-z0-9][a-z0-9-]{0,40})\""))
                wide.Add(m.Groups[1].Value);
        }
        catch { }
        try
        {
            foreach (string d in Directory.GetDirectories(Files.Styles, "32x9-*p"))
                foreach (string f in Directory.GetFiles(d, "*.mp4")) wide.Add(Path.GetFileNameWithoutExtension(f));
        }
        catch { }
        return wide;
    }

    public static HashSet<string> Catalogue()
    {
        if (catalogue != null) return catalogue;
        catalogue = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string json = File.ReadAllText(Path.Combine(Files.ExeDir, "styles.json"));
            foreach (Match m in Regex.Matches(json, "\"name\"\\s*:\\s*\"([a-z0-9][a-z0-9-]{0,40})\""))
                catalogue.Add(m.Groups[1].Value);
        }
        catch { }
        return catalogue;
    }

    // About how much downloading a style takes: its HEVC video, else H.264, else whichever is listed (0: not listed).
    // (Loopscape picks the format the graphics chip plays best: StyleDownloads.cs)
    static Dictionary<string, long> sizes;
    public static long SizeOf(string s)
    {
        if (sizes == null)
        {
            sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string json = File.ReadAllText(Path.Combine(Files.ExeDir, "styles.json"));
                foreach (Match o in Regex.Matches(json, "\\{[^{}]*\\}"))
                {
                    var n = Regex.Match(o.Value, "\"name\"\\s*:\\s*\"([a-z0-9][a-z0-9-]{0,40})\"");
                    var f = Regex.Match(o.Value, "\"format\"\\s*:\\s*\"([a-z0-9]+)\"");
                    var z = Regex.Match(o.Value, "\"size\"\\s*:\\s*(\\d+)");
                    if (!n.Success || !z.Success) continue;
                    string fmt = f.Success ? f.Groups[1].Value : "h264";
                    int r = fmt == "hevc" ? 3 : fmt == "h264" ? 2 : 1, had;
                    if (rank.TryGetValue(n.Groups[1].Value, out had) && had >= r) continue;
                    rank[n.Groups[1].Value] = r;
                    sizes[n.Groups[1].Value] = long.Parse(z.Groups[1].Value);
                }
            }
            catch { }
        }
        long v;
        return sizes.TryGetValue(s, out v) ? v : 0;
    }
    public static string MB(long bytes) { return Math.Max(1, (long)Math.Round(bytes / 1048576.0)) + " MB"; }
    public static bool IsNight(string s) { return Array.IndexOf(Night, s) >= 0; }

    // Styles on this PC that aren't Loopscape's own: the postcards, ones made with the style maker, ...
    public static List<string> Yours()
    {
        var list = new List<string>();
        try
        {
            foreach (string f in Directory.GetFiles(Files.Styles, "*.mp4"))
            {
                string n = Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
                if (Regex.IsMatch(n, "^[a-z0-9][a-z0-9-]{0,40}$") && !Builtin(n)) list.Add(n);
            }
        }
        catch { }
        foreach (string n in Catalogue()) if (!Builtin(n) && !list.Contains(n)) list.Add(n);
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }
}

// One color option of a style (colors.txt: style|option|Name|#swatch,...|#all,...)
class ColorOption
{
    public string Id, Name;
    public string[] Swatch = new string[0], All = new string[0];
}

partial class SettingsForm : Form
{
    Sender link;   // (made with the window: Loopscape is reached on a thread of its own)
    Dictionary<string, string> inc, ini;
    readonly Panel side = new TopPanel();
    readonly Panel pageHost = new Panel();   // the page's frame (it hides Windows' scroll bar: ScrollBox)
    SlimBar slimBar;
    ScrollBox content = new ScrollBox();   // (a scratch one stands in while the search reads every page: SearchIndex)
    readonly CaptionStrip caption = new CaptionStrip();
    readonly CaptionButton maxButton = new CaptionButton(CaptionButton.Kind.Maximize);
    readonly Toast toast = new Toast();   // problems and things done, over the bottom of the page (no status line)
    readonly Dictionary<string, Control> navs = new Dictionary<string, Control>();
    readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer();
    readonly Dictionary<string, long> stamps = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
    string page = "Wallpaper";
    int modal;          // a dialog or menu is open: don't rebuild the page under it
    bool loopscapeAway; // the last command found Loopscape not running
    int awayChecks;

    // The pages, in groups: the wallpaper's, the widgets' (with the widgets installed; else one page to get them), the
    // app's. Profiles keep the widgets' layouts too, so they come with the widgets.
    static bool widgets = Files.WidgetsInstalled();   // (again once Get widgets has put them in: GetWidgets.cs)
    static string[][] PageGroups
    {
        get
        {
            return widgets
                ? new[] { new[] { "Wallpaper", "Colors", "Playback", "Profiles" }, new[] { "Widgets", "Look", "Time & Weather", "Placement" }, new[] { "Window", "About" } }
                : new[] { new[] { "Wallpaper", "Colors", "Playback" }, new[] { "Widgets" }, new[] { "Window", "About" } };
        }
    }
    static string[] Pages { get { return PageGroups.SelectMany(g => g).ToArray(); } }

    // A panel that scrolls without flicker
    // The mouse wheel moves the page at once, by Windows' usual amount (no glide: a glide that fell behind the wheel
    // went on moving after the wheel had stopped); its own scroll bar is kept out of sight by the page's frame
    // (pageHost), and SlimBar is drawn in its place
    class ScrollBox : Panel
    {
        readonly FrameTimer glide;   // dragging the bar: a step per screen refresh
        int dragTo = -1;
        [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr rgn, uint flags);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
        // The page and everything on it painted off screen and shown whole (WS_EX_COMPOSITED): scrolling showed the
        // parts as each was drawn, a torn strip at the bottom
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x02000000; return cp; }
        }
        public ScrollBox()
        {
            DoubleBuffered = true; AutoScroll = true;
            glide = new FrameTimer(this);
            glide.Tick += delegate
            {
                glide.Stop();
                if (dragTo >= 0) { int to = dragTo; dragTo = -1; SetOffset(to); }
            };
        }
        // One step: the page moves, and everything it uncovers is drawn at once (each control drawing itself at its
        // own moment, many steps a second, tears)
        void SetOffset(int y)
        {
            y = Math.Max(0, Math.Min(Range, y));
            if (y == Offset) return;
            // The view is drawn again whole at each step rather than shifted by Windows and the gap filled after: shifted,
            // the parts moved one by one and the gap showed what was there before, a torn strip at the bottom
            // (the tiles draw from pictures made ahead, so a whole view is quick)
            if (!IsHandleCreated) { AutoScrollPosition = new Point(0, y); return; }
            SendMessage(Handle, 0x000B, IntPtr.Zero, IntPtr.Zero);   // WM_SETREDRAW off
            try { AutoScrollPosition = new Point(0, y); }
            finally { SendMessage(Handle, 0x000B, (IntPtr)1, IntPtr.Zero); }
            RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, 0x1 | 0x4 | 0x400 | 0x80 | 0x100);   // INVALIDATE | ERASE | FRAME | ALLCHILDREN | UPDATENOW
            if (Moved != null) Moved();
        }
        public event Action Moved;   // the page moved (the scroll bar follows at once)
        public int StickyAfter = -1;   // the Wallpaper page: scrolled past this, its slim bar shows (UpdateSticky)
        public string[] StickyInfo;    // and what it shows: name, picture, wallpaper
        protected override Point ScrollToControl(Control c) { return DisplayRectangle.Location; }   // no jump when a control takes focus
        public int Offset { get { return -AutoScrollPosition.Y; } }
        public int Range { get { return Math.Max(0, DisplayRectangle.Height - ClientSize.Height); } }
        float wheelRest;   // a wheel's part-steps not yet moved (a fine-turning wheel sends many small ones)
        // the page moves there at once
        public void ScrollTo(int y)
        {
            StopGlide();   // (a drag step not shown yet is dropped: this is where the page goes)
            SetOffset(y);
        }
        // dragging the bar: the page goes where it's dragged, once per tick however often the mouse moves
        public void JumpTo(int y) { dragTo = Math.Max(0, Math.Min(Range, y)); if (!glide.Enabled) glide.Start(); }
        public void StopGlide() { glide.Stop(); dragTo = -1; }
        // a wheel turn: about 60 px a notch at the usual three lines (Windows' own lists move about that). Windows'
        // "lines to scroll" setting makes it more or less.
        public void Wheel(int delta)
        {
            int lines = SystemInformation.MouseWheelScrollLines;
            if (lines == 0) return;   // (wheel scrolling turned off in Windows)
            float step = lines < 0 || lines > 20 ? ClientSize.Height * 0.9f   // ("one screen at a time")
                                                 : Theme.Px(60) * lines / 3f;
            float move = delta / 120f * step + wheelRest;
            int whole = (int)move;
            wheelRest = move - whole;
            if (whole == 0) return;
            ScrollTo((dragTo >= 0 ? dragTo : Offset) - whole);
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x020A)   // WM_MOUSEWHEEL (also passed up from the page's controls)
            {
                Wheel((short)((long)m.WParam >> 16));
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }
    }

    // The page's scroll bar: a slim rounded thumb on the page's color, wider while you point at it. Drag it, or
    // click above or below it to go a page. Keeps up with the page by looking a few times a second when idle.
    class SlimBar : Drawn
    {
        ScrollBox box;
        // the page now shown (each page has its own box: RebuildPage); the one before let go of
        public void Follow(ScrollBox b)
        {
            if (box == b) return;
            if (box != null) box.Moved -= OnMoved;
            box = b;
            box.Moved += OnMoved;
            seen = "";
            Invalidate();
        }
        void OnMoved() { if (!IsDisposed) { Invalidate(); Update(); if (Changed != null) Changed(); } }
        public event Action Changed;   // the page moved or changed length
        readonly System.Windows.Forms.Timer watch = new System.Windows.Forms.Timer { Interval = 250 };
        string seen = "";
        int grab = -1;   // dragging: where on the thumb it was taken
        protected internal override AccessibleRole DefaultRole { get { return AccessibleRole.ScrollBar; } }
        protected internal override string AccessAction() { return null; }
        public SlimBar(ScrollBox box)
        {
            TabStop = false;
            Cursor = Cursors.Default;
            BackColor = Theme.Back;
            Follow(box);
            watch.Tick += delegate
            {
                string now = this.box.Offset + "|" + this.box.Range + "|" + this.box.ClientSize.Height;   // (the page shown now)
                if (now != seen) { seen = now; Invalidate(); if (Changed != null) Changed(); }
            };
            watch.Start();
        }
        protected override void Dispose(bool disposing) { if (disposing) watch.Dispose(); base.Dispose(disposing); }
        int Margin2 { get { return Theme.Px(4); } }
        Rectangle Thumb()
        {
            int range = box.Range;
            if (range <= 0) return Rectangle.Empty;
            int track = Height - 2 * Margin2, vis = box.ClientSize.Height;
            int th = Math.Max(Theme.Px(36), (int)((long)track * vis / (vis + range)));
            int ty = Margin2 + (int)((long)(track - th) * Math.Min(range, box.Offset) / range);
            int w = hot || grab >= 0 ? Theme.Px(8) : Theme.Px(4);
            return new Rectangle(Width - w - Theme.Px(3), ty, w, th);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            using (var b = new SolidBrush(Theme.Back)) e.Graphics.FillRectangle(b, ClientRectangle);
            var t = Thumb();
            if (t.IsEmpty) return;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Color c = grab >= 0 ? Theme.Text : hot ? Theme.StrokeHot : Theme.Stroke;
            using (var path = Theme.Round(t, t.Width / 2))
            using (var b = new SolidBrush(Color.FromArgb(grab >= 0 ? 200 : hot ? 230 : 160, c))) e.Graphics.FillPath(b, path);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            var t = Thumb();
            if (t.IsEmpty || e.Button != MouseButtons.Left) return;
            if (e.Y >= t.Top && e.Y < t.Bottom) { box.StopGlide(); grab = e.Y - t.Top; Capture = true; Invalidate(); }
            else box.ScrollTo(box.Offset + (e.Y < t.Top ? -1 : 1) * (int)(box.ClientSize.Height * 0.9));
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (grab < 0) return;
            var t = Thumb();
            int track = Height - 2 * Margin2 - t.Height;
            if (track > 0) box.JumpTo((int)((long)(e.Y - grab - Margin2) * box.Range / track));
        }
        protected override void OnMouseUp(MouseEventArgs e) { grab = -1; Capture = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnMouseCaptureChanged(EventArgs e) { if (grab >= 0) { grab = -1; Invalidate(); } base.OnMouseCaptureChanged(e); }
        protected override void OnMouseWheel(MouseEventArgs e) { box.Wheel(e.Delta); }
    }

    public SettingsForm(string startPage)
    {
        // (Rotation and Live styles were pages of their own before they became Playback)
        if (startPage == "Rotation" || startPage == "Live styles") startPage = "Playback";
        if (startPage == "Options") startPage = widgets ? "Time & Weather" : "Window";   // (split up since)
        if (startPage == "Clock and weather") startPage = "Time & Weather";   // (its name before)
        if (startPage != null && Array.IndexOf(Pages, startPage) >= 0) page = startPage;
        Text = "Loopscape settings";
        Theme.DarkTitle(this);
        // shown only once every part has been drawn: the page draws first and takes a moment (its pictures), and the
        // sidebar, title strip and status line were white boxes until their turn came
        HandleCreated += delegate { Theme.Cloak(this, true); };
        Shown += delegate
        {
            try { RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, 0x1 | 0x80 | 0x100); }   // RDW_INVALIDATE | ALLCHILDREN | UPDATENOW
            catch { }
            finally { Theme.Cloak(this, false); if (logo != null) logo.Replay(); AnimatedLogo.Opened = true; }
        };
        // opened on a monitor at another scale than the main one: drawn again at its scale
        HandleCreated += delegate
        {
            uint dpi = 0;
            try { dpi = GetDpiForWindow(Handle); } catch { }
            if (dpi > 0 && Math.Abs(dpi / 96f - Theme.Scale) > 0.01f) BeginInvoke((MethodInvoker)delegate { ApplyDpi((int)dpi, null); });
        };
        Theme.DarkScrollBars(content);
        AutoScaleMode = AutoScaleMode.None;
        Font = Theme.Body;
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        StartPosition = FormStartPosition.CenterScreen;
        // (no bigger than the screen's free area: at a large text size the usual size can be more than it holds)
        var work = Screen.FromPoint(Cursor.Position).WorkingArea;
        MinimumSize = new Size(Math.Min(Theme.Px(760), work.Width), Math.Min(Theme.Px(660), work.Height));   // (every page in the sidebar)
        ClientSize = new Size(Math.Min(Theme.Px(980), work.Width - Theme.Px(16)), Math.Min(Theme.Px(700), work.Height - Theme.Px(40)));
        KeyPreview = true;
        try { Icon = Icon.ExtractAssociatedIcon(Path.Combine(Files.ExeDir, "Loopscape.exe")); } catch { }
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        Thumbs.Owner = content;
        Previews.Owner = content;
        Thumbs.Max = new Size(Theme.Px(360), Theme.Px(203));

        side.Dock = DockStyle.Left;
        side.Width = SideWidth;
        side.BackColor = Theme.Side;
        slimBar = new SlimBar(content);
        // the page inside a frame a scroll bar narrower than itself, so Windows' bar is out of sight; the slim one
        // goes over that edge
        pageHost.Dock = DockStyle.Fill;
        pageHost.BackColor = Theme.Back;
        pageHost.Controls.Add(slimBar);
        sticky = new StickyBar { BackColor = Theme.Back, Visible = false, Wheel = d => content.Wheel(d) };
        pageHost.Controls.Add(sticky);
        Thumbs.Also = sticky;
        slimBar.Changed += UpdateSticky;
        pageHost.Controls.Add(content);
        Action fit = () =>
        {
            foreach (Control c in pageHost.Controls) if (c is ScrollBox) c.Bounds = PageBounds();
            slimBar.Bounds = new Rectangle(pageHost.ClientSize.Width - Theme.Px(14), 0, Theme.Px(14), pageHost.ClientSize.Height);
            slimBar.BringToFront();
            stickyFor = null; UpdateSticky();   // (made again at the new width)
        };
        pageHost.Resize += delegate { fit(); };
        fit();
        content.BackColor = Theme.Back;
        toast.Under = pageHost;
        pageHost.Resize += delegate { if (toast.Visible) toast.Place(); };
        // the title bar is the window's own (WndProc): a strip over the page, the sidebar running up to the top edge
        caption.Dock = DockStyle.Top;
        foreach (var b in new[] { new CaptionButton(CaptionButton.Kind.Minimize), maxButton, new CaptionButton(CaptionButton.Kind.Close) })
        {
            b.Dock = DockStyle.Right;
            caption.Controls.Add(b);
        }
        Activated += delegate { foreach (Control b in caption.Controls) b.Invalidate(); };
        Deactivate += delegate { foreach (Control b in caption.Controls) b.Invalidate(); };
        Controls.Add(pageHost);
        Controls.Add(caption);
        Controls.Add(toast);
        Controls.Add(side);
        BuildSide();
        Reload();
        RememberStamps();

        // Loopscape running? (it answers hello)
        link = new Sender(this);
        link.Send("hello", true, null, null, hi =>
        {
            if (hi.Outcome == Outcome.Absent) { loopscapeAway = true; toldAway = true; Say("Loopscape isn't running: changes apply when it starts", false); }
            else if (hi.Outcome == Outcome.Error) Say(hi.Text, true);
        });

        UpdateAccent(ReadStamps(), true);
        ShowPage(page);
        // monitors added, removed, moved or resized: the pages that show them, again (MonitorsChangedSoon)
        monitorSig = MonitorSig(MonitorList());
        EventHandler displays = (s, e) => { try { if (IsHandleCreated && !IsDisposed) BeginInvoke((MethodInvoker)MonitorsChangedSoon); } catch (InvalidOperationException) { } };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += displays;
        FormClosed += delegate { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= displays; };
        poll.Interval = 1000;
        poll.Tick += delegate { Poll(); };
        poll.Start();
        // the page is laid out again once the size settles (not for each step of dragging the window's edge)
        var settle = new System.Windows.Forms.Timer { Interval = 120 };
        settle.Tick += delegate { settle.Stop(); if (WindowState != FormWindowState.Minimized && content.Width != builtWidth) RebuildSoon(); };
        Resize += delegate { maxButton.Invalidate(); if (WindowState != FormWindowState.Minimized && content.Width != builtWidth) { settle.Stop(); settle.Start(); } };
        ResizeEnd += delegate { settle.Stop(); if (WindowState != FormWindowState.Minimized && content.Width != builtWidth) RebuildSoon(); };
        // (the last changes still go out: the window is hidden meanwhile)
        // closing: the last changes go out first, the window out of sight meanwhile (for up to half a minute: with
        // Loopscape not answering, each one waits for it a moment before the file is written here)
        bool drained = false;
        FormClosing += (s, e) =>
        {
            if (drained) return;
            SaveSpeeds(); if (saveCityNow != null) saveCityNow();
            poll.Stop();
            Hide();
            if (link.Idle) { drained = true; link.Close(1000); return; }
            e.Cancel = true;
            int since = Environment.TickCount;
            var wait = new System.Windows.Forms.Timer { Interval = 100 };
            wait.Tick += delegate
            {
                if (!link.Idle && unchecked(Environment.TickCount - since) < 30000) return;
                wait.Stop(); drained = true; link.Close(1000); Close();
            };
            wait.Start();
        };
        searchTimer.Tick += delegate
        {
            // not under an open dialog, menu or list, or mid-drag: the page would be laid out again beneath it
            var open = ActiveControl as ComboBox;
            if (modal > 0 || dragging || (open != null && open.DroppedDown)) return;   // (tried again at the next tick)
            searchTimer.Stop();
            RunSearch();
        };
        KeyDown += (s, e) =>
        {
            // Ctrl+F: the search box
            if (e.Control && e.KeyCode == Keys.F && sideNarrow)
            {
                WidenToSearch();   // (the narrow sidebar has no search box)
                e.Handled = e.SuppressKeyPress = true;
                return;
            }
            if (e.Control && e.KeyCode == Keys.F && searchBox != null)
            {
                searchBox.Focus();
                searchBox.SelectAll();
                e.Handled = e.SuppressKeyPress = true;
                return;
            }
            // Esc: a profile row, the color code row or a typed answer stops asking (wherever the focus is, but the search box)
            if (e.KeyCode == Keys.Escape && (askRow != 0 || codeFor != NoCode || entryFor != null || styleAskId != null) && ActiveControl != searchBox)
            {
                if (askRow != 0) StopAsking();
                if (styleAskId != null) { focusNext = "style:" + styleAskId; styleAskKind = styleAskId = null; RebuildSoon(); }
                StopCode();
                StopEntry();
                e.Handled = e.SuppressKeyPress = true;
                return;
            }
            // Ctrl+Tab / Ctrl+Shift+Tab: next / previous page
            if (e.Control && e.KeyCode == Keys.Tab)
            {
                int i = Array.IndexOf(Pages, page) + (e.Shift ? -1 : 1);
                ShowPage(Pages[(i + Pages.Length) % Pages.Length]);
                e.Handled = true;
            }
        };
    }

    // ================= the window's own title bar =================
    // Windows keeps the frame (shadow, resizing, snapping); only its caption goes, and the page runs to the top edge.

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public int dwFlags; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref RECT r, int flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hwnd);
    // (asked of Windows itself: while it maximizes or restores, WindowState still says what it was)
    bool Zoomed { get { return IsHandleCreated && IsZoomed(Handle); } }

    [DllImport("user32.dll", EntryPoint = "IsIconic")] static extern bool Minimized(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);

    // Restoring from maximized, WinForms puts back the size it remembers as a page size, adding a caption this window
    // doesn't have, so the window would come back a caption taller each time; it keeps the size Windows restored instead
    Size normalSize;
    bool positionChanging;
    protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
    {
        if (positionChanging && !normalSize.IsEmpty && !Zoomed) { width = normalSize.Width; height = normalSize.Height; }
        base.SetBoundsCore(x, y, width, height, specified);
    }

    [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, uint flags);
    [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr hwnd, ref RECT rect, IntPtr region, uint flags);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, string lParam);

    // While the sidebar and the page are frozen (they count as hidden then), the window doesn't paint over them
    bool holdPaint;
    [DllImport("user32.dll")] static extern bool ValidateRect(IntPtr hwnd, IntPtr rect);
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x007E) MonitorsChangedSoon();   // WM_DISPLAYCHANGE
        if (m.Msg == 0x02E0)   // WM_DPICHANGED: moved to a monitor at another scale; the size Windows suggests for it
        {
            int dpi = (int)((long)m.WParam & 0xFFFF);
            var r = (RECT)Marshal.PtrToStructure(m.LParam, typeof(RECT));
            var at = new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
            m.Result = IntPtr.Zero;
            ApplyDpi(dpi, at);
            return;
        }
        if (holdPaint && m.Msg == 0x0014) { m.Result = (IntPtr)1; return; }   // WM_ERASEBKGND
        if (holdPaint && m.Msg == 0x000F) { ValidateRect(Handle, IntPtr.Zero); m.Result = IntPtr.Zero; return; }   // WM_PAINT
        const int WM_NCCALCSIZE = 0x83, HTCLIENT = 1, HTCAPTION = 2, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTLEFT = 10, HTRIGHT = 11;
        if (m.Msg == 0x47)   // WM_WINDOWPOSCHANGED
        {
            RECT w;
            if (!positionChanging && !Zoomed && !Minimized(Handle) && GetWindowRect(Handle, out w)) normalSize = new Size(w.Right - w.Left, w.Bottom - w.Top);
            positionChanging = true;
            try { base.WndProc(ref m); } finally { positionChanging = false; }
            return;
        }
        if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
        {
            // the first rectangle of NCCALCSIZE_PARAMS: Windows takes its borders off every side, then the top goes back
            var r = (RECT)Marshal.PtrToStructure(m.LParam, typeof(RECT));
            int top = r.Top;
            var proposed = r;
            base.WndProc(ref m);
            r = (RECT)Marshal.PtrToStructure(m.LParam, typeof(RECT));
            if (Zoomed)
            {
                // maximized, the window hangs past the screen by its border: fit the page to the monitor's work area,
                // leaving a pixel for a taskbar that hides itself (or it couldn't be brought back)
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
                if (GetMonitorInfo(MonitorFromRect(ref proposed, 2), ref mi))   // (where it is going: moved to another screen, it is still on the old one)
                {
                    r = mi.rcWork;
                    if (r.Top == mi.rcMonitor.Top && r.Bottom == mi.rcMonitor.Bottom && r.Left == mi.rcMonitor.Left && r.Right == mi.rcMonitor.Right) r.Bottom -= 1;
                }
            }
            else r.Top = top;
            Marshal.StructureToPtr(r, m.LParam, false);
            m.Result = IntPtr.Zero;
            return;
        }
        if (m.Msg == Chrome.WM_NCHITTEST)
        {
            base.WndProc(ref m);
            int hit = (int)m.Result;
            var p = PointToClient(new Point((short)((long)m.LParam & 0xFFFF), (short)(((long)m.LParam >> 16) & 0xFFFF)));
            int edge = Theme.Px(6);
            bool normal = !Zoomed;
            // the top edge resizes (the other edges are still Windows' own); the strip below it moves the window
            if (normal && p.Y < edge && (hit == HTCLIENT || hit == HTLEFT || hit == HTRIGHT))
                m.Result = (IntPtr)(hit == HTLEFT || p.X < edge * 2 ? HTTOPLEFT : hit == HTRIGHT || p.X >= ClientSize.Width - edge * 2 ? HTTOPRIGHT : HTTOP);
            else if (hit == HTCLIENT && p.Y < Chrome.CaptionH) m.Result = (IntPtr)HTCAPTION;
            return;
        }
        base.WndProc(ref m);
    }

    // ================= reading and saving =================

    HashSet<string> wallHas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // keys Wallpaper.ini holds, even empty
    void Reload()
    {
        inc = Files.ReadPanel();   // (the wallpaper settings from Wallpaper.ini)
        wallHas = new HashSet<string>(Files.ReadPairs(Files.Wall).Keys, StringComparer.OrdinalIgnoreCase);
        ini = Files.ReadPairs(Files.Ini);
        // (changes on their way to Loopscape: shown as they will be, not as the files still say)
        foreach (var kv in pending)
        {
            string where = kv.Key.Substring(0, kv.Key.IndexOf('|')), key = kv.Key.Substring(where.Length + 1);
            if (where == "panel") { inc[key] = kv.Value.Value; if (Files.IsWallKey(key)) wallHas.Add(key); } else ini[key] = kv.Value.Value;
        }
        searchIndex = null;   // (pages may read differently now)
    }
    // "where|key": the newest change of it sent and not answered yet (its number, its value)
    readonly Dictionary<string, KeyValuePair<int, string>> pending = new Dictionary<string, KeyValuePair<int, string>>(StringComparer.OrdinalIgnoreCase);
    int pendingNo;

    // the files whose changes the window shows (the last is the styles folder), checked every second
    string[] watched;
    string[] Watched()
    {
        return watched ?? (watched = new[] {
            Files.Inc, Files.Ini, Path.Combine(Files.State, "wallstatus.txt"), Path.Combine(Files.State, "wallscreens.txt"), Path.Combine(Files.State, "updatestatus.txt"),
            Path.Combine(Files.State, "weathernow.txt"), Path.Combine(Files.State, "weatherdns.txt"),
            Path.Combine(Files.Res, "Profile1.ini"), Path.Combine(Files.Res, "Profile2.ini"), Path.Combine(Files.Res, "Profile3.ini"),
            Path.Combine(Files.Dir, "ColorSets.txt"), Path.Combine(Files.Colors, "colors.txt"), Files.Wall, Files.Styles });
    }
    // Each watched file's date, read once a second for both the page and the accent color (Poll)
    Dictionary<string, long> ReadStamps()
    {
        var now = new Dictionary<string, long>();
        foreach (string p in Watched())
            now[p] = p != Files.Styles ? Files.Stamp(p) : Directory.Exists(p) ? Directory.GetLastWriteTimeUtc(p).Ticks : 0;
        return now;
    }
    bool RememberStamps() { return RememberStamps(ReadStamps()); }
    bool RememberStamps(Dictionary<string, long> now)
    {
        bool changed = false;
        foreach (var kv in now)
        {
            long old;
            if (!stamps.TryGetValue(kv.Key, out old) || old != kv.Value) changed = true;
            stamps[kv.Key] = kv.Value;
        }
        return changed;
    }

    // The accent color follows the wallpaper on screen (Theme.SetAccentFrom), looked at every second: worked out again
    // when a file that picks the picture changed (force: the settings were just read again), the picture itself
    // changed, or it's still loading
    string accentFor, accentWant, accentStamps, accentStill;
    long accentStillStamp;
    int accentTries;
    void UpdateAccent(Dictionary<string, long> now, bool force)
    {
        string sig = now[Path.Combine(Files.State, "wallstatus.txt")] + "|" + now[Files.Inc] + "|" + now[Files.Wall] + "|" + now[Files.Ini] + "|" +
                     now[Path.Combine(Files.Colors, "colors.txt")];
        if (!force && sig == accentStamps && (accentStill == null || Files.Stamp(accentStill) == accentStillStamp)) return;
        string style = PlayingStyle(), still = style.Length > 0 ? StillOf(style) : null;
        long stamp = still != null ? Files.Stamp(still) : 0;
        string key = still + "|" + stamp;
        if (key != accentWant) { accentWant = key; accentTries = 0; }
        if (key != accentFor)
        {
            Bitmap img = null;
            if (stamp != 0)
            {
                img = Thumbs.Get(still) as Bitmap;
                // still loading: the next look gets it. A picture that hasn't come in 10 seconds won't: blue meanwhile.
                if (img == null && ++accentTries < 10) return;
            }
            accentFor = key;
            if (Theme.SetAccentFrom(img)) Invalidate(true);
        }
        accentStamps = sig; accentStill = still; accentStillStamp = stamp;
    }

    // Something changed the files (the tray menu, Loopscape, a widget): show it
    void Poll()
    {
        if (!Visible || WindowState == FormWindowState.Minimized) return;
        var now = ReadStamps();
        UpdateAccent(now, false);   // (also while typing or in a menu: it only repaints)
        // Loopscape started since a command found it away: said no longer (looked at every few seconds)
        if (loopscapeAway && ++awayChecks % 3 == 0 && LoopscapeLink.LoopscapeRunning())
        {
            loopscapeAway = false;
            pageStamp++;   // (kept pages say it isn't running)
            if (page == "Wallpaper") RebuildSoon();
        }
        if (modal > 0 || dragging) return;
        // (the monitors changed: laid out again, when it won't take away a menu or what's being typed)
        bool monitorsNow = monitorsDirty && !(ActiveControl is ComboBox && ((ComboBox)ActiveControl).DroppedDown) && !(ActiveControl is TextBox && content.ContainsFocus);
        if (monitorsNow) { monitorsDirty = false; Reload(); Rebuild(); return; }
        var f = ActiveControl as ComboBox;
        if (f != null && f.DroppedDown) return;
        // (typing in the page: later, as laying it out again would take the box away; the sidebar's search box
        // stays put, so it doesn't hold changes up)
        if (ActiveControl is TextBox && content.ContainsFocus) return;
        if (!RememberStamps(now)) return;
        Reload();
        UpdateAccent(now, true);   // (with the settings just read)
        Rebuild();
    }

    // A toast: warn for a problem (it stays until closed), else a note that something was done (it goes by itself).
    // Only what the page doesn't show by itself: no "Downloading..." while a tile says so.
    void Say(string text, bool warn)
    {
        if (string.IsNullOrEmpty(text)) return;
        toast.Show(text, warn);
    }

    string Inc(string key, string def)
    {
        string v;
        return inc.TryGetValue(key, out v) && v.Length > 0 ? v : def;
    }
    // The wallpaper picked: Settings.inc's WallpaperMode, or on a PC without the widgets (no Settings.inc), what
    // Loopscape.ini plays (Updates.cs SaveWallpaperModeInIni): a rotation, or one video
    string WallMode()
    {
        if (inc.ContainsKey("WallpaperMode")) return Inc("WallpaperMode", "rotate");
        if (IniValue("rotate", "").Length > 0) return "rotate";
        string name = Path.GetFileNameWithoutExtension(IniValue("video", ""));
        return name.Length == 0 ? "rotate" : name.Equals("loop", StringComparison.OrdinalIgnoreCase) ? "gradient" : name.ToLowerInvariant();
    }

    string IniValue(string key, string def)
    {
        string v;
        return ini.TryGetValue(key, out v) && v.Length > 0 ? v : def;
    }

    // Saves a setting: through Loopscape, or into the file itself when Loopscape isn't running. False if it wasn't
    // saved (the page is then shown again with what the files hold).
    bool Set(string where, string key, string value) { return SetMany(where, key, value); }

    // Settings that belong together (key, value, key, value...), saved in one write: the window shows them at once,
    // and Loopscape is told meanwhile. False only when they can't be sent at all.
    bool SetMany(string where, params string[] kv)
    {
        foreach (string x in kv)
            if (x == null || x.IndexOfAny(new[] { '\t', '\r', '\n' }) >= 0) { Say("Not saved: that can't be saved", true); return false; }
        string cmd = kv.Length == 2 ? "set " + where + " " + kv[0] + " " + kv[1] : "setmany " + where + " " + string.Join("\t", Pairs(kv).ToArray());
        return SendSetting(cmd, where, kv, kv.Length == 2 ? "set|" + where + "|" + kv[0] : null);
    }
    static IEnumerable<string> Pairs(string[] kv) { for (int i = 0; i + 1 < kv.Length; i += 2) yield return kv[i] + "=" + kv[i + 1]; }

    // A command that saves settings (kv: key, value...): shown in the window now, sent on the pipe's thread. If
    // Loopscape isn't running, the file is written there instead.
    bool SendSetting(string cmd, string where, string[] kv, string merge)
    {
        int no = ++pendingNo;
        // (the files' dates aren't taken in here: a change from elsewhere not looked at yet must still be read)
        for (int i = 0; i + 1 < kv.Length; i += 2)
        {
            pending[where + "|" + kv[i]] = new KeyValuePair<int, string>(no, kv[i + 1]);
            if (where == "panel") { inc[kv[i]] = kv[i + 1]; if (Files.IsWallKey(kv[i])) wallHas.Add(kv[i]); } else ini[kv[i]] = kv[i + 1];
        }
        searchIndex = null;
        string[] sent = (string[])kv.Clone();
        link.Send(cmd, true, merge, (l, r) => AfterSetting(l, r, where, sent), r => Settle(r, where, sent, no));
        return true;
    }

    // On the pipe's thread: an older Loopscape without setmany gets them one by one; none running: the file
    static Reply AfterSetting(LoopscapeLink l, Reply r, string where, string[] kv)
    {
        if (r.Outcome == Outcome.Error && r.Text == "unknown command" && kv.Length > 2)
        {
            int from = 0;
            for (; from + 1 < kv.Length; from += 2)
            {
                r = l.Send("set " + where + " " + kv[from] + " " + kv[from + 1], true);
                if (!r.Ok) break;   // (Absent: the rest are written below; anything else stops here)
            }
            // (only the ones Loopscape didn't take: one taken and then changed again elsewhere isn't written over)
            if (from > 0 && from < kv.Length) { var rest = new string[kv.Length - from]; Array.Copy(kv, from, rest, 0, rest.Length); kv = rest; }
        }
        if (r.Outcome != Outcome.Absent) return r;
        // each key to its own file (the wallpaper's in Wallpaper.ini), each file in one write
        var byFile = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i + 1 < kv.Length; i += 2)
        {
            string path = where != "panel" ? Files.Ini : Files.IsWallKey(kv[i]) ? Files.Wall : Files.Inc;
            List<string> list;
            if (!byFile.TryGetValue(path, out list)) byFile[path] = list = new List<string>();
            list.Add(kv[i]); list.Add(kv[i + 1]);
        }
        foreach (var f in byFile)
        {
            string err = Files.Locked(() => Files.SetLines(f.Key, f.Value.ToArray(), where == "ini"));
            if (err != null) return new Reply(Outcome.Error, err);
        }
        // a widget shown or hidden: Loopscape would tell Rainmeter, so do it here
        for (int i = 0; i + 1 < kv.Length; i += 2)
            if (where == "panel" && kv[i].StartsWith("Show")) Files.ShowWidget(kv[i].Substring(4), kv[i + 1] == "1");
        return r;
    }

    // Back on the window's thread: what became of it. A change made again since (a newer number) is left alone.
    void Settle(Reply r, string where, string[] kv, int no)
    {
        var current = new List<int>();
        for (int i = 0; i + 1 < kv.Length; i += 2)
        {
            KeyValuePair<int, string> p;
            string k = where + "|" + kv[i];
            if (pending.TryGetValue(k, out p) && p.Key == no) { pending.Remove(k); current.Add(i); }
        }
        switch (r.Outcome)
        {
            case Outcome.Ok:
            case Outcome.Absent:
                if (r.Outcome == Outcome.Ok) loopscapeAway = false;
                else
                {
                    loopscapeAway = true;
                    if (!toldAway) { toldAway = true; Say("Loopscape isn't running: changes apply when it starts", false); }
                }
                Reconcile();
                return;
            case Outcome.Error:
                Say("Not saved: " + r.Text, true);
                break;
            default:
                Say("No answer from Loopscape: maybe not saved", true);
                break;
        }
        // the page shows what the files hold (with changes still on their way)
        Reload();
        pageStamp++;
        RebuildSoon();
    }

    // Saved: the files read again (another program may have changed another key in the same file meanwhile), the
    // changes still on their way over them; the page is laid out again only if that shows something new
    void Reconcile()
    {
        var oldInc = inc; var oldIni = ini;
        Reload();
        RememberStamps();
        if (!SameValues(oldInc, inc) || !SameValues(oldIni, ini)) { pageStamp++; RebuildSoon(); }
    }
    static bool SameValues(Dictionary<string, string> a, Dictionary<string, string> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var kv in a) { string v; if (!b.TryGetValue(kv.Key, out v) || v != kv.Value) return false; }
        return true;
    }

    bool toldAway;   // (said once a session, not at every change)

    // A command that does something (next wallpaper, update, a profile): never written to a file, never sent twice
    void Command(string command, bool repeatable, string whenAway) { Command(command, repeatable, whenAway, null); }
    // then: on the window's thread once Loopscape answers (after the toast, if any)
    void Command(string command, bool repeatable, string whenAway, Action<Reply> then)
    {
        link.Send(command, repeatable, null, null, r =>
        {
            if (r.Outcome == Outcome.Absent) { loopscapeAway = true; Say(whenAway, true); }
            else if (r.Outcome == Outcome.Error) Say("Failed: " + r.Text, true);
            else if (r.Outcome == Outcome.Unknown) Say("No answer from Loopscape", true);
            else loopscapeAway = false;
            if (then != null) then(r);
        });
    }

    // ================= sidebar and pages =================

    AnimatedLogo logo;

    // The sidebar is wide (logo, search box, each page's icon and name) or narrow (the icons alone, each name as a
    // tooltip); the button at its top switches, and the choice is kept (sidebar.txt)
    bool sideNarrow = Theme.Pref("sidebar.txt", "wide", "wide", "narrow") == "narrow";
    int SideWidth { get { return sideNarrow ? NarrowWidth : WideWidth; } }
    readonly ToolTip sideTips = DarkTips();
    // The narrow sidebar's names, in the window's colors (Windows draws its own light)
    static ToolTip DarkTips()
    {
        var t = new ToolTip { OwnerDraw = true, InitialDelay = 400 };
        t.Popup += (s, e) =>
        {
            var sz = TextRenderer.MeasureText(t.GetToolTip(e.AssociatedControl), Theme.Body);
            e.ToolTipSize = new Size(sz.Width + Theme.Px(16), sz.Height + Theme.Px(10));
        };
        t.Draw += (s, e) =>
        {
            using (var b = new SolidBrush(Theme.Card)) e.Graphics.FillRectangle(b, e.Bounds);
            using (var p = new Pen(Theme.Stroke)) e.Graphics.DrawRectangle(p, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
            TextRenderer.DrawText(e.Graphics, e.ToolTipText, Theme.Body, e.Bounds, Theme.Text,
                                  TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        };
        return t;
    }
    static readonly Dictionary<string, string> PageIcons = new Dictionary<string, string> {
        { "Wallpaper", "photo" }, { "Colors", "palette" }, { "Playback", "player-play" }, { "Profiles", "user-circle" },
        { "Widgets", "apps" }, { "Look", "eye" }, { "Time & Weather", "sun" }, { "Placement", "arrows-move" },
        { "Window", "browser" }, { "About", "info-circle" } };
    // the pages that belong to the one above them (Wallpaper's, the widgets'): set in a little in the wide sidebar
    static readonly HashSet<string> SubPages = new HashSet<string> { "Colors", "Playback", "Profiles", "Look", "Time & Weather", "Placement" };

    // The sidebar's controls, laid out by LayoutSide for any width between narrow and wide (so it can slide)
    NavButton sideToggle, searchButton;
    readonly List<Control> sideLines = new List<Control>();
    int NarrowWidth { get { return Theme.Px(60); } }
    int WideWidth { get { return Theme.Px(216); } }

    // Built for the width it ends at: narrow (icons alone, the search box an icon too) or wide. Everything keeps its
    // place in both, so the slide between them (ToggleSide) moves nothing but the right edge.
    AppMark sideMark;   // the app's icon, atop the narrow sidebar (where the wide one has the name)
    // The app's own icon (pixel art: scaled without smoothing), from the exe at the size closest above
    class AppMark : Drawn
    {
        protected internal override AccessibleRole DefaultRole { get { return AccessibleRole.Graphic; } }
        protected internal override string AccessAction() { return null; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, int[] ids, uint n, uint flags);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
        Bitmap pic;
        public AppMark() { Cursor = Cursors.Default; TabStop = false; }
        Bitmap Pic()
        {
            if (pic != null) return pic;
            int want = Width <= 32 ? 32 : Width <= 64 ? 64 : 256;
            var hs = new IntPtr[1]; var ids = new int[1];
            try
            {
                if (PrivateExtractIcons(Application.ExecutablePath, 0, want, want, hs, ids, 1, 0) == 1 && hs[0] != IntPtr.Zero)
                {
                    using (var ic = Icon.FromHandle(hs[0])) pic = ic.ToBitmap();
                    DestroyIcon(hs[0]);
                }
            }
            catch { }
            return pic;
        }
        protected override void OnSizeChanged(EventArgs e) { if (pic != null) { pic.Dispose(); pic = null; } base.OnSizeChanged(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Pic();
            if (p == null) return;
            e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
            e.Graphics.DrawImage(p, new Rectangle(0, 0, Width, Height));
        }
        protected override void Dispose(bool disposing) { if (disposing && pic != null) pic.Dispose(); base.Dispose(disposing); }
    }

    void BuildSide()
    {
        sideTips.RemoveAll();
        sideLines.Clear();
        sideToggle = new NavButton(sideNarrow ? "Expand" : "Collapse")
        {
            Name = "nav:toggle", IconName = sideNarrow ? "layout-sidebar-left-expand" : "layout-sidebar-left-collapse", IconOnly = sideNarrow
        };
        sideToggle.AccessibleName = sideNarrow ? "Expand sidebar" : "Collapse sidebar";
        sideToggle.AccessibleRole = AccessibleRole.PushButton;   // (not a page)
        sideToggle.Click += delegate { ToggleSide(); };
        if (sideNarrow) sideTips.SetToolTip(sideToggle, "Expand");
        side.Controls.Add(sideToggle);
        if (sideNarrow)
        {
            logo = null;
            searchBox = null;
            sideMark = new AppMark { Name = "side:mark" };
            sideTips.SetToolTip(sideMark, "Loopscape");
            side.Controls.Add(sideMark);
            searchButton = new NavButton("Search settings") { Name = "nav:search", IconName = "search", IconOnly = true };
            searchButton.Click += delegate { WidenToSearch(); };
            sideTips.SetToolTip(searchButton, "Search  (Ctrl+F)");
            side.Controls.Add(searchButton);
        }
        else
        {
            searchButton = null;
            sideMark = null;
            logo = new AnimatedLogo
            {
                Font = Theme.Logo, BackColor = Theme.Side,
                StillPath = () => { string p = PlayingStyle(); return p.Length > 0 ? StillOf(p) : null; }
            };
            logo.Mode = Theme.Pref("windowlogo.txt", "ink", "still", "ink", "sky");
            side.Controls.Add(logo);
            searchBox = new PadBox
            {
                Text = searchTyped, MaxLength = 40, Font = Theme.Body,
                BackColor = Theme.Card, ForeColor = Theme.Text, AccessibleName = "Search settings"
            };
            var box = searchBox;
            // the grey words in the empty box (EM_SETCUEBANNER)
            box.HandleCreated += delegate { SendMessage(box.Handle, 0x1501, IntPtr.Zero, "Search settings  (Ctrl+F)"); };
            box.TextChanged += delegate { searchTyped = box.Text; searchTimer.Stop(); searchTimer.Start(); };
            box.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; searchTimer.Stop(); RunSearch(); NextFound(); }
                else if (e.KeyCode == Keys.Escape && box.Text.Length > 0) { e.SuppressKeyPress = true; box.Clear(); searchTimer.Stop(); RunSearch(); }
            };
            side.Controls.Add(box);
        }
        for (int g = 0; g < PageGroups.Length; g++)
        {
            if (g > 0)
            {
                var line = new Panel { BackColor = Theme.Line };   // a line between the groups
                side.Controls.Add(line);
                sideLines.Add(line);
            }
            foreach (string p in PageGroups[g])
            {
                string name = p, icon;
                PageIcons.TryGetValue(p, out icon);
                var b = new NavButton(name) { IconName = icon, IconOnly = sideNarrow, Sub = SubPages.Contains(p), AccessibleName = name };   // (named outright: "&" kept)
                b.Click += delegate { ShowPage(name); };
                if (sideNarrow) sideTips.SetToolTip(b, name);
                side.Controls.Add(b);
                navs[name] = b;
            }
        }
        LayoutSide(side.Width);
    }

    // Places the sidebar's controls for width w. The icons keep their place; names and the search box are cut by
    // the edge; the sub-pages' indent goes as the sidebar narrows.
    void LayoutSide(int w)
    {
        int pad = Theme.Px(8), rowH = Theme.Px(36);
        float open = Math.Max(0f, Math.Min(1f, (w - NarrowWidth) / (float)(WideWidth - NarrowWidth)));
        if (logo != null) logo.Bounds = new Rectangle(Theme.Px(22), Theme.Px(28), WideWidth - Theme.Px(30), Theme.Px(52));
        if (sideMark != null) { int d = Theme.Px(32); sideMark.Bounds = new Rectangle((NarrowWidth - d) / 2, Theme.Px(38), d, d); }
        sideToggle.Bounds = new Rectangle(pad, Theme.Px(84), w - 2 * pad, rowH);
        int y = sideToggle.Bottom + Theme.Px(6);
        if (searchBox != null) searchBox.Bounds = new Rectangle(pad + Theme.Px(2), y, Math.Max(Theme.Px(36), w - 2 * pad - Theme.Px(4)), Theme.Px(32));
        if (searchButton != null) searchButton.Bounds = new Rectangle(pad, y - Theme.Px(2), w - 2 * pad, rowH);
        y += Theme.Px(42);
        int line = 0;
        for (int g = 0; g < PageGroups.Length; g++)
        {
            if (g > 0)
            {
                if (line < sideLines.Count) sideLines[line++].Bounds = new Rectangle(Theme.Px(14), y + Theme.Px(6), w - Theme.Px(28), 1);
                y += Theme.Px(14);
            }
            foreach (string p in PageGroups[g])
            {
                Control c;
                if (!navs.TryGetValue(p, out c)) continue;
                var b = (NavButton)c;
                b.Bounds = new Rectangle(pad, y, w - 2 * pad, rowH);
                int indent = b.Sub ? (int)(Theme.Px(14) * open) : 0;
                if (b.Indent != indent) { b.Indent = indent; b.Invalidate(); }
                y += Theme.Px(38);
            }
        }
    }

    // The narrow sidebar's search icon, and Ctrl+F there: widen it, then the search box
    void WidenToSearch()
    {
        if (!sideNarrow) { if (searchBox != null) { searchBox.Focus(); searchBox.SelectAll(); } return; }
        ToggleSide(delegate { if (searchBox != null) { searchBox.Focus(); searchBox.SelectAll(); } });
    }

    // Narrow <-> wide, at once (a slide felt slow). A still picture of the window covers it while the sidebar and page
    // are laid out again underneath, then goes: the change shows in one go, nothing drawn half done. then: run after.
    bool switching;
    void ToggleSide() { ToggleSide(null); }
    void ToggleSide(Action then)
    {
        if (switching) return;
        switching = true;
        bool toNarrow = !sideNarrow;
        Theme.SavePref("sidebar.txt", toNarrow ? "narrow" : "wide");
        content.StopGlide();
        StillCover cover = null;
        try
        {
            if (WindowState != FormWindowState.Minimized && Visible && ClientSize.Width > 0 && ClientSize.Height > 0)
            {
                var shot = ClientShot();
                if (shot != null)
                {
                    cover = new StillCover(shot) { Bounds = ClientRectangle };
                    Controls.Add(cover);
                    cover.BringToFront();
                    cover.Refresh();
                }
            }
        }
        catch { if (cover != null) { cover.Dispose(); cover = null; } }
        try
        {
            Freeze(side); Freeze(pageHost);
            sideNarrow = toNarrow;
            side.Width = toNarrow ? NarrowWidth : WideWidth;   // (first: the rows are laid out for the sidebar's width)
            RedoSide();
            PerformLayout();
            Rebuild();
        }
        finally
        {
            SendMessage(side.Handle, 0x000B, (IntPtr)1, IntPtr.Zero);
            SendMessage(pageHost.Handle, 0x000B, (IntPtr)1, IntPtr.Zero);
            if (cover != null) { Controls.Remove(cover); cover.Dispose(); }
            Redraw(this);
            switching = false;
        }
        if (sideToggle != null) sideToggle.Focus();
        if (then != null) then();
    }

    // The window's inside as it is on screen, into a picture (PrintWindow: the client area, fully drawn)
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    Bitmap ClientShot()
    {
        var b = new Bitmap(ClientSize.Width, ClientSize.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        bool ok;
        using (var g = Graphics.FromImage(b))
        {
            IntPtr dc = g.GetHdc();
            try { ok = PrintWindow(Handle, dc, 0x1 | 0x2); }   // PW_CLIENTONLY | PW_RENDERFULLCONTENT
            finally { g.ReleaseHdc(dc); }
        }
        if (ok) return b;
        b.Dispose();
        return null;
    }

    // A picture over the whole window, for the moment it's laid out again
    class StillCover : Control
    {
        readonly Bitmap shot;
        public StillCover(Bitmap shot)
        {
            this.shot = shot;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
        }
        protected override void OnPaint(PaintEventArgs e) { e.Graphics.DrawImageUnscaled(shot, 0, 0); }
        protected override void Dispose(bool disposing) { if (disposing) shot.Dispose(); base.Dispose(disposing); }
    }

    // ---- search: the box above the pages ----
    // What's typed is looked for on every page. Each page's name shows how many things on it match (a page with none is
    // dimmed), the page you're on marks each match like a highlighter, and Enter goes to the next page with a match.
    TextBox searchBox;
    string searchTyped = "";   // the box's text (kept when the sidebar is built again for another font)
    string search = "";        // what's looked for: the box's text, trimmed, at least 2 letters ("" = no search)
    Dictionary<string, List<string>> searchIndex;   // page -> each control's words, read when needed (SearchIndex)
    readonly System.Windows.Forms.Timer searchTimer = new System.Windows.Forms.Timer { Interval = 200 };
    readonly List<Control> found = new List<Control>();   // what's marked on the page shown, in page order
    bool indexing;

    void RunSearch()
    {
        string q = searchTyped.Trim();
        if (q.Length < 2) q = "";   // (one letter is in nearly everything)
        if (q == search) return;
        search = q;
        CountFound(true);
        if (search.Length > 0 && FoundOn(page) == 0)
        {
            string to = Pages.FirstOrDefault(p => FoundOn(p) > 0);
            if (to != null) { ShowPage(to); ScrollToFound(0); return; }
        }
        Rebuild();
        ScrollToFound(0);
    }

    int FoundOn(string p)
    {
        Control c;
        return navs.TryGetValue(p, out c) ? Math.Max(0, ((NavButton)c).Found) : 0;
    }

    // Each page's count beside its name, and a line saying how it went
    // announce: say how it went even over a warning (a new search); else a warning on the status line stays
    void CountFound(bool announce)
    {
        if (search.Length > 0 && searchIndex == null) SearchIndex();
        int total = 0, pages = 0;
        foreach (var kv in navs)
        {
            int n = -1;
            List<string> texts;
            if (search.Length > 0) n = searchIndex != null && searchIndex.TryGetValue(kv.Key, out texts) ? texts.Count(t => Marks.Has(t, search)) : 0;
            var b = (NavButton)kv.Value;
            if (b.Found != n) { b.Found = n; b.AccessibleDescription = n > 0 ? n + (n == 1 ? " match" : " matches") : null; b.Invalidate(); }
            if (n > 0) { total += n; pages++; }
        }
        if (searchBox != null)
            searchBox.AccessibleDescription = search.Length == 0 ? null : total == 0 ? "No matches" : total + (total == 1 ? " match" : " matches");
    }

    // Every page laid out once, unseen, into a scratch panel, to read its words: labels, tile names and notes, buttons,
    // each list's choices. (The pages build from what's in the files, so nothing else is kept from them.)
    void SearchIndex()
    {
        if (indexing) return;
        indexing = true;
        var real = content;
        Action keepCity = saveCityNow;
        string keepColors = colorStyle;
        int keepX = x0, keepY = y, keepW = width;
        bool keepGroup = groupStarted;
        // (the builders also let go of drafts and questions that don't fit what they find: none of that is real here)
        int keepCode = codeFor, keepAskRow = askRow, keepAskAt = askAt, keepAskSel = askSel;
        string keepCodeText = codeText, keepCodeFrom = codeFrom, keepCodeStyle = codeStyle,
               keepEntryFor = entryFor, keepEntryText = entryText, keepEntryFrom = entryFrom, keepEntryStyle = entryStyle, keepEntryColors = entryColors,
               keepAskKind = styleAskKind, keepAskId = styleAskId, keepStrip = stripFor, keepFocus = focusNext,
               keepAsk = askKind, keepAskText = askText, keepAskFrom = askFrom;
        bool keepEntryOpened = entryOpened, keepStripOpened = stripOpened, keepNextAsk = nextRowAsk;
        var keepLastRow = lastRow;
        var keepGridStrip = gridStrip;
        var keepTags = new HashSet<string>(styleTags);
        var index = new Dictionary<string, List<string>>();
        try
        {
            foreach (string p in Pages)
            {
                var scratch = new ScrollBox { Size = real.Size };
                content = scratch;
                x0 = Theme.Px(32);
                width = Math.Max(Theme.Px(480), real.Width - 2 * x0 - SystemInformation.VerticalScrollBarWidth);
                y = Theme.Px(2);
                groupStarted = false;
                var texts = new List<string>();
                try { BuildPage(p); ReadWords(scratch, texts); }
                catch { }
                finally { DisposeAll(scratch); }
                index[p] = texts;
            }
            searchIndex = index;
        }
        finally
        {
            content = real;
            saveCityNow = keepCity;   // (the scratch Options page set it to its own city box)
            colorStyle = keepColors;
            x0 = keepX; y = keepY; width = keepW; groupStarted = keepGroup;
            codeFor = keepCode; codeText = keepCodeText; codeFrom = keepCodeFrom; codeStyle = keepCodeStyle;
            entryFor = keepEntryFor; entryText = keepEntryText; entryFrom = keepEntryFrom; entryStyle = keepEntryStyle; entryColors = keepEntryColors; entryOpened = keepEntryOpened;
            styleAskKind = keepAskKind; styleAskId = keepAskId; stripFor = keepStrip; stripOpened = keepStripOpened; focusNext = keepFocus;
            askRow = keepAskRow; askAt = keepAskAt; askSel = keepAskSel; askKind = keepAsk; askText = keepAskText; askFrom = keepAskFrom;
            nextRowAsk = keepNextAsk; lastRow = keepLastRow; gridStrip = keepGridStrip;
            styleTags.Clear(); styleTags.UnionWith(keepTags);
            indexing = false;
        }
    }

    // A scratch page and everything on it, the menus of its tiles too (they aren't its children)
    static void DisposeAll(Control c)
    {
        DisposeMenus(c);
        c.Dispose();   // (and its children)
    }
    static void DisposeMenus(Control c)
    {
        var menus = new List<ContextMenuStrip>();
        CollectMenus(c, menus);
        foreach (var m in menus) m.Dispose();
    }
    static void CollectMenus(Control c, List<ContextMenuStrip> into)
    {
        foreach (Control k in c.Controls)
        {
            if (k.ContextMenuStrip != null && !into.Contains(k.ContextMenuStrip)) into.Add(k.ContextMenuStrip);
            if (k.HasChildren) CollectMenus(k, into);
        }
    }

    static string WordsOf(Control c)
    {
        var t = c as Tile;
        if (t != null) return t.Title + (t.Note != null ? "\n" + t.Note : "");
        var ch = c as Choice;
        if (ch != null) { var all = new List<string>(); foreach (object o in ch.Items) all.Add(o.ToString()); return string.Join("\n", all); }
        var chip = c as Chip;
        if (chip != null) return chip.Caption;
        var lp = c as LinkPick;
        if (lp != null) return lp.Setting + "\n" + string.Join("\n", lp.Labels);
        if (c is Label || c is FlatButton || c is Words || c is TextLink) return c.Text;
        return null;   // (a typed box holds your own words; a switch's name is its row's label)
    }
    static void ReadWords(Control parent, List<string> into)
    {
        foreach (Control c in parent.Controls)
        {
            if (c.Tag == Filtered) continue;
            string w = WordsOf(c);
            if (!string.IsNullOrEmpty(w)) into.Add(w);
            if (c.HasChildren) ReadWords(c, into);
        }
    }

    // The page just laid out: what matches is marked
    void MarkFound(Control parent)
    {
        foreach (Control c in parent.Controls)
        {
            if (c.Tag == Filtered) continue;
            if (Marks.Has(WordsOf(c), search))
            {
                found.Add(c);
                var l = c as Label;
                if (l != null) Marks.Mark(l, () => search);
                var t = c as Tile;
                if (t != null) t.Mark = search;
                var ch = c as Choice;
                if (ch != null) ch.Mark = search;
                var chip = c as Chip;
                if (chip != null) chip.Mark = search;
                var fb = c as FlatButton;
                if (fb != null) fb.Mark = search;
                var lp = c as LinkPick;
                if (lp != null) { lp.Mark = search; lp.Invalidate(); }
                var wd = c as Words;
                if (wd != null) { wd.Mark = search; wd.Invalidate(); }
            }
            if (c.HasChildren) MarkFound(c);
        }
    }

    // A part shown again after a filter hid it: its matches counted again (they were marked when it was made)
    void CountAgain(Control parent)
    {
        foreach (Control c in parent.Controls)
        {
            if (c.Tag != Filtered && !found.Contains(c) && Marks.Has(WordsOf(c), search)) found.Add(c);
            if (c.HasChildren) CountAgain(c);
        }
    }

    int TopOnPage(Control c)
    {
        int top = 0;
        for (; c != null && c != content; c = c.Parent) top += c.Top;
        return top - content.AutoScrollPosition.Y;
    }
    // Scrolls the n-th match into view (when it isn't)
    void ScrollToFound(int n)
    {
        if (found.Count == 0) return;
        var c = found.OrderBy(TopOnPage).ElementAt(Math.Min(n, found.Count - 1));
        int top = TopOnPage(c), seen = -content.AutoScrollPosition.Y;
        if (top >= seen + StickyCover() && top + c.Height <= seen + content.ClientSize.Height) return;
        content.AutoScrollPosition = new Point(0, Math.Max(0, top - Theme.Px(80) - StickyCover()));
    }

    // Enter in the search box: the next page with a match (or, with matches on this page only, its first one)
    void NextFound()
    {
        if (search.Length == 0) return;
        int at = Array.IndexOf(Pages, page);
        for (int i = 1; i < Pages.Length; i++)
        {
            string p = Pages[(at + i) % Pages.Length];
            if (FoundOn(p) > 0) { ShowPage(p); ScrollToFound(0); return; }
        }
        ScrollToFound(0);
    }

    class NavButton : Drawn
    {
        public bool Current;
        public int Found = -1;   // a search is on: how many things on the page match (0: the name is dimmed), else -1
        public string IconName;  // Icons.cs
        public bool IconOnly;    // the narrow sidebar: the icon alone, in the middle
        public int Indent;       // set in this far (LayoutSide)
        public bool Sub;         // a page that belongs to the one above it: set in, in the wide sidebar
        public NavButton(string text) { Text = text; Font = Theme.Body; TabStop = true; AccessibleName = text; }
        protected internal override AccessibleRole DefaultRole { get { return AccessibleRole.PageTab; } }
        protected internal override AccessibleStates AccessStates() { return Current ? AccessibleStates.Selected : AccessibleStates.None; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Smooth(g);
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            if (Current || hot)
                using (var p = Theme.Round(r, Theme.Px(6)))
                using (var b = new SolidBrush(Current ? Theme.Selected : Color.FromArgb(30, 33, 39))) g.FillPath(b, p);
            // the page you're on: a filled row and a brighter, heavier name (no marker bar)
            if (Focused && ShowFocusCues)
                using (var p = Theme.Round(r, Theme.Px(6)))
                using (var pen = new Pen(Theme.Accent, Theme.Px(1.5f))) g.DrawPath(pen, p);
            Color ink = Found == 0 ? Theme.Faint : Current || (IconOnly && hot) ? Theme.Text : Theme.Sub;
            int ic = Theme.Px(20);
            if (IconOnly)
            {
                Icons.Draw(g, IconName, new RectangleF(Theme.Px(12), (Height - ic) / 2f, ic, ic), ink);
                if (Found > 0)   // a dot: this page has matches (the count is in the wide sidebar)
                    using (var b = new SolidBrush(Marks.Back)) g.FillEllipse(b, Width - Theme.Px(13), Theme.Px(5), Theme.Px(8), Theme.Px(8));
                return;
            }
            int tx = Theme.Px(16) + Indent;
            if (IconName != null)
            {
                Icons.Draw(g, IconName, new RectangleF(Theme.Px(12) + Indent, (Height - ic) / 2f, ic, ic), ink);
                tx = Theme.Px(42) + Indent;
            }
            TextRenderer.DrawText(g, Text, Current ? Theme.Bold : Font, new Rectangle(tx, 0, Width - tx, Height),
                                  ink, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            if (Found > 0)   // the count, in the highlighter's colors
            {
                string n = Found > 99 ? "99+" : Found.ToString(CultureInfo.InvariantCulture);
                var sz = TextRenderer.MeasureText(n, Theme.Small, Size.Empty, TextFormatFlags.NoPadding);
                int h = Theme.Px(18), w = Math.Max(h, sz.Width + Theme.Px(10));
                var pill = new Rectangle(Width - Theme.Px(10) - w, (Height - h) / 2, w, h);
                using (var p = Theme.Round(pill, h / 2))
                using (var b = new SolidBrush(Marks.Back)) g.FillPath(b, p);
                TextRenderer.DrawText(g, n, Theme.Small, pill, Marks.Fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
        }
        protected override bool IsInputKey(Keys k) { return k == Keys.Enter || k == Keys.Space || base.IsInputKey(k); }
        protected override void OnKeyUp(KeyEventArgs e) { if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) OnClick(EventArgs.Empty); base.OnKeyUp(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    }

    // the sidebar's page for a page (the ones opened from another page light that one)
    static string NavOf(string name) { return name == "Playlists" || name == "Monitors" ? "Wallpaper" : name == "Notices" ? "About" : name; }
    void ShowPage(string name)
    {
        // (a question or a typed draft open on the page being left: it isn't kept, as it's dropped below)
        if (page != name && (askRow != 0 || codeFor != NoCode || entryFor != null || styleAskId != null)) noKeep = true;
        if (page != name) { SaveSpeeds(); askRow = 0; askKind = askText = null; codeFor = NoCode; codeText = codeFrom = null; entryFor = entryText = entryFrom = null; styleAskKind = styleAskId = null; }
        bool other = page != name;
        page = name;
        foreach (var kv in navs) { ((NavButton)kv.Value).Current = kv.Key == NavOf(name); kv.Value.Invalidate(); }
        Rebuild(other);
    }

    bool rebuildQueued;
    void RebuildSoon()
    {
        if (rebuildQueued || !IsHandleCreated) return;
        rebuildQueued = true;
        BeginInvoke((MethodInvoker)delegate { rebuildQueued = false; Rebuild(); });
    }

    // Lays the page out again from the files: after each change (values, greyed-out rows, the lit tile all follow)
    void Rebuild() { Rebuild(false); }
    void Rebuild(bool top)
    {
        // Nothing is drawn while the page is taken down and laid out again: it changes on screen in one go
        // (else it flickers: blank, then scrolled to the top, then back)
        string focus = ActiveControl != null && content.ContainsFocus ? ActiveControl.Name : null;
        var was = content;
        bool frozen = Freeze(content);
        try { RebuildPage(top); }
        finally
        {
            if (frozen && !was.IsDisposed) SendMessage(was.Handle, 0x000B, (IntPtr)1, IntPtr.Zero);   // WM_SETREDRAW on
            if (content != was) frozen = false;   // (the new box draws as it's shown)
            SwapIn(was);
            // (once drawing is back on: a window that isn't drawn can't take the focus; before the redraw, so
            // the page shows up with its focus in one go)
            if (focusNext != null) { focus = focusNext; focusNext = null; }   // (a control the page asked for)
            if (!string.IsNullOrEmpty(focus))   // (a control with no name is not looked up: Find refuses an empty name)
            {
                var found = content.Controls.Find(focus, true);
                // (a style the search box or the pills hide now: the search box)
                if (found.Length > 0 && found[0].Tag == Filtered) found = content.Controls.Find("styles:search", true);
                if (found.Length > 0) found[0].Focus();
            }
            if (frozen) Redraw(content);
        }
    }

    // Stops a panel drawing until it's put back together (WM_SETREDRAW): true if it did
    bool Freeze(Control c)
    {
        if (!c.IsHandleCreated || !c.Visible) return false;
        SendMessage(c.Handle, 0x000B, IntPtr.Zero, IntPtr.Zero);
        return true;
    }
    // Draws it again, every control inside it into one picture first (WS_EX_COMPOSITED, for this draw only), so the
    // screen never catches it half done
    void Redraw(Control c)
    {
        int ex = GetWindowLong(c.Handle, -20);   // GWL_EXSTYLE
        bool set = (ex & 0x02000000) == 0;
        if (set) SetWindowLong(c.Handle, -20, ex | 0x02000000);
        try { RedrawWindow(c.Handle, IntPtr.Zero, IntPtr.Zero, 0x1 | 0x4 | 0x400 | 0x80 | 0x100); }   // INVALIDATE | ERASE | FRAME | ALLCHILDREN | UPDATENOW
        finally { if (set) SetWindowLong(c.Handle, -20, ex); }
    }
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    int builtWidth = -1;   // the page's width when it was last laid out

    // A page's box: the frame's size and a scroll bar's width more, so Windows' bar is out of sight (the slim one
    // goes over that edge)
    Rectangle PageBounds() { return new Rectangle(0, 0, pageHost.ClientSize.Width + SystemInformation.VerticalScrollBarWidth, pageHost.ClientSize.Height); }
    // A new box to build a page in, unseen until it's done (Rebuild shows it)
    ScrollBox NewPageBox()
    {
        var b = new ScrollBox { BackColor = Theme.Back, Bounds = PageBounds(), Visible = false };
        Theme.DarkScrollBars(b);
        pageHost.Controls.Add(b);
        return b;
    }
    // The page just built (or brought back) shown in place of the one before: the new box over the old one, then the
    // old one hidden, so there's no moment with neither. RebuildPage leaves the old one up for this.
    ScrollBox retiring;   // the old box, when it isn't kept
    void SwapIn(ScrollBox was)
    {
        if (content != was)
        {
            content.Visible = true;
            content.BringToFront();
            slimBar.BringToFront();
            slimBar.Follow(content);
            Thumbs.Owner = Previews.Owner = content;
            if (!was.IsDisposed) was.Visible = false;
        }
        if (retiring != null && retiring != content) RetireBox(retiring);
        retiring = null;
        UpdateSticky();
    }
    // A box no longer shown, freed once the click or tick that replaced it is over (it may be one of its own controls')
    void RetireBox(ScrollBox b)
    {
        if (b == null || b.IsDisposed) return;
        b.Visible = false;
        if (IsHandleCreated) BeginInvoke((MethodInvoker)delegate { if (!b.IsDisposed) { DisposeAll(b); } });
        else DisposeAll(b);
    }

    // ---- pages kept for going back to: each page is built in a box of its own. One left for another page is put
    // aside as it is, and comes back without being built again, as long as nothing has changed since (a rebuild of
    // any page, a change read from the files: pageStamp) and the window is as wide. Building a page makes a window for
    // each part, and so does taking them down one by one, which was most of a page switch (the Wallpaper page's ~80
    // parts: ~150 ms to build, ~70 to take down; a whole box hidden or shown: ~2 ms). ----
    class KeptPage { public ScrollBox Box; public int Stamp, Width; public string Sig; }
    // What a page shows besides the settings: which wallpaper's colors, which playlist or monitor is open, a question.
    // A kept page made for other than this is made again.
    string PageSig() { return colorStyle + "|" + playlistEdit + "|" + setupMonitor + "|" + stripFor + "|" + styleAskKind + "|" + styleAskId + "|" + askRow + "|" + askKind; }
    readonly Dictionary<string, KeptPage> kept = new Dictionary<string, KeptPage>();
    int pageStamp;          // goes up with every change: a kept page from before it is built again
    string builtPage;       // the page that's in content now
    string builtSig;        // and what it was made for (PageSig)
    bool noKeep;            // the page being left had a draft or question open (ShowPage drops those): not kept

    void ForgetKept()
    {
        foreach (var k in kept.Values) RetireBox(k.Box);
        kept.Clear();
    }

    void RebuildPage(bool top)
    {
        bool switching = top && builtPage != null && builtPage != page;
        if (!switching) { pageStamp++; ForgetKept(); }   // (the same page again: something changed)
        if (unsavedSpeeds.Count > 0) SaveSpeeds();   // (their sliders go with the page)
        content.StopGlide();
        Point scroll = content.AutoScrollPosition;
        var leaving = content;
        if (switching && !noKeep && search.Length == 0 && leaving.Controls.Count > 0)
        {
            KeptPage had;
            if (kept.TryGetValue(builtPage, out had)) RetireBox(had.Box);
            kept[builtPage] = new KeptPage { Box = leaving, Stamp = pageStamp, Width = builtWidth, Sig = builtSig };   // (as it was laid out)
        }
        else retiring = leaving;   // (freed once the new one is up: SwapIn)
        noKeep = false;
        builtPage = page;
        KeptPage back;
        if (switching && kept.TryGetValue(page, out back))
        {
            kept.Remove(page);
            if (back.Stamp == pageStamp && back.Width == pageHost.ClientSize.Width + SystemInformation.VerticalScrollBarWidth && search.Length == 0 && !back.Box.IsDisposed
                && back.Sig == PageSig())
            {
                builtSig = back.Sig;
                content = back.Box;
                content.AutoScrollPosition = Point.Empty;   // (a page opens at its top)
                builtWidth = content.Width;
                found.Clear();
                return;
            }
            RetireBox(back.Box);
        }
        content = NewPageBox();
        builtWidth = content.Width;
        content.SuspendLayout();
        x0 = Theme.Px(32);
        // (from the panel's whole width, so the layout doesn't shift when the scroll bar comes or goes)
        width = Math.Max(Theme.Px(480), content.Width - 2 * x0 - SystemInformation.VerticalScrollBarWidth);
        y = Theme.Px(2);
        groupStarted = false;
        try { BuildPage(page); }
        catch (Exception e) { AddText("Something went wrong drawing this page: " + e.Message, Theme.Warn); }
        builtSig = PageSig();   // (after: building may settle it, a monitor that's gone, a strip no longer there)
        AlignSwitches(content);
        // room at the bottom
        var end = new Panel { Name = "page:end", Location = new Point(0, y), Size = new Size(1, Theme.Px(24)), BackColor = Theme.Back };
        content.Controls.Add(end);
        NoMnemonics(content);   // names may hold "&" (Sun & moon, a profile's name): shown as it is
        found.Clear();
        if (search.Length > 0) MarkFound(content);
        content.ResumeLayout(true);
        // shown under the old box (still on top till Rebuild swaps them), so it can take the old one's scroll
        content.Visible = true;
        if (!top) content.AutoScrollPosition = new Point(-scroll.X, -scroll.Y);
        // the counts beside the page names follow a change (read again after one: Reload, Remember)
        if (search.Length > 0 && searchIndex == null && !indexing) CountFound(false);
        if (slimBar != null) slimBar.Invalidate();   // (the page's new length)
    }

    void BuildPage(string p)
    {
        switch (p)
        {
            case "Wallpaper": BuildWallpaper(); break;
            case "Colors": BuildColors(); break;
            case "Playback": BuildPlayback(); break;
            case "Widgets": if (widgets) BuildWidgets(); else BuildGetWidgets(); break;
            case "Time & Weather": BuildClockWeather(); break;
            case "Placement": BuildPlacement(); break;
            case "Window": BuildWindowPage(); break;
            case "Look": BuildLook(); break;
            case "Profiles": BuildProfiles(); break;
            case "About": BuildAbout(); break;
            case "Playlists": BuildPlaylists(); break;   // (these two are opened from the Wallpaper page, not the sidebar)
            case "Monitors": BuildMonitorSetup(); break;
            case "Notices": BuildNotices(); break;   // (from About)
        }
    }

    static void NoMnemonics(Control parent)
    {
        foreach (Control c in parent.Controls)
        {
            var l = c as Label;
            if (l != null) l.UseMnemonic = false;
            var fb = c as FlatButton;
            if (fb != null) fb.OnCard = parent is CardPanel || parent is RowPanel || parent is StripPanel || (parent != null && (parent.Parent is RowPanel || parent.Parent is StripPanel));
            // names for screen readers (and UI tests): a tile by its title, a chip by its color's name
            var t = c as Tile;
            if (t != null && t.AccessibleName == null) { t.AccessibleName = t.Text = t.Title; t.AccessibleRole = AccessibleRole.PushButton; }
            var ch = c as Chip;
            if (ch != null && ch.AccessibleName == null) { ch.AccessibleName = ch.Text = "Color " + ch.Caption; ch.AccessibleRole = AccessibleRole.PushButton; }
            if (c is Switch) c.AccessibleRole = AccessibleRole.CheckButton;
            // (Windows reads a name's "&" as a shortcut mark and drops it: "Day & night" was read "Day night")
            if (c.AccessibleName == null && c.Text.IndexOf('&') >= 0) c.AccessibleName = c.Text;
            if (c.HasChildren) NoMnemonics(c);
        }
    }

    // ---- laying out a page: a cursor down the page ----
    int x0, y, width;
    bool groupStarted;

    // The page's name, alone: what each setting does is said beside it
    void PageTitle(string title)
    {
        // (a long name, a playlist's, wraps within the page rather than running off it)
        var t = new Label { Text = title, Font = Theme.Title, ForeColor = Theme.Text, AutoSize = true, MaximumSize = new Size(width, 0), Location = new Point(x0 - Theme.Px(2), y) };
        content.Controls.Add(t);
        y = t.Bottom + Theme.Px(Space.XL);
    }

    // A group's heading, with a thin line above every group but the first
    Label Heading(string text)
    {
        // (its rows sit on a card under it: the cards keep the groups apart, no line between them)
        if (groupStarted) y += Theme.Px(Space.XL);
        groupStarted = true;
        var h = new Label { Text = text, Font = Theme.Head, ForeColor = Theme.Sub, AutoSize = true, Location = new Point(x0 + Theme.Px(Space.XS), y) };
        content.Controls.Add(h);
        y = h.Bottom + Theme.Px(Space.S);
        return h;
    }

    // ---- a page's opening sentence: plain words with a few quick choices in them (PickWord), wrapped to the page ----
    // parts: strings (words) and controls (a PickWord, a TextLink). Punctuation at a string's start follows the control
    // before it with no space.
    void Sentence(params object[] parts)
    {
        var f = Theme.Lead;
        Func<string, int> measure = t => Theme.Measure(t, f, Words.Flags).Width;
        int space = measure("a a") - measure("aa");
        int lineH = Theme.Measure("Ag", f, Words.Flags).Height, lead = Theme.Px(Space.S);
        int pad = Theme.Px(Space.XS) / 2;   // (a choice's room for its focus ring, either side of its words)
        int x = x0, top = y, right = x0 + width;
        Action newLine = () => { x = x0; top += lineH + lead; };
        Action<string> words = run =>
        {
            if (run.Length == 0) return;
            var w = new Words(run, f, Theme.Text) { Location = new Point(x, top) };
            content.Controls.Add(w);
            w.BringToFront();   // (over the edge of a choice before it)
            x += w.Width;
        };
        foreach (object part in parts)
        {
            var c = part as Control;
            if (c != null)
            {
                int w = c.Width - 2 * pad;
                if (x > x0 && x + w > right) newLine();
                c.Location = new Point(x - pad, top - pad);
                content.Controls.Add(c);
                x += w;
                continue;
            }
            // words: as many on this line as fit, the rest on the next (a space before them unless they start with
            // punctuation, or the line does)
            string s = (string)part;
            bool startSpace = !(s.Length > 0 && ".,;:!?".IndexOf(s[0]) >= 0);
            string run = "";
            foreach (string word in s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string next = run.Length == 0 ? word : run + " " + word;
                int lead0 = run.Length == 0 && x > x0 && startSpace ? space : 0;
                if (x + lead0 + measure(next) > right && (run.Length > 0 || x > x0))
                {
                    if (run.Length > 0) { words(run); }
                    newLine();
                    run = word;
                    continue;
                }
                if (run.Length == 0) x += lead0;
                run = next;
            }
            words(run);
            x += space;   // (a space before the choice that follows)
        }
        y = top + lineH + Theme.Px(Space.XL);
    }

    // A quick choice in a sentence: a setting's value as a word, its other values in a menu (opts: value, label, ...)
    LinkPick PickWord(string key, string setting, string[] opts, string def)
    {
        string cur = Inc(key, def);
        var values = new List<string>();
        var labels = new List<string>();
        int sel = -1;
        for (int i = 0; i + 1 < opts.Length; i += 2)
        {
            if (opts[i] == cur) sel = values.Count;
            values.Add(opts[i]); labels.Add(opts[i + 1]);
        }
        if (sel < 0 && cur.Length > 0)
        {
            sel = values.Count; values.Add(cur);
            labels.Add(key == "WallRotateMinutes" ? cur + " minutes" : CustomLabel(key, cur));   // (a value of the user's own)
        }
        var p = new LinkPick(setting, labels.ToArray(), sel, Theme.Lead) { Name = "set:" + key };
        p.Click += delegate
        {
            var m = new DarkMenu();
            for (int i = 0; i < labels.Count; i++)
            {
                int k = i;
                var item = m.Add(labels[i], delegate
                {
                    if (values[k] == cur) return;
                    if (Set("panel", key, values[k])) { cur = values[k]; p.Index = k; p.Fit(); RebuildSoon(); }
                });
                item.Checked = k == p.Index;
            }
            ShowMenu(m, p);   // (freed once closed)
        };
        return p;
    }

    Label AddText(string text, Color color)
    {
        var l = new Label { Text = text, ForeColor = color, AutoSize = true, MaximumSize = new Size(width, 0), Location = new Point(x0, y) };
        content.Controls.Add(l);
        y = l.Bottom + Theme.Px(Space.S);
        return l;
    }

    // A row: label and hint on the left, the control on the right. hint may be null (the label says it all).
    // dimWhy: the row does nothing now, and why (shown in place of the hint).
    // Rows that follow each other make one card (a RowPanel each: the first rounds its top, the last its bottom, a
    // hairline between). A question with its answers (AskBand first) is a card of its own in the hover color.
    RowPanel lastRow;
    bool nextRowAsk;
    RowPanel Row(string label, string hint, Control control, string dimWhy)
    {
        bool ask = nextRowAsk;
        nextRowAsk = false;
        bool dim = dimWhy != null;
        string under = dim ? dimWhy : hint;
        int h = Theme.Px(under != null ? Size2.RowHint : Size2.Row);
        int pad = Theme.Px(Space.L);
        // too little room for the name beside the control (a narrow window, a wide font, a question's buttons): the
        // control goes under the words, and the row grows to hold it
        bool stack = control != null && control.Width + 2 * pad <= width &&
                     Theme.Measure(label ?? "", Theme.Body, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width > width - 3 * pad - control.Width;
        int textH = h;
        if (stack) h += control.Height + Theme.Px(Space.M) - (under != null ? 0 : Theme.Px(Space.M));
        bool joins = !ask && lastRow != null && !lastRow.IsDisposed && !lastRow.Ask && lastRow.Parent == content && lastRow.Bottom == y;
        var rp = new RowPanel { Location = new Point(x0, y), Size = new Size(width, h), First = !joins, Ask = ask, Stacked = stack };
        if (ask) rp.Margin = Padding.Empty;
        if (joins) { lastRow.Last = false; lastRow.Invalidate(); }
        Color fill = rp.Fill;
        // the words stop short of the control, and shorten with "..." rather than run into it
        int room = width - 2 * pad - (control != null && !stack ? control.Width + Theme.Px(Space.L) : 0);
        var l = new Label { Text = label, ForeColor = dim ? Theme.Faint : Theme.Text, BackColor = fill, AutoSize = false, AutoEllipsis = true, Width = room, Height = Theme.Px(22) };
        l.Location = new Point(pad, under != null || stack ? Theme.Px(10) : (h - l.Height) / 2);
        rp.Controls.Add(l);
        if (under != null)
        {
            var s = new Label { Text = under, ForeColor = Theme.Sub, BackColor = fill, Font = Theme.Small, AutoSize = false, AutoEllipsis = true, Width = room, Height = Theme.Px(20), Location = new Point(pad, Theme.Px(32)) };
            rp.Controls.Add(s);
        }
        if (control != null)
        {
            if (control.AccessibleName == null && !(control is FlatButton)) control.AccessibleName = label;
            if (control is Switch) control.Text = label;   // (UI Automation names a hand-drawn control by its text)
            control.Location = stack ? new Point(pad, (under != null ? textH : l.Bottom) + Theme.Px(Space.XS))
                                     : new Point(width - pad - control.Width, (h - control.Height) / 2);
            control.Enabled = !dim;
            OnFill(control, fill);
            rp.Controls.Add(control);
        }
        content.Controls.Add(rp);
        if (!ask) lastRow = rp;
        y += h;
        if (ask) y += Theme.Px(Space.S);
        return rp;
    }
    // One column at the right of a page's rows: its short buttons (Edit, Setup) all made as wide as the widest of
    // them, and its switches on their middle line, so buttons and switches line up down the page. A page with no
    // such button keeps its switches at the right edge. (A long button, Download all, keeps its own width, and
    // isn't counted: it would push the column far in.)
    static void AlignSwitches(Control page)
    {
        int edge = Theme.Px(Space.L);
        var rows = page.Controls.OfType<RowPanel>().Where(r => !r.Stacked).ToList();
        var buttons = new List<FlatButton>();
        foreach (var r in rows) { var b = RightButton(r); if (b != null && b.Width <= Theme.Px(110)) buttons.Add(b); }
        if (buttons.Count == 0) return;
        int col = buttons.Max(b => b.Width);
        foreach (var b in buttons)
        {
            int grow = col - b.Width;
            if (grow == 0) continue;
            // (it grows to the left; in a strip with a list beside it, the strip grows and the list moves left)
            if (b.Parent is RowPanel) { b.Left -= grow; b.Width = col; }
            else
            {
                // (the strip moves left by as much as it widens: the button keeps its place inside it and grows to
                // the old right edge, the rest move left with the strip)
                var strip = b.Parent;
                strip.Left -= grow; strip.Width += grow;
                b.Width = col;
            }
            for (Control c = b; c != null; c = c.Parent)
            {
                var row = c.Parent as RowPanel;
                if (row == null) continue;
                foreach (var l in row.Controls.OfType<Label>()) if (l.Right > c.Left - edge && l.Top < c.Bottom && l.Bottom > c.Top) l.Width = Math.Max(0, c.Left - edge - l.Left);
                break;
            }
        }
        foreach (var r in rows)
            foreach (var sw in r.Controls.OfType<Switch>())
            {
                if (sw.Right < r.Width - 2 * edge) continue;   // (a stacked one stays under its words)
                sw.Left = r.Width - edge - col / 2 - sw.Width / 2;
                foreach (var l in r.Controls.OfType<Label>()) if (l.Right > sw.Left - edge) l.Width = Math.Max(0, sw.Left - edge - l.Left);
            }
    }
    // the button at a row's right end: the row's control, or the last of a few side by side (a list and Edit)
    static FlatButton RightButton(RowPanel r)
    {
        foreach (Control c in r.Controls)
        {
            if (c is Label || c.Right < r.Width - 2 * Theme.Px(Space.L)) continue;
            var b = c as FlatButton;
            if (b != null) return b;
            var last = c.Controls.Cast<Control>().OrderByDescending(k => k.Right).FirstOrDefault() as FlatButton;
            if (last != null) return last;
        }
        return null;
    }

    // A control put on a card: what had the page's color (a strip holding buttons, a text box's surround) takes the
    // card's, so no page-colored patches show on it
    static void OnFill(Control c, Color fill)
    {
        if (c.BackColor == Theme.Back) c.BackColor = fill;
        foreach (Control k in c.Controls) OnFill(k, fill);
    }

    // A setting with a few choices: an on/off switch, or a list. opts: value, label, value, label, ...
    // read: the value to show; write: saves a value picked (null: Set(panel, key, value)).
    void Setting(string key, string label, string hint, string[] opts, Func<string> read, Func<string, bool> write, string dimWhy)
    {
        string cur = read();
        if (write == null) write = v => Set("panel", key, v);
        if (opts.Length == 4 && opts[1] == "On" && opts[3] == "Off")
        {
            var sw = new Switch { Name = "set:" + key, On = cur == opts[0] };
            sw.Toggled += delegate { if (!write(sw.On ? opts[0] : opts[2])) sw.On = !sw.On; else RebuildSoon(); };
            Row(label, hint, sw, dimWhy);
            return;
        }
        var c = new Choice { Name = "set:" + key, Width = Theme.Px(230) };
        if (key == "TextBoost") { BoostSky(); c.Preview = DrawBoostSample; c.DropDownWidth = Theme.Px(280); }
        if (key == "WindowFont")
        {
            // each look's name in its own font
            c.ItemFont = i => Theme.LookFont(i == 0 ? "readable" : "retro", false);
        }
        var values = new List<string>();
        int sel = -1;
        for (int i = 0; i + 1 < opts.Length; i += 2)
        {
            if (opts[i] == cur) sel = values.Count;
            values.Add(opts[i]);
            c.Items.Add(opts[i + 1]);
        }
        if (sel < 0 && cur.Length > 0)
        {
            // a value of the user's own (a typed number): shown as it is
            sel = values.Count;
            values.Add(cur);
            c.Items.Add(CustomLabel(key, cur));
        }
        c.SelectedIndex = sel;
        // wide enough for its longest choice (Retro's wide letters), never narrower than the rest
        foreach (object it in c.Items) c.Width = Math.Max(c.Width, TextRenderer.MeasureText(it.ToString(), c.Font).Width + Theme.Px(44));
        if (c.Preview != null) c.DropDownHeight = c.Items.Count * Theme.Px(44) + 2;   // every level at once, no scrolling
        bool ready = true;
        c.SelectedIndexChanged += delegate
        {
            if (!ready || c.SelectedIndex < 0) return;
            string v = values[c.SelectedIndex];
            if (v == cur) return;
            if (v == "#custom")
            {
                // asked in a row under the list (EntryRow); the list goes back to what's in use meanwhile
                ready = false;
                StartEntry("height:" + key, "set:" + key);
                return;
            }
            if (entryFor == "height:" + key) entryFor = entryText = entryFrom = null;   // (a preset instead of the typed height)
            if (write(v)) cur = v;
            RebuildSoon();
        };
        Row(label, hint, c, dimWhy);
        if (entryFor == "height:" + key && !indexing)
            EntryRow("Height in pixels, 0 to 400", cur, 3, 70, "Apply", typed =>
            {
                int n;
                if (!int.TryParse(typed.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out n) || n < 0 || n > 400)
                { Say("Enter a number from 0 to 400", true); return false; }
                string nv = n.ToString(CultureInfo.InvariantCulture);
                return nv == cur || write(nv);   // (not saved: the number stays typed, to try again)
            });
    }

    // What each Text boost level (0-6) looks like on a bright wallpaper, after the widgets' own recipe (snap.lua
    // BOOST): a blurred halo (offset, spread, strength), a 1 px shadow or an outline, bold text, solid white at 6
    // the samples sit on the Blue sky wallpaper (loaded in the background, so asked for as the list is set up;
    // until it's there, a light gradient like it)
    static Image BoostSky()
    {
        string sky = Path.Combine(Files.Styles, "bluesky.png");
        return File.Exists(sky) ? Thumbs.Get(sky) : null;
    }

    static void DrawBoostSample(Graphics g, Rectangle box, int level)
    {
        var sky = BoostSky();
        if (sky != null) Thumbs.DrawCover(g, sky, box, Theme.Px(4), 255);
        else
            using (var b = new LinearGradientBrush(box, Color.FromArgb(150, 190, 240), Color.FromArgb(235, 240, 248), 90f)) g.FillRectangle(b, box);
        // halo: x, y, spread, strength; effect: 0 none, 1 shadow, 2 outline
        int[][] recipe = {
            new[] { 0, 0, 0, 0,   0 }, new[] { 1, 1, 2, 190, 0 }, new[] { 2, 2, 1, 255, 0 }, new[] { 0, 0, 2, 255, 1 },
            new[] { 1, 1, 2, 255, 2 }, new[] { 1, 1, 2, 255, 2 }, new[] { 2, 2, 2, 255, 2 } };
        var rc = recipe[Math.Max(0, Math.Min(6, level))];
        bool bold = level >= 5;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var family = new FontFamily("Segoe UI"))
        using (var path = new GraphicsPath())
        {
            float em = Theme.Px(19);
            var fs = bold ? FontStyle.Bold : FontStyle.Regular;
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                path.AddString("12:45", family, (int)fs, em, new RectangleF(box.X, box.Y, box.Width, box.Height), sf);
            float s = Theme.Px(1);
            if (rc[3] > 0)
            {
                // the blur, as a few widening strokes of the shadow at falling strength
                for (int i = rc[2]; i >= 1; i--)
                    using (var m = new Matrix())
                    {
                        m.Translate(rc[0] * s, rc[1] * s);
                        using (var p2 = (GraphicsPath)path.Clone())
                        {
                            p2.Transform(m);
                            using (var pen = new Pen(Color.FromArgb(rc[3] * 2 / (i + 2), 0, 0, 0), i * 2 * s) { LineJoin = LineJoin.Round })
                                g.DrawPath(pen, p2);
                            using (var b = new SolidBrush(Color.FromArgb(rc[3] / 2, 0, 0, 0))) g.FillPath(b, p2);
                        }
                    }
            }
            if (rc[4] == 1)
                using (var m = new Matrix())
                using (var p2 = (GraphicsPath)path.Clone())
                {
                    m.Translate(s, s); p2.Transform(m);
                    using (var b = new SolidBrush(Color.FromArgb(200, 0, 0, 0))) g.FillPath(b, p2);
                }
            if (rc[4] == 2)
                using (var pen = new Pen(Color.Black, 2 * s) { LineJoin = LineJoin.Round }) g.DrawPath(pen, path);
            using (var b = new SolidBrush(level == 6 ? Color.White : Color.FromArgb(235, 245, 247, 250))) g.FillPath(b, path);
        }
    }

    static string CustomLabel(string key, string v)
    {
        if (key == "SnapEnabled") return "Within " + v + " px";
        return v + " px";
    }

    static readonly string[] OnOff = { "1", "On", "0", "Off" };

    // a two-value setting stored as 1/0
    void Toggle(string key, string label, string hint, string def, string dimWhy)
    {
        Setting(key, label, hint, OnOff, () => Inc(key, def) == "1" ? "1" : "0", null, dimWhy);
    }
    void Pick(string key, string label, string hint, string[] opts, string def, string dimWhy)
    {
        Setting(key, label, hint, opts, () => Inc(key, def), null, dimWhy);
    }

    FlatButton Button(string text, EventHandler click)
    {
        var b = new FlatButton(text) { Name = "btn:" + page + ":" + text };
        b.Click += click;
        return b;
    }

    // Tiles in a grid, as many across as fit
    void Grid(List<Tile> tiles)
    {
        if (tiles.Count == 0) return;
        int gap = Theme.Px(12), w = tiles[0].Width, h = tiles[0].Height;
        int across = Math.Max(1, (width + gap) / (w + gap));
        for (int i = 0; i < tiles.Count; i++)
        {
            tiles[i].Location = new Point(x0 + (i % across) * (w + gap), y + (i / across) * (h + gap));
            content.Controls.Add(tiles[i]);
        }
        y += ((tiles.Count + across - 1) / across) * (h + gap);
    }

    // tile size for a grid of `across` per row: a 16:9 picture plus the name
    Size TileSize(int across, bool note)
    {
        int gap = Theme.Px(12);
        int w = Math.Max(Theme.Px(130), (width - (across - 1) * gap) / across);
        int pic = w * 9 / 16;
        return new Size(w, pic + Theme.Px(12) + Tile.TitleH + (note ? Tile.NoteH : 0));
    }

    // ================= Wallpaper =================

    // The picture of a style as it plays now: in its chosen colors, else its own still
    string StillOf(string style)
    {
        if (style == "gradient") return Files.ResFile("gradient.png");
        string c;
        if (ColorChoice().TryGetValue(style, out c) && c != "original")
            foreach (string p in new[] { Path.Combine(Files.Colors, style + "-" + c + "-full.png"), Path.Combine(Files.Colors, style + "-" + c + ".png") })
                if (File.Exists(p)) return p;
        return Path.Combine(Files.Styles, style + ".png");
    }

    HashSet<string> Excluded()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string s in Inc("WallExclude", "").Split(new[] { ',', ';', '|', ' ' }, StringSplitOptions.RemoveEmptyEntries)) set.Add(s.Trim().ToLowerInvariant());   // (as Loopscape reads it: Rotation.cs Excluded)
        return set;
    }
    // One wallpaper in or out of the rotation; the others left out stay out, whatever they are
    void ToggleExcluded(string id)
    {
        var set = Excluded();
        if (!set.Remove(id)) set.Add(id);
        Set("panel", "WallExclude", string.Join(",", set.OrderBy(x => x, StringComparer.Ordinal).ToArray()));
    }

    // The style on screen now ("" for none yet, or a rotation that hasn't said)
    string PlayingStyle() { return PlayingStyle(Files.ReadPairs(Path.Combine(Files.State, "wallstatus.txt"))); }
    string PlayingStyle(Dictionary<string, string> st)
    {
        string mode = WallMode();
        string playing = st.ContainsKey("style") ? st["style"] : (mode == "rotate" ? "" : mode);
        return playing == "loop" ? "gradient" : playing;   // Loopscape reports the gradient by its file name (loop.mp4)
    }

    void BuildWallpaper()
    {
        PageTitle("Wallpaper");
        var st = Files.ReadPairs(Path.Combine(Files.State, "wallstatus.txt"));
        string mode = WallMode();
        string playing = PlayingStyle(st);

        // ---- what's playing: a big preview (over the monitors as Loopscape plays it), its name, Next ----
        int pad = Theme.Px(6), inner = Theme.Px(Space.L);
        var card = new CardPanel { Location = new Point(x0, y), Width = width };
        var stage = Stage(playing, width - 2 * pad);
        stage.Location = new Point(pad, pad);
        card.Controls.Add(stage);
        string name = st.ContainsKey("name") && st["name"].Length > 0 ? st["name"] : (playing.Length > 0 ? StyleInfo.Pretty(playing) : "Nothing yet");
        int top = stage.Bottom + Theme.Px(Space.M), tx = inner;

        // Next on the right of the name; the shortcut under it
        var next = Button("Next wallpaper", delegate { Command("next", false, "Loopscape isn't running"); });
        next.Primary = true;
        next.Location = new Point(card.Width - inner - next.Width, top);
        var keys = new Label { Text = "or Win+Alt+N", ForeColor = Theme.Sub, Font = Theme.Small, AutoSize = true, BackColor = Color.Transparent };
        keys.Location = new Point(next.Right - keys.PreferredWidth, next.Bottom + Theme.Px(Space.XS));
        int textW = next.Left - tx - Theme.Px(Space.L);
        // (a long name in a wide font, Retro's Doto, wraps onto a second line rather than running into Next)
        var nm = new Label { Text = name, Font = BigName, ForeColor = Theme.Text, AutoSize = true, MaximumSize = new Size(textW, 0), Location = new Point(tx, top), BackColor = Color.Transparent };
        int nameH = nm.GetPreferredSize(new Size(textW, 0)).Height, nameW = nm.GetPreferredSize(new Size(textW, 0)).Width;
        // its tags, and whether the monitors show its wide version
        var about = new List<string>();
        // (not "downloaded", a filter for the grid; "wide" says it once, as the wide version when that's what shows)
        if (playing.Length > 0 && playing != "rotate") about.AddRange(StyleTags(playing).Where(g => g != "downloaded" && !(stageWide && g == "wide")));
        if (stageWide) about.Add("wide version");
        var lines = new List<string>();
        if (about.Count > 0) lines.Add(string.Join(" · ", about.ToArray()));
        // "One wallpaper" isn't shown: the Playlist row below says whether it changes
        if (st.ContainsKey("reason") && st["reason"].Length > 0 && st["reason"] != "One style" && st["reason"] != "One wallpaper") lines.Add(st["reason"]);
        if (st.ContainsKey("next") && st["next"].Length > 0) lines.Add(st["next"]);
        if (st.ContainsKey("state") && st["state"].Length > 0) lines.Add(st["state"]);
        if (loopscapeAway) lines.Add("Loopscape isn't running");
        var why = new Label { Text = string.Join("\n", lines.ToArray()), Font = Theme.Body, ForeColor = Theme.Sub, AutoSize = true, MaximumSize = new Size(textW, 0), Location = new Point(tx, nm.Top + nameH + Theme.Px(Space.XS)), BackColor = Color.Transparent };
        int textBottom = why.Text.Length > 0 ? why.Top + why.GetPreferredSize(new Size(textW, 0)).Height : nm.Top + nameH;

        // Change (down to the grid, where a wallpaper is picked) and Options (its own, under its tile), beside the
        // name when they fit on its line
        var links = new List<TextLink>();
        var change = new TextLink("Change", Theme.Body) { Name = "wall:change", AccessibleName = "Change wallpaper", BackColor = Color.Transparent };
        change.Click += delegate
        {
            var head = content.Controls["styles:head"];
            if (head == null) return;
            content.ScrollTo(TopOnPage(head) - Theme.Px(Space.S) - StickyCover());
            var box = content.Controls["styles:search"];
            if (box != null) box.Focus();
        };
        links.Add(change);
        if (playing.Length > 0 && playing != "rotate" && HasOptions(playing) && StyleInfo.OnDisk(playing))
        {
            var opts = new TextLink("Options", Theme.Body) { Name = "wall:options", AccessibleName = "Options for " + name, BackColor = Color.Transparent };
            // (a search or tag that hides its tile is cleared: the options open under it)
            opts.Click += delegate { styleQuery = ""; styleTags.Clear(); stripFor = playing; stripOpened = true; searchIndex = null; focusNext = "strip:close"; RebuildSoon(); };
            links.Add(opts);
        }
        int lx = tx + nameW + Theme.Px(Space.M);
        if (nameH <= nm.Font.Height * 3 / 2)
            foreach (var l in links)
            {
                if (lx + l.Width > next.Left - Theme.Px(Space.M)) break;
                l.Location = new Point(lx, nm.Top + nameH - l.Height + Theme.Px(1));
                card.Controls.Add(l);
                lx += l.Width + Theme.Px(Space.M);
            }
        if (keys.Left < lx || keys.Left < tx + Theme.Px(40)) keys.Visible = false;   // a narrow window: no room for the hint
        card.Height = Math.Max(textBottom, keys.Visible ? keys.Bottom : next.Bottom) + Theme.Px(Space.L);
        card.Controls.Add(nm); card.Controls.Add(why); card.Controls.Add(next); card.Controls.Add(keys);
        content.Controls.Add(card);
        // the slim bar over the page's top once the preview has scrolled away (UpdateSticky)
        content.StickyAfter = card.Top + stage.Bottom - Theme.Px(24);
        content.StickyInfo = new[] { name, playing.Length > 0 ? StillOf(playing) : null, playing.Length > 0 ? playing : null };
        y = card.Bottom + Theme.Px(10);

        // a playlist, or keep playing the one style on now (Off)
        PlaylistRows(playing.Length > 0 && playing != "rotate" ? playing : null);
        if (widgets) Toggle("AutoPlace", "Arrange widgets per wallpaper", null, "0", null);
        groupStarted = true;
        BuildMonitors();

        BuildStyles(mode, playing);
    }

    // The big preview of what's playing, w wide: with more than one monitor, laid out as they are and showing what
    // each plays (extended: the one picture over them all, its wide version when there is one); else the picture
    // alone, 16:9. Never taller than a third or so of a usual window. stageWide: the wide version is shown.
    bool stageWide;
    Control Stage(string playing, int w)
    {
        stageWide = false;
        int maxH = Theme.Px(340), minH = Theme.Px(170);
        var monitors = MonitorList();
        if (monitors.Count > 1 && playing.Length > 0)
        {
            int l = monitors.Min(m => m[0]), t = monitors.Min(m => m[1]), r = monitors.Max(m => m[0] + m[2]), b = monitors.Max(m => m[1] + m[3]);
            int h = Math.Max(minH, Math.Min(maxH, (int)((w - Theme.Px(24)) * (float)(b - t) / (r - l)) + Theme.Px(24)));
            var map = new MonitorMap { Stage = true, Monitors = monitors, TabStop = false, Size = new Size(w, h), AccessibleRole = AccessibleRole.Graphic };
            string still = playing == "rotate" ? "" : playing;
            if (Spanning(ini))
            {
                string pano = still.Length == 0 ? null : PanoramaStill(still, r - l, b - t);
                stageWide = pano != null;
                map.SpanWhole = ShownWholeEach(still, pano);
                map.SpanPicture = still.Length == 0 ? null : (pano ?? StillOf(still));
                map.AccessibleName = "Wallpaper over " + monitors.Count + " monitors";
            }
            else
            {
                map.Pictures = ShownOnMonitors(monitors.Count, still).Select(v => string.IsNullOrEmpty(v) ? null : StillOf(v)).ToArray();
                map.AccessibleName = "Wallpaper on " + monitors.Count + " monitors";
            }
            return map;
        }
        return new PictureFrame
        {
            Large = true, ImagePath = playing.Length > 0 ? StillOf(playing) : null, Style = playing.Length > 0 ? playing : null,
            Size = new Size(w, Math.Max(minH, Math.Min(maxH, w * 9 / 16))), AccessibleName = "Wallpaper", AccessibleRole = AccessibleRole.Graphic,
        };
    }

    // What each monitor shows: what it plays now (Loopscape says: wallscreens.txt, screens=), else what's picked for
    // it (monitorN=: same, different or a wallpaper), the main one's for "same" and "different"
    string[] ShownOnMonitors(int count, string main)
    {
        var sc = Files.ReadPairs(Path.Combine(Files.State, "wallscreens.txt"));
        string v;
        string[] screens = sc.TryGetValue("screens", out v) ? v.Split(',') : new string[0];
        var shown = new string[count];
        for (int i = 0; i < count; i++)
        {
            if (i < screens.Length && screens[i].Length > 0) shown[i] = screens[i] == "loop" ? "gradient" : screens[i];
            else if (i == 0) shown[i] = main;
            else
            {
                string pick = IniValue("monitor" + (i + 1), "same").ToLowerInvariant();
                shown[i] = pick == "same" || pick == "different" ? main : pick;
            }
        }
        return shown;
    }

    // ---- the Wallpaper page's slim bar: over the top of the page once its big preview has scrolled out of view ----
    StickyBar sticky;
    string stickyFor;
    // a wheel turn over it (passed up from its controls) scrolls the page under it
    class StickyBar : Panel
    {
        public Action<int> Wheel;
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x020A && Wheel != null) { Wheel((short)((long)m.WParam >> 16)); m.Result = IntPtr.Zero; return; }
            base.WndProc(ref m);
        }
    }
    // how much of the page's top it covers, on a page that has it (scrolling something into view keeps it below)
    int StickyCover() { return content != null && content.StickyAfter >= 0 ? StickyH() + Theme.Px(18) : 0; }   // what it was made for (made again when that changes)

    // Its size: Slim, Medium or Large, set with the circle on its bottom edge (dragged, it follows and then settles on
    // the nearest; clicked, the next one). Kept for next time.
    static readonly string[] StickySizes = { "slim", "medium", "large" };
    int stickySize = Math.Max(0, Array.IndexOf(StickySizes, Theme.Pref("stickybar.txt", "slim", StickySizes)));
    int stickyH = -1;   // its height while dragged or settling (-1: its size's)
    int[] StickyHeights()
    {
        // (Large: no more than two fifths of the window, so the page under it still shows)
        int room = pageHost != null ? pageHost.ClientSize.Height * 2 / 5 : Theme.Px(180);
        return new[] { Theme.Px(56), Theme.Px(112), Math.Max(Theme.Px(112), Math.Min(Theme.Px(190), room)) };
    }
    int StickyH() { return stickyH > 0 ? stickyH : StickyHeights()[stickySize]; }
    CardPanel stickyCard; PictureFrame stickyPic; Label stickyName, stickySub; FlatButton stickyNext; SizeKnob stickyKnob;
    System.Windows.Forms.Timer stickySettle;
    int settleFrom, settleTo, settleStart;
    void StopSettle() { if (stickySettle != null) stickySettle.Stop(); }

    void SetStickySize(int size, bool glide)
    {
        size = Math.Max(0, Math.Min(2, size));
        bool changed = size != stickySize;
        stickySize = size;
        if (changed) Theme.SavePref("stickybar.txt", StickySizes[size]);
        if (stickyKnob != null) stickyKnob.AccessibleDescription = char.ToUpper(StickySizes[size][0]) + StickySizes[size].Substring(1);
        int to = StickyHeights()[size];
        if (!glide || stickyCard == null) { stickyH = -1; LayoutSticky(to); return; }
        // (a short glide to it, from where it was let go)
        settleFrom = stickyCard.Height; settleTo = to; settleStart = Environment.TickCount;
        if (stickySettle == null)
        {
            stickySettle = new System.Windows.Forms.Timer { Interval = 10 };
            stickySettle.Tick += delegate
            {
                if (stickyCard == null || stickyCard.IsDisposed) { stickySettle.Stop(); stickyH = -1; return; }
                float t = Math.Min(1f, unchecked(Environment.TickCount - settleStart) / 140f);
                if (t < 0) t = 1;
                float e = 1 - (1 - t) * (1 - t);
                stickyH = (int)Math.Round(settleFrom + (settleTo - settleFrom) * e);
                LayoutSticky(stickyH);
                if (t >= 1) { stickySettle.Stop(); stickyH = -1; }
            };
            FormClosed += delegate { stickySettle.Dispose(); };
        }
        stickySettle.Stop();
        stickySettle.Start();
    }

    // Laid out at height h (the card; the bar holds it, a margin and the circle's lower half)
    void LayoutSticky(int h)
    {
        if (stickyCard == null || stickyCard.IsDisposed) return;
        Rectangle before = sticky.Bounds;
        sticky.SuspendLayout();
        sticky.Bounds = new Rectangle(0, 0, pageHost.ClientSize.Width - Theme.Px(14), h + Theme.Px(18));
        stickyCard.Size = new Size(width, h);
        int ph = h - Theme.Px(12);
        int room = stickyCard.Width - Theme.Px(6) - 3 * Theme.Px(Space.M) - stickyNext.Width - Theme.Px(120);   // (the name keeps 120)
        int pw = Math.Max(Theme.Px(40), Math.Min(ph * 16 / 9, room));
        stickyPic.Bounds = new Rectangle(Theme.Px(6), Theme.Px(6), pw, ph);
        stickyPic.Large = h > Theme.Px(80);
        stickyNext.Location = new Point(stickyCard.Width - Theme.Px(Space.M) - stickyNext.Width, (h - stickyNext.Height) / 2);
        int tx = stickyPic.Right + Theme.Px(Space.M);
        int block = Theme.Px(20) + Theme.Px(2) + Theme.Px(20);
        stickyName.Bounds = new Rectangle(tx, (h - block) / 2, Math.Max(Theme.Px(40), stickyNext.Left - tx - Theme.Px(Space.M)), Theme.Px(20));
        stickySub.Bounds = new Rectangle(tx, stickyName.Bottom + Theme.Px(2), stickyName.Width, Theme.Px(20));
        int r = stickyKnob.Width / 2;
        stickyKnob.Location = new Point(x0 + width / 2 - r, stickyCard.Bottom - r);
        stickyKnob.BringToFront();
        sticky.ResumeLayout();
        if (sticky.Visible) RepaintSticky(Rectangle.Union(before, sticky.Bounds));
    }

    // The picture and rounded card change even inside their old bounds. Paint from their
    // common host with the page so the rows uncovered by a shrinking bar are drawn too.
    void RepaintSticky(Rectangle area)
    {
        if (!pageHost.IsHandleCreated) return;
        var rect = new RECT { Left = area.Left, Top = area.Top, Right = area.Right, Bottom = area.Bottom };
        RedrawWindow(pageHost.Handle, ref rect, IntPtr.Zero, 0x1 | 0x4 | 0x80 | 0x100);   // INVALIDATE | ERASE | ALLCHILDREN | UPDATENOW
    }

    // The circle: drawn on the bar's bottom edge, a grip in it
    class SizeKnob : Control
    {
        public Action<int> Dragging;    // the height it's dragged to
        public Action<bool> Released;   // moved (else a click)
        public Func<int> Height0;
        public Action<int> Step;        // arrow keys: a size up or down
        public Action Grabbed;          // pressed (a glide under way stops where it is)
        int fromY, fromH; bool down, moved, hover;
        public SizeKnob()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.Selectable, true);
            Size = new Size(Theme.Px(24), Theme.Px(24));
            Cursor = Cursors.SizeNS;
            TabStop = true;
            AccessibleName = Text = "Preview size";   // (UI Automation names a hand-drawn control by its text)
            AccessibleRole = AccessibleRole.PushButton;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Back);
            Theme.Smooth(g);
            int b = Theme.Px(2);
            var r = new Rectangle(b / 2, b / 2, Width - b - 1, Height - b - 1);
            using (var f = new SolidBrush(hover || down ? Theme.Hover : Theme.Card)) g.FillEllipse(f, r);
            using (var p = new Pen(Theme.Accent, b)) g.DrawEllipse(p, r);
            if (Focused) using (var p = new Pen(Theme.Text, 1) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot }) g.DrawEllipse(p, Rectangle.Inflate(r, -Theme.Px(3), -Theme.Px(3)));
            // the grip: two short lines
            int cx = Width / 2, cy = Height / 2, w = Theme.Px(5), gap = Theme.Px(2);
            using (var p = new Pen(Theme.Accent, Math.Max(1, Theme.Px(1.5f)))) { g.DrawLine(p, cx - w, cy - gap, cx + w, cy - gap); g.DrawLine(p, cx - w, cy + gap, cx + w, cy + gap); }
        }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (Grabbed != null) Grabbed();
            down = true; moved = false; fromY = Cursor.Position.Y; fromH = Height0(); Capture = true; Invalidate();
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!down) return;
            int dy = Cursor.Position.Y - fromY;
            if (!moved && Math.Abs(dy) < Theme.Px(3)) return;
            moved = true;
            Dragging(fromH + dy);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!down) return;
            down = false; Capture = false; Invalidate();
            Released(moved);
        }
        // (the mouse taken away mid-press: a drag settles where it was; a press alone does nothing)
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (down) { down = false; Invalidate(); if (moved && !IsDisposed) Released(true); } }
        protected override bool IsInputKey(Keys k) { return k == Keys.Up || k == Keys.Down || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Down) { Step(1); e.Handled = true; }
            else if (e.KeyCode == Keys.Up) { Step(-1); e.Handled = true; }
            else if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { Released(false); e.Handled = true; }
        }
        protected override AccessibleObject CreateAccessibilityInstance() { return new KnobAccess(this); }
        class KnobAccess : ControlAccessibleObject
        {
            readonly SizeKnob k;
            public KnobAccess(SizeKnob k) : base(k) { this.k = k; }
            public override string DefaultAction { get { return "Next size"; } }
            public override void DoDefaultAction() { if (!k.IsDisposed) k.BeginInvoke((MethodInvoker)delegate { if (!k.IsDisposed) k.Released(false); }); }
            public override string Value { get { return k.AccessibleDescription; } }
            public override string Name { get { return k.AccessibleName; } set { } }
            public override AccessibleRole Role { get { return AccessibleRole.PushButton; } }
        }
    }
    void UpdateSticky()
    {
        if (sticky == null || content == null || content.IsDisposed) return;
        var c = content;
        bool show = c.StickyAfter >= 0 && c.StickyInfo != null && c.Offset > c.StickyAfter;
        if (show)
        {
            string key = string.Join("|", c.StickyInfo) + "|" + width + "|" + x0 + "|" + pageHost.ClientSize.Width;
            if (key != stickyFor) { MakeSticky(c.StickyInfo); stickyFor = key; }
        }
        if (sticky.Visible != show)
        {
            sticky.Visible = show;
            if (!show) RepaintSticky(sticky.Bounds);
        }
        // (over the page: a new page box comes in on top of it)
        if (show && pageHost.Controls.GetChildIndex(sticky) > pageHost.Controls.GetChildIndex(content)) { sticky.BringToFront(); slimBar.BringToFront(); }
    }
    void MakeSticky(string[] info)
    {
        foreach (var k in sticky.Controls.Cast<Control>().ToList()) k.Dispose();
        StopSettle();
        stickyH = -1;
        int h = StickyH();
        var card = new CardPanel { Location = new Point(x0, Theme.Px(6)), Size = new Size(width, h) };
        var pic = new PictureFrame { ImagePath = info[1], Style = info[2] };
        var next = Button("Next wallpaper", delegate { Command("next", false, "Loopscape isn't running"); });
        next.Name = "sticky:next";
        next.Primary = true;
        next.OnCard = true;
        var nm = new Label { Text = info[0], Font = Theme.Body, ForeColor = Theme.Text, UseMnemonic = false, AutoEllipsis = true, AutoSize = false, BackColor = Color.Transparent };
        var sub = new Label { Text = "Playing · back to top", Font = Theme.Small, ForeColor = Theme.Sub, AutoSize = false, BackColor = Color.Transparent };
        // the picture and its name go back up to the big preview
        foreach (Control k in new Control[] { card, pic, nm, sub }) { k.Cursor = Theme.Hand; k.Click += delegate { content.ScrollTo(0); }; }
        card.Controls.Add(pic); card.Controls.Add(nm); card.Controls.Add(sub); card.Controls.Add(next);
        sticky.Controls.Add(card);
        var knob = new SizeKnob { Name = "sticky:size" };
        var hs = StickyHeights();
        knob.Height0 = () => card.Height;
        knob.Grabbed = StopSettle;
        knob.Dragging = to => { StopSettle(); stickyH = Math.Max(hs[0], Math.Min(hs[2], to)); LayoutSticky(stickyH); };
        knob.Released = moved =>
        {
            if (!moved) { SetStickySize((stickySize + 1) % 3, true); return; }
            int at = card.Height, best = 0;
            for (int i = 1; i < 3; i++) if (Math.Abs(hs[i] - at) < Math.Abs(hs[best] - at)) best = i;
            SetStickySize(best, true);
        };
        knob.Step = d => SetStickySize(stickySize + d, true);
        sticky.Controls.Add(knob);
        stickyCard = card; stickyPic = pic; stickyName = nm; stickySub = sub; stickyNext = next; stickyKnob = knob;
        knob.AccessibleDescription = char.ToUpper(StickySizes[stickySize][0]) + StickySizes[stickySize].Substring(1);
        LayoutSticky(h);
        // (a wheel turn over it scrolls the page under it)
    }

    // ---- monitors (on the Wallpaper page, with more than one) ----
    // Loopscape.ini's spanMonitors (one wallpaper over all of them) and monitor2=, monitor3=, ...: what each other
    // monitor shows (Loopscape's MonitorVideo): same, different, or a style. Numbered as Loopscape numbers them: the
    // main monitor first, then left to right.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE dm);

    // Monitors changed (Windows says so twice, and more while a dock settles): looked at once things are quiet. The
    // monitor picked in Monitor setup stays picked where it still is (found by its place and size), else the main one.
    string monitorSig;
    bool monitorsDirty;
    System.Windows.Forms.Timer monitorTimer;
    static string MonitorSig(List<int[]> list) { return string.Join(";", list.Select(m => string.Join(",", m.Select(v => v.ToString()).ToArray())).ToArray()); }
    void MonitorsChangedSoon()
    {
        if (monitorTimer == null)
        {
            monitorTimer = new System.Windows.Forms.Timer { Interval = 700 };
            monitorTimer.Tick += delegate
            {
                monitorTimer.Stop();
                var now = MonitorList();
                string sig = MonitorSig(now);
                if (sig == monitorSig) return;
                var was = monitorSig.Split(';');
                monitorSig = sig;
                string picked = setupMonitor < was.Length ? was[setupMonitor] : null;
                int at = picked == null ? -1 : now.FindIndex(m => string.Join(",", m.Select(v => v.ToString()).ToArray()) == picked);
                setupMonitor = at >= 0 ? at : 0;
                styleAskKind = styleAskId = null;   // (a question about a monitor that may be gone)
                stickyFor = null;
                pageStamp++;   // (kept pages show the old monitors)
                monitorsDirty = true;
                Poll();
            };
        }
        monitorTimer.Stop();
        monitorTimer.Start();
    }

    // The monitors in Loopscape's order, each as { x, y, width, height } in real pixels (this window's own DPI
    // setting would scale Screen's sizes on a monitor at another scale)
    static List<int[]> MonitorList()
    {
        var list = new List<int[]>();
        var screens = Screen.AllScreens;
        foreach (var s in screens)
        {
            var dm = new DEVMODE(); dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            if (!EnumDisplaySettings(s.DeviceName, -1 /*ENUM_CURRENT_SETTINGS*/, ref dm) || dm.dmPelsWidth <= 0) { list = null; break; }
            list.Add(new[] { dm.dmPositionX, dm.dmPositionY, dm.dmPelsWidth, dm.dmPelsHeight, s.Primary ? 1 : 0 });
        }
        // (one monitor's real size unknown: all of them as Screen gives them, so they sort alike)
        if (list == null) list = screens.Select(s => new[] { s.Bounds.X, s.Bounds.Y, s.Bounds.Width, s.Bounds.Height, s.Primary ? 1 : 0 }).ToList();
        list.Sort((a, b) => a[4] != b[4] ? b[4].CompareTo(a[4]) : a[0] != b[0] ? a[0].CompareTo(b[0]) : a[1].CompareTo(b[1]));
        return list;
    }

    void BuildMonitors()
    {
        var monitors = MonitorList();
        if (monitors.Count < 2) return;
        Heading("Monitors");
        string span = IniValue("spanMonitors", "false").ToLowerInvariant();
        bool spanning = span == "true" || span == "1" || span == "yes";
        Setting("spanMonitors", "Extend wallpaper", null, new[] { "true", "On", "false", "Off" },
                () => spanning ? "true" : "false", v => Set("ini", "spanMonitors", v), null);
        MonitorsRow(monitors, spanning);   // (what each monitor shows: the Monitor setup page)
    }

    // ================= Styles (on the Wallpaper page) =================
    // Every style in one grid: those on this PC and those styles.json can download. A search box (names and tags) and
    // tag pills filter it in place. Clicking a downloaded style plays it; clicking one not downloaded asks first, in a
    // row above the grid (Download, or Download and play: "download <style>" or picking it). A downloaded one's
    // right-click menu can also remove it (asked the same way; Loopscape deletes it: "remove <style>").
    // downloads asked for here, and when: one still waiting after a minute with nothing downloading was lost (Loopscape
    // restarted, its queue gone), and may be asked for again
    static readonly Dictionary<string, int> askedFor = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    static void Asked(string id) { askedFor[id] = Environment.TickCount; }
    static string styleQuery = "";   // what's typed in the search box (kept while the window is open)
    static readonly HashSet<string> styleTags = new HashSet<string>();   // the tag pills that are on
    string styleAskKind, styleAskId;
    static readonly object Filtered = new object();   // the Tag of a style tile the search box or the pills hide   // a question above the grid: "download" or "remove" a style; null when none

    // Every style to show: Loopscape's own and the gradient (on this PC, or downloadable), then the others
    static List<string> AllStyles()
    {
        var cat = StyleInfo.Catalogue();
        var list = new List<string>();
        foreach (string s in StyleInfo.Day.Concat(new[] { "gradient" }).Concat(StyleInfo.Night).Concat(StyleInfo.Yours()))
            if ((StyleInfo.OnDisk(s) || cat.Contains(s)) && !list.Contains(s)) list.Add(s);
        return list;
    }
    // Those styles.json lists that aren't on this PC yet
    static List<string> MissingList()
    {
        var cat = StyleInfo.Catalogue();
        return AllStyles().Where(s => cat.Contains(s) && !StyleInfo.OnDisk(s)).ToList();
    }

    // What's happening to a style's download: "Downloading 42%", "Download failed", "Waiting to download", or null
    // (Loopscape says what it's fetching in wallstatus.txt: "downloading Aurora 42%", "download failed: Aurora")
    string DownloadState(string id, string state)
    {
        if (StyleInfo.OnDisk(id)) return null;
        string name = StyleInfo.Pretty(id);
        foreach (string part in state.Split(';'))
        {
            string p = part.Trim();
            if (p == "download failed: " + name) return "Download failed";
            if (p.StartsWith("downloading " + name, StringComparison.Ordinal))
            {
                string rest = p.Substring(("downloading " + name).Length).Trim();
                if (rest.Length == 0 || Regex.IsMatch(rest, "^\\d+%$")) return "Downloading" + (rest.Length > 0 ? " " + rest : "...");
            }
        }
        int when;
        if (askedFor.TryGetValue(id, out when) && unchecked(Environment.TickCount - when) > 60000 && !state.Contains("downloading ")) askedFor.Remove(id);
        return askedFor.ContainsKey(id) || id == WallMode() ? "Waiting to download" : null;
    }

    // A style's tags: its own (StyleInfo.LookTags), and whether it's on this PC
    List<string> StyleTags(string s)
    {
        var t = StyleInfo.LookTags(s);
        t.Add(StyleInfo.OnDisk(s) ? "downloaded" : "not downloaded");
        return t;
    }

    // Whether a style shows with this search and these pills: every pill is one of its tags, and every word typed is
    // in its name or one of its tags
    static bool StyleMatches(string s, List<string> tags, string query)
    {
        foreach (string t in styleTags) if (!tags.Contains(t)) return false;
        string q = query.Trim().ToLowerInvariant();
        if (Array.IndexOf(StyleInfo.TagOrder, q) >= 0 && !StyleInfo.Pretty(s).ToLowerInvariant().Contains(q)) return tags.Contains(q);   // (a tag's whole name: "downloaded" isn't "not downloaded")
        string name = StyleInfo.Pretty(s).ToLowerInvariant();
        foreach (string w in query.ToLowerInvariant().Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries))
            if (!name.Contains(w) && !s.Contains(w) && !tags.Exists(t => t.Contains(w))) return false;
        return true;
    }

    void BuildStyles(string mode, string playing)
    {
        Heading("All wallpapers").Name = "styles:head";
        var st = Files.ReadPairs(Path.Combine(Files.State, "wallstatus.txt"));
        string state = st.ContainsKey("state") ? st["state"] : "";
        var ex = Excluded();
        var all = AllStyles();
        var missing = MissingList();
        if (styleAskId != null && (styleAskKind == "remove") != StyleInfo.OnDisk(styleAskId)) styleAskKind = styleAskId = null;   // (done meanwhile)

        // (Loopscape says in wallstatus.txt how many wide versions its spanned monitors would fetch: "wide=<count> <bytes>")
        int wideN = 0; long wideBytes = 0;
        string wideV;
        if (st.TryGetValue("wide", out wideV))
        {
            var wp = wideV.Split(' ');
            if (wp.Length == 2) { int.TryParse(wp[0], out wideN); long.TryParse(wp[1], out wideBytes); }
        }
        if (missing.Count > 1 || wideN > 0)
        {
            long bytes = wideBytes;
            foreach (string s in missing) bytes += StyleInfo.SizeOf(s);
            bool busy = missing.Any(s => { string x = DownloadState(s, state); return x != null && x != "Download failed"; })
                        || state.Contains("downloading wide ");
            var getAll = Button("Download all", delegate
            {
                Command("download all", false, "Loopscape isn't running", r => { if (r.Ok) { foreach (string s in missing) Asked(s); RebuildSoon(); } });
            });
            string wides = wideN + (wideN == 1 ? " wide version" : " wide versions");
            string what = wideN == 0 ? missing.Count + " not downloaded"
                        : missing.Count == 0 ? wides + " not downloaded"
                        : missing.Count + (missing.Count == 1 ? " wallpaper and " : " wallpapers and ") + wides + " not downloaded";
            Row(what, bytes > 0 ? "About " + StyleInfo.MB(bytes) : null, getAll, busy ? "Downloading..." : null);
            if (busy) getAll.Enabled = false;
        }
        if (styleAskId != null) StyleAskRow(mode);

        if (stripFor != null && (!all.Contains(stripFor) || !StyleInfo.OnDisk(stripFor) && stripFor != "rotate")) stripFor = null;
        if (stripFor != null) gridStrip = StyleStrip(stripFor, ex);
        StyleGrid(all, (s, tags, ts) => StyleTile(s, mode, playing, ex, ts, state, tags));
    }

    // The search box, the tag pills and the styles they let through, as tiles (make: a style's tile, from its tags and
    // the tile size). Also the Playlists page's editor.
    void StyleGrid(List<string> all, Func<string, List<string>, Size, Tile> make)
    {
        // ---- search box and tag pills ----
        var search = new PadBox
        {
            Name = "styles:search", Text = styleQuery, MaxLength = 40, Font = Theme.Body,
            BackColor = Theme.Card, ForeColor = Theme.Text, AccessibleName = "Search styles", Width = width,
            Location = new Point(x0, y + Theme.Px(4))
        };
        search.HandleCreated += delegate { SendMessage(search.Handle, 0x1501, IntPtr.Zero, "Search wallpapers or tags"); search.SelectionStart = search.Text.Length; };
        search.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape && search.Text.Length > 0) { e.SuppressKeyPress = true; search.Clear(); } };
        content.Controls.Add(search);
        y = search.Bottom + Theme.Px(10);

        var tagsOf = new Dictionary<string, List<string>>();
        foreach (string s in all) tagsOf[s] = StyleTags(s);
        var pills = new List<TagPill>();
        int px = x0;
        foreach (string tag in StyleInfo.TagOrder)
        {
            if (!tagsOf.Values.Any(t => t.Contains(tag))) continue;
            var pill = new TagPill(tag) { Name = "tag:" + tag, On = styleTags.Contains(tag), AccessibleName = "Tag " + tag };
            if (px + pill.Width > x0 + width) { px = x0; y += pill.Height + Theme.Px(6); }
            pill.Location = new Point(px, y);
            px += pill.Width + Theme.Px(6);
            content.Controls.Add(pill);
            pills.Add(pill);
        }
        styleTags.RemoveWhere(t => !pills.Exists(p => p.Text == t));   // (a tag no style has now)
        if (pills.Count > 0) y += pills[0].Height + Theme.Px(14);

        // ---- the grid ----
        Size ts = TileSize(width >= Theme.Px(760) ? 5 : 4, true);
        var tiles = new List<KeyValuePair<Tile, string>>();
        foreach (string s in all)
        {
            var t = make(s, tagsOf[s], ts);
            content.Controls.Add(t);
            tiles.Add(new KeyValuePair<Tile, string>(t, s));
            Thumbs.Get(t.ImagePath);   // (every picture starts loading now, not as it scrolls into view)
        }
        var none = new Label { Text = "No wallpapers match", ForeColor = Theme.Sub, AutoSize = true, Location = new Point(x0, y), BackColor = Color.Transparent };
        content.Controls.Add(none);
        // a wallpaper's own options, opened under its row (StyleStrip): the rows after it move down to make room
        var strip = gridStrip as StripPanel;
        string stripId = strip != null ? strip.Style : null;
        gridStrip = null;
        if (strip != null) content.Controls.Add(strip);
        int top = y, gap = Theme.Px(12);
        int across = Math.Max(1, (width + gap) / (ts.Width + gap));
        // lays the grid out again for what's typed and the pills on (in place: the page isn't built again, so the
        // search box keeps the focus and the page its scroll)
        var panel = content;   // (the page this grid is on: a search's unseen page, too)
        bool gridBuilt = false;
        Func<int> filter = null;
        Func<int> layOut = () =>
        {
            int i = 0;
            // (a control's place counts from what's in view: once the page is scrolled, top is that much higher)
            int dy = panel.AutoScrollPosition.Y;
            none.Top = top + dy;
            // the strip's row: where its wallpaper's tile falls among those shown (none: the strip hides)
            int stripRow = -1, stripCol = 0;
            if (strip != null)
            {
                int k = 0;
                foreach (var kv in tiles)
                {
                    if (!StyleMatches(kv.Value, tagsOf[kv.Value], styleQuery)) continue;
                    if (kv.Value == stripId) { stripRow = k / across; stripCol = k % across; break; }
                    k++;
                }
            }
            int extra = stripRow >= 0 ? strip.Height - strip.Notch + gap : 0;
            Func<int, int> rowTop = r => top + dy + r * (ts.Height + gap) + (stripRow >= 0 && r > stripRow ? extra : 0);
            foreach (var kv in tiles)
            {
                bool show = StyleMatches(kv.Value, tagsOf[kv.Value], styleQuery);
                if (show) kv.Key.Location = new Point(x0 + (i % across) * (ts.Width + gap), rowTop(i / across));
                kv.Key.Visible = show;
                kv.Key.Tag = show ? null : Filtered;   // (left out of a Ctrl+F search too)
                if (show) i++;
            }
            if (strip != null)
            {
                strip.Visible = stripRow >= 0;
                strip.Tag = stripRow >= 0 ? null : Filtered;
                if (stripRow >= 0)
                {
                    strip.Location = new Point(x0, rowTop(stripRow) + ts.Height + gap - strip.Notch);
                    int nx = stripCol * (ts.Width + gap) + ts.Width / 2;
                    if (strip.NotchX != nx) { strip.NotchX = nx; strip.Invalidate(); }
                }
            }
            none.Visible = i == 0;
            // (this.search: what Ctrl+F looks for) hidden ones drop out of its results, ones shown again come back
            if (this.search.Length > 0)
            {
                found.RemoveAll(c => c.Tag == Filtered || (c.Parent != null && c.Parent.Tag == Filtered));
                if (gridBuilt && panel == content)
                {
                    foreach (var kv in tiles)
                        if (kv.Key.Visible && !found.Contains(kv.Key) && Marks.Has(WordsOf(kv.Key), this.search)) { kv.Key.Mark = this.search; found.Add(kv.Key); }
                    // (the strip's parts were marked when it was made: only counted again)
                    if (strip != null && strip.Tag != Filtered) CountAgain(strip);
                    // (the sidebar's counts follow what the filter lets through: once the grid is laid out)
                    searchIndex = null;
                    BeginInvoke((MethodInvoker)delegate { if (this.search.Length > 0 && searchIndex == null && !indexing) CountFound(false); });
                }
            }
            // the page ends under what's shown (the grid is the page's last part), but no higher than the bottom of
            // the view: a shorter page would scroll up by itself, out from under the search box and pills
            int bottom = i == 0 ? none.Bottom + Theme.Px(12) : top + dy + ((i + across - 1) / across) * (ts.Height + gap) + extra;
            var end = panel.Controls["page:end"];
            if (end != null) end.Top = Math.Max(bottom, dy == 0 ? bottom : panel.ClientSize.Height - end.Height);
            return i;
        };
        // (once the page is up: its drawing paused while the tiles move and hide, then drawn once)
        filter = () =>
        {
            if (!gridBuilt) return layOut();
            bool frozen = Freeze(panel);
            panel.SuspendLayout();
            try { return layOut(); }
            finally
            {
                panel.ResumeLayout(true);   // (and laid out: the scroll range follows the grid's new length)
                if (frozen) { SendMessage(panel.Handle, 0x000B, (IntPtr)1, IntPtr.Zero); Redraw(panel); }
                if (slimBar != null && panel == content) slimBar.Invalidate();
            }
        };
        search.TextChanged += delegate { styleQuery = search.Text; filter(); };
        search.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) e.SuppressKeyPress = true; };   // (no beep)
        foreach (var p in pills)
        {
            var pill = p;
            pill.Click += delegate
            {
                pill.On = !pill.On;
                if (pill.On) styleTags.Add(pill.Text); else styleTags.Remove(pill.Text);
                pill.Invalidate();
                filter();
            };
        }
        int shown = filter();
        gridBuilt = true;
        // (strip.Tag, not Visible: the page is built unseen, so Visible says no until it's shown)
        if (strip != null && stripOpened && !indexing) { stripOpened = false; if (strip.Tag != Filtered) ShowBand(strip); }
        var warmPage = panel;
        if (panel.IsHandleCreated) panel.BeginInvoke((MethodInvoker)delegate { Tile.Warm(warmPage); });
        y = shown == 0 ? none.Bottom + Theme.Px(12) : top + ((shown + across - 1) / across) * (ts.Height + gap)
            + (strip != null && strip.Tag != Filtered ? strip.Height - strip.Notch + gap : 0);
    }

    // ---- a wallpaper's own options, in a strip under its tile: its colors, its speed when drawn live, rotation,
    // Remove. Opened by clicking the wallpaper that's on (or Options in a tile's menu); one at a time. ----
    static string stripFor;   // the wallpaper whose options are open (kept while the window is open)
    Control gridStrip;        // the strip StyleGrid lays out with the tiles (BuildStyles makes it)
    static bool stripOpened;  // just opened: scrolled into view once the page is up

    // the wallpapers with options beyond rotation: colors or a live speed
    bool HasOptions(string id) { return ColorStyles.Contains(id) || LiveStyles().Contains(id); }

    StripPanel StyleStrip(string id, HashSet<string> ex)
    {
        var sp = new StripPanel { Style = id, Name = "strip:" + id, Width = width };
        int pad = Theme.Px(Space.L), inner = width - 2 * pad, cy = sp.Notch + pad, gap = Theme.Px(Space.M);
        var title = new Label { Text = StyleInfo.Pretty(id), Font = Theme.Head, ForeColor = Theme.Text, AutoSize = true, BackColor = Theme.Card, Location = new Point(pad, cy) };
        sp.Controls.Add(title);
        var close = new TextLink("Close", Theme.Body) { Name = "strip:close", AccessibleName = "Close " + StyleInfo.Pretty(id) + " options", BackColor = Theme.Card };
        close.Location = new Point(width - pad - close.Width + Theme.Px(Space.XS) / 2, cy);
        close.Click += delegate { stripFor = null; searchIndex = null; focusNext = "style:" + id; RebuildSoon(); };
        sp.Controls.Add(close);
        cy = title.Bottom + Theme.Px(Space.M);

        // ---- colors: each option as a small tile, the custom ones too ----
        if (ColorStyles.Contains(id))
        {
            var all = ColorOptions();
            List<ColorOption> opts;
            if (!all.TryGetValue(id, out opts)) opts = new List<ColorOption>();
            string chosen;
            if (!ColorChoice().TryGetValue(id, out chosen)) chosen = "original";
            bool isCustom = chosen.StartsWith("custom-");
            if (opts.Count == 0)
            {
                var wait = new Label { Text = "Its colors show once it has played", ForeColor = Theme.Sub, AutoSize = true, BackColor = Theme.Card, Location = new Point(pad, cy) };
                sp.Controls.Add(wait);
                cy = wait.Bottom + Theme.Px(Space.L);
            }
            else
            {
                var tiles = new List<Tile>();
                int across = Math.Max(3, (inner + gap) / (Theme.Px(150) + gap));
                int tw = (inner - (across - 1) * gap) / across, th = tw * 9 / 16 + Theme.Px(12) + Tile.TitleH;
                foreach (var o in opts)
                {
                    var opt = o;
                    var t = new Tile(tw, th)
                    {
                        Name = "scolor:" + o.Id, Title = o.Name, Swatches = o.Swatch, Selected = !isCustom && o.Id == chosen,
                        ImagePath = Path.Combine(Files.Colors, id + "-" + o.Id + ".png")
                    };
                    t.Click += delegate { if (ChooseColor(id, opt.Id)) RebuildSoon(); };
                    tiles.Add(t);
                }
                if (Custom.ContainsKey(id))
                {
                    var cols = CustomFor(id, opts);
                    var sw = Custom[id].Swatch.Select(n => cols[n - 1]).ToArray();
                    string full = Path.Combine(Files.Colors, id + "-" + CustomId(cols) + ".png");
                    var t = new Tile(tw, th) { Name = "scolor:custom", Title = "Custom", Swatches = sw, Selected = isCustom, ImagePath = File.Exists(full) ? full : null };
                    var c2 = cols;
                    t.Click += delegate { if (ChooseCustom(id, c2)) RebuildSoon(); };
                    tiles.Add(t);
                }
                for (int i = 0; i < tiles.Count; i++)
                {
                    tiles[i].Location = new Point(pad + (i % across) * (tw + gap), cy + (i / across) * (th + gap));
                    sp.Controls.Add(tiles[i]);
                }
                cy += ((tiles.Count + across - 1) / across) * (th + gap) + Theme.Px(Space.XS);
            }
        }

        // ---- speed, for one drawn live ----
        if (LiveStyles().Contains(id))
        {
            var holder = SpeedControl(id, inner - Theme.Px(160));
            var l = new Label { Text = "Speed", ForeColor = Theme.Text, AutoSize = true, BackColor = Theme.Card };
            l.Location = new Point(pad, cy + (holder.Height - l.PreferredHeight) / 2);
            holder.Location = new Point(width - pad - holder.Width, cy);
            OnFill(holder, Theme.Card);
            sp.Controls.Add(l); sp.Controls.Add(holder);
            cy += holder.Height + Theme.Px(Space.L);
        }

        // ---- rotation, Remove ----
        int bx = pad;
        var buttons = new List<FlatButton>();
        if (StyleInfo.Builtin(id))
        {
            bool left = ex.Contains(id);
            var rot = Button(left ? "Put back in rotation" : "Leave out of rotation", delegate
            {
                ToggleExcluded(id);
                focusNext = "strip:rotation";
                RebuildSoon();
            });
            rot.Name = "strip:rotation";
            buttons.Add(rot);
        }
        if (ColorStyles.Contains(id) && Custom.ContainsKey(id))
        {
            var edit = Button("Edit custom colors", delegate { colorStyle = id; ShowPage("Colors"); });
            edit.Name = "strip:colors";
            buttons.Add(edit);
        }
        if (StyleInfo.Catalogue().Contains(id) && StyleInfo.OnDisk(id))
        {
            var rm = Button("Remove...", delegate { styleAskKind = "remove"; styleAskId = id; focusNext = "styleask:cancel"; RebuildSoon(); });
            rm.Name = "strip:remove";
            buttons.Add(rm);
        }
        foreach (var b in buttons)
        {
            if (bx > pad && bx + b.Width > width - pad) { bx = pad; cy += b.Height + Theme.Px(Space.S); }
            b.Location = new Point(bx, cy);
            b.OnCard = true;
            sp.Controls.Add(b);
            bx += b.Width + Theme.Px(Space.S);
        }
        if (buttons.Count > 0) cy += buttons[0].Height;
        sp.Height = cy + pad;
        return sp;
    }

    // The options strip: a card with a notch pointing up at its wallpaper's tile (NotchX, from the strip's left)
    public class StripPanel : Panel
    {
        public string Style;
        public int NotchX = -1;
        public int Notch { get { return Theme.Px(10); } }
        public StripPanel() { DoubleBuffered = true; BackColor = Theme.Card; TabStop = false; }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Back);
            Theme.Smooth(g);
            int n = Notch;
            using (var p = Theme.Round(new Rectangle(0, n, Width - 1, Height - 1 - n), Theme.Px(Radius.Card)))
            using (var b = new SolidBrush(Theme.Card))
            {
                g.FillPath(b, p);
                if (NotchX > 0) g.FillPolygon(b, new[] { new Point(NotchX - n - 1, n + 1), new Point(NotchX, 0), new Point(NotchX + n + 1, n + 1) });
            }
        }
    }

    // The question above the grid: download a style (Download, Download and play) or remove one
    void StyleAskRow(string mode)
    {
        string id = styleAskId, name = StyleInfo.Pretty(id);
        bool remove = styleAskKind == "remove";
        var box = new Panel { BackColor = Theme.Back, Height = Theme.Px(32) };
        var buttons = new List<FlatButton>();
        Action done = () => { styleAskKind = styleAskId = null; focusNext = "style:" + id; RebuildSoon(); };   // (Rebuild: the search box, if it's hidden now)
        if (remove)
        {
            var yes = Button("Remove", delegate
            {
                Command("remove " + id, false, "Loopscape isn't running", r => { if (r.Ok) { askedFor.Remove(id); Say("Removed " + name, false); RebuildSoon(); } });
                done();
            });
            yes.Danger = true;
            yes.AccessibleName = "Remove " + name;
            buttons.Add(yes);
        }
        else
        {
            var get = Button("Download", delegate
            {
                Asked(id);   // (shown as asked for at once; it expires if nothing comes of it)
                Command("download " + id, false, "Loopscape isn't running", r => { if (!r.Ok) { askedFor.Remove(id); RebuildSoon(); } });
                done();
            });
            get.Primary = true;
            get.AccessibleName = "Download " + name;
            buttons.Add(get);
            var play = Button("Download and play", delegate
            {
                Set("panel", "WallpaperMode", id);
                done();
            });
            play.AccessibleName = "Download and play " + name;
            buttons.Add(play);
        }
        var no = Button("Cancel", delegate { done(); });
        buttons.Add(no);
        buttons[0].Name = "styleask:yes";
        no.Name = "styleask:cancel";
        int bx = 0;
        foreach (var b in buttons) { b.Location = new Point(bx, 0); box.Controls.Add(b); bx += b.Width + Theme.Px(8); }
        box.Width = bx - Theme.Px(8);
        long size = StyleInfo.SizeOf(id);
        string hint = remove ? "You can download it again" : size > 0 ? "About " + StyleInfo.MB(size) : null;
        AskBand(hint != null);
        var band = Row((remove ? "Remove " : "Download ") + name + "?", hint, box, null);
        y += Theme.Px(8);
        ShowBand(band);
    }

    static Font BigName { get { return Theme.Name; } }

    // A rounded card behind a group of controls
    // Drawn once into a picture and shown again (as the tiles): at each step of a scroll every card in view is drawn,
    // and filling a large rounded card smoothly each time made the page fall behind the wheel and keep moving after it
    class CardPanel : Panel
    {
        Bitmap cache;
        string cacheKey;
        public CardPanel() { DoubleBuffered = true; BackColor = Theme.Back; }
        bool Opaque { get { return BackColor.A == 255; } }
        protected override void OnPaintBackground(PaintEventArgs e) { if (!Opaque) base.OnPaintBackground(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (!Opaque) { Draw(e.Graphics); return; }
            string key = Width + "x" + Height + "|" + BackColor.ToArgb() + "|" + Theme.Card.ToArgb() + "|" + Theme.Px(8);
            if (cache == null || key != cacheKey)
            {
                if (cache != null) cache.Dispose();
                cache = new Bitmap(Math.Max(1, Width), Math.Max(1, Height), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(cache)) { g.Clear(BackColor); Draw(g); }
                cacheKey = key;
            }
            e.Graphics.DrawImageUnscaled(cache, 0, 0);
        }
        void Draw(Graphics g)
        {
            Theme.Smooth(g);
            using (var p = Theme.Round(new Rectangle(0, 0, Width - 1, Height - 1), Theme.Px(8)))
            using (var b = new SolidBrush(Theme.Card)) g.FillPath(b, p);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && cache != null) { cache.Dispose(); cache = null; }
            base.Dispose(disposing);
        }
    }

    Tile StyleTile(string id, string mode, string playing, HashSet<string> ex, Size ts, string state, List<string> tags)
    {
        bool here = id == "rotate" || StyleInfo.OnDisk(id);
        bool inRotation = StyleInfo.Builtin(id);
        string dl = here ? null : DownloadState(id, state);
        long size = here ? 0 : StyleInfo.SizeOf(id);
        // the note: for one not downloaded, that (or how its download is going) and its size; else its own tags
        string note = !here ? (dl ?? "Not downloaded") + (dl == null && size > 0 ? " · " + StyleInfo.MB(size) : "")
                    : string.Join(" · ", tags.Where(g => g != "downloaded").ToArray());
        var t = new Tile(ts.Width, ts.Height)
        {
            Name = "style:" + id,
            Title = StyleInfo.Pretty(id),
            Note = note.Length > 0 ? note : null,
            ImagePath = here ? StillOf(id) : (File.Exists(StillOf(id)) ? StillOf(id) : null),
            Preview = Previews.Has(id) ? id : null,
            Selected = id == mode,
            // (no "Playing" label: the header above says what's playing)
            Struck = here && inRotation && ex.Contains(id),
            Faded = !here,
        };
        t.AccessibleDescription = !here ? (dl ?? "Not downloaded") : !inRotation ? "Not in rotation"
                                : ex.Contains(id) ? "Left out of rotation" : "In rotation";
        EventHandler pick = delegate
        {
            if (id == WallMode())
            {
                if (page != "Wallpaper") return;   // (Monitors: already the one playing)
                if (!HasOptions(id) && !StyleInfo.Builtin(id) && !StyleInfo.Catalogue().Contains(id)) return;
                stripFor = stripFor == id ? null : id; stripOpened = stripFor != null; searchIndex = null;
                focusNext = stripFor != null ? "strip:close" : "style:" + id;
                RebuildSoon();
                return;
            }
            if (Set("panel", "WallpaperMode", id))
            {
                // the ring moves to it now, drawn before the page is made again (~0.1 s on a long grid)
                if (t.Parent != null)
                {
                    foreach (Control c in t.Parent.Controls)
                    {
                        var o = c as Tile;
                        if (o != null && o.Selected != (o == t)) { o.Selected = o == t; o.Invalidate(); }
                    }
                    t.Parent.Update();
                }
                // (its options open under it on the Wallpaper page; elsewhere, Monitors, none wait to open there later)
                stripFor = page == "Wallpaper" && HasOptions(id) ? id : null; stripOpened = stripFor != null; searchIndex = null;
                RebuildSoon();
            }
        };
        EventHandler ask = delegate
        {
            // (on its way already: as it is now, the page may be a while old)
            var stNow = Files.ReadPairs(Path.Combine(Files.State, "wallstatus.txt"));
            string dlNow = DownloadState(id, stNow.ContainsKey("state") ? stNow["state"] : "");
            if (dlNow != null && dlNow != "Download failed") return;
            styleAskKind = "download"; styleAskId = id; focusNext = "styleask:yes"; RebuildSoon();
        };
        t.Click += here ? pick : ask;
        t.MenuMaker = () =>
        {
            var menu = new DarkMenu();
            if (here)
            {
                menu.Add("Play " + StyleInfo.Pretty(id), pick);
                // (the options open on the Wallpaper page, the one place they're shown: from Monitors it goes there)
                menu.Add("Options", delegate
                {
                    stripFor = id; stripOpened = true; searchIndex = null; focusNext = "strip:close";
                    if (page != "Wallpaper") { pageStamp++; ShowPage("Wallpaper"); } else RebuildSoon();   // (a kept Wallpaper page has no strip)
                });
                if (inRotation)
                    menu.Add(ex.Contains(id) ? "Put back in rotation" : "Leave out of rotation", delegate
                    {
                        ToggleExcluded(id);
                        RebuildSoon();
                    });
                if (StyleInfo.Catalogue().Contains(id))
                    menu.Add("Remove...", delegate { styleAskKind = "remove"; styleAskId = id; focusNext = "styleask:cancel"; RebuildSoon(); });
            }
            else menu.Add("Download " + StyleInfo.Pretty(id) + "...", ask);
            menu.Opening += delegate { modal++; };
            menu.Closed += delegate { modal--; };
            return menu;
        };
        return t;
    }

    // A rounded picture
    class PictureFrame : Control
    {
        public string ImagePath;
        public string Style;   // no still on this PC: the style's preview's first frame, as the tiles show
        public bool Large;     // the big preview: a sharper picture (Thumbs' large ones)
        public PictureFrame() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true); BackColor = Color.Transparent; TabStop = false; }
        // The picture scaled once to the frame and kept (scaling the big preview's large picture smoothly at every
        // step of a scroll took longer than a frame); made again when the size or the picture changes
        Bitmap cache;
        Image cacheImg;
        string cacheKey;
        protected override void OnPaint(PaintEventArgs e)
        {
            // (large: the small one meanwhile, so it isn't blank while the big one loads)
            Image img = Large ? (Thumbs.Get(ImagePath, true) ?? Thumbs.Get(ImagePath)) : Thumbs.Get(ImagePath);
            if (img == null && Style != null && Previews.Has(Style)) img = Previews.First(Style);
            string key = Width + "x" + Height + "|" + Large + "|" + Theme.Px(Large ? 8 : 6);
            if (cache == null || key != cacheKey || !ReferenceEquals(img, cacheImg))
            {
                if (cache != null) cache.Dispose();
                // (see-through outside the rounded corners: what's behind shows there, as before)
                cache = new Bitmap(Math.Max(1, Width), Math.Max(1, Height), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(cache))
                {
                    Theme.Smooth(g);
                    Thumbs.DrawCover(g, img, new Rectangle(0, 0, Width - 1, Height - 1), Theme.Px(Large ? 8 : 6), 255);
                }
                cacheKey = key;
                cacheImg = img;
            }
            e.Graphics.DrawImageUnscaled(cache, 0, 0);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && cache != null) { cache.Dispose(); cache = null; }
            base.Dispose(disposing);
        }
    }

    // ================= Colors =================
    // Loopscape (ColorVariants.cs) lists each style's color options in colors\colors.txt and makes a preview of each
    // (<style>-<option>.png). The choice is WallColors ("halftone:ember,riso:original,..."): every style is written, so
    // it always wins over colors= in Loopscape.ini. Custom colors are in the option's name, as hex codes in
    // ColorVariants.cs's order ("moon:custom-070402-6b3f1a-ffe3a8"); WallCustomColors keeps each style's last custom
    // colors, so picking a preset doesn't lose them. Saved color sets are in the data folder's ColorSets.txt.

    static readonly string[] ColorStyles = { "halftone", "riso", "moon", "code-rain" };
    class CustomInfo { public string[] Names; public int[] Swatch; public string Note; public string[] Original; }
    static readonly Dictionary<string, CustomInfo> Custom = new Dictionary<string, CustomInfo> {
        { "halftone", new CustomInfo { Names = new[] { "Back", "1", "2", "3", "4", "5" }, Swatch = new[] { 3, 4, 6 }, Note = "Background, then dots from dark (1) to light (5)",
                                      Original = new[] { "030408", "030f10", "0a3a3c", "1e7f7a", "8fd3c1", "f3f1de" } } },
        { "riso", new CustomInfo { Names = new[] { "Paper", "Ink 1", "Ink 2" }, Swatch = new[] { 1, 2, 3 }, Note = "Paper and two inks",
                                  Original = new[] { "f5eddb", "f5642c", "2c4e9e" } } },
        { "moon", new CustomInfo { Names = new[] { "Sky", "Dark", "Light" }, Swatch = new[] { 1, 2, 3 }, Note = "Sky, then moon dots from dark to light",
                                  Original = new[] { "030408", "4c5c8f", "f2f0db" } } },
        { "code-rain", new CustomInfo { Names = new[] { "Back", "1", "2", "3", "4", "5" }, Swatch = new[] { 3, 4, 6 }, Note = "Background, then letters from dim (1) to bright (5)",
                                       Original = new[] { "05090a", "05090a", "254d40", "44846b", "78bb97", "cbe8cc" } } },
    };
    // Ready-made gradients for the custom colors: name, then Halftone's, Riso mountains', Halftone moon's and (when it
    // differs from Halftone's) Code rain's colors. As in the old panel (settings.lua GRADIENTS): Riso mountains' inks only
    // darken the paper, so no ink is lighter than its paper (Synthwave's inks are on pale lilac paper); Halftone's
    // Pastel dots go from peach to lavender, darker toward the bright corner; Halftone moon's ramp brightens all the way.
    static readonly string[][] Gradients = {
        new[] { "Sunset", "1a0b2e 260d39 9c2a5b e0503a f59b42 ffe08a", "fff1e0 e0503a 5a1a6b", "1a0b2e 9c2a5b ffd38a" },
        new[] { "Ocean", "031a2b 042438 0a7c8c 2eb5a8 8de0c8 e6fff5", "eef7f6 0a6c8c 053050", "031a2b 0a6c8c bff3ec" },
        new[] { "Viridis", "0d0716 1b0626 3b528b 21918c 5ec962 fde725", "f7f7e8 21918c 440154", "0d0716 3b528b fde725" },
        new[] { "Magma", "050310 120628 8c2981 de4968 fe9f6d fcfdbf", "fcf6e6 de4968 3b0f70", "050310 8c2981 fcfdbf" },
        new[] { "Synthwave", "120024 190332 7a1fa2 ff2e97 ff9e3d fff36b", "fff5ff ff2e97 22e3ff", "120024 a01e66 22e3ff" },
        new[] { "Pastel", "fffaf5 fbf1ef ffd6a5 f4b6c2 c3a5d9 9d8fc6", "fffaf5 f4a6b8 9fc8e8", "3c3f66 b8a4e3 fde2f3", "fffaf5 e6dfe9 c3a5d9 f4b6c2 ffd6a5 fdffb6" },
        new[] { "Mono", "0a0a0a 141414 666666 999999 cccccc ffffff", "f2f0ea 1a1a1a 8a8a8a", "000000 555555 f0f0f0" },
        new[] { "Vaporwave", "1b1035 2f174c b967ff ff71ce 01cdfe 05ffa1", "fff0f8 ff71ce 01cdfe", "1b1035 b967ff 01cdfe" },
    };
    static string[] GradientFor(string[] g, string style)
    {
        string s = style == "riso" ? g[2] : style == "moon" ? g[3] : style == "code-rain" && g.Length > 4 ? g[4] : g[1];   // code rain shares Halftone's unless it has its own
        return s.Split(' ');
    }

    string colorStyle = "halftone";
    const int SetsMax = 7;

    Dictionary<string, List<ColorOption>> ColorOptions()
    {
        var d = new Dictionary<string, List<ColorOption>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string raw in File.ReadAllLines(Path.Combine(Files.Colors, "colors.txt")))
            {
                string l = raw.Trim();
                if (l.Length == 0 || l.StartsWith(";")) continue;
                var p = l.Split('|');
                if (p.Length < 5) continue;
                var o = new ColorOption
                {
                    Id = p[1].Trim().ToLowerInvariant(), Name = p[2].Trim(),
                    Swatch = p[3].Split(',').Select(s => s.Trim().TrimStart('#').ToLowerInvariant()).ToArray(),
                    All = p[4].Split(',').Select(s => s.Trim().TrimStart('#').ToLowerInvariant()).ToArray()
                };
                string st = p[0].Trim().ToLowerInvariant();
                if (!d.ContainsKey(st)) d[st] = new List<ColorOption>();
                d[st].Add(o);
            }
        }
        catch { }
        return d;
    }

    // The colors of custom option id of style ("custom-rrggbb-..."), or null if it isn't one, or has the wrong count
    static string[] CustomColors(string style, string id)
    {
        CustomInfo c;
        if (!Custom.TryGetValue(style, out c) || id == null || !id.StartsWith("custom-")) return null;
        var list = id.Substring(7).Split('-');
        foreach (string h in list) if (!Regex.IsMatch(h, "^[0-9a-fA-F]{6}$")) return null;
        return list.Length == c.Names.Length ? list.Select(h => h.ToLowerInvariant()).ToArray() : null;
    }
    static string CustomId(string[] colors) { return "custom-" + string.Join("-", colors); }

    // "halftone:ember,riso:custom-..." as style -> option; broken entries are left out, as Loopscape leaves them out
    static Dictionary<string, string> ReadChoice(string text)
    {
        var t = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string part in (text ?? "").Split(','))
        {
            var m = Regex.Match(part, @"^\s*([A-Za-z0-9-]+)\s*:\s*([A-Za-z0-9-]+)\s*$");
            if (!m.Success) continue;
            string s = m.Groups[1].Value.ToLowerInvariant(), id = m.Groups[2].Value.ToLowerInvariant();
            if (!id.StartsWith("custom-") || CustomColors(s, id) != null) t[s] = id;
        }
        return t;
    }
    // (parsed once per setting: a page build asks for every style's; a copy, as callers may change it)
    string choiceText;
    Dictionary<string, string> choice;
    Dictionary<string, string> ColorChoice()
    {
        string text = Inc("WallColors", "");
        if (text.Length == 0 && !wallHas.Contains("WallColors")) text = IniValue("colors", "");   // (one cleared in Wallpaper.ini wins, as in Loopscape: Config.cs LoadConfig)
        if (choice == null || text != choiceText) { choice = ReadChoice(text); choiceText = text; }
        return new Dictionary<string, string>(choice, StringComparer.OrdinalIgnoreCase);
    }

    // A style's custom colors: the chosen ones, else its last ones (WallCustomColors), else the option it uses now
    string[] CustomFor(string style, List<ColorOption> opts)
    {
        var c = Custom[style];
        string chosen;
        ColorChoice().TryGetValue(style, out chosen);
        string kept;
        ReadChoice(Inc("WallCustomColors", "")).TryGetValue(style, out kept);
        var list = CustomColors(style, chosen) ?? CustomColors(style, kept);
        if (list != null) return list;
        foreach (string want in new[] { chosen ?? "original", "original" })
            foreach (var o in opts ?? new List<ColorOption>())
                if (o.Id == want && o.All.Length == c.Names.Length) return o.All;
        // (no colors.txt yet: the original colors. Grey steps gave Riso mountains black paper, which no ink shows on.)
        return (string[])c.Original.Clone();
    }

    bool ChooseColor(string style, string id)
    {
        var choice = ColorChoice();
        choice[style] = id;
        var parts = new List<string>();
        foreach (string s in ColorStyles) parts.Add(s + ":" + (choice.ContainsKey(s) ? choice[s] : "original"));
        return Set("panel", "WallColors", string.Join(",", parts.ToArray()));
    }

    // the custom colors kept for it, and picked, in one write
    bool ChooseCustom(string style, string[] colors)
    {
        string id = CustomId(colors);
        var keep = ReadChoice(Inc("WallCustomColors", ""));
        keep[style] = id;
        var parts = new List<string>();
        foreach (string s in ColorStyles) if (keep.ContainsKey(s)) parts.Add(s + ":" + keep[s]);
        var choice = ColorChoice();
        choice[style] = id;
        var picked = new List<string>();
        foreach (string s in ColorStyles) picked.Add(s + ":" + (choice.ContainsKey(s) ? choice[s] : "original"));
        return SetMany("panel", "WallCustomColors", string.Join(",", parts.ToArray()), "WallColors", string.Join(",", picked.ToArray()));
    }

    void BuildColors()
    {
        PageTitle("Colors");
        var all = ColorOptions();
        var styles = ColorStyles.Where(s => all.ContainsKey(s) || StyleInfo.OnDisk(s)).ToList();
        if (styles.Count == 0)
        {
            AddText("No color options yet: play Halftone ripples, Riso mountains, Halftone moon or Code rain once", Theme.Sub);
            return;
        }
        if (!styles.Contains(colorStyle)) colorStyle = styles[0];

        // the styles, as one row of small choices showing each in its chosen colors (what's below is for the one picked)
        Heading("Wallpaper");
        var styleTiles = new List<Tile>();
        int across = Math.Max(4, styles.Count), gap = Theme.Px(12);
        var small = new Size(Math.Max(Theme.Px(130), (width - (across - 1) * gap) / across), Theme.Px(48));
        foreach (string s in styles)
        {
            string st = s;
            var t = new Tile(small.Width, small.Height) { Name = "cstyle:" + s, Title = StyleInfo.Pretty(s), ImagePath = StillOf(s), Selected = s == colorStyle, Compact = true };
            t.Click += delegate { colorStyle = st; searchIndex = null; RebuildSoon(); };   // (the page reads differently: a search counts again)
            styleTiles.Add(t);
        }
        Grid(styleTiles);

        List<ColorOption> opts;
        if (!all.TryGetValue(colorStyle, out opts)) opts = new List<ColorOption>();
        string chosen;
        if (!ColorChoice().TryGetValue(colorStyle, out chosen)) chosen = "original";
        bool isCustom = chosen.StartsWith("custom-");

        // (the preset colors are with each wallpaper's tile on the Wallpaper page: StyleStrip. This page makes your own.)
        if (!Custom.ContainsKey(colorStyle)) { codeFor = NoCode; codeText = codeFrom = null; if (entryFor == "colorname") entryFor = entryText = entryFrom = null; return; }   // (no draft to come back to)

        // ---- the custom colors ----
        Heading("Your colors");
        var info = Custom[colorStyle];
        var colors = CustomFor(colorStyle, opts);
        if (!isCustom)
        {
            // another option plays now: these show once they're used (or edited, which uses them)
            string on = opts.Where(o => o.Id == chosen).Select(o => o.Name).FirstOrDefault() ?? "Original";
            var cols0 = colors;
            var use = Button("Use", delegate { if (ChooseCustom(colorStyle, cols0)) RebuildSoon(); });
            use.Primary = true;
            use.Name = "color:use";
            Row("Not in use", on + " plays now", use, null);
            use.Enabled = codeFor == NoCode;   // (typed or pasted codes open: Apply uses those)
            y += Theme.Px(Space.M);
        }
        AddText(info.Note, Theme.Sub);
        string inkNote = LightInkNote(colorStyle, colors);
        if (inkNote != null) AddText(inkNote, Theme.Warn);
        int cx = x0;
        var chips = new Chip[colors.Length];
        for (int i = 0; i < colors.Length; i++)
        {
            int k = i;
            var chip = chips[i] = new Chip { Name = "chip:" + i, Color = Theme.Parse(colors[i]), Caption = info.Names[i], Location = new Point(cx, y) };
            chip.Click += delegate { EditChip(colors, k, chip); };
            var menu = new DarkMenu();
            menu.Add("Pick a color...", delegate { EditChip(colors, k, chip); });
            menu.Add("Type a code...", delegate { StartCode(k, "chip:" + k); });
            menu.Opening += delegate { modal++; };
            menu.Closed += delegate { modal--; };
            chip.ContextMenuStrip = menu;
            content.Controls.Add(chip);
            cx += chip.Width + Theme.Px(6);
        }
        y += Theme.Px(70);

        if (codeFor != NoCode && codeStyle != colorStyle) { codeFor = NoCode; codeText = codeFrom = null; }   // (another style since)
        if (codeFor != NoCode && codeFor < colors.Length && !indexing) CodeRow(colors, chips);
        // (another style, or other colors, since it was asked: the name was for those)
        if (entryFor == "colorname" && (entryStyle != colorStyle || entryColors != CustomId(colors))) { entryFor = entryText = entryFrom = null; }
        if (entryFor == "colorname" && !indexing) EntryRow("Name these colors", "", 32, 200, "Save", name => SaveSet(colors, name));

        int bx = x0;
        // All the colors at once go by the clipboard, not typing: Copy codes gives "#05070d #0b1b3a ...", and Paste
        // codes reads any text with that many codes in it (to share colors, or bring them from a palette site)
        var copy = Button("Copy codes", delegate
        {
            try { Clipboard.SetText(string.Join(" ", colors.Select(c => "#" + c).ToArray())); Say("Copied " + colors.Length + " color codes", false); }
            catch { Say("Couldn't copy", true); }
        });
        var paste = Button("Paste codes", delegate { PasteCodes(colors); });
        var grad = Button("Gradients  ▾", null);
        var sets = Button("Saved colors  ▾", null);
        grad.Click += delegate { ShowMenu(GradientMenu(), grad); };
        sets.Click += delegate { ShowMenu(SetsMenu(colors), sets); };
        // (onto a second line when they don't fit: a narrow window, a wide font)
        foreach (var b in new[] { copy, paste, grad, sets })
        {
            if (bx > x0 && bx + b.Width > x0 + width) { bx = x0; y += b.Height + Theme.Px(8); }
            b.Location = new Point(bx, y); content.Controls.Add(b); bx += b.Width + Theme.Px(8);
        }
        y += copy.Height + Theme.Px(8);
    }

    // Riso mountains' inks multiply the paper (ColorVariants.cs Inks), so an ink can only darken it: in red, green or blue,
    // an ink lighter than the paper prints as the paper. An ink no darker than the paper in any of them prints nothing;
    // one lighter in some of them prints darker and duller than chosen. Says which, for the first such ink; null when
    // both print as chosen. A few levels either way (8 of 255, and 24) don't show. (As settings.lua lightInkNote.)
    static string LightInkNote(string style, string[] colors)
    {
        if (style != "riso" || colors == null || colors.Length < 3 || colors.Take(3).Any(h => h == null || !Regex.IsMatch(h, "^[0-9a-fA-F]{6}$"))) return null;
        for (int k = 1; k <= 2; k++)
        {
            bool darker = false, lighter = false;
            for (int i = 0; i < 3; i++)
            {
                int d = Convert.ToInt32(colors[k].Substring(2 * i, 2), 16) - Convert.ToInt32(colors[0].Substring(2 * i, 2), 16);
                if (d < -8) darker = true;
                if (d > 24) lighter = true;
            }
            string name = Custom["riso"].Names[k];
            if (!darker) return name + " is no darker than the paper, so it won't show: inks only darken the paper.";
            if (lighter) return name + " is lighter than the paper in part, so it prints darker: inks only darken the paper.";
        }
        return null;
    }

    void ShowMenu(DarkMenu m, Control under) { ShowMenuAt(m, under, new Point(0, under.Height)); }
    void ShowMenuAt(DarkMenu m, Control under, Point at)
    {
        modal++;
        // (freed once closed, after the click it closed for has run)
        m.Closed += delegate { modal--; if (IsHandleCreated) BeginInvoke((MethodInvoker)delegate { m.Dispose(); }); };
        m.Show(under, at);
    }

    void EditChip(string[] colors, int k, Control chip)
    {
        modal++;
        bool counted = true;
        Action uncount = delegate { if (counted) { counted = false; modal--; } };   // (once, whichever way it ends)
        try
        {
            ColorPicker.Open(this, chip, Theme.Parse(colors[k]), c =>
            {
                var list = (string[])colors.Clone();
                list[k] = c.R.ToString("x2") + c.G.ToString("x2") + c.B.ToString("x2");
                if (list[k] != colors[k] && ChooseCustom(colorStyle, list)) RebuildSoon();
            }, uncount);
        }
        catch { uncount(); throw; }
    }

    // ---- a typed color code, or pasted ones, asked in the page under the colors (as the Profiles page asks in
    // its rows) ----
    // codeFor: which color (0..) is typed, Pasted for all of them from the clipboard, NoCode when not asking.
    // codeText keeps what was typed (or the pasted text) across a rebuild; codeFrom is the control that asked,
    // focused again afterwards; codeOpened: the row was just opened (scroll it into view).
    const int NoCode = -2, Pasted = -1;
    int codeFor = NoCode;
    string codeText, codeFrom, codeStyle;
    bool codeOpened;

    void StartCode(int k, string from)
    {
        StopEntry();
        codeFor = k; codeText = null; codeFrom = from; codeStyle = colorStyle; codeOpened = true;
        focusNext = "color:code";
        RebuildSoon();
    }

    // ---- a short typed answer asked in the page (a custom height, a name for saved colors), like CodeRow ----
    // entryFor: what is asked ("height:<key>", "colorname"), null when nothing; entryText keeps what was typed across
    // a rebuild; entryFrom is the control that asked, focused again afterwards; entryOpened: scroll it into view.
    string entryFor, entryText, entryFrom, entryStyle, entryColors;
    bool entryOpened;

    void StartEntry(string what, string from)
    {
        StopCode();
        entryFor = what; entryText = null; entryFrom = from; entryStyle = colorStyle; entryOpened = true;
        focusNext = "entry:box";
        RebuildSoon();
    }
    void StopEntry()
    {
        if (entryFor == null) return;
        focusNext = entryFrom;
        entryFor = entryText = entryFrom = null; entryOpened = false;
        RebuildSoon();
    }

    // The row: label, the box (start: its text when opened), the button that answers, Cancel. answer gets the typed
    // text and returns false to keep the row open (it says why itself).
    void EntryRow(string label, string start, int maxLength, int boxWidth, string okText, Func<string, bool> answer)
    {
        var box = new Panel { BackColor = Theme.Back, Height = Theme.Px(32) };
        var tb = new PadBox
        {
            Name = "entry:box", Width = Theme.Px(boxWidth), MaxLength = maxLength, Text = entryText ?? start,
            BackColor = Theme.Card, ForeColor = Theme.Text, Font = Theme.Body
        };
        tb.Top = (box.Height - tb.Height) / 2;
        tb.AccessibleName = label;
        if (entryText == null) tb.SelectAll(); else tb.SelectionStart = tb.Text.Length;   // (a draft kept over a rebuild)
        tb.TextChanged += delegate { entryText = tb.Text; };
        Action go = () =>
        {
            string from = entryFrom;
            if (!answer(tb.Text)) { if (!tb.IsDisposed) tb.Focus(); return; }
            entryFor = entryText = entryFrom = null; entryOpened = false;
            focusNext = from;
            RebuildSoon();
        };
        // Enter acts on key-up (as in CodeRow): the focus goes back to the control that asked, which may click on key-up
        bool enterDown = false;   // (an Enter that opened this row ends here without its key-down)
        tb.KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; enterDown = true; }
            else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; StopEntry(); }
        };
        tb.KeyUp += (s, e) => { if (e.KeyCode == Keys.Enter && enterDown) { enterDown = false; go(); } };
        var ok = Button(okText, delegate { go(); });
        ok.Primary = true;
        ok.Name = "entry:ok";
        ok.AccessibleName = okText + ": " + label;
        var no = Button("Cancel", delegate { StopEntry(); });
        no.Name = "entry:cancel";
        tb.Width = Math.Max(Theme.Px(60), Math.Min(tb.Width, width - Theme.Px(150 + 16 + 16) - ok.Width - no.Width));
        int bx = 0;
        foreach (Control c in new Control[] { tb, ok, no }) { c.Left = bx; if (c != tb) c.Top = 0; box.Controls.Add(c); bx += c.Width + Theme.Px(8); }
        box.Width = bx - Theme.Px(8);
        AskBand(false);
        var band = Row(label, null, box, null);
        y += Theme.Px(8);
        if (entryOpened) { entryOpened = false; ShowBand(band); }
    }

    // Scrolls the page so a row just opened shows (the page doesn't scroll to a focused control by itself)
    // Focus moved by the keyboard (Tab, the arrows) to a part out of view: the page scrolls to it, at once. (The page
    // doesn't follow focus by itself, ScrollBox.ScrollToControl, so a rebuild or a click doesn't make it jump.)
    long keyMoved;
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        var k = keyData & Keys.KeyCode;
        if ((msg.Msg == 0x100 || msg.Msg == 0x104) && (k == Keys.Tab || k == Keys.Up || k == Keys.Down || k == Keys.Left || k == Keys.Right || k == Keys.Home || k == Keys.End))
            keyMoved = Environment.TickCount;
        return base.ProcessCmdKey(ref msg, keyData);
    }
    protected override void UpdateDefaultButton()
    {
        base.UpdateDefaultButton();
        var c = ActiveControl;
        if (c == null || unchecked(Environment.TickCount - keyMoved) > 400 || !content.Contains(c)) return;
        for (var p = c.Parent; p != null && p != content; p = p.Parent) if (p is RowPanel) { c = p; break; }   // (its whole row)
        int top = TopOnPage(c), at = -content.AutoScrollPosition.Y, room = Theme.Px(12), cover = StickyCover();
        int view = top - at;   // (where it is in the view)
        if (view < room + cover) { content.StopGlide(); content.AutoScrollPosition = new Point(0, Math.Max(0, top - room - cover)); }
        else if (view + c.Height + room > content.ClientSize.Height) { content.StopGlide(); content.AutoScrollPosition = new Point(0, top + c.Height + room - content.ClientSize.Height); }
    }

    void ShowBand(Control band)
    {
        var box = content;
        BeginInvoke((Action)delegate
        {
            if (band.IsDisposed || box != content || !box.Contains(band)) return;   // (another page by now)
            content.StopGlide();
            int at = -content.AutoScrollPosition.Y;
            int below = band.Bottom + Theme.Px(12) - content.ClientSize.Height;
            int above = band.Top - Theme.Px(12) - StickyCover();   // (above the view: the page scrolls up to it)
            if (above < 0) content.AutoScrollPosition = new Point(0, Math.Max(0, at + above));
            else if (below > 0) content.AutoScrollPosition = new Point(0, at + below);
        });
    }

    // Paste codes: the clipboard's codes are shown on the colors, to apply or not (nothing is typed)
    void PasteCodes(string[] colors)
    {
        string text = null;
        try { if (Clipboard.ContainsText()) text = Clipboard.GetText(); } catch { }
        if (text == null || text.Length > 2000 || ReadCodes(text, colors, Pasted) == null)
        {
            // (how many are missing: all of them, or the rest when only some were copied)
            int found = text == null || text.Length > 2000 ? 0 : Regex.Matches(text, @"#?[0-9a-fA-F]{6}\b").Count;
            Say(found > colors.Length ? "Only " + colors.Length + " color codes fit, the clipboard has " + found
                : "Missing " + (colors.Length - found) + " color code" + (colors.Length - found == 1 ? "" : "s") + " from the clipboard", true);
            return;
        }
        StopEntry();
        codeFor = Pasted; codeText = text; codeFrom = "btn:Colors:Paste codes"; codeStyle = colorStyle; codeOpened = true;
        focusNext = "color:code:apply";
        RebuildSoon();
    }
    void StopCode()
    {
        if (codeFor == NoCode) return;
        codeOpened = false;
        focusNext = codeFrom;
        codeFor = NoCode; codeText = codeFrom = null;
        RebuildSoon();
    }

    // The typed text as colors: one code for one color, or all of them in order (null if it isn't that)
    static string[] ReadCodes(string text, string[] colors, int k)
    {
        if (k >= 0)
        {
            string h = ParseColor(text);
            if (h == null) return null;
            var list = (string[])colors.Clone();
            list[k] = h;
            return list;
        }
        var parts = Regex.Matches(text, @"#?[0-9a-fA-F]{6}\b").Cast<Match>().Select(m => m.Value.TrimStart('#').ToLowerInvariant()).ToArray();
        return parts.Length == colors.Length ? parts : null;
    }

    // The row: what to type, the box, Apply and Cancel, on the lighter band. The colors above show what's typed as
    // soon as it reads as a color, so it can be seen before it's applied.
    void CodeRow(string[] colors, Chip[] chips)
    {
        var info = Custom[colorStyle];
        int k = codeFor;
        bool pasted = k == Pasted;
        string what = k >= 0 ? (info.Names[k].Length <= 1 ? "color " + info.Names[k] : info.Names[k]) : null;
        string label = pasted ? "Use the pasted colors?" : "Color code for " + what;
        string hint = null;
        var box = new Panel { BackColor = Theme.Back, Height = Theme.Px(32) };
        // (pasted: no box, the codes stay as they were copied)
        var tb = new PadBox
        {
            Name = "color:code", Width = Theme.Px(150), MaxLength = 120, Text = codeText ?? (pasted ? "" : "#" + colors[k]),
            BackColor = Theme.Card, ForeColor = Theme.Text, Font = Theme.Body
        };
        tb.Top = (box.Height - tb.Height) / 2;
        tb.AccessibleName = label;
        if (codeText == null) tb.SelectAll(); else tb.SelectionStart = tb.Text.Length;   // (a draft kept over a rebuild)
        Func<string> typed = () => pasted ? codeText ?? "" : tb.Text;
        Action preview = () =>
        {
            var shown = ReadCodes(typed(), colors, k) ?? colors;   // (back to the colors in use while it isn't one)
            for (int i = 0; i < chips.Length; i++)
            {
                var c = Theme.Parse(shown[i]);
                if (chips[i].Color != c) { chips[i].Color = c; chips[i].Invalidate(); }
            }
        };
        preview();
        tb.TextChanged += delegate { codeText = tb.Text; preview(); };
        Action apply = () =>
        {
            var list = ReadCodes(typed(), colors, k);
            if (list == null) { Say("Not a color code", true); tb.Focus(); return; }
            // (not saved: the codes stay typed, to try again)
            if (!list.SequenceEqual(colors) && !ChooseCustom(colorStyle, list)) { if (!tb.IsDisposed) tb.Focus(); return; }
            codeFor = NoCode; codeText = null; focusNext = codeFrom; codeFrom = null;
            RebuildSoon();
        };
        // Enter acts on key-up: on key-down, the focus would be back on the chip or button that asked by key-up,
        // which clicks on key-up and would ask again
        bool enterDown = false;   // (an Enter that opened this row ends here without its key-down)
        tb.KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; enterDown = true; }
            else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; StopCode(); }
        };
        tb.KeyUp += (s, e) => { if (e.KeyCode == Keys.Enter && enterDown) { enterDown = false; apply(); } };
        var ok = Button("Apply", delegate { apply(); });
        ok.Primary = true;
        ok.Name = "color:code:apply";
        ok.AccessibleName = pasted ? "Use the pasted colors" : "Apply the code for " + what;
        var no = Button("Cancel", delegate { StopCode(); });
        no.Name = "color:code:cancel";
        // (in a narrow window the box gives way, so the label keeps at least 150 px)
        tb.Width = Math.Max(Theme.Px(120), Math.Min(tb.Width, width - Theme.Px(150 + 16 + 16) - ok.Width - no.Width));
        int bx = 0;
        foreach (Control c in pasted ? new Control[] { ok, no } : new Control[] { tb, ok, no }) { c.Left = bx; if (c != tb) c.Top = 0; box.Controls.Add(c); bx += c.Width + Theme.Px(8); }
        if (pasted) tb.Dispose();
        box.Width = bx - Theme.Px(8);
        AskBand(hint != null);
        var band = Row(label, hint, box, null);
        y += Theme.Px(8);
        if (codeOpened) { codeOpened = false; ShowBand(band); }
    }

    // "#FF8800", "ff8800", "#f80" or "255, 136, 0" as 6 hex digits, or null
    static string ParseColor(string s)
    {
        s = s.Trim();
        var m = Regex.Match(s, "^#?([0-9a-fA-F]{6})$");
        if (m.Success) return m.Groups[1].Value.ToLowerInvariant();
        m = Regex.Match(s, "^#?([0-9a-fA-F])([0-9a-fA-F])([0-9a-fA-F])$");
        if (m.Success) return (new string(m.Groups[1].Value[0], 2) + new string(m.Groups[2].Value[0], 2) + new string(m.Groups[3].Value[0], 2)).ToLowerInvariant();
        m = Regex.Match(s, @"^([0-9]{1,3})\s*[, ]\s*([0-9]{1,3})\s*[, ]\s*([0-9]{1,3})$");
        if (m.Success)
        {
            int r = int.Parse(m.Groups[1].Value), g = int.Parse(m.Groups[2].Value), b = int.Parse(m.Groups[3].Value);
            if (r <= 255 && g <= 255 && b <= 255) return r.ToString("x2") + g.ToString("x2") + b.ToString("x2");
        }
        return null;
    }

    DarkMenu GradientMenu()
    {
        var m = new DarkMenu();
        foreach (var g in Gradients)
        {
            var cols = GradientFor(g, colorStyle);
            var item = m.Add(g[0], delegate { if (ChooseCustom(colorStyle, cols)) RebuildSoon(); });
            item.Image = DarkMenu.Dots(cols);
        }
        return m;
    }

    // ---- saved color sets: ColorSets.txt in the data folder, style|custom-...|name ----
    // (not Settings.inc, so loading a profile keeps them; the window is the only one that writes this file)
    // (in the data folder, so they work without the widgets; they used to be in @Resources: copied over once)
    string SetsPath
    {
        get
        {
            string path = Path.Combine(Files.Dir, "ColorSets.txt"), old = Path.Combine(Files.Res, "ColorSets.txt");
            try { if (!File.Exists(path) && File.Exists(old)) File.Copy(old, path); } catch { }
            return path;
        }
    }

    List<string[]> ReadSets() { bool ok; return ReadSets(out ok); }
    // ok: read, or not there yet. False when it's there but couldn't be read (locked): writing then would lose them.
    List<string[]> ReadSets(out bool ok)
    {
        var list = new List<string[]>();
        var seen = new HashSet<string>();
        ok = true;
        try
        {
            if (!File.Exists(SetsPath)) return list;
            foreach (string raw in File.ReadAllLines(SetsPath))
            {
                var m = Regex.Match(raw, @"^\s*([A-Za-z0-9-]+)\|(custom-[0-9A-Fa-f-]+)\|(.*?)\s*$");
                if (!m.Success) continue;
                string st = m.Groups[1].Value.ToLowerInvariant(), id = m.Groups[2].Value.ToLowerInvariant();
                if (CustomColors(st, id) == null || !seen.Add(st + "|" + id)) continue;
                list.Add(new[] { st, id, m.Groups[3].Value.Length > 0 ? m.Groups[3].Value : "Saved" });
            }
        }
        catch { ok = false; }
        return list;
    }
    bool WriteSets(List<string[]> sets)
    {
        try
        {
            var sb = new StringBuilder();
            foreach (var s in sets) sb.Append(s[0] + "|" + s[1] + "|" + s[2] + "\r\n");
            Files.WriteWhole(SetsPath, sb.ToString(), new UTF8Encoding(false));
            RememberStamps();
            return true;
        }
        catch (Exception e) { Say("Colors not saved: " + e.Message, true); return false; }
    }

    // Saves the colors in use under a name (the same colors saved again only get the new name). False: keep asking.
    bool SaveSet(string[] colors, string name)
    {
        // (read, changed and written while no other program writes the settings files)
        bool result = false;
        string busy = Files.Locked(() => { result = SaveSetLocked(colors, name); return null; });
        if (busy != null) { Say("Colors not saved: " + busy, true); return false; }
        return result;
    }
    bool SaveSetLocked(string[] colors, string name)
    {
        name = Regex.Replace(name ?? "", @"[,:;|\x00-\x1f]", " ").Trim();
        if (name.Length == 0) { Say("Enter a name", true); return false; }
        string id = CustomId(colors);
        bool read;
        var allSets = ReadSets(out read);
        if (!read) { Say("Colors not saved: the saved colors couldn't be read", true); return false; }
        var same = allSets.FirstOrDefault(s => s[0] == colorStyle && s[1] == id);
        if (same != null) same[2] = name;
        else if (allSets.Count(s => s[0] == colorStyle) >= SetsMax) { Say("Up to " + SetsMax + " per wallpaper: delete one first", true); return true; }
        else allSets.Add(new[] { colorStyle, id, name });
        if (!WriteSets(allSets)) return false;   // (the name stays typed, to try again)
        Say("Saved as " + name, false);
        return true;
    }

    DarkMenu SetsMenu(string[] colors)
    {
        var m = new DarkMenu();
        var sets = ReadSets().Where(s => s[0] == colorStyle).ToList();
        foreach (var s in sets)
        {
            var cols = CustomColors(s[0], s[1]);
            var item = m.Add(s[2], delegate { if (ChooseCustom(colorStyle, cols)) RebuildSoon(); });
            item.Image = DarkMenu.Dots(cols);
        }
        if (sets.Count == 0) { var none = m.Add("No saved colors yet", null); none.Enabled = false; }
        m.Items.Add(new ToolStripSeparator());
        var save = m.Add("Save these colors...", delegate
        {
            if (ReadSets().Count(s => s[0] == colorStyle) >= SetsMax && !ReadSets().Any(s => s[0] == colorStyle && s[1] == CustomId(colors)))
            { Say("Up to " + SetsMax + " per wallpaper: delete one first", true); return; }
            StartEntry("colorname", "btn:Colors:Saved colors  ▾");
            entryColors = CustomId(colors);
        });
        if (sets.Count > 0)
        {
            var del = new ToolStripMenuItem("Delete") { ForeColor = Theme.Text };
            foreach (var s in sets)
            {
                var gone = s;
                var d = new ToolStripMenuItem(s[2]) { ForeColor = Theme.Text, Image = DarkMenu.Dots(CustomColors(s[0], s[1])) };
                d.Click += delegate
                {
                    string busy = Files.Locked(() =>
                    {
                        bool read;
                        var allSets = ReadSets(out read);
                        if (!read) { Say("Not deleted: the saved colors couldn't be read", true); return null; }
                        allSets.RemoveAll(x => x[0] == gone[0] && x[1] == gone[1]);
                        WriteSets(allSets);
                        return null;
                    });
                    if (busy != null) Say("Not deleted: " + busy, true);
                };
                del.DropDownItems.Add(d);
            }
            ((ToolStripDropDownMenu)del.DropDown).Renderer = m.Renderer;
            del.DropDown.BackColor = Theme.Card;
            m.Items.Add(del);
        }
        return m;
    }

    // ================= Playback (the rotation, pausing, and drawing styles live) =================

    void BuildPlayback()
    {
        PageTitle("Playback");
        bool always = AlwaysAnimate() == "1";
        // (sunset and the weather come from the weather widget's readings: with the widgets only)
        bool sun = widgets || Inc("WallNight", "fixed") == "sun";
        Sentence("A new wallpaper every",
                 PickWord("WallRotateMinutes", "Change every", new[] { "15", "15 minutes", "30", "30 minutes", "60", "hour", "120", "2 hours", "240", "4 hours" }, "60"),
                 ", night wallpapers",
                 PickWord("WallNight", "Night wallpapers", sun ? new[] { "fixed", NightHours(), "sun", "sunset to sunrise" } : new[] { "fixed", NightHours() }, "fixed"),
                 ".");
        groupStarted = false;
        if (widgets) { Heading("Rotation"); Toggle("WallWeather", "Match weather", "Rainy wallpapers when it rains", "0", null); }
        Heading("Pausing");
        Pick("WallOnBattery", "On battery", null, new[] { "pause", "Pause", "play", "Keep playing", "static", "Still image" }, "pause",
             always ? "Never pause is on" : null);
        Toggle("WallPauseCovered", "Pause behind full-screen windows", null, "1", always ? "Never pause is on" : null);
        Setting("WallAlwaysAnimate", "Never pause", null, OnOff, AlwaysAnimate, null, null);
        BuildLive();
    }

    // Settings.inc's WallAlwaysAnimate, or while it's empty, alwaysAnimate= in Loopscape.ini (the tray used to set it)
    string AlwaysAnimate()
    {
        string v = Inc("WallAlwaysAnimate", "");
        if (v.Length > 0) return v == "1" ? "1" : "0";
        v = IniValue("alwaysAnimate", "").ToLowerInvariant();
        return v == "true" || v == "1" || v == "yes" ? "1" : "0";
    }

    // ---- drawing styles live (on the Playback page) ----
    const int MinSpeed = 25, MaxSpeed = 300;   // slider range, in hundredths
    readonly Dictionary<string, Slider> unsavedSpeeds = new Dictionary<string, Slider>();
    bool dragging;

    // Styles with live data (in styles\live, being tried, or beside Loopscape.exe) that can play here: their video is
    // on this PC or can be downloaded
    static List<string> LiveStyles()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string root in new[] { Path.Combine(Files.Styles, "live"), Path.Combine(Files.ExeDir, "live", "styles") })
        {
            try
            {
                foreach (string d in Directory.GetDirectories(root))
                {
                    string n = Path.GetFileName(d).ToLowerInvariant();
                    if (File.Exists(Path.Combine(d, "meta.json")) && (StyleInfo.OnDisk(n) || StyleInfo.Catalogue().Contains(n))) names.Add(n);
                }
            }
            catch { }
        }
        return new List<string>(names);
    }

    void BuildLive()
    {
        Heading("Live drawing");
        string on = IniValue("liveStyles", "false").ToLowerInvariant();
        Setting("liveStyles", "Live-drawn wallpapers", "Sharper, uses more graphics power",
                new[] { "true", "On", "false", "Off" }, () => on == "true" || on == "1" || on == "yes" ? "true" : "false",
                v => SendSetting("save live " + v, "ini", new[] { "liveStyles", v }, "live"), null);
        var styles = LiveStyles();
        if (styles.Count == 0) { AddText("No wallpaper on this PC can be drawn live yet.", Theme.Sub); return; }
    }

    // A live wallpaper's speed: a slider, the speed it gives, and Reset (room: the most width it may take)
    Panel SpeedControl(string n, int room)
    {
        var bar = new Slider
        {
            Name = "speed:" + n, Minimum = MinSpeed, Maximum = MaxSpeed, SmallChange = 5, LargeChange = 25,
            Width = Theme.Px(220), Height = Theme.Px(30), AccessibleName = StyleInfo.Pretty(n) + " speed"
        };
        bar.Value = Math.Max(MinSpeed, Math.Min(MaxSpeed, (int)Math.Round(Speed(n) * 100)));
        var shown = new Label { Text = SpeedLabel(bar.Value), AutoSize = false, Width = Theme.Px(56), ForeColor = Theme.Text, TextAlign = ContentAlignment.MiddleRight };
        var reset = Button("Reset", null);
        reset.Name = "speedreset:" + n;
        // a narrow window: a shorter slider, so the label beside it ("Halftone moon speed") still fits
        bar.Width = Math.Max(Theme.Px(120), Math.Min(Theme.Px(220), room - shown.Width - reset.Width - Theme.Px(16)));
        var holder = new Panel { Size = new Size(bar.Width + shown.Width + reset.Width + Theme.Px(16), Math.Max(bar.Height, reset.Height)), BackColor = Theme.Back };
        bar.Location = new Point(0, (holder.Height - bar.Height) / 2);
        shown.Location = new Point(bar.Right, 0); shown.Height = holder.Height;
        reset.Location = new Point(shown.Right + Theme.Px(16), (holder.Height - reset.Height) / 2);
        holder.Controls.Add(bar); holder.Controls.Add(shown); holder.Controls.Add(reset);
        bar.Scroll += delegate
        {
            dragging = true;
            shown.Text = SpeedLabel(bar.Value);
            unsavedSpeeds[n] = bar;
            if (!loopscapeAway) PreviewSpeed(n, SpeedValue(bar.Value));
            // the mouse wheel and keys move it with no button to let go of: save once it has been still a moment
            SpeedSaveSoon();
        };
        bar.Leave += delegate { SaveSpeed(n); dragging = unsavedSpeeds.Count > 0; };
        bar.MouseUp += delegate { dragging = false; SaveSpeed(n); };
        bar.KeyUp += delegate { dragging = false; SaveSpeed(n); };
        reset.Click += delegate { bar.Value = 100; shown.Text = SpeedLabel(100); unsavedSpeeds[n] = bar; SaveSpeed(n); };
        return holder;
    }

    double Speed(string style)
    {
        double v;
        return double.TryParse(IniValue("liveSpeed." + style, ""), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= 0.05 && v <= 8 ? v : 1;
    }
    static string SpeedValue(int hundredths) { return (hundredths / 100.0).ToString("0.##", CultureInfo.InvariantCulture); }
    static string SpeedLabel(int hundredths) { return (hundredths / 100.0).ToString("0.00", CultureInfo.CurrentCulture) + "×"; }

    void SaveSpeed(string name)
    {
        Slider bar;
        if (!unsavedSpeeds.TryGetValue(name, out bar)) return;
        unsavedSpeeds.Remove(name);
        string v = SpeedValue(bar.Value);
        SendSetting("save speed " + name + " " + v, "ini", new[] { "liveSpeed." + name, v }, "speed|" + name);
    }
    Action saveCityNow;   // the Options page's city box, saved as the window closes (BuildOptions)

    void SaveSpeeds() { foreach (string n in new List<string>(unsavedSpeeds.Keys)) SaveSpeed(n); dragging = false; }

    // The speed shown live while the slider moves: only the latest, at most 25 times a second (each waits for
    // Loopscape's answer, so one per step of a fast drag would hold the window up)
    System.Windows.Forms.Timer previewTimer;
    string previewCmd;
    void PreviewSpeed(string style, string value)
    {
        previewCmd = "speed " + style + " " + value;
        if (previewTimer == null)
        {
            previewTimer = new System.Windows.Forms.Timer { Interval = 40 };
            previewTimer.Tick += delegate
            {
                string c = previewCmd;
                previewCmd = null;
                if (c == null) { previewTimer.Stop(); return; }
                if (!loopscapeAway) link.Send(c, true, "preview", null, null);
            };
        }
        if (!previewTimer.Enabled) { string c = previewCmd; previewCmd = null; link.Send(c, true, "preview", null, null); previewTimer.Start(); }
    }

    System.Windows.Forms.Timer speedTimer;
    void SpeedSaveSoon()
    {
        if (speedTimer == null)
        {
            speedTimer = new System.Windows.Forms.Timer { Interval = 700 };
            // still held with the mouse: wait for the button to come up (MouseUp saves too)
            speedTimer.Tick += delegate { if (Control.MouseButtons != MouseButtons.None) return; speedTimer.Stop(); SaveSpeeds(); };
        }
        speedTimer.Stop();
        speedTimer.Start();
    }

    // ================= Widgets =================
    static readonly string[][] WidgetList = {
        new[] { "Clock", "Clock", "Time, date and weather", "1" },
        new[] { "WiFi", "Wi-Fi", "Network name and signal", "1" },
        new[] { "NowShowing", "Now showing", "Wallpaper name and controls", "1" },
        new[] { "SunMoon", "Sun & moon", "Sun's arc and moon phase", "0" },
        new[] { "Rain", "Rain", "Rain or snow, next 3 hours", "0" },
        new[] { "System", "System", "Processor, memory and free space", "0" },
        new[] { "Calendar", "Calendar", "This month, today ringed", "0" },
    };

    void BuildWidgets()
    {
        PageTitle("Widgets");
        var tiles = new List<Tile>();
        Size ts = TileSize(width >= Theme.Px(760) ? 4 : 3, true);
        foreach (var w in WidgetList)
        {
            string key = "Show" + w[0];
            bool on = Inc(key, w[3]) != "0";
            string img = Path.Combine(Files.Res, "WidgetPreviews", w[0] + ".png");
            var t = new Tile(ts.Width, ts.Height) { Name = "widget:" + w[0], Title = w[1], Note = w[2], ImagePath = img, Selected = on, Faded = !on };
            t.AccessibleDescription = on ? "On" : "Off";   // the lit tile shows it; screen readers hear it
            t.Click += delegate { if (Set("panel", key, on ? "0" : "1")) RebuildSoon(); };
            tiles.Add(t);
        }
        Grid(tiles);
    }

    // ================= Options (clock, weather, placement) =================

    // The last weather fetch found names blocked by a DNS filter (WeatherFetch writes them into weatherdns.txt, and
    // removes it when nothing is blocked): say which to allow, with a button that copies them
    void WeatherDnsNote()
    {
        string p = Path.Combine(Files.State, "weatherdns.txt");
        string[] names;
        try
        {
            // (only from a recent fetch: the widget itself stops showing a reading that is 6 hours old)
            if (!File.Exists(p) || (DateTime.Now - File.GetLastWriteTime(p)).TotalHours >= 6) return;
            bool windows = Inc("WeatherLocation", "city") == "windows";
            // (the location server and the city name service only matter for Windows location)
            names = File.ReadAllLines(p).Select(l => l.Trim()).Where(l => Regex.IsMatch(l, @"^[a-z0-9.\-]{1,100}$"))
                        .Where(l => windows || (l != "inference.location.live.net" && l != "api.bigdatacloud.net")).ToArray();
        }
        catch { return; }
        if (names.Length == 0) return;
        AddText("Your DNS filter blocks the weather. Add " + (names.Length == 1 ? "this" : "these") + " to its allowlist:", Theme.Warn);
        AddText(string.Join("\n", names), Theme.Text);
        var copy = Button(names.Length == 1 ? "Copy address" : "Copy addresses", delegate
        {
            try { Clipboard.SetText(string.Join("\r\n", names)); Say("Copied", false); } catch { Say("Couldn't copy", true); }
        });
        copy.Name = "weather:dns:copy";
        copy.Location = new Point(x0, y);
        content.Controls.Add(copy);
        y = copy.Bottom + Theme.Px(12);
    }

    void BuildClockWeather()
    {
        PageTitle("Time & Weather");
        Heading("Clock");
        Pick("ClockFormat", "Clock format", null, new[] { "24", "24-hour", "12", "12-hour" }, "24", null);
        Pick("DateFormat", "Date format", null, new[] {
            "%a, %#d %B", "Wed, 25 November", "%a, %m/%d/%y", "MM/DD/YY", "%a, %d/%m/%y", "DD/MM/YY",
            "%a, %m/%d/%Y", "MM/DD/YYYY", "%a, %d/%m/%Y", "DD/MM/YYYY" }, "%a, %#d %B", null);

        Heading("Weather");
        Pick("WeatherUnit", "Temperature", null, new[] { "fahrenheit", "°F", "celsius", "°C" }, "fahrenheit", null);
        Pick("WeatherLocation", "Weather location", null, new[] { "city", "City", "windows", "Windows location" }, "city", null);
        bool windows = Inc("WeatherLocation", "city") == "windows";
        // Windows gave no position on the last weather fetch: the widget shows the typed city with a crossed-out pin;
        // say why here (WeatherFetch writes locwhy= and the city into weathernow.txt)
        if (windows)
        {
            var now = Files.ReadPairs(Path.Combine(Files.State, "weathernow.txt"));
            string why, used, at;
            DateTime when;
            // (only from a recent fetch: the widget itself stops showing a reading that is 6 hours old)
            if (now.TryGetValue("locwhy", out why) && now.TryGetValue("fetched", out at)
                && DateTime.TryParseExact(at, "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out when)
                && (DateTime.Now - when).TotalHours < 6)
            {
                used = now.ContainsKey("city") && now["city"].Length > 0 ? now["city"] : "your typed city";
                AddText(why == "off" ? "Windows location is off in Windows Settings, so the weather is for " + used + "."
                      : why == "blocked" ? "Windows location is blocked, so the weather is for " + used + "."
                      : "Windows couldn't find this PC, so the weather is for " + used + ".", Theme.Warn);
            }
        }
        WeatherDnsNote();
        var city = new PadBox
        {
            Name = "set:WeatherCity", Text = Inc("WeatherCity", ""), Width = Theme.Px(230), MaxLength = 80,
            BackColor = Theme.Card, ForeColor = Theme.Text, Font = Theme.Body
        };
        string before = city.Text;
        Action saveCity = () =>
        {
            if (city.IsDisposed) return;   // (the page was laid out again since)
            string v = city.Text.Trim();
            if (v == before) return;
            if (!Regex.IsMatch(v, @"^[\p{L}\p{N} ,.'\-]{0,80}$")) { Say("Only letters, numbers, spaces and , . ' -", true); return; }
            // (a city typed: the weather is for it, in the same write)
            if (v.Length > 0 && Inc("WeatherLocation", "city") != "city" ? SetMany("panel", "WeatherCity", v, "WeatherLocation", "city") : Set("panel", "WeatherCity", v))
                before = v;
        };
        city.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; saveCity(); RebuildSoon(); } };
        city.Leave += delegate { saveCity(); };
        saveCityNow = saveCity;   // a city typed and the window closed without Enter is saved too
        // (only asked for when the weather is for a typed city)
        if (!windows) Row("City", null, city, null);
        else city.Dispose();

    }

    void BuildPlacement()
    {
        PageTitle("Placement");
        Setting("SnapEnabled", "Snap to spots", null,
                new[] { "0", "Off", "24", "Within 24 px", "48", "Within 48 px", "96", "Within 96 px" },
                () => Inc("SnapEnabled", "1") == "0" ? "0" : Inc("SnapRadius", "48"),
                v => v == "0" ? Set("panel", "SnapEnabled", "0") : SetMany("panel", "SnapRadius", v, "SnapEnabled", "1"), null);
        Setting("SnapGrid", "Snap to grid", null,
                new[] { "0", "Off", "12", "12 px", "24", "24 px", "48", "48 px" },
                () => Inc("SnapGrid", "1") == "0" ? "0" : Inc("SnapGridSize", "24"),
                v => v == "0" ? Set("panel", "SnapGrid", "0") : SetMany("panel", "SnapGridSize", v, "SnapGrid", "1"),
                Inc("SnapEnabled", "1") == "0" ? "Snapping is off" : null);
        Toggle("MatchWidths", "Same width when stacked", null, "1", null);
        Pick("SnapBottomMargin", "Lowest snap spot", null,
             new[] { "76", "Above taskbar (76 px)", "28", "Over taskbar (28 px)", "8", "Screen edge (8 px)", "#custom", "Custom height..." }, "76", null);
        Toggle("TopBarBuffer", "Leave room for top bar", null, "0", null);

    }

    // this window's own look, not the widgets' (kept by the window, so it needs no Loopscape)
    void BuildWindowPage()
    {
        PageTitle("Window");
        Setting("WindowFont", "Font", null, new[] { "readable", "Readable (Atkinson)", "retro", "Retro (Departure Mono)" },
                () => Theme.WindowFont, SwitchWindowFont, null);
        Setting("WindowLogo", "Logo", null, new[] { "still", "Still", "ink", "Wallpaper ink", "sky", "Sky window" },
                () => logo != null ? logo.Mode : Theme.Pref("windowlogo.txt", "ink", "still", "ink", "sky"),
                v =>
                {
                    if (!Theme.SavePref("windowlogo.txt", v)) { Say("Logo not saved", true); return false; }
                    if (logo != null) logo.Mode = v;
                    return true;
                }, null);
    }

    // Draws the whole window again in the other look: the sidebar now, the page right after
    bool SwitchWindowFont(string look)
    {
        if (look == Theme.WindowFont) return true;
        if (!Theme.SaveWindowFont(look)) { Say("Font not saved", true); return false; }
        // (after the dropdown's own event: the page it's on is built again; this is the only rebuild for it, the
        // usual one after a change is held back)
        rebuildQueued = true;
        BeginInvoke((MethodInvoker)delegate { rebuildQueued = false; RebuildAll(() => Theme.MakeFonts(look)); });
        return true;
    }

    // Another scale: the window takes the size Windows suggests (at), the fonts and every part are made again at the
    // scale, and the pictures are made again at their new size
    bool applyingDpi;
    int nextDpi; Rectangle? nextDpiAt;
    void ApplyDpi(int dpi, Rectangle? at)
    {
        if (dpi <= 0 || IsDisposed) return;
        // (another change while this one is applied, from the new size: the latest is applied once this one is done)
        if (applyingDpi) { nextDpi = dpi; nextDpiAt = at; return; }
        applyingDpi = true;
        try { ApplyDpiNow(dpi, at); }
        finally { applyingDpi = false; }
        if (nextDpi > 0) { int d = nextDpi; var a = nextDpiAt; nextDpi = 0; nextDpiAt = null; BeginInvoke((MethodInvoker)delegate { ApplyDpi(d, a); }); }
    }
    void ApplyDpiNow(int dpi, Rectangle? at)
    {
        float s = dpi / 96f;
        bool changed = Math.Abs(s - Theme.Scale) > 0.01f;
        if (changed)
        {
            Theme.Rescale(s);
            Thumbs.Max = new Size(Theme.Px(360), Theme.Px(203));
            Thumbs.Forget();
            MinimumSize = Size.Empty;   // (the old one could stop the new size)
        }
        if (at.HasValue && !Zoomed)
            SetWindowPos(Handle, IntPtr.Zero, at.Value.X, at.Value.Y, at.Value.Width, at.Value.Height, 0x0004 | 0x0010);   // NOZORDER | NOACTIVATE
        if (!changed) return;
        var work = Screen.FromHandle(Handle).WorkingArea;
        MinimumSize = new Size(Math.Min(Theme.Px(760), work.Width), Math.Min(Theme.Px(660), work.Height));
        RebuildAll(() =>
        {
            caption.Height = Chrome.CaptionH;
            foreach (Control b in caption.Controls) b.Size = new Size(Theme.Px(46), Chrome.CaptionH);
            side.Width = SideWidth;
            pageHost.PerformLayout();
        });
    }

    // The sidebar and the page made again (another font, another scale), with the focus kept where it was
    void RebuildAll(Action change)
    {
        {
            string focus = ActiveControl != null && content.ContainsFocus ? ActiveControl.Name : null;
            holdPaint = true;
            var wasBox = content;
            bool sideFrozen = Freeze(side), pageFrozen = Freeze(content);
            try
            {
                change();
                Font = Theme.Body;
                side.SuspendLayout();
                var old = new List<Control>();
                foreach (Control c in side.Controls) old.Add(c);
                side.Controls.Clear();
                foreach (Control c in old) c.Dispose();
                navs.Clear();
                BuildSide();
                foreach (var kv in navs) ((NavButton)kv.Value).Current = kv.Key == page;
                side.ResumeLayout();
                if (search.Length > 0) searchIndex = null;   // (new page names: their counts are made again below)
                RebuildPage(false);
            }
            finally
            {
                if (sideFrozen) SendMessage(side.Handle, 0x000B, (IntPtr)1, IntPtr.Zero);   // WM_SETREDRAW on
                if (pageFrozen && !wasBox.IsDisposed) SendMessage(wasBox.Handle, 0x000B, (IntPtr)1, IntPtr.Zero);
                if (content != wasBox) pageFrozen = false;   // (the new box draws as it's shown)
                SwapIn(wasBox);
                holdPaint = false;
                if (!string.IsNullOrEmpty(focus))   // (the font dropdown: built again, it keeps the focus)
                {
                    var found = content.Controls.Find(focus, true);
                    if (found.Length > 0) found[0].Focus();
                }
                if (pageFrozen) Redraw(content);
                if (sideFrozen) Redraw(side);
                Invalidate(true);
            }
        }
    }

    // The fixed night hours (darkFrom / darkTo in Loopscape.ini), written the way the clock is: 19:00 – 07:00, or
    // 7:00 PM – 7:00 AM with the 12-hour clock
    string NightHours()
    {
        bool twelve = Inc("ClockFormat", "24") == "12";
        Func<string, string, string> at = (key, def) =>
        {
            TimeSpan t;
            if (!TimeSpan.TryParse(IniValue(key, def), CultureInfo.InvariantCulture, out t) || t < TimeSpan.Zero || t.TotalHours >= 24)
                t = TimeSpan.Parse(def, CultureInfo.InvariantCulture);
            if (!twelve) return t.Hours.ToString("00", CultureInfo.InvariantCulture) + ":" + t.Minutes.ToString("00", CultureInfo.InvariantCulture);
            int h = t.Hours % 12 == 0 ? 12 : t.Hours % 12;
            return h.ToString(CultureInfo.InvariantCulture) + ":" + t.Minutes.ToString("00", CultureInfo.InvariantCulture) + (t.Hours < 12 ? " AM" : " PM");
        };
        return at("darkFrom", "19:00") + " – " + at("darkTo", "07:00");
    }

    // ================= Look =================

    void BuildLook()
    {
        PageTitle("Look");
        bool panel = Inc("PanelAlpha", "0") != "0";
        bool boost = Inc("TextBoost", "0") != "0";
        Heading("Readability");
        Pick("PanelAlpha", "Dark box behind widgets", null, new[] { "0", "Off", "110", "Light", "150", "Medium", "200", "Dark" }, "0", null);
        Toggle("TextPills", "Dark pill behind text", null, "0", panel ? "Off while dark box is on" : null);
        Setting("TextColorMode", "Text color follows wallpaper", null, new[] { "smooth", "On", "off", "Off" },
                () => Inc("TextColorMode", "off") == "off" ? "off" : "smooth", null, panel ? "Off while dark box is on" : null);
        Pick("TextBoost", "Text boost", null, new[] {
            "0", "Off", "1", "Soft shadow", "2", "Drop shadow", "3", "Halo", "4", "Outline + halo", "5", "Bold + outline", "6", "Strongest" }, "0", null);
        Pick("TextEffect", "Text effect", null, new[] { "Shadow", "Shadow", "Border", "Outline", "None", "None" }, "Shadow",
             boost ? "Only when Text boost is off" : null);
        Heading("Size and motion");
        Pick("WidgetScale", "Widget size", null, new[] {
            "0", "Auto (" + (AutoWidgetScale() * 100).ToString("0", CultureInfo.InvariantCulture) + "%)", "1", "100%", "1.25", "125%", "1.5", "150%",
            "1.75", "175%", "2", "200%", "2.5", "250%" }, "0", null);
        Toggle("AnimateWeather", "Animated weather icon", null, "0", null);
    }

    // The size Auto picks here, as Scale.inc works it out: the screen height over 1080, in steps of 0.25 from 1 to 3
    static double AutoWidgetScale()
    {
        double h = Screen.PrimaryScreen.Bounds.Height / 1080.0;
        return Math.Max(1, Math.Min(3, Math.Floor(h * 4 + 0.0001) / 4));
    }

    // ================= Profiles =================

    // A profile row asking something in place of its buttons (no pop-up): which row, what ("overwrite", "delete",
    // "name" for an empty slot, "rename"), and the name typed so far (kept if the page is laid out again meanwhile)
    // askStamp: the profile file's date when asked (it changed since: the question is dropped, not answered for
    // another profile). askFrom: the button that asked, given the focus back afterwards. askAt: clicks just after the
    // question shows are ignored (a double click on Delete doesn't answer it).
    int askRow, askAt, askSel = -1;
    long askStamp;
    string askKind, askText, askFrom, focusNext;
    static string ProfilePath(int n) { return Path.Combine(Files.Res, "Profile" + n + ".ini"); }
    void AskInRow(int n, string kind, string from)
    {
        askRow = n; askKind = kind; askText = null; askSel = -1; askFrom = from; askStamp = Files.Stamp(ProfilePath(n));
        askAt = Environment.TickCount;
        focusNext = kind == "name" || kind == "rename" ? "profile:" + n + ":name" : "profile:" + n + ":cancel";
        RebuildSoon();
    }
    void StopAsking()
    {
        focusNext = askFrom;
        askRow = 0; askKind = askText = askFrom = null;
        RebuildSoon();
    }
    // True if the answer may go ahead: not a click that came with the one that asked, and the profile unchanged
    bool AnswerOk()
    {
        if (unchecked(Environment.TickCount - askAt) < 400) return false;
        if (Files.Stamp(ProfilePath(askRow)) != askStamp) { Say("Profile changed meanwhile: nothing done", true); StopAsking(); return false; }
        return true;
    }

    void BuildProfiles()
    {
        PageTitle("Profiles");
        for (int i = 1; i <= 3; i++)
        {
            int n = i;
            string path = Path.Combine(Files.Res, "Profile" + n + ".ini");
            var p = File.Exists(path) ? Files.ReadPairs(path) : null;
            string name = p != null && p.ContainsKey("Name") && p["Name"].Length > 0 ? p["Name"] : "Profile " + n;
            string hint = p == null ? "Empty" : p.ContainsKey("Saved") && p["Saved"].Length > 0 ? "Saved " + p["Saved"] : "Saved";
            var box = new Panel { BackColor = Theme.Back, Height = Theme.Px(32) };
            var buttons = new List<Control>();
            string label = name;
            // the profile changed since the question was asked: it no longer fits it
            if (askRow == n && Files.Stamp(path) != askStamp) { askRow = 0; askKind = askText = askFrom = null; }
            bool asking = askRow == n && !indexing;   // (search reads the page as it normally is)

            if (asking && (askKind == "overwrite" || askKind == "delete"))
            {
                bool del = askKind == "delete";
                label = (del ? "Delete " : "Overwrite ") + name + "?";
                hint = del ? "Can't be undone" : null;
                var yes = Button(del ? "Delete" : "Overwrite", delegate
                {
                    if (!AnswerOk()) return;
                    StopAsking();
                    if (del) Command("profile delete " + n, true, "Loopscape isn't running", r => { if (r.Ok) Say("Deleted " + name, false); });
                    else Command("profile save " + n + " " + name, true, "Loopscape isn't running", r => { if (r.Ok) Say("Saved " + name, false); });
                });
                if (del) yes.Danger = true; else yes.Primary = true;
                yes.Name = "profile:" + n + ":" + askKind + ":yes";
                yes.AccessibleName = (del ? "Delete " : "Overwrite ") + name;
                var no = Button("Cancel", delegate { StopAsking(); });
                no.Name = "profile:" + n + ":cancel";
                // Cancel last: where the button that asked was (Delete is the row's last button)
                buttons.Add(yes);
                buttons.Add(no);
            }
            else if (asking)   // a name: for an empty slot, or a new one
            {
                bool rename = askKind == "rename";
                label = rename ? "Rename " + name : "Save profile " + n + " as";
                hint = null;
                var tb = new PadBox
                {
                    Name = "profile:" + n + ":name", Text = askText ?? name, Width = Theme.Px(200), MaxLength = 32,
                    BackColor = Theme.Card, ForeColor = Theme.Text, Font = Theme.Body
                };
                tb.Top = (Theme.Px(32) - tb.Height) / 2;
                tb.AccessibleName = rename ? "New name for " + name : "Name for profile " + n;
                tb.SelectionStart = askSel >= 0 ? Math.Min(askSel, tb.Text.Length) : tb.Text.Length;
                tb.TextChanged += delegate { askText = tb.Text; };
                tb.KeyUp += delegate { askSel = tb.SelectionStart; };
                tb.MouseUp += delegate { askSel = tb.SelectionStart; };
                Action done = () =>
                {
                    if (Files.Stamp(path) != askStamp) { Say("Profile changed meanwhile: nothing done", true); StopAsking(); return; }
                    string nm = tb.Text.Trim();
                    if (rename && (nm.Length == 0 || nm == name)) { StopAsking(); return; }
                    if (nm.Length == 0) nm = "Profile " + n;
                    StopAsking();
                    if (rename) Command("profile rename " + n + " " + nm, true, "Loopscape isn't running", r => { if (r.Ok) Say("Renamed to " + nm, false); });
                    else Command("profile save " + n + " " + nm, true, "Loopscape isn't running", r => { if (r.Ok) Say("Saved " + nm, false); });
                };
                // Enter acts on key-up (as in CodeRow): the focus goes back to the Save or Rename button, which clicks on
                // key-up and would ask again
                bool enterDown = false;   // (an Enter that opened this row ends here without its key-down)
                tb.KeyDown += (s, e) =>
                {
                    if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; enterDown = true; }
                    else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; StopAsking(); }
                };
                tb.KeyUp += (s, e) => { if (e.KeyCode == Keys.Enter && enterDown) { enterDown = false; done(); } };
                var ok = Button(rename ? "Rename" : "Save", delegate { if (unchecked(Environment.TickCount - askAt) >= 400) done(); });
                ok.Primary = true;
                ok.Name = "profile:" + n + ":name:yes";
                ok.AccessibleName = (rename ? "Rename " : "Save ") + (rename ? name : "profile " + n);
                var no = Button("Cancel", delegate { StopAsking(); });
                no.Name = "profile:" + n + ":cancel";
                buttons.Add(tb);
                buttons.Add(ok);
                buttons.Add(no);
            }
            else
            {
                if (p != null)
                {
                    var load = Button("Load", delegate
                    {
                        Command("profile load " + n, false, "Loopscape isn't running", r => { if (r.Ok) { Say("Loaded " + name, false); Reload(); pageStamp++; RebuildSoon(); } });
                    });
                    load.Primary = true;
                    load.Name = "profile:" + n + ":load";
                    buttons.Add(load);
                }
                var save = Button(p == null ? "Save here" : "Save", delegate { AskInRow(n, p == null ? "name" : "overwrite", "profile:" + n + ":save"); });
                save.Name = "profile:" + n + ":save";
                buttons.Add(save);
                if (p != null)
                {
                    var rename = Button("Rename", delegate { AskInRow(n, "rename", "profile:" + n + ":rename"); });
                    rename.Name = "profile:" + n + ":rename";
                    var del = Button("Delete", delegate { AskInRow(n, "delete", "profile:" + n + ":delete"); });
                    del.Name = "profile:" + n + ":delete";
                    buttons.Add(rename);
                    buttons.Add(del);
                }
            }
            int bx = 0;
            foreach (var b in buttons) { b.Location = new Point(bx, b.Top); box.Controls.Add(b); bx += b.Width + Theme.Px(8); }
            box.Width = bx - Theme.Px(8);
            if (asking) AskBand(hint != null);
            Row(label, hint, box, null);
        }
        y += Theme.Px(10);
        AddText("Keeps your wallpaper, widget settings and widget positions.", Theme.Sub);
    }

    // The row that's asking sits on a lighter band, so it reads as one question with its answers
    // (hint: the row has a line under its label, and is taller: Row)
    void AskBand(bool hint) { nextRowAsk = true; }

    // One row of a card (Row): its part of the card's surface, rounded where the card begins and ends, a hairline
    // above it when a row comes before. Its children draw on its color (a see-through control shows its parent's).
    public class RowPanel : Panel
    {
        public bool First = true, Last = true, Ask;
        public bool Stacked;   // its control under its words (left alone by AlignSwitches)
        public Color Fill { get { return Ask ? Theme.Hover : Theme.Card; } }
        public RowPanel() { DoubleBuffered = true; BackColor = Theme.Card; TabStop = false; }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Back);
            Theme.Smooth(g);
            bool last = Last || Ask, first = First || Ask;
            using (var p = Theme.RoundEnds(new RectangleF(0, 0, Width, Height), Theme.Px(Radius.Card), first, last))
            using (var b = new SolidBrush(Fill)) g.FillPath(b, p);
            if (!first)
                using (var pen = new Pen(Theme.Line)) g.DrawLine(pen, Theme.Px(Space.L), 0, Width - Theme.Px(Space.L), 0);
        }
    }

    // ================= About =================

    void BuildAbout()
    {
        string version = "";
        try { version = FileVersionInfo.GetVersionInfo(Path.Combine(Files.ExeDir, "Loopscape.exe")).ProductVersion ?? ""; } catch { }
        if (version.StartsWith("0.0.0")) version = "";
        PageTitle("About");

        Heading("Updates");
        var st = Files.ReadPairs(Path.Combine(Files.State, "updatestatus.txt"));
        string label = "Update Loopscape", hint = version.Length > 0 ? "You have version " + version : "Get the latest version from GitHub", button = "Update  ›";
        string day = CheckedDay(st.ContainsKey("checked") ? st["checked"] : "");
        string state = st.ContainsKey("state") ? st["state"] : "";
        if (state == "uptodate" && st.ContainsKey("version") && st["version"].Length > 0)
        {
            label = "Loopscape is up to date";
            hint = "Version " + st["version"] + (day != null ? ", checked " + day : "");
            button = "Check again  ›";
        }
        else if (state == "available" && st.ContainsKey("latest") && st["latest"].Length > 0)
            hint = "Version " + st["latest"] + " is available" + (day != null ? ", checked " + day : "");
        Row(label, hint, Button(button, delegate
        {
            Command("update", false, "Loopscape isn't running");
        }), null);
        Setting("checkUpdates", "Check for updates every week", null,
                new[] { "true", "On", "false", "Off" }, () => IniValue("checkUpdates", "false") == "true" ? "true" : "false",
                v => Set("ini", "checkUpdates", v), null);

        Heading("Software");
        var notices = Button("Open  ›", delegate { ShowPage("Notices"); });
        notices.AccessibleName = "Open notices";
        Row("Third-party notices", "mpv, Rainmeter, fonts, weather data", notices, null);
        AddText("Loopscape's own wallpapers are MIT licensed.", Theme.Sub);

        var credits = new List<string[]>();
        try
        {
            foreach (string raw in File.ReadAllLines(Path.Combine(Files.Styles, "credits.txt")))
            {
                int tab = raw.IndexOf('\t');
                if (tab <= 0) continue;
                string n = raw.Substring(0, tab).Trim(), c = raw.Substring(tab + 1).Trim();
                if (c.StartsWith("Photo:", StringComparison.OrdinalIgnoreCase)) c = c.Substring(6).Trim();
                if (StyleInfo.OnDisk(n) && c.Length > 0) credits.Add(new[] { StyleInfo.Pretty(n), c });
            }
        }
        catch { }
        if (credits.Count > 0)
        {
            Heading("Photos used");
            foreach (var c in credits)
            {
                var l = new Label { Text = c[0], ForeColor = Theme.Text, AutoSize = true, Location = new Point(x0, y) };
                var r = new Label { Text = c[1], ForeColor = Theme.Sub, AutoSize = true, MaximumSize = new Size(width - Theme.Px(200), 0), Location = new Point(x0 + Theme.Px(200), y) };
                content.Controls.Add(l); content.Controls.Add(r);
                y = Math.Max(l.Bottom, r.Bottom) + Theme.Px(8);
            }
        }
    }

    // "today", "yesterday" or "26 Nov" for a checked= time ("2026-11-26 17:20")
    static string CheckedDay(string stamp)
    {
        var m = Regex.Match(stamp ?? "", @"^(\d+)-(\d+)-(\d+)");
        if (!m.Success) return null;
        DateTime d;
        try { d = new DateTime(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)); } catch { return null; }
        int days = (int)Math.Round((DateTime.Today - d).TotalDays);
        if (days == 0) return "today";
        if (days == 1) return "yesterday";
        return d.Day + " " + d.ToString("MMM", CultureInfo.CurrentCulture);
    }

    const string NoticesOnline = "https://github.com/choco-mazapan/loopscape/blob/main/THIRD-PARTY-NOTICES.txt";
    static string NoticesFile()
    {
        string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (string p in new[] { Path.Combine(Files.ExeDir, "THIRD-PARTY-NOTICES.txt"), Path.Combine(la, @"Programs\Loopscape\THIRD-PARTY-NOTICES.txt"),
                                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Loopscape\THIRD-PARTY-NOTICES.txt") })
            if (File.Exists(p)) return p;
        return null;
    }

    // THIRD-PARTY-NOTICES.txt, in the page: each entry's first line as a heading, the lines under it as text, web
    // addresses as links
    void BuildNotices()
    {
        BackButton("About", delegate { ShowPage("About"); });
        PageTitle("Third-party notices");
        string path = NoticesFile();
        string[] lines = null;
        try { if (path != null) lines = File.ReadAllLines(path); } catch { }
        if (lines == null)
        {
            AddLinkText("The notices are online: " + NoticesOnline, Theme.Sub, Theme.Body);
            return;
        }
        int i = 0;
        // (the file's own title and its underline)
        while (i < lines.Length && (lines[i].Trim().Length == 0 || lines[i].TrimStart('\uFEFF').StartsWith("Loopscape -") || lines[i].Trim().Trim('=').Length == 0)) i++;
        var para = new List<string>();
        bool first = true;
        Action flush = () =>
        {
            if (para.Count == 0) return;
            // an entry: a line at the margin with indented lines under it; else a paragraph
            bool entry = !para[0].StartsWith(" ") && para.Count > 1 && para[1].StartsWith(" ");
            if (entry)
            {
                if (!first) y += Theme.Px(10);
                var h = new Label { Text = para[0].Trim(), Font = Theme.Bold, ForeColor = Theme.Text, AutoSize = true, MaximumSize = new Size(width, 0), Location = new Point(x0, y) };
                content.Controls.Add(h);
                y = h.Bottom + Theme.Px(4);
                AddLinkText(Unwrap(para.Skip(1)), Theme.Sub, Theme.Body);
            }
            else
            {
                if (!first) y += Theme.Px(10);
                AddLinkText(Unwrap(para), Theme.Sub, Theme.Body);
            }
            first = false;
            para.Clear();
        };
        for (; i < lines.Length; i++)
        {
            if (lines[i].Trim().Length == 0) { flush(); continue; }
            para.Add(lines[i].TrimEnd());
        }
        flush();
    }

    // Lines of one paragraph joined: a line that starts a new item (a web address list, a licence's own paragraph
    // break kept as a blank line in the file) stays on its own line
    static string Unwrap(IEnumerable<string> lines)
    {
        var sb = new System.Text.StringBuilder();
        foreach (string raw in lines)
        {
            string l = raw.Trim();
            if (sb.Length > 0) sb.Append(Regex.IsMatch(l, @"^(\(|https?://|[A-Z][\w .&-]{1,40}\s{2,})") || l.StartsWith("Source") ? "\n" : " ");
            sb.Append(Regex.Replace(Regex.Replace(l, @"\s{2,}-\s{2,}", "  ·  "), @"(?<!·) {2,}(?!·)", " "));
        }
        return sb.ToString();
    }

    // Text with its web addresses as links, which open in the browser
    void AddLinkText(string text, Color color, Font font)
    {
        var l = new LinkLabel
        {
            Text = text, Font = font, ForeColor = color, AutoSize = true, MaximumSize = new Size(width, 0), Location = new Point(x0, y),
            LinkColor = Theme.Accent, ActiveLinkColor = Theme.Text, VisitedLinkColor = Theme.Accent, LinkBehavior = LinkBehavior.HoverUnderline,
            UseMnemonic = false
        };
        l.Links.Clear();
        foreach (Match m in Regex.Matches(text, @"https?://[^\s<>]+"))
        {
            string url = m.Value.TrimEnd('.', ',', ';');
            // a ")" closing the sentence around it isn't the address's (one inside it, as in "(photo).jpg", is)
            while (url.EndsWith(")") && url.Split(')').Length > url.Split('(').Length) url = url.Substring(0, url.Length - 1).TrimEnd('.', ',', ';');
            l.Links.Add(m.Index, url.Length, url);
        }
        l.LinkClicked += (s, e) => { try { using (Process.Start((string)e.Link.LinkData)) { } } catch { } };
        content.Controls.Add(l);
        y = l.Bottom + Theme.Px(6);
    }
}
