using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Threading;
using System.Windows.Forms;

// The settings window's look: its colours, and the few controls drawn by hand (tiles, switches, buttons, colour chips)
// so the window is dark all through and reads as one piece with the widgets.
static class Theme
{
    public static readonly Color Back = Color.FromArgb(27, 29, 34);
    public static readonly Color Side = Color.FromArgb(20, 22, 26);
    public static readonly Color Card = Color.FromArgb(37, 40, 47);
    public static readonly Color Hover = Color.FromArgb(48, 52, 61);
    public static readonly Color Selected = Color.FromArgb(44, 62, 104);
    public static readonly Color Accent = Color.FromArgb(96, 146, 255);
    public static readonly Color Text = Color.FromArgb(236, 238, 242);
    public static readonly Color Sub = Color.FromArgb(150, 156, 168);
    public static readonly Color Faint = Color.FromArgb(95, 100, 110);
    public static readonly Color Line = Color.FromArgb(48, 51, 58);
    public static readonly Color Warn = Color.FromArgb(240, 170, 90);

    public static float Scale = 1;
    public static int Px(float logical) { return (int)Math.Round(logical * Scale); }

    public static Font Body, Small, Bold, Head, Title;
    public static void MakeFonts()
    {
        Body = new Font("Segoe UI", 9.5f);
        Small = new Font("Segoe UI", 8.5f);
        Bold = new Font("Segoe UI Semibold", 9.5f);
        Head = new Font("Segoe UI Semibold", 8.25f);
        Title = new Font("Segoe UI Light", 17f);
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
class Drawn : Control
{
    protected bool hot;
    public Drawn()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        ForeColor = Theme.Text;
        Cursor = Cursors.Hand;
    }
    protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }
}

// A rounded button: Text, and Primary for the accent colour
class FlatButton : Drawn
{
    public bool Primary;
    public FlatButton(string text)
    {
        Text = text;
        Font = Theme.Body;
        TabStop = true;
        var size = TextRenderer.MeasureText(text, Font);
        Size = new Size(size.Width + Theme.Px(28), Theme.Px(30));
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        Color fill = !Enabled ? Color.FromArgb(32, 34, 40) : Primary ? (hot ? ControlPaint.Light(Theme.Accent, 0.15f) : Theme.Accent)
                   : hot ? Theme.Hover : Theme.Card;
        using (var p = Theme.Round(r, Theme.Px(6)))
        using (var b = new SolidBrush(fill)) g.FillPath(b, p);
        if (Focused && ShowFocusCues)
            using (var p = Theme.Round(new Rectangle(1, 1, Width - 3, Height - 3), Theme.Px(5)))
            using (var pen = new Pen(Theme.Accent, Theme.Px(1.5f))) g.DrawPath(pen, p);
        TextRenderer.DrawText(g, Text, Font, r, Enabled ? (Primary ? Color.White : Theme.Text) : Theme.Faint,
                              TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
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
    public Switch() { Size = new Size(Theme.Px(44), Theme.Px(24)); TabStop = true; }
    public bool On { get { return on; } set { on = value; Invalidate(); } }
    protected override void OnClick(EventArgs e)
    {
        if (!Enabled) return;
        on = !on;
        Invalidate();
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
        var r = new Rectangle(1, 1, Width - 3, Height - 3);
        Color track = !Enabled ? Color.FromArgb(40, 43, 50) : on ? Theme.Accent : (hot ? Color.FromArgb(70, 75, 86) : Color.FromArgb(58, 62, 72));
        using (var p = Theme.Round(r, r.Height / 2))
        using (var b = new SolidBrush(track)) g.FillPath(b, p);
        if (Focused && ShowFocusCues)
            using (var p = Theme.Round(r, r.Height / 2))
            using (var pen = new Pen(Color.White, Theme.Px(1.5f))) g.DrawPath(pen, p);
        int k = r.Height - Theme.Px(6);
        int x = on ? r.Right - k - Theme.Px(3) : r.X + Theme.Px(3);
        using (var b = new SolidBrush(Enabled ? Color.White : Theme.Faint)) g.FillEllipse(b, x, r.Y + Theme.Px(3), k, k);
    }
}

// Thumbnails, read from disk on a worker thread and shrunk once, so the window opens at once
static class Thumbs
{
    static readonly Dictionary<string, Image> done = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> queued = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public static Control Owner;   // told to redraw when one is ready
    public static Size Max = new Size(320, 180);

    public static Image Get(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        string key = path;
        try { key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks; } catch { }
        lock (done)
        {
            Image img;
            if (done.TryGetValue(key, out img)) return img;
            if (!queued.Add(key)) return null;
        }
        ThreadPool.QueueUserWorkItem(delegate
        {
            Image small = null;
            try
            {
                if (File.Exists(path))
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var src = Image.FromStream(fs))
                    {
                        float f = Math.Min(1f, Math.Min((float)Max.Width / src.Width, (float)Max.Height / src.Height));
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
            lock (done) done[key] = small;
            var o = Owner;
            if (small != null && o != null && o.IsHandleCreated)
                try { o.BeginInvoke((MethodInvoker)delegate { o.Invalidate(true); }); } catch { }
        });
        return null;
    }

    // Draws img to fill r (cropped to its shape), rounded
    public static void DrawCover(Graphics g, Image img, Rectangle r, int radius, int alpha)
    {
        using (var clip = Theme.Round(r, radius))
        {
            var old = g.Clip;
            g.SetClip(clip, CombineMode.Intersect);
            if (img == null)
                using (var b = new SolidBrush(Color.FromArgb(30, 32, 38))) g.FillRectangle(b, r);
            else
            {
                float f = Math.Max((float)r.Width / img.Width, (float)r.Height / img.Height);
                float w = img.Width * f, h = img.Height * f;
                var dest = new RectangleF(r.X + (r.Width - w) / 2, r.Y + (r.Height - h) / 2, w, h);
                if (alpha >= 255) g.DrawImage(img, dest);
                else
                {
                    var cm = new System.Drawing.Imaging.ColorMatrix();
                    cm.Matrix33 = alpha / 255f;
                    using (var ia = new System.Drawing.Imaging.ImageAttributes())
                    {
                        ia.SetColorMatrix(cm);
                        g.DrawImage(img, Rectangle.Round(dest), 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, ia);
                    }
                }
            }
            g.Clip = old;
        }
    }
}

// A picture tile with a name under it: a wallpaper style, a colour option, a widget
class Tile : Drawn
{
    public string ImagePath;
    public string Title, Note;
    public bool Selected, Faded, Struck;
    public string[] Swatches;   // hex colours drawn as dots on the picture
    public string Badge;        // a small label in the picture's corner ("Download", "On")
    public Tile(int w, int h) { Size = new Size(w, h); Font = Theme.Body; TabStop = true; }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        int pad = Theme.Px(6), rad = Theme.Px(8);
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        Color fill = Selected ? Theme.Selected : hot ? Theme.Hover : Theme.Card;
        using (var p = Theme.Round(r, rad))
        using (var b = new SolidBrush(fill)) g.FillPath(b, p);
        if (Selected || (Focused && ShowFocusCues))
            using (var p = Theme.Round(new Rectangle(1, 1, Width - 3, Height - 3), rad))
            using (var pen = new Pen(Selected ? Theme.Accent : Color.White, Theme.Px(2))) g.DrawPath(pen, p);
        int textH = Theme.Px(Note != null ? 40 : 26);
        var pic = new Rectangle(pad, pad, Width - 2 * pad, Height - 2 * pad - textH);
        Thumbs.DrawCover(g, Thumbs.Get(ImagePath), pic, Theme.Px(5), Faded ? 90 : 255);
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
        if (Badge != null)
        {
            var sz = TextRenderer.MeasureText(Badge, Theme.Small);
            var br = new Rectangle(pic.X + Theme.Px(6), pic.Y + Theme.Px(6), sz.Width + Theme.Px(6), sz.Height + Theme.Px(2));
            using (var p = Theme.Round(br, Theme.Px(4)))
            using (var b = new SolidBrush(Color.FromArgb(200, 15, 16, 20))) g.FillPath(b, p);
            TextRenderer.DrawText(g, Badge, Theme.Small, br, Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
        var tr = new Rectangle(pad + Theme.Px(2), pic.Bottom + Theme.Px(4), Width - 2 * pad - Theme.Px(4), Theme.Px(20));
        Font f = Struck ? new Font(Font, FontStyle.Strikeout) : Font;
        TextRenderer.DrawText(g, Title ?? "", f, tr, Faded ? Theme.Faint : Theme.Text,
                              TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        if (Struck) f.Dispose();
        if (Note != null)
        {
            var nr = new Rectangle(tr.X, tr.Bottom - Theme.Px(2), tr.Width, Theme.Px(18));
            TextRenderer.DrawText(g, Note, Theme.Small, nr, Theme.Sub,
                                  TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override bool IsInputKey(Keys k) { return k == Keys.Enter || k == Keys.Space || base.IsInputKey(k); }
    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) OnClick(EventArgs.Empty);
        else if (e.KeyCode == Keys.Apps && ContextMenuStrip != null) ContextMenuStrip.Show(this, new Point(Width / 2, Height / 2));
        base.OnKeyUp(e);
    }
}

// A colour chip (one of a style's custom colours) with its name under it
class Chip : Drawn
{
    public Color Color = Color.Gray;
    public string Caption;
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
    }
    protected override bool IsInputKey(Keys k) { return k == Keys.Enter || k == Keys.Space || base.IsInputKey(k); }
    protected override void OnKeyUp(KeyEventArgs e) { if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) OnClick(EventArgs.Empty); base.OnKeyUp(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
}

// A drop-down list in the dark colours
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
        ItemHeight = Theme.Px(24);
        IntegralHeight = false;
        MaxDropDownItems = 10;
    }
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        bool sel = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
        using (var b = new SolidBrush(sel ? Theme.Selected : Theme.Card)) e.Graphics.FillRectangle(b, e.Bounds);
        var r = e.Bounds;
        r.X += Theme.Px(6);
        TextRenderer.DrawText(e.Graphics, Items[e.Index].ToString(), Font, r, Enabled ? Theme.Text : Theme.Faint,
                              TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }
}

// A menu in the dark colours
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
    // A small image of colour dots, for a menu item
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
        return bmp;
    }
}

// Asks for one line of text (a name, a city, a colour code)
static class Ask
{
    public static string Text(IWin32Window owner, string title, string prompt, string start, int maxLength)
    {
        using (var f = new Form())
        {
            f.Text = title;
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.MaximizeBox = f.MinimizeBox = false;
            f.ShowInTaskbar = false;
            f.StartPosition = FormStartPosition.CenterParent;
            f.BackColor = Theme.Back;
            f.ForeColor = Theme.Text;
            f.Font = Theme.Body;
            f.AutoScaleMode = AutoScaleMode.None;
            int w = Theme.Px(380), pad = Theme.Px(16);
            var l = new Label { Text = prompt, AutoSize = true, MaximumSize = new Size(w - 2 * pad, 0), Location = new Point(pad, pad), ForeColor = Theme.Text };
            f.Controls.Add(l);
            var box = new TextBox
            {
                Text = start ?? "", MaxLength = maxLength, BorderStyle = BorderStyle.FixedSingle,
                BackColor = Theme.Card, ForeColor = Theme.Text, Font = Theme.Body,
                Location = new Point(pad, l.Bottom + Theme.Px(10)), Width = w - 2 * pad
            };
            f.Controls.Add(box);
            var ok = new FlatButton("OK") { Primary = true };
            var cancel = new FlatButton("Cancel");
            ok.Location = new Point(w - pad - ok.Width - cancel.Width - Theme.Px(8), box.Bottom + Theme.Px(16));
            cancel.Location = new Point(w - pad - cancel.Width, ok.Top);
            ok.Click += delegate { f.DialogResult = DialogResult.OK; };
            cancel.Click += delegate { f.DialogResult = DialogResult.Cancel; };
            f.Controls.Add(ok);
            f.Controls.Add(cancel);
            f.ClientSize = new Size(w, ok.Bottom + pad);
            box.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; f.DialogResult = DialogResult.OK; }
                else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; f.DialogResult = DialogResult.Cancel; }
            };
            f.Shown += delegate { box.Focus(); box.SelectAll(); };
            return f.ShowDialog(owner) == DialogResult.OK ? box.Text.Trim() : null;
        }
    }

    public static bool Yes(IWin32Window owner, string title, string question)
    {
        return MessageBox.Show(owner, question, title, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }
}
