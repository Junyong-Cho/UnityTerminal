using System;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace UnityTerminal.Tests
{
    // Copy to Assets/Editor, create Temp/RunTerminalCopyProbe and refresh.
    // Uses only its own GUI and an in-memory screen; no live CLI receives input.
    public sealed class TerminalCopyRegressionProbe : EditorWindow
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private object screen, view;
        private Font font;
        private EditorWindow previous;
        private string clipboard;
        private readonly StringBuilder sent = new StringBuilder(), report = new StringBuilder();
        private int stage;
        private bool painted, finished;
        private double next, deadline;
        private Rect area;

        [InitializeOnLoadMethod]
        private static void Requested()
        {
            const string marker = "Temp/RunTerminalCopyProbe";
            if (AssetDatabase.IsAssetImportWorkerProcess() || !File.Exists(marker)) return;
            File.Delete(marker);
            File.WriteAllText("Temp/TerminalCopyProbe.trace.txt", "Requested\n");
            EditorApplication.update += Open;
        }
        private static void Open()
        {
            EditorApplication.update -= Open;
            try
            {
                File.AppendAllText("Temp/TerminalCopyProbe.trace.txt", "Opening\n");
                var old = focusedWindow;
                var window = CreateInstance<TerminalCopyRegressionProbe>();
                window.previous = old;
                window.titleContent = new GUIContent("Terminal copy check");
                window.position = new Rect(100, 100, 800, 360);
                window.ShowUtility(); window.Focus();
            }
            catch (Exception ex) { File.WriteAllText("Temp/TerminalCopyProbe.result.txt", "FAIL: startup " + ex); }
        }
        private void OnEnable()
        {
            File.AppendAllText("Temp/TerminalCopyProbe.trace.txt", "Enabled\n");
            var assembly = typeof(UnityTerminalWindow).Assembly;
            screen = Activator.CreateInstance(assembly.GetType("UnityTerminal.TerminalScreen"), new object[] { 80, 20 });
            view = Activator.CreateInstance(assembly.GetType("UnityTerminal.InteractiveTerminalView"), new[] { screen });
            view.GetType().GetField("Send").SetValue(view, (Action<string>)(text => sent.Append(text)));
            // Synthetic events: no physical button is down, so the view must not read it as released.
            view.GetType().GetField("ButtonHeld", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(view, (Func<int, bool>)(button => true));
            font = Font.CreateDynamicFontFromOSFont("Consolas", 14);
            clipboard = GUIUtility.systemCopyBuffer;
            next = EditorApplication.timeSinceStartup + 0.4; deadline = next + 25;
            EditorApplication.update += Tick;
            File.AppendAllText("Temp/TerminalCopyProbe.trace.txt", "Ready\n");
        }
        private void OnDisable()
        {
            EditorApplication.update -= Tick;
            GUIUtility.systemCopyBuffer = clipboard;
            if (font != null) DestroyImmediate(font);
        }
        private void OnGUI()
        {
            if (finished) return;
            try
            {
                area = new Rect(0, 0, position.width, position.height);
                Call(view, "Draw", area, font, 14, focusedWindow == this);
                Call(view, "HandleInput");
                if (Event.current.type == EventType.Repaint) painted = true;
                // As UnityTerminalWindow does: keep repainting while the selection auto-scrolls.
                if ((bool)view.GetType().GetProperty("AutoScrolling").GetValue(view, null)) Repaint();
            }
            catch (Exception ex) { Finish("FAIL: GUI " + ex); }
        }
        private void Tick()
        {
            if (finished || EditorApplication.timeSinceStartup < next) return;
            try
            {
                if (EditorApplication.timeSinceStartup > deadline) throw new Exception("Timeout at " + stage);
                Repaint();
                if (!painted || (int)Get("control") == 0) return;
                File.AppendAllText("Temp/TerminalCopyProbe.trace.txt", "Stage " + stage + "\n");
                switch (stage++)
                {
                    case 0:
                        Feed("\x1b[2J\x1b[Hbefore-\uD55C\uAE00-copy\r\nsecond row");
                        break;
                    case 1:
                        Mouse(EventType.MouseDown, 0, 0);
                        Mouse(EventType.MouseDrag, 5, 1);
                        Mouse(EventType.MouseUp, 5, 1);
                        Require((int)Get("selectionStart") == 0 && (int)Get("selectionEnd") > 0, "Drag did not select cells");
                        Feed("\x1b[Hchanged output\r\nchanged row");
                        break;
                    case 2:
                        Require((int)Get("selectionStart") == 0, "App redraw cleared selection");
                        SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.C, modifiers = EventModifiers.Control });
                        Require(GUIUtility.systemCopyBuffer == "before-\uD55C\uAE00-copy\nsecond", "Copy did not preserve selected Unicode output: " + GUIUtility.systemCopyBuffer);
                        Require(sent.Length == 0, "Copy interrupted the app");
                        report.AppendLine("PASS: multiline Unicode drag survives app redraw; Ctrl+C copies the selected snapshot without sending a key");
                        SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.C, modifiers = EventModifiers.Control | EventModifiers.Shift });
                        Require(GUIUtility.systemCopyBuffer == "before-\uD55C\uAE00-copy\nsecond", "Ctrl+Shift+C differs");
                        Call(view, "Copy");
                        Require(GUIUtility.systemCopyBuffer == "before-\uD55C\uAE00-copy\nsecond", "Context copy differs");
                        report.AppendLine("PASS: Ctrl+Shift+C and context Copy use the same selection");
                        // Start inside the real IME receiver, where TextField consumes the click.
                        int x = (int)screen.GetType().GetProperty("CursorX").GetValue(screen, null);
                        int y = (int)screen.GetType().GetProperty("CursorY").GetValue(screen, null);
                        Mouse(EventType.MouseDown, x, y);
                        Mouse(EventType.MouseDrag, x + 3, y);
                        Mouse(EventType.MouseUp, x + 3, y);
                        Require((int)Get("selectionStart") != (int)Get("selectionEnd"), "IME receiver swallowed drag");
                        report.AppendLine("PASS: dragging over the IME receiver also selects terminal cells");
                        Call(view, "SendText", "");
                        SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.C, modifiers = EventModifiers.Control });
                        Require(sent.ToString() == "\x03", "Ctrl+C without selection no longer interrupts");
                        // 60 numbered lines on a 20-row screen: lines 41..59 are visible, 0..40 are history.
                        var lines = new StringBuilder("\x1b[2J\x1b[H");
                        for (int i = 0; i < 60; i++) lines.Append("line ").Append(i.ToString("00")).Append("\r\n");
                        Feed(lines.ToString());
                        Set("scrollBack", 0);
                        break;
                    case 3:
                        // Drag past the top edge and hold: the view keeps scrolling up and extends the selection.
                        Require(Row(0).StartsWith("line "), "Unexpected first visible row: " + Row(0));
                        top = int.Parse(Row(0).Substring(5));
                        Mouse(EventType.MouseDown, 0, 5);
                        MouseAt(EventType.MouseDrag, new Vector2(area.x + 5, area.y - 30));
                        next = EditorApplication.timeSinceStartup + 1.2; // auto-scroll runs on repaints meanwhile
                        return;
                    case 4:
                        MouseAt(EventType.MouseUp, new Vector2(area.x + 5, area.y - 30));
                        Require((int)Get("scrollBack") > 0, "Dragging past the top did not scroll");
                        Call(view, "Copy");
                        string up = GUIUtility.systemCopyBuffer;
                        Require(up.StartsWith("line ") && int.Parse(up.Substring(5, 2)) < top && up.Contains(L(top + 4) + "\nl") && up.EndsWith("\nl"),
                            "Selection past the top edge: " + up.Replace("\n", "|"));
                        report.AppendLine("PASS: dragging past the top edge scrolls up and selects lines that were off screen (" + up.Substring(0, 7) + " .. " + L(top + 5) + ")");
                        Set("scrollBack", 0);
                        Mouse(EventType.MouseDown, 0, 2); Mouse(EventType.MouseUp, 0, 2); // plain click clears the selection
                        break;
                    case 5:
                        // Wheel while the button is held: scrolls 9 lines and keeps the selection; the end follows.
                        Mouse(EventType.MouseDown, 0, 2);                                    // line top+2
                        SendEvent(new Event { type = EventType.ScrollWheel, delta = new Vector2(0, -3), mousePosition = CellPoint(0, 2) });
                        Mouse(EventType.MouseDrag, 3, 2);                                    // now line top-7, column 3
                        Mouse(EventType.MouseUp, 3, 2);
                        Call(view, "Copy");
                        string wheel = GUIUtility.systemCopyBuffer;
                        Require(wheel.StartsWith(L(top - 7).Substring(3) + "\n" + L(top - 6)) && wheel.Contains(L(top + 1) + "\nl") && wheel.EndsWith("\nl"), "Wheel while selecting: " + wheel.Replace("\n", "|"));
                        report.AppendLine("PASS: the wheel scrolls while the button is held and the selection keeps extending");
                        Set("scrollBack", 10);                                              // first visible: line top-10
                        Mouse(EventType.MouseDown, 0, 2); Mouse(EventType.MouseUp, 0, 2);
                        break;
                    case 6:
                        // Drag past the bottom edge: scrolls back down to the latest lines.
                        Require(Row(0) == L(top - 10), "Unexpected first row after scrolling back: " + Row(0));
                        Mouse(EventType.MouseDown, 0, 0);
                        float height = (float)Get("cellHeight");
                        MouseAt(EventType.MouseDrag, new Vector2(area.x + 5, area.y + 2 + (Rows() + 1) * height));
                        next = EditorApplication.timeSinceStartup + 1.2;
                        return;
                    case 7:
                        float bottomY = area.y + 2 + (Rows() + 1) * (float)Get("cellHeight");
                        MouseAt(EventType.MouseUp, new Vector2(area.x + 5, bottomY));
                        Require((int)Get("scrollBack") < 10, "Dragging past the bottom did not scroll");
                        Call(view, "Copy");
                        string down = GUIUtility.systemCopyBuffer;
                        Require(down.StartsWith(L(top - 10) + "\n") && down.Contains(L(top + 11)), "Selection past the bottom edge: " + down.Replace("\n", "|"));
                        report.AppendLine("PASS: dragging past the bottom edge scrolls down and selects lines that were off screen (" + L(top - 10) + " .. " +
                            down.Substring(down.LastIndexOf("line ", StringComparison.Ordinal), 7) + ")");
                        // Script reload: the saved state restores the same selection in a fresh view.
                        object state = Call(view, "CaptureState");
                        object restored = Activator.CreateInstance(view.GetType(), new[] { screen });
                        Call(restored, "RestoreState", state);
                        object saved = view; view = restored;
                        Call(view, "Copy");
                        Require(GUIUtility.systemCopyBuffer == down, "Restored selection differs: " + GUIUtility.systemCopyBuffer.Replace("\n", "|"));
                        // State saved by the previous version (visible rows only, SnapshotDocument false).
                        Type stateType = view.GetType().GetNestedType("ViewState", Hidden);
                        object old = Activator.CreateInstance(stateType);
                        int columns = (int)screen.GetType().GetProperty("Columns").GetValue(screen, null);
                        Type cellType = view.GetType().Assembly.GetType("UnityTerminal.ScreenCell");
                        int screenRows = (int)screen.GetType().GetProperty("Rows").GetValue(screen, null);
                        Array rows = Array.CreateInstance(cellType, columns * screenRows);
                        var rowLengths = new int[screenRows];
                        for (int row = 0; row < screenRows; row++)
                        {
                            Array line = (Array)screen.GetType().GetMethod("GetLine").Invoke(screen, new object[] { row, 0 });
                            Array.Copy(line, 0, rows, row * columns, columns);
                            rowLengths[row] = columns;
                        }
                        stateType.GetField("ScrollBack").SetValue(old, 0);
                        stateType.GetField("SelectionStart").SetValue(old, 0);
                        stateType.GetField("SelectionEnd").SetValue(old, columns + 6);
                        stateType.GetField("SnapshotColumns").SetValue(old, columns);
                        stateType.GetField("SnapshotRowLengths").SetValue(old, rowLengths);
                        stateType.GetField("SnapshotCells").SetValue(old, rows);
                        Call(view, "RestoreState", old);
                        Call(view, "Copy");
                        Require(GUIUtility.systemCopyBuffer == L(top) + "\n" + L(top + 1), "Old saved state: " + GUIUtility.systemCopyBuffer.Replace("\n", "|"));
                        view = saved;
                        report.AppendLine("PASS: the selection survives a script reload (new and previous saved formats)");
                        // Restored from a reload, then a plain wheel: same live position as without the reload.
                        Set("scrollBack", 20);
                        Mouse(EventType.MouseDown, 0, 1); Mouse(EventType.MouseDrag, 5, 3); Mouse(EventType.MouseUp, 5, 3);
                        object again = Activator.CreateInstance(view.GetType(), new[] { screen });
                        Call(again, "RestoreState", Call(view, "CaptureState"));
                        object kept = view;
                        string keptRow = Row(0); view = again; string againRow = Row(0); view = kept;
                        Require(keptRow == againRow, "Restored view shows other rows: " + keptRow + " / " + againRow);
                        Call(view, "ScrollWheel", -1f, false); Call(again, "ScrollWheel", -1f, false);
                        int keptScroll = (int)Get("scrollBack");
                        int againScroll = (int)again.GetType().GetField("scrollBack", Hidden).GetValue(again);
                        Require(keptScroll == 23 && againScroll == 23, "Wheel after a restored selection: scrollBack " + keptScroll + " / " + againScroll + " (expected 23)");
                        report.AppendLine("PASS: after restoring a selection, a plain wheel scrolls from the same live position (scrollBack 23)");
                        // Plain click on the cursor row with scrollback history: the cursor still moves.
                        Set("scrollBack", 0);
                        Feed("> abc def");
                        sent.Length = 0;
                        int cursorY = (int)screen.GetType().GetProperty("CursorY").GetValue(screen, null);
                        Mouse(EventType.MouseDown, 4, cursorY); Mouse(EventType.MouseUp, 4, cursorY);
                        Require(sent.ToString() == "\x1b[D\x1b[D\x1b[D\x1b[D\x1b[D", "Click with scrollback history sent [" + sent.ToString().Replace("\x1b", "ESC") + "], expected Left x5");
                        report.AppendLine("PASS: a plain click on the cursor row still moves the cursor when there is scrollback history");
                        Finish("PASS: interactive drag and copy regression checks");
                        return;
                }
                next = EditorApplication.timeSinceStartup + 0.2;
            }
            catch (Exception ex) { Finish("FAIL: " + ex); }
        }
        private void Mouse(EventType type, int x, int y)
        {
            float width = (float)Get("cellWidth"), height = (float)Get("cellHeight");
            SendEvent(new Event { type = type, button = 0, mousePosition = new Vector2(area.x + 4 + (x + 0.5f) * width, area.y + 2 + (y + 0.5f) * height) });
        }
        private int top;
        private int Rows() { return (int)screen.GetType().GetProperty("Rows").GetValue(screen, null); }
        private static string L(int line) { return "line " + line.ToString("00"); }
        private Vector2 CellPoint(int x, int y)
        {
            float width = (float)Get("cellWidth"), height = (float)Get("cellHeight");
            return new Vector2(area.x + 4 + (x + 0.5f) * width, area.y + 2 + (y + 0.5f) * height);
        }
        private void MouseAt(EventType type, Vector2 point) { SendEvent(new Event { type = type, button = 0, mousePosition = point }); }
        private string Row(int y)
        {
            Array line = (Array)Call(view, "SelectionLine", y);
            var text = new StringBuilder();
            foreach (object cell in line) { object t = cell.GetType().GetField("Text").GetValue(cell); text.Append(t == null ? " " : (string)t); }
            return text.ToString().TrimEnd();
        }
        private void Set(string name, object value) { view.GetType().GetField(name, Hidden).SetValue(view, value); }
        private object Get(string name) { return view.GetType().GetField(name, Hidden).GetValue(view); }
        private static object Call(object target, string name, params object[] args)
        { return target.GetType().GetMethod(name, Hidden | BindingFlags.Public).Invoke(target, args); }
        private void Feed(string text) { Call(screen, "Feed", text); }
        private static void Require(bool value, string message) { if (!value) throw new Exception(message); }
        private void Finish(string result)
        {
            if (finished) return;
            finished = true; report.AppendLine(result);
            File.WriteAllText("Temp/TerminalCopyProbe.result.txt", report.ToString());
            Close(); if (previous != null) previous.Focus();
        }
    }
}
