using System;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

// Optional: copy to Assets/Editor, create Temp/RunTerminalLinkProbe, Assets > Refresh.
// Ctrl+click on a URL in the primary shell's output: the real TerminalBuffer rich text in a selectable label
// styled as UnityTerminalWindow's, sent real IMGUI mouse events, with the window's own OpenUrlAt, in a scroll view above an input field as in the window.
// Opening is replaced to record the URL. Writes Temp/TerminalLinkProbe.result.txt.
internal sealed class TerminalLinkProbe : EditorWindow
{
    private const string ResultPath = "Temp/TerminalLinkProbe.result.txt";
    private static readonly Type WindowType = typeof(UnityTerminal.UnityTerminalWindow);
    private static readonly Type ViewType = WindowType.Assembly.GetType("UnityTerminal.InteractiveTerminalView");
    private readonly StringBuilder log = new StringBuilder(), opened = new StringBuilder();
    private string rich;
    private GUIStyle style;
    private Rect labelRect;
    private object originalOpenUrl;
    private int stage, failures;
    private string input = "";
    private Vector2 scroll;
    private double next;

    [InitializeOnLoadMethod]
    private static void Requested()
    {
        if (AssetDatabase.IsAssetImportWorkerProcess() || !File.Exists("Temp/RunTerminalLinkProbe")) return;
        File.Delete("Temp/RunTerminalLinkProbe");
        EditorApplication.delayCall += () =>
        {
            var window = CreateInstance<TerminalLinkProbe>();
            window.titleContent = new GUIContent("Link Probe");
            window.position = new Rect(120, 120, 760, 260);
            window.ShowUtility();
        };
    }

    private void OnEnable()
    {
        Type bufferType = WindowType.Assembly.GetType("UnityTerminal.TerminalBuffer");
        Type parserType = WindowType.Assembly.GetType("UnityTerminal.AnsiParser");
        object buffer = Activator.CreateInstance(bufferType, new object[] { 2000, 262144, 16384 });
        object parser = Activator.CreateInstance(parserType, new[] { buffer, (object)false });
        parserType.GetMethod("Feed").Invoke(parser, new object[] {
            "PS C:\\Project> List<T> check\r\n" +
            "\x1b[32mVisit \x1b[1mhttps://example.com/path?q=1\x1b[0m\x1b[32m now.\x1b[0m\r\n" +
            "a<b https://docs.unity3d.com/Manual/index.html, done\r\n" +
            "end https://example.org/tail\r\n" });
        rich = (string)bufferType.GetMethod("GetRichText").Invoke(buffer, null);
        var field = ViewType.GetField("OpenUrl", BindingFlags.Static | BindingFlags.NonPublic);
        originalOpenUrl = field.GetValue(null);
        field.SetValue(null, (Action<string>)(url => opened.Append(url).Append('|')));
        next = EditorApplication.timeSinceStartup + 0.5;
        EditorApplication.update += Tick;
    }

    private void OnDisable()
    {
        EditorApplication.update -= Tick;
        if (originalOpenUrl != null) ViewType.GetField("OpenUrl", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, originalOpenUrl);
    }

    private void OnGUI()
    {
        if (style == null) style = new GUIStyle(EditorStyles.label) { richText = true, wordWrap = true, font = Font.CreateDynamicFontFromOSFont("Consolas", 13), fontSize = 13 };
        // As UnityTerminalWindow.DrawOutputLog.
        Event press = Event.current;
        bool linkClick = press.type == EventType.MouseDown && press.button == 0 && (press.control || press.command) && !press.shift && !press.alt;
        scroll = EditorGUILayout.BeginScrollView(scroll, GUILayout.Height(210));
        Vector2 pressPoint = Event.current.mousePosition;
        Rect rect = EditorGUILayout.GetControlRect(false, 200, style, GUILayout.Width(position.width - 40), GUILayout.Height(200));
        if (linkClick && (bool)WindowType.GetMethod("OpenUrlAt", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { style, rect, rich, pressPoint }))
            press.Use();
        EditorGUI.SelectableLabel(rect, rich, style);
        EditorGUILayout.EndScrollView();
        if (Event.current.type == EventType.Repaint) labelRect = rect;
        // As the window's input line below the output.
        input = EditorGUILayout.TextField(input);
    }

    // Window point over a character of the displayed text (rich text without tags, which Unity's caret geometry
    // indexes), from the drawing geometry of the whole label rectangle: the text is vertically centered in it
    // (the window's label is taller than short output too). UnityTerminalWindow maps clicks the other way.
    private Vector2 At(string text, int offset)
    {
        string shown = System.Text.RegularExpressions.Regex.Replace(rich, "<noparse>(.*?)</noparse>|<[^>]*>", m => m.Groups[1].Value);
        int index = shown.IndexOf(text, StringComparison.Ordinal) + offset;
        var content = new GUIContent(rich);
        Vector2 left = style.GetCursorPixelPosition(labelRect, content, index), right = style.GetCursorPixelPosition(labelRect, content, index + 1);
        return new Vector2((left.x + right.x) / 2, left.y + style.lineHeight / 2);
    }

    private void Click(Vector2 point, EventModifiers modifiers)
    {
        SendEvent(new Event { type = EventType.MouseDown, mousePosition = point, button = 0, clickCount = 1, modifiers = modifiers });
        SendEvent(new Event { type = EventType.MouseUp, mousePosition = point, button = 0, clickCount = 1, modifiers = modifiers });
    }

    private void Check(string name, string expected)
    {
        bool ok = opened.ToString() == expected;
        if (!ok) failures++;
        log.AppendLine((ok ? "PASS: " : "FAIL: ") + name + " opened=[" + opened + "] expected=[" + expected + "]");
        opened.Length = 0;
    }

    private void Tick()
    {
        if (EditorApplication.timeSinceStartup < next || labelRect.width <= 1) { Repaint(); return; }
        next = EditorApplication.timeSinceStartup + 0.4;
        switch (stage++)
        {
            case 0:
                Click(At("example.com", 3), EventModifiers.Control);
                Check("Ctrl+click on a colored, bold URL opens it", "https://example.com/path?q=1|");
                Click(At("https://example.com", 0), EventModifiers.Control);
                Check("Ctrl+click on its first character opens it", "https://example.com/path?q=1|");
                Click(At("q=1", 2), EventModifiers.Control);
                Check("Ctrl+click on its last character opens it", "https://example.com/path?q=1|");
                Click(At("example.com", 3), EventModifiers.None);
                Check("a plain click does not open it", "");
                Click(At("Visit", 2), EventModifiers.Control);
                Check("Ctrl+click on other text opens nothing", "");
                Click(At("docs.unity3d", 4), EventModifiers.Control);
                Check("Ctrl+click after escaped '<' text opens the URL without its comma", "https://docs.unity3d.com/Manual/index.html|");
                {
                    // Only a click on the URL's characters counts, not the nearest caret of a point elsewhere.
                    Vector2 tail = At("tail", 3);
                    Click(tail, EventModifiers.Control);
                    Check("Ctrl+click on the last character of a line-ending URL opens it", "https://example.org/tail|");
                    Click(new Vector2(tail.x + 60, tail.y), EventModifiers.Control);
                    Check("Ctrl+click past the end of that line opens nothing", "");
                    Click(new Vector2(tail.x, labelRect.yMax - 4), EventModifiers.Control);
                    Check("Ctrl+click in the empty space below the text opens nothing", "");
                    Click(new Vector2(At("example.com", 3).x, labelRect.y + 3), EventModifiers.Control);
                    Check("Ctrl+click in the empty space above the text opens nothing", "");
                    Click(new Vector2(tail.x, labelRect.yMax + 12), EventModifiers.Control);
                    Check("Ctrl+click below the label opens nothing", "");
                }
                // Text whose last line is a URL (no trailing newline to take the clicks below it).
                rich = "see https://example.net/x";
                Repaint();
                return;
            case 1:
                {
                    Vector2 url = At("example.net", 2);
                    Click(url, EventModifiers.Control);
                    Check("last-line URL: Ctrl+click on it opens it", "https://example.net/x|");
                    Click(new Vector2(url.x, labelRect.yMax - 4), EventModifiers.Control);
                    Check("last-line URL: Ctrl+click in the empty space below it opens nothing", "");
                    Click(new Vector2(url.x, labelRect.y + 3), EventModifiers.Control);
                    Check("last-line URL: Ctrl+click in the empty space above it opens nothing", "");
                    Click(new Vector2(labelRect.xMax - 10, url.y), EventModifiers.Control);
                    Check("last-line URL: Ctrl+click past its end opens nothing", "");
                    // The browser takes focus when the URL opens, and the release of that click may never reach
                    // Unity: the label keeps the click (hotControl) it took on the press.
                    SendEvent(new Event { type = EventType.MouseDown, mousePosition = url, button = 0, clickCount = 1, modifiers = EventModifiers.Control });
                    Check("Ctrl+click whose release is lost opens it", "https://example.net/x|");
                    Click(url, EventModifiers.Control);
                    Check("Ctrl+click again after a click whose release was lost opens it", "https://example.net/x|");
                    Click(url, EventModifiers.Control);
                    Check("and once more", "https://example.net/x|");
                }
                return;
            default:
                log.AppendLine(failures == 0 ? "RESULT: PASS" : "RESULT: FAIL (" + failures + ")");
                File.WriteAllText(ResultPath, log.ToString());
                Close();
                return;
        }
    }
}
