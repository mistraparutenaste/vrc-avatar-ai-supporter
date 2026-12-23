using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 右の列の「揺れ」タブ:髪・スカート・しっぽなど(VRChat の PhysBone)を、重力・風でなじませる(→ SwayRig)。
    ///   全員で共有 … オン/オフ、なじませる強さ、重力の強さ、床・脚と腕へのめり込み防止、風(プリセット・強さ・向き・なびき・揺れ方)
    ///   被写体ごと … この人は揺らさない、部位ごとの「ちょい引っぱり」(前後・左右・上下・広げる)とオフ
    /// プレビューでは、部位ごとの点(●)をドラッグして引っぱれる(このタブを開いている間だけ)。
    /// 共有の値は StudioSettings(撮影セットの見た目にも入る)、被写体ごとの値は SubjectState(Undo できる)に持つ。
    /// </summary>
    public sealed partial class PhotoStudioWindow
    {
        const float TugGain = 2.5f;              // プレビューで 1 m 引っぱったときの力
        [SerializeField] int _swayOpenGroup = -1; // 細かい調整を開いている部位
        int _tugUndoGroup = -1;
        List<(SwayGroup group, int subject)> _tugIds = new List<(SwayGroup, int)>();

        /// <summary>i 番目の被写体に当てる揺れの値(揺らさないなら null)</summary>
        SwayParams SwayParamsFor(int i)
        {
            var s = _settings;
            if (s == null || !s.SwayOn || i < 0 || i >= _cast.Count || _cast[i].SwayOff) return null;
            var p = new SwayParams
            {
                Amount = s.SwayAmount,
                Gravity = s.SwayGravity,
                Floor = s.SwayFloor,
                BodyColliders = s.SwayBody,
                Wind = s.WindVector(_studio.Stage.rotation),
                Turbulence = s.WindTurbulence,
                Seed = s.WindSeed,
            };
            foreach (var t in _cast[i].SwayTweaks) if (!t.IsDefault) p.Tweaks.Add(t);
            if (_video != null && _video.V.SwayMotion)
            {
                // 動画の再生・書き出し中:風を時刻でなびかせ、髪を前のコマから追従させる
                p.Time = _video.Time;
                p.Period = _video.Plan.Duration;
                p.Follow = VideoSwayFollow;
            }
            return p;
        }

        /// <summary>全員に揺れの値を当てる(変わった人だけ当て直す)</summary>
        void ApplySwayAll()
        {
            if (_studio == null) return;
            var subjects = _studio.Subjects;
            for (int i = 0; i < subjects.Count && i < _cast.Count; i++) subjects[i].Pose.SetSway(SwayParamsFor(i));
            RememberSwayStage();
        }

        Quaternion _lastSwayStageRot = Quaternion.identity;
        int _lastSwaySubjectHash;
        int _lastSwaySettingsHash;
        bool _hasSwayStage;

        void RememberSwayStage()
        {
            if (_studio == null) return;
            _lastSwayStageRot = _studio.Stage.rotation;
            _lastSwaySubjectHash = SwaySubjectsHash();
            _lastSwaySettingsHash = SwaySettingsHash();
            _hasSwayStage = true;
        }

        /// <summary>揺れ・風の設定の値(雰囲気の「元に戻す」など、ApplySwayAll を呼ばずに設定が変わったときにも追従するため)</summary>
        int SwaySettingsHash()
        {
            var s = _settings;
            if (s == null) return 0;
            unchecked
            {
                int h = s.SwayOn ? 1 : 0;
                h = h * 31 + s.SwayAmount.GetHashCode();
                h = h * 31 + s.SwayGravity.GetHashCode();
                h = h * 31 + (s.SwayFloor ? 1 : 0);
                h = h * 31 + (s.SwayBody ? 1 : 0);
                h = h * 31 + s.WindStrength.GetHashCode();
                h = h * 31 + s.WindAzimuth.GetHashCode();
                h = h * 31 + s.WindElevation.GetHashCode();
                h = h * 31 + s.WindTurbulence.GetHashCode();
                h = h * 31 + s.WindSeed;
                return h;
            }
        }

        int SwaySubjectsHash()
        {
            var subjects = _studio.Subjects;
            int h = subjects.Count;
            for (int i = 0; i < subjects.Count; i++)
            {
                var c = subjects[i].Clone;
                h = h * 31 + (c != null && c.IsValid ? c.Root.GetInstanceID() : 0);
            }
            return h;
        }

        /// <summary>ステージの向き・被写体の入れ替わり・揺れと風の設定の変化があったときだけ ApplySwayAll を呼ぶ(毎フレームのアロケーションを避ける)</summary>
        void SyncSwayIfStageChanged()
        {
            if (_studio == null) return;
            if (_hasSwayStage && Quaternion.Dot(_lastSwayStageRot, _studio.Stage.rotation) > 0.999999f
                && _lastSwaySubjectHash == SwaySubjectsHash() && _lastSwaySettingsHash == SwaySettingsHash())
                return;
            ApplySwayAll();
        }

        static SwayTweak TweakOf(SubjectState st, SwayGroup g)
        {
            foreach (var t in st.SwayTweaks) if (t.Group == g) return t;
            return new SwayTweak { Group = g };
        }

        static void SetTweak(SubjectState st, SwayTweak tweak)
        {
            st.SwayTweaks.RemoveAll(t => t.Group == tweak.Group);
            if (!tweak.IsDefault) st.SwayTweaks.Add(tweak);
        }

        // ---- プレビューの「引っぱる」点 --------------------------------------------

        void InitSwayPreview()
        {
            _preview.TugPoints = () =>
            {
                var list = new List<(Vector3, Color, string)>();
                _tugIds.Clear();
                var sub = _studio.Active;
                var rig = sub != null && sub.IsValid && sub.Visible && sub.Pose.SwayActive ? sub.Clone.Sway : null;
                if (rig == null) return list;
                for (int g = 0; g < SwayGroups.Count; g++)
                {
                    var group = (SwayGroup)g;
                    if (rig.GroupChainCount(group) == 0 || TweakOf(ActiveState, group).Off) continue;
                    var anchor = rig.Anchor(group);
                    if (!anchor.HasValue) continue;
                    list.Add((anchor.Value, SwayGroups.Colors[g], SwayGroups.Labels[g]));
                    _tugIds.Add((group, ActiveSubjectIndex));
                }
                return list;
            };
            _preview.TugBegin = id =>
            {
                Undo.IncrementCurrentGroup();
                _tugUndoGroup = Undo.GetCurrentGroup();
                if (id >= 0 && id < _tugIds.Count) _swayOpenGroup = (int)_tugIds[id].group;
            };
            _preview.TugDragged = (id, worldDelta) =>
            {
                if (id < 0 || id >= _tugIds.Count) return;
                var (group, subject) = _tugIds[id];
                if (subject < 0 || subject >= _cast.Count || subject >= _studio.Subjects.Count) return;
                var clone = _studio.Subjects[subject].Clone;
                if (clone == null || !clone.IsValid) return;
                Undo.RecordObject(this, "ちょい引っぱり");
                var st = _cast[subject];
                var tweak = TweakOf(st, group);
                var local = Quaternion.Inverse(clone.Root.transform.rotation) * worldDelta;
                tweak.Push = Vector3.ClampMagnitude(tweak.Push + local * TugGain, SwayTweak.MaxPush);
                SetTweak(st, tweak);
                ApplySwayAll();
            };
            _preview.TugEnd = () =>
            {
                if (_tugUndoGroup >= 0) Undo.CollapseUndoOperations(_tugUndoGroup);
                _tugUndoGroup = -1;
                Repaint();
            };
        }

        // ---- 右の列 ----------------------------------------------------------------

        void DrawSwayTab()
        {
            var s = _settings;
            if (!_studio.Exists) { EditorGUILayout.HelpBox("アバターを指定すると設定できます。", MessageType.Info); return; }

            EditorGUI.BeginChangeCheck();
            s.SwayOn = EditorGUILayout.ToggleLeft(new GUIContent("髪・スカートを重力でなじませる",
                    "アバターの PhysBone(髪・スカート・しっぽ・耳など)を、ポーズに合わせて重力で垂らし、風でなびかせます\n" +
                    "座る・寝るポーズで髪が浮く・体にめり込むのを減らせます。元のアバターには触れません"),
                s.SwayOn, EditorStyles.boldLabel);
            DrawSwayStatus();

            using (new EditorGUI.DisabledScope(!s.SwayOn))
            {
                s.SwayAmount = EditorGUILayout.Slider(new GUIContent("なじませる強さ",
                    "0 でポーズのままの形、1 で計算どおり。気に入らないときは下げてください(コライダーへのめり込み防止は強さによらずかかります)"),
                    s.SwayAmount, 0f, 1f);
                s.SwayGravity = EditorGUILayout.Slider(new GUIContent("重力の強さ",
                    "アバターの PhysBone の重力(Gravity)に掛ける倍率。1 でアバターの設定どおり。重力の無い PhysBone は、上げても垂れません"),
                    s.SwayGravity, 0f, 3f);
                s.SwayFloor = EditorGUILayout.ToggleLeft(new GUIContent("床にめり込ませない", "寝る・座るポーズで、髪やすそが床の下へ行かないようにする"), s.SwayFloor);
                s.SwayBody = EditorGUILayout.ToggleLeft(new GUIContent("体へのめり込みを防ぐ",
                    "胴・脚・腕に自動で当たり判定を付けて、座ったときのスカート、寝たときの髪・しっぽ、腕にかかる髪のめり込みを減らす\n(アバターの PhysBone のコライダーはこれと別に、いつも使います)"), s.SwayBody);

                EditorGUILayout.Space(6f);
                SideHeader("風");
                GUILayout.Label("プリセット", EditorStyles.miniLabel);
                int wind = PresetButtonsWithTips(WindPresets.All.Select(p => p.name).ToArray(), WindPresets.All.Select(p => p.tip).ToArray());
                if (wind >= 0 && _studio.Camera != null)
                    s.ApplyWindPreset(wind, _studio.Stage.rotation, _studio.Camera.transform.forward);
                s.WindStrength = EditorGUILayout.Slider(new GUIContent("風の強さ", "0 で風なし。0.1〜0.2 でそよ風、0.5 以上で強い風"), s.WindStrength, 0f, 1.5f);
                using (new EditorGUI.DisabledScope(s.WindStrength <= 0f))
                {
                    s.WindAzimuth = EditorGUILayout.Slider(new GUIContent("吹いてくる向き",
                        "風上の向き(度)。① の向きを基準に 0 = 正面から、90 = ①の右から、-90 = ①の左から、180 = 後ろから"), s.WindAzimuth, -180f, 180f);
                    s.WindElevation = EditorGUILayout.Slider(new GUIContent("上下の向き", "+ で下から吹き上げる(スカートがふわっと浮く) / - で上から吹き下ろす"), s.WindElevation, -60f, 80f);
                    s.WindTurbulence = EditorGUILayout.Slider(new GUIContent("なびき", "毛束ごとの向き・強さのばらつきと、毛先の波打ち。0 でそろった流れ"), s.WindTurbulence, 0f, 1f);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        s.WindSeed = EditorGUILayout.IntField(new GUIContent("揺れ方", "ばらつきの種。同じ数なら同じ形になります"), s.WindSeed);
                        if (GUILayout.Button(new GUIContent("別の揺れ方", "ばらつきの種を変えて、別のなびき方にする"), EditorStyles.miniButton, GUILayout.Width(70f)))
                            s.WindSeed++;
                    }
                }
            }
            if (EditorGUI.EndChangeCheck())
            {
                ApplySwayAll();
                RefreshPreview();
            }

            if (s.SwayOn) DrawSwayTweaks();
        }

        /// <summary>選んでいる被写体の揺れものの数(読めたもの)</summary>
        void DrawSwayStatus()
        {
            var sub = _studio.Active;
            var rig = sub != null && sub.IsValid ? sub.Clone.Sway : null;
            string who = _cast.Count >= 2 ? StudioSubject.Numbers[Mathf.Clamp(ActiveSubjectIndex, 0, 3)] + " " : "";
            if (rig == null)
            {
                bool has = sub != null && sub.IsValid && sub.Clone.HasSwayComponents;
                EditorGUILayout.LabelField(who + (has ? "PhysBone があります(オンにすると読み込みます)" : "PhysBone が見つかりません(揺れものはポーズのまま)"),
                    EditorStyles.wordWrappedMiniLabel);
                return;
            }
            if (rig.ChainCount == 0)
            {
                EditorGUILayout.LabelField(who + "PhysBone が見つかりません(揺れものはポーズのまま)", EditorStyles.wordWrappedMiniLabel);
                return;
            }
            var parts = new List<string>();
            for (int g = 0; g < SwayGroups.Count; g++)
            {
                int n = rig.GroupChainCount((SwayGroup)g);
                if (n > 0) parts.Add(SwayGroups.Labels[g] + " " + n);
            }
            string text = $"{who}PhysBone {rig.ChainCount} 本({string.Join("・", parts)})・コライダー {rig.ColliderCount}";
            if (rig.Unreadable > 0) text += $"\n読めなかった部品が {rig.Unreadable} 個あります(その部分はポーズのまま)";
            EditorGUILayout.LabelField(text, EditorStyles.wordWrappedMiniLabel);
        }

        /// <summary>選んでいる被写体の、部位ごとのちょい引っぱり</summary>
        void DrawSwayTweaks()
        {
            var sub = _studio.Active;
            var rig = sub != null && sub.IsValid ? sub.Clone.Sway : null;
            var st = ActiveState;

            EditorGUILayout.Space(8f);
            SideHeader((_cast.Count >= 2 ? CastCaptionPrefix : "") + "ちょい引っぱり");
            bool off = EditorGUILayout.ToggleLeft(new GUIContent("この人は揺らさない", "選んでいる被写体だけ、揺れものをポーズのままにする(Undo 可)"), st.SwayOff);
            if (off != st.SwayOff)
            {
                Undo.RecordObject(this, off ? "揺らさない" : "揺らす");
                st.SwayOff = off;
                ApplySwayAll();
            }
            if (st.SwayOff || rig == null || rig.ChainCount == 0) return;
            EditorGUILayout.LabelField("プレビューの ● をドラッグすると、その部位を引っぱれます(Undo 可)。", EditorStyles.wordWrappedMiniLabel);

            for (int g = 0; g < SwayGroups.Count; g++)
            {
                var group = (SwayGroup)g;
                int count = rig.GroupChainCount(group);
                var tweak = TweakOf(st, group);
                if (count == 0 && tweak.IsDefault) continue;

                EditorGUI.BeginChangeCheck();
                using (new EditorGUILayout.HorizontalScope())
                {
                    bool on = EditorGUILayout.ToggleLeft(new GUIContent($"{SwayGroups.Labels[g]}({count})",
                        "オフにすると、この部位はポーズのままの形にする"), !tweak.Off, GUILayout.MinWidth(80f));
                    tweak.Off = !on;
                    GUILayout.FlexibleSpace();
                    bool moved = tweak.Push.sqrMagnitude > 1e-8f || Mathf.Abs(tweak.Spread) > 1e-4f;
                    if (moved) GUILayout.Label("引っぱり中", EditorStyles.miniLabel);
                    bool open = _swayOpenGroup == g;
                    if (GUILayout.Button(new GUIContent(open ? "▴" : "▾", "前後・左右・上下・広げるを数値で調整"), EditorStyles.miniButtonLeft, GUILayout.Width(22f)))
                        _swayOpenGroup = open ? -1 : g;
                    using (new EditorGUI.DisabledScope(!moved))
                    {
                        if (GUILayout.Button(new GUIContent("戻す", "この部位の引っぱりをなくす"), EditorStyles.miniButtonRight, GUILayout.Width(40f)))
                        {
                            tweak.Push = Vector3.zero;
                            tweak.Spread = 0f;
                        }
                    }
                }
                if (_swayOpenGroup == g && !tweak.Off)
                {
                    using (new EditorGUI.IndentLevelScope())
                    {
                        float max = SwayTweak.MaxPush;
                        tweak.Push.z = EditorGUILayout.Slider(new GUIContent("前へ・後ろへ", "+ で前へ、- で後ろへ引っぱる(被写体から見た向き)"), tweak.Push.z, -max, max);
                        tweak.Push.x = EditorGUILayout.Slider(new GUIContent("右へ・左へ", "+ で被写体の右へ、- で左へ"), tweak.Push.x, -max, max);
                        tweak.Push.y = EditorGUILayout.Slider(new GUIContent("上へ・下へ", "+ で持ち上げる、- で下へ"), tweak.Push.y, -max, max);
                        tweak.Spread = EditorGUILayout.Slider(new GUIContent("広げる", "+ で体から外へ広げる、- ですぼめる(スカートのすそなど)"),
                            tweak.Spread, -SwayTweak.MaxSpread, SwayTweak.MaxSpread);
                    }
                }
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(this, "ちょい引っぱり");
                    SetTweak(st, tweak);
                    ApplySwayAll();
                }
            }

            using (new EditorGUI.DisabledScope(st.SwayTweaks.Count == 0))
            {
                if (GUILayout.Button(new GUIContent("引っぱりを全部戻す", "選んでいる被写体の、部位ごとの調整を全部なくす(Undo 可)")))
                {
                    Undo.RecordObject(this, "引っぱりを全部戻す");
                    st.SwayTweaks.Clear();
                    ApplySwayAll();
                }
            }
            if (rig.LastSolveMs > 0) EditorGUILayout.LabelField($"計算 {rig.LastSolveMs:0.0} ms・骨 {rig.NodeCount}", EditorStyles.centeredGreyMiniLabel);
        }
    }
}
