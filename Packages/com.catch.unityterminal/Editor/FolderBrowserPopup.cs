using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace UnityTerminal
{
    // The terminal toolbar's File Explorer button: a small popup listing one folder's subfolders at a time, so long
    // names and deep folders stay readable. A double click (or Right) enters a folder, Back (or Left/Backspace) goes
    // up to the project folder at most, a click selects. Open (or Enter) shows the selected folder in File Explorer,
    // or the folder being listed when none is selected. Esc closes.
    internal sealed class FolderBrowserPopup : PopupWindowContent
    {
        private const float RowHeight = 18, IconSize = 16, HeaderHeight = 26, FooterHeight = 48, Margin = 4;
        private static readonly Vector2 PopupSize = new Vector2(360, 400);
        private readonly string root;
        private readonly Action<string> open;
        private string current;
        private readonly List<string> folders = new List<string>();
        private int selected = -1;
        private Vector2 scroll;
        private bool revealSelected;
        private Texture folderIcon;

        // rootPath: the top folder; Back stops there. startPath: the folder listed first; one outside rootPath (or
        // missing) lists rootPath instead.
        public FolderBrowserPopup(string rootPath, string startPath, Action<string> open)
        {
            this.open = open;
            root = Normalize(rootPath) ?? rootPath;
            string start = Normalize(startPath);
            Enter(start != null && IsUnderRoot(start) && Directory.Exists(start) ? start : root, null);
        }

        public override Vector2 GetWindowSize() { return PopupSize; }

        private static string Normalize(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try { return Path.GetFullPath(path).TrimEnd('\\', '/'); } catch (Exception) { return null; }
        }

        // C:\a\bc is not under C:\a\b.
        private bool IsUnderRoot(string path)
        {
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
            return path.Length == root.Length || path[root.Length] == '\\' || path[root.Length] == '/';
        }

        // Lists folder; select: a subfolder to select in it, or null for none.
        private void Enter(string folder, string select)
        {
            current = folder;
            folders.Clear();
            folders.AddRange(Folders(folder));
            folders.Sort((a, b) => string.Compare(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase));
            selected = select == null ? -1 : folders.FindIndex(f => string.Equals(f, select, StringComparison.OrdinalIgnoreCase));
            scroll = Vector2.zero;
            revealSelected = selected >= 0;
            revealPathEnd = true; // a scrolling path shows its end (the folder now listed)
        }

        private bool CanGoBack { get { return !string.Equals(current, root, StringComparison.OrdinalIgnoreCase); } }

        private void GoBack()
        {
            if (!CanGoBack) return;
            string parent = Normalize(Path.GetDirectoryName(current));
            if (parent == null || !IsUnderRoot(parent)) parent = root;
            Enter(parent, null); // nothing selected: Open then opens the folder Back went to
        }

        // Hidden folders (.git and the like) are left out, as in the Project window; unreadable ones list nothing.
        private static IEnumerable<string> Folders(string path)
        {
            string[] all;
            try { all = Directory.GetDirectories(path); } catch (Exception) { yield break; }
            foreach (string folder in all)
            {
                bool hidden;
                try { hidden = (File.GetAttributes(folder) & FileAttributes.Hidden) != 0; } catch (Exception) { hidden = true; }
                if (!hidden) yield return folder;
            }
        }

        private string Target { get { return selected >= 0 && selected < folders.Count ? folders[selected] : current; } }

        public override void OnGUI(Rect rect)
        {
            if (folderIcon == null) folderIcon = EditorGUIUtility.IconContent("Folder Icon").image;
            HandleKeys();

            // Header: Back and the folder being listed as clickable folder names from the project folder. It grows by a
            // line for each line the names take (a long path is not shortened), up to MaxHeaderHeight; a path taller
            // than that scrolls inside the header (showing its end, the current folder, after each move). The list and
            // the Open footer below always keep their room.
            bool scrollNames;
            float namesWidth, namesHeight;
            float headerHeight = LayoutHeader(rect.width, rect.height, out namesWidth, out namesHeight, out scrollNames);
            Rect header = new Rect(rect.x + Margin, rect.y + Margin, rect.width - Margin * 2, headerHeight - Margin * 2);
            EditorGUI.BeginDisabledGroup(!CanGoBack);
            if (GUI.Button(new Rect(header.x, header.y, 48, HeaderHeight - Margin * 2), new GUIContent("Back", "Go up a folder (Left, Backspace)"), EditorStyles.miniButton)) GoBack();
            EditorGUI.EndDisabledGroup();
            Rect namesArea = new Rect(header.x + 54, header.y, rect.width - Margin * 2 - 54, header.height);
            string jump;
            if (scrollNames)
            {
                if (revealPathEnd && Event.current.type == EventType.Repaint) { crumbScroll.y = Mathf.Max(0, namesHeight - namesArea.height); revealPathEnd = false; }
                crumbScroll = GUI.BeginScrollView(namesArea, crumbScroll, new Rect(0, 0, namesWidth, namesHeight), false, true);
                jump = DrawBreadcrumbs(new Rect(0, 0, namesWidth, namesHeight));
                GUI.EndScrollView();
            }
            else jump = DrawBreadcrumbs(namesArea);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y + headerHeight, rect.width, 1), new Color(0, 0, 0, 0.3f));
            if (jump != null) { Enter(jump, null); editorWindow.Repaint(); }

            // The subfolders of the current folder.
            Rect listRect = new Rect(rect.x, rect.y + headerHeight + 1, rect.width, rect.height - headerHeight - 1 - FooterHeight);
            float contentHeight = folders.Count * RowHeight;
            bool vertical = contentHeight > listRect.height;
            Rect content = new Rect(0, 0, listRect.width - (vertical ? 14 : 0), contentHeight);
            if (revealSelected && Event.current.type == EventType.Repaint)
            {
                float top = selected * RowHeight;
                if (top < scroll.y) scroll.y = top;
                else if (top + RowHeight > scroll.y + listRect.height) scroll.y = top + RowHeight - listRect.height;
                revealSelected = false;
            }
            if (folders.Count == 0)
                GUI.Label(new Rect(listRect.x + 8, listRect.y + 4, listRect.width - 16, RowHeight), "No folders", EditorStyles.centeredGreyMiniLabel);
            scroll = GUI.BeginScrollView(listRect, scroll, content, false, false);
            int first = Mathf.Max(0, (int)(scroll.y / RowHeight)), last = Mathf.Min(folders.Count - 1, (int)((scroll.y + listRect.height) / RowHeight));
            string enter = null;
            for (int i = first; i <= last; i++)
                if (DrawRow(i, new Rect(0, i * RowHeight, content.width, RowHeight))) enter = folders[i];
            GUI.EndScrollView();
            // A click below the rows clears the selection, so Open opens the folder being listed.
            if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && listRect.Contains(Event.current.mousePosition))
            { selected = -1; Event.current.Use(); editorWindow.Repaint(); }
            if (enter != null) { Enter(enter, null); editorWindow.Repaint(); }

            // Footer: what Open opens.
            Rect footer = new Rect(rect.x + Margin, rect.yMax - FooterHeight + Margin, rect.width - Margin * 2, FooterHeight - Margin * 2);
            EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - FooterHeight, rect.width, 1), new Color(0, 0, 0, 0.3f));
            string target = Target;
            GUI.Label(new Rect(footer.x, footer.y, footer.width, 18), new GUIContent(FitStart(target, footer.width, EditorStyles.miniLabel), target), EditorStyles.miniLabel);
            EditorGUI.BeginDisabledGroup(!Directory.Exists(target));
            if (GUI.Button(new Rect(footer.xMax - 80, footer.yMax - 20, 80, 20), new GUIContent("Open", "Open in File Explorer (Enter)"))) OpenTarget();
            EditorGUI.EndDisabledGroup();
        }

        // Returns true when the row was double-clicked (enter that folder).
        private bool DrawRow(int index, Rect row)
        {
            Event e = Event.current;
            if (index == selected && e.type == EventType.Repaint)
                EditorGUI.DrawRect(row, EditorGUIUtility.isProSkin ? new Color(0.17f, 0.36f, 0.53f) : new Color(0.24f, 0.48f, 0.9f, 0.6f));
            Rect icon = new Rect(row.x + 6, row.y + (row.height - IconSize) / 2, IconSize, IconSize);
            if (folderIcon != null && e.type == EventType.Repaint) GUI.DrawTexture(icon, folderIcon, ScaleMode.ScaleToFit);
            string name = Path.GetFileName(folders[index]);
            GUI.Label(new Rect(icon.xMax + 4, row.y, row.xMax - icon.xMax - 4, row.height), new GUIContent(name, name));
            if (e.type != EventType.MouseDown || e.button != 0 || !row.Contains(e.mousePosition)) return false;
            selected = index;
            e.Use();
            editorWindow.Repaint();
            return e.clickCount == 2;
        }

        // The folder being listed as a path of folder names from the project folder, like the Project window's: clicking
        // a name lists that folder. The current folder (last, bold) is not a link. A path wider than the popup continues
        // on the next lines (nothing is shortened); a single name wider than a line wraps within its own lines.
        private const string BreadcrumbSeparator = "  ›  ";
        private const float CrumbLineHeight = 18;
        private GUIStyle crumbStyle, crumbCurrentStyle, crumbWrapStyle, crumbCurrentWrapStyle;
        private List<KeyValuePair<string, string>> crumbList;
        private readonly List<Rect> crumbCells = new List<Rect>();
        private float crumbSeparatorWidth;

        // Places the names for a header of width; returns the height they need. Cells are relative to the header.
        private float LayoutBreadcrumbs(float width)
        {
            if (crumbStyle == null)
            {
                crumbStyle = new GUIStyle(EditorStyles.label) { padding = new RectOffset(1, 1, 2, 2) };
                crumbStyle.normal.textColor = EditorGUIUtility.isProSkin ? new Color(0.55f, 0.75f, 1f) : new Color(0.1f, 0.3f, 0.75f);
                crumbStyle.hover.textColor = EditorGUIUtility.isProSkin ? new Color(0.75f, 0.88f, 1f) : new Color(0.05f, 0.2f, 0.55f);
                crumbCurrentStyle = new GUIStyle(EditorStyles.boldLabel) { padding = new RectOffset(1, 1, 2, 2) };
                crumbWrapStyle = new GUIStyle(crumbStyle) { wordWrap = true };
                crumbCurrentWrapStyle = new GUIStyle(crumbCurrentStyle) { wordWrap = true };
            }
            crumbList = Breadcrumbs(root, current);
            crumbSeparatorWidth = EditorStyles.label.CalcSize(new GUIContent(BreadcrumbSeparator)).x;
            var widths = new float[crumbList.Count];
            for (int i = 0; i < crumbList.Count; i++)
                widths[i] = (i == crumbList.Count - 1 ? crumbCurrentStyle : crumbStyle).CalcSize(new GUIContent(crumbList[i].Key)).x;
            int[] rows = CrumbRows(widths, crumbSeparatorWidth, width);
            crumbCells.Clear();
            float x = 0, y = 0, rowHeight = CrumbLineHeight;
            for (int i = 0; i < crumbList.Count; i++)
            {
                if (i > 0 && rows[i] != rows[i - 1]) { y += rowHeight; x = 0; rowHeight = CrumbLineHeight; }
                bool last = i == crumbList.Count - 1;
                if (widths[i] > width)
                {
                    // Too wide for a line: its own lines, wrapped.
                    GUIStyle wrap = last ? crumbCurrentWrapStyle : crumbWrapStyle;
                    float height = Mathf.Max(CrumbLineHeight, wrap.CalcHeight(new GUIContent(crumbList[i].Key), width));
                    crumbCells.Add(new Rect(0, y, width, height));
                    rowHeight = height;
                    x = width;
                }
                else
                {
                    crumbCells.Add(new Rect(x, y, widths[i], CrumbLineHeight));
                    x += widths[i] + crumbSeparatorWidth;
                }
            }
            return y + rowHeight;
        }

        // The list keeps at least this much (four rows) whatever the path; the header gets at most what is left
        // above it, and never more than 45% of the popup.
        private const float MinListHeight = RowHeight * 4;
        internal static float MaxHeaderHeight(float popupHeight)
        {
            return Mathf.Max(HeaderHeight, Mathf.Min(popupHeight * 0.45f, popupHeight - FooterHeight - 1 - MinListHeight));
        }

        private Vector2 crumbScroll;
        private bool revealPathEnd = true;

        // Lays out the names for a popup of width x height and returns the header height. scroll: the names are taller
        // than MaxHeaderHeight allows and scroll inside the header (laid out narrower, for the scroll bar); namesWidth
        // and namesHeight are then the scrolled content's size.
        internal float LayoutHeader(float width, float height, out float namesWidth, out float namesHeight, out bool scroll)
        {
            float maximum = MaxHeaderHeight(height);
            namesWidth = width - Margin * 2 - 54;
            namesHeight = LayoutBreadcrumbs(namesWidth);
            scroll = Margin * 2 + namesHeight > maximum;
            if (!scroll) return Mathf.Max(HeaderHeight, Margin * 2 + namesHeight);
            namesWidth -= VerticalScrollbarWidth(); // so the names never need a horizontal scroll bar
            namesHeight = LayoutBreadcrumbs(namesWidth);
            return maximum;
        }

        // What a vertical scroll bar takes from a scroll view's width in the current GUI skin (15 px in Unity 6's
        // editor skins), its margins included. Outside OnGUI (tests) the editor's built-in skin is used.
        internal static float VerticalScrollbarWidth()
        {
            GUIStyle bar = Event.current != null ? GUI.skin.verticalScrollbar : EditorGUIUtility.GetBuiltinSkin(EditorSkin.Inspector).verticalScrollbar;
            return Mathf.Max(1, bar.fixedWidth) + bar.margin.left + bar.margin.right;
        }

        // Draws the names placed by LayoutBreadcrumbs at area's corner. Returns the folder clicked, or null.
        private string DrawBreadcrumbs(Rect area)
        {
            string jump = null;
            for (int i = 0; i < crumbList.Count && i < crumbCells.Count; i++)
            {
                bool last = i == crumbList.Count - 1;
                Rect cell = crumbCells[i];
                cell.x += area.x; cell.y += area.y;
                bool wrapped = cell.height > CrumbLineHeight;
                if (last)
                {
                    GUI.Label(cell, new GUIContent(crumbList[i].Key, current), wrapped ? crumbCurrentWrapStyle : crumbCurrentStyle);
                    continue;
                }
                EditorGUIUtility.AddCursorRect(cell, MouseCursor.Link);
                if (GUI.Button(cell, new GUIContent(crumbList[i].Key, crumbList[i].Value), wrapped ? crumbWrapStyle : crumbStyle)) jump = crumbList[i].Value;
                // The separator follows the name on its line (at a line end it is simply left out).
                bool nextOnSameLine = i + 1 < crumbCells.Count && Mathf.Approximately(crumbCells[i + 1].y, crumbCells[i].y) && !wrapped;
                if (nextOnSameLine)
                    GUI.Label(new Rect(cell.xMax, cell.y, crumbSeparatorWidth, CrumbLineHeight), BreadcrumbSeparator, EditorStyles.label);
            }
            return jump;
        }

        // (name, folder) from the project folder down to folder, which must be the root or under it.
        internal static List<KeyValuePair<string, string>> Breadcrumbs(string root, string folder)
        {
            var crumbs = new List<KeyValuePair<string, string>>();
            string name = Path.GetFileName(root);
            crumbs.Add(new KeyValuePair<string, string>(string.IsNullOrEmpty(name) ? root : name, root));
            if (folder.Length <= root.Length) return crumbs;
            string path = root;
            foreach (string part in folder.Substring(root.Length).Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                path = Path.Combine(path, part);
                crumbs.Add(new KeyValuePair<string, string>(part, path));
            }
            return crumbs;
        }

        // The line of each name when names (widths, a separator after each but the last) fill lines of width: a name
        // that does not fit after others starts the next line; a name wider than a line has its lines to itself.
        internal static int[] CrumbRows(float[] widths, float separator, float width)
        {
            var rows = new int[widths.Length];
            int row = 0; float x = 0;
            for (int i = 0; i < widths.Length; i++)
            {
                if (x > 0 && x + widths[i] > width) { row++; x = 0; }
                rows[i] = row;
                if (widths[i] > width) { row++; x = 0; continue; }
                x += widths[i] + separator;
            }
            return rows;
        }

        // Cuts the start of text (with a leading "...") until it fits width.
        private static string FitStart(string text, float width, GUIStyle style)
        {
            if (style.CalcSize(new GUIContent(text)).x <= width) return text;
            for (int start = 1; start < text.Length; start++)
            {
                string cut = "..." + text.Substring(start);
                if (style.CalcSize(new GUIContent(cut)).x <= width) return cut;
            }
            return text;
        }

        private void HandleKeys()
        {
            Event e = Event.current;
            if (e.type != EventType.KeyDown) return;
            switch (e.keyCode)
            {
                case KeyCode.UpArrow: selected = selected < 0 ? folders.Count - 1 : Mathf.Max(0, selected - 1); break;
                case KeyCode.DownArrow: if (folders.Count > 0) selected = Mathf.Min(folders.Count - 1, selected + 1); break;
                case KeyCode.RightArrow: if (selected >= 0 && selected < folders.Count) Enter(folders[selected], null); break;
                case KeyCode.LeftArrow:
                case KeyCode.Backspace: GoBack(); break;
                case KeyCode.Return:
                case KeyCode.KeypadEnter: OpenTarget(); break;
                default: return;
            }
            revealSelected = selected >= 0;
            e.Use();
            editorWindow.Repaint();
        }

        private void OpenTarget()
        {
            string target = Target;
            if (!Directory.Exists(target)) return;
            editorWindow.Close();
            open(target);
        }
    }
}
