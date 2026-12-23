using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// ポーズの微調整(プレビュー上で関節を回す)と、調整したポーズの .anim 保存。
    /// 調整はウィンドウの状態(選んでいる被写体の SubjectState。_boneOffsets などはそれを指す名前)として持ち、Undo で戻せる。撮影用の複製にだけ当たる。
    /// 別のポーズを選ぶ・ポーズを解除する・アバターを替えると、調整はリセットされる(Undo で戻せる)。
    /// </summary>
    public sealed partial class PhotoStudioWindow
    {
        [Serializable]
        struct BoneOffset
        {
            public HumanBodyBones Bone;
            public Quaternion Rotation;
        }

        // 選んでいる被写体の状態(→ SubjectState)
        List<BoneOffset> _boneOffsets => ActiveState.Offsets;
        bool _mirror { get => ActiveState.Mirror; set => ActiveState.Mirror = value; }         // 今のポーズを左右反転しているか(別のポーズを選ぶと戻る)
        int _leftHand { get => ActiveState.LeftHand; set => ActiveState.LeftHand = value; }    // 手の形(HandShapes。ポーズを替えても残す)
        int _rightHand { get => ActiveState.RightHand; set => ActiveState.RightHand = value; }
        float[] _leftFingers { get => ActiveState.LeftFingers; set => ActiveState.LeftFingers = value ?? new float[0]; } // 「カスタム」の指の値(20 個)
        float[] _rightFingers { get => ActiveState.RightFingers; set => ActiveState.RightFingers = value ?? new float[0]; }

        [SerializeField] bool _adjustMode;
        [SerializeField] bool _ikMode = true;
        [SerializeField] bool _fingerEditorOpen;
        [SerializeField] int _fingerEditorSide; // 0 = 左手, 1 = 右手
        bool? _pendingAdjustMode;
        PoseHandles _handles;
        int _adjustUndoGroup = -1;

        const string AdjustHint = "関節をドラッグ:先の骨がついてくる(Shift:ねじる / Ctrl:前後に倒す)\n" +
                                  "関節をクリック → 輪をドラッグ:赤 曲げる / 緑 開く / 青 ねじる\n" +
                                  "IK オン:手首・足首のドラッグで腕・脚ごと引っぱる\n" +
                                  "手首をクリック:指の関節が出る(「手に寄る」でアップに)\n" +
                                  "ダブルクリック(何もないところ)・Esc:調整を終わる";

        void InitPoseHandles()
        {
            _handles = new PoseHandles
            {
                Enabled = _adjustMode,
                IkEnabled = _ikMode,
                BeginEdit = label =>
                {
                    Undo.IncrementCurrentGroup();
                    _adjustUndoGroup = Undo.GetCurrentGroup();
                    Undo.RecordObject(this, label);
                },
                Rotate = (bone, rotation) =>
                {
                    Undo.RecordObject(this, PoseHandles.LabelOf(bone) + "を動かす");
                    SetOffsetEntry(bone, _pose.RotateBone(bone, rotation));
                },
                LimbHinge = end => _pose.LimbHinge(end),
                EndEdit = () =>
                {
                    if (_adjustUndoGroup >= 0) Undo.CollapseUndoOperations(_adjustUndoGroup);
                    _adjustUndoGroup = -1;
                },
            };
            _preview.Handles = _handles;
            wantsMouseMove = true;
            // 再コンパイル後のポーズ・調整は、被写体を組み直すときに被写体ごとの状態から当て直す(RestoreCastAfterReload)
        }

        void SetOffsetEntry(HumanBodyBones bone, Quaternion rotation)
        {
            int i = _boneOffsets.FindIndex(o => o.Bone == bone);
            var entry = new BoneOffset { Bone = bone, Rotation = rotation };
            if (i >= 0) _boneOffsets[i] = entry;
            else _boneOffsets.Add(entry);
        }

        IEnumerable<KeyValuePair<HumanBodyBones, Quaternion>> OffsetPairs =>
            _boneOffsets.Select(o => new KeyValuePair<HumanBodyBones, Quaternion>(o.Bone, o.Rotation));

        /// <summary>調整を全部外す。recordUndo なら Undo で戻せるようにする</summary>
        void ClearAdjustments(bool recordUndo, string label = "ポーズの調整をリセット")
        {
            if (_boneOffsets.Count == 0 && _pose.BoneOffsets.Count == 0 && !_mirror && !_pose.Mirrored) return;
            if (recordUndo) Undo.RecordObject(this, label);
            _boneOffsets.Clear();
            _mirror = false;
            _pose.SetMirror(false);
            _pose.ClearBoneOffsets();
        }

        /// <summary>Undo・Redo の後:全員のポーズと調整を、ウィンドウの状態に合わせ直す</summary>
        void SyncPoseFromUndo()
        {
            for (int i = 0; i < _cast.Count && i < _studio.Subjects.Count; i++) SyncSubjectPose(i);
        }

        /// <summary>i 番目の被写体のポーズ・調整・表情・シェイプキー・目線を、その状態(SubjectState)に合わせ直す</summary>
        void SyncSubjectPose(int i)
        {
            var st = _cast[i];
            var pose = _studio.Subjects[i].Pose;
            string current = pose.Clip != null ? GuidOf(pose.Clip) : null;
            if (NullIfEmpty(st.PoseGuid) != current)
            {
                var clip = ClipOf(st.PoseGuid);
                if (clip != null) pose.Apply(clip, 0f, out _);
                else { pose.Release(); st.PoseGuid = null; }
            }
            ApplyAdjustState(st, pose);

            string currentExpr = pose.Expression != null ? GuidOf(pose.Expression) : null;
            if (NullIfEmpty(st.ExprGuid) != currentExpr)
            {
                var expr = ClipOf(st.ExprGuid);
                if (expr == null) st.ExprGuid = null;
                pose.SetExpression(expr);
            }
            pose.SetExpressionStrength(st.ExprStrength);
            ApplyFaceShapesToPose(st, pose);
            pose.SetGaze(st.GazeOn, st.GazeHead, st.GazeEyes);
        }

        static string GuidOf(AnimationClip clip) => clip != null ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(clip)) : null;

        static AnimationClip ClipOf(string guid) =>
            string.IsNullOrEmpty(guid) ? null : AssetDatabase.LoadAssetAtPath<AnimationClip>(AssetDatabase.GUIDToAssetPath(guid));

        /// <summary>反転・手の形・微調整(ウィンドウの状態)を、まとめて 1 回で複製に当て直す</summary>
        void ApplyAdjustStateToPose() => ApplyAdjustState(ActiveState, _pose);

        static void ApplyAdjustState(SubjectState st, PoseApplier pose) =>
            pose.SetAdjustState(st.Mirror, st.LeftHand, st.RightHand, CustomOrNull(st.LeftFingers), CustomOrNull(st.RightFingers),
                st.Offsets.Select(o => new KeyValuePair<HumanBodyBones, Quaternion>(o.Bone, o.Rotation)));

        /// <summary>PoseApplier が付け直した調整・手の形を、ウィンドウの状態(Undo の対象)へ写す</summary>
        void TakeStateFromPose()
        {
            _boneOffsets.Clear();
            foreach (var kv in _pose.BoneOffsets) _boneOffsets.Add(new BoneOffset { Bone = kv.Key, Rotation = kv.Value });
            _mirror = _pose.Mirrored;
            _leftHand = _pose.LeftHand;
            _rightHand = _pose.RightHand;
            _leftFingers = _pose.LeftCustom != null ? (float[])_pose.LeftCustom.Clone() : new float[0];
            _rightFingers = _pose.RightCustom != null ? (float[])_pose.RightCustom.Clone() : new float[0];
        }

        static float[] CustomOrNull(float[] v) => v != null && v.Length == HandShapes.ValueCount ? v : null;

        void ApplyHandsToPose() => _pose.SetHands(_leftHand, _rightHand, CustomOrNull(_leftFingers), CustomOrNull(_rightFingers));

        void SetHandShapes(int left, int right)
        {
            Undo.RecordObject(this, "手の形");
            // 「カスタム」を選んだのに値がまだなければ、今の指の形から始める
            if (left == HandShapes.Custom && CustomOrNull(_leftFingers) == null) _leftFingers = _pose.FingerValues(true);
            if (right == HandShapes.Custom && CustomOrNull(_rightFingers) == null) _rightFingers = _pose.FingerValues(false);
            _leftHand = left;
            _rightHand = right;
            ApplyHandsToPose();
        }

        /// <summary>指の値を直接決める(スライダー)。手の形は「カスタム」になる</summary>
        void SetFingerValues(bool left, float[] values)
        {
            Undo.RecordObject(this, (left ? "左手" : "右手") + "の指");
            if (left) { _leftFingers = values; _leftHand = HandShapes.Custom; }
            else { _rightFingers = values; _rightHand = HandShapes.Custom; }
            ApplyHandsToPose();
        }

        /// <summary>
        /// 指の編集:指ごとに「曲げ」(3 つの節をまとめて)と「開き」。プリセットから動かすと「カスタム」になる。
        /// 細かい曲げは、ポーズ調整中に手をクリックして出る指の関節のドラッグで
        /// </summary>
        void DrawFingerEditor(bool side = false)
        {
            var title = new GUIContent("指の編集",
                "指の編集\nスライダー:指ごとの曲げ・開き(動かすと手の形は「カスタム」)\nドラッグ:ポーズ調整中に手首をクリックすると指の関節が出る");
            if (side)
            {
                // 右の列では場所があるので、いつも開いておく
                GUILayout.Space(4f);
                GUILayout.Label(title, EditorStyles.miniBoldLabel);
            }
            else
            {
                _fingerEditorOpen = EditorGUILayout.Foldout(_fingerEditorOpen, title, true);
                if (!_fingerEditorOpen) return;
            }
            using (new EditorGUI.DisabledScope(!_studio.Exists))
            {
                _fingerEditorSide = GUILayout.Toolbar(_fingerEditorSide, new[] { "左手", "右手" }, EditorStyles.miniButton);
                bool left = _fingerEditorSide == 0;
                var v = _pose.FingerValues(left);
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(52f);
                    GUILayout.Label(new GUIContent("曲げ", "左:伸ばす / 右:曲げる"), EditorStyles.centeredGreyMiniLabel);
                    GUILayout.Label(new GUIContent("開き", "左:閉じる / 右:開く"), EditorStyles.centeredGreyMiniLabel);
                }
                bool changed = false;
                for (int f = 0; f < 5; f++)
                {
                    int b = f * 4;
                    float mean = (v[b] + v[b + 2] + v[b + 3]) / 3f;
                    float curl = (1f - mean) * 0.5f;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Label(HandShapes.FingerLabels[f], EditorStyles.miniLabel, GUILayout.Width(48f));
                        EditorGUI.BeginChangeCheck();
                        float newCurl = GUILayout.HorizontalSlider(curl, 0f, 1f);
                        float spread = GUILayout.HorizontalSlider(v[b + 1], -1f, 1f);
                        if (EditorGUI.EndChangeCheck())
                        {
                            // 3 つの節は、今の曲がり方の差を残したまま一緒に動かす(がおー などの形が崩れないように)
                            float delta = (1f - newCurl * 2f) - mean;
                            v[b] = Mathf.Clamp(v[b] + delta, -1f, 1f);
                            v[b + 2] = Mathf.Clamp(v[b + 2] + delta, -1f, 1f);
                            v[b + 3] = Mathf.Clamp(v[b + 3] + delta, -1f, 1f);
                            v[b + 1] = spread;
                            changed = true;
                        }
                    }
                }
                if (changed) SetFingerValues(left, v);
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.FlexibleSpace();
                    int shape = left ? _leftHand : _rightHand;
                    GUILayout.Label("今の形: " + HandShapes.Labels[Mathf.Clamp(shape, 0, HandShapes.Labels.Length - 1)], EditorStyles.miniLabel);
                }
            }
        }

        /// <summary>選んでいる手(または指)のアップにする(指の関節を動かしやすく)</summary>
        void FocusSelectedHand()
        {
            var side = PoseHandles.HandSideOf(_handles.Selected);
            var avatar = StudioAvatar;
            if (side == null || avatar == null || !avatar.IsValid) return;
            var hand = avatar.GetBone(side.Value ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
            var middle = avatar.GetBone(side.Value ? HumanBodyBones.LeftMiddleProximal : HumanBodyBones.RightMiddleProximal);
            if (hand == null) return;
            RecordDiscreteCameraUndo("手に寄る");
            _orbit.SyncFrom(_studio.Camera.transform);
            _orbit.Pivot = middle != null ? (hand.position + middle.position) * 0.5f : hand.position;
            _orbit.Distance = 0.4f;
            ApplyCameraState();
            RefreshPreview();
        }

        void FlipPose()
        {
            if (!_studio.Exists) return;
            Undo.RecordObject(this, "ポーズの左右反転");
            _pose.FlipPose();
            TakeStateFromPose();
        }

        void CopyLimb(bool arm, bool fromLeft)
        {
            if (!_studio.Exists) return;
            string part = arm ? "腕" : "脚";
            Undo.RecordObject(this, (fromLeft ? "左" : "右") + part + "を" + (fromLeft ? "右" : "左") + part + "へコピー");
            _pose.CopyLimb(arm, fromLeft);
            TakeStateFromPose();
        }

        void ShowSymmetryMenu()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("左腕の形を右腕へ"), false, () => CopyLimb(true, true));
            menu.AddItem(new GUIContent("右腕の形を左腕へ"), false, () => CopyLimb(true, false));
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("左脚の形を右脚へ"), false, () => CopyLimb(false, true));
            menu.AddItem(new GUIContent("右脚の形を左脚へ"), false, () => CopyLimb(false, false));
            menu.ShowAsContext();
        }

        /// <summary>手の形・左右反転・左右をそろえる(ポーズ調整のオン・オフに関係なく使える)</summary>
        void DrawHandAndMirrorControls(bool side = false)
        {
            var leftLabel = new GUIContent("左手", "左手の形\nポーズのまま:ポーズの指をそのまま使う");
            var rightLabel = new GUIContent("右手", "右手の形\nポーズのまま:ポーズの指をそのまま使う");
            EditorGUI.BeginChangeCheck();
            int l, r;
            if (side)
            {
                // 右の列:1 段に 1 つずつ
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(leftLabel, EditorStyles.miniLabel, GUILayout.Width(30f));
                    l = EditorGUILayout.Popup(_leftHand, HandShapes.Labels, EditorStyles.miniPullDown);
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(rightLabel, EditorStyles.miniLabel, GUILayout.Width(30f));
                    r = EditorGUILayout.Popup(_rightHand, HandShapes.Labels, EditorStyles.miniPullDown);
                }
            }
            else
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(leftLabel, EditorStyles.miniLabel, GUILayout.Width(26f));
                    l = EditorGUILayout.Popup(_leftHand, HandShapes.Labels, EditorStyles.miniPullDown, GUILayout.MinWidth(60f));
                    GUILayout.Label(rightLabel, EditorStyles.miniLabel, GUILayout.Width(26f));
                    r = EditorGUILayout.Popup(_rightHand, HandShapes.Labels, EditorStyles.miniPullDown, GUILayout.MinWidth(60f));
                }
            }
            if (EditorGUI.EndChangeCheck()) SetHandShapes(l, r);
            DrawFingerEditor(side);
            if (side)
            {
                GUILayout.Space(6f);
                SideHeader("ポーズ全体");
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!_studio.Exists))
                {
                    if (GUILayout.Button(new GUIContent(_mirror ? "左右反転(反転中)" : "左右反転",
                            "左右反転\n今のポーズ(調整・手の形を含む)を左右反転\nもう一度押すと戻る"), EditorStyles.miniButtonLeft))
                        FlipPose();
                    if (GUILayout.Button(new GUIContent("左右をそろえる ▾", "片方の腕・脚を反対側へ写して左右対称にする"), EditorStyles.miniButtonRight))
                        ShowSymmetryMenu();
                }
            }
        }

        // ---- 画面 ----------------------------------------------------------------

        /// <summary>ポーズ調整のオン・オフと、戻す・保存。side = 右の列(狭いので 2 段に分ける)</summary>
        void DrawAdjustControls(bool side = false)
        {
            if (side)
            {
                using (new EditorGUILayout.HorizontalScope())
                    DrawAdjustToggles(true);
                using (new EditorGUILayout.HorizontalScope())
                    DrawAdjustButtons();
            }
            else
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    DrawAdjustToggles(false);
                    DrawAdjustButtons();
                }
            }
            if (_adjustMode)
                EditorGUILayout.LabelField(AdjustHint, EditorStyles.wordWrappedMiniLabel);
        }

        void DrawAdjustToggles(bool wide)
        {
            EditorGUI.BeginChangeCheck();
            bool on = GUILayout.Toggle(_adjustMode, new GUIContent("ポーズ調整",
                "ポーズ調整\nオン:関節の印を出し、ドラッグで動かせる(プレビューのダブルクリックでも)\nオフ:印を消す(ドラッグはカメラ操作)\n" + AdjustHint),
                "Button", wide ? GUILayout.ExpandWidth(true) : GUILayout.Width(80f));
            if (EditorGUI.EndChangeCheck()) SetAdjustMode(on);
            using (new EditorGUI.DisabledScope(!_adjustMode))
            {
                EditorGUI.BeginChangeCheck();
                bool ik = GUILayout.Toggle(_ikMode, new GUIContent("IK",
                    "IK\nオン:手首・足首のドラッグで、腕・脚ごと引っぱる\nオフ:手首・足首だけ回す"),
                    "Button", GUILayout.Width(wide ? 48f : 32f));
                if (EditorGUI.EndChangeCheck()) { _ikMode = ik; _handles.IkEnabled = ik; }
            }
        }

        void DrawAdjustButtons()
        {
            using (new EditorGUI.DisabledScope(_boneOffsets.Count == 0 && !_mirror))
            {
                if (GUILayout.Button(new GUIContent("リセット", "動かした関節・左右反転を全部戻す(Undo 可)"), EditorStyles.miniButtonLeft))
                    ClearAdjustments(true);
                bool selectedMoved = _boneOffsets.Any(o => o.Bone == _handles.Selected);
                using (new EditorGUI.DisabledScope(!selectedMoved))
                {
                    if (GUILayout.Button(new GUIContent("関節を戻す", "選んでいる関節だけ元の向きに戻す(Undo 可)"), EditorStyles.miniButtonMid))
                    {
                        Undo.RecordObject(this, PoseHandles.LabelOf(_handles.Selected) + "を戻す");
                        _boneOffsets.RemoveAll(o => o.Bone == _handles.Selected);
                        _pose.SetBoneOffsets(OffsetPairs);
                    }
                }
            }
            if (GUILayout.Button(new GUIContent("保存…", "今のポーズ(調整を含む)を .anim で保存して一覧に追加"),
                    EditorStyles.miniButtonRight))
                NextUpdate.Run(SaveAdjustedPose);
        }

        // ---- 保存 ----------------------------------------------------------------

        void SaveAdjustedPose()
        {
            if (this == null || !_studio.Exists) return;
            string baseName = (_pose.Clip != null ? _pose.Clip.name : "ポーズ") + "_調整";
            string bundled = CameraPresetStore.BundledPosesFolder();
            string folder = !string.IsNullOrEmpty(_settings.PoseFolder) && _settings.PoseFolder != bundled
                            && _settings.PoseFolder.StartsWith("Assets", StringComparison.Ordinal)
                ? _settings.PoseFolder : "Assets";
            string path = EditorUtility.SaveFilePanelInProject("ポーズを保存", baseName, "anim",
                "保存する場所と名前を決めてください。保存したポーズは一覧に加わり、どのアバターにも使えます。", folder);
            if (string.IsNullOrEmpty(path)) return;

            var clip = _pose.BakeClip();
            if (clip == null) { ShowMessage("ポーズを保存できませんでした。", MessageType.Error); return; }
            var saved = PoseClipWriter.Save(clip, path);
            if (saved == null) { ShowMessage("ポーズを保存できませんでした。", MessageType.Error); return; }

            if (path.StartsWith(bundled + "/", StringComparison.Ordinal))
                ShowMessage("付属のポーズのフォルダに保存しました。ツールを更新すると消えることがあるので、別のフォルダへ移すことをおすすめします。", MessageType.Warning);

            _library.MarkDirty();
            var entry = _library.FindByClip(saved);
            if (entry == null && _library.AddExtra(saved))
            {
                _settings.ExtraPoseGuids = _library.ExtraGuids.ToArray();
                SaveSettings();
                entry = _library.FindByClip(saved);
            }
            if (entry != null)
            {
                ApplyPose(entry);   // 保存したポーズに調整が含まれているので、調整は外れて見た目は同じになる
                _grid.ScrollTo(_library.Filter(_search), entry.Guid);
            }
            ShowNotification(new GUIContent("「" + saved.name + "」を保存しました"), 2.0);
        }
    }
}
