using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 撮影用シーンのアバターの複製に、ポーズ(.anim)・表情・シェイプキーの微調整・目線を当てる(→ StudioSceneManager / AvatarClone)。
    ///
    /// 元のアバターには一切触れない。v0.2 までは元のアバターに AnimationMode でポーズを当てていたが、
    /// ポーズ中のアップロード・ベイクにポーズが入るおそれや、Modular Avatar の服が体とずれて固まる問題があったため、
    /// 撮影用の複製にだけ当てる形に変えた。Animation ウィンドウのプレビュー・録画とも競合しない。
    ///
    /// どれかが変わるたびに、元の姿勢から全部を当て直す(Resample)。順番は AvatarClone の説明を参照。
    /// 揺れ(SetSway)は最後に当てる:ポーズ・目線で決まった頭や腰の向きから、髪・スカートの垂れ方を計算する。
    /// ポーズの微調整(骨ごとの回転)は、ポーズ・表情の後、目線の前に重ねる。
    /// 各骨の「ポーズを当てた直後の向き」に対する回転として持つので、親の骨を回しても子の調整は崩れない。
    /// </summary>
    public sealed class PoseApplier : IDisposable
    {
        readonly Func<AvatarClone> _cloneOf; // 当てる先の複製(被写体ごと)
        AnimationClip _clip;
        float _time;
        AnimationClip _expression;
        float _expressionStrength = 1f;
        readonly Dictionary<string, float> _faceShapes = new Dictionary<string, float>();
        bool _gaze;
        float _gazeHead = 0.5f, _gazeEyes = 1f;
        Vector3 _gazeTarget;
        readonly Dictionary<HumanBodyBones, Quaternion> _boneOffsets = new Dictionary<HumanBodyBones, Quaternion>();
        readonly Dictionary<HumanBodyBones, Quaternion> _baseLocal = new Dictionary<HumanBodyBones, Quaternion>();
        readonly Dictionary<HumanBodyBones, Quaternion> _restWorld = new Dictionary<HumanBodyBones, Quaternion>();
        readonly Dictionary<Transform, Quaternion> _restWorldT = new Dictionary<Transform, Quaternion>();
        bool _mirror;
        int _leftHand, _rightHand;
        float[] _leftCustom, _rightCustom; // 手の形が「カスタム」のときの指の値
        readonly float[][] _fingerCache = new float[2][];
        HumanPoseHandler _handler;
        GameObject _handlerRoot;
        SwayParams _sway;                    // 揺れ(null = 揺らさない)

        /// <summary>撮影用シーンの「選んでいる被写体」に当てる(1 人用の呼び方・テスト用)</summary>
        public PoseApplier(StudioSceneManager studio) : this(() => studio.Clone) { }

        /// <summary>cloneOf が返す複製に当てる(被写体ごとに 1 つ持つ)</summary>
        public PoseApplier(Func<AvatarClone> cloneOf) { _cloneOf = cloneOf ?? (() => null); }

        AvatarClone CurrentClone => _cloneOf();
        bool HasClone { get { var c = _cloneOf(); return c != null && c.IsValid; } }

        /// <summary>筋肉の値の読み書きに使う HumanPoseHandler(ネイティブのメモリを持つ)を手放す</summary>
        public void Dispose()
        {
            _handler?.Dispose();
            _handler = null;
            _handlerRoot = null;
        }

        public AnimationClip Clip => _clip;
        public float Time => _time;
        public AnimationClip Expression => _expression;
        public float ExpressionStrength => _expressionStrength;
        public IReadOnlyDictionary<string, float> FaceShapes => _faceShapes;
        public bool GazeEnabled => _gaze;
        public IReadOnlyDictionary<HumanBodyBones, Quaternion> BoneOffsets => _boneOffsets;
        /// <summary>ポーズを左右反転して当てているか</summary>
        public bool Mirrored => _mirror;
        public int LeftHand => _leftHand;
        public int RightHand => _rightHand;
        public float[] LeftCustom => _leftCustom;
        public float[] RightCustom => _rightCustom;

        /// <summary>当て直した回数(重さの確認用)</summary>
        public int ResampleCount { get; private set; }

        /// <summary>当て直すたびに呼ばれる(テストで、どこから当て直したかを調べる用)</summary>
        internal static Action<PoseApplier> ResampleTrace;

        /// <summary>ポーズが当たっているか</summary>
        public bool IsApplied => _clip != null && HasClone;

        /// <summary>ポーズ・表情などが変わったときに呼ばれる</summary>
        public event Action Changed;

        /// <summary>ポーズを当てる。成功したら true。失敗理由は error に入る</summary>
        public bool Apply(AnimationClip clip, float time, out string error)
        {
            error = null;
            if (!HasClone) { error = "アバターが指定されていません。"; return false; }
            if (clip == null) { error = "ポーズが指定されていません。"; return false; }
            _clip = clip;
            _time = Mathf.Clamp(time, 0f, Mathf.Max(0f, clip.length));
            Resample();
            Changed?.Invoke();
            return true;
        }

        /// <summary>同じポーズのまま時刻だけ変える</summary>
        public void SetTime(float time)
        {
            if (!IsApplied) return;
            _time = Mathf.Clamp(time, 0f, Mathf.Max(0f, _clip.length));
            Resample();
            Changed?.Invoke();
        }

        /// <summary>ポーズを外して元の姿勢に戻す(表情・目線はそのまま)</summary>
        public void Release()
        {
            bool had = _clip != null;
            _clip = null;
            _time = 0f;
            Resample();
            if (had) Changed?.Invoke();
        }

        // ---- 表情 ----------------------------------------------------------------

        /// <summary>表情を当てる(null で外す)</summary>
        public void SetExpression(AnimationClip clip)
        {
            _expression = clip;
            Resample();
            Changed?.Invoke();
        }

        /// <summary>表情の強さ(0〜1)</summary>
        public void SetExpressionStrength(float strength)
        {
            strength = Mathf.Clamp01(strength);
            if (Mathf.Approximately(strength, _expressionStrength)) return;
            _expressionStrength = strength;
            Resample();
            Changed?.Invoke();
        }

        /// <summary>顔のシェイプキーを名前で直接決める(表情の上に重ねる)。value が負なら微調整をやめる</summary>
        public void SetFaceShape(string name, float value)
        {
            if (value < 0f) _faceShapes.Remove(name);
            else _faceShapes[name] = Mathf.Clamp(value, 0f, 100f);
            Resample();
            Changed?.Invoke();
        }

        public void ClearFaceShapes()
        {
            if (_faceShapes.Count == 0) return;
            _faceShapes.Clear();
            Resample();
            Changed?.Invoke();
        }

        // ---- 目線 ----------------------------------------------------------------

        /// <summary>目線をカメラへ向けるか、顔・目をどれだけ向けるか(0〜1)</summary>
        public void SetGaze(bool enabled, float head, float eyes)
        {
            head = Mathf.Clamp01(head);
            eyes = Mathf.Clamp01(eyes);
            if (enabled == _gaze && Mathf.Approximately(head, _gazeHead) && Mathf.Approximately(eyes, _gazeEyes)) return;
            _gaze = enabled;
            _gazeHead = head;
            _gazeEyes = eyes;
            Resample();
            Changed?.Invoke();
        }

        /// <summary>目線の向け先(撮影カメラの位置)。カメラが動いたら呼ぶ。向きが変わったら true</summary>
        public bool SetGazeTarget(Vector3 target)
        {
            if ((target - _gazeTarget).sqrMagnitude < 1e-8f) return false;
            _gazeTarget = target;
            if (!_gaze) return false;
            var clone = CurrentClone;
            if (clone == null || !clone.IsValid) return false;
            clone.ApplyGaze(_gazeTarget, _gazeHead, _gazeEyes);
            if (_sway != null) clone.ReapplySway(_sway); // 頭が回ったので、髪の垂れ方を計算し直す
            return true;
        }

        // ---- 揺れ ----------------------------------------------------------------

        /// <summary>揺れの値(null で揺らさない)。前と同じなら何もしない</summary>
        public void SetSway(SwayParams p)
        {
            if (p == null ? _sway == null : p.Equals(_sway)) return;
            _sway = p;
            Resample();
            Changed?.Invoke();
        }

        /// <summary>揺らしているか</summary>
        public bool SwayActive => _sway != null;

        // ---- 動画 ----------------------------------------------------------------

        /// <summary>
        /// 動画の 1 コマ:ポーズの時刻・表情・表情の強さ・揺れをまとめて決め、当て直しは 1 回だけにする(Changed は呼ばない)。
        /// 終わったら、始める前の値でもう一度呼んで戻す
        /// </summary>
        public void SetMotionFrame(float time, AnimationClip expression, float expressionStrength, SwayParams sway)
        {
            if (_clip != null) _time = Mathf.Clamp(time, 0f, Mathf.Max(0f, _clip.length));
            _expression = expression;
            _expressionStrength = Mathf.Clamp01(expressionStrength);
            _sway = sway;
            Resample();
        }

        /// <summary>動画の髪の追従を忘れる(動画の始め・終わりに呼ぶ)</summary>
        public void ResetMotion()
        {
            var clone = CurrentClone;
            if (clone != null && clone.IsValid) clone.Sway?.ResetMotion();
        }

        /// <summary>今の揺れの値(揺らしていなければ null)</summary>
        public SwayParams Sway => _sway;

        // ---- 手の形・左右反転 ----------------------------------------------------

        /// <summary>左右の手の形(HandShapes の番号。0 = ポーズのまま)</summary>
        public void SetHands(int left, int right) => SetHands(left, right, _leftCustom, _rightCustom);

        /// <summary>左右の手の形と、カスタムのときの指の値(20 個)</summary>
        public void SetHands(int left, int right, float[] leftCustom, float[] rightCustom)
        {
            _leftHand = left;
            _rightHand = right;
            _leftCustom = leftCustom != null ? (float[])leftCustom.Clone() : null;
            _rightCustom = rightCustom != null ? (float[])rightCustom.Clone() : null;
            Resample();
            Changed?.Invoke();
        }

        /// <summary>
        /// 片手の今の指の値(20 個。スライダーに出す値)。プリセットならその値、カスタムならその値、
        /// ポーズのままなら今の姿勢から読んだ値
        /// </summary>
        public float[] FingerValues(bool left)
        {
            int shape = left ? _leftHand : _rightHand;
            if (shape == HandShapes.Custom)
            {
                var c = left ? _leftCustom : _rightCustom;
                if (c != null) return (float[])c.Clone();
            }
            var preset = HandShapes.Values(shape);
            if (preset != null) return preset;
            int k = left ? 0 : 1;
            if (_fingerCache[k] != null) return (float[])_fingerCache[k].Clone();
            var clone = CurrentClone;
            if (clone == null || !clone.IsValid) return new float[HandShapes.ValueCount];
            var pose = new HumanPose();
            Handler(clone).GetHumanPose(ref pose);
            _fingerCache[k] = HandShapes.Read(pose.muscles, left);
            return (float[])_fingerCache[k].Clone();
        }

        HumanPoseHandler Handler(AvatarClone clone)
        {
            var root = clone.Target.Root;
            if (_handler == null || _handlerRoot != root)
            {
                _handler?.Dispose();
                _handler = new HumanPoseHandler(clone.Target.Animator.avatar, root.transform);
                _handlerRoot = root;
            }
            return _handler;
        }

        /// <summary>反転の印だけを変える(Undo・Redo のとき。調整はそのまま)</summary>
        public void SetMirror(bool on)
        {
            if (on == _mirror) return;
            _mirror = on;
            Resample();
            Changed?.Invoke();
        }

        /// <summary>
        /// 今の姿勢(ポーズ + 調整 + 手の形)を左右反転する。ポーズは筋肉の値で反転し、
        /// 調整は「反転した姿勢になるように」左右の骨を入れ替えて付け直す。手の形も左右を入れ替える
        /// </summary>
        public void FlipPose()
        {
            var clone = CurrentClone;
            if (clone == null || !clone.IsValid) return;
            bool hadOffsets = _boneOffsets.Count > 0;
            Dictionary<HumanBodyBones, Quaternion> targets = null;
            bool gaze = _gaze;
            _gaze = false;
            try
            {
                if (hadOffsets)
                {
                    Resample();
                    targets = MirroredTargets(clone, AllBones(clone), Quaternion.identity);
                }
                _mirror = !_mirror;
                (_leftHand, _rightHand) = (_rightHand, _leftHand);
                (_leftCustom, _rightCustom) = (_rightCustom, _leftCustom);
                _boneOffsets.Clear();
                Resample();
                if (targets != null) SolveOffsets(clone, targets, 1f);
            }
            finally
            {
                _gaze = gaze;
                Resample();
            }
            Changed?.Invoke();
        }

        /// <summary>腕(arm)か脚の、fromLeft 側の形を反対側へ写す(左右対称にする)。手の形も写す</summary>
        public void CopyLimb(bool arm, bool fromLeft)
        {
            var clone = CurrentClone;
            if (clone == null || !clone.IsValid) return;
            bool gaze = _gaze;
            _gaze = false;
            try
            {
                Resample();
                var dest = new List<HumanBodyBones>(PoseMirror.Limb(arm, !fromLeft));
                // 体(胸・腰)に対する形を写す:体が傾いていても、腕・脚の付け根から同じ形になるように
                Transform baseBone = null;
                foreach (var b in dest) { baseBone = clone.Target.GetBone(b); if (baseBone != null) break; }
                var torso = baseBone != null ? baseBone.parent : null;
                var carry = torso != null && _restWorldT.TryGetValue(torso, out var torsoRest) ? torso.rotation * Quaternion.Inverse(torsoRest) : Quaternion.identity;
                var targets = MirroredTargets(clone, dest, carry);
                if (arm)
                {
                    if (fromLeft) { _rightHand = _leftHand; _rightCustom = _leftCustom != null ? (float[])_leftCustom.Clone() : null; }
                    else { _leftHand = _rightHand; _leftCustom = _rightCustom != null ? (float[])_rightCustom.Clone() : null; }
                    Resample();
                }
                foreach (var b in dest) _boneOffsets.Remove(b);
                Resample();
                SolveOffsets(clone, targets, 0.1f);
            }
            finally
            {
                _gaze = gaze;
                Resample();
            }
            Changed?.Invoke();
        }

        static List<HumanBodyBones> AllBones(AvatarClone clone)
        {
            var list = new List<HumanBodyBones>();
            for (var b = HumanBodyBones.Hips; b < HumanBodyBones.LastBone; b++)
                if (clone.Target.GetBone(b) != null) list.Add(b);
            return list;
        }

        /// <summary>
        /// 今の姿勢を体の中心の面で映したときの、bones の各骨のワールドの向き。
        /// 左右の骨の向き(軸の取り方)の違いは、元の姿勢(リセットしたとき)の向きで補正する
        /// </summary>
        Dictionary<HumanBodyBones, Quaternion> MirroredTargets(AvatarClone clone, IEnumerable<HumanBodyBones> bones, Quaternion carry)
        {
            // carry = 体の回転(元の姿勢から)。映す面と元の姿勢の向きを体と一緒に回して、体に対する左右反転にする
            var n = (carry * clone.Target.Root.transform.right).normalized;
            var result = new Dictionary<HumanBodyBones, Quaternion>();
            foreach (var b in bones)
            {
                var src = PoseMirror.Opposite(b);
                var ts = clone.Target.GetBone(src);
                if (ts == null || clone.Target.GetBone(b) == null) continue;
                if (!_restWorld.TryGetValue(src, out var restSrc) || !_restWorld.TryGetValue(b, out var restDst)) continue;
                result[b] = PoseMirror.MirrorRotation(ts.rotation, n) * Quaternion.Inverse(PoseMirror.MirrorRotation(carry * restSrc, n)) * (carry * restDst);
            }
            return result;
        }

        /// <summary>
        /// 各骨が targets のワールドの向きになるような調整を求めて付ける(親から順に)。
        /// minAngle 度より小さい調整は付けない(反転の誤差で「調整あり」にならないように)
        /// </summary>
        void SolveOffsets(AvatarClone clone, Dictionary<HumanBodyBones, Quaternion> targets, float minAngle)
        {
            var order = new List<HumanBodyBones>(targets.Keys);
            order.Sort((a, b) => Depth(clone.Target.GetBone(a)).CompareTo(Depth(clone.Target.GetBone(b))));
            foreach (var b in order)
            {
                var t = clone.Target.GetBone(b);
                if (t == null || !_baseLocal.TryGetValue(b, out var baseLocal)) continue;
                var desired = t.parent != null ? Quaternion.Inverse(t.parent.rotation) * targets[b] : targets[b];
                var offset = Quaternion.Inverse(baseLocal) * desired;
                t.localRotation = desired; // 子の骨は、付け直した親から計算する
                if (Quaternion.Angle(offset, Quaternion.identity) > minAngle) _boneOffsets[b] = offset;
                else _boneOffsets.Remove(b);
            }
            Resample();
        }

        static int Depth(Transform t)
        {
            int d = 0;
            for (; t != null; t = t.parent) d++;
            return d;
        }

        /// <summary>筋肉の値で当てるもの(反転・手の形)。ポーズを当てた直後、調整の前に当てる</summary>
        void ApplyMuscles(AvatarClone clone)
        {
            if (!_mirror && !HandShapes.IsValid(_leftHand) && !HandShapes.IsValid(_rightHand)) return;
            var handler = Handler(clone);
            var pose = new HumanPose();
            handler.GetHumanPose(ref pose);
            if (_mirror) PoseMirror.Mirror(ref pose);
            HandShapes.Apply(pose.muscles, true, _leftHand, _leftCustom);
            HandShapes.Apply(pose.muscles, false, _rightHand, _rightCustom);
            // 体の位置はルートからの相対なので、当て直しても足元の位置はずれない
            handler.SetHumanPose(ref pose);
        }

        // ---- ポーズの微調整 ------------------------------------------------------

        /// <summary>
        /// 骨 bone をワールドの回転 worldDelta だけ回す(プレビュー上のドラッグ用)。新しい調整値(ローカルの回転)を返す。
        /// </summary>
        public Quaternion RotateBone(HumanBodyBones bone, Quaternion worldDelta)
        {
            var clone = CurrentClone;
            var t = clone != null && clone.IsValid ? clone.Target.GetBone(bone) : null;
            if (t == null || !_baseLocal.TryGetValue(bone, out var baseLocal)) return Quaternion.identity;
            var newWorld = worldDelta * t.rotation;
            var newLocal = t.parent != null ? Quaternion.Inverse(t.parent.rotation) * newWorld : newWorld;
            var offset = Quaternion.Inverse(baseLocal) * newLocal;
            _boneOffsets[bone] = offset;
            Resample();
            Changed?.Invoke();
            return offset;
        }

        /// <summary>
        /// 腕・脚(end = 手首・足首)の、ひじ・ひざが曲がる軸(ワールド。今の姿勢での向き)。
        /// その軸のまわりに正の向きに回すと、先(前腕・すね)が体の構造どおりに曲がる。
        /// ひじ・ひざを伸ばす筋肉の値を少し減らして(= 曲げて)みて、曲がった向きから求める。
        /// アバターの元の姿勢(T ポーズなど)では腕・脚がまっすぐなので、今の形からは曲がる向きが分からないため。
        /// 調べたあとは当て直すので、姿勢は変わらない。求められなければ null
        /// </summary>
        public Vector3? LimbHinge(HumanBodyBones end)
        {
            var clone = CurrentClone;
            if (clone == null || !clone.IsValid || clone.Target.Animator == null || clone.Target.Animator.avatar == null) return null;
            string muscle;
            HumanBodyBones ub, lb;
            switch (end)
            {
                case HumanBodyBones.LeftHand: muscle = "Left Forearm Stretch"; ub = HumanBodyBones.LeftUpperArm; lb = HumanBodyBones.LeftLowerArm; break;
                case HumanBodyBones.RightHand: muscle = "Right Forearm Stretch"; ub = HumanBodyBones.RightUpperArm; lb = HumanBodyBones.RightLowerArm; break;
                case HumanBodyBones.LeftFoot: muscle = "Left Lower Leg Stretch"; ub = HumanBodyBones.LeftUpperLeg; lb = HumanBodyBones.LeftLowerLeg; break;
                case HumanBodyBones.RightFoot: muscle = "Right Lower Leg Stretch"; ub = HumanBodyBones.RightUpperLeg; lb = HumanBodyBones.RightLowerLeg; break;
                default: return null;
            }
            int m = Array.IndexOf(HumanTrait.MuscleName, muscle);
            Transform U = clone.Target.GetBone(ub), L = clone.Target.GetBone(lb), E = clone.Target.GetBone(end);
            if (m < 0 || U == null || L == null || E == null) return null;

            Vector3? hingeLocal = null;
            try
            {
                var handler = Handler(clone);
                var pose = new HumanPose();
                handler.GetHumanPose(ref pose);
                if (m >= pose.muscles.Length) return null;
                // 伸ばす筋肉の値を減らす = 曲げる(すでに深く曲がっていれば、さらに曲げる余地のぶんだけ)
                pose.muscles[m] = Mathf.Max(-1f, pose.muscles[m] - 0.4f);
                handler.SetHumanPose(ref pose);
                Vector3 d1 = L.position - U.position, d2 = E.position - L.position;
                if (Vector3.Angle(d1, d2) > 3f)
                    hingeLocal = Quaternion.Inverse(U.rotation) * Vector3.Cross(d1, d2).normalized; // 腕・ももの骨から見た軸(当て直した後の向きに直すため)
            }
            catch (Exception)
            {
                hingeLocal = null;
            }
            finally
            {
                Resample(); // 調べるために動かした姿勢を元に戻す
            }
            if (!hingeLocal.HasValue) return null;
            var h = U.rotation * hingeLocal.Value;
            return h.sqrMagnitude > 1e-8f ? h.normalized : (Vector3?)null;
        }

        /// <summary>微調整をまとめて置き換える(Undo・アバターの切り替え用)</summary>
        public void SetBoneOffsets(IEnumerable<KeyValuePair<HumanBodyBones, Quaternion>> offsets)
        {
            _boneOffsets.Clear();
            if (offsets != null)
                foreach (var kv in offsets) _boneOffsets[kv.Key] = kv.Value;
            Resample();
            Changed?.Invoke();
        }

        /// <summary>
        /// 反転・手の形・微調整をまとめて置き換え、当て直しは 1 回だけにする(Undo・Redo・撮影セットの呼び出し用)
        /// </summary>
        public void SetAdjustState(bool mirror, int leftHand, int rightHand, float[] leftCustom, float[] rightCustom,
            IEnumerable<KeyValuePair<HumanBodyBones, Quaternion>> offsets)
        {
            _mirror = mirror;
            _leftHand = leftHand;
            _rightHand = rightHand;
            _leftCustom = leftCustom != null ? (float[])leftCustom.Clone() : null;
            _rightCustom = rightCustom != null ? (float[])rightCustom.Clone() : null;
            _boneOffsets.Clear();
            if (offsets != null)
                foreach (var kv in offsets) _boneOffsets[kv.Key] = kv.Value;
            Resample();
            Changed?.Invoke();
        }

        public void ClearBoneOffsets()
        {
            if (_boneOffsets.Count == 0) return;
            _boneOffsets.Clear();
            Resample();
            Changed?.Invoke();
        }

        /// <summary>
        /// 今の姿勢(ポーズ + 微調整。目線は含めない)を、どのアバターにも使える Humanoid の .anim 用クリップにする。
        /// 保存はしない(呼び出し側で AssetDatabase.CreateAsset する)
        /// </summary>
        public AnimationClip BakeClip()
        {
            var clone = CurrentClone;
            if (clone == null || !clone.IsValid) return null;
            bool gaze = _gaze;
            _gaze = false;
            try
            {
                Resample();
                return PoseClipWriter.FromHumanoid(clone.Target);
            }
            finally
            {
                _gaze = gaze;
                Resample();
            }
        }

        // ---- 当て直し ------------------------------------------------------------

        /// <summary>元の姿勢から、ポーズ・表情・微調整・目線を当て直す(複製を作り直した・元の編集を写したときにも呼ぶ)</summary>
        public void Resample()
        {
            var clone = CurrentClone;
            if (clone == null || !clone.IsValid) return;
            ResampleCount++;
            ResampleTrace?.Invoke(this);
            _fingerCache[0] = _fingerCache[1] = null;
            clone.ResetPose();
            if (_sway != null) clone.PrepareSway(); // 揺れものの「元の形」は、元の姿勢のときに覚える
            CaptureRest(clone);
            if (_clip != null) clone.SamplePose(_clip, _time);
            ApplyMuscles(clone);
            if (_expression != null) clone.ApplyExpression(_expression, _expressionStrength);
            if (_faceShapes.Count > 0) clone.SetFaceShapes(_faceShapes);
            ApplyBoneOffsets(clone);
            clone.CapturePosedHead();
            if (_gaze) clone.ApplyGaze(_gazeTarget, _gazeHead, _gazeEyes);
            else clone.FollowMergedBones();
            if (_sway != null) clone.ApplySway(_sway);
        }

        /// <summary>元の姿勢(リセットした直後)の各骨のワールドの向き(左右反転の補正に使う)</summary>
        void CaptureRest(AvatarClone clone)
        {
            _restWorld.Clear();
            _restWorldT.Clear();
            for (var b = HumanBodyBones.Hips; b < HumanBodyBones.LastBone; b++)
            {
                var t = clone.Target.GetBone(b);
                if (t == null) continue;
                _restWorld[b] = t.rotation;
                _restWorldT[t] = t.rotation;
            }
        }

        void ApplyBoneOffsets(AvatarClone clone)
        {
            // 調整前の向きを先に全部覚えてから回す(ローカルの回転なので、回す順番によらない)
            _baseLocal.Clear();
            for (var b = HumanBodyBones.Hips; b < HumanBodyBones.LastBone; b++)
            {
                var t = clone.Target.GetBone(b);
                if (t != null) _baseLocal[b] = t.localRotation;
            }
            foreach (var kv in _boneOffsets)
            {
                var t = clone.Target.GetBone(kv.Key);
                if (t != null && _baseLocal.TryGetValue(kv.Key, out var baseLocal)) t.localRotation = baseLocal * kv.Value;
            }
        }

        /// <summary>撮影した PNG のファイル名に使う名前(ポーズ名 + 表情名)</summary>
        public string ShotName
        {
            get
            {
                string pose = _clip != null ? _clip.name : "";
                string face = _expression != null ? _expression.name : "";
                if (pose.Length > 0 && face.Length > 0) return pose + "_" + face;
                return pose + face;
            }
        }
    }
}
