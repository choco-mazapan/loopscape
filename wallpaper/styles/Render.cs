// Procedural renderer for the dithered / halftone wallpaper styles.
// Pipes raw RGB frames into ffmpeg. Every animated term is periodic in the loop phase t (0..1),
// so the last frame flows into the first (seamless loop).
//
// Usage: Render.exe <style> <out.mp4|out.png> [seconds] [fps] [ffmpeg.exe] [width] [height] [phase 0..1] [seedOffset] [formats]
//   phase/seedOffset only matter for .png stills (seedOffset 0 = the same scene as the loop video)
//   formats: comma list from VideoEncoders (default h264); with several, put {f} in the output path (riso.{f}.mp4)
//   styles: spectrum | spectrumglow | halftone | halftoneglow | bluesky | pixelclouds | tealclouds | hills | sunset | riso |
//           risowaves | city | balloons | dunes | lake | pastel | crt | shore   (light / day)
//           nightclouds | aurora | nebula | rings | eclipse | moon | pond | radar | embers | deepsea | rain | street |
//           bounce   (dark / night)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

static class Render
{
    static int W = 1920, H = 1080;

    // Video formats for the loops. Loopscape downloads the one the PC's graphics chip decodes in hardware (AV1, else
    // HEVC, else H.264), so the CPU stays idle while the wallpaper plays. Quality settings were picked to look the
    // same as the H.264 version (VMAF against a lossless render). {gop}: a keyframe every 2 s.
    static readonly Dictionary<string, string> VideoEncoders = new Dictionary<string, string> {
        { "h264", "-c:v libx264 -preset medium -crf 21 -g {gop}" },
        { "hevc", "-c:v libx265 -preset slow -crf 23 -x265-params log-level=error:keyint={gop}:min-keyint={gop} -tag:v hvc1" },
        { "av1", "-c:v libsvtav1 -preset 4 -crf 32 -g {gop} -svtav1-params tune=0" },
        // panoramas (build\make-wide-release.ps1): 10 s between keyframes keeps these wide files small
        { "av1-wide", "-c:v libsvtav1 -preset 4 -crf 40 -g 240 -svtav1-params tune=0" },
        { "hevc-wide", "-c:v libx265 -preset slow -crf 23 -x265-params log-level=error:keyint=240:min-keyint=24 -tag:v hvc1" },
        { "lossless", "-c:v libx264 -preset ultrafast -qp 0 -g {gop}" },   // reference for quality checks
    };

    // ---------- periodic value-noise fBm texture (wraps horizontally) ----------
    class Tex
    {
        int w, h; float[] d;
        public Tex(int w, int h, int seed, int baseCells, int octaves, float persistence)
        {
            this.w = w; this.h = h; d = new float[w * h];
            var rnd = new Random(seed + SeedOffset);
            float amp = 1, total = 0; int cells = baseCells;
            for (int o = 0; o < octaves; o++)
            {
                int cx = cells, cy = Math.Max(1, (int)Math.Round(cells * (double)h / w));
                var lat = new float[cx * (cy + 1)];
                for (int i = 0; i < lat.Length; i++) lat[i] = (float)rnd.NextDouble();
                for (int y = 0; y < h; y++)
                {
                    float fy = (float)y / h * cy; int y0 = (int)fy; float ty = S(fy - y0);
                    for (int x = 0; x < w; x++)
                    {
                        float fx = (float)x / w * cx; int x0 = (int)fx; float tx = S(fx - x0); int x1 = (x0 + 1) % cx;
                        float a = lat[y0 * cx + x0], b = lat[y0 * cx + x1], c = lat[(y0 + 1) * cx + x0], e = lat[(y0 + 1) * cx + x1];
                        d[y * w + x] += amp * ((a + (b - a) * tx) * (1 - ty) + (c + (e - c) * tx) * ty);
                    }
                }
                total += amp; amp *= persistence; cells *= 2;
            }
            for (int i = 0; i < d.Length; i++) d[i] /= total;
        }
        static float S(float t) { return t * t * (3 - 2 * t); }
        // u wraps (period 1), v is clamped to [0,1]
        public double Sample(double u, double v)
        {
            u -= Math.Floor(u);
            double fx = u * w, fy = Math.Max(0, Math.Min(h - 1.001, v * (h - 1)));
            int x0 = ((int)fx) % w, x1 = (x0 + 1) % w, y0 = (int)fy;
            double tx = fx - Math.Floor(fx), ty = fy - y0;
            float a = d[y0 * w + x0], b = d[y0 * w + x1], c = d[(y0 + 1) * w + x0], e = d[(y0 + 1) * w + x1];
            return (a + (b - a) * tx) * (1 - ty) + (c + (e - c) * tx) * ty;
        }
    }

    // ---------- helpers ----------
    static double Clamp(double v) { return v < 0 ? 0 : v > 1 ? 1 : v; }
    static double Smooth(double a, double b, double x) { double t = Clamp((x - a) / (b - a)); return t * t * (3 - 2 * t); }
    static double Lerp(double a, double b, double t) { return a + (b - a) * t; }
    const double TAU = Math.PI * 2;
    static readonly int[] Bayer = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
    static double BayerT(int x, int y) { return (Bayer[(y & 3) * 4 + (x & 3)] + 0.5) / 16.0; }
    static double Hash(int x, int y, int c)
    {
        unchecked
        {
            uint h = (uint)x * 374761393u + (uint)y * 668265263u + (uint)c * 2246822519u;
            h = (h ^ (h >> 13)) * 1274126177u; h ^= h >> 16;
            return (h & 0xFFFFFF) / 16777216.0;
        }
    }
    // piecewise-linear palette: stops = {pos, r, g, b, pos, r, g, b, ...} with ascending pos
    static void Palette(double[] s, double p, out double r, out double g, out double b)
    {
        int n = s.Length / 4;
        if (p <= s[0]) { r = s[1]; g = s[2]; b = s[3]; return; }
        for (int i = 0; i < n - 1; i++)
        {
            double p0 = s[i * 4], p1 = s[(i + 1) * 4];
            if (p <= p1)
            {
                double t = (p - p0) / (p1 - p0);
                r = Lerp(s[i * 4 + 1], s[i * 4 + 5], t); g = Lerp(s[i * 4 + 2], s[i * 4 + 6], t); b = Lerp(s[i * 4 + 3], s[i * 4 + 7], t);
                return;
            }
        }
        r = s[n * 4 - 3]; g = s[n * 4 - 2]; b = s[n * 4 - 1];
    }

    static Tex nA, nB;
    static int SeedOffset = 0;   // > 0 = a different arrangement of the same style (used for still wallpapers)

    // Cloud density: big slow layer + finer detail drifting the other way (both periodic in t)
    static double Cloud(double X, double v, double t)
    {
        return 0.75 * nA.Sample(X + t, v) + 0.25 * nB.Sample(X * 1.7 - t, v);
    }

    // ---------- styles ----------
    // Each style: cell size, per-cell color (+ size for halftone), and how a cell is drawn.
    static string Style, FrameStyle;
    static double[] Paper = { 0.96, 0.93, 0.86 }, Ink1 = { 1, 0.42, 0.20 }, Ink2 = { 0.18, 0.33, 0.72 };
    static int Cell;

    static readonly double[] SpectrumBand = {
        -1.7, 0.02, 0.10, 0.45,
        -1.0, 0.10, 0.45, 1.00,
        -0.35, 0.80, 0.90, 1.00,
         0.15, 1.00, 0.72, 0.30,
         0.70, 1.00, 0.30, 0.08,
         1.40, 0.45, 0.04, 0.03 };
    // halftone ripples, sea glass: deep green-black water to pale foam (ColorVariants.cs keeps a copy; keep in step)
    static readonly double[] HalftonePal = {
        0.00, 0.012, 0.059, 0.063,
        0.25, 0.039, 0.227, 0.235,
        0.50, 0.118, 0.498, 0.478,
        0.72, 0.561, 0.827, 0.757,
        1.00, 0.953, 0.945, 0.871 };
    // halftone, the first design: deep blue to pale cream (ColorVariants.cs keeps a copy; keep in step)
    static readonly double[] HalftoneGlowPal = {
        0.00, 0.01, 0.02, 0.06,
        0.25, 0.02, 0.10, 0.30,
        0.50, 0.06, 0.32, 0.65,
        0.72, 0.45, 0.70, 0.88,
        1.00, 0.93, 0.95, 0.88 };
    // spectrum: the air over a planet's edge, by height above the surface (in atmosphere thicknesses)
    static readonly double[] LimbPal = {
        -0.60, 0.010, 0.012, 0.035,
        -0.12, 0.520, 0.170, 0.060,
         0.00, 1.000, 0.820, 0.520,
         0.30, 0.520, 0.920, 1.000,
         0.85, 0.100, 0.380, 0.950,
         1.70, 0.140, 0.060, 0.420,
         3.20, 0.000, 0.000, 0.020 };
    // aurora color by height above the curtain's lower edge (in curtain heights)
    static readonly double[] AuroraPal = {
        -0.20, 0.55, 1.00, 0.75,
         0.00, 0.15, 0.95, 0.45,
         0.35, 0.08, 0.70, 0.62,
         0.75, 0.42, 0.22, 0.80,
         1.30, 0.50, 0.08, 0.50 };
    static readonly double[] NebulaPal = {   // dark violet -> pink -> pale core
        0.00, 0.035, 0.030, 0.090,
        0.30, 0.200, 0.080, 0.420,
        0.60, 0.560, 0.200, 0.720,
        0.85, 0.960, 0.450, 0.720,
        1.00, 1.000, 0.860, 0.800 };
    // nebula gas density 0..1: a slowly breathing cloud with filaments and dust lanes
    static double NebulaGas(double X, double Yn, double t)
    {
        double w = nB.Sample(X * 1.3 + t, Yn);
        double u = X * 0.85 + 0.05 * Math.Sin(TAU * t) + 0.12 * (w - 0.5);
        double d = nA.Sample(u, Clamp(Yn + 0.08 * (w - 0.5) + 0.02 * Math.Cos(TAU * t)));
        double d2 = nA.Sample(u * 2.1 + 0.5, Clamp(Yn * 1.4 - 0.2));
        double p = Smooth(0.30, 0.80, d);
        double fil = Smooth(0.52, 0.72, d2) * p;
        double dust = 1 - 0.7 * Smooth(0.55, 0.72, nB.Sample(u * 2.2 + 0.31, Yn));
        return Clamp((p * 0.85 + 0.25 * fil) * dust);
    }

    static readonly double[] SunsetSky = {
        0.00, 0.24, 0.17, 0.42,
        0.40, 0.55, 0.30, 0.55,
        0.70, 0.93, 0.48, 0.47,
        0.90, 1.00, 0.66, 0.50,
        1.00, 1.00, 0.80, 0.60 };
    static readonly double[] PastelBand = {
        -0.20, 0.62, 0.90, 0.78,
         0.00, 0.55, 0.85, 0.88,
         0.35, 0.62, 0.68, 0.95,
         0.70, 0.78, 0.66, 0.92,
         1.10, 0.97, 0.70, 0.80,
         1.50, 0.99, 0.90, 0.66 };
    static readonly double[] EmberGlow = {
        0.00, 0.010, 0.005, 0.006,
        0.30, 0.220, 0.030, 0.012,
        0.60, 0.720, 0.170, 0.020,
        0.85, 1.000, 0.480, 0.090,
        1.10, 1.000, 0.850, 0.500 };
    static double Frac(double v) { return v - Math.Floor(v); }
    // street (close-up, looking down at a wet street; design with ChatGPT gpt-6.3-astra)
    // street's smaller puddles: centre x, y and radii, in cells (320 x 180 screen)
    static readonly double[] StormPuddles = { 62, 128, 34, 17,  118, 34, 24, 12,  292, 166, 30, 13,  28, 52, 16, 9,  168, 158, 18, 8 };
    static double StormSq(double v) { return v * v; }
    // squared distance from (u, v) to the segment (ax, ay)-(bx, by)
    static double StormSeg2(double u, double v, double ax, double ay, double bx, double by)
    {
        double dx = bx - ax, dy = by - ay, l2 = dx * dx + dy * dy;
        double k = l2 < 1e-9 ? 0 : Clamp(((u - ax) * dx + (v - ay) * dy) / l2);
        double ex = u - (ax + k * dx), ey = v - (ay + k * dy);
        return ex * ex + ey * ey;
    }
    // a dip in the lamp's brightness centred `sec` seconds into the 60 s loop, `width` seconds wide (wraps round the loop)
    static double StormDip(double t, double sec, double width)
    {
        double d = Math.Abs(Frac((t * 60.0 - sec) / 60.0 + 0.5) - 0.5) * 60.0;
        return 1.0 - Smooth(width * 0.28, width, d);
    }
    static double StormLamp(double t)
    {
        // Intermittent: 13 episodes a minute at uneven times, each a burst of 1-4 quick stutters, some nearly out.
        double p = 1.0;
        for (int e = 0; e < 13; e++)
        {
            double start = 60.0 * (e + 0.15 + 0.7 * Hash(e, 0, 350)) / 13.0;
            int n = 1 + (int)(Hash(e, 1, 350) * 4);
            double deep = 0.35 + 0.6 * Hash(e, 2, 350);
            for (int k = 0; k < n; k++)
            {
                double at = start + k * (0.10 + 0.14 * Hash(e, 10 + k, 350));
                double w = 0.05 + 0.09 * Hash(e, 20 + k, 350);
                p -= deep * (0.6 + 0.4 * Hash(e, 30 + k, 350)) * StormDip(t, at, w);
            }
        }
        return Clamp(Math.Max(p, 0.06));
    }
    // Reflected scene. u,v have already been displaced by
    // the water normals. No pavement or puddle edge here.
    static void StormReflection(double u, double v, double lamp,
        out double r, out double g, out double b)
    {
        double dx = u - 213.0;
        double dy = v - 78.0;
        // Quiet, dark blue reflected sky.
        double sky = nA.Sample(u / 390.0 + 0.31, v / 230.0);
        double haze = 1.0 - Clamp(v / 180.0);
        double cl = Smooth(0.42, 0.70, sky);
            r = 0.028 + 0.050 * cl + 0.012 * haze;
        g = 0.040 + 0.062 * cl + 0.016 * haze;
        b = 0.066 + 0.088 * cl + 0.024 * haze;
        // Broad atmospheric glow behind the lamp.
        double d2 = dx * dx + dy * dy;
        double halo = 1.0 / (1.0 + d2 / 470.0);
        double outer = 1.0 / (1.0 + d2 / 2300.0);
        double glow = lamp * (0.42 * halo + 0.11 * outer);
        r += glow;
        g += glow * 0.59;
        b += glow * 0.22;
        // A reflected pole approaching from the upper right.
        double pole2 = StormSeg2(u, v, 267, -12, 253, 50);
        double elbow2 = StormSeg2(u, v, 253, 50, 246, 60);
        double arm2 = StormSeg2(u, v, 246, 60, 220, 73);
        double pole = 1.0 - Smooth(5.0, 10.5, pole2);
        double elbow = 1.0 - Smooth(2.4, 6.0, elbow2);
        double arm = 1.0 - Smooth(1.7, 4.9, arm2);
        double metal = Math.Max(pole, Math.Max(elbow, arm));
        // Nearly black silhouette against the sky.
        r = Lerp(r, 0.027 + 0.016 * lamp, metal);
        g = Lerp(g, 0.035 + 0.015 * lamp, metal);
        b = Lerp(b, 0.051 + 0.012 * lamp, metal);
        // Narrow warm catch on the lower edge of the arm.
        double catch2 = StormSeg2(u, v, 246, 61.6, 220, 74.6);
        double catchLight = (1.0 - Smooth(0.06, 1.0, catch2))
                            * 0.16 * lamp;
        r += catchLight;
        g += catchLight * 0.64;
        b += catchLight * 0.25;
        // Lamp-local coordinates, rotated about -15 degrees.
        double lx = 0.966 * dx - 0.259 * dy;
        double ly = 0.259 * dx + 0.966 * dy;
        // Rounded, elongated dark metal housing.
        double hx = Math.Max(Math.Abs(lx) - 8.3, 0.0);
        double housing2 = hx * hx + StormSq(ly + 1.5);
        double housing = 1.0 - Smooth(24.0, 34.0, housing2);
        r = Lerp(r, 0.049 + 0.025 * lamp, housing);
        g = Lerp(g, 0.051 + 0.020 * lamp, housing);
        b = Lerp(b, 0.061 + 0.012 * lamp, housing);
        // Glass lens, inset into housing.
        double gx = Math.Max(Math.Abs(lx) - 8.0, 0.0);
        double glass2 = gx * gx + StormSq((ly - 1.2) * 1.14);
        double glass = 1.0 - Smooth(9.0, 17.0, glass2);
        // Soft amber bloom around the lens.
        double bloom = lamp * 0.38 / (1.0 + glass2 / 31.0);
        r += bloom;
        g += bloom * 0.64;
        b += bloom * 0.27;
        // Bright, warm-white luminous underside.
        double core = 1.0 - Smooth(1.0, 12.0, glass2);
        double lr = 0.12 + lamp * (0.87 + 0.33 * core);
        double lg = 0.09 + lamp * (0.69 + 0.33 * core);
        double lb = 0.06 + lamp * (0.38 + 0.40 * core);
        r = Lerp(r, lr, glass);
        g = Lerp(g, lg, glass);
        b = Lerp(b, lb, glass);
    }
    // Compact wave derivative. Peak magnitude approximately 1.
    // Zero outside the wave band.
    static double StormWave(double q)
    {
        if (q <= -1.0 || q >= 1.0) return 0.0;
        double a = 1.0 - q * q;
        return 3.5 * q * a * a;
    }
    // Accumulate ripple slopes and small impact highlights.
    // A 3x3 neighbourhood is enough: max radius + band < tile.
    static void StormRain(double x, double y, double t, bool water,
        out double sx, out double sy, out double ring,
        out double impact, out double splash)
    {
        sx = sy = ring = impact = splash = 0.0;
        const double tile = 23.0;
        const int events = 24;
        const double seconds = 60.0 / events;
        int tx = (int)Math.Floor(x / tile);
        int ty = (int)Math.Floor(y / tile);
        for (int j = ty - 1; j <= ty + 1; j++)
        {
            for (int i = tx - 1; i <= tx + 1; i++)
            {
                double clock = t * events + Hash(i, j, 811);
                double age = Frac(clock) * seconds;
                // Asphalt splashes disappear much faster.
                if (age >= (water ? 1.43 : 0.32)) continue;
                int ev = ((int)Math.Floor(clock)) % events;
                int seed = 900 + ev * 5;
                double px = (i + Hash(i, j, seed)) * tile;
                double py = (j + Hash(i, j, seed + 1)) * tile;
                double dx = x - px, dy = y - py;
                // Cheap rejection before distance calculation.
                double reach = water ? 22.0 : 5.0;
                if (Math.Abs(dx) > reach || Math.Abs(dy) > reach)
                    continue;
                double strength = 0.55 + 0.45 * Hash(i, j, seed + 2);
                double d2 = dx * dx + dy * dy;
                if (water)
                {
                    double d = Math.Sqrt(d2);
                    // Expansion slows slightly as the wave dissipates.
                    double radius = 0.7 + age * (16.4 - 2.7 * age);
                    double band = 2.05 + 0.48 * age;
                    double fade = Smooth(0.0, 0.065, age)
                                  * (1.0 - Smooth(0.38, 1.43, age))
                                  * strength;
                    double q1 = (d - radius) / band;
                    double q2 = (d - radius + 4.65) / (band * 0.88);
                    double w1 = StormWave(q1);
                    double w2 = StormWave(q2)
                              * Smooth(0.18, 0.37, age);
                    double slope = (w1 + 0.49 * w2) * fade;
                    if (d > 0.001 && slope != 0.0)
                    {
                        double nx = dx / d;
                        double ny = dy / d;
                        // Reflected-image displacement.
                        sx += nx * slope * 4.5;
                        sy += ny * slope * 4.5;
                        // Directional light, rather than uniformly
                        // outlined circles.
                        double facing = 0.38 - 0.29 * nx - 0.52 * ny;
                        ring += slope * facing;
                    }
                    // The initial impact and tiny central dimple.
                    if (age < 0.19)
                    {
                        double flash = 1.0 - Smooth(0.02, 0.19, age);
                        double spot = 1.0 - Smooth(0.15, 3.2, d2);
                        impact += flash * spot * strength;
                    }
                }
                else
                {
                    // Brief, broken splash crown on rough pavement.
                    double a = age / 0.32;
                    double fade = (1.0 - Smooth(0.10, 1.0, a))
                                  * strength;
                    double radius = 0.45 + 3.1 * a;
                    double d = Math.Sqrt(d2);
                    double crown = 1.0 - Smooth(0.20, 1.05,
                                               Math.Abs(d - radius));
                    // Break the circular rim up into droplets.
                    double fragments = Hash((int)Math.Floor(x),
                                            (int)Math.Floor(y),
                                            seed + 3);
                    crown *= Smooth(0.38, 0.83, fragments);
                    double centre = (1.0 - Smooth(0.15, 1.95, d2))
                                  * (1.0 - Smooth(0.05, 0.55, a));
                    splash += fade * (0.85 * crown + centre);
                }
            }
        }
        // Prevent overlapping waves from tearing the lamp apart.
        if (sx < -6.0) sx = -6.0;
        if (sx >  6.0) sx =  6.0;
        if (sy < -6.0) sy = -6.0;
        if (sy >  6.0) sy =  6.0;
        ring = Math.Max(-1.0, Math.Min(1.0, ring));
        impact = Clamp(impact);
        splash = Clamp(splash);
    }
    static readonly double[] AmberPal = { 0.00, 0.010, 0.008, 0.012, 0.30, 0.250, 0.090, 0.030, 0.60, 0.800, 0.400, 0.100, 0.85, 1.000, 0.720, 0.380, 1.00, 1.000, 0.950, 0.820 };
    static readonly double[] RadarPal = { 0.00, 0.005, 0.020, 0.012, 0.30, 0.040, 0.220, 0.100, 0.60, 0.120, 0.620, 0.300, 0.85, 0.450, 0.950, 0.550, 1.00, 0.880, 1.000, 0.850 };
    static readonly double[] CoronaPal = { 0.00, 0.000, 0.000, 0.000, 0.15, 0.120, 0.060, 0.220, 0.45, 0.450, 0.400, 0.700, 0.80, 0.900, 0.850, 0.900, 1.20, 1.000, 1.000, 0.950 };
    // riso: the skyline of a mountain range (screen y of its top at X): sharp ridged peaks from the noise
    static double Peaks(double X, double seed, double freq, double baseY, double amp)
    {
        double a = 1 - Math.Abs(2 * nB.Sample(X * freq + seed, 0.3) - 1);
        double b2 = 1 - Math.Abs(2 * nB.Sample(X * freq * 2.3 + seed + 0.5, 0.7) - 1);
        return baseY - amp * (Math.Pow(a, 1.6) * 0.8 + 0.25 * b2 - 0.35);
    }

    // lake: what the sky + treeline look like at (X, y); also sampled mirrored for the water
    const double LakeHz = 0.56;
    static void LakeSky(double X, double y, int cx, int cy, double t, out double r, out double g, out double b)
    {
        int col = (int)Math.Floor(X * W / Cell);
        double tree = LakeHz - (0.016 + 0.05 * Smooth(0.35, 0.75, nB.Sample(X * 1.6 + 0.13, 0.3)) + 0.022 * Hash(col, 0, 41) * Hash(col, 1, 41));
        if (y > tree)
        {
            double sh = 0.94 + 0.06 * Hash(col, (int)Math.Floor(y * H / Cell), 42);
            r = 0.30 * sh; g = 0.39 * sh; b = 0.35 * sh; return;
        }
        double v = y / LakeHz;
        double c = Cloud(X, v, t), cUp = Cloud(X, v - 0.05, t);
        double dens = c - 0.37 - 0.30 * Smooth(0.0, 1.0, 1 - v);
        double cloud = Smooth(0.0, 0.07, dens);
        double shade = Clamp(0.55 + 7.0 * (c - cUp)) * Lerp(0.6, 1.0, Smooth(0, 0.2, dens));
        double skyR = Lerp(0.52, 0.80, v), skyG = Lerp(0.66, 0.85, v), skyB = Lerp(0.70, 0.80, v);
        double clR = Lerp(0.74, 0.98, shade), clG = Lerp(0.78, 0.96, shade), clB = Lerp(0.76, 0.90, shade);
        double a = Clamp(Math.Floor(cloud * 3 + BayerT(cx, cy)) / 3);
        r = Lerp(skyR, clR, a); g = Lerp(skyG, clG, a); b = Lerp(skyB, clB, a);
    }

    // ---------- bounce: a logo bouncing around the screen, new color on every wall hit ----------
    // Text of the logo (two lines: big word, small word in a pill)
    const string BounceTop = "DVD", BounceBottom = "PLAYER";
    // wall-to-wall trips per loop (x, y): integers keep the loop seamless. Wider than 16:9 (a panorama over two
    // monitors) the logo makes more trips across, so it moves as fast as on one screen.
    const int BounceNY = 8;
    // (odd, so it shares no factor with BounceNY: the path doesn't repeat within the loop)
    // Trips across per loop: 5 at 16:9; wider, fewer, so the logo keeps about the same speed (the odd number
    // nearest 5 x the 1920x1080 travel / this travel)
    static int BounceNX
    {
        get
        {
            if (W * 9 <= H * 16) return 5;
            double target = 5 * (1920 - 560) * (H / 1080.0) / Math.Max(1, W - LW);
            int n = Math.Max(1, (int)Math.Round((target - 1) / 2) * 2 + 1);
            return n;
        }
    }
    static float[] Logo; static int LW, LH;
    static void BuildLogo()
    {
        double zoom = H / 1080.0;   // (drawn for 1080 lines; taller videos get a bigger logo, so it looks the same size)
        LW = (int)Math.Round(560 * zoom); LH = (int)Math.Round(280 * zoom);
        Logo = new float[LW * LH];
        using (var bmp = new System.Drawing.Bitmap(LW, LH))
        using (var gr = System.Drawing.Graphics.FromImage(bmp))
        {
            gr.Clear(System.Drawing.Color.Black);
            gr.ScaleTransform((float)zoom, (float)zoom);
            gr.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            gr.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            var sf = new System.Drawing.StringFormat();
            sf.Alignment = System.Drawing.StringAlignment.Center; sf.LineAlignment = System.Drawing.StringAlignment.Center;
            using (var big = new System.Drawing.Font("Arial Black", 150, System.Drawing.FontStyle.Italic, System.Drawing.GraphicsUnit.Pixel))
                gr.DrawString(BounceTop, big, System.Drawing.Brushes.White, new System.Drawing.RectangleF(-40, 0, 560 + 80, 180), sf);   // (in 1080-line units: zoom scales the drawing)
            // pill with the small word knocked out of it
            var pill = new System.Drawing.Drawing2D.GraphicsPath();
            float px = 118, py = 178, pw = 560 - 236, ph = 64;
            pill.AddArc(px, py, ph, ph, 90, 180); pill.AddArc(px + pw - ph, py, ph, ph, 270, 180); pill.CloseFigure();
            gr.FillPath(System.Drawing.Brushes.White, pill);
            using (var small = new System.Drawing.Font("Arial Black", 38, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Pixel))
                gr.DrawString(BounceBottom, small, System.Drawing.Brushes.Black, new System.Drawing.RectangleF(px, py + 3, pw, ph), sf);
            for (int y = 0; y < LH; y++)
                for (int x = 0; x < LW; x++) Logo[y * LW + x] = bmp.GetPixel(x, y).R / 255f;
        }
        // crop to the visible pixels so the logo touches the screen edges when it bounces
        int x0 = LW, y0 = LH, x1 = -1, y1 = -1;
        for (int y = 0; y < LH; y++)
            for (int x = 0; x < LW; x++)
                if (Logo[y * LW + x] > 0.3f) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y); }
        int nw = x1 - x0 + 1, nh = y1 - y0 + 1;
        var crop = new float[nw * nh];
        for (int y = 0; y < nh; y++)
            for (int x = 0; x < nw; x++) crop[y * nw + x] = Logo[(y + y0) * LW + x + x0];
        Logo = crop; LW = nw; LH = nh;
    }
    static double Tri(double u) { return 1 - Math.Abs(2 * Frac(u) - 1); }

    // ---------- shore ----------
    // The camera is tilted up a little: screen rows near the top look further away. Ground point for a screen
    // position: depth z = 1 at the bottom edge .. (1+k)/k at the top, sideways position scaled by depth.
    const double ShoreTilt = 1.4;
    static void ShoreGround(double X, double Yn, out double wx, out double z)
    {
        double span = (double)W / H;
        z = (1 + ShoreTilt) / (Yn + ShoreTilt);
        wx = (X * span - span / 2) * z;
    }
    // The mean waterline, traced in screen space (fractions of width / height) from a sketch: steep down the
    // middle, then bending to run almost level out to the right edge. Water lies above / right of it.
    static readonly double[] ShoreSketch = {
        0.209, 0.000, 0.308, 0.064, 0.365, 0.155, 0.443, 0.255, 0.500, 0.319, 0.527, 0.383, 0.547, 0.483,
        0.568, 0.556, 0.605, 0.610, 0.678, 0.647, 0.782, 0.674, 0.886, 0.710, 0.959, 0.742, 1.000, 0.760 };
    static double[] shoreX, shoreZ, shoreLen;   // the line on the ground (smoothed), with arc length at each point
    static double shoreSign = 1;
    [ThreadStatic] static double[] segD, segQ;
    static void BuildShore()
    {
        var px = new System.Collections.Generic.List<double>(); var pz = new System.Collections.Generic.List<double>();
        for (int i = 0; i < ShoreSketch.Length; i += 2)
        {
            double wx, z; ShoreGround(ShoreSketch[i], ShoreSketch[i + 1], out wx, out z); px.Add(wx); pz.Add(z);
        }
        // extend both ends well off screen so the distance never wraps round an end
        int n = px.Count;
        px.Insert(0, px[0] + (px[0] - px[1]) * 6); pz.Insert(0, pz[0] + (pz[0] - pz[1]) * 6);
        n = px.Count;
        px.Add(px[n - 1] + (px[n - 1] - px[n - 2]) * 8); pz.Add(pz[n - 1] + (pz[n - 1] - pz[n - 2]) * 8);
        // resample evenly, then blur: bends must be rounder than a wave's run-up, otherwise the water bulges out
        // in a circle around the outside of a bend and pinches to a point on the inside
        var rx = new System.Collections.Generic.List<double>(); var rz = new System.Collections.Generic.List<double>();
        const double step = 0.01;
        for (int i = 0; i < px.Count - 1; i++)
        {
            double len = Math.Sqrt(Math.Pow(px[i + 1] - px[i], 2) + Math.Pow(pz[i + 1] - pz[i], 2));
            int m = Math.Max(1, (int)(len / step));
            for (int j = 0; j < m; j++) { rx.Add(px[i] + (px[i + 1] - px[i]) * j / m); rz.Add(pz[i] + (pz[i + 1] - pz[i]) * j / m); }
        }
        rx.Add(px[px.Count - 1]); rz.Add(pz[pz.Count - 1]);
        int cnt = rx.Count, rad = 60; const double sig = 20;   // sigma 0.2 ground units
        shoreX = new double[cnt]; shoreZ = new double[cnt];
        for (int i = 0; i < cnt; i++)
        {
            double sx = 0, sz = 0, sw = 0;
            for (int j = -rad; j <= rad; j++)
            {
                int k = Math.Min(cnt - 1, Math.Max(0, i + j)); double wgt = Math.Exp(-0.5 * j * j / (sig * sig));
                sx += wgt * rx[k]; sz += wgt * rz[k]; sw += wgt;
            }
            shoreX[i] = sx / sw; shoreZ[i] = sz / sw;
        }
        // keep every 4th point (0.04 apart): plenty for a curve this smooth, and cheaper per pixel
        int kept = (cnt - 1) / 4 + 1; var kx = new double[kept]; var kz = new double[kept];
        for (int i = 0; i < kept; i++) { kx[i] = shoreX[Math.Min(cnt - 1, i * 4)]; kz[i] = shoreZ[Math.Min(cnt - 1, i * 4)]; }
        kx[kept - 1] = shoreX[cnt - 1]; kz[kept - 1] = shoreZ[cnt - 1];
        shoreX = kx; shoreZ = kz;
        shoreLen = new double[shoreX.Length];
        for (int i = 1; i < shoreX.Length; i++)
            shoreLen[i] = shoreLen[i - 1] + Math.Sqrt(Math.Pow(shoreX[i] - shoreX[i - 1], 2) + Math.Pow(shoreZ[i] - shoreZ[i - 1], 2));
        // sign: the top-right corner (open water) must come out negative
        double cx, cz, s, q; ShoreGround(1, 0, out cx, out cz); ShoreDist(cx, cz, out s, out q);
        if (s > 0) shoreSign = -1;
    }
    // s = signed distance from the waterline on the ground (+ towards the beach), q = position along it
    static void ShoreDist(double wx, double z, out double s, out double q)
    {
        int n = shoreX.Length - 1;
        if (segD == null) { segD = new double[n]; segQ = new double[n]; }
        double best = 1e9, side = 1;
        for (int i = 0; i < n; i++)
        {
            double ax = shoreX[i], az = shoreZ[i], dx = shoreX[i + 1] - ax, dz = shoreZ[i + 1] - az;
            double len2 = dx * dx + dz * dz, u = Clamp(((wx - ax) * dx + (z - az) * dz) / len2);
            double ex = wx - (ax + u * dx), ez = z - (az + u * dz), d2 = ex * ex + ez * ez;
            segD[i] = d2; segQ[i] = shoreLen[i] + u * Math.Sqrt(len2);
            if (d2 < best) { best = d2; side = (dx * ez - dz * ex) >= 0 ? 1 : -1; }
        }
        // position along the shore, blended over all nearby parts of the line so it never jumps
        // (the nearest point alone jumps across the inside of a bend and fans out around the outside)
        double sw = 0, sq = 0;
        for (int i = 0; i < n; i++)
        {
            double wgt = (shoreLen[i + 1] - shoreLen[i]) * Math.Exp(-(segD[i] - best) / 0.02);
            sw += wgt; sq += wgt * segQ[i];
        }
        s = Math.Sqrt(best) * side * shoreSign; q = sq / sw - 1.5;
    }
    // Where the water's edge is (in s) at loop time t and shore position q. Each wave runs up fast and drains back
    // slowly; waves reach different distances and sweep along the shore.
    const int ShoreWaves = 4;
    static readonly double[] ShoreReach = { 1.0, 0.72, 0.88, 0.62 };
    static double ShoreEdge(double t, double q)
    {
        double ph = ShoreWaves * t - 0.16 * q + 0.04 * Math.Sin(TAU * (q * 1.3 + t));
        int idx = (int)Math.Floor(ph); double p = ph - idx;
        double reach = ShoreReach[((idx % ShoreWaves) + ShoreWaves) % ShoreWaves];
        double w = p < 0.32 ? Smooth(0, 1, Math.Pow(p / 0.32, 0.7)) : 1 - Smooth(0.32, 1.0, p);
        double lobes = 0.03 * (nA.Sample(q * 0.9 + t, 0.62) - 0.5) + 0.018 * (nB.Sample(q * 2.4 - t, 0.4) - 0.5);
        return -0.10 + lobes + 0.24 * reach * w * (0.85 + 0.3 * nA.Sample(q * 0.5 - t, 0.2));
    }
    static void Hue(double h, out double r, out double g, out double b)
    {
        h = Frac(h) * 6; double f = h - Math.Floor(h);
        switch ((int)h) { case 0: r = 1; g = f; b = 0; break; case 1: r = 1 - f; g = 1; b = 0; break; case 2: r = 0; g = 1; b = f; break;
                          case 3: r = 0; g = 1 - f; b = 1; break; case 4: r = f; g = 0; b = 1; break; default: r = 1; g = 0; b = 1 - f; break; }
    }

    static void CellColor(int cx, int cy, double t, out double r, out double g, out double b, out double size)
    {
        double X = (cx + 0.5) * Cell / W, Yn = (cy + 0.5) * Cell / H, Ya = Yn * H / W;
        size = 1;
        switch (Style)
        {
            case "spectrum":
            {
                // the curved edge of a planet seen from orbit: a thin bright rim of air with sunrise travelling along it,
                // stars above, the dark night side below; color-dithered
                double ax = X * W / H, cxp = 0.5 * W / H, cyp = 2.30, R = 1.78;
                double dx = ax - cxp, dy = Yn - cyp, dist = Math.Sqrt(dx * dx + dy * dy);
                double ang = Math.Atan2(dx, -dy);   // 0 at the top of the arc
                double wob = 0.008 * Math.Sin(TAU * (ang * 2.0 + t)) + 0.005 * Math.Sin(TAU * (ang * 5.0 - 2 * t + 0.3));
                double h = (dist - R - wob) / 0.065;
                double n = nA.Sample(ang * 0.7 + t, Clamp(0.5 + h * 0.08)), n2 = nB.Sample(X * 1.6 - t, Yn);
                double hot = ang - 0.30 * Math.Sin(TAU * t) - 0.12;   // where the sun comes up along the rim
                double sun = Math.Exp(-hot * hot / 0.10);
                double pr, pg, pb; Palette(LimbPal, h, out pr, out pg, out pb);
                double lit = (0.45 + 0.85 * sun) * (0.85 + 0.5 * (n - 0.5));
                double glow = h > 0 ? Math.Exp(-h * 0.5) * 0.05 * (0.5 + sun) : 0;
                double baseV = 0.004 + (h < 0 ? 0.025 * Smooth(0.45, 0.8, n2) * Math.Exp(h * 0.4) : 0);
                double star = 0;
                if (h > 1.0 && Hash(cx, cy, 7) > 0.994)
                {
                    // fade in above the glow, so the rim's wobble never switches a star on or off
                    int k = 1 + (int)(Hash(cx, cy, 8) * 3);
                    star = Smooth(1.0, 2.2, h) * (0.35 + 0.30 * Math.Sin(TAU * (k * t + Hash(cx, cy, 9))));
                }
                double[] v = { baseV + pr * lit + glow * 0.6 + star, baseV + pg * lit + glow * 0.7 + star, baseV * 1.6 + pb * lit + glow + star };
                const int L = 4;
                for (int c = 0; c < 3; c++)
                    v[c] = Clamp(Math.Floor(Clamp(v[c]) * (L - 1) + Hash(cx, cy, c)) / (L - 1));
                r = v[0]; g = v[1]; b = v[2];
                break;
            }
            case "halftone":
            {
                // ripples spreading out over dark water from a point near the top right, drawn as a dot grid;
                // dot size follows brightness
                double dx = X * W / H - 1.40, dy = Yn - 0.22 - 0.02 * Math.Sin(TAU * t);   // (in screen heights)
                double rr = Math.Sqrt(dx * dx + dy * dy);
                double n = nA.Sample(X * 0.7 + t, Yn);
                double ph = rr * 6.0 - 3 * t + 0.55 * (n - 0.5) + 0.05 * Math.Sin(TAU * (X * 1.3 - t));   // 3 rings pass per loop
                double ring = 0.5 + 0.5 * Math.Cos(TAU * ph);
                double fall = Math.Exp(-rr * 1.5);
                double lum = Clamp(fall * (0.30 + 0.80 * ring * ring) + 0.04 * ring);
                Palette(HalftonePal, lum, out r, out g, out b);
                size = 0.30 + 0.72 * Math.Sqrt(lum);
                break;
            }
            case "bluesky":
            {
                // blue duotone cumulus, ordered dither + scanlines
                // cumulus: density rises from the lower half with lumpy tops, lit from above
                double c = Cloud(X, Yn, t);
                double cUp = Cloud(X, Yn - 0.035, t);
                double dens = c - 0.36 - 0.32 * Smooth(0.0, 1.0, 1 - Yn);
                double cloud = Smooth(0.0, 0.08, dens);
                double lit = Clamp(0.55 + 7.0 * (c - cUp));
                double val = cloud * Lerp(0.45, 1.0, lit) * Lerp(0.8, 1.0, Smooth(0, 0.18, dens)); // (no per-row streaks: they dithered into dotted lines on the sky)
                if (cy % 2 == 0) val *= 0.86;                                               // scanlines
                double q = Clamp(Math.Floor(Clamp(val) * 4 + BayerT(cx, cy)) / 4);
                r = Lerp(0.16, 0.95, q); g = Lerp(0.35, 0.97, q); b = Lerp(0.90, 1.00, q);
                break;
            }
            case "nightclouds":
            {
                // bluesky after dark: moonlit slate cumulus over a navy sky, with twinkling dithered stars
                double c = Cloud(X, Yn, t);
                double cUp = Cloud(X, Yn - 0.035, t);
                double dens = c - 0.42 - 0.30 * Smooth(0.0, 1.0, 1 - Yn);
                double cloud = Smooth(0.0, 0.08, dens);
                double lit = Clamp(0.45 + 8.0 * (c - cUp)) * Lerp(0.85, 1.0, Smooth(0, 0.18, dens));
                double q = Clamp(Math.Floor(lit * lit * 4 + BayerT(cx, cy)) / 4);             // mostly shadowed, moonlit rims
                double glow = Smooth(0.55, 1.0, Yn);                                          // faint town glow from below
                double clR = Lerp(0.05, 0.42, q) + 0.06 * glow, clG = Lerp(0.065, 0.46, q) + 0.035 * glow, clB = Lerp(0.13, 0.60, q) + 0.01 * glow;
                double sk = Math.Pow(Yn, 1.6);
                double skyR = Lerp(0.008, 0.045, sk), skyG = Lerp(0.012, 0.060, sk), skyB = Lerp(0.040, 0.150, sk);
                double a = Clamp(Math.Floor(cloud * 3 + BayerT(cx, cy)) / 3);
                r = Lerp(skyR, clR, a); g = Lerp(skyG, clG, a); b = Lerp(skyB, clB, a);
                if (a == 0 && Hash(cx, cy, 7) < 0.004 * (1 - Smooth(0.25, 0.7, Yn)))
                {
                    int k = 1 + (int)(Hash(cx, cy, 8) * 3);                                  // whole cycles per loop: seamless
                    double tw = 0.5 + 0.5 * Math.Sin(TAU * (k * t + Hash(cx, cy, 9)));
                    double s = (0.25 + 0.75 * Hash(cx, cy, 10)) * (0.35 + 0.65 * tw);
                    r += 0.80 * s; g += 0.85 * s; b += 0.95 * s;
                }
                if (cy % 2 == 0) { r *= 0.9; g *= 0.9; b *= 0.9; }                            // scanlines
                break;
            }
            case "aurora":
            {
                // green-to-magenta curtains over a speckled night sky and a black ridge, color-dithered like spectrum
                double nr = nA.Sample(X * 1.4 + 0.37, 0.9), nr2 = nB.Sample(X * 3.0 + 0.11, 0.9);
                double ridge = 0.90 - 0.13 * Smooth(0.30, 0.70, nr) - 0.05 * Smooth(0.35, 0.75, nr2) - 0.025 * Math.Abs(Math.Sin(TAU * (X * 2.0 + 0.1)));
                if (Yn > ridge) { r = 0.0; g = 0.004; b = 0.012; break; }
                double n = nA.Sample(X * 0.7 + t, 0.3);
                double rays = nB.Sample(X * 2.5 - t, Yn * 0.12);
                double y0 = 0.56 + 0.07 * Math.Sin(TAU * (X * 1.1 + t)) + 0.035 * Math.Sin(TAU * (X * 2.6 - 2 * t + 0.4)) + 0.08 * (n - 0.5);
                double h = y0 - Yn;
                double env = h < 0 ? Math.Exp(h / 0.035) : Math.Exp(-h / 0.20);
                double I1 = env * (0.30 + 1.3 * Smooth(0.35, 0.75, rays)) * (0.30 + 1.3 * Smooth(0.30, 0.75, n));
                double y1 = 0.38 + 0.05 * Math.Sin(TAU * (X * 0.8 - t + 0.2)) + 0.03 * Math.Sin(TAU * (X * 1.9 + 2 * t));
                double h1 = y1 - Yn;
                double env1 = h1 < 0 ? Math.Exp(h1 / 0.02) : Math.Exp(-h1 / 0.14);
                double I2 = 0.45 * env1 * (0.30 + 1.0 * Smooth(0.35, 0.75, nB.Sample(X * 2.0 + t + 0.37, 0.5 + Yn * 0.1)));
                double r1, g1, b1, r2, g2, b2;
                Palette(AuroraPal, h / 0.25, out r1, out g1, out b1);
                Palette(AuroraPal, h1 / 0.20 + 0.25, out r2, out g2, out b2);
                double n2 = nB.Sample(X * 1.6 - t, Yn);
                double baseV = 0.004 + 0.035 * Smooth(0.4, 0.8, n2);
                double haze = 0.06 * Smooth(0.45, 0.9, Yn);                                    // sky brightens toward the ridge
                double[] v = { baseV + r1 * I1 + r2 * I2, baseV + g1 * I1 + g2 * I2 + haze * 0.4, baseV * 1.6 + b1 * I1 + b2 * I2 + haze };
                if (Hash(cx, cy, 5) < 0.0015 * (1 - Smooth(0.3, 0.7, Yn)))
                {
                    double tw = 0.5 + 0.5 * Math.Sin(TAU * ((1 + (int)(Hash(cx, cy, 6) * 3)) * t + Hash(cx, cy, 4)));
                    v[0] += 0.6 * tw; v[1] += 0.6 * tw; v[2] += 0.7 * tw;
                }
                const int L = 4;
                for (int ch = 0; ch < 3; ch++)
                    v[ch] = Clamp(Math.Floor(Clamp(v[ch]) * (L - 1) + Hash(cx, cy, ch)) / (L - 1));
                r = v[0]; g = v[1]; b = v[2];
                break;
            }
            case "nebula":
            {
                // LED panel: fixed round dots, each lit with the gas color; stars are single bright LEDs
                double gas = NebulaGas(X, Yn, t);
                Palette(NebulaPal, gas, out r, out g, out b);
                if (gas < 0.15 && Hash(cx, cy, 11) < 0.010)
                {
                    double tw = 0.5 + 0.5 * Math.Sin(TAU * ((1 + (int)(Hash(cx, cy, 12) * 3)) * t + Hash(cx, cy, 13)));
                    double s = (Hash(cx, cy, 14) < 0.2 ? 1.0 : 0.5) * (0.3 + 0.7 * tw);
                    r = Lerp(r, 0.90, s); g = Lerp(g, 0.92, s); b = Lerp(b, 1.0, s);
                }
                break;
            }
            case "sunset":
            {
                // retro striped sun sinking into a violet sea, thin cloud strata drifting across, Bayer-dithered
                const double hz = 0.70;
                double ax = X * W / H, sx = 0.5 * W / H, sy = 0.60, sr = 0.17;
                double R, G, B;
                if (Yn < hz)
                {
                    Palette(SunsetSky, Yn / hz, out R, out G, out B);
                    double dx = ax - sx, dy = Yn - sy, dd = Math.Sqrt(dx * dx + dy * dy);
                    double glow = Math.Exp(-dd * dd / 0.035) * 0.22;
                    R += glow; G += glow * 0.55; B += glow * 0.25;
                    if (dd < sr)
                    {
                        double rel = dy / sr;                                 // -1 top .. 1 bottom
                        bool gap = rel > 0.0 && Frac(rel * 6 - t * 2) < 0.10 + 0.40 * rel;
                        if (!gap)
                        {
                            double sv = (rel + 1) / 2;
                            R = 1.0; G = Lerp(0.92, 0.42, sv); B = Lerp(0.55, 0.52, sv);
                        }
                    }
                    double[] yk = { 0.17, 0.32, 0.46, 0.57 };
                    int[] sp = { 1, -1, 2, 1 };
                    for (int k = 0; k < 4; k++)
                    {
                        double nn = nA.Sample(X * 0.7 + sp[k] * t + k * 0.37, 0.2 + 0.2 * k);
                        double th = 0.034 * Smooth(0.45, 0.66, nn) * (1 + 0.3 * k);
                        double yc = yk[k] + 0.008 * Math.Sin(TAU * (X * 1.3 + sp[k] * t + k * 0.21));
                        double off = (Yn - yc) / Math.Max(th, 1e-4);
                        if (th > 0.002 && Math.Abs(off) < 1)
                        {
                            double rim = Smooth(0.2, 1.0, off) * (0.5 + 0.5 * Smooth(0, 1, 1 - Math.Abs(ax - sx) / 1.2));
                            double depth = (double)k / 3;
                            R = Lerp(Lerp(0.40, 0.62, depth), 1.0, rim);
                            G = Lerp(Lerp(0.24, 0.33, depth), 0.66, rim);
                            B = Lerp(Lerp(0.48, 0.50, depth), 0.52, rim);
                        }
                    }
                    if (Yn > hz - 0.006) { R = Lerp(R, 1.0, 0.5); G = Lerp(G, 0.78, 0.5); B = Lerp(B, 0.62, 0.5); }
                }
                else
                {
                    double depth = (Yn - hz) / (1 - hz);
                    double dk = Math.Pow(depth, 0.7);
                    R = Lerp(0.56, 0.20, dk); G = Lerp(0.30, 0.12, dk); B = Lerp(0.52, 0.34, dk);
                    double n = nB.Sample(X * 1.2 + t, depth * 0.6);
                    double halfw = sr * (1.05 - 0.55 * depth) * (0.55 + 0.9 * n);
                    double stripe = 0.5 + 0.5 * Math.Sin(TAU * (12 / (0.08 + depth) - 3 * t));
                    if (Math.Abs(ax - sx) < halfw && stripe > 0.35)
                    {
                        double sv = Smooth(0, 0.8, depth);
                        R = Lerp(1.0, 0.95, sv); G = Lerp(0.78, 0.45, sv); B = Lerp(0.55, 0.55, sv);
                    }
                }
                const int L = 6;
                double bt = BayerT(cx, cy);
                r = Clamp(Math.Floor(Clamp(R) * (L - 1) + bt) / (L - 1));
                g = Clamp(Math.Floor(Clamp(G) * (L - 1) + bt) / (L - 1));
                b = Clamp(Math.Floor(Clamp(B) * (L - 1) + bt) / (L - 1));
                break;
            }
            case "riso":
            {
                // two-ink risograph print of mountains at sunrise: r = orange ink density (sun, warm haze),
                // g = blue ink density (peaks, cloud streaks); drawn in Frame, misregistered
                double ax = X * W / H;
                double n = nA.Sample(X * 0.8 + t, Yn);
                // sun, rising and settling a little over the loop, with a soft halo
                double sx = ax - 1.18, sy = Yn - (0.40 + 0.02 * Math.Sin(TAU * t));
                double sd = Math.Sqrt(sx * sx + sy * sy);
                double sunInk = Smooth(0.175, 0.165, sd) * 0.92 + 0.30 * Math.Exp(-Math.Max(0, sd - 0.17) / 0.10);
                double haze = 0.22 * Smooth(0.15, 0.62, Yn);
                // cloud streaks drifting right (one screen width per loop)
                double c1 = Math.Exp(-Math.Pow((Yn - 0.17 - 0.02 * Math.Sin(TAU * (X - t))) / 0.022, 2)) * Smooth(0.47, 0.66, nA.Sample(X * 1.1 - t, 0.3));
                double c2 = Math.Exp(-Math.Pow((Yn - 0.29 - 0.015 * Math.Sin(TAU * (X * 2 - t + 0.4))) / 0.016, 2)) * Smooth(0.50, 0.68, nA.Sample(X * 1.7 - t + 0.37, 0.7));
                // three ranges of peaks, nearest last
                double p1 = Peaks(X, 0.13, 1.6, 0.555, 0.15), p2 = Peaks(X, 0.71, 2.3, 0.665, 0.13), p3 = Peaks(X, 0.42, 1.2, 0.80, 0.16);
                double far = Smooth(-0.004, 0.004, Yn - p1), mid = Smooth(-0.004, 0.004, Yn - p2), near = Smooth(-0.004, 0.004, Yn - p3);
                // valley mist drifting through the foot of each range
                double mist1 = 1 - 0.65 * Math.Exp(-Math.Pow((Yn - p1 - 0.085) / 0.035, 2)) * Smooth(0.4, 0.65, nA.Sample(X * 1.4 + t, 0.5));
                double mist2 = 1 - 0.55 * Math.Exp(-Math.Pow((Yn - p2 - 0.07) / 0.03, 2)) * Smooth(0.4, 0.65, nA.Sample(X * 1.9 - t + 0.2, 0.2));
                double blue = Math.Max(0.32 * c1 + 0.24 * c2, 0);
                blue = Lerp(blue, 0.38 * mist1, far);
                blue = Lerp(blue, 0.66 * mist2, mid);
                blue = Lerp(blue, 0.95, near);
                double orange = Math.Max(sunInk * (1 - far), haze) ;
                orange = Lerp(orange, 0.30 * mist1, far * (1 - mid));
                orange = Lerp(orange, 0.12, mid * (1 - near));
                orange = Lerp(orange, 0.22 + 0.10 * Smooth(0.85, 1.0, Yn), near);
                r = Clamp(orange * (0.88 + 0.3 * (n - 0.5)));
                g = Clamp(blue * (0.88 + 0.3 * (nA.Sample(X * 1.3 - t + 0.5, 1 - Yn) - 0.5)));
                b = 0;
                break;
            }
            case "dunes":
            {
                // layered desert dunes, lit windward faces with moving ripples, drifting cloud shadows and sand grains
                double ax = X * W / H;
                double skv = Yn / 0.6;
                double R = Lerp(0.60, 0.98, Smooth(0, 1, skv)), G = Lerp(0.77, 0.92, Smooth(0, 1, skv)), B = Lerp(0.90, 0.80, Smooth(0, 1, skv));
                double sdx = ax - 1.32, sdy = Yn - 0.22, sd = Math.Sqrt(sdx * sdx + sdy * sdy);
                double sg = Math.Exp(-sd * sd / 0.02) * 0.10;
                R += sg; G += sg * 0.9; B += sg * 0.6;
                if (sd < 0.055) { R = 1.0; G = 0.97; B = 0.88; }
                double skyR = R, skyG = G, skyB = B;
                for (int k = 3; k >= 0; k--)
                {
                    double fq = 0.9 + 0.35 * k, off = k * 0.271 + 0.012 * Math.Sin(TAU * (t + k * 0.25));
                    double u = Frac(X * fq + off);
                    double hmp = u < 0.7 ? Smooth(0, 1, u / 0.7) : 1 - Smooth(0, 1, (u - 0.7) / 0.3);
                    double amp = (0.10 + 0.03 * k) * (0.7 + 0.6 * nB.Sample(X * 0.5 + k * 0.3, 0.2 + 0.2 * k));
                    double top = 0.48 + 0.13 * k - amp * hmp;
                    if (Yn <= top) continue;
                    bool lit = u < 0.7;
                    double below = Yn - top;
                    double lR = 0.94, lG = 0.73, lB = 0.46, dR = 0.66, dG = 0.42, dB = 0.28;
                    // slip face (crest -> trough) in shadow, easing back into light up the next windward slope
                    double litAmt = u < 0.7 ? Smooth(0.0, 0.18, u) * 0.6 + 0.4 : 1 - Smooth(0.70, 0.74, u);
                    if (u < 0.7) litAmt = Lerp(litAmt, 1, Smooth(0.05, 0.4, u));
                    double s = Lerp(Lerp(0.0, 0.25, Smooth(0, 0.15, below)), Lerp(0.82, 1.0, Smooth(0, 0.08, below)), litAmt);
                    if (lit)
                    {
                        double rip = Math.Sin(TAU * (X * (60 + 20 * k) + Yn * 90 - t * 3 * (k + 1)));
                        if (rip > 0.75) s *= 0.90;
                    }
                    R = Lerp(dR, lR, s); G = Lerp(dG, lG, s); B = Lerp(dB, lB, s);
                    double shadow = Smooth(0.46, 0.62, nA.Sample(X * 0.8 + 2 * t, 0.3 + 0.15 * k));
                    R *= 1 - 0.30 * shadow; G *= 1 - 0.33 * shadow; B *= 1 - 0.24 * shadow;
                    double hz = (3 - k) * 0.17;
                    R = Lerp(R, skyR, hz); G = Lerp(G, skyG, hz); B = Lerp(B, skyB, hz);
                    break;
                }
                int cwn = (W + Cell - 1) / Cell;
                int src = ((cx - (int)Math.Floor(t * cwn)) % cwn + cwn) % cwn;   // (at most a cell a frame: drifts, doesn't flicker)
                if (Yn > 0.45 && Hash(src, cy, 30) < 0.0015) { R = Lerp(R, 1.0, 0.6); G = Lerp(G, 0.93, 0.6); B = Lerp(B, 0.78, 0.6); }
                const int L = 8;
                double bt = BayerT(cx, cy);
                r = Clamp(Math.Floor(Clamp(R) * (L - 1) + bt) / (L - 1));
                g = Clamp(Math.Floor(Clamp(G) * (L - 1) + bt) / (L - 1));
                b = Clamp(Math.Floor(Clamp(B) * (L - 1) + bt) / (L - 1));
                break;
            }
            case "shore":
            {
                // close-up of a beach, camera tilted a little towards the sea: water laps in along a curved waterline;
                // the sand it leaves behind is dark, glossy and mirrors the sky, then dries back to pale sand
                double wx, z, s, q;
                ShoreGround(X, Yn, out wx, out z); ShoreDist(wx, z, out s, out q);
                double far = Smooth(1.15, (1 + ShoreTilt) / ShoreTilt, z);   // 0 near the bottom .. 1 at the top
                // texture coordinates on the ground, so details shrink with distance
                double U = wx * 0.45, V = Clamp((z - 1) * ShoreTilt * 0.95);
                // --- how long ago the water last covered this spot (looking back 1.6 waves) ---
                double P = 1.0 / ShoreWaves, edge = ShoreEdge(t, q), since = -1;
                if (s < edge) since = 0;
                else
                    for (int k = 1; k <= 36; k++)
                    {
                        double tau = k * 2.6 * P / 36;
                        if (ShoreEdge(t - tau, q) > s) { since = tau / P; break; }
                    }
                // --- sand: dry color with grains, faint wind ripples ---
                double grain = Hash(cx, cy, 51), grain2 = Hash(cx >> 1, cy >> 1, 52);
                double rip = Math.Sin(TAU * (s * 14 + 2.2 * nB.Sample(U, V)));
                double R = 0.93, G = 0.84, B = 0.69;
                double shade = (0.06 * (grain - 0.5) + 0.04 * (grain2 - 0.5)) * (1 - 0.5 * far) + 0.018 * rip * Smooth(0.45, 0.7, nA.Sample(U * 2, V))
                             + 0.06 * (nA.Sample(U, V) - 0.5);
                R += shade; G += shade * 0.95; B += shade * 0.85;
                if (grain > 0.985) { R -= 0.22; G -= 0.20; B -= 0.16; }              // dark grains
                else if (grain < 0.006) { R = 0.99; G = 0.97; B = 0.93; }           // bits of shell
                // --- wetness: freshly uncovered sand is soaked, then slowly dries; a damp band always stays near the water ---
                double damp = 0.30 * (1 - Smooth(0.12, 0.40, s));
                double wet = since < 0 ? damp : Math.Max(damp, 1 - Smooth(0.0, 2.6, since));
                if (wet > 0)
                {
                    // wet sand: darker and cooler, glossy - reflects the sky and its clouds, rippled by the water film
                    double wr = 0.60 + shade * 0.6, wg = 0.47 + shade * 0.6, wb = 0.32 + shade * 0.5;
                    // the reflected sky: blue, with soft white clouds drifting across it
                    double cloudy = Smooth(0.50, 0.68, nA.Sample(U * 0.8 - t, V * 0.8 + 0.1));
                    double refR = 0.50 + 0.46 * cloudy, refG = 0.74 + 0.24 * cloudy, refB = 0.94 + 0.04 * cloudy;
                    double film = nB.Sample(U * 2 + t, V);   // uneven water film: some spots mirror, some are matte
                    double gloss = Smooth(0.25, 0.85, wet) * Lerp(0.30, 0.95, Smooth(0.35, 0.65, film));
                    double dr = Lerp(R, wr, Smooth(0, 0.5, wet)), dg = Lerp(G, wg, Smooth(0, 0.5, wet)), db = Lerp(B, wb, Smooth(0, 0.5, wet));
                    R = Lerp(dr, refR, gloss * 0.6); G = Lerp(dg, refG, gloss * 0.6); B = Lerp(db, refB, gloss * 0.6);
                }
                if (s < edge)
                {
                    // --- water: a thin clear sheet at the edge, turquoise further in, deeper teal in the corner ---
                    double h = edge - s;
                    // two noise layers drifting different ways; their ridges make a moving caustic net
                    double flow = 0.5 * (nB.Sample(U * 2 + 2 * t, V) + nB.Sample(U * 2 - 3 * t + 0.5, 1 - V));
                    double flow2 = nA.Sample(U * 3 + t, V);
                    double clear = 1 - Smooth(0.0, 0.16, h);
                    double depth = Smooth(0.0, 0.55, -s + 0.05);
                    double wR = Lerp(0.40, 0.06, depth), wG = Lerp(0.80, 0.42, depth), wB = Lerp(0.78, 0.55, depth);
                    // further away the surface is seen at a lower angle, so it mirrors more of the sky
                    double fres = 0.45 * far * Smooth(0.0, 0.2, h);
                    wR = Lerp(wR, 0.62, fres); wG = Lerp(wG, 0.80, fres); wB = Lerp(wB, 0.92, fres);
                    double a = Lerp(0.85, 0.30, clear);
                    R = Lerp(R, wR, a); G = Lerp(G, wG, a); B = Lerp(B, wB, a);
                    // caustic light lines on the sand under the thin water
                    double ca = 1 - Math.Abs(2 * flow - 1) * 3; ca = Math.Pow(Clamp(ca), 3) * (1 - depth) * 0.8;
                    R += 0.22 * ca; G += 0.25 * ca; B += 0.22 * ca;
                    // foam: the bright leading edge, lacy patches behind it, a few bubbles
                    double front = Math.Exp(-h / 0.012) * (0.55 + 0.9 * Smooth(0.35, 0.65, flow2));
                    double lace = Smooth(0.60, 0.66, nB.Sample(U * 3 - t, 1 - V)) * Smooth(0.0, 0.05, h) * (1 - Smooth(0.08, 0.22, h)) * 0.75;
                    double foam = Clamp(Math.Max(front, lace));
                    R = Lerp(R, 0.97, foam); G = Lerp(G, 0.98, foam); B = Lerp(B, 0.97, foam);
                    double tw = 0.5 + 0.5 * Math.Sin(TAU * ((2 + (int)(Hash(cx, cy, 53) * 3)) * t + Hash(cx, cy, 54)));
                    if (Hash(cx, cy, 55) < 0.010 + 0.03 * Math.Exp(-h / 0.03) && tw > 0.75) { R = Lerp(R, 1, 0.7); G = Lerp(G, 1, 0.7); B = Lerp(B, 1, 0.7); }
                }
                else if (since >= 0 && since < 0.25)
                {
                    // the film draining back into the sand leaves a bright, mirror-like sheen and popping bubbles
                    double sheen = (1 - since / 0.25) * 0.35;
                    R = Lerp(R, 0.88, sheen); G = Lerp(G, 0.94, sheen); B = Lerp(B, 0.98, sheen);
                    if (Hash(cx, cy, 56) < 0.02 * (1 - since / 0.25)) { R += 0.15; G += 0.15; B += 0.15; }
                }
                // a little haze with distance
                double hz = 0.10 * far;
                R = Lerp(R, 0.86, hz); G = Lerp(G, 0.90, hz); B = Lerp(B, 0.95, hz);
                const int L = 10;
                double bt = BayerT(cx, cy);
                r = Clamp(Math.Floor(Clamp(R) * (L - 1) + bt) / (L - 1));
                g = Clamp(Math.Floor(Clamp(G) * (L - 1) + bt) / (L - 1));
                b = Clamp(Math.Floor(Clamp(B) * (L - 1) + bt) / (L - 1));
                break;
            }
            case "lake":
            {
                // pale pixel clouds over a treeline, mirrored in rippling water
                if (Yn < LakeHz) { LakeSky(X, Yn, cx, cy, t, out r, out g, out b); break; }
                double dist = Yn - LakeHz;
                double amt = Smooth(0, 0.08, dist);
                double Xr = X + amt * (0.005 * Math.Sin(TAU * (dist * 45 - 3 * t)) + 0.003 * Math.Sin(TAU * (X * 3 - dist * 18 + 2 * t)));
                double yr = LakeHz - dist * 0.95 - 0.003 + amt * 0.004 * Math.Sin(TAU * (X * 2 + dist * 30 - 2 * t));
                LakeSky(Xr, yr, cx, cy, t, out r, out g, out b);
                r = Lerp(r, 0.40, 0.30) * 0.86; g = Lerp(g, 0.55, 0.30) * 0.86; b = Lerp(b, 0.56, 0.30) * 0.86;
                double tw = 0.5 + 0.5 * Math.Sin(TAU * ((1 + (int)(Hash(cx, cy, 44) * 3)) * t + Hash(cx, cy, 45)));
                if (Hash(cx, cy, 43) < 0.012 && tw > 0.7) { r += 0.12; g += 0.12; b += 0.11; }
                break;
            }
            case "pastel":
            {
                // aurora curtains in pastel inks on warm paper, color-dithered
                double n = nA.Sample(X * 0.7 + t, 0.3);
                double rays = nB.Sample(X * 2.5 - t, Yn * 0.12);
                double y0 = 0.64 + 0.07 * Math.Sin(TAU * (X * 1.1 + t)) + 0.035 * Math.Sin(TAU * (X * 2.6 - 2 * t + 0.4)) + 0.08 * (n - 0.5);
                double h = y0 - Yn;
                double env = h < 0 ? Math.Exp(h / 0.04) : Math.Exp(-h / 0.30);
                double I1 = env * (0.35 + 1.0 * Smooth(0.35, 0.75, rays)) * (0.40 + 1.0 * Smooth(0.30, 0.75, n));
                double y1 = 0.40 + 0.05 * Math.Sin(TAU * (X * 0.8 - t + 0.2)) + 0.03 * Math.Sin(TAU * (X * 1.9 + 2 * t));
                double h1 = y1 - Yn;
                double env1 = h1 < 0 ? Math.Exp(h1 / 0.025) : Math.Exp(-h1 / 0.18);
                double I2 = 0.6 * env1 * (0.35 + 0.9 * Smooth(0.35, 0.75, nB.Sample(X * 2.0 + t + 0.37, 0.5 + Yn * 0.1)));
                double pr = 0.965, pg = 0.955, pb = 0.94;
                double r1, g1, b1, r2, g2, b2;
                Palette(PastelBand, h / 0.35, out r1, out g1, out b1);
                Palette(PastelBand, h1 / 0.25 + 0.6, out r2, out g2, out b2);
                double a1 = Clamp(I1 * 1.6), a2 = Clamp(I2 * 1.6);
                // deepen the pastel a little so the curtains read against the paper
                r1 = Lerp(r1, r1 * r1, 0.35); g1 = Lerp(g1, g1 * g1, 0.35); b1 = Lerp(b1, b1 * b1, 0.35);
                double[] v = { Lerp(Lerp(pr, r1, a1), r2, a2), Lerp(Lerp(pg, g1, a1), g2, a2), Lerp(Lerp(pb, b1, a1), b2, a2) };
                const int L = 16;
                double bt = BayerT(cx, cy);
                for (int c = 0; c < 3; c++)
                    v[c] = Clamp(Math.Floor(Clamp(v[c]) * (L - 1) + bt) / (L - 1));
                r = v[0]; g = v[1]; b = v[2];
                break;
            }
            case "crt":
            {
                // TV test card: color bars, castellations and a grey ramp, with a slow rolling bright band (phosphors in Frame)
                double R, G, B;
                if (Yn < 0.66)
                {
                    int bar = Math.Min(6, (int)(X * 7));
                    double[,] bars = { { 1, 1, 1 }, { 1, 1, 0 }, { 0, 1, 1 }, { 0, 1, 0 }, { 1, 0, 1 }, { 1, 0, 0 }, { 0, 0, 1 } };
                    R = 0.78 * bars[bar, 0]; G = 0.78 * bars[bar, 1]; B = 0.78 * bars[bar, 2];
                }
                else if (Yn < 0.74)
                {
                    int bar = Math.Min(6, (int)(X * 7));
                    double[,] bars = { { 0, 0, 1 }, { 0, 0, 0 }, { 1, 0, 1 }, { 0, 0, 0 }, { 0, 1, 1 }, { 0, 0, 0 }, { 1, 1, 1 } };
                    R = 0.78 * bars[bar, 0]; G = 0.78 * bars[bar, 1]; B = 0.78 * bars[bar, 2];
                }
                else
                {
                    double ramp = Math.Floor(X * 12) / 11;
                    R = G = B = ramp * 0.85;
                    if (Yn > 0.90) { double hue = 0.5 - 0.5 * Math.Cos(TAU * (X + 2 * t)); double hr, hg, hb; Palette(SpectrumBand, Lerp(-1.6, 1.3, hue), out hr, out hg, out hb); R = hr * 0.8; G = hg * 0.8; B = hb * 0.8; }   // (colors there and back: no seam)
                }
                // the bright band rolls down the screen three times a loop, with a fainter dark one after it
                double d = Frac(Yn - 3 * t);
                double roll = 1 + 0.38 * Math.Exp(-Math.Pow((d - 0.5) / 0.07, 2)) - 0.10 * Math.Exp(-Math.Pow((d - 0.36) / 0.05, 2));
                double ex = (X - 0.5) * 2, ey = (Yn - 0.5) * 2;
                double vig = 1 - 0.30 * Math.Pow(Clamp((ex * ex + ey * ey) / 2), 1.5);
                double fl = 0.96 + 0.04 * Hash(cy, (int)Math.Floor(Frac(t) * 240), 33);
                r = Clamp(R * roll * vig * fl + 0.03); g = Clamp(G * roll * vig * fl + 0.03); b = Clamp(B * roll * vig * fl + 0.03);
                break;
            }
            case "moon":
            {
                // halftone moon going through its phases, maria texture, earthshine, halo, stars and drifting haze
                double ax = X * W / H, mx = 0.62 * W / H, my = 0.44, R = 0.30;
                double dx = (ax - mx) / R, dy = (Yn - my) / R, rr = dx * dx + dy * dy;
                double haze = Smooth(0.46, 0.72, nB.Sample(X * 0.8 + 3 * t, Yn));
                double a = 1.25 * Math.Sin(TAU * t);
                double lum;
                if (rr < 1)
                {
                    double z = Math.Sqrt(1 - rr);
                    double lit = dx * Math.Sin(a) + z * Math.Cos(a);
                    double m = nA.Sample(dx * 0.22 + 0.4, 0.5 + dy * 0.4);
                    double m2 = nB.Sample(dx * 0.5 + 0.7, 0.5 + dy * 0.45);
                    double alb = 1 - 0.42 * Smooth(0.48, 0.62, m) - 0.12 * Smooth(0.5, 0.7, m2);
                    lum = alb * (0.75 + 0.25 * z) * Smooth(-0.03, 0.12, lit) * (0.6 + 0.4 * Clamp(lit)) + 0.06 * alb;
                    lum *= 1 - 0.50 * haze;
                }
                else
                {
                    double d = Math.Sqrt(rr) - 1;
                    lum = 0.15 * Math.Exp(-d * 4) * (0.55 + 0.45 * Math.Cos(a)) + 0.04 * haze * Math.Exp(-d * 1.5);
                    if (Hash(cx, cy, 31) < 0.010)
                    {
                        double tw = 0.5 + 0.5 * Math.Sin(TAU * ((4 + (int)(Hash(cx, cy, 32) * 5)) * t + Hash(cx, cy, 34)));
                        lum += (0.10 + 0.25 * Hash(cx, cy, 35)) * (0.4 + 0.6 * tw) * (1 - haze);
                    }
                }
                lum = Clamp(lum);
                r = Lerp(0.30, 0.95, lum); g = Lerp(0.36, 0.94, lum); b = Lerp(0.56, 0.86, lum);
                size = Math.Min(1, Math.Sqrt(lum) * 1.08);
                break;
            }
            case "embers":
            {
                // glowing embers at the bottom, sparks rising and swaying, fading as they cool
                double n = nA.Sample(X * 0.9 + t, 0.5 + 0.5 * Yn), fl = nB.Sample(X * 2.0 - t, Yn);
                double I = Math.Pow(Smooth(0.42, 1.0, Yn), 1.6) * (0.55 + 0.9 * Smooth(0.3, 0.75, n)) * (0.8 + 0.4 * fl);
                double R, G, B; Palette(EmberGlow, I, out R, out G, out B);
                int cwn = (W + Cell - 1) / Cell, chn = (H + Cell - 1) / Cell;
                for (int layer = 0; layer < 2; layer++)
                {
                    int spd = layer + 1;
                    double sway = 0.010 * Math.Sin(TAU * (Yn * 1.5 + layer * 0.3)) + 0.006 * Math.Sin(TAU * (Yn * 3.0 - t * spd));
                    // sparks live on a coarse grid (2x2 cells for near sparks) so they read as glowing specks
                    int gs = layer + 1;
                    int scx = ((cx + (int)Math.Round(sway * cwn)) % cwn + cwn) % cwn / gs;
                    for (int j = 0; j < 4; j++)
                    {
                        int srow = ((cy - j * gs + (int)Math.Floor(t * spd * chn)) % chn + chn) % chn / gs;
                        if (Hash(scx, srow, 50 + layer) < (layer == 0 ? 0.0020 : 0.0030))
                        {
                            double life = 0.25 + 0.75 * Smooth(0.0, 0.85, Yn);
                            double tw = 0.6 + 0.4 * Math.Sin(TAU * ((1 + (int)(Hash(scx, srow, 55) * 4)) * t + Hash(scx, srow, 56)));
                            double s = 1.3 * life * tw * (layer == 0 ? 0.6 : 1.0) / (1 + j * 1.3);
                            R += 1.0 * s; G += 0.50 * s; B += 0.12 * s;
                            break;
                        }
                    }
                }
                const int L = 8;
                double ht = Hash(cx, cy, 0);   // one threshold for all channels: no color speckle in the dark
                r = Clamp(Math.Floor(Clamp(R) * (L - 1) + ht) / (L - 1));
                g = Clamp(Math.Floor(Clamp(G) * (L - 1) + ht) / (L - 1));
                b = Clamp(Math.Floor(Clamp(B) * (L - 1) + ht) / (L - 1));
                break;
            }
            case "deepsea":
            {
                // teal light fading into black depths, rippling caustics, god rays, drifting jellyfish and marine snow
                double dk = Math.Pow(Yn, 0.8);
                double R = Lerp(0.04, 0.0, dk), G = Lerp(0.30, 0.02, dk), B = Lerp(0.38, 0.05, dk);
                double n1 = nA.Sample(X * 1.2 + t, Yn * 0.5), n2 = nB.Sample(X * 1.2 - t, Yn * 0.5 + 0.1);
                double ca = Math.Pow(Clamp(1 - Math.Abs(n1 - n2) * 9), 4) * (1 - Smooth(0.0, 0.55, Yn)) * 0.30;
                R += ca * 0.5; G += ca * 0.9; B += ca;
                double ray = Smooth(0.55, 0.8, nB.Sample(X * 1.5 + Yn * 0.35 + t, 0.2)) * (1 - Smooth(0.0, 0.8, Yn)) * 0.07;
                R += ray * 0.4; G += ray * 0.8; B += ray;
                double ax = X * W / H;
                double[] jx = { 0.45, 1.10, 1.52 }, jy = { 0.48, 0.30, 0.64 }, jr = { 0.065, 0.048, 0.036 };
                for (int k = 0; k < 3; k++)
                {
                    double p = 0.5 + 0.5 * Math.Sin(TAU * (4 * t + k * 0.3));
                    double cxj = jx[k] + 0.02 * Math.Sin(TAU * (t + k * 0.4)), cyj = jy[k] + 0.035 * Math.Sin(TAU * (t + k / 3.0));
                    double ddx = (ax - cxj) / (jr[k] * (1 + 0.08 * p)), ddy = (Yn - cyj) / (jr[k] * (1 - 0.07 * p));
                    double d2 = ddx * ddx + ddy * ddy;
                    double glow = 0.10 * Math.Exp(-d2 * 0.25);
                    double J = glow;
                    if (ddy < 0.15 && d2 < 1) J += 0.35 + 0.45 * Smooth(0.6, 1.0, Math.Sqrt(d2));
                    else if (ddy >= 0.15 && ddy < 4.5)
                        for (int tt = 0; tt < 5; tt++)
                        {
                            double tx = -0.6 + 0.3 * tt + 0.15 * Math.Sin(TAU * (ddy * 0.35 - 2 * t + tt * 0.37 + k));
                            if (Math.Abs(ddx - tx) < 0.09) { J += 0.45 * (1 - ddy / 4.5); break; }
                        }
                    R += J * 0.85; G += J * 0.50; B += J * 0.95;
                }
                int chn = (H + Cell - 1) / Cell;
                int srow = ((cy - (int)Math.Floor(t * chn)) % chn + chn) % chn;
                if (Hash(cx, srow, 60) < 0.0010) { double s = 0.10 + 0.12 * Hash(cx, srow, 61); R += s; G += s; B += s; }
                const int L = 6;
                double bt = BayerT(cx, cy);
                r = Clamp(Math.Floor(Clamp(R) * (L - 1) + bt) / (L - 1));
                g = Clamp(Math.Floor(Clamp(G) * (L - 1) + bt) / (L - 1));
                b = Clamp(Math.Floor(Clamp(B) * (L - 1) + bt) / (L - 1));
                break;
            }
            case "rain":
            {
                // night city bokeh through a rainy window, halftone dots (size = brightness), slow drips running down
                double ax = X * W / H;
                double glowB = Smooth(0.4, 1.0, Yn);
                double R = 0.02 + 0.05 * glowB, G = 0.025 + 0.03 * glowB, B = 0.045 + 0.02 * glowB;
                for (int k = 0; k < 56; k++)
                {
                    double hx = Hash(k, 1, 60), hy = Hash(k, 2, 60), hr = Hash(k, 3, 60), hc = Hash(k, 4, 60), hp = Hash(k, 5, 60);
                    double bx = hx * W / H + 0.03 * Math.Sin(TAU * (t + hp));
                    double by = 0.22 + 0.80 * hy + 0.02 * Math.Cos(TAU * (t + hp));
                    double br = 0.035 + 0.08 * hr * hr;
                    double ddx = ax - bx, ddy = Yn - by;
                    double d2 = (ddx * ddx + ddy * ddy) / (br * br);
                    if (d2 >= 1) continue;
                    double d = Math.Sqrt(d2);
                    double inten = (0.30 + 0.35 * Smooth(0.7, 0.97, d)) * (1 - Smooth(0.94, 1.0, d));
                    inten *= 0.75 + 0.25 * Math.Sin(TAU * ((1 + (int)(Hash(k, 6, 60) * 2)) * t + hp));
                    double cr, cg, cb;
                    if (hc < 0.40) { cr = 1.0; cg = 0.62; cb = 0.25; }
                    else if (hc < 0.62) { cr = 1.0; cg = 0.88; cb = 0.70; }
                    else if (hc < 0.86) { cr = 0.35; cg = 0.55; cb = 1.0; }
                    else { cr = 1.0; cg = 0.25; cb = 0.22; }
                    R += cr * inten; G += cg * inten; B += cb * inten;
                }
                if (Hash(cx, 0, 70) < 0.06)
                {
                    int sk = 1 + (int)(Hash(cx, 1, 70) * 3);
                    double head = Frac(Hash(cx, 2, 70) + t * sk);
                    double dd = Frac(head - Yn);
                    if (dd < 0.18) { double s = 0.30 * (1 - dd / 0.18); R += 0.6 * s; G += 0.7 * s; B += 0.85 * s; }
                }
                if (Hash(cx, cy, 75) < 0.006) { R += 0.13; G += 0.14; B += 0.17; }
                double mx = Math.Max(R, Math.Max(G, B));
                double k2 = (0.55 + 0.45 * Math.Min(1, mx)) / Math.Max(mx, 1e-4);
                r = Clamp(R * k2); g = Clamp(G * k2); b = Clamp(B * k2);
                size = Math.Min(1, Math.Sqrt(mx) * 1.1);
                break;
            }
            case "bounce":
            {
                // logo bouncing off the screen edges; color changes on every hit, white flash on the corner hits
                double lx0 = (W - LW) * Tri(BounceNX * t), ly0 = (H - LH) * Tri(BounceNY * t);
                int hits = (int)Math.Floor(2 * BounceNX * t) + (int)Math.Floor(2 * BounceNY * t);   // 26 per loop
                double lr, lg, lb; Hue(hits * 5.0 / 13 + 0.03, out lr, out lg, out lb);
                // corners are hit when both bounces line up: at t = 0 and t = 0.5
                double dc = Math.Abs(Frac(2 * t + 0.5) - 0.5) / 2;
                double flash = Math.Exp(-Math.Pow(dc / 0.005, 2));
                lr = Lerp(lr, 1, flash); lg = Lerp(lg, 1, flash); lb = Lerp(lb, 1, flash);
                double px = (cx + 0.5) * Cell, py = (cy + 0.5) * Cell;
                int u = (int)Math.Floor(px - lx0), v = (int)Math.Floor(py - ly0);
                double cov = (u >= 0 && v >= 0 && u < LW && v < LH) ? Logo[v * LW + u] : 0;
                double gdx = (px - lx0 - LW / 2.0) / (LW * 0.75), gdy = (py - ly0 - LH / 2.0) / (LH * 0.85);
                double glow = 0.07 * Math.Exp(-(gdx * gdx + gdy * gdy)) * (1 - cov);
                // corner burst
                double ccx = Tri(BounceNX * Math.Round(2 * t) / 2) * W, ccy = 0;
                double cd = Math.Sqrt((px - ccx) * (px - ccx) + (py - ccy) * (py - ccy));
                double burst = 0.30 * flash * Math.Exp(-cd / (110 * H / 1080.0));
                double bg = 0.022 + 0.012 * Hash(cx, cy, 90);
                r = bg + lr * (0.95 * cov + glow) + burst; g = bg + lg * (0.95 * cov + glow) + burst; b = bg * 1.4 + lb * (0.95 * cov + glow) + burst;
                break;
            }

            case "pond":
            {
                // rain on a pond at dusk: drops land at fixed spots, each ring widening and fading; amber dots
                double ax = X * W / H, sum = 0;
                for (int i = 0; i < 9; i++)
                {
                    double px = 0.1 + 1.6 * Hash(i, 1, 300), py = 0.08 + 0.84 * Hash(i, 2, 300);
                    int k = 1 + (int)(Hash(i, 3, 300) * 2);
                    double age = Frac(k * t + Hash(i, 4, 300));
                    double dx = ax - px, dy = (Yn - py) * 1.6, rr = Math.Sqrt(dx * dx + dy * dy), rad = 0.05 + 0.32 * age;
                    double fade = (1 - age) * (1 - age);
                    sum += fade * (Math.Exp(-Math.Pow((rr - rad) / 0.016, 2)) + 0.5 * Math.Exp(-Math.Pow((rr - rad * 0.68) / 0.012, 2)));
                }
                double n = nA.Sample(X * 0.7 + t, Yn);
                double lum = Clamp(0.06 + 0.16 * Smooth(0.35, 0.75, n) * (1 - Yn * 0.5) + 0.85 * sum);
                Palette(AmberPal, lum, out r, out g, out b);
                size = 0.30 + 0.72 * Math.Sqrt(lum);
                break;
            }
            case "radar":
            {
                // a radar screen: rings from the bottom centre, a sweeping beam, echoes lighting up as it passes
                double ax = X * W / H, dx = ax - 0.5 * W / H, dy = Yn - 1.02;
                double rr = Math.Sqrt(dx * dx + dy * dy), a = Math.Atan2(dx, -dy);
                const double S = 4, Re = 0.93;   // sweeps per loop; the screen's edge
                double beam = TAU * S * t - Math.PI;
                double behind = Frac((beam - a) / TAU);
                double sweep = Math.Exp(-behind * 9) * Smooth(Re + 0.01, Re - 0.04, rr);
                double ring = Math.Exp(-Math.Pow((Frac(rr * 7) - 0.5) / 0.06, 2)) * 0.22 * Smooth(Re, Re - 0.1, rr);
                // contacts crossing the screen in straight lines, from outside the edge to outside it again (so a
                // contact wrapping round to its start is never seen). Each shows where it was when the beam last
                // passed, fading, with fainter dots where it was on the sweeps before: a trail that shows it moving.
                double echo = 0;
                for (int i = 0; i < 7; i++)
                {
                    double th1 = -1.3 + 2.6 * Hash(i, 5, 302);
                    double th2 = th1 + (Hash(i, 6, 302) < 0.5 ? 1 : -1) * (1.2 + 0.9 * Hash(i, 7, 302));
                    if (th2 > 1.4 || th2 < -1.4) th2 = th1 - (th2 - th1);
                    double sx = Math.Sin(th1) * 1.12, sy = -Math.Cos(th1) * 1.12, fx = Math.Sin(th2) * 1.12, fy = -Math.Cos(th2) * 1.12;
                    double k = Hash(i, 8, 302) < 0.6 ? 1 : 2, ph = Hash(i, 9, 302);
                    // Each dot is where the beam met the contact on one of the last sweeps: s sweeps ago, where the
                    // beam's bearing then matched the contact's bearing then, i.e. h(s) = beam/TAU - bearing(t - s/S)/TAU - s
                    // is a whole number. h falls by about 1 per sweep, so the newest meeting has h = floor(h(0)) and
                    // each older one the next whole number down. Solving each meeting on its own pins every dot to
                    // the moment it was seen: nothing changes until the beam itself reaches it.
                    Func<double, double> bearing = (double s) =>
                    {
                        double up = Frac(k * (t - s / S) + ph);
                        return Math.Atan2(Lerp(sx, fx, up), -Lerp(sy, fy, up)) / TAU;
                    };
                    double B = beam / TAU, m0 = Math.Floor(B - bearing(0));
                    for (int j = 0; j < 4; j++)
                    {
                        double m = m0 - j, s = B - bearing(j) - m;
                        for (int it = 0; it < 5; it++) s = B - bearing(s) - m;   // the beam is far faster, so this settles
                        if (s < 0) continue;
                        double u = Frac(k * (t - s / S) + ph);
                        double qx = Lerp(sx, fx, u), qy = Lerp(sy, fy, u);
                        double ex = qx - dx, ey = qy - dy;
                        double seen = Smooth(Re, Re - 0.08, Math.Sqrt(qx * qx + qy * qy)) * Smooth(4, 3.4, s);
                        double width = 0.0003 + 0.0003 * Math.Exp(-s * 0.7);   // shrinks as it fades, never in a jump
                        echo += seen * Math.Exp(-(ex * ex + ey * ey) / width) * (Math.Exp(-s * 0.9) * 0.9 + 0.6 * Math.Exp(-s * 8));
                    }
                }
                // what a real screen also shows, each lit again as the beam passes and fading after:
                double inside = Smooth(Re, Re - 0.03, rr), lit = 0.25 + 0.75 * Math.Exp(-behind * 1.2);
                int pass = (((int)Math.Round(S * t - behind)) % (int)S + (int)S) % (int)S;   // which sweep lit it (speckle changes each sweep)
                // sea clutter: a speckled haze close in
                double clutter = Math.Pow(Hash(cx, cy, 400 + pass), 3) * Math.Exp(-rr / 0.2) * 0.9 * lit;
                // a patch of rain drifting across, once a loop, from beyond one side to beyond the other
                double rainU = Frac(t + 0.35);
                double rx0 = Lerp(-1.25, 1.25, rainU) - dx, ry0 = Lerp(-0.38, -0.72, rainU) - dy;
                double blob = Math.Exp(-(rx0 * rx0 / 0.05 + ry0 * ry0 / 0.018));
                double rainV = Smooth(0.25, 0.75, blob * (0.6 + 0.8 * nA.Sample(Frac(rx0 * 1.3 + 0.5), Clamp(ry0 * 1.3 + 0.5))));
                double rain = rainV * (0.35 + 0.65 * Hash(cx, cy, 410 + pass)) * 0.6 * lit;
                // the bearing scale: the edge circle, a tick every 10 degrees and a longer one every 30
                double step = TAU / 36, off = (Frac(a / step + 0.5) - 0.5) * step * rr;
                bool major = ((int)Math.Round(a / step) % 3) == 0;
                double tick = Math.Exp(-off * off / 0.00003) * Smooth(Re - (major ? 0.07 : 0.04), Re - (major ? 0.06 : 0.035), rr) * Smooth(Re + 0.005, Re - 0.005, rr);
                double edge = Math.Exp(-Math.Pow((rr - Re) / 0.004, 2));
                double lum = Clamp(0.03 + ring + 0.65 * sweep + echo + (clutter + rain) * inside + 0.40 * tick + 0.30 * edge);
                Palette(RadarPal, lum, out r, out g, out b);
                size = 0.30 + 0.72 * Math.Sqrt(lum);
                break;
            }
            case "rings":
            {
                // a ringed planet, lit from the left, its rings shimmering as they turn; color-dithered
                double ax = X * W / H, dx = ax - 1.18, dy = Yn - 0.50, R = 0.25;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                double ca = Math.Cos(-0.38), sa = Math.Sin(-0.38);
                double rx = dx * ca - dy * sa, ry = (dx * sa + dy * ca) / 0.24;
                double rd = Math.Sqrt(rx * rx + ry * ry) / R;
                double band = Smooth(1.32, 1.36, rd) * Smooth(2.15, 2.10, rd) * (1 - 0.75 * Smooth(1.70, 1.72, rd) * Smooth(1.80, 1.78, rd));
                double shimmer = 0.75 + 0.5 * (nB.Sample(Math.Atan2(ry, rx) / TAU + t, Clamp(rd / 2.5)) - 0.5);
                double ringV = band * shimmer * (0.55 + 0.45 * Smooth(-0.3, 0.3, -rx / R));
                bool front = ry > 0;
                double[] v = { 0.004, 0.004, 0.012 };
                if (dist < R)
                {
                    double nz = Math.Sqrt(1 - dist * dist / (R * R)), lit = Clamp(0.15 + 0.85 * (-dx / R * 0.75 + nz * 0.45 - dy / R * 0.2));
                    double bands = 0.8 + 0.2 * Math.Sin(dy / R * 14 + 2 * (nA.Sample(X * 2 + t, Yn) - 0.5));
                    v[0] = 0.85 * lit * bands; v[1] = 0.62 * lit * bands; v[2] = 0.40 * lit * bands;
                    if (front) { v[0] += ringV * 0.8; v[1] += ringV * 0.7; v[2] += ringV * 0.55; }
                    else if (band > 0) { v[0] *= 0.55; v[1] *= 0.55; v[2] *= 0.55; }   // the ring's shadow across the planet
                }
                else
                {
                    double h = (dist - R) / 0.02, rim = Math.Exp(-Math.Max(0, h) * 0.9) * Clamp(-dx / R + 0.4);
                    v[0] += 0.25 * rim + ringV * 0.8; v[1] += 0.45 * rim + ringV * 0.7; v[2] += 0.9 * rim + ringV * 0.55;
                    if (Hash(cx, cy, 7) > 0.994) { int k = 1 + (int)(Hash(cx, cy, 8) * 3); double st = 0.35 + 0.3 * Math.Sin(TAU * (k * t + Hash(cx, cy, 9))); v[0] += st; v[1] += st; v[2] += st; }
                }
                const int L = 4;
                for (int c = 0; c < 3; c++) v[c] = Clamp(Math.Floor(Clamp(v[c]) * (L - 1) + Hash(cx, cy, c)) / (L - 1));
                r = v[0]; g = v[1]; b = v[2]; break;
            }
            case "eclipse":
            {
                // a total eclipse: the black disc, streaming corona, and a bright bead of sunlight creeping round the edge
                double ax = X * W / H, dx = ax - 0.5 * W / H, dy = Yn - 0.48, R = 0.17;
                double dist = Math.Sqrt(dx * dx + dy * dy), a = Math.Atan2(dx, -dy);
                double[] v = { 0.003, 0.003, 0.01 };
                if (dist > R)
                {
                    double h = (dist - R) / R;
                    double streams = 0.55 + 0.9 * Math.Pow(nA.Sample(a / TAU * 2 + 0.1 * Math.Sin(TAU * t), Clamp(h * 0.4)), 2);
                    double cor = Math.Exp(-h * 3.2) * streams + 0.25 * Math.Exp(-h * 1.1);
                    double bead = Math.Exp(-(Math.Pow(Frac((a - TAU * t) / TAU + 0.5) - 0.5, 2)) / 0.0008) * Math.Exp(-h * 9);
                    double cr, cg, cb; Palette(CoronaPal, cor, out cr, out cg, out cb);
                    v[0] += cr + 1.2 * bead; v[1] += cg + 1.1 * bead; v[2] += cb + bead;
                    if (Hash(cx, cy, 7) > 0.995 && h > 1.2) { double st = 0.3 + 0.25 * Math.Sin(TAU * (t + Hash(cx, cy, 9))); v[0] += st; v[1] += st; v[2] += st; }
                }
                const int L = 4;
                for (int c = 0; c < 3; c++) v[c] = Clamp(Math.Floor(Clamp(v[c]) * (L - 1) + Hash(cx, cy, c)) / (L - 1));
                r = v[0]; g = v[1]; b = v[2]; break;
            }
            case "city":
            {
                // a riso print of a city at dusk: yellow ink (sky glow, lit windows) and violet ink (towers)
                double n = nA.Sample(X * 0.8 + t, Yn);
                int col = (int)Math.Floor(X * 46), col2 = (int)Math.Floor(X * 23 + 0.37);
                double farTop = 0.50 - 0.16 * Hash(col2, 0, 310) - 0.08 * Hash(col2, 1, 310);
                double nearTop = 0.62 - 0.30 * Math.Pow(Hash(col, 0, 311), 2);
                double far = Smooth(-0.002, 0.002, Yn - farTop), near = Smooth(-0.002, 0.002, Yn - nearTop);
                double sx = X * W / H - 0.62, sy = Yn - 0.36, sd = Math.Sqrt(sx * sx + sy * sy);
                double yellow = Math.Max(0.10 + 0.35 * Smooth(0.1, 0.62, Yn), Smooth(0.135, 0.125, sd) * 0.95);
                double c1 = Math.Exp(-Math.Pow((Yn - 0.20) / 0.02, 2)) * Smooth(0.48, 0.66, nA.Sample(X * 1.2 - t, 0.3));
                double violet = 0.30 * c1;
                violet = Lerp(violet, 0.45, far); yellow = Lerp(yellow, 0.25, far);
                // windows: a grid on the near towers, each on or off for part of the loop
                double wx = Frac(X * 46 * 2), wy = Frac(Yn * 28);
                int wi = (int)Math.Floor(X * 46 * 2), wj = (int)Math.Floor(Yn * 28);
                bool win = wx > 0.2 && wx < 0.8 && wy > 0.2 && wy < 0.8 && Yn > nearTop + 0.03 && Frac((1 + (int)(Hash(wi, wj, 312) * 2)) * t + Hash(wi, wj, 313)) < 0.55 && Hash(wi, wj, 314) > 0.45;
                violet = Lerp(violet, win ? 0.35 : 0.95, near); yellow = Lerp(yellow, win ? 0.95 : 0.0, near);
                r = Clamp(yellow * (0.9 + 0.25 * (n - 0.5))); g = Clamp(violet * (0.9 + 0.25 * (n - 0.5))); b = 0;
                break;
            }
            case "balloons":
            {
                // a riso print of hot-air balloons drifting across the sky over fields: red ink and navy ink
                double ax = X * W / H, n = nA.Sample(X * 0.8 + t, Yn);
                double red = 0.06 + 0.10 * Smooth(0.2, 0.7, Yn), navy = 0.26 * Smooth(0.55, 0.0, Yn);
                // soft cloud puffs drifting left, in red ink
                double puff = Smooth(0.58, 0.72, nA.Sample(X * 1.3 + t, Clamp(Yn * 1.2))) * Smooth(0.65, 0.35, Yn);
                red = Math.Max(red, 0.30 * puff);
                // fields: rolling bands, navy with red rows printed over
                double hill = 0.80 - 0.05 * Math.Sin(TAU * (X * 1.2 + 0.2)) - 0.03 * Math.Sin(TAU * (X * 3.1 + 0.6));
                if (Yn > hill)
                {
                    double rows = 0.5 + 0.5 * Math.Sin((Yn - hill) * 160 - X * 6);
                    navy = 0.55 + 0.35 * Smooth(0, 0.2, Yn - hill); red = 0.15 + 0.35 * rows * Smooth(0.82, 1.0, Yn);
                }
                // balloons: each crosses the screen a whole number of times per loop, bobbing as it goes
                for (int i = 0; i < 5; i++)
                {
                    int laps = 1;
                    double sc = 0.05 + 0.07 * Hash(i, 1, 330);                      // size: nearer ones bigger
                    double bx = (Frac(i / 5.0 + 0.12 * Hash(i, 2, 330) + laps * t) * (W / (double)H + 0.4)) - 0.2;
                    double by = 0.18 + 0.45 * Hash(i, 3, 330) + 0.02 * Math.Sin(TAU * (2 * t + Hash(i, 4, 330)));
                    double dx = (ax - bx) / sc, dy = (Yn - by) / sc;
                    // envelope: a circle that narrows to the throat
                    double env = dy < 0 ? dx * dx + dy * dy : dx * dx / Math.Pow(1 - 0.55 * Smooth(0, 1.3, dy), 2) + dy * dy * 0.45;
                    bool inEnv = env < 1 && dy < 1.25;
                    // six gores, every other one printed navy over the red; u = place across the envelope at this height
                    double half = dy < 0 ? Math.Sqrt(Math.Max(1e-4, 1 - dy * dy)) : (1 - 0.55 * Smooth(0, 1.3, dy)) * Math.Sqrt(Math.Max(1e-4, 1 - Math.Min(0.99, dy * dy * 0.45)));
                    double u = Clamp(dx / half * 0.5 + 0.5);
                    bool stripe = ((int)Math.Floor((Math.Asin(u * 2 - 1) / Math.PI + 0.5) * 6)) % 2 == 1;
                    bool basket = Math.Abs(dx) < 0.22 && dy > 1.45 && dy < 1.75;
                    bool rope = (Math.Abs(dx - 0.18) < 0.03 || Math.Abs(dx + 0.18) < 0.03) && dy > 1.2 && dy < 1.45;
                    if (inEnv) { red = 0.92; navy = (stripe ? 0.55 : 0.0) + 0.30 * Smooth(0.3, 1.0, u); }
                    else if (basket || rope) { red = 0.30; navy = 0.95; }
                }
                r = Clamp(red * (0.9 + 0.25 * (n - 0.5))); g = Clamp(navy * (0.9 + 0.25 * (n - 0.5))); b = 0;
                break;
            }
            case "street":
            {
                double x = X * 320.0;
                double y = Yn * 180.0;
                double lamp = StormLamp(t);
                // --------------------------------------------------------
                // 1. Static ground textures.
                // --------------------------------------------------------
                double broad = nA.Sample(X * 1.27 + 0.16,
                                         Yn * 0.85 + 0.06);
                double medium = nB.Sample(X * 2.36 + 0.37,
                                          Yn * 0.93 + 0.025);
                double grain = Hash(cx, cy, 741);
                double stone = Hash(cx, cy, 742);
                // --------------------------------------------------------
                // 2. Irregular puddle, expressed as an approximate signed
                //    distance in cells. Negative means inside the water.
                // --------------------------------------------------------
                double dx = x - 219.0;
                double dy = y - 95.0;
                // Slight diagonal sweep to the puddle.
                double ex = (dx + 0.18 * dy) / 92.0;
                double ey = (dy - 0.075 * dx) / 59.0;
                double edge = (Math.Sqrt(ex * ex + ey * ey) - 1.0) * 58.0;
                double bank1 = nA.Sample(X * 1.85 + 0.52,
                                         Yn * 0.91 + 0.04);
                double bank2 = nB.Sample(X * 4.50 + 0.11,
                                         Yn * 0.96 + 0.02);
                edge += (bank1 - 0.5) * 32.0;
                edge += (bank2 - 0.5) * 7.0;
                edge += (grain - 0.5) * 0.6;
                // Small local inlet on the lower-left bank.
                double inlet = 1.0 / (1.0
                               + StormSq((x - 157.0) / 20.0)
                               + StormSq((y - 131.0) / 14.0));
                edge -= 10.5 * inlet;
                // smaller puddles round about: each shows its own patch of the mirrored night sky
                for (int pi = 0; pi < StormPuddles.Length; pi += 4)
                {
                    double qx = x - StormPuddles[pi], qy = y - StormPuddles[pi + 1];
                    double fx = (qx + 0.12 * qy) / StormPuddles[pi + 2], fy = qy / StormPuddles[pi + 3];
                    double e = (Math.Sqrt(fx * fx + fy * fy) - 1.0) * StormPuddles[pi + 3] * 0.9;
                    e += (nA.Sample(X * 5.5 + pi * 0.13, Yn * 1.0) - 0.5) * StormPuddles[pi + 3] * 1.8 + (nB.Sample(X * 11.0 + pi * 0.07, Yn) - 0.5) * 6.0 + (bank2 - 0.5) * 5.0;
                    edge = Math.Min(edge, e);
                }
                double water = 1.0 - Smooth(-0.85, 0.85, edge);
                // --------------------------------------------------------
                // 3. Source of illumination on the road.
                // --------------------------------------------------------
                double lx = x - 213.0;
                double ly = y - 78.0;
                double pool = 1.0 / (1.0
                              + StormSq(lx / 74.0)
                              + StormSq(ly / 72.0));
                double warm = lamp * pool;
                // The reflected light path is especially noticeable on
                // wet, rough aggregate in the foreground.
                double streakX = lx - 0.095 * ly;
                double streak = 1.0 / (1.0
                                + StormSq(streakX / 19.0)
                                + StormSq(ly / 93.0));
                streak *= Smooth(-12.0, 37.0, ly);
                // --------------------------------------------------------
                // 4. Asphalt: dark, coarse and wet.
                // --------------------------------------------------------
                double rough = 0.48 * broad + 0.30 * medium
                             + 0.22 * grain;
                double darkStone = Smooth(0.80, 0.98, stone);
                double baseTone = 0.016 + 0.040 * rough
                                - 0.021 * darkStone;
                // Occasional higher aggregate catching the sky.
                double coldSpec = Smooth(0.84, 1.0, grain)
                                * (0.20 + 0.80 * medium);
                // Broken glints, not smooth continuous stripes.
                double fleck = Smooth(0.69, 0.98, grain)
                             * Smooth(0.26, 0.76, stone);
                double amber = warm * (0.027 + 0.095 * fleck)
                             + lamp * streak
                             * (0.034 + 0.34 * fleck);
                // how wet each patch is: glossy streaks and pools of damp between drier, rougher bits
                double wet = Smooth(0.32, 0.66, nB.Sample(X * 1.6 + 0.71, Yn * 0.8 + 0.08) + 0.25 * (broad - 0.5));
                baseTone *= 1.0 - 0.30 * wet;
                // the lamp's glow smeared in the wet surface (stretched along the road), plus a faint cold sky sheen
                double sdx = lx / 1.0, sdy = ly / 1.9;
                double sheen = lamp * wet * (0.20 / (1.0 + (sdx * sdx + sdy * sdy) / 900.0) + 0.05 / (1.0 + (sdx * sdx + sdy * sdy) / 5200.0));
                double skySheen = wet * (0.010 + 0.012 * medium);
                amber += sheen * (0.55 + 0.9 * fleck);
                coldSpec = coldSpec * (0.35 + 0.5 * wet);
                double ar = baseTone * 0.76 + coldSpec * 0.045 + skySheen * 0.6
                          + amber;
                double ag = baseTone * 1.03 + coldSpec * 0.065 + skySheen * 0.85
                          + amber * 0.61;
                double ab = baseTone * 1.53 + coldSpec * 0.095 + skySheen * 1.3
                          + amber * 0.26;
                // Narrow, darker wet band just beyond the water.
                double damp = (1.0 - Smooth(0.0, 8.5, edge))
                            * Smooth(-1.0, 1.3, edge);
                ar *= 1.0 - 0.24 * damp;
                ag *= 1.0 - 0.21 * damp;
                ab *= 1.0 - 0.15 * damp;
                // --------------------------------------------------------
                // 5. Rain impacts.
                // --------------------------------------------------------
                double sx, sy, ring, impact, splash;
                StormRain(x, y, t, edge < 0.0,
                          out sx, out sy, out ring, out impact, out splash);
                // Asphalt droplets catch both sky and lamplight.
                double splashLight = splash * (0.11 + 0.25 * warm);
                ar += splashLight * (0.62 + 0.53 * warm);
                ag += splashLight * (0.78 + 0.22 * warm);
                ab += splashLight * (1.00 - 0.24 * warm);
                r = ar;
                g = ag;
                b = ab;
                // --------------------------------------------------------
                // 6. Reflect the night sky and the street lamp.
                // --------------------------------------------------------
                if (water > 0.0)
                {
                    // Waves diminish in the shallow edge of the puddle.
                    double depth = Smooth(0.0, 6.0, -edge);
                    sx *= depth;
                    sy *= depth;
                    ring *= depth;
                    // Small static imperfections in an otherwise flat
                    // surface, deliberately much weaker than the rain.
                    double u = x + sx + (medium - 0.5) * 0.85;
                    double v = y + sy + (broad - 0.5) * 0.65;
                    double rr, rg, rb;
                    StormReflection(u, v, lamp, out rr, out rg, out rb);
                    // Stylised Fresnel response: more reflected sky toward
                    // the far side, more visible bed on the near side.
                    double far = 1.0 - Smooth(29.0, 158.0, y);
                    double fresnel = 0.62 + 0.20 * far
                                   + 0.055 * depth;
                    // The very bright emitter should remain distinct even
                    // where the dark sky reflection is weak.
                    double emitter = Smooth(0.43, 0.93, rr);
                    double reflect = Lerp(fresnel, 0.985, emitter);
                    // Dark submerged asphalt. Suppress its granular glints.
                    double bed = 0.031 + 0.033 * broad
                               + 0.011 * grain;
                    double wr = Lerp(bed * 0.70, rr, reflect);
                    double wg = Lerp(bed * 0.95, rg, reflect);
                    double wb = Lerp(bed * 1.37, rb, reflect);
                    // Low-contrast directional ripple crests and troughs.
                    // Their main visual effect is the displaced reflection.
                    double crest = ring * (0.010 + 0.016 * warm);   // faint: the bent reflection shows the ripples
                    wr += crest * (0.70 + 0.35 * warm);
                    wg += crest * 0.91;
                    wb += crest * 1.15;
                    // Short, localized impact glints.
                    double hit = impact * (0.20 + 0.28 * warm);
                    wr += hit * (0.75 + 0.38 * warm);
                    wg += hit * (0.90 + 0.10 * warm);
                    wb += hit * (1.12 - 0.26 * warm);
                    // Small broken amber fragments on tilted wave facets.
                    // Keep this close to the lamp, not all over the puddle.
                    double glint = lamp * streak
                                 * Smooth(0.12, 0.75, Math.Abs(ring))
                                 * 0.28;
                    wr += glint;
                    wg += glint * 0.67;
                    wb += glint * 0.29;
                    r = Lerp(ar, wr, water);
                    g = Lerp(ag, wg, water);
                    b = Lerp(ab, wb, water);
                }
                // --------------------------------------------------------
                // 7. Contact shadow and broken meniscus highlights.
                //    These are fixed to the ground, not the reflection.
                // --------------------------------------------------------
                double contact = 1.0 - Smooth(0.18, 1.40,
                                              Math.Abs(edge - 0.25));
                r *= 1.0 - 0.57 * contact;
                g *= 1.0 - 0.50 * contact;
                b *= 1.0 - 0.43 * contact;
                double rim = 1.0 - Smooth(0.20, 1.25,
                                          Math.Abs(edge + 1.60));
                double rimBreak = Smooth(0.29, 0.69,
                                         0.70 * medium + 0.30 * grain);
                rim *= rimBreak;
                r += rim * (0.043 + 0.118 * warm);
                g += rim * (0.065 + 0.078 * warm);
                b += rim * (0.095 + 0.034 * warm);
                // --------------------------------------------------------
                // 8. Restrained vignette and quiet desktop area.
                // --------------------------------------------------------
                double vx = (X - 0.57) / 0.77;
                double vy = (Yn - 0.49) / 0.80;
                double vignette = 1.0 - 0.28
                                * Smooth(0.26, 1.10, vx * vx + vy * vy);
                double quiet = 0.82 + 0.18 * Smooth(0.08, 0.44, X);
                double exposure = vignette * quiet;
                r *= exposure;
                g *= exposure;
                b *= exposure;
                // --------------------------------------------------------
                // 9. Existing pixel-art Bayer quantisation.
                // --------------------------------------------------------
                const int Lv = 18;
                double bt = BayerT(cx, cy);
                r = Clamp(Math.Floor(Clamp(r) * (Lv - 1) + bt)
                          / (Lv - 1));
                g = Clamp(Math.Floor(Clamp(g) * (Lv - 1) + bt)
                          / (Lv - 1));
                b = Clamp(Math.Floor(Clamp(b) * (Lv - 1) + bt)
                          / (Lv - 1));
                break;
            }
            case "hills":
            {
                // pixel morning: layered green hills, fog drifting through the valleys, a pale gold sky
                double sky = Yn / 0.55;
                r = Lerp(0.98, 0.86, sky); g = Lerp(0.90, 0.88, sky); b = Lerp(0.70, 0.84, sky);
                double[] tops = { 0.48, 0.60, 0.74 }; double[][] hill = { new[] { 0.62, 0.72, 0.66 }, new[] { 0.40, 0.56, 0.47 }, new[] { 0.22, 0.38, 0.30 } };
                for (int i = 0; i < 3; i++)
                {
                    double top = tops[i] - 0.22 * (nB.Sample(X * (1.2 + i * 0.6) + i * 0.31, 0.3 + i * 0.2) - 0.3);
                    if (Yn > top) { r = hill[i][0]; g = hill[i][1]; b = hill[i][2]; }
                    double fog = Math.Exp(-Math.Pow((Yn - top - 0.04) / 0.035, 2)) * Smooth(0.35, 0.7, nA.Sample(X * (1.4 + i * 0.3) + (i % 2 == 0 ? t : -t), 0.3 + i * 0.2));
                    double f = Clamp(Math.Floor(fog * 3 + BayerT(cx, cy)) / 3) * 0.9;
                    r = Lerp(r, 0.97, f); g = Lerp(g, 0.95, f); b = Lerp(b, 0.90, f);
                }
                break;
            }
            // ----- the first designs of Spectrum, Halftone, Riso and Pixel clouds -----
            case "spectrumglow":
            {
                // dark speckled field with a glowing spectral streak, color-dithered
                double center = 0.06 + 0.40 * X;
                double wave = 0.035 * Math.Sin(TAU * (X * 1.3 + t)) + 0.015 * Math.Sin(TAU * (X * 2.7 - 2 * t + 0.3));
                double d = (Yn * 1080 / 1920 - center - wave) / 0.085;   // (not H / W: a panorama keeps the streak on screen all the way across)
                double n = nA.Sample(X * 0.8 + t, Yn), n2 = nB.Sample(X * 1.6 - t, Yn);
                double env = Math.Exp(-d * d * 0.8) * (0.75 + 1.2 * (n - 0.5));
                double br, bg, bb; Palette(SpectrumBand, d, out br, out bg, out bb);
                double glow = Math.Exp(-d * d * 0.12) * 0.08;
                double baseV = 0.005 + 0.05 * Smooth(0.35, 0.8, n2);
                double k = 1.7;
                double[] v = { baseV + br * env * k + glow * 0.3, baseV + bg * env * k + glow * 0.5, baseV + bb * env * k + glow };
                const int L = 4;
                for (int c = 0; c < 3; c++)
                    v[c] = Clamp(Math.Floor(Clamp(v[c]) * (L - 1) + Hash(cx, cy, c)) / (L - 1));
                r = v[0]; g = v[1]; b = v[2];
                break;
            }
            case "halftoneglow":
            {
                // diagonal light-to-dark gradient drawn as a dot grid, dot size follows brightness
                double s = X * 0.75 + Yn * 0.9;
                s += 0.07 * Math.Sin(TAU * (Yn * 0.9 - X * 0.4 + t)) + 0.04 * Math.Sin(TAU * (X * 1.7 + 2 * t));
                s += 0.18 * (nA.Sample(X * 0.7 + t, Yn) - 0.5);
                double lum = 1 - Smooth(0.40, 1.30, s);
                Palette(HalftoneGlowPal, lum, out r, out g, out b);
                size = 0.30 + 0.72 * Math.Sqrt(lum);
                break;
            }
            case "risowaves":
            {
                // two-ink risograph print: r = pink ink density, g = teal ink density (drawn in Frame, misregistered)
                double n = nA.Sample(X * 0.8 + t, Yn);
                double w1 = 0.30 + 0.10 * Math.Sin(TAU * (X * 1.2 + t)) + 0.05 * Math.Sin(TAU * (X * 2.3 - 2 * t + 0.3));
                double f1 = Yn - w1;
                double p = f1 < 0 ? Smooth(-0.04, 0.0, f1) : Math.Exp(-f1 / 0.22);
                double w3 = 0.78 + 0.06 * Math.Sin(TAU * (X * 1.7 - 2 * t + 0.6));
                p = Math.Max(p * 0.85, 0.55 * Smooth(0.0, 0.03, Yn - w3) * Math.Exp(-(Yn - w3) / 0.4));
                double w2 = 0.52 + 0.11 * Math.Sin(TAU * (X * 0.9 - t + 0.5)) + 0.04 * Math.Sin(TAU * (X * 2.9 + t + 0.1));
                double f2 = Yn - w2;
                double q = f2 < 0 ? 0.6 * Math.Exp(f2 / 0.10) : Lerp(0.6, 0.95, Smooth(0, 0.35, f2));
                q *= Smooth(-0.30, 0.0, f2) * 0.85 + 0.15 * Smooth(-0.02, 0.0, f2);
                r = Clamp(p * (0.85 + 0.4 * (n - 0.5)));
                g = Clamp(q * (0.85 + 0.4 * (nA.Sample(X * 1.3 - t + 0.5, 1 - Yn) - 0.5)));
                b = 0;
                break;
            }
            case "tealclouds":
            {
                // muted pixel-mosaic clouds over a teal sky
                double c = Cloud(X, Yn, t);
                double cUp = Cloud(X, Yn - 0.04, t);
                double dens = c - 0.35 - 0.32 * Smooth(0.0, 1.0, 1 - Yn);
                double cloud = Smooth(0.0, 0.07, dens);
                double shade = Clamp(0.55 + 7.0 * (c - cUp)) * Lerp(0.6, 1.0, Smooth(0, 0.2, dens));
                double skyR = Lerp(0.36, 0.52, Yn), skyG = Lerp(0.47, 0.60, Yn), skyB = Lerp(0.51, 0.62, Yn);
                double clR = Lerp(0.55, 0.90, shade), clG = Lerp(0.60, 0.83, shade), clB = Lerp(0.58, 0.66, shade);
                double a = Clamp(Math.Floor(cloud * 3 + BayerT(cx, cy)) / 3);
                r = Lerp(skyR, clR, a); g = Lerp(skyG, clG, a); b = Lerp(skyB, clB, a);
                break;
            }
            default: // pixelclouds
            {
                // rows of pixel-mosaic clouds over a lavender dusk sky, their undersides lit rose by the low sun
                double c = Cloud(X, Yn, t);
                double cDn = Cloud(X, Yn + 0.04, t);
                double rows = 0.06 * Math.Sin(TAU * (Yn * 3.2 + 0.15));   // cloud streets: denser in bands
                double dens = c - 0.33 - 0.45 * Smooth(0.30, 0.80, Yn) + rows;
                double cloud = Smooth(0.0, 0.07, dens);
                // lit from below: brightest along each cloud's lower edge, darker where it is thick
                double under = Clamp(0.35 * Clamp(0.5 + 6.0 * (c - cDn)) + 0.75 * (1 - Smooth(0.0, 0.22, dens)) * Smooth(0.25, 0.75, Yn + 0.25) + 0.12);
                double sk = Smooth(0.0, 1.0, Yn);
                double skyR = Lerp(0.25, 0.99, sk), skyG = Lerp(0.24, 0.77, Smooth(0.2, 1.0, Yn)), skyB = Lerp(0.45, 0.64, sk);
                double clR = Lerp(0.38, 1.00, under), clG = Lerp(0.33, 0.79, under), clB = Lerp(0.50, 0.72, under);
                double a = Clamp(Math.Floor(cloud * 3 + BayerT(cx, cy)) / 3);
                r = Lerp(skyR, clR, a); g = Lerp(skyG, clG, a); b = Lerp(skyB, clB, a);
                break;
            }
        }
    }

    static void Frame(double t, byte[] buf)
    {
        int cw = (W + Cell - 1) / Cell, ch = (H + Cell - 1) / Cell;
        var col = new double[cw * ch * 4];
        Parallel.For(0, ch, cy =>
        {
            for (int cx = 0; cx < cw; cx++)
            {
                double r, g, b, s; CellColor(cx, cy, t, out r, out g, out b, out s);
                int i = (cy * cw + cx) * 4; col[i] = r; col[i + 1] = g; col[i + 2] = b; col[i + 3] = s;
            }
        });
        Parallel.For(0, H, y =>
        {
            int cy = y / Cell, ly = y % Cell;
            for (int x = 0; x < W; x++)
            {
                int cx = x / Cell, lx = x % Cell, i = (cy * cw + cx) * 4;
                double r = col[i], g = col[i + 1], b = col[i + 2];
                switch (FrameStyle)
                {
                    case "spectrum":   // dots with a 1px dark gap
                    case "aurora":
                    case "bounce":
                        if (lx == Cell - 1 || ly == Cell - 1) { r = g = b = 0.0; }
                        break;
                    case "pastel":     // faint grid on paper
                        if (lx == Cell - 1 || ly == Cell - 1) { r *= 0.94; g *= 0.94; b *= 0.94; }
                        break;
                    case "lake":
                        if (lx == Cell - 1 || ly == Cell - 1) { r *= 0.88; g *= 0.88; b *= 0.88; }
                        break;
                    case "riso":       // orange dot screen + blue dot screen, misregistered, multiplied on paper
                    {
                        double c0 = (Cell - 1) / 2.0, dx = lx - c0, dy = ly - c0;
                        double pc = Clamp(Cell * 0.62 * Math.Sqrt(col[i]) - Math.Sqrt(dx * dx + dy * dy) + 0.5);
                        int ox = x - (Cell / 2 + 2), oy = y - (Cell / 2 - 1);
                        int tcx = (int)Math.Floor((double)ox / Cell), tcy = (int)Math.Floor((double)oy / Cell);
                        // cells shifted off the edge reuse the nearest cell's ink, or the left/top edge prints pink only
                        int scx = Math.Max(0, Math.Min(cw - 1, tcx)), scy = Math.Max(0, Math.Min(ch - 1, tcy));
                        double tq = col[(scy * cw + scx) * 4 + 1];
                        double tdx = ox - tcx * Cell - c0, tdy = oy - tcy * Cell - c0;
                        double tc = Clamp(Cell * 0.62 * Math.Sqrt(tq) - Math.Sqrt(tdx * tdx + tdy * tdy) + 0.5);
                        double grain = 0.975 + 0.025 * Hash(x, y, 3);
                        // orange ink (1, 0.42, 0.20) and blue ink (0.18, 0.33, 0.72) of the paper's color (ColorVariants.cs: keep in step)
                        r = Paper[0] * grain * Lerp(1, Ink1[0], pc) * Lerp(1, Ink2[0], tc);
                        g = Paper[1] * grain * Lerp(1, Ink1[1], pc) * Lerp(1, Ink2[1], tc);
                        b = Paper[2] * grain * Lerp(1, Ink1[2], pc) * Lerp(1, Ink2[2], tc);
                        break;
                    }
                    case "crt":        // RGB phosphor stripes with a dark scan gap
                    {
                        int ph = lx / 2;
                        const double k = 2.3, bl = 0.25;
                        double rr = r, gg = g, bb = b, row = ly == Cell - 1 ? 0.3 : 1;
                        r = rr * (ph == 0 ? k : bl) * row; g = gg * (ph == 1 ? k : bl) * row; b = bb * (ph == 2 ? k : bl) * row;
                        break;
                    }
                    case "moon":
                    case "rain":
                    case "halftone":   // anti-aliased circle on near-black
                    {
                        double c0 = (Cell - 1) / 2.0, dx = lx - c0, dy = ly - c0;
                        double rad = Cell * 0.5 * col[i + 3];
                        double cov = Clamp(rad - Math.Sqrt(dx * dx + dy * dy) + 0.5);
                        r = Lerp(0.01, r, cov); g = Lerp(0.015, g, cov); b = Lerp(0.03, b, cov);
                        break;
                    }
                    case "nebula":      // LED panel: fixed round dot (80% of the cell), faint glow of its color around it
                    {
                        double c0 = (Cell - 1) / 2.0, dx = lx - c0, dy = ly - c0;
                        double cov = Clamp(Cell * 0.40 - Math.Sqrt(dx * dx + dy * dy) + 0.5);
                        double gl = 0.10;
                        r = Lerp(r * gl, r, cov); g = Lerp(g * gl, g, cov); b = Lerp(b * gl, b, cov);
                        break;
                    }
                    case "pixelclouds": // tiles with a slightly darker grout line
                        if (lx == Cell - 1 || ly == Cell - 1) { r *= 0.86; g *= 0.86; b *= 0.86; }
                        break;
                }
                int o = (y * W + x) * 3;
                buf[o] = (byte)(Clamp(r) * 255 + 0.5); buf[o + 1] = (byte)(Clamp(g) * 255 + 0.5); buf[o + 2] = (byte)(Clamp(b) * 255 + 0.5);
            }
        });
    }

    static int Main(string[] a)
    {
        if (a.Length < 2) { Console.Error.WriteLine("Render.exe <style> <out.mp4|out.png> [seconds] [fps] [ffmpeg] [w] [h]"); return 1; }
        Style = a[0].ToLowerInvariant(); FrameStyle = Style;
        string outPath = Path.GetFullPath(a[1]);
        int seconds = a.Length > 2 ? int.Parse(a[2]) : 30;
        int fps = a.Length > 3 ? int.Parse(a[3]) : 24;
        string ffmpeg = a.Length > 4 ? a[4] : "ffmpeg";
        if (a.Length > 6) { W = int.Parse(a[5]); H = int.Parse(a[6]); }
        double phase = a.Length > 7 ? double.Parse(a[7], System.Globalization.CultureInfo.InvariantCulture) : 0;   // stills: point in the loop
        if (a.Length > 8) SeedOffset = int.Parse(a[8]);

        switch (Style)
        {
            case "pond": case "radar": FrameStyle = "halftone"; Cell = 12; nA = new Tex(512, 288, 21, 3, 5, 0.5f); nB = nA; break;
            case "rings": case "eclipse": FrameStyle = "spectrum"; Cell = 4; nA = new Tex(512, 288, 11, 3, 6, 0.55f); nB = new Tex(512, 288, 12, 6, 5, 0.6f); break;
            case "city": FrameStyle = "riso"; Ink1 = new[] { 1.0, 0.80, 0.12 }; Ink2 = new[] { 0.42, 0.26, 0.62 }; Cell = 9; nA = new Tex(512, 288, 91, 2, 4, 0.5f); nB = new Tex(1024, 576, 92, 3, 5, 0.5f); break;
            case "balloons": FrameStyle = "riso"; Ink1 = new[] { 0.95, 0.30, 0.25 }; Ink2 = new[] { 0.16, 0.22, 0.48 }; Cell = 9; nA = new Tex(512, 288, 95, 2, 4, 0.5f); nB = nA; break;
            case "street": case "hills": FrameStyle = Style == "street" ? "none" : "pixelclouds"; Cell = Style == "street" ? 6 : 10; nA = new Tex(1024, 576, 44, 3, 7, 0.55f); nB = new Tex(512, 288, 42, 6, 5, 0.5f); break;
            case "spectrumglow": FrameStyle = "spectrum"; Cell = 4; nA = new Tex(512, 288, 11, 3, 6, 0.55f); nB = new Tex(512, 288, 12, 6, 5, 0.6f); break;
            case "halftoneglow": FrameStyle = "halftone"; Cell = 12; nA = new Tex(512, 288, 21, 3, 5, 0.5f); nB = nA; break;
            case "tealclouds": FrameStyle = "pixelclouds"; Cell = 10; nA = new Tex(1024, 576, 44, 3, 7, 0.55f); nB = new Tex(512, 288, 42, 6, 5, 0.5f); break;
            case "risowaves": FrameStyle = "riso"; Paper = new[] { 0.96, 0.94, 0.89 }; Ink1 = new[] { 1, 0.28, 0.55 }; Ink2 = new[] { 0.05, 0.55, 0.64 }; Cell = 9; nA = new Tex(512, 288, 91, 2, 4, 0.5f); nB = nA; break;
            case "spectrum": Cell = 4; nA = new Tex(512, 288, 11, 3, 6, 0.55f); nB = new Tex(512, 288, 12, 6, 5, 0.6f); break;
            case "halftone": Cell = 12; nA = new Tex(512, 288, 21, 3, 5, 0.5f); nB = nA; break;
            case "bluesky": Cell = 4; nA = new Tex(1024, 576, 31, 3, 7, 0.55f); nB = new Tex(512, 288, 32, 6, 5, 0.5f); break;
            case "pixelclouds": Cell = 12; nA = new Tex(1024, 576, 44, 3, 7, 0.55f); nB = new Tex(512, 288, 42, 6, 5, 0.5f); break;
            case "nightclouds": Cell = 4; nA = new Tex(1024, 576, 71, 3, 7, 0.55f); nB = new Tex(512, 288, 72, 6, 5, 0.5f); break;
            case "aurora": Cell = 4; nA = new Tex(512, 288, 61, 3, 5, 0.5f); nB = new Tex(1024, 576, 62, 6, 6, 0.6f); break;
            case "nebula": Cell = 12; nA = new Tex(1024, 576, 53, 3, 7, 0.6f); nB = new Tex(512, 288, 52, 4, 5, 0.5f); break;
            case "sunset": Cell = 5; nA = new Tex(512, 288, 81, 3, 5, 0.5f); nB = new Tex(512, 288, 82, 6, 5, 0.5f); break;
            case "riso": Cell = 9; nA = new Tex(512, 288, 91, 2, 4, 0.5f); nB = new Tex(1024, 576, 92, 3, 5, 0.5f); break;
            case "dunes": Cell = 4; nA = new Tex(512, 288, 101, 2, 4, 0.5f); nB = new Tex(512, 288, 102, 3, 4, 0.5f); break;
            case "shore": Cell = 4; nA = new Tex(512, 288, 181, 3, 5, 0.55f); nB = new Tex(512, 288, 182, 6, 5, 0.55f); BuildShore(); break;
            case "lake": Cell = 10; nA = new Tex(1024, 576, 111, 3, 7, 0.55f); nB = new Tex(512, 288, 112, 6, 5, 0.5f); break;
            case "pastel": Cell = 4; nA = new Tex(512, 288, 121, 3, 5, 0.5f); nB = new Tex(1024, 576, 122, 6, 6, 0.6f); break;
            case "crt": Cell = 6; nA = new Tex(256, 144, 131, 4, 3, 0.5f); nB = nA; break;
            case "moon": Cell = 9; nA = new Tex(512, 288, 141, 4, 5, 0.55f); nB = new Tex(512, 288, 142, 3, 5, 0.5f); break;
            case "embers": Cell = 3; nA = new Tex(512, 288, 151, 3, 5, 0.55f); nB = new Tex(512, 288, 152, 6, 4, 0.5f); break;
            case "deepsea": Cell = 4; nA = new Tex(512, 288, 161, 4, 3, 0.5f); nB = new Tex(512, 288, 162, 4, 3, 0.5f); break;
            case "rain": Cell = 7; nA = new Tex(256, 144, 171, 3, 3, 0.5f); nB = nA; break;
            case "bounce": Cell = Math.Max(1, (int)Math.Round(4 * H / 1080.0)); nA = new Tex(16, 9, 1, 1, 1, 0.5f); nB = nA; BuildLogo(); break;
            default: Console.Error.WriteLine("unknown style " + Style); return 1;
        }

        bool still = outPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
        int frames = still ? 1 : seconds * fps;
        string enc;
        if (still) enc = "-frames:v 1 \"" + outPath + "\"";
        else
        {
            // One render, one file per format: "{f}" in the output path is replaced by the format name.
            // Formats: a[9] (comma list, default h264). Settings are in VideoEncoders.
            string[] formats = (a.Length > 9 ? a[9] : "h264").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (formats.Length > 1 && !outPath.Contains("{f}")) { Console.Error.WriteLine("several formats need {f} in the output path"); return 1; }
            var sb = new StringBuilder("-filter_complex \"[0:v]scale=out_color_matrix=bt709:out_range=tv,format=yuv420p,split=" + formats.Length);
            for (int i = 0; i < formats.Length; i++) sb.Append("[v" + i + "]");
            sb.Append("\"");
            for (int i = 0; i < formats.Length; i++)
            {
                string f = formats[i].Trim().ToLowerInvariant(), args;
                if (!VideoEncoders.TryGetValue(f, out args)) { Console.Error.WriteLine("unknown format " + f); return 1; }
                sb.Append(" -map [v" + i + "] " + args.Replace("{gop}", (fps * 2).ToString()) +
                          " -colorspace bt709 -color_primaries bt709 -color_trc bt709 -movflags +faststart \"" + outPath.Replace("{f}", f) + "\"");
            }
            enc = sb.ToString();
        }
        var psi = new ProcessStartInfo(ffmpeg,
            "-hide_banner -loglevel error -y -f rawvideo -pix_fmt rgb24 -s " + W + "x" + H + " -r " + fps + " -i - " + enc);
        psi.UseShellExecute = false; psi.RedirectStandardInput = true;
        Console.InputEncoding = new System.Text.UTF8Encoding(false); // otherwise .NET writes a BOM into ffmpeg's stdin
        var p = Process.Start(psi);
        var stream = p.StandardInput.BaseStream;
        var buf = new byte[W * H * 3];
        var sw = Stopwatch.StartNew();
        for (int f = 0; f < frames; f++)
        {
            Frame(still ? phase : (double)f / frames, buf);
            stream.Write(buf, 0, buf.Length);
            if (!still && f % (fps * 5) == 0) Console.Error.Write("\r" + Style + " " + (f * 100 / frames) + "%   ");
        }
        stream.Close();
        p.WaitForExit();
        Console.Error.WriteLine("\r" + Style + " done in " + (int)sw.Elapsed.TotalSeconds + "s -> " + outPath);
        return p.ExitCode;
    }
}
