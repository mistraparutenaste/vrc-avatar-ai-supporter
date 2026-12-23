using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 撮影用シーン。Hierarchy に出ない「見えない別シーン」(プレビューシーン)に、アバターの複製・撮影カメラ・背景の板・ライトを置く。
    ///
    /// - 元のシーンとアバターには一切触れない(ポーズも複製にだけ当てる → PoseApplier)。
    ///   ポーズ中にアップロードやベイクをしても、元のアバターは元の姿勢のまま
    /// - 撮影用シーンはファイルに保存しない。ウィンドウを閉じると消える
    /// - 複製は元と同じ位置・向きに置く(Scene ビューの視点やカメラプリセットがそのまま使える)
    /// - 照明は元のシーンをまねる:リアルタイムのライトを同じ位置に写し、環境光(Ambient)・Skybox・反射・フォグを写す。
    ///   ライトマップ・ライトプローブなど焼き込んだ照明は写せない(リアルタイムのライトが 1 つも無いときは既定のライトを置く)
    /// - 「このツールのライト」を選ぶと、元のシーンのライトの代わりにキー・フィル・リムの 3 灯と環境光を使う。
    ///   向きはカメラから見た角度で決めるので、カメラを回しても同じ当たり方になる
    /// - 背景(単色・画像・Skybox・透過)はこの撮影カメラにだけ反映する
    /// - 「床に影を落とす」なら、足元に影だけを受ける床を置く(→ ShadowFloor)
    /// - 演出の粒(→ ParticleField)は 2 層。見えている全員のまわり・手前・奥に、カメラから見て並べる
    /// - 背景の「グラデ」は、画面を覆う板を被写体の奥に置く(→ FxTextures.Gradient)
    /// - 被写体は 1〜4 人(→ StudioSubject)。同じアバターを何人入れてもよい。置き場所は ① の元のアバターの足元(ステージ)が基準。
    ///   1 人で置き場所が 0 なら、① は元のアバターと同じ位置・向き(v0.9 と同じ)。ライト・背景・影・効果は全員で共有
    /// </summary>
    public sealed class StudioSceneManager : IDisposable
    {
        /// <summary>v0.2 までシーンに作っていた撮影用オブジェクトの名前(移行・削除用)</summary>
        public const string LegacyRootName = "_PhotoStudio";
        const string LegacyCameraName = "StudioCamera";
        public const float DefaultFov = 30f;
        public const int MaxSubjects = 4;

        Scene _scene;
        GameObject _root;
        Camera _camera;
        MeshRenderer _backdrop;
        Material _backdropMaterial;
        Skybox _skybox;
        readonly List<StudioSubject> _subjects = new List<StudioSubject>();
        int _active;
        readonly List<GameObject> _lights = new List<GameObject>();

        // 元のシーンから写した照明
        SphericalHarmonicsL2 _ambientProbe;
        Material _sceneSkybox;
        Cubemap _reflection;
        float _reflectionIntensity = 1f;
        bool _fog;
        Color _fogColor;
        FogMode _fogMode;
        float _fogDensity, _fogStart, _fogEnd;
        bool _lightingCaptured;

        // このツールのライト
        bool _toolLights;
        Light _key, _fill, _rim;

        public Camera Camera => _camera;

        /// <summary>被写界深度・色の調整などの効果</summary>
        public readonly PostEffects Effects = new PostEffects();

        /// <summary>影だけを受ける床</summary>
        public readonly ShadowFloor Floor = new ShadowFloor();

        /// <summary>光と影を受けるミニスタジオ背景(R 付きホリゾント壁)</summary>
        public readonly StudioCyclorama Cyclorama = new StudioCyclorama();

        /// <summary>鏡面・水面リフレクション床</summary>
        public readonly ReflectionFloor Reflection = new ReflectionFloor();

        /// <summary>背景の「ワールド」(ワールド用のシーンを撮影用シーンに読み込む)</summary>
        public readonly WorldBackdrop World = new WorldBackdrop();

        /// <summary>元のシーンから取得した Skybox マテリアル(背景色自動馴染み用)</summary>
        public Material SceneSkybox => _sceneSkybox;

        /// <summary>体の陰(トゥーンシェーダーの影色)を複製にだけ濃くする</summary>
        public readonly ToonShadeOverride Shade = new ToonShadeOverride();

        /// <summary>演出の粒(層 1・層 2)</summary>
        public readonly ParticleField Fx1 = new ParticleField(), Fx2 = new ParticleField();

        // ---- 動画(→ PhotoStudioWindow.Video)。既定では何もしない ----

        /// <summary>このツールのライト(と自分で決める床の影)の向きを、この左右の角度のカメラで決める(null = 今のカメラ)。カメラが回り込む動画用</summary>
        public float? LightYawLock;
        /// <summary>シーンのライトを、LightTurnCenter のまわりにこの角度(度)だけ回す。アバターが回る動画用</summary>
        public float LightYawOffset;
        public Vector3 LightTurnCenter;
        /// <summary>粒を動かす時刻(Animate が false なら写真と同じ並び)</summary>
        public FxTimeInfo FxTime;
        /// <summary>粒を並べる枠を固定する(カメラが回り込む動画用)。LockFxFrameNow で今のカメラの枠を覚える</summary>
        public bool FxFrameLocked => _lockedFrame.HasValue;
        FxFrame? _lockedFrame;

        public struct FxTimeInfo
        {
            public bool Animate;
            public float Time, Period;
            public int GrainFrame; // 粒子感をコマごとに変える(0 = 写真と同じ)
        }

        /// <summary>今のカメラ・被写体で、粒を並べる枠を覚えて固定する(aspect は書き出しの縦横比)</summary>
        public void LockFxFrameNow(float aspect)
        {
            if (_camera == null) return;
            _visibleBuffer.Clear();
            _visibleBuffer.AddRange(VisibleClones);
            _lockedFrame = MakeFxFrame(aspect);
        }

        /// <summary>動画の設定(ライトの固定・回転、粒の時刻・枠の固定)をやめて、写真と同じにする</summary>
        public void ClearVideoState()
        {
            LightYawLock = null;
            LightYawOffset = 0f;
            FxTime = default;
            _lockedFrame = null;
            ApplySceneLightTurn();
        }

        /// <summary>ライトの向きを決めるカメラの左右の角度</summary>
        float LightingYaw => LightYawLock ?? (_camera != null ? _camera.transform.eulerAngles.y : 0f);

        /// <summary>元のシーンから写したライトの、写した時点の位置・向き(アバターが回る動画で回すため)</summary>
        readonly Dictionary<GameObject, (Vector3 pos, Quaternion rot)> _lightBase = new Dictionary<GameObject, (Vector3, Quaternion)>();
        float _appliedLightTurn;

        void ApplySceneLightTurn()
        {
            float offset = _toolLights ? 0f : LightYawOffset;
            if (Mathf.Approximately(offset, _appliedLightTurn) && Mathf.Approximately(offset, 0f)) return;
            var turn = Quaternion.AngleAxis(offset, Vector3.up);
            foreach (var go in _lights)
            {
                if (go == null || !_lightBase.TryGetValue(go, out var b)) continue;
                go.transform.SetPositionAndRotation(LightTurnCenter + turn * (b.pos - LightTurnCenter), turn * b.rot);
            }
            _appliedLightTurn = offset;
        }

        /// <summary>直近の描画での光の演出の値(光源の画面上の位置など)</summary>
        public PostEffects.LightFxInfo LightFx { get; private set; }
        bool _floorErrorLogged;
        bool _dramaErrorLogged;
        bool _thumbnailPass;

        /// <summary>
        /// ピントを合わせる距離(カメラの向きに沿った m)。「顔に合わせる」なら複製の両目の間(なければ頭の少し上)
        /// </summary>
        public float FocusDistance(StudioSettings s)
        {
            if (_camera == null) return s.DofDistance;
            var clone = Clone;
            if (s.DofFocus == 1 || clone == null || !clone.IsValid) return s.DofDistance;
            var t = clone.Target;
            var le = t.GetBone(HumanBodyBones.LeftEye);
            var re = t.GetBone(HumanBodyBones.RightEye);
            var head = t.GetBone(HumanBodyBones.Head);
            Vector3 p;
            if (le != null && re != null) p = (le.position + re.position) * 0.5f;
            else if (head != null) p = head.position + head.up * 0.08f;
            else return s.DofDistance;
            var camT = _camera.transform;
            return Mathf.Max(0.05f, Vector3.Dot(p - camT.position, camT.forward));
        }

        /// <summary>描き終えた target に効果をかける(BeginRender のスコープの中で、Render の後に呼ぶ)</summary>
        public void ApplyEffects(RenderTexture target, StudioSettings s) => ApplyEffects(target, s, Effects);

        /// <summary>effects を使って効果をかける(雰囲気のサムネイルなど、プレビューと別の大きさで描くとき)</summary>
        public void ApplyEffects(RenderTexture target, StudioSettings s, PostEffects effects) => effects.Apply(target, s, FocusDistance(s), LightFx);

        /// <summary>
        /// s の見た目で、今のカメラから rt に描く(効果も含む)。ユーザーの設定は変えない。雰囲気スタジオのサムネイル用
        /// </summary>
        public void RenderLook(StudioSettings s, Vector3 pivot, RenderTexture rt, PostEffects effects)
        {
            var cam = _camera;
            if (cam == null || rt == null) return;
            var prev = cam.targetTexture;
            var prevActive = RenderTexture.active;
            bool prevThumb = _thumbnailPass;
            _thumbnailPass = true;
            try
            {
                using (BeginRender(s, pivot, s.OutputAspect))
                {
                    effects.BeforeRender(cam, s, rt.width, rt.height);
                    cam.targetTexture = rt;
                    cam.aspect = (float)rt.width / rt.height;
                    cam.Render();
                    cam.targetTexture = prev;
                    ApplyEffects(rt, s, effects);
                }
            }
            finally
            {
                _thumbnailPass = prevThumb;
                cam.targetTexture = prev;
                cam.ResetAspect();
                RenderTexture.active = prevActive;
            }
        }
        public bool Exists => _camera != null && Clone != null && Clone.IsValid;

        /// <summary>選んでいる被写体の撮影用の複製(ポーズはこちらに当てる)</summary>
        public AvatarClone Clone => Active?.Clone;

        // ---- 被写体 --------------------------------------------------------------

        /// <summary>被写体(1〜4 人)。0 番目(①)の元のアバターの足元がステージ(配置の基準)</summary>
        public IReadOnlyList<StudioSubject> Subjects => _subjects;

        /// <summary>選んでいる被写体の番号(いなければ -1)</summary>
        public int ActiveIndex
        {
            get => _subjects.Count == 0 ? -1 : Mathf.Clamp(_active, 0, _subjects.Count - 1);
            set => _active = Mathf.Clamp(value, 0, Mathf.Max(0, _subjects.Count - 1));
        }

        /// <summary>選んでいる被写体(いなければ null)</summary>
        public StudioSubject Active => _subjects.Count == 0 ? null : _subjects[ActiveIndex];

        /// <summary>見えている被写体の複製(撮影に写るもの)</summary>
        public IEnumerable<AvatarClone> VisibleClones
        {
            get
            {
                foreach (var sub in _subjects)
                    if (sub.Visible && sub.IsValid) yield return sub.Clone;
            }
        }

        /// <summary>見えている被写体の数</summary>
        public int VisibleCount { get { int n = 0; foreach (var sub in _subjects) if (sub.Visible && sub.IsValid) n++; return n; } }

        /// <summary>どれかの被写体のポーズ・表情などが変わったとき</summary>
        public event Action PoseChanged;

        /// <summary>ステージ:① の元のアバターの足元(位置と水平の向き)。被写体の置き場所と、空間に置く背景の基準</summary>
        public Pose Stage
        {
            get
            {
                var first = _subjects.Count > 0 ? _subjects[0].Clone : null;
                return first != null && first.Source != null ? first.SourceGround : new Pose(Vector3.zero, Quaternion.identity);
            }
        }

        /// <summary>
        /// 被写体を加える。作れなかった・もう 4 人いるときは null。初めての被写体なら撮影用シーンも用意する
        /// </summary>
        public StudioSubject AddSubject(AvatarTarget source, SubjectPlacement placement = default)
        {
            if (_subjects.Count >= MaxSubjects || source == null || !source.IsValid) return null;
            EnsureScene();
            var sub = new StudioSubject { Source = source, Placement = placement };
            sub.Clone = AvatarClone.Create(source, _scene, atOrigin: false, "PhotoStudio_Avatar");
            if (sub.Clone == null) { sub.Dispose(); return null; }
            sub.Pose.Changed += OnSubjectPoseChanged;
            _subjects.Add(sub);
            PlaceAll();
            sub.Pose.Resample();
            if (_subjects.Count == 1) SyncLighting();
            return sub;
        }

        void OnSubjectPoseChanged() => PoseChanged?.Invoke();

        /// <summary>i 番目の被写体を外す</summary>
        public void RemoveSubject(int i)
        {
            if (i < 0 || i >= _subjects.Count) return;
            var sub = _subjects[i];
            _subjects.RemoveAt(i);
            sub.Pose.Changed -= OnSubjectPoseChanged;
            sub.Dispose();
            if (_active >= _subjects.Count) _active = Mathf.Max(0, _subjects.Count - 1);
            if (i == 0) { PlaceAll(); SyncLighting(); } // ステージ(①)が替わった
        }

        /// <summary>全員を外す</summary>
        public void ClearSubjects()
        {
            for (int i = _subjects.Count - 1; i >= 0; i--) RemoveSubject(i);
            _active = 0;
        }

        /// <summary>被写体の並びを入れ替える(from 番目を to 番目へ)</summary>
        public void MoveSubject(int from, int to)
        {
            if (from < 0 || from >= _subjects.Count || to < 0 || to >= _subjects.Count || from == to) return;
            var activeSub = Active;
            var sub = _subjects[from];
            _subjects.RemoveAt(from);
            _subjects.Insert(to, sub);
            _active = _subjects.IndexOf(activeSub);
            PlaceAll();
            if (from == 0 || to == 0) SyncLighting();
        }

        /// <summary>
        /// i 番目の被写体の複製を、元のアバター(source。null なら今のまま)から作り直す。ポーズなどの状態は残して当て直す
        /// </summary>
        public bool RebuildSubject(int i, AvatarTarget source = null)
        {
            if (i < 0 || i >= _subjects.Count) return false;
            var sub = _subjects[i];
            if (source != null) sub.Source = source;
            sub.Clone?.Dispose();
            sub.Clone = null;
            if (sub.Source == null || !sub.Source.IsValid) return false;
            EnsureScene();
            sub.Clone = AvatarClone.Create(sub.Source, _scene, atOrigin: false, "PhotoStudio_Avatar");
            if (sub.Clone == null) return false;
            PlaceAll(); // ① を作り直したらステージが動いたかもしれない
            sub.Clone.Visible = sub.Visible;
            sub.Pose.Resample();
            if (i == 0) SyncLighting();
            return true;
        }

        /// <summary>i 番目の被写体の置き場所を決める</summary>
        public void SetPlacement(int i, SubjectPlacement placement)
        {
            if (i < 0 || i >= _subjects.Count) return;
            _subjects[i].Placement = placement;
            if (i == 0) PlaceAll();
            else Place(_subjects[i]);
        }

        /// <summary>i 番目の被写体を見せる・隠す</summary>
        public void SetVisible(int i, bool visible)
        {
            if (i < 0 || i >= _subjects.Count) return;
            var sub = _subjects[i];
            sub.Visible = visible;
            if (sub.Clone == null) return;
            sub.Clone.Visible = visible;
            if (visible) sub.Pose.Resample(); // 隠している間は当て直していない
        }

        /// <summary>全員をステージからの置き場所へ置き直す(① の元のアバターが動いたときにも呼ぶ)</summary>
        public void PlaceAll()
        {
            foreach (var sub in _subjects) Place(sub);
        }

        void Place(StudioSubject sub)
        {
            if (sub.Clone == null) return;
            var before = sub.Clone.Root.transform.rotation;
            sub.Clone.PlaceAt(sub.Placement.ToWorld(Stage));
            // 揺らしているとき、向きが変わったら風の当たり方が変わるので計算し直す(位置だけなら床ごと動くのでそのまま)
            if (sub.Pose.SwayActive && sub.Visible && Quaternion.Angle(before, sub.Clone.Root.transform.rotation) > 0.01f) sub.Pose.Resample();
        }

        /// <summary>見えている全員の Humanoid(構図の計算用)。選んでいる人を先頭にはしない(並び順)</summary>
        public List<AvatarTarget> VisibleTargets()
        {
            var list = new List<AvatarTarget>();
            foreach (var c in VisibleClones) list.Add(c.Target);
            return list;
        }

        /// <summary>
        /// 撮影カメラを動かす前に呼ぶ Undo の記録先。カメラは撮影用シーン(保存されない)にあるので、
        /// 位置はウィンドウ側の状態(OrbitCameraController・画角)として Undo する
        /// </summary>
        public Action<string> CameraUndoRecorder;

        /// <summary>撮影カメラの変更を Undo に記録する</summary>
        public void RecordCameraUndo(string label) => CameraUndoRecorder?.Invoke(label);

        /// <summary>撮影用シーン(テスト用)</summary>
        public Scene Scene => _scene;

        /// <summary>撮影用に写したライトの数(テスト用)</summary>
        public int LightCount => _lights.Count;

        /// <summary>
        /// source の撮影用シーンを用意する。複製を作り直し、照明を写す。カメラは残す。成功したら true。
        /// </summary>
        public bool Build(AvatarTarget source)
        {
            EnsureScene();
            // 1 人用:被写体を source の 1 人だけにする(① がいれば、その状態のまま作り直す)
            while (_subjects.Count > 1) RemoveSubject(_subjects.Count - 1);
            _active = 0;
            if (source == null || !source.IsValid)
            {
                ClearSubjects();
                return false;
            }
            if (_subjects.Count == 0) return AddSubject(source) != null;
            bool ok = RebuildSubject(0, source);
            SyncLighting();
            return ok;
        }

        void EnsureScene()
        {
            if (_scene.IsValid() && _root != null) return;
            _scene = EditorSceneManager.NewPreviewScene();
            _root = EditorUtility.CreateGameObjectWithHideFlags("PhotoStudio", HideFlags.HideAndDontSave);
            SceneManager.MoveGameObjectToScene(_root, _scene);

            var camGo = EditorUtility.CreateGameObjectWithHideFlags("StudioCamera", HideFlags.HideAndDontSave);
            camGo.transform.SetParent(_root.transform, false);
            var cam = camGo.AddComponent<Camera>();
            cam.enabled = false;            // このツールが Render() したときだけ描く
            cam.scene = _scene;             // 撮影用シーンだけを描く
            cam.fieldOfView = DefaultFov;
            cam.nearClipPlane = 0.01f;
            cam.farClipPlane = 1000f;
            cam.allowHDR = false;           // ARGB32 に直接描いてアルファを保つため
            cam.allowMSAA = true;
            cam.clearFlags = CameraClearFlags.SolidColor;
            _skybox = camGo.AddComponent<Skybox>();
            _skybox.enabled = false;
            _camera = cam;
        }

        // ---- 照明 ----------------------------------------------------------------

        /// <summary>元のシーンの照明を写し直す(ライト・環境光が変わったときに呼ぶ)</summary>
        public void SyncLighting()
        {
            if (_root == null) return;
            foreach (var go in _lights) if (go != null) Object.DestroyImmediate(go);
            _lights.Clear();
            _lightBase.Clear();
            _appliedLightTurn = 0f;
            _key = _fill = _rim = null;
            var source = _subjects.Count > 0 ? _subjects[0].Clone?.Source : null;
            if (source == null) return;

            if (_toolLights)
            {
                _key = AddToolLight("KeyLight", true);
                _fill = AddToolLight("FillLight", false);
                _rim = AddToolLight("RimLight", false);
            }
            else foreach (var light in Object.FindObjectsOfType<Light>())
            {
                if (light == null || !light.enabled || !light.gameObject.activeInHierarchy) continue;
                if (light.gameObject.scene != source.scene) continue;
                if (light.transform.IsChildOf(source.transform)) continue;   // アバター内のライトは複製に含まれている
                if (light.lightmapBakeType == LightmapBakeType.Baked) continue; // 焼き込み専用のライトは、動くものを照らさない
                AddLight(light);
            }
            if (_lights.Count == 0) AddDefaultLight();

            // 環境光などは、元のシーンがアクティブなシーンのときだけ読める(RenderSettings はアクティブなシーンのもの)
            if (SceneManager.GetActiveScene() == source.scene || !_lightingCaptured)
            {
                _ambientProbe = RenderSettings.ambientProbe;
                _sceneSkybox = RenderSettings.skybox;
                _reflection = (RenderSettings.defaultReflectionMode == DefaultReflectionMode.Custom
                    ? RenderSettings.customReflectionTexture : ReflectionProbe.defaultTexture) as Cubemap;
                _reflectionIntensity = RenderSettings.reflectionIntensity;
                _fog = RenderSettings.fog;
                _fogColor = RenderSettings.fogColor;
                _fogMode = RenderSettings.fogMode;
                _fogDensity = RenderSettings.fogDensity;
                _fogStart = RenderSettings.fogStartDistance;
                _fogEnd = RenderSettings.fogEndDistance;
                _lightingCaptured = true;
            }
        }

        void AddLight(Light src)
        {
            var go = EditorUtility.CreateGameObjectWithHideFlags("Light", HideFlags.HideAndDontSave);
            go.transform.SetParent(_root.transform, false);
            go.transform.SetPositionAndRotation(src.transform.position, src.transform.rotation);
            go.transform.localScale = src.transform.lossyScale;
            var light = go.AddComponent<Light>();
            EditorUtility.CopySerialized(src, light);
            light.lightmapBakeType = LightmapBakeType.Realtime;
            _lights.Add(go);
            _lightBase[go] = (go.transform.position, go.transform.rotation);
        }

        Light AddToolLight(string name, bool shadows)
        {
            var go = EditorUtility.CreateGameObjectWithHideFlags(name, HideFlags.HideAndDontSave);
            go.transform.SetParent(_root.transform, false);
            var light = go.AddComponent<Light>();
            light.type = LightType.Directional;
            light.shadows = shadows ? LightShadows.Soft : LightShadows.None;
            _lights.Add(go);
            return light;
        }

        /// <summary>このツールのライトの向き・強さ・色を、設定とカメラの向きから決める</summary>
        void UpdateToolLights(StudioSettings s)
        {
            if (_key == null || _camera == null) return;
            float yaw = LightingYaw;
            // 平行光源は forward の向きへ照らす。カメラの向き(yaw)= カメラ側から照らす。side を引くと右から、足すと左から
            _key.transform.rotation = Quaternion.Euler(s.KeyHeight, yaw - s.KeySide, 0f);
            _key.intensity = s.KeyIntensity;
            _key.color = s.KeyColor;
            _key.shadows = s.Shadows ? LightShadows.Soft : LightShadows.None;
            _key.shadowStrength = s.BodyShadowStrength;
            // 影の輪郭は影の地図の細かさで決める(粗いほど、Soft の影の縁がぼける)
            _key.shadowResolution = s.BodyShadowEdge == 0 ? LightShadowResolution.VeryHigh
                : s.BodyShadowEdge == 1 ? LightShadowResolution.High : LightShadowResolution.Low;
            _fill.transform.rotation = Quaternion.Euler(10f, yaw + s.KeySide * 0.8f, 0f);
            _fill.intensity = s.FillIntensity;
            _fill.color = new Color(0.9f, 0.93f, 1f);
            _rim.transform.rotation = Quaternion.Euler(20f, yaw + 180f + s.KeySide * 0.5f, 0f); // 後ろからカメラの方へ
            _rim.intensity = s.RimIntensity;
            _rim.color = s.RimColor;
        }

        void AddDefaultLight()
        {
            var go = EditorUtility.CreateGameObjectWithHideFlags("DefaultLight", HideFlags.HideAndDontSave);
            go.transform.SetParent(_root.transform, false);
            go.transform.rotation = Quaternion.Euler(40f, -30f, 0f);
            var light = go.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 0.9f;
            light.color = new Color(1f, 0.98f, 0.96f);
            light.shadows = LightShadows.Soft;
            light.shadowStrength = 0.35f;
            _lights.Add(go);
            _lightBase[go] = (go.transform.position, go.transform.rotation);
        }

        // ---- 描画 ----------------------------------------------------------------

        /// <summary>
        /// 背景設定と照明を反映し、描画が終わったら元に戻すスコープを返す。
        /// using (studio.BeginRender(...)) { camera.Render(); } の形で使う。
        /// </summary>
        public RenderScope BeginRender(StudioSettings s, Vector3 pivot, float aspect)
        {
            if (_camera == null) return default;
            var cam = _camera;
            bool showBackdrop = false;
            Material skybox = _sceneSkybox;
            bool tool = s.LightingMode == 1;
            bool world = s.Background == BackgroundMode.World;
            try { World.Update(_scene, s, Stage, tool); }
            catch (Exception e)
            {
                if (!_worldErrorLogged) Debug.LogWarning("[SNAP] ワールドを置けませんでした: " + e.Message);
                _worldErrorLogged = true;
            }
            world &= World.Loaded;

            switch (s.Background)
            {
                case BackgroundMode.SolidColor:
                    SetClear(cam, CameraClearFlags.SolidColor, WithAlpha(s.BackgroundColor, 1f));
                    if (_skybox.enabled) _skybox.enabled = false;
                    break;

                case BackgroundMode.Image:
                    SetClear(cam, CameraClearFlags.SolidColor, WithAlpha(s.BackgroundColor, 1f));
                    if (_skybox.enabled) _skybox.enabled = false;
                    var tex = s.LoadBackgroundTexture();
                    if (tex != null)
                    {
                        PlaceBackdrop(tex, s, pivot, aspect);
                        showBackdrop = true;
                    }
                    break;

                case BackgroundMode.Skybox:
                    SetClear(cam, CameraClearFlags.Skybox, WithAlpha(s.BackgroundColor, 1f));
                    var mat = s.LoadSkybox();
                    // 指定したマテリアルはカメラの Skybox に使う。未指定なら元のシーンの Skybox
                    if (mat != null) { if (_skybox.material != mat) _skybox.material = mat; if (!_skybox.enabled) _skybox.enabled = true; }
                    else if (_skybox.enabled) _skybox.enabled = false;
                    break;

                case BackgroundMode.Transparent:
                    SetClear(cam, CameraClearFlags.SolidColor, new Color(0f, 0f, 0f, 0f));
                    if (_skybox.enabled) _skybox.enabled = false;
                    break;

                case BackgroundMode.Gradient:
                    SetClear(cam, CameraClearFlags.SolidColor, WithAlpha(s.GradBottom, 1f));
                    if (_skybox.enabled) _skybox.enabled = false;
                    PlaceGradient(s, pivot, aspect);
                    showBackdrop = true;
                    break;

                case BackgroundMode.StudioWall:
                    SetClear(cam, CameraClearFlags.SolidColor, WithAlpha(s.StudioWallColor, 1f));
                    if (_skybox.enabled) _skybox.enabled = false;
                    break;

                case BackgroundMode.World:
                    // 空はワールドの Skybox(照明設定の Skybox として描く。無ければ余白の色)
                    if (world && World.Skybox != null) { skybox = World.Skybox; SetClear(cam, CameraClearFlags.Skybox, WithAlpha(s.BackgroundColor, 1f)); }
                    else SetClear(cam, CameraClearFlags.SolidColor, WithAlpha(s.BackgroundColor, 1f));
                    if (_skybox.enabled) _skybox.enabled = false;
                    break;
            }

            if (_backdrop != null) _backdrop.enabled = showBackdrop;

            if (tool != _toolLights) { _toolLights = tool; SyncLighting(); }
            // ワールドで「シーンのライト」なら、元のシーンから写したライトの代わりにワールドのライトでアバターを照らす
            bool useWorldLights = world && !tool && World.HasLights;
            foreach (var go in _lights) if (go != null && go.activeSelf == useWorldLights) go.SetActive(!useWorldLights);
            if (tool) UpdateToolLights(s);
            else ApplySceneLightTurn();
            var ambient = _ambientProbe;
            if (tool)
            {
                ambient = new SphericalHarmonicsL2();
                ambient.AddAmbientLight(s.AmbientColor);
            }

            // 撮影用シーンの照明設定に切り替える(元のシーンの設定は変えない。スコープの終わりで戻る)
            Unsupported.SetOverrideLightingSettings(_scene);
            RenderSettings.ambientMode = AmbientMode.Custom;
            RenderSettings.ambientProbe = ambient;
            RenderSettings.skybox = skybox;
            if (_reflection != null)
            {
                RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
                RenderSettings.customReflectionTexture = _reflection;
            }
            RenderSettings.reflectionIntensity = _reflectionIntensity;
            RenderSettings.fog = _fog && !tool;
            RenderSettings.fogColor = _fogColor;
            RenderSettings.fogMode = _fogMode;
            RenderSettings.fogDensity = _fogDensity;
            RenderSettings.fogStartDistance = _fogStart;
            RenderSettings.fogEndDistance = _fogEnd;

            _visibleBuffer.Clear();
            _visibleBuffer.AddRange(VisibleClones);
            Shade.Apply(_visibleBuffer, s);

            // ワールドの焼き込んだ照明を、描く間だけ入れる(RenderScope の終わりで戻す)
            var lightmapSwap = world ? World.BeginLightmaps() : default;
            try
            {
                if (world && s.WorldAmbient > 0.001f && _visibleBuffer.Count > 0)
                {
                    var at = BodyBounds().center;
                    if (World.NeedsAmbient(at))
                    {
                        RenderSettings.skybox = skybox;
                        World.ComputeAmbient(_scene, at, AmbientHides());
                    }
                    if (World.AmbientValid)
                        ambient = World.Ambient * s.WorldAmbient;
                }
            }
            catch (Exception e)
            {
                if (!_worldErrorLogged) Debug.LogWarning("[SNAP] ワールドの光をアバターに当てられませんでした: " + e.Message);
                _worldErrorLogged = true;
            }

            if (s.ReflectionOn && s.ReflectionBounce && !(s.Background == BackgroundMode.Transparent && s.ReflectionTransparent == 1))
            {
                // 床からの照り返し:SH 下半球へ床色をうっすら加算(ライト枠・ドローコール消費ゼロ)
                var fc = s.ReflectionColor;
                float fl = fc.r * 0.2126f + fc.g * 0.7152f + fc.b * 0.0722f;
                var bounce = Color.Lerp(fc, Color.white, 0.25f) * Mathf.Lerp(0.16f, 0.34f, fl);
                ambient.AddDirectionalLight(Vector3.down, bounce, 0.45f * Mathf.Clamp01(s.ReflectionStrength));
            }
            RenderSettings.ambientProbe = ambient;

            try
            {
                var shadowDir = ShadowLightDirection(s, tool);
                bool studioWall = s.Background == BackgroundMode.StudioWall;
                try
                {
                    Floor.Update(_scene, _visibleBuffer, Stage.position.y, s, shadowDir,
                        forceCompute: studioWall, renderFloor: !studioWall,
                        FloorHides(world));
                }
                catch (Exception e)
                {
                    // 床の影が作れなくても、撮影そのものは続ける
                    if (!_floorErrorLogged) Debug.LogWarning("[SNAP] 床の影を作れませんでした: " + e.Message);
                    _floorErrorLogged = true;
                }

                float floorY = (s.FloorShadow || studioWall) && _visibleBuffer.Count > 0
                    ? Floor.FloorY
                    : EstimateGroundY(s);
                Vector3 center = _visibleBuffer.Count > 0 ? BodyBounds().center : Stage.position;
                float dramaPhase = FxTime.Animate && FxTime.Period > 1e-4f
                    ? Mathf.Repeat(FxTime.Time / FxTime.Period, 1f) * Mathf.PI * 2f
                    : 0f;

                try
                {
                    Cyclorama.Update(_scene, s, _camera, Stage, center, floorY, shadowDir,
                        WallMainLightColor(s, tool), WallAmbientColor(s, tool, ambient), Floor, alreadyLinear: true);
                    Reflection.Update(_scene, _camera, _skybox, s, aspect, center, floorY, dramaPhase, false, _thumbnailPass, Floor.FloorRenderer);
                }
                catch (Exception e)
                {
                    if (!_dramaErrorLogged) Debug.LogWarning("[SNAP] スタジオ壁・反射床を作れませんでした: " + e.Message);
                    _dramaErrorLogged = true;
                }

                try { UpdateFx(s, aspect, tool, ambient, shadowDir, center, floorY, dramaPhase); }
                catch (Exception e)
                {
                    // 演出が作れなくても、撮影そのものは続ける
                    if (!_fxErrorLogged) Debug.LogWarning("[SNAP] 演出を作れませんでした: " + e.Message);
                    _fxErrorLogged = true;
                }
            }
            catch
            {
                WorldBackdrop.EndLightmaps(lightmapSwap);
                throw;
            }
            return new RenderScope(showBackdrop ? _backdrop : null, true, lightmapSwap);
        }

        bool _worldErrorLogged;
        Renderer[] _floorHides = Array.Empty<Renderer>();
        IReadOnlyList<Renderer> _floorHidesWorld;

        /// <summary>影の地図を描くときに隠す物:背景の板・スタジオ壁・反射床と、ワールド</summary>
        Renderer[] FloorHides(bool world)
        {
            var w = world ? World.Renderers : null;
            if (_floorHides.Length < 3 || _floorHides[0] != _backdrop || _floorHides[1] != Cyclorama.Renderer || _floorHides[2] != Reflection.Renderer
                || !ReferenceEquals(_floorHidesWorld, w))
            {
                var list = new List<Renderer> { _backdrop, Cyclorama.Renderer, Reflection.Renderer };
                if (w != null) list.AddRange(w);
                _floorHides = list.ToArray();
                _floorHidesWorld = w;
            }
            return _floorHides;
        }

        /// <summary>ワールドの環境光を作るときに隠す物:アバター・床の影・スタジオ壁・反射床・背景の板・パーティクル</summary>
        List<Renderer> AmbientHides()
        {
            var list = new List<Renderer>();
            foreach (var c in _visibleBuffer)
                if (c != null && c.Root != null) list.AddRange(c.Root.GetComponentsInChildren<Renderer>(true));
            if (Floor.FloorRenderer != null) list.Add(Floor.FloorRenderer);
            if (Cyclorama.Renderer != null) list.Add(Cyclorama.Renderer);
            if (Reflection.Renderer != null) list.Add(Reflection.Renderer);
            if (_backdrop != null) list.Add(_backdrop);
            if (Fx1.Renderer != null) list.Add(Fx1.Renderer);
            if (Fx2.Renderer != null) list.Add(Fx2.Renderer);
            return list;
        }

        readonly List<AvatarClone> _visibleBuffer = new List<AvatarClone>();
        bool _fxErrorLogged;

        // ---- 演出 ----------------------------------------------------------------

        /// <summary>粒を並べ直し、光の演出・SP7 ドラマ演出の情報を決める(BeginRender の中で、ライトと床が決まった後)</summary>
        void UpdateFx(StudioSettings s, float aspect, bool tool, SphericalHarmonicsL2 ambient, Vector3 shadowDir, Vector3 center, float floorY, float dramaPhase)
        {
            bool transparent = s.Background == BackgroundMode.Transparent;
            bool show = !(transparent && s.FxTransparent == 1);
            bool keep = transparent && s.FxTransparent == 0;
            bool any = s.HasParticles && _visibleBuffer.Count > 0;
            FxFrame frame = default;
            if (any || s.HasLightFx) frame = _lockedFrame ?? MakeFxFrame(aspect);
            if (FxTime.Animate)
            {
                frame.Animate = true;
                frame.Time = FxTime.Time;
                frame.Period = FxTime.Period;
            }
            if (any)
            {
                var tint = ParticleLightTint(s, tool, ambient);
                Fx1.Update(_scene, s.Fx1, frame, tint, keep, show);
                Fx2.Update(_scene, s.Fx2, frame, tint, keep, show);
            }
            else
            {
                Fx1.Update(_scene, null, frame, Color.white, false, false);
                Fx2.Update(_scene, null, frame, Color.white, false, false);
            }

            var info = new PostEffects.LightFxInfo
            {
                KeepAlpha = keep && show,
                GrainFrame = FxTime.GrainFrame,
                DramaValid = true,
                FloorY = floorY,
                FogPhase = dramaPhase,
                KeepDramaAlpha = keep && show,
            };
            float subFar = (s.HasLightFx || s.HasGobo || s.HasFog) ? SubjectFarDepth() : 0f;
            if (s.HasLightFx)
            {
                info.LightUv = LightScreenPosition(s, aspect, tool);
                info.SubjectFar = subFar;
            }
            if (s.HasGobo || s.HasFog)
            {
                Vector3 gFwd = s.GoboDirMode == 1 ? _camera.transform.forward : shadowDir;
                if (gFwd.sqrMagnitude < 1e-6f) gFwd = _camera.transform.forward;
                gFwd.Normalize();
                Vector3 refUp = Mathf.Abs(Vector3.Dot(gFwd, Vector3.up)) > 0.98f ? Vector3.forward : Vector3.up;
                Vector3 right0 = Vector3.Cross(refUp, gFwd).normalized;
                Vector3 up0 = Vector3.Cross(gFwd, right0).normalized;
                float rad = s.GoboRotation * Mathf.Deg2Rad;
                float cs = Mathf.Cos(rad), sn = Mathf.Sin(rad);
                info.GoboRight = right0 * cs + up0 * sn;
                info.GoboUp = -right0 * sn + up0 * cs;
                info.GoboOrigin = center;

                if (s.Background == BackgroundMode.StudioWall)
                    info.GoboMaxDepth = Mathf.Max(subFar, 4f) + s.StudioWallDistance + 14f;
                else if (s.Background == BackgroundMode.Gradient || s.Background == BackgroundMode.Image)
                    info.GoboMaxDepth = subFar > 0f ? subFar + 0.35f : _camera.farClipPlane * 0.9f;
                else
                    info.GoboMaxDepth = _camera.farClipPlane * 0.9f;
            }
            if (!show) { info.KeepAlpha = false; info.KeepDramaAlpha = false; }
            LightFx = info;
        }

        float EstimateGroundY(StudioSettings s)
        {
            float y = Stage.position.y;
            for (int i = 0; i < _visibleBuffer.Count; i++) y = Mathf.Min(y, _visibleBuffer[i].GroundPosition.y);
            return s.FloorHeightMode == 1 ? y + s.FloorHeight : y;
        }

        Color WallMainLightColor(StudioSettings s, bool tool)
        {
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            if (tool)
            {
                Color c = linear ? s.KeyColor.linear : s.KeyColor;
                return c * Mathf.Clamp(s.KeyIntensity, 0.1f, 1.5f) * 0.72f;
            }
            Color best = linear ? new Color(0.7f, 0.7f, 0.7f, 1f).linear : new Color(0.7f, 0.7f, 0.7f, 1f);
            float maxI = 0f;
            foreach (var go in _lights)
            {
                if (go != null && go.TryGetComponent(out Light l) && l.type == LightType.Directional && l.intensity > maxI)
                {
                    maxI = l.intensity;
                    Color lc = linear ? l.color.linear : l.color;
                    best = lc * Mathf.Clamp(l.intensity, 0.1f, 1.5f) * 0.72f;
                }
            }
            return best;
        }

        Color WallAmbientColor(StudioSettings s, bool tool, SphericalHarmonicsL2 ambient)
        {
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            if (tool)
            {
                Color amb = linear ? s.AmbientColor.linear : s.AmbientColor;
                Color fill = linear ? new Color(0.9f, 0.93f, 1f).linear : new Color(0.9f, 0.93f, 1f);
                return amb * 0.95f + fill * s.FillIntensity * 0.25f;
            }
            var dirs = new[] { Vector3.up };
            var res = new Color[1];
            // ambient.Evaluate は Linear プロジェクトでは既に Linear 空間の色を返すため二重変換しない
            ambient.Evaluate(dirs, res);
            return new Color(Mathf.Clamp(res[0].r, 0.08f, 1.1f), Mathf.Clamp(res[0].g, 0.08f, 1.1f), Mathf.Clamp(res[0].b, 0.08f, 1.1f), 1f);
        }

        /// <summary>粒を並べる枠:今のカメラと、見えている全員の体の範囲</summary>
        FxFrame MakeFxFrame(float aspect)
        {
            var camT = _camera.transform;
            var f = new FxFrame
            {
                CamPos = camT.position, CamRight = camT.right, CamUp = camT.up, CamForward = camT.forward,
                TanHalfFov = Mathf.Tan(Mathf.Max(1f, _camera.fieldOfView) * 0.5f * Mathf.Deg2Rad),
                Aspect = Mathf.Max(0.05f, aspect),
            };
            if (_visibleBuffer.Count == 0)
            {
                f.Center = camT.position + camT.forward * 2f;
                f.Radius = 0.4f; f.MinY = f.Center.y - 0.8f; f.MaxY = f.Center.y + 0.8f;
                return f;
            }
            var b = BodyBounds();
            f.Center = b.center;
            f.Radius = Mathf.Max(b.extents.x, b.extents.z);
            f.MinY = b.min.y; f.MaxY = b.max.y;
            return f;
        }

        /// <summary>見えている全員の体の範囲(骨から。余白は床の影と同じ)</summary>
        Bounds BodyBounds()
        {
            var b = ShadowFloor.AvatarBounds(_visibleBuffer[0]);
            for (int i = 1; i < _visibleBuffer.Count; i++) b.Encapsulate(ShadowFloor.AvatarBounds(_visibleBuffer[i]));
            return b;
        }

        /// <summary>見えている全員のいちばん奥の点までの奥行き(カメラの向きに沿った m)。これより遠い所から光の筋が出る</summary>
        float SubjectFarDepth()
        {
            var camT = _camera.transform;
            if (_visibleBuffer.Count == 0) return 0f;
            var b = BodyBounds();
            float far = 0f;
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? b.min.y : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z);
                far = Mathf.Max(far, Vector3.Dot(corner - camT.position, camT.forward));
            }
            return far + 0.1f;
        }

        /// <summary>
        /// 光の演出の光源の画面上の位置(0〜1)。自分で決めるなら設定の値、ライトに合わせるなら
        /// このツールのライトでは後ろからの光、シーンのライトではいちばん明るい平行光源の、光の来る方向
        /// </summary>
        Vector2 LightScreenPosition(StudioSettings s, float aspect, bool tool)
        {
            if (s.LightPosMode == 1) return s.LightPos;
            Light from = null;
            if (tool) from = _rim != null && _rim.intensity > 0.05f ? _rim : _key;
            else
                foreach (var go in _lights)
                    if (go != null && go.TryGetComponent(out Light l) && l.type == LightType.Directional && l.intensity > 0f && (from == null || l.intensity > from.intensity))
                        from = l;
            if (from == null) return s.LightPos;

            var toLight = -from.transform.forward;
            var camT = _camera.transform;
            _camera.aspect = Mathf.Max(0.05f, aspect); // 書き出しの縦横比で写す(プレビューと書き出しで同じ位置)
            var vp = _camera.WorldToViewportPoint(camT.position + toLight * 100f);
            _camera.ResetAspect();
            var p = new Vector2(vp.x, vp.y);
            if (vp.z <= 0f)
            {
                // カメラの後ろから来る光:画面の外(光の来る側の縁の外)に置く
                p = new Vector2(1f - p.x, 1f - p.y);
                var d = p - new Vector2(0.5f, 0.5f);
                float m = Mathf.Max(Mathf.Abs(d.x), Mathf.Abs(d.y));
                p = new Vector2(0.5f, 0.5f) + (m > 1e-4f ? d / m : Vector2.up) * 0.75f;
            }
            return new Vector2(Mathf.Clamp(p.x, -0.5f, 1.5f), Mathf.Clamp(p.y, -0.5f, 1.5f));
        }

        /// <summary>ふつうの粒(花びら・雪など)を染めるライトの色と明るさ(ガンマ)</summary>
        Color ParticleLightTint(StudioSettings s, bool tool, SphericalHarmonicsL2 ambient)
        {
            Color c;
            if (tool)
                c = s.KeyColor * s.KeyIntensity * 0.55f + new Color(0.9f, 0.93f, 1f) * s.FillIntensity * 0.25f
                    + s.RimColor * s.RimIntensity * 0.15f + s.AmbientColor;
            else
            {
                var dirs = new[] { Vector3.up };
                var res = new Color[1];
                ambient.Evaluate(dirs, res);
                c = res[0];
                foreach (var go in _lights)
                    if (go != null && go.TryGetComponent(out Light l) && l.type == LightType.Directional)
                        c += l.color * l.intensity * 0.55f;
            }
            return new Color(Mathf.Clamp(c.r, 0.1f, 1.4f), Mathf.Clamp(c.g, 0.1f, 1.4f), Mathf.Clamp(c.b, 0.1f, 1.4f), 1f);
        }

        /// <summary>
        /// 床の影を作る光の向き(光が進む向き)。自分で決めるならカメラから見た角度、
        /// そうでなければこのツールのメインの光か、元のシーンのいちばん明るい平行光源(無ければ点光源などの位置から)
        /// </summary>
        Vector3 ShadowLightDirection(StudioSettings s, bool tool)
        {
            float yaw = LightingYaw;
            if (s.ShadowDirMode == 1) return Quaternion.Euler(s.ShadowHeight, yaw - s.ShadowSide, 0f) * Vector3.forward;
            if (tool && _key != null) return _key.transform.forward;
            if (s.Background == BackgroundMode.World && World.Loaded && World.HasLights)
            {
                var sun = World.MainLight;
                if (sun != null) return sun.transform.forward;
            }

            Light best = null, bestLocal = null;
            foreach (var go in _lights)
            {
                if (go == null || !go.TryGetComponent(out Light l) || l.intensity <= 0f) continue;
                if (l.type == LightType.Directional) { if (best == null || l.intensity > best.intensity) best = l; }
                else if (bestLocal == null || l.intensity > bestLocal.intensity) bestLocal = l;
            }
            if (best != null) return best.transform.forward;
            var clone = Clone;
            if (bestLocal != null && clone != null && clone.IsValid)
            {
                var hips = clone.Target.GetBone(HumanBodyBones.Hips);
                var center = hips != null ? hips.position : clone.Root.transform.position;
                var d = center - bestLocal.transform.position;
                if (d.sqrMagnitude > 1e-6f) return d.normalized;
            }
            return Quaternion.Euler(50f, yaw - 30f, 0f) * Vector3.forward;
        }

        public readonly struct RenderScope : IDisposable
        {
            readonly MeshRenderer _backdrop;
            readonly bool _overridden;
            readonly WorldBackdrop.LightmapSwap _lightmaps;
            public RenderScope(MeshRenderer backdrop, bool overridden, WorldBackdrop.LightmapSwap lightmaps = default)
            { _backdrop = backdrop; _overridden = overridden; _lightmaps = lightmaps; }
            public void Dispose()
            {
                if (_backdrop != null) _backdrop.enabled = false;
                WorldBackdrop.EndLightmaps(_lightmaps);
                if (_overridden) Unsupported.RestoreOverrideLightingSettings();
            }
        }

        static void SetClear(Camera cam, CameraClearFlags flags, Color color)
        {
            if (cam.clearFlags != flags) cam.clearFlags = flags;
            if (cam.backgroundColor != color) cam.backgroundColor = color;
        }

        static Color WithAlpha(Color c, float a) { c.a = a; return c; }

        /// <summary>
        /// 背景画像の板を、カメラから見てアバター(pivot)の後方 ImageDistance の位置に、カメラへ正対させて置く。
        /// サイズ 1.0 = 出力の画面をちょうど覆う大きさ(画像の縦横比は保つ)。
        /// </summary>
        void PlaceBackdrop(Texture2D tex, StudioSettings s, Vector3 pivot, float aspect)
        {
            EnsureBackdrop();
            if (s.ImagePlacement == 1) { PlaceBackdropInWorld(tex, s); return; }
            var camT = _camera.transform;
            Vector3 fwd = camT.forward;
            Vector3 pos = pivot + fwd * s.ImageDistance + camT.up * s.ImageOffsetY + camT.right * s.ImageOffsetX;

            float depth = Mathf.Max(0.05f, Vector3.Dot(pos - camT.position, fwd));
            float frameH = _camera.orthographic ? 2f * _camera.orthographicSize : 2f * depth * Mathf.Tan(_camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float frameW = frameH * aspect;
            float texAspect = tex.height > 0 ? (float)tex.width / tex.height : 1f;
            float w, h;
            if (texAspect > aspect) { h = frameH; w = h * texAspect; }
            else { w = frameW; h = w / texAspect; }
            w *= s.ImageSize; h *= s.ImageSize;

            var t = _backdrop.transform;
            t.SetPositionAndRotation(pos, Quaternion.LookRotation(fwd, camT.up) * Quaternion.Euler(0f, 0f, -s.ImageRoll));
            t.localScale = new Vector3(w, h, 1f);
            if (_backdropMaterial.mainTexture != tex) _backdropMaterial.mainTexture = tex;
        }

        /// <summary>グラデーション背景:画面を覆う板を、注視点の 6 m 奥にカメラへ正対させて置く</summary>
        void PlaceGradient(StudioSettings s, Vector3 pivot, float aspect)
        {
            EnsureBackdrop();
            var camT = _camera.transform;
            Vector3 fwd = camT.forward;
            Vector3 pos = pivot + fwd * 6f;
            float depth = Mathf.Max(0.5f, Vector3.Dot(pos - camT.position, fwd));
            float frameH = _camera.orthographic ? 2f * _camera.orthographicSize : 2f * depth * Mathf.Tan(_camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            var t = _backdrop.transform;
            t.SetPositionAndRotation(pos, Quaternion.LookRotation(fwd, camT.up));
            t.localScale = new Vector3(frameH * aspect * 1.04f, frameH * 1.04f, 1f);
            var tex = FxTextures.Gradient(s.GradTop, s.GradBottom, s.GradGlow, s.GradGlowColor);
            if (_backdropMaterial.mainTexture != tex) _backdropMaterial.mainTexture = tex;
        }

        /// <summary>アバターの足元の位置と、水平の向き(空間に置く背景の基準)</summary>
        public Pose AvatarGround => Stage;

        /// <summary>
        /// 空間に置く:1 枚の板を、アバターの足元を基準にした位置・向きで固定する(カメラを動かしても板は動かない)。
        /// 向き 0 で、アバターの正面から見て真正面を向く(アバターの後ろの壁のように立つ)
        /// </summary>
        void PlaceBackdropInWorld(Texture2D tex, StudioSettings s)
        {
            var ground = AvatarGround;
            float texAspect = tex.height > 0 ? (float)tex.width / tex.height : 1f;
            var t = _backdrop.transform;
            // Quad は -Z 側が表。アバターの正面(+Z)から見えるよう、+Z をアバターの後ろへ向ける
            var rot = ground.rotation * Quaternion.Euler(0f, 180f + s.ImageWorldYaw, 0f)
                      * Quaternion.Euler(s.ImageWorldPitch, 0f, 0f) * Quaternion.Euler(0f, 0f, -s.ImageWorldRoll);
            t.SetPositionAndRotation(ground.position + ground.rotation * s.ImageWorldOffset, rot);
            t.localScale = new Vector3(s.ImageWorldHeight * texAspect, s.ImageWorldHeight, 1f);
            if (_backdropMaterial.mainTexture != tex) _backdropMaterial.mainTexture = tex;
        }

        /// <summary>
        /// 空間に置く背景を、今のカメラの正面(注視点の distance 先)に、カメラへ正対させて置き直すための値を設定に書く
        /// </summary>
        public void FaceBackdropToCamera(StudioSettings s, Vector3 pivot, float distance)
        {
            if (_camera == null) return;
            var ground = AvatarGround;
            var fwd = Vector3.ProjectOnPlane(_camera.transform.forward, Vector3.up);
            if (fwd.sqrMagnitude < 1e-6f) return;
            fwd.Normalize();
            var world = pivot + fwd * distance;
            var inv = Quaternion.Inverse(ground.rotation);
            s.ImageWorldOffset = inv * (world - ground.position);
            // 板の +Z(裏)をカメラの向きにそろえる:ground * Euler(0, 180 + yaw, 0) * forward = fwd
            var local = inv * fwd;
            s.ImageWorldYaw = Mathf.DeltaAngle(0f, Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg - 180f);
            s.ImageWorldPitch = 0f;
            s.ImageWorldRoll = 0f;
        }

        void EnsureBackdrop()
        {
            if (_backdrop != null) return;
            var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = "Backdrop";
            go.hideFlags = HideFlags.HideAndDontSave;
            var col = go.GetComponent<Collider>();
            if (col != null) Object.DestroyImmediate(col);
            SceneManager.MoveGameObjectToScene(go, _scene);
            _backdrop = go.GetComponent<MeshRenderer>();
            _backdrop.shadowCastingMode = ShadowCastingMode.Off;
            _backdrop.receiveShadows = false;
            _backdrop.lightProbeUsage = LightProbeUsage.Off;
            _backdrop.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _backdropMaterial = new Material(Shader.Find("Unlit/Texture")) { name = "PhotoStudio_Backdrop", hideFlags = HideFlags.HideAndDontSave };
            _backdrop.sharedMaterial = _backdropMaterial;
            _backdrop.enabled = false;
        }

        // ---- 後始末 --------------------------------------------------------------

        public void Dispose()
        {
            Effects.Dispose();
            Floor.Dispose();
            Cyclorama.Dispose();
            Reflection.Dispose();
            World.Dispose();
            Fx1.Dispose();
            Fx2.Dispose();
            foreach (var sub in _subjects) { sub.Pose.Changed -= OnSubjectPoseChanged; sub.Dispose(); }
            _subjects.Clear();
            _active = 0;
            _lights.Clear();
            if (_backdropMaterial != null) Object.DestroyImmediate(_backdropMaterial);
            _backdropMaterial = null;
            if (_scene.IsValid()) EditorSceneManager.ClosePreviewScene(_scene);
            _scene = default;
            _root = null;
            _camera = null;
            _backdrop = null;
            _skybox = null;
        }

        // ---- v0.2 までの撮影用オブジェクト(シーン直下の _PhotoStudio) ----------

        /// <summary>シーンに残っている、v0.2 までの撮影カメラ。無ければ null</summary>
        public static Camera FindLegacyCamera(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded) return null;
            foreach (var go in scene.GetRootGameObjects())
            {
                if (go.name != LegacyRootName) continue;
                var camT = go.transform.Find(LegacyCameraName);
                if (camT != null && camT.TryGetComponent(out Camera cam)) return cam;
            }
            return null;
        }

        /// <summary>読み込まれている全シーンに v0.2 までの _PhotoStudio が残っているか</summary>
        public static bool LegacyExists()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (var go in scene.GetRootGameObjects())
                    if (go.name == LegacyRootName) return true;
            }
            return false;
        }

        /// <summary>読み込まれている全シーンの v0.2 までの _PhotoStudio を削除する(Undo 可)。削除した数を返す</summary>
        public static int DeleteLegacy()
        {
            int count = 0;
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (var go in scene.GetRootGameObjects())
                {
                    if (go.name != LegacyRootName) continue;
                    Undo.DestroyObjectImmediate(go);
                    count++;
                }
            }
            return count;
        }
    }
}
