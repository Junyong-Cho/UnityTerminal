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
        private GUIStyle pathStyle;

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
            if (pathStyle == null) pathStyle = new GUIStyle(EditorStyles.boldLabel) { clipping = TextClipping.Clip };
            HandleKeys();

            // Header: Back and the folder being listed, relative to the project folder's parent. A long path keeps
            // its end (the folder names nearest the list) and drops its start.
            Rect header = new Rect(rect.x + Margin, rect.y + Margin, rect.width - Margin * 2, HeaderHeight - Margin * 2);
            EditorGUI.BeginDisabledGroup(!CanGoBack);
            if (GUI.Button(new Rect(header.x, header.y, 48, header.height), new GUIContent("Back", "Go up a folder (Left, Backspace)"), EditorStyles.miniButton)) GoBack();
            EditorGUI.EndDisabledGroup();
            Rect title = new Rect(header.x + 54, header.y, header.width - 54, header.height);
            string parentOfRoot = Path.GetDirectoryName(root);
            string shown = parentOfRoot != null && current.Length > parentOfRoot.Length ? current.Substring(parentOfRoot.Length).TrimStart('\\', '/') : current;
            GUI.Label(title, new GUIContent(FitStart(shown, title.width, pathStyle), current), pathStyle);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y + HeaderHeight, rect.width, 1), new Color(0, 0, 0, 0.3f));

            // The subfolders of the current folder.
            Rect listRect = new Rect(rect.x, rect.y + HeaderHeight + 1, rect.width, rect.height - HeaderHeight - 1 - FooterHeight);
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
