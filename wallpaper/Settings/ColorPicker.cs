using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

// A color picker drawn as the window is (Windows' own color dialog is the old grey one): a square of the hue's
// shades (across: how much color, down: how light), the hues in a bar under it, the color before and the one picked
// side by side, its code to type, and Use / Cancel. It opens under the color clicked; a click elsewhere, or Esc,
// leaves the color as it was. Arrow keys move in the square (with Shift, along the hues); Enter uses the color.
class ColorPicker : Form
{
    float hue, sat, val;          // the color picked (hue 0..360, the others 0..1)
    readonly Color before;
    readonly Action<Color> chosen;
    readonly PadBox code;
    readonly FlatButton use, cancel;
    Rectangle square, bar, swatch;
    Bitmap shades; float shadesHue = -1;
    int dragging;                 // 1: in the square, 2: on the bar
    bool done, typing, enterDown;

    public static void Open(Form owner, Control under, Color start, Action<Color> chosen, Action closed)
    {
        var p = new ColorPicker(start, chosen);
        p.FormClosed += delegate { if (closed != null) closed(); };
        try { Place(p, owner, under); }
        catch { p.Dispose(); throw; }
    }
    static void Place(ColorPicker p, Form owner, Control under)
    {
        var at = under.PointToScreen(new Point(0, under.Height + Theme.Px(6)));
        var work = Screen.FromControl(under).WorkingArea;
        // (kept on the screen: above the color when there's no room under it)
        if (at.Y + p.Height > work.Bottom) at.Y = under.PointToScreen(Point.Empty).Y - p.Height - Theme.Px(6);
        at.X = Math.Max(work.Left, Math.Min(at.X, work.Right - p.Width));
        at.Y = Math.Max(work.Top, Math.Min(at.Y, work.Bottom - p.Height));
        p.Location = at;
        p.Show(owner);
        p.Activate();
    }

    ColorPicker(Color start, Action<Color> chosen)
    {
        before = start;
        this.chosen = chosen;
        ToHsv(start, out hue, out sat, out val);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        BackColor = Theme.Card;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        AccessibleName = "Pick a color";
        int pad = Theme.Px(14), w = Theme.Px(260);
        square = new Rectangle(pad, pad, w, Theme.Px(170));
        bar = new Rectangle(pad, square.Bottom + Theme.Px(12), w, Theme.Px(14));
        swatch = new Rectangle(pad, bar.Bottom + Theme.Px(16), Theme.Px(72), Theme.Px(32));
        code = new PadBox { Width = w - swatch.Width - Theme.Px(10), AccessibleName = "Color code", MaxLength = 7, Font = Theme.Body, BackColor = Theme.Back, ForeColor = Theme.Text };
        code.Location = new Point(swatch.Right + Theme.Px(10), swatch.Top + (swatch.Height - code.Height) / 2);
        code.TextChanged += delegate
        {
            if (typing) return;
            code.ForeColor = Theme.Text;
            Color c;
            if (TryCode(code.Text, out c)) { ToHsv(c, out hue, out sat, out val); typing = true; Invalidate(); typing = false; }
        };
        Controls.Add(code);
        cancel = new FlatButton("Cancel") { OnCard = true };
        use = new FlatButton("Use") { Primary = true };
        int by = swatch.Bottom + Theme.Px(16);
        use.Location = new Point(square.Right - use.Width, by);
        cancel.Location = new Point(use.Left - Theme.Px(8) - cancel.Width, by);
        use.Click += delegate { Finish(true); };
        cancel.Click += delegate { Finish(false); };
        Controls.Add(cancel); Controls.Add(use);
        ClientSize = new Size(square.Right + pad, use.Bottom + pad);
        ShowCode();
        // (checked again once queued: the click that took the focus away may have given it back)
        Deactivate += delegate { if (!done) BeginInvoke((MethodInvoker)delegate { if (!done && !IsDisposed && !ContainsFocus && Form.ActiveForm != this) Finish(false); }); };
    }

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; }   // CS_DROPSHADOW
    }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        using (var path = Theme.Round(new Rectangle(0, 0, Width, Height), Theme.Px(10))) Region = new Region(path);
    }
    protected override void OnShown(EventArgs e) { base.OnShown(e); if (!done) { ActiveControl = null; Focus(); } }

    Color Now { get { return FromHsv(hue, sat, val); } }
    static string CodeOf(Color c) { return "#" + c.R.ToString("x2") + c.G.ToString("x2") + c.B.ToString("x2"); }
    void ShowCode()
    {
        var c = Now;
        typing = true;
        code.Text = CodeOf(c);
        typing = false;
    }

    void Finish(bool keep)
    {
        if (done) return;
        // a code typed that isn't one: said, and the picker stays (rather than the color before being kept)
        Color typed;
        if (keep && code.Text != CodeOf(Now) && !TryCode(code.Text, out typed))
        {
            code.ForeColor = Theme.Warn; code.Focus(); code.SelectAll();
            return;
        }
        done = true;
        Color c = Now;
        Close();
        if (keep && chosen != null) chosen(c);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keys)
    {
        if (keys == Keys.Escape) { Finish(false); return true; }
        if (keys == Keys.Enter) { enterDown = true; return true; }
        if (!code.Focused)
        {
            Keys k = keys & Keys.KeyCode;
            bool shift = (keys & Keys.Shift) != 0;
            float step = 1 / 100f;
            if (k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down)
            {
                int d = k == Keys.Left || k == Keys.Down ? -1 : 1;
                if (shift) hue = (hue + d * 2 + 360) % 360;
                else if (k == Keys.Left || k == Keys.Right) sat = Clamp(sat + d * step);
                else val = Clamp(val + d * step);
                ShowCode(); Invalidate();
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keys);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.KeyCode == Keys.Enter && enterDown) { enterDown = false; e.Handled = true; Finish(!cancel.Focused); }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (Rectangle.Inflate(square, Theme.Px(4), Theme.Px(4)).Contains(e.Location)) dragging = 1;
        else if (Rectangle.Inflate(bar, 0, Theme.Px(6)).Contains(e.Location)) dragging = 2;
        else return;
        ActiveControl = null; Focus();
        Capture = true;
        Track(e.Location);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragging != 0) Track(e.Location);
        else Cursor = square.Contains(e.Location) || Rectangle.Inflate(bar, 0, Theme.Px(6)).Contains(e.Location) ? Cursors.Cross : Cursors.Default;
    }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); dragging = 0; Capture = false; }
    void Track(Point p)
    {
        if (dragging == 1)
        {
            sat = Clamp((p.X - square.Left) / (float)square.Width);
            val = Clamp(1 - (p.Y - square.Top) / (float)square.Height);
        }
        else hue = Clamp((p.X - bar.Left) / (float)bar.Width) * 359.9f;
        ShowCode();
        Invalidate(new Rectangle(0, 0, ClientSize.Width, swatch.Bottom + Theme.Px(4)));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        using (var pen = new Pen(Theme.Line)) using (var p = Theme.Round(new Rectangle(0, 0, Width - 1, Height - 1), Theme.Px(10))) g.DrawPath(pen, p);
        // the square: the hue's shades (made once per hue)
        if (shades == null || shadesHue != hue)
        {
            if (shades != null) shades.Dispose();
            shades = new Bitmap(square.Width, square.Height);
            using (var sg = Graphics.FromImage(shades))
            {
                var r = new Rectangle(0, 0, square.Width, square.Height);
                using (var across = new LinearGradientBrush(r, Color.White, FromHsv(hue, 1, 1), 0f)) sg.FillRectangle(across, r);
                using (var down = new LinearGradientBrush(r, Color.FromArgb(0, 0, 0, 0), Color.Black, 90f)) sg.FillRectangle(down, r);
            }
            shadesHue = hue;
        }
        using (var clip = Theme.Round(square, Theme.Px(6)))
        {
            var old = g.Clip; g.SetClip(clip, CombineMode.Intersect);
            g.DrawImage(shades, square);
            g.Clip = old; old.Dispose();
        }
        // the hues
        using (var path = Theme.Round(bar, bar.Height / 2))
        using (var hb = new LinearGradientBrush(bar, Color.Red, Color.Red, 0f))
        {
            var blend = new ColorBlend(7);
            for (int i = 0; i < 7; i++) { blend.Colors[i] = FromHsv(i * 60 % 360, 1, 1); blend.Positions[i] = i / 6f; }
            hb.InterpolationColors = blend;
            g.FillPath(hb, path);
        }
        // where the color is: a ring in the square, a knob on the bar
        var c = Now;
        int rr = Theme.Px(7);
        var at = new Point(square.Left + (int)(sat * square.Width), square.Top + (int)((1 - val) * square.Height));
        using (var w = new Pen(Color.White, Theme.Px(2))) g.DrawEllipse(w, at.X - rr, at.Y - rr, 2 * rr, 2 * rr);
        using (var k = new Pen(Color.FromArgb(120, 0, 0, 0), 1)) g.DrawEllipse(k, at.X - rr - 1, at.Y - rr - 1, 2 * rr + 2, 2 * rr + 2);
        int kx = bar.Left + (int)(hue / 360f * bar.Width), kr = Theme.Px(9);
        var knob = new Rectangle(kx - kr, bar.Top + bar.Height / 2 - kr, 2 * kr, 2 * kr);
        using (var b = new SolidBrush(FromHsv(hue, 1, 1))) g.FillEllipse(b, knob);
        using (var w = new Pen(Color.White, Theme.Px(2))) g.DrawEllipse(w, knob);
        // before | now
        var left = new Rectangle(swatch.Left, swatch.Top, swatch.Width / 2, swatch.Height);
        var right = new Rectangle(left.Right, swatch.Top, swatch.Width - left.Width, swatch.Height);
        using (var path = Theme.Round(swatch, Theme.Px(6)))
        {
            var old = g.Clip; g.SetClip(path, CombineMode.Intersect);
            using (var b = new SolidBrush(before)) g.FillRectangle(b, left);
            using (var b = new SolidBrush(c)) g.FillRectangle(b, right);
            g.Clip = old; old.Dispose();
            using (var pen = new Pen(Theme.Line)) g.DrawPath(pen, path);
        }
    }

    protected override void Dispose(bool disposing) { if (disposing && shades != null) shades.Dispose(); base.Dispose(disposing); }

    static float Clamp(float v) { return v < 0 ? 0 : v > 1 ? 1 : v; }

    static bool TryCode(string text, out Color c)
    {
        c = Color.Empty;
        string t = (text ?? "").Trim().TrimStart('#');
        int n;
        if (t.Length != 6 || !int.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out n)) return false;
        c = Color.FromArgb((n >> 16) & 255, (n >> 8) & 255, n & 255);
        return true;
    }

    static void ToHsv(Color c, out float h, out float s, out float v)
    {
        float r = c.R / 255f, g = c.G / 255f, b = c.B / 255f;
        float max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        v = max;
        s = max <= 0 ? 0 : d / max;
        if (d <= 0) h = 0;
        else if (max == r) h = 60 * (((g - b) / d) % 6);
        else if (max == g) h = 60 * ((b - r) / d + 2);
        else h = 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
    }

    static Color FromHsv(float h, float s, float v)
    {
        float c = v * s, x = c * (1 - Math.Abs(h / 60f % 2 - 1)), m = v - c;
        float r, g, b;
        if (h < 60) { r = c; g = x; b = 0; }
        else if (h < 120) { r = x; g = c; b = 0; }
        else if (h < 180) { r = 0; g = c; b = x; }
        else if (h < 240) { r = 0; g = x; b = c; }
        else if (h < 300) { r = x; g = 0; b = c; }
        else { r = c; g = 0; b = x; }
        return Color.FromArgb((int)Math.Round((r + m) * 255), (int)Math.Round((g + m) * 255), (int)Math.Round((b + m) * 255));
    }
}
