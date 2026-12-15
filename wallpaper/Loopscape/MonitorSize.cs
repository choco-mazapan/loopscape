using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

static partial class Loopscape
{
    // ---------------- Monitor sizes ----------------
    // How big each monitor really is, in millimetres, from its EDID (the data the monitor hands Windows), for
    // spanning one picture over monitors of different pixel density (SpanCanvas). 0 x 0 when it can't be read.
    // The detailed timing's millimetre size is used: the coarser centimetre field at bytes 21 and 22 is wrong on some
    // monitors (a 27" LG reports 53 x 30 cm there and 597 x 336 mm in its timing).

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MONITORINFOEX
    {
        public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfoEx(IntPtr m, ref MONITORINFOEX mi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevices(string device, int index, ref DISPLAY_DEVICE dd, int flags);

    // The size of the monitor Windows calls device (\\.\DISPLAY1), as { width, height } in mm, or null
    static int[] MonitorMm(string device)
    {
        try
        {
            // the monitor on that output, by its device interface name: \\?\DISPLAY#SAM707A#5&29904363&0&UID176385#{...}
            for (int i = 0; ; i++)
            {
                var dd = new DISPLAY_DEVICE(); dd.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
                if (!EnumDisplayDevices(device, i, ref dd, 1 /*EDD_GET_DEVICE_INTERFACE_NAME*/)) return null;
                if ((dd.StateFlags & 1 /*ACTIVE*/) == 0 || string.IsNullOrEmpty(dd.DeviceID)) continue;
                string[] p = dd.DeviceID.Split('#');
                if (p.Length < 3) continue;
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\DISPLAY\" + p[1] + @"\" + p[2] + @"\Device Parameters"))
                {
                    var edid = k == null ? null : k.GetValue("EDID") as byte[];
                    int[] mm = EdidMm(edid);
                    if (mm != null) return mm;
                }
            }
        }
        catch (Exception e) { Log("monitor size: " + e.Message); return null; }
    }

    // An EDID's image size in mm: its first detailed timing's, else the centimetre field; null if neither is
    // believable (no size, which projectors and TVs often give, or a shape no monitor has)
    internal static int[] EdidMm(byte[] e)
    {
        if (e == null || e.Length < 128) return null;
        if (e[54] != 0 || e[55] != 0)   // (a pixel clock: the first descriptor is a timing, not text)
        {
            int w = e[66] + ((e[68] >> 4) << 8), h = e[67] + ((e[68] & 15) << 8);
            if (Plausible(w, h)) return new[] { w, h };
        }
        int cw = e[21] * 10, ch = e[22] * 10;
        return Plausible(cw, ch) ? new[] { cw, ch } : null;
    }
    static bool Plausible(int w, int h)
    {
        if (w < 100 || h < 60 || w > 3000 || h > 2000) return false;   // (smaller than a 5" screen or larger than a 130" one)
        double r = (double)w / h;
        return r > 0.25 && r < 4.5;
    }
}

static partial class Loopscape
{
    // EDID sizes by device name (\\.\DISPLAY1): read once, then again when the monitors change (NoteDisplayChange
    // clears this), since a cable can move to another monitor on the same output
    static readonly Dictionary<string, int[]> monitorMm = new Dictionary<string, int[]>();
    static int[] CachedMonitorMm(string device)
    {
        if (string.IsNullOrEmpty(device)) return null;
        lock (monitorMm)
        {
            int[] mm;
            if (!monitorMm.TryGetValue(device, out mm)) monitorMm[device] = mm = MonitorMm(device);
            return mm;
        }
    }
    static void ForgetMonitorSizes() { lock (monitorMm) monitorMm.Clear(); }

    // ---------------- Spanning monitors of different density ----------------
    // One surface covers every monitor (SurfaceLayout). When the monitors' pixels aren't the same size, one picture
    // stretched over them in pixels would look bigger on the coarser monitor and jump at the edge between them. So
    // the picture is laid out on a "canvas" in the main monitor's pixels instead: every monitor takes the room it
    // really has (its pixel size times main density / its density), next to the monitor it sits beside in Windows'
    // arrangement. The video fills the canvas (cropped to its shape, as --panscan=1.0 does), and a small GPU shader
    // shows each monitor its own part of it. mpv runs the shader on the decoded frame (a MAIN hook) and gets back a
    // picture the size of the surface, which it then shows 1:1 (--video-aspect-override: the surface's shape).

    // Styles that are one picture in the middle (a test card, a planet, a bouncing logo): while spanning, each
    // monitor shows the whole of it instead of its part of one stretched picture (EachShader)
    static readonly HashSet<string> WholePictureStyles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "crt", "bounce", "radar", "eclipse", "moon", "rings" };
    // Of those, the ones with a panorama made for spanning (the bouncing logo crosses from monitor to monitor): that
    // plays over the monitors as one picture, like any panorama; their 16:9 video still shows whole on each
    static bool WholePictureOnly(string name) { return WholePictureStyles.Contains(name) && !name.Equals("bounce", StringComparison.OrdinalIgnoreCase); }
    // A panorama (styles\32x9-<h>p\<style>.mp4)
    static bool IsPanorama(string video)
    {
        try { return video != null && WideFolder.IsMatch(Path.GetFileName(Path.GetDirectoryName(video))); } catch { return false; }
    }

    class SpanCanvas
    {
        public RECT Union;         // the surface, in screen px
        public string Shader;      // the real-size shader's text (also what tells two layouts apart); null: a plain stretch
        public string Each;        // the shader that shows the whole video on each monitor
    }

    // The shaders for these monitors (null for one monitor). Shader is null when one plain stretch is right: a size
    // not known, or every monitor within 3% of the main one's density.
    static SpanCanvas SpanCanvasFor(List<Display> displays)
    {
        if (displays.Count < 2) return null;
        var u0 = Union(displays);
        var each = EachShader(displays, u0);
        double dMain = Density(displays[0]);
        var k = new double[displays.Count];   // canvas units (main px) per pixel of each monitor
        bool differs = false;
        for (int i = 0; i < displays.Count; i++)
        {
            double d = Density(displays[i]);
            k[i] = d > 0 && dMain > 0 ? dMain / d : 1;
            if (Math.Abs(k[i] - 1) > 0.03) differs = true;
        }
        if (!differs) return new SpanCanvas { Union = u0, Each = each };

        // each monitor's place on the canvas: the main one where it is; the others in turn, next to the first one
        // already placed that they touch (keeping the offset of their centres along the edge), else scaled around
        // their own top left corner
        int n = displays.Count;
        var px = new RECT[n]; var cv = new double[n][];   // cv: { left, top, width, height } on the canvas
        for (int i = 0; i < n; i++) px[i] = displays[i].Bounds;
        cv[0] = new double[] { px[0].L, px[0].T, px[0].R - px[0].L, px[0].B - px[0].T };
        var placed = new List<int> { 0 };
        for (int pass = 0; pass < n && placed.Count < n; pass++)
            for (int i = 1; i < n; i++)
            {
                if (placed.Contains(i)) continue;
                double w = (px[i].R - px[i].L) * k[i], h = (px[i].B - px[i].T) * k[i];
                foreach (int j in placed)
                {
                    var a = px[i]; var b = px[j]; var c = cv[j];
                    bool vOverlap = a.T < b.B && b.T < a.B, hOverlap = a.L < b.R && b.L < a.R;
                    // (the offset at this monitor's scale: two monitors stacked beside a third stay apart on the canvas)
                    double cyOff = ((a.T + a.B) / 2.0 - (b.T + b.B) / 2.0) * k[i], cxOff = ((a.L + a.R) / 2.0 - (b.L + b.R) / 2.0) * k[i];
                    double[] r = null;
                    if (a.L == b.R && vOverlap) r = new[] { c[0] + c[2], c[1] + c[3] / 2 + cyOff - h / 2, w, h };
                    else if (a.R == b.L && vOverlap) r = new[] { c[0] - w, c[1] + c[3] / 2 + cyOff - h / 2, w, h };
                    else if (a.T == b.B && hOverlap) r = new[] { c[0] + c[2] / 2 + cxOff - w / 2, c[1] + c[3], w, h };
                    else if (a.B == b.T && hOverlap) r = new[] { c[0] + c[2] / 2 + cxOff - w / 2, c[1] - h, w, h };
                    if (r != null) { cv[i] = r; placed.Add(i); break; }
                }
            }
        for (int i = 1; i < n; i++)
            if (cv[i] == null) cv[i] = new double[] { px[i].L, px[i].T, (px[i].R - px[i].L) * k[i], (px[i].B - px[i].T) * k[i] };

        // the canvas: what holds every monitor's part
        double cl = double.MaxValue, ct = double.MaxValue, cr = double.MinValue, cb = double.MinValue;
        foreach (var c in cv) { cl = Math.Min(cl, c[0]); ct = Math.Min(ct, c[1]); cr = Math.Max(cr, c[0] + c[2]); cb = Math.Max(cb, c[1] + c[3]); }
        var u = Union(displays);
        int uw = u.R - u.L, uh = u.B - u.T;

        var sb = new System.Text.StringBuilder();
        sb.Append("//!HOOK MAIN\n//!BIND HOOKED\n//!DESC Loopscape: one picture over monitors of different density\n");
        sb.Append("//!WIDTH " + uw + "\n//!HEIGHT " + uh + "\n\n");
        sb.Append("vec4 hook() {\n");
        sb.Append("    vec2 p = HOOKED_pos * vec2(" + F(uw) + ", " + F(uh) + ");   // a pixel of the surface\n");
        sb.Append("    vec2 c = p;   // where it is on the canvas\n");
        // (each monitor's own part; a pixel between monitors, which no one sees, stays where it is)
        for (int i = 0; i < n; i++)
        {
            double l = px[i].L - u.L, t = px[i].T - u.T, w = px[i].R - px[i].L, h = px[i].B - px[i].T;
            sb.Append("    if (p.x >= " + F(l) + " && p.x < " + F(l + w) + " && p.y >= " + F(t) + " && p.y < " + F(t + h) + ") " +
                      "c = vec2(" + F(cv[i][0] - cl) + ", " + F(cv[i][1] - ct) + ") + (p - vec2(" + F(l) + ", " + F(t) + ")) * " + F(k[i]) + ";\n");
        }
        double cw = cr - cl, ch = cb - ct;
        sb.Append("    vec2 n = c / vec2(" + F(cw) + ", " + F(ch) + ");\n");
        // the video fills the canvas, cropped to its shape like --panscan=1.0
        sb.Append("    float va = HOOKED_size.x / HOOKED_size.y, ca = " + F(cw / ch) + ";\n");
        sb.Append("    vec2 uv = va > ca ? vec2(0.5 + (n.x - 0.5) * ca / va, n.y) : vec2(n.x, 0.5 + (n.y - 0.5) * va / ca);\n");
        sb.Append("    return HOOKED_tex(uv);\n}\n");
        return new SpanCanvas { Union = u, Shader = sb.ToString(), Each = each };
    }

    // The whole video on each monitor, filling it (cropped to its shape, as on a monitor of its own)
    static string EachShader(List<Display> displays, RECT u)
    {
        int uw = u.R - u.L, uh = u.B - u.T;
        var sb = new System.Text.StringBuilder();
        sb.Append("//!HOOK MAIN\n//!BIND HOOKED\n//!DESC Loopscape: the whole picture on each monitor\n");
        sb.Append("//!WIDTH " + uw + "\n//!HEIGHT " + uh + "\n\n");
        sb.Append("vec4 hook() {\n");
        sb.Append("    vec2 p = HOOKED_pos * vec2(" + F(uw) + ", " + F(uh) + ");\n");
        sb.Append("    vec2 n = HOOKED_pos; float ma = " + F(uw / (double)uh) + ";   // where on its monitor, and the monitor's shape\n");
        foreach (var d in displays)
        {
            double l = d.Bounds.L - u.L, t = d.Bounds.T - u.T, w = d.Bounds.R - d.Bounds.L, h = d.Bounds.B - d.Bounds.T;
            sb.Append("    if (p.x >= " + F(l) + " && p.x < " + F(l + w) + " && p.y >= " + F(t) + " && p.y < " + F(t + h) + ") " +
                      "{ n = (p - vec2(" + F(l) + ", " + F(t) + ")) / vec2(" + F(w) + ", " + F(h) + "); ma = " + F(w / h) + "; }\n");
        }
        sb.Append("    float va = HOOKED_size.x / HOOKED_size.y;\n");
        sb.Append("    vec2 uv = va > ma ? vec2(0.5 + (n.x - 0.5) * ma / va, n.y) : vec2(n.x, 0.5 + (n.y - 0.5) * va / ma);\n");
        sb.Append("    return HOOKED_tex(uv);\n}\n");
        return sb.ToString();
    }

    // A number for GLSL: always with a decimal point (an int where a float goes doesn't compile everywhere)
    static string F(double d) { return d.ToString("0.0#####", System.Globalization.CultureInfo.InvariantCulture); }

    // Pixels per mm (across and down averaged), or 0 if the monitor's size isn't known
    static double Density(Display d)
    {
        if (d.Mm == null) return 0;
        double w = d.Bounds.R - d.Bounds.L, h = d.Bounds.B - d.Bounds.T, mw = d.Mm[0], mh = d.Mm[1];
        if ((w > h) != (mw > mh) && w != h && mw != mh) { double t = mw; mw = mh; mh = t; }   // (turned to portrait: the EDID keeps its landscape size)
        return (w / mw + h / mh) / 2;
    }

    // The span shader for a video on a surface with these bounds, or null (none: mpv fills the surface itself)
    static string SpanShaderFor(RECT bounds, string video)
    {
        var c = spanCanvas;
        if (c == null || !SameRect(c.Union, bounds)) return null;
        return video != null && !IsPanorama(video) && WholePictureStyles.Contains(StyleName(video)) ? c.Each : c.Shader;
    }
    // Its file (both shaders are written when the monitors are laid out)
    static string SpanShaderFile(string shader)
    {
        var c = spanCanvas;
        return Path.Combine(State, "span-" + PipeName + (c != null && shader == c.Each ? "-each" : "") + ".glsl");
    }

    // The shaders the surfaces were last laid out with (CreatePlayers, FitSurfaces)
    static volatile SpanCanvas spanCanvas;
    static void UpdateSpanCanvas(List<Display> displays, List<RECT> layout)
    {
        var c = layout.Count == 1 && displays.Count > 1 ? SpanCanvasFor(displays) : null;
        if (c != null)
            try
            {
                Directory.CreateDirectory(State);
                File.WriteAllText(Path.Combine(State, "span-" + PipeName + "-each.glsl"), c.Each);
                if (c.Shader != null) File.WriteAllText(Path.Combine(State, "span-" + PipeName + ".glsl"), c.Shader);
            }
            catch (Exception e) { Log("span: can't write the shaders: " + e.Message); c = null; }
        var was = spanCanvas;
        string now = c == null ? "" : c.Shader ?? "plain", before = was == null ? "" : was.Shader ?? "plain";
        if (now != before)
            Log(c == null ? "span: off" : c.Shader == null ? "span: one stretch over all monitors" : "span: each monitor at its real size (" + Describe(c.Union) + ")");
        spanCanvas = c;
    }
}
