// WeatherFetch - prints the current weather as key=value lines for the Rainmeter widget.
// Location: the city typed in the widget Settings (looked up once with Open-Meteo's geocoder), or, if chosen there,
// the Windows location service (Windows asks for permission; the city name then comes from BigDataCloud).
// When Windows has no position (location off, Microsoft's location server blocked, no fix), the weather comes for the
// typed city instead, with locwhy= off / blocked / nofix (the widget shows a crossed-out pin; the settings window says
// why). Names a DNS filter blocks (location server, city name, weather) go into weatherdns.txt for the settings
// window to list. There is no IP-address lookup. Weather: Open-Meteo (free, no API key). All requests are HTTPS.
// Weather is fetched at most once an hour (cached in weathercache.txt); a Windows location at most
// once a day (lastlocation.txt), a typed city only when it changes (citylocation.txt). "force" skips the caches;
// "nowcast" (the Rain widget) keeps the cache for 15 minutes only, so the rain for the next hours stays current.
// Times (sunrise, sunset, the rain series) are local times at the forecast location, which can differ from this PC's
// time zone. utcoffset= gives that location's offset from UTC in seconds, so the widgets and Loopscape compare those
// times with the clock at the location (LocationNow), not with this PC's clock.
// The cache files and weathernow.txt (for Loopscape.exe) are in %LOCALAPPDATA%\Loopscape, not next to the exe in
// Documents, which OneDrive may sync.
// Usage: WeatherFetch.exe [fahrenheit|celsius] [force|nowcast|""] [city|windows] ["City name"]
// Build: csc /target:exe /r:System.Device.dll /r:System.Windows.Forms.dll /win32icon:Loopscape.ico /out:Loopscape\@Resources\WeatherFetch.exe WeatherFetch.cs
using System;
using System.Device.Location;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

// Windows' location settings list apps by this name
[assembly: System.Reflection.AssemblyTitle("Loopscape")]
[assembly: System.Reflection.AssemblyProduct("Loopscape")]
[assembly: System.Reflection.AssemblyDescription("Weather for the Loopscape widgets")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

static class WeatherFetch
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // Rainmeter stops this helper after 30 s (Clock.ini Timeout=30000): every wait is cut to what is left of 27 s, so
    // a slow network still ends in an answer (cached weather or an error) rather than nothing
    static readonly System.Diagnostics.Stopwatch run = System.Diagnostics.Stopwatch.StartNew();
    static int Left(int most) { return (int)Math.Max(1000, Math.Min(most, 27000 - run.ElapsedMilliseconds)); }

    static string Get(string url)
    {
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.UserAgent = "Loopscape-widget";
        req.Timeout = req.ReadWriteTimeout = Left(10000);
        string body;
        using (var resp = req.GetResponse())
        using (var r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            body = r.ReadToEnd();
        reached.Add(req.RequestUri.Host);   // (no longer blocked, if it was)
        return body;
    }
    static double Num(string json, string key)
    {
        var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*(-?[0-9.]+)");
        return m.Success ? double.Parse(m.Groups[1].Value, Inv) : double.NaN;
    }
    static string Str(string json, string key)
    {
        var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\"([^\"]*)\"");
        return m.Success ? m.Groups[1].Value : "";
    }

    // Values of a JSON array, e.g. "time":["2026-11-23","2026-11-24"] -> {"2026-11-23", ...} (quotes kept off)
    static string[] Arr(string json, string key)
    {
        var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\\[([^\\]]*)\\]");
        if (!m.Success) return new string[0];
        string[] parts = m.Groups[1].Value.Split(',');
        for (int i = 0; i < parts.Length; i++) parts[i] = parts[i].Trim().Trim('"');
        return parts;
    }

    // Location + weather are fetched at most once per CacheMinutes; every run in between (timer, skin refresh, unit
    // change) prints the cached result. Values are cached in Celsius and converted when printed.
    const int CacheMinutes = 60, NowcastMinutes = 15;
    static string StateFile(string name)
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Loopscape");
        try { Directory.CreateDirectory(dir); } catch { }
        return Path.Combine(dir, name);
    }
    static string CachePath { get { return StateFile("weathercache.txt"); } }

    [STAThread] // the Windows location API needs a single-threaded apartment
    static int Main(string[] args)
    {
        // Rainmeter reads our stdout; keep it plain ASCII-safe UTF-8
        Console.OutputEncoding = new UTF8Encoding(false);
        bool f = args.Length > 0 && !args[0].ToLowerInvariant().StartsWith("c");
        // After the unit: "force" ("Refresh weather now" in the widget's menu), the mode (city / windows) and the city,
        // in any order; empty arguments are skipped
        bool force = false, nowcast = false;
        string mode = null, cityQuery = "";
        for (int i = 1; i < args.Length; i++)
        {
            string a = args[i].Trim(), low = a.ToLowerInvariant();
            if (low == "force") force = true;
            else if (low == "nowcast") nowcast = true;
            else if (mode == null && (low == "city" || low == "windows")) mode = low;
            else if (a.Length > 0 && cityQuery.Length == 0) cityQuery = CleanCity(a);
        }
        if (mode == null) mode = "city";
        if (mode == "city" && cityQuery.Length == 0) { Console.WriteLine("error=Set your city in Settings"); return 1; }
        // the cache belongs to one location setting; changing it fetches again
        string where = "where=" + mode + "|" + cityQuery.ToLowerInvariant();

        string[] cached = null; TimeSpan age = TimeSpan.MaxValue;
        try
        {
            if (File.Exists(CachePath))
            {
                string[] all = File.ReadAllLines(CachePath);
                // (a cache from before the rain series or the location's UTC offset existed is fetched again)
                if (all.Length > 2 && all[0].StartsWith("fetched=") && all[1] == where && all.Any(l => l.StartsWith("rain=")) && all.Any(l => l.StartsWith("utcoffset=")))
                {
                    age = DateTime.UtcNow - new DateTime(long.Parse(all[0].Substring(8), Inv), DateTimeKind.Utc);
                    cached = new string[all.Length - 2];
                    Array.Copy(all, 2, cached, 0, cached.Length);
                }
            }
        }
        catch { cached = null; }

        string[] lines = cached;
        if (force || cached == null || age < TimeSpan.Zero || age >= TimeSpan.FromMinutes(nowcast ? NowcastMinutes : CacheMinutes))
        {
            string error;
            string[] fresh = Fetch(force, mode, cityQuery, out error);
            SaveBlockedNames(mode);
            if (fresh != null)
            {
                lines = fresh;
                try { File.WriteAllLines(CachePath, new[] { "fetched=" + DateTime.UtcNow.Ticks.ToString(Inv), where }.Concat(fresh)); } catch { }
            }
            else if (cached == null || age >= TimeSpan.FromHours(6)) { Console.WriteLine("error=" + error); return 1; }
            // otherwise: fetch failed, keep showing the cached weather (it is retried on the next run after the hour)
        }
        Print(lines, f);
        return 0;
    }

    static string Temp(string celsius, bool f, string format)
    {
        double d;
        if (!double.TryParse(celsius, NumberStyles.Float, Inv, out d)) return "--";
        return (f ? d * 9 / 5 + 32 : d).ToString(format, Inv);
    }

    // The time now at the forecast location (utcoffset= in the lines), or this PC's time when the offset is unknown
    static DateTime LocationNow(string[] lines)
    {
        foreach (string l in lines)
        {
            int seconds;
            if (l.StartsWith("utcoffset=") && int.TryParse(l.Substring(10), NumberStyles.Integer, Inv, out seconds))
                return DateTime.UtcNow.AddSeconds(seconds);
        }
        return DateTime.Now;
    }

    // Cached lines (Celsius) -> widget output in the chosen unit; isday follows the location's clock between fetches
    static void Print(string[] lines, bool f)
    {
        string rise = "", set = "";
        foreach (string l in lines)
        {
            if (l.StartsWith("sunrise=")) rise = l.Substring(8);
            if (l.StartsWith("sunset=")) set = l.Substring(7);
        }
        string now = LocationNow(lines).ToString("HH:mm", Inv);
        foreach (string l in lines)
        {
            if (l.StartsWith("temp=")) Console.WriteLine("temp=" + Temp(l.Substring(5), f, "0.#"));
            else if (l.StartsWith("isday=") && rise.Length == 5 && set.Length == 5)
                Console.WriteLine("isday=" + (string.CompareOrdinal(now, rise) >= 0 && string.CompareOrdinal(now, set) < 0 ? "1" : "0"));
            else if (Regex.IsMatch(l, "^fc\\d="))
            {
                string[] p = l.Split('|');   // fcN=Day|code|max|min
                Console.WriteLine(p.Length == 4 ? p[0] + "|" + p[1] + "|" + Temp(p[2], f, "0") + "|" + Temp(p[3], f, "0") : l);
            }
            else Console.WriteLine(l);
        }
    }

    // Letters, digits, spaces and , . ' - only (it arrives on the command line from Settings.inc)
    static string CleanCity(string s)
    {
        var b = new StringBuilder();
        foreach (char ch in s ?? "") if (char.IsLetterOrDigit(ch) || " ,.'-".IndexOf(ch) >= 0) b.Append(ch);
        return Regex.Replace(b.ToString(), "\\s+", " ").Trim();
    }

    // Windows finds a PC without GPS by asking Microsoft's location server about the Wi-Fi networks around it, and the
    // weather needs Open-Meteo and BigDataCloud. A DNS filter (an ad or tracker blocklist such as NextDNS, Pi-hole or
    // AdGuard) often answers for a blocked name with 0.0.0.0 / ::, "no such name" or "no data".
    // Checked only after something failed (or, for the location server, to shorten the wait for a fix; it is reported
    // only when Windows then has no position).
    const string LocationServer = "inference.location.live.net", NameServer = "api.bigdatacloud.net",
                 WeatherServer = "api.open-meteo.com", CityServer = "geocoding-api.open-meteo.com";
    // this run: the names found blocked, and the ones reached (Get) or not needed any more
    static readonly System.Collections.Generic.List<string> blockedNames = new System.Collections.Generic.List<string>();
    static readonly System.Collections.Generic.HashSet<string> reached = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
    static void Report(string host) { if (!blockedNames.Contains(host)) blockedNames.Add(host); }
    static bool Blocked(string host)
    {
        bool b = IsBlocked(host);
        if (b) Report(host);
        return b;
    }
    static bool IsBlocked(string host)
    {
        if (run.ElapsedMilliseconds > 24000) return false;   // no time left to find out (see Left)
        try
        {
            var ask = Dns.BeginGetHostAddresses(host, null, null);
            if (!ask.AsyncWaitHandle.WaitOne(Left(3000))) return false;   // a slow resolver says nothing either way
            var a = Dns.EndGetHostAddresses(ask);
            return a.Length == 0 || a.All(x => x.Equals(IPAddress.Any) || x.Equals(IPAddress.IPv6Any) || IPAddress.IsLoopback(x));
        }
        catch (System.Net.Sockets.SocketException e)
        {
            // "no such name" and "no data" (Pi-hole's NODATA mode, NextDNS while it picks up a change) are how filters
            // block; a resolver that's down or busy is not a block (an offline PC fails the weather fetch too, so it
            // never gets as far as showing a reason)
            return e.SocketErrorCode == System.Net.Sockets.SocketError.HostNotFound || e.SocketErrorCode == System.Net.Sockets.SocketError.NoData;
        }
        catch { return false; }
    }
    // weatherdns.txt: the names still blocked, one a line, for the settings window; removed when none. A name stays
    // listed until a fetch reaches it or no longer needs it (a run that didn't try it says nothing about it).
    static void SaveBlockedNames(string mode)
    {
        string p = StateFile("weatherdns.txt");
        try
        {
            var names = new System.Collections.Generic.List<string>();
            if (File.Exists(p)) names.AddRange(File.ReadAllLines(p).Select(l => l.Trim()).Where(l => l.Length > 0));
            foreach (string b in blockedNames) if (!names.Contains(b)) names.Add(b);
            names.RemoveAll(n => reached.Contains(n) && !blockedNames.Contains(n));
            if (mode == "city") names.RemoveAll(n => n == LocationServer || n == NameServer);   // (only for Windows location)
            if (names.Count > 0) File.WriteAllLines(p, names);
            else if (File.Exists(p)) File.Delete(p);
        }
        catch { }
    }

    // Typed city -> coordinates with Open-Meteo's geocoder. "Paris, France" searches "Paris" and prefers a result
    // whose country / region matches the rest. Saved in citylocation.txt (query, lat, lon, name) until the city changes.

    static bool Geocode(string query, bool force, out double lat, out double lon, out string name, out string error)
    {
        lat = lon = double.NaN; name = ""; error = null;
        string cache = StateFile("citylocation.txt");
        try
        {
            if (!force && File.Exists(cache))
            {
                string[] p = File.ReadAllLines(cache);
                if (p.Length >= 4 && p[0] == query.ToLowerInvariant())
                {
                    lat = double.Parse(p[1], Inv); lon = double.Parse(p[2], Inv); name = p[3];
                    reached.Add(CityServer);   // (not needed: a block there no longer matters)
                    return true;
                }
            }
        }
        catch { }
        int comma = query.IndexOf(',');
        string head = (comma >= 0 ? query.Substring(0, comma) : query).Trim();
        string rest = comma >= 0 ? query.Substring(comma + 1).Trim().ToLowerInvariant() : "";
        string j;
        try { j = Get("https://geocoding-api.open-meteo.com/v1/search?count=10&language=en&format=json&name=" + Uri.EscapeDataString(head)); }
        catch (Exception e)
        {
            error = Blocked(CityServer) ? "City lookup blocked by a DNS filter" : "City lookup failed: " + e.Message.Replace('\n', ' ');
            return false;
        }
        var res = Regex.Match(j, "\"results\"\\s*:\\s*\\[(.*)\\]", RegexOptions.Singleline);
        string pick = null;
        if (res.Success)
            foreach (Match o in Regex.Matches(res.Groups[1].Value, "\\{[^{}]*\\}"))
            {
                if (pick == null) pick = o.Value;
                if (rest.Length == 0) break;
                string places = (Str(o.Value, "country") + "|" + Str(o.Value, "country_code") + "|" + Str(o.Value, "admin1")).ToLowerInvariant();
                if (places.Contains(rest)) { pick = o.Value; break; }
            }
        if (pick == null) { error = "City not found: " + query; return false; }
        lat = Num(pick, "latitude"); lon = Num(pick, "longitude"); name = Str(pick, "name");
        if (double.IsNaN(lat) || double.IsNaN(lon)) { error = "City not found: " + query; return false; }
        if (name.Length == 0) name = head;
        try { File.WriteAllLines(cache, new[] { query.ToLowerInvariant(), lat.ToString("R", Inv), lon.ToString("R", Inv), name }); } catch { }
        return true;
    }

    // Finds the location and fetches the weather (in Celsius). Returns the output lines, or null with error set.
    // Where we are is looked up at most once per LocationHours (or on "force"); weather fetches in between reuse the
    // saved coordinates and city, so they never touch Windows location. lastlocation.txt: lat,lon,ticks,source,city
    const int LocationHours = 24;

    static string[] Fetch(bool force, string mode, string cityQuery, out string error)
    {
        error = null;
        var outp = new System.Collections.Generic.List<string>();
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;

        double lat = double.NaN, lon = double.NaN;
        string city = "", source = "", locNote = "", locWhy = "", nameWhy = "";
        bool locationOff = false;
        if (mode == "city")
        {
            if (!Geocode(cityQuery, force, out lat, out lon, out city, out error)) return null;
            source = "city";
        }
        else
        {
        string cache = StateFile("lastlocation.txt");
        double[] saved = null; string savedSource = "", savedCity = ""; TimeSpan savedAge = TimeSpan.MaxValue;
        try
        {
            if (File.Exists(cache))
            {
                string[] p = File.ReadAllText(cache).Trim().Split(new[] { ',' }, 5);
                if (p.Length >= 3)
                {
                    saved = new[] { double.Parse(p[0], Inv), double.Parse(p[1], Inv) };
                    savedAge = DateTime.UtcNow - new DateTime(long.Parse(p[2], Inv), DateTimeKind.Utc);
                    if (p.Length >= 4) savedSource = p[3];
                    if (p.Length >= 5) savedCity = p[4];
                }
            }
        }
        catch { saved = null; }

        bool relocate = force || saved == null || savedAge < TimeSpan.Zero || savedAge >= TimeSpan.FromHours(LocationHours)
                        || savedCity.Length == 0;
        if (!relocate)
        {
            lat = saved[0]; lon = saved[1]; city = savedCity; source = (savedSource.Length > 0 ? savedSource : "windows") + "-saved";
        }

        // 1) Windows location service (only works when Location is turned on in Settings). When Microsoft's location
        // server is blocked, a fix can only come from a GPS or Windows' own recent one: wait 3 s instead of 12, so a
        // fallback to the typed city still fits in Rainmeter's 30 s for the helper.
        bool blocked = relocate && IsBlocked(LocationServer);
        if (relocate) try
        {
            using (var w = new GeoCoordinateWatcher(GeoPositionAccuracy.Default))
            {
                w.Start(true);
                // A fix can take a few seconds (Wi-Fi scan); keep pumping messages so updates arrive
                var c = w.Position.Location;
                for (int i = 0; i < (blocked ? 30 : 120) && run.ElapsedMilliseconds < 20000 && (c.IsUnknown || w.Status != GeoPositionStatus.Ready); i++)
                {
                    System.Windows.Forms.Application.DoEvents();
                    System.Threading.Thread.Sleep(100);
                    c = w.Position.Location;
                    if (w.Status == GeoPositionStatus.Disabled) break;
                }
                bool started = w.Status == GeoPositionStatus.Ready;
                if (started && !c.IsUnknown) { lat = c.Latitude; lon = c.Longitude; source = "windows"; reached.Add(LocationServer); reached.Add(CityServer); }
                else locNote = "windows location unavailable (" + w.Permission + ", " + w.Status + ")";
                locationOff = w.Permission == GeoPositionPermission.Denied || w.Status == GeoPositionStatus.Disabled;
            }
        }
        catch (Exception e) { locNote = "windows location error: " + e.Message; }

        // Windows had no fix this time: an older saved position (up to a week, kept with its own date) is better than
        // the typed city, unless location was turned off since
        bool reused = false;
        if (relocate && double.IsNaN(lat) && !locationOff && saved != null && savedAge < TimeSpan.FromDays(7)
            && (savedSource.Length == 0 || savedSource.StartsWith("windows")))
        {
            lat = saved[0]; lon = saved[1]; city = savedCity; source = "windows-saved"; reused = true;
            if (blocked) Report(LocationServer);   // (an older position stands in: Windows still can't find the PC)
        }

        // No position from Windows: why (off in Windows settings, Microsoft's location server blocked by a DNS filter,
        // or just no fix), for the widget's tooltip and the settings window. The weather then comes for the typed
        // city, if there is one (below, after this block: nothing is saved as a Windows position).
        bool noFix = double.IsNaN(lat);
        if (noFix)
        {
            locWhy = locationOff ? "off" : blocked ? "blocked" : "nofix";
            if (blocked) Report(LocationServer);
            if (cityQuery.Length == 0)
            {
                error = locWhy == "off" ? "Windows location is off - set a city in Settings" : "Windows can't find this PC - set a city in Settings";
                return null;
            }
        }

        // Windows location gives only coordinates: look up the city name (BigDataCloud, free, no key)
        if (!noFix && city.Length == 0)
        {
            try
            {
                string g = Get("https://api.bigdatacloud.net/data/reverse-geocode-client?latitude=" + lat.ToString("0.###", Inv) +
                               "&longitude=" + lon.ToString("0.###", Inv) + "&localityLanguage=en");
                city = Str(g, "city");
                if (city.Length == 0) city = Str(g, "locality");
            }
            catch { if (Blocked(NameServer)) nameWhy = "blocked"; }
        }

        // Save a new fix (a reused older one keeps its date, so it runs out after a week and the typed city takes over;
        // Windows is asked again on each weather fetch until then)
        if (relocate && !noFix && !reused)
        {
            try
            {
                File.WriteAllText(cache, lat.ToString("R", Inv) + "," + lon.ToString("R", Inv) + "," + DateTime.UtcNow.Ticks.ToString(Inv) +
                                         "," + source.Replace("-saved", "") + "," + city.Replace('\r', ' ').Replace('\n', ' '));
            }
            catch { }
        }
        if (noFix)
        {
            if (!Geocode(cityQuery, force, out lat, out lon, out city, out error)) return null;
            source = "city-fallback";
        }
        }   // windows mode

        try
        {
            string url = "https://api.open-meteo.com/v1/forecast?latitude=" + lat.ToString("0.###", Inv) +
                         "&longitude=" + lon.ToString("0.###", Inv) +
                         "&current=temperature_2m,weather_code,is_day" +
                         "&daily=weather_code,temperature_2m_max,temperature_2m_min,sunrise,sunset&forecast_days=4" +
                         "&minutely_15=precipitation&forecast_minutely_15=24" +
                         "&temperature_unit=celsius&timezone=auto";
            string wj = Get(url);
            var cur = Regex.Match(wj, "\"current\"\\s*:\\s*\\{([^}]*)\\}");
            if (!cur.Success) { error = "bad weather response"; return null; }
            string c = cur.Groups[1].Value;
            // the location's offset from UTC (timezone=auto makes every time in the answer local to the location)
            double offset = Num(wj, "utc_offset_seconds");
            string utcOffset = double.IsNaN(offset) ? "" : offset.ToString("0", Inv);
            if (utcOffset.Length > 0) outp.Add("utcoffset=" + utcOffset);
            outp.Add("temp=" + Num(c, "temperature_2m").ToString("0.##", Inv));
            outp.Add("code=" + Num(c, "weather_code").ToString("0", Inv));
            outp.Add("isday=" + Num(c, "is_day").ToString("0", Inv));
            outp.Add("city=" + city);
            outp.Add("source=" + source);
            if (locNote.Length > 0) outp.Add("locnote=" + locNote);
            if (locWhy.Length > 0) outp.Add("locwhy=" + locWhy);
            if (nameWhy.Length > 0) outp.Add("namewhy=" + nameWhy);
            // when the weather was fetched (not when it was last printed from the cache)
            outp.Add("time=" + DateTime.Now.ToString("HH:mm", Inv));

            // Next 3 days (index 0 is today): fcN=Day|code|max|min
            var daily = Regex.Match(wj, "\"daily\"\\s*:\\s*\\{([^}]*)\\}");
            string sunrise = "", sunset = "", sunrise2 = "";
            if (daily.Success)
            {
                string d = daily.Groups[1].Value;
                // "2026-11-22T06:58" (local time at the location) -> "06:58"
                string[] rise = Arr(d, "sunrise"), set = Arr(d, "sunset");
                Func<string[], int, string> hm = (a, i) => i < a.Length && a[i].Length >= 16 ? a[i].Substring(11, 5) : "";
                sunrise = hm(rise, 0); sunset = hm(set, 0); sunrise2 = hm(rise, 1);
                if (sunrise.Length > 0) outp.Add("sunrise=" + sunrise);
                if (sunset.Length > 0) outp.Add("sunset=" + sunset);
                if (sunrise2.Length > 0) outp.Add("sunrise2=" + sunrise2);
                string[] days = Arr(d, "time"), codes = Arr(d, "weather_code"), hi = Arr(d, "temperature_2m_max"), lo = Arr(d, "temperature_2m_min");
                for (int i = 1; i <= 3 && i < days.Length && i < codes.Length && i < hi.Length && i < lo.Length; i++)
                {
                    DateTime dt;
                    string label = DateTime.TryParseExact(days[i].Trim('"'), "yyyy-MM-dd", Inv, DateTimeStyles.None, out dt) ? dt.ToString("ddd", Inv) : "Day " + i;
                    // raw Celsius here; Print rounds after converting
                    outp.Add("fc" + i + "=" + label + "|" + codes[i] + "|" + hi[i] + "|" + lo[i]);
                }
            }
            // Rain for the next 6 hours in 15-minute steps (mm in each step): rain=2026-11-24T14:15|0,0,0.1,...
            // (local time at the location; the Rain widget lines it up with the clock)
            var m15 = Regex.Match(wj, "\"minutely_15\"\\s*:\\s*\\{([^}]*)\\}");
            if (m15.Success)
            {
                string[] t = Arr(m15.Groups[1].Value, "time"), p = Arr(m15.Groups[1].Value, "precipitation");
                if (t.Length > 0 && p.Length > 0)
                    outp.Add("rain=" + t[0] + "|" + string.Join(",", p.Select(v => v == "null" ? "0" : v)));
            }
            else outp.Add("rain=");
            // For Loopscape (night by sunset, wallpaper that matches the weather): weathernow.txt
            try
            {
                File.WriteAllText(StateFile("weathernow.txt"),
                    "date=" + DateTime.Now.ToString("yyyy-MM-dd", Inv) + "\r\nfetched=" + DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", Inv) +
                    "\r\ncode=" + Num(c, "weather_code").ToString("0", Inv) + "\r\nisday=" + Num(c, "is_day").ToString("0", Inv) +
                    "\r\nsunrise=" + sunrise + "\r\nsunset=" + sunset + "\r\nsunrise2=" + sunrise2 +
                    "\r\nutcoffset=" + utcOffset + "\r\n" + (locWhy.Length > 0 ? "locwhy=" + locWhy + "\r\ncity=" + city + "\r\n" : ""));
            }
            catch { }
            return outp.ToArray();
        }
        catch (Exception e) { error = Blocked(WeatherServer) ? "Weather blocked by a DNS filter" : e.Message.Replace('\n', ' '); return null; }
    }
}
