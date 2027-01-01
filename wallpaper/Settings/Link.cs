using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

// How the settings window reaches Loopscape: the pipe \\.\pipe\loopscape-settings-<session>
// (wallpaper\Loopscape\SettingsPipe.cs), one command line out and one reply line back.
// Every reply is one of four outcomes, and each is handled differently:
//   Ok       Loopscape did it
//   Error    Loopscape refused it, and said why: nothing was changed
//   Absent   Loopscape isn't running (nothing answered): only then does the window write the file itself
//   Unknown  the command went out but no reply came: it may or may not have happened, so it is never written again
//            here, and a command that does something each time (next wallpaper, load a profile) is never sent again
enum Outcome { Ok, Error, Absent, Unknown }

// Sends to Loopscape on a thread of its own, one at a time in the order asked, so a slow answer (up to a few
// seconds) never holds the window up. The answer is handed to done on the window's thread; after (on the sending
// thread, with the link) may act on it first: write the file itself when Loopscape isn't running.
class Sender
{
    class Job
    {
        public string Command, Merge;
        public bool Repeatable;
        public Func<LoopscapeLink, Reply, Reply> After;
        public Action<Reply> Done;
    }
    readonly LoopscapeLink link = new LoopscapeLink();
    readonly LinkedList<Job> queue = new LinkedList<Job>();
    readonly object gate = new object();
    readonly System.Windows.Forms.Control ui;
    readonly System.Threading.Thread thread;
    bool closing, busy, leaving;
    Job current;
    // nothing waiting or on its way
    public bool Idle { get { lock (gate) return queue.Count == 0 && !busy; } }

    public Sender(System.Windows.Forms.Control ui)
    {
        this.ui = ui;
        link.KeepWaiting = delegate { lock (gate) return !leaving || queue.Count > 0 || current == null || current.Command != "hello"; };
        thread = new System.Threading.Thread(Run) { IsBackground = true, Name = "Loopscape pipe" };
        thread.Start();
    }

    // merge: when the last job waiting (not sent yet) has the same, it's replaced: only the latest of a run of the
    // same setting goes out (a slider's steps). Anything else between them keeps both, in order.
    public void Send(string command, bool repeatable, string merge, Func<LoopscapeLink, Reply, Reply> after, Action<Reply> done)
    {
        var j = new Job { Command = command, Repeatable = repeatable, Merge = merge, After = after, Done = done };
        lock (gate)
        {
            if (closing) return;
            if (merge != null && queue.Last != null && queue.Last.Value.Merge == merge) queue.RemoveLast();
            queue.AddLast(j);
            System.Threading.Monitor.Pulse(gate);
        }
    }

    void Run()
    {
        while (true)
        {
            Job j;
            lock (gate)
            {
                while (queue.Count == 0 && !closing) System.Threading.Monitor.Wait(gate);
                if (queue.Count == 0) break;
                j = queue.First.Value;
                queue.RemoveFirst();
                current = j;
                busy = true;
            }
            Reply r;
            try
            {
                r = link.Send(j.Command, j.Repeatable);
                if (j.After != null) r = j.After(link, r) ?? r;
            }
            catch (Exception e) { r = new Reply(Outcome.Unknown, e.Message); }
            if (j.Done != null)
            {
                var done = j.Done;
                // (the first answer can come before the window is on screen: it waits for it a moment)
                for (int w = 0; w < 250 && !ui.IsHandleCreated && !ui.IsDisposed; w++) System.Threading.Thread.Sleep(20);
                try { if (ui.IsHandleCreated && !ui.IsDisposed) ui.BeginInvoke((Action)delegate { if (!ui.IsDisposed) done(r); }); }
                catch (InvalidOperationException) { }   // (the window is closing)
            }
            lock (gate) busy = false;
        }
        link.Dispose();
    }

    // The window is about to close: with no change left to send, it doesn't wait for a Loopscape still starting
    public void Leaving() { lock (gate) leaving = true; }

    // The window is closing: what's waiting is still sent, for up to ms (the window is out of sight meanwhile)
    public void Close(int ms)
    {
        lock (gate) { closing = true; System.Threading.Monitor.Pulse(gate); }
        thread.Join(ms);
    }
}

class Reply
{
    public Outcome Outcome;
    public string Text = "";
    public Reply(Outcome o, string t) { Outcome = o; Text = t ?? ""; }
    public bool Ok { get { return Outcome == Outcome.Ok; } }
}

class LoopscapeLink : IDisposable
{
    const int ConnectMs = 500, ReplyMs = 2500, StartMs = 10000;
    public Func<bool> KeepWaiting;   // asked while Loopscape starts: false to give up (the window is closing)
    readonly string pipeName = "loopscape-settings-" + Process.GetCurrentProcess().SessionId;
    NamedPipeClientStream pipe;
    StreamReader reader;
    StreamWriter writer;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);

    // repeatable: the command does the same thing however often it is sent (setting a value), so it may be sent again
    // once over a fresh connection when the first one turns out to be stale (Loopscape restarted since)
    public Reply Send(string command, bool repeatable)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            bool fresh = pipe == null;
            if (fresh)
            {
                Reply c = Connect();
                if (c != null) return c;
            }
            bool sent = false;
            try
            {
                writer.WriteLine(command);
                sent = true;
                string line = ReadLine();
                if (line == null) throw new IOException("Loopscape closed the connection");
                return Parse(line);
            }
            catch (Exception)
            {
                Close();
                // written but unanswered: it may have happened
                if (sent && (!repeatable || fresh || attempt == 1)) return new Reply(Outcome.Unknown, "Loopscape didn't answer");
                // not even written: the connection was stale; try once more over a new one
                // (a connection made just now that breaks at once: Loopscape is there but stopping; don't guess)
                if (!sent && fresh) return new Reply(Outcome.Unknown, "Loopscape didn't answer");
            }
        }
        return new Reply(Outcome.Unknown, "Loopscape didn't answer");
    }

    static Reply Parse(string line)
    {
        if (line == "ok") return new Reply(Outcome.Ok, "");
        if (line.StartsWith("ok ")) return new Reply(Outcome.Ok, line.Substring(3));
        if (line.StartsWith("error ")) return new Reply(Outcome.Error, line.Substring(6));
        return new Reply(Outcome.Error, line);
    }

    string ReadLine()
    {
        Task<string> t = reader.ReadLineAsync();
        if (!t.Wait(ReplyMs)) throw new TimeoutException();
        return t.Result;
    }

    // Null when connected to Loopscape; otherwise Absent (nothing there) or Error (something else holds the pipe)
    Reply Connect()
    {
        while (true) try
        {
            pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            pipe.Connect(ConnectMs);
            break;
        }
        catch (Exception)
        {
            Close();
            // started moments ago (opening the window starts it): its pipe opens in a second or two. Nothing has been
            // sent yet, so the command just waits for it.
            if (LoopscapeStarting() && (KeepWaiting == null || KeepWaiting())) { System.Threading.Thread.Sleep(100); continue; }
            // no pipe: Absent only if Loopscape really isn't running in this Windows session. Starting up (before its
            // pipe opens), or too busy to answer, it may write the same files, so the window mustn't.
            return LoopscapeRunning() ? new Reply(Outcome.Unknown, "Loopscape is starting or busy; try again in a moment")
                                      : new Reply(Outcome.Absent, "");
        }
        bool isLoopscape = false;
        try
        {
            var enc = new UTF8Encoding(false);
            reader = new StreamReader(pipe, enc);
            writer = new StreamWriter(pipe, enc);
            writer.AutoFlush = true;
            // the program at the other end must be Loopscape: its process, and it says hello with its own id
            uint pid;
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out pid)) throw new IOException("can't tell who holds the pipe");
            string name;
            using (var p = Process.GetProcessById((int)pid)) name = p.ProcessName;
            if (!string.Equals(name, "Loopscape", StringComparison.OrdinalIgnoreCase))
            {
                Close();
                return new Reply(Outcome.Error, "another program (" + name + ") is answering for Loopscape");
            }
            isLoopscape = true;
            writer.WriteLine("hello");
            string hi = ReadLine();
            if (hi != "ok " + pid) { Close(); return new Reply(Outcome.Error, "Loopscape gave an unexpected answer"); }
            return null;
        }
        catch (Exception)
        {
            Close();
            // Loopscape is there but didn't greet us (busy, or stopping): don't write behind its back
            return isLoopscape || LoopscapeRunning() ? new Reply(Outcome.Unknown, "Loopscape didn't answer") : new Reply(Outcome.Absent, "");
        }
    }

    public static bool LoopscapeRunning() { return Running(int.MaxValue); }
    static bool LoopscapeStarting() { return Running(StartMs); }
    // Loopscape runs in this Windows session, and started no longer than this ago
    static bool Running(int withinMs)
    {
        int session = Process.GetCurrentProcess().SessionId;
        Process[] all = Process.GetProcessesByName("Loopscape");
        bool found = false;
        foreach (var p in all)
        {
            try { if (p.SessionId == session && (withinMs == int.MaxValue || (DateTime.Now - p.StartTime).Duration().TotalMilliseconds < withinMs)) found = true; } catch { }
            p.Dispose();
        }
        return found;
    }

    public void Close()
    {
        try { if (pipe != null) pipe.Dispose(); } catch { }
        pipe = null; reader = null; writer = null;
    }
    public void Dispose() { Close(); }
}

// The files the window reads (and writes only while Loopscape isn't running)
static class Files
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Loopscape");
    public static readonly string Ini = Path.Combine(Dir, "Loopscape.ini");
    public static readonly string Styles = Path.Combine(Dir, "styles");
    public static readonly string Colors = Path.Combine(Dir, "colors");
    public static readonly string State = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Loopscape");
    public static readonly string Res = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), @"Rainmeter\Skins\Loopscape\@Resources");
    public static readonly string Inc = Path.Combine(Res, "Settings.inc");
    // the wallpaper's own settings (Loopscape's WallSettings.cs): they used to be in Settings.inc
    public static readonly string Wall = Path.Combine(Dir, "Wallpaper.ini");
    static readonly HashSet<string> WallKeyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "WallpaperMode", "WallExclude", "WallColors", "WallCustomColors", "WallRotateMinutes", "WallNight", "WallWeather",
        "WallOnBattery", "WallPauseCovered", "WallAlwaysAnimate", "WallPlaylist" };
    public static bool IsWallKey(string key)
    {
        return key != null && (WallKeyNames.Contains(key) || System.Text.RegularExpressions.Regex.IsMatch(key, "^WallPlaylist([1-9]|1[0-9]|20)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    }
    // Settings.inc, with Wallpaper.ini's wallpaper settings over it (as Loopscape reads them)
    public static Dictionary<string, string> ReadPanel()
    {
        var d = ReadPairs(Inc);
        foreach (var kv in ReadPairs(Wall)) if (IsWallKey(kv.Key)) d[kv.Key] = kv.Value;
        return d;
    }
    // Rainmeter, which runs the widgets: where it's installed, or null
    public static string RainmeterExe()
    {
        try
        {
            using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Rainmeter"))
            {
                string dir = k != null ? k.GetValue("") as string : null;
                if (!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, "Rainmeter.exe"))) return Path.Combine(dir, "Rainmeter.exe");
            }
        }
        catch { }
        foreach (string p in new[] {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Rainmeter\Rainmeter.exe"),
            @"C:\Program Files\Rainmeter\Rainmeter.exe", @"C:\Program Files (x86)\Rainmeter\Rainmeter.exe" })
            if (File.Exists(p)) return p;
        return null;
    }
    // The widgets can run: Rainmeter is installed and so are the widgets' files
    // (LOOPSCAPE_SHOW_NO_WIDGETS=1: as without them, to try that view on a PC that has them)
    public static bool WidgetsInstalled()
    {
        if (Environment.GetEnvironmentVariable("LOOPSCAPE_SHOW_NO_WIDGETS") == "1") return false;
        // (Settings.inc alone isn't enough: it stays after an uninstall)
        return RainmeterExe() != null && File.Exists(Inc) && File.Exists(Path.Combine(Path.GetDirectoryName(Res), @"Clock\Clock.ini"));
    }
    // Rainmeter is running in this Windows session (its hidden window)
    public static bool RainmeterRunning() { return FindWindow("DummyRainWClass", null) != IntPtr.Zero; }
    // A file of the widgets' @Resources: from Rainmeter's folder, else the program folder's copy (the fonts and the
    // gradient's picture, which the window uses without the widgets too)
    public static string ResFile(string rel)
    {
        string p = Path.Combine(Res, rel);
        if (File.Exists(p)) return p;
        string copy = Path.Combine(Path.Combine(ExeDir, @"widgets\@Resources"), rel);
        return File.Exists(copy) ? copy : p;
    }

    // The settings files are written one program at a time (the same lock as Loopscape's)
    static readonly System.Threading.Mutex FilesMutex = new System.Threading.Mutex(false, @"Local\Loopscape-settings-files");
    public static string Locked(Func<string> f)
    {
        bool mine = false;
        try
        {
            try { mine = FilesMutex.WaitOne(5000); } catch (System.Threading.AbandonedMutexException) { mine = true; }
            if (!mine) return "the settings files are busy";
            return f();
        }
        finally { if (mine) FilesMutex.ReleaseMutex(); }
    }
    public static readonly string ExeDir = AppDomain.CurrentDomain.BaseDirectory;

    // key=value lines (an .ini or .inc, or wallstatus.txt), last one wins; sections and comments are skipped
    public static Dictionary<string, string> ReadPairs(string path)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string raw in File.ReadAllLines(path))
            {
                string l = raw.TrimStart('\uFEFF').Trim();
                int eq = l.IndexOf('=');
                if (eq <= 0 || l.StartsWith(";") || l.StartsWith("#") || l.StartsWith("[")) continue;
                d[l.Substring(0, eq).Trim()] = l.Substring(eq + 1).Trim();
            }
        }
        catch { }
        return d;
    }

    public static long Stamp(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0; } catch { return 0; }
    }

    // A key=value line for this key, read as the readers read it (spaces around the key, a BOM before it)
    static bool IsKeyLine(string line, string key)
    {
        string l = line.TrimStart('\uFEFF').Trim();
        int eq = l.IndexOf('=');
        return eq > 0 && !l.StartsWith(";") && !l.StartsWith("#") && !l.StartsWith("[") &&
               string.Equals(l.Substring(0, eq).Trim(), key, StringComparison.OrdinalIgnoreCase);
    }

    // key=value in a settings file, as Loopscape writes it (Rotation.cs SetLineChecked): CRLF, written whole to a
    // temporary file and swapped in. Only used while Loopscape isn't running. Null when done, else why not.
    public static string SetLine(string path, string key, string value, bool bom)
    {
        return SetLines(path, new[] { key, value }, bom);
    }
    // key, value, key, value...: all in one write
    public static string SetLines(string path, string[] pairs, bool bom)
    {
        try
        {
            // (Wallpaper.ini may not be there yet: Loopscape moves the rest over when it next starts)
            bool wall = string.Equals(path, Wall, StringComparison.OrdinalIgnoreCase);
            if (!File.Exists(path) && !wall) return "the file isn't there";
            var lines = File.Exists(path) ? new List<string>(File.ReadAllLines(path)) : new List<string> { "; Loopscape's wallpaper settings" };
            for (int k = 0; k + 1 < pairs.Length; k += 2)
            {
                string key = pairs[k], value = pairs[k + 1];
                bool done = false;
                for (int i = 0; i < lines.Count; i++)
                    if (IsKeyLine(lines[i], key)) { lines[i] = key + "=" + value; done = true; }
                if (!done) lines.Add(key + "=" + value);
            }
            WriteWhole(path, string.Join("\r\n", lines.ToArray()) + "\r\n", new UTF8Encoding(bom));
            return null;
        }
        catch (Exception e) { return e.Message; }
    }

    [DllImport("user32.dll")] static extern IntPtr FindWindow(string cls, string title);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool WritePrivateProfileString(string section, string key, string value, string path);

    // Shows or hides a widget while Loopscape isn't running (it does this itself otherwise: WidgetSettings.cs
    // ApplyWidgetSetting). Rainmeter running: send it the bangs. Not running: mark the widget in Rainmeter.ini, which
    // decides what Rainmeter opens when it starts.
    public static void ShowWidget(string widget, bool show)
    {
        try
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(widget, "^[A-Za-z]+$") || !Directory.Exists(Path.Combine(Path.GetDirectoryName(Res), widget))) return;
            string config = "\"Loopscape\\" + widget + "\"";
            if (FindWindow("DummyRainWClass", null) != IntPtr.Zero)
            {
                string rm = null;
                // the running Rainmeter's own exe first: it may be installed anywhere
                foreach (var r in Process.GetProcessesByName("Rainmeter"))
                {
                    try { if (rm == null && File.Exists(r.MainModule.FileName)) rm = r.MainModule.FileName; } catch { }
                    r.Dispose();
                }
                if (rm == null) foreach (string p in new[] {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Rainmeter\Rainmeter.exe"),
                    @"C:\Program Files\Rainmeter\Rainmeter.exe", @"C:\Program Files (x86)\Rainmeter\Rainmeter.exe" })
                    if (File.Exists(p)) { rm = p; break; }
                if (rm == null) return;
                // hiding: tell the other widgets first, so the ones stacked on it let go (as Loopscape does)
                string bang = show ? "[!ActivateConfig " + config + " \"" + widget + ".ini\"]"
                                   : "[!CommandMeasure MeasureSnap \"Closing()\" " + config + "][!DeactivateConfig " + config + "]";
                using (Process.Start(new ProcessStartInfo(rm, bang) { UseShellExecute = false })) { }
            }
            else
            {
                string ini = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Rainmeter\Rainmeter.ini");
                if (File.Exists(ini)) WritePrivateProfileString("Loopscape\\" + widget, "Active", show ? "1" : "0", ini);
            }
        }
        catch { }
    }

    public static void WriteWhole(string path, string text, Encoding enc)
    {
        string tmp = path + "." + Process.GetCurrentProcess().Id + ".new";
        File.WriteAllText(tmp, text, enc);
        if (File.Exists(path)) File.Replace(tmp, path, null, true);
        else File.Move(tmp, path);
    }
}
