// Host-shared source: Host~/Build-Host.ps1 also compiles this file with Windows PowerShell 5.1 Add-Type (C# 5).
// Keep it C# 5 compatible (no string interpolation, ?., nameof, expression-bodied members, etc.). See README "호스트 빌드 제약".
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace UnityTerminal
{
    // Where the operating systems part. The rest of the terminal (screen, UI, protocol) is shared and goes through
    // these members instead of a platform's own classes.
    //
    // Compile conditions (one repository, one package; a platform's code is not compiled on the other):
    //   Windows-only code:  #if UNITY_EDITOR_WIN || (!UNITY_EDITOR && !UNITYTERMINAL_LINUX)
    //   Linux-only code:    #if UNITY_EDITOR_LINUX || UNITYTERMINAL_LINUX
    // Inside Unity the editor's own symbols decide. Outside Unity (the hidden host and the Tests~ scripts, built
    // with Windows PowerShell Add-Type) there are no Unity symbols: those builds are Windows unless they define
    // UNITYTERMINAL_LINUX, which the Linux host build (Host~/Build-Host.sh) passes. Only files that no build outside
    // Unity compiles (neither Host~/Build-Host.ps1, Host~/Build-Host.sh nor any Tests~/Run-*.ps1) may use
    // UNITY_EDITOR_WIN / UNITY_EDITOR_LINUX alone; check those lists first (TerminalHostConnection.cs, for one, is in
    // Run-HostTests.ps1).
    //
    // The Linux code has not been run on Linux yet (it is written on Windows; see Recent.md). Its failures name the
    // step and the system error so a diagnostics capture from Linux shows where it stopped.

    // A program running on a pseudo console (Windows: ConPtySession, Linux: UnixPtySession). Output is read as text in
    // order; input is written as text; the size is in character cells.
    internal interface IPseudoConsole : IDisposable
    {
        int ProcessId { get; }
        // Set when reading or writing the console failed; the program may still be running.
        string Failure { get; }
        bool TrySend(string text, out string error);
        bool TryDequeue(out string text);
        void Resize(int columns, int rows);
        bool TryGetExitCode(out int code);
        // One diagnostics line on input and output progress.
        string DescribeProgress();
    }

    internal static class TerminalPlatform
    {
        // Starts executable (arguments as one command line, quoted with QuoteArgument) on a new pseudo console of
        // columns x rows.
        internal static IPseudoConsole StartPseudoConsole(string executable, string arguments, string directory, int columns, int rows)
        {
#if UNITY_EDITOR_WIN || (!UNITY_EDITOR && !UNITYTERMINAL_LINUX)
            return ConPtySession.StartProcess(executable, arguments, directory, columns, rows);
#elif UNITY_EDITOR_LINUX || UNITYTERMINAL_LINUX
            return UnixPtySession.Start(executable, SplitArguments(arguments), directory, columns, rows);
#else
            throw new PlatformNotSupportedException("The terminal's pseudo console is not available on this operating system.");
#endif
        }

        // Environment the host gives every shell and app it starts. Windows: a Windows Terminal session marker (Claude
        // Code tells Shift+Enter apart only there), shared with WSL. Linux: what terminal emulators set (TERM,
        // COLORTERM) and a UTF-8 locale when none is set.
        internal static void PrepareShellEnvironment()
        {
#if UNITY_EDITOR_LINUX || UNITYTERMINAL_LINUX
            Environment.SetEnvironmentVariable("TERM", "xterm-256color");
            Environment.SetEnvironmentVariable("COLORTERM", "truecolor");
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LANG")) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LC_ALL")))
                Environment.SetEnvironmentVariable("LANG", "C.UTF-8");
#else
            // Shells and apps started by this host see a Windows Terminal session, as in the external terminal:
            // Claude Code pushes the kitty keyboard flags (and so tells Shift+Enter apart) only when WT_SESSION
            // is set, in either renderer. Kept when Unity already has one (started from Windows Terminal).
            // Other apps may also use Windows Terminal features; the screen ignores sequences it does not know.
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WT_SESSION")))
                Environment.SetEnvironmentVariable("WT_SESSION", Guid.NewGuid().ToString());
            // Windows Terminal also passes it on to WSL (WSLENV), so Claude Code inside WSL does the same.
            string wslEnv = (Environment.GetEnvironmentVariable("WSLENV") ?? "").Trim(':');
            bool shared = false;
            foreach (string entry in wslEnv.Split(':'))
                if (string.Equals(entry.Split('/')[0], "WT_SESSION", StringComparison.OrdinalIgnoreCase)) shared = true;
            if (!shared) Environment.SetEnvironmentVariable("WSLENV", wslEnv.Length == 0 ? "WT_SESSION" : wslEnv + ":WT_SESSION");
#endif
        }

        // Keeps processId from outliving the host if the host crashes (Windows: a kill-on-close job). Disposing
        // the result ends that protection; null where there is none (Linux: the host ends its sessions itself).
        internal static IDisposable ProtectProcessLifetime(int processId)
        {
#if UNITY_EDITOR_WIN || (!UNITY_EDITOR && !UNITYTERMINAL_LINUX)
            return ConPtySession.ProtectProcessLifetime(processId);
#else
            return null;
#endif
        }

#if UNITY_EDITOR_LINUX || UNITYTERMINAL_LINUX
        // The host's socket: in $XDG_RUNTIME_DIR (the per-user runtime folder) or else /tmp/unityterminal-<uid>. Both
        // sides compute it from the same name, so it depends on nothing but the name and that folder: a long name is
        // shortened with SHA-256 (string.GetHashCode differs between processes). A socket path must fit 108 bytes.
        internal static string HostSocketPath(string name)
        {
            string folder = HostSocketFolder();
            string path = Path.Combine(folder, "ut-" + name + ".sock");
            if (Encoding.UTF8.GetByteCount(path) > 100)
            {
                byte[] hash;
                using (var sha = System.Security.Cryptography.SHA256.Create()) hash = sha.ComputeHash(Encoding.UTF8.GetBytes(name));
                path = Path.Combine(folder, "ut-" + BitConverter.ToString(hash, 0, 12).Replace("-", "").ToLowerInvariant() + ".sock");
            }
            if (Encoding.UTF8.GetByteCount(path) > 100)
                throw new IOException("The terminal's socket folder path is too long for a Unix socket: " + path);
            return path;
        }

        private static string HostSocketFolder()
        {
            string runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (!string.IsNullOrEmpty(runtime) && Directory.Exists(runtime)) return runtime;
            return Path.Combine(Path.GetTempPath(), "unityterminal-" + Native.geteuid());
        }

        // Makes sure the socket's folder is private to this user before a socket is made or used there, so no other user
        // can put their own socket (or a link) where the terminal connects: the folder itself (not a link) must be owned
        // by this user with no group or other permissions. create: make the /tmp fallback (mode 0700) when missing; an
        // existing one is checked like any other, never trusted for its name.
        internal static void CheckSocketFolder(string socketPath, bool create)
        {
            string folder = Path.GetDirectoryName(socketPath);
            if (create && !Directory.Exists(folder) && Native.mkdir(Utf8Z(folder), 0x1C0) != 0)
            {
                int errno = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                if (errno != Native.EEXIST) throw new IOException("Cannot create the terminal's socket folder " + folder + ": errno " + errno);
            }
            uint mode, owner;
            if (!Native.TryLstat(folder, out mode, out owner)) throw new IOException("Cannot read the terminal's socket folder " + folder + ": errno " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
            uint user = Native.geteuid();
            if ((mode & Native.S_IFMT) != Native.S_IFDIR || owner != user || (mode & 0x3F) != 0)
                throw new IOException("The terminal's socket folder " + folder + " is not private to this user (" +
                    ((mode & Native.S_IFMT) == Native.S_IFDIR ? "folder" : "not a folder") + ", owner uid " + owner + ", mode " +
                    Convert.ToString(mode & 0xFFF, 8) + "; expected a folder owned by uid " + user + " with mode 700).");
        }

        // The user ID of the process at the other end of a connected Unix socket (SO_PEERCRED). Both sides refuse a peer
        // that is not this user.
        internal static uint PeerUser(System.Net.Sockets.Socket socket)
        {
            var credentials = new byte[12]; // struct ucred { int pid; uint uid; uint gid; }
            uint length = (uint)credentials.Length;
            if (Native.getsockopt(socket.Handle.ToInt32(), Native.SOL_SOCKET, Native.SO_PEERCRED, credentials, ref length) != 0)
                throw new IOException("Cannot read the terminal socket's peer: errno " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
            return BitConverter.ToUInt32(credentials, 4);
        }

        internal static byte[] Utf8Z(string value) { return Encoding.UTF8.GetBytes(value + "\0"); }
#endif

        // Where a host that stops before Unity reaches it writes why (<temp>/UnityTerminal/host-<pipe>.error.txt); the
        // Unity side shows it in the connection failure.
        internal static string HostErrorFile(string pipeName)
        {
            return Path.Combine(Path.Combine(Path.GetTempPath(), "UnityTerminal"), "host-" + pipeName + ".error.txt");
        }

        // One argument for a process command line, quoted by the rules programs use to split it
        // (CommandLineToArgvW; .NET's ProcessStartInfo.Arguments and SplitArguments read it back the same way, and
        // Mono on Linux reads plain paths and arguments without backslashes the same way too).
        internal static string QuoteArgument(string value)
        {
            var result = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in value)
            {
                if (c == '\\') { slashes++; continue; }
                result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
                slashes = 0;
            }
            return result.Append('\\', slashes * 2).Append('"').ToString();
        }

        // Splits a command line built with QuoteArgument back into its arguments (CommandLineToArgvW rules:
        // 2n backslashes + quote -> n backslashes and a quote toggle; 2n+1 -> n backslashes and a literal quote).
        internal static string[] SplitArguments(string commandLine)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(commandLine)) return result.ToArray();
            var current = new StringBuilder();
            bool quoted = false, started = false;
            for (int i = 0; i < commandLine.Length; i++)
            {
                char c = commandLine[i];
                if (c == '\\')
                {
                    int slashes = 0;
                    while (i < commandLine.Length && commandLine[i] == '\\') { slashes++; i++; }
                    if (i < commandLine.Length && commandLine[i] == '"')
                    {
                        current.Append('\\', slashes / 2);
                        if (slashes % 2 == 1) current.Append('"'); else quoted = !quoted;
                    }
                    else { current.Append('\\', slashes); i--; }
                    started = true;
                }
                else if (c == '"') { quoted = !quoted; started = true; }
                else if ((c == ' ' || c == '\t') && !quoted)
                {
                    if (started) { result.Add(current.ToString()); current.Length = 0; started = false; }
                }
                else { current.Append(c); started = true; }
            }
            if (started) result.Add(current.ToString());
            return result.ToArray();
        }
    }

#if UNITY_EDITOR_LINUX || UNITYTERMINAL_LINUX
    // A Unix domain socket address (AF_UNIX, path). .NET Framework and Mono's 4.x profile have no public one; this
    // is the same layout Mono.Unix.UnixEndPoint uses: family (2 bytes, filled in by SocketAddress), then the path
    // bytes and a terminating zero.
    internal sealed class UnixSocketEndPoint : System.Net.EndPoint
    {
        private readonly string path;
        internal UnixSocketEndPoint(string path) { this.path = path; }
        internal string Path { get { return path; } }
        public override System.Net.Sockets.AddressFamily AddressFamily { get { return System.Net.Sockets.AddressFamily.Unix; } }
        public override System.Net.SocketAddress Serialize()
        {
            byte[] bytes = Encoding.UTF8.GetBytes(path);
            var address = new System.Net.SocketAddress(System.Net.Sockets.AddressFamily.Unix, 2 + bytes.Length + 1);
            for (int i = 0; i < bytes.Length; i++) address[2 + i] = bytes[i];
            address[2 + bytes.Length] = 0;
            return address;
        }
        public override System.Net.EndPoint Create(System.Net.SocketAddress address)
        {
            // An accepted connection's peer is usually unnamed (only the family).
            var bytes = new List<byte>();
            for (int i = 2; i < address.Size && address[i] != 0; i++) bytes.Add(address[i]);
            return new UnixSocketEndPoint(Encoding.UTF8.GetString(bytes.ToArray()));
        }
        public override string ToString() { return path; }
    }
#endif
}
