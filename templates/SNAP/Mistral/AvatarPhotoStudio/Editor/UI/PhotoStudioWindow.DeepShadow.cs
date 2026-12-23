using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 「影」タブの上半分:SNS でよく見る深い影をまとめて作るボタンと、体の影・体の陰(マテリアル)・環境遮蔽の調整
    /// </summary>
    public sealed partial class PhotoStudioWindow
    {
        // 「深い影にする」を押す前の設定(押した後に「元に戻す」で戻すため。Undo とも連動する)
        [SerializeField] string _beforeDeepShadow = "";

        void DrawBodyShadowSection()
        {
            var s = _settings;

            // ---- まとめて ----
            using (new EditorGUILayout.HorizontalScope())
            {
                // 深い影がかかっている間は、もう一度押すと元に戻す(0.10.3 と同じ。右の「元に戻す」と同じ働き)
                bool active = !string.IsNullOrEmpty(_beforeDeepShadow);
                string label = active ? "✓ 深い影(もう一度で戻す)" : "深い影にする";
                if (GUILayout.Button(new GUIContent(label,
                        "陰影の効いた写真にまとめて設定します。もう一度押すと、押す前の見た目に戻ります\n" +
                        "・一灯のライト\n・体にくっきりした影\n・陰の色をほどよく濃く(撮影用の複製のマテリアルだけ)\n" +
                        "・環境遮蔽(重なる所を暗く)\n・締まったトーンと周辺減光\n・床の影"),
                        GUILayout.Height(24f)))
                {
                    if (active)
                    {
                        RestoreBeforeDeepShadow();
                        ShowNotification(new GUIContent("深い影を外しました"), 1.2);
                    }
                    else
                    {
                        ApplyDeepShadow();
                        ShowNotification(new GUIContent("深い影にしました(もう一度押すと戻す)"), 1.2);
                    }
                }
                using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(_beforeDeepShadow)))
                {
                    if (GUILayout.Button(new GUIContent("元に戻す", "「深い影にする」を押す前の見た目の設定(ライト・影・効果など)に戻す"), GUILayout.Width(64f), GUILayout.Height(24f)))
                        RestoreBeforeDeepShadow();
                }
            }

            // ---- 体の影(メインの光が落とす影) ----
            EditorGUILayout.Space(6f);
            SideHeader("体の影");
            bool tool = s.LightingMode == 1;
            if (!tool)
                EditorGUILayout.LabelField("「ライト」タブで「このツールのライト」を選ぶと調整できます(シーンのライトでは、ライトの設定のまま)。",
                    EditorStyles.wordWrappedMiniLabel);
            using (new EditorGUI.DisabledScope(!tool))
            {
                s.Shadows = EditorGUILayout.Toggle(new GUIContent("体に影を落とす", "メインの光で、腕・髪・服などの影を体に落とす"), s.Shadows);
                using (new EditorGUI.DisabledScope(!s.Shadows))
                {
                    s.BodyShadowStrength = EditorGUILayout.Slider(new GUIContent("影の濃さ", "体に落ちる影の濃さ。1 でいちばん濃い"), s.BodyShadowStrength, 0f, 1f);
                    s.BodyShadowEdge = EditorGUILayout.Popup(new GUIContent("影の輪郭", "くっきり:輪郭のはっきりした影\nやわらか:輪郭のぼけた影"),
                        s.BodyShadowEdge, StudioSettings.BodyShadowEdgeLabels);
                }
            }

            // ---- 体の陰(マテリアルの影色) ----
            EditorGUILayout.Space(6f);
            SideHeader("体の陰(マテリアル)");
            s.ToonShadeDarken = EditorGUILayout.Slider(new GUIContent("陰を濃く",
                "光の当たらない側の色(lilToon・UTS の影色)を暗くする。0 でマテリアルのまま\n色味はそのままで暗くします"), s.ToonShadeDarken, 0f, 1f);
            s.ToonShadeSharp = EditorGUILayout.Slider(new GUIContent("境目をくっきり",
                "光と陰の境目のぼけを小さくする。0 でマテリアルのまま"), s.ToonShadeSharp, 0f, 1f);
            var shade = _studio.Shade;
            if (_studio.Exists && shade.Total > 0)
                EditorGUILayout.LabelField($"対応マテリアル: {shade.Supported} / {shade.Total}", EditorStyles.miniLabel);

            // ---- 環境遮蔽 ----
            EditorGUILayout.Space(6f);
            SideHeader("環境遮蔽(AO)");
            s.AoStrength = EditorGUILayout.Slider(new GUIContent("強さ", "腕と胴の間・首の下・服の重なりなど、物が近くで重なる所を暗くする。0 でなし"),
                s.AoStrength, 0f, 1f);
            using (new EditorGUI.DisabledScope(s.AoStrength <= 0f))
                s.AoRadius = EditorGUILayout.Slider(new GUIContent("範囲", "暗くなる範囲(m)。大きいほど広く、ふんわり暗くなる"), s.AoRadius, 0.02f, 0.5f);
            if ((s.AoStrength > 0f) && !_studio.Effects.Available)
                EditorGUILayout.HelpBox("効果のシェーダーが見つからないか、この環境では使えません。環境遮蔽はかかりません。", MessageType.Warning);
        }

        void ApplyDeepShadow()
        {
            RecordSettingsUndoAction("深い影にする", () =>
            {
                if (string.IsNullOrEmpty(_beforeDeepShadow)) _beforeDeepShadow = JsonUtility.ToJson(_settings);
                _settings.ApplyDeepShadowLook();
            }, markMoodModified: true);
            SaveSettings();
            RefreshPreview();
            GUI.changed = true;
        }

        void RestoreBeforeDeepShadow()
        {
            RecordSettingsUndoAction("深い影を元に戻す", () =>
            {
                if (!string.IsNullOrEmpty(_beforeDeepShadow))
                {
                    var before = new StudioSettings();
                    JsonUtility.FromJsonOverwrite(_beforeDeepShadow, before);
                    _settings.RestoreLookFrom(before); // 書き出しサイズ・揺れと風などは深い影が変えないので、今の値のまま
                    _beforeDeepShadow = "";
                }
                else _settings.ResetLookToNormal();
            });
            SaveSettings();
            RefreshPreview();
            GUI.changed = true;
        }
    }
}
