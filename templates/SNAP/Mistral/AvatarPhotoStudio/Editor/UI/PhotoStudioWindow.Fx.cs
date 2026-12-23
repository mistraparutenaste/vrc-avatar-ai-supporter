using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 右の列の「演出」タブ:粒(2 層)と光の演出(光の筋・レンズフレア・光の漏れ・粒子感)。
    /// 粒は撮影用シーンの空間に置くので、被写界深度でぼけ、手前の粒はアバターを隠す
    /// </summary>
    public sealed partial class PhotoStudioWindow
    {
        [SerializeField] bool _fx2Open;

        void DrawFxTab()
        {
            var s = _settings;
            if (!ParticleField.Available)
                EditorGUILayout.HelpBox("粒のシェーダーが見つからないか、この環境では使えません。粒は出ません。", MessageType.Warning);

            DrawFxLayer(s.Fx1, "粒 1", true);
            GUILayout.Space(4f);
            DrawFxLayer(s.Fx2, "粒 2", false);
            if (s.Background == BackgroundMode.Transparent)
                s.FxTransparent = EditorGUILayout.Popup(new GUIContent("透過時の演出", "残す:粒・光の筋などを半透明で PNG に残す\n残さない:アバターと影だけにする"),
                    s.FxTransparent, StudioSettings.FxTransparentLabels);

            EditorGUILayout.Space(8f);
            SideHeader("光の演出");
            if (!_studio.Effects.Available)
                EditorGUILayout.HelpBox("効果のシェーダーが見つからないか、この環境では使えません。光の演出はかかりません。", MessageType.Warning);

            s.LightPosMode = GUILayout.Toolbar(s.LightPosMode, new[]
            {
                new GUIContent("ライトに合わせる", "光の筋・フレアの光源を、ライトの向きから決める\n(このツールのライトなら後ろからの光、シーンのライトならいちばん明るい平行光源)"),
                new GUIContent("自分で決める", "光の筋・フレアの光源の位置を、画面の位置で決める"),
            }, EditorStyles.miniButton);
            if (s.LightPosMode == 1)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("左上", EditorStyles.miniButtonLeft)) s.LightPos = new Vector2(0.12f, 0.95f);
                    if (GUILayout.Button("上", EditorStyles.miniButtonMid)) s.LightPos = new Vector2(0.5f, 1.02f);
                    if (GUILayout.Button("右上", EditorStyles.miniButtonMid)) s.LightPos = new Vector2(0.88f, 0.95f);
                    if (GUILayout.Button("背中", EditorStyles.miniButtonRight)) s.LightPos = new Vector2(0.55f, 0.62f);
                }
                var p = s.LightPos;
                p.x = EditorGUILayout.Slider(new GUIContent("左右", "光源の画面の左右の位置(0 = 左端, 1 = 右端。外も可)"), p.x, -0.5f, 1.5f);
                p.y = EditorGUILayout.Slider(new GUIContent("上下", "光源の画面の上下の位置(0 = 下端, 1 = 上端。外も可)"), p.y, -0.5f, 1.5f);
                s.LightPos = p;
            }

            EditorGUILayout.Space(2f);
            using (new EditorGUILayout.HorizontalScope())
            {
                s.RaysStrength = EditorGUILayout.Slider(new GUIContent("光の筋", "光源から差し込む光の筋(ゴッドレイ)。髪や体のすき間から光が漏れる。0 でなし"), s.RaysStrength, 0f, 2f);
                s.RaysColor = EditorGUILayout.ColorField(new GUIContent("", "光の筋の色"), s.RaysColor, true, false, false, GUILayout.Width(40f));
            }
            using (new EditorGUI.DisabledScope(s.RaysStrength <= 0f))
            using (new EditorGUI.IndentLevelScope())
                s.RaysLength = EditorGUILayout.Slider(new GUIContent("長さ", "光の筋の長さ"), s.RaysLength, 0f, 1f);
            s.FlareStrength = EditorGUILayout.Slider(new GUIContent("レンズフレア", "光源の光の芯と、画面に並ぶ光の輪。光源が被写体に隠れると弱まる。0 でなし"), s.FlareStrength, 0f, 2f);
            using (new EditorGUILayout.HorizontalScope())
            {
                s.LeakStrength = EditorGUILayout.Slider(new GUIContent("光の漏れ", "画面の端から差し込む、色のついたやわらかい光(ライトリーク)。0 でなし"), s.LeakStrength, 0f, 2f);
                s.LeakColor = EditorGUILayout.ColorField(new GUIContent("", "光の漏れの色"), s.LeakColor, true, false, false, GUILayout.Width(40f));
            }
            using (new EditorGUI.DisabledScope(s.LeakStrength <= 0f))
                s.LeakSide = GUILayout.Toolbar(s.LeakSide, StudioSettings.LeakSideLabels, EditorStyles.miniButton);
            s.Grain = EditorGUILayout.Slider(new GUIContent("粒子感", "フィルム写真のような細かいざらつき。0 でなし"), s.Grain, 0f, 1f);

            EditorGUILayout.Space(8f);
            SideHeader("霧・ミスト");
            s.FogMode = GUILayout.Toolbar(s.FogMode, StudioSettings.FogModeLabels, EditorStyles.miniButton);
            using (new EditorGUILayout.HorizontalScope())
            {
                s.FogStrength = EditorGUILayout.Slider(new GUIContent("濃さ", "足元に漂うミストや、奥行きで溶け込む霧の濃さ。0 でなし"), s.FogStrength, 0f, 1f);
                s.FogColor = EditorGUILayout.ColorField(new GUIContent("", "霧の色"), s.FogColor, true, false, false, GUILayout.Width(40f));
            }
            if (s.FogStrength > 0.001f)
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    if (s.FogMode == 0 || s.FogMode == 2)
                    {
                        s.FogHeight = EditorGUILayout.Slider(new GUIContent("ミストの厚み", "足元ミストが立ち昇る厚み(m)"), s.FogHeight, 0.1f, 3.0f);
                        s.FogOffsetY = EditorGUILayout.Slider(new GUIContent("基準高さ(Y)", "足元ミストの基準高さを上下にずらす(m)"), s.FogOffsetY, -1.0f, 2.0f);
                    }
                    if (s.FogMode == 1 || s.FogMode == 2)
                    {
                        s.FogStart = EditorGUILayout.Slider(new GUIContent("開始距離", "深度フォグが始まるカメラからの距離(m)"), s.FogStart, 0.2f, 15.0f);
                        s.FogRange = EditorGUILayout.Slider(new GUIContent("広がり幅", "深度フォグが濃くなる奥行き幅(m)"), s.FogRange, 0.5f, 20.0f);
                    }
                }
            }
        }

        /// <summary>演出タブ下部の固定バー(スクロールせずいつでもパーティクル再生成を押せる)</summary>
        void DrawFxStickyFooter()
        {
            GUILayout.Space(2f);
            using (new EditorGUI.DisabledScope(!_settings.HasParticles))
            {
                if (GUILayout.Button(new GUIContent("パーティクル再生成", "粒 1・粒 2 の配置(種)をまとめて新しく生成し直す")))
                    ReseedFx();
            }
        }

        void DrawFxLayer(FxLayer layer, string title, bool first)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                var curKind = FxKinds.Of(layer.Kind);
                layer.On = EditorGUILayout.ToggleLeft(new GUIContent(title, "この粒を出す\n" + curKind.Name + ": " + curKind.Tooltip), layer.On, EditorStyles.boldLabel, GUILayout.Width(60f));
                EditorGUI.BeginChangeCheck();
                int kind = EditorGUILayout.Popup(layer.Kind, FxKinds.Labels);
                if (EditorGUI.EndChangeCheck())
                {
                    layer.SetKind(kind);
                    layer.On = true;
                }
                if (!first)
                    _fx2Open = GUILayout.Toggle(_fx2Open || layer.On, new GUIContent(_fx2Open || layer.On ? "▾" : "▸", "細かい設定を開く"), EditorStyles.miniButton, GUILayout.Width(22f));
            }
            if (!first && !_fx2Open && !layer.On) return;

            using (new EditorGUI.DisabledScope(!layer.On))
            using (new EditorGUI.IndentLevelScope())
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    layer.Amount = EditorGUILayout.Slider(new GUIContent("量", "粒の数"), layer.Amount, 0f, 1f);
                    GUILayout.Label($"{FxKinds.CountOf(layer)} 個", EditorStyles.miniLabel, GUILayout.Width(40f));
                }
                layer.Size = EditorGUILayout.Slider(new GUIContent("大きさ", "粒の大きさ(種類の標準 = 1)"), layer.Size, 0.2f, 3f);
                using (new EditorGUILayout.HorizontalScope())
                {
                    layer.Variety = EditorGUILayout.Slider(new GUIContent("色のばらつき", "粒ごとの色のばらつき。0 で右の基本の色にそろう"), layer.Variety, 0f, 1f);
                    layer.Color = EditorGUILayout.ColorField(new GUIContent("", "基本の色"), layer.Color, true, false, false, GUILayout.Width(40f));
                }
                layer.Glow = EditorGUILayout.Slider(new GUIContent("明るさ", FxKinds.Of(layer.Kind).Glow ? "光の強さ" : "色の明るさ"), layer.Glow, 0f, 3f);
                layer.Opacity = EditorGUILayout.Slider(new GUIContent("不透明度", "粒全体の不透明度・濃さ(0 = 消す 〜 1 = 標準)"), layer.Opacity, 0f, 1f);
                var regions = new GUIContent[FxRegion.Labels.Length];
                for (int i = 0; i < regions.Length; i++) regions[i] = new GUIContent(FxRegion.Labels[i], FxRegion.Tooltips[i]);
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(15f);
                    layer.Region = GUILayout.Toolbar(layer.Region, regions, EditorStyles.miniButton);
                }
                layer.Spread = EditorGUILayout.Slider(new GUIContent("広がり", "粒を散らす範囲の広さ"), layer.Spread, 0.3f, 3f);
                var off = layer.Offset;
                off.x = EditorGUILayout.Slider(new GUIContent("左右位置", "粒の群れ全体を画面の左右にずらす(m)"), off.x, -2f, 2f);
                off.y = EditorGUILayout.Slider(new GUIContent("上下位置", "粒の群れ全体を上下にずらす(m)"), off.y, -2f, 2f);
                off.z = EditorGUILayout.Slider(new GUIContent("前後位置", "粒の群れ全体をカメラから手前(-)・奥(+)へずらす(m)"), off.z, -2f, 2f);
                layer.Offset = off;
                using (new EditorGUILayout.HorizontalScope())
                {
                    layer.Seed = EditorGUILayout.IntField(new GUIContent("配置", "パーティクル配置の種。同じ数なら同じ配置"), layer.Seed);
                    if (GUILayout.Button(new GUIContent("再生成", "種を 1 つ進めてパーティクルを再生成する"), EditorStyles.miniButton, GUILayout.Width(50f)))
                        layer.Seed++;
                    if (layer.Offset.sqrMagnitude > 1e-6f && GUILayout.Button(new GUIContent("位置戻す", "左右・上下・前後の位置ずらしを 0 に戻す"), EditorStyles.miniButton, GUILayout.Width(54f)))
                        layer.Offset = Vector3.zero;
                }
            }
        }

        /// <summary>粒 1・粒 2 の配置(種)を 1 つ進める</summary>
        void ReseedFx()
        {
            RecordSettingsUndoAction("パーティクル再生成", () =>
            {
                _settings.Fx1.Seed++;
                _settings.Fx2.Seed++;
            });
            SaveSettings();
            RefreshPreview();
            GUI.changed = true;
        }
    }
}
