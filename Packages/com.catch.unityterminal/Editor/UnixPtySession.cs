// Host-shared source on Linux: Host~/Build-Host.sh compiles this file into the Linux host. Unity compiles it too
// (empty outside Linux). Kept C# 5 like the other shared files.
#if UNITY_EDITOR_LINUX || UNITYTERMINAL_LINUX
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace UnityTerminal
{
    // A program on a Linux pseudo terminal (the Linux counterpart of ConPtySession).
    //
    // Start: posix_openpt + grantpt + unlockpt make the master; posix_spawnp starts the program in a new session
    // (POSIX_SPAWN_SETSID) and its file actions open the slave as fd 0 after setsid, which makes the slave the new
    // session's controlling terminal (job control, Ctrl+C/Ctrl+Z, SIGWINCH), then duplicate it to fds 1 and 2.
    // Signal dispositions and the mask are reset to defaults so the shell does not inherit the host's.
    //
    // End (Dispose): every process of the session (same session ID; nohup and disown included, only processes that
    // made their own session stay) gets SIGHUP, then SIGTERM, then SIGKILL, on a background thread; then the master
    // closes and the child is reaped.
    //
    // Not run on Linux yet (written on Windows). Every failure names the step and errno.
    internal sealed class UnixPtySession : IPseudoConsole
    {
        private readonly object outputLock = new object(), inputLock = new object();
        private readonly Queue<string> output = new Queue<string>();
        private readonly Queue<string> input = new Queue<string>();
        private int master = -1;
        private Thread readerThread, writerThread, closeThread;
        private volatile bool stopping, outputFinished;
        private bool disposed, exited;
        private int exitCode;
        private long exitTicks;
        private int columns, rows;
        private long outputReads, outputCharacters, inputWrites, lastReadTicks;
        public string Failure { get; private set; }
        public int ProcessId { get; private set; }

        private const int OutputQueueLimit = 1024;

        internal static UnixPtySession Start(string executable, string[] arguments, string directory, int columns, int rows)
        {
            var session = new UnixPtySession();
            try { session.Open(executable, arguments, directory, columns, rows); }
            catch { session.Dispose(); throw; }
            return session;
        }

        private void Open(string executable, string[] arguments, string directory, int columns, int rows)
        {
            this.columns = Math.Max(1, columns); this.rows = Math.Max(1, rows);
            master = Native.posix_openpt(Native.O_RDWR | Native.O_NOCTTY | Native.O_CLOEXEC);
            Check(master >= 0, "posix_openpt");
            Check(Native.grantpt(master) == 0, "grantpt");
            Check(Native.unlockpt(master) == 0, "unlockpt");
            var name = new byte[256];
            Check(Native.ptsname_r(master, name, (UIntPtr)name.Length) == 0, "ptsname_r");
            int length = Array.IndexOf(name, (byte)0);
            string slave = Encoding.UTF8.GetString(name, 0, length < 0 ? name.Length : length);
            SetSize();

            IntPtr actions = Marshal.AllocHGlobal(1024), attributes = Marshal.AllocHGlobal(1024);
            IntPtr defaults = Marshal.AllocHGlobal(256), mask = Marshal.AllocHGlobal(256);
            var strings = new List<IntPtr>();
            bool actionsReady = false, attributesReady = false;
            try
            {
                Check(Native.posix_spawn_file_actions_init(actions) == 0, "posix_spawn_file_actions_init", true);
                actionsReady = true;
                // Opened in the child after setsid (no O_NOCTTY): becomes the controlling terminal.
                Check(Native.posix_spawn_file_actions_addopen(actions, 0, Utf8(slave), Native.O_RDWR, 0) == 0, "posix_spawn_file_actions_addopen", true);
                Check(Native.posix_spawn_file_actions_adddup2(actions, 0, 1) == 0, "posix_spawn_file_actions_adddup2(1)", true);
                Check(Native.posix_spawn_file_actions_adddup2(actions, 0, 2) == 0, "posix_spawn_file_actions_adddup2(2)", true);
                // glibc 2.34+: close every other inherited descriptor (the host's socket, files). Older glibc: skipped.
                try { Native.posix_spawn_file_actions_addclosefrom_np(actions, 3); } catch (EntryPointNotFoundException) { }
                // glibc 2.29+: start in directory. Older glibc: the host's own folder (the project).
                if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                    try { Native.posix_spawn_file_actions_addchdir_np(actions, Utf8(directory)); } catch (EntryPointNotFoundException) { }

                Check(Native.posix_spawnattr_init(attributes) == 0, "posix_spawnattr_init", true);
                attributesReady = true;
                Check(Native.sigemptyset(defaults) == 0 && Native.sigemptyset(mask) == 0, "sigemptyset");
                foreach (int signal in new[] { Native.SIGHUP, Native.SIGINT, Native.SIGQUIT, Native.SIGPIPE, Native.SIGTERM, Native.SIGCHLD,
                    Native.SIGTSTP, Native.SIGTTIN, Native.SIGTTOU, Native.SIGWINCH })
                    Native.sigaddset(defaults, signal);
                Check(Native.posix_spawnattr_setsigdefault(attributes, defaults) == 0, "posix_spawnattr_setsigdefault", true);
                Check(Native.posix_spawnattr_setsigmask(attributes, mask) == 0, "posix_spawnattr_setsigmask", true);
                Check(Native.posix_spawnattr_setflags(attributes, (short)(Native.POSIX_SPAWN_SETSID | Native.POSIX_SPAWN_SETSIGDEF | Native.POSIX_SPAWN_SETSIGMASK)) == 0,
                    "posix_spawnattr_setflags", true);

                var argv = new List<IntPtr>();
                argv.Add(Track(strings, executable));
                foreach (string argument in arguments) argv.Add(Track(strings, argument));
                argv.Add(IntPtr.Zero);
                var envp = new List<IntPtr>();
                foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
                    envp.Add(Track(strings, entry.Key + "=" + entry.Value));
                envp.Add(IntPtr.Zero);
                int pid;
                int error = Native.posix_spawnp(out pid, Utf8(executable), actions, attributes, argv.ToArray(), envp.ToArray());
                if (error != 0) throw new IOException("posix_spawnp " + executable + " failed: errno " + error);
                ProcessId = pid;
            }
            finally
            {
                if (actionsReady) Native.posix_spawn_file_actions_destroy(actions);
                if (attributesReady) Native.posix_spawnattr_destroy(attributes);
                Marshal.FreeHGlobal(actions); Marshal.FreeHGlobal(attributes); Marshal.FreeHGlobal(defaults); Marshal.FreeHGlobal(mask);
                foreach (IntPtr text in strings) Marshal.FreeHGlobal(text);
            }
            readerThread = new Thread(ReadOutput) { IsBackground = true, Name = "Unity Terminal PTY reader" };
            writerThread = new Thread(WriteInput) { IsBackground = true, Name = "Unity Terminal PTY writer" };
            readerThread.Start(); writerThread.Start();
        }

        private void ReadOutput()
        {
            var buffer = new byte[16384];
            var chars = new char[buffer.Length + 4];
            Decoder decoder = new UTF8Encoding(false).GetDecoder();
            try
            {
                while (!stopping)
                {
                    long count = (long)Native.read(master, buffer, (UIntPtr)buffer.Length);
                    if (count < 0)
                    {
                        int errno = Marshal.GetLastWin32Error();
                        if (errno == Native.EINTR) continue;
                        break; // EIO: every slave descriptor closed (the program and its children ended)
                    }
                    if (count == 0) break;
                    int length = decoder.GetChars(buffer, 0, (int)count, chars, 0, false);
                    Interlocked.Increment(ref outputReads); Interlocked.Add(ref outputCharacters, length);
                    Interlocked.Exchange(ref lastReadTicks, DateTime.UtcNow.Ticks);
                    if (length == 0) continue;
                    string text = new string(chars, 0, length);
                    lock (outputLock)
                    {
                        while (output.Count >= OutputQueueLimit && !stopping) Monitor.Wait(outputLock, 100);
                        output.Enqueue(text);
                    }
                }
            }
            catch (Exception ex) { if (!stopping) Failure = "PTY read: " + ex.Message; }
            finally { outputFinished = true; }
        }

        private void WriteInput()
        {
            try
            {
                while (true)
                {
                    string text;
                    lock (inputLock)
                    {
                        while (input.Count == 0 && !stopping) Monitor.Wait(inputLock);
                        if (stopping) return;
                        text = input.Dequeue();
                    }
                    byte[] bytes = Encoding.UTF8.GetBytes(text);
                    int offset = 0;
                    while (offset < bytes.Length && !stopping)
                    {
                        var chunk = new byte[bytes.Length - offset];
                        Array.Copy(bytes, offset, chunk, 0, chunk.Length);
                        long written = (long)Native.write(master, chunk, (UIntPtr)chunk.Length);
                        if (written < 0)
                        {
                            int errno = Marshal.GetLastWin32Error();
                            if (errno == Native.EINTR || errno == Native.EAGAIN) { Thread.Sleep(5); continue; }
                            throw new IOException("write failed: errno " + errno);
                        }
                        offset += (int)written;
                    }
                    Interlocked.Increment(ref inputWrites);
                }
            }
            catch (Exception ex) { if (!stopping) Failure = "PTY write: " + ex.Message; }
        }

        public bool TrySend(string text, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(text)) return true;
            lock (inputLock)
            {
                if (stopping || disposed) { error = "The terminal program has ended."; return false; }
                if (input.Count >= 4096) { error = "Input is full. Try a smaller paste."; return false; }
                input.Enqueue(text);
                Monitor.PulseAll(inputLock);
            }
            return true;
        }

        public bool TryDequeue(out string text)
        {
            lock (outputLock)
            {
                if (output.Count == 0) { text = null; return false; }
                text = output.Dequeue();
                Monitor.PulseAll(outputLock);
                return true;
            }
        }

        public void Resize(int width, int height)
        {
            columns = Math.Max(1, width); rows = Math.Max(1, height);
            if (master >= 0) SetSize(); // the kernel sends SIGWINCH to the foreground process group
        }

        private void SetSize()
        {
            var size = new Native.WinSize { Rows = (ushort)rows, Columns = (ushort)columns };
            Check(Native.ioctl(master, Native.TIOCSWINSZ, ref size) == 0, "ioctl(TIOCSWINSZ)");
        }

        // Exited once the program ended and its output was read to the end (or a second passed: a background child
        // may keep the terminal open after the program itself ended).
        public bool TryGetExitCode(out int code)
        {
            code = 0;
            if (ProcessId <= 0) return false;
            if (!exited)
            {
                int status;
                int result = Native.waitpid(ProcessId, out status, Native.WNOHANG);
                if (result == ProcessId)
                {
                    exited = true; exitTicks = DateTime.UtcNow.Ticks;
                    exitCode = (status & 0x7f) == 0 ? (status >> 8) & 0xff : 128 + (status & 0x7f);
                }
                else if (result < 0 && Marshal.GetLastWin32Error() == Native.ECHILD) { exited = true; exitTicks = DateTime.UtcNow.Ticks; exitCode = 0; }
            }
            if (!exited) return false;
            bool drained;
            lock (outputLock) drained = output.Count == 0;
            if (!drained) return false;
            if (!outputFinished && DateTime.UtcNow.Ticks - exitTicks < TimeSpan.TicksPerSecond) return false;
            code = exitCode;
            return true;
        }

        public string DescribeProgress()
        {
            long read = Interlocked.Read(ref lastReadTicks);
            int queued; lock (inputLock) queued = input.Count;
            return "unixpty master=" + master + " pid=" + ProcessId + " size=" + columns + "x" + rows + " input queued=" + queued +
                " writes=" + Interlocked.Read(ref inputWrites) + " failure=[" + (Failure ?? "") + "] | output reads=" + Interlocked.Read(ref outputReads) +
                " chars=" + Interlocked.Read(ref outputCharacters) + " lastRead=" + (read == 0 ? "never" : ((DateTime.UtcNow.Ticks - read) / TimeSpan.TicksPerMillisecond) + "ms ago") +
                " outputFinished=" + outputFinished + " exited=" + exited + " stopping=" + stopping;
        }

        public void Dispose()
        {
            lock (inputLock)
            {
                if (disposed) return;
                disposed = true; stopping = true;
                Monitor.PulseAll(inputLock);
            }
            lock (outputLock) Monitor.PulseAll(outputLock);
            int pid = ProcessId, fd = master;
            // Ending the session can take a second (SIGHUP, then SIGTERM, then SIGKILL); never block the host's gate.
            closeThread = new Thread(() =>
            {
                try { if (pid > 0) LinuxProcesses.EndSession(pid); }
                catch (Exception) { }
                if (fd >= 0) Native.close(fd); // also wakes the reader
                if (pid > 0 && !exited) { int status; Native.waitpid(pid, out status, 0); }
            }) { IsBackground = false, Name = "Unity Terminal PTY close" }; // foreground: a host that exits right after
            // closing (tab closed, Unity quit) still finishes ending the session first (at most about a second)
            closeThread.Start();
        }

        private static IntPtr Track(List<IntPtr> strings, string value)
        {
            byte[] bytes = Utf8(value);
            IntPtr pointer = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, pointer, bytes.Length);
            strings.Add(pointer);
            return pointer;
        }

        private static byte[] Utf8(string value)
        {
            byte[] text = Encoding.UTF8.GetBytes(value ?? "");
            var bytes = new byte[text.Length + 1];
            Array.Copy(text, bytes, text.Length);
            return bytes;
        }

        // returnsError: posix_spawn* functions return the error number instead of setting errno.
        private static void Check(bool ok, string step, bool returnsError = false)
        {
            if (!ok) throw new IOException(step + " failed" + (returnsError ? "" : ": errno " + Marshal.GetLastWin32Error()));
        }
    }

    // Processes by /proc, for ending a terminal's processes on Linux.
    internal static class LinuxProcesses
    {
        // (pid, parent pid, session id) of every process, read from /proc/<pid>/stat.
        internal static List<int[]> List()
        {
            var result = new List<int[]>();
            string[] entries;
            try { entries = Directory.GetDirectories("/proc"); } catch (Exception) { return result; }
            foreach (string entry in entries)
            {
                int pid;
                if (!int.TryParse(Path.GetFileName(entry), out pid)) continue;
                try
                {
                    string stat = File.ReadAllText(Path.Combine(entry, "stat"));
                    // "pid (comm) state ppid pgrp session ..."; comm may hold spaces and parentheses.
                    string[] fields = stat.Substring(stat.LastIndexOf(')') + 2).Split(' ');
                    result.Add(new[] { pid, int.Parse(fields[1]), int.Parse(fields[3]) });
                }
                catch (Exception) { /* the process ended while listing */ }
            }
            return result;
        }

        // When pid started (/proc/<pid>/stat field 22, clock ticks since boot), or -1 when there is no such process.
        // Telling a process from a later one that reused its pid.
        internal static long StartTime(int pid)
        {
            if (pid <= 0) return -1;
            try
            {
                string stat = File.ReadAllText("/proc/" + pid + "/stat");
                string[] fields = stat.Substring(stat.LastIndexOf(')') + 2).Split(' ');
                return long.Parse(fields[19]); // field 22 counted from pid; fields[0] here is field 3 (state)
            }
            catch (Exception) { return -1; }
        }

        // Ends every process in session sessionId (the terminal's shell is the session leader, so its pid is the
        // session ID): SIGHUP (what closing a terminal sends), SIGTERM after 300 ms, SIGKILL after another 700 ms.
        internal static void EndSession(int sessionId)
        {
            int[] signals = { Native.SIGHUP, Native.SIGTERM, Native.SIGKILL };
            int[] waits = { 300, 700, 0 };
            for (int i = 0; i < signals.Length; i++)
            {
                bool any = false;
                foreach (int[] process in List())
                    if (process[2] == sessionId) { any = true; Native.kill(process[0], signals[i]); if (signals[i] != Native.SIGKILL) Native.kill(process[0], Native.SIGCONT); }
                if (!any) return;
                if (waits[i] > 0) Thread.Sleep(waits[i]);
            }
        }

        // Ends pid, its descendants and the sessions they lead (a terminal host and its shells) with SIGKILL.
        internal static void KillTree(int pid)
        {
            List<int[]> processes = List();
            var targets = new HashSet<int> { pid };
            bool grew = true;
            while (grew)
            {
                grew = false;
                foreach (int[] process in processes)
                    if (!targets.Contains(process[0]) && (targets.Contains(process[1]) || (process[2] != 0 && process[2] != process[0] && targets.Contains(process[2]))))
                    { targets.Add(process[0]); grew = true; }
            }
            foreach (int target in targets) Native.kill(target, Native.SIGKILL);
        }
    }

    // libc (glibc, x86_64) entry points and constants used by the Linux terminal.
    internal static class Native
    {
        internal const int O_RDWR = 2, O_NOCTTY = 0x100, O_CLOEXEC = 0x80000;
        internal const int SIGHUP = 1, SIGINT = 2, SIGQUIT = 3, SIGKILL = 9, SIGPIPE = 13, SIGTERM = 15, SIGCHLD = 17, SIGCONT = 18,
            SIGTSTP = 20, SIGTTIN = 21, SIGTTOU = 22, SIGWINCH = 28;
        internal const int POSIX_SPAWN_SETSIGDEF = 0x04, POSIX_SPAWN_SETSIGMASK = 0x08, POSIX_SPAWN_SETSID = 0x80;
        internal const int WNOHANG = 1, EINTR = 4, EAGAIN = 11, ECHILD = 10, EEXIST = 17;
        internal const int SOL_SOCKET = 1, SO_PEERCRED = 17;
        internal const uint S_IFMT = 0xF000, S_IFDIR = 0x4000;
        internal const ulong TIOCSWINSZ = 0x5414;

        [StructLayout(LayoutKind.Sequential)]
        internal struct WinSize { public ushort Rows, Columns, XPixels, YPixels; }

        // The glibc soname: found by Mono and by .NET (a bare "libc" can resolve to the libc.so linker script and fail).
        private const string Libc = "libc.so.6";
        [DllImport(Libc, SetLastError = true)] internal static extern int posix_openpt(int flags);
        [DllImport(Libc, SetLastError = true)] internal static extern int grantpt(int fd);
        [DllImport(Libc, SetLastError = true)] internal static extern int unlockpt(int fd);
        [DllImport(Libc, SetLastError = true)] internal static extern int ptsname_r(int fd, byte[] buffer, UIntPtr length);
        [DllImport(Libc, SetLastError = true)] internal static extern int ioctl(int fd, ulong request, ref WinSize size);
        [DllImport(Libc, SetLastError = true)] internal static extern IntPtr read(int fd, byte[] buffer, UIntPtr count);
        [DllImport(Libc, SetLastError = true)] internal static extern IntPtr write(int fd, byte[] buffer, UIntPtr count);
        [DllImport(Libc, SetLastError = true)] internal static extern int close(int fd);
        [DllImport(Libc, SetLastError = true)] internal static extern int waitpid(int pid, out int status, int options);
        [DllImport(Libc, SetLastError = true)] internal static extern int kill(int pid, int signal);
        [DllImport(Libc, SetLastError = true)] internal static extern int chmod(byte[] path, uint mode);
        [DllImport(Libc, SetLastError = true)] internal static extern int mkdir(byte[] path, uint mode);
        [DllImport(Libc)] internal static extern uint geteuid();
        [DllImport(Libc, SetLastError = true)] internal static extern int getsockopt(int fd, int level, int option, byte[] value, ref uint length);
        // glibc 2.33+ exports lstat itself (Ubuntu 22.04 has 2.35). struct stat (x86_64) is 144 bytes; st_mode at 24, st_uid at 28.
        [DllImport(Libc, SetLastError = true, EntryPoint = "lstat")] private static extern int lstat(byte[] path, byte[] stat);
        internal static bool TryLstat(string path, out uint mode, out uint owner)
        {
            var stat = new byte[256];
            mode = owner = 0;
            if (lstat(Encoding.UTF8.GetBytes(path + "\0"), stat) != 0) return false;
            mode = BitConverter.ToUInt32(stat, 24); owner = BitConverter.ToUInt32(stat, 28);
            return true;
        }
        [DllImport(Libc)] internal static extern int sigemptyset(IntPtr set);
        [DllImport(Libc)] internal static extern int sigaddset(IntPtr set, int signal);
        [DllImport(Libc)] internal static extern int posix_spawn_file_actions_init(IntPtr actions);
        [DllImport(Libc)] internal static extern int posix_spawn_file_actions_destroy(IntPtr actions);
        [DllImport(Libc)] internal static extern int posix_spawn_file_actions_addopen(IntPtr actions, int fd, byte[] path, int flags, uint mode);
        [DllImport(Libc)] internal static extern int posix_spawn_file_actions_adddup2(IntPtr actions, int fd, int newFd);
        [DllImport(Libc)] internal static extern int posix_spawn_file_actions_addclosefrom_np(IntPtr actions, int fromFd);
        [DllImport(Libc)] internal static extern int posix_spawn_file_actions_addchdir_np(IntPtr actions, byte[] path);
        [DllImport(Libc)] internal static extern int posix_spawnattr_init(IntPtr attributes);
        [DllImport(Libc)] internal static extern int posix_spawnattr_destroy(IntPtr attributes);
        [DllImport(Libc)] internal static extern int posix_spawnattr_setflags(IntPtr attributes, short flags);
        [DllImport(Libc)] internal static extern int posix_spawnattr_setsigdefault(IntPtr attributes, IntPtr signals);
        [DllImport(Libc)] internal static extern int posix_spawnattr_setsigmask(IntPtr attributes, IntPtr signals);
        [DllImport(Libc)] internal static extern int posix_spawnp(out int pid, byte[] file, IntPtr actions, IntPtr attributes, IntPtr[] argv, IntPtr[] envp);
    }
}
#endif
