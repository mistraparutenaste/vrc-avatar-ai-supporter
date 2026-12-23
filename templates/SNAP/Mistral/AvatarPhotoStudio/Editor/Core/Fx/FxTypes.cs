using System;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>粒の種類 1 つ分の既定(→ FxKinds)</summary>
    public sealed class FxKind
    {
        public string Name;
        public string Tooltip;
        public int Cell;            // 粒の形のアトラス(FxTextures.Atlas)の何番目のマス
        public int MaxCount;        // 量 1 のときの数
        public float BaseSize;      // 大きさ 1 のときの粒の直径(m)
        public float SizeMin = 0.6f, SizeMax = 1.4f; // 粒ごとの大きさの幅(倍率)
        public bool Glow;           // 光る粒(色を足す)。false なら不透明度で重ねる
        public float Lit;           // ライトの色と明るさで染める割合(0 = 自分で光る 〜 1 = ライトどおり)
        public Color Color = Color.white;
        public float Variety = 0.3f;
        public bool Tilt;           // 3D の傾きを縦横比で表す(花びら・紙吹雪)
        public bool Palette;        // 6 色を順に使う(紙吹雪)
        public Vector2 Opacity = new Vector2(0.85f, 1f); // ふつうの粒の不透明度の幅
        // ---- 動画での動き(→ ParticleField。時刻があるときだけ) ----
        public float Fall;          // 範囲の上下を 1 秒に何回ぶん進むか(+ で降る、- で昇る。0 で動かない)
        public float Wobble;        // 左右のゆれの幅(範囲の横幅に対する割合)
        public bool Spin;           // くるくる回る(花びら・紙吹雪)
        public float Twinkle;       // きらめき(大きさが脈打つ量。0〜1)
    }

    /// <summary>粒の種類(並びは保存する番号なので、増やすときは後ろに足す)</summary>
    public static class FxKinds
    {
        public const int Sparkle = 0, Glow = 1, Petal = 2, Snow = 3, Heart = 4, Bubble = 5, Star = 6, Confetti = 7;

        public static readonly FxKind[] All =
        {
            new FxKind { Name = "キラキラ", Tooltip = "十字に光るきらめき", Cell = 0, MaxCount = 160, BaseSize = 0.06f, SizeMin = 0.4f, SizeMax = 1.6f,
                Glow = true, Color = new Color(1f, 0.95f, 0.82f), Variety = 0.3f, Twinkle = 0.7f },
            new FxKind { Name = "光の粒", Tooltip = "ふわっと光る丸い粒(ボケ玉)", Cell = 1, MaxCount = 240, BaseSize = 0.045f, SizeMin = 0.3f, SizeMax = 1.8f,
                Glow = true, Color = new Color(1f, 0.88f, 0.65f), Variety = 0.4f, Fall = -0.04f, Wobble = 0.01f, Twinkle = 0.3f },
            new FxKind { Name = "花びら", Tooltip = "桜のような花びら", Cell = 2, MaxCount = 160, BaseSize = 0.045f, SizeMin = 0.7f, SizeMax = 1.3f,
                Lit = 1f, Color = new Color(1f, 0.8f, 0.87f), Variety = 0.25f, Tilt = true, Fall = 0.1f, Wobble = 0.035f, Spin = true },
            new FxKind { Name = "雪", Tooltip = "やわらかい雪", Cell = 3, MaxCount = 400, BaseSize = 0.03f, SizeMin = 0.4f, SizeMax = 1.5f,
                Lit = 0.6f, Color = Color.white, Variety = 0.1f, Opacity = new Vector2(0.7f, 1f), Fall = 0.12f, Wobble = 0.015f },
            new FxKind { Name = "ハート", Tooltip = "小さなハート", Cell = 4, MaxCount = 60, BaseSize = 0.07f, SizeMin = 0.6f, SizeMax = 1.4f,
                Lit = 0.35f, Color = new Color(1f, 0.45f, 0.62f), Variety = 0.3f, Fall = -0.07f, Wobble = 0.02f },
            new FxKind { Name = "泡", Tooltip = "透きとおった泡", Cell = 5, MaxCount = 80, BaseSize = 0.06f, SizeMin = 0.4f, SizeMax = 1.6f,
                Lit = 0.5f, Color = new Color(0.82f, 0.95f, 1f), Variety = 0.15f, Opacity = new Vector2(0.75f, 1f), Fall = -0.1f, Wobble = 0.02f },
            new FxKind { Name = "星", Tooltip = "光る星の形", Cell = 6, MaxCount = 100, BaseSize = 0.055f, SizeMin = 0.5f, SizeMax = 1.5f,
                Glow = true, Color = new Color(1f, 0.92f, 0.55f), Variety = 0.35f, Twinkle = 0.6f },
            new FxKind { Name = "紙吹雪", Tooltip = "お祝いの紙吹雪(6 色)", Cell = 7, MaxCount = 240, BaseSize = 0.035f, SizeMin = 0.7f, SizeMax = 1.3f,
                Lit = 1f, Color = new Color(1f, 0.35f, 0.45f), Variety = 0.15f, Tilt = true, Palette = true, Fall = 0.16f, Wobble = 0.02f, Spin = true },
        };

        public static readonly string[] Labels = Array.ConvertAll(All, k => k.Name);

        public static FxKind Of(int kind) => All[Mathf.Clamp(kind, 0, All.Length - 1)];

        /// <summary>層の粒の数</summary>
        public static int CountOf(FxLayer layer) => layer == null || !layer.On ? 0 : Mathf.RoundToInt(Of(layer.Kind).MaxCount * Mathf.Clamp01(layer.Amount));

        /// <summary>紙吹雪の 6 色(1 色目は層の色に置き換える)</summary>
        public static readonly Color[] ConfettiColors =
        {
            new Color(1f, 0.35f, 0.45f), new Color(1f, 0.82f, 0.25f), new Color(0.35f, 0.8f, 1f),
            new Color(0.5f, 0.92f, 0.5f), new Color(0.75f, 0.5f, 1f), new Color(1f, 1f, 1f),
        };
    }

    /// <summary>粒の並べる範囲</summary>
    public static class FxRegion
    {
        public const int Around = 0, Front = 1, Back = 2, All = 3;
        public static readonly string[] Labels = { "まわり", "手前", "奥", "全体" };
        public static readonly string[] Tooltips =
        {
            "まわり\n被写体を囲むように散らす",
            "手前\nカメラと被写体の間に散らす(被写界深度をオンにすると前ボケになる)",
            "奥\n被写体の後ろに散らす",
            "全体\n手前・まわり・奥に散らす",
        };
    }

    /// <summary>粒の層 1 つ分の設定</summary>
    [Serializable]
    public sealed class FxLayer
    {
        public bool On;
        public int Kind;
        public float Amount = 0.5f;     // 量(0〜1。種類の最大数に掛ける)
        public float Size = 1f;         // 大きさ(0.2〜3)
        public Color Color = FxKinds.All[0].Color;
        public float Variety = 0.3f;    // 色のばらつき(0〜1)
        public float Glow = 1f;         // 明るさ(0〜3)
        public float Opacity = 1f;      // 効果量(濃さ・不透明度。0〜1)
        public int Region;              // FxRegion
        public float Spread = 1f;       // 広がり(0.3〜3)
        public Vector3 Offset;          // 位置ずらし(カメラ基準: x=左右, y=上下, z=前後。m)
        public int Seed = 1;            // 配置の種

        public bool Active => On && Amount > 1e-3f && Size > 1e-3f && Opacity > 1e-3f;

        /// <summary>kind の既定の色・ばらつきで作る(オフ)</summary>
        public static FxLayer Of(int kind)
        {
            var l = new FxLayer();
            l.SetKind(kind);
            return l;
        }

        /// <summary>種類を変え、色・大きさ・明るさ・ばらつきを種類の既定にする</summary>
        public void SetKind(int kind)
        {
            var k = FxKinds.Of(kind);
            Kind = Mathf.Clamp(kind, 0, FxKinds.All.Length - 1);
            Color = k.Color;
            Variety = k.Variety;
            Size = 1f;
            Glow = 1f;
            Opacity = 1f;
        }

        public FxLayer Clone() => (FxLayer)MemberwiseClone();

        public void Sanitize()
        {
            Kind = Mathf.Clamp(Kind, 0, FxKinds.All.Length - 1);
            Amount = Mathf.Clamp01(Amount);
            Size = Mathf.Clamp(Size, 0.2f, 3f);
            Variety = Mathf.Clamp01(Variety);
            Glow = Mathf.Clamp(Glow, 0f, 3f);
            Opacity = Mathf.Clamp01(Opacity);
            Region = Mathf.Clamp(Region, 0, FxRegion.Labels.Length - 1);
            Spread = Mathf.Clamp(Spread, 0.3f, 3f);
            Offset = new Vector3(
                Mathf.Clamp(Offset.x, -3f, 3f),
                Mathf.Clamp(Offset.y, -3f, 3f),
                Mathf.Clamp(Offset.z, -3f, 3f));
        }
    }

    /// <summary>雰囲気スタジオで変える部分</summary>
    public static class MoodPart
    {
        public const int Light = 1, Effects = 2, Background = 4, Fx = 8, All = 15;
        public static readonly int[] Each = { Light, Effects, Background, Fx };
        public static readonly string[] Labels = { "ライト・影", "効果", "背景", "演出" };
        public static readonly string[] Tooltips =
        {
            "ライト・ゴボ・体の影・体の陰・環境遮蔽(AO)・床の影",
            "色の調整・トーンカーブ・ブルーム・ブラックミスト・周辺減光・被写界深度・前景ボケ",
            "背景(グラデーション・単色・透過・ホリゾント壁)・リフレクション床\n※ワールド背景時は維持(「透過」系のみ切替)",
            "パーティクル(粒)・光の演出(光の筋・フレア・光の漏れ・粒子感)・足元ミスト/深度フォグ",
        };
    }
}
