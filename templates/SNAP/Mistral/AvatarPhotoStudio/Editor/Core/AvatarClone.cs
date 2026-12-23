using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// アバターの使い捨ての複製。撮影用シーン(StudioSceneManager)とサムネイル(ThumbnailRenderer)で使う。
    /// 元のアバターには一切触れず、ポーズもこの複製にだけ当てる。
    ///
    /// - 複製は非アクティブな入れ物の下に作り、スクリプト(PhysBone・Modular Avatar 等)を止めてから有効にする
    ///   → 編集モードで動くスクリプトが複製に反応しない
    /// - ポーズは AnimationClip.SampleAnimation で直接当てる。PlayableGraph では、別シーンの複製に
    ///   Humanoid のポーズが当たらなかった(1 コマだけのクリップ・VRChat の proxy_sit のどちらも)
    /// - 別シーンの描画では肌の変形(スキニング)が描くたびには更新されないので、描くたびに計算し直させる
    /// - Modular Avatar の Merge Armature で着せた服は、シーンでは MA が体の骨に追従させている。
    ///   複製ではスクリプトを止めているので、ポーズの後にここで同じように追従させる(→ MergedArmature)
    /// - Bone Proxy で骨に付ける小物は、複製を作った直後に骨の子へ付け替える(→ BoneProxies)
    /// - 元のアバターの部品と複製の部品の対応を覚えておき、元が編集されたら値を写す(SyncFrom)
    /// - 表情はシェイプキー(BlendShape)のカーブだけを当てる。目線は頭・目の骨を対象の方へ回す
    ///   当てる順番:元の姿勢に戻す → ポーズ → 表情 → シェイプキーの微調整 → 目線 → 服を体に合わせる → 揺れ(→ SwayRig)
    /// </summary>
    public sealed class AvatarClone : IDisposable
    {
        GameObject _holder;                     // 複製の入れ物。動かすと複製ごと置き場所が変わる(複数人の配置)
        Vector3 _createdAt;                     // 複製した時点の、元のアバターのルートの位置(入れ物から見た位置)
        Transform[] _bones;
        readonly HashSet<Transform> _proxied = new HashSet<Transform>(); // Bone Proxy で骨の下へ付け替えた小物
        readonly List<Mesh> _tempMeshes = new List<Mesh>();              // Shape Changer(Delete) で一時複製したメッシュ
        readonly List<ShapeChangers.SetOverride> _shapeSetOverrides = new List<ShapeChangers.SetOverride>();
        bool _hasShapeChangers;
        (Vector3 pos, Quaternion rot, Vector3 scale)[] _rest;
        (Transform baseBone, Transform merged, Vector3 pos, Quaternion rot)[] _follow;
        readonly Dictionary<int, Object> _map = new Dictionary<int, Object>(); // 元のオブジェクト・部品の InstanceID → 複製側
        SkinnedMeshRenderer[] _meshes;
        float[][] _restWeights;                 // 複製した時点のシェイプキーの値
        SkinnedMeshRenderer _face;              // 顔のメッシュ(シェイプキーがいちばん多いもの)

        // 目線:元の姿勢での、骨から見た「正面」の向き
        Transform _neck, _head, _leftEye, _rightEye;
        Vector3 _neckFwd, _headFwd, _leftEyeFwd, _rightEyeFwd;
        Quaternion _neckPosed, _headPosed, _leftEyePosed, _rightEyePosed;
        const float MaxHeadTurn = 60f;   // 顔をカメラへ向ける最大の角度(度)
        const float MaxEyeTurn = 25f;    // 目をカメラへ向ける最大の角度(度)

        public GameObject Source { get; private set; }
        public GameObject Root { get; private set; }
        public AvatarTarget Target { get; private set; } = AvatarTarget.None;
        public bool IsValid => Root != null && Target.IsValid && Source != null && _holder != null && _holder.activeSelf;
        /// <summary>姿勢・配置・表示・編集が変わるたびに増える番号(影マップや陰上書きのキャッシュ判定用)</summary>
        public int Revision { get; private set; }
        bool? _hasSwayComponents;
        /// <summary>PhysBone または Dynamic Bone を持つか(結果をキャッシュして毎フレームの走査を避ける)</summary>
        public bool HasSwayComponents => _hasSwayComponents ?? (_hasSwayComponents = IsValid && PhysBoneReader.HasAny(Root)).Value;

        /// <summary>体の骨に追従させている服の骨(体の骨, 服の骨)。テスト用</summary>
        public IEnumerable<(Transform baseBone, Transform merged)> FollowedBones
        {
            get
            {
                if (_follow == null) yield break;
                foreach (var f in _follow) yield return (f.baseBone, f.merged);
            }
        }

        AvatarClone() { }

        /// <summary>
        /// source の複製を scene に作る。atOrigin なら原点に置く(サムネイル用)、そうでなければ元と同じ位置・向きに置く。
        /// 作れなかったら null。
        /// </summary>
        public static AvatarClone Create(AvatarTarget source, Scene scene, bool atOrigin, string name)
        {
            if (source == null || !source.IsValid) return null;
            var c = new AvatarClone();
            c._holder = EditorUtility.CreateGameObjectWithHideFlags(name, HideFlags.HideAndDontSave);
            c._holder.SetActive(false);
            if (scene.IsValid()) SceneManager.MoveGameObjectToScene(c._holder, scene);

            var src = source.Root;
            var root = Object.Instantiate(src, c._holder.transform);
            root.name = src.name;
            if (atOrigin)
            {
                root.transform.localPosition = Vector3.zero;
                root.transform.localRotation = Quaternion.identity;
            }
            else
            {
                root.transform.SetPositionAndRotation(src.transform.position, src.transform.rotation);
            }
            root.transform.localScale = src.transform.lossyScale;
            SetHideFlagsRecursive(root.transform, HideFlags.HideAndDontSave);

            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
                if (mb != null) mb.enabled = false;
            foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                PrepareMesh(smr);

            c._holder.SetActive(true);
            c._createdAt = root.transform.localPosition;
            c.Source = src;
            c.Root = root;
            c.Target = AvatarTarget.From(root);
            if (!c.Target.IsValid) { c.Dispose(); return null; }

            var anim = c.Target.Animator;
            anim.enabled = true;
            anim.applyRootMotion = false;
            anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            anim.Rebind();

            c.MapHierarchy(src.transform, root.transform);
            // Modular Avatar の Shape Changer(貫通消し)を複製に適用(元のパスが変わる Bone Proxy の前に行う)
            c._hasShapeChangers = ShapeChangers.HasAny(root.transform);
            if (c._hasShapeChangers) ShapeChangers.Apply(root.transform, c._tempMeshes, c._shapeSetOverrides);
            // Bone Proxy の小物を骨の子にする(対応表を作った後・元の姿勢を覚える前に)
            foreach (var t in BoneProxies.Attach(root.transform, anim)) c._proxied.Add(t);
            c.RememberRestPose();
            return c;
        }

        // ---- 置き場所(複数人の配置) ----------------------------------------------

        /// <summary>
        /// 複製を入れ物ごと動かす。元のアバターの足元(位置と水平の向き)が ground に来るように置く。
        /// 複製のルートや骨には触れないので、ポーズの当て直しとぶつからない
        /// </summary>
        public void PlaceAt(Pose ground)
        {
            if (_holder == null || Source == null) return;
            var src = SourceGround;
            var rot = ground.rotation * Quaternion.Inverse(src.rotation);
            _holder.transform.SetPositionAndRotation(ground.position - rot * src.position, rot);
            Revision++;
        }

        /// <summary>元のアバターの足元(ルートの位置と、水平にした正面の向き)</summary>
        public Pose SourceGround
        {
            get
            {
                if (Source == null) return new Pose(Vector3.zero, Quaternion.identity);
                var t = Source.transform;
                var fwd = Vector3.ProjectOnPlane(t.forward, Vector3.up);
                return new Pose(t.position, fwd.sqrMagnitude < 1e-6f ? Quaternion.identity : Quaternion.LookRotation(fwd.normalized, Vector3.up));
            }
        }

        /// <summary>複製の足元(置いた場所。ルートの位置)</summary>
        public Vector3 GroundPosition => _holder != null ? _holder.transform.TransformPoint(_createdAt) : Vector3.zero;

        /// <summary>複製を見せる・隠す(隠すと撮影に写らず、影も落とさない)</summary>
        public bool Visible
        {
            get => _holder != null && _holder.activeSelf;
            set { if (_holder != null && _holder.activeSelf != value) { _holder.SetActive(value); Revision++; } }
        }

        // ---- ポーズ --------------------------------------------------------------

        /// <summary>元の姿勢・元のシェイプキー(複製した時点のもの)に戻す</summary>
        public void ResetPose()
        {
            if (_bones == null) return;
            _sway?.Forget();
            for (int i = 0; i < _bones.Length; i++)
            {
                if (_bones[i] == null) continue;
                _bones[i].localPosition = _rest[i].pos;
                _bones[i].localRotation = _rest[i].rot;
                _bones[i].localScale = _rest[i].scale;
            }
            for (int m = 0; m < _meshes.Length; m++)
            {
                var smr = _meshes[m];
                if (smr == null) continue;
                var w = _restWeights[m];
                for (int k = 0; k < w.Length; k++) smr.SetBlendShapeWeight(k, w[k]);
            }
            FollowMergedBones();
            Revision++;
        }

        /// <summary>元の姿勢に戻してから clip を time で当てる(サムネイル用。表情・目線は付けない)</summary>
        public void Sample(AnimationClip clip, float time)
        {
            if (!IsValid || clip == null) return;
            ResetPose();
            SamplePose(clip, time);
            FollowMergedBones();
        }

        /// <summary>ポーズを当てる(元の姿勢には戻さない。ResetPose の後に呼ぶ)</summary>
        public void SamplePose(AnimationClip clip, float time)
        {
            if (IsValid && clip != null) { clip.SampleAnimation(Root, time); Revision++; }
        }

        // ---- 表情 ----------------------------------------------------------------

        /// <summary>顔のメッシュ(シェイプキーがいちばん多いもの)。無ければ null</summary>
        public SkinnedMeshRenderer FaceMesh => _face;

        /// <summary>
        /// clip のシェイプキーのカーブ(先頭の値)を当てる。strength = 1 で clip どおり、0 で元のまま。
        /// シェイプキー以外のカーブ(表示切替・マテリアル等)は当てない
        /// </summary>
        public void ApplyExpression(AnimationClip clip, float strength)
        {
            if (!IsValid || clip == null) return;
            // ポーズの調整中は 1 回のドラッグで何度も当て直すので、カーブを読むのは表情を替えたとき(か、クリップが編集されたとき)だけにする
            if (_exprClip != clip || _exprTargets == null)
            {
                _exprClip = clip;
                _exprTargets = new List<(SkinnedMeshRenderer smr, int index, float value)>();
                foreach (var binding in AnimationUtility.GetCurveBindings(clip))
                {
                    if (binding.type != typeof(SkinnedMeshRenderer) || !binding.propertyName.StartsWith("blendShape.", StringComparison.Ordinal)) continue;
                    var t = string.IsNullOrEmpty(binding.path) ? Root.transform : Root.transform.Find(binding.path);
                    if (t == null || !t.TryGetComponent(out SkinnedMeshRenderer smr) || smr.sharedMesh == null) continue;
                    int index = smr.sharedMesh.GetBlendShapeIndex(binding.propertyName.Substring("blendShape.".Length));
                    if (index < 0) continue;
                    var curve = AnimationUtility.GetEditorCurve(clip, binding);
                    if (curve == null || curve.length == 0) continue;
                    _exprTargets.Add((smr, index, curve.Evaluate(0f)));
                }
            }
            foreach (var (smr, index, value) in _exprTargets)
            {
                if (smr == null) continue;
                float rest = RestWeight(smr, index);
                smr.SetBlendShapeWeight(index, rest + (value - rest) * strength);
            }
            Revision++;
        }

        AnimationClip _exprClip;
        List<(SkinnedMeshRenderer smr, int index, float value)> _exprTargets;

        /// <summary>表情のクリップが編集されたとき、読み直させる</summary>
        public void ForgetExpressionCache() => _exprTargets = null;

        /// <summary>顔のメッシュのシェイプキーを名前で直接決める(微調整用)</summary>
        public void SetFaceShapes(IReadOnlyDictionary<string, float> weights)
        {
            if (_face == null || _face.sharedMesh == null || weights == null) return;
            foreach (var kv in weights)
            {
                int index = _face.sharedMesh.GetBlendShapeIndex(kv.Key);
                if (index >= 0) _face.SetBlendShapeWeight(index, kv.Value);
            }
            Revision++;
        }

        float RestWeight(SkinnedMeshRenderer smr, int index)
        {
            int m = Array.IndexOf(_meshes, smr);
            return m >= 0 && index < _restWeights[m].Length ? _restWeights[m][index] : 0f;
        }

        /// <summary>シェイプキーのカーブを持つクリップか(表情の一覧に出すもの)</summary>
        public static bool HasBlendShapeCurves(AnimationClip clip)
        {
            if (clip == null) return false;
            foreach (var b in AnimationUtility.GetCurveBindings(clip))
                if (b.type == typeof(SkinnedMeshRenderer) && b.propertyName.StartsWith("blendShape.", StringComparison.Ordinal)) return true;
            return false;
        }

        // ---- 目線 ----------------------------------------------------------------

        /// <summary>ポーズ・表情を当て終えた頭・目の向きを覚える(目線はここから付ける)</summary>
        public void CapturePosedHead()
        {
            if (_neck != null) _neckPosed = _neck.localRotation;
            if (_head != null) _headPosed = _head.localRotation;
            if (_leftEye != null) _leftEyePosed = _leftEye.localRotation;
            if (_rightEye != null) _rightEyePosed = _rightEye.localRotation;
        }

        /// <summary>
        /// 顔と目を target の方へ向ける。headAmount・eyeAmount は 0〜1(0 でポーズのまま)。
        /// 首と頭で 4:6 に分けて回し、顔は最大 60°、目は最大 25° までにする。最後に服を体に合わせ直す
        /// </summary>
        public void ApplyGaze(Vector3 target, float headAmount, float eyeAmount)
        {
            if (!IsValid || _head == null) return;
            if (_neck != null) _neck.localRotation = _neckPosed;
            _head.localRotation = _headPosed;
            if (_leftEye != null) _leftEye.localRotation = _leftEyePosed;
            if (_rightEye != null) _rightEye.localRotation = _rightEyePosed;

            if (headAmount > 0f)
            {
                var total = Quaternion.Slerp(Quaternion.identity,
                    Clamp(Quaternion.FromToRotation(_head.rotation * _headFwd, target - _head.position), MaxHeadTurn), headAmount);
                if (_neck != null)
                {
                    _neck.rotation = Quaternion.Slerp(Quaternion.identity, total, 0.4f) * _neck.rotation;
                    _head.rotation = Quaternion.Slerp(Quaternion.identity, total, 0.6f) * _head.rotation;
                }
                else _head.rotation = total * _head.rotation;
            }
            if (eyeAmount > 0f)
            {
                TurnEye(_leftEye, _leftEyeFwd, target, eyeAmount);
                TurnEye(_rightEye, _rightEyeFwd, target, eyeAmount);
            }
            FollowMergedBones();
            Revision++;
        }

        static void TurnEye(Transform eye, Vector3 fwd, Vector3 target, float amount)
        {
            if (eye == null) return;
            var d = Clamp(Quaternion.FromToRotation(eye.rotation * fwd, target - eye.position), MaxEyeTurn);
            eye.rotation = Quaternion.Slerp(Quaternion.identity, d, amount) * eye.rotation;
        }

        static Quaternion Clamp(Quaternion q, float maxDegrees) => Quaternion.RotateTowards(Quaternion.identity, q, maxDegrees);

        void RememberRestPose()
        {
            _bones = Root.GetComponentsInChildren<Transform>(true);
            _rest = new (Vector3, Quaternion, Vector3)[_bones.Length];
            for (int i = 0; i < _bones.Length; i++)
                _rest[i] = (_bones[i].localPosition, _bones[i].localRotation, _bones[i].localScale);

            _meshes = Root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            _restWeights = new float[_meshes.Length][];
            _face = FindFaceMesh(_meshes);
            for (int m = 0; m < _meshes.Length; m++)
            {
                int n = _meshes[m].sharedMesh != null ? _meshes[m].sharedMesh.blendShapeCount : 0;
                _restWeights[m] = new float[n];
                for (int k = 0; k < n; k++) _restWeights[m][k] = _meshes[m].GetBlendShapeWeight(k);
            }

            // 目線:複製した時点の姿勢(元のアバターの姿勢)で、アバターの正面を各骨から見た向きとして覚える
            var fwd = Target.Forward;
            _neck = Target.GetBone(HumanBodyBones.Neck);
            _head = Target.GetBone(HumanBodyBones.Head);
            _leftEye = Target.GetBone(HumanBodyBones.LeftEye);
            _rightEye = Target.GetBone(HumanBodyBones.RightEye);
            if (_neck != null) _neckFwd = Quaternion.Inverse(_neck.rotation) * fwd;
            if (_head != null) _headFwd = Quaternion.Inverse(_head.rotation) * fwd;
            if (_leftEye != null) _leftEyeFwd = Quaternion.Inverse(_leftEye.rotation) * fwd;
            if (_rightEye != null) _rightEyeFwd = Quaternion.Inverse(_rightEye.rotation) * fwd;
            CapturePosedHead();

            // 服の骨は、複製した時点(シーンで MA が服を体に合わせた状態)の、体の骨から見た位置・向きを保つ
            var pairs = MergedArmature.Collect(Root.transform);
            _follow = new (Transform, Transform, Vector3, Quaternion)[pairs.Count];
            for (int i = 0; i < pairs.Count; i++)
            {
                var (b, m) = pairs[i];
                _follow[i] = (b, m, b.InverseTransformPoint(m.position), Quaternion.Inverse(b.rotation) * m.rotation);
            }
        }

        internal static SkinnedMeshRenderer FindFaceMesh(GameObject root) =>
            root != null ? FindFaceMesh(root.GetComponentsInChildren<SkinnedMeshRenderer>(true)) : null;

        static SkinnedMeshRenderer FindFaceMesh(SkinnedMeshRenderer[] meshes)
        {
            SkinnedMeshRenderer face = null;
            int mostShapes = 0;
            foreach (var renderer in meshes)
            {
                int count = renderer.sharedMesh != null ? renderer.sharedMesh.blendShapeCount : 0;
                if (count <= mostShapes) continue;
                face = renderer;
                mostShapes = count;
            }
            return face;
        }

        /// <summary>服(Merge Armature)の骨を体の骨に合わせる</summary>
        public void FollowMergedBones()
        {
            if (_follow == null) return;
            foreach (var (b, m, pos, rot) in _follow)
                if (b != null && m != null) m.SetPositionAndRotation(b.TransformPoint(pos), b.rotation * rot);
        }

        // ---- 揺れ(髪・スカートなど) ----------------------------------------------

        SwayRig _sway;

        /// <summary>揺れものの計算係(PrepareSway の後に使える。揺れものが 1 本も無ければ本数 0)</summary>
        public SwayRig Sway => _sway;

        /// <summary>
        /// 揺れものの設定を読む(まだなら)。元の姿勢のとき(ResetPose の直後)に呼ぶ:その形を「元の形」として覚える
        /// </summary>
        public void PrepareSway()
        {
            if (_sway == null && IsValid) _sway = SwayRig.Build(Target) ?? SwayRig.FromDefs(Root.transform, Target, Array.Empty<SwayChainDef>());
        }

        /// <summary>揺れものを落ち着いた形にする(ポーズ・表情・目線を当てた後に呼ぶ)。床はこの被写体の足元の高さ</summary>
        public void ApplySway(SwayParams p)
        {
            if (!IsValid || p == null) return;
            PrepareSway();
            if (_sway.ChainCount == 0) return;
            _sway.Apply(p, GroundPosition.y);
            FollowMergedBones();
            Revision++;
        }

        /// <summary>頭だけ回し直したとき(目線):揺れものを前回の計算の前に戻してから計算し直す</summary>
        public void ReapplySway(SwayParams p)
        {
            if (!IsValid || p == null || _sway == null || _sway.ChainCount == 0) return;
            _sway.Reapply(p, GroundPosition.y);
            FollowMergedBones();
            Revision++;
        }

        // ---- 元のアバターの編集を写す --------------------------------------------

        void MapHierarchy(Transform src, Transform dst)
        {
            _map[src.gameObject.GetInstanceID()] = dst.gameObject;
            var sc = src.GetComponents<Component>();
            var dc = dst.GetComponents<Component>();
            if (sc.Length == dc.Length)
                for (int i = 0; i < sc.Length; i++)
                    if (sc[i] != null && dc[i] != null) _map[sc[i].GetInstanceID()] = dc[i];
            if (src.childCount != dst.childCount) return;
            for (int i = 0; i < src.childCount; i++) MapHierarchy(src.GetChild(i), dst.GetChild(i));
        }

        /// <summary>この元のオブジェクト(GameObject か部品)が、複製と対応しているか</summary>
        public bool Maps(Object source) => source != null && _map.ContainsKey(source.GetInstanceID());

        /// <summary>
        /// 元のアバターで値が変わったオブジェクト・部品の値を複製に写す。写せたら true。
        /// 写せないもの(作り直しが必要なもの)なら false。ポーズは呼び出し側で当て直すこと。
        /// </summary>
        public bool SyncFrom(Object source)
        {
            if (!IsValid || source == null || !_map.TryGetValue(source.GetInstanceID(), out var dst) || dst == null) return false;
            switch (source)
            {
                case GameObject sgo:
                {
                    var dgo = (GameObject)dst;
                    if (dgo.name != sgo.name) return false; // アニメーションクリップのバインド先パスが変わる
                    if (dgo.activeSelf != sgo.activeSelf)
                    {
                        if (_hasShapeChangers) return false; // 服などの表示切替で Shape Changer の有効状態が変わり得る → 作り直す
                        dgo.SetActive(sgo.activeSelf);
                    }
                    dgo.layer = sgo.layer;
                    Revision++;
                    return true;
                }
                case Transform st:
                {
                    if (st == Source.transform) return false; // ルートが動いた → 置き直す
                    var dt = (Transform)dst;
                    if (_proxied.Contains(dt)) return false; // 骨の下へ付け替えたので、元のローカルの値は使えない → 作り直す
                    dt.localPosition = st.localPosition;
                    dt.localRotation = st.localRotation;
                    dt.localScale = st.localScale;
                    int i = Array.IndexOf(_bones, dt);
                    if (i >= 0) _rest[i] = (st.localPosition, st.localRotation, st.localScale);
                    Revision++;
                    return true;
                }
                case Animator _:
                    return false;
                case MonoBehaviour mb:
                    // 複製では止めているので見た目には関係しない。服の付け方・貫通消しだけは作り直しが必要
                    return mb.GetType().Name != "ModularAvatarMergeArmature"
                        && mb.GetType().Name != "ModularAvatarBoneProxy"
                        && !ShapeChangers.IsShapeChanger(mb);
                case SkinnedMeshRenderer smr:
                    if (!SyncSkinnedMesh(smr, (SkinnedMeshRenderer)dst)) return false;
                    Revision++;
                    return true;
                case Component sc:
                    EditorUtility.CopySerialized(sc, dst);
                    Revision++;
                    return true;
            }
            return false;
        }

        bool SyncSkinnedMesh(SkinnedMeshRenderer source, SkinnedMeshRenderer copy)
        {
            int m = Array.IndexOf(_meshes, copy);
            int shapeCount = source.sharedMesh != null ? source.sharedMesh.blendShapeCount : 0;
            // メッシュが変わる(または Shape Changer(Delete) で一時メッシュに差し替え済み)ときは作り直す
            if (m < 0 || source.sharedMesh != copy.sharedMesh || shapeCount != _restWeights[m].Length) return false;

            EditorUtility.CopySerialized(source, copy);
            // CopySerialized は元のシーンの参照もそのまま写す。アバター内の参照は複製側へ戻す
            copy.rootBone = CloneReference(source.rootBone);
            var bones = source.bones;
            for (int i = 0; i < bones.Length; i++) bones[i] = CloneReference(bones[i]);
            copy.bones = bones;
            copy.probeAnchor = CloneReference(source.probeAnchor);
            copy.lightProbeProxyVolumeOverride = CloneReference(source.lightProbeProxyVolumeOverride);
            PrepareMesh(copy);
            // CopySerialized で上書きされた Shape Changer(Set) の値を掛け直す
            for (int i = 0; i < _shapeSetOverrides.Count; i++)
            {
                var ov = _shapeSetOverrides[i];
                if (ov.Renderer == copy && ov.ShapeIndex >= 0 && ov.ShapeIndex < shapeCount)
                    copy.SetBlendShapeWeight(ov.ShapeIndex, ov.Value);
            }
            for (int i = 0; i < shapeCount; i++) _restWeights[m][i] = copy.GetBlendShapeWeight(i);
            return true;
        }

        /// <summary>
        /// 複製のメッシュを撮影用に整える。
        /// - 別シーンの描画では肌の変形(スキニング)が描くたびには更新されないので、描くたびに計算し直させる
        /// - メッシュの範囲(Bounds)は元の姿勢のもの。座る・寝るなどで脚が範囲の外へ出ると、範囲が画面外になったとき
        ///   「見えない」と判断されて描かれない(角度によってタイツなどが消える)。どのポーズでも収まるよう広げる
        /// </summary>
        static void PrepareMesh(SkinnedMeshRenderer smr)
        {
            smr.forceMatrixRecalculationPerRender = true;
            // 範囲は根元の骨から見た大きさなので、骨の拡大率(FBX の 0.01 倍など)で割って m に合わせる
            var s = (smr.rootBone != null ? smr.rootBone : smr.transform).lossyScale;
            float scale = Mathf.Max(1e-4f, Mathf.Min(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z)));
            var b = smr.localBounds;
            b.extents = Vector3.Max(b.extents, Vector3.one * (MeshBoundsExtent / scale));
            smr.localBounds = b;
        }

        const float MeshBoundsExtent = 2f; // 範囲の半径の下限(m)。ルートの骨から手足の先までが収まる大きさ

        T CloneReference<T>(T source) where T : Object =>
            source != null && _map.TryGetValue(source.GetInstanceID(), out var copy) ? (T)copy : source;

        // ---- 後始末 --------------------------------------------------------------

        static void SetHideFlagsRecursive(Transform t, HideFlags flags)
        {
            t.gameObject.hideFlags = flags;
            for (int i = 0; i < t.childCount; i++) SetHideFlagsRecursive(t.GetChild(i), flags);
        }

        public void Dispose()
        {
            if (_holder != null) Object.DestroyImmediate(_holder);
            for (int i = 0; i < _tempMeshes.Count; i++)
                if (_tempMeshes[i] != null) Object.DestroyImmediate(_tempMeshes[i]);
            _tempMeshes.Clear();
            _shapeSetOverrides.Clear();
            _hasShapeChangers = false;
            _holder = null;
            Root = null;
            Source = null;
            Target = AvatarTarget.None;
            _bones = null;
            _rest = null;
            _follow = null;
            _meshes = null;
            _restWeights = null;
            _face = null;
            _neck = _head = _leftEye = _rightEye = null;
            _sway = null;
            _map.Clear();
        }
    }
}
