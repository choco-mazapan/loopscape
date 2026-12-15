using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

static partial class Loopscape
{
    // ---------------- playlists ----------------
    // The settings window's Playlists page keeps the user's playlists in Settings.inc, one per key:
    //   WallPlaylist1 ... WallPlaylist20 = name|minutes|order|day styles|night styles|any-time styles
    // (minutes: empty = the Playback page's "Change every"; order: order or shuffle; each list: style names, commas).
    // WallPlaylist (no number) is the one playing while WallpaperMode=rotate: empty for the built-in Day & night
    // playlist (every day style by day, every night style at night), else its number.
    // An empty key is a deleted playlist.
    internal const int MaxPlaylists = 20;
    static readonly Regex PlaylistKeyRx = new Regex("^WallPlaylist([1-9]|1[0-9]|20)$", RegexOptions.IgnoreCase);
    const string StyleListPattern = "([a-z0-9][a-z0-9-]{0,40}(,[a-z0-9][a-z0-9-]{0,40})*)?";
    internal static readonly Regex PlaylistValueRx = new Regex(
        @"^([\p{L}\p{N}][\p{L}\p{N} '&.\-!?]{0,29})\|(|15|30|60|120|240)\|(order|shuffle)\|" + StyleListPattern + @"\|" + StyleListPattern + @"\|" + StyleListPattern + "$");

    internal class Playlist
    {
        public string Name, Order;
        public int Minutes;   // 0: the Playback page's
        public List<string> Day = new List<string>(), Night = new List<string>(), Any = new List<string>();
        public int Count { get { return Day.Count + Night.Count + Any.Count; } }
    }

    // A playlist as saved, or null (deleted, or not one Loopscape can read)
    internal static Playlist ParsePlaylist(string value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        var m = PlaylistValueRx.Match(value.Trim());
        if (!m.Success) return null;
        var parts = value.Trim().Split('|');
        var p = new Playlist { Name = parts[0].Trim(), Order = parts[2] };
        int.TryParse(parts[1], out p.Minutes);
        // (a style listed twice, in a hand-edited Settings.inc: its first place counts)
        var seen = new HashSet<string>();
        Func<string, List<string>> list = s => s.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Where(seen.Add).ToList();
        p.Day = list(parts[3]); p.Night = list(parts[4]); p.Any = list(parts[5]);
        return p;
    }

    // The playlist the panel has picked (WallPlaylist=<n>), or null for Day & night (also when it has no styles left)
    static Playlist PickedPlaylist(Dictionary<string, string> panel)
    {
        string n, v;
        if (!panel.TryGetValue("WallPlaylist", out n) || n.Trim().Length == 0) return null;
        if (!panel.TryGetValue("WallPlaylist" + n.Trim(), out v)) return null;
        var p = ParsePlaylist(v);
        return p != null && p.Count > 0 ? p : null;
    }

    // Puts a playlist's lists where the rotation reads them: rotate (day) and rotateDark (night), each with the
    // any-time styles. With nothing for one half of the day, the other half's list plays then too. Its own
    // styles play even if they're left out of Day & night (rotateExclude=0). Those not on this PC are downloaded;
    // each joins the rotation once it's here (StyleList only lists styles on disk).
    static void ApplyPlaylist(Dictionary<string, string> cfg, Playlist p)
    {
        var day = new List<string>(p.Day); day.AddRange(p.Any);
        var night = new List<string>(p.Night); night.AddRange(p.Any);
        if (day.Count == 0) { day = night; night = new List<string>(); }   // (an empty rotateDark: the day list at night too)
        cfg["rotate"] = string.Join(",", day.ToArray());
        cfg["rotateDark"] = string.Join(",", night.ToArray());
        if (p.Minutes > 0) cfg["rotateMinutes"] = p.Minutes.ToString();
        cfg["rotateOrder"] = p.Order;
        cfg["rotateExclude"] = "0";
        cfg["playlistName"] = p.Name;
        var get = new List<string>();
        foreach (string s in day.Concat(night))
            if (s != "gradient" && !get.Contains(s) && !File.Exists(Path.Combine(Dir, "styles", s + ".mp4"))) get.Add(s);
        playlistDownloads = get.Count > 0 ? get : null;
    }

    // Asked for by the next CurrentVideo, once the new settings are in use (LoadConfig runs before they are)
    static volatile List<string> playlistDownloads;
    static void RequestPlaylistDownloads()
    {
        var get = playlistDownloads;
        if (get == null) return;
        playlistDownloads = null;
        foreach (string s in get) StyleDownloads.Request(s);
    }

    // The rotation's order for step k: the list itself, or (shuffle) a new mix every time round. Each round is the
    // same mix whenever it's worked out (seeded by the round's number), so a restart or another monitor agrees.
    // pos: where step k is in the returned order.
    static IReadOnlyList<string> RotationOrder(IReadOnlyList<string> vids, long k, out int pos)
    {
        int n = vids.Count;
        pos = (int)((k % n + n) % n);
        if (n < 3 || Get("rotateOrder", "order") != "shuffle") return vids;
        long round = (k - pos) / n;
        var mix = Mix(vids, round);
        // (never the same style twice in a row where one round meets the next)
        if (mix[0] == Mix(vids, round - 1)[n - 1]) { string t = mix[0]; mix[0] = mix[1]; mix[1] = t; }
        return mix;
    }
    static List<string> Mix(IReadOnlyList<string> vids, long round)
    {
        var mix = new List<string>(vids);
        var rnd = new Random(unchecked((int)(round * 7919 + vids.Count)));
        for (int i = mix.Count - 1; i > 0; i--) { int j = rnd.Next(i + 1); string t = mix[i]; mix[i] = mix[j]; mix[j] = t; }
        return mix;
    }
}
