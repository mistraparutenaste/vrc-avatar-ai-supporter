using System;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 被写体の置き場所。ステージ(① の元のアバターの足元)から見た、右へ・前へ・上への距離(m)と向き(度)。
    /// すべて 0 なら、① は元のアバターと同じ場所・向き
    /// </summary>
    [Serializable]
    public struct SubjectPlacement : IEquatable<SubjectPlacement>
    {
        public float Right;
        public float Forward;
        public float Up;
        public float Yaw;

        public SubjectPlacement(float right, float forward, float up, float yaw)
        {
            Right = right; Forward = forward; Up = up; Yaw = yaw;
        }

        /// <summary>ステージの足元 stage から見たこの置き場所(ワールド)</summary>
        public Pose ToWorld(Pose stage) =>
            new Pose(stage.position + stage.rotation * new Vector3(Right, Up, Forward), stage.rotation * Quaternion.Euler(0f, Yaw, 0f));

        public bool Approximately(SubjectPlacement o, float eps = 1e-3f) =>
            Mathf.Abs(Right - o.Right) < eps && Mathf.Abs(Forward - o.Forward) < eps && Mathf.Abs(Up - o.Up) < eps
            && Mathf.Abs(Mathf.DeltaAngle(Yaw, o.Yaw)) < eps * 100f;

        public bool Equals(SubjectPlacement o) => Right == o.Right && Forward == o.Forward && Up == o.Up && Yaw == o.Yaw;
        public override bool Equals(object obj) => obj is SubjectPlacement o && Equals(o);
        public override int GetHashCode() => (Right, Forward, Up, Yaw).GetHashCode();
    }

    /// <summary>並びのプリセット(全員をまとめて置き直す)</summary>
    public enum SubjectLayout { Line, FaceToFace, Close, Depth, Circle }

    public static class SubjectLayouts
    {
        public static readonly string[] Labels = { "横並び", "向かい合う", "寄り添う", "前後", "囲む" };
        public static readonly string[] Tooltips =
        {
            "横並び\n全員を横一列に、正面を向けて並べる",
            "向かい合う\n左右に分かれて、向かい合わせにする",
            "寄り添う\n横一列で、少し内側(30°)を向ける",
            "前後\n奥へ少しずつずらして、斜めに並べる",
            "囲む\n円の上に並べて、中心を向ける",
        };

        public const float DefaultSpacing = 0.6f;
        public const float MinSpacing = 0.3f;
        public const float MaxSpacing = 2f;

        /// <summary>count 人を layout で並べたときの、i 番目の置き場所</summary>
        public static SubjectPlacement Of(SubjectLayout layout, int i, int count, float spacing)
        {
            count = Mathf.Max(1, count);
            float c = i - (count - 1) * 0.5f; // 中央からの番号のずれ
            switch (layout)
            {
                case SubjectLayout.FaceToFace:
                {
                    if (count == 1) return default;
                    bool left = i % 2 == 0;
                    int row = i / 2, rows = (count + 1) / 2;
                    float z = -(row - (rows - 1) * 0.5f) * spacing;
                    return new SubjectPlacement(left ? -spacing * 0.5f : spacing * 0.5f, z, 0f, left ? 90f : -90f);
                }
                case SubjectLayout.Close:
                {
                    float x = c * spacing * 0.75f;
                    float yaw = Mathf.Abs(c) < 1e-3f ? 0f : (c < 0f ? 30f : -30f);
                    return new SubjectPlacement(x, 0f, 0f, yaw);
                }
                case SubjectLayout.Depth:
                    return new SubjectPlacement(c * spacing * 0.5f, -i * spacing, 0f, 0f);
                case SubjectLayout.Circle:
                {
                    if (count == 1) return default;
                    float r = spacing * 0.5f / Mathf.Sin(Mathf.PI / count);
                    float a = (180f + c * 360f / count) * Mathf.Deg2Rad;
                    float x = Mathf.Sin(a) * r, z = Mathf.Cos(a) * r;
                    float yaw = Mathf.Atan2(-x, -z) * Mathf.Rad2Deg;
                    return new SubjectPlacement(x, z, 0f, yaw);
                }
                default:
                    return new SubjectPlacement(c * spacing, 0f, 0f, 0f);
            }
        }
    }

    /// <summary>
    /// 撮影用シーンの被写体 1 人分:元のアバター・撮影用の複製・ポーズを当てる係・置き場所。
    /// ポーズ・表情・目線などは被写体ごとの PoseApplier が持つので、ほかの被写体には影響しない
    /// </summary>
    public sealed class StudioSubject : IDisposable
    {
        /// <summary>被写体ごとの色(番号の印・ボタン)</summary>
        public static readonly Color[] Colors =
        {
            new Color(1f, 0.62f, 0.2f), new Color(0.3f, 0.7f, 1f), new Color(0.45f, 0.85f, 0.4f), new Color(1f, 0.45f, 0.7f),
        };
        public static readonly string[] Numbers = { "①", "②", "③", "④" };

        public AvatarTarget Source { get; internal set; } = AvatarTarget.None;
        public AvatarClone Clone { get; internal set; }
        public PoseApplier Pose { get; }
        public SubjectPlacement Placement { get; internal set; }
        public bool Visible { get; internal set; } = true;

        public bool IsValid => Clone != null && Clone.IsValid;

        internal StudioSubject()
        {
            Pose = new PoseApplier(() => Clone);
        }

        public void Dispose()
        {
            Pose.Dispose();
            Clone?.Dispose();
            Clone = null;
        }
    }
}
