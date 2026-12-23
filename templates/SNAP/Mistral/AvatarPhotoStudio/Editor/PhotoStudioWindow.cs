using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// SNAP Avatar Photo Studio のメインウィンドウ。
    ///   上段  … 被写体(1〜4 人)の切り替え・追加と、選んでいる人のアバター指定(PhotoStudioWindow.Cast.cs)
    ///   左    … ポーズ・表情のサムネイルグリッド(クリックで即適用)
    ///   中央  … 撮影カメラのリアルタイムプレビュー(この上でドラッグしてカメラを操作)。構図・ガイドの帯はプレビューの上
    ///   右    … 雰囲気 / ポーズ・手 / 配置 / カメラ / ライト / 影 / 背景 / 効果 / 演出 / 揺れ / 動画 / 書き出し のタブと、撮影・一括撮影(PhotoStudioWindow.SidePanel.cs)
    ///   撮影後 … 仕上げる・コピー・X、透過で撮る・紹介シート用に一式撮る(PhotoStudioWindow.Share.cs → 写真の仕上げ PhotoEditorWindow)
    /// ウィンドウの下には操作を置かない(下は操作しづらいため。操作は左右にまとめる)。
    /// 処理本体は Core/ のクラスにあり、このクラスは画面の組み立てと操作の受け渡しだけを行う。
    ///
    /// 撮影は Hierarchy に出ない撮影用シーンで、アバターの複製に対して行う(→ StudioSceneManager)。
    /// 元のシーンとアバターには一切触れない。元のアバターが編集されたら、複製に写す(または作り直す)。
    ///
    /// 被写体が複数いるときは、左の一覧・右の「ポーズ・手」・プレビュー上の関節の操作は「選んでいる被写体」にだけ当たる。
    /// ポーズの GUID・調整・手の形などの名前(_appliedGuid・_boneOffsets など)は、選んでいる被写体の状態(SubjectState)を指す。
    /// </summary>
    public sealed partial class PhotoStudioWindow : EditorWindow
    {
        const string MenuPath = "Tools/SNAP/Avatar Photo Studio";
        const string WindowTitle = "SNAP Photo Studio";
        const float PosePanelWidth = 320f; // 既定のサムネイルの大きさ(96)で横に 3 つ並ぶ幅
        const float CompactToolbarWidth = 820f; // プレビューの列がこれより狭いと、ガイド等を 2 段目に回す
        const double LiveRefreshInterval = 1.0; // ライブ:変更を検知できないもの(シェーダーの時間変化・他ツールのプレビュー等)のための定期更新の間隔(秒)
        const double RebuildInterval = 0.3;     // 元のアバターの構造が変わったときに複製を作り直す最短の間隔(秒)
        const float RefaceDistance = 3f;        // 覚えているカメラの注視点がアバターからこれ以上離れていたら、構図を合わせ直す(m)

        enum SettingsTab { Camera, Light, Shadow, Background, Effects, Export, Pose, Cast, Sway, Mood, Fx, Video, Sticker } // 右の列のタブ(並び順は SideTabGroups)
        enum LeftTab { Pose, Face }
        static readonly string[] LeftTabLabels = { "ポーズ", "表情・目線" };
        static readonly string[] FramingLabels = { "全身", "上半身", "顔アップ" };

        // ---- 再コンパイル後も保つ状態 ----
        [SerializeField] OrbitCameraController _orbit = new OrbitCameraController();
        [SerializeField] SettingsTab _tab = SettingsTab.Camera;
        [SerializeField] string _search = "";
        [SerializeField] string _presetName = "";
        [SerializeField] bool _live = true;
        [SerializeField] float _fov = StudioSceneManager.DefaultFov;
        [SerializeField] LeftTab _leftTab = LeftTab.Pose;
        [SerializeField] string _exprSearch = "";
        [SerializeField] string _shapeSearch = "";
        [SerializeField] bool _shapesOpen;
        [SerializeField] bool _cameraNumbersOpen;
        [SerializeField] Vector2 _shapeScroll;

        // ---- 実行時の状態 ----
        AvatarTarget _target = AvatarTarget.None; // 選んでいる被写体の元のアバター(被写体がいなければ、指定されたが使えないもの)
        StudioSettings _settings;
        PoseLibrary _library;
        ThumbnailCache _thumbs;
        StudioSceneManager _studio;
        PreviewPanel _preview;
        PoseGridView _grid;
        PoseLibrary _exprLibrary;
        ThumbnailCache _exprThumbs;
        PoseGridView _exprGrid;
        string _facePath;   // 今のアバターの顔のメッシュのパス(表情の一覧の絞り込みに使う)
        Mesh _expressionMesh;
        string _lastSavedPath;
        string _lastSavedCaptureKey;
        string _cachedCaptureStateKey;
        bool _captureKeyDirty = true;
        int _sceneVisualVersion;
        string _message;
        MessageType _messageType;
        bool _visible;
        double _lastLiveRefresh;
        CameraPresetStore _presetStore;
        bool _presetStoreSearched;
        bool _cloneStale;      // 元のアバターの構造が変わった → 複製を作り直す(どのアバターかは _staleSources)
        bool _lightingStale;   // 元のシーンのライト・環境光が変わった → 写し直す
        bool _expressionsStale;
        double _lastRebuild;
        int _rebuildCount; // 複製を作り直した回数(重さの確認用)

        [MenuItem(MenuPath, priority = 0)]
        public static PhotoStudioWindow Open()
        {
            var window = GetWindow<PhotoStudioWindow>();
            window.Show();
            return window;
        }

        // ---- ライフサイクル ------------------------------------------------------

        void OnEnable()
        {
            titleContent = new GUIContent(WindowTitle, EditorGUIUtility.IconContent("Camera Icon").image);
            minSize = new Vector2(860f, 580f);
            _visible = true; // 再コンパイル後は OnBecameVisible が来ないことがあるため

            _settings = StudioSettings.Load();
            InitSettingsUndo();
            if (_settings.CameraSaved)
            {
                _orbit.CopyFrom(_settings.Camera);
                _fov = _settings.FieldOfView;
            }
            _library = new PoseLibrary();
            _library.SetFolder(_settings.PoseFolder);
            _library.SetExtraGuids(_settings.ExtraPoseGuids);
            _thumbs = new ThumbnailCache();
            _studio = new StudioSceneManager { CameraUndoRecorder = RecordCameraUndo };
            _preview = new PreviewPanel();
            InitPoseHandles();
            InitCastPreview();
            InitSwayPreview();
            _grid = new PoseGridView();
            _exprLibrary = new PoseLibrary { Accept = c => ExpressionSource.MovesFace(c, _facePath, _expressionMesh) };
            _exprLibrary.SetFolder(_settings.ExpressionFolder);
            _exprLibrary.SetExtraGuids(_settings.ExtraExpressionGuids);
            _exprThumbs = new ThumbnailCache(expressions: true);
            _exprGrid = new PoseGridView
            {
                Placeholder = "アバターの FX に表情が見つかりませんでした。\n上の「フォルダ」で表情の .anim のフォルダを指定するか、\n.anim をここへドラッグ&ドロップしてください。",
            };
            InitDrops();

            _studio.PoseChanged += RefreshPreview;
            _studio.PoseChanged += OnPoseChangedForMood;
            _thumbs.Updated += Repaint;
            _exprThumbs.Updated += Repaint;
            EditorApplication.update += OnEditorUpdate;
            EditorApplication.hierarchyChanged += OnHierarchyChanged;
            EditorApplication.projectChanged += OnProjectChanged;
            Undo.undoRedoPerformed += OnUndoRedo;
            ObjectChangeEvents.changesPublished += OnChangesPublished;

            // 再コンパイル前の被写体を組み直す(ポーズ・調整・表情などは被写体ごとの状態から当て直す)
            RestoreCastAfterReload();
        }

        void OnDisable()
        {
            // ウィンドウを閉じた・再コンパイルした → 撮影用シーンを片付ける(元のシーンには何も残らない)
            EditorApplication.update -= OnEditorUpdate;
            EditorApplication.hierarchyChanged -= OnHierarchyChanged;
            EditorApplication.projectChanged -= OnProjectChanged;
            Undo.undoRedoPerformed -= OnUndoRedo;
            ObjectChangeEvents.changesPublished -= OnChangesPublished;
            EndVideoSession();
            if (_settings != null) SaveSettings();
            _thumbs?.Dispose();
            _exprThumbs?.Dispose();
            _preview?.Dispose();
            _moodThumbs?.Dispose();
            _idlePose?.Dispose();
            _studio?.Dispose();
        }

        /// <summary>設定を保存する(撮影カメラの位置も一緒に覚える)</summary>
        void SaveSettings()
        {
            if (_target.IsValid) _settings.CameraSaved = true;
            if (_settings.Camera == null) _settings.Camera = new OrbitCameraController();
            _settings.Camera.CopyFrom(_orbit);
            _settings.FieldOfView = _fov;
            _settings.Save();
        }

        void OnBecameVisible() { _visible = true; RefreshPreview(); }
        void OnBecameInvisible() => _visible = false;

        /// <summary>プレビューを撮影カメラから描き直す(何か変わったときに呼ぶ)</summary>
        void RefreshPreview()
        {
            _captureKeyDirty = true;
            _preview?.MarkDirty();
            Repaint();
        }

        void OnEditorUpdate()
        {
            double now = EditorApplication.timeSinceStartup;
            PollSettingsUndoBurstEnd();

            // 元のアバター・シーンの変更を撮影用シーンへ反映する(ドラッグ中は終わるまで待つ)
            if (_target.IsValid && GUIUtility.hotControl == 0)
            {
                if (_cloneStale && now - _lastRebuild >= RebuildInterval) RebuildClone();
                else if (_lightingStale && _studio.Exists)
                {
                    _lightingStale = false;
                    _sceneVisualVersion++;
                    _studio.SyncLighting();
                    RefreshPreview();
                }
                if (_expressionsStale && !_cloneStale)
                {
                    RefreshExpressionLibrary();
                    Repaint();
                }
            }

            // 揺れ:ステージ(① の向き)が変わると風の向きが変わる・被写体の顔ぶれが変わる、などに追従する(変化がなければアロケーションせずスキップ)
            if (_settings.SwayOn && GUIUtility.hotControl == 0) SyncSwayIfStageChanged();

            // 雰囲気スタジオ:タブを開いている間、サムネイルを 1 枚ずつ描き直す
            UpdateMoodThumbnails(now);

            // 動画:再生中はコマを進める
            UpdateVideoPlayback(now);

            // ライブ:変更として検知できないもの(シェーダーの時間変化、他ツールのプレビュー等)のため、見えている間はたまに描き直す
            if (!_live || !_visible || !_studio.Exists) return;
            if (now - _lastLiveRefresh < LiveRefreshInterval) return;
            _lastLiveRefresh = now;
            _preview?.MarkDirty();
            Repaint();
        }

        /// <summary>元のアバターから複製を作り直し、今のポーズを当て直す</summary>
        void RebuildClone()
        {
            EndVideoSession();
            _rebuildCount++;
            _sceneVisualVersion++;
            _cloneStale = false;
            _lightingStale = false;
            _lastRebuild = EditorApplication.timeSinceStartup;
            if (!_target.IsValid) { _staleSources.Clear(); return; }
            // 変わったアバターの被写体だけ作り直す(同じアバターが 2 人いれば両方)。分からないときは全員
            var subjects = _studio.Subjects;
            for (int i = 0; i < subjects.Count; i++)
            {
                var src = subjects[i].Source != null ? subjects[i].Source.Root : null;
                if (_staleAll || src == null || _staleSources.Contains(src)) _studio.RebuildSubject(i);
            }
            _staleSources.Clear();
            _staleAll = false;
            RefreshExpressionLibrary();
            ApplyCameraState();
            RefreshPreview();
        }

        readonly HashSet<GameObject> _staleSources = new HashSet<GameObject>();
        bool _staleAll;

        void OnUndoRedo()
        {
            EndVideoSession();
            // 色・光・影・背景・効果・演出・雰囲気・揺れなどの設定 Undo を先に復元する
            SyncSettingsFromUndo();
            // カメラ・ポーズの Undo はウィンドウの状態として戻るので、カメラと複製の姿勢に写す。
            // 元のアバターの編集(値・追加・削除)の Undo は ObjectChangeEvents(OnChangesPublished)で届くので、ここでは複製を作り直さない
            if (_settings.Camera == null) _settings.Camera = new OrbitCameraController();
            _settings.Camera.CopyFrom(_orbit);
            _settings.FieldOfView = _fov;
            SaveSettings();
            SyncCastFromState(); // 被写体の追加・削除・入れ替え・配置・表示の Undo
            ApplyCameraState();
            if (_target.IsValid) _expressionsStale = true; // FX などのアセットの編集の Undo は上では分からないので、表情の一覧は作り直す
            SyncPoseFromUndo();
            UpdateGazeTargets();
            ApplySwayAll(); // 揺れ・風・ちょい引っぱり・揺らさない人の Undo
            RefreshPreview();
        }

        // ---- 元のシーンの変更を撮影用シーンへ ------------------------------------

        void OnChangesPublished(ref ObjectChangeEventStream stream)
        {
            if (!_target.IsValid || !_studio.Exists) return;
            bool relevant = false;
            for (int i = 0; i < stream.length; i++)
            {
                switch (stream.GetEventType(i))
                {
                    case ObjectChangeKind.ChangeScene:
                        _cloneStale = _lightingStale = _expressionsStale = relevant = true;
                        _staleAll = true;
                        break;
                    case ObjectChangeKind.CreateGameObjectHierarchy:
                        stream.GetCreateGameObjectHierarchyEvent(i, out var create);
                        relevant |= OnStructureChanged(create.instanceId);
                        break;
                    case ObjectChangeKind.ChangeGameObjectStructureHierarchy:
                        stream.GetChangeGameObjectStructureHierarchyEvent(i, out var structH);
                        relevant |= OnStructureChanged(structH.instanceId);
                        break;
                    case ObjectChangeKind.ChangeGameObjectStructure:
                        stream.GetChangeGameObjectStructureEvent(i, out var structure);
                        relevant |= OnStructureChanged(structure.instanceId);
                        break;
                    case ObjectChangeKind.ChangeGameObjectParent:
                        stream.GetChangeGameObjectParentEvent(i, out var parent);
                        relevant |= OnStructureChanged(parent.instanceId) | OnStructureChanged(parent.previousParentInstanceId)
                                    | OnStructureChanged(parent.newParentInstanceId);
                        break;
                    case ObjectChangeKind.DestroyGameObjectHierarchy:
                        stream.GetDestroyGameObjectHierarchyEvent(i, out var destroy);
                        _lightingStale = true; // 消えたものがライトだったかは分からない(写し直すのは軽い)
                        OnStructureChanged(destroy.parentInstanceId);
                        relevant = true;
                        break;
                    case ObjectChangeKind.UpdatePrefabInstances:
                        stream.GetUpdatePrefabInstancesEvent(i, out var prefabs);
                        foreach (var id in prefabs.instanceIds) relevant |= OnStructureChanged(id);
                        break;
                    case ObjectChangeKind.ChangeGameObjectOrComponentProperties:
                        stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var props);
                        relevant |= OnPropertiesChanged(props.instanceId);
                        break;
                    default:
                        _studio.Shade.Invalidate();
                        relevant = true; // アセット(マテリアル・テクスチャ等)の変更:複製は同じアセットを使うので描き直すだけ
                        break;
                }
            }
            if (relevant)
            {
                _sceneVisualVersion++;
                _captureKeyDirty = true;
                if (_visible) RefreshPreview();
            }
        }

        /// <summary>元のシーンのオブジェクトか(撮影用シーンの複製・ライトは除く)。被写体のどれかのアバターがあるシーン</summary>
        bool InSourceScene(GameObject go)
        {
            if (go == null) return false;
            foreach (var sub in _studio.Subjects)
                if (sub.Source?.Root != null && go.scene == sub.Source.Root.scene) return true;
            return false;
        }

        /// <summary>go を含む(go がその中にある)被写体のアバターのルート。重複なし</summary>
        IEnumerable<GameObject> SourcesContaining(GameObject go)
        {
            var seen = new HashSet<GameObject>();
            foreach (var sub in _studio.Subjects)
            {
                var root = sub.Source?.Root;
                if (root != null && go.scene == root.scene && go.transform.IsChildOf(root.transform) && seen.Add(root)) yield return root;
            }
        }

        /// <summary>go の子に、被写体のアバターのルートがあるもの(親が動く・外れると、アバターも動く)</summary>
        IEnumerable<GameObject> SourcesUnder(GameObject go)
        {
            var seen = new HashSet<GameObject>();
            foreach (var sub in _studio.Subjects)
            {
                var root = sub.Source?.Root;
                if (root != null && root.transform.IsChildOf(go.transform) && seen.Add(root)) yield return root;
            }
        }

        void MarkStale(GameObject source)
        {
            _cloneStale = _expressionsStale = true;
            if (source != null) _staleSources.Add(source); else _staleAll = true;
        }

        static GameObject GameObjectOf(UnityEngine.Object obj) => obj as GameObject ?? (obj as Component)?.gameObject;

        bool OnStructureChanged(int instanceId)
        {
            var go = GameObjectOf(EditorUtility.InstanceIDToObject(instanceId));
            if (!InSourceScene(go)) return false;
            bool avatar = false;
            foreach (var root in SourcesContaining(go).Concat(SourcesUnder(go))) { MarkStale(root); avatar = true; }
            if (!avatar && go.GetComponentInChildren<Light>(true) != null) _lightingStale = true;
            return true;
        }

        bool OnPropertiesChanged(int instanceId)
        {
            var obj = EditorUtility.InstanceIDToObject(instanceId);
            if (obj is RenderSettings) { _lightingStale = true; return true; }
            var go = GameObjectOf(obj);
            if (!InSourceScene(go)) return false;
            var containing = SourcesContaining(go).ToList();
            if (containing.Count > 0)
            {
                if (ExpressionSource.IsAvatarDescriptor(obj)) _expressionsStale = true;
                // 値の変更(シェイプキー・表示切替・ボーンの位置など)は、その部品だけ複製に写す。写せないものは作り直す。
                // 同じアバターを何人か入れていれば、その全員の複製に写す
                foreach (var sub in _studio.Subjects)
                {
                    var root = sub.Source?.Root;
                    if (root == null || !containing.Contains(root) || sub.Clone == null) continue;
                    if (sub.Clone.SyncFrom(obj)) sub.Pose.Resample();
                    else MarkStale(root);
                }
            }
            else if (obj is Transform && SourcesUnder(go).Any()) foreach (var root in SourcesUnder(go)) MarkStale(root);
            else if (obj is Light || go.GetComponentInChildren<Light>(true) != null) _lightingStale = true;
            return true;
        }

        void OnHierarchyChanged()
        {
            // 被写体のアバターが削除された → その被写体を外す(全員いなくなれば未指定に戻す)
            RemoveDeletedSubjects();
            Repaint();
        }

        void OnProjectChanged()
        {
            _sceneVisualVersion++;
            CameraPresetStore.InvalidateToolFolder();
            foreach (var sub in _studio.Subjects) sub.Clone?.ForgetExpressionCache(); // 表情のクリップが編集されたかもしれない
            _library.MarkDirty();
            if (_grid.Selection.Count > 0) _grid.Selection.IntersectWith(_library.All.Select(entry => entry.Guid));
            _thumbs.OnProjectChanged();
            _exprThumbs.OnProjectChanged();
            RefreshExpressionLibrary(force: true);
            _presetStoreSearched = false; // プリセットの保存先が作られた・消された・移動されたかもしれない
            _shotSetsSearched = false;
            RefreshPreview();
        }

        // ---- アバター ------------------------------------------------------------

        /// <summary>
        /// 選んでいる被写体のアバターを go にする(アバターの欄・「選択中を使う」から)。
        /// 被写体がいなければ 1 人目として加える。null なら選んでいる被写体を外す。アバターの切り替えは Undo に残さない
        /// </summary>
        void SetAvatar(GameObject go)
        {
            if (go != null && _target.Is(go) && _target.IsValid && _studio.Exists) return;
            _message = null;
            _preview?.MarkDirty();

            if (go == null)
            {
                if (_cast.Count > 0) RemoveSubjectAt(ActiveSubjectIndex, recordUndo: false);
                else { _target = AvatarTarget.None; OnActiveSubjectChanged(); }
                return;
            }

            var target = AvatarTarget.From(go);
            if (!target.IsValid)
            {
                if (_cast.Count == 0) { _target = target; OnActiveSubjectChanged(); }
                else ShowMessage(target.Error ?? "このオブジェクトはアバターとして使えません。", MessageType.Error);
                return;
            }

            if (_cast.Count == 0)
            {
                if (AddSubjectFrom(target, recordUndo: false) < 0)
                {
                    _target = target;
                    ShowMessage("撮影用にアバターを複製できませんでした。", MessageType.Error);
                    return;
                }
                InitCamera();
                RefreshPreview();
                return;
            }
            ReplaceSubjectAvatar(ActiveSubjectIndex, target);
        }

        /// <summary>覚えているカメラ位置を使う。初めて・遠く離れたアバターなら全身の構図に合わせる</summary>
        void InitCamera()
        {
            if (_studio.Subjects.Count == 0 || !_studio.Subjects[0].IsValid) return;
            var avatar = _studio.Subjects[0].Clone.Target;
            var chest = OrbitCameraController.ChestPoint(avatar);
            if (!_settings.CameraSaved)
            {
                // v0.2 までの撮影カメラ(シーン直下の _PhotoStudio)が残っていれば、その位置を引き継ぐ
                var legacy = StudioSceneManager.FindLegacyCamera(StageRoot.gameObject.scene);
                if (legacy != null)
                {
                    _orbit.SyncFrom(legacy.transform, chest);
                    _fov = legacy.fieldOfView;
                    _settings.CameraSaved = true;
                }
            }
            if (!_settings.CameraSaved || Vector3.Distance(_orbit.Pivot, chest) > RefaceDistance)
                _orbit.Frame(avatar, FramingPreset.FullBody, _fov, _settings.OutputAspect);
            SaveSettings();
            ApplyCameraState();
        }

        /// <summary>ウィンドウが覚えているカメラの状態(位置・向き・画角)を撮影カメラに写す</summary>
        void ApplyCameraState()
        {
            var cam = _studio.Camera;
            if (cam == null) return;
            _orbit.ApplyTo(cam.transform);
            cam.fieldOfView = _fov;
        }

        /// <summary>撮影用の複製(ポーズが当たっている側)。構図の計算に使う</summary>
        AvatarTarget StudioAvatar => _studio.Clone != null ? _studio.Clone.Target : AvatarTarget.None;

        internal static GameObject FindAvatarRoot(GameObject selected)
        {
            // 子(ボーンや服)を選んでいても、Humanoid の Animator を持つ親をアバターとして使う
            for (var t = selected != null ? selected.transform : null; t != null; t = t.parent)
            {
                var anim = t.GetComponent<Animator>();
                if (anim != null && anim.avatar != null && anim.avatar.isHuman) return t.gameObject;
            }
            return selected;
        }

        // ---- ポーズ --------------------------------------------------------------

        void ApplyPose(PoseEntry entry, float time = 0f)
        {
            if (entry == null) return;
            var clip = entry.Clip;
            if (clip == null) { ShowMessage($"「{entry.Name}」を読み込めませんでした。", MessageType.Warning); return; }
            // 別のポーズに切り替えるときは、前のポーズの微調整を外す(Undo で戻せる)
            Undo.RecordObject(this, "ポーズの切り替え");
            if (entry.Guid != _appliedGuid) ClearAdjustments(false);
            if (_pose.Apply(clip, time, out string error))
            {
                _appliedGuid = entry.Guid;
                _message = null;
            }
            else ShowMessage(error, MessageType.Warning);
            Repaint();
        }

        void ReleasePose(bool keepAdjustments = false)
        {
            if (_pose == null) return;
            if (!keepAdjustments)
            {
                Undo.RecordObject(this, "ポーズ解除");
                ClearAdjustments(false);
            }
            _pose.Release();
            _appliedGuid = null;
        }

        string AppliedPoseName => _pose.IsApplied && _pose.Clip != null ? _pose.Clip.name : "";

        // ---- 描画 ----------------------------------------------------------------

        void OnGUI()
        {
            if (_settings == null) return;
            ApplyPendingAdjustMode();
            HandleAdjustKeys();
            HandleUndoRedoKeys();

            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorGUILayout.HelpBox("Play モード中は使えません。Play モードを終了してください。", MessageType.Info);
                return;
            }

            GuardVideoSession();
            _settings.AspectOverride = VideoTabOpen ? _settings.Video.Aspect(_settings.Width, _settings.Height) : 0f;

            var ev = Event.current;
            var rawType = ev.type;
            // ColorPicker 操作のあとにプレビューや他 UI をクリックしたとき、前のバーストを閉じてカメラ操作等と混ざらないようにする
            if (rawType == EventType.MouseDown && _settingsUndoColorPicker) FinishSettingsUndoBurst();
            bool isColorPicker = rawType == EventType.ExecuteCommand && ev.commandName == "ColorPickerChanged";
            int hotBefore = GUIUtility.hotControl;

            EditorGUI.BeginChangeCheck();

            DrawAvatarBar();

            DrawMessages();

            using (new EditorGUI.DisabledScope(!_target.IsValid))
            {
                using (new EditorGUILayout.HorizontalScope(GUILayout.ExpandHeight(true)))
                {
                    DrawPosePanel();
                    DrawMainPanel();
                }
            }

            bool guiChanged = EditorGUI.EndChangeCheck();
            bool interactive = guiChanged || isColorPicker
                               || rawType == EventType.MouseDown || rawType == EventType.MouseUp
                               || rawType == EventType.MouseDrag || rawType == EventType.KeyDown
                               || Event.current.type == EventType.Used;
            bool settingsChanged = interactive && CommitSettingsUndoIfChanged(isColorPicker, hotBefore, GUIUtility.hotControl, allowMarkMoodMod: true);

            if (guiChanged || settingsChanged)
            {
                SaveSettings();
                _captureKeyDirty = true;
                _preview.MarkDirty(); // 設定(背景・画角・解像度など)が変わった → プレビューを描き直す
            }
        }

        static bool IsLookTab(SettingsTab tab) =>
            tab == SettingsTab.Light || tab == SettingsTab.Shadow || tab == SettingsTab.Background
            || tab == SettingsTab.Effects || tab == SettingsTab.Fx;

        static string DrawSearchField(string value)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                value = EditorGUILayout.TextField(value, EditorStyles.toolbarSearchField);
                if (!string.IsNullOrEmpty(value) && GUILayout.Button(new GUIContent("×", "検索をクリア"), EditorStyles.miniButton, GUILayout.Width(18f)))
                {
                    value = "";
                    GUI.FocusControl(null);
                }
            }
            return value;
        }

        void DrawMessages()
        {
            if (_target.Error != null)
                EditorGUILayout.HelpBox(_target.Error, MessageType.Error);
            else if (_target.IsEmpty)
                EditorGUILayout.HelpBox("Hierarchy からアバターを上の欄へドラッグ&ドロップするか、選んで「選択中を使う」を押してください。", MessageType.Info);

            if (!string.IsNullOrEmpty(_message))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.HelpBox(_message, _messageType);
                    if (GUILayout.Button("×", GUILayout.Width(22f), GUILayout.Height(22f))) _message = null;
                }
            }
        }

        void ShowMessage(string text, MessageType type)
        {
            _message = text;
            _messageType = type;
            Repaint();
        }

        // ---- 左:ポーズ ----------------------------------------------------------

        void DrawPosePanel()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.Width(PosePanelWidth), GUILayout.ExpandHeight(true)))
            {
                _leftTab = (LeftTab)GUILayout.Toolbar((int)_leftTab, LeftTabLabels);
                if (_leftTab == LeftTab.Face)
                {
                    DrawFacePanel();
                    if (!SidePanelShown) DrawCaptureControls();
                    return;
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label("ポーズ", EditorStyles.boldLabel);
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button(new GUIContent("取り込む…",
                            "ポーズの取り込み\n対応:.anim / FBX(Mixamo など)/ .unitypackage\n一覧・プレビューへのドロップでも取り込める"), EditorStyles.miniButton))
                        NextUpdate.Run(PickPoseFileToImport);
                    if (GUILayout.Button(new GUIContent("サムネイル更新", "サムネイルを撮り直す(見た目を変えたとき)"), EditorStyles.miniButton))
                        _thumbs.ClearCurrentAvatar();
                }

                DrawPoseFolderField();

                _search = DrawSearchField(_search);

                var items = _library.Filter(_search);
                Rect gridRect = GUILayoutUtility.GetRect(10f, 10f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
                var r = _grid.Draw(gridRect, items, _target.IsValid ? _thumbs : null, _appliedGuid, _settings.ThumbnailSize);
                if (r.Apply != null) ApplyPose(r.Apply);
                if (r.DroppedClips != null)
                {
                    int added = r.DroppedClips.Count(c => _library.AddExtra(c));
                    _settings.ExtraPoseGuids = _library.ExtraGuids.ToArray();
                    SaveSettings();
                    if (added > 0 && r.DroppedClips.Length > 0)
                    {
                        var first = _library.FindByClip(r.DroppedClips[0]);
                        if (first != null) { ApplyPose(first); _grid.ScrollTo(_library.Filter(_search), first.Guid); }
                    }
                }
                if (r.DroppedFolder != null) SetPoseFolder(r.DroppedFolder);
                if (r.DroppedImportObjects != null)
                {
                    var objs = r.DroppedImportObjects; var paths = r.DroppedImportPaths;
                    NextUpdate.Run(() => { if (this != null) ImportPoses(objs, paths); });
                }
                var removed = _grid.TakePendingRemove();
                if (removed != null)
                {
                    _library.RemoveExtra(removed.Guid);
                    _grid.Selection.Remove(removed.Guid);
                    _settings.ExtraPoseGuids = _library.ExtraGuids.ToArray();
                    SaveSettings();
                }

                _settings.ThumbnailSize = EditorGUILayout.Slider("サムネイルの大きさ", _settings.ThumbnailSize, 56f, 192f);

                DrawTimeSlider();

                using (new EditorGUILayout.HorizontalScope())
                {
                    int sel = _grid.Selection.Count;
                    GUILayout.Label(sel > 1 ? $"{sel} 件選択中(一括撮影できます)" : $"{_library.All.Count} 件", EditorStyles.miniLabel);
                    GUILayout.FlexibleSpace();
                    using (new EditorGUI.DisabledScope(!_pose.IsApplied))
                    {
                        if (GUILayout.Button("ポーズ解除", GUILayout.Width(90f))) ReleasePose();
                    }
                }

                if (!SidePanelShown)
                {
                    // 右の列をたたんだときは、ポーズ調整・手の形と撮影ボタンをここに出す
                    DrawAdjustControls();
                    DrawHandAndMirrorControls();
                }
                if (!SidePanelShown) DrawCaptureControls();
            }
        }

        void DrawPoseFolderField()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                var current = string.IsNullOrEmpty(_settings.PoseFolder) ? null : AssetDatabase.LoadAssetAtPath<DefaultAsset>(_settings.PoseFolder);
                var picked = (DefaultAsset)EditorGUILayout.ObjectField(
                    new GUIContent("フォルダ", "ポーズ(.anim)のフォルダ。サブフォルダも含む"),
                    current, typeof(DefaultAsset), false);
                if (picked != current)
                {
                    string path = picked != null ? AssetDatabase.GetAssetPath(picked) : "";
                    if (picked != null && !AssetDatabase.IsValidFolder(path)) ShowMessage("フォルダを指定してください。", MessageType.Info);
                    else SetPoseFolder(path);
                }
                string bundled = CameraPresetStore.BundledPosesFolder();
                using (new EditorGUI.DisabledScope(_settings.PoseFolder == bundled || !AssetDatabase.IsValidFolder(bundled)))
                {
                    if (GUILayout.Button(new GUIContent("付属", "付属のポーズ(22 種)を使う"),
                            EditorStyles.miniButton, GUILayout.Width(34f)))
                        SetPoseFolder(bundled);
                }
                if (GUILayout.Button("…", EditorStyles.miniButton, GUILayout.Width(24f)))
                {
                    string abs = EditorUtility.OpenFolderPanel("ポーズのフォルダを選ぶ", Application.dataPath, "");
                    if (!string.IsNullOrEmpty(abs))
                    {
                        string rel = ToAssetPath(abs);
                        if (rel == null) ShowMessage("プロジェクトの Assets 内のフォルダを選んでください。", MessageType.Warning);
                        else SetPoseFolder(rel);
                    }
                }
            }
        }

        void SetPoseFolder(string folder)
        {
            _settings.PoseFolder = folder ?? "";
            _library.SetFolder(_settings.PoseFolder);
            if (_grid.Selection.Count > 0) _grid.Selection.IntersectWith(_library.All.Select(entry => entry.Guid));
            SaveSettings();
            Repaint();
        }

        static string ToAssetPath(string absolute)
        {
            string a = absolute.Replace('\\', '/');
            string data = Application.dataPath.Replace('\\', '/');
            if (a == data) return "Assets";
            if (a.StartsWith(data + "/", StringComparison.OrdinalIgnoreCase)) return "Assets" + a.Substring(data.Length);
            // Packages 内(VPM のサンプル等)
            string root = System.IO.Directory.GetParent(Application.dataPath).FullName.Replace('\\', '/');
            if (a.StartsWith(root + "/Packages/", StringComparison.OrdinalIgnoreCase))
            {
                string rel = a.Substring(root.Length + 1);
                return AssetDatabase.IsValidFolder(rel) ? rel : null;
            }
            return null;
        }

        void DrawTimeSlider()
        {
            if (!_pose.IsApplied) return;
            var clip = _pose.Clip;
            float frameRate = clip.frameRate > 0f ? clip.frameRate : 60f;
            if (clip.length <= 1f / frameRate + 1e-4f) return; // 1 フレームだけのポーズ

            EditorGUI.BeginChangeCheck();
            float t = EditorGUILayout.Slider(new GUIContent("時刻", $"クリップのどの瞬間の姿勢にするか(長さ {clip.length:0.00} 秒)"),
                _pose.Time, 0f, clip.length);
            if (EditorGUI.EndChangeCheck()) _pose.SetTime(t);
        }

        // ---- 中央:プレビュー / 右:設定と撮影 -----------------------------------

        void DrawMainPanel()
        {
            Rect area;
            using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)))
            {
                DrawAdjustBar();
                DrawPreviewToolbar();
                area = GUILayoutUtility.GetRect(100f, 100f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            }
            if (Event.current.type == EventType.Repaint) _previewArea = area;
            // プレビュー(関節・カメラのドラッグ)は右の列より先に処理する。右の列の中身は選んでいる関節で変わるので、
            // 後に回すとドラッグの途中でプレビューのコントロール ID がずれ、関節をつかんだはずのドラッグが外れる
            DrawPreview(area);
            DrawSidePanel();
        }

        void DrawPreview(Rect area)
        {
            if (_target.IsValid && _studio.Exists)
            {
                // 目線:カメラ(またはほかの被写体の顔)が動いていたら、そちらへ向け直す
                if (UpdateGazeTargets()) { _captureKeyDirty = true; _preview.MarkDirty(); }
                string caption = CastCaptionPrefix + (string.IsNullOrEmpty(AppliedPoseName) ? "ポーズなし" : AppliedPoseName)
                                 + (_mirror ? "(反転)" : "")
                                 + (_boneOffsets.Count > 0 ? "(調整あり)" : "")
                                 + (_pose.Expression != null ? " / " + _pose.Expression.name : "");
                _preview.PlacementMode = SidePanelShown && !_sideAdjusting && _tab == SettingsTab.Cast;
                _preview.TugMode = SidePanelShown && !_sideAdjusting && _tab == SettingsTab.Sway && _settings.SwayOn;
                if (_preview.Draw(area, _studio, _settings, _orbit, OrbitCameraController.ChestPoint(StudioAvatar), caption))
                    _captureKeyDirty = true;
            }
            else DrawPreviewPlaceholder(area);
        }

        void DrawPreviewPlaceholder(Rect area)
        {
            EditorGUI.DrawRect(area, new Color(0.13f, 0.13f, 0.13f));
            var style = new GUIStyle(EditorStyles.centeredGreyMiniLabel) { fontSize = 12, wordWrap = true };
            if (!_target.IsValid)
            {
                GUI.Label(area, "アバターを指定すると、ここに撮影カメラの映像が出ます", style);
                return;
            }
            var label = new Rect(area.x, area.center.y - 40f, area.width, 30f);
            GUI.Label(label, "撮影用の複製を作れませんでした", style);
            var button = new Rect(area.center.x - 90f, area.center.y, 180f, 30f);
            if (GUI.Button(button, "作り直す")) RebuildClone();
        }

        void DrawPreviewToolbar()
        {
            bool compact = PreviewColumnWidth < CompactToolbarWidth;
            using (new EditorGUI.DisabledScope(!_studio.Exists))
            {
                using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
                {
                    for (int i = 0; i < FramingLabels.Length; i++)
                    {
                        if (GUILayout.Button(FramingLabels[i], EditorStyles.toolbarButton, Shrink(64f)))
                            ApplyFraming((FramingPreset)i);
                    }
                    DrawFramingTargetToggle();
                    GUILayout.Space(8f);
                    if (GUILayout.Button(new GUIContent("Scene ビューに合わせる", "Scene ビューの視点を撮影カメラへコピー"), EditorStyles.toolbarButton, Shrink()))
                        MatchSceneView();
                    GUILayout.Space(8f);
                    if (GUILayout.Button(new GUIContent("撮影セット", "撮影セット\nカメラ・ライト・影・背景・効果・演出・揺れ・書き出しサイズ(とポーズ・表情・メンバー)をまとめて保存・呼び出し"),
                            EditorStyles.toolbarDropDown, Shrink()))
                        ShowShotSetMenu();

                    GUILayout.FlexibleSpace();
                    if (!compact) DrawPreviewOptions();
                }
                if (compact)
                {
                    using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
                    {
                        DrawPreviewOptions();
                        GUILayout.FlexibleSpace();
                    }
                }
            }
        }

        /// <summary>
        /// プレビューの上の帯の部品用:場所があれば本来の幅(width を指定したらその幅)、狭いウィンドウでは縮む。
        /// 縮まないと帯の最小幅がプレビューの列より広くなり、プレビューと右の列が右へはみ出す
        /// </summary>
        static GUILayoutOption[] Shrink(float width = 0f) => width > 0f
            ? new[] { GUILayout.MinWidth(16f), GUILayout.MaxWidth(width) }
            : new[] { GUILayout.MinWidth(16f) };

        void DrawPreviewOptions()
        {
            GUILayout.Label("ガイド", EditorStyles.miniLabel, Shrink());
            _settings.GuideThirds = GUILayout.Toggle(_settings.GuideThirds, "三分割", EditorStyles.toolbarButton, Shrink());
            _settings.GuideCenter = GUILayout.Toggle(_settings.GuideCenter, "中心", EditorStyles.toolbarButton, Shrink());
            using (new EditorGUI.DisabledScope(VideoTabOpen))
            {
                _settings.GuideCrop = GUILayout.Toggle(_settings.GuideCrop,
                    new GUIContent("SNS 枠", VideoTabOpen ? "動画タブ表示中は動画の縦横比が優先されます" : "オンにすると表示中の SNS 枠そのままの縦横比・画角で撮影します"),
                    EditorStyles.toolbarButton, Shrink());
                using (new EditorGUI.DisabledScope(!_settings.GuideCrop))
                {
                    _settings.CropAspectIndex = EditorGUILayout.Popup(_settings.CropAspectIndex,
                        StudioSettings.CropAspects.Select(c => c.label).ToArray(), EditorStyles.toolbarPopup, Shrink(150f));
                }
            }
            GUILayout.Space(8f);
            _live = GUILayout.Toggle(_live, new GUIContent("ライブ",
                "ライブ\nオン:1 秒ごとに描き直す(時間で動くシェーダーも反映)\nオフ:変わったときだけ描き直す(軽い)"), EditorStyles.toolbarButton, Shrink());
        }

        void ApplyFraming(FramingPreset preset)
        {
            if (!_studio.Exists) return;
            RecordDiscreteCameraUndo("カメラの構図");
            _settings.ResolveCaptureFrame(_fov, out int fw, out int fh, out float ffov, out _);
            float aspect = fh > 0 ? (float)fw / fh : _settings.PreviewAspect;
            bool framed = FrameAll
                ? _orbit.Frame(_studio.VisibleTargets(), preset, ffov, aspect, _studio.Stage.rotation * Vector3.forward)
                : _orbit.Frame(StudioAvatar, preset, ffov, aspect);
            if (!framed)
            {
                ShowMessage("Head / Hips ボーンが見つからないため、構図を計算できませんでした。", MessageType.Warning);
                return;
            }
            ApplyCameraState();
            RefreshPreview();
        }

        void MatchSceneView()
        {
            var sv = SceneView.lastActiveSceneView;
            if (!_studio.Exists) return;
            if (sv == null || sv.camera == null) { ShowMessage("Scene ビューが開いていません。", MessageType.Info); return; }
            RecordDiscreteCameraUndo("Scene ビューに合わせる");
            _orbit.SetFromView(sv.camera.transform.position, sv.rotation, sv.cameraDistance);
            ApplyCameraState();
            RefreshPreview();
        }

        // ---- 撮影(右の列のいちばん下。たたんだときは左の一覧の下) ---------------

        void DrawCaptureControls()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                _settings.ResolveCaptureFrame(_fov, out int cw, out int ch, out _, out string frameTag);
                string tagText = frameTag != null ? $" ({frameTag})" : "";
                GUILayout.Label($"{cw} × {ch}{tagText}  /  {_settings.SuperSampling}x  /  背景: {BackgroundLabel(_settings.Background)}",
                    EditorStyles.miniBoldLabel, GUILayout.MinWidth(10f));
                if (!string.IsNullOrEmpty(_lastSavedPath)) DrawSavedRow();
                else
                {
                    string folder = _settings.ResolvedOutputFolder;
                    string leaf = System.IO.Path.GetFileName(folder.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
                    string shortFolder = string.IsNullOrEmpty(leaf) ? folder : "…/" + leaf;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Label(new GUIContent("保存先: " + shortFolder, folder), EditorStyles.miniLabel, GUILayout.MinWidth(10f));
                        if (GUILayout.Button(new GUIContent("開く", "保存先フォルダを開く\n" + folder), EditorStyles.miniButton, GUILayout.Width(38f)))
                        {
                            System.IO.Directory.CreateDirectory(folder);
                            EditorUtility.RevealInFinder(folder + System.IO.Path.DirectorySeparatorChar);
                        }
                    }
                }

                using (new EditorGUI.DisabledScope(!_studio.Exists))
                {
                    if (_shootStyle == null) _shootStyle = new GUIStyle(GUI.skin.button) { fontStyle = FontStyle.Bold, fontSize = 13 };
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button("撮影", _shootStyle, GUILayout.Height(32f)))
                            NextUpdate.Run(CaptureCurrent);
                        if (GUILayout.Button(new GUIContent("▾", "ほかの撮り方\n透過で撮る(ステッカー用)・紹介シート用に一式撮る・設定資料(三面図)・表情カタログ / EX アイコン"), GUILayout.Width(24f), GUILayout.Height(32f)))
                            ShowCaptureMenu();
                    }
                }
                bool faceMode = _leftTab == LeftTab.Face;
                int selected = faceMode ? _exprGrid.Selection.Count : _grid.Selection.Count;
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(!_studio.Exists))
                    {
                        if (GUILayout.Button(new GUIContent("ステッカー撮影",
                                "背景を自動で透過にして撮影し、白フチステッカーとして開きます\n(フチの太さや色は「ステッカー」タブで調整できます)"),
                                GUILayout.Height(22f)))
                            NextUpdate.Run(CaptureForSticker);
                    }
                    using (new EditorGUI.DisabledScope(!_studio.Exists || selected < 2))
                    {
                        string label = selected < 2 ? "一括撮影" : (faceMode ? $"表情一括({selected})" : $"一括撮影({selected})");
                        string tip = faceMode
                            ? "表情を Ctrl / Shift + クリックで複数選択すると、同じポーズ・カメラのまま順番に一括撮影します"
                            : "ポーズを Ctrl / Shift + クリックで複数選択すると、同じカメラ・背景のまま順番に一括撮影します";
                        if (GUILayout.Button(new GUIContent(label, tip),
                                GUILayout.Height(22f), GUILayout.Width(selected < 2 ? 78f : 96f)))
                            NextUpdate.Run(faceMode ? (Action)BatchCaptureExpressions : BatchCapture);
                    }
                }
            }
        }

        static GUIStyle _shootStyle;

        static string BackgroundLabel(BackgroundMode m)
        {
            switch (m)
            {
                case BackgroundMode.Image: return "画像";
                case BackgroundMode.Skybox: return "Skybox";
                case BackgroundMode.Transparent: return "透過";
                case BackgroundMode.Gradient: return "グラデ";
                case BackgroundMode.StudioWall: return "単色+壁";
                case BackgroundMode.World: return "ワールド";
                default: return "単色";
            }
        }

        // ---- 撮影処理 ------------------------------------------------------------

        bool CheckCaptureSettings(bool applyFrameCrop = true)
        {
            _settings.ResolveCaptureFrame(_fov, out int w, out int h, out _, out _, applyFrameCrop);
            string err = ScreenshotCapturer.Validate(w, h, _settings.SuperSampling);
            if (err != null) { ShowMessage(err, MessageType.Error); return false; }
            long bytes = ScreenshotCapturer.EstimateBytes(w, h, _settings.SuperSampling);
            if (bytes > ScreenshotCapturer.WarnBytes)
            {
                return EditorUtility.DisplayDialog("メモリ使用量の確認",
                    $"この設定ではおよそ {ScreenshotCapturer.FormatBytes(bytes)} のメモリを使います。\nエディタが不安定になる可能性があります。続けますか?",
                    "撮影する", "やめる");
            }
            return true;
        }

        /// <summary>保留中の複製作り直し・ライト同期があれば撮影直前に反映する</summary>
        void EnsureFreshStudioBeforeCapture()
        {
            if (!_target.IsValid) return;
            if (_cloneStale) RebuildClone();
            if (_lightingStale && _studio.Exists)
            {
                _lightingStale = false;
                _sceneVisualVersion++;
                _studio.SyncLighting();
            }
        }

        /// <summary>今の撮影結果に影響する全状態(アバター・ポーズ・表情・カメラ・設定・シーン編集)の指紋</summary>
        string ComputeCaptureStateKey()
        {
            var sb = new System.Text.StringBuilder(512);
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            sb.Append(_sceneVisualVersion).Append('|')
              .Append(_cloneStale ? '1' : '0').Append(_lightingStale ? '1' : '0').Append('|')
              .Append(_orbit.Yaw.ToString("R", ci)).Append(',')
              .Append(_orbit.Pitch.ToString("R", ci)).Append(',')
              .Append(_orbit.Distance.ToString("R", ci)).Append(',')
              .Append(_orbit.Pivot.x.ToString("R", ci)).Append(',')
              .Append(_orbit.Pivot.y.ToString("R", ci)).Append(',')
              .Append(_orbit.Pivot.z.ToString("R", ci)).Append(',')
              .Append(_fov.ToString("R", ci)).Append(',')
              .Append(_settings.AspectOverride.ToString("R", ci)).Append('|');
            var subs = _studio?.Subjects;
            if (subs != null)
            {
                sb.Append(subs.Count).Append(':');
                for (int i = 0; i < subs.Count; i++)
                {
                    var s = subs[i];
                    var p = s.Placement;
                    sb.Append(s.Source?.Root != null ? s.Source.Root.GetInstanceID() : 0).Append(',')
                      .Append(s.Visible ? '1' : '0').Append(',')
                      .Append(p.Right.ToString("R", ci)).Append(',')
                      .Append(p.Forward.ToString("R", ci)).Append(',')
                      .Append(p.Up.ToString("R", ci)).Append(',')
                      .Append(p.Yaw.ToString("R", ci)).Append(',')
                      .Append(s.Clone?.Root != null ? s.Clone.Root.GetInstanceID() : 0).Append(',')
                      .Append(s.Clone != null ? s.Clone.Revision : -1).Append(';');
                }
            }
            sb.Append('|').Append(_settings != null ? _settings.CaptureRenderSignature() : "");
            return sb.ToString();
        }

        /// <summary>最後に保存した写真からスタジオ側(ポーズ・表情・光・背景・カメラ・シーン改変等)が変わっているか</summary>
        bool IsSavedShotStale
        {
            get
            {
                if (string.IsNullOrEmpty(_lastSavedPath) || !System.IO.File.Exists(_lastSavedPath)) return true;
                if (string.IsNullOrEmpty(_lastSavedCaptureKey)) return false;
                if (_cloneStale || _lightingStale) return true;
                if (_captureKeyDirty)
                {
                    _cachedCaptureStateKey = ComputeCaptureStateKey();
                    _captureKeyDirty = false;
                }
                return _cachedCaptureStateKey != _lastSavedCaptureKey;
            }
        }

        void RecordSavedShot(string path)
        {
            _lastSavedPath = path;
            _cachedCaptureStateKey = ComputeCaptureStateKey();
            _lastSavedCaptureKey = _cachedCaptureStateKey;
            _captureKeyDirty = false;
        }

        /// <summary>
        /// 仕上げる・コピー・X の実行前に、最新の編集が未撮影なら自動で今の状態を撮影して _lastSavedPath を更新する。
        /// 撮影済みから変更が無ければそのまま既存の _lastSavedPath を使う。
        /// </summary>
        bool EnsureCurrentShotCaptured()
        {
            if (!IsSavedShotStale) return true;
            if (this == null || !_studio.Exists || !CheckCaptureSettings()) return false;
            try
            {
                string saved = CaptureOnce();
                if (saved == null) return false;
                RecordSavedShot(saved);
                Repaint();
                return true;
            }
            catch (Exception e)
            {
                ShowMessage("撮影に失敗しました: " + e.Message, MessageType.Error);
                Debug.LogException(e);
                return false;
            }
        }

        /// <summary>今の状態で 1 枚撮って保存する。applyFrameCrop = true なら SNS 枠・動画枠の表示そのままの縦横比/画角で撮影</summary>
        string CaptureOnce(bool applyFrameCrop = true)
        {
            EnsureFreshStudioBeforeCapture();
            var cam = _studio.Camera;
            if (cam == null || !_target.IsValid) return null;
            _settings.ResolveCaptureFrame(_fov, out int w, out int h, out float capFov, out _, applyFrameCrop);
            float prevFov = cam.fieldOfView;
            Texture2D tex = null;
            try
            {
                cam.fieldOfView = capFov;
                bool transparent = _settings.Background == BackgroundMode.Transparent;
                using (_studio.BeginRender(_settings, _orbit.Pivot, (float)w / h))
                {
                    tex = ScreenshotCapturer.Render(cam, w, h, _settings.SuperSampling, transparent,
                        (rw, rh) => _studio.Effects.BeforeRender(cam, _settings, rw, rh), rt => _studio.ApplyEffects(rt, _settings));
                }
                CastFileNames(out string avatarName, out string shotName);
                string name = ScreenshotCapturer.MakeFileName(avatarName, shotName, DateTime.Now);
                string saved = ScreenshotCapturer.SavePng(tex, _settings.ResolvedOutputFolder, name);
                WatermarkCapturedFile(saved);
                return saved;
            }
            finally
            {
                cam.fieldOfView = prevFov;
                if (tex != null) DestroyImmediate(tex);
            }
        }

        void CaptureCurrent()
        {
            if (this == null || !CheckCaptureSettings()) return;
            try
            {
                string saved = CaptureOnce();
                if (saved != null)
                {
                    RecordSavedShot(saved);
                    ShowNotification(new GUIContent("保存しました"), 1.5);
                }
            }
            catch (Exception e)
            {
                ShowMessage("撮影に失敗しました: " + e.Message, MessageType.Error);
                Debug.LogException(e);
            }
            Repaint();
        }

        void BatchCapture()
        {
            if (this == null || !CheckCaptureSettings()) return;
            var entries = _library.All.Where(e => _grid.Selection.Contains(e.Guid)).ToList();
            if (entries.Count < 2) return;

            // 終わったら元のポーズ(または解除状態)に戻す
            string prevGuid = _appliedGuid;
            var prevClip = _pose.Clip;
            float prevTime = _pose.Time;
            // 微調整は今のポーズ用なので、ほかのポーズには重ねない。終わったら戻す
            var prevOffsets = OffsetPairs.ToList();
            bool prevMirror = _pose.Mirrored;
            _pose.ClearBoneOffsets();
            _pose.SetMirror(false); // 反転も今のポーズ用(手の形はどのポーズにも当てる)
            int saved = 0;
            string last = null;
            try
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i];
                    if (EditorUtility.DisplayCancelableProgressBar("一括撮影", $"{entry.Name}({i + 1}/{entries.Count})", (float)i / entries.Count))
                        break;
                    var clip = entry.Clip;
                    if (clip == null) continue;
                    if (!_pose.Apply(clip, 0f, out string error)) { ShowMessage(error, MessageType.Warning); break; }
                    _appliedGuid = entry.Guid;
                    string path = CaptureOnce();
                    if (path != null) { last = path; saved++; }
                }
            }
            catch (Exception e)
            {
                ShowMessage("一括撮影に失敗しました: " + e.Message, MessageType.Error);
                Debug.LogException(e);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                if (prevClip != null && _pose.Apply(prevClip, prevTime, out _)) _appliedGuid = prevGuid;
                else ReleasePose(keepAdjustments: true);
                _pose.SetMirror(prevMirror);
                _pose.SetBoneOffsets(prevOffsets);
            }

            if (last != null) RecordSavedShot(last);
            ShowNotification(new GUIContent($"{saved} 枚保存しました"), 2.0);
            Repaint();
        }

        /// <summary>左「表情・目線」タブで複数選択した表情を、今のポーズ・カメラ・表示枠のまま順番に一括撮影する</summary>
        void BatchCaptureExpressions()
        {
            if (this == null || !CheckCaptureSettings()) return;
            var entries = _exprLibrary.All.Where(e => _exprGrid.Selection.Contains(e.Guid)).ToList();
            if (entries.Count < 2) return;

            string prevGuid = _appliedExprGuid;
            var prevClip = _pose.Expression;
            int saved = 0;
            string last = null;
            try
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i];
                    if (EditorUtility.DisplayCancelableProgressBar("表情を一括撮影", $"{entry.Name}({i + 1}/{entries.Count})", (float)i / entries.Count))
                        break;
                    var clip = entry.Clip;
                    if (clip == null) continue;
                    _pose.SetExpression(clip);
                    _appliedExprGuid = entry.Guid;
                    string path = CaptureOnce();
                    if (path != null) { last = path; saved++; }
                }
            }
            catch (Exception e)
            {
                ShowMessage("一括撮影に失敗しました: " + e.Message, MessageType.Error);
                Debug.LogException(e);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                _pose.SetExpression(prevClip);
                _appliedExprGuid = prevGuid;
            }

            if (last != null) RecordSavedShot(last);
            ShowNotification(new GUIContent($"{saved} 枚保存しました"), 2.0);
            Repaint();
        }
    }
}
