using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 撮った写真の仕上げ(SNAP 写真の仕上げ)。撮影ウィンドウとは別の窓。
    ///   上段 … 「1 枚を仕上げる / 紹介シート」の切り替え、写真のフォルダ
    ///   左   … 写真の一覧(新しい順。クリックで開く、Ctrl / Shift で複数選ぶ)(PhotoEditorWindow.Panels.cs)
    ///   中央 … 仕上がりのプレビュー。文字・スタンプ・切り抜きの枠をこの上で直接動かす(PhotoEditorWindow.Canvas.cs)
    ///   右   … 編集のタブ。文字・スタンプを選んでいるときは、その設定に切り替わる。いちばん下に 保存 / コピー / X に投稿
    /// ウィンドウの下には操作を置かない(撮影ウィンドウと同じ方針)。
    /// 元の PNG は上書きしない。仕上がりは {元の名前}_edit.png、編集内容は {元の名前}_edit.json に残す。
    /// 合成は PhotoComposer / SheetComposer(GPU)。プレビューは長辺 PreviewLongSide に縮めて、更新のたびに描き直す。
    /// </summary>
    public sealed partial class PhotoEditorWindow : EditorWindow
    {
        const string MenuPath = "Tools/SNAP/写真の仕上げ";
        const string WindowTitle = "SNAP 写真の仕上げ";
        const int PreviewLongSide = 1280;
        const double MinRenderGap = 0.03;

        public enum Mode { Single, Sheet }

        // ---- 再コンパイル後も保つ状態(Undo の対象) ----
        [SerializeField] Mode _mode;
        [SerializeField] string _currentPath = "";
        [SerializeField] PhotoEditDoc _doc = new PhotoEditDoc();
        [SerializeField] SheetDoc _sheet = new SheetDoc();
        [SerializeField] string _sheetPath = "";      // 開き直した紹介シートの PNG(上書き保存する)
        [SerializeField] int _selectedLayer = -1;
        [SerializeField] int _selectedSlot = -1;
        [SerializeField] List<string> _selection = new List<string>();
        [SerializeField] string _postText = "";
        [SerializeField] string _postHintPath = "";
        [SerializeField] string _postAvatarHint = "";
        [SerializeField] string _postPoseHint = "";
        [SerializeField] string _search = "";

        // ---- 実行時の状態 ----
        EditSettings _es;
        PhotoLibrary _lib;
        PhotoComposer _composer;
        Texture2D _src;               // 開いている写真(リニア扱い)
        bool _srcAlpha;               // 透明な画素がある
        bool _srcWatermarked;         // 撮影のときに透かしを入れた写真
        string _srcLoadedPath;
        string _srcLoadedStamp;
        RenderTexture _display;       // プレビュー(sRGB 扱い。GPU 内で直接描いて GUI に出す)
        Vector2Int _fullSize;         // 仕上がりの大きさ(元の大きさで描いたとき)
        Vector2Int _shownFullSize;    // プレビューに出している絵の元の大きさ(切り抜き中は切り抜く前の大きさ)
        bool _dirty = true;
        double _lastRender;
        string _message;
        MessageType _messageType;
        string _lastSaved;

        [MenuItem(MenuPath, priority = 1)]
        public static PhotoEditorWindow Open()
        {
            var w = GetWindow<PhotoEditorWindow>();
            w.Show();
            return w;
        }

        /// <summary>写真を開く(撮影ウィンドウの「仕上げる」から)</summary>
        public static PhotoEditorWindow OpenPhoto(string path, string avatarHint = null, string poseHint = null)
        {
            var w = Open();
            w.SwitchFolderTo(path);
            w.SetMode(Mode.Single, false);
            w.RefreshLibrary();
            w.LoadPhoto(path);
            w.SelectOnly(path);
            if (!string.IsNullOrEmpty(avatarHint))
            {
                w._postHintPath = path ?? "";
                w._postAvatarHint = avatarHint;
                w._postPoseHint = poseHint ?? "";
                w._postText = "";
            }
            if (w._composer != null) w.RenderPreview();
            w.Focus();
            return w;
        }

        /// <summary>透過で撮った写真を、白フチステッカーにして開く(撮影ウィンドウのステッカー撮影から)</summary>
        public static PhotoEditorWindow OpenSticker(string path, PhotoEditDoc preset = null, string avatarHint = null, string poseHint = null)
        {
            var w = OpenPhoto(path, avatarHint, poseHint);
            if (w._srcAlpha)
            {
                Undo.RecordObject(w, "ステッカー");
                w._doc.Sticker = true;
                if (preset != null)
                {
                    w._doc.StickerWidth = preset.StickerWidth;
                    w._doc.StickerColor = preset.StickerColor;
                    w._doc.StickerShadow = preset.StickerShadow;
                    w._doc.StickerShadowStrength = preset.StickerShadowStrength;
                    w._doc.StickerShadowBlur = preset.StickerShadowBlur;
                    w._doc.StickerShadowOffset = preset.StickerShadowOffset;
                    w._doc.StickerBackground = preset.StickerBackground;
                    w._doc.StickerBackgroundColor = preset.StickerBackgroundColor;
                }
            }
            w._tab = Tab.Sticker;
            w._selectedLayer = -1;
            w.MarkDirty();
            return w;
        }

        /// <summary>写真を紹介シートにはめて開く(撮影ウィンドウの「紹介シート用に一式撮る」から)</summary>
        public static PhotoEditorWindow OpenSheet(IList<string> photos, int template, string subtitle)
        {
            var w = Open();
            w.NewSheet(template);
            string first = photos?.FirstOrDefault(p => !string.IsNullOrEmpty(p));
            if (first != null) w.SwitchFolderTo(first);
            w._sheet.Photos = StoreSheetPhotoRefs(photos, w.Folder);
            w._sheet.Focus.Clear();
            if (!string.IsNullOrEmpty(subtitle)) w._sheet.Subtitle = subtitle;
            w._postText = "";
            w._tab = Tab.Layers;
            w.SetMode(Mode.Sheet, false);
            w.RefreshLibrary();
            w.MarkDirty();
            w.Focus();
            return w;
        }

        /// <summary>設定資料(三面図)シートを開いて写真・パレット・身長・スペックを流し込む</summary>
        public static PhotoEditorWindow OpenReferenceSheet(
            IList<string> photos, string avatarName, IList<Color> palette,
            string heightText, string specText, bool showPalette, bool showHeight, bool showSpec)
        {
            var w = Open();
            w.NewSheet(SheetTemplates.ReferenceSheetIndex);
            string first = photos?.FirstOrDefault(p => !string.IsNullOrEmpty(p));
            if (first != null) w.SwitchFolderTo(first);
            w._sheet.Title = "キャラクター設定資料";
            w._sheet.Subtitle = avatarName ?? "";
            w._sheet.Photos = StoreSheetPhotoRefs(photos, w.Folder);
            w._sheet.Focus.Clear();
            w._sheet.SlotLabels = new List<string>(SheetTemplates.DefaultReferenceLabels);
            w._sheet.ShowSlotLabels = true;
            w._sheet.PaletteColors = palette != null ? new List<Color>(palette) : new List<Color>();
            w._sheet.ShowPalette = showPalette;
            w._sheet.HeightText = heightText ?? "";
            w._sheet.ShowHeight = showHeight;
            w._sheet.SpecText = specText ?? "";
            w._sheet.ShowSpec = showSpec;
            w._postText = "";
            w._tab = Tab.Layers;
            w.SetMode(Mode.Sheet, false);
            w.RefreshLibrary();
            w.MarkDirty();
            w.Focus();
            return w;
        }

        /// <summary>表情カタログシートを開いて連写した表情と名前ラベルを流し込む</summary>
        public static PhotoEditorWindow OpenExpressionCatalog(IList<string> photos, IList<string> labels, string avatarName, string targetFolder = null)
        {
            var w = Open();
            w.NewSheet(SheetTemplates.ExpressionCatalogIndex);
            if (!string.IsNullOrEmpty(targetFolder)) w.SwitchFolderToDir(targetFolder);
            else
            {
                string first = photos?.FirstOrDefault(p => !string.IsNullOrEmpty(p));
                if (first != null) w.SwitchFolderTo(first);
            }
            w._sheet.Title = "表情カタログ";
            w._sheet.Subtitle = avatarName ?? "";
            w._sheet.Photos = StoreSheetPhotoRefs(photos, w.Folder);
            w._sheet.Focus.Clear();
            w._sheet.SlotLabels = labels != null ? new List<string>(labels) : new List<string>();
            w._sheet.ShowSlotLabels = true;
            w._sheet.GridColumns = 0; // 枚数から自動計算
            w._postText = "";
            w._tab = Tab.Layers;
            w.SetMode(Mode.Sheet, false);
            w.RefreshLibrary();
            w.MarkDirty();
            w.Focus();
            return w;
        }

        static List<string> StoreSheetPhotoRefs(IList<string> photos, string folder)
        {
            var list = new List<string>();
            if (photos == null) return list;
            string normFolder = NormalizeDir(folder);
            foreach (var p in photos)
            {
                if (string.IsNullOrEmpty(p)) continue;
                string dir = NormalizeDir(Path.GetDirectoryName(p));
                list.Add(string.Equals(dir, normFolder, StringComparison.OrdinalIgnoreCase) ? Path.GetFileName(p) : p);
            }
            return list;
        }

        internal static string NormalizeDir(string dir) =>
            string.IsNullOrEmpty(dir) ? "" : dir.Replace('\\', '/').TrimEnd('/');

        void SwitchFolderTo(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return;
            SwitchFolderToDir(Path.GetDirectoryName(filePath));
        }

        void SwitchFolderToDir(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            _es.Folder = string.Equals(NormalizeDir(dir), NormalizeDir(DefaultFolder), StringComparison.OrdinalIgnoreCase) ? "" : dir;
            _es.Save();
        }

        // ---- ライフサイクル ------------------------------------------------------

        void OnEnable()
        {
            titleContent = new GUIContent(WindowTitle, EditorGUIUtility.IconContent("Image Icon").image);
            minSize = new Vector2(900f, 560f);
            _es = EditSettings.Load();
            _lib = new PhotoLibrary();
            _composer = new PhotoComposer();
            if (_doc == null) _doc = new PhotoEditDoc();
            if (_sheet == null) _sheet = NewSheetDoc(_es.SheetTemplate);
            if (_selection == null) _selection = new List<string>();
            RefreshLibrary();
            if (!string.IsNullOrEmpty(_currentPath) && File.Exists(_currentPath)) LoadSource(_currentPath);
            EditorApplication.update += OnUpdate;
            Undo.undoRedoPerformed += OnUndoRedo;
            EditSettings.Changed += OnSettingsChanged;
            MarkDirty();
        }

        void OnDisable()
        {
            EditorApplication.update -= OnUpdate;
            Undo.undoRedoPerformed -= OnUndoRedo;
            EditSettings.Changed -= OnSettingsChanged;
            SaveDocQuietly();
            _es?.Save();
            _lib?.Dispose();
            _composer?.Dispose();
            if (_src != null) DestroyImmediate(_src);
            PhotoComposer.Free(_display);
            _src = null; _display = null; _srcLoadedPath = null; _srcLoadedStamp = null;
        }

        void OnSettingsChanged()
        {
            if (_reloadingSettings) return;
            _reloadingSettings = true;
            try { _es = EditSettings.Load(); }
            finally { _reloadingSettings = false; }
            MarkDirty();
        }

        bool _reloadingSettings;
        int _editorUndoGroup = -1;
        int _editorUndoHotControl;
        bool _editorUndoColorPicker;
        double _editorUndoLastTime;
        bool _editorIsColorPicker;

        void FinishEditorUndoBurst()
        {
            if (_editorUndoGroup >= 0)
            {
                Undo.FlushUndoRecordObjects();
                Undo.CollapseUndoOperations(_editorUndoGroup);
                _editorUndoGroup = -1;
            }
            _editorUndoHotControl = 0;
            _editorUndoColorPicker = false;
        }

        void PerformEditorUndo()
        {
            FinishEditorUndoBurst();
            GUIUtility.keyboardControl = 0;
            Undo.PerformUndo();
        }

        void PerformEditorRedo()
        {
            FinishEditorUndoBurst();
            GUIUtility.keyboardControl = 0;
            Undo.PerformRedo();
        }

        void OnUndoRedo()
        {
            // Undo/Redo 完了直後のコールバックでは Collapse せず、トラッキング状態だけリセットする
            _editorUndoGroup = -1;
            _editorUndoHotControl = 0;
            _editorUndoColorPicker = false;
            GUIUtility.keyboardControl = 0;
            _doc?.Sanitize();
            _sheet?.Sanitize();
            if (_selectedLayer >= (_doc?.Layers.Count ?? 0)) _selectedLayer = -1;
            if (_sheet != null && _selectedSlot >= SheetTemplates.Resolve(_sheet).Slots.Length) _selectedSlot = -1;
            MarkDirty();
        }

        void OnUpdate()
        {
            if (GUIUtility.hotControl == 0 && (_editorUndoHotControl != 0
                || (_editorUndoColorPicker && EditorApplication.timeSinceStartup - _editorUndoLastTime >= 0.7)))
                FinishEditorUndoBurst();
            bool repaint = false;
            if (_lib.Poll()) repaint = true;
            // サムネイルは 1 回に 1 枚(プレビューの描き直しが先)
            if (!_dirty && _lib.Tick()) repaint = true;
            if (_dirty && EditorApplication.timeSinceStartup - _lastRender >= MinRenderGap)
            {
                RenderPreview();
                repaint = true;
            }
            if (repaint) Repaint();
        }

        public void MarkDirty() { _dirty = true; Repaint(); }

        string DefaultFolder => StudioSettings.Load().ResolvedOutputFolder;

        /// <summary>一覧のフォルダ(空なら撮影の保存先)</summary>
        public string Folder => string.IsNullOrEmpty(_es.Folder) ? DefaultFolder : _es.Folder;

        void RefreshLibrary()
        {
            _lib.SetFolder(Folder, _es.ShowDerived);
            _lib.Refresh();
            Repaint();
        }

        // ---- 開く・切り替える ------------------------------------------------------

        void SetMode(Mode mode, bool undo = true)
        {
            if (_mode == mode) return;
            if (undo) Undo.RecordObject(this, "モードの切り替え");
            if (mode == Mode.Sheet) SaveDocQuietly();
            _mode = mode;
            _selectedLayer = -1;
            _dragMode = DragMode.None;
            MarkDirty();
        }

        void SelectOnly(string path)
        {
            _selection.Clear();
            if (!string.IsNullOrEmpty(path)) _selection.Add(path);
            _lastClicked = _lib != null ? _lib.Items.FindIndex(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase)) : -1;
        }

        static string FileStamp(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "";
            var fi = new FileInfo(path);
            return fi.LastWriteTimeUtc.Ticks + ":" + fi.Length;
        }

        /// <summary>写真を開く(今の編集内容は .json に残す)</summary>
        public void LoadPhoto(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            bool samePath = string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase);
            if (samePath && _src != null)
            {
                if (_srcLoadedStamp != FileStamp(path)) LoadSource(path);
                if (_mode != Mode.Single) _mode = Mode.Single;
                MarkDirty();
                return;
            }
            SaveDocQuietly();
            // 紹介シートの PNG を開いたときは、紹介シートとして開き直す
            if (PhotoEditDoc.IsDerived(path) && File.Exists(Path.ChangeExtension(path, ".json")) && Path.GetFileNameWithoutExtension(path).Contains(PhotoEditDoc.SheetSuffix + "_"))
            {
                var sheet = SheetDoc.LoadFile(Path.ChangeExtension(path, ".json"));
                if (sheet != null)
                {
                    Undo.RecordObject(this, "紹介シートを開く");
                    _sheet = sheet;
                    _sheetPath = path;
                    _selectedSlot = -1;
                    SetMode(Mode.Sheet, false);
                    MarkDirty();
                    return;
                }
            }
            Undo.RecordObject(this, "写真を開く");
            _currentPath = path;
            _doc = PhotoEditDoc.Load(path) ?? new PhotoEditDoc();
            _selectedLayer = -1;
            _postText = "";
            if (!string.Equals(path, _postHintPath, StringComparison.OrdinalIgnoreCase))
            {
                _postHintPath = "";
                _postAvatarHint = "";
                _postPoseHint = "";
            }
            LoadSource(path);
            if (_mode != Mode.Single) _mode = Mode.Single;
            MarkDirty();
        }

        void LoadSource(string path)
        {
            if (_src != null) DestroyImmediate(_src);
            _src = PhotoComposer.LoadImage(path, out _srcAlpha);
            _srcLoadedPath = _src != null ? path : null;
            _srcLoadedStamp = _src != null ? FileStamp(path) : null;
            _srcWatermarked = _src != null && PngMeta.GetTextFromFile(path, PngMeta.Key) == "watermark";
            if (_src == null && !string.IsNullOrEmpty(path)) ShowMessage("写真を読み込めませんでした: " + Path.GetFileName(path), MessageType.Error);
        }

        /// <summary>編集内容を .json に残す(何も編集していない写真は残さない)</summary>
        void SaveDocQuietly()
        {
            if (_mode != Mode.Single || string.IsNullOrEmpty(_currentPath) || _doc == null || !File.Exists(_currentPath)) return;
            try
            {
                bool exists = File.Exists(PhotoEditDoc.DocPath(_currentPath));
                if (_doc.IsIdentity && !exists) return;
                _doc.Save(_currentPath);
            }
            catch (Exception e) { Debug.LogWarning("[SNAP] 編集内容を保存できませんでした: " + e.Message); }
        }

        SheetDoc NewSheetDoc(int template)
        {
            var palette = SheetTemplates.Palettes[_es != null ? _es.SheetPalette : 0];
            return new SheetDoc
            {
                Template = template, Title = _es != null ? _es.SheetTitle : "改変お披露目", Credits = _es != null ? _es.SheetCredits : "",
                Palette = _es != null ? _es.SheetPalette : 0, Background = palette.bg, TextColor = palette.text, Accent = palette.accent,
            };
        }

        void NewSheet(int template)
        {
            Undo.RecordObject(this, "新しい紹介シート");
            _sheet = NewSheetDoc(template);
            _sheetPath = "";
            _selectedSlot = -1;
            MarkDirty();
        }

        // ---- プレビュー ----------------------------------------------------------

        /// <summary>切り抜きのタブでは、切り抜く前の全体を出す(枠を重ねて動かすため)</summary>
        bool ShowingUncropped => _mode == Mode.Single && _tab == Tab.Crop && _selectedLayer < 0;

        PhotoEditDoc PreviewDoc()
        {
            if (!ShowingUncropped) return _doc;
            var d = _doc.Clone();
            d.Crop = new Rect(0, 0, 1, 1);
            d.Sticker = false;
            d.Layers.Clear();
            d.Frame = BuiltinFrame.None;
            d.FramePath = "";
            return d;
        }

        /// <summary>この写真に自動の透かしを入れるか</summary>
        EditSettings WatermarkFor(bool sheet)
        {
            if (!_es.WatermarkAuto || !_es.HasWatermark) return null;
            if (sheet) return _sheet.NoWatermark ? null : _es;
            if (_doc.NoWatermark || _srcWatermarked) return null;
            return _es;
        }

        void RenderPreview()
        {
            _dirty = false;
            _lastRender = EditorApplication.timeSinceStartup;
            if (!_composer.Available) { ShowMessage("仕上げのシェーダーが見つからないか、この環境では使えません。", MessageType.Error); return; }
            RenderTexture rt = null;
            try
            {
                if (_mode == Mode.Sheet)
                {
                    var r = SheetTemplates.Resolve(_sheet);
                    _fullSize = new Vector2Int(r.Width, r.Height);
                    _shownFullSize = _fullSize;
                    rt = SheetComposer.Compose(_composer, _sheet, SheetPhoto, WatermarkFor(true), PreviewLongSide);
                }
                else
                {
                    if (_src == null) { PhotoComposer.Free(_display); _display = null; return; }
                    var doc = PreviewDoc();
                    _fullSize = PhotoComposer.OutputSize(_src.width, _src.height, _doc, _srcAlpha, out _);
                    _shownFullSize = PhotoComposer.OutputSize(_src.width, _src.height, doc, _srcAlpha, out _);
                    rt = _composer.Compose(_src, _srcAlpha, doc, ShowingUncropped ? null : WatermarkFor(false), PreviewLongSide);
                }
                _display = _composer.ToDisplayRT(rt, _display);
                if (_composer.LutError != null && _mode == Mode.Single && !string.IsNullOrEmpty(_doc.LutPath)) ShowMessage(_composer.LutError, MessageType.Warning);
            }
            catch (Exception e)
            {
                ShowMessage("プレビューを描けませんでした: " + e.Message, MessageType.Error);
                Debug.LogException(e);
            }
            finally { PhotoComposer.Free(rt); }
        }

        Texture2D SheetPhoto(int i)
        {
            string path = _sheet.PhotoPath(i, Folder);
            return path != null ? _composer.GetImage(path) : null;
        }

        // ---- 保存・コピー・X ------------------------------------------------------

        bool CanExport => _mode == Mode.Sheet || _src != null;

        /// <summary>仕上がりを元の大きさで描いて PNG のバイト列にする</summary>
        byte[] RenderFullPng(out string baseName)
        {
            RenderTexture rt = null;
            Texture2D tex = null;
            try
            {
                bool alpha;
                if (_mode == Mode.Sheet)
                {
                    rt = SheetComposer.Compose(_composer, _sheet, SheetPhoto, WatermarkFor(true));
                    alpha = false;
                    baseName = SafeName(string.IsNullOrWhiteSpace(_sheet.Title) ? "紹介シート" : _sheet.Title) + PhotoEditDoc.SheetSuffix + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
                }
                else
                {
                    rt = _composer.Compose(_src, _srcAlpha, _doc, WatermarkFor(false));
                    alpha = _srcAlpha || (_doc.Sticker && !_doc.StickerBackground);
                    baseName = Path.GetFileNameWithoutExtension(_currentPath) + PhotoEditDoc.EditSuffix;
                }
                tex = PhotoComposer.ReadBack(rt);
                var png = PhotoComposer.EncodePng(tex, alpha);
                return PngMeta.AddText(png, PngMeta.Key, "edited");
            }
            finally
            {
                PhotoComposer.Free(rt);
                if (tex != null) DestroyImmediate(tex);
            }
        }

        void SaveResult()
        {
            if (!CanExport) return;
            try
            {
                var png = RenderFullPng(out string baseName);
                string path;
                if (_mode == Mode.Sheet)
                {
                    path = !string.IsNullOrEmpty(_sheetPath) && File.Exists(_sheetPath) ? _sheetPath : Path.Combine(Folder, baseName + ".png");
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllBytes(path, png);
                    File.WriteAllText(Path.ChangeExtension(path, ".json"), JsonUtility.ToJson(_sheet, true));
                    _sheetPath = path;
                    var tplInfo = SheetTemplates.All[Mathf.Clamp(_sheet.Template, 0, SheetTemplates.All.Length - 1)];
                    if (!tplInfo.IsReferenceSheet && !tplInfo.IsDynamicGrid)
                    {
                        _es.SheetTitle = _sheet.Title;
                        _es.SheetTemplate = _sheet.Template;
                    }
                    _es.SheetCredits = _sheet.Credits;
                    _es.SheetPalette = _sheet.Palette;
                    _es.Save();
                }
                else
                {
                    path = PhotoEditDoc.EditedPngPath(_currentPath);
                    File.WriteAllBytes(path, png);
                    _doc.Save(_currentPath);
                }
                _lastSaved = path;
                ShowNotification(new GUIContent("保存しました"), 1.5);
                RefreshLibrary();
            }
            catch (Exception e)
            {
                ShowMessage("保存できませんでした: " + e.Message, MessageType.Error);
                Debug.LogException(e);
            }
        }

        /// <summary>仕上がりをクリップボードへ。成功したら true</summary>
        bool CopyResult(bool notify = true) => CopyResult(notify, revealOnFailure: true, out _, out _);

        bool CopyResult(bool notify, bool revealOnFailure, out string outPath, out string outError)
        {
            outPath = null;
            outError = null;
            if (!CanExport) { outError = "画像が開かれていません。"; return false; }
            try
            {
                var png = RenderFullPng(out string baseName);
                Directory.CreateDirectory(ImageClipboard.TempFolder);
                string path = Path.Combine(ImageClipboard.TempFolder, baseName + ".png");
                File.WriteAllBytes(path, png);
                outPath = path;
                ImageClipboard.CleanTemp();
                if (!ImageClipboard.CopyPng(path, out string error))
                {
                    outError = error;
                    if (revealOnFailure)
                    {
                        ShowMessage("クリップボードに入れられませんでした: " + error + "\n仕上がりのファイルをエクスプローラーで開きます。", MessageType.Warning);
                        EditorUtility.RevealInFinder(path);
                    }
                    return false;
                }
                if (notify) ShowNotification(new GUIContent($"コピーしました({XShare.PasteShortcut} で貼れます)"), 2.0);
                return true;
            }
            catch (Exception e)
            {
                outError = e.Message;
                ShowMessage("コピーできませんでした: " + e.Message, MessageType.Error);
                Debug.LogException(e);
                return false;
            }
        }

        /// <summary>仕上がりをコピーしてから、X の投稿画面を開く(投稿は本人が X の画面で行う)</summary>
        void PostToX()
        {
            if (!CanExport) return;
            bool copied = CopyResult(notify: false, revealOnFailure: false, out string path, out string error);
            XShare.OpenPostWithPasteGuide(CurrentPostText(), copied, path, error, _es,
                (msg, sec) => ShowNotification(new GUIContent(msg), sec), ShowMessage);
        }

        string CurrentPostText()
        {
            if (!string.IsNullOrWhiteSpace(_postText)) return _postText;
            return DefaultPostText();
        }

        string DefaultPostText()
        {
            string avatar = "", pose = "";
            if (_mode == Mode.Sheet) avatar = string.IsNullOrEmpty(_sheet.Subtitle) ? _sheet.Title : _sheet.Subtitle;
            else if (!string.IsNullOrEmpty(_currentPath))
            {
                if (!string.IsNullOrEmpty(_postAvatarHint) && string.Equals(_currentPath, _postHintPath, StringComparison.OrdinalIgnoreCase))
                {
                    avatar = _postAvatarHint;
                    pose = _postPoseHint ?? "";
                }
                else
                {
                    // ファイル名 {アバター}_{ポーズ}_{日付}_{時刻}
                    var parts = Path.GetFileNameWithoutExtension(_currentPath).Split('_');
                    if (parts.Length >= 1) avatar = parts[0].Replace("&", "・");
                    if (parts.Length >= 4) pose = parts[1].Replace("&", "・");
                }
            }
            return XShare.FillTemplate(_es.PostTemplate, avatar, pose, _es.Hashtags, DateTime.Now);
        }

        static string SafeName(string s)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var chars = s.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
            string r = new string(chars).Trim();
            if (r.Length > 40)
            {
                int len = char.IsHighSurrogate(r[39]) ? 39 : 40;
                r = r.Substring(0, len);
            }
            return r;
        }

        void ShowMessage(string message, MessageType type)
        {
            _message = message;
            _messageType = type;
            Repaint();
        }

        // ---- 画面 ----------------------------------------------------------------

        void OnGUI()
        {
            var ev = Event.current;
            _editorIsColorPicker = ev.type == EventType.ExecuteCommand && ev.commandName == "ColorPickerChanged";
            if (GUIUtility.hotControl == 0 && _editorUndoHotControl != 0) FinishEditorUndoBurst();
            HandleShortcuts();
            DrawTopBar();
            if (!string.IsNullOrEmpty(_message))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.HelpBox(_message, _messageType);
                    if (GUILayout.Button("×", GUILayout.Width(22f), GUILayout.Height(22f))) _message = null;
                }
            }
            using (new EditorGUILayout.HorizontalScope(GUILayout.ExpandHeight(true)))
            {
                DrawPhotoList();
                var area = GUILayoutUtility.GetRect(100f, 100f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
                DrawCanvas(area);
                DrawSidePanel();
            }
        }

        void DrawTopBar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                int mode = GUILayout.Toolbar((int)_mode, new[] { "1 枚を仕上げる", "紹介シート" }, EditorStyles.toolbarButton, GUILayout.Width(200f));
                if (mode != (int)_mode) SetMode((Mode)mode);
                GUILayout.Space(10f);
                GUILayout.Label(new GUIContent("フォルダ: " + Folder, Folder), EditorStyles.miniLabel, GUILayout.MinWidth(40f));
                if (GUILayout.Button(new GUIContent("変更…", "一覧に出すフォルダを選ぶ"), EditorStyles.toolbarButton, GUILayout.Width(48f)))
                {
                    string picked = EditorUtility.OpenFolderPanel("写真のフォルダ", Folder, "");
                    if (!string.IsNullOrEmpty(picked)) { _es.Folder = string.Equals(NormalizeDir(picked), NormalizeDir(DefaultFolder), StringComparison.OrdinalIgnoreCase) ? "" : picked; _es.Save(); RefreshLibrary(); }
                }
                if (!string.IsNullOrEmpty(_es.Folder) && GUILayout.Button(new GUIContent("撮影の保存先", "撮影ウィンドウの保存先に戻す"), EditorStyles.toolbarButton, GUILayout.Width(80f)))
                {
                    _es.Folder = ""; _es.Save(); RefreshLibrary();
                }
                if (GUILayout.Button("開く", EditorStyles.toolbarButton, GUILayout.Width(36f)))
                {
                    Directory.CreateDirectory(Folder);
                    EditorUtility.RevealInFinder(Folder + Path.DirectorySeparatorChar);
                }
                if (GUILayout.Button(new GUIContent("↻", "一覧を読み直す"), EditorStyles.toolbarButton, GUILayout.Width(24f))) RefreshLibrary();
                GUILayout.FlexibleSpace();
                PhotoStudioWindow.DrawUndoRedoToolbarButtons(PerformEditorUndo, PerformEditorRedo);
                GUILayout.Space(4f);
                if (GUILayout.Button(new GUIContent("撮影ウィンドウ", "SNAP Photo Studio を開く"), EditorStyles.toolbarButton, GUILayout.Width(90f)))
                    PhotoStudioWindow.Open();
            }
        }

        void HandleShortcuts()
        {
            var e = Event.current;
            if (PhotoStudioWindow.HandleUndoRedoShortcut(e, PerformEditorUndo, PerformEditorRedo)) return;
            if (e.type != EventType.KeyDown) return;
            if (EditorGUIUtility.editingTextField) return;
            if (_mode == Mode.Single && _selectedLayer >= 0 && _selectedLayer < _doc.Layers.Count)
            {
                if (e.keyCode == KeyCode.Delete || e.keyCode == KeyCode.Backspace) { RemoveLayer(_selectedLayer); e.Use(); }
                else if (e.keyCode == KeyCode.D && (e.control || e.command)) { DuplicateLayer(_selectedLayer); e.Use(); }
                else if (e.keyCode == KeyCode.Escape) { _selectedLayer = -1; e.Use(); MarkDirty(); }
            }
            else if (e.keyCode == KeyCode.Escape && _selectedSlot >= 0) { _selectedSlot = -1; e.Use(); Repaint(); }
        }

        // ---- 重ねる物の操作 ----------------------------------------------------

        void AddLayer(EditLayer l, string label)
        {
            Undo.RecordObject(this, label);
            _doc.Layers.Add(l);
            _selectedLayer = _doc.Layers.Count - 1;
            if (_tab == Tab.Crop) _tab = Tab.Layers;
            MarkDirty();
        }

        void RemoveLayer(int i)
        {
            if (i < 0 || i >= _doc.Layers.Count) return;
            Undo.RecordObject(this, "削除");
            _doc.Layers.RemoveAt(i);
            _selectedLayer = -1;
            MarkDirty();
        }

        void DuplicateLayer(int i)
        {
            if (i < 0 || i >= _doc.Layers.Count) return;
            Undo.RecordObject(this, "複製");
            var c = _doc.Layers[i].Clone();
            c.Position += new Vector2(0.03f, -0.03f);
            _doc.Layers.Insert(i + 1, c);
            _selectedLayer = i + 1;
            MarkDirty();
        }

        void MoveLayer(int i, int delta)
        {
            int j = i + delta;
            if (i < 0 || j < 0 || i >= _doc.Layers.Count || j >= _doc.Layers.Count) return;
            Undo.RecordObject(this, delta > 0 ? "前へ" : "後ろへ");
            (_doc.Layers[i], _doc.Layers[j]) = (_doc.Layers[j], _doc.Layers[i]);
            _selectedLayer = j;
            MarkDirty();
        }

        // ---- テスト用 ----
        public PhotoEditDoc Doc => _doc;
        public SheetDoc Sheet => _sheet;
        public Texture PreviewTexture => _display;
        public Mode CurrentMode => _mode;
        public string CurrentPath => _currentPath;
        public void RenderNow() => RenderPreview();
        public string SaveNow() { SaveResult(); return _lastSaved; }
        public string LastPostText => CurrentPostText();
    }
}
