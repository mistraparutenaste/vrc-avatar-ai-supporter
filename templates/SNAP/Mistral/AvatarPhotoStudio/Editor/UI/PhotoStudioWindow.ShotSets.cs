using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 撮影セット:カメラ・ライト・背景・効果・書き出しサイズ(+ 選べばポーズ・表情・手の形、メンバーと並び)をまとめて保存し、1 回で呼び出す
    /// </summary>
    public sealed partial class PhotoStudioWindow
    {
        ShotSetStore _shotSets;
        bool _shotSetsSearched;

        ShotSetStore ShotSets
        {
            get
            {
                if (!_shotSetsSearched || (_shotSets == null && !ReferenceEquals(_shotSets, null)))
                {
                    _shotSets = ShotSetStore.Find();
                    _shotSetsSearched = true;
                }
                return _shotSets;
            }
        }

        void ShowShotSetMenu()
        {
            var menu = new GenericMenu();
            var store = ShotSets;
            var sets = store != null ? store.Sets : null;
            if (sets != null && sets.Count > 0)
            {
                foreach (var set in sets)
                {
                    var captured = set;
                    string tag = set.IncludesCast && set.Subjects.Count > 0 ? (set.IncludesPose ? $"({set.Subjects.Count} 人・ポーズ込み)" : $"({set.Subjects.Count} 人)")
                        : set.IncludesPose ? "(ポーズ込み)" : "";
                    menu.AddItem(new GUIContent(set.Name + tag), false, () => ApplyShotSet(captured));
                }
            }
            else menu.AddDisabledItem(new GUIContent("(まだありません)"));
            menu.AddSeparator("");
            if (_studio.Exists) menu.AddItem(new GUIContent("今の状態を撮影セットとして保存…"), false, () =>
                ShotSetNameWindow.Open(AppliedPoseName, _cast.Count, SaveShotSet));
            else menu.AddDisabledItem(new GUIContent("今の状態を撮影セットとして保存…"));
            if (sets != null && sets.Count > 0)
                foreach (var set in sets)
                {
                    var name = set.Name;
                    menu.AddItem(new GUIContent("削除/" + name), false, () =>
                    {
                        if (EditorUtility.DisplayDialog("撮影セットの削除", $"「{name}」を削除しますか?", "削除", "やめる")) ShotSets?.Remove(name);
                    });
                }
            menu.ShowAsContext();
        }

        /// <summary>今の状態を撮影セットにする(保存はしない)</summary>
        ShotSet CaptureShotSet(string name, bool includePose, bool includeCast = false)
        {
            var cam = _studio.Camera;
            var stage = StageRoot;
            var set = new ShotSet
            {
                Name = name,
                SettingsJson = JsonUtility.ToJson(_settings),
                Camera = cam != null && stage != null ? CameraPresetStore.Capture(name, stage, cam, _orbit.Distance) : null,
                IncludesPose = includePose,
            };
            if (includeCast && _cast.Count > 0)
            {
                set.IncludesCast = true;
                set.Layout = _layout;
                set.LayoutSpacing = _layoutSpacing;
                foreach (var st in _cast) set.Subjects.Add(ToShotSubject(st, includePose));
            }
            if (!includePose) return set;
            set.PoseGuid = _appliedGuid;
            set.PoseTime = _pose.Time;
            set.Mirror = _mirror;
            foreach (var o in _boneOffsets) { set.OffsetBones.Add(o.Bone); set.OffsetRotations.Add(o.Rotation); }
            set.LeftHand = _leftHand;
            set.RightHand = _rightHand;
            set.LeftFingers = (float[])(_leftFingers ?? new float[0]).Clone();
            set.RightFingers = (float[])(_rightFingers ?? new float[0]).Clone();
            set.ExpressionGuid = _appliedExprGuid;
            return set;
        }

        ShotSubject ToShotSubject(SubjectState st, bool includePose)
        {
            var ss = new ShotSubject
            {
                AvatarId = st.Avatar != null ? GlobalObjectId.GetGlobalObjectIdSlow(st.Avatar).ToString() : "",
                AvatarName = st.Avatar != null ? st.Avatar.name : "",
                Placement = st.Placement,
                Visible = st.Visible,
            };
            if (!includePose) return ss;
            int i = _cast.IndexOf(st);
            ss.PoseGuid = st.PoseGuid;
            ss.PoseTime = i >= 0 && i < _studio.Subjects.Count ? _studio.Subjects[i].Pose.Time : 0f;
            ss.Mirror = st.Mirror;
            foreach (var o in st.Offsets) { ss.OffsetBones.Add(o.Bone); ss.OffsetRotations.Add(o.Rotation); }
            ss.LeftHand = st.LeftHand;
            ss.RightHand = st.RightHand;
            ss.LeftFingers = (float[])(st.LeftFingers ?? new float[0]).Clone();
            ss.RightFingers = (float[])(st.RightFingers ?? new float[0]).Clone();
            ss.ExpressionGuid = st.ExprGuid;
            ss.ExpressionStrength = st.ExprStrength;
            ss.GazeOn = st.GazeOn;
            ss.GazeHead = st.GazeHead;
            ss.GazeEyes = st.GazeEyes;
            ss.GazeAt = st.GazeAt;
            ss.SwayOff = st.SwayOff;
            ss.SwayTweaks = new List<SwayTweak>(st.SwayTweaks);
            return ss;
        }

        /// <summary>撮影セットのアバターを、開いているシーンから探す(識別子 → 名前の順)</summary>
        static GameObject ResolveAvatar(ShotSubject ss)
        {
            if (!string.IsNullOrEmpty(ss.AvatarId) && GlobalObjectId.TryParse(ss.AvatarId, out var id))
            {
                var obj = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as GameObject;
                if (obj != null && !EditorUtility.IsPersistent(obj) && AvatarTarget.From(obj).IsValid) return obj;
            }
            if (string.IsNullOrEmpty(ss.AvatarName)) return null;
            return SceneAvatars().FirstOrDefault(g => g.name == ss.AvatarName);
        }

        /// <summary>撮影セットのメンバーと並びで、被写体を組み直す。見つからなかった人の名前を返す</summary>
        List<string> ApplyShotSetCast(ShotSet set)
        {
            var missing = new List<string>();
            var states = new List<SubjectState>();
            var indexMap = new Dictionary<int, int>(); // 撮影セットの番号 → 組み直した番号
            for (int k = 0; k < set.Subjects.Count && states.Count < StudioSceneManager.MaxSubjects; k++)
            {
                var ss = set.Subjects[k];
                var go = ResolveAvatar(ss);
                if (go == null) { missing.Add(string.IsNullOrEmpty(ss.AvatarName) ? "?" : ss.AvatarName); continue; }
                var st = NewState(go);
                st.Placement = ss.Placement;
                st.Visible = ss.Visible;
                if (set.IncludesPose)
                {
                    st.PoseGuid = ss.PoseGuid;
                    st.Mirror = ss.Mirror;
                    for (int n = 0; n < ss.OffsetBones.Count && n < ss.OffsetRotations.Count; n++)
                        st.Offsets.Add(new BoneOffset { Bone = ss.OffsetBones[n], Rotation = ss.OffsetRotations[n] });
                    st.LeftHand = ss.LeftHand;
                    st.RightHand = ss.RightHand;
                    st.LeftFingers = (float[])(ss.LeftFingers ?? new float[0]).Clone();
                    st.RightFingers = (float[])(ss.RightFingers ?? new float[0]).Clone();
                    st.ExprGuid = ss.ExpressionGuid;
                    st.ExprStrength = ss.ExpressionStrength;
                    st.GazeOn = ss.GazeOn;
                    st.GazeHead = ss.GazeHead;
                    st.GazeEyes = ss.GazeEyes;
                    st.GazeAt = ss.GazeAt;
                    st.SwayOff = ss.SwayOff;
                    st.SwayTweaks = ss.SwayTweaks != null ? new List<SwayTweak>(ss.SwayTweaks) : new List<SwayTweak>();
                }
                indexMap[k] = states.Count;
                states.Add(st);
            }
            if (states.Count == 0) return missing;
            foreach (var st in states) st.GazeAt = st.GazeAt >= 0 && indexMap.TryGetValue(st.GazeAt, out int m) ? m : -1;
            if (!states.Any(st => st.Visible)) states[0].Visible = true;

            _cast.Clear();
            _cast.AddRange(states);
            _layout = set.Layout;
            _layoutSpacing = Mathf.Clamp(set.LayoutSpacing, SubjectLayouts.MinSpacing, SubjectLayouts.MaxSpacing);
            _activeSubject = 0;
            _studio.ClearSubjects();
            SyncCastFromState();
            // 時刻(ポーズの途中の瞬間)は状態に持たないので、ここで当てる
            if (set.IncludesPose)
                foreach (var kv in indexMap)
                {
                    var ss = set.Subjects[kv.Key];
                    if (kv.Value < _studio.Subjects.Count && ss.PoseTime > 0f) _studio.Subjects[kv.Value].Pose.SetTime(ss.PoseTime);
                }
            OnActiveSubjectChanged();
            return missing;
        }

        void SaveShotSet(string name, bool includePose, bool includeCast)
        {
            if (this == null || !_studio.Exists || string.IsNullOrWhiteSpace(name)) return;
            var store = ShotSetStore.FindOrCreate();
            _shotSets = store;
            _shotSetsSearched = true;
            if (store.Sets.Any(s => s.Name == name) &&
                !EditorUtility.DisplayDialog("撮影セットの上書き", $"「{name}」はもうあります。上書きしますか?", "上書き", "やめる"))
                return;
            store.Save(CaptureShotSet(name, includePose, includeCast));
            ShowNotification(new GUIContent($"撮影セット「{name}」を保存しました"), 1.5);
        }

        /// <summary>撮影セットを呼び出す(カメラ・ポーズ・見た目設定まとめて Undo で戻せる)</summary>
        void ApplyShotSet(ShotSet set)
        {
            if (set == null || !_studio.Exists) return;
            FinishSettingsUndoBurst();
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            string undoName = "撮影セット「" + set.Name + "」";
            Undo.RecordObject(this, undoName);
            Undo.SetCurrentGroupName(undoName);

            var saved = new StudioSettings();
            if (!string.IsNullOrEmpty(set.SettingsJson))
            {
                try { JsonUtility.FromJsonOverwrite(set.SettingsJson, saved); _settings.CopyLookFrom(saved); }
                catch (System.Exception e) { Debug.LogWarning("[SNAP] 撮影セットの設定を読めませんでした: " + e.Message); }
            }
            _settingsUndoJson = _settings.CaptureUndoSnapshot();
            _lastAppliedSettingsJson = _settingsUndoJson;
            _moodModified = false;

            string missing = null;
            bool cast = set.IncludesCast && set.Subjects.Count > 0;
            if (cast)
            {
                // メンバーと並びを先に組み直す(カメラはステージ = ① が基準なので)
                var lost = ApplyShotSetCast(set);
                if (lost.Count > 0)
                    ShowMessage($"撮影セット「{set.Name}」のメンバーのうち、{string.Join("・", lost)} が開いているシーンに見つかりませんでした。", MessageType.Warning);
            }

            var cam = _studio.Camera;
            var stage = StageRoot;
            if (set.Camera != null && cam != null && stage != null && _studio.Exists)
            {
                CameraPresetStore.ApplyTo(set.Camera, stage, cam);
                _orbit.Distance = set.Camera.OrbitDistance;
                _orbit.SyncFrom(cam.transform);
                _fov = cam.fieldOfView;
                ApplyCameraState();
            }

            if (set.IncludesPose && !cast)
            {
                var entry = FindOrAddPose(set.PoseGuid);
                if (entry != null) ApplyPose(entry, set.PoseTime);
                else if (!string.IsNullOrEmpty(set.PoseGuid)) missing = "ポーズ";
                else ReleasePose(keepAdjustments: true);
                _mirror = set.Mirror;
                _boneOffsets.Clear();
                for (int i = 0; i < set.OffsetBones.Count && i < set.OffsetRotations.Count; i++)
                    _boneOffsets.Add(new BoneOffset { Bone = set.OffsetBones[i], Rotation = set.OffsetRotations[i] });
                _leftHand = set.LeftHand;
                _rightHand = set.RightHand;
                _leftFingers = (float[])(set.LeftFingers ?? new float[0]).Clone();
                _rightFingers = (float[])(set.RightFingers ?? new float[0]).Clone();
                ApplyAdjustStateToPose();

                var expr = string.IsNullOrEmpty(set.ExpressionGuid) ? null : _exprLibrary.All.FirstOrDefault(e => e.Guid == set.ExpressionGuid);
                if (expr != null) ApplyExpression(expr);
                else if (string.IsNullOrEmpty(set.ExpressionGuid)) ApplyExpression(null);
                else missing = missing == null ? "表情" : missing + "・表情";
            }

            if (!cast)
            {
                // メンバーを入れていない撮影セット:目線・表情の強さは、選んでいる人に当てる
                ActiveState.ExprStrength = _settings.ExpressionStrength;
                ActiveState.GazeOn = _settings.GazeOn;
                ActiveState.GazeHead = _settings.GazeHead;
                ActiveState.GazeEyes = _settings.GazeEyes;
                _pose.SetExpressionStrength(_settings.ExpressionStrength);
                _pose.SetGaze(_settings.GazeOn, _settings.GazeHead, _settings.GazeEyes);
            }
            ApplySwayAll(); // 揺れ・風の設定(撮影セットの見た目に含む)
            Undo.FlushUndoRecordObjects();
            Undo.CollapseUndoOperations(undoGroup);
            SaveSettings();
            RefreshPreview();
            if (missing != null) ShowMessage($"撮影セット「{set.Name}」の{missing}が見つかりませんでした(ファイルが移動・削除されたかもしれません)。", MessageType.Warning);
            ShowNotification(new GUIContent($"撮影セット「{set.Name}」"), 1.2);
        }

        /// <summary>GUID のポーズを一覧から探す。一覧に無ければ(ファイルがあれば)一覧に加える</summary>
        PoseEntry FindOrAddPose(string guid)
        {
            if (string.IsNullOrEmpty(guid)) return null;
            var entry = _library.All.FirstOrDefault(e => e.Guid == guid);
            if (entry != null) return entry;
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(AssetDatabase.GUIDToAssetPath(guid));
            if (clip == null || !_library.AddExtra(clip)) return null;
            _settings.ExtraPoseGuids = _library.ExtraGuids.ToArray();
            return _library.FindByClip(clip);
        }
    }
}
