// Another wallpaper came on: the Wallpaper page's header changes where it is (PinnedHeader.cs ShowHeader), its picture
// and name fading from one to the next. (Building the page again for it froze the window for 0.1-0.2 s, twice a
// change, and took the Next button away under the mouse.)
// Build: build\build.ps1. C# 5 syntax only.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

partial class SettingsForm
{
    // ---- when to look ----

    // Next was asked for: the files are looked at more often for a while, so the window changes with the wallpaper
    // rather than up to a second after
    void NextWallpaper()
    {
        ExpectSwitch();
        Command("next", false, "Loopscape isn't running");
    }
    const int PollMs = 1000;
    bool expecting;   // (for 8 seconds: Poll)
    int expectedAt;
    void ExpectSwitch() { expecting = true; expectedAt = Environment.TickCount; PollEvery(100); }
    void PollEvery(int ms) { if (poll.Interval != ms) poll.Interval = ms; }

    static readonly string StatusFile = Path.Combine(Files.State, "wallstatus.txt"), ScreensFile = Path.Combine(Files.State, "wallscreens.txt");

    // Another wallpaper is on, but its picture is still loading (or Loopscape is writing the file this moment): looked
    // at again shortly, so that everything changes at once, with the picture. Not waited for longer than a second and a half.
    string comingFor, comingWith;
    int comingSince;
    List<KeyValuePair<string, bool>> coming;   // the pictures it needs, and whether the large one
    bool PictureComing()
    {
        if (head == null || page != "Wallpaper") return false;
        string style = PlayingStyle();
        if (style == head.Style) { comingFor = null; return false; }
        if (comingFor != style) { comingFor = style; comingSince = Environment.TickCount; coming = null; }
        if (unchecked(Environment.TickCount - comingSince) > 1500) return false;
        if (style.Length == 0) return true;
        string still = StillOf(style);
        if (!File.Exists(still)) return Previews.Has(style) && Previews.First(style) == null;   // (no still on this PC: its preview's first frame, as the frame draws it)
        bool here = Thumbs.Get(still) != null;   // (the accent color is picked from it)
        // (worked out again when the other monitors' pictures or the header's size change meanwhile)
        string with = Files.Stamp(ScreensFile) + "|" + head.Card.Size;
        if (coming == null || comingWith != with) { coming = HeaderPictures(style); comingWith = with; }
        foreach (var p in coming) here &= Thumbs.Get(p.Key, p.Value) != null;   // (every one asked for, so they load together)
        return !here;
    }
    // The pictures the header would show for this one (those on this PC), and whether it draws the large one
    List<KeyValuePair<string, bool>> HeaderPictures(string style)
    {
        var list = new List<KeyValuePair<string, bool>>();
        bool wide = stageWide;
        using (var stage = HeaderStage(style))
        {
            var map = stage as MonitorMap;   // (the picture alone is small: the one the accent color is from)
            if (map != null)
                foreach (string p in map.Shown.Where(x => x != null && File.Exists(x)).Distinct())
                {
                    list.Add(new KeyValuePair<string, bool>(p, false));   // (the card's light)
                    if (map.LargeOk()) list.Add(new KeyValuePair<string, bool>(p, true));
                }
        }
        stageWide = wide;
        return list;
    }

    // ---- the change ----

    // Shows what's playing now in the header, the page left as it is; false when the page has to be built again
    // (something else in Loopscape's status changed)
    bool ShowPlaying()
    {
        if (head == null || head.Status == null || search.Length > 0) return false;
        var st = Files.ReadPairs(StatusFile);
        string playing = PlayingStyle(st);
        if (playing.Length == 0 || playing == "rotate" || head.Style.Length == 0 || head.Style == "rotate") return false;
        foreach (string k in st.Keys.Union(head.Status.Keys))
        {
            if (k == "style" || k == "name" || k == "reason" || k == "next" || k == "nextat") continue;
            string a, b;
            if (!st.TryGetValue(k, out a) || !head.Status.TryGetValue(k, out b) || a != b) return false;
        }
        ShowHeader(st, playing);
        return true;
    }

    // ---- fading: what changes together is drawn a step further on, about 60 times a second ----
    const int FadeMs = 450;
    class Fade { public Control Of; public Action<float> Step; public bool Begun; public int From; }   // (Step: how far it is, 0 as before, 1 done)
    readonly List<Fade> fades = new List<Fade>();
    System.Windows.Forms.Timer fadeTimer;
    void FadeIn(Control of, Action<float> step)
    {
        fades.RemoveAll(f => f.Of == of);   // (changed again meanwhile: from how it looks now)
        step(0);
        fades.Add(new Fade { Of = of, Step = step });
        if (fadeTimer == null)
        {
            fadeTimer = new System.Windows.Forms.Timer { Interval = 10 };
            fadeTimer.Tick += delegate { StepFade(); };
            FormClosed += delegate { fadeTimer.Dispose(); };
        }
        fadeTimer.Start();
    }
    void StepFade()
    {
        int now = Environment.TickCount;
        foreach (var f in fades.ToArray())
        {
            if (f.Of.IsDisposed) { fades.Remove(f); continue; }
            // (counted from the first step: the window is drawn with its new accent color before it)
            if (!f.Begun) { f.Begun = true; f.From = now; }
            float t = unchecked(now - f.From) / (float)FadeMs;
            if (t >= 1) { fades.Remove(f); f.Step(1); }
            else f.Step(t * t * (3 - 2 * t));
        }
        if (fades.Count == 0) fadeTimer.Stop();
    }
    // One control's picture on its way from how it looked to how it looks now
    class Fading : IDisposable
    {
        int[] from, to, mix;
        Bitmap shown, target;
        readonly Size size;
        float at, drawn = -1;
        public bool Through;   // out first and then in (a text: two over each other can't be read)
        public int Same;       // rows at the top that are alike in both: left as they are
        public Fading(Bitmap was) { size = was.Size; from = Pixels(was); }
        public void Step(float t) { at = t; }
        // what to draw for the new picture now
        public Bitmap Show(Bitmap now)
        {
            if (now.Size != size) return now;
            if (!ReferenceEquals(now, target)) { target = now; to = Pixels(now); drawn = -1; }
            if (drawn == at) return shown;
            if (shown == null) 
            {
                shown = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
                shown.SetResolution(now.HorizontalResolution, now.VerticalResolution);   // (drawn at the same size)
                mix = new int[from.Length];
            }
            uint a = (uint)Math.Round(256 * (Through ? Math.Max(0, 1 - 2 * at) : 1 - at)), b = Through ? (uint)Math.Round(256 * Math.Max(0, 2 * at - 1)) : 256 - a;
            int still = Math.Min(Same, size.Height) * size.Width;
            Array.Copy(to, mix, still);
            unchecked
            {
                for (int i = still; i < mix.Length; i++)
                {
                    uint p = (uint)from[i], q = (uint)to[i];
                    mix[i] = p == q && !Through ? (int)q
                           : (int)(((((p & 0xFF00FF) * a + (q & 0xFF00FF) * b) >> 8) & 0xFF00FF) | (((p >> 8) & 0xFF00FF) * a + ((q >> 8) & 0xFF00FF) * b) & 0xFF00FF00);
                }
            }
            var d = shown.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try { Marshal.Copy(mix, 0, d.Scan0, mix.Length); } finally { shown.UnlockBits(d); }
            drawn = at;
            return shown;
        }
        static int[] Pixels(Bitmap b)
        {
            var px = new int[b.Width * b.Height];   // (32 bits a pixel: rows follow each other without a gap)
            var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try { Marshal.Copy(d.Scan0, px, 0, px.Length); } finally { b.UnlockBits(d); }
            return px;
        }
        public void Dispose() { if (shown != null) shown.Dispose(); shown = null; }

        // For the controls that fade: from what's drawn now (nothing drawn yet: no fade), and one step on (1: over)
        public static void Hold(ref Fading f, Bitmap now)
        {
            if (now == null) return;
            var was = f;
            f = new Fading(was != null ? was.Show(now) : now);
            if (was != null) was.Dispose();
        }
        public static void Fade(ref Fading f, float t)
        {
            if (f == null) return;
            if (t < 1) { f.Step(t); return; }
            f.Dispose(); f = null;
        }
    }
}
