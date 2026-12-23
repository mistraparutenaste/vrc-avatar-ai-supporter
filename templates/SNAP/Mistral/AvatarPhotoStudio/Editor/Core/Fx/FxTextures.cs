using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 演出で使う画像をコードで作る(同梱の画像・著作物は使わない)。
    ///   Atlas    … 粒の形 8 種(4 × 2 マス。白い形とアルファ。色は粒ごとに頂点の色で付ける)
    ///   Gradient … グラデーション背景(上の色 → 下の色 + 光だまり)
    /// どちらもエディタを閉じるまで使い回す(HideAndDontSave)
    /// </summary>
    public static class FxTextures
    {
        public const int AtlasColumns = 4, AtlasRows = 2;
        const int Cell = 128;
        const int Sub = 4;   // 1 画素を 4 × 4 で調べて縁をなめらかにする

        static Texture2D _atlas;
        static Texture2D _gradient;
        static string _gradientKey;

        /// <summary>粒の形のアトラス(マスの並び:キラキラ・光の粒・花びら・雪 / ハート・泡・星・紙吹雪)</summary>
        public static Texture2D Atlas
        {
            get
            {
                if (_atlas != null) return _atlas;
                int w = Cell * AtlasColumns, h = Cell * AtlasRows;
                var px = new Color[w * h];
                for (int cell = 0; cell < AtlasColumns * AtlasRows; cell++)
                {
                    int cx = cell % AtlasColumns, cy = AtlasRows - 1 - cell / AtlasColumns; // 0 番を左上に
                    for (int y = 0; y < Cell; y++)
                    for (int x = 0; x < Cell; x++)
                    {
                        Color acc = default;
                        for (int sy = 0; sy < Sub; sy++)
                        for (int sx = 0; sx < Sub; sx++)
                        {
                            // マスの中の位置(-1〜1。上が +)
                            float u = ((x + (sx + 0.5f) / Sub) / Cell) * 2f - 1f;
                            float v = ((y + (sy + 0.5f) / Sub) / Cell) * 2f - 1f;
                            var c = Shape(cell, u, v);
                            acc += new Color(c.r * c.a, c.g * c.a, c.b * c.a, c.a); // 乗算済みで平均する(縁が黒ずまない)
                        }
                        acc /= Sub * Sub;
                        if (acc.a > 1e-4f) { acc.r /= acc.a; acc.g /= acc.a; acc.b /= acc.a; }
                        else acc = new Color(1f, 1f, 1f, 0f);
                        px[(cy * Cell + y) * w + cx * Cell + x] = acc;
                    }
                }
                _atlas = new Texture2D(w, h, TextureFormat.RGBA32, true, false)
                {
                    name = "PhotoStudio_FxAtlas", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Trilinear, anisoLevel = 1,
                };
                _atlas.SetPixels(px);
                _atlas.Apply(true, false);
                return _atlas;
            }
        }

        /// <summary>マス cell の形の (u, v) での色とアルファ(色は白〜少し影のある白)</summary>
        public static Color Shape(int cell, float u, float v)
        {
            float r = Mathf.Sqrt(u * u + v * v);
            switch (cell)
            {
                case FxKinds.Sparkle:
                {
                    // 十字の光の筋 + 斜めの短い筋 + 芯
                    float ax = Mathf.Abs(u), ay = Mathf.Abs(v);
                    float cross = Mathf.Exp(-ay * 34f) * Mathf.Pow(Mathf.Clamp01(1f - ax), 1.6f)
                                + Mathf.Exp(-ax * 34f) * Mathf.Pow(Mathf.Clamp01(1f - ay), 1.6f);
                    float d1 = Mathf.Abs(u - v) * 0.7071f, d2 = Mathf.Abs(u + v) * 0.7071f;
                    float diag = (Mathf.Exp(-d1 * 40f) + Mathf.Exp(-d2 * 40f)) * Mathf.Pow(Mathf.Clamp01(1f - r * 1.6f), 2f) * 0.45f;
                    float core = Mathf.Exp(-r * r * 60f) + Mathf.Exp(-r * r * 9f) * 0.35f;
                    return new Color(1f, 1f, 1f, Mathf.Clamp01(cross + diag + core) * Edge(r));
                }
                case FxKinds.Glow:
                {
                    // 丸いボケ玉:ふちが少し明るい
                    float disc = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((0.92f - r) / 0.08f));
                    float rim = Mathf.Exp(-Mathf.Pow((r - 0.8f) / 0.12f, 2f)) * 0.25f;
                    return new Color(1f, 1f, 1f, Mathf.Clamp01(disc * (0.55f + 0.2f * r) + rim));
                }
                case FxKinds.Petal:
                {
                    // 縦長の楕円の上に切れ込み。根元は少し濃い色
                    float x = u / 0.55f, y = (v + 0.05f) / 0.9f;
                    float e = x * x + y * y;
                    bool inside = e < 1f && !(v > 0.55f && Mathf.Abs(u) < (v - 0.55f) * 0.7f);
                    float shade = Mathf.Lerp(0.82f, 1f, Mathf.Clamp01((v + 1f) * 0.6f));
                    return new Color(shade, shade * 0.97f, shade * 0.98f, inside ? 1f : 0f);
                }
                case FxKinds.Snow:
                {
                    float a = Mathf.Clamp01(1f - r);
                    return new Color(1f, 1f, 1f, Mathf.Clamp01(Mathf.Pow(a, 1.3f) * 1.4f));
                }
                case FxKinds.Heart:
                {
                    float x = u * 1.25f, y = v * 1.25f + 0.15f;
                    float f = Mathf.Pow(x * x + y * y - 1f, 3f) - x * x * y * y * y;
                    float shade = Mathf.Lerp(0.85f, 1f, Mathf.Clamp01(v + 0.6f));
                    return new Color(shade, shade, shade, f <= 0f ? 1f : 0f);
                }
                case FxKinds.Bubble:
                {
                    // ふちの輪 + うっすらした中 + 光の点
                    float ring = Mathf.Exp(-Mathf.Pow((r - 0.86f) / 0.07f, 2f));
                    float inner = r < 0.9f ? 0.12f : 0f;
                    float hx = u + 0.35f, hy = v - 0.35f;
                    float hi = Mathf.Exp(-(hx * hx + hy * hy) / 0.012f);
                    return new Color(1f, 1f, 1f, Mathf.Clamp01(ring * 0.8f + inner + hi) * Edge(r));
                }
                case FxKinds.Star:
                {
                    // 5 つの角の星 + まわりの光
                    // 角 1 つ分(72°)を折り返して 0〜36° にし、角の先と谷を結ぶ線の内側かを見る
                    const float sector = 2f * Mathf.PI / 5f, inner = 0.34f, outer = 0.8f;
                    float a = Mathf.Repeat(Mathf.Atan2(u, v), sector);
                    if (a > sector * 0.5f) a = sector - a;
                    float px = r * Mathf.Cos(a), py = r * Mathf.Sin(a);
                    float vx = inner * Mathf.Cos(sector * 0.5f), vy = inner * Mathf.Sin(sector * 0.5f);
                    float side = (vx - outer) * py - vy * (px - outer);
                    float star = side >= 0f ? 1f : 0f;
                    float halo = Mathf.Exp(-r * r * 8f) * 0.3f;
                    return new Color(1f, 1f, 1f, Mathf.Clamp01(star + halo) * Edge(r));
                }
                case FxKinds.Confetti:
                {
                    bool inside = Mathf.Abs(u) < 0.42f && Mathf.Abs(v) < 0.8f;
                    float shade = Mathf.Lerp(0.88f, 1f, Mathf.Clamp01(u + 0.5f));
                    return new Color(shade, shade, shade, inside ? 1f : 0f);
                }
            }
            return Color.clear;
        }

        /// <summary>マスの縁で 0 にする(隣のマスへにじまないように)</summary>
        static float Edge(float r) => Mathf.Clamp01((1f - r) / 0.12f);

        /// <summary>アトラスのマス cell の UV の左下(マスの大きさは 1 / AtlasColumns × 1 / AtlasRows)</summary>
        public static Vector2 CellOrigin(int cell) =>
            new Vector2((cell % AtlasColumns) / (float)AtlasColumns, (AtlasRows - 1 - cell / AtlasColumns) / (float)AtlasRows);

        /// <summary>グラデーション背景(上 → 下 + 画面の中央やや上の光だまり)。同じ値なら作り直さない</summary>
        public static Texture2D Gradient(Color top, Color bottom, float glow, Color glowColor)
        {
            string key = $"{top}{bottom}{glow:0.###}{glowColor}";
            if (_gradient != null && _gradientKey == key) return _gradient;
            const int size = 256;
            if (_gradient == null)
                _gradient = new Texture2D(size, size, TextureFormat.RGBA32, false, false)
                {
                    name = "PhotoStudio_Gradient", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
                };
            var px = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                float v = (y + 0.5f) / size;
                // 上下の色はなめらかにつなぐ(中央付近がやや広い)
                var row = Color.Lerp(bottom, top, Mathf.SmoothStep(0f, 1f, v));
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size;
                    float dx = (u - 0.5f) * 1.4f, dy = v - 0.58f;
                    float g = glow * Mathf.Exp(-(dx * dx + dy * dy) / 0.09f);
                    var c = Color.Lerp(row, glowColor, Mathf.Clamp01(g));
                    // 帯が出ないよう、ごく弱い決まったノイズを足す
                    float n = (Hash(x, y) - 0.5f) / 255f;
                    px[y * size + x] = new Color(c.r + n, c.g + n, c.b + n, 1f);
                }
            }
            _gradient.SetPixels(px);
            _gradient.Apply(false, false);
            _gradientKey = key;
            return _gradient;
        }

        static float Hash(int x, int y)
        {
            uint h = (uint)(x * 374761393 + y * 668265263);
            h = (h ^ (h >> 13)) * 1274126177u;
            return (h ^ (h >> 16)) / (float)uint.MaxValue;
        }

        /// <summary>作った画像を捨てる(テスト用)</summary>
        public static void Clear()
        {
            if (_atlas != null) Object.DestroyImmediate(_atlas);
            if (_gradient != null) Object.DestroyImmediate(_gradient);
            _atlas = _gradient = null;
            _gradientKey = null;
        }
    }
}
