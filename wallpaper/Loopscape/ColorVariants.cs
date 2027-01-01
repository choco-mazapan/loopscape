using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// ---------------- Color options for the simple styles ----------------
// Halftone ripples, Riso mountains and Halftone moon are drawn from a handful of flat colors (see styles\Render.cs). Each color
// option swaps those colors for others while the video plays, so nothing is rendered again:
//   - Every option is a 3D color lookup table (an Adobe .cube file in %USERPROFILE%\Loopscape\colors) that maps each
//     color of the original video to its new color. It is worked out from how Render.cs mixes that style's colors,
//     so dot edges, overlaps and paper grain keep their look instead of a plain hue shift.
//   - mpv applies the table on the graphics chip as it draws each frame (--image-lut, Mpv.cs): no CPU cost while
//     playing.
//   - During a crossfade both videos are mixed on the CPU anyway, so the tables are applied there too (ffmpeg's lut3d).
//   - The settings window's Colors tab shows previews made with the same tables (colors\<style>-<option>.png), and
//     colors\colors.txt lists the options for it.
// The choice is WallColors in the panel's Settings.inc (or colors= in Loopscape.ini): "halftone:ember,riso:mint".
// Besides the presets, each style takes colors of the user's own: "custom-" and the style's colors as hex codes, in its
// Model's order, joined by "-" (moon:custom-070402-6b3f1a-ffe3a8). The colors are in the option's name, so the files of
// a new choice get new names and mpv loads them afresh; files of custom colors no longer chosen are deleted.
static class ColorVariants
{
    // How a style mixes its colors, and so how a pixel of it is taken apart and put together again in other colors
    internal abstract class Model
    {
        // the color option's colors, as Render.cs would have used them
        public abstract void Map(double r, double g, double b, double[][] to, out double R, out double G, out double B);
    }

    // Dots of one color on a background (halftone, moon): each dot's color comes from a gradient, and its anti-aliased
    // edge mixes it with the background. Colors: [0] background, [1..] gradient stops at even steps from dark to light.
    // A pixel is taken apart into (place on the gradient, dot coverage) by trying every place on the gradient.
    class Dots : Model
    {
        readonly double[][] from;
        public Dots(double[][] from) { this.from = from; }
        const int Steps = 256;
        public override void Map(double r, double g, double b, double[][] to, out double R, out double G, out double B)
        {
            double[] bg = from[0];
            double best = double.MaxValue, bestT = 0, bestCov = 0;
            for (int k = 0; k < Steps; k++)
            {
                double t = k / (double)(Steps - 1);
                double[] s = Gradient(from, t);
                double dx = s[0] - bg[0], dy = s[1] - bg[1], dz = s[2] - bg[2];
                double len = dx * dx + dy * dy + dz * dz;
                double cov = len < 1e-9 ? 1 : Clamp(((r - bg[0]) * dx + (g - bg[1]) * dy + (b - bg[2]) * dz) / len);
                double er = bg[0] + cov * dx - r, eg = bg[1] + cov * dy - g, eb = bg[2] + cov * dz - b;
                // a whole dot is likelier than a dot edge of a brighter color (most pixels are inside dots)
                double e = er * er + eg * eg + eb * eb + 0.0004 * (1 - cov) * (1 - cov);
                if (e < best) { best = e; bestT = t; bestCov = cov; }
            }
            double[] nb = to[0], nt = Gradient(to, bestT);
            R = nb[0] + bestCov * (nt[0] - nb[0]); G = nb[1] + bestCov * (nt[1] - nb[1]); B = nb[2] + bestCov * (nt[2] - nb[2]);
        }
        static double[] Gradient(double[][] c, double t)
        {
            int n = c.Length - 1;   // stops 1..n
            if (n == 1) return c[1];
            double p = t * (n - 1);
            int i = Math.Min(n - 2, (int)Math.Floor(p));
            double f = p - i;
            double[] a = c[1 + i], z = c[2 + i];
            return new[] { a[0] + (z[0] - a[0]) * f, a[1] + (z[1] - a[1]) * f, a[2] + (z[2] - a[2]) * f };
        }
    }

    // Two inks printed over paper and multiplied (riso): pixel = grain * paper * mix(1, ink1, a) * mix(1, ink2, b), where
    // ink1 and ink2 are what each ink does to the paper's color (the ink as printed divided by the paper). Colors:
    // [0] paper, [1] first ink, [2] second ink, each as it looks printed on that paper.
    class Inks : Model
    {
        readonly double[][] from;
        public Inks(double[][] from) { this.from = from; }
        const int Steps = 41;
        public override void Map(double r, double g, double b, double[][] to, out double R, out double G, out double B)
        {
            double[] p = from[0], i1 = Filter(from, 1), i2 = Filter(from, 2);
            double best = double.MaxValue, ba = 0, bb = 0, bg = 1;
            for (int ia = 0; ia < Steps; ia++)
                for (int ib = 0; ib < Steps; ib++)
                {
                    double a = ia / (double)(Steps - 1), c = ib / (double)(Steps - 1);
                    double fr = p[0] * Mix(i1[0], a) * Mix(i2[0], c), fg = p[1] * Mix(i1[1], a) * Mix(i2[1], c), fb = p[2] * Mix(i1[2], a) * Mix(i2[2], c);
                    double len = fr * fr + fg * fg + fb * fb;
                    // the paper's grain makes each pixel up to a few percent darker
                    double k = len < 1e-9 ? 1 : Math.Max(0.9, Math.Min(1.04, (r * fr + g * fg + b * fb) / len));
                    double er = k * fr - r, eg = k * fg - g, eb = k * fb - b;
                    double e = er * er + eg * eg + eb * eb;
                    if (e < best) { best = e; ba = a; bb = c; bg = k; }
                }
            double[] q = to[0], j1 = Filter(to, 1), j2 = Filter(to, 2);
            R = bg * q[0] * Mix(j1[0], ba) * Mix(j2[0], bb);
            G = bg * q[1] * Mix(j1[1], ba) * Mix(j2[1], bb);
            B = bg * q[2] * Mix(j1[2], ba) * Mix(j2[2], bb);
        }
        static double Mix(double ink, double amount) { return 1 + (ink - 1) * amount; }
        static double[] Filter(double[][] c, int i)
        {
            double[] p = c[0], k = c[i];
            return new[] { Math.Min(1, k[0] / Math.Max(1e-3, p[0])), Math.Min(1, k[1] / Math.Max(1e-3, p[1])), Math.Min(1, k[2] / Math.Max(1e-3, p[2])) };
        }
    }

    static double Clamp(double v) { return v < 0 ? 0 : v > 1 ? 1 : v; }

    // "#RRGGBB" -> 0..1
    static double[] Hex(string h)
    {
        h = h.TrimStart('#');
        return new[] { Convert.ToInt32(h.Substring(0, 2), 16) / 255.0, Convert.ToInt32(h.Substring(2, 2), 16) / 255.0, Convert.ToInt32(h.Substring(4, 2), 16) / 255.0 };
    }
    static double[][] Hexes(params string[] h)
    {
        var c = new double[h.Length][];
        for (int i = 0; i < h.Length; i++) c[i] = Hex(h[i]);
        return c;
    }
    static string ToHex(double[] c)
    {
        return "#" + ((int)Math.Round(Clamp(c[0]) * 255)).ToString("X2") + ((int)Math.Round(Clamp(c[1]) * 255)).ToString("X2") +
               ((int)Math.Round(Clamp(c[2]) * 255)).ToString("X2");
    }

    public class Option
    {
        public string Id, Label;
        public double[][] Colors;   // in the order its style's Model expects
        public Option(string id, string label, double[][] colors) { Id = id; Label = label; Colors = colors; }
    }

    public class Style
    {
        public string Name;
        internal Model Model;
        public double[][] Original;
        public List<Option> Options = new List<Option>();
        // the colors a Settings tile shows for an option: indexes into its Colors
        public int[] Swatch;
    }

    // The styles with color options. The original colors are the ones Render.cs draws with; keep them in step.
    public static readonly List<Style> Styles = BuildStyles();
    static List<Style> BuildStyles()
    {
        var list = new List<Style>();

        // Render.cs: HalftonePal, dots on (0.01, 0.015, 0.03)
        var halftone = new Style { Name = "halftone", Swatch = new[] { 2, 3, 5 } };
        halftone.Original = new[] {
            new[] { 0.01, 0.015, 0.03 },
            new[] { 0.012, 0.059, 0.063 }, new[] { 0.039, 0.227, 0.235 }, new[] { 0.118, 0.498, 0.478 }, new[] { 0.561, 0.827, 0.757 },
            new[] { 0.953, 0.945, 0.871 } };
        halftone.Model = new Dots(halftone.Original);
        halftone.Options.Add(new Option("deepblue", "Deep blue", Hexes("#030408", "#03050F", "#051A4C", "#0F52A6", "#73B2E0", "#EDF2E0")));
        AddHalftoneOptions(halftone);
        list.Add(halftone);

        // Render.cs "riso" in Frame: paper (0.96, 0.93, 0.86), orange ink (1, 0.42, 0.20) and blue ink (0.18, 0.33, 0.72)
        // of the paper's color
        var riso = new Style { Name = "riso", Swatch = new[] { 0, 1, 2 } };
        riso.Original = new[] {
            new[] { 0.96, 0.93, 0.86 }, new[] { 0.96 * 1.00, 0.93 * 0.42, 0.86 * 0.20 }, new[] { 0.96 * 0.18, 0.93 * 0.33, 0.86 * 0.72 } };
        riso.Model = new Inks(riso.Original);
        riso.Options.Add(new Option("pinkteal", "Pink & teal", Hexes("#F5F0E3", "#F5437D", "#0C8491")));
        AddRisoOptions(riso);
        list.Add(riso);

        // Render.cs "moon": dot color from (0.30, 0.36, 0.56) to (0.95, 0.94, 0.86) by brightness, on (0.01, 0.015, 0.03)
        var moon = new Style { Name = "moon", Swatch = new[] { 0, 1, 2 } };
        moon.Original = new[] { new[] { 0.01, 0.015, 0.03 }, new[] { 0.30, 0.36, 0.56 }, new[] { 0.95, 0.94, 0.86 } };
        moon.Model = new Dots(moon.Original);
        moon.Options.Add(new Option("harvest", "Harvest", Hexes("#070402", "#6B3F1A", "#FFE3A8")));
        moon.Options.Add(new Option("blood", "Blood moon", Hexes("#080202", "#5C1010", "#FF9C7A")));
        moon.Options.Add(new Option("mint", "Mint", Hexes("#020605", "#1F5A52", "#D9FFF0")));
        moon.Options.Add(new Option("silver", "Silver", Hexes("#040404", "#4A4A4F", "#F5F5F5")));
        list.Add(moon);

        // make_style.py RAIN_PALETTE (as loopscape-live draws it too): letters on (0.020, 0.035, 0.039), from dim to
        // bright, its colors at 0, 1/4, 1/2, 3/4 and all the way. Each letter's edge (and its fading trail, drawn as
        // less coverage) mixes its color with the background, as Dots expects.
        var rain = new Style { Name = "code-rain", Swatch = new[] { 2, 3, 5 } };
        rain.Original = Hexes("#05090A", "#05090A", "#254D40", "#44846B", "#78BB97", "#CBE8CC");
        rain.Model = new Dots(rain.Original);
        rain.Options.Add(new Option("phosphor", "Phosphor", Hexes("#020802", "#020802", "#0A3A10", "#17761F", "#3FCB47", "#D2FFD0")));
        rain.Options.Add(new Option("amber", "Amber", Hexes("#0A0703", "#0A0703", "#3D2A0E", "#7A5418", "#C08A2E", "#F5DDA8")));
        rain.Options.Add(new Option("ice", "Ice", Hexes("#04070C", "#04070C", "#16304D", "#2D5E8C", "#64A3D0", "#D6ECFA")));
        rain.Options.Add(new Option("crimson", "Crimson", Hexes("#0A0405", "#0A0405", "#4A1418", "#8C2A2E", "#D0605A", "#F8D6CF")));
        rain.Options.Add(new Option("violet", "Violet", Hexes("#07050C", "#07050C", "#2E1A4D", "#5A3A8C", "#9A78D0", "#E6DAFA")));
        rain.Options.Add(new Option("mono", "Mono", Hexes("#070707", "#070707", "#2E2E2E", "#5C5C5C", "#9C9C9C", "#EDEDED")));
        list.Add(rain);

        // The first designs of Halftone and Riso waves, in the colors they had then.
        // Render.cs: HalftoneGlowPal, dots on (0.01, 0.015, 0.03)
        var glow = new Style { Name = "halftoneglow", Swatch = new[] { 2, 3, 5 } };
        glow.Original = new[] {
            new[] { 0.01, 0.015, 0.03 },
            new[] { 0.01, 0.02, 0.06 }, new[] { 0.02, 0.10, 0.30 }, new[] { 0.06, 0.32, 0.65 }, new[] { 0.45, 0.70, 0.88 },
            new[] { 0.93, 0.95, 0.88 } };
        glow.Model = new Dots(glow.Original);
        AddHalftoneOptions(glow);
        list.Add(glow);

        // Render.cs "risowaves": paper (0.96, 0.94, 0.89), pink ink (1, 0.28, 0.55) and teal ink (0.05, 0.55, 0.64) of the
        // paper's color
        var waves = new Style { Name = "risowaves", Swatch = new[] { 0, 1, 2 } };
        waves.Original = new[] {
            new[] { 0.96, 0.94, 0.89 }, new[] { 0.96 * 1.00, 0.94 * 0.28, 0.89 * 0.55 }, new[] { 0.96 * 0.05, 0.94 * 0.55, 0.89 * 0.64 } };
        waves.Model = new Inks(waves.Original);
        waves.Options.Add(new Option("sunrise", "Sunrise", Hexes("#F5F0E3", "#FF6C2F", "#2F5FD0")));
        AddRisoOptions(waves);
        list.Add(waves);

        return list;
    }
    // the options both halftone designs have, and both riso ones
    static void AddHalftoneOptions(Style s)
    {
        s.Options.Add(new Option("ember", "Ember", Hexes("#050302", "#0A0503", "#4A0D06", "#B8360F", "#F29A3A", "#FBE7C6")));
        s.Options.Add(new Option("forest", "Forest", Hexes("#020503", "#030A06", "#08361F", "#1F7A4D", "#8FCF9A", "#EEF4DC")));
        s.Options.Add(new Option("violet", "Violet", Hexes("#040208", "#08040F", "#2A0F52", "#7A32B0", "#E08AD0", "#FBE8F0")));
        s.Options.Add(new Option("rose", "Rose", Hexes("#060203", "#0C0406", "#4A1028", "#B23A5E", "#F2A0A8", "#FFF0E8")));
        s.Options.Add(new Option("mono", "Mono", Hexes("#030303", "#060606", "#2A2A2A", "#6E6E6E", "#BDBDBD", "#F2F2F0")));
    }
    static void AddRisoOptions(Style s)
    {
        s.Options.Add(new Option("mint", "Mint & violet", Hexes("#F5F0E3", "#00A95C", "#765BA7")));
        s.Options.Add(new Option("sunflower", "Sunflower", Hexes("#F5F0E3", "#FFB511", "#3255A4")));
        s.Options.Add(new Option("kraft", "Kraft", Hexes("#D9C3A0", "#D9452C", "#1D2F5C")));   // red ink no lighter than the paper: inks only darken it (Inks)
        s.Options.Add(new Option("mono", "Mono", Hexes("#F2F0EA", "#A0A0A0", "#2B2B2B")));
    }

    public static Style Find(string style)
    {
        foreach (var s in Styles) if (string.Equals(s.Name, style, StringComparison.OrdinalIgnoreCase)) return s;
        return null;
    }
    public static Option FindOption(string style, string id)
    {
        var s = Find(style);
        if (s == null || string.IsNullOrEmpty(id)) return null;
        foreach (var o in s.Options) if (string.Equals(o.Id, id, StringComparison.OrdinalIgnoreCase)) return o;
        return Custom(s, id);
    }

    // "custom-rrggbb-rrggbb-..." with exactly as many colors as the style has: the user's own colors, else null
    const string CustomPrefix = "custom-";
    static Option Custom(Style s, string id)
    {
        if (!IsCustom(id)) return null;
        string[] hex = id.Substring(CustomPrefix.Length).Split('-');
        if (hex.Length != s.Original.Length) return null;
        var colors = new double[hex.Length][];
        for (int i = 0; i < hex.Length; i++)
        {
            if (hex[i].Length != 6) return null;
            foreach (char c in hex[i]) if (!Uri.IsHexDigit(c)) return null;
            colors[i] = Hex(hex[i]);
        }
        return new Option(id.ToLowerInvariant(), "Custom", colors);
    }
    static bool IsCustom(string id) { return id != null && id.StartsWith(CustomPrefix, StringComparison.OrdinalIgnoreCase); }

    // "halftone:ember, riso:mint" -> { halftone: ember, riso: mint }. Unknown styles and options, and custom colors
    // that don't read as the style's number of hex codes, are left out (the style then plays in its own colors).
    public static Dictionary<string, string> Parse(string setting)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string part in (setting ?? "").Split(','))
        {
            int i = part.IndexOf(':');
            if (i <= 0) continue;
            string style = part.Substring(0, i).Trim().ToLowerInvariant(), id = part.Substring(i + 1).Trim().ToLowerInvariant();
            if (FindOption(style, id) != null) d[style] = id;
        }
        return d;
    }

    // ---------- files ----------
    public static string Folder { get { return Path.Combine(Loopscape.DataDir, "colors"); } }
    public static string CubePath(string style, string id) { return Path.Combine(Folder, style + "-" + id + ".cube"); }
    public static string PreviewPath(string style, string id) { return Path.Combine(Folder, style + "-" + id + ".png"); }
    public static string StillPath(string style, string id) { return Path.Combine(Folder, style + "-" + id + "-full.png"); }

    // The tables are 33 x 33 x 33: mpv and ffmpeg interpolate between the entries. Bump Version when a Model or the
    // table format changes, so the files on disk are made again.
    const int Size = 33;
    const string Version = "1";
    static string Stamp(Style s, Option o)
    {
        var sb = new StringBuilder("# loopscape colors v" + Version + " " + s.Name + ":" + o.Id);
        foreach (var c in s.Original) sb.Append(" " + ToHex(c));
        sb.Append(" ->");
        foreach (var c in o.Colors) sb.Append(" " + ToHex(c));
        return sb.ToString();
    }

    // The table for one option: Size^3 RGB triples, red changing fastest (the .cube order)
    static float[] BuildTable(Style s, Option o)
    {
        var t = new float[Size * Size * Size * 3];
        int n = 0;
        for (int bi = 0; bi < Size; bi++)
            for (int gi = 0; gi < Size; gi++)
                for (int ri = 0; ri < Size; ri++)
                {
                    double R, G, B;
                    s.Model.Map(ri / (double)(Size - 1), gi / (double)(Size - 1), bi / (double)(Size - 1), o.Colors, out R, out G, out B);
                    t[n++] = (float)Clamp(R); t[n++] = (float)Clamp(G); t[n++] = (float)Clamp(B);
                }
        return t;
    }

    static void WriteCube(string path, string stamp, float[] t)
    {
        var sb = new StringBuilder(t.Length * 9);
        sb.Append(stamp).Append('\n');
        sb.Append("LUT_3D_SIZE ").Append(Size).Append('\n');
        for (int i = 0; i < t.Length; i += 3)
            sb.Append(t[i].ToString("0.#####", CultureInfo.InvariantCulture)).Append(' ')
              .Append(t[i + 1].ToString("0.#####", CultureInfo.InvariantCulture)).Append(' ')
              .Append(t[i + 2].ToString("0.#####", CultureInfo.InvariantCulture)).Append('\n');
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
        if (File.Exists(path)) File.Delete(path);
        File.Move(tmp, path);
    }

    static float[] ReadCube(string path)
    {
        var t = new float[Size * Size * Size * 3];
        int n = 0;
        foreach (string line in File.ReadAllLines(path))
        {
            if (line.Length == 0 || line[0] == '#' || char.IsLetter(line[0])) continue;
            string[] p = line.Split(' ');
            if (p.Length < 3 || n + 3 > t.Length) continue;
            for (int k = 0; k < 3; k++) t[n++] = float.Parse(p[k], CultureInfo.InvariantCulture);
        }
        return n == t.Length ? t : null;
    }

    static bool CubeCurrent(string path, string stamp)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using (var r = new StreamReader(path)) return r.ReadLine() == stamp;
        }
        catch { return false; }
    }

    // Applies a table to a picture the way the graphics chip does (trilinear between the entries)
    static void ApplyTable(Bitmap bmp, float[] t)
    {
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int bytes = Math.Abs(data.Stride) * bmp.Height;
            var px = new byte[bytes];
            Marshal.Copy(data.Scan0, px, 0, bytes);
            const int N = Size - 1;
            for (int i = 0; i < bytes; i += 4)
            {
                double fb = px[i] * N / 255.0, fg = px[i + 1] * N / 255.0, fr = px[i + 2] * N / 255.0;
                int r0 = Math.Min(N - 1, (int)fr), g0 = Math.Min(N - 1, (int)fg), b0 = Math.Min(N - 1, (int)fb);
                double dr = fr - r0, dg = fg - g0, db = fb - b0;
                for (int c = 0; c < 3; c++)
                {
                    double v = 0;
                    for (int k = 0; k < 8; k++)
                    {
                        int ir = r0 + (k & 1), ig = g0 + ((k >> 1) & 1), ib = b0 + ((k >> 2) & 1);
                        double w = ((k & 1) != 0 ? dr : 1 - dr) * (((k >> 1) & 1) != 0 ? dg : 1 - dg) * (((k >> 2) & 1) != 0 ? db : 1 - db);
                        v += w * t[((ib * Size + ig) * Size + ir) * 3 + c];
                    }
                    px[i + 2 - c] = (byte)Math.Round(Clamp(v) * 255);   // BGRA in memory
                }
            }
            Marshal.Copy(px, 0, data.Scan0, bytes);
        }
        finally { bmp.UnlockBits(data); }
    }

    static void SavePng(Bitmap bmp, string path)
    {
        string tmp = path + ".tmp";
        bmp.Save(tmp, ImageFormat.Png);
        if (File.Exists(path)) File.Delete(path);
        File.Move(tmp, path);
    }

    // Preview width for the settings window's Colors tab (its picture is 416 px wide; a little more stays sharp at 125%)
    const int PreviewW = 640, PreviewH = 360;
    static Bitmap Scaled(Image src, int w, int h)
    {
        var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            using (var a = new ImageAttributes())
            {
                a.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
                g.DrawImage(src, new Rectangle(0, 0, w, h), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, a);
            }
        }
        return b;
    }

    internal static readonly object Gate = new object();   // (held too while a style's old still is replaced: Mpv.cs MakeStyleStills)

    // The table of an option if it is on disk and up to date, else null (Prepare makes it). Never waits for Prepare,
    // so the main loop can ask every few seconds.
    public static string ReadyCube(string style, string id)
    {
        var s = Find(style); var o = FindOption(style, id);
        if (s == null || o == null) return null;
        string cube = CubePath(s.Name, o.Id);
        return CubeCurrent(cube, Stamp(s, o)) ? cube : null;
    }

    // The full-size still of an option if it is on disk and up to date, else null
    public static string ReadyStill(string style, string id)
    {
        var s = Find(style); var o = FindOption(style, id);
        if (s == null || o == null) return null;
        string png = Path.Combine(Loopscape.DataDir, "styles", s.Name + ".png"), still = StillPath(s.Name, o.Id);
        try
        {
            return File.Exists(png) && File.Exists(still) && File.GetLastWriteTimeUtc(still) >= File.GetLastWriteTimeUtc(png) &&
                   CubeCurrent(CubePath(s.Name, o.Id), Stamp(s, o)) ? still : null;
        }
        catch { return null; }
    }

    // The colors picked in the settings window ("halftone:ember,..."), set by Loopscape: Prepare also makes their
    // full-size stills, so a crossfade or the battery still never has to wait for one
    public static volatile string Selected = "";

    // Runs Prepare on a low-priority background thread. Calls while it runs make it go round once more.
    static int preparing;
    static volatile bool prepareAgain;
    public static void PrepareSoon()
    {
        prepareAgain = true;
        if (Interlocked.CompareExchange(ref preparing, 1, 0) != 0) return;
        var t = new Thread(delegate ()
        {
            try
            {
                while (prepareAgain)
                {
                    prepareAgain = false;
                    Prepare();
                    foreach (var kv in Parse(Selected)) if (ReadyStill(kv.Key, kv.Value) == null) Still(kv.Key, kv.Value);
                }
            }
            finally { Interlocked.Exchange(ref preparing, 0); }
            if (prepareAgain) PrepareSoon();
        });
        t.IsBackground = true;
        t.Priority = ThreadPriority.BelowNormal;
        t.Start();
    }

    // Makes every table, preview and colors.txt that is missing or out of date, for the styles on this PC (a style's
    // first frame, styles\<style>.png, is what the previews are made from). Safe to call often: files that are up to
    // date are left alone. Returns true if something was made.
    public static bool Prepare()
    {
        lock (Gate)
        {
            bool made = false;
            try
            {
                Directory.CreateDirectory(Folder);
                made |= WriteList();
                var selected = Parse(Selected);
                foreach (var s in Styles)
                {
                    string png = Path.Combine(Loopscape.DataDir, "styles", s.Name + ".png");
                    // the presets, and the style's custom colors while they are chosen
                    string pick;
                    var custom = selected.TryGetValue(s.Name, out pick) && IsCustom(pick) ? FindOption(s.Name, pick) : null;
                    DeleteOldCustom(s, custom);
                    var options = new List<Option>(s.Options);
                    if (custom != null) options.Add(custom);
                    foreach (var o in options)
                    {
                        string cube = CubePath(s.Name, o.Id), stamp = Stamp(s, o);
                        float[] t = null;
                        if (!CubeCurrent(cube, stamp))
                        {
                            t = BuildTable(s, o);
                            WriteCube(cube, stamp, t);
                            // pictures made from an older table are out of date
                            try { File.Delete(PreviewPath(s.Name, o.Id)); } catch { }
                            try { File.Delete(StillPath(s.Name, o.Id)); } catch { }
                            made = true;
                        }
                        string prev = PreviewPath(s.Name, o.Id);
                        if (File.Exists(png) && (!File.Exists(prev) || File.GetLastWriteTimeUtc(prev) < File.GetLastWriteTimeUtc(png)))
                        {
                            if (t == null) t = ReadCube(cube);
                            if (t == null) continue;
                            // recolor at full size, then scale down: the dots' edges mix as they do on screen
                            using (var src = LoadBitmap(png))
                            {
                                ApplyTable(src, t);
                                using (var small = Scaled(src, PreviewW, PreviewH)) SavePng(small, prev);
                            }
                            made = true;
                        }
                    }
                    // the original colors' preview: the first frame, scaled the same way
                    string orig = PreviewPath(s.Name, "original");
                    if (File.Exists(png) && (!File.Exists(orig) || File.GetLastWriteTimeUtc(orig) < File.GetLastWriteTimeUtc(png)))
                    {
                        using (var src = LoadBitmap(png))
                        using (var small = Scaled(src, PreviewW, PreviewH)) SavePng(small, orig);
                        made = true;
                    }
                }
            }
            catch (Exception e) { Loopscape.LogLine("colors: " + e.Message); }
            return made;
        }
    }

    // Deletes the files of a style's custom colors, except those of `keep` (the chosen ones, or null). Each new pick of
    // custom colors has files of its own, so without this they would pile up. Files from the last few minutes stay:
    // the player keeps the colors on screen until the new table is made, and a crossfade starting meanwhile reads
    // that older table again (Mpv.cs). They go on a later round.
    static void DeleteOldCustom(Style s, Option keep)
    {
        string mine = keep != null ? s.Name + "-" + keep.Id : null;
        DateTime recent = DateTime.UtcNow.AddMinutes(-3);
        foreach (string f in Directory.GetFiles(Folder, s.Name + "-" + CustomPrefix + "*"))
        {
            string name = Path.GetFileNameWithoutExtension(f);
            if (mine != null && (string.Equals(name, mine, StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(name, mine + "-full", StringComparison.OrdinalIgnoreCase))) continue;
            try { if (File.GetLastWriteTimeUtc(f) < recent) File.Delete(f); } catch { }
        }
    }

    // A full-size first frame in the option's colors (for the widgets' colors during a crossfade, and the battery
    // still), made when first asked for. Null if the style has no first frame on this PC.
    public static string Still(string style, string id)
    {
        var s = Find(style); var o = FindOption(style, id);
        if (s == null || o == null) return null;
        lock (Gate)
        {
            try
            {
                string png = Path.Combine(Loopscape.DataDir, "styles", s.Name + ".png"), still = StillPath(s.Name, o.Id);
                if (!File.Exists(png)) return null;
                if (File.Exists(still) && File.GetLastWriteTimeUtc(still) >= File.GetLastWriteTimeUtc(png) &&
                    CubeCurrent(CubePath(s.Name, o.Id), Stamp(s, o))) return still;
                string cube = CubePath(s.Name, o.Id);
                float[] t = CubeCurrent(cube, Stamp(s, o)) ? ReadCube(cube) : null;
                if (t == null) { t = BuildTable(s, o); Directory.CreateDirectory(Folder); WriteCube(cube, Stamp(s, o), t); }
                using (var src = LoadBitmap(png))
                {
                    ApplyTable(src, t);
                    SavePng(src, still);
                }
                return still;
            }
            catch (Exception e) { Loopscape.LogLine("colors: still " + style + ":" + id + ": " + e.Message); return null; }
        }
    }

    // A 32-bit copy of a PNG that doesn't keep the file open
    static Bitmap LoadBitmap(string path)
    {
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var img = Image.FromStream(fs))
        {
            var b = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b)) g.DrawImage(img, 0, 0, img.Width, img.Height);
            return b;
        }
    }

    // colors\colors.txt, read by the settings window's Colors tab: one line per option,
    //   <style>|<option>|<label>|<swatch colors>|<all its colors, in its Model's order>
    // with "original" first for each style. The panel starts custom colors from all the colors of an option.
    // Returns true if the file changed.
    static bool WriteList()
    {
        var sb = new StringBuilder("; Color options for the settings window's Colors tab, written by Loopscape (ColorVariants.cs)\r\n");
        foreach (var s in Styles)
        {
            sb.Append(s.Name).Append("|original|Original|").Append(SwatchText(s, s.Original)).Append('|').Append(AllText(s.Original)).Append("\r\n");
            foreach (var o in s.Options)
                sb.Append(s.Name).Append('|').Append(o.Id).Append('|').Append(o.Label).Append('|').Append(SwatchText(s, o.Colors))
                  .Append('|').Append(AllText(o.Colors)).Append("\r\n");
        }
        string path = Path.Combine(Folder, "colors.txt"), text = sb.ToString();
        try { if (File.Exists(path) && File.ReadAllText(path) == text) return false; } catch { }
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return true;
    }
    static string AllText(double[][] colors)
    {
        var parts = new List<string>();
        foreach (var c in colors) parts.Add(ToHex(c));
        return string.Join(",", parts.ToArray());
    }
    static string SwatchText(Style s, double[][] colors)
    {
        var parts = new List<string>();
        foreach (int i in s.Swatch) parts.Add(ToHex(colors[i]));
        return string.Join(",", parts.ToArray());
    }
}
