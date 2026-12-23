using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// レンズ手前の前景ボケフレームをコードで生成・キャッシュする(外部素材ゼロ)。
    /// 中央(アバターの顔・上半身)は常に完全透明に保ち、四隅と画面端だけに自然な奥行きを作る。
    /// 各パーツのバウンディングボックス内だけをスタンプ描画するため初回生成は数ミリ秒で完了する。
    ///   1: 花枝(桜・小花の枝が四隅から覗く)
    ///   2: 草葉(緑の葉と茎が端から柔らかくかぶる)
    ///   3: レース(白いレースカーテンが上・左右から揺れる)
    ///   4: 窓枠(手前の暗い窓枠越しに撮った覗き構図)
    ///   5: 雨粒ガラス(画面周辺についた雨粒としずくの光の反射)
    /// </summary>
    public static class ForegroundFrames
    {
        public const int None = 0;
        public const int Blossom = 1;
        public const int Foliage = 2;
        public const int LaceCurtain = 3;
        public const int WindowEdge = 4;
        public const int RainGlass = 5;
        public const int Count = 6;

        public static readonly string[] Labels =
        {
            "なし",
            "花枝",
            "草葉",
            "レース",
            "窓枠",
            "雨粒ガラス",
        };

        const int Size = 256;
        static readonly Texture2D[] Cache = new Texture2D[Count];

        static ForegroundFrames()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Clear;
            EditorApplication.quitting += Clear;
        }

        public static Texture2D Get(int kind)
        {
            if (kind <= None || kind >= Count) return Texture2D.blackTexture;
            if (Cache[kind] != null) return Cache[kind];

            var tex = new Texture2D(Size, Size, TextureFormat.RGBA32, true, false)
            {
                name = "PhotoStudio_FgFrame_" + kind,
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 1,
            };

            var px = new Color[Size * Size];
            switch (kind)
            {
                case Blossom: FillBlossom(px); break;
                case Foliage: FillFoliage(px); break;
                case LaceCurtain: FillLaceCurtain(px); break;
                case WindowEdge: FillWindowEdge(px); break;
                case RainGlass: FillRainGlass(px); break;
            }
            ApplyCenterClear(px);
            tex.SetPixels(px);
            tex.Apply(true, false);
            Cache[kind] = tex;
            return tex;
        }

        // 中央エリアは必ず透明にして被写体の顔を遮らない
        static void ApplyCenterClear(Color[] px)
        {
            const float inv = 1f / Size;
            for (int y = 0; y < Size; y++)
            {
                float cy = ((y + 0.5f) * inv - 0.52f) / 0.36f;
                float cy2 = cy * cy;
                if (cy2 >= 1.40f) continue;
                int row = y * Size;
                for (int x = 0; x < Size; x++)
                {
                    if (px[row + x].a <= 0.0001f) continue;
                    float cx = ((x + 0.5f) * inv - 0.5f) / 0.34f;
                    float r2 = cx * cx + cy2;
                    if (r2 >= 1.40f) continue;
                    px[row + x].a *= SmoothStep(0.86f, 1.18f, Mathf.Sqrt(r2));
                }
            }
        }

        // ---- 1: 花枝(バウンディングボックススタンプ描画) ----
        static void FillBlossom(Color[] px)
        {
            StampBranch(px, -0.02f, 0.94f, 0.30f, 0.78f, 9f, true);
            StampBranch(px, 1.02f, 0.88f, 0.72f, 0.72f, 8f, false);
            StampBranch(px, 1.02f, 0.08f, 0.76f, 0.22f, 0f, true);

            const float inv = 1f / Size;
            for (int k = 0; k < 16; k++)
            {
                Vector2 p = BlossomPos(k);
                float rad = Mathf.Lerp(0.055f, 0.115f, Hash1(k * 17.3f + 0.7f));
                float maxR = rad * 1.25f;
                float rot = Hash1(k * 9.1f) * 6.283185f;
                float alphaMul = Mathf.Lerp(0.72f, 0.94f, Hash1(k * 5.3f));

                int x0 = Mathf.Max(0, Mathf.FloorToInt((p.x - maxR) * Size));
                int x1 = Mathf.Min(Size - 1, Mathf.CeilToInt((p.x + maxR) * Size));
                int y0 = Mathf.Max(0, Mathf.FloorToInt((p.y - maxR) * Size));
                int y1 = Mathf.Min(Size - 1, Mathf.CeilToInt((p.y + maxR) * Size));
                for (int y = y0; y <= y1; y++)
                {
                    float dy = (y + 0.5f) * inv - p.y;
                    int row = y * Size;
                    for (int x = x0; x <= x1; x++)
                    {
                        float dx = (x + 0.5f) * inv - p.x;
                        float r2 = dx * dx + dy * dy;
                        if (r2 > maxR * maxR) continue;
                        float r = Mathf.Sqrt(r2);
                        float ang = Mathf.Atan2(dy, dx) + rot;
                        float petalEdge = rad * (0.74f + 0.28f * Mathf.Cos(ang * 5f));
                        float a = 1f - SmoothStep(petalEdge * 0.70f, petalEdge * 1.06f, r);
                        if (a <= 0.001f) continue;

                        float core = 1f - SmoothStep(rad * 0.12f, rad * 0.28f, r);
                        Color petalCol = Color.Lerp(
                            new Color(1.00f, 0.80f, 0.87f, 1f),
                            new Color(1.00f, 0.95f, 0.97f, 1f),
                            SmoothStep(rad * 0.15f, rad * 0.85f, r));
                        petalCol = Color.Lerp(petalCol, new Color(0.98f, 0.76f, 0.42f, 1f), core * 0.75f);
                        petalCol.a = a * alphaMul;
                        px[row + x] = Over(px[row + x], petalCol);
                    }
                }
            }
        }

        static void StampBranch(Color[] px, float ax, float ay, float bx, float by, float waveFreq, bool useSin)
        {
            const float inv = 1f / Size;
            float pad = 0.045f;
            int x0 = Mathf.Max(0, Mathf.FloorToInt((Mathf.Min(ax, bx) - pad) * Size));
            int x1 = Mathf.Min(Size - 1, Mathf.CeilToInt((Mathf.Max(ax, bx) + pad) * Size));
            int y0 = Mathf.Max(0, Mathf.FloorToInt((Mathf.Min(ay, by) - pad) * Size));
            int y1 = Mathf.Min(Size - 1, Mathf.CeilToInt((Mathf.Max(ay, by) + pad) * Size));
            for (int y = y0; y <= y1; y++)
            {
                float v = (y + 0.5f) * inv;
                int row = y * Size;
                for (int x = x0; x <= x1; x++)
                {
                    float u = (x + 0.5f) * inv;
                    float wob = waveFreq > 0f ? (useSin ? Mathf.Sin(u * waveFreq) : Mathf.Cos(u * waveFreq)) * 0.02f : 0f;
                    float d = DistToSegment(u, v, ax, ay, bx, by + wob);
                    float a = (1f - SmoothStep(0.008f, 0.018f, d)) * 0.85f;
                    if (a > 0.001f) px[row + x] = Over(px[row + x], new Color(0.28f, 0.20f, 0.20f, a));
                }
            }
        }

        static Vector2 BlossomPos(int k)
        {
            switch (k)
            {
                case 0: return new Vector2(0.06f, 0.92f);
                case 1: return new Vector2(0.16f, 0.87f);
                case 2: return new Vector2(0.26f, 0.82f);
                case 3: return new Vector2(0.11f, 0.77f);
                case 4: return new Vector2(0.04f, 0.68f);
                case 5: return new Vector2(0.93f, 0.91f);
                case 6: return new Vector2(0.83f, 0.84f);
                case 7: return new Vector2(0.75f, 0.77f);
                case 8: return new Vector2(0.92f, 0.75f);
                case 9: return new Vector2(0.96f, 0.62f);
                case 10: return new Vector2(0.91f, 0.16f);
                case 11: return new Vector2(0.80f, 0.12f);
                case 12: return new Vector2(0.95f, 0.29f);
                case 13: return new Vector2(0.07f, 0.13f);
                case 14: return new Vector2(0.17f, 0.08f);
                default: return new Vector2(0.05f, 0.25f);
            }
        }

        // ---- 2: 草葉(バウンディングボックススタンプ描画) ----
        static void FillFoliage(Color[] px)
        {
            const float inv = 1f / Size;
            Color darkLeaf = new Color(0.11f, 0.26f, 0.14f, 1f);
            Color sunlitLeaf = new Color(0.32f, 0.56f, 0.24f, 1f);
            Color veinCol = new Color(0.50f, 0.72f, 0.34f, 1f);

            for (int k = 0; k < 22; k++)
            {
                Vector2 p = FoliageLeaf(k, out float angle, out float len, out float wid, out float bright);
                float ca = Mathf.Cos(angle), sa = Mathf.Sin(angle);
                float invLen = 1f / len, invWid = 1f / wid;
                float bound = len * 1.18f;
                int x0 = Mathf.Max(0, Mathf.FloorToInt((p.x - bound) * Size));
                int x1 = Mathf.Min(Size - 1, Mathf.CeilToInt((p.x + bound) * Size));
                int y0 = Mathf.Max(0, Mathf.FloorToInt((p.y - bound) * Size));
                int y1 = Mathf.Min(Size - 1, Mathf.CeilToInt((p.y + bound) * Size));

                for (int y = y0; y <= y1; y++)
                {
                    float dy = (y + 0.5f) * inv - p.y;
                    int row = y * Size;
                    for (int x = x0; x <= x1; x++)
                    {
                        float dx = (x + 0.5f) * inv - p.x;
                        float lx = (dx * ca + dy * sa) * invLen;
                        if (Mathf.Abs(lx) > 1.15f) continue;
                        float ly = (-dx * sa + dy * ca) * invWid;
                        if (Mathf.Abs(ly) > 1.25f) continue;

                        float profile = Mathf.Sqrt(Mathf.Max(0f, 1f - lx * lx)) * (1f - 0.18f * lx);
                        float a = 1f - SmoothStep(-0.18f, 0.12f, Mathf.Abs(ly) - profile);
                        if (a <= 0.001f) continue;

                        float vein = 1f - SmoothStep(0.02f, 0.12f, Mathf.Abs(ly));
                        Color col = Color.Lerp(darkLeaf, sunlitLeaf, bright * 0.7f + (lx * 0.5f + 0.5f) * 0.3f);
                        col = Color.Lerp(col, veinCol, vein * 0.22f);
                        col.a = a * 0.90f;
                        px[row + x] = Over(px[row + x], col);
                    }
                }
            }
        }

        static Vector2 FoliageLeaf(int k, out float angle, out float len, out float wid, out float bright)
        {
            float h1 = Hash1(k * 11.3f + 0.4f);
            float h2 = Hash1(k * 23.7f + 1.9f);
            bright = Hash1(k * 31.1f + 0.2f);
            len = Mathf.Lerp(0.12f, 0.22f, h1);
            wid = len * Mathf.Lerp(0.28f, 0.42f, h2);

            int corner = k % 4;
            float t = (k / 4) / 5.5f;
            switch (corner)
            {
                case 0:
                    angle = Mathf.Lerp(0.25f, 1.25f, t);
                    return new Vector2(Mathf.Lerp(-0.02f, 0.16f, t), Mathf.Lerp(0.02f, 0.22f, 1f - t * 0.5f));
                case 1:
                    angle = Mathf.Lerp(Mathf.PI - 0.25f, Mathf.PI - 1.25f, t);
                    return new Vector2(Mathf.Lerp(1.02f, 0.84f, t), Mathf.Lerp(0.02f, 0.24f, 1f - t * 0.5f));
                case 2:
                    angle = Mathf.Lerp(-0.25f, -1.10f, t);
                    return new Vector2(Mathf.Lerp(-0.02f, 0.20f, t), Mathf.Lerp(0.98f, 0.82f, t * 0.6f));
                default:
                    angle = Mathf.Lerp(Mathf.PI + 0.25f, Mathf.PI + 1.10f, t);
                    return new Vector2(Mathf.Lerp(1.02f, 0.80f, t), Mathf.Lerp(0.98f, 0.82f, t * 0.6f));
            }
        }

        // ---- 3: レースカーテン(上と左右の端からふんわり垂れる白レース) ----
        static void FillLaceCurtain(Color[] px)
        {
            const float inv = 1f / Size;
            for (int y = 0; y < Size; y++)
            {
                float v = (y + 0.5f) * inv;
                float powV = Mathf.Pow(v, 1.5f);
                float leftEdge = 0.14f + 0.10f * powV + 0.014f * Mathf.Sin(v * 24f);
                float rightEdge = 1f - (0.14f + 0.10f * powV + 0.014f * Mathf.Sin(v * 24f + 1.4f));
                bool nearTop = v > 0.78f;
                int row = y * Size;
                for (int x = 0; x < Size; x++)
                {
                    float u = (x + 0.5f) * inv;
                    if (!nearTop && u > leftEdge + 0.03f && u < rightEdge - 0.03f) continue;

                    float topEdge = 0.88f + 0.04f * Mathf.Cos((u - 0.5f) * Mathf.PI) - 0.014f * Mathf.Abs(Mathf.Sin(u * 22f));
                    float mL = 1f - SmoothStep(leftEdge - 0.07f, leftEdge + 0.03f, u);
                    float mR = SmoothStep(rightEdge - 0.03f, rightEdge + 0.07f, u);
                    float mT = SmoothStep(topEdge - 0.05f, topEdge + 0.04f, v);
                    float mask = Mathf.Max(mT, Mathf.Max(mL, mR));
                    if (mask <= 0.001f) continue;

                    float mesh = Mathf.Abs(Mathf.Sin((u + v) * 58f)) * Mathf.Abs(Mathf.Sin((u - v) * 58f));
                    float pattern = 0.52f + 0.48f * SmoothStep(0.12f, 0.55f, mesh);
                    float fold = 0.86f + 0.14f * Mathf.Sin(u * 42f + v * 4f);
                    float edgeGlow = Mathf.Max(
                        1f - SmoothStep(0f, 0.035f, Mathf.Abs(u - leftEdge)),
                        Mathf.Max(
                            1f - SmoothStep(0f, 0.035f, Mathf.Abs(u - rightEdge)),
                            1f - SmoothStep(0f, 0.035f, Mathf.Abs(v - topEdge))));
                    float a = mask * Mathf.Clamp01(0.45f * pattern + 0.38f * edgeGlow);
                    px[row + x] = new Color(0.99f * fold, 0.98f * fold, 0.97f * fold, a);
                }
            }
        }

        // ---- 4: 窓枠(暗い手前の窓枠越しに覗くシネマ構図) ----
        static void FillWindowEdge(Color[] px)
        {
            const float inv = 1f / Size;
            Color frameDark = new Color(0.09f, 0.09f, 0.11f, 1f);
            Color frameRim = new Color(0.28f, 0.27f, 0.30f, 1f);

            for (int y = 0; y < Size; y++)
            {
                float v = (y + 0.5f) * inv;
                float frameT = 1f - SmoothStep(0.06f, 0.09f, 1f - v);
                float frameB = 1f - SmoothStep(0.085f, 0.12f, v);
                float barT = 1f - SmoothStep(0.012f, 0.024f, Mathf.Abs(v - 0.86f));
                float yMask = Mathf.Max(Mathf.Max(frameT, frameB), barT * 0.92f);
                float borderY = Mathf.Min(v, 1f - v);
                int row = y * Size;
                for (int x = 0; x < Size; x++)
                {
                    float u = (x + 0.5f) * inv;
                    if (yMask <= 0.001f && u > 0.096f && u < 0.904f) continue;

                    float frameL = 1f - SmoothStep(0.065f, 0.095f, u);
                    float frameR = 1f - SmoothStep(0.065f, 0.095f, 1f - u);
                    float mask = Mathf.Max(yMask, Mathf.Max(frameL, frameR));
                    if (mask <= 0.001f) continue;

                    float borderX = Mathf.Min(u, 1f - u);
                    float edgeRim = 1f - SmoothStep(0.0f, 0.018f, Mathf.Abs(Mathf.Min(borderX, borderY) - 0.08f));
                    Color col = Color.Lerp(frameDark, frameRim, edgeRim * 0.55f);
                    col.a = mask * 0.96f;
                    px[row + x] = col;
                }
            }
        }

        // ---- 5: 雨粒ガラス(周辺曇り + 水滴 56 個バウンディングボックススタンプ) ----
        static void FillRainGlass(Color[] px)
        {
            const float inv = 1f / Size;
            // 1. うっすらとした曇り縁(画面端 24% のみ)
            for (int y = 0; y < Size; y++)
            {
                float v = (y + 0.5f) * inv;
                float dy = Mathf.Min(v, 1f - v);
                int row = y * Size;
                for (int x = 0; x < Size; x++)
                {
                    float u = (x + 0.5f) * inv;
                    float edgeDist = Mathf.Min(Mathf.Min(u, 1f - u), dy);
                    if (edgeDist >= 0.24f) continue;
                    float mist = (1f - SmoothStep(0.0f, 0.24f, edgeDist)) * 0.26f;
                    px[row + x] = new Color(0.84f, 0.90f, 0.98f, mist);
                }
            }

            // 2. 水滴 56 個を各バウンディングボックス内だけスタンプ
            for (int k = 0; k < 56; k++)
            {
                float ang = Hash1(k * 19.3f + 0.5f) * Mathf.PI * 2f;
                float ring = Mathf.Lerp(0.39f, 0.70f, Hash1(k * 7.1f + 2.3f));
                float cx = 0.5f + Mathf.Cos(ang) * ring;
                float cy = 0.5f + Mathf.Sin(ang) * ring;
                if (cx < -0.04f || cx > 1.04f || cy < -0.04f || cy > 1.04f) continue;

                float rad = Mathf.Lerp(0.008f, 0.032f, Mathf.Pow(Hash1(k * 37.7f + 1.1f), 1.8f));
                float maxRx = rad * 1.4f;
                float maxRy = rad * 1.4f / 0.78f;
                int x0 = Mathf.Max(0, Mathf.FloorToInt((cx - maxRx) * Size));
                int x1 = Mathf.Min(Size - 1, Mathf.CeilToInt((cx + maxRx) * Size));
                int y0 = Mathf.Max(0, Mathf.FloorToInt((cy - maxRy) * Size));
                int y1 = Mathf.Min(Size - 1, Mathf.CeilToInt((cy + maxRy) * Size));

                for (int y = y0; y <= y1; y++)
                {
                    float dy = ((y + 0.5f) * inv - cy) * 0.78f;
                    int row = y * Size;
                    for (int x = x0; x <= x1; x++)
                    {
                        float dx = (x + 0.5f) * inv - cx;
                        float r2 = dx * dx + dy * dy;
                        if (r2 > maxRx * maxRx) continue;
                        float r = Mathf.Sqrt(r2);
                        float body = 1f - SmoothStep(rad * 0.72f, rad * 1.02f, r);
                        if (body <= 0.001f) continue;

                        float rim = Mathf.Exp(-Mathf.Pow((r - rad * 0.84f) / (rad * 0.16f), 2f));
                        float bottomGlow = (1f - SmoothStep(-rad * 0.85f, -rad * 0.1f, dy)) * body;
                        float sdx = dx + rad * 0.28f, sdy = dy - rad * 0.30f;
                        float spec = 1f - SmoothStep(0f, rad * 0.28f, Mathf.Sqrt(sdx * sdx + sdy * sdy));

                        float bright = Mathf.Clamp01(0.48f + rim * 0.45f + bottomGlow * 0.42f + spec * 0.75f);
                        float a = Mathf.Clamp01(body * 0.44f + rim * 0.46f + spec * 0.62f);
                        px[row + x] = Over(px[row + x], new Color(0.86f * bright + 0.14f, 0.93f * bright + 0.07f, 1.0f, a));
                    }
                }
            }
        }

        // ---- 補助 ----------------------------------------------------------------

        static Color Over(Color dst, Color src)
        {
            float outA = src.a + dst.a * (1f - src.a);
            if (outA <= 1e-5f) return Color.clear;
            float inv = 1f / outA;
            float da = dst.a * (1f - src.a);
            return new Color(
                (src.r * src.a + dst.r * da) * inv,
                (src.g * src.a + dst.g * da) * inv,
                (src.b * src.a + dst.b * da) * inv,
                outA);
        }

        static float SmoothStep(float e0, float e1, float x)
        {
            float t = Mathf.Clamp01((x - e0) / Mathf.Max(e1 - e0, 1e-5f));
            return t * t * (3f - 2f * t);
        }

        static float Hash1(float n) => Mathf.Repeat(Mathf.Sin(n * 127.1f) * 43758.5453f, 1f);

        static float DistToSegment(float px, float py, float ax, float ay, float bx, float by)
        {
            float vx = bx - ax, vy = by - ay;
            float wx = px - ax, wy = py - ay;
            float t = Mathf.Clamp01((vx * wx + vy * wy) / Mathf.Max(vx * vx + vy * vy, 1e-6f));
            float dx = px - (ax + vx * t), dy = py - (ay + vy * t);
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        public static void Clear()
        {
            for (int i = 0; i < Cache.Length; i++)
            {
                if (Cache[i] != null) Object.DestroyImmediate(Cache[i]);
                Cache[i] = null;
            }
        }
    }
}
