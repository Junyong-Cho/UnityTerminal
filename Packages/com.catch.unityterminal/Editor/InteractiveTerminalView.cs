using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace UnityTerminal
{
    internal sealed class InteractiveTerminalView
    {
        private readonly TerminalScreen screen;
        private GUIStyle textStyle;
        private GUIStyle compositionStyle;
        private Event inputEvent;
        private string committedText;
        // committedText came from the IME finishing a composition (TerminalComposition.FromIme).
        private bool committedByIme;
        private bool composing;
        private readonly TerminalComposition composition = new TerminalComposition();
        private float cellWidth = 8, cellHeight = 16;
        private Font measuredFont;
        private int measuredFontSize;
        private float measuredPixelScale;
        private Rect bounds;
        private int control;
        // IMGUI control IDs are positional: when the controls drawn before this view change (the toolbar
        // switches layout at a width threshold), the input control gets a new ID while
        // GUIUtility.keyboardControl keeps the old one, and every key was dropped until Stop.
        // The view therefore owns focus by name, not by ID.
        private bool ownsFocus = true;
        private int scrollBack;
        private float scrollRemainder;
        private bool scrollingApplication;
        private int selectionStart = -1, selectionEnd = -1;
        private ScreenCell[][] selectionLines;
        private bool selecting;
        private string status;
        public Action<string> Send;
        // Set from the launch command (TerminalInput.UsesAltEnterForNewline): Shift+Enter sends ESC CR, unless the app
        // turned on the kitty keyboard protocol (then CSI-u, see TerminalInput.EncodeShiftEnter).
        public bool AltEnterNewline;
        public Action<int, int> Resize;

        public InteractiveTerminalView(TerminalScreen screen) { this.screen = screen; }

        // Called when the window loses focus: a forwarded mouse gesture cannot finish there either.
        public void ResetComposition() { composition.Reset(); EndForwardedGesture(true); }

        [Serializable] internal sealed class ViewState
        {
            public int ScrollBack, SelectionStart, SelectionEnd;
            public bool SelectionWord; // picked by double click: a selection even when one cell wide
            // The selection snapshot. JsonUtility cannot store jagged arrays, so rows are flattened into
            // SnapshotCells with SnapshotRowLengths. With SnapshotDocument, the rows are the part of the
            // document snapshot that spans the selection and the visible rows; SelectionStart/End are cells
            // in those rows and SnapshotBottomGap is how many document lines were below the last saved row.
            // ScrollBack always counts up from the bottom of the whole (live) document. Without it (state
            // saved before scrolling selections existed) the rows are exactly the visible screen.
            public bool SnapshotDocument;
            public int SnapshotBottomGap;
            public int SnapshotColumns;
            public int[] SnapshotRowLengths;
            public ScreenCell[] SnapshotCells;
        }

        internal ViewState CaptureState()
        {
            var state = new ViewState { ScrollBack = scrollBack, SelectionStart = selectionStart, SelectionEnd = selectionEnd, SelectionWord = WordSelection && HasSelection };
            if (HasSelection == true && SnapshotActive == true)
            {
                int columns = screen.Columns, top = DocumentTop;
                int first = Math.Min(Math.Min(selectionStart, selectionEnd) / columns, top);
                int last = Math.Min(selectionLines.Length - 1, Math.Max(Math.Max(selectionStart, selectionEnd) / columns, top + screen.Rows - 1));
                int count = last - first + 1, total = 0;
                for (int y = first; y <= last; y++) total += selectionLines[y].Length;
                state.SnapshotDocument = true;
                state.SnapshotColumns = columns;
                state.SelectionStart = selectionStart - first * columns; state.SelectionEnd = selectionEnd - first * columns;
                state.SnapshotBottomGap = selectionGap + (selectionLines.Length - 1 - last);
                state.SnapshotRowLengths = new int[count];
                state.SnapshotCells = new ScreenCell[total];
                int offset = 0;
                for (int y = 0; y < count; y++)
                {
                    ScreenCell[] line = selectionLines[first + y];
                    state.SnapshotRowLengths[y] = line.Length;
                    Array.Copy(line, 0, state.SnapshotCells, offset, line.Length);
                    offset += line.Length;
                }
            }
            return state;
        }

        internal void RestoreState(ViewState state)
        {
            selecting = false;
            selectionLines = null;
            selectionStart = selectionEnd = -1;
            wordAnchorStart = wordAnchorEnd = -1;
            scrollBack = Mathf.Clamp(state.ScrollBack, 0, screen.HistoryCount);
            if (state.SelectionStart < 0 || (state.SelectionStart == state.SelectionEnd && !state.SelectionWord)) return;
            // Rebuilding the snapshot from the current screen would select text that arrived after
            // the user's selection; without the saved snapshot, drop the selection instead.
            if (RestoreSnapshot(state) == false) return;
            int last = screen.Columns * selectionLines.Length - 1;
            selectionStart = Mathf.Clamp(state.SelectionStart, -1, last); selectionEnd = Mathf.Clamp(state.SelectionEnd, -1, last);
            if (state.SelectionWord && selectionStart >= 0) { wordAnchorStart = Math.Min(selectionStart, selectionEnd); wordAnchorEnd = Math.Max(selectionStart, selectionEnd); }
            // Old format: the rows were the visible screen at that scrollBack, so the lines below them are
            // exactly scrollBack lines of the live document.
            selectionGap = Math.Max(0, state.SnapshotDocument ? state.SnapshotBottomGap : state.ScrollBack);
            scrollBack = Mathf.Clamp(state.ScrollBack, MinSnapshotScroll, MaxSnapshotScroll);
            if (HasSelection == false) selectionLines = null;
        }

        private bool RestoreSnapshot(ViewState state)
        {
            int[] lengths = state.SnapshotRowLengths;
            ScreenCell[] cells = state.SnapshotCells;
            if (lengths == null || cells == null) return false;
            if (state.SnapshotColumns != screen.Columns) return false;
            if (state.SnapshotDocument ? lengths.Length < screen.Rows : lengths.Length != screen.Rows) return false;
            var lines = new ScreenCell[lengths.Length][];
            int offset = 0;
            for (int y = 0; y < lengths.Length; y++)
            {
                if (lengths[y] < 0 || offset + lengths[y] > cells.Length) return false;
                var line = new ScreenCell[lengths[y]];
                Array.Copy(cells, offset, line, 0, line.Length);
                // JsonUtility stores a null string as "". "" is real only on wide-glyph continuation
                // cells (Width 0); elsewhere restore null so Copy and Paint treat the cell as blank.
                for (int x = 0; x < line.Length; x++)
                    if (line[x].Width != 0 && line[x].Text == "") line[x].Text = null;
                lines[y] = line;
                offset += line.Length;
            }
            if (offset != cells.Length) return false;
            selectionLines = lines; selectionColumns = screen.Columns;
            return true;
        }

        internal static Vector2 MeasureCellSize(Font font, int fontSize)
        {
            var style = new GUIStyle { font = font, fontSize = fontSize, richText = false, wordWrap = false };
            return MeasureCellSize(style);
        }

        private static Vector2 MeasureCellSize(GUIStyle style)
        {
            // Measure advances, excluding per-label rounding/padding. A long sample also
            // avoids accumulating a rounded single-character width across the row.
            float width = (style.CalcSize(new GUIContent(new string('M', 33))).x - style.CalcSize(new GUIContent("M")).x) / 32;
            return new Vector2(Mathf.Max(1, width), Mathf.Max(style.fontSize + 3, style.lineHeight));
        }

        internal static Vector2Int MeasureGridSize(Vector2 area, Vector2 cell)
        {
            return new Vector2Int(Mathf.Clamp(Mathf.FloorToInt((area.x - 8) / cell.x), 2, 500),
                Mathf.Clamp(Mathf.FloorToInt((area.y - 22) / cell.y), 2, 300));
        }

        public void Draw(Rect rect, Font font, int fontSize, bool windowFocused)
        {
            bounds = rect;
            lastWindowFocused = windowFocused;
            if (Event.current.type == EventType.Repaint && scrollBack == 0) { TrackCursorReach(); TrackInputRows(); FinishPendingClick(); }
            // Sample before this event's TextField and focus recovery run: both can change focus, which
            // would hide a lost-focus state from the diagnostics and the input trace.
            preKeyboardControl = GUIUtility.keyboardControl;
            preOwnsFocus = ownsFocus;
            focusRecovered = false;
            Event current = Event.current;
            if (current.type == EventType.MouseDown && current.button == 1 && rect.Contains(current.mousePosition))
                diagnosticsAtClick = BuildDiagnostics();
            if (textStyle == null) textStyle = new GUIStyle { clipping = TextClipping.Clip, wordWrap = false, richText = false, alignment = TextAnchor.UpperLeft };
            textStyle.font = font;
            textStyle.fontSize = fontSize;
            textStyle.fontStyle = FontStyle.Normal;
            if (measuredFont != font || measuredFontSize != fontSize || measuredPixelScale != EditorGUIUtility.pixelsPerPoint)
            {
                Vector2 cell = MeasureCellSize(textStyle);
                cellWidth = cell.x; cellHeight = cell.y;
                measuredFont = font; measuredFontSize = fontSize; measuredPixelScale = EditorGUIUtility.pixelsPerPoint;
            }
            if (Event.current.type == EventType.Repaint)
            {
                Vector2Int grid = MeasureGridSize(rect.size, new Vector2(cellWidth, cellHeight));
                int columns = grid.x, rows = grid.y;
                if (columns != screen.Columns || rows != screen.Rows)
                {
                    if (Resize != null) Resize(columns, rows);
                    screen.Resize(columns, rows);
                    selectionStart = selectionEnd = -1;
                }
                Paint(windowFocused);
            }
            // A real IMGUI text control handles IME composition and Unicode commits. Only
            // committed text is forwarded; application navigation keys use the captured event.
            inputEvent = Event.current.type == EventType.KeyDown || Event.current.type == EventType.KeyUp ||
                Event.current.type == EventType.ValidateCommand || Event.current.type == EventType.ExecuteCommand ||
                Event.current.type == EventType.MouseDown || Event.current.type == EventType.MouseDrag ||
                Event.current.type == EventType.MouseUp ? new Event(Event.current) : null;
            // A release outside the window arrives as an ignored event (type Ignore, rawType MouseUp). Read it as
            // the release, or a drag that left the window would keep selecting and auto-scrolling after it.
            if (inputEvent == null && Event.current.rawType == EventType.MouseUp && (selecting || forwardedButton >= 0))
                inputEvent = new Event(Event.current) { type = EventType.MouseUp };
            if (compositionStyle == null) compositionStyle = new GUIStyle { clipping = TextClipping.Clip, richText = false, wordWrap = false };
            compositionStyle.font = font;
            compositionStyle.fontSize = fontSize;
            compositionStyle.normal.textColor = Rgb(0xd4d4d4);
            GUI.SetNextControlName("InteractiveTerminal");
            // The input position, not the cursor of a state caught mid-redraw (CompositionCell).
            Vector2Int input = CompositionCell(EditorApplication.timeSinceStartup);
            Rect cursorCell = GetCellRect(input.x, input.y);
            Rect compositionRect = new Rect(rect.x + cursorCell.x, rect.y + cursorCell.y,
                Mathf.Max(160, rect.width - 8 - input.x * cellWidth), cellHeight);
            composition.BeginEvent();
            Color caretColor = GUI.skin.settings.cursorColor;
            try
            {
                // This control receives IME text; the VT cursor below represents the app.
                // Keep Unity's caret only while its composition text is actually visible.
                if (Input.compositionString.Length == 0 || inputCursorHidden || scrollBack != 0)
                    GUI.skin.settings.cursorColor = Color.clear;
                committedText = GUI.TextField(compositionRect, "", compositionStyle);
            }
            finally { GUI.skin.settings.cursorColor = caretColor; }
            composing = composition.ConsumesNavigation(inputEvent ?? Event.current);
            committedByIme = composition.FromIme;
            if (Event.current.type != EventType.Layout) KeepKeyboardFocus(windowFocused);
            if (GUI.GetNameOfFocusedControl() == "InteractiveTerminal")
            {
                control = GUIUtility.keyboardControl;
                if (committedText.Length > 0)
                {
                    var editor = (TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), control);
                    editor.text = "";
                    editor.cursorIndex = editor.selectIndex = 0;
                }
            }
        }

        // Called after the input control is drawn in this event. If focus is on the old ID of this
        // control (the ID shifted) or on nothing, take it back by name. If another control took focus
        // (a different, non-zero ID), the user moved focus on purpose: give up ownership until the
        // next click inside the view.
        private void KeepKeyboardFocus(bool windowFocused)
        {
            if (GUI.GetNameOfFocusedControl() == "InteractiveTerminal") { ownsFocus = true; return; }
            int focused = GUIUtility.keyboardControl;
            // Before the first grab (control == 0) focus may still be on the primary input field.
            if (control != 0 && focused != 0 && focused != control) ownsFocus = false;
            if (ownsFocus == true && (windowFocused == true || control == 0))
            {
                GUI.FocusControl("InteractiveTerminal");
                focusRecovered = control != 0;
            }
        }

        private void Paint(bool windowFocused)
        {
            EditorGUI.DrawRect(bounds, Rgb(0x1e1e1e));
            EndGestureIfReleased();
            UpdateAutoScroll();
            scrollBack = SnapshotActive ? Mathf.Clamp(scrollBack, MinSnapshotScroll, MaxSnapshotScroll) : Mathf.Clamp(scrollBack, 0, screen.HistoryCount);
            // BeginClip adds no control ID, so repaint-only drawing cannot shift the input ID.
            GUI.BeginClip(bounds);
            for (int y = 0; y < screen.Rows; y++)
            {
                ScreenCell[] line = SelectionLine(y);
                for (int x = 0; x < Math.Min(screen.Columns, line.Length); )
                {
                    ScreenCell cell = line[x];
                    if (cell.Width == 0) { x++; continue; }
                    int width = Math.Max(1, cell.Width);
                    int count = width;
                    string text = cell.Text ?? " ";
                    bool selected = Selected(x, y);
                    // Unity adds spacing to synthetic bold/italic text, even for a mono
                    // font. Keep styled glyphs on individual cells without stretching them.
                    if (width == 1 && text.Length == 1 && text[0] < 127 && !cell.Style.Bold && !cell.Style.Italic)
                    {
                        var run = new StringBuilder(text);
                        while (x + count < Math.Min(screen.Columns, line.Length))
                        {
                            ScreenCell next = line[x + count];
                            if (next.Width != 1 || next.Text == null || next.Text.Length != 1 || next.Text[0] >= 127 ||
                                !cell.Style.Equals(next.Style) || selected != Selected(x + count, y)) break;
                            run.Append(next.Text); count++;
                        }
                        text = run.ToString();
                    }
                    int foreground = cell.Style.Foreground < 0 ? 0xd4d4d4 : cell.Style.Foreground;
                    int background = cell.Style.Background < 0 ? 0x1e1e1e : cell.Style.Background;
                    if (cell.Style.Inverse) { int swap = foreground; foreground = background; background = swap; }
                    if (cell.Style.Dim) foreground = Halfway(foreground, background);   // faint: placeholders, suggestions
                    if (selected) { foreground = 0xffffff; background = 0x264f78; }
                    var area = new Rect(4 + x * cellWidth, 2 + y * cellHeight, count * cellWidth, cellHeight);
                    if (background != 0x1e1e1e) EditorGUI.DrawRect(area, Rgb(background));
                    textStyle.fontStyle = cell.Style.Bold ? (cell.Style.Italic ? FontStyle.BoldAndItalic : FontStyle.Bold) : cell.Style.Italic ? FontStyle.Italic : FontStyle.Normal;
                    textStyle.normal.textColor = Rgb(foreground);
                    GUI.Label(area, text, textStyle);
                    if (cell.Style.Underline) EditorGUI.DrawRect(new Rect(area.x, area.yMax - 2, area.width, 1), Rgb(foreground));
                    x += count;
                }
            }
            if (linkHover)
            {
                // Recomputed on each repaint: the output under a still mouse may have changed or scrolled.
                UpdateLinkHover(linkMouse, true);
                foreach (Vector2Int at in linkCells)
                {
                    var cellArea = new Rect(4 + at.x * cellWidth, 2 + at.y * cellHeight, cellWidth, cellHeight);
                    EditorGUI.DrawRect(new Rect(cellArea.x, cellArea.yMax - 2, cellArea.width, 1), Rgb(0x4fc1ff));
                    EditorGUIUtility.AddCursorRect(cellArea, MouseCursor.Link);
                }
            }
            bool blinkingCursor = screen.CursorShape == 0 || screen.CursorShape == 1 || screen.CursorShape == 3 || screen.CursorShape == 5;
            if (!HasSelection && scrollBack == 0 && screen.CursorVisible && windowFocused && GUIUtility.keyboardControl == control &&
                Input.compositionString.Length == 0 && (!blinkingCursor || (int)(EditorApplication.timeSinceStartup * 2) % 2 == 0))
            {
                EditorGUI.DrawRect(GetCursorPaintRect(), new Color(0.8f, 0.8f, 0.8f, 0.45f));
            }
            textStyle.fontStyle = FontStyle.Normal;
            textStyle.normal.textColor = new Color(0.65f, 0.65f, 0.65f);
            string footer = scrollBack > 0 ? "Scrollback " + scrollBack + "/" + (SnapshotActive ? MaxSnapshotScroll : screen.HistoryCount) + "   Type to return to latest output" :
                HasSelection ? "Ctrl+C / Ctrl+Shift+C copy   Right-click for Copy" : "Ctrl+C interrupt   Ctrl+V paste   Ctrl+Shift+C copy";
            GUI.Label(new Rect(4, bounds.height - 19, bounds.width - 8, 19), status ?? footer, textStyle);
            GUI.EndClip();
        }

        private Rect GetCursorCellRect() { return GetCellRect(screen.CursorX, screen.CursorY); }

        private Rect GetCellRect(int x, int y)
        {
            ScreenCell cell = screen.GetLine(y)[x];
            return new Rect(4 + x * cellWidth, 2 + y * cellHeight, Math.Max(1, cell.Width) * cellWidth, cellHeight);
        }

        // Where IME composition (Korean being composed) and the IME window go: the input position, i.e. where the app
        // last showed its cursor. Apps hide the cursor while they redraw (Claude: ESC[?25l, redraw ending on the status
        // line, move to the input, ESC[?25h), and a state sent in the middle has the hidden cursor wherever the redraw
        // was; composing there would jump away from the input. The position starts over when the page (main/alternate)
        // or the size changes, where the old one means nothing.
        // Every applied state is observed (ObserveCursor, called by the window for each state ApplyScreen applies), not
        // only the last one before drawing: states often arrive in batches of "redraw done, cursor shown" followed by
        // "next redraw, cursor hidden", and the shown one must count. A cursor no state showed for longer than a redraw
        // (an app that keeps it hidden) is followed again, but never while Korean is being composed: the composition
        // stays where it started.
        private const double HiddenCursorSettleSeconds = 0.3;
        private int anchorX = -1, anchorY = -1, anchorColumns, anchorRows;
        private bool anchorAlternate;
        private double cursorHiddenSince = -1;
        // The app keeps its cursor hidden (longer than a redraw): no composition caret either.
        private bool inputCursorHidden;

        // Takes the screen's current state into the input position (see above). now: EditorApplication.timeSinceStartup.
        internal void ObserveCursor(double now)
        {
            bool stale = anchorX < 0 || anchorAlternate != screen.Alternate || anchorColumns != screen.Columns || anchorRows != screen.Rows;
            if (screen.CursorVisible) cursorHiddenSince = -1;
            else if (cursorHiddenSince < 0) cursorHiddenSince = now;
            bool settledHidden = cursorHiddenSince >= 0 && now - cursorHiddenSince >= HiddenCursorSettleSeconds;
            inputCursorHidden = settledHidden;
            bool composingNow = composing || Input.compositionString.Length > 0;
            if (screen.CursorVisible || stale || (settledHidden && !composingNow))
            {
                anchorX = screen.CursorX; anchorY = screen.CursorY;
                anchorAlternate = screen.Alternate; anchorColumns = screen.Columns; anchorRows = screen.Rows;
            }
        }

        internal Vector2Int CompositionCell(double now)
        {
            ObserveCursor(now);
            return new Vector2Int(Mathf.Clamp(anchorX, 0, screen.Columns - 1), Mathf.Clamp(anchorY, 0, screen.Rows - 1));
        }

        private Rect GetCursorPaintRect()
        {
            Rect cursor = GetCursorCellRect();
            if (screen.CursorShape >= 5) cursor.width = Mathf.Max(1, 1 / EditorGUIUtility.pixelsPerPoint);
            if (screen.CursorShape == 3 || screen.CursorShape == 4) { cursor.y = cursor.yMax - 2; cursor.height = 2; }
            return cursor;
        }

        // Called after the window has finished registering all GUILayout controls.
        // Recent input decisions for Tools > Unity Terminal > Capture Diagnostics: for each key, click,
        // command or IME commit, what arrived, the focus/IME state, and what (if anything) reached the app.
        private struct InputTrace
        {
            public DateTime Time;
            public EventType Type;
            public KeyCode Key;
            public char Character;
            public EventModifiers Modifiers;
            public int KeyboardControl, Control;
            public bool OwnsFocus, FocusRecovered, Composing, Handled;
            public string Committed, Sent;
        }
        private const int InputTraceLimit = 256;
        private readonly InputTrace[] inputTrace = new InputTrace[InputTraceLimit];
        private int inputTraceNext, inputTraceCount;
        private bool tracingInput;
        // Focus state at the start of Draw (before focus recovery), and whether this event recovered focus.
        private int preKeyboardControl;
        private bool preOwnsFocus, focusRecovered;
        private string sentThisEvent;

        public bool HandleInput()
        {
            Event source = inputEvent ?? Event.current;
            bool traced = source.type == EventType.KeyDown || source.type == EventType.MouseDown ||
                source.type == EventType.ExecuteCommand || string.IsNullOrEmpty(committedText) == false;
            if (traced == false) return HandleInputCore();
            var entry = new InputTrace
            {
                Time = DateTime.Now, Type = source.type, Key = source.keyCode, Character = source.character, Modifiers = source.modifiers,
                KeyboardControl = preKeyboardControl, Control = control, OwnsFocus = preOwnsFocus, FocusRecovered = focusRecovered,
                Composing = composing, Committed = committedText
            };
            sentThisEvent = null;
            tracingInput = true;
            try { entry.Handled = HandleInputCore(); }
            finally { tracingInput = false; }
            entry.Sent = sentThisEvent;
            inputTrace[inputTraceNext] = entry;
            inputTraceNext = (inputTraceNext + 1) % InputTraceLimit;
            if (inputTraceCount < InputTraceLimit) inputTraceCount++;
            return entry.Handled;
        }

        internal string DumpInputTrace()
        {
            var text = new StringBuilder();
            int start = (inputTraceNext - inputTraceCount + InputTraceLimit) % InputTraceLimit;
            for (int i = 0; i < inputTraceCount; i++)
            {
                InputTrace entry = inputTrace[(start + i) % InputTraceLimit];
                text.Append(entry.Time.ToString("HH:mm:ss.fff")).Append(' ').Append(entry.Type)
                    .Append(" key=").Append(entry.Key).Append(" char=").Append((int)entry.Character).Append(" mods=").Append(entry.Modifiers)
                    .Append(" kb=").Append(entry.KeyboardControl).Append(" control=").Append(entry.Control).Append(" owns=").Append(entry.OwnsFocus).Append(" recovered=").Append(entry.FocusRecovered)
                    .Append(" composing=").Append(entry.Composing).Append(" committed=[").Append(TerminalDiagnostics.Escape(entry.Committed))
                    .Append("] handled=").Append(entry.Handled).Append(" sent=").Append(entry.Sent == null ? "none" : "[" + TerminalDiagnostics.Escape(entry.Sent) + "]")
                    .AppendLine();
            }
            return text.ToString();
        }

        // The view's current lines (or the selection snapshot shown instead), then the scrollback.
        internal string DumpScreen()
        {
            var text = new StringBuilder();
            text.AppendLine("visible rows (scrollBack=" + scrollBack + ", showing " + (selectionLines != null && (selecting || HasSelection) ? "selection snapshot" : "live screen") + "):");
            for (int y = 0; y < screen.Rows; y++) text.Append(y.ToString("00")).Append("| ").AppendLine(TerminalScreen.LineText(SelectionLine(y)).TrimEnd());
            text.AppendLine("live screen rows:");
            for (int y = 0; y < screen.Rows; y++) text.Append(y.ToString("00")).Append("| ").AppendLine(TerminalScreen.LineText(screen.GetLine(y)).TrimEnd());
            text.AppendLine("scrollback (" + screen.HistoryCount + " lines, oldest first):");
            for (int i = screen.HistoryCount; i > 0; i--) text.AppendLine(TerminalScreen.LineText(screen.GetLine(0, i)).TrimEnd());
            return text.ToString();
        }

        private bool HandleInputCore()
        {
            Event e = Event.current;
            // The IME TextField may consume mouse events before this handler runs.
            Event mouse = inputEvent ?? e;
            // Link underline: follows the mouse while Ctrl is held (the window sends MouseMove events), and Ctrl
            // pressed or released over a URL without moving.
            if (e.type == EventType.MouseMove) return UpdateLinkHover(e.mousePosition, e.control || e.command);
            if ((e.type == EventType.KeyDown || e.type == EventType.KeyUp) && IsControlKey(e.keyCode) && UpdateLinkHover(linkMouse, e.type == EventType.KeyDown))
                return true;
            if (linkHover && !(e.control || e.command) && e.type != EventType.Repaint && e.type != EventType.Layout) UpdateLinkHover(linkMouse, false);
            if (mouse.type == EventType.MouseDown && bounds.Contains(mouse.mousePosition))
            {
                // Focus by name: the saved ID may be stale after the controls before the view changed.
                ownsFocus = true;
                GUI.FocusControl("InteractiveTerminal");
                if (GUI.GetNameOfFocusedControl() == "InteractiveTerminal") control = GUIUtility.keyboardControl;
                EndForwardedGesture(true); // a gesture whose release never arrived (focus lost, other window)
                string url = mouse.button == 0 && (mouse.control || mouse.command) && !mouse.shift && !mouse.alt ? UrlAt(CellAt(mouse.mousePosition), null) : null;
                if (url != null)
                {
                    OpenUrl(url);
                    e.Use(); return true;
                }
                if (ForwardsMouse(mouse))
                {
                    // Unity buttons 0 left, 1 right, 2 middle -> xterm 0, 2, 1. The right button goes to the app too:
                    // Codex copies its selection on a right click. Shift + right click opens the terminal's menu.
                    forwardedButton = mouse.button == 1 ? 2 : mouse.button == 2 ? 1 : 0;
                    forwardedUnityButton = mouse.button;
                    forwardedCell = CellAt(mouse.mousePosition); forwardedPosition = mouse.mousePosition;
                    forwardedSgr = screen.SgrMouse;
                    selectionStart = selectionEnd = -1; selectionLines = null;
                    SendMouse(forwardedButton, false, false, mouse, forwardedCell, forwardedSgr);
                    GUIUtility.hotControl = control;
                }
                else if (mouse.button == 1)
                {
                    var menu = new GenericMenu();
                    // Without a selection Copy takes the whole screen; say so (in an app that selects text itself,
                    // its selection is copied by the app, not here).
                    menu.AddItem(new GUIContent(HasSelection ? "Copy" : "Copy Screen"), false, Copy);
                    menu.AddItem(new GUIContent("Paste"), false, Paste);
                    menu.AddSeparator("");
                    menu.AddItem(new GUIContent("Copy diagnostics"), false, () => { GUIUtility.systemCopyBuffer = diagnosticsAtClick; });
                    menu.ShowAsContext();
                }
                else if (mouse.button == 0)
                {
                    clickModifiers = mouse.modifiers;
                    clickDragged = false;
                    clickCount = mouse.clickCount;
                    selecting = true;
                    SnapshotSelection();
                    dragPosition = mouse.mousePosition; autoScrollTime = 0;
                    selectionStart = selectionEnd = ToDocument(CellAt(mouse.mousePosition));
                    wordAnchorStart = wordAnchorEnd = -1;
                    if (mouse.clickCount == 2)
                    {
                        // Double click: select the word under the mouse (the first click already moved the cursor).
                        // The word stays selected while dragging; the selection then grows by whole words.
                        int start, end;
                        DocumentWord(selectionStart, out start, out end);
                        wordAnchorStart = selectionStart = start; wordAnchorEnd = selectionEnd = end;
                        clickDragged = true; // a word selection is never a cursor click
                    }
                    GUIUtility.hotControl = control;
                }
                e.Use(); return true;
            }
            if (forwardedButton >= 0 && (mouse.type == EventType.MouseDrag || mouse.type == EventType.MouseUp))
            {
                // The app stopped asking for the mouse (or left the alternate screen) mid-gesture: it no longer
                // owns it, so the rest of the gesture is dropped instead of being typed into what follows.
                if (!AppWantsMouse) { EndForwardedGesture(false); e.Use(); return true; }
                // Past the edges the cell is clamped to the first or last row, as other terminals do; apps that
                // select text (Codex) scroll their own view while the mouse is held there.
                int cell = CellAt(mouse.mousePosition); forwardedPosition = mouse.mousePosition;
                if (mouse.type == EventType.MouseUp)
                {
                    SendMouse(forwardedButton, true, false, mouse, cell, forwardedSgr);
                    forwardedButton = -1; GUIUtility.hotControl = 0;
                }
                else if (screen.MouseTracking >= 1002 && cell != forwardedCell)
                {
                    forwardedCell = cell;
                    SendMouse(forwardedButton, false, true, mouse, cell, forwardedSgr);
                }
                e.Use(); return true;
            }
            if (selecting && mouse.type == EventType.MouseDrag)
            {
                dragPosition = mouse.mousePosition;
                ExtendSelection(ToDocument(CellAt(mouse.mousePosition)));
                UpdateAutoScroll();
                e.Use(); return true;
            }
            if (selecting && mouse.type == EventType.MouseUp)
            {
                // Convert while the snapshot still defines the document origin: once selecting ends, a plain
                // click (no selection) has no snapshot and DocumentTop would be 0.
                int viewCell = ToView(selectionEnd);
                selecting = false; GUIUtility.hotControl = 0; AutoScrolling = false;
                if (!HasSelection) { selectionLines = null; MoveCursorToClick(viewCell); }
                e.Use(); return true;
            }
            if (e.type == EventType.ScrollWheel && selecting && SnapshotActive)
            {
                // Wheel while the button is held: scroll the snapshot and keep extending the selection.
                ScrollWheel(e.delta.y, true);
                e.Use(); return true;
            }
            if (e.type == EventType.ScrollWheel && bounds.Contains(e.mousePosition) && ForwardsMouse(e))
            {
                ForwardWheel(e);
                e.Use(); return true;
            }
            if (e.type == EventType.ScrollWheel && bounds.Contains(e.mousePosition))
            {
                ScrollWheel(e.delta.y, false);
                e.Use(); return true;
            }
            if (control == 0 || GUIUtility.keyboardControl != control) return false;
            EditorGUIUtility.editingTextField = true;
            Event original = inputEvent ?? e;
            if ((original.type == EventType.ValidateCommand || original.type == EventType.ExecuteCommand) && (original.commandName == "Paste" || original.commandName == "Copy"))
            {
                if (original.type == EventType.ExecuteCommand) { if (original.commandName == "Paste") Paste(); else Copy(); }
                e.Use(); return true;
            }
            if (!composing && original.type == EventType.KeyDown && original.shift && !original.control && !original.alt && !original.command &&
                (original.keyCode == KeyCode.Return || original.keyCode == KeyCode.KeypadEnter))
            {
                // Preserve the modified key instead of forwarding a raw return produced
                // by TextField. Newline-only paste is discarded by some terminal apps.
                SendText(TerminalInput.EncodeShiftEnter(AltEnterNewline, screen.ApplicationCursor, screen.KeyboardFlags));
                e.Use(); return true;
            }
            // IME commits can arrive independently of a navigation KeyDown. Never forward
            // composition editing keys (including the Enter that accepts a syllable).
            // Text from a shortcut (Ctrl, Alt, Cmd) is not the user's typing, except the IME's commit of the syllable being
            // composed when Alt or the Windows key (Unity's Cmd) is pressed: the Korean IME finishes it then (Alt+Tab, Win),
            // and that text arrives with the modifier's event. Ctrl stays excluded: a Ctrl+V paste goes through Paste below.
            if (!string.IsNullOrEmpty(committedText) && (inputEvent == null ||
                (!inputEvent.control && (!(inputEvent.alt || inputEvent.command) || committedByIme))))
            {
                SendText(committedText);
                if (e.type != EventType.Layout && e.type != EventType.Repaint) e.Use();
                return true;
            }
            if (composing) { if (inputEvent != null) e.Use(); return inputEvent != null; }
            if (inputEvent == null) return false;
            Event keyEvent = inputEvent;
            if (keyEvent.type == EventType.KeyUp) { e.Use(); return true; }
            if (keyEvent.type != EventType.KeyDown) return false;
            if (ScrollHistoryKey(keyEvent)) { e.Use(); return true; }
            if ((keyEvent.control || keyEvent.command) && keyEvent.keyCode == KeyCode.V) { Paste(); e.Use(); return true; }
            if ((keyEvent.control || keyEvent.command) && keyEvent.keyCode == KeyCode.C && (keyEvent.shift || HasSelection))
            { Copy(); e.Use(); return true; }
            TerminalKey key = MapKey(keyEvent.keyCode);
            char character = keyEvent.character;
            if (keyEvent.control && character == '\0' && keyEvent.keyCode >= KeyCode.A && keyEvent.keyCode <= KeyCode.Z)
                character = (char)('a' + (int)keyEvent.keyCode - (int)KeyCode.A);
            string text = key == TerminalKey.Character && !keyEvent.control && !keyEvent.alt ? null :
                TerminalInput.Encode(key, character, keyEvent.shift, keyEvent.alt, keyEvent.control, screen.ApplicationCursor);
            if (text != null) SendText(text);
            e.Use(); return true;
        }

        // Diagnostics for an intermittent "keys do nothing" state: right-click > Copy diagnostics copies
        // the state captured at the click (focus, IME composition, selection/scroll, last input, session).
        public Func<string> SessionDiagnostics;
        private string diagnosticsAtClick = "";
        private DateTime lastSendUtc;
        private int sendCount;
        private bool lastWindowFocused;

        internal string BuildDiagnostics()
        {
            var text = new StringBuilder();
            text.AppendLine("Unity Terminal interactive diagnostics " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            text.AppendLine("focus ownsFocus=" + ownsFocus + " control=" + control + " keyboardControl=" + GUIUtility.keyboardControl +
                " focusedName=[" + GUI.GetNameOfFocusedControl() + "] windowFocused=" + lastWindowFocused);
            text.AppendLine("ime composing=" + composing + " compositionString=[" + Input.compositionString + "] mode=" + Input.imeCompositionMode +
                " " + composition.Describe());
            text.AppendLine("view scrollBack=" + scrollBack + "/" + screen.HistoryCount + " selection=" + selectionStart + ".." + selectionEnd +
                " selecting=" + selecting + " snapshot=" + (selectionLines != null) + " status=[" + (status ?? "") + "] altEnterNewline=" + AltEnterNewline + " keyboardFlags=" + screen.KeyboardFlags);
            text.AppendLine("screen " + screen.Columns + "x" + screen.Rows + " version=" + screen.Version + " alternate=" + screen.Alternate +
                " cursor=" + screen.CursorX + "," + screen.CursorY + " visible=" + screen.CursorVisible + " appCursor=" + screen.ApplicationCursor +
                " title=[" + screen.Title + "]");
            text.AppendLine("input sent=" + sendCount + " last=" + (sendCount == 0 ? "never" : (DateTime.UtcNow - lastSendUtc).TotalMilliseconds.ToString("0") + "ms ago"));
            if (SessionDiagnostics != null)
            {
                try { text.AppendLine(SessionDiagnostics()); }
                catch (Exception ex) { text.AppendLine("session diagnostics failed: " + ex.Message); }
            }
            return text.ToString();
        }

        // Click (no drag) on the cursor's row moves the app's cursor there with Left/Right keys; see
        // TerminalInput.CursorMoveKeys. Clicks elsewhere (menus, output, other composer lines), with a
        // modifier, double clicks, while scrolled back or composing send nothing.
        private EventModifiers clickModifiers;
        private int clickCount;
        private bool clickDragged;
        // Typed trailing spaces on the cursor row (blank on screen), so a click can reach them; see
        // TerminalInput.TrailingSpaces. EchoWindow: how long after input the screen may still be catching up.
        private readonly TerminalInput.TrailingSpaces trailing = new TerminalInput.TrailingSpaces();
        private DateTime lastInputUtc = DateTime.MinValue;
        private static readonly TimeSpan EchoWindow = TimeSpan.FromSeconds(1);

        private void TrackCursorReach()
        {
            DateTime now = DateTime.UtcNow;
            trailing.OnRepaint(screen.CursorY, screen.CursorX, screen.GetLine(screen.CursorY), now - lastInputUtc >= EchoWindow);
        }

        private void TrackSentInput(string text)
        {
            if (text.Length == 0) return;
            pendingClickRow = -1; // any input after a click on another row replaces its pending Left/Right
            lastInputUtc = DateTime.UtcNow;
            trailing.OnSent(text);
        }

        private void MoveCursorToClick(int cell)
        {
            if (cell < 0 || clickDragged || clickCount > 1 || (clickModifiers & (EventModifiers.Shift | EventModifiers.Control | EventModifiers.Alt | EventModifiers.Command)) != 0) return;
            if (scrollBack != 0 || screen.CursorVisible == false || composing || Input.compositionString.Length > 0) return;
            int row = cell / screen.Columns, column = cell % screen.Columns;
            int top, bottom, startColumn;
            bool block = TerminalInput.InputBlock(r => screen.GetLine(r), screen.Rows, screen.CursorY, out top, out bottom, out startColumn);
            // A Codex-style input may continue below a blank row: extend to the lowest row the cursor rested on
            // (InputBlock ignores this for a bordered input and never goes past a rule).
            if (block && top == inputRowsTop && inputRowsBottomSeen > bottom)
                block = TerminalInput.InputBlock(r => screen.GetLine(r), screen.Rows, screen.CursorY, inputRowsBottomSeen, out top, out bottom, out startColumn);
            if (row != screen.CursorY)
            {
                // Another row of a multi-line input: Up/Down to it (these apps move by visual row and keep the
                // column), then finish on that row with Left/Right once the app shows the cursor there.
                if (!block || row < top || row > bottom) return;
                var vertical = new StringBuilder();
                string key = TerminalInput.Encode(row < screen.CursorY ? TerminalKey.Up : TerminalKey.Down, '\0', false, false, false, screen.ApplicationCursor);
                for (int i = Math.Abs(row - screen.CursorY); i > 0; i--) vertical.Append(key);
                pendingClickRow = -1;
                SendText(vertical.ToString());
                pendingClickRow = row; pendingClickColumn = Math.Max(column, startColumn);
                pendingClickUntil = DateTime.UtcNow + PendingClickTimeout;
                return;
            }
            // Left of the input start (prompt or continuation indent): Left there would leave the row.
            if (block) column = Math.Max(column, startColumn);
            string keys = TerminalInput.CursorMoveKeys(screen.GetLine(row), screen.CursorX, column, screen.ApplicationCursor, row == trailing.Row ? TerminalInput.TextEnd(screen.GetLine(row), screen.CursorX) + trailing.Count : -1);
            if (keys.Length > 0) SendText(keys);
        }

        // Lowest input row the cursor has rested on, for the input whose prompt row is inputRowsTop. The
        // screen alone cannot tell a blank row inside a Codex input from the blank row under it (its status
        // line is indented like input), but every row the user typed was visited by the cursor. Codex keeps
        // its input above a fixed status area and grows it upward, so as long as the prompt row stays put the
        // input's last row does too; a different prompt row (more or fewer rows, new output) starts over.
        // Only a cursor row held for StableCursor counts, so a cursor passing through while the app redraws
        // does not.
        private int inputRowsTop = -1, inputRowsBottomSeen = -1, stableCursorRow = -1;
        private DateTime stableCursorSince;
        private static readonly TimeSpan StableCursor = TimeSpan.FromMilliseconds(100);

        private void TrackInputRows()
        {
            int row = screen.CursorY;
            DateTime now = DateTime.UtcNow;
            if (row != stableCursorRow) { stableCursorRow = row; stableCursorSince = now; return; }
            if (now - stableCursorSince < StableCursor) return;
            int top, bottom, startColumn;
            if (!TerminalInput.InputBlock(r => screen.GetLine(r), screen.Rows, row, out top, out bottom, out startColumn)) { inputRowsTop = -1; return; }
            if (top != inputRowsTop) { inputRowsTop = top; inputRowsBottomSeen = row; }
            else if (row > inputRowsBottomSeen) inputRowsBottomSeen = row;
        }

        // Second half of a click on another input row: the Up/Down keys were sent; when the cursor shows up
        // on the target row and input has been quiet briefly (the app has finished redrawing), send the
        // Left/Right keys for the column. Any other input, or no arrival within the timeout, cancels it.
        private int pendingClickRow = -1, pendingClickColumn;
        private DateTime pendingClickUntil;
        private static readonly TimeSpan PendingClickTimeout = TimeSpan.FromSeconds(1.5), PendingClickQuiet = TimeSpan.FromMilliseconds(120);
        public bool NeedsRepaint { get { return AutoScrolling || pendingClickRow >= 0 || selecting || forwardedButton >= 0; } }

        private void FinishPendingClick()
        {
            if (pendingClickRow < 0) return;
            DateTime now = DateTime.UtcNow;
            if (now > pendingClickUntil || scrollBack != 0 || HasSelection) { pendingClickRow = -1; return; }
            if (screen.CursorY != pendingClickRow || now - lastInputUtc < PendingClickQuiet) return;
            int row = pendingClickRow, column = pendingClickColumn;
            pendingClickRow = -1;
            string keys = TerminalInput.CursorMoveKeys(screen.GetLine(row), screen.CursorX, column, screen.ApplicationCursor);
            if (keys.Length > 0) SendText(keys);
        }

        private void SendText(string text)
        {
            sendCount++;
            lastSendUtc = DateTime.UtcNow;
            if (tracingInput == true) sentThisEvent = sentThisEvent == null ? text : sentThisEvent + text;
            TrackSentInput(text);
            scrollRemainder = 0;
            scrollBack = 0; selectionStart = selectionEnd = -1; status = null;
            if (Send != null) Send(text);
        }

        private void ScrollWheel(float delta, bool extendSelection)
        {
            if (delta == 0 || float.IsNaN(delta) || float.IsInfinity(delta)) return;
            if (extendSelection)
            {
                if (scrollingApplication || (scrollRemainder != 0 && Mathf.Sign(delta) != Mathf.Sign(scrollRemainder))) scrollRemainder = 0;
                scrollingApplication = false;
                scrollRemainder += delta * 3;
                int lines = (int)scrollRemainder;
                scrollRemainder -= lines;
                if (lines != 0) ScrollSelection(-lines);
                return;
            }
            bool application = screen.Alternate;
            // Alternate-screen apps own their history. Page keys let the existing app
            // scroll it without requiring a new host or changing its terminal protocol.
            float amount = application ? Mathf.Clamp(delta, -1, 1) : delta * 3;
            if (application != scrollingApplication || (scrollRemainder != 0 && Mathf.Sign(amount) != Mathf.Sign(scrollRemainder)))
                scrollRemainder = 0;
            scrollingApplication = application;
            scrollRemainder += amount;
            int steps = (int)scrollRemainder;
            scrollRemainder -= steps;
            if (steps == 0) return;
            selectionStart = selectionEnd = -1;
            if (application)
                SendText(TerminalInput.Encode(steps < 0 ? TerminalKey.PageUp : TerminalKey.PageDown, '\0', false, false, false, screen.ApplicationCursor));
            else
                scrollBack = Mathf.Clamp(scrollBack - steps, 0, screen.HistoryCount);
        }

        private bool ScrollHistoryKey(Event key)
        {
            if (screen.Alternate || !key.shift || key.control || key.alt || key.command) return false;
            int page = Mathf.Max(1, screen.Rows - 1);
            switch (key.keyCode)
            {
                case KeyCode.PageUp: scrollBack = Mathf.Min(screen.HistoryCount, scrollBack + page); break;
                case KeyCode.PageDown: scrollBack = Mathf.Max(0, scrollBack - page); break;
                case KeyCode.Home: scrollBack = screen.HistoryCount; break;
                case KeyCode.End: scrollBack = 0; break;
                default: return false;
            }
            scrollRemainder = 0;
            selectionStart = selectionEnd = -1;
            return true;
        }

        private static TerminalKey MapKey(KeyCode key)
        {
            switch (key)
            {
                case KeyCode.Return: case KeyCode.KeypadEnter: return TerminalKey.Enter;
                case KeyCode.Backspace: return TerminalKey.Backspace;
                case KeyCode.Tab: return TerminalKey.Tab;
                case KeyCode.Escape: return TerminalKey.Escape;
                case KeyCode.UpArrow: return TerminalKey.Up;
                case KeyCode.DownArrow: return TerminalKey.Down;
                case KeyCode.LeftArrow: return TerminalKey.Left;
                case KeyCode.RightArrow: return TerminalKey.Right;
                case KeyCode.Home: return TerminalKey.Home;
                case KeyCode.End: return TerminalKey.End;
                case KeyCode.Insert: return TerminalKey.Insert;
                case KeyCode.Delete: return TerminalKey.Delete;
                case KeyCode.PageUp: return TerminalKey.PageUp;
                case KeyCode.PageDown: return TerminalKey.PageDown;
                default:
                    return key >= KeyCode.F1 && key <= KeyCode.F12 ? TerminalKey.F1 + (key - KeyCode.F1) : TerminalKey.Character;
            }
        }

        // Mouse forwarding. An app that asked for mouse reports (Codex: DECSET 1003 + 1006) and draws in the
        // alternate screen gets the mouse, as in other terminals: it selects and scrolls its own history, which
        // the terminal does not have there. Claude Code also asks for mouse reports but uses the normal screen,
        // so it keeps the terminal's selection, click-to-move and double click. Shift + mouse is always the
        // terminal's own: selection, and Shift + right click for the context menu.
        // A forwarded gesture (press .. release) keeps the report form it started with.
        private int forwardedButton = -1, forwardedCell = -1;
        private bool forwardedSgr;
        private float wheelRemainder;
        // One wheel report per notch: Unity reports a notch as delta 3 (lines); smaller deltas (touchpads,
        // high-resolution wheels) add up until they make a notch.
        private const float WheelNotch = 3f;

        private bool AppWantsMouse { get { return screen.MouseTracking != 0 && screen.Alternate; } }

        private bool ForwardsMouse(Event mouse)
        {
            return AppWantsMouse && scrollBack == 0 && !mouse.shift;
        }

        private void SendMouse(int button, bool release, bool motion, Event mouse, int cell, bool sgr)
        {
            SendText(TerminalInput.EncodeMouse(button, release, motion, false, mouse != null && mouse.alt,
                mouse != null && (mouse.control || mouse.command), cell % screen.Columns, cell / screen.Columns, sgr));
        }

        // Ends a forwarded gesture whose release did not reach us (focus lost, a new press). The app is sent the
        // release only while it still asks for the mouse; otherwise the gesture is just dropped.
        private void EndForwardedGesture(bool releaseIfOwned)
        {
            if (forwardedButton < 0) return;
            if (releaseIfOwned && AppWantsMouse) SendMouse(forwardedButton, true, false, null, Math.Max(0, forwardedCell), forwardedSgr);
            forwardedButton = -1;
            if (GUIUtility.hotControl == control && control != 0) GUIUtility.hotControl = 0;
        }

        // A release outside the window may never reach this view (Unity can hand it to the window under the
        // mouse, or deliver it ignored), which left a drag selecting and auto-scrolling, or an app's drag held,
        // after the button was up. Each repaint during a gesture checks the button itself and ends the gesture
        // the way a release would. Only while the mouse was last seen outside the view: inside it the release
        // event does arrive, and a repaint can run between the button going up and that MouseUp, which must
        // still finish a plain click (click-to-move). Tests replace ButtonHeld; off Windows it reads as held.
        internal Func<int, bool> ButtonHeld = NativeButtonHeld;
        private int forwardedUnityButton;
        private Vector2 forwardedPosition;

        private void EndGestureIfReleased()
        {
            if (selecting && !bounds.Contains(dragPosition) && !ButtonHeld(0))
            {
                selecting = false; AutoScrolling = false; autoScrollTime = 0;
                if (GUIUtility.hotControl == control && control != 0) GUIUtility.hotControl = 0;
                if (!HasSelection) selectionLines = null;
            }
            if (forwardedButton >= 0 && !bounds.Contains(forwardedPosition) && !ButtonHeld(forwardedUnityButton)) EndForwardedGesture(true);
        }

        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);

        private static bool NativeButtonHeld(int unityButton)
        {
            if (Application.platform != RuntimePlatform.WindowsEditor) return true;
            // GetAsyncKeyState reads physical buttons; Unity's are logical (swapped for left-handed mice).
            bool swapped = GetSystemMetrics(23) != 0; // SM_SWAPBUTTON
            int key = unityButton == 2 ? 0x04 : (unityButton == 1) != swapped ? 0x02 : 0x01;
            return (GetAsyncKeyState(key) & 0x8000) != 0;
        }

        private void ForwardWheel(Event e)
        {
            float delta = e.delta.y;
            if (delta == 0 || float.IsNaN(delta) || float.IsInfinity(delta)) return;
            if (wheelRemainder != 0 && Mathf.Sign(delta) != Mathf.Sign(wheelRemainder)) wheelRemainder = 0;
            wheelRemainder += delta / WheelNotch;
            int steps = (int)wheelRemainder;
            if (steps == 0) return;
            wheelRemainder -= steps;
            int cell = CellAt(e.mousePosition);
            for (int i = Math.Min(Math.Abs(steps), 10); i > 0; i--) SendMouse(steps < 0 ? 64 : 65, false, false, e, cell, screen.SgrMouse);
        }

        // Links: Ctrl+click on an http(s) URL in the output opens it (Cmd on macOS), as in other terminals; a
        // plain click keeps moving the cursor, selecting, or going to an app that takes the mouse. With Ctrl held
        // the URL under the mouse is underlined and shows the link cursor. A long URL the app wrapped onto the
        // next rows is one link: a row whose text reaches its last two columns continues at the first non-blank
        // cell of the next row (apps indent the continuation a little).
        internal static Action<string> OpenUrl = url => Application.OpenURL(url);
        private const int UrlRowReach = 8;
        private readonly List<Vector2Int> linkCells = new List<Vector2Int>();
        private Vector2 linkMouse;
        private bool linkHover;

        private string UrlAt(int cell, List<Vector2Int> cells)
        {
            int x = cell % screen.Columns, y = cell / screen.Columns;
            int first = y, last = y;
            while (first > 0 && y - first < UrlRowReach && RowContinues(first - 1)) first--;
            while (last < screen.Rows - 1 && last - y < UrlRowReach && RowContinues(last)) last++;
            var text = new StringBuilder();
            var at = new List<Vector2Int>();
            int target = -1;
            for (int row = first; row <= last; row++)
            {
                ScreenCell[] line = SelectionLine(row);
                int from = row == first ? 0 : FirstText(line), to = row == last ? Math.Min(screen.Columns, line.Length) : LastText(line) + 1;
                for (int column = Math.Max(0, from); column < to; column++)
                {
                    if (line[column].Width == 0) continue;
                    string glyph = string.IsNullOrEmpty(line[column].Text) ? " " : line[column].Text;
                    int span = Math.Max(1, line[column].Width);
                    if (row == y && x >= column && x < column + span) target = text.Length;
                    foreach (char c in glyph) { text.Append(c); at.Add(new Vector2Int(column, row)); }
                }
            }
            int start = 0, length = 0;
            string url = target < 0 ? null : TerminalInput.FindUrl(text.ToString(), target, out start, out length);
            if (url == null) return null;
            if (cells != null) for (int i = start; i < start + length; i++) if (i == start || at[i] != at[i - 1]) cells.Add(at[i]);
            return url;
        }

        private bool RowContinues(int row)
        {
            ScreenCell[] line = SelectionLine(row), next = SelectionLine(row + 1);
            int end = LastText(line), begin = FirstText(next);
            return end >= screen.Columns - 2 && begin >= 0 && begin <= 4;
        }

        private static int FirstText(ScreenCell[] line)
        {
            for (int x = 0; x < line.Length; x++) if (line[x].Width != 0 && !TerminalInput.Blank(line[x].Text)) return x;
            return -1;
        }

        private static int LastText(ScreenCell[] line)
        {
            for (int x = line.Length - 1; x >= 0; x--) if (line[x].Width != 0 && !TerminalInput.Blank(line[x].Text)) return x;
            return -1;
        }

        private static bool IsControlKey(KeyCode key)
        {
            return key == KeyCode.LeftControl || key == KeyCode.RightControl || key == KeyCode.LeftCommand || key == KeyCode.RightCommand;
        }

        // Tracks the URL under the mouse while Ctrl is held; true when what is underlined changed.
        private bool UpdateLinkHover(Vector2 mouse, bool held)
        {
            linkMouse = mouse;
            int before = linkCells.Count;
            Vector2Int firstBefore = before > 0 ? linkCells[0] : default(Vector2Int);
            linkCells.Clear();
            linkHover = held && bounds.Contains(mouse) && UrlAt(CellAt(mouse), linkCells) != null;
            if (!linkHover) linkCells.Clear();
            return linkCells.Count != before || (before > 0 && linkCells[0] != firstBefore);
        }

        private int CellAt(Vector2 mouse)
        {
            int x = Mathf.Clamp(Mathf.FloorToInt((mouse.x - bounds.x - 4) / cellWidth), 0, screen.Columns - 1);
            int y = Mathf.Clamp(Mathf.FloorToInt((mouse.y - bounds.y - 2) / cellHeight), 0, screen.Rows - 1);
            return y * screen.Columns + x;
        }
        // A word picked by double click is a selection even when it is one cell wide (start == end).
        private bool HasSelection { get { return selectionStart >= 0 && (selectionStart != selectionEnd || WordSelection); } }

        // While selecting, the view shows a snapshot of the whole document (scrollback history and the
        // screen) taken at the mouse press, so the text stays stable while the app redraws and the user can
        // scroll (wheel, or dragging past the top/bottom edge) to select beyond the visible rows. Selection
        // cells are document cells: line * Columns + column. scrollBack always counts lines up from the bottom
        // of the whole live document, so it stays right once the selection ends. A snapshot restored after a
        // script reload may hold only part of the document: selectionGap lines of it were below its last row.
        private void SnapshotSelection()
        {
            int history = screen.HistoryCount;
            selectionLines = new ScreenCell[history + screen.Rows][];
            for (int y = 0; y < selectionLines.Length; y++)
                selectionLines[y] = (ScreenCell[])screen.GetLine(y, history).Clone();
            selectionColumns = screen.Columns;
            selectionGap = 0;
        }
        private int selectionColumns, selectionGap;
        private bool SnapshotActive
        {
            get { return (selecting || HasSelection) && selectionLines != null && selectionLines.Length >= screen.Rows && selectionColumns == screen.Columns; }
        }
        // The scrollBack range the snapshot can show: its bottom rows at the minimum, its first rows at the maximum.
        private int MinSnapshotScroll { get { return selectionGap; } }
        private int MaxSnapshotScroll { get { return selectionGap + selectionLines.Length - screen.Rows; } }
        private int DocumentTop { get { return SnapshotActive ? MaxSnapshotScroll - Mathf.Clamp(scrollBack, MinSnapshotScroll, MaxSnapshotScroll) : 0; } }
        private int ToDocument(int viewCell) { return viewCell < 0 ? viewCell : viewCell + DocumentTop * screen.Columns; }
        private int ToView(int documentCell) { return documentCell < 0 ? documentCell : documentCell - DocumentTop * screen.Columns; }
        private ScreenCell[] SelectionLine(int y)
        {
            return SnapshotActive ? selectionLines[Mathf.Clamp(DocumentTop + y, 0, selectionLines.Length - 1)] : screen.GetLine(y, scrollBack);
        }
        private bool Selected(int x, int y)
        {
            int cell = (DocumentTop + y) * screen.Columns + x;
            return HasSelection && cell >= Math.Min(selectionStart, selectionEnd) && cell <= Math.Max(selectionStart, selectionEnd);
        }

        // Auto-scroll while the mouse is held past the top or bottom edge. MouseDrag events stop when the
        // mouse stops moving, so the repaint timer drives it; AutoScrolling asks the window to keep repainting.
        private Vector2 dragPosition;
        private double autoScrollTime;
        private float autoScrollRemainder;
        public bool AutoScrolling { get; private set; }

        private void UpdateAutoScroll()
        {
            AutoScrolling = false;
            if (!selecting || !SnapshotActive || MaxSnapshotScroll == MinSnapshotScroll) { autoScrollTime = 0; return; }
            float top = bounds.y + 2, bottom = bounds.y + 2 + screen.Rows * cellHeight;
            float overshoot = dragPosition.y < top ? dragPosition.y - top : dragPosition.y > bottom ? dragPosition.y - bottom : 0;
            if (overshoot == 0) { autoScrollTime = 0; autoScrollRemainder = 0; return; }
            int direction = overshoot < 0 ? 1 : -1; // up the document = more scrollBack
            if ((direction > 0 && scrollBack >= MaxSnapshotScroll) || (direction < 0 && scrollBack <= MinSnapshotScroll)) { autoScrollTime = 0; return; }
            AutoScrolling = true;
            double now = EditorApplication.timeSinceStartup;
            if (autoScrollTime == 0) { autoScrollTime = now; autoScrollRemainder = 1; } // one line at once
            // Faster the further past the edge: about 8 lines/s near it, up to 80 lines/s.
            float linesPerSecond = 8 * Mathf.Clamp(1 + Mathf.Abs(overshoot) / Mathf.Max(1, cellHeight), 1, 10);
            autoScrollRemainder += (float)(now - autoScrollTime) * linesPerSecond;
            autoScrollTime = now;
            int steps = (int)autoScrollRemainder;
            if (steps == 0) return;
            autoScrollRemainder -= steps;
            ScrollSelection(direction * steps);
        }

        private void ScrollSelection(int lines)
        {
            scrollBack = Mathf.Clamp(scrollBack + lines, MinSnapshotScroll, MaxSnapshotScroll);
            ExtendSelection(ToDocument(CellAt(dragPosition)));
        }

        // Moves the selection end to a document cell while the button is held. After a double click the
        // first word stays selected whichever way the mouse goes (the far side of it is the anchor), and the
        // new end grows to a whole word.
        private int wordAnchorStart = -1, wordAnchorEnd = -1;
        private bool WordSelection { get { return wordAnchorStart >= 0; } }

        private void ExtendSelection(int cell)
        {
            if (cell < 0) return;
            if (!WordSelection)
            {
                if (cell != selectionStart) clickDragged = true; // even if it later returns to the start cell
                selectionEnd = cell;
                return;
            }
            int start, end;
            DocumentWord(cell, out start, out end);
            if (start < wordAnchorStart) { selectionStart = wordAnchorEnd; selectionEnd = start; }
            else if (end > wordAnchorEnd) { selectionStart = wordAnchorStart; selectionEnd = end; }
            else { selectionStart = wordAnchorStart; selectionEnd = wordAnchorEnd; }
        }

        private void DocumentWord(int cell, out int start, out int end)
        {
            int line = cell / screen.Columns;
            TerminalInput.WordBounds(selectionLines[Mathf.Clamp(line, 0, selectionLines.Length - 1)], cell % screen.Columns, out start, out end);
            start += line * screen.Columns; end += line * screen.Columns;
        }

        private void Copy()
        {
            if (!HasSelection) { GUIUtility.systemCopyBuffer = screen.GetText(); return; }
            if (!SnapshotActive) { GUIUtility.systemCopyBuffer = screen.GetText(); return; }
            int first = Math.Min(selectionStart, selectionEnd), last = Math.Max(selectionStart, selectionEnd);
            var result = new StringBuilder();
            for (int y = first / screen.Columns; y <= last / screen.Columns && y < selectionLines.Length; y++)
            {
                ScreenCell[] line = selectionLines[y];
                var row = new StringBuilder();
                for (int x = y == first / screen.Columns ? first % screen.Columns : 0; x <= (y == last / screen.Columns ? last % screen.Columns : screen.Columns - 1); x++)
                    if (x < line.Length && line[x].Width != 0) row.Append(line[x].Text ?? " ");
                result.Append(row.ToString().TrimEnd());
                if (y != last / screen.Columns) result.Append('\n');
            }
            GUIUtility.systemCopyBuffer = result.ToString();
        }
        private void Paste()
        {
            // Through SendText like typed input: it returns to live output, clears the selection, cancels a
            // pending click move and is tracked (trailing spaces, input trace).
            SendText(TerminalInput.Paste(GUIUtility.systemCopyBuffer, screen.BracketedPaste));
        }
        public void ShowError(string error) { status = error; }
        private static int Halfway(int a, int b)
        {
            return ((((a >> 16) & 255) + ((b >> 16) & 255)) / 2 << 16) | ((((a >> 8) & 255) + ((b >> 8) & 255)) / 2 << 8) | (((a & 255) + (b & 255)) / 2);
        }
        private static Color Rgb(int color) { return new Color(((color >> 16) & 255) / 255f, ((color >> 8) & 255) / 255f, (color & 255) / 255f); }
    }
}
