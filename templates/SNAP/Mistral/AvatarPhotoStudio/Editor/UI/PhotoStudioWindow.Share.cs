using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 撮影ウィンドウから仕上げ・共有・設定資料・表情カタログへつなぐ部分(サブプロジェクト2・6)。
    ///   - 撮影後の行:[仕上げる][コピー][X][フォルダを開く]
    ///   - 撮影ボタンの横の ▾:透過で撮る(ステッカー用)/ 紹介シート用に一式撮る / 設定資料(三面図)を撮る… / 表情カタログ / EX アイコンを撮る…
    ///   - 「撮影した PNG にも入れる」がオンなら、撮った時点で透かしを入れる
    /// 撮影の流れは止めない(撮影後に自動で仕上げの窓は開かない。▾ の各連写コマンドは開く)
    /// </summary>
    public sealed partial class PhotoStudioWindow
    {
        /// <summary>紹介シート用に一式撮るときの構図(全身 4 方向・上半身・顔)</summary>
        static readonly (FramingPreset preset, float yaw, string label)[] IntroShots =
        {
            (FramingPreset.FullBody, 0f, "全身・正面"),
            (FramingPreset.FullBody, 45f, "全身・斜め"),
            (FramingPreset.FullBody, 90f, "全身・横"),
            (FramingPreset.FullBody, 180f, "全身・後ろ"),
            (FramingPreset.UpperBody, 0f, "上半身"),
            (FramingPreset.Face, 0f, "顔アップ"),
        };

        /// <summary>一式撮るときの書き出しの大きさ(紹介シート 6 の枠の形に合わせる)</summary>
        const int IntroWidth = 1540, IntroHeight = 1000;

        // 設定資料(三面図)の書き出しサイズ(SheetTemplates.All[5] の各枠の縦横比に一致させ、切り抜きゼロ・1px 揃えにする)
        const int RefBodyWidth = 760, RefBodyHeight = 1640;
        const int RefFaceWidth = 1124, RefFaceHeight = 734;

        void DrawSavedRow()
        {
            bool stale = IsSavedShotStale;
            string pasteKey = XShare.PasteShortcut;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (stale)
                {
                    var prev = GUI.color;
                    GUI.color = new Color(1f, 0.88f, 0.55f);
                    GUILayout.Label(new GUIContent(
                        "撮影後に変更あり(下の操作で自動撮影)",
                        "前回の撮影後にアバター・ポーズ・光・背景などが変更されました。\n「仕上げる」「コピー」「X」を押すと現在の状態を自動で撮影して反映します。\n前回: " + _lastSavedPath),
                        EditorStyles.wordWrappedMiniLabel, GUILayout.MinWidth(10f));
                    GUI.color = prev;
                }
                else
                {
                    GUILayout.Label(new GUIContent("保存しました: " + Path.GetFileName(_lastSavedPath), _lastSavedPath),
                        EditorStyles.miniLabel, GUILayout.MinWidth(10f));
                }
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                string editTip = stale
                    ? "現在の状態を自動で撮影してから「写真の仕上げ」(文字・スタンプ・切り抜き・色・ステッカー)で開きます"
                    : "写真の仕上げ(文字・スタンプ・切り抜き・色・ステッカー)を開く";
                string copyTip = stale
                    ? $"現在の状態を自動で撮影してクリップボードへコピー({pasteKey} で貼れる)"
                    : $"撮った写真をクリップボードへ({pasteKey} で貼れる)";
                string xTip = stale
                    ? $"現在の状態を自動で撮影してクリップボードへコピーし、X の投稿画面を開きます\n(X の画面で {pasteKey} で画像を貼り付けて投稿)"
                    : $"写真をクリップボードへコピーし、X の投稿画面を開きます\n(X の画面で {pasteKey} で画像を貼り付けて投稿)";
                if (GUILayout.Button(new GUIContent("仕上げる", editTip), EditorStyles.miniButtonLeft))
                    NextUpdate.Run(OpenLastOrCurrentInEditor);
                if (GUILayout.Button(new GUIContent("コピー", copyTip), EditorStyles.miniButtonMid))
                    NextUpdate.Run(() => { if (EnsureCurrentShotCaptured()) CopyShot(_lastSavedPath, false); });
                if (GUILayout.Button(new GUIContent("X", xTip), EditorStyles.miniButtonMid, GUILayout.Width(26f)))
                    NextUpdate.Run(() => { if (EnsureCurrentShotCaptured()) CopyShot(_lastSavedPath, true); });
                if (GUILayout.Button("フォルダを開く", EditorStyles.miniButtonRight))
                {
                    if (!string.IsNullOrEmpty(_lastSavedPath) && File.Exists(_lastSavedPath))
                        EditorUtility.RevealInFinder(_lastSavedPath);
                    else
                    {
                        string folder = _settings.ResolvedOutputFolder;
                        Directory.CreateDirectory(folder);
                        EditorUtility.RevealInFinder(folder + Path.DirectorySeparatorChar);
                    }
                }
            }
        }

        void OpenLastOrCurrentInEditor()
        {
            if (!EnsureCurrentShotCaptured()) return;
            CastFileNames(out string avatar, out string pose);
            PhotoEditorWindow.OpenPhoto(_lastSavedPath, avatar.Replace("&", "・"), pose.Replace("&", "・"));
        }

        void ShowCaptureMenu()
        {
            var menu = new GenericMenu();
            if (_studio.Exists)
            {
                menu.AddItem(new GUIContent("透過で撮る(ステッカー用)"), false, () => NextUpdate.Run(CaptureForSticker));
                menu.AddItem(new GUIContent("紹介シート用に一式撮る(6 枚)"), false, () => NextUpdate.Run(CaptureIntroSet));
                menu.AddSeparator("");
                menu.AddItem(new GUIContent("設定資料(三面図)を撮る…"), false, OpenReferenceSheetDialog);
                menu.AddItem(new GUIContent("表情カタログ / EX アイコンを撮る…"), false, OpenExpressionCatalogDialog);
            }
            else
            {
                menu.AddDisabledItem(new GUIContent("透過で撮る(ステッカー用)"));
                menu.AddDisabledItem(new GUIContent("紹介シート用に一式撮る(6 枚)"));
                menu.AddSeparator("");
                menu.AddDisabledItem(new GUIContent("設定資料(三面図)を撮る…"));
                menu.AddDisabledItem(new GUIContent("表情カタログ / EX アイコンを撮る…"));
            }
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("写真の仕上げを開く"), false, () => PhotoEditorWindow.Open());
            menu.ShowAsContext();
        }

        void OpenReferenceSheetDialog()
        {
            if (!_studio.Exists) return;
            CatalogCaptureDialog.ShowReferenceSheet(_settings, CaptureReferenceSheet);
        }

        void OpenExpressionCatalogDialog()
        {
            if (!_studio.Exists) return;
            var filtered = _exprLibrary.Filter(_exprSearch);
            int sel = filtered.Count(e => _exprGrid != null && _exprGrid.Selection.Contains(e.Guid));
            CatalogCaptureDialog.ShowExpressionCatalog(_settings, filtered.Count, sel, CaptureExpressionCatalog);
        }

        CaptureBatchRunner BeginBatchRunner()
        {
            string prevPoseGuid = _appliedGuid;
            string prevExprGuid = _appliedExprGuid;
            bool prevGazeOn = ActiveState.GazeOn;
            float prevGazeHead = ActiveState.GazeHead;
            float prevGazeEyes = ActiveState.GazeEyes;
            return new CaptureBatchRunner(
                _studio, _settings, _orbit,
                () => _fov, v => _fov = v,
                ApplyCameraState,
                () => UpdateGazeTargets(),
                RefreshPreview,
                OffsetPairs.ToList(),
                () =>
                {
                    _appliedGuid = prevPoseGuid;
                    _appliedExprGuid = prevExprGuid;
                    ApplyHandsToPose();
                    _pose.SetGaze(prevGazeOn, prevGazeHead, prevGazeEyes);
                });
        }

        /// <summary>撮った写真をそのままコピーする(仕上げの編集や自動透かしがあれば反映してコピー)。x = その後 X の投稿画面を開く</summary>
        void CopyShot(string path, bool x)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            var es = EditSettings.Load();
            string copyPath = path;
            bool watermarked = PngMeta.GetTextFromFile(path, PngMeta.Key) == "watermark";
            var doc = PhotoEditDoc.Load(path);
            bool hasDocEdit = doc != null && !doc.IsIdentity;
            bool needWatermark = es.WatermarkAuto && es.HasWatermark && !watermarked && !(doc != null && doc.NoWatermark);
            if (hasDocEdit || needWatermark)
            {
                // 元の PNG は変えず、仕上げ内容・透かしを入れたものを一時ファイルに作ってコピーする
                copyPath = Path.Combine(ImageClipboard.TempFolder, Path.GetFileName(path));
                Directory.CreateDirectory(ImageClipboard.TempFolder);
                if (!WriteComposed(path, copyPath, doc ?? new PhotoEditDoc(), needWatermark ? es : null, false)) copyPath = path;
                ImageClipboard.CleanTemp();
            }
            bool copied = ImageClipboard.CopyPng(copyPath, out string error);
            if (x)
            {
                CastFileNames(out string avatar, out string pose);
                string text = XShare.FillTemplate(es.PostTemplate, avatar.Replace("&", "・"), pose.Replace("&", "・"), es.Hashtags, DateTime.Now);
                XShare.OpenPostWithPasteGuide(text, copied, copyPath, error, es,
                    (msg, sec) => ShowNotification(new GUIContent(msg), sec), ShowMessage);
            }
            else if (copied) ShowNotification(new GUIContent($"コピーしました({XShare.PasteShortcut} で貼れます)"), 2.0);
            else
            {
                ShowMessage("クリップボードに入れられませんでした: " + error, MessageType.Warning);
                if (File.Exists(copyPath)) EditorUtility.RevealInFinder(copyPath);
            }
        }

        /// <summary>src の PNG に編集内容(doc)・透かし(es)を入れて dst に書く(mark = 「撮影時に入れた」印を付ける)</summary>
        static bool WriteComposed(string src, string dst, PhotoEditDoc doc, EditSettings es, bool mark)
        {
            Texture2D tex = null, outTex = null;
            var composer = new PhotoComposer();
            try
            {
                if (!composer.Available) return false;
                tex = PhotoComposer.LoadImage(src, out bool alpha);
                if (tex == null) return false;
                outTex = composer.ComposeToTexture(tex, alpha, doc ?? new PhotoEditDoc(), es);
                bool outAlpha = alpha || (doc != null && doc.Sticker && !doc.StickerBackground);
                var png = PhotoComposer.EncodePng(outTex, outAlpha);
                if (mark) png = PngMeta.AddText(png, PngMeta.Key, "watermark");
                File.WriteAllBytes(dst, png);
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[SNAP] 画像の書き出しに失敗しました: " + e.Message);
                return false;
            }
            finally
            {
                if (tex != null) DestroyImmediate(tex);
                if (outTex != null) DestroyImmediate(outTex);
                composer.Dispose();
            }
        }

        /// <summary>撮影の直後:「撮影した PNG にも入れる」がオンなら透かしを入れる</summary>
        void WatermarkCapturedFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            var es = EditSettings.Load();
            if (!es.WatermarkOnCapture || !es.HasWatermark) return;
            WriteComposed(path, path, new PhotoEditDoc(), es, true);
        }

        /// <summary>右列「ステッカー」タブ:フチ・影の設定と 1 クリック撮影/直接保存</summary>
        void DrawStickerSideTab()
        {
            var s = _settings;
            SideHeader("白フチステッカー");
            EditorGUILayout.LabelField("※白フチと影は撮影時に付きます(プレビューには出ません)", EditorStyles.wordWrappedMiniLabel);

            int sp = PresetButtons(new[] { "定番白フチ", "太めポップ", "カラーフチ" });
            if (sp == 0)
            {
                s.StickerWidth = 0.025f; s.StickerColor = Color.white; s.StickerShadow = true;
                s.StickerShadowStrength = 0.35f; s.StickerShadowBlur = 0.5f; s.StickerShadowOffset = 0.012f; s.StickerBackground = false;
            }
            else if (sp == 1)
            {
                s.StickerWidth = 0.048f; s.StickerColor = Color.white; s.StickerShadow = true;
                s.StickerShadowStrength = 0.45f; s.StickerShadowBlur = 0.35f; s.StickerShadowOffset = 0.018f; s.StickerBackground = false;
            }
            else if (sp == 2)
            {
                s.StickerWidth = 0.032f; s.StickerColor = new Color(1f, 0.84f, 0.92f, 1f); s.StickerShadow = true;
                s.StickerShadowStrength = 0.35f; s.StickerShadowBlur = 0.5f; s.StickerShadowOffset = 0.012f; s.StickerBackground = false;
            }

            EditorGUILayout.Space(4f);
            using (new EditorGUILayout.HorizontalScope())
            {
                s.StickerWidth = EditorGUILayout.Slider(new GUIContent("フチの太さ", "短い辺に対する割合(%)"), s.StickerWidth * 100f, 0.2f, 10f) / 100f;
                s.StickerColor = EditorGUILayout.ColorField(new GUIContent("", "フチの色"), s.StickerColor, true, false, false, GUILayout.Width(50f));
            }
            s.StickerShadow = EditorGUILayout.Toggle(new GUIContent("落ち影を付ける", "ステッカーの下にやわらかな影を落とす"), s.StickerShadow);
            if (s.StickerShadow)
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    s.StickerShadowStrength = EditorGUILayout.Slider("影の濃さ", s.StickerShadowStrength, 0f, 1f);
                    s.StickerShadowBlur = EditorGUILayout.Slider("影のぼけ", s.StickerShadowBlur, 0f, 1f);
                    s.StickerShadowOffset = EditorGUILayout.Slider(new GUIContent("影のずれ", "右下へのずれ(%)"), s.StickerShadowOffset * 100f, 0f, 5f) / 100f;
                }
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                s.StickerBackground = EditorGUILayout.Toggle(new GUIContent("背景色を付ける", "オフなら透過 PNG のまま書き出します"), s.StickerBackground);
                if (s.StickerBackground)
                    s.StickerBackgroundColor = EditorGUILayout.ColorField(new GUIContent("", "背景の色"), s.StickerBackgroundColor, true, false, false, GUILayout.Width(50f));
            }
            s.StickerKeepShadow = EditorGUILayout.Toggle(new GUIContent("床の影も含める", "オフならアバターの輪郭だけで綺麗に切り抜きます"), s.StickerKeepShadow);

            EditorGUILayout.Space(6f);
            using (new EditorGUI.DisabledScope(!_studio.Exists))
            {
                if (GUILayout.Button(new GUIContent("ステッカーを撮って仕上げで開く",
                        "今の構図・ポーズを透過撮影し、この設定で「写真の仕上げ」ステッカー画面を開きます"), GUILayout.Height(28f)))
                    NextUpdate.Run(CaptureForSticker);
                if (GUILayout.Button(new GUIContent("ステッカー PNG をそのまま保存",
                        "編集ウィンドウを開かず、この設定の白フチステッカー PNG を保存先フォルダへ直接書き出します"), GUILayout.Height(24f)))
                    NextUpdate.Run(CaptureStickerDirect);
            }
            EditorGUILayout.Space(2f);
            if (GUILayout.Button(new GUIContent("写真の仕上げを開く", "保存済みの透過 PNG からステッカーを作る"), EditorStyles.miniButton))
                PhotoEditorWindow.Open();
        }

        /// <summary>背景を一時的に透過にして撮り、仕上げのウィンドウでステッカーにして開く</summary>
        void CaptureForSticker()
        {
            string raw = CaptureTransparentForSticker();
            if (raw != null)
            {
                RecordSavedShot(raw);
                CastFileNames(out string avatar, out string pose);
                PhotoEditorWindow.OpenSticker(raw, _settings.BuildStickerDoc(), avatar.Replace("&", "・"), pose.Replace("&", "・"));
            }
            Repaint();
        }

        /// <summary>背景を一時的に透過にして撮り、そのまま白フチステッカー PNG を直接書き出す</summary>
        void CaptureStickerDirect()
        {
            if (this == null || !CheckCaptureSettings()) return;
            var prev = _settings.Background;
            int prevFx = _settings.FxTransparent;
            int prevRefl = _settings.ReflectionTransparent;
            bool prevFloor = _settings.FloorShadow;
            Texture2D rawTex = null, outTex = null;
            string saved = null;
            var composer = new PhotoComposer();
            try
            {
                if (!composer.Available) { ShowMessage("ステッカー用のシェーダーが使えません。", MessageType.Error); return; }
                EnsureFreshStudioBeforeCapture();
                _settings.Background = BackgroundMode.Transparent;
                _settings.FxTransparent = 1;
                _settings.ReflectionTransparent = 1;
                if (!_settings.StickerKeepShadow) _settings.FloorShadow = false;
                var cam = _studio.Camera;
                _settings.ResolveCaptureFrame(_fov, out int w, out int h, out float capFov, out _);
                float prevFov = cam.fieldOfView;
                try
                {
                    cam.fieldOfView = capFov;
                    using (_studio.BeginRender(_settings, _orbit.Pivot, (float)w / h))
                    {
                        rawTex = ScreenshotCapturer.Render(cam, w, h, _settings.SuperSampling, true,
                            (rw, rh) => _studio.Effects.BeforeRender(cam, _settings, rw, rh), rt => _studio.ApplyEffects(rt, _settings));
                    }
                }
                finally { cam.fieldOfView = prevFov; }
                var doc = _settings.BuildStickerDoc();
                var es = EditSettings.Load();
                bool watermarked = es.WatermarkOnCapture && es.HasWatermark;
                outTex = composer.ComposeToTexture(rawTex, true, doc, watermarked ? es : null);
                CastFileNames(out string avatarName, out string shotName);
                string fileName = ScreenshotCapturer.MakeFileName(avatarName, shotName + "_sticker", DateTime.Now);
                saved = ScreenshotCapturer.SavePng(outTex, _settings.ResolvedOutputFolder, fileName);
                if (watermarked && !string.IsNullOrEmpty(saved) && File.Exists(saved))
                    File.WriteAllBytes(saved, PngMeta.AddText(File.ReadAllBytes(saved), PngMeta.Key, "watermark"));
                ShowNotification(new GUIContent("ステッカーを保存しました: " + Path.GetFileName(saved)), 2.2);
            }
            catch (Exception e)
            {
                ShowMessage("ステッカーの保存に失敗しました: " + e.Message, MessageType.Error);
                Debug.LogException(e);
            }
            finally
            {
                _settings.Background = prev;
                _settings.FxTransparent = prevFx;
                _settings.ReflectionTransparent = prevRefl;
                _settings.FloorShadow = prevFloor;
                if (rawTex != null) DestroyImmediate(rawTex);
                if (outTex != null) DestroyImmediate(outTex);
                composer.Dispose();
                RefreshPreview();
            }
            if (saved != null) RecordSavedShot(saved);
            Repaint();
        }

        string CaptureTransparentForSticker()
        {
            if (this == null || !CheckCaptureSettings()) return null;
            var prev = _settings.Background;
            int prevFx = _settings.FxTransparent;
            int prevRefl = _settings.ReflectionTransparent;
            bool prevFloor = _settings.FloorShadow;
            try
            {
                _settings.Background = BackgroundMode.Transparent;
                _settings.FxTransparent = 1; // ステッカーはアバターの形に沿ってフチを付けるので、粒・光・反射は残さない
                _settings.ReflectionTransparent = 1;
                if (!_settings.StickerKeepShadow) _settings.FloorShadow = false;
                return CaptureOnce();
            }
            catch (Exception e)
            {
                ShowMessage("撮影に失敗しました: " + e.Message, MessageType.Error);
                Debug.LogException(e);
                return null;
            }
            finally
            {
                _settings.Background = prev;
                _settings.FxTransparent = prevFx;
                _settings.ReflectionTransparent = prevRefl;
                _settings.FloorShadow = prevFloor;
                RefreshPreview();
            }
        }

        /// <summary>
        /// 紹介シート用に、カメラを自動で動かして 6 枚撮る(今のポーズ・表情・背景・効果のまま)。
        /// 撮り終えたらカメラと書き出しの大きさを元に戻し、仕上げのウィンドウを紹介シート(6 枚)で開く
        /// </summary>
        void CaptureIntroSet()
        {
            if (this == null || !_studio.Exists) return;
            var paths = new List<string>();
            bool canceled = false;
            using (BeginBatchRunner())
            {
                try
                {
                    _settings.Width = IntroWidth;
                    _settings.Height = IntroHeight;
                    if (!CheckCaptureSettings(applyFrameCrop: false)) return;
                    canceled = CaptureBatchRunner.RunSteps("紹介シート用に一式撮る", IntroShots.Length,
                        i => $"{IntroShots[i].label}({i + 1}/{IntroShots.Length})",
                        i =>
                        {
                            var shot = IntroShots[i];
                            bool framed = FrameAll
                                ? _orbit.Frame(_studio.VisibleTargets(), shot.preset, _fov, _settings.OutputAspect, _studio.Stage.rotation * Vector3.forward)
                                : _orbit.Frame(StudioAvatar, shot.preset, _fov, _settings.OutputAspect);
                            if (!framed) { ShowMessage("Head / Hips ボーンが見つからないため、構図を計算できませんでした。", MessageType.Warning); return; }
                            _orbit.Yaw += shot.yaw;
                            ApplyCameraState();
                            UpdateGazeTargets();
                            string path = CaptureOnce(applyFrameCrop: false);
                            if (path != null) paths.Add(path);
                        });
                }
                catch (Exception e)
                {
                    ShowMessage("一式撮るのに失敗しました: " + e.Message, MessageType.Error);
                    Debug.LogException(e);
                }
            }
            if (canceled) { ShowNotification(new GUIContent("一式撮影をキャンセルしました"), 1.5); Repaint(); return; }
            if (paths.Count == 0) return;
            RecordSavedShot(paths[paths.Count - 1]);
            CastFileNames(out string avatar, out _);
            PhotoEditorWindow.OpenSheet(paths, 3, avatar.Replace("&", " & "));
            Repaint();
        }

        // ---- 設定資料(無歪み三面図シート) ------------------------------------------

        /// <summary>
        /// 設定資料(三面図:正面・横・後ろ・顔アップ)を自動撮影し、代表色パレット・身長・スペック付きで仕上げウィンドウを開く。
        /// 完了・キャンセル・例外のいずれでもカメラ・投影・照明・ポーズ・表示は完全に元へ戻る。
        /// </summary>
        void CaptureReferenceSheet()
        {
            if (this == null || !_studio.Exists) return;

            int poseMode = _settings.RefPoseMode;
            bool flatLight = _settings.RefFlatLight;
            float sideYaw = _settings.RefSideDir == 1 ? -90f : 90f;
            bool ortho = _settings.RefOrtho;
            bool transparent = _settings.RefTransparent;
            bool showPal = _settings.RefShowPalette;
            bool showHeight = _settings.RefShowHeight;
            bool showSpec = _settings.RefShowSpec;
            string avatarName = _target.DisplayName;

            var paths = new List<string>();
            List<Color> palette = null;
            AvatarSpec spec = null;
            bool canceled = false;
            var shots = new (FramingPreset preset, float yaw, int w, int h, string tag, string label)[]
            {
                (FramingPreset.FullBody, 0f, RefBodyWidth, RefBodyHeight, "RefFront", "正面 (FRONT)"),
                (FramingPreset.FullBody, sideYaw, RefBodyWidth, RefBodyHeight, "RefSide", "横 (SIDE)"),
                (FramingPreset.FullBody, 180f, RefBodyWidth, RefBodyHeight, "RefBack", "後ろ (BACK)"),
                (FramingPreset.Face, 0f, RefFaceWidth, RefFaceHeight, "RefFace", "顔アップ (FACE)"),
            };

            EnsureFreshStudioBeforeCapture();
            using (var runner = BeginBatchRunner())
            {
                try
                {
                    runner.IsolateActiveSubject();
                    ApplyReferencePose(poseMode);
                    if (flatLight) _settings.ApplyFlatReferenceLighting();
                    if (transparent)
                    {
                        _settings.Background = BackgroundMode.Transparent;
                        _settings.FxTransparent = 1;
                        _settings.ReflectionTransparent = 1;
                        _settings.FloorShadow = false;
                    }

                    spec = AvatarSpecCollector.Collect(_studio.Clone);
                    var now = DateTime.Now;
                    string outFolder = _settings.ResolvedOutputFolder;
                    bool origGazeOn = ActiveState.GazeOn;
                    float origGazeHead = ActiveState.GazeHead, origGazeEyes = ActiveState.GazeEyes;

                    canceled = CaptureBatchRunner.RunSteps("設定資料(三面図)を撮影", shots.Length,
                        i => $"{shots[i].label} ({i + 1}/{shots.Length})",
                        i =>
                        {
                            var sh = shots[i];
                            _settings.Width = sh.w;
                            _settings.Height = sh.h;
                            float aspect = (float)sh.w / sh.h;
                            bool ok;
                            if (ortho)
                            {
                                ok = _orbit.FrameOrthographic(StudioAvatar, sh.preset, aspect, sh.yaw, out float orthoSize);
                                runner.SetOrthographic(true, orthoSize);
                            }
                            else
                            {
                                runner.SetOrthographic(false);
                                ok = _orbit.Frame(StudioAvatar, sh.preset, _fov, aspect);
                                if (ok) _orbit.Yaw += sh.yaw;
                            }
                            if (!ok)
                            {
                                ShowMessage("Head / Hips ボーンが見つからないため、三面図の構図を計算できませんでした。", MessageType.Warning);
                                return;
                            }

                            ApplyCameraState();
                            // 横・後ろカットで目線オンだと首がカメラ側へねじれるため、正面/顔アップのみ目線を有効にする
                            bool allowGaze = origGazeOn && Mathf.Abs(sh.yaw) < 1f;
                            _pose.SetGaze(allowGaze, origGazeHead, origGazeEyes);
                            if (allowGaze) UpdateGazeTargets();
                            var tex = RenderCurrentTexture(sh.w, sh.h, _settings.SuperSampling, _settings.Background == BackgroundMode.Transparent);
                            if (tex == null) return;
                            try
                            {
                                if (i == 0)
                                {
                                    // 正面カットから代表色カラーパレットを自動抽出(背景ありのときは低解像度透過パスで正確に抽出)
                                    if (_settings.Background == BackgroundMode.Transparent)
                                        palette = ColorPaletteExtractor.Extract(tex, 6);
                                    else
                                        palette = ExtractPaletteFromTransparentPass(256, Mathf.RoundToInt(256f / aspect));
                                }
                                string name = ScreenshotCapturer.MakeFileName(avatarName, sh.tag, now);
                                string saved = ScreenshotCapturer.SavePng(tex, outFolder, name);
                                paths.Add(saved);
                            }
                            finally
                            {
                                DestroyImmediate(tex);
                            }
                        });
                }
                catch (Exception e)
                {
                    ShowMessage("設定資料の撮影に失敗しました: " + e.Message, MessageType.Error);
                    Debug.LogException(e);
                }
            }

            if (canceled) { ShowNotification(new GUIContent("設定資料の撮影をキャンセルしました"), 1.5); Repaint(); return; }
            if (paths.Count == 0) return;
            RecordSavedShot(paths[paths.Count - 1]);
            PhotoEditorWindow.OpenReferenceSheet(
                paths, avatarName, palette,
                spec?.FormatHeight() ?? "",
                spec?.FormatSpec() ?? "",
                showPal, showHeight, showSpec);
            Repaint();
        }

        void ApplyReferencePose(int poseMode)
        {
            if (poseMode == 2) return; // 今のポーズのまま
            _pose.ClearBoneOffsets();
            _pose.SetMirror(false);
            _pose.SetHands(0, 0, null, null); // ピース等の手の上書きを三面図へ持ち越さない(終了時に復元)
            if (poseMode == 1)
            {
                _pose.Release();
                _appliedGuid = null;
                return;
            }
            // 0: 付属の「01_自然に立つ」を当てる(見つからなければ元の姿勢)
            var stand = FindBundledStandClip();
            if (stand != null && _pose.Apply(stand, 0f, out _)) _appliedGuid = StudioSettings.GuidOf(stand);
            else { _pose.Release(); _appliedGuid = null; }
        }

        static AnimationClip FindBundledStandClip()
        {
            string folder = CameraPresetStore.BundledPosesFolder();
            if (string.IsNullOrEmpty(folder) || !AssetDatabase.IsValidFolder(folder)) return null;
            string direct = folder + "/01_自然に立つ.anim";
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(direct);
            if (clip != null) return clip;
            foreach (var guid in AssetDatabase.FindAssets("t:AnimationClip", new[] { folder }))
            {
                var p = AssetDatabase.GUIDToAssetPath(guid);
                if (Path.GetFileNameWithoutExtension(p).Contains("自然に立つ"))
                    return AssetDatabase.LoadAssetAtPath<AnimationClip>(p);
            }
            return null;
        }

        List<Color> ExtractPaletteFromTransparentPass(int w, int h)
        {
            var prevBg = _settings.Background;
            int prevFx = _settings.FxTransparent;
            int prevRefl = _settings.ReflectionTransparent;
            bool prevFloor = _settings.FloorShadow;
            Texture2D tex = null;
            try
            {
                _settings.Background = BackgroundMode.Transparent;
                _settings.FxTransparent = 1;
                _settings.ReflectionTransparent = 1;
                _settings.FloorShadow = false;
                tex = RenderCurrentTexture(Mathf.Max(32, w), Mathf.Max(32, h), 1, true);
                return tex != null ? ColorPaletteExtractor.Extract(tex, 6) : new List<Color>();
            }
            finally
            {
                if (tex != null) DestroyImmediate(tex);
                _settings.Background = prevBg;
                _settings.FxTransparent = prevFx;
                _settings.ReflectionTransparent = prevRefl;
                _settings.FloorShadow = prevFloor;
            }
        }

        // ---- 全表情カタログ ＆ EX メニュー用アイコン連写 ---------------------------

        /// <summary>
        /// 表情を自動連写し、表情一覧シート(PhotoEditorWindow) および/または EX メニュー用正方形 PNG 群を出力する。
        /// </summary>
        void CaptureExpressionCatalog()
        {
            if (this == null || !_studio.Exists) return;

            int outputMode = _settings.ExprOutputMode; // 0:シート, 1:アイコン, 2:両方
            int scopeMode = _settings.ExprScopeMode;   // 0:全部, 1:選択中
            bool includeDefault = _settings.ExprIncludeDefault;
            int framingMode = _settings.ExprFramingMode; // 0:顔アップ, 1:上半身, 2:今のカメラ
            bool transparent = _settings.ExprTransparent;
            int iconRes = _settings.ExprIconSize == 1 ? 512 : 256;
            string avatarName = _target.DisplayName;

            var filtered = _exprLibrary.Filter(_exprSearch);
            var sourceEntries = scopeMode == 1 && _exprGrid != null && _exprGrid.Selection.Count > 0
                ? filtered.Where(e => _exprGrid.Selection.Contains(e.Guid)).ToList()
                : filtered;

            var items = new List<(AnimationClip clip, string label)>();
            if (includeDefault) items.Add((null, "Default"));
            foreach (var e in sourceEntries)
            {
                var c = e.Clip;
                if (c != null) items.Add((c, e.Name));
            }
            if (items.Count == 0)
            {
                ShowMessage("撮影できる表情がありませんでした。", MessageType.Info);
                return;
            }

            bool wantSheet = outputMode == 0 || outputMode == 2;
            bool wantIcons = outputMode == 1 || outputMode == 2;
            // シートのみ出力時は上限(MaxCatalogSlots)を超える無駄なレンダリングを省く
            if (!wantIcons && items.Count > SheetTemplates.MaxCatalogSlots)
                items.RemoveRange(SheetTemplates.MaxCatalogSlots, items.Count - SheetTemplates.MaxCatalogSlots);
            int renderSize = wantSheet ? 512 : iconRes;

            var now = DateTime.Now;
            string outFolder = _settings.ResolvedOutputFolder;
            string iconFolder = wantIcons
                ? Path.Combine(outFolder, $"{ScreenshotCapturer.SanitizeFileName(avatarName)}_Icons_{now:yyyyMMdd_HHmmss}")
                : null;

            var sheetPaths = new List<string>();
            var sheetLabels = new List<string>();
            int iconSaved = 0;
            string lastFile = null;
            bool canceled = false;

            EnsureFreshStudioBeforeCapture();
            using (var runner = BeginBatchRunner())
            {
                try
                {
                    runner.IsolateActiveSubject();
                    if (transparent)
                    {
                        _settings.Background = BackgroundMode.Transparent;
                        _settings.FxTransparent = 1;
                        _settings.ReflectionTransparent = 1;
                        _settings.FloorShadow = false;
                    }
                    _settings.Width = renderSize;
                    _settings.Height = renderSize;
                    // カタログ/EXアイコンは素の表情を正確に出すため強さ 100%・手動シェイプキー微調整を一時解除(Dispose で復元)
                    _pose.SetExpressionStrength(1f);
                    _pose.ClearFaceShapes();

                    if (framingMode == 0 || framingMode == 1)
                    {
                        var fp = framingMode == 0 ? FramingPreset.Face : FramingPreset.UpperBody;
                        if (_orbit.Frame(StudioAvatar, fp, _fov, 1f))
                        {
                            ApplyCameraState();
                            UpdateGazeTargets();
                        }
                    }

                    canceled = CaptureBatchRunner.RunSteps("表情カタログ / EX アイコンを撮影", items.Count,
                        i => $"{items[i].label} ({i + 1}/{items.Count})",
                        i =>
                        {
                            var it = items[i];
                            _pose.SetExpression(it.clip);
                            _appliedExprGuid = it.clip != null ? StudioSettings.GuidOf(it.clip) : null;
                            UpdateGazeTargets();

                            var tex = RenderCurrentTexture(renderSize, renderSize, _settings.SuperSampling, _settings.Background == BackgroundMode.Transparent);
                            if (tex == null) return;
                            try
                            {
                                string safeLbl = ScreenshotCapturer.SanitizeFileName(it.label, $"Expr{i + 1:00}");
                                string savedForSheet = null;

                                if (wantIcons)
                                {
                                    Texture2D iconTex = iconRes == renderSize ? tex : DownscaleTexture(tex, iconRes, iconRes, _settings.Background == BackgroundMode.Transparent);
                                    try
                                    {
                                        string iconPath = ScreenshotCapturer.SavePng(iconTex, iconFolder, $"{i + 1:00}_{safeLbl}");
                                        lastFile = iconPath;
                                        iconSaved++;
                                        // シート兼用時は 512px の高品質版をシートへ使う(解像度が同じならアイコンをそのまま流用)
                                        if (wantSheet && iconRes == renderSize && sheetPaths.Count < SheetTemplates.MaxCatalogSlots)
                                            savedForSheet = iconPath;
                                    }
                                    finally
                                    {
                                        if (iconTex != tex && iconTex != null) DestroyImmediate(iconTex);
                                    }
                                }

                                if (wantSheet && sheetPaths.Count < SheetTemplates.MaxCatalogSlots)
                                {
                                    if (savedForSheet == null)
                                    {
                                        string name = ScreenshotCapturer.MakeFileName(avatarName, $"Expr_{i + 1:00}_{safeLbl}", now);
                                        savedForSheet = ScreenshotCapturer.SavePng(tex, outFolder, name);
                                        lastFile = savedForSheet;
                                    }
                                    sheetPaths.Add(savedForSheet);
                                    sheetLabels.Add(it.label);
                                }
                            }
                            finally
                            {
                                DestroyImmediate(tex);
                            }
                        });
                }
                catch (Exception e)
                {
                    ShowMessage("表情の連続撮影に失敗しました: " + e.Message, MessageType.Error);
                    Debug.LogException(e);
                }
            }

            if (canceled)
            {
                ShowNotification(new GUIContent("表情の連続撮影をキャンセルしました"), 1.5);
                Repaint();
                return;
            }
            if (lastFile != null) RecordSavedShot(lastFile);
            if (wantSheet && sheetPaths.Count > 0)
                PhotoEditorWindow.OpenExpressionCatalog(sheetPaths, sheetLabels, avatarName, outFolder);
            if (wantIcons && iconSaved > 0)
            {
                ShowNotification(new GUIContent($"EX アイコンを {iconSaved} 枚保存しました"), 2.5);
                if (!wantSheet && !Application.isBatchMode && Directory.Exists(iconFolder))
                    EditorUtility.RevealInFinder(iconFolder + Path.DirectorySeparatorChar);
            }
            Repaint();
        }

        Texture2D RenderCurrentTexture(int width, int height, int ss, bool transparent)
        {
            var cam = _studio.Camera;
            if (cam == null || !_target.IsValid) return null;
            using (_studio.BeginRender(_settings, _orbit.Pivot, (float)width / height))
            {
                return ScreenshotCapturer.Render(cam, width, height, ss, transparent,
                    (w, h) => _studio.Effects.BeforeRender(cam, _settings, w, h),
                    rt => _studio.ApplyEffects(rt, _settings));
            }
        }

        /// <summary>透過 PNG の輪郭が黒ずまないよう、アルファ重み付き 2×2 平均で縮小する(512→256 など)</summary>
        static Texture2D DownscaleTexture(Texture2D src, int width, int height, bool transparent)
        {
            if (src.width == width * 2 && src.height == height * 2)
            {
                var sp = src.GetPixels32();
                var dp = new Color32[width * height];
                int sw = src.width;
                for (int y = 0; y < height; y++)
                {
                    int sy = y * 2;
                    for (int x = 0; x < width; x++)
                    {
                        int sx = x * 2;
                        var c00 = sp[sy * sw + sx];
                        var c10 = sp[sy * sw + sx + 1];
                        var c01 = sp[(sy + 1) * sw + sx];
                        var c11 = sp[(sy + 1) * sw + sx + 1];
                        int aSum = c00.a + c10.a + c01.a + c11.a;
                        if (!transparent)
                        {
                            dp[y * width + x] = new Color32(
                                (byte)((c00.r + c10.r + c01.r + c11.r + 2) >> 2),
                                (byte)((c00.g + c10.g + c01.g + c11.g + 2) >> 2),
                                (byte)((c00.b + c10.b + c01.b + c11.b + 2) >> 2), 255);
                        }
                        else if (aSum == 0)
                        {
                            dp[y * width + x] = new Color32(0, 0, 0, 0);
                        }
                        else
                        {
                            int r = (c00.r * c00.a + c10.r * c10.a + c01.r * c01.a + c11.r * c11.a + aSum / 2) / aSum;
                            int g = (c00.g * c00.a + c10.g * c10.a + c01.g * c01.a + c11.g * c11.a + aSum / 2) / aSum;
                            int b = (c00.b * c00.a + c10.b * c10.a + c01.b * c01.a + c11.b * c11.a + aSum / 2) / aSum;
                            dp[y * width + x] = new Color32((byte)r, (byte)g, (byte)b, (byte)((aSum + 2) >> 2));
                        }
                    }
                }
                var dst2x = new Texture2D(width, height, transparent ? TextureFormat.RGBA32 : TextureFormat.RGB24, false, false);
                dst2x.SetPixels32(dp);
                dst2x.Apply(false);
                return dst2x;
            }

            var prev = RenderTexture.active;
            var rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Texture2D dst = null;
            try
            {
                Graphics.Blit(src, rt);
                RenderTexture.active = rt;
                dst = new Texture2D(width, height, transparent ? TextureFormat.RGBA32 : TextureFormat.RGB24, false, false);
                dst.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                dst.Apply(false);
                return dst;
            }
            catch
            {
                if (dst != null) DestroyImmediate(dst);
                throw;
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        // ---- テスト用 ----
        public List<string> CaptureIntroSetForTest()
        {
            CaptureIntroSet();
            var w = Resources.FindObjectsOfTypeAll<PhotoEditorWindow>();
            return w.Length > 0 ? w[0].Sheet.Photos : null;
        }

        public SheetDoc CaptureReferenceSheetForTest(int poseMode = 2, bool flatLight = true, bool ortho = true, bool transparent = true, bool showSpec = true)
        {
            _settings.RefPoseMode = poseMode;
            _settings.RefFlatLight = flatLight;
            _settings.RefOrtho = ortho;
            _settings.RefTransparent = transparent;
            _settings.RefShowPalette = true;
            _settings.RefShowHeight = true;
            _settings.RefShowSpec = showSpec;
            CaptureReferenceSheet();
            var w = Resources.FindObjectsOfTypeAll<PhotoEditorWindow>();
            return w.Length > 0 ? w[0].Sheet : null;
        }

        public SheetDoc CaptureExpressionCatalogForTest(int outputMode = 2, bool includeDefault = true, int iconSize = 0)
        {
            _settings.ExprOutputMode = outputMode;
            _settings.ExprScopeMode = 0;
            _settings.ExprIncludeDefault = includeDefault;
            _settings.ExprFramingMode = 0;
            _settings.ExprTransparent = true;
            _settings.ExprIconSize = iconSize;
            CaptureExpressionCatalog();
            var w = Resources.FindObjectsOfTypeAll<PhotoEditorWindow>();
            return w.Length > 0 ? w[0].Sheet : null;
        }
    }
}
