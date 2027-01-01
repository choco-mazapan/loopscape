// The Wallpaper page's header (ShowHeader), which stays at the top of the window while the page scrolls under it: a
// card lit by the playing wallpaper's picture, with what's playing in letters as big as their space allows.
// Build: build\build.ps1. C# 5 syntax only.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

partial class SettingsForm
{
    // ---- the header ----
    // What's playing, at the top of the window while the page scrolls under it: the picture (with more than one
    // monitor, laid out as they are and showing what each plays), its name, its tags and why it's on, and the buttons.
    // It's the window's, not the page's: a page built again leaves it alone, and only what changed in it changes.

    // a wheel turn over it (passed up from its controls) scrolls the page under it
    class HeaderBar : Panel
    {
        public Action<int> Wheel;
        // (all of it drawn off screen and shown whole, as the page: ScrollBox)
        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x02000000; return cp; } }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x020A && Wheel != null) { Wheel((short)((long)m.WParam >> 16)); m.Result = IntPtr.Zero; return; }
            base.WndProc(ref m);
        }
    }
    HeaderBar bar;
    class HeaderParts
    {
        public LitCard Card;
        public Control Stage;          // the picture (PictureFrame), or the monitors with theirs (MonitorMap)
        public PlayingName Name;
        public TrimLines About;
        public TextLink Options;
        public FlatButton Next, Jump;  // Jump: down to the wallpapers, or back up (UpdateJump)
        public Label Keys;
        public string Style, Title;    // the wallpaper it shows, and its name
        public bool HasOptions, KeysShown;
        public string OptionsFor;      // the wallpaper the Options link is shown for (while another fades in, still the one before)
        public Rectangle Words;        // where About and Options go
        public Dictionary<string, string> Status;   // wallstatus.txt as the page was built
        public List<int[]> Monitors;
    }
    HeaderParts head;
    readonly ToolTip headerTip = DarkTips();   // a name or line too long to show whole, and Next's shortcut

    static int HeaderTop { get { return Theme.Px(6); } }
    // its card's height: no more than two fifths of the window, so the page under it still shows
    int HeaderCardH() { return Math.Max(Theme.Px(112), Math.Min(Theme.Px(190), pageHost.ClientSize.Height * 2 / 5)); }
    int HeaderH() { return HeaderTop + HeaderCardH() + Theme.Px(Space.M); }

    void MakeHeader()
    {
        var next = Button("Next wallpaper", delegate { NextWallpaper(); });
        next.Name = "wall:next"; next.Primary = true; next.TabIndex = 0;
        // (as wide as the longer of its two names, so nothing moves when it changes)
        var jump = new FlatButton(BackUp) { Name = "wall:change", OnLight = true, TabIndex = 1 };
        int wide = jump.Width;
        jump.Dispose();
        jump = new FlatButton(Change) { Name = "wall:change", AccessibleName = "Change wallpaper", OnLight = true, TabIndex = 1 };
        jump.Width = Math.Max(jump.Width, wide);
        jump.Click += delegate
        {
            if (AtGrid()) { content.ScrollTo(0); return; }
            int to = GridTop();
            if (to < 0) return;
            content.ScrollTo(to);
            var box = content.Controls["styles:search"];
            if (box != null) box.Focus();
        };
        var opts = new TextLink("Options", Theme.Body) { Name = "wall:options", BackColor = Color.Transparent, TabIndex = 2, Ink = Theme.Text, Visible = false };
        // (a search or tag that hides its tile is cleared: the options open under it)
        opts.Click += delegate
        {
            if (head == null || string.IsNullOrEmpty(head.OptionsFor)) return;
            styleQuery = ""; styleTags.Clear(); stripFor = head.OptionsFor; stripOpened = true; searchIndex = null; focusNext = "strip:close"; RebuildSoon();
        };
        var keys = new Label { Text = "or Win+Alt+N", ForeColor = Theme.Text, Font = Theme.Small, AutoSize = true, BackColor = Color.Transparent, UseMnemonic = false };
        Marks.Mark(keys, () => search);
        headerTip.SetToolTip(next, "Win+Alt+N");
        head = new HeaderParts
        {
            Card = new LitCard(), Next = next, Jump = jump, Options = opts, Keys = keys, Style = "", Title = "",
            Name = new PlayingName(null, "", new Rectangle(0, 0, Theme.Px(200), Theme.Px(60))),
            About = new TrimLines { Font = Theme.Body, ForeColor = Theme.Text, BackColor = Color.Transparent, UseMnemonic = false },
        };
        foreach (Control c in new Control[] { head.Name, head.About, opts, next, jump, keys }) head.Card.Controls.Add(c);
        bar.Controls.Add(head.Card);
    }
    const string Change = "Change", BackUp = "Back to top";

    // Made again when it's next shown (another font or scale)
    void DropHeader()
    {
        if (head == null) return;
        headerTip.RemoveAll();
        head.Card.Dispose();
        head = null;
    }

    // What's playing now put in it. Another wallpaper than before fades in: picture, light, name and button color
    // together.
    void ShowHeader(Dictionary<string, string> st, string playing)
    {
        if (head == null) MakeHeader();
        var h = head;
        // (Loopscape's own name for it, unless that's still the one before's: PlayingStyle)
        bool named = st.ContainsKey("name") && st["name"].Length > 0 && (!st.ContainsKey("style") || st["style"] == playing || playing == "gradient" && st["style"] == "loop");
        string title = named ? st["name"] : (playing.Length > 0 ? StyleInfo.Pretty(playing) : "Nothing yet");
        string was = Pictures(h.Stage) + "|" + h.Title;
        h.Status = st;
        h.Style = playing;
        h.HasOptions = playing.Length > 0 && playing != "rotate" && HasOptions(playing) && StyleInfo.OnDisk(playing);
        h.Monitors = MonitorList();
        var stage = HeaderStage(playing);
        bool fade = Pictures(stage) + "|" + title != was && bar.Visible && h.Stage != null;
        if (fade) { h.Card.Hold(); h.Name.Hold(); }
        bool other = title != h.Title;
        h.Title = title;
        LayoutHeader(fade, stage);
        if (other || h.Name.Text.Length == 0)
        {
            h.Name.Say(playing.Length > 0 ? "Playing:" : null, title);
            headerTip.SetToolTip(h.Name, h.Name.Trimmed ? title : null);
        }
        if (!fade) { h.Card.Invalidate(true); return; }
        Color accent = h.Next.Painted;
        bool said = false;
        FadeIn(h.Card, t =>
        {
            h.Card.Fade(t); h.Name.Fade(t);
            var pic = h.Stage as PictureFrame; var map = h.Stage as MonitorMap;
            if (pic != null) pic.Fade(t);
            if (map != null) map.Fade(t);
            if (t >= 0.5f && !said) { said = true; SayAbout(); }   // (as the name goes over to the new one)
            h.Next.Tint = t < 1 && !accent.IsEmpty ? Theme.Mix(accent, Theme.Accent, t) : Color.Empty;
            RedrawWindow(h.Card.Handle, IntPtr.Zero, IntPtr.Zero, 0x1 | 0x80 | 0x100);   // INVALIDATE | ALLCHILDREN | UPDATENOW: all of it in one go
        });
    }
    // The pictures it shows, to tell whether others came on
    static string Pictures(Control stage)
    {
        var map = stage as MonitorMap; var pic = stage as PictureFrame;
        return map != null ? map.SpanWhole + "|" + string.Join("|", map.Shown) : pic != null ? pic.ImagePath + "|" + pic.Style : "";
    }

    // The picture, in the room there is for it beside the two buttons and a name
    Control HeaderStage(string playing)
    {
        int w = HeaderW(), pad = Theme.Px(6), least = Theme.Px(40);
        int room = Math.Max(least, w - pad - 2 * Theme.Px(Space.M) - head.Next.Width - Theme.Px(Space.S) - head.Jump.Width);
        return Stage(playing, head.Monitors, Math.Min(room, Math.Max(least, w * 11 / 20)), HeaderCardH() - 2 * pad);
    }
    int HeaderW() { return Math.Max(Theme.Px(480), pageHost.ClientSize.Width - 2 * Theme.Px(32)); }   // (the page's width: RebuildPage)

    // Everything in its place, for the window's size now and what's playing. fade: what changes is held as it was drawn,
    // to fade from. stage: its picture, when it's made already (HeaderStage).
    void LayoutHeader(bool fade, Control stage = null)
    {
        if (head == null) return;
        var h = head;
        int pad = Theme.Px(6), gap = Theme.Px(Space.M), w = HeaderW(), ch = HeaderCardH();
        bar.SuspendLayout(); h.Card.SuspendLayout();
        bar.Bounds = new Rectangle(0, 0, pageHost.ClientSize.Width, HeaderH());
        h.Card.Bounds = new Rectangle(Theme.Px(32), HeaderTop, w, ch);

        // the picture, in the middle of the height (monitors side by side are low and wide)
        PutStage(stage ?? HeaderStage(h.Style), fade);
        h.Stage.Location = new Point(pad, pad + (ch - 2 * pad - h.Stage.Height) / 2);
        var map = h.Stage as MonitorMap; var pic = h.Stage as PictureFrame;
        var lit = map != null ? map.Union : new Rectangle(Point.Empty, h.Stage.Size);
        lit.Offset(h.Stage.Location);
        h.Card.Picture = lit;
        h.Card.ImagePath = map != null ? map.Shown.FirstOrDefault() : pic.ImagePath;
        h.Card.Style = map != null ? h.Style : pic.Style;

        // beside it, from the bottom: the buttons, the lines about it, and its name in all the space over them
        int tx = h.Stage.Right + gap, tw = w - gap - tx;
        h.Next.Location = new Point(tx, ch - pad - h.Next.Height);
        h.Jump.Location = new Point(h.Next.Right + Theme.Px(Space.S), h.Next.Top);
        h.Keys.Location = new Point(h.Jump.Right + gap, h.Next.Top + (h.Next.Height - h.Keys.PreferredHeight) / 2);
        h.Keys.Visible = h.KeysShown = h.Keys.Left + h.Keys.PreferredWidth <= tx + tw;   // (no room for it: it's Next's tooltip)
        int line = TrimLines.Measure("Ag", h.About.Font).Height, lines = AboutLines().Count;
        int bottom = h.Next.Top - gap, high = lines * line;
        // (a low window: the name keeps its room, the lines go)
        if (bottom - high - pad < Theme.Px(44)) high = 0;
        bool same = h.Words.Height == high;
        h.Words = new Rectangle(tx, bottom - high, tw, high);
        if (!fade || !same) SayAbout();
        int top = pad + Theme.Px(2);
        h.Name.Bounds = new Rectangle(tx, top, tw, Math.Max(Theme.Px(20), (high > 0 ? h.Words.Top - Theme.Px(Space.S) : bottom) - top));
        if (h.Name.Text.Length > 0) headerTip.SetToolTip(h.Name, h.Name.Trimmed ? h.Title : null);
        h.Card.ResumeLayout(); bar.ResumeLayout();
        UpdateJump();
    }

    // The picture's control. The one there shows what the fresh one would (it can fade to it), unless it's of the other kind.
    void PutStage(Control fresh, bool fade)
    {
        var size = fresh.Size;
        var pic = head.Stage as PictureFrame; var map = head.Stage as MonitorMap;
        var toPic = fresh as PictureFrame; var toMap = fresh as MonitorMap;
        if (pic != null && toPic != null)
        {
            if (fade) pic.Hold();
            pic.ImagePath = toPic.ImagePath; pic.Style = toPic.Style;
            fresh.Dispose();
        }
        else if (map != null && toMap != null)
        {
            if (fade) map.Hold();
            map.Monitors = toMap.Monitors; map.Styles = toMap.Styles; map.Pictures = toMap.Pictures; map.SpanPicture = toMap.SpanPicture; map.SpanWhole = toMap.SpanWhole;
            map.AccessibleName = toMap.AccessibleName;
            fresh.Dispose();
        }
        else
        {
            if (head.Stage != null) head.Stage.Dispose();
            head.Stage = fresh;
            head.Card.Controls.Add(fresh);
        }
        head.Stage.Size = size;
        head.Stage.Invalidate();
    }

    // Under the name: its tags; then why it's on, what's next and what Loopscape is doing
    List<string> AboutLines()
    {
        var st = head.Status; string playing = head.Style;
        var tags = new List<string>(); var more = new List<string>();
        // (not "downloaded", a filter for the grid; "wide" says it once, as the wide version when that's what shows)
        if (playing.Length > 0 && playing != "rotate") tags.AddRange(StyleTags(playing).Where(g => g != "downloaded" && !(stageWide && g == "wide")));
        if (stageWide) tags.Add("wide version");
        // "One wallpaper" isn't shown: the Playlist row below says whether it changes
        if (st.ContainsKey("reason") && st["reason"].Length > 0 && st["reason"] != "One style" && st["reason"] != "One wallpaper") more.Add(st["reason"]);
        if (st.ContainsKey("next") && st["next"].Length > 0) more.Add(st["next"]);
        if (st.ContainsKey("state") && st["state"].Length > 0) more.Add(st["state"]);
        if (loopscapeAway) more.Add("Loopscape isn't running");
        return new[] { tags, more }.Where(l => l.Count > 0).Select(l => string.Join(" \u00B7 ", l.ToArray())).ToList();
    }
    // Those lines, and the wallpaper's Options after the first
    void SayAbout()
    {
        var h = head;
        if (h == null) return;
        var r = h.Words;
        bool options = h.HasOptions && r.Height > 0;
        int link = options ? h.Options.Width + Theme.Px(Space.S) : 0;
        string text = string.Join("\n", AboutLines().ToArray());
        if (h.About.Text != text) h.About.Text = text;
        h.About.FirstRoom = Math.Max(0, r.Width - link);
        h.About.Bounds = r;
        h.About.Visible = r.Height > 0;
        h.Options.Visible = options;
        h.OptionsFor = options ? h.Style : null;
        h.Options.AccessibleName = "Options for " + h.Title;
        if (options)
        {
            string first = text.Split('\n')[0];
            int used = first.Length == 0 ? 0 : Math.Min(h.About.FirstRoom, TrimLines.Measure(first, h.About.Font).Width + Theme.Px(Space.S));
            int line = TrimLines.Measure("Ag", h.About.Font).Height;
            h.Options.Location = new Point(r.X + used, r.Y + (line - h.Options.Height) / 2);
            h.Options.BringToFront();
        }
        headerTip.SetToolTip(h.About, h.About.Trimmed ? text : null);
        h.About.Invalidate();
    }

    // ---- its second button: down to the wallpapers, or once they're in view, back up ----
    int GridTop()
    {
        var grid = content.Controls["styles:head"];
        return grid == null ? -1 : Math.Max(0, Math.Min(content.Range, TopOnPage(grid) - Theme.Px(Space.S)));
    }
    // (a page that hardly scrolls, as with few wallpapers found, has no way down to offer a way back from)
    bool AtGrid() { int to = GridTop(); return to >= Theme.Px(24) && content.Offset >= to - Theme.Px(4); }
    void UpdateJump()
    {
        if (head == null || bar == null || !bar.Visible || content == null || content.IsDisposed) return;
        string text = AtGrid() ? BackUp : Change;
        if (head.Jump.Text == text) return;
        head.Jump.Text = text;
        head.Jump.AccessibleName = text == BackUp ? text : "Change wallpaper";
        MarkHeader();
        head.Jump.Invalidate();
    }

    // ---- the search: the header's words count as the Wallpaper page's, and are marked in it ----
    void ReadHeader(List<string> into)
    {
        // (on another page it still has what played when it was last seen)
        if (head == null || page != "Wallpaper") { var st = Files.ReadPairs(StatusFile); ShowHeader(st, PlayingStyle(st)); }
        // (not its name, which its tile on the page has too; "Change" also while it's "Back to top", or the count would
        // change with the scrolling)
        into.Add(head.Next.Text); into.Add(Change);
        if (head.KeysShown) into.Add(head.Keys.Text);
        if (head.Words.Height == 0) return;
        into.AddRange(AboutLines());
        if (head.HasOptions) into.Add(head.Options.Text);
    }
    void MarkHeader()
    {
        if (head == null) return;
        foreach (var b in new[] { head.Next, head.Jump })
        {
            string mark = Marks.Has(b.Text, search) ? search : null;
            if (b.Mark != mark) { b.Mark = mark; b.Invalidate(); }
        }
        if (head.About.Mark == search) return;
        head.About.Mark = head.Options.Mark = search;
        head.About.Invalidate(); head.Options.Invalidate(); head.Keys.Invalidate();
    }

    // What's playing as a picture, in at most this much room: with more than one monitor, laid out as they are and
    // showing what each plays (extended: the one picture over them all, its wide version when there is one); else the
    // picture alone, 16:9 or narrower. stageWide: the wide version is shown.
    bool stageWide;
    Control Stage(string playing, List<int[]> monitors, int maxW, int maxH)
    {
        stageWide = false;
        if (monitors.Count > 1 && playing.Length > 0)
        {
            int l = monitors.Min(m => m[0]), t = monitors.Min(m => m[1]), r = monitors.Max(m => m[0] + m[2]), b = monitors.Max(m => m[1] + m[3]);
            float f = Math.Min(maxW / (float)(r - l), maxH / (float)(b - t));
            var size = new Size((int)((r - l) * f), (int)((b - t) * f));
            // (too small to tell them apart in a narrow window: the picture alone)
            if (size.Height >= Theme.Px(64))
            {
                var map = new MonitorMap { Stage = true, Monitors = monitors, TabStop = false, Size = size, AccessibleRole = AccessibleRole.Graphic };
                string still = playing == "rotate" ? "" : playing;
                // (a wallpaper with no still on this PC: its preview's first frame)
                Func<string, string> picture = s => { string p = StillOf(s); if (!File.Exists(p)) map.Styles[p] = s; return p; };
                if (Spanning(ini))
                {
                    string pano = still.Length == 0 ? null : PanoramaStill(still, r - l, b - t);
                    stageWide = pano != null;
                    map.SpanWhole = ShownWholeEach(still, pano);
                    map.SpanPicture = still.Length == 0 ? null : (pano ?? picture(still));
                    map.AccessibleName = "Wallpaper over " + monitors.Count + " monitors";
                }
                else
                {
                    map.Pictures = ShownOnMonitors(monitors.Count, still).Select(v => string.IsNullOrEmpty(v) ? null : picture(v)).ToArray();
                    map.AccessibleName = "Wallpaper on " + monitors.Count + " monitors";
                }
                return map;
            }
        }
        return new PictureFrame
        {
            Large = true, ImagePath = playing.Length > 0 ? StillOf(playing) : null, Style = playing.Length > 0 ? playing : null,
            Size = new Size(Math.Min(maxW, maxH * 16 / 9), maxH), AccessibleName = "Wallpaper", AccessibleRole = AccessibleRole.Graphic,
        };
    }

    // Lines of text, each ending in "..." when it's too long
    class TrimLines : Label
    {
        const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        // (without EndEllipsis, which would measure it cut to "x...")
        public static Size Measure(string text, Font font) { return Theme.Measure(text, font, Flags); }
        public string Mark;      // a search: marked (Marks)
        public int FirstRoom;    // the first line's width (something goes after it)
        string[] Lines { get { return Text.Split('\n'); } }
        int Room(int i) { return i == 0 ? FirstRoom : Width; }
        public bool Trimmed { get { return Lines.Where((l, i) => Measure(l, Font).Width > Room(i)).Any(); } }
        protected override void OnPaint(PaintEventArgs e)
        {
            int h = Measure("Ag", Font).Height;
            var lines = Lines;
            for (int i = 0; i < lines.Length; i++)
            {
                var r = new Rectangle(0, i * h, Room(i), h);
                TextRenderer.DrawText(e.Graphics, lines[i], Font, r, ForeColor, Flags | TextFormatFlags.EndEllipsis);
                Marks.Draw(e.Graphics, lines[i], Mark, Font, r, Flags | TextFormatFlags.EndEllipsis);
            }
        }
    }

    // A card with a picture on it that shines: each part of the picture lights the card around it, less the farther
    // away. Drawn once and kept with the card (CardPanel), until the picture or the size changes.
    class LitCard : CardPanel
    {
        public string ImagePath, Style;   // as PictureFrame's
        public Rectangle Picture;         // where it is on the card
        protected override string LightKey { get { return Picture.ToString(); } }

        protected override Image Light
        {
            get
            {
                Image img = Thumbs.Get(ImagePath);
                return img == null && Style != null && Previews.Has(Style) ? Previews.First(Style) : img;
            }
        }

        const int Across = 16, Down = 9;   // the picture's parts
        const float Strength = 0.34f;      // the brightest light: on it the name keeps 4.5:1 and a large "Playing:" 3:1, whatever the picture
        const float MostGain = 8;          // a dark picture's light is turned up, to this at most
        const float Colorful = 2.4f;

        protected override void Shine(Graphics g, GraphicsPath shape, Image img)
        {
            var part = Parts(img);
            // the light at points Px(8) apart; smooth enough to fill in between them
            int step = Math.Max(4, Theme.Px(8)), nx = Width / step + 2, ny = Height / step + 2;
            float reach = Height * 0.8f, pw = Picture.Width / (float)Across, ph = Picture.Height / (float)Down;
            var light = new float[nx * ny * 3];
            float full = 0, peak = 0;   // a white picture's light at its right edge, and this one's brightest beside it
            for (int b = 0; b < Down; b++)
                for (int a = 0; a < Across; a++)
                    full += Fall(Picture.Width - (a + 0.5f) * pw, Picture.Height / 2f - (b + 0.5f) * ph, reach);
            for (int j = 0; j < ny; j++)
                for (int i = 0; i < nx; i++)
                {
                    float x = i * step, y = j * step, r = 0, gr = 0, bl = 0;
                    for (int b = 0, k = 0; b < Down; b++)
                        for (int a = 0; a < Across; a++, k += 3)
                        {
                            float f = Fall(Picture.X + (a + 0.5f) * pw - x, Picture.Y + (b + 0.5f) * ph - y, reach);
                            r += part[k] * f; gr += part[k + 1] * f; bl += part[k + 2] * f;
                        }
                    // (more colorful than it mixes: all of a picture's colors together come out near grey)
                    float grey = (r + gr + bl) / 3;
                    int at = (j * nx + i) * 3;
                    light[at] = Math.Max(0, grey + (r - grey) * Colorful) / full;
                    light[at + 1] = Math.Max(0, grey + (gr - grey) * Colorful) / full;
                    light[at + 2] = Math.Max(0, grey + (bl - grey) * Colorful) / full;
                    if (x >= Picture.Right) peak = Math.Max(peak, Math.Max(light[at], Math.Max(light[at + 1], light[at + 2])));
                }
            float gain = Math.Min(MostGain, 1 / Math.Max(0.001f, peak)) * Strength;

            // each pixel: the card's grey with the light added (as a screen: never past white), and a grain too fine
            // to see in place of the steps a soft gradient has in 8 bits
            var px = new int[Width * Height];
            float cr = Theme.Card.R / 255f, cg = Theme.Card.G / 255f, cb = Theme.Card.B / 255f;
            uint seed = 12345;
            for (int y = 0, n = 0; y < Height; y++)
            {
                int j = y / step; float v = (y - j * step) / (float)step;
                for (int x = 0; x < Width; x++, n++)
                {
                    int i = x / step; float u = (x - i * step) / (float)step;
                    int at = (j * nx + i) * 3, below = at + nx * 3;
                    float k1 = (1 - u) * (1 - v), k2 = u * (1 - v), k3 = (1 - u) * v, k4 = u * v;
                    seed = seed * 1664525 + 1013904223;
                    float grain = (seed >> 16) / 65536f;
                    px[n] = unchecked((int)0xFF000000)
                          | Lit(cr, (light[at] * k1 + light[at + 3] * k2 + light[below] * k3 + light[below + 3] * k4) * gain, grain) << 16
                          | Lit(cg, (light[at + 1] * k1 + light[at + 4] * k2 + light[below + 1] * k3 + light[below + 4] * k4) * gain, grain) << 8
                          | Lit(cb, (light[at + 2] * k1 + light[at + 5] * k2 + light[below + 2] * k3 + light[below + 5] * k4) * gain, grain);
                }
            }
            using (var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb))
            {
                var d = bmp.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.WriteOnly, bmp.PixelFormat);
                try { Marshal.Copy(px, 0, d.Scan0, px.Length); }   // (32 bits a pixel: rows follow each other without a gap)
                finally { bmp.UnlockBits(d); }
                using (var b = new TextureBrush(bmp)) g.FillPath(b, shape);
            }
        }
        static float Fall(float dx, float dy, float reach) { return 1 / (1 + (dx * dx + dy * dy) / (reach * reach)); }
        static int Lit(float card, float light, float grain)
        {
            return (int)((1 - (1 - card) * (1 - Math.Min(Strength, light))) * 255 + grain);
        }

        // The picture's parts as light: red, green and blue of each (0 to 1). Only what the frame shows of it (PictureFrame crops it
        // to its shape).
        float[] Parts(Image img)
        {
            float k = Math.Max(Picture.Width / (float)img.Width, Picture.Height / (float)img.Height);
            float sw = Picture.Width / k, sh = Picture.Height / k;
            var light = new float[Across * Down * 3];
            using (var small = new Bitmap(Across, Down, PixelFormat.Format32bppRgb))
            {
                using (var g = Graphics.FromImage(small))
                using (var edge = new ImageAttributes())
                {
                    edge.SetWrapMode(WrapMode.TileFlipXY);   // (the edge parts aren't mixed with black)
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(img, new Rectangle(0, 0, Across, Down), (img.Width - sw) / 2, (img.Height - sh) / 2, sw, sh, GraphicsUnit.Pixel, edge);
                }
                for (int y = 0, n = 0; y < Down; y++)
                    for (int x = 0; x < Across; x++)
                    {
                        var c = small.GetPixel(x, y);
                        light[n++] = c.R / 255f; light[n++] = c.G / 255f; light[n++] = c.B / 255f;
                    }
            }
            return light;
        }
    }

    // "Playing:" and under it the wallpaper's name, as big as fits: on one line, or on more when that makes it clearly
    // bigger. A name too long for the smallest size ends in "..." (Trimmed).
    class PlayingName : Control
    {
        const float LeadSize = 0.62f;                         // "Playing:", of the name's size
        const float Cap = 0.7f, Gap = 0.42f, LineStep = 1.06f, Tail = 0.24f;   // of the size: a capital, the space under "Playing:", line to line, a "g" below its line
        const int MostLines = 4;
        string lead, name;
        readonly FontFamily family; readonly FontStyle style;
        List<string> lines;
        float size;
        Bitmap cache;
        public bool Trimmed { get; private set; }

        public PlayingName(string lead, string name, Rectangle bounds)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Color.Transparent;
            TabStop = false;
            family = BigName.FontFamily; style = BigName.Style;
            Bounds = bounds;
            AccessibleRole = AccessibleRole.StaticText;
            Say(lead, name);
        }

        // (changed while it shows, it fades: Hold first, then Fade. "Playing:" stays where the new name leaves it.)
        Fading fade;
        public void Hold() { Fading.Hold(ref fade, cache); }
        public void Fade(float t) { Fading.Fade(ref fade, t); }
        public void Say(string newLead, string newName)
        {
            float oldSize = size; int oldLines = lines == null ? 0 : lines.Count; bool leadStays = lead != null && newLead == lead;
            lead = newLead; name = newName;
            Text = AccessibleName = lead == null ? name : lead + " " + name;
            Refit();
            if (fade != null)
            {
                fade.Through = true;
                fade.Same = leadStays && size == oldSize && lines.Count == oldLines ? (int)((Height - size * High(lines.Count)) / 2 + size * LeadSize * (Cap + Tail)) : 0;
            }
            Invalidate();
        }

        void Refit()
        {
            Trimmed = false;
            Fit();
            wide.Clear();
            if (cache != null) { cache.Dispose(); cache = null; }
        }
        // (the window's size changed)
        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (name != null) { Refit(); Invalidate(); }
        }

        float High(int n) { return (lead == null ? 0 : LeadSize * Cap + Gap) + Cap + (n - 1) * LineStep + Tail; }   // n lines' height, of the size

        void Fit()
        {
            float most = Theme.Px(64), least = Math.Min(Theme.Px(24), Height / High(1));
            var words = name.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) { lines = new List<string> { name }; size = least; return; }
            var one = new List<string> { string.Join(" ", words) };
            size = Math.Min(most, Math.Min(Height / High(1), Width / Wide(one[0])));
            lines = one;
            // (more lines only for a clearly bigger name)
            for (float s = most; s >= least && s > size * 1.25f; s -= 1)
            {
                var l = Wrap(words, s);
                if (l == null || l.Count > MostLines || s * High(l.Count) > Height) continue;
                lines = l; size = s;
                break;
            }
            if (size >= least) return;
            // too long: the smallest size, over as many lines as there's room for
            size = least;
            var pieces = new List<string>();
            foreach (string w in words)
            {
                for (string rest = w; rest.Length > 0; )
                {
                    string piece = Start(rest, "");
                    pieces.Add(piece);
                    rest = rest.Substring(piece.Length);
                }
            }
            lines = Wrap(pieces.ToArray(), size) ?? one;
            int room = 1;
            while (room < MostLines && size * High(room + 1) <= Height) room++;
            if (lines.Count <= room) return;
            Trimmed = true;
            lines.RemoveRange(room, lines.Count - room);
            lines[room - 1] = Start(lines[room - 1], "\u2026").TrimEnd() + "\u2026";
        }
        // As much of the text's start as fits with the end after it, cut between whole letters (an emoji or an accented
        // letter can be several chars); at least one
        string Start(string s, string end)
        {
            if (Wide(s + end) * size <= Width) return s;
            var at = StringInfo.ParseCombiningCharacters(s);   // (where each letter starts)
            int fits = 1, over = at.Length;
            while (over - fits > 1)
            {
                int mid = (fits + over) / 2;
                if (Wide(s.Substring(0, at[mid]) + end) * size <= Width) fits = mid; else over = mid;
            }
            return fits < at.Length ? s.Substring(0, at[fits]) : s;
        }
        // The words over lines of the width, each as full as it gets; null when a word alone is too wide
        List<string> Wrap(string[] words, float s)
        {
            var l = new List<string>();
            string line = null;
            foreach (string w in words)
            {
                if (Wide(w) * s > Width + 0.5f) return null;
                string longer = line == null ? w : line + " " + w;
                if (line != null && Wide(longer) * s > Width) { l.Add(line); line = w; }
                else line = longer;
            }
            l.Add(line);
            return l;
        }
        // Text's width at size 1, as it draws (measured once while fitting)
        readonly Dictionary<string, float> wide = new Dictionary<string, float>();
        float Wide(string s)
        {
            float w;
            if (!wide.TryGetValue(s, out w)) using (var p = Letters(s, 100, 0, family, style)) wide[s] = w = Math.Max(1, p.GetBounds().Width) / 100;
            return w;
        }
        static readonly StringFormat Plain = StringFormat.GenericTypographic;   // (a new one at each call: kept)
        // Text as a shape: its left edge at 0, standing on the line at y
        static GraphicsPath Letters(string s, float size, float y, FontFamily family, FontStyle style)
        {
            var p = new GraphicsPath();
            p.AddString(s, family, (int)style, size, PointF.Empty, Plain);
            using (var m = new Matrix())
            {
                m.Translate(-p.GetBounds().Left, y - size * family.GetCellAscent(style) / family.GetEmHeight(style));
                p.Transform(m);
            }
            return p;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (cache == null)
            {
                cache = new Bitmap(Math.Max(1, Width), Math.Max(1, Height), PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(cache))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    float y = (Height - size * High(lines.Count)) / 2;
                    if (lead != null)
                    {
                        // (a step dimmer than the name, where it's large: small text needs all its contrast on a bright light)
                        using (var b = new SolidBrush(size * LeadSize < Theme.Px(24) ? Theme.Text : Theme.Mix(Theme.Text, Theme.Sub, 0.35f)))
                        using (var p = Letters(lead, size * LeadSize, y + size * LeadSize * Cap, family, style)) g.FillPath(b, p);
                        y += size * (LeadSize * Cap + Gap);
                    }
                    using (var b = new SolidBrush(Theme.Text))
                        for (int i = 0; i < lines.Count; i++)
                            using (var p = Letters(lines[i], size, y + size * (Cap + i * LineStep), family, style)) g.FillPath(b, p);
                }
            }
            e.Graphics.DrawImageUnscaled(fade != null ? fade.Show(cache) : cache, 0, 0);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && cache != null) { cache.Dispose(); cache = null; }
            if (disposing) Fading.Fade(ref fade, 1);
            base.Dispose(disposing);
        }
    }
}
