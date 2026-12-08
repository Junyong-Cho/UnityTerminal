// Run in the open Unity project (no window is shown):
//   unity command script eval --file Packages/com.catch.unityterminal/Tests~/FolderBreadcrumbsEval.cs
// The folder popup's path of folder names (FolderBrowserPopup.Breadcrumbs) and how they fill lines (CrumbRows).
var t = typeof(UnityTerminal.UnityTerminalWindow).Assembly.GetType("UnityTerminal.FolderBrowserPopup");
var st = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
var log = new System.Text.StringBuilder(); int failures = 0;
System.Action<string, bool, string> check = (name, ok, detail) => { if (!ok) failures++; log.AppendLine((ok ? "PASS: " : "FAIL: ") + name + (ok ? "" : "  [" + detail + "]")); };
System.Func<string, string, string> crumbs = (root, folder) =>
{
    var list = (System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, string>>)t.GetMethod("Breadcrumbs", st).Invoke(null, new object[] { root, folder });
    return string.Join(" | ", list.Select(p => p.Key + "=" + p.Value));
};
string r = @"C:\Work\Project";
check("root alone", crumbs(r, r) == @"Project=C:\Work\Project", crumbs(r, r));
check("nested folder: every level links to its folder",
    crumbs(r, @"C:\Work\Project\Packages\com.catch.unityterminal\Editor") ==
    @"Project=C:\Work\Project | Packages=C:\Work\Project\Packages | com.catch.unityterminal=C:\Work\Project\Packages\com.catch.unityterminal | Editor=C:\Work\Project\Packages\com.catch.unityterminal\Editor",
    crumbs(r, @"C:\Work\Project\Packages\com.catch.unityterminal\Editor"));
check("Korean folder names", crumbs(r, @"C:\Work\Project\Assets\한글 폴더") == @"Project=C:\Work\Project | Assets=C:\Work\Project\Assets | 한글 폴더=C:\Work\Project\Assets\한글 폴더", crumbs(r, @"C:\Work\Project\Assets\한글 폴더"));
System.Func<float[], float, string> rows = (widths, width) => string.Join(",", (int[])t.GetMethod("CrumbRows", st).Invoke(null, new object[] { widths, 10f, width }));
check("all names fit: one line", rows(new[] { 50f, 50f, 50f }, 200) == "0,0,0", rows(new[] { 50f, 50f, 50f }, 200));
check("too long: the names continue on the next line (nothing shortened)", rows(new[] { 50f, 50f, 50f, 50f }, 150) == "0,0,1,1", rows(new[] { 50f, 50f, 50f, 50f }, 150));
check("a name wider than a line has its own lines; the next one starts a new line", rows(new[] { 50f, 400f, 50f }, 150) == "0,1,2", rows(new[] { 50f, 400f, 50f }, 150));
check("first name wider than a line", rows(new[] { 400f, 50f }, 150) == "0,1", rows(new[] { 400f, 50f }, 150));

// Header height (LayoutHeader with the real styles) for the 360 x 400 popup: however deep or long the path, the header
// stays within MaxHeaderHeight, the folder list keeps at least four rows and the Open footer stays below; a path taller
// than that scrolls inside the header with every name laid out (nothing shortened).
var fl = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
string project = System.IO.Path.GetFullPath(".");
var popup = System.Activator.CreateInstance(t, fl, null, new object[] { project, project, (System.Action<string>)(p => { }) }, null);
float maxHeader = (float)t.GetMethod("MaxHeaderHeight", st).Invoke(null, new object[] { 400f });
foreach (int depth in new[] { 0, 1, 7, 12, 20 })
{
    string folder = project;
    for (int i = 0; i < depth; i++) folder = System.IO.Path.Combine(folder, "LongFolder_" + new string('M', 30) + i);
    t.GetField("current", fl).SetValue(popup, folder);
    var args = new object[] { 360f, 400f, 0f, 0f, false };
    float header = (float)t.GetMethod("LayoutHeader", fl).Invoke(popup, args);
    float namesHeight = (float)args[3]; bool scroll = (bool)args[4];
    float list = 400 - header - 1 - 48;
    // The names fit beside the real scroll bar (no horizontal scroll bar): names area 360 - 8 - 54 = 298.
    float bar = (float)t.GetMethod("VerticalScrollbarWidth", st).Invoke(null, null);
    bool fitsBeside = !scroll || (float)args[2] + bar <= 298.01f;
    check("depth " + depth + ": header within its limit, list keeps 4 rows, footer clear" + (scroll ? " (path scrolls)" : ""),
        header <= maxHeader && list >= 72 && header + 1 + list + 48 <= 400.01f && (!scroll || namesHeight > header - 8) && fitsBeside,
        "header=" + header + " list=" + list + " names=" + namesHeight + " scroll=" + scroll + " namesWidth=" + args[2] + " bar=" + bar);
}
string longName = System.IO.Path.Combine(project, new string('W', 400));
t.GetField("current", fl).SetValue(popup, longName);
var longArgs = new object[] { 360f, 400f, 0f, 0f, false };
float longHeader = (float)t.GetMethod("LayoutHeader", fl).Invoke(popup, longArgs);
check("one name far wider than a line: header within its limit, list keeps 4 rows", longHeader <= maxHeader && 400 - longHeader - 49 >= 72, "header=" + longHeader);
log.AppendLine(failures == 0 ? "ALL PASS" : failures + " FAILED");
return log.ToString();
