using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using UnityTerminal;

// The Linux pseudo terminal (UnixPtySession) with a real bash: controlling terminal and job control, Ctrl+C / Ctrl+Z /
// fg, resize and SIGWINCH, UTF-8, exit code, the cleanup contract (the session's processes end, nohup/disown included;
// a setsid process stays), the socket path and folder checks. Run by run-linux-tests.sh.
public static class PtyTests
{
    static int failures;
    static void Check(string name, bool ok, string detail = "")
    {
        if (!ok) failures++;
        Console.WriteLine((ok ? "PASS: " : "FAIL: ") + name + (ok || detail.Length == 0 ? "" : "  [" + detail.Replace("\n", "\\n") + "]"));
    }

    sealed class Session : IDisposable
    {
        public readonly UnixPtySession Pty;
        readonly StringBuilder all = new StringBuilder();
        public Session() { Pty = UnixPtySession.Start("/bin/bash", new[] { "--noprofile", "--norc" }, "/tmp", 80, 24); }
        public string Text { get { string chunk; while (Pty.TryDequeue(out chunk)) all.Append(chunk); return all.ToString(); } }
        public void Send(string text) { string error; if (!Pty.TrySend(text, out error)) throw new Exception(error); }
        public bool Wait(string marker, int ms = 5000)
        {
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < ms) { if (Text.Contains(marker)) return true; Thread.Sleep(20); }
            return false;
        }
        public string After(int start) { string text = Text; return start < text.Length ? text.Substring(start) : ""; }
        public void Dispose() { Pty.Dispose(); }
    }

    static bool Alive(int pid)
    {
        try { return pid > 0 && !File.ReadAllText("/proc/" + pid + "/stat").Contains(") Z "); }
        catch (IOException) { return false; }
    }

    static int FindProcess(string commandLine)
    {
        foreach (string dir in Directory.GetDirectories("/proc"))
        {
            int pid;
            if (!int.TryParse(Path.GetFileName(dir), out pid)) continue;
            try { if (File.ReadAllText(Path.Combine(dir, "cmdline")).Replace('\0', ' ').Trim() == commandLine && Alive(pid)) return pid; }
            catch (Exception) { }
        }
        return 0;
    }

    public static int Main(string[] args)
    {
        Environment.SetEnvironmentVariable("PS1", "$ ");
        Environment.SetEnvironmentVariable("TERM", "xterm-256color");
        if (args.Length == 2 && args[0] == "socket-path") { Console.Write(TerminalPlatform.HostSocketPath(args[1])); return 0; }
        if (args.Length == 1 && args[0] == "close-and-exit")
        {
            // A host that closes its terminal and exits at once (tab closed, Unity quit).
            var child = new Session();
            child.Wait("$ ");
            child.Send("sleep 1906 & echo CHILD_BG=$!\r");
            child.Wait("CHILD_BG=");
            Thread.Sleep(300);
            child.Dispose();
            return 0;
        }

        string[] samples = { "plain", "with space", "quote\"inside", "trail\\", "back\\slash\\\"q", "" };
        var line = new StringBuilder();
        foreach (string s in samples) line.Append(TerminalPlatform.QuoteArgument(s)).Append(' ');
        string[] split = TerminalPlatform.SplitArguments(line.ToString());
        Check("QuoteArgument/SplitArguments round trip", string.Join("|", split) == string.Join("|", samples), string.Join("|", split));

        using (var s = new Session())
        {
            Check("bash starts on the PTY", s.Wait("$ "), s.Text);
            Check("no job-control warning", !s.Text.Contains("job control"), s.Text);
            int mark = s.Text.Length;
            s.Send("tty; echo FLAGS=$-; ps -o pid=,sid= -p $$\r");
            s.Wait("FLAGS=h");
            Thread.Sleep(300);
            string output = s.After(mark);
            Check("stdin is a pts device", output.Contains("/dev/pts/"), output);
            Check("monitor mode (job control) is on", Regex.IsMatch(output, @"FLAGS=\w*m"), output);
            Check("bash leads its own session", Regex.IsMatch(output, @"\b" + s.Pty.ProcessId + @"\s+" + s.Pty.ProcessId + @"\b"), output);

            mark = s.Text.Length;
            s.Send("sleep 100\r"); Thread.Sleep(400); s.Send("\x03"); Thread.Sleep(300);
            s.Send("echo AFTER_INT\r");
            Check("Ctrl+C ends the foreground sleep and the shell stays", s.Wait("AFTER_INT\r\n"), s.After(mark));

            mark = s.Text.Length;
            s.Send("sleep 100\r"); Thread.Sleep(400); s.Send("\x1a");
            Check("Ctrl+Z stops the foreground job", s.Wait("Stopped"), s.After(mark));
            s.Send("fg\r"); Thread.Sleep(400); s.Send("\x03"); Thread.Sleep(300);
            s.Send("echo AFTER_FG\r");
            Check("fg resumes it and Ctrl+C ends it", s.Wait("AFTER_FG\r\n"), s.After(mark));

            mark = s.Text.Length;
            s.Pty.Resize(100, 30); Thread.Sleep(200);
            s.Send("stty size\r");
            Check("resize reaches the terminal (stty size)", s.Wait("30 100"), s.After(mark));

            mark = s.Text.Length;
            s.Send("trap 'echo GOT_WINCH' WINCH; sleep 0.2\r"); Thread.Sleep(500);
            s.Pty.Resize(90, 25);
            s.Send("sleep 0.3; echo W_DONE\r");
            Check("resize sends SIGWINCH to the foreground group", s.Wait("W_DONE") && s.After(mark).Contains("GOT_WINCH"), s.After(mark));

            mark = s.Text.Length;
            s.Send("printf '\\xed\\x95\\x9c\\xea\\xb8\\x80 UTF8_OK\\n'\r");
            Check("UTF-8 output decodes", s.Wait("한글 UTF8_OK"), s.After(mark));
        }

        // Cleanup contract.
        using (var s = new Session())
        {
            s.Wait("$ ");
            s.Send("sleep 1900 & echo BG=$!\r");
            s.Send("nohup sleep 1901 >/dev/null 2>&1 & echo NOHUP=$!; disown\r");
            s.Send("setsid sleep 1902 &\r");
            s.Send("(sleep 1903 | sleep 1904) &\r");
            s.Send("sleep 1905 & kill -STOP $!; echo STOPPED=$!\r");
            var started = Stopwatch.StartNew();
            while (started.ElapsedMilliseconds < 5000 && !Regex.IsMatch(s.Text, @"STOPPED=\d+")) Thread.Sleep(20);
            Thread.Sleep(700);
            string text = s.Text;
            Func<string, int> pid = key => { var m = Regex.Match(text, "\\b" + key + "=(\\d+)"); return m.Success ? int.Parse(m.Groups[1].Value) : 0; };
            int bg = pid("BG"), nohup = pid("NOHUP"), stopped = pid("STOPPED"), shell = s.Pty.ProcessId;
            int setsidSleep = FindProcess("sleep 1902"), pipeSleep = FindProcess("sleep 1904");
            Check("background jobs started", bg > 0 && nohup > 0 && setsidSleep > 0 && pipeSleep > 0 && stopped > 0,
                "bg=" + bg + " nohup=" + nohup + " setsid=" + setsidSleep + " pipe=" + pipeSleep + " stopped=" + stopped);
            s.Dispose();
            Thread.Sleep(2500);
            Check("closing ends the shell", !Alive(shell));
            Check("closing ends a background job", !Alive(bg));
            Check("closing ends a nohup+disown job (same session)", !Alive(nohup));
            Check("closing ends a background pipeline", FindProcess("sleep 1903") == 0 && FindProcess("sleep 1904") == 0);
            Check("closing ends a stopped job", !Alive(stopped));
            Check("a setsid process (own session) stays", setsidSleep > 0 && Alive(setsidSleep));
            if (setsidSleep > 0) try { Process.GetProcessById(setsidSleep).Kill(); } catch (Exception) { }
        }

        using (var s = new Session())
        {
            s.Wait("$ ");
            s.Send("echo LAST_LINE; exit 7\r");
            int code = -1; bool done = false;
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 5000 && !(done = s.Text != null && s.Pty.TryGetExitCode(out code))) Thread.Sleep(20);
            Check("exit reports the shell's exit code", done && code == 7, "done=" + done + " code=" + code);
            Check("output before exit is delivered", s.Text.Contains("LAST_LINE"), s.Text);
        }

        string self = typeof(PtyTests).Assembly.Location;
        using (var child = Process.Start(new ProcessStartInfo("dotnet", "\"" + self + "\" close-and-exit") { UseShellExecute = false })) child.WaitForExit(20000);
        Thread.Sleep(300);
        Check("a process exiting right after closing still ends the session", FindProcess("sleep 1906") == 0);

        try { UnixPtySession.Start("/no/such/program", new string[0], "/tmp", 80, 24).Dispose(); Check("missing program fails to start", false); }
        catch (IOException ex) { Check("missing program fails with the step and errno", ex.Message.Contains("posix_spawnp") && ex.Message.Contains("errno"), ex.Message); }

        // Socket path: the same name gives the same path in another process, also when it must be shortened.
        string longName = "UnityTerminal." + new string('x', 120) + "." + Guid.NewGuid().ToString("N");
        foreach (string name in new[] { "UnityTerminal.1." + Guid.NewGuid().ToString("N"), longName })
        {
            string here = TerminalPlatform.HostSocketPath(name);
            var start = new ProcessStartInfo("dotnet", "\"" + self + "\" socket-path " + name) { UseShellExecute = false, RedirectStandardOutput = true };
            string there;
            using (var child = Process.Start(start)) { there = child.StandardOutput.ReadToEnd(); child.WaitForExit(); }
            Check("socket path is the same in another process (" + (name == longName ? "shortened" : "plain") + ")",
                here == there && Encoding.UTF8.GetByteCount(here) <= 100, here + " vs " + there);
        }

        // Socket folder: a private folder of this user passes; group/other permissions, a link or a file are refused.
        string root = Path.Combine(Path.GetTempPath(), "ut-folder-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(root);
        try
        {
            string fresh = Path.Combine(root, "fresh");
            Func<string, bool> accepted = folder => { try { TerminalPlatform.CheckSocketFolder(Path.Combine(folder, "x.sock"), folder == fresh); return true; } catch (IOException) { return false; } };
            Check("a missing fallback folder is made private (0700) and accepted", accepted(fresh) && (File.GetUnixFileMode(fresh) & (UnixFileMode)0x1FF) == (UnixFileMode)0x1C0);
            string open = Path.Combine(root, "open"); Directory.CreateDirectory(open); File.SetUnixFileMode(open, (UnixFileMode)0x1FF);
            Check("a folder others can write is refused", !accepted(open));
            string group = Path.Combine(root, "group"); Directory.CreateDirectory(group); File.SetUnixFileMode(group, (UnixFileMode)0x1E8);
            Check("a folder with group permissions is refused", !accepted(group));
            string link = Path.Combine(root, "link"); File.CreateSymbolicLink(link, fresh);
            Check("a link to a private folder is refused", !accepted(link));
            string file = Path.Combine(root, "file"); File.WriteAllText(file, "");
            Check("a file in place of the folder is refused", !accepted(file));
        }
        finally { Directory.Delete(root, true); }

        // The host transport's address type: bind, listen, connect, exchange; the peer is this user.
        string path = Path.Combine(Path.GetTempPath(), "ut-test-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".sock");
        using (var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
        {
            listener.Bind(new UnixSocketEndPoint(path)); listener.Listen(1);
            uint serverSawPeer = uint.MaxValue;
            var server = new Thread(() =>
            {
                using (var client = listener.Accept())
                {
                    serverSawPeer = TerminalPlatform.PeerUser(client);
                    using (var stream = new NetworkStream(client, true)) { var b = new byte[4]; stream.Read(b, 0, 4); stream.Write(b, 0, 4); }
                }
            });
            server.Start();
            using (var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
            {
                socket.Connect(new UnixSocketEndPoint(path));
                uint clientSawPeer = TerminalPlatform.PeerUser(socket);
                using (var stream = new NetworkStream(socket, true))
                {
                    stream.Write(Encoding.ASCII.GetBytes("ping"), 0, 4);
                    var b = new byte[4]; int n = stream.Read(b, 0, 4);
                    server.Join(2000);
                    Check("Unix socket endpoint round trip", Encoding.ASCII.GetString(b, 0, n) == "ping");
                    Check("both ends see this user as the peer (SO_PEERCRED)", clientSawPeer == Native.geteuid() && serverSawPeer == Native.geteuid(),
                        clientSawPeer + "/" + serverSawPeer + " vs " + Native.geteuid());
                }
            }
        }
        File.Delete(path);
        try
        {
            using (var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified)) socket.Connect(new UnixSocketEndPoint(path));
            Check("connecting to a missing socket fails", false);
        }
        catch (SocketException) { Check("connecting to a missing socket throws SocketException", true); }

        Console.WriteLine(failures == 0 ? "PTY: ALL PASS" : "PTY: " + failures + " FAILED");
        return failures == 0 ? 0 : 1;
    }
}
