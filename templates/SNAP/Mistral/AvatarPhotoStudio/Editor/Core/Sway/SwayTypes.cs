using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>揺れものの部位(名前から推定する)。ちょい引っぱり・部位ごとのオン/オフの単位</summary>
    public enum SwayGroup { Hair, Skirt, Tail, Ears, Chest, Other }

    public static class SwayGroups
    {
        public const int Count = 6;
        public static readonly string[] Labels = { "髪", "スカート・すそ", "しっぽ", "耳", "胸", "そのほか" };

        /// <summary>部位ごとの印の色(プレビューの「引っぱる」点)</summary>
        public static readonly Color[] Colors =
        {
            new Color(1f, 0.78f, 0.25f), new Color(0.95f, 0.45f, 0.75f), new Color(0.6f, 0.85f, 0.35f),
            new Color(0.55f, 0.75f, 1f), new Color(1f, 0.55f, 0.45f), new Color(0.8f, 0.8f, 0.8f),
        };
    }

    /// <summary>
    /// 被写体ごと・部位ごとの調整(ちょい引っぱり)。
    /// Push は被写体から見た向き(x = 右・y = 上・z = 前)の力で、重力 1 と同じ単位。Spread は体の軸から外へ(+)/内へ(-)の力
    /// </summary>
    [Serializable]
    public struct SwayTweak : IEquatable<SwayTweak>
    {
        public SwayGroup Group;
        public bool Off;          // この部位は揺らさない(ポーズのままの形)
        public Vector3 Push;
        public float Spread;

        public const float MaxPush = 1.5f;
        public const float MaxSpread = 1f;

        public bool IsDefault => !Off && Push.sqrMagnitude < 1e-8f && Mathf.Abs(Spread) < 1e-4f;

        public bool Equals(SwayTweak o) => Group == o.Group && Off == o.Off && Push == o.Push && Spread == o.Spread;
        public override bool Equals(object obj) => obj is SwayTweak o && Equals(o);
        public override int GetHashCode() => (Group, Off, Push, Spread).GetHashCode();
    }

    /// <summary>
    /// 揺れの計算に渡す値。全員で共有するもの(強さ・重力・風・床・体のコライダー)と、被写体ごとのもの(部位ごとの調整・オフ)を 1 つにまとめる
    /// </summary>
    public sealed class SwayParams : IEquatable<SwayParams>
    {
        /// <summary>なじませる強さ(0 = ポーズのまま 〜 1 = 計算どおり)。コライダーの押し出しは強さによらず当てる</summary>
        public float Amount = 1f;
        /// <summary>重力の倍率(アバターの PhysBone の Gravity に掛ける)</summary>
        public float Gravity = 1f;
        /// <summary>床(被写体の足元の高さ)より下へ行かないようにする</summary>
        public bool Floor = true;
        /// <summary>胴・脚・腕に自動のコライダーを付けて、スカートや髪のめり込みを防ぐ</summary>
        public bool BodyColliders = true;
        /// <summary>風(ワールドの向き × 強さ。重力 1 と同じ単位)</summary>
        public Vector3 Wind;
        /// <summary>なびき(0〜1)。毛束ごとの向き・強さのばらつきと、毛先の波打ち</summary>
        public float Turbulence;
        /// <summary>ばらつきの種。同じ種なら同じ形になる</summary>
        public int Seed = 1;
        /// <summary>部位ごとの調整(無い部位は既定)</summary>
        public readonly List<SwayTweak> Tweaks = new List<SwayTweak>();
        /// <summary>動画:時刻(秒。負なら時刻なし = 写真と同じ)。風の波打ち・強弱が Period(秒)で整数回まわる</summary>
        public float Time = -1f;
        public float Period;
        /// <summary>動画:前のコマからの追従(0 = しない 〜 1 = よく遅れる)。時刻が進んだときだけ前のコマの形を覚え直す</summary>
        public float Follow;

        public bool Timed => Time >= 0f && Period > 1e-3f;

        public SwayTweak TweakOf(SwayGroup g)
        {
            foreach (var t in Tweaks) if (t.Group == g) return t;
            return new SwayTweak { Group = g };
        }

        public bool Equals(SwayParams o)
        {
            if (o == null) return false;
            if (Amount != o.Amount || Gravity != o.Gravity || Floor != o.Floor || BodyColliders != o.BodyColliders
                || Wind != o.Wind || Turbulence != o.Turbulence || Seed != o.Seed
                || Time != o.Time || Period != o.Period || Follow != o.Follow) return false;
            for (int g = 0; g < SwayGroups.Count; g++)
                if (!TweakOf((SwayGroup)g).Equals(o.TweakOf((SwayGroup)g))) return false;
            return true;
        }

        public override bool Equals(object obj) => Equals(obj as SwayParams);
        public override int GetHashCode() => (Amount, Gravity, Floor, BodyColliders, Wind, Turbulence, Seed).GetHashCode();
    }

    /// <summary>風のプリセット(カメラから見た向きで決める。押したときのカメラの位置で、ステージから見た向きに直して覚える)</summary>
    public static class WindPresets
    {
        /// <summary>名前・強さ・カメラから見た風上の向き(度。0 = カメラの方から、90 = 画面の右から)・上下(度。+ で下から)・なびき</summary>
        public static readonly (string name, float strength, float fromAngle, float elevation, float turbulence, string tip)[] All =
        {
            ("なし", 0f, 0f, 0f, 0.3f, "風を止める(重力でなじむだけ)"),
            ("そよ風", 0.12f, -35f, 0f, 0.5f, "画面の左手前から、弱い風。毛先がふわっと流れる"),
            ("正面から", 0.35f, 0f, 5f, 0.3f, "カメラの方から吹く(髪が後ろへなびく)"),
            ("左から", 0.35f, -90f, 0f, 0.35f, "画面の左から右へ吹く"),
            ("右から", 0.35f, 90f, 0f, 0.35f, "画面の右から左へ吹く"),
            ("後ろから", 0.3f, 180f, 0f, 0.4f, "アバターの後ろから吹く(髪が前へ流れる)"),
            ("下から", 0.4f, 0f, 70f, 0.4f, "下から吹き上げる(スカート・髪がふわっと浮く)"),
            ("強風", 0.75f, -50f, 5f, 0.6f, "画面の左手前から強く吹く(大きくなびく)"),
        };
    }
}
