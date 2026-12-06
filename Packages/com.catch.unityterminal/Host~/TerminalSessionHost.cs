// Host-shared source: Host~/Build-Host.ps1 also compiles this file with Windows PowerShell 5.1 Add-Type (C# 5).
// Keep it C# 5 compatible (no string interpolation, ?., nameof, expression-bodied members, etc.). See README "호스트 빌드 제약".
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace UnityTerminal
{
    // This executable owns all process/PTY handles and parser state. It never loads Unity.
    public static class TerminalSessionHost
    {
        public static int Main(string[] args)
        {
            // args: pipe, owner pid, owner start ticks, shell executable, shell id, directory[, "noprimary"].
            // "noprimary": a shell prompt terminal, which never uses the redirected primary shell (only the Classic
            // Input Line does), so none is started.
            if (args.Length != 6 && !(args.Length == 7 && args[6] == "noprimary")) return 2;
            try
            {
                using (var owner = Process.GetProcessById(int.Parse(args[1])))
                {
                    long ownerStart = owner.StartTime.ToUniversalTime().Ticks, expected = long.Parse(args[2]);
#if UNITYTERMINAL_LINUX
                    // Linux derives start times from boot time and clock ticks; two processes may round differently.
                    if (Math.Abs(ownerStart - expected) > TimeSpan.TicksPerSecond) { HostError(args[0], "owner start time differs: " + ownerStart + " vs " + expected); return 3; }
                    // No named mutex here (Mono's are process-local): the socket bind in HostEndpoint refuses a second host.
                    TerminalPlatform.PrepareShellEnvironment();
                    using (var server = new Server(args[0], args[3], args[4], args[5], args.Length == 6)) server.Run(owner);
#else
                    if (ownerStart != expected) return 3;
                    using (var mutex = new Mutex(false, "Local\\" + args[0]))
                    {
                        try { if (!mutex.WaitOne(0)) return 0; } catch (AbandonedMutexException) { }
                        TerminalPlatform.PrepareShellEnvironment();
                        try { using (var server = new Server(args[0], args[3], args[4], args[5], args.Length == 6)) server.Run(owner); }
                        finally { mutex.ReleaseMutex(); }
                    }
#endif
                }
                return 0;
            }
            catch (Exception ex) { HostError(args[0], ex.ToString()); return 1; }
        }

        // Why the host stopped before Unity could connect (TerminalPlatform.HostErrorFile; the Unity side shows it).
        private static void HostError(string pipeName, string text)
        {
            try
            {
                string path = TerminalPlatform.HostErrorFile(pipeName);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, text);
            }
            catch (Exception) { }
        }

        // The shell's arguments for its own interactive prompt (an empty command) or for running command and exiting.
        // Windows: PowerShell, whose prompt first runs TerminalHostProtocol.PromptSetup. Linux: a POSIX shell (bash,
        // zsh...); "-i" so a command sees the user's interactive setup (PATH additions in ~/.bashrc).
        private static string ShellArguments(string command)
        {
#if UNITYTERMINAL_LINUX
            return string.IsNullOrEmpty(command) ? "" : "-i -c " + TerminalPlatform.QuoteArgument(command);
#else
            return string.IsNullOrEmpty(command)
                ? "-NoLogo -NoExit -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(TerminalHostProtocol.PromptSetup))
                : "-NoLogo -Command " + TerminalPlatform.QuoteArgument(command);
#endif
        }

        // The Unity side's endpoint, one connection at a time, reachable only by the current user.
        // Windows: a named pipe whose access list holds only this user's account. Linux: a Unix domain socket at
        // TerminalPlatform.HostSocketPath, mode 0600 in a per-user folder.
        private sealed class HostEndpoint : IDisposable
        {
#if UNITYTERMINAL_LINUX
            private readonly System.Net.Sockets.Socket listener;
            private System.Net.Sockets.Socket client;
            private readonly string path;
            internal HostEndpoint(string name)
            {
                path = TerminalPlatform.HostSocketPath(name);
                // A folder another user owns or can write could have the socket replaced: refuse it (the host stops and
                // reports why).
                TerminalPlatform.CheckSocketFolder(path, true);
                if (File.Exists(path)) File.Delete(path); // a previous listener of this host (reconnects bind again)
                listener = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
                try
                {
                    listener.Bind(new UnixSocketEndPoint(path));
                    if (Native.chmod(TerminalPlatform.Utf8Z(path), 0x180) != 0) // 0600
                        throw new IOException("Cannot make the terminal socket private (chmod " + path + "): errno " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
                    listener.Listen(1);
                }
                catch { listener.Close(); throw; }
            }
            // The next connection from this user; connections from other users are closed unanswered.
            internal Stream WaitForConnection()
            {
                while (true)
                {
                    var accepted = listener.Accept();
                    uint peer;
                    try { peer = TerminalPlatform.PeerUser(accepted); }
                    catch (IOException) { accepted.Close(); continue; }
                    if (peer != Native.geteuid()) { accepted.Close(); continue; }
                    client = accepted;
                    return new System.Net.Sockets.NetworkStream(client, true);
                }
            }
            internal bool IsConnected { get { var current = client; return current != null && current.Connected; } }
            public void Dispose()
            {
                var current = client; if (current != null) current.Close();
                listener.Close();
                try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
            }
#else
            private readonly NamedPipeServerStream pipe;
            internal HostEndpoint(string name)
            {
                var security = new PipeSecurity();
                security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow));
                pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 65536, 65536, security);
            }
            internal Stream WaitForConnection() { pipe.WaitForConnection(); return pipe; }
            internal bool IsConnected { get { return pipe.IsConnected; } }
            public void Dispose() { pipe.Dispose(); }
#endif
        }

        private sealed class Server : IDisposable
        {
            private readonly object gate = new object();
            private readonly string pipeName, executable;
            private readonly TerminalBuffer buffer = new TerminalBuffer();
            private readonly AnsiParser stdout, stderr;
            private readonly int hostPid;
            private readonly long hostStart;
            private ShellSession primary;
            private IDisposable primaryLifetime;
            private IPseudoConsole interactive;
            private TerminalScreen screen;
            private HostEndpoint pipe;
            private Thread acceptThread;
            private Thread diagnosticsThread;
            // Progress marks read by the diagnostics thread without the gate.
            private long lastPumpTicks, lastFrameTicks;
            private Thread primaryWriter;
            private readonly object inputGate = new object();
            private readonly Queue<string> primaryInput = new Queue<string>();
            private int inputCharacters;
            private volatile bool stopping;
            private string appId = "", failure = "", appFailure = "", notice = "";
            private bool primaryExited, appExited;
            // Started for a shell prompt terminal: no primary shell by design (not a failure).
            private readonly bool noPrimary;
            private int primaryExitCode, appExitCode;
            private long acknowledged;
            private int encodedBufferVersion = -1, encodedScreenVersion = -1, encodedScreenEpoch, encodedScreenEnd = -2;
            private byte[] encodedBuffer, encodedScreen;
            // Diagnostics for Tools > Unity Terminal > Capture Diagnostics. Unity asks through a request file
            // (not a protocol command): an older host would treat an unknown command as a transport failure,
            // which ends the whole session. A host without this code simply ignores the file.
            private const int RawTailLimit = 65536, CommandLogLimit = 300;
            private readonly StringBuilder rawTail = new StringBuilder();
            private readonly Queue<string> commandLog = new Queue<string>();
            private long rawTotal;
            private string diagnosticsRequest;
            // The command being applied right now (read without the gate by the diagnostics writer).
            private volatile string applyingCommand;
            private long applyingSinceTicks;

            internal Server(string name, string file, string shell, string directory, bool startPrimary)
            {
                pipeName = name; executable = file;
                using (var process = Process.GetCurrentProcess()) { hostPid = process.Id; hostStart = process.StartTime.ToUniversalTime().Ticks; }
                diagnosticsRequest = Path.Combine(Path.Combine(Path.GetTempPath(), "UnityTerminal"), "diagnostics-" + hostPid + ".request");
                stdout = new AnsiParser(buffer); stderr = new AnsiParser(buffer, true);
                Message("[System] Starting " + shell + " session in:\n" + directory + "\n");
                noPrimary = !startPrimary;
                if (startPrimary)
                {
#if UNITYTERMINAL_LINUX
                    // The Classic Input Line's primary shell is PowerShell-only so far (Linux support comes with it).
                    failure = "The Classic Input Line is not available on Linux yet.";
#else
                    try { primary = ShellSession.StartExecutable(file, directory); primaryLifetime = TerminalPlatform.ProtectProcessLifetime(primary.ProcessId); }
                    catch (Exception ex) { failure = "Unable to start PowerShell: " + ex.Message; }
#endif
                }
                WorkingDirectory = directory;
            }
            private string WorkingDirectory;

            internal void Run(Process owner)
            {
                primaryWriter = new Thread(WritePrimary) { IsBackground = true, Name = "Terminal host primary input" };
                primaryWriter.Start();
                acceptThread = new Thread(Accept) { IsBackground = true, Name = "Terminal host transport" };
                acceptThread.Start();
                // Its own thread, so a request is still answered while the main loop or Apply holds the gate.
                diagnosticsThread = new Thread(WatchDiagnostics) { IsBackground = true, Name = "Terminal host diagnostics" };
                diagnosticsThread.Start();
                var check = Stopwatch.StartNew();
                while (!stopping)
                {
                    if (check.ElapsedMilliseconds >= 500) { if (owner.HasExited) break; check.Restart(); }
                    lock (gate) Pump();
                    Interlocked.Exchange(ref lastPumpTicks, DateTime.UtcNow.Ticks);
                    Thread.Sleep(10);
                }
            }
            private void Pump()
            {
                if (primary != null)
                {
                    ShellSession.OutputChunk chunk;
                    int characters = 0;
                    while (characters < 65536 && primary.TryDequeue(out chunk))
                    { (chunk.IsError ? stderr : stdout).Feed(chunk.Text); characters += chunk.Text.Length; }
                    WorkingDirectory = WorkingDirectoryForApp;
                    int code;
                    if (!primaryExited && primary.TryGetExitCode(out code)) { primaryExited = true; primaryExitCode = code; }
                }
                if (interactive != null)
                {
                    string text; int characters = 0;
                    while (characters < 65536 && interactive.TryDequeue(out text)) { RecordRaw(text); screen.Feed(text); characters += text.Length; }
                    int code;
                    if (interactive.TryGetExitCode(out code))
                    {
                        appExitCode = code; appExited = true; interactive.Dispose(); interactive = null;
                    }
                    else if (interactive.Failure != null)
                    {
                        appFailure = interactive.Failure; appExited = true; appExitCode = 1; interactive.Dispose(); interactive = null;
                    }
                }
            }
            private void Accept()
            {
                while (!stopping)
                {
                    try
                    {
                        using (var endpoint = new HostEndpoint(pipeName))
                        {
                            pipe = endpoint;
                            Stream connected = endpoint.WaitForConnection();
                            while (!stopping && endpoint.IsConnected)
                            {
                                int knownBuffer, knownScreen, knownEpoch, knownEnd; string knownApp;
                                List<HostCommand> commands;
                                using (var reader = TerminalHostProtocol.ReadFrame(connected))
                                    commands = TerminalHostProtocol.ReadCommands(reader, out knownBuffer, out knownScreen, out knownApp, out knownEpoch, out knownEnd);
                                HostState state;
                                bool shutdown;
                                lock (gate)
                                {
                                    shutdown = false;
                                    foreach (HostCommand command in commands)
                                    {
                                        if (command.Sequence <= acknowledged) continue;
                                        Interlocked.Exchange(ref applyingSinceTicks, DateTime.UtcNow.Ticks);
                                        applyingCommand = command.Kind + " seq=" + command.Sequence;
                                        try { Apply(command); }
                                        finally { applyingCommand = null; }
                                        acknowledged = command.Sequence;
                                        if (command.Kind == HostCommandKind.Shutdown) shutdown = true;
                                    }
                                    Pump();
                                    state = Snapshot(knownBuffer, knownScreen, knownApp, knownEpoch, knownEnd);
                                }
                                TerminalHostProtocol.WriteFrame(connected, writer => TerminalHostProtocol.WriteState(writer, state));
                                Interlocked.Exchange(ref lastFrameTicks, DateTime.UtcNow.Ticks);
                                if (shutdown) stopping = true;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        if (!(ex is IOException) && !(ex is ObjectDisposedException) && !(ex is InvalidOperationException))
                            lock (gate) failure = "Terminal transport: " + ex.Message;
                    }
                    finally { pipe = null; }
                }
            }
            private void Apply(HostCommand command)
            {
                string error;
                notice = "";
                LogCommand(command);
                switch (command.Kind)
                {
                    case HostCommandKind.PrimaryInput:
                        lock (inputGate)
                        {
                            if (inputCharacters + command.Text.Length > 262144) Message("\n[System Error] Terminal input is full.\n");
                            else { primaryInput.Enqueue(command.Text); inputCharacters += command.Text.Length; Monitor.PulseAll(inputGate); }
                        }
                        break;
                    case HostCommandKind.StartInteractive:
                        if (interactive != null) { interactive.Dispose(); interactive = null; }
                        appId = command.Id; appExited = false; appExitCode = 0; appFailure = "";
                        encodedScreenVersion = -1; encodedScreen = null;
                        try
                        {
                            screen = new TerminalScreen(command.Columns, command.Rows);
                            // An empty command is the shell's own interactive prompt (PSReadLine, profile), as in an
                            // external terminal; otherwise the shell runs the command and exits with it.
                            string arguments = ShellArguments(command.Text);
                            interactive = TerminalPlatform.StartPseudoConsole(executable, arguments, WorkingDirectoryForApp, command.Columns, command.Rows);
                            screen.Reply = reply => { string ignored; if (interactive != null) interactive.TrySend(reply, out ignored); };
                        }
                        catch (Exception ex) { appFailure = ex.Message; appExited = true; appExitCode = 1; }
                        break;
                    case HostCommandKind.InteractiveInput:
                        if (command.Id == appId && interactive != null && !interactive.TrySend(command.Text, out error)) notice = error;
                        break;
                    case HostCommandKind.Resize:
                        if (command.Id == appId && interactive != null)
                        {
                            try { interactive.Resize(command.Columns, command.Rows); screen.Resize(command.Columns, command.Rows); }
                            catch (Exception ex) { notice = "Resize: " + ex.Message; }
                        }
                        break;
                    case HostCommandKind.StopInteractive:
                        if (command.Id == appId && interactive != null) { interactive.Dispose(); interactive = null; appExited = true; }
                        break;
                    case HostCommandKind.ClearPrimary: buffer.Clear(); break;
                    case HostCommandKind.SystemMessage: Message(command.Text); break;
                    case HostCommandKind.Shutdown: break;
                    default: throw new InvalidDataException("Unknown terminal command.");
                }
            }
            // Updated from the live PowerShell prompt; command arguments remain untouched.
            private string WorkingDirectoryForApp
            {
                get
                {
                    string prompt = buffer.GetLastLineText().Trim();
                    int start = prompt.StartsWith("PS ", StringComparison.Ordinal) ? 3 : 0;
                    int end = prompt.LastIndexOf('>');
                    if (end > start)
                    {
                        string directory = prompt.Substring(start, end - start).Trim();
                        if (Directory.Exists(directory)) return directory;
                    }
                    return WorkingDirectory;
                }
            }
            private HostState Snapshot(int knownBuffer, int knownScreen, string knownApp, int knownEpoch, int knownEnd)
            {
                var state = new HostState { HostPid = hostPid, HostStartTicks = hostStart, PrimaryPid = primary == null ? 0 : primary.ProcessId,
                    InteractivePid = interactive == null ? 0 : interactive.ProcessId, Acknowledged = acknowledged,
                    BufferVersion = buffer.Version, ScreenVersion = screen == null ? -1 : screen.Version,
                    PrimaryExited = primaryExited, PrimaryExitCode = primaryExitCode, InteractiveActive = interactive != null,
                    InteractiveExited = appExited, InteractiveExitCode = appExitCode, InteractiveId = appId, Failure = failure, InteractiveFailure = appFailure, Notice = notice };
                if (knownBuffer != buffer.Version)
                {
                    if (encodedBufferVersion != buffer.Version) { encodedBuffer = TerminalHostProtocol.Encode(buffer.WriteDisplayState); encodedBufferVersion = buffer.Version; }
                    state.Buffer = encodedBuffer;
                }
                if (screen != null && (knownApp != appId || knownScreen != screen.Version))
                {
                    // Only history lines the client lacks are sent; another app's screen starts the client from nothing.
                    if (knownApp != appId && knownEnd != TerminalHostProtocol.LegacyClient) knownEnd = -1;
                    if (encodedScreenVersion != screen.Version || encodedScreenEpoch != knownEpoch || encodedScreenEnd != knownEnd)
                    {
                        int epoch = knownEpoch, end = knownEnd;
                        // An editor before history deltas (the package went back while this host kept running)
                        // reads only the earlier format.
                        if (end == TerminalHostProtocol.LegacyClient) encodedScreen = TerminalHostProtocol.Encode(screen.WriteLegacyDisplayState);
                        else encodedScreen = TerminalHostProtocol.Encode(writer => screen.WriteDisplayState(writer, epoch, end));
                        encodedScreenVersion = screen.Version; encodedScreenEpoch = knownEpoch; encodedScreenEnd = knownEnd;
                    }
                    state.Screen = encodedScreen;
                    state.ScreenHistoryEpoch = screen.HistoryEpoch; state.ScreenHistoryEnd = screen.HistoryEnd;
                }
                return state;
            }
            private void Message(string message) { buffer.Append(message, new TerminalStyle { Color = "#808080", Italic = true }); }

            // Called with gate held (Pump).
            private void RecordRaw(string text)
            {
                rawTail.Append(text);
                rawTotal += text.Length;
                if (rawTail.Length > RawTailLimit) rawTail.Remove(0, rawTail.Length - RawTailLimit);
            }

            // Called with gate held (Apply). Input text is kept short; it shows which keys reached the host.
            private void LogCommand(HostCommand command)
            {
                string text = command.Text ?? "";
                string preview = text.Length > 48 ? text.Substring(0, 48) + "..." : text;
                commandLog.Enqueue(DateTime.Now.ToString("HH:mm:ss.fff") + " seq=" + command.Sequence + " " + command.Kind +
                    " id=" + (command.Id ?? "") + " size=" + command.Columns + "x" + command.Rows + " chars=" + text.Length + " text=[" + Escape(preview) + "]");
                while (commandLog.Count > CommandLogLimit) commandLog.Dequeue();
            }

            private static string Escape(string text)
            {
                var escaped = new StringBuilder(text.Length + 16);
                foreach (char c in text)
                {
                    if (c == '\x1b') escaped.Append("\\e");
                    else if (c == '\n') escaped.Append("\\n\n");
                    else if (c == '\r') escaped.Append("\\r");
                    else if (c < ' ' || c == '\x7f') escaped.Append("\\x").Append(((int)c).ToString("x2"));
                    else escaped.Append(c);
                }
                return escaped.ToString();
            }

            // Diagnostics thread: Unity writes the target path into diagnostics-<host pid>.request.
            private void WatchDiagnostics()
            {
                while (!stopping)
                {
                    Thread.Sleep(250);
                    try { WriteDiagnosticsIfRequested(); }
                    catch (Exception) { } // Diagnostics must never take the host down.
                }
            }

            private void WriteDiagnosticsIfRequested()
            {
                if (!File.Exists(diagnosticsRequest)) return;
                string target;
                try { target = File.ReadAllText(diagnosticsRequest).Trim(); File.Delete(diagnosticsRequest); }
                catch (IOException) { return; }
                catch (UnauthorizedAccessException) { return; }
                if (target.Length == 0) return;
                var text = new StringBuilder();
                long now = DateTime.UtcNow.Ticks;
                // First what can be read without the gate, so it is reported even when the gate is stuck.
                string busy = applyingCommand;
                text.AppendLine("host pid=" + hostPid + " pipe=" + pipeName + " shell=" + executable);
                text.AppendLine("applying=" + (busy == null ? "none" : "[" + busy + "] for " +
                    ((now - Interlocked.Read(ref applyingSinceTicks)) / TimeSpan.TicksPerMillisecond) + " ms") +
                    " mainLoopLastPump=" + Ago(Interlocked.Read(ref lastPumpTicks), now) + " lastFrameToUnity=" + Ago(Interlocked.Read(ref lastFrameTicks), now));
                HostEndpoint currentPipe = pipe;
                bool clientConnected = false;
                try { clientConnected = currentPipe != null && currentPipe.IsConnected; }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
                text.AppendLine("unity pipe object=" + (currentPipe != null) + " clientConnected=" + clientConnected);
                IPseudoConsole app = interactive;
                if (app != null) text.AppendLine(app.DescribeProgress());
                // Do not wait forever: a host stuck while applying a command or pumping holds the gate,
                // and that is itself the finding to report.
                if (!Monitor.TryEnter(gate, 2000))
                {
                    text.AppendLine("the host lock has been busy for over 2000 ms (stuck in Apply or Pump); the state below is unavailable.");
                    WriteDiagnosticsFile(target, text);
                    return;
                }
                try
                {
                    text.AppendLine("primary pid=" + (primary == null ? 0 : primary.ProcessId) + (noPrimary ? " (none: shell prompt terminal)" : "") +
                        " exited=" + primaryExited + " code=" + primaryExitCode + " failure=[" + failure + "]");
                    text.AppendLine("interactive id=" + appId + " active=" + (interactive != null) + " pid=" + (interactive == null ? 0 : interactive.ProcessId) +
                        " exited=" + appExited + " code=" + appExitCode + " failure=[" + appFailure + "] notice=[" + notice + "]" +
                        (interactive == null ? "" : " conptyFailure=[" + (interactive.Failure ?? "") + "]"));
                    if (screen != null)
                        text.AppendLine("screen " + screen.Columns + "x" + screen.Rows + " version=" + screen.Version + " alternate=" + screen.Alternate +
                            " cursor=" + screen.CursorX + "," + screen.CursorY + " visible=" + screen.CursorVisible + " appCursor=" + screen.ApplicationCursor);
                    text.AppendLine("acknowledged=" + acknowledged);
                    lock (inputGate) text.AppendLine("primary input queued=" + primaryInput.Count + " chars=" + inputCharacters);
                    text.AppendLine("--- recent commands from Unity (oldest first, up to " + CommandLogLimit + ") ---");
                    foreach (string entry in commandLog) text.AppendLine(entry);
                    text.AppendLine("--- recent interactive app output: last " + rawTail.Length + " of " + rawTotal + " chars (\\e = ESC) ---");
                    text.AppendLine(Escape(rawTail.ToString()));
                }
                finally { Monitor.Exit(gate); }
                WriteDiagnosticsFile(target, text);
            }

            // Written to a temporary name and closed before the final name appears, so Unity can treat
            // the final file's existence as "complete".
            private static void WriteDiagnosticsFile(string target, StringBuilder text)
            {
                string partial = target + ".partial";
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    File.WriteAllText(partial, text.ToString(), new UTF8Encoding(false));
                    if (File.Exists(target)) File.Delete(target);
                    File.Move(partial, target);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            private static string Ago(long ticks, long now)
            {
                return ticks == 0 ? "never" : ((now - ticks) / TimeSpan.TicksPerMillisecond) + "ms ago";
            }
            private void WritePrimary()
            {
                while (!stopping)
                {
                    string text;
                    lock (inputGate)
                    {
                        while (!stopping && primaryInput.Count == 0) Monitor.Wait(inputGate);
                        if (stopping) return;
                        text = primaryInput.Dequeue(); inputCharacters -= text.Length;
                    }
                    string error;
                    if (primary == null && noPrimary)
                        lock (gate) Message("\n[System Error] This terminal runs the shell prompt and has no input-line shell. Use Restart.\n");
                    else if (primary == null || !primary.TrySend(text, out error))
                        lock (gate) Message("\n[System Error] PowerShell input is unavailable.\n");
                }
            }
            public void Dispose()
            {
                stopping = true;
                lock (inputGate) Monitor.PulseAll(inputGate);
                var connected = pipe; if (connected != null) connected.Dispose();
                lock (gate)
                {
                    if (interactive != null) { interactive.Dispose(); interactive = null; }
                    if (primary != null) { primary.Dispose(); primary = null; }
                    if (primaryLifetime != null) { primaryLifetime.Dispose(); primaryLifetime = null; }
                }
                if (acceptThread != null) acceptThread.Join(500);
                if (primaryWriter != null) primaryWriter.Join(500);
            }
        }
    }
}
