using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using UnityTerminal;

// The Unity side's connection code (TerminalHostConnection, Linux branch) against the real Linux host (TerminalSessionHost
// built with UNITYTERMINAL_LINUX), run by dotnet instead of Unity's Mono. Run by run-linux-tests.sh with the host path.
public static class ClientTests
{
    static int failures;
    static void Check(string name, bool ok, string detail = "")
    {
        if (!ok) failures++;
        Console.WriteLine((ok ? "PASS: " : "FAIL: ") + name + (ok || detail.Length == 0 ? "" : "  [" + detail.Replace("\n", "\\n") + "]"));
    }
    static bool Wait(Func<bool> condition, int ms = 15000)
    {
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < ms) { if (condition()) return true; Thread.Sleep(20); }
        return false;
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

    static HostResumeInfo Options(string host, long ownerTicksOffset)
    {
        var self = Process.GetCurrentProcess();
        return new HostResumeInfo
        {
            PipeName = "UnityTerminal.Test." + Guid.NewGuid().ToString("N"), HostExecutable = host, HostRuntime = "dotnet",
            BuildScript = "", UnityContents = "", ShellExecutable = "/bin/bash", ShellId = "Shell", Directory = "/tmp",
            OwnerPid = self.Id, OwnerStartTicks = self.StartTime.ToUniversalTime().Ticks + ownerTicksOffset, NoPrimary = true
        };
    }

    public static int Main(string[] args)
    {
        string host = args[0];
        Environment.SetEnvironmentVariable("PS1", "$ ");
        HostResumeInfo info = Options(host, 0);
        var client = new TerminalHostConnection(info, false);
        int hostPid = 0, shellPid = 0;
        string socket = TerminalPlatform.HostSocketPath(info.PipeName);
        try
        {
            Wait(() => client.IsReady || client.Failure != null);
            Check("the host starts and the Unity side reaches it over the Unix socket", client.IsReady && client.Failure == null, client.Failure ?? "");
            if (!client.IsReady) return 1;
            hostPid = client.State.HostPid;
            Check("the socket is private (0600)", File.Exists(socket) && (File.GetUnixFileMode(socket) & (UnixFileMode)0x1FF) == (UnixFileMode)0x180, socket);
            Check("no primary shell (shell prompt terminal)", client.State.PrimaryPid == 0 && client.State.Failure == "");

            string id = Guid.NewGuid().ToString("N"), error;
            var screen = new TerminalScreen(100, 30);
            client.Send(HostCommandKind.StartInteractive, id, "", 100, 30, out error);
            Func<string, bool> screenHas = marker => Wait(() => { client.ApplyScreen(id, screen); return screen.GetTranscript().Contains(marker); });
            Check("the shell prompt appears", Wait(() => { client.ApplyScreen(id, screen); return screen.GetText().Trim().Length > 0; }), screen.GetText().Trim());
            shellPid = client.State.InteractivePid;
            client.Send(HostCommandKind.InteractiveInput, id, "echo HOST_OK_$((1+1)) FLAGS=$-; tty\r", 0, 0, out error);
            Check("a command runs", screenHas("HOST_OK_2"), screen.GetText().Trim());
            string text = screen.GetTranscript();
            Check("job control is on and stdin is a pts", text.Contains("/dev/pts/") && Regex.IsMatch(text, @"FLAGS=\w*m"), text);
            client.Send(HostCommandKind.InteractiveInput, id, "printf '\\xed\\x95\\x9c\\xea\\xb8\\x80 KO\\n'\r", 0, 0, out error);
            Check("Korean output reaches the screen", screenHas("한글 KO"));
            client.Send(HostCommandKind.Resize, id, "", 120, 40, out error);
            client.Send(HostCommandKind.InteractiveInput, id, "stty size\r", 0, 0, out error);
            Check("resize reaches the shell", screenHas("40 120"));
            client.Send(HostCommandKind.PrimaryInput, "", "echo nothing", 0, 0, out error);
            var buffer = new TerminalBuffer();
            Check("input-line input is explained (no primary)", Wait(() => { client.ApplyBuffer(buffer); return buffer.GetPlainText().Contains("has no input-line shell"); }));

            client.Send(HostCommandKind.InteractiveInput, id, "KEEP=persisted\r", 0, 0, out error);
            Thread.Sleep(500);
            HostResumeInfo resume = client.Detach();
            client.Dispose();
            Thread.Sleep(800);
            Check("detaching (script reload) keeps the host and shell", Alive(hostPid) && Alive(shellPid));
            client = new TerminalHostConnection(resume, true);
            Check("re-attaching reaches the same host and shell", Wait(() => client.IsReady) && client.State.HostPid == hostPid && client.State.InteractivePid == shellPid);
            var again = new TerminalScreen(120, 40);
            client.Send(HostCommandKind.InteractiveInput, id, "echo VALUE=$KEEP\r", 0, 0, out error);
            Check("the shell's state survives re-attaching", Wait(() => { client.ApplyScreen(id, again); return again.GetTranscript().Contains("VALUE=persisted"); }), again.GetText().Trim());

            client.Send(HostCommandKind.InteractiveInput, id, "sleep 1907 &\r", 0, 0, out error);
            Thread.Sleep(500);
        }
        finally { client.Dispose(); } // closing the terminal: Shutdown
        Check("closing the terminal ends the host", Wait(() => !Alive(hostPid), 8000), "host " + hostPid);
        Check("closing the terminal ends the shell and its jobs", Wait(() => !Alive(shellPid) && FindProcess("sleep 1907") == 0, 5000));
        Check("the socket file is removed", !File.Exists(socket), socket);

        // A host that stops before the Unity side reaches it reports why (owner start time mismatch here).
        var failed = new TerminalHostConnection(Options(host, TimeSpan.TicksPerMinute), false);
        Wait(() => failed.Failure != null, 20000);
        Check("an early host exit is reported with the host's reason", failed.Failure != null && failed.Failure.Contains("owner start time differs"), failed.Failure ?? "none");
        failed.Detach(); failed.Dispose();

        // The host is killed (SIGKILL: no cleanup of its own): the Unity side ends the shell's session itself.
        var killed = new TerminalHostConnection(Options(host, 0), false);
        try
        {
            Wait(() => killed.IsReady || killed.Failure != null);
            string id = Guid.NewGuid().ToString("N"), error;
            var screen = new TerminalScreen(100, 30);
            killed.Send(HostCommandKind.StartInteractive, id, "", 100, 30, out error);
            Wait(() => { killed.ApplyScreen(id, screen); return screen.GetText().Trim().Length > 0; });
            killed.Send(HostCommandKind.InteractiveInput, id, "sleep 1910 & nohup sleep 1911 >/dev/null 2>&1 & disown; echo JOBS_STARTED\r", 0, 0, out error);
            Wait(() => { killed.ApplyScreen(id, screen); return screen.GetTranscript().Contains("JOBS_STARTED\r\n") || screen.GetTranscript().Contains("JOBS_STARTED\n"); });
            Thread.Sleep(500);
            int killedHost = killed.State.HostPid, killedShell = killed.State.InteractivePid;
            Check("jobs run before the host is killed", FindProcess("sleep 1910") > 0 && FindProcess("sleep 1911") > 0 && Alive(killedShell));
            Process.GetProcessById(killedHost).Kill();
            Wait(() => killed.Failure != null, 20000);
            Check("the Unity side notices the killed host", killed.Failure != null, killed.Failure ?? "none");
            Check("the killed host's shell session is ended (nohup and disown included)",
                Wait(() => !Alive(killedShell) && FindProcess("sleep 1910") == 0 && FindProcess("sleep 1911") == 0, 5000),
                "shell=" + Alive(killedShell) + " 1910=" + FindProcess("sleep 1910") + " 1911=" + FindProcess("sleep 1911"));
        }
        finally { killed.Detach(); killed.Dispose(); }

        // The shell exits (the host starts ending its session in the background) and the host is killed at once,
        // before that finishes; then the same with a new shell started right after the exit (its pid replaces the old).
        foreach (bool newShell in new[] { false, true })
        {
            string label = newShell ? " (a new shell started right after)" : "";
            var conn = new TerminalHostConnection(Options(host, 0), false);
            try
            {
                Wait(() => conn.IsReady || conn.Failure != null);
                string id = Guid.NewGuid().ToString("N"), error;
                var screen = new TerminalScreen(100, 30);
                conn.Send(HostCommandKind.StartInteractive, id, "", 100, 30, out error);
                Wait(() => { conn.ApplyScreen(id, screen); return screen.GetText().Trim().Length > 0; });
                string marker = newShell ? "sleep 1913" : "sleep 1912";
                conn.Send(HostCommandKind.InteractiveInput, id, "nohup " + marker + " >/dev/null 2>&1 & disown; echo STARTED_X\r", 0, 0, out error);
                Wait(() => { conn.ApplyScreen(id, screen); return Regex.IsMatch(screen.GetTranscript(), @"STARTED_X\r?\n"); });
                Thread.Sleep(300);
                int connHost = conn.State.HostPid, oldShell = conn.State.InteractivePid;
                conn.Send(HostCommandKind.InteractiveInput, id, "exit\r", 0, 0, out error);
                Wait(() => conn.State.InteractivePid != oldShell, 5000);
                if (newShell)
                {
                    conn.Send(HostCommandKind.StartInteractive, Guid.NewGuid().ToString("N"), "", 100, 30, out error);
                    Wait(() => conn.State.InteractivePid != 0 && conn.State.InteractivePid != oldShell, 5000);
                }
                Process.GetProcessById(connHost).Kill(); // before the host's ~1 s session cleanup finishes
                Wait(() => conn.Failure != null, 20000);
                Check("an exited shell's nohup job is ended when the host is killed during its cleanup" + label,
                    Wait(() => FindProcess(marker) == 0, 5000), marker + " alive=" + (FindProcess(marker) != 0));
            }
            finally { conn.Detach(); conn.Dispose(); }
        }

        Console.WriteLine(failures == 0 ? "HOST: ALL PASS" : "HOST: " + failures + " FAILED");
        return failures == 0 ? 0 : 1;
    }
}
