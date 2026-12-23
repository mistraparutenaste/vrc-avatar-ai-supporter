using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 被写体(1〜4 人)の管理。
    ///   上段の帯   … 被写体のボタン(①〜④)で選ぶ。▾・右クリックで 同じアバターを追加・表示/隠す・並べ替え・外す。「+ 追加」で増やす
    ///   右の「配置」… 並びのプリセット・間隔、選んでいる人の位置・向き、全員の一覧
    ///   プレビュー … アバターをクリックで選ぶ。「配置」タブを開いている間はドラッグで動かす
    /// 被写体ごとの状態(ポーズ・調整・手の形・表情・目線・配置・表示)は SubjectState としてウィンドウに持ち、
    /// Undo.RecordObject(this) で全員分が記録される(追加・削除・入れ替えも Undo できる)。
    /// 撮影用シーンの被写体(StudioSceneManager.Subjects)とは、同じ番号どうしが対応する。
    /// </summary>
    public sealed partial class PhotoStudioWindow
    {
        [Serializable]
        struct FaceShapeEntry
        {
            public string Name;
            public float Weight;
        }

        [Serializable]
        sealed class SubjectState
        {
            public GameObject Avatar;
            public string PoseGuid;
            public List<BoneOffset> Offsets = new List<BoneOffset>();
            public bool Mirror;
            public int LeftHand, RightHand;
            public float[] LeftFingers = new float[0], RightFingers = new float[0];
            public string ExprGuid;
            public float ExprStrength = 1f;
            public List<FaceShapeEntry> FaceShapes = new List<FaceShapeEntry>();
            public bool GazeOn;
            public float GazeHead = 0.5f, GazeEyes = 1f;
            public int GazeAt = -1;         // 目線の先:-1 = カメラ、0 以上 = その番号の被写体の顔
            public SubjectPlacement Placement;
            public bool Visible = true;
            public bool SwayOff;            // この人は揺らさない
            public List<SwayTweak> SwayTweaks = new List<SwayTweak>(); // 部位ごとのちょい引っぱり
        }

        [SerializeField] List<SubjectState> _cast = new List<SubjectState>();
        [SerializeField] int _activeSubject;
        [SerializeField] SubjectLayout _layout = SubjectLayout.Line;
        [SerializeField] float _layoutSpacing = SubjectLayouts.DefaultSpacing;
        [SerializeField] bool _frameSelectedOnly;   // 構図を「選んでいる人だけ」にする(2 人以上のとき)

        readonly SubjectState _noSubject = new SubjectState(); // 被写体がいないときの入れ物(何にも当たらない)
        PoseApplier _idlePose;                                // 同じく、何もしない PoseApplier
        int _placeUndoGroup = -1;

        int ActiveSubjectIndex => _cast.Count == 0 ? -1 : Mathf.Clamp(_activeSubject, 0, _cast.Count - 1);
        SubjectState ActiveState => _cast.Count == 0 ? _noSubject : _cast[ActiveSubjectIndex];

        /// <summary>選んでいる被写体のポーズを当てる係</summary>
        PoseApplier _pose => _studio?.Active?.Pose ?? (_idlePose ?? (_idlePose = new PoseApplier(() => null)));

        // 選んでいる被写体の、当てているポーズ・表情(Undo でポーズの切り替えも戻せるよう、ウィンドウの状態として持つ)
        // Unity は null の文字列を "" で保存するので(Undo で戻したあとなど)、"" は「なし」として null で返す
        string _appliedGuid { get => NullIfEmpty(ActiveState.PoseGuid); set => ActiveState.PoseGuid = value; }
        string _appliedExprGuid { get => NullIfEmpty(ActiveState.ExprGuid); set => ActiveState.ExprGuid = value; }
        static string NullIfEmpty(string s) => string.IsNullOrEmpty(s) ? null : s;

        /// <summary>ステージ(① の元のアバター)のルート。カメラのプリセット・撮影セットのカメラの基準</summary>
        Transform StageRoot
        {
            get
            {
                var first = _studio.Subjects.Count > 0 ? _studio.Subjects[0].Source?.Root : null;
                if (first != null) return first.transform;
                return _target.Root != null ? _target.Root.transform : null;
            }
        }

        /// <summary>構図(全身・上半身・顔アップ)を見えている全員に合わせるか</summary>
        bool FrameAll => !_frameSelectedOnly && _studio.VisibleCount >= 2;

        string CastCaptionPrefix => _cast.Count >= 2 && ActiveSubjectIndex >= 0
            ? StudioSubject.Numbers[ActiveSubjectIndex] + _target.DisplayName + ": " : "";

        // ---- 組み立て ------------------------------------------------------------

        void InitCastPreview()
        {
            _preview.SubjectClicked = i => { if (i != ActiveSubjectIndex) SelectSubject(i); };
            _preview.SubjectDragBegin = i =>
            {
                if (i != ActiveSubjectIndex) SelectSubject(i);
                Undo.IncrementCurrentGroup();
                _placeUndoGroup = Undo.GetCurrentGroup();
            };
            _preview.SubjectDragged = (i, worldDelta, yaw) =>
            {
                if (i < 0 || i >= _cast.Count) return;
                Undo.RecordObject(this, "被写体を動かす");
                var local = Quaternion.Inverse(_studio.Stage.rotation) * worldDelta;
                var p = _cast[i].Placement;
                p.Right += local.x;
                p.Forward += local.z;
                p.Yaw = Mathf.Repeat(p.Yaw + yaw + 180f, 360f) - 180f;
                SetPlacement(i, p);
            };
            _preview.SubjectDragEnd = () =>
            {
                if (_placeUndoGroup >= 0) Undo.CollapseUndoOperations(_placeUndoGroup);
                _placeUndoGroup = -1;
            };
        }

        SubjectState NewState(GameObject avatar) => new SubjectState
        {
            Avatar = avatar,
            ExprStrength = _settings.ExpressionStrength,
            GazeOn = _settings.GazeOn,
            GazeHead = _settings.GazeHead,
            GazeEyes = _settings.GazeEyes,
        };

        /// <summary>再コンパイルの後:覚えている被写体の状態から、撮影用の被写体を組み直す</summary>
        void RestoreCastAfterReload()
        {
            _studio.ClearSubjects();
            SyncCastFromState();
            if (_cast.Count > 0) InitCamera();
            RefreshPreview();
        }

        /// <summary>
        /// ウィンドウの被写体の状態(_cast)に、撮影用の被写体を合わせる(Undo・Redo・再コンパイルの後)。
        /// 顔ぶれ・並びが違えば全員作り直し、同じなら配置と表示だけ写す(ポーズは SyncPoseFromUndo で合わせる)
        /// </summary>
        void SyncCastFromState()
        {
            var subjects = _studio.Subjects;
            bool same = subjects.Count == _cast.Count;
            for (int i = 0; same && i < _cast.Count; i++)
                if (subjects[i].Source?.Root != _cast[i].Avatar || _cast[i].Avatar == null) same = false;

            if (!same)
            {
                _studio.ClearSubjects();
                var states = _cast.ToList();
                _cast.Clear();
                foreach (var st in states)
                {
                    var target = AvatarTarget.From(st.Avatar);
                    if (!target.IsValid || _studio.AddSubject(target, st.Placement) == null) continue;
                    _cast.Add(st);
                }
                FixGazeIndices();
                for (int i = 0; i < _cast.Count; i++) ApplyStateToSubject(i);
            }
            else
            {
                for (int i = 0; i < _cast.Count; i++)
                {
                    if (!subjects[i].Placement.Equals(_cast[i].Placement)) _studio.SetPlacement(i, _cast[i].Placement);
                    if (subjects[i].Visible != _cast[i].Visible) _studio.SetVisible(i, _cast[i].Visible);
                }
            }

            _studio.ActiveIndex = Mathf.Max(0, ActiveSubjectIndex);
            if (_cast.Count == 0)
            {
                if (_target.IsValid) _target = AvatarTarget.None;
                OnActiveSubjectChanged();
            }
            else if (_studio.Active == null || !_target.Is(_studio.Active.Source?.Root) || !_target.IsValid) OnActiveSubjectChanged();
        }

        void FixGazeIndices()
        {
            foreach (var st in _cast) if (st.GazeAt >= _cast.Count) st.GazeAt = -1;
        }

        /// <summary>i 番目の被写体に、その状態(ポーズ・調整・手の形・表情・目線・配置・表示)を全部当てる</summary>
        void ApplyStateToSubject(int i)
        {
            if (i < 0 || i >= _cast.Count || i >= _studio.Subjects.Count) return;
            var st = _cast[i];
            var sub = _studio.Subjects[i];
            _studio.SetPlacement(i, st.Placement);
            var clip = ClipOf(st.PoseGuid);
            if (clip != null) sub.Pose.Apply(clip, 0f, out _);
            else { sub.Pose.Release(); st.PoseGuid = null; }
            ApplyAdjustState(st, sub.Pose);
            var expr = ClipOf(st.ExprGuid);
            if (expr == null) st.ExprGuid = null;
            sub.Pose.SetExpression(expr);
            sub.Pose.SetExpressionStrength(st.ExprStrength);
            ApplyFaceShapesToPose(st, sub.Pose);
            sub.Pose.SetGaze(st.GazeOn, st.GazeHead, st.GazeEyes);
            sub.Pose.SetSway(SwayParamsFor(i));
            _studio.SetVisible(i, st.Visible);
        }

        /// <summary>選んでいる被写体が替わった(または顔ぶれが変わった):一覧・サムネイル・表情の一覧をその人に合わせる</summary>
        void OnActiveSubjectChanged()
        {
            if (_studio.Active != null) _target = _studio.Active.Source;
            _thumbs.SetTarget(_target);
            _exprThumbs.SetTarget(_target);
            _exprGrid?.Selection.Clear();
            _faceShapeNamesFor = null;
            RefreshExpressionLibrary(force: true);
            if (_handles != null) _handles.Selected = HumanBodyBones.LastBone;
            _preview?.MarkDirty();
            Repaint();
        }

        // ---- 追加・削除・選ぶ ----------------------------------------------------

        /// <summary>
        /// target を被写体として加える。加えた番号(できなかったら -1)。並びが手で動かされていなければ、全員を並びのプリセットで置き直す
        /// </summary>
        int AddSubjectFrom(AvatarTarget target, bool recordUndo)
        {
            if (target == null || !target.IsValid) { ShowMessage(target?.Error ?? "アバターを指定してください。", MessageType.Error); return -1; }
            if (_cast.Count >= StudioSceneManager.MaxSubjects)
            {
                ShowMessage($"被写体は {StudioSceneManager.MaxSubjects} 人までです。だれかを外してから加えてください。", MessageType.Info);
                return -1;
            }
            if (recordUndo) Undo.RecordObject(this, "被写体を追加");
            bool relayout = _cast.Count > 0 && LayoutIsUntouched();
            var st = NewState(target.Root);
            st.Placement = _cast.Count == 0 ? default : relayout
                ? SubjectLayouts.Of(_layout, _cast.Count, _cast.Count + 1, _layoutSpacing)
                : NextFreePlacement();
            if (_studio.AddSubject(target, st.Placement) == null)
            {
                ShowMessage("撮影用にアバターを複製できませんでした。", MessageType.Error);
                return -1;
            }
            _cast.Add(st);
            int index = _cast.Count - 1;
            ApplyStateToSubject(index);
            if (relayout) ApplyLayout(_layout, recordUndo: false);
            _activeSubject = -1; // 必ず切り替えの処理を通す
            SelectSubject(index);
            RefreshPreview();
            return index;
        }

        /// <summary>今の並びが、並びのプリセットのとおり(手で動かしていない)か</summary>
        bool LayoutIsUntouched()
        {
            for (int i = 0; i < _cast.Count; i++)
                if (!_cast[i].Placement.Approximately(SubjectLayouts.Of(_layout, i, _cast.Count, _layoutSpacing))) return false;
            return true;
        }

        /// <summary>手で並べた後に加える人の場所:いちばん右の人の、さらに右</summary>
        SubjectPlacement NextFreePlacement()
        {
            float right = float.MinValue, forward = 0f;
            foreach (var st in _cast)
                if (st.Placement.Right > right) { right = st.Placement.Right; forward = st.Placement.Forward; }
            return new SubjectPlacement(right + _layoutSpacing, forward, 0f, 0f);
        }

        /// <summary>ユーザーがアバターを選んで加える(メニュー・ドロップ)。被写体がいなければ 1 人目にする。満員なら選んでいる人と入れ替える</summary>
        void AddAvatarFromUser(GameObject go)
        {
            go = FindAvatarRoot(go);
            if (go == null) return;
            if (_cast.Count == 0) { SetAvatar(go); return; }
            var target = AvatarTarget.From(go);
            if (!target.IsValid) { ShowMessage(target.Error ?? "このオブジェクトはアバターとして使えません。", MessageType.Error); return; }
            if (_cast.Count >= StudioSceneManager.MaxSubjects)
            {
                Undo.RecordObject(this, "被写体のアバターを替える");
                ReplaceSubjectAvatar(ActiveSubjectIndex, target);
                ShowMessage($"被写体は {StudioSceneManager.MaxSubjects} 人までなので、選んでいる人と入れ替えました。", MessageType.Info);
                return;
            }
            AddSubjectFrom(target, recordUndo: true);
        }

        /// <summary>i 番目の被写体のアバターを替える(ポーズ・調整・表情は外す。手の形・目線・配置は残す)</summary>
        void ReplaceSubjectAvatar(int i, AvatarTarget target)
        {
            if (i < 0 || i >= _cast.Count) return;
            var st = _cast[i];
            st.Avatar = target.Root;
            st.PoseGuid = null;
            st.Offsets.Clear();
            st.Mirror = false;
            st.ExprGuid = null;
            st.FaceShapes.Clear();
            var sub = _studio.Subjects[i];
            sub.Pose.ClearFaceShapes();
            _grid?.Selection.Clear();
            if (!_studio.RebuildSubject(i, target)) ShowMessage("撮影用にアバターを複製できませんでした。", MessageType.Error);
            ApplyStateToSubject(i);
            if (i == ActiveSubjectIndex) OnActiveSubjectChanged();
            if (i == 0) InitCamera(); // ステージ(① の足元)が動いたかもしれない
            RefreshPreview();
        }

        /// <summary>i 番目の被写体を外す</summary>
        void RemoveSubjectAt(int i, bool recordUndo)
        {
            if (i < 0 || i >= _cast.Count) return;
            if (recordUndo) Undo.RecordObject(this, "被写体を外す");
            if (i < _studio.Subjects.Count) _studio.RemoveSubject(i);
            _cast.RemoveAt(i);
            foreach (var st in _cast)
            {
                if (st.GazeAt == i) st.GazeAt = -1;
                else if (st.GazeAt > i) st.GazeAt--;
            }
            if (_activeSubject > i) _activeSubject--;
            _activeSubject = Mathf.Clamp(_activeSubject, 0, Mathf.Max(0, _cast.Count - 1));
            EnsureSomeoneVisible();
            _studio.ActiveIndex = _activeSubject;
            if (_cast.Count == 0)
            {
                _target = AvatarTarget.None;
                _grid?.Selection.Clear();
                if (_adjustMode) SetAdjustMode(false);
            }
            OnActiveSubjectChanged();
            RefreshPreview();
        }

        /// <summary>被写体のアバターが Hierarchy から消えたら、その被写体を外す</summary>
        void RemoveDeletedSubjects()
        {
            bool removed = false;
            for (int i = _cast.Count - 1; i >= 0; i--)
            {
                if (_cast[i].Avatar != null) continue;
                RemoveSubjectAt(i, recordUndo: false);
                removed = true;
            }
            if (!removed && _cast.Count == 0 && !ReferenceEquals(_target, AvatarTarget.None) && _target.Root == null)
            {
                _target = AvatarTarget.None;
                OnActiveSubjectChanged();
            }
        }

        /// <summary>i 番目の被写体を選ぶ(左の一覧・右の「ポーズ・手」・関節の操作がその人に当たる)。隠していれば見せる</summary>
        void SelectSubject(int i)
        {
            if (i < 0 || i >= _cast.Count) return;
            if (!_cast[i].Visible) SetSubjectVisible(i, true);
            if (i == _activeSubject && _studio.ActiveIndex == i && _target.Is(_cast[i].Avatar)) return;
            _activeSubject = i;
            _studio.ActiveIndex = i;
            OnActiveSubjectChanged();
        }

        /// <summary>from 番目の被写体を to 番目へ動かす(番号の入れ替え)</summary>
        void MoveSubjectTo(int from, int to)
        {
            if (from < 0 || from >= _cast.Count || to < 0 || to >= _cast.Count || from == to) return;
            Undo.RecordObject(this, "被写体の並べ替え");
            var order = Enumerable.Range(0, _cast.Count).ToList();
            order.RemoveAt(from);
            order.Insert(to, from);
            var map = new int[_cast.Count];              // 古い番号 → 新しい番号
            for (int n = 0; n < order.Count; n++) map[order[n]] = n;
            var activeState = ActiveState;
            var st = _cast[from];
            _cast.RemoveAt(from);
            _cast.Insert(to, st);
            foreach (var s in _cast) if (s.GazeAt >= 0) s.GazeAt = map[s.GazeAt];
            _studio.MoveSubject(from, to);
            _activeSubject = _cast.IndexOf(activeState);
            _studio.ActiveIndex = _activeSubject;
            // ① が替わるとステージ(配置の基準)が替わるので、置き場所も入れ替わった番号のまま当て直す
            for (int i = 0; i < _cast.Count; i++) _studio.SetPlacement(i, _cast[i].Placement);
            OnActiveSubjectChanged();
            RefreshPreview();
        }

        void SetSubjectVisible(int i, bool visible)
        {
            if (i < 0 || i >= _cast.Count || _cast[i].Visible == visible) return;
            if (!visible && _cast.Count(s => s.Visible) <= 1)
            {
                ShowMessage("最後の 1 人は隠せません。", MessageType.Info);
                return;
            }
            Undo.RecordObject(this, visible ? "被写体を表示" : "被写体を隠す");
            _cast[i].Visible = visible;
            _studio.SetVisible(i, visible);
            if (!visible && i == ActiveSubjectIndex)
            {
                int next = _cast.FindIndex(s => s.Visible);
                if (next >= 0) SelectSubject(next);
            }
            RefreshPreview();
        }

        void EnsureSomeoneVisible()
        {
            if (_cast.Count == 0 || _cast.Any(s => s.Visible)) return;
            _cast[0].Visible = true;
            _studio.SetVisible(0, true);
        }

        // ---- 配置 ----------------------------------------------------------------

        void SetPlacement(int i, SubjectPlacement p)
        {
            if (i < 0 || i >= _cast.Count) return;
            _cast[i].Placement = p;
            _studio.SetPlacement(i, p);
            _preview.MarkDirty();
            Repaint();
        }

        /// <summary>全員を並びのプリセットで置き直す</summary>
        void ApplyLayout(SubjectLayout layout, bool recordUndo)
        {
            if (recordUndo) Undo.RecordObject(this, "並び「" + SubjectLayouts.Labels[(int)layout] + "」");
            _layout = layout;
            for (int i = 0; i < _cast.Count; i++)
            {
                _cast[i].Placement = SubjectLayouts.Of(layout, i, _cast.Count, _layoutSpacing);
                _studio.SetPlacement(i, _cast[i].Placement);
            }
            // 向かい合う・囲むでは、相手を見るのが自然。目線をオンにしている人は、目線の先を相手にする
            if (_cast.Count == 2 && (layout == SubjectLayout.FaceToFace || layout == SubjectLayout.Circle))
                for (int i = 0; i < 2; i++) if (_cast[i].GazeOn && _cast[i].GazeAt < 0) _cast[i].GazeAt = 1 - i;
            RefreshPreview();
        }

        // ---- 目線 ----------------------------------------------------------------

        /// <summary>全員の目線の向け先(カメラか、ほかの被写体の目)を今の位置に合わせる。向きが変わったら true</summary>
        bool UpdateGazeTargets()
        {
            var cam = _studio.Camera;
            if (cam == null) return false;
            bool changed = false;
            var subjects = _studio.Subjects;
            for (int i = 0; i < subjects.Count && i < _cast.Count; i++)
            {
                var sub = subjects[i];
                if (!sub.IsValid) continue;
                var target = cam.transform.position;
                int at = _cast[i].GazeAt;
                if (at >= 0 && at < subjects.Count && at != i && subjects[at].IsValid) target = EyesOf(subjects[at].Clone.Target);
                changed |= sub.Pose.SetGazeTarget(target);
            }
            return changed;
        }

        static Vector3 EyesOf(AvatarTarget t)
        {
            var le = t.GetBone(HumanBodyBones.LeftEye);
            var re = t.GetBone(HumanBodyBones.RightEye);
            if (le != null && re != null) return (le.position + re.position) * 0.5f;
            var head = t.GetBone(HumanBodyBones.Head);
            return head != null ? head.position + head.up * 0.08f : t.Root.transform.position + Vector3.up * 1.4f;
        }

        /// <summary>目線の「見る先」の選択(カメラ / ほかの被写体)。選んだ番号(-1 = カメラ)を返す</summary>
        int DrawGazeTargetPopup(int at)
        {
            var labels = new List<string> { "カメラ" };
            var values = new List<int> { -1 };
            for (int i = 0; i < _cast.Count; i++)
            {
                if (i == ActiveSubjectIndex) continue;
                labels.Add(SubjectLabel(i) + " の顔");
                values.Add(i);
            }
            int current = Mathf.Max(0, values.IndexOf(at));
            int picked = EditorGUILayout.Popup(new GUIContent("見る先", "顔と目を向ける先\nカメラ:カメラ目線 / ほかの被写体:その人の顔を見る(ツーショットで見つめ合う)"),
                current, labels.ToArray());
            return values[picked];
        }

        // ---- 上段:被写体の帯 ----------------------------------------------------

        string SubjectLabel(int i)
        {
            var go = i >= 0 && i < _cast.Count ? _cast[i].Avatar : null;
            return StudioSubject.Numbers[Mathf.Clamp(i, 0, StudioSubject.Numbers.Length - 1)] + " " + (go != null ? go.name : "(なし)");
        }

        static string Shorten(string s, int max) => string.IsNullOrEmpty(s) || s.Length <= max ? s : s.Substring(0, max - 1) + "…";

        static GUIStyle _chipStyle;

        void DrawAvatarBar()
        {
            Rect bar;
            using (var scope = new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                bar = scope.rect;
                GUILayout.Label(new GUIContent("被写体", "被写体(1〜4 人)\nボタンで選ぶ。左の一覧・右の「ポーズ・手」・関節の操作は、選んでいる人にだけ当たる\n" +
                                                      "▾・右クリック:同じアバターを追加・表示/隠す・並べ替え・外す\nHierarchy のアバターをここへドロップしても加えられる"),
                    EditorStyles.miniLabel, GUILayout.Width(40f));
                for (int i = 0; i < _cast.Count; i++) DrawSubjectChip(i);
                using (new EditorGUI.DisabledScope(_cast.Count >= StudioSceneManager.MaxSubjects))
                {
                    var add = new GUIContent("+ 追加", _cast.Count >= StudioSceneManager.MaxSubjects
                        ? $"被写体は {StudioSceneManager.MaxSubjects} 人まで"
                        : "被写体を加える\nHierarchy で選んでいるアバター / シーンのアバター / 同じアバターを追加");
                    if (GUILayout.Button(add, EditorStyles.toolbarDropDown, GUILayout.Width(58f))) ShowAddSubjectMenu();
                }

                GUILayout.Space(8f);
                GUILayout.Label(_cast.Count >= 2 ? StudioSubject.Numbers[ActiveSubjectIndex] + "のアバター" : "アバター", EditorStyles.miniLabel,
                    GUILayout.Width(_cast.Count >= 2 ? 66f : 48f));
                var current = _cast.Count > 0 ? ActiveState.Avatar : _target.Root;
                var picked = (GameObject)EditorGUILayout.ObjectField(GUIContent.none, current, typeof(GameObject), true,
                    GUILayout.MinWidth(120f), GUILayout.MaxWidth(240f));
                if (picked != current) SetAvatar(FindAvatarRoot(picked));

                if (GUILayout.Button(new GUIContent("選択中を使う", _cast.Count >= 2
                            ? "Hierarchy で選んだアバターを、選んでいる被写体のアバターにする"
                            : "Hierarchy で選んだアバターを使う"),
                        EditorStyles.toolbarButton, GUILayout.Width(80f)))
                {
                    var sel = Selection.activeGameObject;
                    if (sel == null) ShowMessage("Hierarchy でアバターを選んでからボタンを押してください。", MessageType.Info);
                    else SetAvatar(FindAvatarRoot(sel));
                }

                GUILayout.FlexibleSpace();
                if (_pose.IsApplied)
                    GUILayout.Label($"適用中: {AppliedPoseName}", EditorStyles.miniLabel, GUILayout.MinWidth(10f));
                if (_pose.Expression != null)
                    GUILayout.Label($"表情: {_pose.Expression.name}", EditorStyles.miniLabel, GUILayout.MinWidth(10f));
                DrawUndoRedoToolbarButtons(PerformUndoAction, PerformRedoAction);
                GUILayout.Space(4f);
                GUILayout.Label("v" + StudioInfo.Version, EditorStyles.miniLabel);
            }
            HandleBarDrop(bar);
        }

        void DrawSubjectChip(int i)
        {
            if (_chipStyle == null) _chipStyle = new GUIStyle(EditorStyles.toolbarButton) { alignment = TextAnchor.MiddleLeft };
            var st = _cast[i];
            string name = st.Avatar != null ? st.Avatar.name : "(なし)";
            var content = new GUIContent(StudioSubject.Numbers[i] + " " + Shorten(name, 9) + (st.Visible ? "" : "(隠)"),
                SubjectLabel(i) + (st.Visible ? "" : "(隠している)") + "\nクリック:選ぶ / 右クリック・▾:メニュー");
            var r = GUILayoutUtility.GetRect(content, _chipStyle, GUILayout.MinWidth(36f), GUILayout.MaxWidth(104f));
            var e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 1 && r.Contains(e.mousePosition))
            {
                ShowSubjectMenu(i);
                e.Use();
            }
            bool on = i == ActiveSubjectIndex;
            using (new EditorGUI.DisabledScope(false))
            {
                var prev = GUI.color;
                if (!st.Visible) GUI.color = new Color(1f, 1f, 1f, 0.55f);
                bool clicked = GUI.Toggle(r, on, content, _chipStyle);
                GUI.color = prev;
                if (clicked != on && clicked) SelectSubject(i);
            }
            if (e.type == EventType.Repaint)
                EditorGUI.DrawRect(new Rect(r.x + 2f, r.yMax - (on ? 3f : 2f), r.width - 4f, on ? 3f : 2f), StudioSubject.Colors[i % StudioSubject.Colors.Length]);
            if (GUILayout.Button(new GUIContent("▾", SubjectLabel(i) + " のメニュー"), EditorStyles.toolbarButton, GUILayout.Width(16f)))
                ShowSubjectMenu(i);
        }

        void ShowSubjectMenu(int i)
        {
            if (i < 0 || i >= _cast.Count) return;
            var st = _cast[i];
            var menu = new GenericMenu();
            menu.AddDisabledItem(new GUIContent(SubjectLabel(i)));
            menu.AddSeparator("");
            if (i != ActiveSubjectIndex) menu.AddItem(new GUIContent("選ぶ"), false, () => SelectSubject(i));
            bool full = _cast.Count >= StudioSceneManager.MaxSubjects;
            if (!full && st.Avatar != null)
                menu.AddItem(new GUIContent("同じアバターを追加"), false, () => AddSubjectFrom(AvatarTarget.From(st.Avatar), recordUndo: true));
            else menu.AddDisabledItem(new GUIContent("同じアバターを追加"));
            if (st.Visible) menu.AddItem(new GUIContent("隠す(撮影に写さない)"), false, () => SetSubjectVisible(i, false));
            else menu.AddItem(new GUIContent("表示する"), false, () => SetSubjectVisible(i, true));
            menu.AddSeparator("");
            if (i > 0) menu.AddItem(new GUIContent("左へ(番号を前に)"), false, () => MoveSubjectTo(i, i - 1));
            else menu.AddDisabledItem(new GUIContent("左へ(番号を前に)"));
            if (i < _cast.Count - 1) menu.AddItem(new GUIContent("右へ(番号を後ろに)"), false, () => MoveSubjectTo(i, i + 1));
            else menu.AddDisabledItem(new GUIContent("右へ(番号を後ろに)"));
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("この被写体を外す"), false, () => RemoveSubjectAt(i, recordUndo: true));
            menu.ShowAsContext();
        }

        void ShowAddSubjectMenu()
        {
            var menu = new GenericMenu();
            var sel = FindAvatarRoot(Selection.activeGameObject);
            if (sel != null && AvatarTarget.From(sel).IsValid)
                menu.AddItem(new GUIContent("Hierarchy で選んでいるアバター(" + sel.name + ")"), false, () => AddAvatarFromUser(sel));
            else menu.AddDisabledItem(new GUIContent("Hierarchy で選んでいるアバター(未選択)"));
            if (_cast.Count > 0 && ActiveState.Avatar != null)
            {
                var src = ActiveState.Avatar;
                menu.AddItem(new GUIContent("同じアバターを追加"), false,
                    () => AddSubjectFrom(AvatarTarget.From(src), recordUndo: true));
            }
            menu.AddSeparator("");
            var avatars = SceneAvatars();
            if (avatars.Count == 0) menu.AddDisabledItem(new GUIContent("シーンのアバター/(見つかりません)"));
            var used = new HashSet<GameObject>(_cast.Select(s => s.Avatar));
            var names = new Dictionary<string, int>();
            foreach (var go in avatars)
            {
                var captured = go;
                string label = go.name.Replace("/", "／");
                names[label] = names.TryGetValue(label, out int n) ? n + 1 : 1;
                if (names[label] > 1) label += $" ({names[label]})";
                menu.AddItem(new GUIContent("シーンのアバター/" + label + (used.Contains(go) ? "(使用中)" : "")), false, () => AddAvatarFromUser(captured));
            }
            menu.ShowAsContext();
        }

        /// <summary>開いているシーンの Humanoid アバター(最大 30 件)</summary>
        static List<GameObject> SceneAvatars()
        {
            var list = new List<GameObject>();
            for (int s = 0; s < SceneManager.sceneCount && list.Count < 30; s++)
            {
                var scene = SceneManager.GetSceneAt(s);
                if (!scene.isLoaded) continue;
                foreach (var root in scene.GetRootGameObjects())
                {
                    foreach (var anim in root.GetComponentsInChildren<Animator>(false))
                    {
                        if (anim == null || anim.avatar == null || !anim.avatar.isHuman || !anim.gameObject.activeInHierarchy) continue;
                        if (list.Any(g => anim.transform.IsChildOf(g.transform))) continue; // アバターの中の Humanoid(着ぐるみ等)は外す
                        list.Add(anim.gameObject);
                        if (list.Count >= 30) break;
                    }
                    if (list.Count >= 30) break;
                }
            }
            return list;
        }

        /// <summary>Hierarchy のアバターを上段の帯へドロップ → 被写体に加える</summary>
        void HandleBarDrop(Rect bar)
        {
            var e = Event.current;
            if ((e.type != EventType.DragUpdated && e.type != EventType.DragPerform) || !bar.Contains(e.mousePosition)) return;
            var go = DraggedSceneAvatar(DragAndDrop.objectReferences);
            if (go == null) return;
            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (e.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                NextUpdate.Run(() => { if (this != null) AddAvatarFromUser(go); });
            }
            e.Use();
        }

        /// <summary>ドラッグしているものが、シーンの Humanoid アバター(またはその中のもの)なら、そのアバター</summary>
        static GameObject DraggedSceneAvatar(Object[] objects)
        {
            if (objects == null) return null;
            foreach (var obj in objects)
            {
                var go = obj as GameObject ?? (obj as Component)?.gameObject;
                if (go == null || EditorUtility.IsPersistent(go)) continue;
                var root = FindAvatarRoot(go);
                if (root != null && AvatarTarget.From(root).IsValid) return root;
            }
            return null;
        }

        // ---- 右の列:配置 --------------------------------------------------------

        void DrawCastTab()
        {
            SideHeader("並び(全員)");
            int preset = PresetButtonsWithTips(SubjectLayouts.Labels, SubjectLayouts.Tooltips);
            if (preset >= 0) ApplyLayout((SubjectLayout)preset, recordUndo: true);
            EditorGUI.BeginChangeCheck();
            float spacing = EditorGUILayout.Slider(new GUIContent("間隔", "並びのプリセットで並べるときの、となりの人との間隔(m)"),
                _layoutSpacing, SubjectLayouts.MinSpacing, SubjectLayouts.MaxSpacing);
            if (EditorGUI.EndChangeCheck())
            {
                bool untouched = LayoutIsUntouched();
                Undo.RecordObject(this, "並びの間隔");
                _layoutSpacing = spacing;
                if (untouched) ApplyLayout(_layout, recordUndo: false); // プリセットのままなら、間隔を変えると並べ直す
            }

            GUILayout.Space(6f);
            if (_cast.Count == 0)
            {
                EditorGUILayout.LabelField("上の「+ 追加」でアバターを加えてください。", EditorStyles.wordWrappedMiniLabel);
                return;
            }
            int a = ActiveSubjectIndex;
            SideHeader(SubjectLabel(a) + " の位置");
            var p = _cast[a].Placement;
            EditorGUI.BeginChangeCheck();
            p.Right = EditorGUILayout.Slider(new GUIContent("左右", "ステージ(①の元の位置)から右へ(m)"), p.Right, -5f, 5f);
            p.Forward = EditorGUILayout.Slider(new GUIContent("前後", "ステージから前へ(m)。マイナスで奥"), p.Forward, -5f, 5f);
            p.Up = EditorGUILayout.Slider(new GUIContent("高さ", "上へ(m)。段差に乗せる・背の高さをそろえるときに"), p.Up, -1f, 2f);
            p.Yaw = EditorGUILayout.Slider(new GUIContent("向き", "体の向き(度)。0 で正面"), p.Yaw, -180f, 180f);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(this, "被写体の位置");
                SetPlacement(a, p);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("並びの位置に戻す", "この人だけ、今の並びのプリセットの位置に戻す(Undo 可)"), EditorStyles.miniButtonLeft))
                {
                    Undo.RecordObject(this, "被写体の位置を戻す");
                    SetPlacement(a, SubjectLayouts.Of(_layout, a, _cast.Count, _layoutSpacing));
                }
                if (GUILayout.Button(new GUIContent("正面を向く", "向きを 0° にする"), EditorStyles.miniButtonRight))
                {
                    Undo.RecordObject(this, "被写体の向き");
                    p.Yaw = 0f;
                    SetPlacement(a, p);
                }
            }
            EditorGUILayout.LabelField("プレビューのアバターをドラッグ:動かす / Shift+ドラッグ:向きを回す / クリック:選ぶ",
                EditorStyles.wordWrappedMiniLabel);

            GUILayout.Space(6f);
            SideHeader("被写体(" + _cast.Count + " / " + StudioSceneManager.MaxSubjects + ")");
            for (int i = 0; i < _cast.Count; i++)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    var dot = GUILayoutUtility.GetRect(8f, 16f, GUILayout.Width(8f));
                    if (Event.current.type == EventType.Repaint)
                        EditorGUI.DrawRect(new Rect(dot.x, dot.y + 4f, 6f, 8f), StudioSubject.Colors[i % StudioSubject.Colors.Length]);
                    var style = i == a ? EditorStyles.miniBoldLabel : EditorStyles.miniLabel;
                    if (GUILayout.Button(new GUIContent(Shorten(SubjectLabel(i), 16), "クリックで選ぶ"), style, GUILayout.MinWidth(40f))) SelectSubject(i);
                    bool vis = GUILayout.Toggle(_cast[i].Visible, new GUIContent("表示", "撮影に写すか"), EditorStyles.miniButtonLeft, GUILayout.Width(36f));
                    if (vis != _cast[i].Visible) SetSubjectVisible(i, vis);
                    using (new EditorGUI.DisabledScope(i == 0))
                        if (GUILayout.Button(new GUIContent("▲", "番号を前に"), EditorStyles.miniButtonMid, GUILayout.Width(20f))) MoveSubjectTo(i, i - 1);
                    using (new EditorGUI.DisabledScope(i == _cast.Count - 1))
                        if (GUILayout.Button(new GUIContent("▼", "番号を後ろに"), EditorStyles.miniButtonMid, GUILayout.Width(20f))) MoveSubjectTo(i, i + 1);
                    if (GUILayout.Button(new GUIContent("×", "この被写体を外す(Undo 可)"), EditorStyles.miniButtonRight, GUILayout.Width(20f)))
                    {
                        int captured = i;
                        NextUpdate.Run(() => { if (this != null) RemoveSubjectAt(captured, recordUndo: true); });
                    }
                }
            }
            using (new EditorGUI.DisabledScope(_cast.Count >= StudioSceneManager.MaxSubjects))
            {
                if (GUILayout.Button(new GUIContent("+ 被写体を追加…", "Hierarchy で選んでいるアバター / シーンのアバター / 同じアバターを追加"))) ShowAddSubjectMenu();
            }
        }

        /// <summary>プリセットのボタン(説明つき)を 3 個ずつ折り返して並べる。押されたものの番号(なければ -1)</summary>
        static int PresetButtonsWithTips(string[] names, string[] tips)
        {
            const int perRow = 3;
            int clicked = -1;
            for (int start = 0; start < names.Length; start += perRow)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    for (int i = start; i < start + perRow; i++)
                    {
                        if (i < names.Length)
                        {
                            if (GUILayout.Button(new GUIContent(names[i], tips[i]), EditorStyles.miniButton, GUILayout.MinWidth(10f), GUILayout.ExpandWidth(true))) clicked = i;
                        }
                        else GUILayout.Label("", GUILayout.MinWidth(10f), GUILayout.ExpandWidth(true));
                    }
                }
            }
            return clicked;
        }

        // ---- 構図 ----------------------------------------------------------------

        /// <summary>プレビューの上の帯:構図を「全員 / 選んでいる人」に合わせるかの切り替え(2 人以上のときだけ)</summary>
        void DrawFramingTargetToggle()
        {
            if (_studio.VisibleCount < 2) return;
            bool all = GUILayout.Toggle(!_frameSelectedOnly, new GUIContent("全員", "全身・上半身・顔アップを、見えている全員が入る構図にする"),
                EditorStyles.toolbarButton, Shrink(40f));
            bool one = GUILayout.Toggle(_frameSelectedOnly, new GUIContent("選んでいる人", "全身・上半身・顔アップを、選んでいる被写体だけの構図にする"),
                EditorStyles.toolbarButton, Shrink(84f));
            if (all && _frameSelectedOnly) _frameSelectedOnly = false;
            else if (one && !_frameSelectedOnly) _frameSelectedOnly = true;
        }

        // ---- 撮影のファイル名 ----------------------------------------------------

        /// <summary>
        /// 撮影のファイル名に使う、アバター名とポーズ名。見えている人のぶんを「&」でつなぐ(同じ名前は 1 つ)。
        /// 1 人なら今までどおり(アバター名、ポーズ名 + 表情名)
        /// </summary>
        void CastFileNames(out string avatarName, out string shotName)
        {
            var avatars = new List<string>();
            var shots = new List<string>();
            foreach (var sub in _studio.Subjects)
            {
                if (!sub.Visible || !sub.IsValid) continue;
                string a = sub.Source.DisplayName;
                if (!avatars.Contains(a)) avatars.Add(a);
                string s = sub.Pose.ShotName;
                if (s.Length > 0 && !shots.Contains(s)) shots.Add(s);
            }
            if (avatars.Count == 0) avatars.Add(_target.DisplayName);
            avatarName = Limit(string.Join("&", avatars), 80);
            shotName = Limit(string.Join("&", shots), 80);
        }

        static string Limit(string s, int max) => s.Length <= max ? s : s.Substring(0, max);
    }
}
