using System;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>撮影セットの名前を決める小さな窓</summary>
    public sealed class ShotSetNameWindow : EditorWindow
    {
        string _name = "";
        bool _includePose = true;
        bool _includeCast;
        int _castCount;
        Action<string, bool, bool> _onSave;
        bool _focused;

        /// <summary>onSave(名前, ポーズも入れる, メンバーと並びも入れる)。castCount は今の被写体の数(2 人以上なら「メンバーと並び」を既定でオン)</summary>
        public static void Open(string suggestion, int castCount, Action<string, bool, bool> onSave)
        {
            var w = CreateInstance<ShotSetNameWindow>();
            w.titleContent = new GUIContent("撮影セットを保存");
            w._name = suggestion ?? "";
            w._onSave = onSave;
            w._castCount = castCount;
            w._includeCast = castCount >= 2;
            var mouse = GUIUtility.GUIToScreenPoint(Event.current != null ? Event.current.mousePosition : Vector2.zero);
            w.position = new Rect(mouse.x - 160f, mouse.y + 10f, 320f, 116f);
            w.ShowAuxWindow();
        }

        void OnGUI()
        {
            GUI.SetNextControlName("ShotSetName");
            _name = EditorGUILayout.TextField("名前", _name);
            if (!_focused) { EditorGUI.FocusTextInControl("ShotSetName"); _focused = true; }
            _includePose = EditorGUILayout.ToggleLeft(new GUIContent("ポーズ・表情・手の形も入れる",
                "オン:今のポーズ(調整・反転を含む)・表情・手の形も一緒に呼び出す\nオフ:カメラ・ライト・影・背景・効果・演出・揺れ・書き出しサイズだけ"), _includePose);
            _includeCast = EditorGUILayout.ToggleLeft(new GUIContent("メンバーと並びも入れる" + (_castCount >= 2 ? $"({_castCount} 人)" : ""),
                "オン:被写体の顔ぶれ(アバター)・配置・表示も保存し、呼び出すとメンバーを組み直す\n(ポーズも入れるなら、全員のポーズ・手の形・表情・目線・揺れの調整も)\nオフ:選んでいる人だけに当たる"), _includeCast);
            bool enter = Event.current.type == EventType.KeyDown && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(_name)))
                {
                    if (GUILayout.Button("保存", GUILayout.Width(80f)) || (enter && !string.IsNullOrWhiteSpace(_name)))
                    {
                        _onSave?.Invoke(_name.Trim(), _includePose, _includeCast);
                        Close();
                        GUIUtility.ExitGUI();
                    }
                }
                if (GUILayout.Button("やめる", GUILayout.Width(80f))) Close();
            }
        }
    }
}
