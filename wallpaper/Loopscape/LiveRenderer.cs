using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Threading;

static partial class Loopscape
{
    // ---------------- live styles ----------------
    // Some styles can be drawn live by loopscape-live.exe (live\renderer) instead of played from their MP4: sharp at
    // any size, and a loop that never shows a seam. The MP4 stays the fallback, and the renderer is only tried when
    // everything it needs is there:
    //   - liveStyles=true in Loopscape.ini (off by default while this is new)
    //   - the style's exported data (meta.json and the files export_reference.py writes beside it): in
    //     styles\live\<name>\ in our folder if it's there (to try new data), else in live\styles\<name>\ beside
    //     Loopscape.exe, where the installer puts the data from the repository's live\styles
    //   - the renderer at live\loopscape-live.exe beside Loopscape.exe (liveRenderer=<path> in Loopscape.ini overrides)
    //   - the style hasn't failed live in this session, and no live start found the graphics chip unsuitable
    // liveArgs=... in Loopscape.ini is added to the renderer's command line (for testing).
    // Colour options work as for the video: the renderer applies the same colour table (--lut, "set lut").
    // Switches to and from a live style fade like the videos' (MpvPlayer.FadeToLive, FadeFromLive): the incoming side
    // starts by showing a still of what the window showed and fades it away.
    //
    // Each renderer is watched over its control pipe (the protocol is described in live\renderer\main.cpp). A
    // renderer that never shows a frame, stops answering or exits by itself is replaced by the style's MP4, within
    // about 5 seconds (8 for one that was drawing and then froze), and that style stays on its MP4 until Loopscape restarts.
    //
    // Everyday events end renderers too, and those don't send a style to its MP4 for good (NoteLiveEnd):
    //   - Explorer restarting, a monitor unplugged: the window is gone (exit 4); the main loop makes new windows and
    //     starts the renderers again
    //   - waking from sleep, a graphics driver reset or update, Remote Desktop: the graphics device is lost (exit 5),
    //     or a renderer that had been drawing for a while, or fails within a minute of a wake or a display change,
    //     fails some other way; it is started again, up to 3 times in 10 minutes. (The watcher's timeouts count only
    //     time awake, so a sleep alone never makes a renderer look frozen.)
    //   - no suitable graphics device (exit 3, e.g. the basic display driver while a driver installs): video for every
    //     style until the displays change or the PC wakes, then live is tried again (LiveRecheckDevice)

    static readonly HashSet<string> LiveFailed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    static volatile bool liveDeviceUnavailable;

    // The displays changed or the PC woke: a graphics device that wasn't suitable may be now (a driver finished
    // installing, the PC was docked). Live styles playing their video go live again (MpvPlayer.SyncColors).
    static void LiveRecheckDevice()
    {
        // counted even when nothing is off yet: a renderer started before this change may still report exit 3 later,
        // and that report is out of date (NoteLiveEnd)
        Interlocked.Increment(ref liveDeviceEpoch);
        Interlocked.Exchange(ref liveOutsideEventAt, AwakeMs());
        if (!liveDeviceUnavailable) return;
        liveDeviceUnavailable = false;
        Log("live: the displays changed or the PC woke; live styles will try the graphics device again");
        Wake.Set();
    }
    static int liveDeviceEpoch;

    // Milliseconds the PC has been awake (time asleep or hibernating not counted). The watcher's timeouts go by this:
    // a reply asked for just before a sleep isn't late when the PC wakes, however long it slept.
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool QueryUnbiasedInterruptTime(out long time100ns);
    static long AwakeMs()
    {
        long t;
        return QueryUnbiasedInterruptTime(out t) ? t / 10000 : Environment.TickCount & int.MaxValue;
    }
    // Sleeps and wakes Windows announced (WakeSources), and when a watcher last found itself stopped or saw one of
    // those (AwakeMs): renderers get more time around them (LiveLaunch.WaitAwake, the no-frames check)
    static int livePowerEvents;
    static long liveLastStallAt;
    static long liveSleepNoticeAt, liveWokeAt;   // when Windows last said it is going to sleep, and that it woke (AwakeMs)

    // The PC is going to sleep or just woke, or a watcher was just stopped itself: renderers can't be judged now.
    // Asleep from the "going to sleep" notice until the "woke" one (at most 30 s of awake time, should it never come),
    // then WakeGraceMs more from the wake or the stall.
    static bool PowerSettling()
    {
        long now = AwakeMs(), asleepAt = Interlocked.Read(ref liveSleepNoticeAt), stall = Interlocked.Read(ref liveLastStallAt);
        bool sleeping = asleepAt != 0 && asleepAt > Interlocked.Read(ref liveWokeAt) && now - asleepAt < 30000;
        return sleeping || (stall != 0 && now - stall < LiveLaunch.WakeGraceMs);
    }
    // When the PC last woke or the displays last changed (AwakeMs; 0 = not yet): a renderer that fails soon after
    // most likely failed because of that, not because of its style (NoteLiveEnd)
    static long liveOutsideEventAt;
    static bool LiveOutsideEventLately()
    {
        long at = Interlocked.Read(ref liveOutsideEventAt);
        return at != 0 && AwakeMs() - at < 60000;
    }

    static string LiveRendererExe
    {
        get { string c = Get("liveRenderer", ""); return c.Length > 0 ? c : Path.Combine(ExeDir, "live", "loopscape-live.exe"); }
    }

    // The folder of a style's live data when it should be drawn live now, or null for its MP4
    static string LiveDataFor(string video)
    {
        if (string.IsNullOrEmpty(video) || liveDeviceUnavailable || !GetBool("liveStyles", false)) return null;
        try
        {
            string styles = Path.GetFullPath(Path.Combine(Dir, "styles"));
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(video)), styles, StringComparison.OrdinalIgnoreCase)) return null;
            string name = StyleName(video);
            lock (LiveFailed) if (LiveFailed.Contains(name)) return null;
            if (!File.Exists(LiveRendererExe)) return null;
            foreach (string data in new[] { Path.Combine(styles, "live", name), Path.Combine(ExeDir, "live", "styles", name) })
                if (File.Exists(Path.Combine(data, "meta.json"))) return data;
            return null;
        }
        catch { return null; }
    }

    // What a renderer's exit code means (main.cpp's list)
    static string LiveExitMeaning(int code)
    {
        switch (code)
        {
            case 0: return "it quit";
            case 2: return "bad command line";
            case 3: return "no suitable graphics device";
            case 4: return "its window is gone";
            case 5: return "the graphics device was lost";
            case 6: return "the style's live data is bad";
            case 7: return "its control pipe could not be made";
            case 8: return "it thought Loopscape had ended";
            case 9: return "it couldn't attach to its window";
            default: return "it crashed (exit code " + code + ")";
        }
    }

    // One run of the renderer in one surface's window. A new run gets a new object: nothing carries over from a
    // renderer that ended.
    class LiveLaunch
    {
        public readonly Process Proc;
        public readonly string Style;
        readonly string pipeName;
        public volatile bool Intentional;      // stopped by us: its ending is no failure
        public volatile string FailReason;     // set when the watcher gave up on it (and killed it)
        long failedAt;                         // when that was, ticks (DrewAMinute)
        public volatile bool FailedNearOutsideEvent;   // and whether the PC had just woken or the displays changed then
        public DateTime? FailedAt { get { long t = Interlocked.Read(ref failedAt); return t == 0 ? (DateTime?)null : new DateTime(t); } }
        long drewAt;                           // when it was first seen showing frames (a ping with presented > 0), ticks
        public DateTime? DrewAt { get { long t = Interlocked.Read(ref drewAt); return t == 0 ? (DateTime?)null : new DateTime(t); } }
        public readonly int Epoch;             // liveDeviceEpoch just before it started (NoteLiveEnd)
        volatile bool wantPaused;
        readonly AutoResetEvent kick = new AutoResetEvent(false);

        // first frame due within this long after the start; a reply within ReplyMs of each command; a ping every
        // PingMs. Worst case from a freeze to the MP4 on screen: PingMs + ReplyMs (+ ThawGraceMs once it draws) + mpv's start
        // (after a sleep, WakeGraceMs from the wake: WaitAwake).
        const int StartupMs = 3000, ReplyMs = 2000, PingMs = 1000, ThawGraceMs = 3000, NoFramesMs = 3000;

        LiveLaunch(Process proc, string style, string pipe, int epoch) { Proc = proc; Style = style; pipeName = pipe; Epoch = epoch; }

        // lut: colour table ("" for the style's own colours); fadeFrom: a picture to show until a fade (null for none);
        // speed: how fast it moves (LiveSpeedFor)
        public static LiveLaunch Start(string data, string style, IntPtr hwnd, string lut, string fadeFrom, double speed)
        {
            int me = Process.GetCurrentProcess().Id;
            // a fresh name per run: a renderer left over from another run can never answer for this one
            string pipe = "loopscape-live-" + me + "-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            string args = "--hwnd " + hwnd.ToInt64().ToString(CultureInfo.InvariantCulture) + " --style \"" + data + "\"" +
                          " --pipe " + pipe + " --parent " + me + " --speed " + SpeedText(speed);
            if (!string.IsNullOrEmpty(lut)) args += " --lut \"" + lut + "\"";
            if (!string.IsNullOrEmpty(fadeFrom)) args += " --fade-from \"" + fadeFrom + "\"";
            args += " " + Get("liveArgs", "");
            var psi = new ProcessStartInfo(LiveRendererExe, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WorkingDirectory = Path.GetDirectoryName(LiveRendererExe);
            int epoch = Thread.VolatileRead(ref liveDeviceEpoch);
            Process p;
            lock (MpvGate)
            {
                if (quitting) return null;
                p = Process.Start(psi);
            }
            var l = new LiveLaunch(p, style, pipe, epoch);
            try { p.EnableRaisingEvents = true; p.Exited += delegate { try { l.kick.Set(); } catch { } Wake.Set(); }; } catch { }
            var t = new Thread(l.Watch);
            t.IsBackground = true;
            t.Name = "live watch " + p.Id;
            t.Start();
            return l;
        }

        public bool Exited { get { try { return Proc.HasExited; } catch { return true; } } }

        public void SetPaused(bool paused)
        {
            if (wantPaused == paused) return;
            wantPaused = paused;
            kick.Set();
        }

        // Stops it on purpose, and says whether it left its window usable. It is asked to quit over its pipe first: a
        // renderer that is killed instead leaves the window tied to its dead swap chain, and Windows then refuses
        // every later renderer on that window ("access denied"; waiting doesn't help), so the window must be made
        // again. mpv doesn't mind: it draws into a child window of its own.
        public bool Stop()
        {
            quitWanted = true;     // first: the watcher must never see a stop without the quit
            Intentional = true;
            kick.Set();
            try
            {
                if (Proc.HasExited) return true;
                if (Proc.WaitForExit(1500) && Proc.ExitCode == 0) return true;
                if (!Proc.HasExited) { Proc.Kill(); Proc.WaitForExit(2000); }
                return false;
            }
            catch { return false; }
        }
        volatile bool quitWanted;

        // ---- one-off commands (colour table, fade, freeze), sent by the watcher between its pings ----
        class Request { public string Body, Reply; public bool Done; }
        readonly Queue<Request> requests = new Queue<Request>();
        bool requestsClosed;   // the watcher has ended: nothing more will be sent (under requests)

        // Sends {"id":n,<body>} and returns the reply line, or null if there was none within timeoutMs (or the watcher
        // has ended). Waits on a plain monitor, not an event, so an answer that comes after the wait leaves nothing
        // to clean up.
        public string Ask(string body, int timeoutMs)
        {
            var q = new Request { Body = body };
            lock (requests)
            {
                if (requestsClosed) return null;
                requests.Enqueue(q);
            }
            try { kick.Set(); } catch { }
            var sw = Stopwatch.StartNew();
            lock (q)
            {
                while (!q.Done)
                {
                    long left = timeoutMs - sw.ElapsedMilliseconds;
                    if (left <= 0) return null;
                    Monitor.Wait(q, (int)left);
                }
                return q.Reply;
            }
        }
        public bool AskOk(string body, int timeoutMs)
        {
            string r = Ask(body, timeoutMs);
            return r != null && r.Contains("\"ok\":true");
        }
        static void Answer(Request q, string reply) { lock (q) { q.Reply = reply; q.Done = true; Monitor.PulseAll(q); } }
        void CloseRequests()
        {
            lock (requests)
            {
                requestsClosed = true;
                while (requests.Count > 0) Answer(requests.Dequeue(), null);
            }
        }

        // A path as a JSON string for the renderer: forward slashes (it reads no escapes, and refuses a backslash)
        public static string PathJson(string path) { return "\"" + path.Replace('\\', '/') + "\""; }

        // Waits until it shows frames; false if it ended or failed first, or not within timeoutMs
        public bool WaitUntilDrawing(int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (DrewAt == null)
            {
                if (Exited || FailReason != null || sw.ElapsedMilliseconds > timeoutMs) return false;
                Thread.Sleep(30);
            }
            return true;
        }

        void Fail(string why)
        {
            if (Intentional || Exited) return;
            Interlocked.Exchange(ref failedAt, DateTime.Now.Ticks);
            FailedNearOutsideEvent = LiveOutsideEventLately();   // (judged now: the main loop may get to it later)
            FailReason = why;
            Log("live: " + Style + " " + why + "; stopping it");
            // wait until it is gone before waking the main loop, so the loop sees an ended live run (and replaces it
            // at once, without a fade) rather than one still on its way out
            try { Proc.Kill(); Proc.WaitForExit(1000); } catch { }
            Wake.Set();
        }

        // The watcher: connects to the renderer's pipe, passes on pause and resume, and pings it. It never touches
        // the surface or the players; the main loop sees the process end and starts the MP4.
        // Its process and event handles are released once both the player is done with it (Release) and the watcher
        // has ended, whichever comes last: each run would otherwise keep them until the garbage collector got to them.
        int holders = 2;
        public void Release() { if (Interlocked.Decrement(ref holders) == 0) Dispose(); }
        void Dispose()
        {
            try { Proc.Dispose(); } catch { }
            try { kick.Dispose(); } catch { }
        }

        void Watch()
        {
            try { WatchPipe(); }
            finally { CloseRequests(); Release(); }
        }

        void WatchPipe()
        {
            var since = Stopwatch.StartNew();
            try
            {
                using (var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
                {
                    while (true)
                    {
                        // a stop while it is starting still waits for the pipe, so the quit can go out
                        if (Exited || (Intentional && !quitWanted)) return;
                        try { pipe.Connect(100); break; }
                        catch (TimeoutException) { }
                        catch (IOException) { Thread.Sleep(50); }
                        if (since.ElapsedMilliseconds > StartupMs && !PowerSettling()) { Fail("never opened its control pipe"); return; }
                    }
                    var w = new StreamWriter(pipe); w.AutoFlush = true;
                    var r = new StreamReader(pipe);
                    bool? sentPaused = null;
                    long resumedAt = 0;
                    bool drawing = false;
                    long id = 0;
                    while (!Exited)
                    {
                        if (quitWanted) { w.Write("{\"id\":" + (++id) + ",\"cmd\":\"quit\"}\n"); return; }   // Stop() waits for the exit
                        if (Intentional) return;
                        Request q;
                        lock (requests) q = requests.Count > 0 ? requests.Dequeue() : null;
                        if (q != null)
                        {
                            w.Write("{\"id\":" + (++id) + "," + q.Body + "}\n");
                            var answer = r.ReadLineAsync();
                            // a freeze is answered after one more frame and a save: allow a little longer than a ping
                            long allow = drawing ? ReplyMs + 1000 : Math.Max(200, StartupMs + ReplyMs - since.ElapsedMilliseconds);
                            if (!WaitAwake(answer, allow) && !(drawing && WaitAwake(answer, ThawGraceMs))) { Answer(q, null); Fail("stopped answering (frozen?) [" + waitNote + "]"); return; }
                            // a freeze leaves it paused: noted before the answer goes back, so a resume asked for right
                            // after it isn't lost
                            if (answer.Result != null && q.Body.Contains("\"freeze\"") && answer.Result.Contains("\"ok\":true"))
                            { sentPaused = true; wantPaused = true; }
                            Answer(q, answer.Result);
                            continue;   // a closed pipe (null) is found by the next read too
                        }
                        bool paused = wantPaused;
                        string cmd = sentPaused != paused ? (paused ? "pause" : "resume") : "ping";
                        w.Write("{\"id\":" + (++id) + ",\"cmd\":\"" + cmd + "\"}\n");
                        var read = r.ReadLineAsync();
                        // it answers only once its style is loaded and its window attached: until the first frame,
                        // allow the whole start-up time for that, not just one reply's
                        long wait = drawing ? ReplyMs : Math.Max(200, StartupMs + ReplyMs - since.ElapsedMilliseconds);
                        // one that was drawing gets a little longer before it counts as frozen: coming out of modern
                        // standby, Windows thaws its apps one by one, and this one can still be frozen when we are not
                        if (!WaitAwake(read, wait) && !(drawing && WaitAwake(read, ThawGraceMs)))
                        {
                            Fail((drawing ? "stopped answering (frozen?)" : "didn't start drawing") + " [" + waitNote + "]");
                            return;
                        }
                        string reply = read.Result;
                        if (reply == null)
                        {
                            // the pipe closed: it should be ending (the main loop then takes over). If it carries on
                            // without its pipe, nothing would watch it any more: stop it.
                            if (!Proc.WaitForExit(ReplyMs) && !Intentional) Fail("closed its control pipe");
                            return;
                        }
                        if (!reply.Contains("\"ok\":true")) { Fail("refused " + cmd + ": " + reply); return; }
                        if (cmd != "ping") { sentPaused = paused; if (cmd == "resume") resumedAt = AwakeMs(); continue; }
                        if (!drawing && LongAfter(reply, "\"presented\":") > 0)
                        {
                            drawing = true;
                            Interlocked.Exchange(ref drewAt, DateTime.Now.Ticks);
                            Log("live: " + Style + " drawing after " + since.ElapsedMilliseconds + " ms");
                        }
                        if (!drawing && since.ElapsedMilliseconds > StartupMs && !PowerSettling()) { Fail("showed nothing within " + StartupMs / 1000 + " s"); return; }
                        // Drawing and not paused, yet no frame has gone to the screen for NoFramesMs: the screen stopped
                        // taking its frames (seen once after unlocking the PC: a still wallpaper for two minutes while
                        // it kept answering). Not soon after a sleep, a wake, a display change or a stall of our own: those settle by themselves.
                        if (drawing && sentPaused == false && !wantPaused)
                        {
                            // (a pause just ended counts from the resume: sincePresent includes the pause)
                            long awake = AwakeMs();
                            double idle = Math.Min(DoubleAfter(reply, "\"sincePresent\":"), (awake - resumedAt) / 1000.0);
                            if (idle * 1000 > NoFramesMs && awake - Interlocked.Read(ref liveLastStallAt) > 15000 &&
                                awake - Interlocked.Read(ref liveOutsideEventAt) > 15000)
                            {
                                Fail("showed no new frame for " + (int)idle + " s (" + LongAfter(reply, "\"waitTimeouts\":") + " times the screen wasn't ready)");
                                return;
                            }
                        }
                        kick.WaitOne(drawing ? PingMs : 100);
                    }
                }
            }
            catch (Exception e)
            {
                if (!Intentional && !Exited) Fail("control pipe failed: " + e.Message);
            }
        }

        // Task.Wait with a timeout that counts only time the PC is awake (a sleep would otherwise use it all up, and
        // a renderer that answers a moment after the wake would look frozen).
        // Going into and out of sleep also takes awake time. Measured on an S3 desktop: from Windows' "going to sleep"
        // notice to its "woke" notice ~9 s of awake time pass, the renderer stuck the whole time (its graphics card
        // powering down and up) while we run on; the clocks that include sleep are only corrected seconds after the
        // wake, too late to tell. So when time is up while PowerSettling (asleep, just woken, or this loop itself didn't
        // run for over 1.5 s: whatever stopped us may have stopped the renderer), no verdict yet. At most 30 s more,
        // so a renderer that is really frozen is still caught whatever else happens.
        bool WaitAwake(System.Threading.Tasks.Task t, long ms)
        {
            long start = AwakeMs(), last = start, gap = 0;
            int power = Thread.VolatileRead(ref livePowerEvents);
            while (!t.Wait(100))
            {
                long now = AwakeMs();
                gap = Math.Max(gap, now - last);
                if (now - last > 1500) Interlocked.Exchange(ref liveLastStallAt, now);   // we were stopped ourselves
                last = now;
                if (now - start < ms || (now - start < ms + 30000 && PowerSettling())) continue;
                // (for the log: what this wait saw)
                waitNote = "waited " + (now - start) + " ms awake, own longest pause " + gap + " ms, sleep/wake notices " +
                           (Thread.VolatileRead(ref livePowerEvents) - power);
                return t.Wait(0);
            }
            return true;
        }
        internal const int WakeGraceMs = 8000;
        string waitNote = "";

        // A plain non-negative number after key ("12.5"), or -1 (an older renderer that doesn't send it)
        static double DoubleAfter(string s, string key)
        {
            int i = s.IndexOf(key, StringComparison.Ordinal);
            if (i < 0) return -1;
            i += key.Length;
            int e = i;
            while (e < s.Length && (char.IsDigit(s[e]) || s[e] == '.')) e++;
            double v;
            return double.TryParse(s.Substring(i, e - i), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out v) ? v : -1;
        }

        static long LongAfter(string s, string key)
        {
            int i = s.IndexOf(key, StringComparison.Ordinal);
            if (i < 0) return -1;
            i += key.Length;
            int e = i;
            while (e < s.Length && char.IsDigit(s[e])) e++;
            long v;
            return long.TryParse(s.Substring(i, e - i), NumberStyles.None, CultureInfo.InvariantCulture, out v) ? v : -1;
        }
    }

    // A live run that ended by itself: note what it means for the next start. Returns the exit code, or -1.
    // monitor: the player whose renderer it was (retries count each monitor once per event). Players' threads call this
    // at the same time during a style switch (OnAllPlayers), hence the lock.
    static int NoteLiveEnd(LiveLaunch l, object monitor)
    {
        lock (liveEndGate) return NoteLiveEndLocked(l, monitor);
    }
    static readonly object liveEndGate = new object();
    static int NoteLiveEndLocked(LiveLaunch l, object monitor)
    {
        int code;
        try { code = l.Proc.ExitCode; } catch { code = -1; }
        string why = l.FailReason ?? LiveExitMeaning(code);
        if (l.FailReason == null && code == 3)
        {
            if (l.Epoch != Thread.VolatileRead(ref liveDeviceEpoch))
                Log("live: " + why + ", before the displays changed; trying again");
            else
            {
                liveDeviceUnavailable = true;
                Log("live: " + why + "; all styles play their videos until the displays change or the PC wakes");
            }
        }
        else if (l.FailReason == null && (code == 4 || code == 8))
            Log("live: " + l.Style + " ended (" + why + ")");   // the surface's problem, not the style's: try again
        else if (l.FailReason == null && code == 9 && ++liveAttachFailures <= 1)
            // usually a window an earlier renderer was killed in: once, try again in a fresh window (MpvPlayer.Start)
            Log("live: " + l.Style + " couldn't attach to its window; trying again in a fresh window");
        else if (((l.FailReason == null && code == 5) || DrewAMinute(l) || l.FailedNearOutsideEvent || LiveOutsideEventLately()) && LiveRetryAllowed(l.Style, monitor))
            // the graphics device was lost, it had been drawing fine for a minute and more, or the PC woke or the
            // displays changed within the last minute: most likely something outside it (a driver reset), not the style
            Log("live: " + l.Style + " ended (" + why + "); starting it again");
        else
        {
            lock (LiveFailed) LiveFailed.Add(l.Style);
            DateTime? drew = l.DrewAt;
            Log("live: " + l.Style + " failed (" + why + (drew != null ? ", " + (int)(DateTime.Now - drew.Value).TotalSeconds + " s after its first frame" : "") +
                "); playing its video until Loopscape restarts");
        }
        return code;
    }
    // attach failures (exit 9) this session: one gets a retry in a fresh window, after that the style plays its video
    static int liveAttachFailures;   // (under liveEndGate)

    // From its first frame to its end (when it exited, not when that was noticed: after a sleep that can be much later)
    static bool DrewAMinute(LiveLaunch l)
    {
        DateTime? drew = l.DrewAt;
        if (drew == null) return false;
        // (the watcher's give-up time when it stopped it: the exit time Windows records for a renderer it stopped
        // while Windows had it frozen, coming out of standby, can't be relied on)
        DateTime end;
        DateTime? failed = l.FailedAt;
        if (failed != null) end = failed.Value;
        else try { end = l.Proc.ExitTime; } catch { end = DateTime.Now; }
        return (end - drew.Value).TotalSeconds > 60;
    }

    // Retries after endings from outside (NoteLiveEnd): up to 3 events in 10 minutes per style. An event is the
    // renderers that end within 30 s of its first (one wake, one driver reset), each monitor once.
    // (Under liveEndGate.)
    class LiveRetryEvent { public long At; public readonly HashSet<object> Monitors = new HashSet<object>(); }
    static readonly Dictionary<string, List<LiveRetryEvent>> liveRetries = new Dictionary<string, List<LiveRetryEvent>>(StringComparer.OrdinalIgnoreCase);
    static readonly Stopwatch liveRetryClock = Stopwatch.StartNew();   // not the wall clock, which can be set forward
    static bool LiveRetryAllowed(string style, object monitor)
    {
        long now = liveRetryClock.ElapsedMilliseconds;
        List<LiveRetryEvent> events;
        if (!liveRetries.TryGetValue(style, out events)) liveRetries[style] = events = new List<LiveRetryEvent>();
        var last = events.Count > 0 ? events[events.Count - 1] : null;
        if (last != null && now - last.At < 30000 && last.Monitors.Add(monitor)) return true;   // the same event
        events.RemoveAll(e => now - e.At > 600000);
        if (events.Count >= 3) return false;
        var ev = new LiveRetryEvent { At = now };
        ev.Monitors.Add(monitor);
        events.Add(ev);
        return true;
    }

    // Whether a renderer that ended by itself may have left its window unable to take another one: anything but an
    // exit before it attached (bad command line, no graphics chip, bad style data, no pipe) or a clean quit
    static bool LiveEndTaintsWindow(LiveLaunch l, int code)
    {
        if (l.FailReason != null) return true;   // the watcher killed it
        return !(code == 0 || code == 2 || code == 3 || code == 6 || code == 7);
    }
}
