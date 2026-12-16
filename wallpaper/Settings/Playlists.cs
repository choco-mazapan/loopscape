using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

// ================= Playlists =================
// Opened from the Wallpaper page. Day & night (every day style by day, every night style at night) is built in; the
// user's own playlists are WallPlaylist1 ... WallPlaylist20 in Settings.inc, each "name|minutes|order|day|night|any"
// (Loopscape's Playlists.cs reads them the same way). WallPlaylist is the one that plays while WallpaperMode=rotate:
// empty for Day & night, else its number.
partial class SettingsForm
{
    const int MaxPlaylists = 20;
    static readonly Regex PlaylistNameRx = new Regex(@"^[\p{L}\p{N}][\p{L}\p{N} '&.\-!?]{0,29}$");
    static readonly Regex PlaylistStylesRx = new Regex("^([a-z0-9][a-z0-9-]{0,40}(,[a-z0-9][a-z0-9-]{0,40})*)?$");
    int playlistEdit;        // the playlist open in the editor (0: the list of them)
    bool playlistAskDelete;  // the editor asks "Delete ...?"

    class Playlist
    {
        public int N;
        public string Name = "", Minutes = "", Order = "order";
        public List<string> Day = new List<string>(), Night = new List<string>(), Any = new List<string>();
        public int Count { get { return Day.Count + Night.Count + Any.Count; } }
        public string Encode()
        {
            return Name + "|" + Minutes + "|" + Order + "|" + string.Join(",", Day.ToArray()) + "|" + string.Join(",", Night.ToArray()) + "|" + string.Join(",", Any.ToArray());
        }
        // when a style plays: "day", "night", "any", or null when it isn't in the playlist
        public string When(string s) { return Day.Contains(s) ? "day" : Night.Contains(s) ? "night" : Any.Contains(s) ? "any" : null; }
        public void Put(string s, string when)
        {
            Day.Remove(s); Night.Remove(s); Any.Remove(s);
            if (when == "day") Day.Add(s); else if (when == "night") Night.Add(s); else if (when == "any") Any.Add(s);
        }
        public string First { get { return Day.Concat(Any).Concat(Night).FirstOrDefault(); } }
    }

    Playlist ReadPlaylist(int n)
    {
        string v = Inc("WallPlaylist" + n, "");
        var a = v.Split('|');
        if (a.Length != 6 || !PlaylistNameRx.IsMatch(a[0].Trim()) || (a[2] != "order" && a[2] != "shuffle")) return null;
        if (a[1].Length > 0 && Array.IndexOf(EveryOpts, a[1]) % 2 != 0) return null;   // (the minutes Loopscape takes)
        for (int i = 3; i < 6; i++) if (!PlaylistStylesRx.IsMatch(a[i])) return null;
        var seen = new HashSet<string>();   // (a style listed twice: its first place counts, as in Loopscape)
        Func<string, List<string>> list = s => s.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Where(seen.Add).ToList();
        return new Playlist { N = n, Name = a[0].Trim(), Minutes = a[1], Order = a[2], Day = list(a[3]), Night = list(a[4]), Any = list(a[5]) };
    }

    List<Playlist> Playlists()
    {
        var all = new List<Playlist>();
        for (int n = 1; n <= MaxPlaylists; n++) { var p = ReadPlaylist(n); if (p != null) all.Add(p); }
        return all;
    }

    // The playlist playing: 0 for Day & night (also for one that's empty or gone), -1 when one style plays
    int PlayingPlaylist()
    {
        if (WallMode() != "rotate") return -1;
        int n;
        if (!int.TryParse(Inc("WallPlaylist", ""), out n)) return 0;
        var p = ReadPlaylist(n);
        return p != null && p.Count > 0 ? n : 0;
    }

    bool SavePlaylist(Playlist p) { return Set("panel", "WallPlaylist" + p.N, p.Encode()); }

    bool PlayPlaylist(int n)
    {
        // (a PC without the widgets has no Settings.inc: only Day & night, saved in Loopscape.ini by WallpaperMode)
        if (File.Exists(Files.Inc) && !Set("panel", "WallPlaylist", n == 0 ? "" : n.ToString())) return false;
        return Set("panel", "WallpaperMode", "rotate");
    }

    // Leaves the editor's questions (a rename being typed, "Delete ...?") behind when another playlist or page opens
    void ForgetPlaylistAsks()
    {
        playlistAskDelete = false;
        if (entryFor == "playlist:name") entryFor = entryText = entryFrom = null;
    }

    static readonly string[] EveryOpts = { "15", "15 minutes", "30", "30 minutes", "60", "1 hour", "120", "2 hours", "240", "4 hours" };
    static string EveryLabel(string minutes)
    {
        for (int i = 0; i + 1 < EveryOpts.Length; i += 2) if (EveryOpts[i] == minutes) return EveryOpts[i + 1];
        return minutes + " minutes";
    }

    // "6 day · 3 night · Every 30 minutes · Shuffle"
    string Summary(Playlist p)
    {
        var parts = new List<string>();
        if (p.Count == 0) parts.Add("No styles yet");
        if (p.Day.Count > 0) parts.Add(p.Day.Count + " day");
        if (p.Night.Count > 0) parts.Add(p.Night.Count + " night");
        if (p.Any.Count > 0) parts.Add(p.Any.Count + " any time");
        parts.Add("Every " + EveryLabel(p.Minutes.Length > 0 ? p.Minutes : Inc("WallRotateMinutes", "60")).Replace("1 hour", "hour"));
        if (p.Order == "shuffle") parts.Add("Shuffle");
        return string.Join(" · ", parts.ToArray());
    }

    // A small button above the title, back to where this page was opened from
    void BackButton(string to, EventHandler click)
    {
        var b = Button("‹ " + to, click);
        b.Name = "back:" + to;
        b.AccessibleName = "Back to " + to;
        b.Location = new Point(x0, y);
        content.Controls.Add(b);
        y = b.Bottom + Theme.Px(14);
    }

    void BuildPlaylists()
    {
        if (playlistEdit > 0)
        {
            var p = ReadPlaylist(playlistEdit);
            if (p != null) { BuildPlaylistEditor(p); return; }
            playlistEdit = 0;   // (deleted meanwhile)
        }
        BackButton("Wallpaper", delegate { ShowPage("Wallpaper"); });
        PageTitle("Playlists");
        int playing = PlayingPlaylist();
        string first = StyleInfo.Day.FirstOrDefault(StyleInfo.OnDisk) ?? StyleInfo.Night.FirstOrDefault(StyleInfo.OnDisk);
        PlaylistCard(0, "Day & night", "Every style · Every " + EveryLabel(Inc("WallRotateMinutes", "60")).Replace("1 hour", "hour"),
                     first, playing == 0, true);
        var lists = Playlists();
        foreach (var p in lists) PlaylistCard(p.N, p.Name, Summary(p), p.First, playing == p.N, p.Count > 0);
        y += Theme.Px(6);
        if (lists.Count < MaxPlaylists)
        {
            var add = Button("New playlist", delegate { NewPlaylist(); });
            add.Primary = true;
            add.Location = new Point(x0, y);
            content.Controls.Add(add);
            y = add.Bottom + Theme.Px(8);
        }
    }

    void NewPlaylist()
    {
        var lists = Playlists();
        int n = Enumerable.Range(1, MaxPlaylists).First(i => !lists.Exists(p => p.N == i));
        int k = 1;
        while (lists.Exists(p => p.Name.Equals("Playlist " + k, StringComparison.OrdinalIgnoreCase))) k++;
        var pl = new Playlist { N = n, Name = "Playlist " + k };
        if (!SavePlaylist(pl)) return;
        playlistEdit = n;
        ForgetPlaylistAsks();
        Rebuild(true);
    }

    // A row card: its first style's picture, name and what's in it; Play (or "Playing"), and Edit for the user's own
    void PlaylistCard(int n, string name, string summary, string still, bool playing, bool playable)
    {
        int h = Theme.Px(74), picH = h - Theme.Px(16), picW = picH * 16 / 9;
        var card = new CardPanel { Size = new Size(width, h), Location = new Point(x0, y), Name = "playlist:" + n };
        var pic = new PictureFrame { ImagePath = still != null ? StillOf(still) : null, Location = new Point(Theme.Px(8), Theme.Px(8)), Size = new Size(picW, picH) };
        card.Controls.Add(pic);
        int tx = pic.Right + Theme.Px(14);
        var buttons = new List<Control>();
        if (n > 0)
        {
            var edit = Button("Edit", delegate { playlistEdit = n; ForgetPlaylistAsks(); Rebuild(true); });
            edit.Name = "playlist:edit:" + n;
            edit.AccessibleName = "Edit " + name;
            buttons.Add(edit);
        }
        if (playing)
            buttons.Add(new Label { Text = "✓ Playing", ForeColor = Theme.Accent, AutoSize = true, BackColor = Color.Transparent, Padding = new Padding(0, Theme.Px(6), 0, 0) });
        else if (playable)
        {
            var play = Button("Play", delegate { if (PlayPlaylist(n)) { Say("Playing " + name, false); RebuildSoon(); } });
            play.Name = "playlist:play:" + n;
            play.AccessibleName = "Play " + name;
            buttons.Add(play);
        }
        int bx = card.Width - Theme.Px(12);
        foreach (var b in buttons)
        {
            int bw = b is Label ? b.PreferredSize.Width : b.Width;
            bx -= bw;
            b.Location = new Point(bx, (h - (b is Label ? b.PreferredSize.Height + Theme.Px(6) : b.Height)) / 2);
            card.Controls.Add(b);
            bx -= Theme.Px(8);
        }
        int textW = Math.Max(Theme.Px(60), bx - tx - Theme.Px(8));
        var nm = new Label { Text = name, Font = Theme.Head, ForeColor = Theme.Text, AutoSize = false, AutoEllipsis = true, Size = new Size(textW, Theme.Px(26)), Location = new Point(tx, Theme.Px(12)), BackColor = Color.Transparent };
        var sm = new Label { Text = summary, Font = Theme.Small, ForeColor = Theme.Sub, AutoSize = false, AutoEllipsis = true, Size = new Size(textW, Theme.Px(20)), Location = new Point(tx, nm.Bottom + Theme.Px(2)), BackColor = Color.Transparent };
        card.Controls.Add(nm); card.Controls.Add(sm);
        content.Controls.Add(card);
        y = card.Bottom + Theme.Px(10);
    }

    void BuildPlaylistEditor(Playlist p)
    {
        BackButton("Playlists", delegate { playlistEdit = 0; ForgetPlaylistAsks(); Rebuild(true); });
        PageTitle(p.Name);
        bool playing = PlayingPlaylist() == p.N;

        // Play (once it has styles), Rename, Delete
        var box = new Panel { BackColor = Theme.Back, Height = Theme.Px(32) };
        var acts = new List<FlatButton>();
        if (!playing && p.Count > 0)
        {
            var play = Button("Play", delegate { if (PlayPlaylist(p.N)) { Say("Playing " + p.Name, false); RebuildSoon(); } });
            play.Primary = true;
            acts.Add(play);
        }
        acts.Add(Button("Rename", delegate { StartEntry("playlist:name", "btn:Playlists:Rename"); }));
        var del = Button("Delete", delegate { playlistAskDelete = true; focusNext = "playlist:delete:no"; RebuildSoon(); });
        acts.Add(del);
        int ax = 0;
        foreach (var b in acts) { b.Location = new Point(ax, 0); box.Controls.Add(b); ax += b.Width + Theme.Px(8); }
        box.Width = ax - Theme.Px(8);
        Row(playing ? "Playing now" : p.Count == 0 ? "Add styles below" : "Not playing", null, box, null);

        if (entryFor == "playlist:name" && !indexing)
            EntryRow("New name", p.Name, 30, 220, "Rename", typed =>
            {
                string nm = Regex.Replace(typed.Trim(), @"\s+", " ");
                if (!PlaylistNameRx.IsMatch(nm)) { Say("Use letters, numbers and spaces", true); return false; }
                if (Playlists().Exists(o => o.N != p.N && o.Name.Equals(nm, StringComparison.OrdinalIgnoreCase)) || nm.Equals("Day & night", StringComparison.OrdinalIgnoreCase))
                { Say("Another playlist has that name", true); return false; }
                p.Name = nm;
                return SavePlaylist(p);
            });

        if (playlistAskDelete)
        {
            var ask = new Panel { BackColor = Theme.Back, Height = Theme.Px(32) };
            var yes = Button("Delete", delegate
            {
                bool wasPlaying = PlayingPlaylist() == p.N;
                // the pick first: a new playlist in this place later mustn't start playing by itself
                bool picked = Inc("WallPlaylist", "") == p.N.ToString();
                if ((!picked || Set("panel", "WallPlaylist", "")) && Set("panel", "WallPlaylist" + p.N, ""))
                {
                    Say("Deleted " + p.Name + (wasPlaying ? ". Day & night plays now" : ""), false);
                    playlistEdit = 0;
                }
                ForgetPlaylistAsks();
                Rebuild(true);
            });
            yes.Danger = true;
            yes.Name = "playlist:delete:yes";
            var no = Button("Cancel", delegate { playlistAskDelete = false; focusNext = "btn:Playlists:Delete"; RebuildSoon(); });
            no.Name = "playlist:delete:no";
            yes.Location = new Point(0, 0); no.Location = new Point(yes.Right + Theme.Px(8), 0);
            ask.Controls.Add(yes); ask.Controls.Add(no);
            ask.Width = no.Right;
            int first = content.Controls.Count;
            var band = AskBand(false);
            Row("Delete " + p.Name + "?", null, ask, null);
            for (int i = first; i < content.Controls.Count; i++)
                if (content.Controls[i] is Label || content.Controls[i] == ask) content.Controls[i].BackColor = Theme.Hover;
            band.SendToBack();
            y += Theme.Px(8);
        }

        var every = new List<string> { "", "Same as Playback" };
        every.AddRange(EveryOpts);
        Setting("PlaylistEvery", "Change every", null, every.ToArray(), () => p.Minutes,
                v => { p.Minutes = v; return SavePlaylist(p); }, null);
        Setting("PlaylistOrder", "Order", null, new[] { "order", "In order", "shuffle", "Shuffle" }, () => p.Order,
                v => { p.Order = v; return SavePlaylist(p); }, null);

        Heading("Styles");
        AddText(p.Count == 0 ? "Click a style to add it" : Summary(p).Split(new[] { " · Every" }, StringSplitOptions.None)[0], Theme.Sub);
        StyleGrid(AllStyles(), (s, tags, ts) => PlaylistTile(p, s, tags, ts));
    }

    static string WhenLabel(string when) { return when == "day" ? "Day" : when == "night" ? "Night" : when == "any" ? "Any time" : null; }

    Tile PlaylistTile(Playlist p, string id, List<string> tags, Size ts)
    {
        bool here = id == "gradient" || StyleInfo.OnDisk(id);
        string when = p.When(id);
        string natural = StyleInfo.IsNight(id) ? "night" : "day";
        string note = !here ? "Not downloaded" : string.Join(" · ", tags.Where(g => g != "downloaded").ToArray());
        var t = new Tile(ts.Width, ts.Height)
        {
            Name = "plstyle:" + id,
            Title = StyleInfo.Pretty(id),
            Note = note.Length > 0 ? note : null,
            ImagePath = File.Exists(StillOf(id)) ? StillOf(id) : null,
            Preview = Previews.Has(id) ? id : null,
            Selected = when != null,
            Faded = when == null,
            Badge = WhenLabel(when),
        };
        t.AccessibleDescription = when == null ? "Not in this playlist" : "Plays " + (when == "any" ? "any time" : "at " + when).Replace("at day", "by day");
        Action<string> put = w =>
        {
            p.Put(id, w);
            if (SavePlaylist(p)) { focusNext = "plstyle:" + id; RebuildSoon(); }
        };
        // a click: in at its own time of day (day or night), then any time, then out
        t.Click += delegate { put(when == null ? natural : when == "any" ? null : "any"); };
        var menu = new DarkMenu();
        foreach (var w in new[] { "day", "night", "any" })
        {
            string ww = w;
            var item = menu.Add(w == "day" ? "By day" : w == "night" ? "At night" : "Any time", delegate { put(ww); });
            item.Checked = when == w;
        }
        var outItem = menu.Add("Not in this playlist", delegate { put(null); });
        outItem.Checked = when == null;
        menu.Opening += delegate { modal++; };
        menu.Closed += delegate { modal--; };
        t.ContextMenuStrip = menu;
        return t;
    }

    // ---- on the Wallpaper page: which playlist plays (or Off: one style), and the way to the Playlists page ----
    void PlaylistRows(string keep)
    {
        int playing = PlayingPlaylist();
        var values = new List<string>();
        var c = new Choice { Name = "set:playlist", Width = Theme.Px(230) };
        if (keep != null || playing < 0) { values.Add("off"); c.Items.Add("Off"); }
        values.Add("0"); c.Items.Add("Day & night");
        foreach (var p in Playlists()) if (p.Count > 0) { values.Add(p.N.ToString()); c.Items.Add(p.Name); }
        c.SelectedIndex = Math.Max(0, values.IndexOf(playing < 0 ? "off" : playing.ToString()));
        foreach (object it in c.Items) c.Width = Math.Max(c.Width, TextRenderer.MeasureText(it.ToString(), c.Font).Width + Theme.Px(44));
        string cur = values[c.SelectedIndex];
        c.SelectedIndexChanged += delegate
        {
            if (c.SelectedIndex < 0) return;
            string v = values[c.SelectedIndex];
            if (v == cur) return;
            if (v == "off") Set("panel", "WallpaperMode", keep);
            else PlayPlaylist(int.Parse(v));
            RebuildSoon();
        };
        if (!File.Exists(Files.Inc)) { Row("Playlist", null, c, null); return; }   // (no widgets, no Settings.inc: nowhere to keep playlists)
        // the dropdown, and Edit beside it (the Playlists page)
        var open = Button("Edit", delegate { playlistEdit = 0; ForgetPlaylistAsks(); ShowPage("Playlists"); });
        open.Name = "btn:Wallpaper:Playlists";
        open.AccessibleName = "Edit playlists";
        c.AccessibleName = "Playlist";
        int gap = Theme.Px(8), hh = Math.Max(c.Height, open.Height);
        var box = new Panel { BackColor = Theme.Back, Size = new Size(c.Width + gap + open.Width, hh) };
        c.Location = new Point(0, (hh - c.Height) / 2);
        open.Location = new Point(c.Width + gap, (hh - open.Height) / 2);
        box.Controls.Add(c);
        box.Controls.Add(open);
        Row("Playlist", null, box, null);
    }
}
