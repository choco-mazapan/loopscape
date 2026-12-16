// The sidebar's icons: Tabler Icons (MIT, https://tabler.io/icons; THIRD-PARTY-NOTICES.txt), outline style, kept as
// their SVG path data on a 24-unit grid and drawn as lines 2 units wide with round ends, at any size.
// Build: build\build.ps1. C# 5 syntax only.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Text.RegularExpressions;

static class Icons
{
    static readonly Dictionary<string, string[]> Paths = new Dictionary<string, string[]> {
        { "apps", new[] { "M4 5a1 1 0 0 1 1 -1h4a1 1 0 0 1 1 1v4a1 1 0 0 1 -1 1h-4a1 1 0 0 1 -1 -1l0 -4", "M4 15a1 1 0 0 1 1 -1h4a1 1 0 0 1 1 1v4a1 1 0 0 1 -1 1h-4a1 1 0 0 1 -1 -1l0 -4", "M14 15a1 1 0 0 1 1 -1h4a1 1 0 0 1 1 1v4a1 1 0 0 1 -1 1h-4a1 1 0 0 1 -1 -1l0 -4", "M14 7l6 0", "M17 4l0 6" } },
        { "arrows-move", new[] { "M18 9l3 3l-3 3", "M15 12h6", "M6 9l-3 3l3 3", "M3 12h6", "M9 18l3 3l3 -3", "M12 15v6", "M15 6l-3 -3l-3 3", "M12 3v6" } },
        { "browser", new[] { "M4 8h16", "M4 6a2 2 0 0 1 2 -2h12a2 2 0 0 1 2 2v12a2 2 0 0 1 -2 2h-12a2 2 0 0 1 -2 -2l0 -12", "M8 4v4" } },
        { "eye", new[] { "M10 12a2 2 0 1 0 4 0a2 2 0 0 0 -4 0", "M21 12c-2.4 4 -5.4 6 -9 6c-3.6 0 -6.6 -2 -9 -6c2.4 -4 5.4 -6 9 -6c3.6 0 6.6 2 9 6" } },
        { "info-circle", new[] { "M3 12a9 9 0 1 0 18 0a9 9 0 0 0 -18 0", "M12 9h.01", "M11 12h1v4h1" } },
        { "layout-sidebar-left-collapse", new[] { "M4 6a2 2 0 0 1 2 -2h12a2 2 0 0 1 2 2v12a2 2 0 0 1 -2 2h-12a2 2 0 0 1 -2 -2l0 -12", "M9 4v16", "M15 10l-2 2l2 2" } },
        { "layout-sidebar-left-expand", new[] { "M4 6a2 2 0 0 1 2 -2h12a2 2 0 0 1 2 2v12a2 2 0 0 1 -2 2h-12a2 2 0 0 1 -2 -2l0 -12", "M9 4v16", "M14 10l2 2l-2 2" } },
        { "palette", new[] { "M12 21a9 9 0 0 1 0 -18c4.97 0 9 3.582 9 8c0 1.06 -.474 2.078 -1.318 2.828c-.844 .75 -1.989 1.172 -3.182 1.172h-2.5a2 2 0 0 0 -1 3.75a1.3 1.3 0 0 1 -1 2.25", "M7.5 10.5a1 1 0 1 0 2 0a1 1 0 1 0 -2 0", "M11.5 7.5a1 1 0 1 0 2 0a1 1 0 1 0 -2 0", "M15.5 10.5a1 1 0 1 0 2 0a1 1 0 1 0 -2 0" } },
        { "photo", new[] { "M15 8h.01", "M3 6a3 3 0 0 1 3 -3h12a3 3 0 0 1 3 3v12a3 3 0 0 1 -3 3h-12a3 3 0 0 1 -3 -3v-12", "M3 16l5 -5c.928 -.893 2.072 -.893 3 0l5 5", "M14 14l1 -1c.928 -.893 2.072 -.893 3 0l3 3" } },
        { "player-play", new[] { "M7 4v16l13 -8l-13 -8" } },
        { "search", new[] { "M3 10a7 7 0 1 0 14 0a7 7 0 1 0 -14 0", "M21 21l-6 -6" } },
        { "sun", new[] { "M8 12a4 4 0 1 0 8 0a4 4 0 1 0 -8 0", "M3 12h1m8 -9v1m8 8h1m-9 8v1m-6.4 -15.4l.7 .7m12.1 -.7l-.7 .7m0 11.4l.7 .7m-12.1 -.7l-.7 .7" } },
        { "user-circle", new[] { "M3 12a9 9 0 1 0 18 0a9 9 0 1 0 -18 0", "M9 10a3 3 0 1 0 6 0a3 3 0 1 0 -6 0", "M6.168 18.849a4 4 0 0 1 3.832 -2.849h4a4 4 0 0 1 3.834 2.855" } },
    };

    // Draws the icon in the box (a square works best), in colour c
    // each path's shapes, read once (an icon is drawn on every repaint of its row)
    static readonly Dictionary<string, List<Sub>> parsed = new Dictionary<string, List<Sub>>();
    static List<Sub> Parsed(string d)
    {
        List<Sub> l;
        if (!parsed.TryGetValue(d, out l)) parsed[d] = l = new List<Sub>(Parse(d));
        return l;
    }

    public static void Draw(Graphics g, string name, RectangleF box, Color c)
    {
        string[] ds;
        if (name == null || !Paths.TryGetValue(name, out ds)) return;
        float k = Math.Min(box.Width, box.Height) / 24f;
        float ox = box.X + (box.Width - 24 * k) / 2, oy = box.Y + (box.Height - 24 * k) / 2;
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Pen(c, 2 * k) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
        using (var dot = new SolidBrush(c))
            foreach (string d in ds)
                foreach (var sub in Parsed(d))
                {
                    var pts = new List<PointF>(sub.Points.Count);   // (the cached shape stays in its 24-unit grid)
                    foreach (var p in sub.Points) pts.Add(new PointF(ox + p.X * k, oy + p.Y * k));
                    // a dot ("h.01"): a round end alone isn't drawn reliably for so short a line
                    if (sub.Extent < 0.1f)
                    {
                        g.FillEllipse(dot, pts[0].X - k, pts[0].Y - k, 2 * k, 2 * k);
                        continue;
                    }
                    using (var gp = new GraphicsPath())
                    {
                        for (int i = 0; i < sub.Segs.Count; i++)
                        {
                            int a = sub.Segs[i][0], n = sub.Segs[i][1];   // start point, and 1 (a line) or 3 (a curve)
                            if (n == 1) gp.AddLine(pts[a], pts[a + 1]);
                            else gp.AddBezier(pts[a], pts[a + 1], pts[a + 2], pts[a + 3]);
                        }
                        if (sub.Closed) gp.CloseFigure();
                        g.DrawPath(pen, gp);
                    }
                }
        g.SmoothingMode = old;
    }

    class Sub
    {
        public readonly List<PointF> Points = new List<PointF>();
        public readonly List<int[]> Segs = new List<int[]>();
        public bool Closed;
        public float Extent;   // how far the points reach from the first one (a dot when tiny)
    }

    static readonly Regex Token = new Regex(@"[MmLlHhVvCcSsQqTtAaZz]|-?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?");

    // The path's pieces, each a run from one M to the next, as lines and cubic curves (arcs and quadratics converted)
    static List<Sub> Parse(string d)
    {
        var subs = new List<Sub>();
        var tok = new List<string>();
        foreach (Match m in Token.Matches(d)) tok.Add(m.Value);
        int i = 0;
        char cmd = 'M';
        PointF cur = PointF.Empty, start = PointF.Empty, lastCtl = PointF.Empty;
        char lastCmd = ' ';
        Sub s = null;
        Func<float> num = () => float.Parse(tok[i++], CultureInfo.InvariantCulture);
        Action<PointF> lineTo = p =>
        {
            s.Points.Add(p);
            s.Segs.Add(new[] { s.Points.Count - 2, 1 });
        };
        Action<PointF, PointF, PointF> curveTo = (c1, c2, p) =>
        {
            s.Points.Add(c1); s.Points.Add(c2); s.Points.Add(p);
            s.Segs.Add(new[] { s.Points.Count - 4, 3 });
        };
        while (i < tok.Count)
        {
            if (char.IsLetter(tok[i][0])) cmd = tok[i++][0];
            bool rel = char.IsLower(cmd);
            char up = char.ToUpperInvariant(cmd);
            float bx = rel ? cur.X : 0, by = rel ? cur.Y : 0;
            switch (up)
            {
                case 'M':
                    cur = new PointF(bx + num(), by + num());
                    start = cur;
                    s = new Sub();
                    s.Points.Add(cur);
                    subs.Add(s);
                    cmd = rel ? 'l' : 'L';   // (more pairs after an M are lines)
                    break;
                case 'L': cur = new PointF(bx + num(), by + num()); lineTo(cur); break;
                case 'H': cur = new PointF((rel ? cur.X : 0) + num(), cur.Y); lineTo(cur); break;
                case 'V': cur = new PointF(cur.X, (rel ? cur.Y : 0) + num()); lineTo(cur); break;
                case 'C':
                {
                    var c1 = new PointF(bx + num(), by + num()); var c2 = new PointF(bx + num(), by + num()); var p = new PointF(bx + num(), by + num());
                    curveTo(c1, c2, p); lastCtl = c2; cur = p; break;
                }
                case 'S':
                {
                    var c1 = "CcSs".IndexOf(lastCmd) >= 0 ? new PointF(2 * cur.X - lastCtl.X, 2 * cur.Y - lastCtl.Y) : cur;
                    var c2 = new PointF(bx + num(), by + num()); var p = new PointF(bx + num(), by + num());
                    curveTo(c1, c2, p); lastCtl = c2; cur = p; break;
                }
                case 'Q':
                {
                    var q = new PointF(bx + num(), by + num()); var p = new PointF(bx + num(), by + num());
                    curveTo(Lerp(cur, q, 2f / 3), Lerp(p, q, 2f / 3), p); lastCtl = q; cur = p; break;
                }
                case 'A':
                {
                    float rx = num(), ry = num(), rot = num(), large = num(), sweep = num();
                    var p = new PointF(bx + num(), by + num());
                    Arc(cur, rx, ry, rot, large != 0, sweep != 0, p, curveTo, lineTo);
                    cur = p; break;
                }
                case 'Z':
                    if (cur != start) lineTo(start);
                    s.Closed = true; cur = start; break;
                default: i++; break;   // (T isn't used by these icons)
            }
            lastCmd = cmd;
        }
        foreach (var sub in subs)
            foreach (var p in sub.Points)
                sub.Extent = Math.Max(sub.Extent, Math.Abs(p.X - sub.Points[0].X) + Math.Abs(p.Y - sub.Points[0].Y));
        return subs;
    }

    static PointF Lerp(PointF a, PointF b, float t) { return new PointF(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t); }

    // An SVG arc (from p0 to p1) as cubic curves, each a quarter turn at most (SVG 1.1, appendix F.6)
    static void Arc(PointF p0, float rx, float ry, float rotDeg, bool large, bool sweep, PointF p1,
                    Action<PointF, PointF, PointF> curveTo, Action<PointF> lineTo)
    {
        if (rx == 0 || ry == 0 || p0 == p1) { lineTo(p1); return; }
        rx = Math.Abs(rx); ry = Math.Abs(ry);
        double phi = rotDeg * Math.PI / 180, cos = Math.Cos(phi), sin = Math.Sin(phi);
        double dx = (p0.X - p1.X) / 2.0, dy = (p0.Y - p1.Y) / 2.0;
        double x1 = cos * dx + sin * dy, y1 = -sin * dx + cos * dy;
        double l = x1 * x1 / (rx * rx) + y1 * y1 / (ry * ry);
        if (l > 1) { rx *= (float)Math.Sqrt(l); ry *= (float)Math.Sqrt(l); }
        double num = rx * rx * ry * ry - rx * rx * y1 * y1 - ry * ry * x1 * x1;
        double den = rx * rx * y1 * y1 + ry * ry * x1 * x1;
        double co = Math.Sqrt(Math.Max(0, num / den)) * (large == sweep ? -1 : 1);
        double cx1 = co * rx * y1 / ry, cy1 = -co * ry * x1 / rx;
        double cx = cos * cx1 - sin * cy1 + (p0.X + p1.X) / 2.0, cy = sin * cx1 + cos * cy1 + (p0.Y + p1.Y) / 2.0;
        Func<double, double, double, double, double> angle = (ux, uy, vx, vy) =>
        {
            double a = Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy);
            return a;
        };
        double t1 = angle(1, 0, (x1 - cx1) / rx, (y1 - cy1) / ry);
        double dt = angle((x1 - cx1) / rx, (y1 - cy1) / ry, (-x1 - cx1) / rx, (-y1 - cy1) / ry);
        if (!sweep && dt > 0) dt -= 2 * Math.PI;
        else if (sweep && dt < 0) dt += 2 * Math.PI;
        int n = (int)Math.Ceiling(Math.Abs(dt) / (Math.PI / 2) - 1e-9);
        if (n < 1) n = 1;
        double step = dt / n, kk = 4.0 / 3 * Math.Tan(step / 4);
        Func<double, PointF> at = t => new PointF((float)(cx + rx * Math.Cos(t) * cos - ry * Math.Sin(t) * sin), (float)(cy + rx * Math.Cos(t) * sin + ry * Math.Sin(t) * cos));
        Func<double, PointF> der = t => new PointF((float)(-rx * Math.Sin(t) * cos - ry * Math.Cos(t) * sin), (float)(-rx * Math.Sin(t) * sin + ry * Math.Cos(t) * cos));
        double ta = t1;
        for (int j = 0; j < n; j++)
        {
            double tb = ta + step;
            PointF a = at(ta), b = at(tb), da = der(ta), db = der(tb);
            var c1 = new PointF(a.X + (float)kk * da.X, a.Y + (float)kk * da.Y);
            var c2 = new PointF(b.X - (float)kk * db.X, b.Y - (float)kk * db.Y);
            curveTo(c1, c2, j == n - 1 ? p1 : b);
            ta = tb;
        }
    }
}
