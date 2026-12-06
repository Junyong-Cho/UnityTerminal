using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace UnityTerminal
{
    [Serializable]
    internal sealed class HostResumeInfo
    {
        public string PipeName, HostExecutable, BuildScript, ShellExecutable, ShellId, Directory;
        public int OwnerPid, HostPid;
        public long OwnerStartTicks, HostStartTicks, NextSequence;
        public List<HostCommand> Pending = new List<HostCommand>();
        // Start the host without the redirected primary shell (a shell prompt terminal; only the Classic Input Line
        // uses it). False by default, so resume data saved before this field still starts one.
        public bool NoPrimary;
        // Linux: Unity's Mono runtime that runs the host assembly, and Unity's Data folder (compiler and class libraries
        // for Host~/Build-Host.sh). Empty on Windows, where the host is a native executable built by Windows PowerShell.
        public string HostRuntime = "", UnityContents = "";
        // Linux: sessions the host started that may still have processes (session leader pid = session ID, and the
        // leader's start time, /proc stat field 22): the current shells and earlier ones still being ended. The Unity side
        // ends them if the host dies without doing it. Same index in both lists.
        public List<int> SessionLeaders = new List<int>();
        public List<long> SessionStarts = new List<long>();
    }

    // Transport objects are disposable across AppDomains; the host and its children are not.
    internal sealed class TerminalHostConnection : IDisposable
    {
        private readonly object gate = new object();
        private readonly Queue<HostCommand> pending = new Queue<HostCommand>();
        private readonly List<HostCommand> inFlight = new List<HostCommand>();
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private readonly ManualResetEvent drained = new ManualResetEvent(true);
        private readonly HostResumeInfo info;
        private readonly bool resumeOnly;
        private readonly Thread worker;
        private Stream pipe;
        private Process builder;
        private volatile bool stopping;
        private bool ready;
        private string failure;
        private HostState state;
        private byte[] pendingBuffer;
        // Screen states not applied yet, oldest first: each may add only new history lines to the one before
        // (TerminalScreen.WriteDisplayState), so none may be skipped. historyEpoch/historyEnd: the history the
        // screen holds after the last of them; the host sends only lines after it. historyResync asks for all of it.
        private readonly List<byte[]> pendingScreens = new List<byte[]>();
        private int historyEpoch, historyEnd = -1;
        private bool historyResync;
        private const int MaxPendingScreens = 64;
        private string pendingScreenId;
        private int queuedCharacters;
        // Typing latency. Polling every 33 ms with Windows' default 15.6 ms timer made each key take
        // ~78 ms to come back (measured with the real host; ConPTY + app took 0.3 ms). For one second after
        // input or a received change the worker polls every 4 ms with a 1 ms timer resolution
        // (timeBeginPeriod, released when idle and when the transport ends): ~10 ms per key.
        private const int FastPollMilliseconds = 4, IdlePollMilliseconds = 33;
        private const long ActiveTicks = TimeSpan.TicksPerSecond;
        private long lastActivityTicks;
        private readonly object timerGate = new object();
        private bool highResolutionTimer; // guarded by timerGate
        private readonly Timer highResolutionWatch;

        internal bool RecentlyActive { get { return DateTime.UtcNow.Ticks - Interlocked.Read(ref lastActivityTicks) < ActiveTicks; } }

        private void MarkActivity() { Interlocked.Exchange(ref lastActivityTicks, DateTime.UtcNow.Ticks); }

        // Every timeBeginPeriod is paired with one timeEndPeriod under timerGate, from whichever thread.
        private void SetHighResolutionTimer(bool enabled)
        {
            lock (timerGate)
            {
                if (enabled && stopping) enabled = false;
                if (highResolutionTimer == enabled) return;
                highResolutionTimer = enabled;
#if UNITY_EDITOR_WIN || (!UNITY_EDITOR && !UNITYTERMINAL_LINUX)
                if (enabled) timeBeginPeriod(1); else timeEndPeriod(1);
#endif
            }
        }

        // The worker can block indefinitely while reading a response, so it cannot be relied on to drop the
        // request when activity ends. This watch releases it within 250 ms of going idle or stopping.
        private void WatchHighResolutionTimer(object ignored)
        {
            if (stopping || RecentlyActive == false) SetHighResolutionTimer(false);
        }

#if UNITY_EDITOR_WIN || (!UNITY_EDITOR && !UNITYTERMINAL_LINUX)
        // Windows waits round up to the 15.6 ms system tick unless the timer resolution is raised.
        [System.Runtime.InteropServices.DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
        [System.Runtime.InteropServices.DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint period);
#endif

        // Diagnostics only: when the last request/response with the host finished, and reconnects so far.
        private DateTime lastExchangeUtc;
        private int reconnects;

        internal TerminalHostConnection(HostResumeInfo options, bool resume)
        {
            info = options; resumeOnly = resume && options.HostPid != 0;
            if (options.Pending != null) foreach (HostCommand command in options.Pending) { pending.Enqueue(command); queuedCharacters += command.Text.Length; }
            if (pending.Count > 0) drained.Reset();
            highResolutionWatch = new Timer(WatchHighResolutionTimer, null, 250, 250);
            worker = new Thread(Run) { IsBackground = true, Name = "Unity Terminal host client" };
            worker.Start();
        }
        internal bool IsReady { get { lock (gate) return ready && !stopping; } }
        internal string Failure { get { lock (gate) return failure ?? (state != null && state.Failure != "" ? state.Failure : null); } }
        internal HostState State { get { lock (gate) return state; } }

        // One-line state summary for the interactive view's "Copy diagnostics".
        internal string Describe()
        {
            lock (gate)
            {
                var text = new System.Text.StringBuilder();
                text.Append("connection ready=").Append(ready).Append(" stopping=").Append(stopping)
                    .Append(" failure=").Append(failure ?? "-").Append(" reconnects=").Append(reconnects)
                    .Append(" pending=").Append(pending.Count).Append(" inFlight=").Append(inFlight.Count)
                    .Append(" queuedChars=").Append(queuedCharacters).Append(" fastPoll=").Append(RecentlyActive).Append(" highResTimer=").Append(highResolutionTimer)
                    .Append(" lastExchange=").Append(lastExchangeUtc == default(DateTime) ? "never" : (DateTime.UtcNow - lastExchangeUtc).TotalMilliseconds.ToString("0") + "ms ago");
                if (state != null)
                    text.Append("\nhost pid=").Append(state.HostPid).Append(" acknowledged=").Append(state.Acknowledged)
                        .Append(" screenVersion=").Append(state.ScreenVersion).Append(" interactiveId=").Append(state.InteractiveId)
                        .Append(" interactivePid=").Append(state.InteractivePid).Append(" active=").Append(state.InteractiveActive)
                        .Append(" exited=").Append(state.InteractiveExited).Append(" failure=").Append(state.Failure == "" ? "-" : state.Failure)
                        .Append(" appFailure=").Append(state.InteractiveFailure == "" ? "-" : state.InteractiveFailure)
                        .Append(" notice=").Append(state.Notice == "" ? "-" : state.Notice);
                else text.Append("\nhost state=none");
                return text.ToString();
            }
        }

        internal bool Send(HostCommandKind kind, string id, string text, int columns, int rows, out string error)
        {
            lock (gate)
            {
                error = null;
                if (stopping || failure != null) { error = failure ?? "The terminal session has ended."; return false; }
                text = text ?? "";
                if (queuedCharacters + text.Length > 262144 || pending.Count >= 1024) { error = "Input is full. Try a smaller paste."; return false; }
                pending.Enqueue(new HostCommand { Kind = kind, Id = id ?? "", Text = text, Columns = columns, Rows = rows });
                queuedCharacters += text.Length; drained.Reset(); MarkActivity(); wake.Set(); return true;
            }
        }
        internal bool ApplyBuffer(TerminalBuffer target)
        {
            byte[] bytes;
            lock (gate) { bytes = pendingBuffer; pendingBuffer = null; }
            if (bytes == null) return false;
            TerminalHostProtocol.Decode(bytes, target.ReadDisplayState); return true;
        }
        // applied: called after each state is applied (several can arrive between two editor updates), so a caller can
        // see every one, not only the last (InteractiveTerminalView.ObserveCursor).
        internal bool ApplyScreen(string id, TerminalScreen target) { return ApplyScreen(id, target, null); }
        internal bool ApplyScreen(string id, TerminalScreen target, Action<TerminalScreen> applied)
        {
            byte[][] states;
            lock (gate)
            {
                if (pendingScreenId != id || pendingScreens.Count == 0) return false;
                states = pendingScreens.ToArray(); pendingScreens.Clear();
            }
            foreach (byte[] bytes in states)
            {
                // A state for a history this screen does not hold (the window replaced its screen, a state was
                // dropped): ask for the whole history. A later full state in the same batch still applies.
                try { TerminalHostProtocol.Decode(bytes, target.ReadDisplayState); }
                catch (TerminalHistoryMismatchException) { lock (gate) historyResync = true; wake.Set(); }
                if (applied != null) applied(target);
            }
            return true;
        }

        private void Run()
        {
            bool started = false;
            var retry = Stopwatch.StartNew();
            while (!stopping)
            {
                try
                {
                    Stream connected;
                    try { connected = ConnectToHost(info.PipeName); }
                    catch (TimeoutException)
                    {
                        if (!started && !resumeOnly) { EnsureHost(); started = true; retry.Restart(); }
                        else if (started && retry.ElapsedMilliseconds > 2000 && !HostAlive()) throw new IOException(HostExitReason());
                        if (retry.ElapsedMilliseconds > 15000) throw new IOException("The terminal host could not be reached.");
                        Thread.Sleep(50); continue;
                    }
                    lock (gate) { if (stopping) { connected.Dispose(); return; } pipe = connected; }
                    int bufferVersion = -1, screenVersion = -1; string screenId = "";
                    HostState hello = Exchange(connected, bufferVersion, ref screenVersion, screenId, new List<HostCommand>());
                    AcceptState(hello);
                    lock (gate)
                    {
                        info.NextSequence = Math.Max(info.NextSequence, hello.Acknowledged);
                        DiscardAcknowledged(hello.Acknowledged);
                    }
                    if (hello.Buffer != null) bufferVersion = hello.BufferVersion;
                    if (hello.Screen != null) { screenVersion = hello.ScreenVersion; screenId = hello.InteractiveId; }
                    retry.Restart();
                    while (!stopping)
                    {
                        bool active = RecentlyActive;
                        SetHighResolutionTimer(active);
                        wake.WaitOne(active ? FastPollMilliseconds : IdlePollMilliseconds);
                        List<HostCommand> commands;
                        lock (gate)
                        {
                            if (stopping) break;
                            while (pending.Count > 0)
                            {
                                HostCommand command = pending.Dequeue();
                                if (command.Sequence == 0) command.Sequence = ++info.NextSequence;
                                inFlight.Add(command);
                            }
                            commands = new List<HostCommand>(inFlight);
                        }
                        HostState update = Exchange(connected, bufferVersion, ref screenVersion, screenId, commands);
                        AcceptState(update);
                        lock (gate) lastExchangeUtc = DateTime.UtcNow;
                        lock (gate) DiscardAcknowledged(update.Acknowledged);
                        if (update.Buffer != null) bufferVersion = update.BufferVersion;
                        if (update.Screen != null) { screenVersion = update.ScreenVersion; screenId = update.InteractiveId; }
                        if (commands.Count > 0 || update.Buffer != null || update.Screen != null) MarkActivity();
                    }
                }
                catch (Exception ex)
                {
                    if (stopping) return;
                    lock (gate) ready = false;
                    lock (gate) reconnects++;
                    bool hostDead = !HostAlive();
                    if (hostDead || retry.ElapsedMilliseconds > 15000)
                    {
#if UNITY_EDITOR_LINUX
                        if (hostDead) EndOrphanedSessions();
#endif
                        lock (gate) failure = "Terminal host connection: " + ex.Message; return;
                    }
                    Thread.Sleep(100);
                }
                finally
                {
                    SetHighResolutionTimer(false);
                    Stream previous;
                    lock (gate) { previous = pipe; pipe = null; }
                    if (previous != null) previous.Dispose();
                }
            }
        }
        // Sends the commands with what the client holds and reads the host's state. A history resync (or a new
        // connection, screenVersion -1) asks for the screen and all of its history again.
        private HostState Exchange(Stream stream, int bufferVersion, ref int screenVersion, string id, List<HostCommand> commands)
        {
            int epoch, end;
            lock (gate)
            {
                if (historyResync || screenVersion < 0) { historyResync = false; screenVersion = -1; historyEnd = -1; }
                epoch = historyEpoch; end = historyEnd;
            }
            int knownScreen = screenVersion;
            TerminalHostProtocol.WriteFrame(stream, writer => TerminalHostProtocol.WriteCommands(writer, bufferVersion, knownScreen, id, epoch, end, commands));
            using (var reader = TerminalHostProtocol.ReadFrame(stream)) return TerminalHostProtocol.ReadState(reader);
        }
        private void AcceptState(HostState update)
        {
            lock (gate)
            {
                state = update; ready = true;
                info.HostPid = update.HostPid; info.HostStartTicks = update.HostStartTicks;
#if UNITY_EDITOR_LINUX
                RememberSessions(update);
#endif
                if (update.Buffer != null) pendingBuffer = update.Buffer;
                if (update.Screen != null)
                {
                    if (pendingScreenId != update.InteractiveId) pendingScreens.Clear();
                    pendingScreenId = update.InteractiveId;
                    pendingScreens.Add(update.Screen);
                    historyEpoch = update.ScreenHistoryEpoch; historyEnd = update.ScreenHistoryEnd;
                    // The window is not taking states (busy editor): drop them and take the whole history next time.
                    if (pendingScreens.Count > MaxPendingScreens) { pendingScreens.Clear(); historyResync = true; }
                }
            }
        }
        private void DiscardAcknowledged(long acknowledged)
        {
            for (int i = inFlight.Count - 1; i >= 0; i--)
                if (inFlight[i].Sequence <= acknowledged) { queuedCharacters -= inFlight[i].Text.Length; inFlight.RemoveAt(i); }
            // Restored commands may already have reached the host before the old domain disconnected.
            int count = pending.Count;
            for (int i = 0; i < count; i++)
            {
                HostCommand command = pending.Dequeue();
                if (command.Sequence != 0 && command.Sequence <= acknowledged) queuedCharacters -= command.Text.Length;
                else pending.Enqueue(command);
            }
            if (inFlight.Count == 0 && pending.Count == 0) drained.Set();
        }
        // Connects to the host's endpoint (Windows: the named pipe info.PipeName; Linux: the Unix domain socket at
        // TerminalPlatform.HostSocketPath). Throws TimeoutException while no host listens there.
        private static Stream ConnectToHost(string name)
        {
#if UNITY_EDITOR_WIN || (!UNITY_EDITOR && !UNITYTERMINAL_LINUX)
            var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            try { pipe.Connect(300); }
            catch { pipe.Dispose(); throw; }
            return pipe;
#elif UNITY_EDITOR_LINUX
            string path = TerminalPlatform.HostSocketPath(name);
            // Not yet there: the host makes the folder. Once it exists, only a folder private to this user is used.
            if (Directory.Exists(Path.GetDirectoryName(path))) TerminalPlatform.CheckSocketFolder(path, false);
            var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
            try { socket.Connect(new UnixSocketEndPoint(path)); }
            catch (System.Net.Sockets.SocketException ex)
            {
                socket.Close();
                Thread.Sleep(250); // a socket connect fails at once; pace the retries like the pipe's 300 ms wait
                throw new TimeoutException("No terminal host at " + path + " (" + ex.SocketErrorCode + ").");
            }
            uint peer;
            try { peer = TerminalPlatform.PeerUser(socket); }
            catch { socket.Close(); throw; }
            if (peer != Native.geteuid())
            {
                socket.Close();
                throw new IOException("The terminal socket " + path + " belongs to another user (uid " + peer + "); not connecting.");
            }
            return new System.Net.Sockets.NetworkStream(socket, true);
#else
            throw new PlatformNotSupportedException("The terminal host is not available on this operating system.");
#endif
        }

        // Why a host started by this connection ended before Unity reached it: the host's own report (Linux owner
        // check, exception) or else the generic reason.
        private string HostExitReason()
        {
            string reason = "The terminal host exited before Unity could connect.";
            try
            {
                string path = TerminalPlatform.HostErrorFile(info.PipeName);
                if (File.Exists(path)) reason += " Host: " + File.ReadAllText(path).Trim();
            }
            catch (Exception) { }
            return reason;
        }

        // The process that compiles the host to info.HostExecutable. Windows: Host~/Build-Host.ps1 under Windows
        // PowerShell 5.1. Linux: Host~/Build-Host.sh with the compiler and class libraries in Unity's own folder
        // (info.UnityContents). Its exit code and output report success or the compiler errors.
        private static ProcessStartInfo HostBuildStart(HostResumeInfo info)
        {
#if UNITY_EDITOR_WIN || (!UNITY_EDITOR && !UNITYTERMINAL_LINUX)
            return new ProcessStartInfo("powershell.exe", "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File " +
                TerminalPlatform.QuoteArgument(info.BuildScript) + " -OutputPath " + TerminalPlatform.QuoteArgument(info.HostExecutable))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = info.Directory };
#elif UNITY_EDITOR_LINUX
            return new ProcessStartInfo("/bin/bash", TerminalPlatform.QuoteArgument(info.BuildScript) + " " +
                TerminalPlatform.QuoteArgument(info.HostExecutable) + " " + TerminalPlatform.QuoteArgument(info.UnityContents))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = info.Directory };
#else
            throw new PlatformNotSupportedException("The terminal host cannot be built on this operating system.");
#endif
        }

        // The host process for arguments. Windows: the host executable itself. Linux: Unity's Mono runtime
        // (info.HostRuntime) running the host assembly.
        private static ProcessStartInfo HostLaunchStart(HostResumeInfo info, string arguments)
        {
#if UNITY_EDITOR_LINUX
            return new ProcessStartInfo(info.HostRuntime, TerminalPlatform.QuoteArgument(info.HostExecutable) + " " + arguments)
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = info.Directory };
#else
            return new ProcessStartInfo(info.HostExecutable, arguments) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = info.Directory };
#endif
        }
        private void EnsureHost()
        {
            if (!File.Exists(info.HostExecutable))
            {
                ProcessStartInfo start = HostBuildStart(info);
                Process build;
                lock (gate)
                {
                    if (stopping) return;
                    build = builder = Process.Start(start);
                }
                try
                {
                    var output = build.StandardOutput.ReadToEndAsync(); var errors = build.StandardError.ReadToEndAsync();
                    var timer = Stopwatch.StartNew();
                    while (!build.WaitForExit(100))
                    {
                        if (stopping || timer.ElapsedMilliseconds > 65000) { KillTree(build.Id); throw new IOException("Terminal host build was cancelled or timed out."); }
                    }
                    if (build.ExitCode != 0) throw new IOException("Terminal host build failed: " + errors.Result + output.Result);
                }
                finally { lock (gate) builder = null; build.Dispose(); }
            }
            lock (gate)
            {
                if (stopping) return;
                string arguments = TerminalPlatform.QuoteArgument(info.PipeName) + " " + info.OwnerPid + " " + info.OwnerStartTicks + " " +
                    TerminalPlatform.QuoteArgument(info.ShellExecutable) + " " + TerminalPlatform.QuoteArgument(info.ShellId) + " " + TerminalPlatform.QuoteArgument(info.Directory) +
                    (info.NoPrimary ? " noprimary" : "");
                try { File.Delete(TerminalPlatform.HostErrorFile(info.PipeName)); } catch (Exception) { }
                using (var host = Process.Start(HostLaunchStart(info, arguments)))
                {
                    info.HostPid = host.Id;
                    try { info.HostStartTicks = host.StartTime.ToUniversalTime().Ticks; } catch (InvalidOperationException) { }
                }
            }
        }
        private bool HostAlive()
        {
            try
            {
                lock (gate)
                {
                    if (info.HostPid == 0) return false;
                    using (var host = Process.GetProcessById(info.HostPid))
                        return !host.HasExited && host.StartTime.ToUniversalTime().Ticks == info.HostStartTicks;
                }
            }
            catch (Exception ex) { if (ex is ArgumentException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception) return false; throw; }
        }
        internal HostResumeInfo Detach()
        {
            drained.WaitOne(500);
            return StopTransport();
        }
        private HostResumeInfo StopTransport()
        {
            Stream connected; Process build;
            lock (gate)
            {
                stopping = true; ready = false;
                info.Pending = new List<HostCommand>(inFlight); info.Pending.AddRange(pending);
                connected = pipe; pipe = null; build = builder;
            }
            wake.Set();
            highResolutionWatch.Dispose();
            SetHighResolutionTimer(false);
            if (connected != null) connected.Dispose();
            if (build != null) { try { if (!build.HasExited) KillTree(build.Id); } catch (InvalidOperationException) { } }
            worker.Join(1000);
            return info;
        }
        public void Dispose()
        {
            if (stopping) return;
            string ignored;
            Send(HostCommandKind.Shutdown, "", "", 0, 0, out ignored);
            drained.WaitOne(700);
            StopTransport();
            var timer = Stopwatch.StartNew();
            while (HostAlive() && timer.ElapsedMilliseconds < 1000) Thread.Sleep(10);
            if (HostAlive()) KillTree(info.HostPid);
        }
#if UNITY_EDITOR_LINUX
        // Linux has no kill-on-close job: if the host is killed or crashes, its shells' sessions stay. The Unity side
        // tracks every session the host started (from each state) until no process of it is left, and ends the tracked
        // sessions itself when it finds the host dead (nohup and disown included, as at a normal close).
        // A session stays tracked after its shell ended or was replaced: the host ends it on a background thread
        // (about a second), and a host killed meanwhile leaves the rest. Not covered: Unity and the host dying together.
        private const int MaxTrackedSessions = 64;
        private DateTime nextSessionPrune;
        private void RememberSessions(HostState update)
        {
            if (info.SessionLeaders == null || info.SessionStarts == null || info.SessionLeaders.Count != info.SessionStarts.Count)
            { info.SessionLeaders = new List<int>(); info.SessionStarts = new List<long>(); }
            foreach (int leader in new[] { update.InteractivePid, update.PrimaryPid })
                if (leader > 0 && !info.SessionLeaders.Contains(leader) && info.SessionLeaders.Count < MaxTrackedSessions)
                { info.SessionLeaders.Add(leader); info.SessionStarts.Add(LinuxProcesses.StartTime(leader)); }
            // Forget an earlier session once none of its processes is left (checked at most once a second).
            if (info.SessionLeaders.Count == 0 || DateTime.UtcNow < nextSessionPrune) return;
            nextSessionPrune = DateTime.UtcNow.AddSeconds(1);
            List<int[]> processes = null;
            for (int i = info.SessionLeaders.Count - 1; i >= 0; i--)
            {
                int leader = info.SessionLeaders[i];
                if (leader == update.InteractivePid || leader == update.PrimaryPid) continue;
                if (processes == null) processes = LinuxProcesses.List();
                if (!processes.Exists(process => process[2] == leader)) { info.SessionLeaders.RemoveAt(i); info.SessionStarts.RemoveAt(i); }
            }
        }

        private void EndOrphanedSessions()
        {
            int[] leaders; long[] starts;
            lock (gate)
            {
                if (info.SessionLeaders == null || info.SessionStarts == null) return;
                leaders = info.SessionLeaders.ToArray(); starts = info.SessionStarts.ToArray();
            }
            for (int i = 0; i < leaders.Length && i < starts.Length; i++)
            {
                // A living process with that pid but another start time is someone else's (the pid was reused): leave it.
                // With the leader gone, the session ID still names the session's remaining processes (nohup, disown).
                long now = LinuxProcesses.StartTime(leaders[i]);
                if (now >= 0 && starts[i] >= 0 && now != starts[i]) continue;
                try { LinuxProcesses.EndSession(leaders[i]); } catch (Exception) { }
            }
            lock (gate) { info.SessionLeaders.Clear(); info.SessionStarts.Clear(); }
        }
#endif

        // Ends pid and every process it started (Windows: taskkill /T). Best effort: failures are ignored.
        private static void KillTree(int pid)
        {
#if UNITY_EDITOR_WIN || (!UNITY_EDITOR && !UNITYTERMINAL_LINUX)
            try
            {
                using (var killer = Process.Start(new ProcessStartInfo("taskkill.exe", "/PID " + pid + " /T /F")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }))
                {
                    var output = killer.StandardOutput.ReadToEndAsync(); var error = killer.StandardError.ReadToEndAsync();
                    if (!killer.WaitForExit(2000)) killer.Kill();
                }
            }
            catch (System.ComponentModel.Win32Exception) { }
#elif UNITY_EDITOR_LINUX
            try { LinuxProcesses.KillTree(pid); } catch (Exception) { }
#else
            try { using (var process = Process.GetProcessById(pid)) process.Kill(); } catch (Exception) { }
#endif
        }
    }
}
