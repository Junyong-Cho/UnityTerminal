using System;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace UnityTerminal.Tests
{
    // Copy to Assets/Editor and create Temp/RunTerminalShellPromptProbe (contents "start"), then Refresh.
    // Opens a real terminal window as a floating utility window: the shell must open as its own interactive
    // prompt, run a harmless echo, start a new prompt after exit, and use the classic input line when that is
    // chosen. Then it reloads scripts once (by writing a marker and asking for a recompile) and checks the
    // prompt and its screen survive. Only its own PowerShell receives input. Writes
    // Temp/TerminalShellPromptProbe.result.txt; the window is closed at the end.
    internal static class TerminalShellPromptProbe
    {
        private const string Marker = "Temp/RunTerminalShellPromptProbe", Result = "Temp/TerminalShellPromptProbe.result.txt";
        private const string Title = "Shell Prompt Probe", ClassicKey = "UnityTerminal_ClassicInput";
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly Type Window = typeof(UnityTerminalWindow);
        private static UnityTerminalWindow window;
        private static readonly StringBuilder log = new StringBuilder();
        private static int stage, failures;
        private static double deadline, wait;
        private static object firstPrompt, exited;
        private static int quickExitsSent;


        [InitializeOnLoadMethod]
        private static void Requested()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess() || !File.Exists(Marker)) return;
            string phase = File.ReadAllText(Marker).Trim();
            File.Delete(Marker);
            EditorApplication.delayCall += () =>
            {
                if (phase == "reloaded") { AfterReload(); return; }
                SessionState.SetBool("ShellPromptProbe.Classic", EditorPrefs.GetBool(ClassicKey, false));
                EditorPrefs.SetBool(ClassicKey, false);
                window = ScriptableObject.CreateInstance<UnityTerminalWindow>();
                window.titleContent = new GUIContent(Title);
                window.position = new Rect(160, 160, 760, 380);
                window.ShowUtility();
                KeepOnExit();
                SessionState.SetInt("ShellPromptProbe.Window", window.GetInstanceID());
                deadline = EditorApplication.timeSinceStartup + 30;
                EditorApplication.update += Tick;
            };
        }

        private static object Get(string name) { return Window.GetField(name, Hidden).GetValue(window); }
        private static bool Prop(string name) { return (bool)Window.GetProperty(name, Hidden).GetValue(window, null); }
        private static void Call(string name, params object[] args) { Window.GetMethod(name, Hidden).Invoke(window, args); }
        // exit at a terminal closes it when other terminals are open (the user has its own): keep the probe window.
        private static void KeepOnExit() { Window.GetField("keepOnShellExit", Hidden).SetValue(window, true); }

        // A stand-in for claude: turns on the kitty keyboard flags (CSI > 1 u) the way Claude does, reads VT input
        // and prints the bytes it gets. Argument "pop" pops the flags at exit ('q'); "nopop" exits without popping,
        // as a killed app would. Built here with Windows PowerShell's Add-Type; no real CLI or model is involved.
        private static readonly string FakeFolder = Path.GetFullPath("Temp/ShellPromptProbe");
        private static readonly string FakePath = Path.Combine(FakeFolder, "kittyecho.exe");
        private const string FakeSource =
            "using System; using System.Runtime.InteropServices; using System.Text;\n" +
            "static class KittyEcho {\n" +
            "  [DllImport(\"kernel32.dll\")] static extern IntPtr GetStdHandle(int n);\n" +
            "  [DllImport(\"kernel32.dll\")] static extern bool SetConsoleMode(IntPtr h, uint m);\n" +
            "  [DllImport(\"kernel32.dll\")] static extern bool ReadFile(IntPtr h, byte[] b, int n, out int read, IntPtr o);\n" +
            "  static void Main(string[] args) {\n" +
            "    IntPtr input = GetStdHandle(-10); SetConsoleMode(input, 0x200);\n" +
            "    Console.Write(\"\x1b[>1u\"); Console.WriteLine(\"KITTY-READY\");\n" +
            "    var buf = new byte[256];\n" +
            "    while (true) {\n" +
            "      int n; if (!ReadFile(input, buf, buf.Length, out n, IntPtr.Zero) || n == 0) break;\n" +
            "      var sb = new StringBuilder(\"GOT\"); for (int i = 0; i < n; i++) sb.Append(' ').Append(buf[i].ToString(\"X2\"));\n" +
            "      Console.WriteLine(sb.ToString());\n" +
            "      if (Array.IndexOf(buf, (byte)'q', 0, n) >= 0) break;\n" +
            "    }\n" +
            "    if (args.Length > 0 && args[0] == \"pop\") Console.Write(\"\x1b[<u\");\n" +
            "  }\n" +
            "}\n";
        private const string ShiftEnterBytes = "GOT 1B 5B 31 33 3B 32 75";
        private static int shellRound;
        private static string firstShell;

        private static void BuildFake()
        {
            Directory.CreateDirectory(FakeFolder);
            if (File.Exists(FakePath)) return;
            string source = Path.Combine(FakeFolder, "kittyecho.cs");
            File.WriteAllText(source, FakeSource);
            var start = new System.Diagnostics.ProcessStartInfo("powershell.exe",
                "-NoProfile -NonInteractive -Command \"Add-Type -OutputAssembly '" + FakePath + "' -OutputType ConsoleApplication -Path '" + source + "'\"")
                { UseShellExecute = false, CreateNoWindow = true };
            using (var process = System.Diagnostics.Process.Start(start)) process.WaitForExit(60000);
            if (!File.Exists(FakePath)) throw new Exception("stand-in program was not built");
        }

        // The app's kitty keyboard flags as the window's screen has them (from the host's display state).
        private static int Flags()
        {
            object screen = Get("interactiveScreen");
            return screen == null ? -1 : (int)screen.GetType().GetProperty("KeyboardFlags").GetValue(screen, null);
        }

        private static void ShiftEnter()
        {
            window.Focus();
            window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return, modifiers = EventModifiers.Shift });
        }

        // Script reload as the window sees it: detach (BeforeReload), lose NonSerialized fields, attach again.
        private static void Reattach()
        {
            Call("BeforeReload");
            Window.GetField("reloadInProgress", Hidden).SetValue(window, false);
            Window.GetField("shellPromptPending", Hidden).SetValue(window, false);
            Window.GetMethod("RestoreHostedSession", Hidden).Invoke(window, null);
        }

        private static string Screen()
        {
            object view = Get("interactiveView");
            return view == null ? "" : (string)view.GetType().GetMethod("DumpScreen", Hidden | BindingFlags.Public).Invoke(view, null);
        }

        private static void Check(string name, bool ok, string detail)
        {
            if (!ok) failures++;
            log.AppendLine((ok ? "PASS: " : "FAIL: ") + name + (detail == null ? "" : " (" + detail + ")"));
        }

        private static void Finish(bool close)
        {
            EditorApplication.update -= Tick;
            EditorPrefs.SetBool(ClassicKey, SessionState.GetBool("ShellPromptProbe.Classic", false));
            try { if (Directory.Exists(FakeFolder)) Directory.Delete(FakeFolder, true); } catch (Exception ex) { log.AppendLine("INFO: stand-in program not deleted: " + ex.Message); }
            log.AppendLine(failures == 0 ? "RESULT: PASS" : "RESULT: FAIL (" + failures + ")");
            File.WriteAllText(Result, log.ToString());
            if (close && window != null) window.Close();
        }

        // Waits for a condition; a timeout fails the probe with the current screen.
        private static bool Until(bool condition, string what)
        {
            if (condition) return true;
            if (EditorApplication.timeSinceStartup < deadline) return false;
            Check("timed out waiting for " + what, false, "screen:\n" + Screen());
            Finish(true);
            return false;
        }

        private static void Next(double timeout) { stage++; deadline = EditorApplication.timeSinceStartup + timeout; }

        private static void Tick()
        {
            if (window == null) { log.AppendLine("ERROR: window closed"); Finish(false); return; }
            window.Repaint();
            try
            {
                switch (stage)
                {
                    case 0:
                        if (!Until(Prop("IsShellPrompt") && Screen().Contains("PS "), "the shell prompt")) return;
                        firstShell = (string)Get("shellType"); shellRound = 0;
                        Check("the window opens the shell as its own interactive prompt", true, "command=[" + Get("interactiveCommand") + "]");
                        Check("the hidden classic input line is not shown", Get("interactiveSession") != null, null);
                        Call("SendInteractive", "echo ('probe-' + 6*7); (Get-Module PSReadLine) -ne $null\r");
                        Next(15);
                        return;
                    case 1:
                        if (!Until(Screen().Contains("probe-42") && Screen().Contains("True"), "the echo output")) return;
                        Check("a command typed at the prompt runs in that shell", true, null);
                        Check("PSReadLine is loaded (Tab completion, history, syntax colors)", true, null);
                        firstPrompt = Get("interactiveSession");
                        wait = EditorApplication.timeSinceStartup + 3.5; // past the quick-exit window
                        Next(20);
                        return;
                    case 2:
                        if (EditorApplication.timeSinceStartup < wait) return;
                        Call("SendInteractive", "exit\r");
                        Next(20);
                        return;
                    case 3:
                        object current = Get("interactiveSession");
                        if (!Until(current != null && current != firstPrompt && Prop("IsShellPrompt") && Screen().Contains("PS ") && !Screen().Contains("probe-42"), "a new prompt after exit")) return;
                        Check("exit starts a new prompt", true, null);
                        Check("no error is shown after exit", string.IsNullOrEmpty((string)Get("interactiveStatus")), "status=[" + Get("interactiveStatus") + "]");
                        // A shell that exits right after starting (as one that cannot run) must not restart forever:
                        // exit every new prompt at once, as if the shell ended without the user typing; the restarts must stop with an error.
                        exited = null; quickExitsSent = 0;
                        stage = 30; deadline = EditorApplication.timeSinceStartup + 40;
                        return;
                    case 30:
                        {
                            object prompt = Get("interactiveSession");
                            if (prompt == null)
                            {
                                string status = (string)Get("interactiveStatus") ?? "";
                                Check("a shell that keeps exiting right after starting stops restarting", quickExitsSent >= 2 && quickExitsSent <= 3,
                                    "exits sent=" + quickExitsSent);
                                Check("it shows why on the toolbar", status.Contains("right after starting"), "status=[" + status + "]");
                                stage = 31;
                                return;
                            }
                            if (!Until(quickExitsSent <= 4, "restarts to stop")) return;
                            if (prompt != exited && Screen().Contains("PS "))
                            {
                                exited = prompt; quickExitsSent++;
                                Call("SendInteractive", "exit\r");
                                // Stand in for a shell that exits by itself: input from the user makes an exit the user's own.
                                Window.GetField("shellPromptInput", Hidden).SetValue(window, false);
                            }
                            return;
                        }
                    case 31:
                        EditorPrefs.SetBool(ClassicKey, true);
                        Call("StartShell"); // Restart
                        wait = EditorApplication.timeSinceStartup + 6;
                        stage = 4; deadline = EditorApplication.timeSinceStartup + 20;
                        return;
                    case 4:
                        if (EditorApplication.timeSinceStartup < wait) return;
                        object session = Get("session");
                        Check("with Classic Input Line chosen, Restart shows the classic input line", session != null && Get("interactiveSession") == null,
                            "interactive=" + (Get("interactiveSession") != null));
                        EditorPrefs.SetBool(ClassicKey, false);
                        Call("StartShell"); // Restart again: back to the prompt
                        Next(30);
                        return;
                    case 5:
                        if (!Until(Prop("IsShellPrompt") && Screen().Contains("PS ") && Flags() == 0, "the prompt after Restart")) return;
                        Check("Restart opens the shell prompt again", true, null);
                        // At the prompt Shift+Enter is PSReadLine's AddLine (Win32 sequence): both lines run on Enter.
                        Call("SendInteractive", "echo ('sh-' + 1)");
                        ShiftEnter();
                        Call("SendInteractive", "echo ('sh-' + 2)\r");
                        stage = 39; deadline = EditorApplication.timeSinceStartup + 15;
                        return;
                    case 39:
                        if (!Until(Screen().Contains("\nsh-1") && Screen().Contains("\nsh-2") || Screen().Contains("| sh-1") && Screen().Contains("| sh-2"), "both lines of a Shift+Enter block")) return;
                        Check("Shift+Enter at the prompt adds a line in PSReadLine (" + Get("shellType") + ")", true, null);
                        BuildFake();
                        Call("SendInteractive", "& '" + FakePath + "' pop\r");
                        stage = 40; deadline = EditorApplication.timeSinceStartup + 15;
                        return;
                    case 40:
                        if (!Until(Screen().Contains("KITTY-READY") && Flags() == 1, "the app's kitty keyboard flags")) return;
                        Check("an app inside the prompt turns on kitty keyboard flags and the window sees them", true, null);
                        ShiftEnter();
                        stage = 41; deadline = EditorApplication.timeSinceStartup + 10;
                        return;
                    case 41:
                        if (!Until(Screen().Contains(ShiftEnterBytes), "Shift+Enter bytes at the app")) return;
                        Check("a real Shift+Enter reaches that app as CSI 13;2u (Shift kept through ConPTY)", true, null);
                        Call("SendInteractive", "q");
                        stage = 46; deadline = EditorApplication.timeSinceStartup + 15;
                        return;
                    case 46:
                        if (!Until(Prop("IsShellPrompt") && Flags() == 0, "the prompt after the app exits")) return;
                        Check("after the app exits the prompt is back to the Win32 sequence (flags 0)", true, null);
                        // An app that exits without popping (killed, crashed): the next prompt resets the flags.
                        Call("SendInteractive", "& '" + FakePath + "' nopop\r");
                        stage = 49; deadline = EditorApplication.timeSinceStartup + 15;
                        return;
                    case 49:
                        if (!Until(Flags() == 1, "the flags of the app that will not pop")) return;
                        Call("SendInteractive", "q");
                        stage = 50; deadline = EditorApplication.timeSinceStartup + 15;
                        return;
                    case 50:
                        if (!Until(Prop("IsShellPrompt") && Flags() == 0, "the prompt to reset flags left by the app")) return;
                        Check("flags left by an app that exited without popping are reset at the next prompt", true, null);
                        if (shellRound == 0)
                        {
                            // Again in the other PowerShell (5.1 or 7): the prompt setup must work in both.
                            shellRound = 1;
                            string other = (string)Get("shellType") == "PowerShell" ? "PowerShell7" : "PowerShell";
                            Window.GetField("shellType", Hidden).SetValue(window, other);
                            log.AppendLine("INFO: again with " + other);
                            Call("StartShell");
                            stage = 5; deadline = EditorApplication.timeSinceStartup + 30;
                            return;
                        }
                        Window.GetField("shellType", Hidden).SetValue(window, firstShell);
                        stage = 48;
                        return;
                    case 48:
                        // A start that was waiting (host not ready) when scripts reload must still open the prompt.
                        // Reload is simulated with the window's own detach/attach; the pending flag is NonSerialized.
                        Call("StartShell");
                        Check("right after Restart the prompt is waiting to start", (bool)Get("shellPromptPending") && Get("interactiveSession") == null, null);
                        Reattach();
                        stage = 42; deadline = EditorApplication.timeSinceStartup + 30;
                        return;
                    case 42:
                        if (!Until(Prop("IsShellPrompt") && Screen().Contains("PS "), "the prompt after a reload during its start")) return;
                        Check("a reload while the prompt was waiting to start still opens it", true, null);
                        // A classic session has no interactive session either: a reload must not turn it into a prompt.
                        EditorPrefs.SetBool(ClassicKey, true);
                        Call("StartShell");
                        wait = EditorApplication.timeSinceStartup + 5;
                        stage = 43; deadline = wait + 20;
                        return;
                    case 43:
                        if (EditorApplication.timeSinceStartup < wait) return;
                        EditorPrefs.SetBool(ClassicKey, false); // only the saved state may decide now
                        Reattach();
                        wait = EditorApplication.timeSinceStartup + 5;
                        stage = 44;
                        return;
                    case 44:
                        if (EditorApplication.timeSinceStartup < wait) return;
                        Check("a reload keeps a classic session classic", Get("session") != null && Get("interactiveSession") == null, null);
                        Call("StartShell");
                        stage = 45; deadline = EditorApplication.timeSinceStartup + 30;
                        return;
                    case 45:
                        if (!Until(Prop("IsShellPrompt") && Screen().Contains("PS "), "the prompt before the real reload")) return;
                        Call("SendInteractive", "echo ('before-reload-' + 5*5)\r");
                        stage = 6; deadline = EditorApplication.timeSinceStartup + 15;
                        return;
                    case 6:
                        if (!Until(Screen().Contains("before-reload-25"), "the pre-reload output")) return;
                        // Reload scripts: this domain ends here; AfterReload continues in the next one.
                        EditorApplication.update -= Tick;
                        File.WriteAllText("Temp/TerminalShellPromptProbe.partial.txt", log.ToString() + "failures=" + failures + "\n");
                        File.WriteAllText(Marker, "reloaded");
                        UnityEditor.Compilation.CompilationPipeline.RequestScriptCompilation();
                        return;
                }
            }
            catch (Exception ex)
            {
                log.AppendLine("ERROR: " + ex);
                Finish(true);
            }
        }

        private static void AfterReload()
        {
            string partial = File.Exists("Temp/TerminalShellPromptProbe.partial.txt") ? File.ReadAllText("Temp/TerminalShellPromptProbe.partial.txt") : "";
            File.Delete("Temp/TerminalShellPromptProbe.partial.txt");
            int at = partial.LastIndexOf("failures=", StringComparison.Ordinal);
            if (at >= 0) { failures = int.Parse(partial.Substring(at + 9).Trim()); partial = partial.Substring(0, at); }
            log.Append(partial);
            foreach (UnityTerminalWindow candidate in Resources.FindObjectsOfTypeAll<UnityTerminalWindow>())
                if (candidate.GetInstanceID() == SessionState.GetInt("ShellPromptProbe.Window", 0)) window = candidate;
            if (window == null) { log.AppendLine("ERROR: probe window missing after reload"); Finish(false); return; }
            KeepOnExit();
            deadline = EditorApplication.timeSinceStartup + 15;
            EditorApplication.update += AfterReloadTick;
        }

        private static void AfterReloadTick()
        {
            window.Repaint();
            if (!(Prop("IsShellPrompt") && Screen().Contains("before-reload-25")) && EditorApplication.timeSinceStartup < deadline) return;
            EditorApplication.update -= AfterReloadTick;
            Check("after a script reload the same prompt and its screen remain", Prop("IsShellPrompt") && Screen().Contains("before-reload-25"), "screen:\n" + Screen());
            Check("no error is shown after the reload", string.IsNullOrEmpty((string)Get("interactiveStatus")), null);
            Finish(true);
        }
    }
}
