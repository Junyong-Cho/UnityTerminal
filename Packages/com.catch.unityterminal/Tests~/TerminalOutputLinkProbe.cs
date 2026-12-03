using System;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace UnityTerminal.Tests
{
    // Copy to Assets/Editor and create Temp/RunTerminalOutputLinkProbe, then Refresh.
    // Ctrl+click on a URL in the real window's primary output, several times in a row: the output label takes
    // keyboard focus on the first click. Runs without a shell; opening is replaced to record the URL.
    // Writes Temp/TerminalOutputLinkProbe.result.txt.
    public sealed class TerminalOutputLinkProbe : UnityTerminalWindow
    {
        private static readonly Type Base = typeof(UnityTerminalWindow);
        private static readonly Type ViewType = Base.Assembly.GetType("UnityTerminal.InteractiveTerminalView");
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly StringBuilder log = new StringBuilder(), opened = new StringBuilder();
        private object originalOpenUrl;
        private int stage, failures, paints;
        private Vector2 hoverPoint;
        private double next;

        private void OnEnable() { wantsMouseMove = true; }
        private void OnDisable()
        {
            EditorApplication.update -= Tick;
            if (originalOpenUrl != null) ViewType.GetField("OpenUrl", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, originalOpenUrl);
            Base.GetMethod("OnDisable", Hidden).Invoke(this, null);
        }

        [InitializeOnLoadMethod]
        private static void Requested()
        {
            const string marker = "Temp/RunTerminalOutputLinkProbe";
            if (AssetDatabase.IsAssetImportWorkerProcess() || !File.Exists(marker)) return;
            File.Delete(marker);
            EditorApplication.delayCall += () =>
            {
                var window = CreateInstance<TerminalOutputLinkProbe>();
                window.titleContent = new GUIContent("Output Link Probe");
                window.position = new Rect(140, 140, 700, 360);
                window.Start();
                window.ShowUtility();
            };
        }

        private void Start()
        {
            Base.GetField("fontSize", Hidden).SetValue(this, 13);
            Base.GetMethod("AppendSystemMessage", Hidden).Invoke(this, new object[] {
                "PS C:\\Project> echo https://www.google.com\nhttps://www.google.com\nPS C:\\Project> \n" });
            var field = ViewType.GetField("OpenUrl", BindingFlags.Static | BindingFlags.NonPublic);
            originalOpenUrl = field.GetValue(null);
            field.SetValue(null, (Action<string>)(url => opened.Append(url).Append('|')));
            next = EditorApplication.timeSinceStartup + 0.6;
            EditorApplication.update += Tick;
        }

        // Window point over a character of the URL, from the output label's geometry with nothing focused (as
        // DrawOutputLog lays it out: the scroll view starts under the toolbar, the label at (3, 2) in it).
        private Vector2 UrlPoint(int offset)
        {
            var style = (GUIStyle)Base.GetField("terminalStyle", Hidden).GetValue(this);
            object buffer = Base.GetField("buffer", Hidden).GetValue(this);
            string rich = (string)buffer.GetType().GetMethod("GetRichText").Invoke(buffer, null);
            string shown = (string)Base.GetMethod("RichToPlain", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { rich });
            int index = shown.IndexOf("\nhttps://www.google.com", StringComparison.Ordinal) + 1 + offset;
            float width = Mathf.Max(1, position.width - 25);
            float height = (float)Base.GetField("measuredHeight", Hidden).GetValue(this);
            var label = new Rect(3, 2, width, height);
            var content = new GUIContent(rich);
            Vector2 left = style.GetCursorPixelPosition(label, content, index), right = style.GetCursorPixelPosition(label, content, index + 1);
            return new Vector2((left.x + right.x) / 2, left.y + style.lineHeight / 2) + ViewOrigin();
        }

        private Vector2 ViewOrigin() { return new Vector2(0, EditorStyles.toolbar.fixedHeight > 0 ? EditorStyles.toolbar.fixedHeight : 21); }

        private void Click(Vector2 point, EventModifiers modifiers)
        {
            SendEvent(new Event { type = EventType.MouseDown, mousePosition = point, button = 0, clickCount = 1, modifiers = modifiers });
            SendEvent(new Event { type = EventType.MouseUp, mousePosition = point, button = 0, clickCount = 1, modifiers = modifiers });
        }

        private void Move(Vector2 point, EventModifiers modifiers)
        {
            SendEvent(new Event { type = EventType.MouseMove, mousePosition = point, modifiers = modifiers });
        }

        // A point on "PS" of the first prompt line.
        private Vector2 PromptPoint() { return UrlPoint(-UrlStart() + 1); }

        private int UrlStart()
        {
            object buffer = Base.GetField("buffer", Hidden).GetValue(this);
            string rich = (string)buffer.GetType().GetMethod("GetRichText").Invoke(buffer, null);
            string shown = (string)Base.GetMethod("RichToPlain", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { rich });
            return shown.IndexOf("\nhttps://www.google.com", StringComparison.Ordinal) + 1;
        }

        // The underline is one rectangle per screen line, covering every character of the URL.
        private void Hover(string name, bool expected)
        {
            var rects = (System.Collections.Generic.List<Rect>)Base.GetField("linkRects", Hidden).GetValue(this);
            var style = (GUIStyle)Base.GetField("terminalStyle", Hidden).GetValue(this);
            float glyph = style.CalcSize(new GUIContent("M")).x - style.padding.horizontal;
            float width = 0;
            foreach (Rect r in rects) width += r.width;
            bool ok = expected ? rects.Count == 1 && Mathf.Abs(width - "https://www.google.com".Length * glyph) < glyph / 2 : rects.Count == 0;
            if (!ok) failures++;
            log.AppendLine((ok ? "PASS: " : "FAIL: ") + "hover: " + name + " rects=" + rects.Count + " width=" + width + " expected=" + ("https://www.google.com".Length * glyph));
        }

        private void Check(string name, string expected)
        {
            bool ok = opened.ToString() == expected;
            if (!ok) failures++;
            log.AppendLine((ok ? "PASS: " : "FAIL: ") + name + " opened=[" + opened + "] expected=[" + expected + "] keyboardControl=" + GUIUtility.keyboardControl);
            opened.Length = 0;
        }

        private void Tick()
        {
            if (EditorApplication.timeSinceStartup < next || Base.GetField("terminalStyle", Hidden).GetValue(this) == null) { Repaint(); return; }
            next = EditorApplication.timeSinceStartup + 0.3;
            try
            {
                switch (stage++)
                {
                    case 0:
                        Click(UrlPoint(12), EventModifiers.Control);
                        Check("first Ctrl+click on the URL opens it", "https://www.google.com|");
                        return;
                    case 1:
                        Click(UrlPoint(12), EventModifiers.Control);
                        Check("second Ctrl+click on the URL opens it", "https://www.google.com|");
                        return;
                    case 2:
                        Click(UrlPoint(5), EventModifiers.Control);
                        Check("third Ctrl+click, on another character, opens it", "https://www.google.com|");
                        return;
                    case 3:
                        Click(UrlPoint(3), EventModifiers.None);
                        Check("a plain click (selecting in the label) opens nothing", "");
                        Click(UrlPoint(15), EventModifiers.Control);
                        Check("Ctrl+click after a plain click opens it", "https://www.google.com|");
                        return;
                    case 4:
                        {
                            // Ctrl held over the URL: underlined across the whole URL (link rectangles) until released.
                            Vector2 url = UrlPoint(4);
                            Move(url, EventModifiers.Control);
                            Hover("moving over the URL with Ctrl held marks it", true);
                            Move(url, EventModifiers.None);
                            Hover("moving without Ctrl clears it", false);
                            SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.LeftControl, modifiers = EventModifiers.Control, mousePosition = url });
                            Hover("pressing Ctrl over the URL without moving marks it", true);
                            SendEvent(new Event { type = EventType.KeyUp, keyCode = KeyCode.LeftControl, mousePosition = url });
                            Hover("releasing Ctrl clears it", false);
                            Move(PromptPoint(), EventModifiers.Control);
                            Hover("Ctrl over other text marks nothing", false);
                            Move(url, EventModifiers.Control);
                            Hover("back over the URL with Ctrl marks it again", true);
                            SendEvent(new Event { type = EventType.MouseDown, mousePosition = PromptPoint(), button = 0, clickCount = 1 });
                            SendEvent(new Event { type = EventType.MouseUp, mousePosition = PromptPoint(), button = 0, clickCount = 1 });
                            Hover("a click without Ctrl (Ctrl released outside the window) clears it", false);
                        }
                        // Output long enough to scroll; the URL stays on the second line.
                        var filler = new StringBuilder();
                        for (int i = 0; i < 80; i++) filler.Append("filler line ").Append(i).Append('\n');
                        Base.GetMethod("AppendSystemMessage", Hidden).Invoke(this, new object[] { filler.ToString() });
                        Repaint();
                        return;
                    case 5:
                        Base.GetField("scrollPosition", Hidden).SetValue(this, Vector2.zero);
                        Repaint();
                        return;
                    case 6:
                        hoverPoint = UrlPoint(4);
                        Move(hoverPoint, EventModifiers.Control);
                        Hover("scrollable output: Ctrl over the URL marks it", true);
                        // The wheel under a still mouse: the URL scrolls away from under it.
                        SendEvent(new Event { type = EventType.ScrollWheel, delta = new Vector2(0, 10), mousePosition = hoverPoint, modifiers = EventModifiers.Control });
                        Repaint();
                        return;
                    case 7:
                        log.AppendLine("INFO: scrolled to " + Base.GetField("scrollPosition", Hidden).GetValue(this));
                        Hover("after Ctrl+wheel moved other text under the still mouse, it is no longer marked", false);
                        Base.GetField("scrollPosition", Hidden).SetValue(this, Vector2.zero);
                        Repaint();
                        return;
                    case 8:
                        Hover("scrolled back (as by the scrollbar) under the still mouse, it is marked again", true);
                        return;
                    default:
                        log.AppendLine(failures == 0 ? "RESULT: PASS" : "RESULT: FAIL (" + failures + ")");
                        File.WriteAllText("Temp/TerminalOutputLinkProbe.result.txt", log.ToString());
                        Close();
                        return;
                }
            }
            catch (Exception ex)
            {
                log.AppendLine("ERROR: " + ex);
                File.WriteAllText("Temp/TerminalOutputLinkProbe.result.txt", log.ToString());
                Close();
            }
        }
    }
}
