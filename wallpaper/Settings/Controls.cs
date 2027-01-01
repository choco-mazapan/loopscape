using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Threading;
using System.Windows.Forms;

// ---- The window's design values: every size, gap and corner comes from these (at 100%, through Theme.Px) ----
// Gaps and padding: one step of this scale, never a number of its own.
static class Space
{
    public const int XS = 4, S = 8, M = 12, L = 16, XL = 24, XXL = 32, Huge = 48;
}
// Corners: small parts (buttons, fields, chips, tags) and cards (a group of rows, a tile, a toast).
static class Radius
{
    public const int Control = 6, Card = 10;
}
// Heights: a row with one line, a row with a hint under it, and a control in a row.
static class Size2
{
    public const int Row = 48, RowHint = 60, Control = 32, ControlWidth = 230;
}

// The settings window's look: its colors, and the few controls drawn by hand (tiles, switches, buttons, color chips)
// so the window is dark all through and reads as one piece with the widgets.
// Color roles: Back the page, Side the sidebar, Card a raised surface (a group of rows), Hover a control on one or
// under the mouse, Line a hairline between rows, Text / Sub / Faint the three text levels, Accent the one color, Warn
// a problem. Text styles: Title (a page's name), Head (a section, a card's name), Body, Small (a hint).
static class Theme
{
    public static readonly Color Back = Color.FromArgb(27, 29, 34);
    public static readonly Color Side = Color.FromArgb(20, 22, 26);
    public static readonly Color Card = Color.FromArgb(37, 40, 47);
    public static readonly Color Hover = Color.FromArgb(48, 52, 61);
    // The accent follows the wallpaper (SetAccentFrom): the button, switch and selection color. Blue until a picture
    // gives one, and for a picture without a clear color. Selected is a card tinted with it.
    public static readonly Color DefaultAccent = Color.FromArgb(96, 146, 255);
    public static Color Accent = DefaultAccent;
    public static Color Selected = Mix(Card, DefaultAccent, 0.2f);
    public static readonly Color Text = Color.FromArgb(236, 238, 242);
    public static readonly Color Sub = Color.FromArgb(150, 156, 168);
    public static readonly Color Faint = Color.FromArgb(95, 100, 110);
    public static readonly Color Line = Color.FromArgb(48, 51, 58);
    public static readonly Color Warn = Color.FromArgb(240, 170, 90);
    // the edge of a field or an off switch: 3:1 on the page and on a card (WCAG's minimum for a control's outline)
    public static readonly Color Stroke = Color.FromArgb(106, 114, 128);
    public static readonly Color StrokeHot = Color.FromArgb(121, 131, 145);
    // text on the accent color (6:1; white on it is under 3:1), and a hint on a selected tile (5.9:1)
    public static readonly Color OnAccent = Color.FromArgb(20, 22, 26);
    public static readonly Color SubOnSelected = Color.FromArgb(188, 195, 207);

    public static Color Mix(Color a, Color b, float k)
    {
        return Color.FromArgb((int)(a.R + (b.R - a.R) * k), (int)(a.G + (b.G - a.G) * k), (int)(a.B + (b.B - a.B) * k));
    }

    // The wallpaper's most colorful hue, made light enough for dark text on it (OnAccent at 6:1 or more) and for a
    // ring on the dark cards. Null if the picture has no clear color (then the blue stays). Returns whether it changed.
    public static bool SetAccentFrom(Bitmap img)
    {
        Color c = DefaultAccent;
        if (img != null)
        {
            Color? found = null;
            try { found = PickAccent(img); } catch { }
            if (found.HasValue) c = found.Value;
        }
        if (c == Accent) return false;
        Accent = c;
        Selected = Mix(Card, c, 0.2f);
        return true;
    }
    static Color? PickAccent(Bitmap img)
    {
        // 12 hue buckets, each pixel weighted by how colorful it is (saturated, neither near black nor near white)
        var weight = new float[12]; var r = new float[12]; var gr = new float[12]; var b = new float[12];
        float total = 0;
        const int nx = 16, ny = 9;
        for (int i = 0; i < nx; i++)
            for (int j = 0; j < ny; j++)
            {
                var p = img.GetPixel((2 * i + 1) * img.Width / (2 * nx), (2 * j + 1) * img.Height / (2 * ny));
                // chroma (not HSL saturation, which calls near-black noise fully saturated)
                float chroma = (Math.Max(p.R, Math.Max(p.G, p.B)) - Math.Min(p.R, Math.Min(p.G, p.B))) / 255f;
                float w = chroma * Math.Max(0, 1 - Math.Abs(p.GetBrightness() - 0.5f) * 1.7f);
                int k = (int)(p.GetHue() / 30) % 12;
                weight[k] += w; r[k] += p.R * w; gr[k] += p.G * w; b[k] += p.B * w; total += w;
            }
        int best = 0;
        for (int k = 1; k < 12; k++) if (weight[k] > weight[best]) best = k;
        if (total < 4 || weight[best] < 2) return null;   // a grey or nearly grey picture
        var avg = Color.FromArgb((int)(r[best] / weight[best]), (int)(gr[best] / weight[best]), (int)(b[best] / weight[best]));
        float h = avg.GetHue(), sat = Math.Max(0.45f, Math.Min(0.85f, avg.GetSaturation()));
        // the lightest needed for 6:1 against OnAccent, no lighter than that unless the picture's own color is
        for (float lt = Math.Max(0.55f, avg.GetBrightness()); lt <= 0.86f; lt += 0.01f)
        {
            var c = FromHsl(h, sat, lt);
            if (Contrast(c, OnAccent) >= 6) return c;
        }
        return FromHsl(h, sat, 0.86f);
    }
    public static Color FromHsl(float h, float s, float l)
    {
        float q = l < 0.5f ? l * (1 + s) : l + s - l * s, p = 2 * l - q, hh = h / 360f;
        Func<float, int> ch = tc =>
        {
            tc = tc < 0 ? tc + 1 : tc > 1 ? tc - 1 : tc;
            float v = tc < 1f / 6 ? p + (q - p) * 6 * tc : tc < 0.5f ? q : tc < 2f / 3 ? p + (q - p) * (2f / 3 - tc) * 6 : p;
            return (int)Math.Round(Math.Max(0, Math.Min(1, v)) * 255);
        };
        return Color.FromArgb(ch(hh + 1f / 3), ch(hh), ch(hh - 1f / 3));
    }
    static double Luminance(Color c)
    {
        Func<int, double> f = v => { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); };
        return 0.2126 * f(c.R) + 0.7152 * f(c.G) + 0.0722 * f(c.B);
    }
    static double Contrast(Color a, Color b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    // A rectangle rounded at the top corners, the bottom ones, both or neither (rows that make up one card)
    public static GraphicsPath RoundEnds(RectangleF r, float radius, bool top, bool bottom)
    {
        var p = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (top) { p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); }
        else { p.AddLine(r.X, r.Y, r.Right, r.Y); }
        if (bottom) { p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); }
        else { p.AddLine(r.Right, r.Bottom, r.X, r.Bottom); }
        p.CloseFigure();
        return p;
    }

    // Text's size as it draws: measured on a drawing surface (with none, GDI measures a bundled font wider than it
    // draws, by about a letter on a line)
    static readonly Graphics measurer = Graphics.FromHwnd(IntPtr.Zero);   // (the screen's: its DPI is the window's)
    public static Size Measure(string text, Font font, TextFormatFlags flags)
    {
        return TextRenderer.MeasureText(measurer, text, font, Size.Empty, flags);
    }

    public static float Scale = 1;
    // The scale Windows draws this program's text at (its DPI when it started): fonts are in points, drawn at that
    // DPI, so on a monitor at another scale (Scale) they're made bigger or smaller by the difference
    public static float SystemScale = 1;
    public static float Pt(float points) { return points * Scale / SystemScale; }
    // Another scale (the window moved to a monitor at another one): the fonts made again; the dropdown's look fonts too
    public static void Rescale(float scale)
    {
        Scale = scale;
        lookFonts.Clear();
        MakeFonts(WindowFont);
    }
    public static int Px(float logical) { return (int)Math.Round(logical * Scale); }

    // Windows 11's ramp, in points at 96 dpi: body 10.5 (14 px), hints 9, group headings and the page title semibold
    // Two looks, picked under Options > Window font (kept in windowfont.txt, this window's own preference):
    // Readable: names, titles and headings in Space Grotesk, the widgets' own font; everything you read in Atkinson
    //   Hyperlegible Next, made to keep look-alike letters apart.
    // Retro: names, titles and headings in Doto's dots (big sizes only, its dots break up small); everything else in
    //   the pixel font Departure Mono (one weight, so bold text is the same font).
    // All from the skin's Fonts folder; Segoe UI if they aren't there.
    public static Font Body, Small, Bold, Head, Title, Logo, Name, Lead;   // Lead: a page's opening sentence
    public static string WindowFont = "readable";
    public static void MakeFonts() { MakeFonts(Pref("windowfont.txt", "readable", "readable", "retro")); }
    public static bool SaveWindowFont(string look) { return SavePref("windowfont.txt", look); }

    // The window's own preferences (font, logo): one word each in a small file beside Loopscape's state
    public static string Pref(string file, string def, params string[] allowed)
    {
        try
        {
            string p = Path.Combine(Files.State, file);
            if (File.Exists(p)) { string v = File.ReadAllText(p).Trim(); if (Array.IndexOf(allowed, v) >= 0) return v; }
        }
        catch { }
        return def;
    }
    public static bool SavePref(string file, string value)
    {
        try { Directory.CreateDirectory(Files.State); File.WriteAllText(Path.Combine(Files.State, file), value); return true; }
        catch { return false; }
    }
    public static void MakeFonts(string look)
    {
        WindowFont = look == "retro" ? "retro" : "readable";
        FontFamily read, readBold, brand;
        if (WindowFont == "retro")
        {
            read = readBold = Bundled("DepartureMono-Regular.ttf", "Departure Mono");
            brand = Bundled("Doto-Black.ttf", "Doto Black");
        }
        else
        {
            read = Bundled("AtkinsonHyperlegibleNext-Regular.ttf", "Atkinson Hyperlegible Next");
            readBold = Bundled("AtkinsonHyperlegibleNext-SemiBold.ttf", "Atkinson Hyperlegible Next Semi");   // (its family has only "bold")
            brand = Bundled("SpaceGrotesk-Medium.ttf", "Space Grotesk Medium");
        }
        bool retro = WindowFont == "retro";
        Body = read != null ? new Font(read, Pt(10f)) : new Font("Segoe UI", Pt(10f));
        Small = read != null ? new Font(read, Pt(9f)) : new Font("Segoe UI", Pt(9f));
        Bold = readBold != null ? new Font(readBold, Pt(10f), readBold.IsStyleAvailable(FontStyle.Regular) ? FontStyle.Regular : FontStyle.Bold) : new Font("Segoe UI Semibold", Pt(10f));
        Head = brand != null ? new Font(brand, Pt(retro ? 16f : 11f)) : new Font("Segoe UI Semibold", Pt(10.5f));
        Title = brand != null ? new Font(brand, Pt(retro ? 30f : 18f)) : new Font("Segoe UI Semibold", Pt(17f));
        Logo = brand != null ? new Font(brand, Pt(retro ? 21f : 16f)) : new Font("Segoe UI Semibold", Pt(15f));
        Name = brand != null ? new Font(brand, Pt(retro ? 21f : 15f)) : new Font("Segoe UI Semibold", Pt(14f));
        Lead = read != null ? new Font(read, Pt(retro ? 12f : 13f)) : new Font("Segoe UI", Pt(13f));
    }

    // A look's text font (heading: its heading font), whichever look the window has now: for the font dropdown
    static readonly Dictionary<string, Font> lookFonts = new Dictionary<string, Font>();
    public static Font LookFont(string look, bool heading)
    {
        string k = look + (heading ? ":h" : "");
        Font f;
        if (lookFonts.TryGetValue(k, out f)) return f;
        FontFamily fam = look == "retro"
            ? (heading ? Bundled("Doto-Black.ttf", "Doto Black") : Bundled("DepartureMono-Regular.ttf", "Departure Mono"))
            : (heading ? Bundled("SpaceGrotesk-Medium.ttf", "Space Grotesk Medium") : Bundled("AtkinsonHyperlegibleNext-Regular.ttf", "Atkinson Hyperlegible Next"));
        float size = heading ? (look == "retro" ? 16f : 12f) : look == "retro" ? 9.5f : 10.5f;
        size = Pt(size);
        f = fam != null ? new Font(fam, size) : new Font("Segoe UI", size);
        return lookFonts[k] = f;
    }

    // A bundled font file, for this window only: GDI+ gets it from a private collection, and GDI (which
    // draws WinForms text) from a private registration, so both find it by name
    static readonly PrivateFontCollection bundled = new PrivateFontCollection();
    [System.Runtime.InteropServices.DllImport("gdi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int AddFontResourceEx(string file, uint flags, IntPtr reserved);
    static readonly Dictionary<string, FontFamily> loaded = new Dictionary<string, FontFamily>();
    static FontFamily Bundled(string file, string family)
    {
        FontFamily had;
        if (loaded.TryGetValue(file, out had)) return had;   // (each file is added once; switching looks asks again)
        return loaded[file] = Load(file, family);
    }
    static FontFamily Load(string file, string family)
    {
        try
        {
            string path = Files.ResFile(Path.Combine("Fonts", file));
            if (!File.Exists(path)) return null;
            int before = bundled.Families.Length;
            bundled.AddFontFile(path);
            if (bundled.Families.Length == before || AddFontResourceEx(path, 0x10, IntPtr.Zero) == 0) return null;   // FR_PRIVATE
            foreach (var f in bundled.Families) if (f.Name == family) return f;
            return null;
        }
        catch { return null; }
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

    // A dark title bar (Windows 10 2004 and later use 20, earlier builds 19; older Windows ignores both)
    public static void DarkTitle(Form f)
    {
        f.HandleCreated += delegate
        {
            int on = 1;
            try { if (DwmSetWindowAttribute(f.Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(f.Handle, 19, ref on, 4); } catch { }
        };
    }
    // Hidden from the screen (DWM cloak, Windows 8 and later) while still laid out and drawn: the settings window stays
    // cloaked until everything in it has been drawn once, so it never shows white boxes where its parts are still due
    public static void Cloak(Form f, bool on)
    {
        int v = on ? 1 : 0;
        try { DwmSetWindowAttribute(f.Handle, 13, ref v, 4); } catch { }
    }
    // Dark scroll bars on a scrolling panel
    // The pointing hand from the user's own cursor scheme (WinForms' Cursors.Hand is a built-in copy that ignores it)
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr LoadCursor(IntPtr instance, IntPtr name);
    static Cursor hand;
    public static Cursor Hand
    {
        get
        {
            if (hand == null)
            {
                IntPtr h = IntPtr.Zero;
                try { h = LoadCursor(IntPtr.Zero, (IntPtr)32649); } catch { }   // IDC_HAND
                hand = h != IntPtr.Zero ? new Cursor(h) : Cursors.Hand;
            }
            return hand;
        }
    }
    public static void DarkScrollBars(Control c)
    {
        c.HandleCreated += delegate { try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); } catch { } };
    }

    public static GraphicsPath Round(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        int d = Math.Max(1, radius * 2);
        if (d > r.Height) d = r.Height;
        if (d > r.Width) d = r.Width;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void Smooth(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    }

    public static Color Parse(string hex)
    {
        hex = (hex ?? "").Trim().TrimStart('#');
        int v;
        if (hex.Length == 6 && int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out v))
            return Color.FromArgb((v >> 16) & 255, (v >> 8) & 255, v & 255);
        return Color.Gray;
    }
}

// A control drawn by hand, without flicker
// The settings window's search: a word found in a text is marked as a highlighter would, yellow with dark letters
static class Marks
{
    public static readonly Color Back = Color.FromArgb(255, 204, 77);
    public static readonly Color Fore = Color.FromArgb(20, 22, 26);   // 11:1 on Back

    public static bool Has(string text, string q)
    {
        return !string.IsNullOrEmpty(text) && !string.IsNullOrEmpty(q) && text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    // Marks every q in text, drawn into box with flags as the text itself was: a yellow box under each, the text
    // inside it drawn again in dark letters. The text's own drawing is left as it is everywhere else.
    public static void Draw(Graphics g, string text, string q, Font font, Rectangle box, TextFormatFlags flags)
    {
        if (!Has(text, q) || box.Width <= 0 || box.Height <= 0) return;
        try
        {
            foreach (Rectangle r in Spans(text, q, font, box, flags))
            {
                var r2 = Rectangle.Intersect(r, box);
                if (r2.Width <= 0 || r2.Height <= 0) continue;
                // (each within what's being painted, set afresh for each: narrowed to one, the next would be cut away)
                var state = g.Save();
                try
                {
                    g.SetClip(r2, CombineMode.Intersect);
                    using (var b = new SolidBrush(Back)) g.FillRectangle(b, r2);
                    // (TextRenderer ignores the clip unless told to keep it)
                    TextRenderer.DrawText(g, text, font, box, Fore, flags | TextFormatFlags.PreserveGraphicsClipping);
                }
                finally { g.Restore(state); }
            }
        }
        catch { }
    }

    // Where each q is, laid out as DrawText lays out text (near enough: the box is a little wider than the word)
    static List<Rectangle> Spans(string text, string q, Font font, Rectangle box, TextFormatFlags flags)
    {
        var spans = new List<Rectangle>();
        const TextFormatFlags plain = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        // MeasureText adds DrawText's margin to every width it gives, NoPadding or not: x is margin + x, xx is margin +
        // 2x, so the margin is 2(x) - (xx). A piece of text's own width is what's left once it's taken off.
        int margin = Math.Max(0, 2 * TextRenderer.MeasureText("x", font, Size.Empty, plain).Width - TextRenderer.MeasureText("xx", font, Size.Empty, plain).Width);
        Func<int, int, int> wide = (from, to) => to <= from ? 0 : Math.Max(0, TextRenderer.MeasureText(text.Substring(from, to - from), font, Size.Empty, plain).Width - margin);
        int pad = (flags & TextFormatFlags.NoPadding) != 0 ? 0 : margin / 2;   // (where DrawText starts the text)
        int lineH = TextRenderer.MeasureText("Ag", font, Size.Empty, plain).Height;
        int room = box.Width - 2 * pad;
        // the lines: words go on a line while they fit
        var lines = new List<int[]>();   // start, end
        bool wrap = (flags & TextFormatFlags.WordBreak) != 0 && (flags & TextFormatFlags.SingleLine) == 0 && box.Height >= 2 * lineH;
        if (!wrap) lines.Add(new[] { 0, text.Length });
        else
        {
            int start = 0;
            while (start < text.Length)
            {
                int end = start, i = start;
                while (i < text.Length && text[i] != '\n')
                {
                    int j = i;
                    while (j < text.Length && text[j] == ' ') j++;
                    while (j < text.Length && text[j] != ' ' && text[j] != '\n') j++;
                    if (end > start && wide(start, j) > room) break;
                    end = i = j;
                }
                if (end == start) end = i;   // one word wider than the line: it is cut, not moved down
                lines.Add(new[] { start, end });
                start = end;
                while (start < text.Length && text[start] == ' ') start++;
                if (start < text.Length && text[start] == '\n') start++;
            }
        }
        int top = (flags & TextFormatFlags.VerticalCenter) != 0 ? box.Y + (box.Height - lines.Count * lineH) / 2
                : (flags & TextFormatFlags.Bottom) != 0 ? box.Bottom - lines.Count * lineH : box.Y;
        for (int a = text.IndexOf(q, StringComparison.OrdinalIgnoreCase); a >= 0; a = text.IndexOf(q, a + q.Length, StringComparison.OrdinalIgnoreCase))
        {
            int b = a + q.Length;
            for (int n = 0; n < lines.Count; n++)
            {
                int ls = lines[n][0], le = lines[n][1];
                if (b <= ls || a >= le) continue;
                int x = box.X + pad;
                if ((flags & TextFormatFlags.HorizontalCenter) != 0) x = box.X + (box.Width - wide(ls, le)) / 2;
                else if ((flags & TextFormatFlags.Right) != 0) x = box.Right - pad - wide(ls, le);
                int x1 = x + wide(ls, Math.Max(a, ls)), x2 = x + wide(ls, Math.Min(b, le));
                spans.Add(new Rectangle(x1 - 1, top + n * lineH, x2 - x1 + 2, lineH));
            }
        }
        return spans;
    }

    // The flags a Label draws its text with (WinForms' own, for TextBoxControl wrapping)
    public static TextFormatFlags LabelFlags(Label l)
    {
        var f = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl;
        if (!l.UseMnemonic) f |= TextFormatFlags.NoPrefix;
        if (l.AutoEllipsis) f |= TextFormatFlags.EndEllipsis;
        switch (l.TextAlign)
        {
            case ContentAlignment.TopCenter: f |= TextFormatFlags.HorizontalCenter; break;
            case ContentAlignment.TopRight: f |= TextFormatFlags.Right; break;
            case ContentAlignment.MiddleLeft: f |= TextFormatFlags.VerticalCenter; break;
            case ContentAlignment.MiddleCenter: f |= TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter; break;
            case ContentAlignment.MiddleRight: f |= TextFormatFlags.VerticalCenter | TextFormatFlags.Right; break;
            case ContentAlignment.BottomLeft: f |= TextFormatFlags.Bottom; break;
            case ContentAlignment.BottomCenter: f |= TextFormatFlags.Bottom | TextFormatFlags.HorizontalCenter; break;
            case ContentAlignment.BottomRight: f |= TextFormatFlags.Bottom | TextFormatFlags.Right; break;
        }
        return f;
    }
    // A Label's Paint: marks what's searched for in it (Mark(label, q))
    public static void Mark(Label l, Func<string> q)
    {
        l.Paint += (s, e) =>
        {
            var box = new Rectangle(l.Padding.Left, l.Padding.Top, l.ClientSize.Width - l.Padding.Horizontal, l.ClientSize.Height - l.Padding.Vertical);
            Draw(e.Graphics, l.Text, q(), l.Font, box, LabelFlags(l));
        };
    }
}

class Drawn : Control
{
    protected bool hot;
    public Drawn()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        ForeColor = Theme.Text;
        Cursor = Theme.Hand;
    }
    protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Theme.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }

    // ---- what a screen reader is told (DrawnAccess): each kind says what it is and what state it's in, and its
    // default action is a click. A control drawn in parts (the monitor map, a choice bar) lists them as children.
    protected override AccessibleObject CreateAccessibilityInstance() { return new DrawnAccess(this); }
    protected internal virtual AccessibleRole DefaultRole { get { return AccessibleRole.PushButton; } }
    protected internal virtual AccessibleStates AccessStates() { return AccessibleStates.None; }
    protected internal virtual string AccessValue() { return null; }
    protected internal virtual string AccessAction() { return "Press"; }
    protected internal virtual void AccessPress() { OnClick(EventArgs.Empty); }
    // (its state changed: said again)
    public void AccessChanged() { if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.StateChange, -1); }
    protected internal virtual int PartCount() { return 0; }
    protected internal virtual Rectangle PartBounds(int i) { return Rectangle.Empty; }
    protected internal virtual string PartName(int i) { return null; }
    protected internal virtual AccessibleRole PartRole { get { return AccessibleRole.RadioButton; } }
    protected internal virtual AccessibleStates PartStates(int i) { return AccessibleStates.None; }
    protected internal virtual void PartPress(int i) { }
}

class DrawnAccess : Control.ControlAccessibleObject
{
    readonly Drawn d;
    public DrawnAccess(Drawn d) : base(d) { this.d = d; }
    public override string Name { get { return d.AccessibleName ?? (d.Text ?? "").Replace("&&", "&"); } }
    public override AccessibleRole Role { get { return d.AccessibleRole != AccessibleRole.Default ? d.AccessibleRole : d.DefaultRole; } }
    public override AccessibleStates State
    {
        get
        {
            var s = base.State | d.AccessStates();
            if (!d.Enabled) s |= AccessibleStates.Unavailable;
            return s;
        }
    }
    public override string Value { get { return d.AccessValue() ?? base.Value; } set { } }
    public override string DefaultAction { get { return d.Enabled ? d.AccessAction() : null; } }
    // (later, on its own thread, and only if it's still there and can be used)
    public override void DoDefaultAction()
    {
        if (d.IsDisposed || !d.IsHandleCreated) return;
        try { d.BeginInvoke((MethodInvoker)delegate { if (!d.IsDisposed && d.Enabled && d.Visible) d.AccessPress(); }); }
        catch (InvalidOperationException) { }   // (gone meanwhile)
    }
    public override int GetChildCount() { return d.PartCount() > 0 ? d.PartCount() : base.GetChildCount(); }
    public override AccessibleObject GetChild(int index) { return d.PartCount() > 0 ? (index >= 0 && index < d.PartCount() ? new PartAccess(d, this, index) : null) : base.GetChild(index); }
    public override AccessibleObject HitTest(int x, int y)
    {
        if (d.IsDisposed || !d.IsHandleCreated) return null;
        var p = d.PointToClient(new Point(x, y));
        for (int i = 0; i < d.PartCount(); i++) if (d.PartBounds(i).Contains(p)) return new PartAccess(d, this, i);
        return base.HitTest(x, y);
    }
}

// One part of a drawn control (a monitor on the map, one choice of a bar)
class PartAccess : AccessibleObject
{
    readonly Drawn d; readonly AccessibleObject parent; readonly int i;
    public PartAccess(Drawn d, AccessibleObject parent, int i) { this.d = d; this.parent = parent; this.i = i; }
    public override string Name { get { return i < d.PartCount() ? d.PartName(i) : null; } }
    public override AccessibleRole Role { get { return d.PartRole; } }
    public override AccessibleObject Parent { get { return parent; } }
    public override Rectangle Bounds { get { return d.IsDisposed || !d.IsHandleCreated || i >= d.PartCount() ? Rectangle.Empty : d.RectangleToScreen(d.PartBounds(i)); } }
    // (a picture's parts, as in the header, can't be picked)
    public override AccessibleStates State { get { return (d.PartRole == AccessibleRole.Graphic ? AccessibleStates.ReadOnly : AccessibleStates.Focusable | AccessibleStates.Selectable) | d.PartStates(i); } }
    public override string DefaultAction { get { return d.PartRole == AccessibleRole.Graphic ? null : "Press"; } }
    public override void DoDefaultAction()
    {
        if (d.IsDisposed || !d.IsHandleCreated) return;
        try { d.BeginInvoke((MethodInvoker)delegate { if (!d.IsDisposed && d.Enabled && d.Visible && i < d.PartCount()) d.PartPress(i); }); }
        catch (InvalidOperationException) { }   // (gone meanwhile)
    }
    public override AccessibleObject Navigate(AccessibleNavigation n)
    {
        int c = d.PartCount();
        if ((n == AccessibleNavigation.Next || n == AccessibleNavigation.Right || n == AccessibleNavigation.Down) && i + 1 < c) return new PartAccess(d, parent, i + 1);
        if ((n == AccessibleNavigation.Previous || n == AccessibleNavigation.Left || n == AccessibleNavigation.Up) && i > 0) return new PartAccess(d, parent, i - 1);
        return null;
    }
}

// ---- the window's own title bar: a strip along the top you can drag, with minimize, maximize and close ----

static class Chrome
{
    public const int WM_NCHITTEST = 0x84, HTTRANSPARENT = -1;
    public static int CaptionH { get { return Theme.Px(32); } }
    // the icon font Windows draws its own caption buttons with (Windows 11; Windows 10 has the older one)
    static string glyphFont;
    public static string GlyphFont
    {
        get
        {
            if (glyphFont == null)
            {
                glyphFont = "Segoe MDL2 Assets";
                using (var fonts = new InstalledFontCollection())
                    foreach (var f in fonts.Families) if (f.Name == "Segoe Fluent Icons") { glyphFont = f.Name; break; }
            }
            return glyphFont;
        }
    }
}

// The strip: clicks on it fall through to the window, which treats them as its title bar (drag, double-click to
// maximize, right-click for the window menu, snapping to the screen's edges)
class CaptionStrip : Panel
{
    public CaptionStrip() { Height = Chrome.CaptionH; DoubleBuffered = true; BackColor = Theme.Back; }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Chrome.WM_NCHITTEST) { m.Result = (IntPtr)Chrome.HTTRANSPARENT; return; }
        base.WndProc(ref m);
    }
}

// A panel, or a label, whose top strip is part of the title bar (the sidebar runs up to the top edge)
class TopPanel : Panel
{
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Chrome.WM_NCHITTEST)
        {
            var p = PointToClient(new Point((short)((long)m.LParam & 0xFFFF), (short)(((long)m.LParam >> 16) & 0xFFFF)));
            if (p.Y < Chrome.CaptionH - Top) { m.Result = (IntPtr)Chrome.HTTRANSPARENT; return; }
        }
        base.WndProc(ref m);
    }
}
class TopLabel : Label
{
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Chrome.WM_NCHITTEST) { m.Result = (IntPtr)Chrome.HTTRANSPARENT; return; }
        base.WndProc(ref m);
    }
}

// The sidebar's "Loopscape", drawn moving (Options > Window > Logo). It arrives as pixel rain: pixels fall and pile
// up into the letters, which then turn into the chosen look (once, when the window opens). Wallpaper ink fills the letters with the
// playing wallpaper's colors, left to right as they are on screen, drifting slowly. Sky window shows a small sky
// through them that follows the clock: dawn, day, dusk and night, clouds by day and stars by night. Still is plain
// text. It moves only while the window is in front (30 frames a second, this small box only); otherwise it holds
// still. Clicks and drags go through to the window, as on the title bar.
class AnimatedLogo : Control
{
    string mode = "still";
    public Func<string> StillPath;   // the playing wallpaper's picture, for Wallpaper ink
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 33 };
    readonly Stopwatch clock = Stopwatch.StartNew();
    GraphicsPath path;
    Bitmap scene;
    Color[] ink;
    string inkFor;
    int ticks;
    Form form;

    public AnimatedLogo()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Text = "Loopscape";
        AccessibleName = "Loopscape";
        AccessibleRole = AccessibleRole.StaticText;
        TabStop = false;
        timer.Tick += delegate
        {
            if (++ticks % 90 == 1) RefreshInk();   // the wallpaper may have changed (every 3 seconds)
            Invalidate();
        };
    }

    public string Mode
    {
        get { return mode; }
        set { mode = value == "ink" || value == "sky" ? value : "still"; inkFor = null; retries = 0; StartIntro(); RefreshInk(); Run(); }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (form == null)   // (attached once, even if the handle is made again)
        {
            form = FindForm();
            if (form != null) { form.Activated += OnActivated; form.Deactivate += OnDeactivate; active = Form.ActiveForm == form; form.Resize += OnFormChanged; form.VisibleChanged += OnFormChanged; }
        }
        RefreshInk();
        Run();
    }
    void OnFormChanged(object sender, EventArgs e) { Run(); }
    // Windows' own word for "in front" (Form.ActiveForm asks which window has the foreground, and a window that
    // opened behind another and is clicked later is never activated again, so it would never start moving)
    bool active;
    void OnActivated(object sender, EventArgs e) { active = true; Run(); }
    void OnDeactivate(object sender, EventArgs e) { active = false; Run(); }

    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); Run(); }

    void Run()
    {
        // the rain plays as soon as the window shows; the look keeps moving only while the window is in front
        bool shown = form != null && form.Visible && form.WindowState != FormWindowState.Minimized && Visible;
        bool go = shown && (introOn || (mode != "still" && active));
        if (timer.Enabled != go) timer.Enabled = go;
        // the clock stops with the animation, so coming back carries on where it left off
        if (go) { clock.Start(); if (introOn) intro.Start(); } else { clock.Stop(); intro.Stop(); }
        Invalidate();
    }

    protected override void OnFontChanged(EventArgs e) { DropPath(); base.OnFontChanged(e); }
    protected override void OnSizeChanged(EventArgs e) { DropPath(); base.OnSizeChanged(e); }
    void DropPath()
    {
        if (path != null) { path.Dispose(); path = null; }
        if (scene != null) { scene.Dispose(); scene = null; }
        drops = null;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Chrome.WM_NCHITTEST) { m.Result = (IntPtr)Chrome.HTTRANSPARENT; return; }
        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
            StopRetry();
            if (form != null) { form.Activated -= OnActivated; form.Deactivate -= OnDeactivate; form.Resize -= OnFormChanged; form.VisibleChanged -= OnFormChanged; }
            DropPath();
        }
        base.Dispose(disposing);
    }

    // The word as a shape, its cap tops Px(10) down from the top
    // (the font's points are for this monitor's scale already, Theme.Pt: the main monitor's turns them into pixels)
    GraphicsPath Letters()
    {
        if (path != null) return path;
        var f = Font ?? Theme.Logo;
        path = new GraphicsPath();
        path.AddString(Text, f.FontFamily, (int)f.Style, f.SizeInPoints * Theme.SystemScale * 96f / 72f, PointF.Empty, StringFormat.GenericTypographic);
        var b = path.GetBounds();
        using (var m = new Matrix()) { m.Translate(Theme.Px(1) - b.Left, Theme.Px(10) - b.Top); path.Transform(m); }
        return path;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var p = Letters();
        float t = (float)clock.Elapsed.TotalSeconds;
        if (introOn && timer.Enabled)
        {
            float u = (float)intro.Elapsed.TotalSeconds;
            if (u < IntroEnd) { PaintRain(g, p, u, t); return; }
            introOn = false; intro.Stop(); Run();
            RefreshInk();   // (the timer may have stopped: a picture still loading gets its retry now)
        }
        // (not showing yet: the rain waits, and the letters show as they'll end up)
        PaintLook(g, p, t);
    }

    void PaintLook(Graphics g, GraphicsPath p, float t)
    {
        if (mode == "ink" && ink != null) PaintInk(g, p, t);
        else if (mode == "sky") PaintSky(g, p, t);
        else using (var b = new SolidBrush(Theme.Text)) g.FillPath(b, p);
    }

    // ---- pixel rain ----

    const float IntroEnd = 3.3f;
    readonly Stopwatch intro = new Stopwatch();
    bool introOn;
    List<float[]> drops;   // each: x, y where it lands, when it starts to fall, the height it falls from
    float dropSize;

    // The rain plays once, as the window first opens: not when the sidebar is expanded later (a new logo) or the look
    // changes. Opened with the sidebar narrow, there's no logo then, so none at all.
    public static bool Opened;
    void StartIntro() { if (Opened) return; introOn = true; intro.Reset(); }
    // From the start again (the window shows only once it is drawn: the rain starts as it comes on screen)
    public void Replay() { StartIntro(); Opened = true; Run(); }

    List<float[]> Drops(GraphicsPath p)
    {
        if (drops != null) return drops;
        drops = new List<float[]>();
        var b = p.GetBounds();
        float step = Theme.Px(Theme.WindowFont == "retro" ? 2.4f : 3f);
        dropSize = step * 0.85f;
        var rnd = new Random(5);
        for (float y = b.Top + step / 2; y < b.Bottom; y += step)
            for (float x = b.Left + step / 2; x < b.Right; x += step)
                if (p.IsVisible(x, y))
                    drops.Add(new[] { x, y, (x - b.Left) / Math.Max(1, b.Width) * 1.3f + (float)rnd.NextDouble() * 0.6f, -Theme.Px(6) - (float)rnd.NextDouble() * Theme.Px(40) });
        return drops;
    }

    // Pixels fall (left to right, a little at random), land, and then the letters fade in under them
    void PaintRain(Graphics g, GraphicsPath p, float u, float t)
    {
        var list = Drops(p);
        float into = Smooth(2.5f, 3.2f, u);
        int a = (int)(255 * (1 - into));
        if (into > 0)
        {
            // the look comes up from the sidebar color, so it doesn't pop into the gaps between the pixels
            PaintLook(g, p, t);
            if (a > 0)
                using (var veil = new SolidBrush(Color.FromArgb(a, BackColor)))
                using (var edge = new Pen(veil.Color, 2f)) { g.FillPath(veil, p); g.DrawPath(edge, p); }   // (the sky's edge line too)
        }
        if (a <= 0) return;
        g.SmoothingMode = SmoothingMode.None;
        using (var falling = new SolidBrush(Color.FromArgb(a * 95 / 100, 140, 175, 255)))
        using (var landed = new SolidBrush(Color.FromArgb(a, Theme.Text)))
            foreach (var d in list)
            {
                float k = Math.Max(0, Math.Min(1, (u - d[2]) / 0.8f));
                if (k <= 0) continue;
                float y = d[3] + (d[1] - d[3]) * k * k;
                g.FillRectangle(k < 1 ? falling : landed, d[0] - dropSize / 2, y - dropSize / 2, dropSize, dropSize);
            }
        g.SmoothingMode = SmoothingMode.AntiAlias;
    }

    // ---- Wallpaper ink ----

    void RefreshInk()
    {
        if (mode != "ink" || StillPath == null) return;
        string still = null;
        try { still = StillPath(); } catch { }
        if (still == null) { ink = null; inkFor = null; return; }
        string key = still;
        try { key = still + "|" + File.GetLastWriteTimeUtc(still).Ticks; } catch { }   // (a picture made again under the same name)
        if (key == inkFor && ink != null) return;
        if (key != tried) { tried = key; retries = 0; }
        var img = Thumbs.Get(still) as Bitmap;   // (null while it loads: asked again on the next check)
        if (img == null) { if (!timer.Enabled) BeginRetry(); return; }
        ink = Sample(img);
        inkFor = key;
        retries = 0;
        Invalidate();
    }
    // The window isn't in front, so no ticks: look again once the picture has had time to load. One retry at a
    // time, and only a few (a picture that can't be read stays plain until the next change).
    System.Windows.Forms.Timer retry;
    int retries;
    string tried;
    void BeginRetry()
    {
        if (retry != null || retries >= 8) return;
        retries++;
        retry = new System.Windows.Forms.Timer { Interval = 700 };
        retry.Tick += delegate { StopRetry(); if (!IsDisposed) RefreshInk(); };
        retry.Start();
    }
    void StopRetry() { if (retry != null) { retry.Dispose(); retry = null; } }

    // Five colors across the picture, left to right, lifted to read on the dark sidebar
    static Color[] Sample(Bitmap img)
    {
        const int n = 5;
        var cols = new Color[n];
        try
        {
            for (int i = 0; i < n; i++)
            {
                int r = 0, gr = 0, b = 0, k = 0;
                for (int sx = 0; sx < 4; sx++)
                    for (int sy = 0; sy < 6; sy++)
                    {
                        var c = img.GetPixel(Math.Min(img.Width - 1, (i * 4 + sx) * img.Width / (n * 4) + 1), Math.Min(img.Height - 1, (sy * 2 + 1) * img.Height / 12));
                        r += c.R; gr += c.G; b += c.B; k++;
                    }
                cols[i] = Lift(Color.FromArgb(r / k, gr / k, b / k));
            }
        }
        catch { return null; }
        return cols;
    }
    static Color Lift(Color c)
    {
        return Theme.FromHsl(c.GetHue(), Math.Min(1f, c.GetSaturation() * 1.3f), Math.Max(0.6f, Math.Min(0.85f, c.GetBrightness() * 1.15f)));
    }

    void PaintInk(Graphics g, GraphicsPath p, float t)
    {
        var b = p.GetBounds();
        float span = Math.Max(1, b.Width * 2), off = (t * Theme.Px(14)) % span;
        // there and back again (c0..c4..c0), so the tiles meet without a seam
        var list = new List<Color>(ink);
        for (int i = ink.Length - 2; i >= 0; i--) list.Add(ink[i]);
        var pos = new float[list.Count];
        for (int i = 0; i < pos.Length; i++) pos[i] = i / (float)(pos.Length - 1);
        using (var br = new LinearGradientBrush(new PointF(b.Left - off, 0), new PointF(b.Left - off + span, 0), ink[0], ink[0]))
        {
            br.InterpolationColors = new ColorBlend { Colors = list.ToArray(), Positions = pos };
            br.WrapMode = WrapMode.Tile;
            g.FillPath(br, p);
        }
    }

    // ---- Sky window ----

    static readonly Color NightTop = Color.FromArgb(52, 70, 150), NightLow = Color.FromArgb(92, 112, 190);
    static readonly Color DayTop = Color.FromArgb(79, 157, 255), DayLow = Color.FromArgb(207, 232, 255);
    static readonly Color GlowTop = Color.FromArgb(122, 74, 160), GlowLow = Color.FromArgb(255, 170, 120);
    static Color Mix(Color a, Color b, float k)
    {
        k = Math.Max(0, Math.Min(1, k));
        return Color.FromArgb((int)(a.R + (b.R - a.R) * k), (int)(a.G + (b.G - a.G) * k), (int)(a.B + (b.B - a.B) * k));
    }
    static float Smooth(float a, float b, float x) { float k = Math.Max(0, Math.Min(1, (x - a) / (b - a))); return k * k * (3 - 2 * k); }

    void PaintSky(Graphics g, GraphicsPath p, float t)
    {
        var now = DateTime.Now;
        float h = (float)now.TimeOfDay.TotalHours;
        // sunrise and sunset through the year (northern mid-latitudes, near enough for a sky in a logo)
        float season = (float)Math.Cos(2 * Math.PI * (now.DayOfYear - 172) / 365.0);
        float rise = 6.5f - season, set = 18.5f + 1.5f * season;
        float day = Smooth(rise - 0.5f, rise + 0.75f, h) * (1 - Smooth(set - 0.75f, set + 0.5f, h));
        float glow = Math.Max(Math.Max(0, 1 - Math.Abs(h - rise)), Math.Max(0, 1 - Math.Abs(h - set)));
        var b = p.GetBounds();
        if (scene == null || scene.Width != Width || scene.Height != Height) { if (scene != null) scene.Dispose(); scene = new Bitmap(Math.Max(1, Width), Math.Max(1, Height)); }
        using (var s = Graphics.FromImage(scene))
        {
            s.SmoothingMode = SmoothingMode.AntiAlias;
            var top = Mix(Mix(NightTop, DayTop, day), GlowTop, glow * 0.5f);
            var low = Mix(Mix(NightLow, DayLow, day), GlowLow, glow * 0.8f);
            using (var sky = new LinearGradientBrush(new RectangleF(0, b.Top - 1, 1, b.Height + 2), top, low, 90f))
                s.FillRectangle(sky, 0, 0, Width, Height);
            // stars, twinkling
            float night = 1 - day;
            if (night > 0.05f)
            {
                var rnd = new Random(7);
                for (int i = 0; i < 28; i++)
                {
                    float x = b.Left + (float)rnd.NextDouble() * b.Width, y = b.Top + (float)rnd.NextDouble() * b.Height;
                    int a = (int)(255 * night * (0.55f + 0.45f * Math.Sin(t * 2 + i)));
                    using (var br = new SolidBrush(Color.FromArgb(Math.Max(0, a), 255, 255, 255))) s.FillRectangle(br, x, y, Theme.Px(1.4f), Theme.Px(1.4f));
                }
            }
            // the sun across the day, the moon across the night
            bool up = h > rise && h < set;
            float f = up ? (h - rise) / (set - rise) : ((h - set + 24) % 24) / (24 - (set - rise));
            float bx = b.Left + b.Width * (0.05f + 0.9f * f), by = b.Top + b.Height * (0.75f - 0.6f * (float)Math.Sin(Math.PI * f));
            float r = Theme.Px(5);
            using (var br = new SolidBrush(up ? Color.FromArgb(255, 226, 122) : Color.FromArgb(244, 241, 220))) s.FillEllipse(br, bx - r, by - r, 2 * r, 2 * r);
            // clouds drifting by, fainter at night
            using (var br = new SolidBrush(Color.FromArgb((int)(235 * (0.3f + 0.7f * day)), 255, 255, 255)))
                for (int n = 0; n < 3; n++)
                {
                    float cx = b.Left - Theme.Px(30) + ((n * Theme.Px(61) + t * Theme.Px(10)) % (b.Width + Theme.Px(60)));
                    float cy = b.Top + b.Height * (0.2f + n * 0.25f);
                    float u = Theme.Px(1);
                    s.FillEllipse(br, cx - 6 * u, cy - 6 * u, 12 * u, 12 * u);
                    s.FillEllipse(br, cx, cy - 10 * u, 14 * u, 14 * u);
                    s.FillEllipse(br, cx + 9 * u, cy - 5 * u, 11 * u, 11 * u);
                }
        }
        using (var tex = new TextureBrush(scene)) g.FillPath(tex, p);
        // a faint edge, so the letters stay readable against a dark night sky
        using (var pen = new Pen(Color.FromArgb(80, 255, 255, 255), 1f)) g.DrawPath(pen, p);
    }
}

// Minimize, maximize/restore and close, drawn as Windows 11 draws them: a glyph, a light fill on hover, red for close
class CaptionButton : Drawn
{
    public enum Kind { Minimize, Maximize, Close }
    readonly Kind kind;
    bool down;
    public CaptionButton(Kind k)
    {
        kind = k;
        Size = new Size(Theme.Px(46), Chrome.CaptionH);
        Cursor = Cursors.Default;
        TabStop = false;   // as Windows' own: Alt+Space has them for the keyboard
        AccessibleRole = AccessibleRole.PushButton;
        AccessibleName = k == Kind.Minimize ? "Minimize" : k == Kind.Close ? "Close" : "Maximize";
    }
    Form Owner { get { return FindForm(); } }
    // the window's top edge runs over the buttons too, so the corner above close still resizes
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Chrome.WM_NCHITTEST && Owner != null && Owner.WindowState != FormWindowState.Maximized
            && PointToClient(new Point((short)((long)m.LParam & 0xFFFF), (short)(((long)m.LParam >> 16) & 0xFFFF))).Y < Theme.Px(6))
        { m.Result = (IntPtr)Chrome.HTTRANSPARENT; return; }
        base.WndProc(ref m);
    }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        bool was = down;
        down = false;
        Invalidate();
        base.OnMouseUp(e);
        // only a release over the button counts (moving off it first cancels, as Windows' own do)
        if (was && e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location)) Act();
    }
    protected override void OnMouseCaptureChanged(EventArgs e) { if (!Capture && down) { down = false; Invalidate(); } base.OnMouseCaptureChanged(e); }
    void Act()
    {
        var f = Owner;
        if (f == null) return;
        if (kind == Kind.Minimize) f.WindowState = FormWindowState.Minimized;
        else if (kind == Kind.Maximize) f.WindowState = f.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        else f.Close();
    }
    protected override AccessibleObject CreateAccessibilityInstance() { return new Access(this); }
    class Access : ControlAccessibleObject
    {
        readonly CaptionButton b;
        public Access(CaptionButton b) : base(b) { this.b = b; }
        public override string Name
        {
            get
            {
                var f = b.Owner;
                return b.kind == Kind.Maximize && f != null && f.WindowState == FormWindowState.Maximized ? "Restore" : b.AccessibleName;
            }
        }
        public override string DefaultAction { get { return "Press"; } }
        public override void DoDefaultAction() { b.BeginInvoke((MethodInvoker)b.Act); }
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var f = Owner;
        bool active = f != null && Form.ActiveForm == f;
        bool close = kind == Kind.Close;
        if (hot || down)
        {
            Color fill = close ? (down ? Color.FromArgb(148, 30, 22) : Color.FromArgb(196, 43, 28))
                               : Color.FromArgb(down ? 14 : 22, 255, 255, 255);
            using (var b = new SolidBrush(fill)) g.FillRectangle(b, ClientRectangle);
        }
        string glyph = kind == Kind.Minimize ? "" : close ? ""
                     : f != null && f.WindowState == FormWindowState.Maximized ? "" : "";
        Color c = close && (hot || down) ? Color.White : active ? Theme.Text : Theme.Faint;
        using (var font = new Font(Chrome.GlyphFont, 7.5f))
            TextRenderer.DrawText(g, glyph, font, ClientRectangle, c, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

// A rounded button: Text, and Primary for the accent color (Danger: red, for a delete)
class FlatButton : Drawn
{
    public bool Primary, Danger;
    public bool OnCard;   // on a card (the card's own color): a lighter grey, so it still shows as a button
    public bool OnLight;  // on the header's lit card: the card's own color there, a step lighter
    public Color Tint;      // a color of its own while the accent fades to another (NowPlaying.cs)
    public Color Painted { get; private set; }   // the accent it was last drawn in
    static readonly Color Red = Color.FromArgb(196, 43, 28), RedHot = Color.FromArgb(214, 58, 42);   // white on them: 5.6:1, 4.8:1
    public string Mark;   // a search: marked in its name (Marks)
    public FlatButton(string text)
    {
        Text = text;
        Font = Theme.Body;
        TabStop = true;
        var size = TextRenderer.MeasureText(text, Font);
        Size = new Size(size.Width + Theme.Px(28), Theme.Px(32));
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        // (on a question's card, which is the Hover grey itself: a step lighter, or it would vanish into it)
        Color grey = Parent != null && Parent.BackColor.ToArgb() == Theme.Hover.ToArgb() ? ControlPaint.Light(Theme.Hover, 0.3f) : Theme.Hover;
        Color accent = Painted = Tint.IsEmpty ? Theme.Accent : Tint;
        Color fill = !Enabled ? Color.FromArgb(32, 34, 40) : Danger ? (hot ? RedHot : Red)
                   : Primary ? (hot ? ControlPaint.Light(accent, 0.15f) : accent)
                   : OnLight ? Color.FromArgb(hot ? 58 : 34, 255, 255, 255)
                   : OnCard ? (hot ? ControlPaint.Light(grey, 0.25f) : grey)
                   : hot ? Theme.Hover : Theme.Card;
        using (var p = Theme.Round(r, Theme.Px(6)))
        using (var b = new SolidBrush(fill)) g.FillPath(b, p);
        // focus: a ring that shows on a blue button as well as a grey one
        if (Focused && ShowFocusCues)
            using (var p = Theme.Round(new Rectangle(Theme.Px(2), Theme.Px(2), Width - 1 - Theme.Px(4), Height - 1 - Theme.Px(4)), Theme.Px(4)))
            using (var pen = new Pen(Danger ? Color.White : Primary ? Theme.OnAccent : Theme.Accent, Theme.Px(1.5f))) g.DrawPath(pen, p);
        TextRenderer.DrawText(g, Text, Font, r, Enabled ? (Danger ? Color.White : Primary ? Theme.OnAccent : Theme.Text) : Theme.Faint,
                              TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        Marks.Draw(g, Text, Mark, Font, r, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override bool IsInputKey(Keys k) { return k == Keys.Enter || k == Keys.Space || base.IsInputKey(k); }
    protected override void OnKeyUp(KeyEventArgs e) { if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) OnClick(EventArgs.Empty); base.OnKeyUp(e); }
}

// An on/off switch
class Switch : Drawn
{
    bool on;
    public event EventHandler Toggled;
    public Switch() { Size = new Size(Theme.Px(44), Theme.Px(24)); TabStop = true; AccessibleRole = AccessibleRole.CheckButton; }
    public bool On { get { return on; } set { if (on == value) return; on = value; Invalidate(); AccessibilityNotifyClients(AccessibleEvents.StateChange, -1); } }
    // screen readers hear whether it's on, and can flip it
    protected override AccessibleObject CreateAccessibilityInstance() { return new SwitchAccess(this); }
    class SwitchAccess : ControlAccessibleObject
    {
        readonly Switch s;
        public SwitchAccess(Switch s) : base(s) { this.s = s; }
        public override AccessibleRole Role { get { return AccessibleRole.CheckButton; } }
        public override AccessibleStates State { get { return base.State | (s.on ? AccessibleStates.Checked : AccessibleStates.None); } }
        public override string DefaultAction { get { return s.on ? "Turn off" : "Turn on"; } }
        public override void DoDefaultAction() { if (s.Enabled) s.BeginInvoke((MethodInvoker)delegate { s.OnClick(EventArgs.Empty); }); }
    }
    protected override void OnClick(EventArgs e)
    {
        if (!Enabled) return;
        on = !on;
        Invalidate();
        AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
        if (Toggled != null) Toggled(this, e);
        base.OnClick(e);
    }
    protected override bool IsInputKey(Keys k) { return k == Keys.Space || base.IsInputKey(k); }
    protected override void OnKeyUp(KeyEventArgs e) { if (e.KeyCode == Keys.Space) OnClick(EventArgs.Empty); base.OnKeyUp(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        // As Windows 11 draws it: off, an outline with a grey knob; on, the accent color with a dark knob
        int f = Theme.Px(2);
        var r = new Rectangle(f, f, Width - 1 - 2 * f, Height - 1 - 2 * f);
        if (on)
        {
            Color fill = !Enabled ? Color.FromArgb(52, 60, 80) : hot ? ControlPaint.Light(Theme.Accent, 0.15f) : Theme.Accent;
            using (var p = Theme.Round(r, r.Height / 2))
            using (var b = new SolidBrush(fill)) g.FillPath(b, p);
        }
        else
            using (var p = Theme.Round(r, r.Height / 2))
            using (var b = new SolidBrush(hot && Enabled ? Theme.Card : Theme.Back))
            using (var pen = new Pen(!Enabled ? Theme.Line : hot ? Theme.StrokeHot : Theme.Stroke, Theme.Px(1)))
            { g.FillPath(b, p); g.DrawPath(pen, p); }
        if (Focused && ShowFocusCues)
            using (var p = Theme.Round(new Rectangle(Theme.Px(1), Theme.Px(1), Width - 1 - Theme.Px(2), Height - 1 - Theme.Px(2)), (Height - 1 - Theme.Px(2)) / 2))   // (inset: a pen on the edge is half cut off)
            using (var pen = new Pen(Color.White, Theme.Px(1.5f))) g.DrawPath(pen, p);
        int k = r.Height - Theme.Px(hot && Enabled ? 8 : 10);
        int inset = (r.Height - k) / 2;
        int x = on ? r.Right - k - inset : r.X + inset;
        Color knob = !Enabled ? Theme.Faint : on ? Theme.OnAccent : hot ? Theme.Text : Theme.Sub;
        using (var b = new SolidBrush(knob)) g.FillEllipse(b, x, r.Y + inset, k, k);
    }
}

// Thumbnails, read from disk on a worker thread and shrunk once, so the window opens at once. Keyed by path and
// last-write time, so a picture that is made again shows the new one; only the newest version of each is kept.
static class Thumbs
{
    static readonly Dictionary<string, Image> done = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, string> newest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // path -> key
    static readonly HashSet<string> queued = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, int> failed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);   // key -> when (tried again after a while: the file may have been busy)
    static readonly Dictionary<string, KeyValuePair<int, string>> dated = new Dictionary<string, KeyValuePair<int, string>>(StringComparer.OrdinalIgnoreCase);
    public static Control Owner;   // told to redraw when one is ready
    public static Control Also;    // and this, outside it (the Wallpaper page's header), when it shows
    public static Size Max = new Size(320, 180);
    static int redrawPending;   // pictures finishing together share one redraw

    public static Size LargeMax = new Size(1600, 900);
    // Pictures made at another size (the scale changed): all made again as they're asked for; ones on their way are dropped
    static int generation;   // (in each picture's key: one made for the old size is dropped when it's ready)
    public static void Forget()
    {
        lock (done) { generation++; done.Clear(); newest.Clear(); largeKeys.Clear(); failed.Clear(); }
    }   // the header's pictures (Large: a few kept)
    static readonly List<string> largeKeys = new List<string>();   // the large ones kept, newest last
    public static Image Get(string path) { return Get(path, false); }
    // large: up to LargeMax rather than Max, for the Wallpaper page's header. Kept apart from the small ones.
    public static Image Get(string path, bool large)
    {
        if (string.IsNullOrEmpty(path)) return null;
        string kind = large ? "|L" : "";
        // the file's date (a picture made again under the same name gets a new key): asked at most once a second per
        // picture, not on every paint of every tile
        string key;
        int t = Environment.TickCount;
        lock (done)
        {
            KeyValuePair<int, string> seen;
            if (dated.TryGetValue(path, out seen) && unchecked(t - seen.Key) < 1000) key = seen.Value;
            else
            {
                key = path;
                try { key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks; } catch { }
                dated[path] = new KeyValuePair<int, string>(t, key);
            }
        }
        key += kind + "|g" + generation;
        lock (done)
        {
            Image img;
            if (done.TryGetValue(key, out img)) return img;
            int when;
            if (failed.TryGetValue(key, out when) && unchecked(t - when) < 5000) return null;
            if (!queued.Add(key)) return null;
            newest[path + kind] = key;
        }
        Size max = large ? LargeMax : Max;
        ThreadPool.QueueUserWorkItem(delegate
        {
            Image small = null;
            try
            {
                if (File.Exists(path))
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var src = Image.FromStream(fs))
                    {
                        float f = Math.Min(1f, Math.Min((float)max.Width / src.Width, (float)max.Height / src.Height));
                        int w = Math.Max(1, (int)(src.Width * f)), h = Math.Max(1, (int)(src.Height * f));
                        var bmp = new Bitmap(w, h);
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(src, 0, 0, w, h);
                        }
                        small = bmp;
                    }
            }
            catch { }
            lock (done)
            {
                queued.Remove(key);
                string latest;
                if (!newest.TryGetValue(path + kind, out latest) || latest != key) { if (small != null) small.Dispose(); return; }   // a newer version was asked for meanwhile
                if (small == null) { failed[key] = Environment.TickCount; return; }   // (not kept: asked again later)
                failed.Remove(key);
                // drop the older versions of the same size (whoever still draws one keeps it until it lets go)
                var old = new List<string>();
                foreach (string k in done.Keys)
                    if (k != key && k.StartsWith(path + "|", StringComparison.OrdinalIgnoreCase) && k.Contains("|L|g") == large) old.Add(k);
                foreach (string k in old) done.Remove(k);
                done[key] = small;
                // (only the last few large ones, each a few MB: enough for the header's three and the three it fades from)
                if (large)
                {
                    largeKeys.Remove(key); largeKeys.Add(key);
                    while (largeKeys.Count > 6) { done.Remove(largeKeys[0]); largeKeys.RemoveAt(0); }
                }
            }
            var o = Owner;
            if (small != null && o != null && o.IsHandleCreated && Interlocked.Exchange(ref redrawPending, 1) == 0)
                try
                {
                    o.BeginInvoke((MethodInvoker)delegate
                    {
                        redrawPending = 0; o.Invalidate(true); Tile.Warm(o);
                        var a = Also;
                        if (a != null && !a.IsDisposed && a.Visible) a.Invalidate(true);
                    });
                }
                catch { redrawPending = 0; }
        });
        return null;
    }

    // Draws img to fill r (cropped to its shape), rounded
    // grey: in shades of grey (a style left out of the rotation). Each faded/grey look's drawing settings are made once.
    static readonly Dictionary<int, ImageAttributes> looks = new Dictionary<int, ImageAttributes>();
    public static ImageAttributes Look(int alpha, bool grey)
    {
        int k = alpha * 2 + (grey ? 1 : 0);
        ImageAttributes ia;
        if (looks.TryGetValue(k, out ia)) return ia;
        var cm = grey ? new ColorMatrix(new[] {
                     new[] { .3f, .3f, .3f, 0, 0 }, new[] { .59f, .59f, .59f, 0, 0 }, new[] { .11f, .11f, .11f, 0, 0 },
                     new[] { 0f, 0, 0, 1, 0 }, new[] { 0f, 0, 0, 0, 1 } })
                      : new ColorMatrix();
        cm.Matrix33 = alpha / 255f;
        ia = new ImageAttributes();
        ia.SetColorMatrix(cm);
        return looks[k] = ia;
    }
    public static void DrawCover(Graphics g, Image img, Rectangle r, int radius, int alpha, bool grey = false)
    {
        using (var clip = Theme.Round(r, radius))
        {
            var old = g.Clip;   // (a copy: disposed below)
            g.SetClip(clip, CombineMode.Intersect);
            if (img == null)
                using (var b = new SolidBrush(Color.FromArgb(30, 32, 38))) g.FillRectangle(b, r);
            else
            {
                float f = Math.Max((float)r.Width / img.Width, (float)r.Height / img.Height);
                float w = img.Width * f, h = img.Height * f;
                var dest = new RectangleF(r.X + (r.Width - w) / 2, r.Y + (r.Height - h) / 2, w, h);
                if (alpha >= 255 && !grey) g.DrawImage(img, dest);
                else g.DrawImage(img, Rectangle.Round(dest), 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, Look(alpha, grey));
            }
            g.Clip = old;
            old.Dispose();
        }
    }
}

// A picture tile with a name under it: a wallpaper style, a color option, a widget
class Tile : Drawn
{
    protected internal override AccessibleStates AccessStates() { return Selected ? AccessibleStates.Selected | AccessibleStates.Checked : AccessibleStates.None; }
    protected internal override string AccessValue() { return Playing ? "Playing" : Badge; }
    public string ImagePath;
    public string Title, Note;
    public bool Selected, Faded, Struck;   // Struck: a style left out of the rotation (its picture in grey)
    public bool Playing;        // the style on screen now: a "Playing" label in the accent color
    public string Badge;        // else a label of its own in that corner (a playlist's "Day", "Night", "Any time")
    public string[] Swatches;   // hex colors drawn as dots on the picture
    public bool Compact;        // one line: a small picture with the name beside it (a choice that leads to more below)
    public string Mark;         // a search: marked in the name and the note (Marks)
    public string Preview;      // a style not downloaded yet, with no still: its preview's first frame (Previews)
    // the text keeps the lift's shift (TextRenderer ignores the Graphics transform unless told)
    const TextFormatFlags Keep = TextFormatFlags.PreserveGraphicsTranslateTransform;
    public Tile(int w, int h) { Size = new Size(w, h); Font = Theme.Body; TabStop = true; }

    // the height of a tile's name, and of its note
    public static int TitleH { get { return Theme.Px(28); } }
    public static int NoteH { get { return Theme.Px(18); } }

    // At rest a tile is drawn once into a picture and that is shown again (scrolling a page of tiles redraws them all
    // at every step, and scaling their pictures each time made it lag); under the mouse it's drawn as it is
    Bitmap cache;
    Image cacheImg;
    string cacheKey;
    bool Cached { get { return !hot && Parent != null && Parent.BackColor.A == 255; } }
    Image Picture(bool fetch = true)
    {
        Image img = Thumbs.Get(ImagePath);
        if (img == null && Preview != null) img = fetch ? Previews.First(Preview) : Previews.FirstIfHere(Preview);   // no still on this PC: the preview's first frame
        return img;
    }
    protected override void OnPaintBackground(PaintEventArgs e) { if (!Cached) base.OnPaintBackground(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        Image img = Compact ? null : Picture();
        if (!Cached) { PaintTile(e.Graphics, img); return; }
        Ready(img);
        e.Graphics.DrawImageUnscaled(cache, 0, 0);
    }
    // Every tile on a page drawn ahead (when the page is made and as pictures arrive), so one scrolled into view
    // only shows its picture: drawing it from nothing as it came in left the rows below behind, torn
    public static void Warm(Control page)
    {
        if (page == null || page.IsDisposed) return;
        foreach (Control c in page.Controls)
        {
            var t = c as Tile;
            if (t != null && t.Visible && t.Cached) t.Ready(t.Compact ? null : t.Picture(false));   // (a style's preview is fetched only once it shows)
        }
    }
    void Ready(Image img)
    {
        string key = string.Join("|", new[] { Width + "x" + Height, ImagePath, Title, Note, Badge, Mark, Selected + "" + Faded + Struck + Playing + Compact,
                                              (Focused && ShowFocusCues) + "", Enabled + "", Parent.BackColor.ToArgb() + "",
                                              Swatches == null ? "" : string.Join(",", Swatches), Font.Name + Font.Size,
                                              // (the accent follows the wallpaper: only the tiles that show it are drawn again)
                                              Selected || Playing || Focused ? Theme.Accent.ToArgb() + "" : "" });
        // (a compact tile draws its small picture itself: that's the one to compare)
        var shown = Compact ? Thumbs.Get(ImagePath) : img;   // (taken once: one arriving while it's drawn is drawn next time)
        if (cache == null || key != cacheKey || !ReferenceEquals(shown, cacheImg))
        {
            if (cache != null) cache.Dispose();
            // drawn on an opaque picture (GDI text leaves see-through holes in one with transparency), then copied
            // once into the form the screen takes fastest: at each scroll step every tile in view is shown again
            using (var made = new Bitmap(Math.Max(1, Width), Math.Max(1, Height), PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(made))
                {
                    g.Clear(Parent.BackColor);
                    PaintTile(g, img);
                }
                cache = new Bitmap(made.Width, made.Height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(cache)) { g.CompositingMode = CompositingMode.SourceCopy; g.DrawImageUnscaled(made, 0, 0); }
            }
            cacheKey = key;
            cacheImg = shown;
        }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && cache != null) { cache.Dispose(); cache = null; }
        base.Dispose(disposing);
    }

    void PaintTile(Graphics g, Image img)
    {
        Theme.Smooth(g);
        int pad = Theme.Px(6), rad = Theme.Px(8);
        // Under the mouse a picture tile lifts a little: it's drawn lift pixels higher over a soft shadow (at rest it
        // sits lift pixels down, so the tile's size doesn't change)
        int lift = Compact ? 0 : Theme.Px(3);
        bool up = hot && lift > 0;
        int Height = this.Height - lift;   // (the tile's drawn height, in what follows)
        if (up)
            using (var p = Theme.Round(new Rectangle(Theme.Px(2), lift, Width - 1 - Theme.Px(4), Height - 1), rad))
            using (var b = new SolidBrush(Color.FromArgb(110, 0, 0, 0))) g.FillPath(b, p);
        else g.TranslateTransform(0, lift);
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        Color fill = Selected ? Theme.Selected : hot ? Theme.Hover : Theme.Card;
        using (var p = Theme.Round(r, rad))
        using (var b = new SolidBrush(fill)) g.FillPath(b, p);
        if (Selected)
            using (var p = Theme.Round(new Rectangle(1, 1, Width - 3, Height - 3), rad))
            using (var pen = new Pen(Theme.Accent, Theme.Px(2))) g.DrawPath(pen, p);
        else if (up)   // a thin edge in the accent color
            using (var p = Theme.Round(new Rectangle(0, 0, Width - 1, Height - 1), rad))
            using (var pen = new Pen(Color.FromArgb(150, Theme.Accent), Theme.Px(1))) g.DrawPath(pen, p);
        // focus: its own ring inside, so it shows on the selected tile too
        if (Focused && ShowFocusCues)
            using (var p = Theme.Round(new Rectangle(Theme.Px(3), Theme.Px(3), Width - 1 - Theme.Px(6), Height - 1 - Theme.Px(6)), rad - Theme.Px(2)))
            using (var pen = new Pen(Color.White, Theme.Px(1.5f))) g.DrawPath(pen, p);
        // a widget that's off keeps a readable name: only its picture fades. A style left out: its picture in faded
        // grey, its name dimmed.
        Color titleColor = !Struck ? Theme.Text : Selected ? Theme.SubOnSelected : Theme.Sub;
        if (Compact)
        {
            int ph = Height - 2 * pad, pw = ph * 4 / 3;
            var small = new Rectangle(pad, pad, pw, ph);
            Thumbs.DrawCover(g, Thumbs.Get(ImagePath), small, Theme.Px(4), Faded ? 120 : 255);
            var cr = new Rectangle(small.Right + Theme.Px(8), 0, Width - small.Right - Theme.Px(14), Height);
            // a long name wraps to a second line rather than being cut off
            var flags = TextFormatFlags.Left | TextFormatFlags.NoPrefix | Keep | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis;
            var need = TextRenderer.MeasureText(g, Title ?? "", Font, new Size(cr.Width, int.MaxValue), flags);
            int th = Math.Min(need.Height, cr.Height);
            cr = new Rectangle(cr.X, (Height - th) / 2, cr.Width, th);
            TextRenderer.DrawText(g, Title ?? "", Font, cr, titleColor, flags);
            Marks.Draw(g, Title, Mark, Font, cr, flags);
            return;
        }
        int textH = TitleH + (Note != null ? NoteH : 0);
        var pic = new Rectangle(pad, pad, Width - 2 * pad, Height - 2 * pad - textH);
        Thumbs.DrawCover(g, img, pic, Theme.Px(5), Struck ? 90 : Faded ? 120 : 255, Struck);
        if (Swatches != null && Swatches.Length > 0)
        {
            int d = Theme.Px(14), gap = Theme.Px(4);
            int x = pic.Right - Theme.Px(6) - Swatches.Length * (d + gap) + gap, y = pic.Bottom - d - Theme.Px(6);
            foreach (string s in Swatches)
            {
                using (var b = new SolidBrush(Theme.Parse(s))) g.FillEllipse(b, x, y, d, d);
                using (var pen = new Pen(Color.FromArgb(160, 255, 255, 255), Theme.Px(1))) g.DrawEllipse(pen, x, y, d, d);
                x += d + gap;
            }
        }
        string badge = Playing ? "\u2713 Playing" : Badge;
        if (badge != null)
        {
            var sz = TextRenderer.MeasureText(badge, Theme.Small);
            var br = new Rectangle(pic.X + Theme.Px(6), pic.Y + Theme.Px(6), sz.Width + Theme.Px(6), sz.Height + Theme.Px(2));
            using (var p = Theme.Round(br, Theme.Px(4)))
            using (var b = new SolidBrush(Playing ? Theme.Accent : Color.FromArgb(200, 15, 16, 20))) g.FillPath(b, p);
            TextRenderer.DrawText(g, badge, Theme.Small, br, Playing ? Theme.OnAccent : Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | Keep);
        }
        var tr = new Rectangle(pad + Theme.Px(2), pic.Bottom + Theme.Px(4), Width - 2 * pad - Theme.Px(4), TitleH - Theme.Px(6));
        Font f = Font;
        TextRenderer.DrawText(g, Title ?? "", f, tr, titleColor,
                              TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | Keep);
        Marks.Draw(g, Title, Mark, f, tr, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | Keep);
        if (Note != null)
        {
            var nr = new Rectangle(tr.X, tr.Bottom - Theme.Px(2), tr.Width, NoteH);
            TextRenderer.DrawText(g, Note, Theme.Small, nr, Selected ? Theme.SubOnSelected : Theme.Sub,
                                  TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | Keep);
            Marks.Draw(g, Note, Mark, Theme.Small, nr, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | Keep);
        }
    }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override bool IsInputKey(Keys k) { return k == Keys.Enter || k == Keys.Space || base.IsInputKey(k); }
    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) OnClick(EventArgs.Empty);
        else if (e.KeyCode == Keys.Apps && EnsureMenu() != null) ContextMenuStrip.Show(this, new Point(Width / 2, Height / 2));
        base.OnKeyUp(e);
    }
    // The right-click menu, made when it's first opened: a page of tiles made each one's menu ahead, ~1 ms a tile,
    // and seldom opened any
    public Func<ContextMenuStrip> MenuMaker;
    ContextMenuStrip EnsureMenu()
    {
        if (ContextMenuStrip == null && MenuMaker != null) { var make = MenuMaker; MenuMaker = null; ContextMenuStrip = make(); }
        return ContextMenuStrip;
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x007B) EnsureMenu();   // WM_CONTEXTMENU (a right-click, Shift+F10)
        base.WndProc(ref m);
    }
}

// A color chip (one of a style's custom colors) with its name under it
class Chip : Drawn
{
    public Color Color = Color.Gray;
    public string Caption;
    public override string ToString() { return Caption; }
    protected internal override string AccessValue() { return Caption; }
    public string Mark;   // a search: marked in the caption (Marks)
    public Chip() { Size = new Size(Theme.Px(56), Theme.Px(64)); TabStop = true; Font = Theme.Small; }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        int d = Theme.Px(40);
        var r = new Rectangle((Width - d) / 2, Theme.Px(2), d, d);
        using (var b = new SolidBrush(Color)) g.FillEllipse(b, r);
        using (var pen = new Pen(hot || (Focused && ShowFocusCues) ? Color.White : Color.FromArgb(110, 255, 255, 255), Theme.Px(hot ? 2.5f : 1.5f))) g.DrawEllipse(pen, r);
        TextRenderer.DrawText(g, Caption ?? "", Font, new Rectangle(0, r.Bottom + Theme.Px(3), Width, Theme.Px(18)), Theme.Sub,
                              TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        Marks.Draw(g, Caption, Mark, Font, new Rectangle(0, r.Bottom + Theme.Px(3), Width, Theme.Px(18)),
                   TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }
    protected override bool IsInputKey(Keys k) { return k == Keys.Enter || k == Keys.Space || base.IsInputKey(k); }
    protected override void OnKeyUp(KeyEventArgs e) { if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) OnClick(EventArgs.Empty); base.OnKeyUp(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
}

// A tag to filter by (the Wallpaper page): a small rounded pill, in the accent color while On
class TagPill : Drawn
{
    bool on;
    public bool On { get { return on; } set { if (on == value) return; on = value; Invalidate(); AccessChanged(); } }
    protected internal override AccessibleStates AccessStates() { return on ? AccessibleStates.Checked : AccessibleStates.None; }
    public TagPill(string text)
    {
        Text = text;
        Font = Theme.Small;
        TabStop = true;
        var size = TextRenderer.MeasureText(text, Font);
        Size = new Size(size.Width + Theme.Px(22), Theme.Px(26));
        AccessibleRole = AccessibleRole.CheckButton;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        Color fill = On ? Theme.Selected : hot ? Theme.Hover : Theme.Card;
        using (var p = Theme.Round(r, Height / 2))
        {
            using (var b = new SolidBrush(fill)) g.FillPath(b, p);
            using (var pen = new Pen(On ? Theme.Accent : Color.FromArgb(60, 255, 255, 255), Theme.Px(1))) g.DrawPath(pen, p);
        }
        if (Focused && ShowFocusCues)   // (a ring inside, so it shows on a pill that's on too)
            using (var p = Theme.Round(new Rectangle(Theme.Px(2), Theme.Px(2), Width - 1 - Theme.Px(4), Height - 1 - Theme.Px(4)), (Height - Theme.Px(4)) / 2))
            using (var pen = new Pen(Theme.Text, Theme.Px(1.5f))) g.DrawPath(pen, p);
        TextRenderer.DrawText(g, Text, Font, r, On ? Theme.Text : Theme.Sub,
                              TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }
    protected override bool IsInputKey(Keys k) { return k == Keys.Enter || k == Keys.Space || base.IsInputKey(k); }
    protected override void OnKeyUp(KeyEventArgs e) { if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) OnClick(EventArgs.Empty); base.OnKeyUp(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
}

// A drop-down list in the dark colors
// A one-line text box as tall as the dropdowns, its text (and the grey hint in an empty box) in the middle: a plain
// TextBox is only as tall as its font, which puts this font's letters near its top. The extra room is the box's
// frame (WM_NCCALCSIZE), drawn in its color with a thin border, so the box is otherwise an ordinary TextBox.
class PadBox : TextBox
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetWindowDC(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    public PadBox()
    {
        BorderStyle = BorderStyle.None;
        AutoSize = false;
        Height = Theme.Px(32);
    }

    // the text's line: as tall as the font's line, in the middle
    int LineHeight { get { return TextRenderer.MeasureText("Ag", Font, new Size(1000, 1000), TextFormatFlags.NoPadding).Height; } }

    void Reframe()
    {
        if (IsHandleCreated) SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0027);   // NOSIZE|NOMOVE|NOZORDER|FRAMECHANGED
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Reframe(); }
    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Reframe(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Reframe(); }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x83 && m.WParam != IntPtr.Zero)   // WM_NCCALCSIZE: the client area, the text's line in the middle
        {
            var r = (RECT)System.Runtime.InteropServices.Marshal.PtrToStructure(m.LParam, typeof(RECT));
            int line = Math.Min(LineHeight, r.Bottom - r.Top - 2);
            // (a pixel lower than the middle of the line: capitals and small letters then sit about evenly about the
            // box's middle, which reads as centred; the line's own middle leaves the capitals high)
            int top = r.Top + (r.Bottom - r.Top - line) / 2 + Theme.Px(1);
            r.Left += Theme.Px(7); r.Right -= Theme.Px(7);
            r.Top = top; r.Bottom = top + line;
            System.Runtime.InteropServices.Marshal.StructureToPtr(r, m.LParam, false);
            m.Result = IntPtr.Zero;
            return;
        }
        if (m.Msg == 0x84)   // WM_NCHITTEST: a click on the frame goes to the text
        {
            base.WndProc(ref m);
            if ((int)m.Result != 0) m.Result = (IntPtr)1;   // HTCLIENT
            return;
        }
        if (m.Msg == 0x85)   // WM_NCPAINT: the frame is all ours (Windows would paint it light first: a flash under the dark one)
        {
            PaintFrame();
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
        if (m.Msg == 0x86 || m.Msg == 0x7 || m.Msg == 0x8)   // NCACTIVATE, focus: the frame again
            PaintFrame();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    void PaintFrame()
    {
        if (!IsWindowVisible(Handle)) return;   // (its page's drawing is paused, as while the sidebar slides)
        IntPtr dc = GetWindowDC(Handle);
        if (dc == IntPtr.Zero) return;
        try
        {
            using (var g = Graphics.FromHdc(dc))
            {
                var all = new Rectangle(0, 0, Width, Height);
                var client = RectangleToScreen(ClientRectangle);
                var origin = PointToScreen(Point.Empty);
                var at = Parent != null ? Parent.PointToScreen(Location) : origin;
                client.Offset(-at.X, -at.Y);
                using (var back = new Region(all))
                {
                    back.Exclude(client);
                    using (var b = new SolidBrush(BackColor)) g.FillRegion(b, back);
                }
                using (var pen = new Pen(Focused ? Theme.StrokeHot : Theme.Stroke)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            }
        }
        finally { ReleaseDC(Handle, dc); }
    }
}

class Choice : ComboBox
{
    public Choice()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        FlatStyle = FlatStyle.Flat;
        BackColor = Theme.Card;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        DrawMode = DrawMode.OwnerDrawFixed;
        ItemHeight = Theme.Px(26);
        IntegralHeight = false;
        MaxDropDownItems = 10;
    }

    // A search (Marks): marked in the choice shown and in the open list. One of the other choices matching gives the
    // field a yellow edge, so it shows there's a match inside.
    string mark;
    public string Mark { get { return mark; } set { mark = value; Invalidate(); } }
    bool MarkInside
    {
        get
        {
            if (string.IsNullOrEmpty(mark)) return false;
            for (int i = 0; i < Items.Count; i++) if (i != SelectedIndex && Marks.Has(Items[i].ToString(), mark)) return true;
            return false;
        }
    }

    // The closed field: dark and rounded, with a chevron, an outline that shows where it is (3:1), and the accent
    // color while it has the focus (Windows draws its own square, with a light frame and arrow box)
    bool over;
    protected override void OnMouseEnter(EventArgs e) { over = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { over = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    // The closed field is drawn here, all of it, off screen and then shown in one go (Windows' own drawing of it is
    // light and would flash before the dark one went over it)
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct PAINTSTRUCT { public IntPtr hdc; public int fErase, l, t, r, b, fRestore, fIncUpdate; [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValArray, SizeConst = 32)] public byte[] reserved; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr BeginPaint(IntPtr hwnd, ref PAINTSTRUCT ps);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool EndPaint(IntPtr hwnd, ref PAINTSTRUCT ps);
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0014 && IsHandleCreated) { m.Result = (IntPtr)1; return; }   // WM_ERASEBKGND: all of it is drawn below, its corners too
        bool paint = m.Msg == 0x000F, print = m.Msg == 0x0318;   // WM_PAINT, WM_PRINTCLIENT
        if (!(paint || print) || !IsHandleCreated || Width <= 0 || Height <= 0) { base.WndProc(ref m); return; }
        if (m.WParam != IntPtr.Zero)   // asked to draw into a given picture (a print, a screenshot): the same, into that
        {
            try { using (var g = Graphics.FromHdc(m.WParam)) DrawClosed(g); } catch { }
            m.Result = IntPtr.Zero;
            return;
        }
        if (print) { base.WndProc(ref m); return; }
        var ps = new PAINTSTRUCT();
        IntPtr dc = BeginPaint(Handle, ref ps);
        try
        {
            using (var screen = Graphics.FromHdc(dc))
            using (var buf = BufferedGraphicsManager.Current.Allocate(screen, new Rectangle(0, 0, Width, Height)))
            {
                DrawClosed(buf.Graphics);
                buf.Render(screen);
            }
        }
        catch { }
        finally { EndPaint(Handle, ref ps); }
        m.Result = IntPtr.Zero;
    }
    void DrawClosed(Graphics g)
    {
        int w = Width, h = Height, bw = Theme.Px(28);
        DrawBehind(g);
        string text = SelectedIndex >= 0 && SelectedIndex < Items.Count ? Items[SelectedIndex].ToString() : Text;
        Color edge = !Enabled ? Theme.Line : Focused ? Theme.Accent : MarkInside ? Marks.Back : over ? Theme.StrokeHot : Theme.Stroke;
        // rounded as the buttons beside it (FlatButton)
        using (var shape = Theme.Round(new Rectangle(0, 0, w - 1, h - 1), Theme.Px(Radius.Control)))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(Theme.Card)) g.FillPath(b, shape);
            if (over && Enabled)   // the arrow's end of it, lit under the pointer
            {
                var state = g.Save();
                g.SetClip(new Rectangle(w - bw, 0, bw, h), CombineMode.Intersect);
                using (var b = new SolidBrush(Theme.Hover)) g.FillPath(b, shape);
                g.Restore(state);
            }
            var room = new Rectangle(Theme.Px(6) + 1, 0, w - bw - Theme.Px(6), h);
            const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(g, text ?? "", Font, room, Enabled ? Theme.Text : Theme.Faint, flags);
            Marks.Draw(g, text, mark, Font, room, flags);
            int cx = w - bw + (bw - 1) / 2, cy = h / 2, a = Theme.Px(4);
            using (var pen = new Pen(Enabled ? Theme.Text : Theme.Faint, Theme.Px(1.5f)))
                g.DrawLines(pen, new[] { new Point(cx - a, cy - a / 2), new Point(cx, cy + a / 2), new Point(cx + a, cy - a / 2) });
            using (var pen = new Pen(edge)) g.DrawPath(pen, shape);
        }
        if (Enabled && !Focused && MarkInside)
            using (var inner = Theme.Round(new Rectangle(1, 1, w - 3, h - 3), Theme.Px(Radius.Control) - 1))
            using (var pen = new Pen(edge)) g.DrawPath(pen, inner);
    }
    // What's behind the field, for its corners: its parent drawn there (a list can't be see-through by itself)
    void DrawBehind(Graphics g)
    {
        if (Parent == null) { g.Clear(Theme.Card); return; }
        var state = g.Save();
        try
        {
            g.SetClip(new Rectangle(0, 0, Width, Height), CombineMode.Intersect);   // (a row clears all it may draw on)
            g.TranslateTransform(-Left, -Top);
            using (var e = new PaintEventArgs(g, Bounds)) { InvokePaintBackground(Parent, e); InvokePaint(Parent, e); }
        }
        finally { g.Restore(state); }
    }
    // A picture beside each choice in the open list (Text boost shows what each level looks like): drawn by
    // Preview(g, box, index), in taller rows; the closed field shows the name only
    Action<Graphics, Rectangle, int> preview;
    public Action<Graphics, Rectangle, int> Preview
    {
        get { return preview; }
        set { preview = value; int h = ItemHeight; DrawMode = value != null ? DrawMode.OwnerDrawVariable : DrawMode.OwnerDrawFixed; ItemHeight = h; }
    }
    public static int PreviewW { get { return Theme.Px(104); } }
    // each choice's own font in the open list (the closed field keeps the window's)
    public Func<int, Font> ItemFont;
    protected override void OnMeasureItem(MeasureItemEventArgs e)
    {
        if (preview != null) e.ItemHeight = Theme.Px(44);
        base.OnMeasureItem(e);
    }
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        bool edit = (e.State & DrawItemState.ComboBoxEdit) != 0;
        if (edit) { Invalidate(); return; }   // (the closed field: drawn with the rest of it, in WndProc)
        if (e.Index < 0) return;
        bool sel = (e.State & DrawItemState.Selected) != 0 && !edit;
        using (var b = new SolidBrush(sel ? Theme.Selected : Theme.Card)) e.Graphics.FillRectangle(b, e.Bounds);
        var r = e.Bounds;
        if (preview != null && !edit && r.Height >= Theme.Px(30))
        {
            var box = new Rectangle(r.Right - PreviewW - Theme.Px(6), r.Y + Theme.Px(4), PreviewW, r.Height - Theme.Px(8));
            var state = e.Graphics.Save();
            try { preview(e.Graphics, box, e.Index); } catch { }
            e.Graphics.Restore(state);
            r.Width -= PreviewW + Theme.Px(12);
        }
        r.X += Theme.Px(6);
        Font itemFont = Font;
        if (ItemFont != null) { try { itemFont = ItemFont(e.Index) ?? Font; } catch { } }
        TextRenderer.DrawText(e.Graphics, Items[e.Index].ToString(), itemFont, r, Enabled ? Theme.Text : Theme.Faint,
                              TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        Marks.Draw(e.Graphics, Items[e.Index].ToString(), mark, itemFont, r, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }
}

// A slider in the window's colors: a thin rail filled in the accent color up to the knob. Drag or click it, turn
// the mouse wheel over it, or use the arrow keys, Page Up/Down, Home and End. Scroll fires on each change.
class Slider : Drawn
{
    int min = 0, max = 100, val;
    bool held;
    public int SmallChange = 1, LargeChange = 10;
    public event EventHandler Scroll;
    public Slider() { Size = new Size(Theme.Px(260), Theme.Px(30)); TabStop = true; AccessibleRole = AccessibleRole.Slider; }
    public int Minimum { get { return min; } set { min = value; if (max < min) max = min; Value = val; } }
    public int Maximum { get { return max; } set { max = Math.Max(min, value); Value = val; } }
    public int Value
    {
        get { return val; }
        set { val = Math.Max(min, Math.Min(max, value)); AccessibleValue(); Invalidate(); }
    }
    void AccessibleValue() { AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1); }
    protected override AccessibleObject CreateAccessibilityInstance() { return new SliderAccess(this); }
    class SliderAccess : ControlAccessibleObject
    {
        readonly Slider s;
        public SliderAccess(Slider s) : base(s) { this.s = s; }
        public override string Value
        {
            get { return s.Value.ToString(System.Globalization.CultureInfo.CurrentCulture); }
            // a screen reader setting the value moves it as the keys do, so it's previewed and saved the same way
            set
            {
                int v;
                if (s.Enabled && int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.CurrentCulture, out v))
                    s.BeginInvoke((MethodInvoker)delegate { s.MoveTo(v); s.OnKeyUp(new KeyEventArgs(Keys.None)); });
            }
        }
    }

    void MoveTo(int to)
    {
        to = Math.Max(min, Math.Min(max, to));
        if (to == val) return;
        Value = to;
        if (Scroll != null) Scroll(this, EventArgs.Empty);
    }
    int Knob { get { return Theme.Px(18); } }
    int Edge { get { return Theme.Px(3); } }   // room for the focus ring at either end
    int ValueAt(int x)
    {
        int left = Edge + Knob / 2, span = Math.Max(1, Width - Knob - 2 * Edge);
        double f = Math.Max(0, Math.Min(1, (x - left) / (double)span));
        int raw = min + (int)Math.Round(f * (max - min));
        // to the nearest small step, as the keys move it
        return SmallChange > 1 ? min + (int)Math.Round((raw - min) / (double)SmallChange) * SmallChange : raw;
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && Enabled) { Focus(); held = true; Capture = true; MoveTo(ValueAt(e.X)); }
        base.OnMouseDown(e);
    }
    protected override void OnMouseMove(MouseEventArgs e) { if (held) MoveTo(ValueAt(e.X)); base.OnMouseMove(e); }
    protected override void OnMouseUp(MouseEventArgs e) { held = false; Capture = false; Invalidate(); base.OnMouseUp(e); }
    // the drag ends when the mouse is taken away (Alt+Tab, a dialog) too, and saves as a release would
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (held && !Capture) OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
        base.OnMouseCaptureChanged(e);
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        var he = e as HandledMouseEventArgs;
        if (he != null) he.Handled = true;   // the page doesn't scroll under it
        if (Enabled) MoveTo(val + Math.Sign(e.Delta) * SmallChange);
    }
    protected override bool IsInputKey(Keys k)
    {
        return k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || base.IsInputKey(k);
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Left: case Keys.Down: MoveTo(val - SmallChange); e.Handled = true; break;
            case Keys.Right: case Keys.Up: MoveTo(val + SmallChange); e.Handled = true; break;
            case Keys.PageDown: MoveTo(val - LargeChange); e.Handled = true; break;
            case Keys.PageUp: MoveTo(val + LargeChange); e.Handled = true; break;
            case Keys.Home: MoveTo(min); e.Handled = true; break;
            case Keys.End: MoveTo(max); e.Handled = true; break;
        }
        base.OnKeyDown(e);
    }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        int k = Knob, rail = Theme.Px(4), cy = Height / 2;
        int span = Math.Max(1, Width - k - 2 * Edge);
        int kx = Edge + (int)Math.Round((val - min) / (double)Math.Max(1, max - min) * span);
        var all = new Rectangle(Edge + k / 2, cy - rail / 2, span, rail);
        using (var p = Theme.Round(all, rail / 2))
        using (var b = new SolidBrush(Theme.Stroke)) g.FillPath(b, p);
        if (kx > Edge)
            using (var p = Theme.Round(new Rectangle(Edge + k / 2, cy - rail / 2, kx - Edge, rail), rail / 2))
            using (var b = new SolidBrush(Enabled ? Theme.Accent : Theme.Faint)) g.FillPath(b, p);
        var knob = new Rectangle(kx, cy - k / 2, k, k);
        using (var b = new SolidBrush(Theme.Card)) g.FillEllipse(b, knob);
        using (var pen = new Pen(Theme.Stroke, Theme.Px(1))) g.DrawEllipse(pen, knob);
        int dot = Theme.Px(held ? 8 : hot ? 12 : 10);
        using (var b = new SolidBrush(Enabled ? Theme.Accent : Theme.Faint))
            g.FillEllipse(b, knob.X + (k - dot) / 2f, knob.Y + (k - dot) / 2f, dot, dot);
        if (Focused && ShowFocusCues)
            using (var pen = new Pen(Color.White, Theme.Px(1.5f)))
                g.DrawEllipse(pen, knob.X - Theme.Px(2), knob.Y - Theme.Px(2), k + Theme.Px(4), k + Theme.Px(4));
    }
}

// A menu in the dark colors
class DarkMenu : ContextMenuStrip
{
    public DarkMenu()
    {
        Renderer = new ToolStripProfessionalRenderer(new DarkColors());
        BackColor = Theme.Card;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        ShowImageMargin = true;
    }
    public ToolStripMenuItem Add(string text, EventHandler click)
    {
        var i = new ToolStripMenuItem(text);
        i.ForeColor = Theme.Text;
        if (click != null) i.Click += click;
        Items.Add(i);
        return i;
    }
    class DarkColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.Card; } }
        public override Color MenuItemSelected { get { return Theme.Hover; } }
        public override Color MenuItemBorder { get { return Theme.Hover; } }
        public override Color MenuBorder { get { return Theme.Line; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Card; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Card; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Card; } }
        public override Color SeparatorDark { get { return Theme.Line; } }
        public override Color SeparatorLight { get { return Theme.Card; } }
    }
    // A small image of color dots, for a menu item
    public static Image Dots(string[] hex)
    {
        int d = Theme.Px(12);
        var bmp = new Bitmap(Math.Max(1, hex.Length * (d + 2)), d + 2);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            for (int i = 0; i < hex.Length; i++)
                using (var b = new SolidBrush(Theme.Parse(hex[i]))) g.FillEllipse(b, i * (d + 2), 1, d, d);
        }
        lock (made) made.Add(bmp);
        return bmp;
    }
    static readonly HashSet<Image> made = new HashSet<Image>();   // Dots' pictures: freed with the menu that shows them
    protected override void Dispose(bool disposing)
    {
        if (disposing) FreeDots(Items);
        base.Dispose(disposing);
    }
    static void FreeDots(ToolStripItemCollection items)
    {
        foreach (ToolStripItem i in items)
        {
            var mi = i as ToolStripMenuItem;
            if (mi != null && mi.HasDropDownItems) FreeDots(mi.DropDownItems);
            var img = i.Image;
            bool mine;
            lock (made) mine = img != null && made.Remove(img);
            if (mine) { i.Image = null; img.Dispose(); }
        }
    }
}


// A message over the bottom of the page, in place of a status line: a problem stays until closed (×); a note that
// something was done goes by itself after a few seconds (not while the mouse is on it). One at a time: a new one
// takes the place of the last.
class Toast : Control
{
    public bool Warn;
    readonly System.Windows.Forms.Timer life = new System.Windows.Forms.Timer();
    bool overClose;
    public event Action Closed;
    public Toast()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Font = Theme.Body;
        Visible = false;
        TabStop = false;
        AccessibleRole = AccessibleRole.Alert;
        life.Tick += delegate { if (ClientRectangle.Contains(PointToClient(Cursor.Position))) return; Dismiss(); };
    }
    Rectangle CloseBox { get { int s = Theme.Px(24); return new Rectangle(Width - s - Theme.Px(8), (Height - s) / 2, s, s); } }

    // Shows text; for a problem warn (it stays until closed)
    public void Show(string text, bool warn)
    {
        Text = text; Warn = warn; AccessibleName = text;
        int max = Parent == null ? Theme.Px(560) : Math.Min(Theme.Px(560), Parent.ClientSize.Width - Theme.Px(48));
        int textW = max - Theme.Px(16 + 14 + 12 + 40);
        var sz = TextRenderer.MeasureText(text, Font, new Size(textW, 1000), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        Size = new Size(sz.Width + Theme.Px(16 + 14 + 12 + 40), Math.Max(Theme.Px(44), sz.Height + Theme.Px(22)));
        using (var p = Theme.Round(new Rectangle(0, 0, Width, Height), Theme.Px(8))) Region = new Region(p);
        Place();
        Visible = true;
        BringToFront();
        Invalidate();
        life.Stop();
        if (!warn) { life.Interval = 4000; life.Start(); }
        AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
    }
    public void Dismiss()
    {
        life.Stop();
        if (!Visible) return;
        Visible = false;
        if (Closed != null) Closed();
    }
    // bottom centre of what's under it (the page, in from its right edge for the scroll bar)
    public void Place()
    {
        if (Parent == null || Under == null) return;
        var r = Parent.RectangleToClient(Under.RectangleToScreen(Under.ClientRectangle));
        Location = new Point(r.Left + (r.Width - Width) / 2, r.Bottom - Height - Theme.Px(16));
    }
    public Control Under;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        g.Clear(Theme.Card);
        var edge = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var p = Theme.Round(edge, Theme.Px(8)))
        using (var pen = new Pen(Warn ? Theme.Warn : Theme.Stroke, Theme.Px(1))) g.DrawPath(pen, p);
        // a mark: ! in a circle for a problem, a tick for a note
        int d = Theme.Px(16), x = Theme.Px(16), y = (Height - d) / 2;
        using (var pen = new Pen(Warn ? Theme.Warn : Theme.Accent, Theme.Px(1.6f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawEllipse(pen, x, y, d, d);
            if (Warn) { g.DrawLine(pen, x + d / 2f, y + d * 0.28f, x + d / 2f, y + d * 0.56f); g.DrawLine(pen, x + d / 2f, y + d * 0.74f, x + d / 2f, y + d * 0.75f); }
            else g.DrawLines(pen, new[] { new PointF(x + d * 0.3f, y + d * 0.52f), new PointF(x + d * 0.45f, y + d * 0.67f), new PointF(x + d * 0.72f, y + d * 0.36f) });
        }
        var tr = new Rectangle(x + d + Theme.Px(12), 0, CloseBox.Left - (x + d + Theme.Px(12)) - Theme.Px(4), Height);
        TextRenderer.DrawText(g, Text, Font, tr, Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        var c = CloseBox;
        if (overClose) using (var p = Theme.Round(c, Theme.Px(4))) using (var b = new SolidBrush(Theme.Hover)) g.FillPath(b, p);
        int k = Theme.Px(4);
        using (var pen = new Pen(overClose ? Theme.Text : Theme.Sub, Theme.Px(1.4f)))
        {
            int cx = c.X + c.Width / 2, cy = c.Y + c.Height / 2;
            g.DrawLine(pen, cx - k, cy - k, cx + k, cy + k);
            g.DrawLine(pen, cx + k, cy - k, cx - k, cy + k);
        }
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        bool o = CloseBox.Contains(e.Location);
        if (o != overClose) { overClose = o; Cursor = o ? Theme.Hand : Cursors.Default; Invalidate(); }
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e) { if (overClose) { overClose = false; Invalidate(); } base.OnMouseLeave(e); }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && CloseBox.Contains(e.Location)) Dismiss();
        base.OnMouseUp(e);
    }
    protected override void Dispose(bool disposing) { if (disposing) life.Dispose(); base.Dispose(disposing); }
}

// Plain words in a sentence (Sentence), drawn without the padding a Label adds, so they meet the choices evenly
class Words : Control
{
    public string Mark;
    public Words(string text, Font font, Color color)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent; Text = text; Font = font; ForeColor = color; TabStop = false;
        AccessibleRole = AccessibleRole.StaticText; AccessibleName = text;
        Size = Theme.Measure(text, font, Flags);
    }
    public const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
    protected override void OnPaint(PaintEventArgs e)
    {
        TextRenderer.DrawText(e.Graphics, Text, Font, Point.Empty, ForeColor, Flags);
        Marks.Draw(e.Graphics, Text, Mark, Font, ClientRectangle, Flags);
    }
}

// A link in the accent color (underlined under the mouse) that does something on this page
class TextLink : Drawn
{
    public Color Ink;   // a color of its own, underlined (on the header's lit card, where the accent may not show)
    public string Mark;   // a search: marked (Marks)
    public TextLink(string text, Font font)
    {
        Text = text; Font = font; TabStop = true; AccessibleRole = AccessibleRole.Link; AccessibleName = text;
        var s = Theme.Measure(text, font, Words.Flags);
        Size = new Size(s.Width + Theme.Px(Space.S), s.Height + Theme.Px(Space.XS));
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Color c = !Ink.IsEmpty ? Ink : hot ? ControlPaint.Light(Theme.Accent, 0.4f) : Theme.Accent;
        int x = Theme.Px(Space.XS) / 2, top = Theme.Px(Space.XS) / 2;
        TextRenderer.DrawText(g, Text, Font, new Point(x, top), c, Words.Flags);
        Marks.Draw(g, Text, Mark, Font, new Rectangle(x, top, Width - x, Height - top), Words.Flags);
        if (hot || !Ink.IsEmpty)
            using (var pen = new Pen(c, Theme.Px(1)))
                g.DrawLine(pen, x, Height - Theme.Px(3), Width - x, Height - Theme.Px(3));
        if (Focused && ShowFocusCues)
        {
            Theme.Smooth(g);
            using (var p = Theme.Round(new Rectangle(Theme.Px(1), Theme.Px(1), Width - 1 - Theme.Px(2), Height - 1 - Theme.Px(2)), Theme.Px(Radius.Control)))   // (inset: a pen on the edge is half cut off)
            using (var pen = new Pen(Theme.Accent, Theme.Px(1.5f))) g.DrawPath(pen, p);
        }
    }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override bool IsInputKey(Keys k) { return k == Keys.Enter || k == Keys.Space || base.IsInputKey(k); }
    // (on key-up, and only after this control's own key-down: the Enter that picked a menu item, or that opened a
    // strip whose Close takes the focus, ends here without one)
    bool keyDown;
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) keyDown = true; base.OnKeyDown(e); }
    protected override void OnKeyUp(KeyEventArgs e) { if ((e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) && keyDown) OnClick(EventArgs.Empty); keyDown = false; base.OnKeyUp(e); }
}

// A choice inside a sentence (Sentence): the value in the accent color with a small ▾; a click, Enter, Space or
// Alt+Down opens the choices (the page shows the menu: Click). Read by screen readers as "<setting>: <value>".
class LinkPick : Drawn
{
    public string Setting;
    public string[] Labels = new string[0];
    public int Index = -1;
    protected internal override string AccessValue() { return Index >= 0 && Index < Labels.Length ? Labels[Index] : null; }
    protected internal override string AccessAction() { return "Open"; }
    public string Mark;   // a search: marked in its words (Marks)
    public LinkPick(string setting, string[] labels, int index, Font font)
    {
        Setting = setting; Labels = labels; Index = index; Font = font;
        TabStop = true;
        AccessibleRole = AccessibleRole.ComboBox;
        Fit();
    }
    public string Value { get { return Index >= 0 && Index < Labels.Length ? Labels[Index] : ""; } }
    static int Arrow { get { return Theme.Px(Space.S + 6); } }   // the ▾ and the gap before it
    public void Fit()
    {
        Text = Value;
        AccessibleName = Setting + ": " + Value;
        var s = Theme.Measure(Value, Font, Words.Flags);
        Size = new Size(s.Width + Arrow + Theme.Px(Space.XS), s.Height + Theme.Px(Space.XS));
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var f = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        Color c = !Enabled ? Theme.Faint : hot ? ControlPaint.Light(Theme.Accent, 0.4f) : Theme.Accent;
        int x = Theme.Px(Space.XS) / 2, top = Theme.Px(Space.XS) / 2;
        TextRenderer.DrawText(g, Value, Font, new Point(x, top), c, f);
        Marks.Draw(g, Value, Mark, Font, new Rectangle(x, top, Width, Height), f);
        int w = Theme.Measure(Value, Font, f).Width;
        Theme.Smooth(g);
        float ax = x + w + Theme.Px(Space.S), ay = top + Font.Height * 0.55f, aw = Theme.Px(6);
        using (var b = new SolidBrush(c)) g.FillPolygon(b, new[] { new PointF(ax - aw / 2, ay - aw / 4), new PointF(ax + aw / 2, ay - aw / 4), new PointF(ax, ay + aw / 3) });
        g.SmoothingMode = SmoothingMode.None;
        // a dotted line under the value: it reads as something to click, not as a link away
        using (var pen = new Pen(Color.FromArgb(hot ? 220 : 120, c), Theme.Px(1)) { DashStyle = DashStyle.Dot })
            g.DrawLine(pen, x, Height - Theme.Px(3), x + w, Height - Theme.Px(3));
        if (Focused && ShowFocusCues)
        {
            Theme.Smooth(g);
            using (var p = Theme.Round(new Rectangle(Theme.Px(1), Theme.Px(1), Width - 1 - Theme.Px(2), Height - 1 - Theme.Px(2)), Theme.Px(Radius.Control)))   // (inset: a pen on the edge is half cut off)
            using (var pen = new Pen(Theme.Accent, Theme.Px(1.5f))) g.DrawPath(pen, p);
        }
    }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override bool IsInputKey(Keys k) { return k == Keys.Enter || k == Keys.Space || k == (Keys.Alt | Keys.Down) || k == Keys.F4 || base.IsInputKey(k); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.F4 || (e.Alt && e.KeyCode == Keys.Down)) { e.Handled = true; OnClick(EventArgs.Empty); }
        if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) keyDown = true;
        base.OnKeyDown(e);
    }
    bool keyDown;   // (as TextLink: the Enter that picked from the menu ends here without its key-down)
    protected override void OnKeyUp(KeyEventArgs e) { if ((e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) && keyDown) OnClick(EventArgs.Empty); keyDown = false; base.OnKeyUp(e); }
}

// A timer that ticks once per screen refresh (a Windows timer ticks about 64 times a second whatever the monitor
// does: at 144 Hz, some frames showed the same step and others skipped one, and scrolling looked uneven). A thread
// waits for each refresh (DwmFlush) and asks the window for one step; a step still waiting to run when the next
// refresh comes isn't asked twice. Where the wait can't be had, about 120 a second by the clock.
class FrameTimer : IDisposable
{
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmFlush();
    readonly Control ui;
    readonly AutoResetEvent wake = new AutoResetEvent(false);
    volatile bool on, posted, dead, noDwm;
    // a step asked for is waited for (Windows' short sleeps last a whole 16 ms tick); not run within a quarter second,
    // it was lost as the window went, and is asked again
    readonly AutoResetEvent ran = new AutoResetEvent(false);
    Thread thread;
    public event EventHandler Tick;
    public bool Enabled { get { return on; } }
    public FrameTimer(Control ui) { this.ui = ui; ui.Disposed += delegate { Dispose(); }; }
    public void Start()
    {
        if (dead) return;
        on = true;
        if (thread == null) { thread = new Thread(Run) { IsBackground = true, Name = "frames" }; thread.Start(); }
        wake.Set();
    }
    public void Stop() { on = false; }
    public void Dispose()
    {
        if (dead) return;
        dead = true; on = false;
        if (thread == null) { wake.Dispose(); ran.Dispose(); }
        else try { wake.Set(); ran.Set(); } catch (ObjectDisposedException) { }   // (the thread frees them as it ends: it may have already)
    }
    void Run()
    {
        var sw = Stopwatch.StartNew();
        double last = 0;
        while (!dead)
        {
            if (!on) { wake.WaitOne(); continue; }
            // the last step not run yet: waited for (briefly), not asked again
            bool waited = false;
            if (!noDwm) try { waited = DwmFlush() == 0; } catch { noDwm = true; }
            // (the wait came back at once, or there is none: a pause, so it doesn't spin)
            double now = sw.Elapsed.TotalMilliseconds;
            if (!waited || now - last < 2) Thread.Sleep(waited ? 2 : 8);
            last = sw.Elapsed.TotalMilliseconds;
            if (dead) break;
            // the last step still running: waited for, and the next asked for at the refresh after it. (Asked for the
            // moment it was done, a step was always waiting in the window's queue, and Windows hands a window what is
            // queued that way before the mouse and keyboard: the wheel's notches waited until the glide had ended, and
            // the page went on moving by itself after the wheel had stopped.)
            if (posted) { ran.WaitOne(250); posted = false; if (dead) break; continue; }
            if (!on) continue;
            ran.Reset();   // (one left from a step already counted)
            posted = true;
            try
            {
                if (ui.IsHandleCreated && !ui.IsDisposed)
                    ui.BeginInvoke((MethodInvoker)delegate
                    {
                        try { if (on && !dead && Tick != null) Tick(this, EventArgs.Empty); }
                        finally { posted = false; if (!dead) try { ran.Set(); } catch (ObjectDisposedException) { } }
                    });
                else posted = false;
            }
            catch (InvalidOperationException) { posted = false; }   // (the window went meanwhile)
        }
        wake.Dispose(); ran.Dispose();
    }
}
