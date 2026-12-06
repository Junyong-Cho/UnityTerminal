// Host-shared source: Windows PowerShell 5.1 Add-Type requires C# 5. See README.
using System;
using System.Text;

namespace UnityTerminal
{
    // Shared host code uses UNITY_EDITOR_WIN || (!UNITY_EDITOR && !UNITYTERMINAL_LINUX) for Windows.
    // Unity supplies the editor platform symbols; standalone Windows host/tests supply neither Unity symbol.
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
        internal static IPseudoConsole StartPseudoConsole(string executable, string arguments, string directory, int columns, int rows)
        {
#if UNITY_EDITOR_WIN || (!UNITY_EDITOR && !UNITYTERMINAL_LINUX)
            return ConPtySession.StartProcess(executable, arguments, directory, columns, rows);
#else
            throw new PlatformNotSupportedException("The terminal's pseudo console is not available on this operating system.");
#endif
        }

        internal static IDisposable ProtectProcessLifetime(int processId)
        {
#if UNITY_EDITOR_WIN || (!UNITY_EDITOR && !UNITYTERMINAL_LINUX)
            return ConPtySession.ProtectProcessLifetime(processId);
#else
            return null;
#endif
        }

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
    }
}
