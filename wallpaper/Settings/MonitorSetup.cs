using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

// ================= Monitor setup =================
// Opened from the Wallpaper page (Monitors > Setup). The monitors as Windows arranges them, each showing its
// wallpaper; click one to pick what it shows. While spanning, one wallpaper goes over all of them: a style's
// panorama (styles\32x9-<h>p\<style>.jpg, a picture Loopscape makes of each it has) when it has one, else its 16:9
// picture stretched over them. Pointing at a style in the grid shows it on the map before it's picked.
partial class SettingsForm
{
    int setupMonitor;   // the monitor picked on the map (0: the main one)
    static string[] mapWas; static string mapWasSpan; static bool mapWasWhole;   // what the map showed last (not a style pointed at)
    static object[] mapFade;   // the fade running: { pictures, span picture, span whole, began, ms }

    static bool Spanning(Dictionary<string, string> ini)
    {
        string v;
        v = ini.TryGetValue("spanMonitors", out v) ? v.Trim().ToLowerInvariant() : "";
        return v == "true" || v == "1" || v == "yes";
    }

    // Styles shown whole on each monitor even while spanning (Loopscape's MonitorSize.cs WholePictureStyles); the
    // bouncing logo too, unless it has a panorama (WholePictureOnly)
    static readonly HashSet<string> WholeEach = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "crt", "radar", "eclipse", "moon", "rings" };
    static bool ShownWholeEach(string style, string panorama) { return WholeEach.Contains(style) || (panorama == null && style == "bounce"); }

    // The picture of a style's panorama for monitors this size together, or null: the smallest that fills them, else
    // the largest (as Loopscape picks: Mpv.cs PickHeight); none for a surface not wide enough (2.5:1)
    // (looked up once a build: a page's tiles, its map and hovering over them all ask, each a look through the folders)
    static readonly Dictionary<string, string> panoramaSeen = new Dictionary<string, string>();
    static int panoramaSeenAt;
    static string PanoramaStill(string style, int sw, int sh)
    {
        if (sh <= 0 || sw < 2.5 * sh || WholeEach.Contains(style)) return null;
        if (unchecked(Environment.TickCount - panoramaSeenAt) > 2000) { panoramaSeen.Clear(); panoramaSeenAt = Environment.TickCount; }
        string key = style + "|" + sw + "x" + sh, seen;
        if (panoramaSeen.TryGetValue(key, out seen)) return seen;
        return panoramaSeen[key] = FindPanoramaStill(style, sw, sh);
    }
    static string FindPanoramaStill(string style, int sw, int sh)
    {
        var found = new SortedDictionary<int, string>();
        try
        {
            foreach (string d in Directory.GetDirectories(Files.Styles))
            {
                var m = Regex.Match(Path.GetFileName(d), "^32x9-([1-9][0-9]{2,3})p$");
                string jpg = Path.Combine(d, style + ".jpg");
                if (m.Success && File.Exists(jpg) && File.Exists(Path.ChangeExtension(jpg, ".mp4"))) found[int.Parse(m.Groups[1].Value)] = jpg;
            }
        }
        catch { }
        if (found.Count == 0) return null;
        int need = (int)Math.Ceiling(Math.Max(sh, sw * 9 / 32.0));
        foreach (var kv in found) if (kv.Key >= need) return kv.Value;
        return found.Last().Value;
    }

    // The map: monitors where Windows puts them, scaled to fit
    class MonitorMap : Drawn
    {
        // text centred by the shape of its letters (a font's line box has room above and below them, so text
        // centred by it sits low or high in a circle)
        // Where a shape's ink balances across (the mean of its covered pixels, drawn 8 times larger), kept per text and font
        static readonly Dictionary<string, float> weights = new Dictionary<string, float>();
        static float WeightX(System.Drawing.Drawing2D.GraphicsPath path, RectangleF ink, string key)
        {
            float off;
            if (!weights.TryGetValue(key, out off))
            {
                off = ink.Width / 2f;
                const int k = 8;
                int w = Math.Max(1, (int)Math.Ceiling(ink.Width * k) + 2), h = Math.Max(1, (int)Math.Ceiling(ink.Height * k) + 2);
                try
                {
                    using (var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    using (var g = Graphics.FromImage(bmp))
                    using (var p = (System.Drawing.Drawing2D.GraphicsPath)path.Clone())
                    using (var m = new System.Drawing.Drawing2D.Matrix())
                    {
                        m.Scale(k, k); m.Translate(-ink.X + 1f / k, -ink.Y + 1f / k);
                        p.Transform(m);
                        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        g.FillPath(Brushes.White, p);
                        var data = bmp.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        byte[] px;
                        try { px = new byte[data.Stride * h]; System.Runtime.InteropServices.Marshal.Copy(data.Scan0, px, 0, px.Length); }
                        finally { bmp.UnlockBits(data); }
                        double sum = 0, sx = 0;
                        for (int y = 0; y < h; y++)
                            for (int x = 0; x < w; x++) { int a = px[y * data.Stride + x * 4 + 3]; sum += a; sx += a * (x + 0.5); }
                        if (sum > 0) off = (float)(sx / sum) / k - 1f / k;
                    }
                }
                catch { }
                weights[key] = off;
            }
            return ink.X + off;
        }

        static void DrawCentred(Graphics g, string text, Font font, Rectangle box, Color color)
        {
            try
            {
                using (var path = new System.Drawing.Drawing2D.GraphicsPath())
                {
                    float em = font.SizeInPoints * g.DpiY / 72f;
                    path.AddString(text, font.FontFamily, (int)font.Style, em, PointF.Empty, StringFormat.GenericTypographic);
                    var ink = path.GetBounds();
                    // across: by its weight (a 1's flag makes its outline wider than where it looks to sit); down: by
                    // its outline (a digit's weight is low, which would lift it)
                    float cx = WeightX(path, ink, text + "|" + font.Name + "|" + em + "|" + font.Style);
                    using (var m = new System.Drawing.Drawing2D.Matrix())
                    {
                        m.Translate(box.X + box.Width / 2f - cx, box.Y + box.Height / 2f - (ink.Y + ink.Height / 2f));
                        path.Transform(m);
                    }
                    var was = g.SmoothingMode;
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using (var b = new SolidBrush(color)) g.FillPath(b, path);
                    g.SmoothingMode = was;
                }
            }
            catch { TextRenderer.DrawText(g, text, font, box, color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix); }
        }

        public List<int[]> Monitors;          // { x, y, width, height, primary } in Loopscape's order
        public string[] Pictures;             // each monitor's picture (not spanning)
        public string SpanPicture;            // the one picture over all of them (spanning), or null
        public bool SpanWhole;                // spanning, but each shows the whole picture (a test card, a planet)
        public int Picked = -1;               // the monitor picked (-1: none, while spanning)
        public bool All;                      // all of them picked as one (extended)
        public Action<int> Pick;
        public bool Stage;                    // in the Wallpaper page's header: the monitors alone (no panel or margin), large pictures, small numbers in a corner
        public Rectangle Union { get { Rectangle u; Layout(out u); return u; } }   // all of them together
        // what it shows, main monitor first (none: null)
        public string[] Shown { get { return SpanPicture != null ? new[] { SpanPicture } : Pictures ?? new string[0]; } }
        // (in the header what changes fades with the rest of it: Hold first, then Fade)
        Fading fade;
        public void Hold() { Fading.Hold(ref fade, cache); }
        public void Fade(float t) { Fading.Fade(ref fade, t); }
        // (large: the small one meanwhile, so it isn't blank while the big one loads)
        // (and only with few pictures: the large ones kept are few)
        Image Pic(string p)
        {
            string s;
            if (p != null && Styles.TryGetValue(p, out s)) return Previews.Has(s) ? Previews.First(s) : null;
            return Stage && LargeOk() ? (Thumbs.Get(p, true) ?? Thumbs.Get(p)) : Thumbs.Get(p);
        }
        public Dictionary<string, string> Styles = new Dictionary<string, string>();   // pictures not on this PC, and the wallpaper whose preview shows instead
        public bool LargeOk() { return SpanPicture != null || Pictures == null || Pictures.Where(x => x != null).Distinct().Count() <= 3; }
        Rectangle[] boxes;
        // a fade from what the monitors showed before (as the wallpaper fades: Loopscape's wallscreens.txt)
        string[] fromPictures; string fromSpan; bool fromSpanWhole;
        DateTime fadeStart; int fadeMs;
        Timer fadeTimer;

        public MonitorMap() { TabStop = true; }
        // each monitor a part a screen reader can find, pick (Pick) and read
        protected internal override int PartCount() { return Monitors == null ? 0 : Monitors.Count; }
        protected internal override Rectangle PartBounds(int i)
        {
            if (Monitors == null || Monitors.Count == 0) return Rectangle.Empty;
            Rectangle u; Layout(out u);
            return i < boxes.Length ? boxes[i] : Rectangle.Empty;
        }
        protected internal override string PartName(int i) { return "Monitor " + (i + 1) + (i < Monitors.Count && Monitors[i][4] == 1 ? ", main" : ""); }
        protected internal override AccessibleRole PartRole { get { return Pick != null ? AccessibleRole.RadioButton : AccessibleRole.Graphic; } }
        protected internal override AccessibleStates PartStates(int i) { return i == Picked || All ? AccessibleStates.Selected | AccessibleStates.Checked : AccessibleStates.None; }
        protected internal override void PartPress(int i) { if (Pick != null) Pick(i); }
        protected internal override string AccessAction() { return null; }   // (its monitors are picked, not the map)

        public void FadeFrom(string[] pictures, string span, bool spanWhole, DateTime start, int ms)
        {
            fromPictures = pictures; fromSpan = span; fromSpanWhole = spanWhole;
            fadeStart = start; fadeMs = ms;
            if (fadeTimer == null)
            {
                fadeTimer = new Timer { Interval = 16 };
                fadeTimer.Tick += delegate { if (FadeLeft() <= 0) { fadeTimer.Stop(); fromPictures = null; fromSpan = null; } Invalidate(); };
            }
            fadeTimer.Start();
        }
        double FadeLeft() { return fadeMs <= 0 ? 0 : Math.Max(0, 1 - (DateTime.Now - fadeStart).TotalMilliseconds / fadeMs); }
        protected override void Dispose(bool disposing)
        {
            if (disposing && fadeTimer != null) fadeTimer.Dispose();
            if (disposing && cache != null) { cache.Dispose(); cache = null; }
            if (disposing) Fading.Fade(ref fade, 1);
            base.Dispose(disposing);
        }

        // monitor i's picture: its part of one picture over all of them (spanning, cropped to the monitors' shape as
        // Loopscape plays it), else its own
        void DrawPicture(Graphics g, int i, Rectangle union, string[] pictures, string spanPicture, bool spanWhole, int alpha)
        {
            var r = boxes[i];
            Image span = spanPicture != null && !spanWhole ? Pic(spanPicture) : null;
            if (span == null)
            {
                Thumbs.DrawCover(g, Pic(spanPicture ?? (pictures != null && i < pictures.Length ? pictures[i] : null)), r, Theme.Px(4), alpha);
                return;
            }
            using (var clip = Theme.Round(r, Theme.Px(4)))
            {
                var old = g.Clip;
                g.SetClip(clip, CombineMode.Intersect);
                float f = Math.Max((float)union.Width / span.Width, (float)union.Height / span.Height);
                float w = span.Width * f, h = span.Height * f;
                var dest = Rectangle.Round(new RectangleF(union.X + (union.Width - w) / 2, union.Y + (union.Height - h) / 2, w, h));
                if (alpha >= 255) g.DrawImage(span, dest);
                else g.DrawImage(span, dest, 0, 0, span.Width, span.Height, GraphicsUnit.Pixel, Thumbs.Look(alpha, false));
                g.Clip = old;
                old.Dispose();
            }
        }

        void Layout(out Rectangle union)
        {
            int l = Monitors.Min(m => m[0]), t = Monitors.Min(m => m[1]);
            int r = Monitors.Max(m => m[0] + m[2]), b = Monitors.Max(m => m[1] + m[3]);
            int pad = Stage ? 0 : Theme.Px(28);
            float f = Math.Min((Width - 2f * pad) / (r - l), (Height - 2f * pad) / (b - t));
            int ox = (int)((Width - (r - l) * f) / 2), oy = (int)((Height - (b - t) * f) / 2);
            int gap = Theme.Px(3);   // (a hair between monitors that touch, as in Windows' own)
            boxes = Monitors.Select(m => new Rectangle(ox + (int)((m[0] - l) * f) + gap, oy + (int)((m[1] - t) * f) + gap,
                                                       (int)(m[2] * f) - 2 * gap, (int)(m[3] * f) - 2 * gap)).ToArray();
            union = new Rectangle(ox, oy, (int)((r - l) * f), (int)((b - t) * f));
        }

        int At(Point p)
        {
            if (boxes == null) return -1;
            for (int i = 0; i < boxes.Length; i++) if (boxes[i].Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Cursor = Pick != null && At(e.Location) >= 0 ? Theme.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            int i = At(e.Location);
            if (i >= 0 && Pick != null) Pick(i);
            base.OnMouseClick(e);
        }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Pick != null && Picked >= 0 && (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right))
                Pick((Picked + (e.KeyCode == Keys.Right ? 1 : Monitors.Count - 1)) % Monitors.Count);
            base.OnKeyDown(e);
        }

        // At rest it's drawn once into a picture and that is shown again: scrolling redraws the page at every step, and
        // scaling its big pictures each time took longer than a frame. Fading, or with no solid color behind it to
        // draw on, it's drawn as it is.
        Bitmap cache; string cacheKey; Image[] cacheImgs;
        // (in the header its picture is see-through around the monitors, over the lit card)
        protected override void OnPaintBackground(PaintEventArgs e) { if (Stage || !CanCache()) base.OnPaintBackground(e); }
        bool CanCache() { return fromPictures == null && fromSpan == null && Parent != null && Parent.BackColor.A == 255 && Width > 0 && Height > 0; }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (!CanCache()) { PaintMap(e.Graphics); return; }
            string key = string.Join("|", new[] { Width + "x" + Height, SpanPicture ?? "", SpanWhole + "", Picked + "", All + "", hot + "",
                                                  Pictures == null ? "" : string.Join(",", Pictures), Monitors == null ? "" : MonitorsKey(),
                                                  (Focused && ShowFocusCues) + "", Enabled + "", Stage + "", Parent.BackColor.ToArgb() + "",
                                                  Theme.Accent.ToArgb() + "", Font.Name + Font.Size, e.Graphics.DpiY + "" });
            // (a picture that has arrived since, or its large one: drawn again)
            var imgs = new List<Image>();
            if (SpanPicture != null) imgs.Add(Pic(SpanPicture));
            if (Pictures != null) foreach (var p in Pictures) imgs.Add(p == null ? null : Pic(p));
            bool same = cache != null && key == cacheKey && cacheImgs != null && cacheImgs.Length == imgs.Count;
            for (int i = 0; same && i < imgs.Count; i++) same = ReferenceEquals(imgs[i], cacheImgs[i]);
            if (!same)
            {
                if (cache != null) cache.Dispose();
                cache = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                cache.SetResolution(e.Graphics.DpiX, e.Graphics.DpiY);   // (its numbers the size they'd be drawn straight on)
                using (var g = Graphics.FromImage(cache)) { g.Clear(Stage ? Color.Transparent : Parent.BackColor); PaintMap(g); }
                cacheKey = key; cacheImgs = imgs.ToArray();
            }
            e.Graphics.DrawImageUnscaled(fade != null ? fade.Show(cache) : cache, 0, 0);
        }
        string MonitorsKey() { return string.Join(";", Monitors.Select(m => string.Join(",", m.Select(v => v.ToString()).ToArray())).ToArray()); }
        void PaintMap(Graphics g)
        {
            Theme.Smooth(g);
            if (!Stage)
                using (var p = Theme.Round(new Rectangle(0, 0, Width - 1, Height - 1), Theme.Px(8)))
                using (var b = new SolidBrush(Theme.Card)) g.FillPath(b, p);
            if (Monitors == null || Monitors.Count == 0) return;
            Rectangle union;
            Layout(out union);
            double left = fromPictures != null || fromSpan != null ? FadeLeft() : 0;
            for (int i = 0; i < boxes.Length; i++)
            {
                var r = boxes[i];
                // fading: the old picture, and the new one over it, more of it as the wallpaper fades
                string was = fromSpan ?? (fromPictures != null && i < fromPictures.Length ? fromPictures[i] : null);
                string now = SpanPicture ?? (Pictures != null && i < Pictures.Length ? Pictures[i] : null);
                bool fades = left > 0 && (was != now || (fromSpan != null) != (SpanPicture != null) || fromSpanWhole != SpanWhole);
                if (fades) DrawPicture(g, i, union, fromPictures, fromSpan, fromSpanWhole, 255);
                DrawPicture(g, i, union, Pictures, SpanPicture, SpanWhole, fades ? (int)Math.Round(255 * (1 - left)) : 255);
                bool picked = i == Picked || All;
                using (var p = Theme.Round(r, Theme.Px(4)))
                using (var pen = new Pen(i == Picked ? Theme.Accent : Color.FromArgb(70, 255, 255, 255), Theme.Px(i == Picked ? 3 : 1))) g.DrawPath(pen, p);   // (all of them: one outline, below)
                // its number, as in Windows' own
                string n = (i + 1).ToString();
                int d = Theme.Px(Stage ? 22 : 34);
                // (the header: a small one in the corner, so the picture shows)
                var c = Stage ? new Rectangle(r.X + Theme.Px(8), r.Y + Theme.Px(8), d, d) : new Rectangle(r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
                using (var b = new SolidBrush(Color.FromArgb(picked ? 230 : 170, picked ? Theme.Accent : Color.FromArgb(14, 15, 19)))) g.FillEllipse(b, c);
                DrawCentred(g, n, Stage ? Theme.Small : Theme.Head, c, picked ? Theme.OnAccent : Theme.Text);
            }
            if (All)
                using (var p = Theme.Round(Rectangle.Inflate(union, Theme.Px(2), Theme.Px(2)), Theme.Px(6)))
                using (var pen = new Pen(Theme.Accent, Theme.Px(3))) g.DrawPath(pen, p);
            if (Focused && ShowFocusCues)
                using (var p = Theme.Round(new Rectangle(Theme.Px(3), Theme.Px(3), Width - 1 - Theme.Px(6), Height - 1 - Theme.Px(6)), Theme.Px(6)))
                using (var pen = new Pen(Color.White, Theme.Px(1.5f))) g.DrawPath(pen, p);
        }
    }

    // Choices side by side in one bar, the one in force lit (Match monitor 1 | Any other style | Pick a style).
    // Click one, or move with the arrow keys and press Enter or Space. Choose: the index and where it is on screen.
    class Segments : Drawn
    {
        public string[] Items;
        public int Selected, Focus;
        public Action<int, Rectangle> Choose;
        Rectangle[] parts;
        int hotPart = -1;
        public Segments(string[] items, int selected)
        {
            Items = items; Selected = Focus = selected; TabStop = true;
            AccessibleRole = AccessibleRole.PageTabList;
            int pad = Theme.Px(14), gap = Theme.Px(2), x = Theme.Px(3);
            parts = new Rectangle[items.Length];
            for (int i = 0; i < items.Length; i++)
            {
                int w = Theme.Measure(items[i], Theme.Body, TextFormatFlags.NoPrefix).Width + 2 * pad;   // (measured as drawn: without a surface, bundled fonts measure wide)
                parts[i] = new Rectangle(x, Theme.Px(3), w, Theme.Px(28));
                x += w + gap;
            }
            Size = new Size(x - gap + Theme.Px(3), Theme.Px(34));
            Text = AccessibleName = items[selected];
        }
        int At(Point p) { for (int i = 0; i < parts.Length; i++) if (parts[i].Contains(p)) return i; return -1; }
        protected internal override AccessibleRole DefaultRole { get { return AccessibleRole.Grouping; } }
        protected internal override int PartCount() { return parts == null ? 0 : parts.Length; }
        protected internal override Rectangle PartBounds(int i) { return parts[i]; }
        protected internal override string PartName(int i) { return Items[i]; }
        protected internal override AccessibleStates PartStates(int i)
        {
            return (i == Selected ? AccessibleStates.Selected | AccessibleStates.Checked : AccessibleStates.None) | (Focused && i == Focus ? AccessibleStates.Focused : AccessibleStates.None);
        }
        protected internal override void PartPress(int i) { Fire(i); }
        protected internal override string AccessAction() { return null; }   // (its choices are pressed, not the bar)
        void Fire(int i) { if (Choose != null && i >= 0) Choose(i, RectangleToScreen(parts[i])); }
        protected override void OnMouseMove(MouseEventArgs e) { int h = At(e.Location); if (h != hotPart) { hotPart = h; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { hotPart = -1; base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e) { Focus = Math.Max(0, At(e.Location)); Fire(At(e.Location)); base.OnMouseClick(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || k == Keys.Enter || k == Keys.Space || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right)
            {
                Focus = (Focus + (e.KeyCode == Keys.Right ? 1 : Items.Length - 1)) % Items.Length;
                AccessibleName = Text = Items[Focus];
                Invalidate();
            }
            else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) Fire(Focus);
            base.OnKeyDown(e);
        }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Focus = Selected; Invalidate(); base.OnLostFocus(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Smooth(g);
            using (var p = Theme.Round(new Rectangle(0, 0, Width - 1, Height - 1), Theme.Px(7)))
            using (var b = new SolidBrush(Theme.Card)) g.FillPath(b, p);
            for (int i = 0; i < parts.Length; i++)
            {
                bool sel = i == Selected;
                if (sel || i == hotPart)
                    using (var p = Theme.Round(parts[i], Theme.Px(5)))
                    using (var b = new SolidBrush(sel ? Theme.Accent : Theme.Hover)) g.FillPath(b, p);
                if (i == Focus && Focused && ShowFocusCues)
                    using (var p = Theme.Round(Rectangle.Inflate(parts[i], -1, -1), Theme.Px(5)))
                    using (var pen = new Pen(Color.White, Theme.Px(1.5f))) g.DrawPath(pen, p);
                TextRenderer.DrawText(g, Items[i], Theme.Body, parts[i], sel ? Theme.OnAccent : Theme.Text,
                                      TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }
    }

    // The styles a monitor can show: those on this PC, each with a small picture; the one it shows ticked
    DarkMenu MonitorMenu(string key, string cur, Action<string> preview)
    {
        var m = new DarkMenu();
        m.ImageScalingSize = new Size(Theme.Px(48), Theme.Px(27));
        var styles = new List<string>();
        foreach (string s in StyleInfo.Day.Concat(StyleInfo.Night).Concat(StyleInfo.Yours()).Concat(new[] { "gradient" }))
            if ((s == "gradient" || StyleInfo.OnDisk(s)) && !styles.Contains(s)) styles.Add(s);
        foreach (string s in styles.OrderBy(x => StyleInfo.Pretty(x), StringComparer.CurrentCultureIgnoreCase))
        {
            string id = s;
            var item = m.Add(StyleInfo.Pretty(s), delegate { if (cur != id && Set("ini", key, id)) RebuildSoon(); });
            item.Checked = cur == s;
            string still = StillOf(s);
            var img = File.Exists(still) ? Thumbs.Get(still) : null;
            if (img != null) item.Image = img;
            item.MouseEnter += delegate { preview(id); };
        }
        m.Closed += delegate { preview(null); };
        return m;
    }

    // ---- on the Wallpaper page ----
    void MonitorsRow(List<int[]> monitors, bool spanning)
    {
        var setup = Button("Setup", delegate { setupMonitor = 0; ShowPage("Monitors"); });
        setup.Name = "btn:Wallpaper:Setup";
        setup.AccessibleName = "Monitor setup";
        Row("Monitor setup", monitors.Count + " monitors" + (spanning ? ", one wallpaper over all" : ""), setup, null);
    }

    void BuildMonitorSetup()
    {
        BackButton("Wallpaper", delegate { ShowPage("Wallpaper"); });
        PageTitle("Monitor setup");
        var monitors = MonitorList();
        if (monitors.Count < 2) { AddText("Only one monitor is connected", Theme.Sub); return; }
        bool spanning = Spanning(ini);
        var st = Files.ReadPairs(Path.Combine(Files.State, "wallstatus.txt"));
        string main = PlayingStyle(st);
        if (main.Length == 0) main = WallMode() == "rotate" ? "" : WallMode();
        // what each monitor shows now (Loopscape says: wallscreens.txt, screens=), else what's picked for it
        string screensFile = Path.Combine(Files.State, "wallscreens.txt");
        var sc = Files.ReadPairs(screensFile);
        string screensV, fadeV;
        string[] screens = sc.TryGetValue("screens", out screensV) ? screensV.Split(',') : new string[0];
        if (setupMonitor >= monitors.Count) setupMonitor = 0;

        // the picture on monitor i: what it plays now, or what's picked for it
        Func<int, string> shownOn = i =>
        {
            if (i < screens.Length && screens[i].Length > 0) return screens[i] == "loop" ? "gradient" : screens[i];
            if (i == 0) return main;
            string pick = IniValue("monitor" + (i + 1), "same").ToLowerInvariant();
            return pick == "same" || pick == "different" ? main : pick;
        };

        var map = new MonitorMap
        {
            Name = "monitors:map", Monitors = monitors, Location = new Point(x0, y), Size = new Size(width, Theme.Px(250)),
            AccessibleRole = AccessibleRole.Grouping,
        };
        // (read out: which one is picked; the arrow keys pick another)
        map.Text = map.AccessibleName = spanning ? "Monitors, one wallpaper over all" : "Monitors, monitor " + (setupMonitor + 1) + " of " + monitors.Count + " picked";
        Action<string> showStyle = null;   // the map with this style on the picked monitor (or over all), or as it is (null)
        showStyle = s =>
        {
            if (spanning)
            {
                string still = s ?? main;
                int l = monitors.Min(m => m[0]), r = monitors.Max(m => m[0] + m[2]), t = monitors.Min(m => m[1]), b = monitors.Max(m => m[1] + m[3]);
                string pano = still.Length == 0 ? null : PanoramaStill(still, r - l, b - t);
                map.SpanWhole = ShownWholeEach(still, pano);
                map.SpanPicture = still.Length == 0 ? null : (pano ?? StillOf(still));
            }
            else
            {
                map.Pictures = Enumerable.Range(0, monitors.Count).Select(i =>
                {
                    string v = s != null && i == setupMonitor ? s : shownOn(i);
                    return string.IsNullOrEmpty(v) ? null : StillOf(v);
                }).ToArray();
            }
            map.Invalidate();
        };
        showStyle(null);
        // a monitor changed since the map was last drawn: fade to it with the wallpaper (Loopscape wrote the fade's
        // length as it started; an older change, or a cut, shows at once)
        if (mapWas != null && !(mapWas.SequenceEqual(map.Pictures ?? new string[0]) && mapWasSpan == map.SpanPicture && mapWasWhole == map.SpanWhole))
        {
            int ms;
            double since = 1e9;
            try { since = (DateTime.Now - File.GetLastWriteTime(screensFile)).TotalMilliseconds; } catch { }
            if (sc.TryGetValue("fade", out fadeV) && int.TryParse(fadeV, out ms) && ms > 0 && since < ms)
            {
                // (from when the wallpaper's fade began: the map joins it there)
                mapFade = new object[] { mapWas, mapWasSpan, mapWasWhole, DateTime.Now.AddMilliseconds(-since), ms };
            }
            else mapFade = null;
        }
        // (a fade still running carries on in this map: the page may have been laid out again meanwhile)
        if (mapFade != null && DateTime.Now < (DateTime)mapFade[3] + TimeSpan.FromMilliseconds((int)mapFade[4]))
            map.FadeFrom((string[])mapFade[0], (string)mapFade[1], (bool)mapFade[2], (DateTime)mapFade[3], (int)mapFade[4]);
        mapWas = map.Pictures ?? new string[0]; mapWasSpan = map.SpanPicture; mapWasWhole = map.SpanWhole;
        if (!spanning)
        {
            map.Picked = setupMonitor;
            map.Pick = i => { setupMonitor = i; styleAskKind = styleAskId = null; focusNext = "monitors:map"; RebuildSoon(); };
        }
        content.Controls.Add(map);
        y = map.Bottom + Theme.Px(12);

        Setting("spanMonitors", "Extend wallpaper", "One picture across all monitors", new[] { "true", "On", "false", "Off" },
                () => spanning ? "true" : "false", v => Set("ini", "spanMonitors", v), null);
        map.All = spanning;

        // ---- below the line: the monitor picked (or all of them, extended) ----
        string mode = WallMode();
        string playing = PlayingStyle(st);
        int at = setupMonitor;
        string key = "monitor" + (at + 1);
        string cur = at == 0 ? null : IniValue(key, "same").ToLowerInvariant();
        groupStarted = true;   // (the heading draws the line)
        if (spanning)
        {
            Heading("All monitors");
            int l = monitors.Min(m => m[0]), r = monitors.Max(m => m[0] + m[2]), t = monitors.Min(m => m[1]), b = monitors.Max(m => m[1] + m[3]);
            string size = (r - l) + " × " + (b - t);
            if (r - l < 2.5 * (b - t)) AddText(size + " · wide versions need monitors side by side", Theme.Sub);
            else AddText(size + (main.Length > 0 && PanoramaStill(main, r - l, b - t) != null ? " · wide version" : ""), Theme.Sub);
        }
        else if (at == 0)
        {
            Heading("Monitor 1");
            AddText("Main monitor · " + monitors[0][2] + " × " + monitors[0][3], Theme.Sub);
        }
        else
        {
            Heading("Monitor " + (at + 1));
            AddText(monitors[at][2] + " × " + monitors[at][3], Theme.Sub);
            // Match monitor 1 | Any other style | Pick a style (a menu of the styles on this PC; pointing at one
            // shows it on the map)
            var seg = new Segments(new[] { "Match monitor 1", "Any other wallpaper", "Pick a wallpaper ▾" },
                                   cur == "same" ? 0 : cur == "different" ? 1 : 2) { Name = "monitors:shows" };
            seg.Choose = (i, where) =>
            {
                if (i == 2) { ShowMenuAt(MonitorMenu(key, cur, showStyle), seg, seg.PointToClient(new Point(where.Left, where.Bottom))); return; }
                string v = i == 0 ? "same" : "different";
                if (cur != v && Set("ini", key, v)) { focusNext = "monitors:shows"; RebuildSoon(); }
            };
            Row("Wallpaper", cur == "same" ? null : cur == "different" ? null : StyleInfo.Pretty(cur), seg, null);
            y += Theme.Px(10);
        }

        // the styles: pointing at one shows it on the map; clicking picks it (the main monitor's: the wallpaper)
        bool forMain = spanning || at == 0;
        var ex = Excluded();
        string state = st.ContainsKey("state") ? st["state"] : "";
        if (styleAskId != null && (styleAskKind == "remove") != StyleInfo.OnDisk(styleAskId)) styleAskKind = styleAskId = null;   // (done meanwhile)
        if (forMain && styleAskId != null) StyleAskRow(mode);   // (download or remove a style: asked here, as on the Wallpaper page)
        StyleGrid(AllStyles(), (s, tags, ts) =>
        {
            Tile t;
            if (forMain) t = StyleTile(s, mode, playing, ex, ts, state, tags);
            else
            {
                bool here = s == "gradient" || StyleInfo.OnDisk(s);
                string note = !here ? "Not downloaded" : string.Join(" · ", tags.Where(g => g != "downloaded").ToArray());
                t = new Tile(ts.Width, ts.Height)
                {
                    Name = "style:" + s, Title = StyleInfo.Pretty(s), Note = note.Length > 0 ? note : null,
                    ImagePath = File.Exists(StillOf(s)) ? StillOf(s) : null, Preview = Previews.Has(s) ? s : null,
                    Selected = cur == s, Faded = !here,
                };
                string id = s;
                t.Click += delegate { if (cur != id && Set("ini", key, id)) RebuildSoon(); };
            }
            if (spanning && PanoramaStill(s, monitors.Max(m => m[0] + m[2]) - monitors.Min(m => m[0]), monitors.Max(m => m[1] + m[3]) - monitors.Min(m => m[1])) != null)
                t.Badge = t.Badge ?? "Wide";
            string sid = s;
            t.MouseEnter += delegate { showStyle(sid); };
            t.MouseLeave += delegate { showStyle(null); };
            return t;
        });
    }
}
