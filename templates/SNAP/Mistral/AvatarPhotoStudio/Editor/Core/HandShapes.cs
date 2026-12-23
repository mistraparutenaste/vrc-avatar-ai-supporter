using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 手の形(パー・グー・ピースなど)を、Humanoid の指の筋肉の値で決める。
    /// 筋肉の値なので、指の骨の向きや長さが違うアバターでも同じ形になる。
    /// 値は指ごとに 4 つ(付け根の曲げ・開き・2 番目の曲げ・3 番目の曲げ)、親指から小指まで 5 本で 20 個。
    /// </summary>
    public static class HandShapes
    {
        public static readonly string[] Labels =
        {
            "ポーズのまま", "パー", "力を抜く", "グー", "ピース", "指さし", "グッド",
            "ロックンロール", "中指を立てる", "小指を立てる", "輪っか(OK)", "がおー", "カスタム",
        };
        public const int Keep = 0;
        /// <summary>指のスライダー・ドラッグで作った形(値はウィンドウが持つ)</summary>
        public static int Custom => Labels.Length - 1;
        public const int ValueCount = 20;
        public static readonly string[] FingerLabels = { "親指", "人差し指", "中指", "薬指", "小指" };

        static readonly string[] Fingers = { "Thumb", "Index", "Middle", "Ring", "Little" };
        static readonly string[] Parts = { " 1 Stretched", " Spread", " 2 Stretched", " 3 Stretched" };

        /// <summary>
        /// 指ごとの (1 Stretched, Spread, 2 Stretched, 3 Stretched)。Stretched は -1 で曲げきる、1 で伸ばしきる。
        /// Spread は + で外へ開く(人差し指は親指側、薬指・小指は小指側、中指は薬指側へ)
        /// </summary>
        static readonly float[][,] Shapes =
        {
            null, // ポーズのまま
            new float[,] { { 0.6f, 0.6f, 0.6f, 0.6f }, { 0.8f, 0.6f, 0.8f, 0.8f }, { 0.8f, 0f, 0.8f, 0.8f }, { 0.8f, 0.4f, 0.8f, 0.8f }, { 0.8f, 0.8f, 0.8f, 0.8f } }, // パー
            new float[,] { { 0.1f, 0.2f, 0.2f, 0.2f }, { 0.25f, 0.1f, 0.3f, 0.3f }, { 0.1f, 0f, 0.2f, 0.2f }, { 0f, 0f, 0.1f, 0.1f }, { -0.1f, 0f, 0f, 0f } }, // 力を抜く
            new float[,] { { -0.3f, 0.3f, -0.7f, -0.7f }, { -1f, 0f, -1f, -1f }, { -1f, 0f, -1f, -1f }, { -1f, 0f, -1f, -1f }, { -1f, 0f, -1f, -1f } }, // グー
            new float[,] { { -0.4f, 0f, -0.8f, -0.8f }, { 0.8f, 0.7f, 0.8f, 0.8f }, { 0.8f, 0.9f, 0.8f, 0.8f }, { -1f, 0f, -1f, -1f }, { -1f, 0f, -1f, -1f } }, // ピース
            new float[,] { { -0.2f, 0f, -0.5f, -0.5f }, { 0.8f, 0f, 0.8f, 0.8f }, { -1f, 0f, -1f, -1f }, { -1f, 0f, -1f, -1f }, { -1f, 0f, -1f, -1f } }, // 指さし
            new float[,] { { 0.8f, 0.8f, 0.9f, 0.9f }, { -1f, 0f, -1f, -1f }, { -1f, 0f, -1f, -1f }, { -1f, 0f, -1f, -1f }, { -1f, 0f, -1f, -1f } }, // グッド
            new float[,] { { -0.4f, 0f, -0.8f, -0.8f }, { 0.8f, 0.3f, 0.8f, 0.8f }, { -1f, 0f, -1f, -1f }, { -1f, 0f, -1f, -1f }, { 0.8f, 0.5f, 0.8f, 0.8f } }, // ロックンロール
            new float[,] { { -0.3f, 0.3f, -0.7f, -0.7f }, { -1f, 0f, -1f, -1f }, { 0.8f, 0f, 0.8f, 0.8f }, { -1f, 0f, -1f, -1f }, { -1f, 0f, -1f, -1f } }, // 中指を立てる
            new float[,] { { -0.3f, 0.3f, -0.7f, -0.7f }, { -1f, 0f, -1f, -1f }, { -1f, 0f, -1f, -1f }, { -1f, 0f, -1f, -1f }, { 0.8f, 0.6f, 0.8f, 0.8f } }, // 小指を立てる
            new float[,] { { -0.8f, -0.8f, -0.8f, -0.8f }, { -0.2f, 0f, -1f, -1f }, { 0.7f, 0f, 0.7f, 0.7f }, { 0.7f, 0.3f, 0.7f, 0.7f }, { 0.7f, 0.6f, 0.7f, 0.7f } }, // 輪っか(OK):親指と人差し指の先が触れる値を探して決めた
            new float[,] { { 0.3f, 0.6f, -0.4f, -0.4f }, { 0.4f, 0.6f, -0.7f, -0.7f }, { 0.4f, 0.2f, -0.7f, -0.7f }, { 0.4f, 0.4f, -0.7f, -0.7f }, { 0.4f, 0.7f, -0.7f, -0.7f } }, // がおー
            null, // カスタム
        };

        static Dictionary<string, int> _muscleIndex;

        static int Muscle(string name)
        {
            if (_muscleIndex == null)
            {
                _muscleIndex = new Dictionary<string, int>();
                for (int i = 0; i < HumanTrait.MuscleCount; i++) _muscleIndex[HumanTrait.MuscleName[i]] = i;
            }
            return _muscleIndex.TryGetValue(name, out int idx) ? idx : -1;
        }

        static int MuscleOf(bool left, int value) => Muscle((left ? "Left " : "Right ") + Fingers[value / 4] + Parts[value % 4]);

        /// <summary>手の形を当てるか(ポーズのまま以外)</summary>
        public static bool IsValid(int shape) => shape > 0 && shape < Labels.Length;

        /// <summary>プリセットの値(20 個)。ポーズのまま・カスタムは null</summary>
        public static float[] Values(int shape)
        {
            if (shape <= 0 || shape >= Shapes.Length || Shapes[shape] == null) return null;
            var v = new float[ValueCount];
            for (int i = 0; i < ValueCount; i++) v[i] = Shapes[shape][i / 4, i % 4];
            return v;
        }

        /// <summary>muscles の片手の指を shape の形にする(Keep なら何もしない。カスタムは custom の値)</summary>
        public static void Apply(float[] muscles, bool left, int shape, float[] custom)
        {
            if (!IsValid(shape) || muscles == null) return;
            var values = shape == Custom ? custom : Values(shape);
            if (values == null || values.Length < ValueCount) return;
            for (int i = 0; i < ValueCount; i++)
            {
                int m = MuscleOf(left, i);
                if (m >= 0 && m < muscles.Length) muscles[m] = Mathf.Clamp(values[i], -1f, 1f);
            }
        }

        /// <summary>muscles から片手の指の値(20 個)を読む</summary>
        public static float[] Read(float[] muscles, bool left)
        {
            var v = new float[ValueCount];
            for (int i = 0; i < ValueCount; i++)
            {
                int m = MuscleOf(left, i);
                v[i] = muscles != null && m >= 0 && m < muscles.Length ? muscles[m] : 0f;
            }
            return v;
        }
    }

    /// <summary>
    /// ポーズの左右反転。筋肉の値の左右を入れ替える方法(ポーズ全体)と、
    /// ワールドの回転を体の中心の面で映す方法(調整・腕や脚のコピー)の 2 つを使う。
    /// </summary>
    public static class PoseMirror
    {
        static int[] _partner;   // 筋肉 i の左右反対側の筋肉(真ん中の筋肉は自分)
        static bool[] _negate;   // 左右の向きを持つ真ん中の筋肉(背骨・首・頭の左右の傾き・ひねり)は符号を変える

        static void Init()
        {
            if (_partner != null) return;
            int n = HumanTrait.MuscleCount;
            var names = HumanTrait.MuscleName;
            var index = new Dictionary<string, int>();
            for (int i = 0; i < n; i++) index[names[i]] = i;
            _partner = new int[n];
            _negate = new bool[n];
            for (int i = 0; i < n; i++)
            {
                string name = names[i];
                _partner[i] = i;
                if (name.StartsWith("Left ", StringComparison.Ordinal) && index.TryGetValue("Right " + name.Substring(5), out int r)) _partner[i] = r;
                else if (name.StartsWith("Right ", StringComparison.Ordinal) && index.TryGetValue("Left " + name.Substring(6), out int l)) _partner[i] = l;
                else if (name.Contains("Left-Right")) _negate[i] = true;
            }
        }

        /// <summary>ポーズ全体を左右反転する(筋肉の値の左右を入れ替え、体の位置・向きも映す)</summary>
        public static void Mirror(ref HumanPose pose)
        {
            Init();
            var m = pose.muscles;
            var src = (float[])m.Clone();
            for (int i = 0; i < m.Length && i < _partner.Length; i++)
                m[i] = _negate[i] ? -src[_partner[i]] : src[_partner[i]];
            pose.bodyPosition = new Vector3(-pose.bodyPosition.x, pose.bodyPosition.y, pose.bodyPosition.z);
            var q = pose.bodyRotation;
            pose.bodyRotation = new Quaternion(q.x, -q.y, -q.z, q.w);
        }

        /// <summary>回転を、法線 n の面で映した回転(映した向きの組をもう一度右手系に戻したもの)</summary>
        public static Quaternion MirrorRotation(Quaternion q, Vector3 n)
        {
            var v = new Vector3(q.x, q.y, q.z);
            var r = 2f * Vector3.Dot(v, n) * n - v;
            return new Quaternion(r.x, r.y, r.z, q.w);
        }

        /// <summary>左右反対側の骨(真ん中の骨は自分)</summary>
        public static HumanBodyBones Opposite(HumanBodyBones bone)
        {
            string s = bone.ToString();
            if (s.StartsWith("Left", StringComparison.Ordinal) && Enum.TryParse("Right" + s.Substring(4), out HumanBodyBones r)) return r;
            if (s.StartsWith("Right", StringComparison.Ordinal) && Enum.TryParse("Left" + s.Substring(5), out HumanBodyBones l)) return l;
            return bone;
        }

        /// <summary>腕(肩から指先まで)・脚(ももからつま先まで)の骨</summary>
        public static IEnumerable<HumanBodyBones> Limb(bool arm, bool left)
        {
            if (arm)
            {
                yield return left ? HumanBodyBones.LeftShoulder : HumanBodyBones.RightShoulder;
                yield return left ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm;
                yield return left ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm;
                yield return left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand;
                var first = left ? HumanBodyBones.LeftThumbProximal : HumanBodyBones.RightThumbProximal;
                var last = left ? HumanBodyBones.LeftLittleDistal : HumanBodyBones.RightLittleDistal;
                for (var b = first; b <= last; b++) yield return b;
            }
            else
            {
                yield return left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg;
                yield return left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg;
                yield return left ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot;
                yield return left ? HumanBodyBones.LeftToes : HumanBodyBones.RightToes;
            }
        }
    }
}
