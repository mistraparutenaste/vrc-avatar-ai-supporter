using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>メインウィンドウの設定タブ(カメラ / ライト / 背景 / 書き出し)</summary>
    public sealed partial class PhotoStudioWindow
    {
        // 背景の選び方の並び。「単色」には壁と床(スタジオ壁)のスイッチがある
        static readonly string[] BackgroundLabels = { "単色", "グラデ", "画像", "Skybox", "透過", "ワールド" };
        static readonly BackgroundMode[] BackgroundOrder =
            { BackgroundMode.SolidColor, BackgroundMode.Gradient, BackgroundMode.Image, BackgroundMode.Skybox, BackgroundMode.Transparent, BackgroundMode.World };

        static int BackgroundButtonIndex(BackgroundMode m) =>
            m == BackgroundMode.StudioWall ? 0 : Mathf.Max(0, System.Array.IndexOf(BackgroundOrder, m));
        static readonly string[] SuperSamplingLabels = { "1x", "2x", "4x" };
        [SerializeField] BackgroundColorMatcher.LightSnapshot _beforeBgMatch;

        // ---- カメラ --------------------------------------------------------------

        void DrawCameraTab()
        {
            var cam = _studio.Camera;
            if (cam == null || !_studio.Exists) { EditorGUILayout.HelpBox("アバターを指定すると設定できます。", MessageType.Info); return; }

            EditorGUI.BeginChangeCheck();
            float fov = EditorGUILayout.Slider(new GUIContent("画角(FOV)", "小さいほど望遠(歪みが少なく人物向き)。縦の角度"),
                _fov, 5f, 90f);
            if (EditorGUI.EndChangeCheck())
            {
                RecordStateSliderUndo("画角の変更");
                _fov = fov;
                ApplyCameraState();
            }

            if (GUILayout.Button(new GUIContent("Scene ビューをカメラ位置へ", "Scene ビューを撮影カメラの視点へ移動")))
            {
                var sv = SceneView.lastActiveSceneView;
                if (sv != null) sv.AlignViewToObject(cam.transform);
            }

            DrawCameraNumbers();

            _settings.PreviewQuality = EditorGUILayout.Popup(new GUIContent("プレビュー画質",
                    "プレビューの細かさ。重いときは「軽量」に(PNG の画質は変わらない)"),
                _settings.PreviewQuality, StudioSettings.PreviewQualityLabels);

            EditorGUILayout.Space(4f);
            GUILayout.Label("プリセット(アバターからの相対位置で保存)", EditorStyles.boldLabel);

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("名前", GUILayout.Width(30f));
                _presetName = EditorGUILayout.TextField(_presetName, GUILayout.MinWidth(40f));
                using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(_presetName)))
                {
                    if (GUILayout.Button("今の位置を保存", GUILayout.Width(100f)))
                    {
                        var store = CameraPresetStore.FindOrCreate();
                        _presetStore = store;
                        _presetStoreSearched = true;
                        store.Save(CameraPresetStore.Capture(_presetName.Trim(), StageRoot, cam, _orbit.Distance));
                        ShowNotification(new GUIContent($"「{_presetName.Trim()}」を保存しました"), 1.5);
                    }
                }
            }

            var existing = PresetStore();
            if (existing == null || existing.Presets.Count == 0)
            {
                EditorGUILayout.LabelField("保存したプリセットはまだありません。", EditorStyles.miniLabel);
                return;
            }

            foreach (var preset in existing.Presets.ToList())
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(preset.Name, GUILayout.MinWidth(80f));
                    GUILayout.Label($"FOV {preset.FieldOfView:0}", EditorStyles.miniLabel, GUILayout.Width(56f));
                    if (GUILayout.Button("呼び出し", EditorStyles.miniButtonLeft, GUILayout.Width(64f)))
                    {
                        RecordDiscreteCameraUndo("カメラプリセットの呼び出し");
                        CameraPresetStore.ApplyTo(preset, StageRoot, cam);
                        _orbit.Distance = preset.OrbitDistance;
                        _orbit.SyncFrom(cam.transform);
                        _fov = cam.fieldOfView;
                        ApplyCameraState();
                        RefreshPreview();
                        _presetName = preset.Name;
                    }
                    if (GUILayout.Button("削除", EditorStyles.miniButtonRight, GUILayout.Width(44f)))
                    {
                        if (EditorUtility.DisplayDialog("プリセットの削除", $"「{preset.Name}」を削除しますか?", "削除", "やめる"))
                            existing.Remove(preset.Name);
                    }
                }
            }
        }

        /// <summary>撮影カメラの位置を数値で調整する(折りたたみ)</summary>
        void DrawCameraNumbers()
        {
            _cameraNumbersOpen = EditorGUILayout.Foldout(_cameraNumbersOpen, "数値で調整", true);
            if (!_cameraNumbersOpen) return;
            using (new EditorGUI.IndentLevelScope())
            {
                EditorGUI.BeginChangeCheck();
                var pivot = EditorGUILayout.Vector3Field(new GUIContent("注視点", "カメラが見ている点(ワールド座標・m)"), _orbit.Pivot);
                float yaw = EditorGUILayout.FloatField(new GUIContent("水平の角度", "カメラの向き(度)。180 前後でアバターの正面から"), _orbit.Yaw);
                float pitch = EditorGUILayout.Slider(new GUIContent("上下の角度", "+ で上から見下ろす(度)"), _orbit.Pitch, -89f, 89f);
                float dist = EditorGUILayout.FloatField(new GUIContent("距離", "注視点からカメラまで(m)"), _orbit.Distance);
                if (EditorGUI.EndChangeCheck())
                {
                    RecordStateSliderUndo("カメラの数値");
                    _orbit.Pivot = pivot;
                    _orbit.Yaw = Mathf.Repeat(yaw, 360f);
                    _orbit.Pitch = pitch;
                    _orbit.Distance = Mathf.Clamp(dist, 0.05f, 200f);
                    ApplyCameraState();
                    RefreshPreview();
                }
            }
        }

        // ---- ライト --------------------------------------------------------------

        void DrawLightTab()
        {
            var s = _settings;
            s.LightingMode = GUILayout.Toolbar(s.LightingMode, StudioSettings.LightingModeLabels);
            EditorGUILayout.Space(4f);

            if (s.LightingMode == 0)
            {
                if (s.Background == BackgroundMode.World)
                    EditorGUILayout.HelpBox("ワールドのライト(リアルタイム / Mixed)でアバターを照らします。ワールド側のライトマップはそのまま表示され、環境光は背景タブの「ワールド環境光」で調整できます。", MessageType.Info);
                else
                    EditorGUILayout.HelpBox("元のシーンのリアルタイムのライトと環境光をまねます。ライトマップなど焼き込んだ照明は写りません。\n" +
                                            "シーンのライトを変えると、プレビューにも反映します。", MessageType.Info);
            }
            else
            {
                int lightPreset = PresetButtons(StudioSettings.LightingPresets.Select(p => p.name).ToArray());
                if (lightPreset >= 0) { _pendingSettingsUndoLabel = "ライト「" + StudioSettings.LightingPresets[lightPreset].name + "」"; s.ApplyLightingPreset(lightPreset); }
                s.KeySide = EditorGUILayout.Slider(new GUIContent("光の向き(左右)", "メインの光の向き(度)。+ 右から / - 左から"), s.KeySide, -180f, 180f);
                s.KeyHeight = EditorGUILayout.Slider(new GUIContent("光の高さ", "メインの光の高さ(度)。大きいほど上から"), s.KeyHeight, -30f, 90f);
                using (new EditorGUILayout.HorizontalScope())
                {
                    s.KeyIntensity = EditorGUILayout.Slider(new GUIContent("明るさ", "メインの光の明るさ"), s.KeyIntensity, 0f, 3f);
                    s.KeyColor = EditorGUILayout.ColorField(new GUIContent("", "メインの光の色"), s.KeyColor, true, false, false, GUILayout.Width(50f));
                }
                s.FillIntensity = EditorGUILayout.Slider(new GUIContent("影側の明るさ", "反対側からの弱い光。上げると影がやわらかい"), s.FillIntensity, 0f, 2f);
                using (new EditorGUILayout.HorizontalScope())
                {
                    s.RimIntensity = EditorGUILayout.Slider(new GUIContent("後ろからの光", "輪郭を光らせる、後ろからの光"), s.RimIntensity, 0f, 3f);
                    s.RimColor = EditorGUILayout.ColorField(new GUIContent("", "後ろからの光の色"), s.RimColor, true, false, false, GUILayout.Width(50f));
                }
                s.AmbientColor = EditorGUILayout.ColorField(new GUIContent("環境光", "全体を照らす光の色と明るさ"), s.AmbientColor, true, false, false);
                s.Shadows = EditorGUILayout.Toggle(new GUIContent("体に影を落とす", "メインの光で、体や服に影を落とす\n(床の影は「影」タブ)"), s.Shadows);
            }

            EditorGUILayout.Space(8f);
            SideHeader("光の模様(ゴボ)");
            s.GoboKind = EditorGUILayout.Popup(new GUIContent("模様",
                "ブラインド・窓枠・木漏れ日・レース・ステンドグラス・スポット円の光を 3D 空間から投影します\nlilToon 等の VRC シェーダーやスタジオ壁にもそのまま掛かります"),
                s.GoboKind, GoboPatterns.Labels);
            if (s.GoboKind > GoboPatterns.None)
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        s.GoboStrength = EditorGUILayout.Slider(new GUIContent("強さ", "光と影のコントラストの強さ"), s.GoboStrength, 0f, 1f);
                        s.GoboColor = EditorGUILayout.ColorField(new GUIContent("", "差し込む光の色味"), s.GoboColor, true, false, false, GUILayout.Width(50f));
                    }
                    s.GoboScale = EditorGUILayout.Slider(new GUIContent("大きさ", "投影する模様の大きさ"), s.GoboScale, 0.3f, 3.0f);
                    s.GoboSoftness = EditorGUILayout.Slider(new GUIContent("ぼけ", "模様の縁のやわらかさ"), s.GoboSoftness, 0f, 1f);
                    s.GoboRotation = EditorGUILayout.Slider(new GUIContent("回転", "模様を傾ける角度(度)"), s.GoboRotation, -180f, 180f);
                    s.GoboDirMode = EditorGUILayout.Popup(new GUIContent("向き",
                        "ライトに合わせる:メイン光の向きに沿って斜めに投影\nカメラ正面から:カメラ正面から真っ直ぐ投影"),
                        s.GoboDirMode, StudioSettings.GoboDirModeLabels);
                    var go = s.GoboOffset;
                    go.x = EditorGUILayout.Slider(new GUIContent("左右ずらし", "模様の位置を左右に微調整"), go.x, -1f, 1f);
                    go.y = EditorGUILayout.Slider(new GUIContent("上下ずらし", "模様の位置を上下に微調整"), go.y, -1f, 1f);
                    s.GoboOffset = go;
                }
            }
        }

        // ---- 影 ------------------------------------------------------------------

        void DrawShadowTab()
        {
            var s = _settings;
            DrawBodyShadowSection();

            EditorGUILayout.Space(8f);
            SideHeader("床の影");
            s.FloorShadow = EditorGUILayout.ToggleLeft(new GUIContent("床に影を落とす",
                "足元に見えない床を置き、影だけを写します\n単色(ホリゾント含む)・グラデ・画像・Skybox・透過・ワールドのどの背景でも使えます。透過では影の部分だけが半透明で残ります"),
                s.FloorShadow, EditorStyles.boldLabel);
            if (s.FloorShadow && !_studio.Floor.Available)
                EditorGUILayout.HelpBox("影のシェーダーが見つからないか、この環境では使えません。床の影は出ません。", MessageType.Warning);

            int shadowPreset = PresetButtons(StudioSettings.ShadowPresets.Select(p => p.name).ToArray());
            if (shadowPreset >= 0) { _pendingSettingsUndoLabel = "影「" + StudioSettings.ShadowPresets[shadowPreset].name + "」"; s.ApplyShadowPreset(shadowPreset); }

            using (new EditorGUI.DisabledScope(!s.FloorShadow))
            {
                EditorGUILayout.Space(2f);
                using (new EditorGUILayout.HorizontalScope())
                {
                    s.ShadowStrength = EditorGUILayout.Slider(new GUIContent("影の濃さ", "床に落ちる影の濃さ。0 で影なし(接地影だけ)"), s.ShadowStrength, 0f, 1f);
                    s.ShadowColor = EditorGUILayout.ColorField(new GUIContent("", "影の色"), s.ShadowColor, true, false, false, GUILayout.Width(50f));
                }
                s.ShadowSoftness = EditorGUILayout.Slider(new GUIContent("ぼけ", "影のぼけ。足元はくっきりのまま、体から離れた所ほどやわらかくなります"),
                    s.ShadowSoftness, 0f, 1f);

                s.ShadowDirMode = EditorGUILayout.Popup(new GUIContent("影の向き",
                    "ライトに合わせる:メインの光(シーンのライトなら、いちばん明るい平行光源)の向き\n自分で決める:ライトと別に、影の向きと長さを決める"),
                    s.ShadowDirMode, StudioSettings.ShadowDirModeLabels);
                if (s.ShadowDirMode == 1)
                {
                    using (new EditorGUI.IndentLevelScope())
                    {
                        s.ShadowSide = EditorGUILayout.Slider(new GUIContent("光の向き(左右)", "影を作る光の向き(度。カメラから見た角度)。+ 右から(影は左へ)/ - 左から(影は右へ)"),
                            s.ShadowSide, -180f, 180f);
                        s.ShadowHeight = EditorGUILayout.Slider(new GUIContent("光の高さ", "影を作る光の高さ(度)。低いほど影が長く伸びる"), s.ShadowHeight, 15f, 90f);
                    }
                }

                EditorGUILayout.Space(4f);
                GUILayout.Label("接地影", EditorStyles.boldLabel);
                s.ContactStrength = EditorGUILayout.Slider(new GUIContent("濃さ", "足の裏や座ったときのお尻など、床に近い所の下にできる濃い影。0 でなし"),
                    s.ContactStrength, 0f, 1f);
                using (new EditorGUI.DisabledScope(s.ContactStrength <= 0f))
                {
                    s.ContactSpread = EditorGUILayout.Slider(new GUIContent("広がり", "接地影が周りへ広がる幅(m)"), s.ContactSpread, 0.005f, 0.3f);
                    s.ContactHeight = EditorGUILayout.Slider(new GUIContent("届く高さ", "床からこの高さ(m)までの所に接地影ができる"), s.ContactHeight, 0.01f, 0.3f);
                }

                EditorGUILayout.Space(4f);
                GUILayout.Label("床", EditorStyles.boldLabel);
                s.FloorHeightMode = EditorGUILayout.Popup(new GUIContent("床の高さ",
                    "自動:アバターの足元。座る・寝るポーズで体が足元より下に出たら、体のいちばん低い所に合わせる\n手動:足元からの高さを自分で決める"),
                    s.FloorHeightMode, StudioSettings.FloorHeightModeLabels);
                if (s.FloorHeightMode == 1)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        s.FloorHeight = EditorGUILayout.Slider(new GUIContent("足元から", "アバターの足元からの床の高さ(m)。- で下げる"), s.FloorHeight, -1f, 1f);
                        if (GUILayout.Button(new GUIContent("自動の高さ", "自動で決めた高さを入れる(そこから微調整できます)"), EditorStyles.miniButton, GUILayout.Width(64f))
                            && _studio.Exists)
                            s.FloorHeight = _studio.Floor.FloorY - _studio.AvatarGround.position.y;
                    }
                }
            }
        }

        /// <summary>
        /// カメラプリセットの保存先。プロジェクト全体の検索(FindAssets)は重いので、毎回の描画では探さず、
        /// アセットが変わったとき(OnProjectChanged)だけ探し直す
        /// </summary>
        CameraPresetStore PresetStore()
        {
            if (!_presetStoreSearched || (_presetStore == null && !ReferenceEquals(_presetStore, null)))
            {
                _presetStore = CameraPresetStore.Find();
                _presetStoreSearched = true;
            }
            return _presetStore;
        }

        // ---- 背景:単色(壁と床のスイッチつき) -----------------------------------------

        void DrawSolidBackground(StudioSettings s)
        {
            bool wall = s.Background == BackgroundMode.StudioWall;
            var color = wall ? s.StudioWallColor : s.BackgroundColor;
            var picked = EditorGUILayout.ColorField(new GUIContent("色", wall ? "壁と床の基本色" : "背景の色"), color, true, false, false);
            if (picked != color) { s.BackgroundColor = picked; s.StudioWallColor = picked; }

            bool nextWall = EditorGUILayout.ToggleLeft(new GUIContent("壁と床を出す(ホリゾント)",
                "撮影スタジオのような、床から壁へ曲面でつながる背景を置きます\nアバターの影やゴボの光が壁と床に落ちます"), wall);
            if (nextWall != wall)
            {
                // 色はそのまま引き継ぐ
                if (nextWall) s.StudioWallColor = s.BackgroundColor; else s.BackgroundColor = s.StudioWallColor;
                s.Background = nextWall ? BackgroundMode.StudioWall : BackgroundMode.SolidColor;
                wall = nextWall;
            }
            if (!wall) return;

            using (new EditorGUI.IndentLevelScope())
            {
                if (!_studio.Cyclorama.Available)
                    EditorGUILayout.HelpBox("スタジオ壁のシェーダーが見つからないか、この環境では使えません。", MessageType.Warning);
                int wp = PresetButtonsWithTips(StudioSettings.StudioWallPresets.Select(p => p.name).ToArray(), StudioSettings.StudioWallPresetTips);
                if (wp >= 0)
                {
                    _pendingSettingsUndoLabel = "スタジオ壁「" + StudioSettings.StudioWallPresets[wp].name + "」";
                    s.ApplyStudioWallPreset(wp);
                    s.BackgroundColor = s.StudioWallColor;
                }
                s.StudioWallDistance = EditorGUILayout.Slider(new GUIContent("壁までの距離", "アバターから後ろの壁までの距離(m)。近いほど壁に影やゴボがくっきり落ちます"), s.StudioWallDistance, 0.8f, 8.0f);
                s.StudioWallTexStrength = EditorGUILayout.Slider(new GUIContent("質感の強さ", "モルタル・漆喰・暗幕などの壁面テクスチャの濃さ"), s.StudioWallTexStrength, 0f, 1f);
                int followIdx = s.StudioWallFollowCamera ? 0 : 1;
                int nextFollow = GUILayout.Toolbar(followIdx, new[]
                {
                    new GUIContent(StudioSettings.StudioWallFollowLabels[0], "カメラを回してもスタジオ壁が常にカメラの奥に正対します"),
                    new GUIContent(StudioSettings.StudioWallFollowLabels[1], "スタジオ壁をアバターの後ろに固定し、カメラだけ回り込めます"),
                }, EditorStyles.miniButton);
                s.StudioWallFollowCamera = nextFollow == 0;
            }
        }

        // ---- 背景:ワールド ----------------------------------------------------------

        void DrawWorldBackground(StudioSettings s)
        {
            var world = _studio.World;
            var path = string.IsNullOrEmpty(s.WorldSceneGuid) ? null : AssetDatabase.GUIDToAssetPath(s.WorldSceneGuid);
            var scene = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<SceneAsset>(path);
            var picked = (SceneAsset)EditorGUILayout.ObjectField(new GUIContent("ワールド", "背景にするワールドのシーン(.unity)\nHierarchy には開かず、撮影用に読み込みます"), scene, typeof(SceneAsset), false);
            if (picked != scene) SetWorldScene(s, picked);

            if (picked == null)
            {
                EditorGUILayout.HelpBox("ワールドのシーン(.unity)を上の欄かプレビューへドラッグ&ドロップしてください。\n" +
                                        "今開いているシーンや Hierarchy は変わりません。", MessageType.Info);
                DrawWorldScriptNote();
                return;
            }
            if (!string.IsNullOrEmpty(world.Error)) EditorGUILayout.HelpBox(world.Error, MessageType.Warning);
            else if (!string.IsNullOrEmpty(world.Notice)) EditorGUILayout.HelpBox(world.Notice, MessageType.Info);
            if (world.Loaded)
                EditorGUILayout.LabelField($"ライトマップ {world.LightmapCount} 枚" + (s.WorldHideExtras && world.HiddenCount > 0 ? $" / 非表示 {world.HiddenCount} 個" : ""),
                    EditorStyles.miniLabel);

            SideHeader("立ち位置");
            var b = world.LocalBounds();
            float range = Mathf.Max(10f, Mathf.Ceil(Mathf.Max(b.extents.x + Mathf.Abs(b.center.x), b.extents.z + Mathf.Abs(b.center.z)) + 5f));
            var st = s.WorldStand;
            st.x = EditorGUILayout.Slider(new GUIContent("左右", "ワールドの中で、アバターが立つ場所(ワールドの X。m)"), st.x, -range, range);
            st.z = EditorGUILayout.Slider(new GUIContent("前後", "ワールドの中で、アバターが立つ場所(ワールドの Z。m)"), st.z, -range, range);
            st.y = EditorGUILayout.Slider(new GUIContent("高さ", "アバターの足元の高さ(ワールドの Y。m)。「床に合わせる」で自動で合わせられます"), st.y,
                Mathf.Min(-5f, b.min.y - 2f), Mathf.Max(20f, b.max.y + 2f));
            s.WorldStand = st;
            s.WorldYaw = EditorGUILayout.Slider(new GUIContent("向き", "ワールドの中で、アバターが向く向き(度)"), s.WorldYaw, -180f, 180f);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!world.Loaded))
                {
                    if (GUILayout.Button(new GUIContent("床に合わせる", "立ち位置の真下の床に、アバターの足元を合わせます"), EditorStyles.miniButton))
                    {
                        var y = world.FloorBelow(s.WorldStand);
                        if (y.HasValue) { var p = s.WorldStand; p.y = y.Value; s.WorldStand = p; }
                        else ShowNotification(new GUIContent("立ち位置の下に床が見つかりませんでした"), 1.5);
                    }
                }
                if (GUILayout.Button(new GUIContent("原点に戻す", "立ち位置と向きを、ワールドの原点(0, 0, 0)に戻します"), EditorStyles.miniButton))
                {
                    s.WorldStand = Vector3.zero;
                    s.WorldYaw = 0f;
                }
            }

            SideHeader("光と表示");
            s.WorldAmbient = EditorGUILayout.Slider(new GUIContent("ワールド環境光",
                "アバターのまわりのワールドの色を、アバターの環境光(SH)として当てます。0 で当てない\n" +
                "(ライトタブの「シーンのライト」では、ワールドのライトでアバターを照らします)"), s.WorldAmbient, 0f, 2f);
            s.WorldHideExtras = EditorGUILayout.ToggleLeft(new GUIContent("操作パネルや表示できない物を隠す",
                "ワールドに付いている操作パネル(UI)や、シェーダーが無くてピンクに写る物を隠します"), s.WorldHideExtras);
            if (GUILayout.Button(new GUIContent("ワールドを読み込み直す", "ワールドのシーンを作り直したとき・表示がおかしいときに"), EditorStyles.miniButton))
            {
                world.Reload();
                RefreshPreview();
            }
            DrawWorldScriptNote();
        }

        static void DrawWorldScriptNote()
        {
            EditorGUILayout.LabelField("VRChat ワールド用のスクリプト(Udon など)が入ったパッケージは、アバター用のプロジェクトでエラーになることがあります。" +
                                       "取り込むときにスクリプト(.cs)を外してください。", EditorStyles.wordWrappedMiniLabel);
        }

        /// <summary>背景をワールドにする(Undo つき)。scene が null ならワールドを外す</summary>
        void SetWorldScene(StudioSettings s, SceneAsset scene)
        {
            string guid = StudioSettings.GuidOf(scene);
            if (guid != s.WorldSceneGuid) { s.WorldStand = Vector3.zero; s.WorldYaw = 0f; }
            s.WorldSceneGuid = guid;
            if (scene != null) s.Background = BackgroundMode.World;
        }

        // ---- 背景 ----------------------------------------------------------------

        void DrawBackgroundTab()
        {
            var s = _settings;
            int cur = BackgroundButtonIndex(s.Background);
            int next = GUILayout.SelectionGrid(cur, BackgroundLabels, 3, EditorStyles.miniButton);
            if (next != cur) s.Background = BackgroundOrder[next];
            EditorGUILayout.Space(4f);

            switch (s.Background)
            {
                case BackgroundMode.SolidColor:
                case BackgroundMode.StudioWall:
                    DrawSolidBackground(s);
                    break;

                case BackgroundMode.World:
                    DrawWorldBackground(s);
                    break;

                case BackgroundMode.Image:
                {
                    var tex = s.LoadBackgroundTexture();
                    Texture2D picked;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        picked = (Texture2D)EditorGUILayout.ObjectField("画像", tex, typeof(Texture2D), false);
                        if (GUILayout.Button(new GUIContent("選ぶ…", "パソコンの画像を選ぶ(プロジェクトにコピーして使う)"), EditorStyles.miniButton, GUILayout.Width(48f)))
                            NextUpdate.Run(PickBackgroundImage);
                    }
                    if (picked != tex) s.BackgroundTextureGuid = StudioSettings.GuidOf(picked);
                    if (picked == null)
                        EditorGUILayout.HelpBox("画像をプレビューへドラッグ&ドロップしてください(Project からでも、エクスプローラーからでも OK)。アバターの後ろに 1 枚の板を置いて表示します。", MessageType.Info);
                    s.ImagePlacement = GUILayout.Toolbar(s.ImagePlacement, StudioSettings.ImagePlacementLabels);
                    if (s.ImagePlacement == 0)
                    {
                        s.ImageDistance = EditorGUILayout.Slider(new GUIContent("距離", "アバターから板までの距離(m)"), s.ImageDistance, 0.1f, 20f);
                        s.ImageSize = EditorGUILayout.Slider(new GUIContent("大きさ", "1 = 画面をちょうど覆う大きさ"), s.ImageSize, 0.2f, 5f);
                        s.ImageOffsetX = EditorGUILayout.Slider(new GUIContent("左右位置", "画面の左右方向にずらす量(m)"), s.ImageOffsetX, -5f, 5f);
                        s.ImageOffsetY = EditorGUILayout.Slider(new GUIContent("上下位置", "画面の上下方向にずらす量(m)"), s.ImageOffsetY, -5f, 5f);
                        s.ImageRoll = EditorGUILayout.Slider(new GUIContent("回転", "画像を回す(度)。地平線の傾き合わせに"), s.ImageRoll, -180f, 180f);
                    }
                    else
                    {
                        if (GUILayout.Button(new GUIContent("今のカメラの正面に置く", "カメラに正対させて置き直す(距離は「前後」から)")))
                        {
                            float dist = Mathf.Max(0.5f, -s.ImageWorldOffset.z);
                            _studio.FaceBackdropToCamera(s, _orbit.Pivot, dist);
                        }
                        var o = s.ImageWorldOffset;
                        o.x = EditorGUILayout.Slider(new GUIContent("左右", "アバターから見て右(+)・左(-)へ(m)"), o.x, -20f, 20f);
                        o.y = EditorGUILayout.Slider(new GUIContent("高さ", "板の中心の高さ(アバターの足元から。m)"), o.y, -10f, 30f);
                        o.z = EditorGUILayout.Slider(new GUIContent("前後", "アバターの前(+)・後ろ(-)へ(m)"), o.z, -50f, 20f);
                        s.ImageWorldOffset = o;
                        s.ImageWorldYaw = EditorGUILayout.Slider(new GUIContent("向き", "板を縦の軸で回す(度)。0 でアバターの正面向き"), s.ImageWorldYaw, -180f, 180f);
                        s.ImageWorldPitch = EditorGUILayout.Slider(new GUIContent("傾き", "板を前後に倒す(度)。90 で床のように寝かせる"), s.ImageWorldPitch, -90f, 90f);
                        s.ImageWorldRoll = EditorGUILayout.Slider(new GUIContent("回転", "板を面の中で回す(度)。地平線の傾き合わせに"), s.ImageWorldRoll, -180f, 180f);
                        s.ImageWorldHeight = EditorGUILayout.Slider(new GUIContent("大きさ", "板の高さ(m)。幅は画像の縦横比から"), s.ImageWorldHeight, 0.1f, 50f);
                    }
                    s.BackgroundColor = EditorGUILayout.ColorField(new GUIContent("余白の色", "板が画面を覆いきらないときに見える色"), s.BackgroundColor, true, false, false);
                    break;
                }

                case BackgroundMode.Skybox:
                {
                    var mat = s.LoadSkybox();
                    var picked = (Material)EditorGUILayout.ObjectField("Skybox マテリアル", mat, typeof(Material), false);
                    if (picked != mat) s.SkyboxGuid = StudioSettings.GuidOf(picked);
                    if (picked == null)
                        EditorGUILayout.HelpBox("未指定のときは、シーンの Lighting 設定の Skybox を使います(シーンの設定は変えません)。", MessageType.Info);
                    else if (picked.shader != null && !picked.shader.name.StartsWith("Skybox/"))
                        EditorGUILayout.HelpBox("Skybox 用のシェーダー(Skybox/…)ではないマテリアルです。正しく表示されない場合があります。", MessageType.Warning);
                    break;
                }

                case BackgroundMode.Transparent:
                    EditorGUILayout.HelpBox("背景を透明にして PNG を保存します。プレビューの市松模様の部分が透明になります。\n" +
                                            "半透明のマテリアルやシェーダーによっては、透明度が想定どおりに出ないことがあります。", MessageType.Info);
                    SideHeader("透過 PNG に含める要素");
                    s.FloorShadow = EditorGUILayout.Toggle(new GUIContent("床の影", "足元の影を半透明で透過 PNG に残す"), s.FloorShadow);
                    if (s.ReflectionOn)
                        s.ReflectionTransparent = EditorGUILayout.Popup(new GUIContent("反射床(透過)", "残す:足元の鏡像を半透明で PNG に残す\n残さない:透過時は反射床を出さない"),
                            s.ReflectionTransparent, StudioSettings.ReflectionTransparentLabels);
                    if (s.HasParticles || s.HasLightFx || s.HasFog || s.HasForeground)
                        s.FxTransparent = EditorGUILayout.Popup(new GUIContent("演出(透過)", "残す:粒・光・霧・前景ボケを半透明で PNG に残す\n残さない:アバターと影だけにする"),
                            s.FxTransparent, StudioSettings.FxTransparentLabels);
                    break;

                case BackgroundMode.Gradient:
                {
                    int gp = PresetButtons(StudioSettings.GradientPresets.Select(p => p.name).ToArray());
                    if (gp >= 0) { _pendingSettingsUndoLabel = "グラデ「" + StudioSettings.GradientPresets[gp].name + "」"; s.ApplyGradientPreset(gp); }
                    s.GradTop = EditorGUILayout.ColorField(new GUIContent("上の色", "画面の上の色"), s.GradTop, true, false, false);
                    s.GradBottom = EditorGUILayout.ColorField(new GUIContent("下の色", "画面の下の色"), s.GradBottom, true, false, false);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        s.GradGlow = EditorGUILayout.Slider(new GUIContent("光だまり", "画面の中央やや上の、やわらかい明るい円。0 でなし"), s.GradGlow, 0f, 1f);
                        s.GradGlowColor = EditorGUILayout.ColorField(new GUIContent("", "光だまりの色"), s.GradGlowColor, true, false, false, GUILayout.Width(50f));
                    }
                    break;
                }
            }

            if (s.Background != BackgroundMode.Transparent && s.Background != BackgroundMode.World)
            {
                EditorGUILayout.Space(4f);
                bool canMatch = (s.Background != BackgroundMode.Image || s.LoadBackgroundTexture() != null) && s.Background != BackgroundMode.World;
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(!canMatch))
                    {
                        if (GUILayout.Button(new GUIContent("背景の色にライトを馴染ませる",
                            "現在の背景の上・中・下の色を解析し、環境光・メイン光・リム・影色を自動で馴染ませます")))
                        {
                            var sampled = BackgroundColorMatcher.SampleBackground(s, _studio.Camera, _studio.SceneSkybox);
                            if (sampled.Valid)
                            {
                                RecordSettingsUndoAction("背景の色にライトを馴染ませる", () =>
                                {
                                    if (!_beforeBgMatch.Valid) _beforeBgMatch = BackgroundColorMatcher.LightSnapshot.Capture(s);
                                    BackgroundColorMatcher.ApplyToSettings(s, sampled);
                                }, markMoodModified: true);
                                SaveSettings();
                                RefreshPreview();
                                ShowNotification(new GUIContent("背景の色にライトを馴染ませました"), 1.2);
                            }
                            else
                                ShowNotification(new GUIContent("背景の色を取得できませんでした"), 1.5);
                        }
                    }
                    if (_beforeBgMatch.Valid && GUILayout.Button(new GUIContent("戻す", "馴染ませる前のライト色に戻す"), EditorStyles.miniButton, GUILayout.Width(44f)))
                    {
                        RecordSettingsUndoAction("ライトの色を元に戻す", () =>
                        {
                            _beforeBgMatch.Restore(s);
                            _beforeBgMatch = default;
                        });
                        SaveSettings();
                        RefreshPreview();
                        ShowNotification(new GUIContent("ライトを元に戻しました"), 1.0);
                    }
                }
            }

            EditorGUILayout.Space(8f);
            SideHeader("鏡面・水面リフレクション床");
            s.ReflectionOn = EditorGUILayout.ToggleLeft(new GUIContent("足元を鏡面・水面にする",
                "アバターの足元に映り込み床を置きます\nどの背景とも組み合わせられます(ワールドでは、ワールドの床と重なります)"),
                s.ReflectionOn, EditorStyles.boldLabel);
            if (s.ReflectionOn && !_studio.Reflection.Available)
                EditorGUILayout.HelpBox("反射床のシェーダーが見つからないか、この環境では使えません。", MessageType.Warning);
            int rp = PresetButtons(StudioSettings.ReflectionPresets.Select(p => p.name).ToArray());
            if (rp >= 0) { _pendingSettingsUndoLabel = "反射床「" + StudioSettings.ReflectionPresets[rp].name + "」"; s.ApplyReflectionPreset(rp); }

            if (s.ReflectionOn)
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        s.ReflectionStrength = EditorGUILayout.Slider(new GUIContent("映り込み", "鏡像の強さ"), s.ReflectionStrength, 0f, 1f);
                        s.ReflectionColor = EditorGUILayout.ColorField(new GUIContent("", "床の基準色"), s.ReflectionColor, true, false, false, GUILayout.Width(50f));
                    }
                    s.ReflectionRoughness = EditorGUILayout.Slider(new GUIContent("ぼけ", "床面の粗さ。上げるほど映り込みがやわらかくぼけます"), s.ReflectionRoughness, 0f, 1f);
                    s.ReflectionRipple = EditorGUILayout.Slider(new GUIContent("波紋の強さ", "水面のさざ波・揺らぎ(動画ではシームレスにループします)"), s.ReflectionRipple, 0f, 1f);
                    if (s.ReflectionRipple > 0.001f || s.ReflectionStyle == 2)
                        s.ReflectionRippleScale = EditorGUILayout.Slider(new GUIContent("波紋の細かさ", "波紋のきめ細かさ"), s.ReflectionRippleScale, 0.5f, 4.0f);
                    s.ReflectionFade = EditorGUILayout.Slider(new GUIContent("消える距離", "足元から遠くへ溶け込む範囲(m)"), s.ReflectionFade, 0.8f, 12.0f);
                    s.ReflectionBounce = EditorGUILayout.Toggle(new GUIContent("床の照り返し", "床の色を下半身や顎の下へうっすら照り返します"), s.ReflectionBounce);
                    if (s.Background == BackgroundMode.Transparent)
                        s.ReflectionTransparent = EditorGUILayout.Popup(new GUIContent("透過時の反射", "残す:足元の鏡像を半透明で PNG に残す\n残さない:透過時は反射床を出さない"),
                            s.ReflectionTransparent, StudioSettings.ReflectionTransparentLabels);
                }
            }

            EditorGUILayout.Space(8f);

            // v0.2 までのバージョンがシーンに作った撮影用オブジェクト。今のバージョンは使わない
            if (StudioSceneManager.LegacyExists())
            {
                EditorGUILayout.Space(4f);
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField("シーンに以前のバージョンの撮影用オブジェクト(_PhotoStudio)が残っています。今は使っていません。",
                        EditorStyles.wordWrappedMiniLabel);
                    if (GUILayout.Button(new GUIContent("削除", "シーン直下の _PhotoStudio を削除(Undo 可)"), GUILayout.Width(60f)))
                    {
                        if (EditorUtility.DisplayDialog("以前の撮影用オブジェクトの削除",
                                "シーン直下の _PhotoStudio(以前のバージョンの撮影カメラ・背景の板)を削除します。\nアバターには影響しません。Undo で元に戻せます。",
                                "削除", "やめる"))
                        {
                            int n = StudioSceneManager.DeleteLegacy();
                            ShowNotification(new GUIContent(n > 0 ? "削除しました" : "削除するものはありませんでした"), 1.5);
                        }
                    }
                }
            }
        }

        // ---- 効果 ----------------------------------------------------------------

        void DrawEffectsTab()
        {
            var s = _settings;
            int effectPreset = PresetButtons(StudioSettings.EffectPresets.Select(p => p.name).ToArray());
            if (effectPreset >= 0) { _pendingSettingsUndoLabel = "効果「" + StudioSettings.EffectPresets[effectPreset].name + "」"; s.ApplyEffectPreset(effectPreset); }
            if (!_studio.Effects.Available)
                EditorGUILayout.HelpBox("効果のシェーダーが見つからないか、この環境では使えません。効果はかかりません。", MessageType.Warning);

            EditorGUILayout.Space(2f);
            s.DofOn = EditorGUILayout.ToggleLeft(new GUIContent("被写界深度(背景・手前をぼかす)",
                "被写界深度\nオン:ピントの合う所だけくっきり、前後をぼかす\nオフ:全体がくっきり"), s.DofOn, EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(!s.DofOn))
            {
                s.DofFocus = EditorGUILayout.Popup(new GUIContent("ピント", "顔に合わせる:顔(両目の間)にピントを合わせ続ける\n距離で決める:カメラからの距離で決める"),
                    s.DofFocus, StudioSettings.DofFocusLabels);
                if (s.DofFocus == 1)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        s.DofDistance = EditorGUILayout.Slider(new GUIContent("ピントの距離", "カメラからの距離(m)"), s.DofDistance, 0.1f, 20f);
                        if (GUILayout.Button(new GUIContent("注視点", "今のカメラの注視点までの距離にする"), EditorStyles.miniButton, GUILayout.Width(48f)))
                            s.DofDistance = _orbit.Distance;
                    }
                }
                s.DofRange = EditorGUILayout.Slider(new GUIContent("ピントの合う幅", "ピントの前後、くっきりのままの幅(m)"), s.DofRange, 0f, 3f);
                s.DofStrength = EditorGUILayout.Slider(new GUIContent("ぼかしの強さ", "いちばんぼけた所のぼけの大きさ"), s.DofStrength, 0f, 1f);
            }

            EditorGUILayout.Space(4f);
            GUILayout.Label("色", EditorStyles.boldLabel);
            s.Exposure = EditorGUILayout.Slider(new GUIContent("明るさ", "全体の明るさ(EV)。+1 で 2 倍"), s.Exposure, -2f, 2f);
            s.Contrast = EditorGUILayout.Slider(new GUIContent("コントラスト", "明暗の差。+ でくっきり、- でやわらか"), s.Contrast, -1f, 1f);
            s.Saturation = EditorGUILayout.Slider(new GUIContent("彩度", "色の鮮やかさ。-1 で白黒"), s.Saturation, -1f, 1f);
            s.Temperature = EditorGUILayout.Slider(new GUIContent("色温度", "- で青く(涼しく)、+ で黄色く(暖かく)"), s.Temperature, -1f, 1f);
            s.Tint = EditorGUILayout.Slider(new GUIContent("色かぶり", "- でマゼンタ寄り、+ で緑寄り"), s.Tint, -1f, 1f);

            EditorGUILayout.Space(4f);
            GUILayout.Label("光", EditorStyles.boldLabel);
            s.BloomIntensity = EditorGUILayout.Slider(new GUIContent("ブルーム", "明るい所の光のにじみ。0 でなし"), s.BloomIntensity, 0f, 2f);
            using (new EditorGUI.DisabledScope(s.BloomIntensity <= 0f))
                s.BloomThreshold = EditorGUILayout.Slider(new GUIContent("にじむ明るさ", "これより明るい所がにじむ。下げるとにじむ所が増える"), s.BloomThreshold, 0f, 1.5f);
            s.BlackMist = EditorGUILayout.Slider(new GUIContent("ブラックミスト", "映画レンズフィルタのようにハイライトを広く柔らかく滲ませ、暗部をわずかに持ち上げます。0 でなし"), s.BlackMist, 0f, 1f);
            s.Vignette = EditorGUILayout.Slider(new GUIContent("周辺減光", "画面の四隅を暗くする"), s.Vignette, 0f, 1f);

            EditorGUILayout.Space(4f);
            GUILayout.Label("トーンカーブ", EditorStyles.boldLabel);
            s.ToneShadows = EditorGUILayout.Slider(new GUIContent("暗部", "暗い所の明るさ。- で影を深く沈める、+ で持ち上げる"), s.ToneShadows, -1f, 1f);
            s.ToneHighlights = EditorGUILayout.Slider(new GUIContent("明部", "明るい所の明るさ。+ で光の当たる所を明るく、- で抑える"), s.ToneHighlights, -1f, 1f);
            s.ToneBlack = EditorGUILayout.Slider(new GUIContent("黒の締まり", "この明るさより暗い所を真っ黒にする。上げると影が締まる"), s.ToneBlack, 0f, 0.3f);

            EditorGUILayout.Space(6f);
            SideHeader("前景ボケフレーム");
            s.ForegroundKind = EditorGUILayout.Popup(new GUIContent("フレーム",
                "レンズ手前に花枝・草葉・レース・窓枠・雨粒のボケを重ねて奥行きを出します(中央の顔は開きます)"),
                s.ForegroundKind, ForegroundFrames.Labels);
            if (s.ForegroundKind > ForegroundFrames.None)
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        s.ForegroundStrength = EditorGUILayout.Slider(new GUIContent("濃さ", "前景フレームの濃さ"), s.ForegroundStrength, 0f, 1f);
                        s.ForegroundColor = EditorGUILayout.ColorField(new GUIContent("", "前景フレームの色味"), s.ForegroundColor, true, false, false, GUILayout.Width(50f));
                    }
                    s.ForegroundBlur = EditorGUILayout.Slider(new GUIContent("ぼけ", "手前のぼけの強さ"), s.ForegroundBlur, 0f, 1f);
                    s.ForegroundScale = EditorGUILayout.Slider(new GUIContent("中央の開き", "大きいほどフレームが画面端へ広がり、中央が広く開きます"), s.ForegroundScale, 0.6f, 1.5f);
                    var fo = s.ForegroundOffset;
                    fo.x = EditorGUILayout.Slider(new GUIContent("左右位置", "前景フレームを画面の左右にずらす"), fo.x, -0.5f, 0.5f);
                    fo.y = EditorGUILayout.Slider(new GUIContent("上下位置", "前景フレームを画面の上下にずらす"), fo.y, -0.5f, 0.5f);
                    s.ForegroundOffset = fo;
                    if (s.ForegroundOffset.sqrMagnitude > 1e-6f && GUILayout.Button(new GUIContent("前景位置を戻す", "左右・上下のずらしを 0 に戻す"), EditorStyles.miniButton))
                        s.ForegroundOffset = Vector2.zero;
                }
            }
        }

        // ---- 書き出し ------------------------------------------------------------

        void DrawExportTab()
        {
            var s = _settings;

            // ワンクリックで画面の向き・形を選ぶ(横画面・縦画面・正方形)
            GUILayout.Label("撮影サイズ", EditorStyles.miniLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                bool isLand = s.Width > s.Height;
                bool isPort = s.Height > s.Width;
                bool isSq = s.Width == s.Height;
                if (GUILayout.Toggle(isLand, new GUIContent("横画面", "横長 16:9 (1920 × 1080)"), EditorStyles.miniButtonLeft) && !isLand)
                { s.Width = 1920; s.Height = 1080; }
                if (GUILayout.Toggle(isPort, new GUIContent("縦画面", "縦長 9:16 (1080 × 1920)"), EditorStyles.miniButtonMid) && !isPort)
                { s.Width = 1080; s.Height = 1920; }
                if (GUILayout.Toggle(isSq, new GUIContent("正方形", "正方形 1:1 (2048 × 2048)"), EditorStyles.miniButtonRight) && !isSq)
                { s.Width = 2048; s.Height = 2048; }
            }
            EditorGUILayout.Space(2f);

            var presets = StudioSettings.ResolutionPresets;
            int current = System.Array.FindIndex(presets, p => p.x == s.Width && p.y == s.Height);
            var labels = StudioSettings.ResolutionPresetLabels.Append("カスタム").ToArray();

            using (new EditorGUILayout.HorizontalScope())
            {
                int picked = EditorGUILayout.Popup("解像度", current >= 0 ? current : labels.Length - 1, labels);
                if (picked >= 0 && picked < presets.Length && picked != current)
                {
                    s.Width = presets[picked].x;
                    s.Height = presets[picked].y;
                }
                if (GUILayout.Button(new GUIContent("縦横入替", "幅と高さを入れ替える"), EditorStyles.miniButton, GUILayout.Width(64f)))
                    (s.Width, s.Height) = (s.Height, s.Width);
            }
            s.Width = Mathf.Clamp(EditorGUILayout.IntField("幅", s.Width), 16, 16384);
            s.Height = Mathf.Clamp(EditorGUILayout.IntField("高さ", s.Height), 16, 16384);

            int ssIndex = System.Array.IndexOf(StudioSettings.SuperSamplingOptions, s.SuperSampling);
            float prevLw = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 132f;
            ssIndex = EditorGUILayout.Popup(new GUIContent("スーパーサンプリング", "大きく描いて縮小し、輪郭のギザギザを減らす"),
                Mathf.Max(0, ssIndex), SuperSamplingLabels);
            EditorGUIUtility.labelWidth = prevLw;
            s.SuperSampling = StudioSettings.SuperSamplingOptions[ssIndex];

            string err = ScreenshotCapturer.Validate(s.Width, s.Height, s.SuperSampling);
            long bytes = ScreenshotCapturer.EstimateBytes(s.Width, s.Height, s.SuperSampling);
            if (err != null) EditorGUILayout.HelpBox(err, MessageType.Error);
            else if (bytes > ScreenshotCapturer.WarnBytes)
                EditorGUILayout.HelpBox($"メモリ使用量の目安: {ScreenshotCapturer.FormatBytes(bytes)}。大きすぎるとエディタが不安定になることがあります。", MessageType.Warning);
            else
                EditorGUILayout.LabelField($"内部の描画サイズ: {s.Width * s.SuperSampling} × {s.Height * s.SuperSampling}(メモリ目安 {ScreenshotCapturer.FormatBytes(bytes)})", EditorStyles.wordWrappedMiniLabel);

            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField(new GUIContent("保存先"), new GUIContent(s.ResolvedOutputFolder, s.ResolvedOutputFolder), EditorStyles.miniLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("変更…", EditorStyles.miniButtonLeft, GUILayout.Width(52f)))
                {
                    string picked = EditorUtility.OpenFolderPanel("保存先フォルダ", s.ResolvedOutputFolder, "");
                    if (!string.IsNullOrEmpty(picked)) s.OutputFolder = picked;
                }
                if (GUILayout.Button("既定に戻す", EditorStyles.miniButtonMid, GUILayout.Width(72f))) s.OutputFolder = "";
                if (GUILayout.Button("開く", EditorStyles.miniButtonRight, GUILayout.Width(40f)))
                {
                    System.IO.Directory.CreateDirectory(s.ResolvedOutputFolder);
                    EditorUtility.RevealInFinder(s.ResolvedOutputFolder + System.IO.Path.DirectorySeparatorChar);
                }
            }
        }
    }
}
