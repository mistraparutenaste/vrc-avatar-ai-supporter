using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 仕上げのウィンドウの左(写真の一覧)と右(編集のタブ・保存/コピー/X)。
    /// 右の列は、文字・スタンプを選んでいるときはその設定に切り替わる(撮影ウィンドウの「ポーズ調整中」と同じ考え方)。
    /// </summary>
    public sealed partial class PhotoEditorWindow
    {
        const float ListWidth = 250f;
        const float SideWidth = 300f;

        enum Tab { Crop, Color, Layers, Sticker, Watermark, X }
        static readonly GUIContent[] TabLabels =
        {
            new GUIContent("切り抜き", "縦横比・範囲の切り抜き・回転・反転"),
            new GUIContent("色", "フィルタ・明るさや色味の調整・LUT"),
            new GUIContent("文字・スタンプ", "文字・スタンプ・フレームの追加と編集"),
            new GUIContent("ステッカー", "透過 PNG に白フチと影を付ける"),
            new GUIContent("透かし", "自動透かし(文字・ロゴ画像)の設定"),
            new GUIContent("X 投稿", "X タイムラインの切り抜き確認と投稿文の作成"),
        };
        static readonly Tab[] SheetTabs = { Tab.Layers, Tab.Watermark, Tab.X };
        static readonly GUIContent[] SheetTabLabels =
        {
            new GUIContent("テンプレ・文字", "紹介シートのテンプレ・配色・文字・写真の枠"),
            new GUIContent("透かし", "自動透かし(文字・ロゴ画像)の設定"),
            new GUIContent("X 投稿", "X タイムラインの切り抜き確認と投稿文の作成"),
        };

        [SerializeField] Tab _tab = Tab.Crop;
        [SerializeField] Vector2 _listScroll, _sideScroll;
        [SerializeField] bool _templateOpen;
        int _lastClicked = -1;

        // ---- 左:写真の一覧 --------------------------------------------------------

        void DrawPhotoList()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.Width(ListWidth), GUILayout.ExpandHeight(true)))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    _search = EditorGUILayout.TextField(_search, EditorStyles.toolbarSearchField, GUILayout.MinWidth(40f));
                    if (GUILayout.Button("×", EditorStyles.miniButton, GUILayout.Width(20f))) { _search = ""; GUI.FocusControl(null); }
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    bool derived = GUILayout.Toggle(_es.ShowDerived, new GUIContent("仕上げ済みも出す", "_edit・紹介シートの PNG も一覧に出す"), EditorStyles.miniButton);
                    if (derived != _es.ShowDerived) { _es.ShowDerived = derived; _es.Save(); RefreshLibrary(); }
                    _es.ThumbSize = GUILayout.HorizontalSlider(_es.ThumbSize, 64f, 220f, GUILayout.MinWidth(40f));
                }

                var items = string.IsNullOrEmpty(_search) ? _lib.Items
                    : _lib.Items.Where(i => i.Name.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                if (items.Count == 0)
                {
                    GUILayout.Label(_lib.Items.Count == 0 ? "このフォルダに PNG がありません。\n撮影ウィンドウで撮ると、ここに出ます。" : "見つかりません", EditorStyles.wordWrappedMiniLabel);
                    GUILayout.FlexibleSpace();
                }
                else DrawThumbGrid(items);

                if (_selection.Count >= 2)
                {
                    if (GUILayout.Button(new GUIContent($"選んだ {_selection.Count} 枚で紹介シート", "選んだ写真を、枚数に合ったテンプレにはめる")))
                        SheetFromSelection();
                }
                else GUILayout.Label("Ctrl / Shift + クリックで複数選ぶ(紹介シート・X の並びに使う)", EditorStyles.wordWrappedMiniLabel);
            }
        }

        void DrawThumbGrid(System.Collections.Generic.List<PhotoEntry> items)
        {
            float size = _es.ThumbSize;
            float width = ListWidth - 26f;
            int cols = Mathf.Max(1, Mathf.FloorToInt(width / (size + 4f)));
            float cell = width / cols;
            int rows = Mathf.CeilToInt(items.Count / (float)cols);
            float labelH = 14f;
            _listScroll = EditorGUILayout.BeginScrollView(_listScroll, GUILayout.ExpandHeight(true));
            var all = GUILayoutUtility.GetRect(width, rows * (cell + labelH));
            var e = Event.current;
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                var r = new Rect(all.x + (i % cols) * cell, all.y + (i / cols) * (cell + labelH), cell, cell + labelH);
                // 見えている所だけ描く(サムネイルの予約も見えている分だけ)
                if (r.yMax < _listScroll.y - 10f || r.y > _listScroll.y + position.height) continue;
                var img = new Rect(r.x + 2f, r.y + 2f, cell - 4f, cell - 4f);
                bool open = _mode == Mode.Single ? string.Equals(it.Path, _currentPath, StringComparison.OrdinalIgnoreCase) : false;
                bool selected = _selection.Contains(it.Path);
                if (e.type == EventType.Repaint)
                {
                    EditorGUI.DrawRect(img, new Color(0.18f, 0.18f, 0.2f));
                    var thumb = _lib.Thumb(it);
                    if (thumb != null) GUI.DrawTexture(img, thumb, ScaleMode.ScaleToFit, true);
                    else GUI.Label(img, "…", EditorStyles.centeredGreyMiniLabel);
                    if (open || selected)
                    {
                        var c = open ? new Color(0.35f, 0.75f, 1f) : new Color(1f, 0.75f, 0.3f);
                        EditorGUI.DrawRect(new Rect(img.x, img.y, img.width, 2f), c);
                        EditorGUI.DrawRect(new Rect(img.x, img.yMax - 2f, img.width, 2f), c);
                        EditorGUI.DrawRect(new Rect(img.x, img.y, 2f, img.height), c);
                        EditorGUI.DrawRect(new Rect(img.xMax - 2f, img.y, 2f, img.height), c);
                    }
                    if (selected && _selection.Count > 1)
                    {
                        int n = _selection.IndexOf(it.Path) + 1;
                        var br = new Rect(img.x + 3f, img.y + 3f, 18f, 16f);
                        EditorGUI.DrawRect(br, new Color(1f, 0.6f, 0.2f));
                        GUI.Label(br, n.ToString(), EditorStyles.whiteMiniLabel);
                    }
                    if (it.HasEdit || it.Derived)
                    {
                        var tag = new Rect(img.xMax - 34f, img.yMax - 15f, 32f, 13f);
                        EditorGUI.DrawRect(tag, new Color(0f, 0f, 0f, 0.6f));
                        GUI.Label(tag, it.Derived ? "仕上げ" : "編集中", EditorStyles.whiteMiniLabel);
                    }
                    GUI.Label(new Rect(r.x, img.yMax + 1f, r.width, labelH), new GUIContent(it.Name, it.Name), EditorStyles.centeredGreyMiniLabel);
                }
                if (e.type == EventType.MouseDown && r.Contains(e.mousePosition))
                {
                    if (e.button == 1) { ShowPhotoMenu(it); e.Use(); }
                    else if (e.button == 0)
                    {
                        if (e.clickCount == 2) EditorUtility.RevealInFinder(it.Path);
                        else ClickPhoto(items, i, e.control || e.command, e.shift);
                        e.Use();
                    }
                }
            }
            EditorGUILayout.EndScrollView();
        }

        void ClickPhoto(System.Collections.Generic.List<PhotoEntry> items, int index, bool ctrl, bool shift)
        {
            var it = items[index];
            Undo.RecordObject(this, "写真を選ぶ");
            if (shift && _lastClicked >= 0 && _lastClicked < items.Count)
            {
                int a = Mathf.Min(_lastClicked, index), b = Mathf.Max(_lastClicked, index);
                for (int i = a; i <= b; i++) if (!_selection.Contains(items[i].Path)) _selection.Add(items[i].Path);
                Repaint();
                return;
            }
            if (ctrl)
            {
                if (_selection.Contains(it.Path)) _selection.Remove(it.Path); else _selection.Add(it.Path);
                _lastClicked = index;
                Repaint();
                return;
            }
            _lastClicked = index;
            _selection.Clear();
            _selection.Add(it.Path);
            if (_mode == Mode.Sheet)
            {
                // 枠を選んでいればその枠へ、無ければ空いている枠へ
                var resolved = SheetTemplates.Resolve(_sheet);
                int slot = _selectedSlot;
                if (slot < 0)
                {
                    for (int i = 0; i < resolved.Slots.Length && slot < 0; i++) if (_sheet.PhotoPath(i, Folder) == null) slot = i;
                }
                if (slot >= 0)
                {
                    SetSlotPhoto(slot, it.Path);
                    // 次の枠を選んでおく(続けてクリックで順にはめられる)
                    _selectedSlot = slot + 1 < resolved.Slots.Length ? slot + 1 : -1;
                }
                else ShowNotification(new GUIContent("入れる枠をプレビューでクリックしてください"), 1.5);
                return;
            }
            LoadPhoto(it.Path);
        }

        void ShowPhotoMenu(PhotoEntry it)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("仕上げる"), false, () => { SetMode(Mode.Single); LoadPhoto(it.Path); });
            menu.AddItem(new GUIContent("エクスプローラーで表示"), false, () => EditorUtility.RevealInFinder(it.Path));
            menu.AddItem(new GUIContent("この写真をそのままコピー"), false, () =>
            {
                if (ImageClipboard.CopyPng(it.Path, out string err)) ShowNotification(new GUIContent("コピーしました"), 1.5);
                else ShowMessage("クリップボードに入れられませんでした: " + err, MessageType.Warning);
            });
            menu.AddSeparator("");
            var resolved = SheetTemplates.Resolve(_sheet);
            for (int i = 0; i < resolved.Slots.Length; i++)
            {
                int slot = i;
                menu.AddItem(new GUIContent($"紹介シートに入れる/枠 {i + 1}"), false, () => { SetSlotPhoto(slot, it.Path); SetMode(Mode.Sheet); });
            }
            menu.ShowAsContext();
        }

        void SheetFromSelection()
        {
            var photos = _selection.Where(File.Exists).ToList();
            int n = photos.Count;
            int template = n <= 1 ? 0 : n == 2 ? 1 : n == 3 ? 4 : n == 4 ? 2 : n <= 6 ? 3 : SheetTemplates.ExpressionCatalogIndex;
            NewSheet(template);
            int max = template == SheetTemplates.ExpressionCatalogIndex ? SheetTemplates.MaxCatalogSlots : SheetTemplates.All[template].Slots.Length;
            for (int i = 0; i < photos.Count && i < max; i++) SetSlotPhoto(i, photos[i]);
            SetMode(Mode.Sheet);
            _tab = Tab.Layers;
        }

        // ---- 右:編集のタブ --------------------------------------------------------

        void DrawSidePanel()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.Width(SideWidth), GUILayout.ExpandHeight(true)))
            {
                float labelWidth = EditorGUIUtility.labelWidth;
                EditorGUIUtility.labelWidth = 96f;
                bool layerMode = _mode == Mode.Single && _selectedLayer >= 0 && _selectedLayer < _doc.Layers.Count;
                if (layerMode)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        var l = _doc.Layers[_selectedLayer];
                        GUILayout.Label(l.Kind == EditLayerKind.Text ? "文字の設定" : "スタンプの設定", EditorStyles.boldLabel);
                        GUILayout.FlexibleSpace();
                        if (GUILayout.Button(new GUIContent("終了", "選ぶのをやめてタブに戻る(Esc でも)"), EditorStyles.miniButton, GUILayout.Width(44f)))
                        {
                            _selectedLayer = -1;
                            MarkDirty();
                        }
                    }
                }
                else if (_mode == Mode.Sheet)
                {
                    int cur = Array.IndexOf(SheetTabs, _tab);
                    int picked = GUILayout.Toolbar(cur < 0 ? 0 : cur, SheetTabLabels, EditorStyles.miniButton);
                    if (picked != cur) { _tab = SheetTabs[picked]; MarkDirty(); }
                }
                else
                {
                    int picked = GUILayout.SelectionGrid((int)_tab, TabLabels, 3, EditorStyles.miniButton);
                    if (picked != (int)_tab) { _tab = (Tab)picked; MarkDirty(); }
                }
                GUILayout.Space(2f);

                _sideScroll = EditorGUILayout.BeginScrollView(_sideScroll, GUILayout.ExpandHeight(true));
                EditorGUI.BeginChangeCheck();
                if (layerMode) DrawLayerProperties(_doc.Layers[_selectedLayer]);
                else if (_mode == Mode.Sheet)
                {
                    if (_tab == Tab.Watermark) DrawWatermarkTab();
                    else if (_tab == Tab.X) DrawXTab();
                    else DrawSheetTab();
                }
                else if (_src == null) GUILayout.Label("左の一覧から写真を選んでください。", EditorStyles.wordWrappedMiniLabel);
                else
                {
                    switch (_tab)
                    {
                        case Tab.Crop: DrawCropTab(); break;
                        case Tab.Color: DrawColorTab(); break;
                        case Tab.Layers: DrawLayersTab(); break;
                        case Tab.Sticker: DrawStickerTab(); break;
                        case Tab.Watermark: DrawWatermarkTab(); break;
                        case Tab.X: DrawXTab(); break;
                    }
                }
                if (EditorGUI.EndChangeCheck()) MarkDirty();
                EditorGUILayout.EndScrollView();
                EditorGUIUtility.labelWidth = labelWidth;

                DrawExportButtons();
            }
        }

        /// <summary>
        /// 直前の欄が変わったか。変わっていれば、値を書き換える前に Undo に記録して true を返す。
        /// GUI.changed を戻しておくので、続く欄が「変わった」と間違えられることはない(描き直しはここで頼む)
        /// </summary>
        bool Changed(string label)
        {
            if (!GUI.changed) return false;
            double now = EditorApplication.timeSinceStartup;
            int hot = GUIUtility.hotControl;
            bool burstControl = hot != 0 || _editorIsColorPicker;
            bool sameHot = _editorUndoGroup >= 0 && hot != 0 && hot == _editorUndoHotControl && !_editorUndoColorPicker;
            bool samePicker = _editorUndoGroup >= 0 && _editorIsColorPicker && _editorUndoColorPicker && (now - _editorUndoLastTime) < 0.7;
            bool continuing = sameHot || samePicker;
            if (!continuing)
            {
                FinishEditorUndoBurst();
                Undo.IncrementCurrentGroup();
                Undo.SetCurrentGroupName(label);
                if (burstControl)
                {
                    _editorUndoGroup = Undo.GetCurrentGroup();
                    _editorUndoHotControl = _editorIsColorPicker ? 0 : hot;
                    _editorUndoColorPicker = _editorIsColorPicker;
                }
            }
            _editorUndoLastTime = now;
            Undo.RecordObject(this, label);
            if (continuing && _editorUndoGroup >= 0) Undo.CollapseUndoOperations(_editorUndoGroup);
            GUI.changed = false;
            MarkDirty();
            return true;
        }

        static void Header(string text) => GUILayout.Label(text, EditorStyles.miniBoldLabel);

        // ---- 切り抜き ----

        void DrawCropTab()
        {
            Header("縦横比");
            var labels = PhotoEditDoc.EditAspects.Select(a => a.label).ToArray();
            int aspect = GUILayout.SelectionGrid(_doc.AspectIndex, labels, 4, EditorStyles.miniButton);
            GUI.changed = false;
            if (aspect != _doc.AspectIndex)
            {
                Undo.RecordObject(this, "縦横比");
                _doc.AspectIndex = aspect;
                FitCropToAspect();
                MarkDirty();
            }
            GUILayout.Space(6f);
            Header("回転・反転");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("↺ 左へ 90°", EditorStyles.miniButtonLeft)) Rotate(-1);
                if (GUILayout.Button("↻ 右へ 90°", EditorStyles.miniButtonRight)) Rotate(1);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(_doc.FlipX ? "左右反転(反転中)" : "左右反転", EditorStyles.miniButtonLeft))
                { Undo.RecordObject(this, "左右反転"); _doc.FlipX = !_doc.FlipX; _doc.Crop = MirrorX(_doc.Crop); MarkDirty(); }
                if (GUILayout.Button(_doc.FlipY ? "上下反転(反転中)" : "上下反転", EditorStyles.miniButtonRight))
                { Undo.RecordObject(this, "上下反転"); _doc.FlipY = !_doc.FlipY; _doc.Crop = MirrorY(_doc.Crop); MarkDirty(); }
            }
            GUILayout.Space(6f);
            if (GUILayout.Button("枠をリセット(全体)"))
            {
                Undo.RecordObject(this, "枠をリセット");
                _doc.AspectIndex = 0;
                _doc.Crop = new Rect(0, 0, 1, 1);
                MarkDirty();
            }
            GUILayout.Space(4f);
            EditorGUILayout.LabelField("プレビューの枠をドラッグして範囲を決めます。中をドラッグで移動、角で大きさ。ほかのタブに移ると切り抜いた仕上がりが見えます。", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.LabelField($"仕上がり: {_fullSize.x} × {_fullSize.y}", EditorStyles.miniLabel);
        }

        static Rect MirrorX(Rect r) => new Rect(1f - r.xMax, r.y, r.width, r.height);
        static Rect MirrorY(Rect r) => new Rect(r.x, 1f - r.yMax, r.width, r.height);

        void Rotate(int dir)
        {
            Undo.RecordObject(this, "回転");
            _doc.Rotate90 = ((_doc.Rotate90 + dir) % 4 + 4) % 4;
            // 回すと縦横が入れ替わるので、枠は全体(縦横比を決めていればその比の中央)に戻す
            _doc.Crop = new Rect(0, 0, 1, 1);
            FitCropToAspect();
            MarkDirty();
        }

        // ---- 色 ----

        void DrawColorTab()
        {
            Header("フィルタ");
            int f = GUILayout.SelectionGrid(_doc.Filter, PhotoFilters.Names, 4, EditorStyles.miniButton);
            GUI.changed = false;
            if (f != _doc.Filter) { Undo.RecordObject(this, "フィルタ"); _doc.Filter = f; MarkDirty(); }
            using (new EditorGUI.DisabledScope(_doc.Filter == 0))
            {
                float v = EditorGUILayout.Slider("強さ", _doc.FilterAmount * 100f, 0f, 100f) / 100f;
                if (Changed("フィルタの強さ")) _doc.FilterAmount = v;
            }

            GUILayout.Space(6f);
            Header("調整");
            var a = _doc.Adjust;
            Slider("明るさ", ref a.Exposure, -2f, 2f, "全体の明るさ(EV)");
            Slider("コントラスト", ref a.Contrast, -1f, 1f, "明暗の差");
            Slider("彩度", ref a.Saturation, -1f, 1f, "色の鮮やかさ。-1 で白黒");
            Slider("色温度", ref a.Temperature, -1f, 1f, "- で青く、+ で黄色く");
            Slider("色かぶり", ref a.Tint, -1f, 1f, "- でマゼンタ、+ で緑");
            Slider("暗部", ref a.Shadows, -1f, 1f, "暗い所の明るさ");
            Slider("明部", ref a.Highlights, -1f, 1f, "明るい所の明るさ");
            Slider("フェード", ref a.Fade, 0f, 1f, "黒を持ち上げて、やわらかい印象に");
            Slider("周辺減光", ref a.Vignette, 0f, 1f, "四隅を暗くする");
            Slider("粒子", ref a.Grain, 0f, 1f, "フィルムのような粒");

            GUILayout.Space(6f);
            Header("LUT(.cube / 横並び PNG)");
            using (new EditorGUILayout.HorizontalScope())
            {
                string name = string.IsNullOrEmpty(_doc.LutPath) ? "なし" : Path.GetFileName(_doc.LutPath);
                GUILayout.Label(new GUIContent(name, _doc.LutPath), EditorStyles.miniLabel, GUILayout.MinWidth(40f));
                if (GUILayout.Button("選ぶ…", EditorStyles.miniButtonLeft, GUILayout.Width(48f)))
                {
                    string start = string.IsNullOrEmpty(_es.LastLutFolder) ? Application.dataPath : _es.LastLutFolder;
                    string p = EditorUtility.OpenFilePanelWithFilters("LUT を選ぶ", start, new[] { "LUT", "cube,png", "すべて", "*" });
                    if (!string.IsNullOrEmpty(p))
                    {
                        Undo.RecordObject(this, "LUT");
                        _doc.LutPath = ToProjectRelative(p);
                        _es.LastLutFolder = Path.GetDirectoryName(p);
                        _message = null;
                        MarkDirty();
                    }
                }
                using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(_doc.LutPath)))
                {
                    if (GUILayout.Button("外す", EditorStyles.miniButtonRight, GUILayout.Width(40f)))
                    { Undo.RecordObject(this, "LUT を外す"); _doc.LutPath = ""; _message = null; MarkDirty(); }
                }
            }
            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(_doc.LutPath)))
            {
                float v = EditorGUILayout.Slider("LUT の強さ", _doc.LutAmount * 100f, 0f, 100f) / 100f;
                if (Changed("LUT の強さ")) _doc.LutAmount = v;
            }
            GUILayout.Space(6f);
            if (GUILayout.Button("色を全部リセット"))
            {
                Undo.RecordObject(this, "色をリセット");
                _doc.Filter = 0; _doc.FilterAmount = 1f; _doc.Adjust = new ColorAdjust(); _doc.LutPath = ""; _doc.LutAmount = 1f;
                MarkDirty();
            }
        }

        void Slider(string label, ref float value, float min, float max, string tip)
        {
            float v = EditorGUILayout.Slider(new GUIContent(label, tip), value, min, max);
            if (Changed(label)) value = v;
        }

        static string ToProjectRelative(string abs)
        {
            string root = Directory.GetParent(Application.dataPath).FullName.Replace('\\', '/') + "/";
            string p = abs.Replace('\\', '/');
            return p.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? p.Substring(root.Length) : abs;
        }

        // ---- 文字・スタンプ・フレーム ----

        void DrawLayersTab()
        {
            Header("足す");
            if (GUILayout.Button("文字を足す")) AddLayer(EditLayer.NewText("テキスト"), "文字を足す");
            int stamp = GUILayout.SelectionGrid(-1, BuiltinStamps.Labels, 5, EditorStyles.miniButton);
            GUI.changed = false;
            if (stamp >= 0) AddLayer(EditLayer.NewStamp((BuiltinStamp)stamp), "スタンプを足す");
            if (GUILayout.Button(new GUIContent("画像を選ぶ…", "PNG をスタンプとして重ねる(プレビューへドラッグ&ドロップでも)")))
            {
                string start = string.IsNullOrEmpty(_es.LastStampFolder) ? Application.dataPath : _es.LastStampFolder;
                string p = EditorUtility.OpenFilePanelWithFilters("スタンプの画像", start, new[] { "画像", "png,jpg,jpeg" });
                if (!string.IsNullOrEmpty(p))
                {
                    _es.LastStampFolder = Path.GetDirectoryName(p);
                    AddLayer(EditLayer.NewImage(ToProjectRelative(p)), "スタンプを足す");
                }
            }

            GUILayout.Space(6f);
            Header("重ねている物(上ほど手前)");
            if (_doc.Layers.Count == 0) GUILayout.Label("まだありません", EditorStyles.miniLabel);
            for (int i = _doc.Layers.Count - 1; i >= 0; i--)
            {
                var l = _doc.Layers[i];
                string name = l.Kind == EditLayerKind.Text ? "文字「" + Short(l.Text) + "」"
                    : l.Kind == EditLayerKind.BuiltinStamp ? "スタンプ(" + BuiltinStamps.Labels[(int)l.Stamp] + ")"
                    : "画像(" + Path.GetFileName(l.ImagePath) + ")";
                if (GUILayout.Button(name, EditorStyles.miniButton)) { _selectedLayer = i; MarkDirty(); }
            }

            GUILayout.Space(6f);
            Header("フレーム");
            var frameLabels = new[] { "なし", "白フチ(ポラロイド風)", "細い線", "シネマの黒帯" };
            int frame = GUILayout.SelectionGrid((int)_doc.Frame, frameLabels, 2, EditorStyles.miniButton);
            GUI.changed = false;
            if (frame != (int)_doc.Frame) { Undo.RecordObject(this, "フレーム"); _doc.Frame = (BuiltinFrame)frame; _doc.FramePath = ""; MarkDirty(); }
            using (new EditorGUI.DisabledScope(!string.IsNullOrEmpty(_doc.FramePath) || _doc.Frame == BuiltinFrame.None || _doc.Frame == BuiltinFrame.Cinema))
            {
                var c = EditorGUILayout.ColorField(new GUIContent("フレームの色", "白フチ・細い線のフレームの色(自分のフレーム使用時は無効)"), _doc.FrameColor);
                if (Changed("フレームの色")) _doc.FrameColor = c;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(new GUIContent(string.IsNullOrEmpty(_doc.FramePath) ? "自分のフレーム: なし" : "自分のフレーム: " + Path.GetFileName(_doc.FramePath), _doc.FramePath),
                    EditorStyles.miniLabel, GUILayout.MinWidth(40f));
                if (GUILayout.Button("選ぶ…", EditorStyles.miniButtonLeft, GUILayout.Width(48f)))
                {
                    string p = EditorUtility.OpenFilePanelWithFilters("フレームの PNG(透過)", _es.LastStampFolder, new[] { "PNG", "png" });
                    if (!string.IsNullOrEmpty(p)) { Undo.RecordObject(this, "フレーム"); _doc.FramePath = ToProjectRelative(p); MarkDirty(); }
                }
                using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(_doc.FramePath)))
                    if (GUILayout.Button("外す", EditorStyles.miniButtonRight, GUILayout.Width(40f))) { Undo.RecordObject(this, "フレーム"); _doc.FramePath = ""; MarkDirty(); }
            }
        }

        static string Short(string s)
        {
            s = (s ?? "").Replace("\n", " ");
            return s.Length > 12 ? s.Substring(0, 12) + "…" : s;
        }

        void DrawLayerProperties(EditLayer l)
        {
            if (l.Kind == EditLayerKind.Text)
            {
                Header("文字");
                string text = EditorGUILayout.TextArea(l.Text, GUILayout.MinHeight(48f));
                if (Changed("文字")) l.Text = text;
                var fonts = TextPainter.InstalledFonts;
                var labels = new[] { "既定(" + TextPainter.DefaultFont + ")" }.Concat(fonts).ToArray();
                int fi = string.IsNullOrEmpty(l.Font) ? 0 : Array.IndexOf(fonts, l.Font) + 1;
                int nfi = EditorGUILayout.Popup("フォント", Mathf.Max(0, fi), labels);
                if (Changed("フォント")) l.Font = nfi == 0 ? "" : fonts[nfi - 1];
                var color = EditorGUILayout.ColorField("色", l.Color);
                if (Changed("文字の色")) l.Color = color;
                bool bold = EditorGUILayout.Toggle("太字", l.Bold);
                if (Changed("太字")) l.Bold = bold;
                int align = GUILayout.Toolbar(l.Align, new[] { "左揃え", "中央", "右揃え" }, EditorStyles.miniButton);
                GUI.changed = false;
                if (align != l.Align)
                {
                    Undo.RecordObject(this, "揃え");
                    // 見た目の位置を変えずに揃えだけ変える
                    var (ctr, box) = _composer.LayerBox(l, _fullSize.x, _fullSize.y);
                    l.Align = align;
                    l.Position = new Vector2((ctr.x - (1 - align) * box.x * 0.5f) / _fullSize.x, l.Position.y);
                    MarkDirty();
                }
                GUILayout.Space(4f);
                Header("縁取り・影");
                float outline = EditorGUILayout.Slider("縁取りの太さ", l.Outline, 0f, 0.3f);
                if (Changed("縁取り")) l.Outline = outline;
                var oc = EditorGUILayout.ColorField("縁取りの色", l.OutlineColor);
                if (Changed("縁取りの色")) l.OutlineColor = oc;
                bool shadow = EditorGUILayout.Toggle("影", l.Shadow);
                if (Changed("影")) l.Shadow = shadow;
                using (new EditorGUI.DisabledScope(!l.Shadow))
                {
                    var sc = EditorGUILayout.ColorField("影の色", l.ShadowColor);
                    if (Changed("影の色")) l.ShadowColor = sc;
                    var so = EditorGUILayout.Vector2Field(new GUIContent("影のずれ", "文字の高さに対する割合(X:右 / Y:上)"), l.ShadowOffset);
                    if (Changed("影のずれ")) l.ShadowOffset = so;
                }
            }
            else if (l.Kind == EditLayerKind.BuiltinStamp)
            {
                Header(BuiltinStamps.Labels[(int)l.Stamp]);
                var tint = EditorGUILayout.ColorField("色", l.Tint);
                if (Changed("スタンプの色")) l.Tint = tint;
            }
            else
            {
                Header("画像");
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(new GUIContent(Path.GetFileName(l.ImagePath), l.ImagePath), EditorStyles.miniLabel, GUILayout.MinWidth(40f));
                    if (GUILayout.Button("選び直す…", EditorStyles.miniButton, GUILayout.Width(70f)))
                    {
                        string p = EditorUtility.OpenFilePanelWithFilters("スタンプの画像", _es.LastStampFolder, new[] { "画像", "png,jpg,jpeg" });
                        if (!string.IsNullOrEmpty(p)) { Undo.RecordObject(this, "画像"); l.ImagePath = ToProjectRelative(p); MarkDirty(); }
                    }
                }
                if (_composer.GetImage(l.ImagePath) == null) EditorGUILayout.HelpBox("画像が見つかりません: " + l.ImagePath, MessageType.Warning);
            }

            GUILayout.Space(4f);
            Header("位置・大きさ");
            float size = EditorGUILayout.Slider(new GUIContent("大きさ", "短い辺に対する高さ(%)"), l.Size * 100f, 0.5f, 120f) / 100f;
            if (Changed("大きさ")) l.Size = size;
            float rot = EditorGUILayout.Slider("回転", l.Rotation, -180f, 180f);
            if (Changed("回転")) l.Rotation = rot;
            float op = EditorGUILayout.Slider("不透明度", l.Opacity * 100f, 0f, 100f) / 100f;
            if (Changed("不透明度")) l.Opacity = op;
            if (GUILayout.Button("中央に置く", EditorStyles.miniButton))
            {
                Undo.RecordObject(this, "中央に置く");
                l.Align = 1; l.VAlign = 0; l.Position = new Vector2(0.5f, 0.5f); l.Rotation = 0f;
                MarkDirty();
            }

            GUILayout.Space(6f);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("前へ", EditorStyles.miniButtonLeft)) MoveLayer(_selectedLayer, 1);
                if (GUILayout.Button("後ろへ", EditorStyles.miniButtonMid)) MoveLayer(_selectedLayer, -1);
                if (GUILayout.Button(new GUIContent("複製", "Ctrl+D"), EditorStyles.miniButtonMid)) DuplicateLayer(_selectedLayer);
                if (GUILayout.Button(new GUIContent("削除", "Delete"), EditorStyles.miniButtonRight)) RemoveLayer(_selectedLayer);
            }
            EditorGUILayout.LabelField("プレビューで:ドラッグで移動、四隅で大きさ、上の丸で回す(Shift で 15° ずつ)。", EditorStyles.wordWrappedMiniLabel);
        }

        // ---- ステッカー ----

        void DrawStickerTab()
        {
            if (!_srcAlpha)
            {
                EditorGUILayout.HelpBox("白フチステッカーは、背景を透過で撮った写真にだけ使えます。\n撮影ウィンドウの「ステッカー撮影」または「ステッカー」タブから撮ってください。", MessageType.Info);
                if (GUILayout.Button("撮影ウィンドウを開く")) PhotoStudioWindow.Open();
                return;
            }
            bool on = EditorGUILayout.ToggleLeft("白フチステッカーにする", _doc.Sticker, EditorStyles.boldLabel);
            if (Changed("ステッカー")) _doc.Sticker = on;
            using (new EditorGUI.DisabledScope(!_doc.Sticker))
            {
                float w = EditorGUILayout.Slider(new GUIContent("フチの太さ", "短い辺に対する割合(%)"), _doc.StickerWidth * 100f, 0.2f, 10f) / 100f;
                if (Changed("フチの太さ")) _doc.StickerWidth = w;
                var c = EditorGUILayout.ColorField("フチの色", _doc.StickerColor);
                if (Changed("フチの色")) _doc.StickerColor = c;
                GUILayout.Space(4f);
                bool sh = EditorGUILayout.Toggle("影", _doc.StickerShadow);
                if (Changed("ステッカーの影")) _doc.StickerShadow = sh;
                using (new EditorGUI.DisabledScope(!_doc.StickerShadow))
                {
                    float s = EditorGUILayout.Slider("影の濃さ", _doc.StickerShadowStrength, 0f, 1f);
                    if (Changed("影の濃さ")) _doc.StickerShadowStrength = s;
                    float b = EditorGUILayout.Slider("影のぼけ", _doc.StickerShadowBlur, 0f, 1f);
                    if (Changed("影のぼけ")) _doc.StickerShadowBlur = b;
                    float d = EditorGUILayout.Slider(new GUIContent("影のずれ", "右下へのずれ(%)"), _doc.StickerShadowOffset.x * 100f, 0f, 5f) / 100f;
                    if (Changed("影のずれ")) _doc.StickerShadowOffset = new Vector2(d, -d);
                }
                GUILayout.Space(4f);
                bool bg = EditorGUILayout.Toggle("背景の色を付ける", _doc.StickerBackground);
                if (Changed("背景")) _doc.StickerBackground = bg;
                using (new EditorGUI.DisabledScope(!_doc.StickerBackground))
                {
                    var bc = EditorGUILayout.ColorField("背景の色", _doc.StickerBackgroundColor);
                    if (Changed("背景の色")) _doc.StickerBackgroundColor = bc;
                }
            }
        }

        // ---- 透かし ----

        void DrawWatermarkTab()
        {
            var s = _es;
            EditorGUI.BeginChangeCheck();
            s.WatermarkAuto = EditorGUILayout.ToggleLeft(new GUIContent("保存・コピー・X 投稿のときに自動で入れる", "どの写真にも同じ透かしを入れる"), s.WatermarkAuto, EditorStyles.boldLabel);
            s.WatermarkKind = GUILayout.Toolbar(s.WatermarkKind, EditSettings.WatermarkKindLabels, EditorStyles.miniButton);
            if (s.WatermarkKind == 0)
            {
                s.WatermarkText = EditorGUILayout.TextField(new GUIContent("文字", "例:@あなたの名前"), s.WatermarkText);
                if (string.IsNullOrWhiteSpace(s.WatermarkText)) EditorGUILayout.HelpBox("入れる文字(例:@名前)を書いてください。", MessageType.Info);
                var fonts = TextPainter.InstalledFonts;
                var labels = new[] { "既定(" + TextPainter.DefaultFont + ")" }.Concat(fonts).ToArray();
                int fi = string.IsNullOrEmpty(s.WatermarkFont) ? 0 : Array.IndexOf(fonts, s.WatermarkFont) + 1;
                int nfi = EditorGUILayout.Popup("フォント", Mathf.Max(0, fi), labels);
                s.WatermarkFont = nfi == 0 ? "" : fonts[nfi - 1];
                s.WatermarkColor = EditorGUILayout.ColorField("色", s.WatermarkColor);
                s.WatermarkOutline = EditorGUILayout.Toggle("縁取り", s.WatermarkOutline);
            }
            else
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(new GUIContent(string.IsNullOrEmpty(s.WatermarkImage) ? "画像: なし" : "画像: " + Path.GetFileName(s.WatermarkImage), s.WatermarkImage),
                        EditorStyles.miniLabel, GUILayout.MinWidth(40f));
                    if (GUILayout.Button("選ぶ…", EditorStyles.miniButton, GUILayout.Width(48f)))
                    {
                        string p = EditorUtility.OpenFilePanelWithFilters("透かしの画像(ロゴの PNG)", s.LastStampFolder, new[] { "PNG", "png" });
                        if (!string.IsNullOrEmpty(p)) s.WatermarkImage = ToProjectRelative(p);
                    }
                }
            }
            s.WatermarkCorner = GUILayout.Toolbar(s.WatermarkCorner, EditSettings.WatermarkCorners, EditorStyles.miniButton);
            s.WatermarkSize = EditorGUILayout.Slider(new GUIContent("大きさ", "短い辺に対する高さ(%)"), s.WatermarkSize * 100f, 1f, 30f) / 100f;
            s.WatermarkMargin = EditorGUILayout.Slider(new GUIContent("端からの余白", "短い辺に対する割合(%)"), s.WatermarkMargin * 100f, 0f, 20f) / 100f;
            s.WatermarkOpacity = EditorGUILayout.Slider("不透明度", s.WatermarkOpacity * 100f, 0f, 100f) / 100f;
            GUILayout.Space(4f);
            s.WatermarkOnCapture = EditorGUILayout.ToggleLeft(new GUIContent("撮影した PNG にも入れる", "撮影ウィンドウで撮った時点で入れる(仕上げでは二重に入れない)"), s.WatermarkOnCapture);
            if (EditorGUI.EndChangeCheck()) { s.Save(); MarkDirty(); }

            GUILayout.Space(6f);
            bool skip = _mode == Mode.Sheet ? _sheet.NoWatermark : _doc.NoWatermark;
            bool nskip = EditorGUILayout.ToggleLeft(_mode == Mode.Sheet ? "この紹介シートには入れない" : "この写真には入れない", skip);
            if (nskip != skip)
            {
                Undo.RecordObject(this, "透かし");
                if (_mode == Mode.Sheet) _sheet.NoWatermark = nskip; else _doc.NoWatermark = nskip;
                MarkDirty();
            }
            if (_mode == Mode.Single && _srcWatermarked)
                EditorGUILayout.HelpBox("この写真は撮影のときに透かしを入れてあるので、ここでは入れません。", MessageType.Info);
        }

        // ---- X 投稿 ----

        void DrawXTab()
        {
            var s = _es;
            Header("X の切り抜き確認");
            EditorGUI.BeginChangeCheck();
            s.XGuide = EditorGUILayout.ToggleLeft("プレビューに見える範囲を重ねる", s.XGuide);
            int count = GUILayout.Toolbar(s.XCount - 1, new[] { "1 枚", "2 枚", "3 枚", "4 枚" }, EditorStyles.miniButton) + 1;
            if (count != s.XCount) { s.XCount = count; s.XIndex = Mathf.Min(s.XIndex, count - 1); }
            if (s.XCount > 1)
            {
                var idx = Enumerable.Range(1, s.XCount).Select(i => i + " 枚目").ToArray();
                s.XIndex = GUILayout.Toolbar(Mathf.Min(s.XIndex, s.XCount - 1), idx, EditorStyles.miniButton);
            }
            if (EditorGUI.EndChangeCheck()) { s.Save(); MarkDirty(); }

            float aspect = _fullSize.y > 0 ? (float)_fullSize.x / _fullSize.y : 1f;
            float disp = XShare.DisplayAspect(s.XCount, s.XIndex, aspect);
            bool cut = Mathf.Abs(disp - aspect) > 0.01f;
            EditorGUILayout.LabelField(cut ? $"タイムラインでは約 {Ratio(disp)} で表示され、外側が切れます(目安)。" : "タイムラインでもそのまま全体が見えます(目安)。", EditorStyles.wordWrappedMiniLabel);
            DrawXMock();
            using (new EditorGUI.DisabledScope(!cut || _mode != Mode.Single))
            {
                if (GUILayout.Button(new GUIContent("この並びに合わせて切り抜く", "切り抜きの枠を、X で見える縦横比にする")))
                {
                    Undo.RecordObject(this, "X に合わせて切り抜く");
                    var rs = PhotoComposer.RotatedSize(_src.width, _src.height, _doc.Rotate90);
                    float ka = disp * rs.y / rs.x;
                    _doc.AspectIndex = 0;
                    _doc.Crop = CenteredRect(ka, _doc.Crop);
                    MarkDirty();
                }
            }

            GUILayout.Space(8f);
            Header("投稿文");
            if (string.IsNullOrEmpty(_postText)) _postText = DefaultPostText();
            string text = EditorGUILayout.TextArea(_postText, GUILayout.MinHeight(60f));
            if (text != _postText) _postText = text;
            int len = _postText.Length;
            EditorGUILayout.LabelField($"{len} 文字(X は全角 140 字 / 半角 280 字まで)", len > 140 ? EditorStyles.boldLabel : EditorStyles.miniLabel);
            if (GUILayout.Button("テンプレから作り直す", EditorStyles.miniButton)) { _postText = DefaultPostText(); GUI.FocusControl(null); }
            _templateOpen = EditorGUILayout.Foldout(_templateOpen, "投稿文のテンプレ・ハッシュタグ", true);
            if (_templateOpen)
            {
                EditorGUI.BeginChangeCheck();
                GUILayout.Label("テンプレ({アバター} {ポーズ} {日付} {ハッシュタグ})", EditorStyles.miniLabel);
                s.PostTemplate = EditorGUILayout.TextArea(s.PostTemplate, GUILayout.MinHeight(40f));
                s.Hashtags = EditorGUILayout.TextField("ハッシュタグ", s.Hashtags);
                if (EditorGUI.EndChangeCheck()) s.Save();
            }
            GUILayout.Space(4f);
            bool showGuide = !s.HideXPasteGuide;
            bool nShowGuide = EditorGUILayout.ToggleLeft(
                new GUIContent($"X を開く前に {XShare.PasteShortcut} 貼り付け案内を出す",
                    $"X の仕様上、画像は自動添付されません。開いた投稿画面で {XShare.PasteShortcut} で貼り付けてください"),
                showGuide);
            if (nShowGuide != showGuide) { s.HideXPasteGuide = !nShowGuide; s.Save(); }
            EditorGUILayout.LabelField($"画像は自動添付されないため、X の画面で {XShare.PasteShortcut} で貼り付けて投稿してください。", EditorStyles.wordWrappedMiniLabel);
        }

        static string Ratio(float a)
        {
            var known = new (float v, string s)[] { (16f / 9f, "16:9"), (8f / 9f, "8:9"), (3f / 4f, "3:4"), (2f, "2:1"), (1f, "1:1"), (4f / 5f, "4:5") };
            foreach (var k in known) if (Mathf.Abs(k.v - a) < 0.01f) return k.s;
            return a >= 1f ? $"{a:0.00}:1" : $"1:{1f / a:0.00}";
        }

        /// <summary>タイムラインの並びのミニ表示(今の写真と、一覧で選んだほかの写真)</summary>
        void DrawXMock()
        {
            float aspect = _fullSize.y > 0 ? (float)_fullSize.x / _fullSize.y : 1f;
            var cells = XShare.Layout(_es.XCount, aspect, out float container);
            float w = SideWidth - 40f, h = Mathf.Min(w / container, 220f);
            w = h * container;
            var box = GUILayoutUtility.GetRect(w, h, GUILayout.ExpandWidth(false));
            box.x += (SideWidth - 30f - w) * 0.5f;
            if (Event.current.type != EventType.Repaint) return;
            EditorGUI.DrawRect(new Rect(box.x - 4, box.y - 4, box.width + 8, box.height + 8), new Color(0.1f, 0.1f, 0.12f));
            var others = _selection.Where(p => !string.Equals(p, _currentPath, StringComparison.OrdinalIgnoreCase)).ToList();
            int o = 0;
            for (int i = 0; i < cells.Length; i++)
            {
                var c = cells[i];
                var r = new Rect(box.x + c.x * box.width, box.y + c.y * box.height, c.width * box.width, c.height * box.height);
                Texture tex = null;
                if (i == _es.XIndex) tex = _display;
                else if (o < others.Count) tex = _lib.Thumb(_lib.Find(others[o++]));
                if (tex == null) { EditorGUI.DrawRect(r, new Color(0.3f, 0.3f, 0.33f)); continue; }
                float ta = (float)tex.width / tex.height;
                var vis = XShare.VisibleRect(ta, r.width / r.height);
                GUI.DrawTextureWithTexCoords(r, tex, vis, true);
                if (i == _es.XIndex) EditorGUI.DrawRect(new Rect(r.x, r.yMax - 2f, r.width, 2f), new Color(0.35f, 0.75f, 1f));
            }
        }

        // ---- 紹介シート ----

        void DrawSheetTab()
        {
            Header("テンプレ");
            int t = GUILayout.SelectionGrid(_sheet.Template, SheetTemplates.Names, 2, EditorStyles.miniButton);
            GUI.changed = false;
            if (t != _sheet.Template) { Undo.RecordObject(this, "テンプレ"); _sheet.Template = t; _selectedSlot = -1; MarkDirty(); }
            Header("配色");
            int p = GUILayout.Toolbar(-1, SheetTemplates.Palettes.Select(x => x.name).ToArray(), EditorStyles.miniButton);
            GUI.changed = false;
            if (p >= 0)
            {
                Undo.RecordObject(this, "配色");
                var pal = SheetTemplates.Palettes[p];
                _sheet.Palette = p; _sheet.Background = pal.bg; _sheet.TextColor = pal.text; _sheet.Accent = pal.accent;
                MarkDirty();
            }
            var bg = EditorGUILayout.ColorField("背景", _sheet.Background);
            if (Changed("背景の色")) _sheet.Background = bg;
            var tc = EditorGUILayout.ColorField("文字", _sheet.TextColor);
            if (Changed("文字の色")) _sheet.TextColor = tc;
            var ac = EditorGUILayout.ColorField("アクセント", _sheet.Accent);
            if (Changed("アクセントの色")) _sheet.Accent = ac;

            GUILayout.Space(6f);
            Header("文字");
            string title = EditorGUILayout.TextField("題名", _sheet.Title);
            if (Changed("題名")) _sheet.Title = title;
            string sub = EditorGUILayout.TextField(new GUIContent("副題", "アバター名など"), _sheet.Subtitle);
            if (Changed("副題")) _sheet.Subtitle = sub;
            GUILayout.Label("クレジット(1 行に 1 つ。「衣装:」のように中身が空の行は出しません)", EditorStyles.wordWrappedMiniLabel);
            string credits = EditorGUILayout.TextArea(_sheet.Credits, GUILayout.MinHeight(60f));
            if (Changed("クレジット")) _sheet.Credits = credits;
            bool date = EditorGUILayout.Toggle("日付", _sheet.ShowDate);
            if (Changed("日付")) _sheet.ShowDate = date;
            var fonts = TextPainter.InstalledFonts;
            var labels = new[] { "既定(" + TextPainter.DefaultFont + ")" }.Concat(fonts).ToArray();
            int fi = string.IsNullOrEmpty(_sheet.Font) ? 0 : Array.IndexOf(fonts, _sheet.Font) + 1;
            int nfi = EditorGUILayout.Popup("フォント", Mathf.Max(0, fi), labels);
            if (Changed("フォント")) _sheet.Font = nfi == 0 ? "" : fonts[nfi - 1];

            GUILayout.Space(6f);
            var resolved = SheetTemplates.Resolve(_sheet);
            var tpl = resolved.Template;
            if (tpl.IsReferenceSheet) DrawReferenceSheetControls();
            if (tpl.IsDynamicGrid) DrawCatalogSheetControls(resolved);

            GUILayout.Space(6f);
            Header(tpl.IsDynamicGrid ? $"表情の写真({resolved.Slots.Length} 枠・{resolved.Columns} 列)" : "写真");
            for (int i = 0; i < resolved.Slots.Length; i++)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    string path = _sheet.PhotoPath(i, Folder);
                    bool sel = i == _selectedSlot;
                    if (GUILayout.Toggle(sel, $"枠 {i + 1}", EditorStyles.miniButtonLeft, GUILayout.Width(42f)) != sel) { _selectedSlot = sel ? -1 : i; Repaint(); }
                    if (tpl.IsDynamicGrid || tpl.IsReferenceSheet)
                    {
                        string defLbl = tpl.IsReferenceSheet && i < SheetTemplates.DefaultReferenceLabels.Length ? SheetTemplates.DefaultReferenceLabels[i] : "";
                        string curLbl = _sheet.LabelOf(i, defLbl);
                        string nextLbl = EditorGUILayout.TextField(curLbl, GUILayout.MinWidth(44f));
                        if (nextLbl != curLbl && Changed("枠のラベル")) _sheet.SetLabel(i, nextLbl);
                    }
                    else
                    {
                        GUILayout.Label(new GUIContent(path == null ? "(空き)" : Path.GetFileName(path), path), EditorStyles.miniLabel, GUILayout.MinWidth(40f));
                    }
                    using (new EditorGUI.DisabledScope(path == null))
                    {
                        if (GUILayout.Button(new GUIContent("中央", "見せる位置を中央に戻す"), EditorStyles.miniButtonMid, GUILayout.Width(34f)))
                        { Undo.RecordObject(this, "写真の位置"); _sheet.SetFocus(i, new Vector2(0.5f, 0.5f)); MarkDirty(); }
                        if (GUILayout.Button("外す", EditorStyles.miniButtonRight, GUILayout.Width(34f)))
                        { Undo.RecordObject(this, "写真を外す"); _sheet.Photos[i] = ""; MarkDirty(); }
                    }
                }
            }
            if (_selection.Count > 0 && GUILayout.Button($"一覧で選んだ {_selection.Count} 枚を順にはめる"))
            {
                int limit = tpl.IsDynamicGrid ? SheetTemplates.MaxCatalogSlots : resolved.Slots.Length;
                for (int i = 0; i < _selection.Count && i < limit; i++) SetSlotPhoto(i, _selection[i]);
            }
            EditorGUILayout.LabelField("枠をクリックで選んでから一覧の写真をクリックすると入れ替わります。選んだ枠の中をドラッグすると、写真の見せる位置をずらせます。", EditorStyles.wordWrappedMiniLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("新しいシート", EditorStyles.miniButton)) NewSheet(_sheet.Template);
                if (!string.IsNullOrEmpty(_sheetPath)) GUILayout.Label(new GUIContent("上書き: " + Path.GetFileName(_sheetPath), _sheetPath), EditorStyles.miniLabel);
            }
        }

        void DrawReferenceSheetControls()
        {
            Header("設定資料の要素");
            bool showLabels = EditorGUILayout.ToggleLeft("枠ラベル(FRONT 等)", _sheet.ShowSlotLabels);
            if (Changed("枠ラベル")) _sheet.ShowSlotLabels = showLabels;

            bool showPal = EditorGUILayout.ToggleLeft("カラーパレット", _sheet.ShowPalette);
            if (Changed("カラーパレット")) _sheet.ShowPalette = showPal;
            if (_sheet.ShowPalette)
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    for (int i = 0; i < _sheet.PaletteColors.Count; i++)
                    {
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            var col = EditorGUILayout.ColorField(new GUIContent(ColorPaletteExtractor.ToHex(_sheet.PaletteColors[i])), _sheet.PaletteColors[i], true, false, false);
                            if (Changed("パレットの色")) _sheet.PaletteColors[i] = col;
                            if (GUILayout.Button("×", EditorStyles.miniButton, GUILayout.Width(20f)))
                            {
                                Undo.RecordObject(this, "パレット色を削除");
                                _sheet.PaletteColors.RemoveAt(i);
                                MarkDirty();
                                break;
                            }
                        }
                    }
                    using (new EditorGUI.DisabledScope(_sheet.PaletteColors.Count >= 8))
                    {
                        if (GUILayout.Button("+ パレット色を足す", EditorStyles.miniButton))
                        {
                            Undo.RecordObject(this, "パレット色を追加");
                            _sheet.PaletteColors.Add(_sheet.Accent);
                            MarkDirty();
                        }
                    }
                }
            }

            bool showHeight = EditorGUILayout.ToggleLeft(new GUIContent("身長・水平ガイド線", "三面図に薄い水平ラインと身長表示を出す"), _sheet.ShowHeight);
            if (Changed("身長・ガイド")) _sheet.ShowHeight = showHeight;
            using (new EditorGUI.DisabledScope(!_sheet.ShowHeight))
            {
                string ht = EditorGUILayout.TextField(new GUIContent("身長テキスト", "例: 約 142 cm"), _sheet.HeightText);
                if (Changed("身長")) _sheet.HeightText = ht;
            }

            bool showSpec = EditorGUILayout.ToggleLeft(new GUIContent("スペックを表示", "BOOTH・納品向けの △ポリゴン数・マテリアル数・PhysBone 数を印字"), _sheet.ShowSpec);
            if (Changed("スペック表示")) _sheet.ShowSpec = showSpec;
            using (new EditorGUI.DisabledScope(!_sheet.ShowSpec))
            {
                string sp = EditorGUILayout.TextArea(_sheet.SpecText, GUILayout.MinHeight(38f));
                if (Changed("スペック")) _sheet.SpecText = sp;
            }
        }

        void DrawCatalogSheetControls(ResolvedSheet resolved)
        {
            Header("表情カタログの並び");
            bool showLabels = EditorGUILayout.Toggle("表情名ラベル", _sheet.ShowSlotLabels);
            if (Changed("表情名ラベル")) _sheet.ShowSlotLabels = showLabels;
            var colLabels = new[] { $"自動({resolved.Columns})", "3 列", "4 列", "5 列", "6 列" };
            int curCol = _sheet.GridColumns == 0 ? 0 : Mathf.Clamp(_sheet.GridColumns - 2, 1, 4);
            int nextCol = GUILayout.Toolbar(curCol, colLabels, EditorStyles.miniButton);
            GUI.changed = false;
            if (nextCol != curCol)
            {
                Undo.RecordObject(this, "列数");
                _sheet.GridColumns = nextCol == 0 ? 0 : nextCol + 2;
                MarkDirty();
            }
        }

        // ---- いちばん下:保存・コピー・X ----

        GUIStyle _bigButton;

        void DrawExportButtons()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                if (!string.IsNullOrEmpty(_lastSaved) && File.Exists(_lastSaved))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Label(new GUIContent("保存しました: " + Path.GetFileName(_lastSaved), _lastSaved), EditorStyles.miniLabel, GUILayout.MinWidth(10f));
                        if (GUILayout.Button("フォルダを開く", EditorStyles.miniButton, GUILayout.Width(84f))) EditorUtility.RevealInFinder(_lastSaved);
                    }
                }
                if (_bigButton == null) _bigButton = new GUIStyle(GUI.skin.button) { fontStyle = FontStyle.Bold, fontSize = 12 };
                using (new EditorGUI.DisabledScope(!CanExport))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        string saveTip = _mode == Mode.Sheet ? "紹介シートを PNG と .json で保存" : "{元の名前}_edit.png と編集内容(.json)を保存。元の PNG は変えません";
                        if (GUILayout.Button(new GUIContent("保存", saveTip), _bigButton, GUILayout.Height(28f))) NextUpdate.Run(SaveResult);
                        if (GUILayout.Button(new GUIContent("コピー", $"仕上がりをクリップボードへ({XShare.PasteShortcut} で貼れる)"), _bigButton, GUILayout.Height(28f))) NextUpdate.Run(() => CopyResult());
                    }
                    string xKey = XShare.PasteShortcut;
                    if (GUILayout.Button(new GUIContent($"X に投稿(コピー→{xKey})", $"仕上がりをクリップボードにコピーして、X の投稿画面を開きます。\nX の画面で {xKey} で貼り付けて投稿してください"), GUILayout.Height(24f))) NextUpdate.Run(PostToX);
                }
            }
        }
    }
}
