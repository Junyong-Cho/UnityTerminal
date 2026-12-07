// Run in the open Unity project (no window shown, no shell started, no input sent):
//   unity command script eval --file Packages/com.catch.unityterminal/Tests~/PendingCompositionEval.cs
// Focus leaving mid-composition commits the syllable: the interactive view sends it, the Classic Input Line inserts it
// at the caret. No window is shown and no shell started (OnEnable/OnDisable replaced).
public sealed class PendingCompositionProbeWindow : UnityTerminal.UnityTerminalWindow { private void OnEnable() { } private void OnDisable() { } }
var asm = typeof(UnityTerminal.UnityTerminalWindow).Assembly;
var fl = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
var log = new System.Text.StringBuilder(); int failures = 0;
System.Action<string, bool, string> check = (name, ok, detail) => { if (!ok) failures++; log.AppendLine((ok ? "PASS: " : "FAIL: ") + name + (ok ? "" : "  [" + detail + "]")); };
var compType = asm.GetType("UnityTerminal.TerminalComposition");
System.Action<object, string> setPending = (comp, text) => compType.GetField("pendingText", fl).SetValue(comp, text);

// Interactive view: the pending syllable goes to the app once.
var screen = System.Activator.CreateInstance(asm.GetType("UnityTerminal.TerminalScreen"), new object[] { 80, 24 });
var viewType = asm.GetType("UnityTerminal.InteractiveTerminalView");
var view = System.Activator.CreateInstance(viewType, new object[] { screen });
var sent = new System.Text.StringBuilder();
viewType.GetField("Send").SetValue(view, (System.Action<string>)(s => sent.Append(s)));
object viewComp = viewType.GetField("composition", fl).GetValue(view);
setPending(viewComp, "한");
viewType.GetMethod("CommitPendingComposition").Invoke(view, null);
viewType.GetMethod("CommitPendingComposition").Invoke(view, null);
check("interactive: the unfinished syllable is sent once", sent.ToString() == "한", sent.ToString());
sent.Length = 0;
viewType.GetMethod("CommitPendingComposition").Invoke(view, null);
check("interactive: nothing is sent without a pending composition", sent.Length == 0, sent.ToString());

// Classic Input Line: inserted at the caret, replacing a selection, through RestoreInputMethod (focus leaving).
var window = UnityEngine.ScriptableObject.CreateInstance<PendingCompositionProbeWindow>();
try
{
    var wt = typeof(UnityTerminal.UnityTerminalWindow);
    object comp = wt.GetField("inputComposition", fl).GetValue(window);
    System.Func<string, int, int, string, string> leave = (input, cursor, select, pending) =>
    {
        wt.GetField("currentInput", fl).SetValue(window, input);
        wt.GetField("inputCursorIndex", fl).SetValue(window, cursor);
        wt.GetField("inputSelectIndex", fl).SetValue(window, select);
        wt.GetField("inputMethodActive", fl).SetValue(window, true);
        setPending(comp, pending);
        wt.GetMethod("RestoreInputMethod", fl).Invoke(window, null);
        return (string)wt.GetField("currentInput", fl).GetValue(window) + "|caret=" + wt.GetField("pendingCaret", fl).GetValue(window);
    };
    string r1 = leave("echo 안녕", 7, 7, "하");
    check("classic: appended at the caret", r1 == "echo 안녕하|caret=8", r1);
    string r2 = leave("echo AB", 5, 5, "한");
    check("classic: inserted in the middle", r2 == "echo 한AB|caret=6", r2);
    string r3 = leave("echo ABC", 5, 7, "한");
    check("classic: replaces a selection", r3 == "echo 한C|caret=6", r3);
    string r4 = leave("echo", 4, 4, "");
    check("classic: unchanged without a pending composition", r4 == "echo|caret=-1" || r4.StartsWith("echo|"), r4);
    wt.GetField("pendingCaret", fl).SetValue(window, -1);
}
finally { UnityEngine.Object.DestroyImmediate(window); }
log.AppendLine(failures == 0 ? "ALL PASS" : failures + " FAILED");
return log.ToString();
