// The Wallpaper page's pinned header (LoopscapeSettings.cs MakeSticky): the card lit by the playing wallpaper's
// picture, and what's playing in letters as big as their space allows.
// Build: build\build.ps1. C# 5 syntax only.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

partial class SettingsForm
{
    // A card with a picture on it that shines: each part of the picture lights the card around it, less the farther
    // away. Drawn once and kept with the card (CardPanel), until the picture or the size changes.
    class LitCard : CardPanel
    {
        public string ImagePath, Style;   // as PictureFrame's
        public Rectangle Picture;         // where it is on the card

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
        readonly string lead, name;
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
            this.lead = lead; this.name = name;
            family = BigName.FontFamily; style = BigName.Style;
            Bounds = bounds;
            AccessibleRole = AccessibleRole.StaticText;
            Text = AccessibleName = lead == null ? name : lead + " " + name;
            Fit();
            wide.Clear();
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
            e.Graphics.DrawImageUnscaled(cache, 0, 0);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && cache != null) { cache.Dispose(); cache = null; }
            base.Dispose(disposing);
        }
    }
}
