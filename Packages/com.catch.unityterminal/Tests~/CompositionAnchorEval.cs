// Run in the open Unity project (no window, shell or input is used):
//   unity command script eval --file Packages/com.catch.unityterminal/Tests~/CompositionAnchorEval.cs
// Composition position (InteractiveTerminalView.CompositionCell) against redraw states like Claude's.
var asm = System.AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetType("UnityTerminal.InteractiveTerminalView") != null);
var screenType = asm.GetType("UnityTerminal.TerminalScreen");
var viewType = asm.GetType("UnityTerminal.InteractiveTerminalView");
var fl = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
var log = new System.Text.StringBuilder(); int failures = 0;
System.Action<string, bool, string> check = (name, ok, detail) => { if (!ok) failures++; log.AppendLine((ok ? "PASS: " : "FAIL: ") + name + (ok ? "" : "  [" + detail + "]")); };
object screen = System.Activator.CreateInstance(screenType, new object[] { 68, 24 });
object view = System.Activator.CreateInstance(viewType, new object[] { screen });
System.Action<string> feed = text => screenType.GetMethod("Feed").Invoke(screen, new object[] { text });
System.Func<double, UnityEngine.Vector2Int> cell = now => (UnityEngine.Vector2Int)viewType.GetMethod("CompositionCell", fl).Invoke(view, new object[] { now });
string esc = "\u001b";
feed(esc + "[?1049h" + esc + "[22;3H" + esc + "[?25h");                   // input row, cursor shown at (2,21)
check("visible input cursor is the composition position", cell(0) == new UnityEngine.Vector2Int(2, 21), cell(0).ToString());
feed(esc + "[?25l" + esc + "[24;1H" + new string('-', 67));             // mid-redraw: hidden, at the status line end
check("a hidden mid-redraw cursor keeps the input position", cell(0.05) == new UnityEngine.Vector2Int(2, 21), cell(0.05).ToString());
feed(esc + "[22;3H" + esc + "[?25h");                                     // redraw finished
check("the shown cursor after the redraw is used", cell(0.10) == new UnityEngine.Vector2Int(2, 21), cell(0.10).ToString());
feed(esc + "[22;10H");                                                     // typing moved the visible cursor
check("a moving visible cursor is followed", cell(0.12) == new UnityEngine.Vector2Int(9, 21), cell(0.12).ToString());
feed(esc + "[?25l" + esc + "[5;5H");                                       // the app keeps the cursor hidden
check("briefly hidden: still the last input position", cell(0.20) == new UnityEngine.Vector2Int(9, 21), cell(0.20).ToString());
check("hidden longer than a redraw (0.3 s): the hidden cursor is followed", cell(0.60) == new UnityEngine.Vector2Int(4, 4), cell(0.60).ToString());
feed(esc + "[?25h" + esc + "[22;3H");
cell(0.7);
feed(esc + "[?25l" + esc + "[?1049l" + esc + "[3;7H");                    // back to the main page, hidden
check("switching page (alternate -> main) starts over", cell(0.71) == new UnityEngine.Vector2Int(6, 2), cell(0.71).ToString());
feed(esc + "[?25h" + esc + "[10;20H");
cell(0.8);
screenType.GetMethod("Resize").Invoke(screen, new object[] { 40, 12 });
feed(esc + "[?25l" + esc + "[2;2H");
check("a size change starts over", cell(0.81) == new UnityEngine.Vector2Int(1, 1), cell(0.81).ToString());

// Batches, as the window applies them: several states arrive between two draws, here "redraw done, cursor shown at the
// input" then "next redraw, cursor hidden at the status line", each sent through the real display state and observed
// as UnityTerminalWindow does after each applied state; the draw (CompositionCell) only ever sees the hidden one.
var protocol = asm.GetType("UnityTerminal.TerminalHostProtocol");
var writerType = typeof(System.IO.BinaryWriter); var readerType = typeof(System.IO.BinaryReader);
object source = System.Activator.CreateInstance(screenType, new object[] { 68, 24 });
object target = System.Activator.CreateInstance(screenType, new object[] { 68, 24 });
object batchView = System.Activator.CreateInstance(viewType, new object[] { target });
System.Action<string> send = text =>
{
    screenType.GetMethod("Feed").Invoke(source, new object[] { text });
    var write = System.Delegate.CreateDelegate(typeof(System.Action<System.IO.BinaryWriter>), source, screenType.GetMethod("WriteDisplayState", fl, null, new[] { writerType }, null));
    var read = System.Delegate.CreateDelegate(typeof(System.Action<System.IO.BinaryReader>), target, screenType.GetMethod("ReadDisplayState", fl));
    byte[] bytes = (byte[])protocol.GetMethod("Encode", fl | System.Reflection.BindingFlags.Static).Invoke(null, new object[] { write });
    protocol.GetMethod("Decode", fl | System.Reflection.BindingFlags.Static).Invoke(null, new object[] { bytes, read });
};
System.Func<double, UnityEngine.Vector2Int> batchCell = now => (UnityEngine.Vector2Int)viewType.GetMethod("CompositionCell", fl).Invoke(batchView, new object[] { now });
System.Action<double> observe = now => viewType.GetMethod("ObserveCursor", fl).Invoke(batchView, new object[] { now });
send(esc + "[?1049h" + esc + "[22;3H" + esc + "[?25h"); observe(0); batchCell(0);
bool held = true; string drift = "";
for (int i = 1; i <= 20; i++)
{
    double t = i * 0.05;
    send(esc + "[22;3H" + esc + "[?25h"); observe(t - 0.01);                       // shown at the input
    send(esc + "[?25l" + esc + "[24;1H" + new string('-', 67)); observe(t);      // hidden mid-redraw (last before the draw)
    UnityEngine.Vector2Int at = batchCell(t);
    if (at != new UnityEngine.Vector2Int(2, 21)) { held = false; drift = "t=" + t + " " + at; break; }
}
check("batches of shown + hidden states keep the input position for a second", held, drift);

// While Korean is being composed, a cursor hidden longer than a redraw does not move the composition.
object quiet = System.Activator.CreateInstance(screenType, new object[] { 68, 24 });
object quietView = System.Activator.CreateInstance(viewType, new object[] { quiet });
System.Func<double, UnityEngine.Vector2Int> quietCell = now => (UnityEngine.Vector2Int)viewType.GetMethod("CompositionCell", fl).Invoke(quietView, new object[] { now });
screenType.GetMethod("Feed").Invoke(quiet, new object[] { esc + "[22;3H" + esc + "[?25h" });
quietCell(0);
screenType.GetMethod("Feed").Invoke(quiet, new object[] { esc + "[?25l" + esc + "[24;60H" });
viewType.GetField("composing", fl).SetValue(quietView, true);
check("composing: a long-hidden cursor does not move the composition", quietCell(1.0) == new UnityEngine.Vector2Int(2, 21), quietCell(1.0).ToString());
viewType.GetField("composing", fl).SetValue(quietView, false);
check("after composing: the long-hidden cursor is followed again (0.3 s after it was first seen hidden)", quietCell(1.5) == new UnityEngine.Vector2Int(59, 23), quietCell(1.5).ToString());

log.AppendLine(failures == 0 ? "ALL PASS" : failures + " FAILED");
return log.ToString();
