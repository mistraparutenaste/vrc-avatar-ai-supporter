using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// ポーズのサムネイルグリッド。
    ///   クリック:そのポーズを当てる / Ctrl+クリック:選択に追加・解除 / Shift+クリック:範囲選択(一括撮影用)
    ///   ↑↓←→:隣のポーズへ移って当てる / 右クリック:Project で表示・一覧から外す
    ///   .anim をドロップ:一覧に追加 / フォルダをドロップ:ポーズフォルダに設定
    /// </summary>
    public sealed class PoseGridView
    {
        public readonly HashSet<string> Selection = new HashSet<string>();

        /// <summary>一覧が空のときに出す説明</summary>
        public string Placeholder = "上の「付属」で付属のポーズを使うか、ポーズフォルダを指定するか、\n" +
                                    ".anim・FBX・.unitypackage をここへドラッグ&ドロップしてください(エクスプローラーからでも OK)。";
        /// <summary>FBX・.unitypackage・外のファイルのドロップも受け付ける(ポーズの一覧)</summary>
        public bool AcceptImports;
        Vector2 _scroll;
        int _anchor = -1;
        int _scrollToIndex = -1;

        const float Pad = 4f;
        const float LabelHeight = 16f;
        const float ScrollbarWidth = 14f;

        static readonly Color CellColor = new Color(0.18f, 0.18f, 0.19f);
        static readonly Color SelectedColor = new Color(0.24f, 0.49f, 0.9f, 1f);
        static readonly Color AppliedColor = new Color(1f, 0.75f, 0.2f, 1f);

        static GUIStyle _labelStyle, _placeholderStyle;

        public sealed class Result
        {
            public PoseEntry Apply;
            public AnimationClip[] DroppedClips;
            public string DroppedFolder;
            /// <summary>FBX・.unitypackage・プロジェクトの外のファイルなど、取り込みが要るもの(AcceptImports のときだけ)</summary>
            public UnityEngine.Object[] DroppedImportObjects;
            public string[] DroppedImportPaths;
        }

        /// <summary>最後に描いたグリッドの領域(ウィンドウ座標)</summary>
        public Rect LastArea { get; private set; }

        public Result Draw(Rect area, IReadOnlyList<PoseEntry> items, ThumbnailCache cache, string appliedGuid, float cellSize)
        {
            var result = new Result();
            if (Event.current.type == EventType.Repaint) LastArea = area;
            InitStyles();
            int id = GUIUtility.GetControlID(FocusType.Keyboard, area);

            HandleDragAndDrop(area, result);

            if (items.Count == 0)
            {
                EditorGUI.DrawRect(area, new Color(0f, 0f, 0f, 0.1f));
                GUI.Label(area, Placeholder, _placeholderStyle);
                return result;
            }

            float usable = area.width - ScrollbarWidth;
            int cols = Mathf.Max(1, Mathf.FloorToInt((usable + Pad) / (cellSize + Pad)));
            // 列の数は「サムネイルの大きさ」で決め、右に余りが出ないよう、その列数で幅いっぱいに広げる
            cellSize = Mathf.Floor((usable - Pad) / cols - Pad);
            float cellH = cellSize + LabelHeight;
            int rows = Mathf.CeilToInt(items.Count / (float)cols);
            var content = new Rect(0, 0, usable, rows * (cellH + Pad) + Pad);

            // Layout イベントでは area が仮の大きさ(1×1)なので、実際の大きさが分かる Repaint のときだけスクロールを合わせる
            if (_scrollToIndex >= 0 && Event.current.type == EventType.Repaint && area.height > 1f)
            {
                float y = (_scrollToIndex / cols) * (cellH + Pad);
                if (y < _scroll.y) _scroll.y = y;
                else if (y + cellH + Pad > _scroll.y + area.height) _scroll.y = y + cellH + Pad * 2f - area.height;
                _scrollToIndex = -1;
            }

            var e = Event.current;
            _scroll = GUI.BeginScrollView(area, _scroll, content, false, true);
            int firstRow = Mathf.Max(0, Mathf.FloorToInt(_scroll.y / (cellH + Pad)));
            int lastRow = Mathf.Min(rows - 1, Mathf.CeilToInt((_scroll.y + area.height) / (cellH + Pad)));

            for (int row = firstRow; row <= lastRow; row++)
            {
                for (int col = 0; col < cols; col++)
                {
                    int i = row * cols + col;
                    if (i >= items.Count) break;
                    var entry = items[i];
                    var cell = new Rect(Pad + col * (cellSize + Pad), Pad + row * (cellH + Pad), cellSize, cellH);
                    DrawCell(cell, cellSize, entry, cache, entry.Guid == appliedGuid);

                    if (e.type == EventType.MouseDown && cell.Contains(e.mousePosition))
                    {
                        GUIUtility.keyboardControl = id;
                        if (e.button == 0) { OnClick(items, i, e, result); e.Use(); }
                        else if (e.button == 1) { ShowContextMenu(entry); e.Use(); }
                    }
                }
            }
            GUI.EndScrollView();

            // キーボード操作
            if (GUIUtility.keyboardControl == id && e.type == EventType.KeyDown)
            {
                int cur = IndexOf(items, appliedGuid);
                if (cur < 0) cur = Mathf.Clamp(_anchor, 0, items.Count - 1);
                int next = cur;
                switch (e.keyCode)
                {
                    case KeyCode.LeftArrow: next = cur - 1; break;
                    case KeyCode.RightArrow: next = cur + 1; break;
                    case KeyCode.UpArrow: next = cur - cols; break;
                    case KeyCode.DownArrow: next = cur + cols; break;
                    default: next = int.MinValue; break;
                }
                if (next != int.MinValue)
                {
                    next = Mathf.Clamp(next, 0, items.Count - 1);
                    Selection.Clear();
                    Selection.Add(items[next].Guid);
                    _anchor = next;
                    _scrollToIndex = next;
                    result.Apply = items[next];
                    e.Use();
                }
            }

            return result;
        }

        void OnClick(IReadOnlyList<PoseEntry> items, int i, Event e, Result result)
        {
            var entry = items[i];
            bool ctrl = e.control || e.command;
            if (e.shift && _anchor >= 0 && _anchor < items.Count)
            {
                if (!ctrl) Selection.Clear();
                int a = Mathf.Min(_anchor, i), b = Mathf.Max(_anchor, i);
                for (int k = a; k <= b; k++) Selection.Add(items[k].Guid);
            }
            else if (ctrl)
            {
                if (!Selection.Remove(entry.Guid)) Selection.Add(entry.Guid);
                _anchor = i;
            }
            else
            {
                Selection.Clear();
                Selection.Add(entry.Guid);
                _anchor = i;
                result.Apply = entry;
            }
        }

        void DrawCell(Rect cell, float size, PoseEntry entry, ThumbnailCache cache, bool applied)
        {
            var thumbRect = new Rect(cell.x, cell.y, size, size);
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(thumbRect, CellColor);
                var tex = cache?.Get(entry);
                if (tex != null) GUI.DrawTexture(thumbRect, tex, ScaleMode.ScaleToFit, false);
                else GUI.Label(thumbRect, "…", _placeholderStyle);

                bool selected = Selection.Contains(entry.Guid);
                if (applied) Border(thumbRect, AppliedColor, 3f);
                else if (selected) Border(thumbRect, SelectedColor, 2f);
                if (selected && Selection.Count > 1)
                    EditorGUI.DrawRect(new Rect(thumbRect.xMax - 12f, thumbRect.y + 4f, 8f, 8f), SelectedColor);
            }
            GUI.Label(new Rect(cell.x, cell.y + size, size, LabelHeight),
                new GUIContent(entry.Name, entry.Path + (entry.IsExtra ? "\n(個別に追加・右クリックで一覧から外せます)" : "")), _labelStyle);
        }

        static void Border(Rect r, Color c, float t)
        {
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, t), c);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - t, r.width, t), c);
            EditorGUI.DrawRect(new Rect(r.x, r.y, t, r.height), c);
            EditorGUI.DrawRect(new Rect(r.xMax - t, r.y, t, r.height), c);
        }

        void ShowContextMenu(PoseEntry entry)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Project で表示"), false, () =>
            {
                var clip = entry.Clip;
                if (clip != null) EditorGUIUtility.PingObject(clip);
            });
            if (entry.IsExtra)
                menu.AddItem(new GUIContent("一覧から外す"), false, () => PendingRemove = entry);
            else if (entry.IsAuto)
                menu.AddDisabledItem(new GUIContent("一覧から外す(アバターの表情は外せません)"));
            else
                menu.AddDisabledItem(new GUIContent("一覧から外す(フォルダ内のものは外せません)"));
            menu.ShowAsContext();
        }

        /// <summary>メニューのコールバックは描画の外で呼ばれるので、次の描画で拾う</summary>
        PoseEntry PendingRemove;

        public PoseEntry TakePendingRemove()
        {
            var p = PendingRemove;
            PendingRemove = null;
            return p;
        }

        void HandleDragAndDrop(Rect area, Result result)
        {
            var e = Event.current;
            if (e.type != EventType.DragUpdated && e.type != EventType.DragPerform) return;
            if (!area.Contains(e.mousePosition)) return;

            var clips = DragAndDrop.objectReferences.OfType<AnimationClip>()
                .Where(c => AssetDatabase.GetAssetPath(c).EndsWith(".anim", StringComparison.OrdinalIgnoreCase)).ToArray();
            string folder = DragAndDrop.paths.FirstOrDefault(AssetDatabase.IsValidFolder);
            // .anim 以外(FBX・.unitypackage・プロジェクトの外のファイル)は取り込みに回す
            bool import = AcceptImports && DragAndDrop.paths.Any(p => DropImporter.IsPosePath(p)
                && (DropImporter.ToProjectPath(p) == null || !p.EndsWith(".anim", StringComparison.OrdinalIgnoreCase)));
            if (clips.Length == 0 && folder == null && !import) return;

            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (e.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                if (import)
                {
                    result.DroppedImportObjects = DragAndDrop.objectReferences;
                    result.DroppedImportPaths = DragAndDrop.paths;
                }
                else if (clips.Length > 0) result.DroppedClips = clips;
                else result.DroppedFolder = folder;
            }
            e.Use();
        }

        public void ScrollTo(IReadOnlyList<PoseEntry> items, string guid)
        {
            int i = IndexOf(items, guid);
            if (i >= 0) { _scrollToIndex = i; _anchor = i; }
        }

        static int IndexOf(IReadOnlyList<PoseEntry> items, string guid)
        {
            if (string.IsNullOrEmpty(guid)) return -1;
            for (int i = 0; i < items.Count; i++) if (items[i].Guid == guid) return i;
            return -1;
        }

        static void InitStyles()
        {
            if (_labelStyle != null) return;
            _labelStyle = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter, clipping = TextClipping.Clip };
            _placeholderStyle = new GUIStyle(EditorStyles.centeredGreyMiniLabel) { wordWrap = true, fontSize = 11 };
        }
    }
}
