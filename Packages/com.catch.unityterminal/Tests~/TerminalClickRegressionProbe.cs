using System;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace UnityTerminal.Tests
{
// Copy to Assets/Editor and create Temp/RunTerminalClickProbe. Checks click-to-move in the interactive
// view with real IMGUI mouse events on an in-memory screen: a plain click on the cursor row sends
// Left/Right keys; other rows, drags, double clicks and modified clicks send nothing. No app runs.
internal sealed class TerminalClickRegressionProbe : EditorWindow
{
    [InitializeOnLoadMethod]
    private static void Requested()
    {
        const string marker = "Temp/RunTerminalClickProbe";
        if (AssetDatabase.IsAssetImportWorkerProcess() || !File.Exists(marker)) return;
        File.Delete(marker);
        EditorApplication.delayCall += Open;
    }

    private static readonly string ResultPath = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Temp/TerminalClickProbe.result.txt");
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Rule = "────────────────────";
    private object view, screen;
    private Type viewType;
    private readonly StringBuilder sent = new StringBuilder();
    private readonly StringBuilder opened = new StringBuilder();
    private object originalOpenUrl;
    private string wrappedUrl;

    private void CheckOpened(string name, string expected)
    {
        bool ok = opened.ToString() == expected;
        if (!ok) failures++;
        log.AppendLine((ok ? "PASS: " : "FAIL: ") + name + " opened=[" + opened + "] expected=[" + expected + "]");
        opened.Length = 0;
    }

    private void CheckLinkCells(string name, int expected)
    {
        int count = ((System.Collections.ICollection)viewType.GetField("linkCells", Private).GetValue(view)).Count;
        if (count != expected) failures++;
        log.AppendLine((count == expected ? "PASS: " : "FAIL: ") + name + " cells=" + count + " expected=" + expected);
    }
    private readonly StringBuilder log = new StringBuilder();
    private int stage, failures, releasedScroll;
    private bool buttonHeld = true;
    private double next, delay;
    private bool painted, primed;
    private Font font;
    private Rect area;

    private static void Open()
    {
        var window = CreateInstance<TerminalClickRegressionProbe>();
        window.titleContent = new GUIContent("Terminal click check");
        window.position = new Rect(150, 150, 700, 400);
        window.ShowUtility();
        window.Focus();
    }

    private void OnEnable()
    {
        Assembly assembly = Assembly.Load("com.catch.unityterminal.Editor");
        Type screenType = assembly.GetType("UnityTerminal.TerminalScreen");
        viewType = assembly.GetType("UnityTerminal.InteractiveTerminalView");
        screen = Activator.CreateInstance(screenType, new object[] { 80, 20 });
        // Row 0: output; row 1: prompt with the cursor after "def".
        screenType.GetMethod("Feed").Invoke(screen, new object[] { "output line\r\n> abc def" });
        view = Activator.CreateInstance(viewType, new[] { screen });
        viewType.GetField("Send").SetValue(view, (Action<string>)(text => sent.Append(text)));
        // Synthetic events: the button reads as held until a case lets it go (a release that never arrived).
        viewType.GetField("ButtonHeld", Private).SetValue(view, (Func<int, bool>)(button => buttonHeld));
        font = Font.CreateDynamicFontFromOSFont("Consolas", 12);
        wantsMouseMove = true; // as UnityTerminalWindow: MouseMove drives the Ctrl + hover link underline
        next = EditorApplication.timeSinceStartup + 0.5;
        EditorApplication.update += Tick;
    }

    private void OnDisable() { EditorApplication.update -= Tick; }

    private void OnGUI()
    {
        area = new Rect(0, 0, position.width, position.height);
        viewType.GetMethod("Draw").Invoke(view, new object[] { area, font, 12, focusedWindow == this });
        viewType.GetMethod("HandleInput").Invoke(view, null);
        if (Event.current.type == EventType.Repaint) painted = true;
    }

    // Centre of a cell, matching InteractiveTerminalView.CellAt.
    private Vector2 Cell(int column, int row)
    {
        float width = (float)viewType.GetField("cellWidth", Private).GetValue(view), height = (float)viewType.GetField("cellHeight", Private).GetValue(view);
        return new Vector2(area.x + 4 + (column + 0.5f) * width, area.y + 2 + (row + 0.5f) * height);
    }

    private void Mouse(EventType type, Vector2 point, int clicks = 1, EventModifiers modifiers = EventModifiers.None, int button = 0)
    {
        SendEvent(new Event { type = type, mousePosition = point, button = button, clickCount = clicks, modifiers = modifiers });
    }

    private void Click(Vector2 point, int clicks = 1, EventModifiers modifiers = EventModifiers.None)
    {
        Mouse(EventType.MouseDown, point, clicks, modifiers);
        Mouse(EventType.MouseUp, point, clicks, modifiers);
    }

    private void Feed(string text) { screen.GetType().GetMethod("Feed").Invoke(screen, new object[] { text }); }

    // Input sent through the view's own path, as typed text is.
    private void SendText(string text) { viewType.GetMethod("SendText", Private).Invoke(view, new object[] { text }); }

    private void Key(KeyCode key)
    {
        SendEvent(new Event { type = EventType.KeyDown, keyCode = key });
        SendEvent(new Event { type = EventType.KeyUp, keyCode = key });
    }

    private void CheckCopy(string name, string expected)
    {
        string clipboard = GUIUtility.systemCopyBuffer;
        viewType.GetMethod("Copy", Private).Invoke(view, null);
        string copied = GUIUtility.systemCopyBuffer; GUIUtility.systemCopyBuffer = clipboard;
        if (copied != expected) failures++;
        log.AppendLine((copied == expected ? "PASS: " : "FAIL: ") + name + " copied=[" + copied.Replace("\n", "|") + "] expected=[" + expected + "]");
    }

    private void Check(string name, string expected)
    {
        bool ok = sent.ToString() == expected;
        if (ok == false) failures++;
        log.AppendLine((ok ? "PASS: " : "FAIL: ") + name + " sent=[" + sent.ToString().Replace("\x1b", "ESC") + "] expected=[" + expected.Replace("\x1b", "ESC") + "]");
        sent.Length = 0;
    }

    private void Tick()
    {
        if (EditorApplication.timeSinceStartup < next) return;
        if (!painted || focusedWindow != this) { Focus(); Repaint(); return; }
        // Stages are 1.2 s apart so the view sees the screen as settled (input quiet for 1 s) between them; a
        // stage that sets a shorter delay simulates an app whose echo has not caught up yet. Each stage is
        // preceded by a repaint, so the view has looked at the screen just before it.
        if (primed == false) { primed = true; Repaint(); next = EditorApplication.timeSinceStartup + 0.1; return; }
        primed = false;
        delay = 1.2;
        try
        {
            switch (stage++)
            {
                case 0: Repaint(); return;
                case 1: Click(Cell(4, 1)); Check("click on the cursor row moves left by glyphs", "\x1b[D\x1b[D\x1b[D\x1b[D\x1b[D"); return;
                case 2: Click(Cell(3, 0)); Check("click on another row sends nothing", ""); return;
                case 3:
                    Mouse(EventType.MouseDown, Cell(2, 1)); Mouse(EventType.MouseDrag, Cell(6, 1)); Mouse(EventType.MouseUp, Cell(6, 1));
                    Check("drag selects instead of moving", "");
                    Click(Cell(40, 1)); sent.Length = 0; // clear the selection (click past the text: nothing to send)
                    return;
                case 4: Click(Cell(4, 1), 2); Check("the second click of a double click sends nothing", ""); return;
                case 5: Click(Cell(4, 1), 1, EventModifiers.Shift); Check("shift+click sends nothing", ""); return;
                case 6: Click(Cell(40, 1)); Check("click past the text stays at the end", ""); return;
                case 7:
                    Mouse(EventType.MouseDown, Cell(4, 1)); Mouse(EventType.MouseDrag, Cell(7, 1)); Mouse(EventType.MouseDrag, Cell(4, 1)); Mouse(EventType.MouseUp, Cell(4, 1));
                    Check("drag that returns to the start cell sends nothing", "");
                    return;
                case 8:
                    Click(Cell(4, 1), 1); Click(Cell(4, 1), 2);
                    Check("a real double click moves once (first click only)", "\x1b[D\x1b[D\x1b[D\x1b[D\x1b[D");
                    return;
                case 9: Feed("\r\x1b[K> abc   "); Repaint(); return;       // typed trailing spaces: cursor reached column 8
                case 10: Feed("\x1b[6D"); Repaint(); return;               // cursor back to column 2
                case 11: Click(Cell(8, 1)); Check("typed trailing spaces stay reachable", "\x1b[C\x1b[C\x1b[C\x1b[C\x1b[C\x1b[C"); return;
                case 12: Feed("\r\x1b[K> ab"); Repaint(); return;          // text shrank (deletion): the old reach is dropped
                case 13: Click(Cell(8, 1)); Check("after deletion the old reach is not reused", ""); return;
                // "abc   " -> cursor to the start -> Delete "a": the three spaces remain and stay reachable.
                case 14: Feed("\r\x1b[K> abc   "); Repaint(); return;
                case 15: Feed("\x1b[6D"); Repaint(); return;
                case 16: Key(KeyCode.Delete); sent.Length = 0; Feed("\x1b[P"); Repaint(); return;
                case 17: Click(Cell(7, 1)); Check("Delete before the spaces keeps them reachable", "\x1b[C\x1b[C\x1b[C\x1b[C\x1b[C"); return;
                // "abc   " -> Backspace the three spaces: their old cells are no longer reachable.
                case 18: Feed("\r\x1b[K> abc   "); Repaint(); return;
                case 19: Key(KeyCode.Backspace); Key(KeyCode.Backspace); Key(KeyCode.Backspace); sent.Length = 0; Feed("\b \b\b \b\b \b"); Repaint(); return;
                case 20: Click(Cell(8, 1)); Check("Backspaced spaces are not reachable", ""); return;
                // Same, but a repaint happens before the app echoes the Backspaces (stale cursor at the old end).
                case 21: Feed("\r\x1b[K> abc   "); Repaint(); return;
                case 22: Key(KeyCode.Backspace); Key(KeyCode.Backspace); Key(KeyCode.Backspace); sent.Length = 0; Repaint(); delay = 0.3; return;
                case 23: Feed("\b \b\b \b\b \b"); Repaint(); return;
                case 24: Click(Cell(8, 1)); Check("Backspaced spaces stay unreachable when the echo is late", ""); return;
                // "abc   " -> Left x3 to just before the spaces -> Backspace removes "c": all three spaces remain.
                case 25: Feed("\r\x1b[K> abc   "); Repaint(); return;
                case 26: Key(KeyCode.LeftArrow); Key(KeyCode.LeftArrow); Key(KeyCode.LeftArrow); sent.Length = 0; Feed("\x1b[3D"); Repaint(); return;
                case 27: Key(KeyCode.Backspace); sent.Length = 0; Feed("\b\x1b[P"); Repaint(); return;
                case 28: Click(Cell(7, 1)); Check("Backspace of the glyph before the spaces keeps them", "\x1b[C\x1b[C\x1b[C"); return;
                // Same position, Delete instead: it removes the first space, two remain.
                case 29: Feed("\r\x1b[K> abc   "); Repaint(); return;
                case 30: Key(KeyCode.LeftArrow); Key(KeyCode.LeftArrow); Key(KeyCode.LeftArrow); sent.Length = 0; Feed("\x1b[3D"); Repaint(); return;
                case 31: Key(KeyCode.Delete); sent.Length = 0; Feed("\x1b[P"); Repaint(); return;
                case 32: Click(Cell(8, 1)); Check("Delete at the text end removes one space", "\x1b[C\x1b[C"); return;
                // A space and a Backspace sent together, echoed separately with a repaint in between.
                case 33: Feed("\r\x1b[K> abcd"); Repaint(); return;
                case 34: SendText(" "); Key(KeyCode.Backspace); sent.Length = 0; Feed(" "); Repaint(); delay = 0.3; return;
                case 35: Feed("\b \b"); Repaint(); return;
                case 36: Click(Cell(9, 1)); Check("space and Backspace echoed separately leave no space", ""); return;
                // Multi-line input drawn like Claude Code: rules around it, continuation rows indented by 2.
                case 37:
                    Feed("\x1b[2J\x1b[H" + Rule + "\r\n❯ alpha beta\r\n  gamma delta\r\n" + Rule + "\x1b[3;14H"); // cursor: row 2, col 13
                    Repaint(); return;
                case 38: Click(Cell(8, 1)); Check("click on the row above sends Up first", "\x1b[A"); return;
                case 39: Feed("\x1b[2;13H"); Repaint(); return;                    // the app moved the cursor up (column clamped to 12)
                case 40: Check("then Left/Right on that row once the cursor is there", "\x1b[D\x1b[D\x1b[D\x1b[D"); return;
                case 41: Click(Cell(5, 0)); Check("click on the rule above the input sends nothing", ""); return;
                case 42: Click(Cell(0, 2)); Check("click in the continuation indent of the row below sends Down", "\x1b[B"); return;
                case 43: Feed("\x1b[3;9H"); Repaint(); return;                     // the app kept column 8
                case 44: Check("then stops at the input start (column 2), not past it", "\x1b[D\x1b[D\x1b[D\x1b[D\x1b[D\x1b[D"); return;
                case 45: Feed("\x1b[3;3H"); Repaint(); return;
                case 46:
                    Click(Cell(10, 2), 1); Click(Cell(10, 2), 2);                     // double click on "delta"
                    sent.Length = 0;
                    string clipboard = GUIUtility.systemCopyBuffer;
                    viewType.GetMethod("Copy", Private).Invoke(view, null);
                    string copied = GUIUtility.systemCopyBuffer; GUIUtility.systemCopyBuffer = clipboard;
                    if (copied != "delta") failures++;
                    log.AppendLine((copied == "delta" ? "PASS: " : "FAIL: ") + "double click selects the word copied=[" + copied + "] expected=[delta]");
                    return;
                case 47:
                    Click(Cell(3, 1)); Click(Cell(3, 1), 2);                         // double click on another row: no pending Left/Right
                    sent.Length = 0; Feed("\x1b[2;14H"); Repaint(); return;
                case 48: Check("a double click on another row does not finish the first click's move", ""); return;
                // A one-cell word: double click selects it, Ctrl+C copies it and sends nothing.
                case 49: Feed("\x1b[2J\x1b[H> a b"); Repaint(); return;
                case 50:
                    Click(Cell(2, 0), 1); Click(Cell(2, 0), 2); sent.Length = 0;
                    CheckCopy("double click selects a one-cell word", "a");
                    bool highlighted = (bool)viewType.GetMethod("Selected", Private).Invoke(view, new object[] { 2, 0 });
                    if (!highlighted) failures++;
                    log.AppendLine((highlighted ? "PASS: " : "FAIL: ") + "the one-cell word is drawn as selected");
                    SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.C, modifiers = EventModifiers.Control });
                    Check("Ctrl+C on a one-cell word copies instead of interrupting", "");
                    return;
                // Double click a word, then drag left: the first word stays selected, the new end is a whole word.
                case 51: Feed("\x1b[2J\x1b[Halpha beta gamma"); Repaint(); return;
                case 52:
                    Click(Cell(7, 0), 1); sent.Length = 0;
                    Mouse(EventType.MouseDown, Cell(7, 0), 2); Mouse(EventType.MouseDrag, Cell(2, 0)); Mouse(EventType.MouseUp, Cell(2, 0));
                    CheckCopy("double click then drag left keeps the word and extends by words", "alpha beta");
                    Mouse(EventType.MouseDown, Cell(7, 0), 2); Mouse(EventType.MouseDrag, Cell(12, 0)); Mouse(EventType.MouseUp, Cell(12, 0));
                    CheckCopy("double click then drag right extends by words", "beta gamma");
                    sent.Length = 0; return;
                // Paste while a click on another row waits for the cursor: the old Left/Right must not follow.
                case 53: Feed("\x1b[2J\x1b[H" + Rule + "\r\n❯ alpha beta\r\n  gamma delta\r\n" + Rule + "\x1b[3;14H"); Repaint(); return;
                case 54:
                    Click(Cell(8, 1));
                    string saved = GUIUtility.systemCopyBuffer; GUIUtility.systemCopyBuffer = "Z";
                    viewType.GetMethod("Paste", Private).Invoke(view, null);
                    GUIUtility.systemCopyBuffer = saved;
                    Check("click above then paste sends Up and the paste", "\x1b[AZ");
                    Feed("\x1b[2;13H"); Repaint(); return;                           // the app shows the cursor on the clicked row
                case 55: Check("a paste cancels the pending Left/Right of the click", ""); return;
                // Codex: blank row inside the input. The cursor rested on "beta", then moved to the first row.
                case 56: Feed("\x1b[2J\x1b[H\r\n› alpha\r\n\r\n  beta\r\n\r\n  model status line\x1b[4;7H"); Repaint(); return;
                case 57: Repaint(); return;                                           // cursor rests on row 3 ("beta")
                case 58: Feed("\x1b[2;8H"); Repaint(); return;                        // Up twice: cursor on "› alpha"
                case 59: Repaint(); return;
                case 60: Click(Cell(4, 3)); Check("Codex: click below a blank input row sends Down to it", "\x1b[B\x1b[B"); return;
                case 61: Feed("\x1b[4;5H"); Repaint(); return;
                case 62:
                    sent.Length = 0; Click(Cell(4, 5));
                    Check("Codex: the status line below the input is still not a target", "");
                    return;
                // Bordered input that shrinks from two rows to one while its prompt row stays: the rule that moved
                // up is not a target, even though the cursor once rested on that row.
                case 63: Feed("\x1b[2J\x1b[H" + Rule + "\r\n❯ alpha\r\n  beta\r\n" + Rule + "\x1b[3;7H"); Repaint(); return;
                case 64: Repaint(); return;                                           // cursor rests on row 2
                case 65: Feed("\x1b[2J\x1b[H" + Rule + "\r\n❯ alpha\r\n" + Rule + "\x1b[2;8H"); Repaint(); return;
                case 66: sent.Length = 0; Click(Cell(5, 2)); Check("a rule that moved up as the input shrank is not a target", ""); return;
                // An app in the alternate screen that asked for mouse reports (Codex: 1049 + 1003;1006) gets the mouse.
                case 67: Feed("\x1b[2J\x1b[H\x1b[?1049h\x1b[?1003;1006hcodex screen\r\n> input"); sent.Length = 0; Repaint(); return;
                case 68:
                    Mouse(EventType.MouseDown, Cell(3, 2)); Mouse(EventType.MouseDrag, Cell(5, 2)); Mouse(EventType.MouseUp, Cell(5, 2));
                    Check("press, drag and release are reported to the app (SGR)", "\x1b[<0;4;3M\x1b[<32;6;3M\x1b[<0;6;3m");
                    SendEvent(new Event { type = EventType.ScrollWheel, delta = new Vector2(0, -3), mousePosition = Cell(1, 1) });
                    SendEvent(new Event { type = EventType.ScrollWheel, delta = new Vector2(0, 3), mousePosition = Cell(1, 1) });
                    Check("the wheel is reported as wheel up / down", "\x1b[<64;2;2M\x1b[<65;2;2M");
                    Mouse(EventType.MouseDown, Cell(2, 1)); Mouse(EventType.MouseDrag, new Vector2(Cell(2, 1).x, Cell(0, 0).y - 40)); Mouse(EventType.MouseUp, new Vector2(Cell(2, 1).x, Cell(0, 0).y - 40));
                    Check("a drag past the top edge is reported on the first row", "\x1b[<0;3;2M\x1b[<32;3;1M\x1b[<0;3;1m");
                    Mouse(EventType.MouseDown, Cell(0, 0), 1, EventModifiers.Shift); Mouse(EventType.MouseDrag, Cell(5, 0), 1, EventModifiers.Shift); Mouse(EventType.MouseUp, Cell(5, 0), 1, EventModifiers.Shift);
                    Check("Shift + drag is the terminal's own selection (nothing sent)", "");
                    CheckCopy("Shift + drag selects terminal text", "codex");
                    return;
                case 69:
                    // Pressed, then the window loses focus before the release: the app gets the release, and a later
                    // Shift + drag is the terminal's own selection again.
                    Mouse(EventType.MouseDown, Cell(3, 2));
                    viewType.GetMethod("ResetComposition").Invoke(view, null);
                    Check("losing focus mid-gesture sends the app its release", "\x1b[<0;4;3M\x1b[<0;4;3m");
                    Mouse(EventType.MouseDown, Cell(0, 0), 1, EventModifiers.Shift); Mouse(EventType.MouseDrag, Cell(5, 0), 1, EventModifiers.Shift); Mouse(EventType.MouseUp, Cell(5, 0), 1, EventModifiers.Shift);
                    Check("after that, Shift + drag sends nothing", "");
                    CheckCopy("after that, Shift + drag selects terminal text", "codex");
                    // Right button: reported to the app (Codex copies its selection on a right click).
                    Mouse(EventType.MouseDown, Cell(2, 1), 1, EventModifiers.None, 1); Mouse(EventType.MouseUp, Cell(2, 1), 1, EventModifiers.None, 1);
                    Check("the right button is reported to the app", "\x1b[<2;3;2M\x1b[<2;3;2m");
                    // Wheel: notches only; small deltas add up, a reversal drops the remainder.
                    foreach (float d in new[] { 0.01f, 0.01f, 1.5f, 1.5f, -3f, 6f })
                        SendEvent(new Event { type = EventType.ScrollWheel, delta = new Vector2(0, d), mousePosition = Cell(1, 1) });
                    Check("wheel reports follow whole notches", "\x1b[<65;2;2M\x1b[<64;2;2M\x1b[<65;2;2M\x1b[<65;2;2M");
                    return;
                case 70:
                    // Pressed, then the app stops asking for the mouse and leaves the alternate screen: the rest of
                    // the gesture is dropped, not typed into the screen that follows.
                    Mouse(EventType.MouseDown, Cell(3, 2));
                    sent.Length = 0;
                    Feed("\x1b[?1003l\x1b[?1006l\x1b[?1049l");
                    Mouse(EventType.MouseDrag, Cell(6, 2)); Mouse(EventType.MouseUp, Cell(6, 2));
                    Check("a gesture the app no longer owns is dropped", "");
                    Feed("\x1b[?1049h\x1b[?1003;1006h"); Repaint();
                    return;
                case 71:
                    // Released outside the window and the release never reaches the view: the app still gets it.
                    Mouse(EventType.MouseDown, Cell(3, 2)); Mouse(EventType.MouseDrag, new Vector2(Cell(3, 2).x, Cell(0, 0).y - 40));
                    sent.Length = 0; buttonHeld = false; Repaint(); return;
                case 72:
                    Check("a release that never arrived is reported to the app", "\x1b[<0;4;1m");
                    buttonHeld = true;
                    Feed("\x1b[?1003l\x1b[?1006l\x1b[?1049l\x1b[2J\x1b[H");
                    for (int i = 0; i < 400; i++) Feed("history line " + i + "\r\n");
                    Feed("> prompt"); sent.Length = 0; Repaint(); return;
                case 73:
                    // Terminal's own selection held past the top edge: it auto-scrolls...
                    Mouse(EventType.MouseDown, Cell(4, 5)); Mouse(EventType.MouseDrag, new Vector2(Cell(4, 5).x, Cell(0, 0).y - 40));
                    Repaint(); return;
                case 74:
                    {
                        int scrolled = (int)viewType.GetField("scrollBack", Private).GetValue(view);
                        if (scrolled == 0) failures++;
                        log.AppendLine((scrolled > 0 ? "PASS: " : "FAIL: ") + "held past the top edge, the selection auto-scrolls scrollBack=" + scrolled);
                        buttonHeld = false; Repaint(); return; // ...then the button goes up outside the window
                    }
                case 75:
                    {
                        releasedScroll = (int)viewType.GetField("scrollBack", Private).GetValue(view);
                        bool stillSelecting = (bool)viewType.GetField("selecting", Private).GetValue(view);
                        if (stillSelecting) failures++;
                        log.AppendLine((stillSelecting ? "FAIL: " : "PASS: ") + "a release that never arrived ends the drag selection");
                        Repaint(); return;
                    }
                case 76:
                    {
                        int scrollNow = (int)viewType.GetField("scrollBack", Private).GetValue(view);
                        bool scrolling = (bool)viewType.GetProperty("AutoScrolling").GetValue(view);
                        bool bad = scrolling || scrollNow != releasedScroll;
                        if (bad) failures++;
                        log.AppendLine((bad ? "FAIL: " : "PASS: ") + "after that release auto-scroll stops scrollBack=" + releasedScroll + "->" + scrollNow + " autoScrolling=" + scrolling);
                        string kept = GUIUtility.systemCopyBuffer; viewType.GetMethod("Copy", Private).Invoke(view, null); string selected = GUIUtility.systemCopyBuffer; GUIUtility.systemCopyBuffer = kept;
                        bool keptSelection = selected.Contains("history line") && selected.Contains("\n");
                        if (!keptSelection) failures++;
                        log.AppendLine((keptSelection ? "PASS: " : "FAIL: ") + "the text selected before the release stays selected (" + selected.Split('\n').Length + " lines)");
                        buttonHeld = true; Key(KeyCode.Escape); sent.Length = 0; Repaint(); return;
                    }
                // Normal screen with mouse reports on (Claude Code): the terminal keeps the mouse.
                case 77: Feed("\x1b[2J\x1b[H> abc def"); sent.Length = 0; Repaint(); return;
                case 78: Click(Cell(4, 0)); Check("normal screen: a click still moves the cursor with Left keys", "\x1b[D\x1b[D\x1b[D\x1b[D\x1b[D"); return;
                // A plain click inside the view whose button is already up at a repaint before its MouseUp is
                // processed: the release check must leave it to the MouseUp (click-to-move still works).
                case 79: Feed("\x1b[2J\x1b[H> abc def"); Mouse(EventType.MouseDown, Cell(4, 0)); buttonHeld = false; Repaint(); return;
                case 80:
                    Mouse(EventType.MouseUp, Cell(4, 0)); buttonHeld = true;
                    Check("a click whose button went up before its MouseUp still moves the cursor", "\x1b[D\x1b[D\x1b[D\x1b[D\x1b[D");
                    Feed("\x1b[?1049h\x1b[?1003;1006h"); Repaint(); return;
                case 81: Mouse(EventType.MouseDown, Cell(3, 2)); sent.Length = 0; buttonHeld = false; Repaint(); return;
                case 82:
                    Check("a forwarded click inside is not released early by the button check", "");
                    Mouse(EventType.MouseUp, Cell(3, 2)); buttonHeld = true;
                    Check("its own MouseUp then releases it once", "\x1b[<0;4;3m");
                    Feed("\x1b[?1003l\x1b[?1006l\x1b[?1049l"); Repaint(); return;
                // Links: Ctrl+click opens the URL under the mouse (OpenUrl is replaced to record it).
                case 83:
                    {
                        var field = viewType.GetField("OpenUrl", BindingFlags.Static | BindingFlags.NonPublic);
                        originalOpenUrl = field.GetValue(null);
                        field.SetValue(null, (Action<string>)(url => opened.Append(url).Append('|')));
                        int columns = (int)screen.GetType().GetProperty("Columns").GetValue(screen);
                        // A URL the app wrapped at the last column, its continuation indented by two cells.
                        wrappedUrl = "https://example.com/" + new string('w', columns + 4);
                        Feed("\x1b[2J\x1b[Hsee https://example.com/docs, then ask\r\n\r\n  " + wrappedUrl.Substring(0, columns - 2) +
                            "\r\n  " + wrappedUrl.Substring(columns - 2) + " next");
                        sent.Length = 0; Repaint(); return;
                    }
                case 84:
                    Mouse(EventType.MouseDown, Cell(6, 0), 1, EventModifiers.Control); Mouse(EventType.MouseUp, Cell(6, 0), 1, EventModifiers.Control);
                    CheckOpened("Ctrl+click opens the URL without its trailing comma", "https://example.com/docs|");
                    Check("Ctrl+click on a URL sends nothing to the app", "");
                    Mouse(EventType.MouseDown, Cell(6, 0)); Mouse(EventType.MouseUp, Cell(6, 0)); sent.Length = 0;
                    CheckOpened("a plain click does not open it", "");
                    Mouse(EventType.MouseDown, Cell(1, 0), 1, EventModifiers.Control); Mouse(EventType.MouseUp, Cell(1, 0), 1, EventModifiers.Control); sent.Length = 0;
                    CheckOpened("Ctrl+click on other text opens nothing", "");
                    Mouse(EventType.MouseDown, Cell(5, 3), 1, EventModifiers.Control); Mouse(EventType.MouseUp, Cell(5, 3), 1, EventModifiers.Control);
                    CheckOpened("Ctrl+click on the wrapped part opens the whole URL", wrappedUrl + "|");
                    Mouse(EventType.MouseDown, Cell(4, 2), 1, EventModifiers.Control); Mouse(EventType.MouseUp, Cell(4, 2), 1, EventModifiers.Control);
                    CheckOpened("Ctrl+click on the first part opens the whole URL", wrappedUrl + "|");
                    sent.Length = 0;
                    SendEvent(new Event { type = EventType.MouseMove, mousePosition = Cell(8, 0), modifiers = EventModifiers.Control });
                    CheckLinkCells("Ctrl + hover underlines the URL's cells", "https://example.com/docs".Length);
                    SendEvent(new Event { type = EventType.MouseMove, mousePosition = Cell(8, 0) });
                    CheckLinkCells("without Ctrl nothing is underlined", 0);
                    return;
                case 85: Feed("\x1b[2J\x1b[H\x1b[?1049h\x1b[?1003;1006hcodex https://openai.com/x\r\n> input"); sent.Length = 0; Repaint(); return;
                case 86:
                    Mouse(EventType.MouseDown, Cell(8, 0), 1, EventModifiers.Control); Mouse(EventType.MouseUp, Cell(8, 0), 1, EventModifiers.Control);
                    CheckOpened("in an app that takes the mouse, Ctrl+click on a URL opens it", "https://openai.com/x|");
                    Check("... and is not sent to the app", "");
                    Mouse(EventType.MouseDown, Cell(8, 0)); Mouse(EventType.MouseUp, Cell(8, 0));
                    Check("a plain click there still goes to the app", "\x1b[<0;9;1M\x1b[<0;9;1m");
                    CheckOpened("... without opening", "");
                    Feed("\x1b[?1003l\x1b[?1006l\x1b[?1049l"); Repaint(); return;
                default:
                    if (originalOpenUrl != null) viewType.GetField("OpenUrl", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, originalOpenUrl);
                    log.AppendLine(failures == 0 ? "RESULT: PASS" : "RESULT: FAIL (" + failures + ")");
                    File.WriteAllText(ResultPath, log.ToString());
                    Close();
                    return;
            }
        }
        catch (Exception ex) { File.WriteAllText(ResultPath, log + "ERROR " + ex); Close(); }
        finally { next = EditorApplication.timeSinceStartup + delay; }
    }
}
}
