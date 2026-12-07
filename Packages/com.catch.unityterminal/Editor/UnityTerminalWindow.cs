using System;
using System.IO;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEditor;
using UnityEditor.ShortcutManagement;

#pragma warning disable 618 // Font.CreateDynamicFontFromOSFont obsolete 경고 억제

namespace UnityTerminal
{
    public class UnityTerminalWindow : EditorWindow
    {
        // Several terminals are separate editor windows, so Unity docks them as tabs ("Terminal",
        // "Terminal (2)", ...). Each has its own shell, hidden host and interactive session.
        //
        // Window/Terminal: opens the first terminal, or goes to the terminal used last; pressed again while a
        // terminal has focus, goes to the next one. The behavior belongs to the menu item, so it follows
        // whatever shortcut the user binds to it.
        [MenuItem("Window/Terminal", false, 2100)]
        public static void ShowWindow()
        {
            List<UnityTerminalWindow> terminals = OpenTerminals();
            if (terminals.Count == 0) { OpenNewTab(null); return; }
            UnityTerminalWindow target;
            int current = terminals.IndexOf(focusedWindow as UnityTerminalWindow);
            if (current >= 0) target = terminals[(current + 1) % terminals.Count];
            else
            {
                target = terminals[0];
                foreach (UnityTerminalWindow terminal in terminals) if (terminal.lastFocusTime > target.lastFocusTime) target = terminal;
            }
            target.Show();
            target.Focus();
        }

        // A new terminal tab in the project folder, with the shell of the terminal in use (if any).
        [MenuItem("Window/Terminal (New Tab)", false, 2101)]
        public static void NewTabMenu()
        {
            List<UnityTerminalWindow> terminals = OpenTerminals();
            UnityTerminalWindow source = focusedWindow as UnityTerminalWindow;
            if (source == null || !terminals.Contains(source))
            {
                source = null;
                foreach (UnityTerminalWindow terminal in terminals) if (source == null || terminal.lastFocusTime > source.lastFocusTime) source = terminal;
            }
            OpenNewTab(source);
        }

        private static readonly GUIContent NewTabContent = new GUIContent("+", "New terminal tab (same shell, project folder)");
        // Settings for the window being created: OnEnable starts its shell before CreateWindow returns.
        private static string newTabShell;

        private static void OpenNewTab(UnityTerminalWindow source)
        {
            bool first = OpenTerminals().Count == 0;
            newTabShell = source == null ? null : source.shellType;
            UnityTerminalWindow window;
            try
            {
                // The first terminal opens where Unity puts a new window; the next ones dock next to it.
                window = first ? GetWindow<UnityTerminalWindow>() : CreateWindow<UnityTerminalWindow>(typeof(UnityTerminalWindow));
            }
            finally { newTabShell = null; }
            window.minSize = new Vector2(300, 200);
            window.Show();
            window.Focus();
        }

        // Real terminal windows in tab order (test windows derived from this class are left out).
        private static List<UnityTerminalWindow> OpenTerminals()
        {
            var terminals = new List<UnityTerminalWindow>();
            foreach (UnityTerminalWindow window in Resources.FindObjectsOfTypeAll<UnityTerminalWindow>())
                if (window != null && window.GetType() == typeof(UnityTerminalWindow)) terminals.Add(window);
            terminals.Sort((a, b) => a.tabNumber.CompareTo(b.tabNumber));
            return terminals;
        }

        // Tab number for the title; kept across script reloads. The smallest number no other terminal uses.
        [SerializeField] private int tabNumber;
        [NonSerialized] private double lastFocusTime;

        private void OnFocus() { lastFocusTime = EditorApplication.timeSinceStartup; }

        private void AssignTabTitle()
        {
            if (GetType() != typeof(UnityTerminalWindow)) return;
            var used = new HashSet<int>();
            foreach (UnityTerminalWindow other in OpenTerminals()) if (other != this) used.Add(other.tabNumber);
            if (tabNumber < 1 || used.Contains(tabNumber)) { tabNumber = 1; while (used.Contains(tabNumber)) tabNumber++; }
            GUIContent icon = EditorGUIUtility.IconContent("UnityEditor.ConsoleWindow");
            titleContent = new GUIContent(tabNumber == 1 ? "Terminal" : "Terminal (" + tabNumber + ")", icon != null ? icon.image : null);
        }

        [NonSerialized] private HostedShellSession session;
        [NonSerialized] private HostedInteractiveSession interactiveSession;
        // Command that started the interactive session; decides Shift+Enter encoding across reloads.
        [NonSerialized] private string interactiveCommand;
        // Diagnostics only: when the interactive screen last changed.
        [NonSerialized] private DateTime lastScreenChangeUtc;
        private TerminalScreen interactiveScreen;
        private InteractiveTerminalView interactiveView;
        private int interactiveBlink;
        [NonSerialized] private bool reloadInProgress;
        [NonSerialized] private InteractiveTerminalView.ViewState pendingInteractiveView;
        private PrimaryViewState primaryViewState;
        private bool preservePrimaryViewport;
        private Vector2 terminalBodySize;
        private string interactiveStatus;
        // The shell opens as its own interactive prompt (the interactive view with an empty command) unless the
        // classic input line is chosen in Tools > Unity Terminal. Pending until the host is ready and the font is
        // measured. An exit starts a new prompt; two exits right after starting stop that, so a shell that cannot
        // start does not restart forever.
        private const string ClassicInputKey = "UnityTerminal_ClassicInput";
        private const string ClassicInputMenu = "Tools/Unity Terminal/Classic Input Line";
        private const double QuickExitSeconds = 3;
        [NonSerialized] private bool shellPromptPending;
        // Whether this terminal started with the classic input line (the menu setting when its shell started; a
        // change applies from the next start). Kept over domain reloads. AutoScroll only moves the classic output
        // log; autoScrollShown also needs that log on screen.
        [SerializeField] private bool classicInputLine;
        // Whether the toolbar shows AutoScroll: the classic input line with its output log on screen (an app run
        // from it uses the interactive view, which ignores AutoScroll).
        [NonSerialized] private bool autoScrollShown;
        // Whether the body shows the starting notice instead of the Classic Input Line (see OnGUI).
        [NonSerialized] private bool startupShown;
        [NonSerialized] private GUIStyle startupStyle;
        [NonSerialized] private double shellPromptStarted;
        [NonSerialized] private int shellQuickExits;
        // True once the user sent input to the current shell prompt: its exit is the user's, not a failed start.
        [NonSerialized] private bool shellPromptInput;
        // Classic input line: when its shell started and whether the user sent it a command since, to tell exit
        // from a shell that could not start (both reset on domain reload: the exit then counts as the user's).
        [NonSerialized] private double classicShellStarted;
        [NonSerialized] private bool classicShellInput;
        // Set by test windows (probes) so exit at their prompt starts a new prompt instead of closing them.
        [NonSerialized] private bool keepOnShellExit;
        private bool IsShellPrompt { get { return interactiveSession != null && string.IsNullOrEmpty(interactiveCommand); } }
        private int inputCursorIndex;
        private int inputSelectIndex;
        private int pendingSelection = -1;
        private bool inputMethodActive;
        private IMECompositionMode previousInputMethod;
        private readonly TerminalComposition inputComposition = new TerminalComposition();

        [Serializable] private sealed class PrimaryViewState
        {
            public string Input;
            public int Cursor, Selection, HistoryIndex;
            public Vector2 Scroll;
            public bool ScrollPending;
        }
        private readonly TerminalBuffer buffer = new TerminalBuffer();
        private readonly PathCompletion completion = new PathCompletion();
        private readonly List<string> commandHistory = new List<string>();
        private string currentInput = "";
        private string currentWorkingDirectory = "";
        private string shellType = "PowerShell";
        private ShellOption[] shellOptions;
        private string[] shellLabels;
        private int shellCatalogRevision = -1;
        private bool waitingForShellDiscovery;
        private int historyIndex = -1;
        private int fontSize = 12;
        private Vector2 scrollPosition;
        private bool autoScroll = true;
        private bool scrollToBottomPending;
        private bool focusInputPending = true;
        private int pendingCaret = -1;
        [NonSerialized] private Font terminalFont;
        [NonSerialized] private GUIStyle terminalStyle;
        [NonSerialized] private GUIStyle inputStyle;
        private int measuredVersion = -1;
        private float measuredWidth;
        private int measuredFontSize;
        private float measuredHeight;

        [Serializable] private sealed class WindowResume
        {
            public HostResumeInfo Connection;
            public string Shell, Directory, Input, InteractiveId, InteractiveCommand, Status;
            public string[] History;
            public int Cursor, Selection, HistoryIndex, Columns, Rows;
            public Vector2 Scroll;
            public bool ScrollPending, PreserveViewport;
            // The shell prompt was about to open (host or font not ready yet) when scripts reloaded.
            public bool PromptPending;
            public PrimaryViewState Primary;
            public InteractiveTerminalView.ViewState AppView;
        }
        private string ResumeKey { get { return "UnityTerminal.Host." + GetInstanceID(); } }

        private void OnEnable()
        {
            measuredVersion = -1;
            wantsMouseMove = true; // link underline while Ctrl is held over a URL (InteractiveTerminalView)
            AssemblyReloadEvents.beforeAssemblyReload += BeforeReload;
            EditorApplication.quitting += KillShellProcess;
            AssignTabTitle();
            shellType = EditorPrefs.GetString("UnityTerminal_ShellType", "");
            // A new tab uses the shell of the terminal it was opened from (it always starts in the project folder).
            if (!string.IsNullOrEmpty(newTabShell)) shellType = newTabShell;
            if (!ShellCatalog.IsKnownShell(shellType)) shellType = "";
            fontSize = Mathf.Clamp(EditorPrefs.GetInt("UnityTerminal_FontSize", 12), 10, 24);
            autoScroll = EditorPrefs.GetBool("UnityTerminal_AutoScroll", true);
            ShellCatalog.Refresh();
            RefreshShellOptions();
            if (RestoreHostedSession()) return;
            waitingForShellDiscovery = shellType == "" || shellType == "PowerShell7";
            if (waitingForShellDiscovery) ClearTerminalBuffer();
            else StartShell();
        }

        private void OnDisable()
        {
            RestoreInputMethod();
            AssemblyReloadEvents.beforeAssemblyReload -= BeforeReload;
            EditorApplication.quitting -= KillShellProcess;
            if (!reloadInProgress) KillShellProcess();
            if (terminalFont != null) DestroyImmediate(terminalFont);
            terminalFont = null;
            terminalStyle = null;
            inputStyle = null;
        }

        private void OnLostFocus() { RestoreInputMethod(); }

        private void BeforeReload()
        {
            reloadInProgress = true;
            RestoreInputMethod();
            if (session == null) return;
            var saved = new WindowResume { Shell = shellType, Directory = currentWorkingDirectory, Input = currentInput,
                History = commandHistory.ToArray(), Cursor = inputCursorIndex, Selection = inputSelectIndex, HistoryIndex = historyIndex,
                Scroll = scrollPosition, ScrollPending = scrollToBottomPending, PreserveViewport = preservePrimaryViewport,
                Primary = primaryViewState, Status = interactiveStatus, PromptPending = shellPromptPending && interactiveSession == null,
                InteractiveId = interactiveSession == null ? "" : interactiveSession.Id,
                InteractiveCommand = interactiveSession == null ? "" : interactiveCommand,
                Columns = interactiveScreen == null ? 80 : interactiveScreen.Columns, Rows = interactiveScreen == null ? 24 : interactiveScreen.Rows,
                AppView = interactiveView == null ? null : interactiveView.CaptureState() };
            saved.Connection = session.Detach();
            SessionState.SetString(ResumeKey, JsonUtility.ToJson(saved));
            session = null; interactiveSession = null; interactiveScreen = null; interactiveView = null;
        }

        private bool RestoreHostedSession()
        {
            string json = SessionState.GetString(ResumeKey, "");
            if (json == "") return false;
            try
            {
                WindowResume saved = JsonUtility.FromJson<WindowResume>(json);
                if (saved == null || saved.Connection == null || string.IsNullOrEmpty(saved.Connection.PipeName)) { SessionState.EraseString(ResumeKey); return false; }
                session = HostedShellSession.Attach(saved.Connection);
                shellType = saved.Shell; currentWorkingDirectory = saved.Directory; currentInput = saved.Input ?? "";
                commandHistory.Clear();
                if (saved.History != null)
                    for (int i = Math.Max(0, saved.History.Length - 200); i < saved.History.Length; i++) commandHistory.Add(saved.History[i]);
                inputCursorIndex = saved.Cursor; inputSelectIndex = saved.Selection;
                pendingCaret = saved.Cursor; pendingSelection = saved.Selection; historyIndex = saved.HistoryIndex;
                scrollPosition = saved.Scroll; scrollToBottomPending = saved.ScrollPending; preservePrimaryViewport = saved.PreserveViewport;
                // JsonUtility saves a null string as "": no error is null again.
                primaryViewState = saved.Primary; interactiveStatus = string.IsNullOrEmpty(saved.Status) ? null : saved.Status;
                waitingForShellDiscovery = false; focusInputPending = true;
                // Only a start that was actually waiting resumes: a classic session or a stopped prompt (quick exits)
                // has no interactive session either, and stays as it was.
                shellPromptPending = saved.PromptPending && string.IsNullOrEmpty(saved.InteractiveId);
                if (!string.IsNullOrEmpty(saved.InteractiveId))
                {
                    interactiveSession = session.RestoreInteractive(saved.InteractiveId);
                    interactiveCommand = saved.InteractiveCommand;
                    CreateInteractiveView(saved.Columns, saved.Rows);
                    pendingInteractiveView = saved.AppView;
                }
                return true;
            }
            catch (Exception ex)
            {
                SessionState.EraseString(ResumeKey);
                if (session != null) session.Dispose(); session = null;
                UnityEngine.Debug.LogWarning("[Terminal] Unable to reconnect: " + ex.Message);
                return false;
            }
        }

        private void UpdateInputMethod()
        {
            string focusedControl = GUI.GetNameOfFocusedControl();
            bool textFocused = focusedWindow == this && !waitingForShellDiscovery &&
                (focusedControl == "TerminalInput" || focusedControl == "InteractiveTerminal");
            if (!textFocused) { RestoreInputMethod(); return; }
            if (!inputMethodActive)
            {
                previousInputMethod = Input.imeCompositionMode;
                inputMethodActive = true;
            }
            // GUI.TextField does not enable editor IME the way EditorGUI.TextField does.
            EditorGUIUtility.editingTextField = true;
            Input.imeCompositionMode = IMECompositionMode.On;
        }

        // Classic Input Line: puts an unfinished composition into the input at the caret (replacing a selection),
        // where the IME would have committed it.
        private void CommitPendingInput(string pending)
        {
            if (string.IsNullOrEmpty(pending)) return;
            int start = Mathf.Clamp(Math.Min(inputCursorIndex, inputSelectIndex < 0 ? inputCursorIndex : inputSelectIndex), 0, currentInput.Length);
            int end = Mathf.Clamp(Math.Max(inputCursorIndex, inputSelectIndex < 0 ? inputCursorIndex : inputSelectIndex), 0, currentInput.Length);
            currentInput = currentInput.Substring(0, start) + pending + currentInput.Substring(end);
            inputCursorIndex = inputSelectIndex = start + pending.Length;
            pendingCaret = inputCursorIndex; pendingSelection = -1;
            completion.Reset();
            Repaint();
        }

        private void RestoreInputMethod()
        {
            if (!inputMethodActive) return;
            inputMethodActive = false;
            // A syllable still being composed when focus leaves (another tab, another window) is committed, as other
            // editors do; Unity would drop it with the composition. Taken before the IME mode changes back.
            if (interactiveSession != null && interactiveView != null) interactiveView.CommitPendingComposition();
            else CommitPendingInput(inputComposition.TakePending());
            Input.imeCompositionMode = previousInputMethod;
            inputComposition.Reset();
            if (interactiveView != null) interactiveView.ResetComposition();
        }

        private void StartShell()
        {
            KillShellProcess();
            ClearTerminalBuffer();
            completion.Reset();
            currentInput = "";
            historyIndex = -1;
            pendingCaret = 0;
            pendingSelection = -1;
            preservePrimaryViewport = false;
            interactiveStatus = null;
            focusInputPending = true;
            currentWorkingDirectory = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            AppendSystemMessage($"[System] Starting {shellType} session in:\n{currentWorkingDirectory}\n");
            try
            {
                session = HostedShellSession.Start(shellType, currentWorkingDirectory);
                classicInputLine = EditorPrefs.GetBool(ClassicInputKey, false);
                shellPromptPending = !classicInputLine;
                shellQuickExits = 0;
                classicShellStarted = EditorApplication.timeSinceStartup;
                classicShellInput = false;
            }
            catch (Exception ex)
            {
                AppendSystemMessage($"[System Error] Failed to start shell process: {ex.Message}\n");
            }
            Repaint();
        }

        [MenuItem(ClassicInputMenu, false, 1000)]
        private static void ToggleClassicInput()
        {
            EditorPrefs.SetBool(ClassicInputKey, !EditorPrefs.GetBool(ClassicInputKey, false));
            UnityEngine.Debug.Log("[Terminal] " + (EditorPrefs.GetBool(ClassicInputKey, false) ?
                "Classic input line on. Restart a terminal to use it." : "Classic input line off. Restart a terminal to open the shell prompt."));
        }

        [MenuItem(ClassicInputMenu, true)]
        private static bool ToggleClassicInputCheck()
        {
            Menu.SetChecked(ClassicInputMenu, EditorPrefs.GetBool(ClassicInputKey, false));
            return true;
        }

        // Opens the shell's own prompt in the interactive view. Started from Update once the host is ready and
        // OnGUI has measured the font (the grid size needs both).
        private void StartShellPrompt()
        {
            shellPromptPending = false;
            shellPromptInput = false;
            if (StartInteractive("")) shellPromptStarted = EditorApplication.timeSinceStartup;
        }

        // Runs after the exit that scheduled it. Exits in several terminals in the same update all see the others
        // still open, so the count is checked again here: the last terminal left gets a new prompt instead.
        private void CloseAfterShellExit()
        {
            if (this == null || interactiveSession != null) return;
            if (OpenTerminals().Count > 1) Close();
            else StartShellPrompt();
        }

        // Classic input line counterpart of CloseAfterShellExit: the count is checked again for the same reason.
        private void CloseAfterClassicExit()
        {
            if (this == null || session != null) return;
            if (OpenTerminals().Count > 1) Close();
            else StartShell();
        }

        private void KillShellProcess()
        {
            shellPromptPending = false;
            pendingInteractiveView = null;
            SessionState.EraseString(ResumeKey);
            if (interactiveSession != null)
            {
                interactiveSession.Dispose();
                interactiveSession = null;
                interactiveScreen = null;
                interactiveView = null;
                EditorGUIUtility.editingTextField = false;
            }
            primaryViewState = null;
            HostedShellSession previous = session;
            session = null;
            if (previous == null) return;
            previous.Dispose();
            if (previous.CleanupError != null)
                UnityEngine.Debug.LogWarning("[Terminal] Process cleanup: " + previous.CleanupError);
        }

        private void Update()
        {
            if (shellOptions == null || shellCatalogRevision != ShellCatalog.Revision)
            {
                RefreshShellOptions();
                Repaint();
            }
            if (waitingForShellDiscovery)
            {
                if (!ShellCatalog.DiscoveryComplete) return;
                RefreshShellOptions();
                waitingForShellDiscovery = false;
                // Save only deliberate menu selections. An automatic fallback must not
                // prevent a future launch from preferring an installed PowerShell 7.
                shellType = ShellCatalog.ChooseInitialShell(shellType, shellOptions);
                StartShell();
            }
            if (session != null && session.Failure != null)
            {
                string error = session.Failure;
                KillShellProcess();
                AppendSystemMessage("\n[System Error] " + error + "\n");
                Repaint(); return;
            }
            // While typing or output is flowing, keep the editor loop running: Unity throttles idle updates
            // (measured gaps up to ~130 ms), which would delay showing an echo the host already returned.
            if (session != null && session.Connection.RecentlyActive) Repaint();
            int version = buffer.Version;
            if (session != null && session.ApplyBuffer(buffer))
            {
                string directory;
                if (PathCompletion.TryReadWorkingDirectory(buffer.GetLastLineText(), out directory)) currentWorkingDirectory = directory;
            }
            if (shellPromptPending && interactiveSession == null && session != null && session.IsReady && terminalStyle != null)
                StartShellPrompt();
            if (interactiveSession != null)
            {
                // Both processes and parsing continue in the host while this page is visible.
                UpdateInteractive();
                return;
            }
            if (session == null) return;
            int exitCode;
            if (session.TryGetExitCode(out exitCode))
            {
                // Classic input line: exit closes this terminal when others are open and starts a new shell in the
                // last one, as at the shell prompt (UpdateInteractive). A shell that exits right after starting
                // without a command did not run: it keeps the message and the tab, so it neither closes silently
                // nor restarts forever.
                bool userExit = classicInputLine && !shellPromptPending &&
                    (classicShellInput || EditorApplication.timeSinceStartup - classicShellStarted >= QuickExitSeconds);
                KillShellProcess();
                AppendSystemMessage($"\n[System] Shell session exited with code {exitCode}.\n");
                if (userExit)
                {
                    if (!keepOnShellExit && OpenTerminals().Count > 1) EditorApplication.delayCall += CloseAfterClassicExit;
                    else StartShell();
                    return;
                }
            }
            if (version != buffer.Version)
            {
                if (autoScroll && !preservePrimaryViewport) scrollToBottomPending = true;
                Repaint();
            }
        }

        private void ClearTerminalBuffer()
        {
            if (session != null) session.Clear();
            buffer.Clear();
            scrollPosition = Vector2.zero;
            Repaint();
        }

        private void AppendSystemMessage(string message)
        {
            if (session != null) session.AppendSystemMessage(message);
            buffer.Append(message, new TerminalStyle { Color = "#808080", Italic = true });
        }

        private bool StartInteractive(string command)
        {
            if (interactiveSession != null) return false;
            try
            {
                var saved = new PrimaryViewState
                {
                    Input = currentInput,
                    Cursor = Mathf.Clamp(inputCursorIndex, 0, currentInput.Length),
                    Selection = Mathf.Clamp(inputSelectIndex, 0, currentInput.Length),
                    HistoryIndex = historyIndex,
                    Scroll = scrollPosition,
                    ScrollPending = scrollToBottomPending
                };
                if (session == null) throw new InvalidOperationException("PowerShell is not running. Use Restart.");
                Vector2 area = terminalBodySize.x > 8 && terminalBodySize.y > 22 ? terminalBodySize :
                    new Vector2(position.width, Mathf.Max(1, position.height - EditorStyles.toolbar.fixedHeight));
                Vector2Int grid = InteractiveTerminalView.MeasureGridSize(area,
                    InteractiveTerminalView.MeasureCellSize(terminalStyle.font, fontSize));
                var started = session.StartInteractive(command, grid.x, grid.y);
                interactiveSession = started;
                interactiveCommand = command;
                primaryViewState = saved;
                interactiveStatus = null;
                CreateInteractiveView(grid.x, grid.y);
                completion.Reset();
                Repaint();
                return true;
            }
            catch (Exception ex)
            {
                if (interactiveSession != null) interactiveSession.Dispose();
                interactiveSession = null;
                interactiveScreen = null;
                interactiveView = null;
                primaryViewState = null;
                AppendSystemMessage("\n[System Error] Unable to start the interactive terminal: " + ex.Message + "\n");
                Repaint();
                return false;
            }
        }

        private void SendInteractive(string text)
        {
            string error;
            if (IsShellPrompt) shellPromptInput = true;
            if (interactiveSession != null && !interactiveSession.TrySend(text, out error)) interactiveView.ShowError(error);
        }

        // The shell prompt's folder, read from the cursor line ("PS C:\path>") like the classic input line reads its
        // output. Kept while an app runs, so the Explorer menu still offers the folder the app started in.
        // A prompt (or the command typed after it) longer than the terminal is wide continues on the next rows, so
        // the reader looks up from the cursor row for the row starting "PS C:\" and joins the rows from there. Rows
        // before the cursor row are full, so they are joined untrimmed (a space at a row end belongs to the path).
        private const int PromptRowsLimit = 8;
        private void ReadPromptDirectory()
        {
            int cursor = interactiveScreen.CursorY;
            for (int start = cursor; start >= cursor - PromptRowsLimit && start > -interactiveScreen.HistoryCount - 1; start--)
            {
                if (!Regex.IsMatch(RowText(start, true), @"^PS [a-zA-Z]:[\\/]")) continue;
                // A wide glyph (Korean, CJK) that meets a row's last cell moves to the next row and leaves that cell
                // blank, and the screen cannot tell that blank from a real space. Where a row ends blank before a
                // row starting with a wide glyph, both readings are tried (without the blank first) and the one
                // naming an existing folder wins.
                var parts = new List<string>();
                var optional = new List<int>(); // parts that may end with the blank
                for (int row = start; row <= cursor; row++)
                {
                    string text = RowText(row, row == cursor);
                    if (row < cursor && text.EndsWith(" ") && StartsWide(row + 1) && optional.Count < 4)
                    { text = text.Substring(0, text.Length - 1); optional.Add(parts.Count); }
                    parts.Add(text);
                }
                for (int mask = 0; mask < 1 << optional.Count; mask++)
                {
                    var joined = new StringBuilder();
                    for (int i = 0; i < parts.Count; i++)
                    {
                        joined.Append(parts[i]);
                        int bit = optional.IndexOf(i);
                        if (bit >= 0 && (mask & 1 << bit) != 0) joined.Append(' ');
                    }
                    string line = joined.ToString();
                    int end = line.IndexOf('>');
                    if (end < 0) return; // the prompt is still being written
                    string prompt = line.Substring(0, end + 1);
                    if (prompt.Trim() == "PS " + currentWorkingDirectory + ">") return; // unchanged: skip the disk check
                    string directory;
                    if (PathCompletion.TryReadWorkingDirectory(prompt, out directory)) { currentWorkingDirectory = directory; return; }
                }
                return;
            }
        }

        private bool StartsWide(int visibleRow)
        {
            ScreenCell[] line = interactiveScreen.GetLine(visibleRow);
            return line.Length > 0 && line[0].Width == 2;
        }

        // visibleRow below 0 reads the history (TerminalScreen.GetLine).
        private string RowText(int visibleRow, bool trim)
        {
            var text = new StringBuilder();
            foreach (ScreenCell cell in interactiveScreen.GetLine(visibleRow)) if (cell.Width != 0) text.Append(cell.Text ?? " ");
            return trim ? text.ToString().TrimEnd() : text.ToString();
        }

        // Every applied state reaches the view's input position, not only the last one before drawing (several states
        // can arrive between two updates; InteractiveTerminalView.ObserveCursor).
        [NonSerialized] private Action<TerminalScreen> observeScreenState;
        private void UpdateInteractive()
        {
            if (observeScreenState == null)
                observeScreenState = applied => { if (interactiveView != null) interactiveView.ObserveCursor(EditorApplication.timeSinceStartup); };
            bool changed = interactiveSession.ApplyScreen(interactiveScreen, observeScreenState);
            if (changed) lastScreenChangeUtc = DateTime.UtcNow;
            if (changed && IsShellPrompt && !interactiveScreen.Alternate) ReadPromptDirectory();
            if (changed && pendingInteractiveView != null)
            {
                interactiveView.RestoreState(pendingInteractiveView); pendingInteractiveView = null;
            }
            if (!string.IsNullOrEmpty(interactiveSession.Notice)) interactiveView.ShowError(interactiveSession.Notice);
            int code;
            if (interactiveSession.TryGetExitCode(out code))
            {
                if (IsShellPrompt)
                {
                    // exit at the shell prompt. A shell that exits right after starting without any input from the
                    // user did not run (or the host predates prompt mode); two of those in a row stop the restarts.
                    // Any exit after the user typed (a quick "exit" in a new tab included) is the user's own.
                    bool failedStart = !shellPromptInput && EditorApplication.timeSinceStartup - shellPromptStarted < QuickExitSeconds;
                    shellQuickExits = failedStart ? shellQuickExits + 1 : 0;
                    if (shellQuickExits >= 2)
                    {
                        StopInteractive("[System Error] The shell prompt exited right after starting (code " + code + "). Use Restart.");
                        return;
                    }
                    StopInteractive(null);
                    // With other terminals open, exit closes this one (like closing a tab); the last one gets a new
                    // prompt instead, so a terminal stays open. A failed start restarts so the guard above can show
                    // why instead of closing the tab silently.
                    if (!failedStart && !keepOnShellExit && OpenTerminals().Count > 1)
                    {
                        EditorApplication.delayCall += CloseAfterShellExit;
                        return;
                    }
                    StartShellPrompt();
                    return;
                }
                StopInteractive(code == 0 ? null : "[System Error] Interactive session exited with code " + code + ".");
                return;
            }
            if (interactiveSession.Failure != null)
            {
                StopInteractive("[System Error] " + interactiveSession.Failure);
                return;
            }
            int blink = (int)(EditorApplication.timeSinceStartup * 2);
            if (changed || blink != interactiveBlink) { interactiveBlink = blink; Repaint(); }
        }

        private void StopInteractive(string message)
        {
            if (interactiveSession == null) return;
            interactiveSession.Dispose();
            interactiveSession = null;
            interactiveView = null;
            interactiveScreen = null;
            pendingInteractiveView = null;
            EditorGUIUtility.editingTextField = false;
            // Closing the interactive page reveals the primary page; neither the app's
            // transcript nor a normal exit message belongs in the primary scrollback.
            interactiveStatus = message != null && message.StartsWith("[System Error]", StringComparison.Ordinal) ? message : null;
            PrimaryViewState saved = primaryViewState;
            primaryViewState = null;
            if (saved != null)
            {
                currentInput = saved.Input;
                historyIndex = saved.HistoryIndex;
                pendingCaret = saved.Cursor;
                pendingSelection = saved.Selection;
                scrollPosition = saved.Scroll;
                scrollToBottomPending = saved.ScrollPending;
            }
            focusInputPending = true;
            preservePrimaryViewport = true;
            Repaint();
        }

        // Everything this window knows, for Tools > Unity Terminal > Capture Diagnostics.
        // Returns the host process ID so the caller can ask that host for its own state.
        internal int AppendDiagnostics(StringBuilder text)
        {
            text.AppendLine("window title=[" + titleContent.text + "] focused=" + (focusedWindow == this) + " position=" + position + " docked=" + docked +
                " shell=" + shellType + " fontSize=" + fontSize + " autoScroll=" + autoScroll + " waitingForShellDiscovery=" + waitingForShellDiscovery +
                " reloadInProgress=" + reloadInProgress + " interactiveStatus=[" + (interactiveStatus ?? "") + "]");
            text.AppendLine("cwd=[" + currentWorkingDirectory + "] history=" + commandHistory.Count + " draft(" + currentInput.Length + ")=[" + TerminalDiagnostics.Escape(currentInput) + "]");
            if (session == null) text.AppendLine("primary session=none");
            else text.AppendLine("primary pid=" + session.ProcessId + " ready=" + session.IsReady + " failure=[" + (session.Failure ?? "") + "]\n" + session.Connection.Describe());
            text.AppendLine();
            text.AppendLine("--- primary output (last 200 lines) ---");
            string[] lines = buffer.GetPlainText().Split('\n');
            for (int i = Math.Max(0, lines.Length - 200); i < lines.Length; i++) text.AppendLine(lines[i].TrimEnd('\r'));
            text.AppendLine();
            if (interactiveSession == null || interactiveView == null) text.AppendLine("--- interactive session: none ---");
            else
            {
                text.AppendLine("--- interactive session ---");
                text.AppendLine(DescribeInteractive());
                text.AppendLine();
                text.AppendLine("--- interactive view state ---");
                text.AppendLine(interactiveView.BuildDiagnostics());
                text.AppendLine("--- interactive input decisions (oldest first) ---");
                text.AppendLine(interactiveView.DumpInputTrace());
                text.AppendLine("--- interactive screen ---");
                text.AppendLine(interactiveView.DumpScreen());
            }
            return session == null ? 0 : session.HostProcessId;
        }

        private string DescribeInteractive()
        {
            string screenChange = lastScreenChangeUtc == default(DateTime) ? "never" :
                (DateTime.UtcNow - lastScreenChangeUtc).TotalMilliseconds.ToString("0") + "ms ago";
            return "window focused=" + (focusedWindow == this) + " width=" + position.width.ToString("0") + " height=" + position.height.ToString("0") +
                " docked=" + docked + " command=[" + interactiveCommand + "] lastScreenChange=" + screenChange + "\n" +
                (interactiveSession == null ? "session=none" : interactiveSession.Describe());
        }

        private void CreateInteractiveView(int columns, int rows)
        {
            interactiveScreen = new TerminalScreen(columns, rows);
            interactiveView = new InteractiveTerminalView(interactiveScreen) { Send = SendInteractive,
                // A shell prompt (empty command) gets false: what runs inside it is not known here. Claude still gets
                // Shift+Enter there through the kitty keyboard flags it sets (TerminalInput.EncodeShiftEnter).
                AltEnterNewline = TerminalInput.UsesAltEnterForNewline(interactiveCommand),
                SessionDiagnostics = DescribeInteractive,
                Resize = (width, height) =>
                {
                    try { if (interactiveSession != null) interactiveSession.Resize(width, height); }
                    catch (Exception ex) { if (interactiveView != null) interactiveView.ShowError("Resize: " + ex.Message); }
                } };
        }

        private void InitStyles()
        {
            Color defaultTextColor = new Color(0.83f, 0.83f, 0.83f);

            if (terminalStyle == null)
            {
                terminalStyle = new GUIStyle(EditorStyles.label);
                terminalStyle.richText = true;
                terminalStyle.wordWrap = true;

            }

            // GUIStyle survives editor serialization, but a dynamically created Font can
            // disappear on reload. Never let the terminal fall back to a proportional UI font.
            if (terminalFont == null || terminalFont.fontSize != fontSize)
            {
                if (terminalFont != null) DestroyImmediate(terminalFont);
                terminalFont = Font.CreateDynamicFontFromOSFont(new[] { "Consolas", "Courier New", "Courier", "monospace" }, fontSize);
                terminalFont.hideFlags = HideFlags.HideAndDontSave;
            }
            terminalStyle.font = terminalFont;
            terminalStyle.fontSize = fontSize;

            // Force text color on all states to prevent black text in Light Theme or when focused
            terminalStyle.normal.textColor = defaultTextColor;
            terminalStyle.hover.textColor = defaultTextColor;
            terminalStyle.active.textColor = defaultTextColor;
            terminalStyle.focused.textColor = defaultTextColor;
            terminalStyle.onNormal.textColor = defaultTextColor;
            terminalStyle.onHover.textColor = defaultTextColor;
            terminalStyle.onActive.textColor = defaultTextColor;
            terminalStyle.onFocused.textColor = defaultTextColor;

            if (inputStyle == null)
            {
                // Base on EditorStyles.textField but clear background to make it transparent and borderless
                inputStyle = new GUIStyle(EditorStyles.textField);
                inputStyle.normal.background = null;
                inputStyle.hover.background = null;
                inputStyle.active.background = null;
                inputStyle.focused.background = null;
                inputStyle.onNormal.background = null;
                inputStyle.onHover.background = null;
                inputStyle.onActive.background = null;
                inputStyle.onFocused.background = null;

                // Clear borders and margins to align nicely
                inputStyle.border = new RectOffset(0, 0, 0, 0);
                inputStyle.margin = new RectOffset(0, 0, 0, 0);
                inputStyle.padding = new RectOffset(0, 0, 0, 0);
                inputStyle.fixedHeight = 0;
                inputStyle.wordWrap = false;
                inputStyle.alignment = TextAnchor.UpperLeft;
            }

            Color inputTextColor = new Color(0.9f, 0.9f, 0.9f);
            inputStyle.normal.textColor = inputTextColor;
            inputStyle.hover.textColor = inputTextColor;
            inputStyle.active.textColor = inputTextColor;
            inputStyle.focused.textColor = inputTextColor;
            inputStyle.onNormal.textColor = inputTextColor;
            inputStyle.onHover.textColor = inputTextColor;
            inputStyle.onActive.textColor = inputTextColor;
            inputStyle.onFocused.textColor = inputTextColor;

            if (inputStyle.fontSize != fontSize || inputStyle.font != terminalStyle.font)
            {
                inputStyle.font = terminalStyle.font;
                inputStyle.fontSize = fontSize;
            }
        }

        // Unity's Ctrl+digit window shortcuts (Scene, Game, Inspector, ...) never fire while the terminal's
        // text input has keyboard focus, and the terminal has no use for Ctrl+digit itself. Run the menu item
        // the shortcut manager binds to the key instead, so user rebindings are followed. Unbound combinations
        // fall through to the terminal as before.
        private static bool RunEditorDigitShortcut(Event e)
        {
            if (e.type != EventType.KeyDown || !(e.control || e.command) || e.alt) return false;
            if (e.keyCode < KeyCode.Alpha0 || e.keyCode > KeyCode.Alpha9) return false;
            ShortcutModifiers modifiers = ShortcutModifiers.Action | (e.shift ? ShortcutModifiers.Shift : ShortcutModifiers.None);
            const string menuPrefix = "Main Menu/";
            IShortcutManager manager = ShortcutManager.instance;
            foreach (string id in manager.GetAvailableShortcutIds())
            {
                if (!id.StartsWith(menuPrefix, StringComparison.Ordinal)) continue;
                KeyCombination? single = null;
                int keys = 0;
                foreach (KeyCombination key in manager.GetShortcutBinding(id).keyCombinationSequence) { single = key; keys++; }
                if (keys != 1 || single.Value.keyCode != e.keyCode || single.Value.modifiers != modifiers) continue;
                string menu = id.Substring(menuPrefix.Length);
                // Opening or focusing a window from inside OnGUI can break the current GUI layout.
                EditorApplication.delayCall += () => EditorApplication.ExecuteMenuItem(menu);
                return true;
            }
            return false;
        }

        private void OnGUI()
        {
            InitStyles();
            if (RunEditorDigitShortcut(Event.current)) Event.current.Use();

            if (Event.current.rawType == EventType.MouseDown) completion.Reset();
            if (interactiveSession == null && (Event.current.type == EventType.KeyDown ||
                Event.current.rawType == EventType.MouseDown || Event.current.type == EventType.ScrollWheel))
                preservePrimaryViewport = false;

            // 2. Draw Toolbar Control Area
            DrawToolbar();

            // Draw a single dark background for the entire terminal body (log + input)
            Rect bodyRect = EditorGUILayout.BeginVertical(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            if (Event.current.type == EventType.Repaint) terminalBodySize = bodyRect.size;
            EditorGUI.DrawRect(bodyRect, new Color(0.118f, 0.118f, 0.118f));

            bool drewInteractive = interactiveSession != null;
            // A shell prompt terminal still waiting for its prompt (host starting or being built, font not measured)
            // shows only that it is starting, not the Classic Input Line's log and input line. Decided at the Layout
            // event so every event of one GUI pass draws the same controls.
            if (Event.current.type == EventType.Layout)
                startupShown = !drewInteractive && !classicInputLine && (shellPromptPending || waitingForShellDiscovery);
            if (drewInteractive)
            {
                Rect rect = GUILayoutUtility.GetRect(0, 10000, 0, 10000, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
                interactiveView.Draw(rect, terminalStyle.font, fontSize, focusedWindow == this);
            }
            else if (startupShown)
            {
                Rect rect = GUILayoutUtility.GetRect(0, 10000, 0, 10000, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
                string notice = session != null && !session.IsReady
                    ? "Starting the terminal host... (the first start after a package update builds it, which can take a few seconds)"
                    : "Starting the shell...";
                GUI.Label(new Rect(rect.x + 8, rect.y + 6, rect.width - 16, 40), notice, startupStyle ?? (startupStyle =
                    new GUIStyle(EditorStyles.label) { wordWrap = true, normal = { textColor = new Color(0.62f, 0.62f, 0.62f) } }));
            }
            else
            {
                EditorGUI.BeginDisabledGroup(waitingForShellDiscovery || (session != null && !session.IsReady));
                DrawOutputLog();
                DrawInputLine();
                EditorGUI.EndDisabledGroup();
            }

            EditorGUILayout.EndVertical();

            if (drewInteractive && interactiveView != null && interactiveView.HandleInput()) Repaint();
            // Selection auto-scroll and the second half of a click on another input row run on repaints.
            if (drewInteractive && interactiveView != null && interactiveView.NeedsRepaint) Repaint();

            // 5. Refocus input if requested (done at the end of the frame after controls are registered)
            if (focusInputPending && interactiveSession == null)
            {
                // Match the IMGUI TextField below without activating an editor-only text editor.
                if (GUI.GetNameOfFocusedControl() != "TerminalInput")
                    GUI.FocusControl("TerminalInput");
                // Reset flag only during Layout event to ensure the focus manager processes it
                if (Event.current.type == EventType.Layout)
                {
                    focusInputPending = false;
                }
            }
            UpdateInputMethod();
        }

        private static readonly GUIContent AutoScrollContent = new GUIContent("AutoScroll");
        private static readonly GUIContent ViewMenuContent = new GUIContent("View", "Font size and new tab (AutoScroll too with the classic input line)");
        // A folder icon keeps the button narrow enough that adding it does not fold the toolbar sooner than needed.
        [NonSerialized] private GUIContent explorerContent;
        private GUIContent ExplorerContent
        {
            get
            {
                if (explorerContent == null)
                {
                    Texture icon = EditorGUIUtility.IconContent("Folder Icon").image;
                    explorerContent = icon != null ? new GUIContent(icon, "Open a folder in File Explorer") : new GUIContent("Explorer", "Open a folder in File Explorer");
                }
                return explorerContent;
            }
        }
        [NonSerialized] private GUIStyle toolbarLabelStyle;

        private void DrawToolbar()
        {
            if (toolbarLabelStyle == null)
                toolbarLabelStyle = new GUIStyle(EditorStyles.miniLabel) { clipping = TextClipping.Clip, wordWrap = false };
            // Decided at the Layout event so every event of one GUI pass draws the same controls.
            if (Event.current.type == EventType.Layout) autoScrollShown = classicInputLine && interactiveSession == null;
            // 0: no AutoScroll button (shell prompt, or an app running from the classic input line).
            float autoScrollWidth = autoScrollShown ? EditorStyles.toolbarButton.CalcSize(AutoScrollContent).x : 0;
            float viewMenuWidth = EditorStyles.toolbarDropDown.CalcSize(ViewMenuContent).x;
            float explorerWidth = ExplorerContent.image != null ? TerminalToolbarLayout.ExplorerIconWidth : EditorStyles.toolbarButton.CalcSize(ExplorerContent).x;
            TerminalToolbarLayout layout = TerminalToolbarLayout.Compute(position.width, autoScrollWidth, explorerWidth, viewMenuWidth);

            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);

            if (shellOptions == null) RefreshShellOptions();
            int currentShell = Math.Max(0, Array.FindIndex(shellOptions, option => option.Id == shellType));
            EditorGUI.BeginDisabledGroup(waitingForShellDiscovery);
            int newShell = EditorGUILayout.Popup(currentShell, shellLabels, EditorStyles.toolbarDropDown, GUILayout.Width(layout.ShellWidth));
            EditorGUI.EndDisabledGroup();
            if (newShell != currentShell)
            {
                shellType = shellOptions[newShell].Id;
                EditorPrefs.SetString("UnityTerminal_ShellType", shellType);
                StartShell();
            }

            if (layout.CollapseSettings == true)
            {
                // Reserve the rect before drawing: the button uses the click event, after which
                // GUILayoutUtility.GetLastRect returns a dummy rect instead of the button's position.
                Rect viewMenuRect = GUILayoutUtility.GetRect(ViewMenuContent, EditorStyles.toolbarDropDown, GUILayout.Width(viewMenuWidth));
                if (EditorGUI.DropdownButton(viewMenuRect, ViewMenuContent, FocusType.Passive, EditorStyles.toolbarDropDown))
                    ShowViewMenu(viewMenuRect);
            }
            else
            {
                GUILayout.Space(TerminalToolbarLayout.Gap);

                // Font size
                GUILayout.Label("Font Size:", EditorStyles.miniLabel, GUILayout.Width(TerminalToolbarLayout.FontLabelWidth));
                int newFontSize = EditorGUILayout.IntSlider(fontSize, 10, 24, GUILayout.Width(TerminalToolbarLayout.FontSliderWidth));
                if (newFontSize != fontSize) SetFontSize(newFontSize);

                // Auto Scroll
                if (autoScrollShown)
                {
                    GUILayout.Space(TerminalToolbarLayout.Gap);
                    bool newAutoScroll = GUILayout.Toggle(autoScroll, AutoScrollContent, EditorStyles.toolbarButton, GUILayout.Width(autoScrollWidth));
                    if (newAutoScroll != autoScroll) SetAutoScroll(newAutoScroll);
                }
                GUILayout.Space(TerminalToolbarLayout.Gap);
            }

            // File Explorer: a folder tree from the project folder (FolderBrowserPopup), starting at the shell's
            // folder; Open shows the chosen one. Shown in narrow windows too, after the View menu.
            Rect explorerRect = GUILayoutUtility.GetRect(ExplorerContent, EditorStyles.toolbarButton, GUILayout.Width(explorerWidth));
            if (GUI.Button(explorerRect, ExplorerContent, EditorStyles.toolbarButton))
                PopupWindow.Show(explorerRect, new FolderBrowserPopup(Path.GetFullPath(Path.Combine(Application.dataPath, "..")),
                    currentWorkingDirectory, OpenInExplorer));

            GUILayout.FlexibleSpace();

            // Status labels shrink (and clip) before any button loses space. The current folder is not shown: the
            // shell prompt shows it.
            if (!string.IsNullOrEmpty(interactiveStatus))
                GUILayout.Label(new GUIContent("Interactive error", interactiveStatus), toolbarLabelStyle, GUILayout.MinWidth(0));
            if (session != null && !session.IsReady)
                GUILayout.Label("Connecting...", toolbarLabelStyle, GUILayout.MinWidth(0));

            if (layout.CollapseSettings == false) GUILayout.Space(TerminalToolbarLayout.Gap);

            // No Clear or Stop button: the shell clears with cls/clear, an app ends with Ctrl+C or its own exit
            // command, and Restart recovers a hung session.
            // Restart Shell
            EditorGUI.BeginDisabledGroup(waitingForShellDiscovery);
            if (GUILayout.Button("Restart", EditorStyles.toolbarButton, GUILayout.Width(TerminalToolbarLayout.RestartWidth)))
            {
                StartShell();
            }
            EditorGUI.EndDisabledGroup();

            // Collapsed (narrow window): the new-tab command is in the View menu instead.
            if (layout.CollapseSettings == false && GUILayout.Button(NewTabContent, EditorStyles.toolbarButton, GUILayout.Width(TerminalToolbarLayout.NewTabWidth)))
                EditorApplication.delayCall += () => OpenNewTab(this); // a new window must not open inside this OnGUI

            EditorGUILayout.EndHorizontal();
        }

        // Narrow windows move the font size and AutoScroll settings into this menu.
        private void ShowViewMenu(Rect anchor)
        {
            var menu = new GenericMenu();
            if (autoScrollShown)
            {
                menu.AddItem(AutoScrollContent, autoScroll, () => SetAutoScroll(!autoScroll));
                menu.AddSeparator("");
            }
            for (int size = 10; size <= 24; size++)
            {
                int menuSize = size;
                menu.AddItem(new GUIContent("Font Size/" + menuSize), fontSize == menuSize, () => SetFontSize(menuSize));
            }
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("New Tab"), false, () => OpenNewTab(this)); // the "+" button of the full toolbar
            menu.DropDown(anchor);
        }

        // Opens the folder itself (EditorUtility.RevealInFinder would open its parent with it selected).
        private static void OpenInExplorer(string path)
        {
            try
            {
                path = Path.GetFullPath(path);
                if (!Directory.Exists(path)) throw new DirectoryNotFoundException(path);
                if (Application.platform == RuntimePlatform.WindowsEditor)
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = false });
                else EditorUtility.RevealInFinder(path);
            }
            catch (Exception ex) { UnityEngine.Debug.LogWarning("[Terminal] Could not open the folder: " + ex.Message); }
        }

        // Font size and AutoScroll are shared by all terminal tabs: a change applies to every open one.
        private void SetFontSize(int size)
        {
            int value = Mathf.Clamp(size, 10, 24);
            EditorPrefs.SetInt("UnityTerminal_FontSize", value);
            foreach (UnityTerminalWindow terminal in SharedSettingsTargets()) { terminal.fontSize = value; terminal.Repaint(); }
        }

        private void SetAutoScroll(bool enabled)
        {
            EditorPrefs.SetBool("UnityTerminal_AutoScroll", enabled);
            foreach (UnityTerminalWindow terminal in SharedSettingsTargets()) { terminal.autoScroll = enabled; terminal.Repaint(); }
        }

        // This window (also a test window derived from it) and every real terminal tab.
        private List<UnityTerminalWindow> SharedSettingsTargets()
        {
            List<UnityTerminalWindow> targets = OpenTerminals();
            if (!targets.Contains(this)) targets.Add(this);
            return targets;
        }

        private void DrawOutputLog()
        {
            Rect viewRect = EditorGUILayout.BeginVertical(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            EditorGUI.DrawRect(viewRect, new Color(0.118f, 0.118f, 0.118f));
            // A link click must be in the visible output (window coordinates, before the scroll view's own): the
            // label also has text scrolled out of view, under the input line for example.
            bool pressInView = viewRect.Contains(Event.current.mousePosition);
            scrollPosition = EditorGUILayout.BeginScrollView(scrollPosition, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            string text = buffer.GetRichText();
            float width = Mathf.Max(1, position.width - 25);
            if (measuredVersion != buffer.Version || measuredWidth != width || measuredFontSize != fontSize)
            {
                measuredHeight = terminalStyle.CalcHeight(new GUIContent(text), width);
                measuredVersion = buffer.Version;
                measuredWidth = width;
                measuredFontSize = fontSize;
            }
            float height = Mathf.Max(measuredHeight, viewRect.height - 10);
            // Ctrl+click on an http(s) URL opens it. The URL is looked up before the label and the click is used,
            // so the label keeps its selection and focus.
            Event press = Event.current;
            bool linkClick = pressInView && press.type == EventType.MouseDown && press.button == 0 && (press.control || press.command) && !press.shift && !press.alt;
            Vector2 pressPoint = press.mousePosition;
            // As EditorGUILayout.SelectableLabel, with the rectangle kept: once the label uses the press,
            // GUILayoutUtility.GetLastRect returns a dummy one.
            Rect labelRect = EditorGUILayout.GetControlRect(false, height, terminalStyle, GUILayout.Width(width), GUILayout.Height(height));
            if (linkClick && OpenUrlAt(terminalStyle, labelRect, text, pressPoint)) press.Use();
            TrackLinkHover(press, pressInView, labelRect, text);
            EditorGUI.SelectableLabel(labelRect, text, terminalStyle);
            if (press.type == EventType.Repaint)
                foreach (Rect link in linkRects)
                {
                    EditorGUI.DrawRect(new Rect(link.x, link.yMax - 2, link.width, 1), new Color(0.31f, 0.757f, 1f));
                    EditorGUIUtility.AddCursorRect(link, MouseCursor.Link);
                }
            if (scrollToBottomPending)
            {
                scrollPosition.y = height;
                scrollToBottomPending = false;
            }
            EditorGUILayout.EndScrollView();
            Event e = Event.current;
            if (e.type == EventType.MouseDown && viewRect.Contains(e.mousePosition) && GUIUtility.hotControl == 0)
            {
                focusInputPending = true;
                Repaint();
            }
            EditorGUILayout.EndVertical();
        }

        // IMGUI's caret geometry for rich text indexes the displayed text, without its tags (a literal '<' in
        // <noparse> counts once), so the URL is looked up in that text.
        private static bool OpenUrlAt(GUIStyle style, Rect rect, string text, Vector2 point)
        {
            int start, length;
            string url = UrlAt(style, rect, text, point, out start, out length);
            if (url == null) return false;
            InteractiveTerminalView.OpenUrl(url);
            return true;
        }

        // Ctrl held over a URL in the output: it is underlined and shows the link cursor, as in the interactive
        // view. The mouse is followed by MouseMove events (wantsMouseMove), and Ctrl pressed or released without
        // moving by its key events. Recomputed when the output or the label changes under a still mouse.
        [NonSerialized] private readonly List<Rect> linkRects = new List<Rect>();
        // The mouse relative to the visible output (content position minus scroll), so a scroll under a still mouse
        // (wheel, scrollbar, auto-scroll on new output) moves it to other text.
        [NonSerialized] private Vector2 linkMouse, linkScroll;
        [NonSerialized] private bool linkHeld, linkMouseInView;
        [NonSerialized] private int linkVersion = -1;
        [NonSerialized] private Rect linkLabel;

        private void TrackLinkHover(Event e, bool inView, Rect labelRect, string text)
        {
            bool control = e.keyCode == KeyCode.LeftControl || e.keyCode == KeyCode.RightControl || e.keyCode == KeyCode.LeftCommand || e.keyCode == KeyCode.RightCommand;
            bool changed;
            if (e.type == EventType.MouseMove)
            {
                linkMouse = e.mousePosition - scrollPosition; linkMouseInView = inView; linkHeld = e.control || e.command;
                changed = true;
            }
            else if ((e.type == EventType.KeyDown || e.type == EventType.KeyUp) && control)
            {
                linkHeld = e.type == EventType.KeyDown;
                changed = true;
            }
            // Layout has only a placeholder label rectangle.
            else if (e.type == EventType.Layout) return;
            else if (e.type == EventType.Repaint) changed = linkHeld && (linkVersion != buffer.Version || linkLabel != labelRect || linkScroll != scrollPosition);
            // Any other event without Ctrl (a click, a key) ends it: Ctrl may have been released outside the window.
            else { changed = linkHeld && !(e.control || e.command); if (changed) linkHeld = false; }
            if (!changed) return;
            int before = linkRects.Count;
            Rect firstBefore = before > 0 ? linkRects[0] : default(Rect);
            linkRects.Clear();
            linkVersion = buffer.Version; linkLabel = labelRect; linkScroll = scrollPosition;
            int start, length;
            if (linkHeld && linkMouseInView && UrlAt(terminalStyle, labelRect, text, linkMouse + scrollPosition, out start, out length) != null)
                AddLinkRects(terminalStyle, labelRect, new GUIContent(text), start, length, linkRects);
            if (e.type != EventType.Repaint && (linkRects.Count != before || (before > 0 && linkRects[0] != firstBefore))) Repaint();
        }

        // One rectangle per screen line the characters [start, start + length) of the displayed text cover.
        private static void AddLinkRects(GUIStyle style, Rect rect, GUIContent content, int start, int length, List<Rect> rects)
        {
            float glyph = style.CalcSize(new GUIContent("M")).x - style.padding.horizontal;
            Vector2 at = style.GetCursorPixelPosition(rect, content, start);
            for (int i = start; i < start + length; i++)
            {
                Vector2 next = style.GetCursorPixelPosition(rect, content, i + 1);
                float right = Mathf.Approximately(next.y, at.y) ? next.x : at.x + glyph;
                int last = rects.Count - 1;
                if (last >= 0 && Mathf.Approximately(rects[last].y, at.y)) rects[last] = Rect.MinMaxRect(rects[last].xMin, at.y, right, at.y + style.lineHeight);
                else rects.Add(Rect.MinMaxRect(at.x, at.y, right, at.y + style.lineHeight));
                at = next;
            }
        }

        // The http(s) URL whose characters are under the point, or null; start and length locate it in the
        // displayed text.
        private static string UrlAt(GUIStyle style, Rect rect, string text, Vector2 point, out int start, out int length)
        {
            start = length = 0;
            var content = new GUIContent(text);
            string shown = RichToPlain(text);
            if (!rect.Contains(point) || shown.Length == 0) return null;
            // The last character that starts at or before the point in reading order. GUIStyle.GetCursorStringIndex
            // is not used: after its first call it maps the same point to wrong characters (seen in Unity 6000.3).
            float lineHeight = style.lineHeight;
            int low = 0, high = shown.Length - 1, index = -1;
            while (low <= high)
            {
                int middle = (low + high) / 2;
                Vector2 at = style.GetCursorPixelPosition(rect, content, middle);
                bool before = at.y + lineHeight <= point.y || (at.y <= point.y && at.x <= point.x);
                if (before) { index = middle; low = middle + 1; } else high = middle - 1;
            }
            // Only a point on the character itself counts (not the empty space around the text, past a line's
            // end, or outside the label).
            if (index < 0 || shown[index] == '\n') return null;
            Vector2 left = style.GetCursorPixelPosition(rect, content, index), next = style.GetCursorPixelPosition(rect, content, index + 1);
            float right = Mathf.Approximately(next.y, left.y) ? next.x : left.x + style.CalcSize(new GUIContent("M")).x - style.padding.horizontal;
            if (point.y < left.y || point.y >= left.y + style.lineHeight || point.x < left.x - 1 || point.x > right + 1) return null;
            return TerminalInput.FindUrl(shown, index, out start, out length);
        }

        // TerminalBuffer.GetRichText's text as displayed: without its tags. Every literal '<' there is inside
        // <noparse>, so any other '<' starts a tag.
        internal static string RichToPlain(string rich)
        {
            const string Open = "<noparse>", Close = "</noparse>";
            var plain = new StringBuilder(rich.Length);
            for (int i = 0; i < rich.Length; )
            {
                if (string.CompareOrdinal(rich, i, Open, 0, Open.Length) == 0)
                {
                    int close = rich.IndexOf(Close, i + Open.Length, StringComparison.Ordinal);
                    if (close < 0) close = rich.Length;
                    plain.Append(rich, i + Open.Length, close - i - Open.Length);
                    i = Math.Min(rich.Length, close + Close.Length);
                }
                else if (rich[i] == '<')
                {
                    int end = rich.IndexOf('>', i);
                    i = end < 0 ? rich.Length : end + 1;
                }
                else plain.Append(rich[i++]);
            }
            return plain.ToString();
        }

        private void DrawInputLine()
        {
            EditorGUILayout.BeginHorizontal();

            string promptSymbol = ShellCatalog.IsPowerShell(shellType) ? "PS> " : "> ";
            GUILayout.Label(promptSymbol, terminalStyle, GUILayout.Width(30));

            // Let every control register its real geometry and ID before consuming custom keys.
            // A Used event makes GUILayout return dummy rectangles and may change control IDs.
            float lineHeight = Mathf.Max(fontSize + 2, inputStyle.lineHeight);
            int lines = 1;
            foreach (char c in currentInput) if (c == '\n') lines++;
            float maxHeight = Mathf.Max(lineHeight, Mathf.Min(lineHeight * 8, position.height * 0.4f));
            Rect inputRect = GUILayoutUtility.GetRect(0, 10000, Mathf.Min(lines * lineHeight, maxHeight),
                Mathf.Min(lines * lineHeight, maxHeight), GUILayout.ExpandWidth(true));
            Event inputEvent = Event.current.type == EventType.KeyDown || Event.current.type == EventType.KeyUp
                ? new Event(Event.current) : null;
            string previousInput = currentInput;
            int previousCursor = inputCursorIndex, previousSelection = inputSelectIndex;
            if (GUI.GetNameOfFocusedControl() == "TerminalInput" && GUIUtility.keyboardControl != 0)
            {
                var previousEditor = (TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl);
                previousCursor = previousEditor.cursorIndex; previousSelection = previousEditor.selectIndex;
            }
            inputComposition.BeginEvent();

            GUI.SetNextControlName("TerminalInput");
            // Use the same IMGUI TextEditor state as completion and caret updates.
            string newInput = GUI.TextArea(inputRect, currentInput, inputStyle);
            EditorGUI.BeginDisabledGroup(string.IsNullOrWhiteSpace(newInput) || session == null || !session.IsReady);
            bool runInteractive = GUILayout.Button(new GUIContent("Interactive", "Run this command in an interactive terminal (Ctrl+Enter). Exit or Stop returns to PowerShell."),
                EditorStyles.miniButton, GUILayout.Width(85));
            EditorGUI.EndDisabledGroup();
            
            // Filter out any literal tab characters inserted by Unity's TextField to keep currentInput clean
            string cleanInput = newInput.Replace("\t", "");
            if (cleanInput != currentInput) completion.Reset();
            currentInput = cleanInput;
            // Enter may finish composition inside TextField. It must not also submit the command.
            bool composing = inputComposition.ConsumesNavigation(inputEvent ?? Event.current);
            if (inputEvent != null)
            {
                bool returnText = inputEvent.type == EventType.KeyDown && inputEvent.keyCode == KeyCode.None &&
                    (inputEvent.character == '\r' || inputEvent.character == '\n');
                if (returnText)
                {
                    // IME can emit a separate return character as well as the physical key.
                    // Physical Enter below owns submission/newline; this is only its text tail.
                    RemoveControlLineBreak(previousInput);
                    Event.current.Use();
                }
                else if (composing)
                {
                    if (inputEvent.type == EventType.KeyDown && IsEnter(inputEvent)) RemoveControlLineBreak(previousInput);
                    Event.current.Use();
                }
                else
                {
                    if (inputEvent.type == EventType.KeyDown &&
                        (IsEnter(inputEvent) || inputEvent.keyCode == KeyCode.Tab || inputEvent.character == '\t') &&
                        GUI.GetNameOfFocusedControl() == "TerminalInput")
                    {
                        // TextArea edits Enter/Tab itself. Apply our key policy once,
                        // using the selection from before the native control handled the key.
                        currentInput = previousInput;
                        var editor = (TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl);
                        editor.text = currentInput;
                        editor.cursorIndex = Mathf.Clamp(previousCursor, 0, currentInput.Length);
                        editor.selectIndex = Mathf.Clamp(previousSelection, 0, currentInput.Length);
                    }
                    HandleKeyboardEvents(inputEvent);
                }
            }
            if (runInteractive && !composing) SubmitInput(true);
            if (pendingCaret >= 0 && GUI.GetNameOfFocusedControl() == "TerminalInput")
            {
                TextEditor editor = (TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl);
                editor.text = currentInput;
                editor.cursorIndex = Mathf.Clamp(pendingCaret, 0, currentInput.Length);
                editor.selectIndex = pendingSelection < 0 ? editor.cursorIndex : Mathf.Clamp(pendingSelection, 0, currentInput.Length);
                pendingCaret = -1;
                pendingSelection = -1;
            }
            if (GUI.GetNameOfFocusedControl() == "TerminalInput")
            {
                TextEditor editor = (TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl);
                inputCursorIndex = editor.cursorIndex;
                inputSelectIndex = editor.selectIndex;
            }

            EditorGUILayout.EndHorizontal();
        }


        private void HandleKeyboardEvents(Event e)
        {
            // Only process keyboard input events (prevents Event.Use() error during Layout/Repaint)
            if (e.type != EventType.KeyDown && e.type != EventType.KeyUp)
                return;
            
            // Check if input field is focused
            if (GUI.GetNameOfFocusedControl() == "TerminalInput")
            {
                // Within a multiline draft, the native editor owns vertical caret movement.
                if (currentInput.IndexOf('\n') >= 0 && (e.keyCode == KeyCode.UpArrow || e.keyCode == KeyCode.DownArrow)) return;
                // Reset autocomplete if any key other than Tab, UpArrow, DownArrow is pressed
                if (e.type == EventType.KeyDown)
                {
                    if (e.keyCode != KeyCode.Tab && e.character != '\t' && 
                        e.keyCode != KeyCode.UpArrow && e.keyCode != KeyCode.DownArrow && 
                        e.keyCode != KeyCode.None)
                    {
                        completion.Reset();
                    }
                    else if (e.keyCode == KeyCode.None && e.character != '\0' && e.character != '\t')
                    {
                        completion.Reset();
                    }
                }

                // 1. Enter Key: Send Command
                if (IsEnter(e))
                {
                    if (e.type == EventType.KeyDown)
                    {
                        if (e.shift && !e.control && !e.command && !e.alt) InsertInputLineBreak();
                        else SubmitInput(e.control || e.command);
                    }
                    Event.current.Use(); // Consume the live event after the input control is registered.
                    Repaint();
                }
                
                // 2. Up Arrow: History Previous
                else if (e.keyCode == KeyCode.UpArrow)
                {
                    if (e.type == EventType.KeyDown)
                    {
                        if (commandHistory.Count > 0)
                        {
                            if (historyIndex < commandHistory.Count - 1)
                            {
                                historyIndex++;
                                currentInput = commandHistory[commandHistory.Count - 1 - historyIndex];
                                pendingCaret = currentInput.Length;
                                pendingSelection = -1;
                                completion.Reset();
                            }
                        }
                    }
                    Event.current.Use();
                    Repaint();
                }
                
                // 3. Down Arrow: History Next
                else if (e.keyCode == KeyCode.DownArrow)
                {
                    if (e.type == EventType.KeyDown)
                    {
                        if (historyIndex > 0)
                        {
                            historyIndex--;
                            currentInput = commandHistory[commandHistory.Count - 1 - historyIndex];
                        }
                        else if (historyIndex == 0)
                        {
                            historyIndex = -1;
                            currentInput = "";
                        }
                        completion.Reset();
                        pendingCaret = currentInput.Length;
                        pendingSelection = -1;
                    }
                    Event.current.Use();
                    Repaint();
                }
                
                // 4. Tab Key: Smart File System Autocomplete
                else if (e.keyCode == KeyCode.Tab || e.character == '\t')
                {
                    if (e.type == EventType.KeyDown)
                    {
                        HandleTabComplete();
                        Repaint();
                    }
                    Event.current.Use(); // Stop Tab navigation after registering the input control.
                }
            }
        }

        private void HandleTabComplete()
        {
            TextEditor editor = (TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl);
            string completed;
            int caret;
            if (completion.TryComplete(currentInput, editor.cursorIndex, currentWorkingDirectory, shellType, out completed, out caret))
            {
                currentInput = completed;
                editor.text = completed;
                editor.cursorIndex = editor.selectIndex = caret;
                pendingCaret = caret;
                pendingSelection = -1;
            }
        }

        private static bool IsEnter(Event e) { return e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter; }

        private void RemoveControlLineBreak(string previousInput)
        {
            // TextArea can commit a syllable AND insert Enter. Keep the committed text,
            // removing only a newline in the newly inserted part, not an existing line.
            int prefix = 0, suffix = 0;
            while (prefix < previousInput.Length && prefix < currentInput.Length && previousInput[prefix] == currentInput[prefix]) prefix++;
            while (suffix < previousInput.Length - prefix && suffix < currentInput.Length - prefix &&
                previousInput[previousInput.Length - suffix - 1] == currentInput[currentInput.Length - suffix - 1]) suffix++;
            int end = currentInput.Length - suffix;
            if (end <= prefix) return;
            int newline = Mathf.Max(currentInput.LastIndexOf('\n', end - 1, end - prefix), currentInput.LastIndexOf('\r', end - 1, end - prefix));
            if (newline < 0) return;
            int count = 1;
            if (currentInput[newline] == '\n' && newline > prefix && currentInput[newline - 1] == '\r') { newline--; count = 2; }
            var editor = (TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl);
            int cursor = editor.cursorIndex, selection = editor.selectIndex;
            currentInput = currentInput.Remove(newline, count);
            editor.text = currentInput;
            pendingCaret = Mathf.Clamp(cursor > newline ? Mathf.Max(newline, cursor - count) : cursor, 0, currentInput.Length);
            pendingSelection = Mathf.Clamp(selection > newline ? Mathf.Max(newline, selection - count) : selection, 0, currentInput.Length);
        }

        private void InsertInputLineBreak()
        {
            var editor = (TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl);
            int start = Mathf.Clamp(Mathf.Min(editor.cursorIndex, editor.selectIndex), 0, currentInput.Length);
            int end = Mathf.Clamp(Mathf.Max(editor.cursorIndex, editor.selectIndex), 0, currentInput.Length);
            currentInput = currentInput.Substring(0, start) + "\n" + currentInput.Substring(end);
            pendingCaret = start + 1;
            pendingSelection = -1;
            historyIndex = -1;
            completion.Reset();
        }

        private void SubmitInput(bool forceInteractive)
        {
            if (ExecuteCommand(currentInput, forceInteractive))
            {
                currentInput = "";
                pendingCaret = 0;
                pendingSelection = -1;
                completion.Reset();
            }
            focusInputPending = true;
            Repaint();
        }

        private bool SendCommand(string command) { return ExecuteCommand(command, false); }

        private bool ExecuteCommand(string command, bool forceInteractive)
        {
            if (string.IsNullOrWhiteSpace(command)) return false;
            if (forceInteractive || TerminalInput.IsCodexCommand(command) || TerminalInput.IsInteractiveWslCommand(command))
            {
                if (!StartInteractive(command)) return false;
                AddCommandHistory(command);
                if (primaryViewState.Input == command)
                {
                    // Enter consumed the launch command; return to its now-empty prompt.
                    primaryViewState.Input = "";
                    primaryViewState.Cursor = primaryViewState.Selection = 0;
                    primaryViewState.HistoryIndex = -1;
                }
                return true;
            }
            interactiveStatus = null;
            string trimmed = command.Trim();
            if (string.Equals(trimmed, "clear", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "cls", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Clear-Host", StringComparison.OrdinalIgnoreCase))
            {
                // Redirected PowerShell has no console cursor for Clear-Host to move.
                // Clear our display and the host buffer without invoking its RawUI.
                AddCommandHistory(command);
                ClearTerminalBuffer();
                return true;
            }
            string error = "The shell session is not running. Use Restart to start a new session.";
            if (session == null || !session.TrySend(command, out error))
            {
                AppendSystemMessage("\n[System Error] " + error + "\n");
                Repaint();
                return false;
            }
            classicShellInput = true;
            AddCommandHistory(command);
            return true;
        }

        private void AddCommandHistory(string command)
        {
            if (commandHistory.Count == 0 || commandHistory[commandHistory.Count - 1] != command)
            {
                commandHistory.Add(command);
                if (commandHistory.Count > 200) commandHistory.RemoveAt(0);
            }
            historyIndex = -1;
        }

        private void RefreshShellOptions()
        {
            shellOptions = ShellCatalog.GetOptions(out shellCatalogRevision);
            shellLabels = Array.ConvertAll(shellOptions, option => option.Label);
        }
    }
}
