using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 3D 空間ゴボ投影(形ある光)で使う模様テクスチャをコードで生成・キャッシュする(外部素材ゼロ)。
    ///   1: ブラインド(斜めの横スリット + 縦ひも)
    ///   2: 窓枠(格子のある洋館/部屋の窓)
    ///   3: 木漏れ日(重なり合う葉の隙間から差し込む有機的な光)
    ///   4: レース(繊細なレースカーテンの透かし模様)
    ///   5: ステンドグラス(カラー RGBA:バラ窓と尖頭アーチの色ガラス)
    ///   6: スポット円(舞台・スタジオの円形スポットライト)
    /// </summary>
    public static class GoboPatterns
    {
        public const int None = 0;
        public const int Blinds = 1;
        public const int Window = 2;
        public const int Komorebi = 3;
        public const int Lace = 4;
        public const int StainedGlass = 5;
        public const int Spot = 6;
        public const int Count = 7;

        public static readonly string[] Labels =
        {
            "なし",
            "ブラインド",
            "窓枠",
            "木漏れ日",
            "レース",
            "ステンドグラス",
            "スポット円",
        };

        const int Size = 256;
        static readonly Texture2D[] Cache = new Texture2D[Count];

        static GoboPatterns()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Clear;
            EditorApplication.quitting += Clear;
        }

        /// <summary>透過カラー光として扱うゴボか(ステンドグラスのみ true)</summary>
        public static bool IsColor(int kind) => kind == StainedGlass;

        /// <summary>指定種類のゴボテクスチャを返す(0 または範囲外は白テクスチャ)</summary>
        public static Texture2D Get(int kind)
        {
            if (kind <= None || kind >= Count) return Texture2D.whiteTexture;
            if (Cache[kind] != null) return Cache[kind];

            bool repeat = kind == Blinds || kind == Komorebi || kind == Lace;
            // モノクロゴボはマスク値(Linear)、ステンドグラスは透過色(sRGB)として生成する
            var tex = new Texture2D(Size, Size, TextureFormat.RGBA32, true, !IsColor(kind))
            {
                name = "PhotoStudio_Gobo_" + kind,
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 1,
            };

            var px = new Color[Size * Size];
            switch (kind)
            {
                case Blinds: FillBlinds(px); break;
                case Window: FillWindow(px); break;
                case Komorebi: FillKomorebi(px); break;
                case Lace: FillLace(px); break;
                case StainedGlass: FillStainedGlass(px); break;
                case Spot: FillSpot(px); break;
            }
            tex.SetPixels(px);
            tex.Apply(true, false);
            Cache[kind] = tex;
            return tex;
        }

        // ---- 1: ブラインド(均等な横スリット + 細い縦ひも 2 本) ----
        static void FillBlinds(Color[] px)
        {
            const float inv = 1f / Size;
            var cordRow = new float[Size];
            for (int x = 0; x < Size; x++)
            {
                float u = (x + 0.5f) * inv;
                float d = Mathf.Min(Mathf.Abs(u - 0.22f), Mathf.Abs(u - 0.78f));
                cordRow[x] = Mathf.Lerp(0.15f, 1f, SmoothStep(0.006f, 0.013f, d));
            }
            for (int y = 0; y < Size; y++)
            {
                float v = (y + 0.5f) * inv;
                float f = Mathf.Repeat(v * 7f, 1f);
                float slit = SmoothStep(0.18f, 0.24f, f) * (1f - SmoothStep(0.76f, 0.82f, f));
                int row = y * Size;
                for (int x = 0; x < Size; x++)
                {
                    float val = slit * cordRow[x];
                    px[row + x] = new Color(val, val, val, 1f);
                }
            }
        }

        // ---- 2: 窓枠(2 列 × 3 段の格子窓) ----
        static void FillWindow(Color[] px)
        {
            const float inv = 1f / Size;
            for (int y = 0; y < Size; y++)
            {
                float dy = (y + 0.5f) * inv - 0.5f;
                float outerBottom = SmoothStep(-0.42f, -0.40f, dy);
                float hBar = SmoothStep(0.015f, 0.025f, Mathf.Abs(dy - 0.13f))
                           * SmoothStep(0.015f, 0.025f, Mathf.Abs(dy + 0.14f));
                float rowMask = outerBottom * hBar;
                int row = y * Size;
                if (rowMask <= 0.0001f)
                {
                    for (int x = 0; x < Size; x++) px[row + x] = new Color(0f, 0f, 0f, 1f);
                    continue;
                }
                for (int x = 0; x < Size; x++)
                {
                    float dx = Mathf.Abs((x + 0.5f) * inv - 0.5f);
                    float outerX = 1f - SmoothStep(0.37f, 0.39f, dx);
                    float topLimit = 0.42f - dx * dx * 0.22f;
                    float outerTop = 1f - SmoothStep(topLimit - 0.02f, topLimit, dy);
                    float vBar = SmoothStep(0.016f, 0.026f, dx);
                    float val = rowMask * outerX * outerTop * vBar;
                    px[row + x] = new Color(val, val, val, 1f);
                }
            }
        }

        // ---- 3: 木漏れ日(周期タイル対応の葉影 + バウンディングボックス加算の光玉) ----
        static void FillKomorebi(Color[] px)
        {
            const float inv = 1f / Size;
            var vals = new float[Size * Size];
            for (int y = 0; y < Size; y++)
            {
                float v = (y + 0.5f) * inv;
                int row = y * Size;
                for (int x = 0; x < Size; x++)
                {
                    float u = (x + 0.5f) * inv;
                    float n1 = PeriodicFbm3(u, v, 3);
                    float n2 = PeriodicNoise(u + 0.37f, v + 0.61f, 8) * 0.65f + PeriodicNoise(u + 0.19f, v + 0.41f, 16) * 0.35f;
                    float canopy = n1 * 0.62f + n2 * 0.38f;
                    vals[row + x] = SmoothStep(0.47f, 0.66f, canopy) * 0.85f;
                }
            }
            // 光玉 14 個を各バウンディングボックス内だけスタンプ(周期ラップ対応)
            for (int k = 0; k < 14; k++)
            {
                float cx = Hash1(k * 13.7f + 1.3f);
                float cy = Hash1(k * 29.1f + 5.7f);
                float rad = Mathf.Lerp(0.035f, 0.095f, Hash1(k * 41.3f + 2.1f));
                float a = Hash1(k * 7.9f) * Mathf.PI;
                float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
                float invRx = 1f / (rad * 1.25f), invRy = 1f / (rad * 0.85f);
                int rPx = Mathf.CeilToInt(rad * 1.3f * Size);
                int cxi = Mathf.RoundToInt(cx * Size);
                int cyi = Mathf.RoundToInt(cy * Size);
                for (int oy = -rPx; oy <= rPx; oy++)
                {
                    int py = ((cyi + oy) % Size + Size) % Size;
                    float ry = oy * inv;
                    int row = py * Size;
                    for (int ox = -rPx; ox <= rPx; ox++)
                    {
                        float rx = ox * inv;
                        float ex = (rx * ca + ry * sa) * invRx;
                        float ey = (-rx * sa + ry * ca) * invRy;
                        float d2 = ex * ex + ey * ey;
                        if (d2 >= 1f) continue;
                        float s = (1f - SmoothStep(0.45f, 1.0f, Mathf.Sqrt(d2))) * 0.55f;
                        int pxIdx = row + (((cxi + ox) % Size + Size) % Size);
                        vals[pxIdx] = Mathf.Clamp01(vals[pxIdx] + s);
                    }
                }
            }
            for (int i = 0; i < vals.Length; i++)
            {
                float v = vals[i];
                px[i] = new Color(v, v, v, 1f);
            }
        }

        // ---- 4: レース(繊細なダイヤ網目 + 花模様メダリオン) ----
        static void FillLace(Color[] px)
        {
            const float inv = 1f / Size;
            const float netScale = 14f * Mathf.PI;
            for (int y = 0; y < Size; y++)
            {
                float v = (y + 0.5f) * inv;
                int row = y * Size;
                for (int x = 0; x < Size; x++)
                {
                    float u = (x + 0.5f) * inv;
                    float mesh1 = Mathf.Abs(Mathf.Sin((u + v) * netScale));
                    float mesh2 = Mathf.Abs(Mathf.Sin((u - v) * netScale));
                    float netHole = SmoothStep(0.18f, 0.42f, Mathf.Min(mesh1, mesh2));

                    float med1 = LaceMedallion(u, v, out float eye1);
                    float med2 = LaceMedallion(u + 0.25f, v + 0.25f, out float eye2);
                    float med = Mathf.Max(med1, med2);
                    float thread = Mathf.Lerp(1f, 0.14f, med);
                    float val = Mathf.Max(Mathf.Clamp01(Mathf.Lerp(0.42f, 1f, netHole) * thread), Mathf.Max(eye1, eye2) * 0.95f);
                    px[row + x] = new Color(val, val, val, 1f);
                }
            }
        }

        static float LaceMedallion(float u, float v, out float eye)
        {
            float lx = (Mathf.Repeat(u * 2f, 1f) - 0.5f) * 2f;
            float ly = (Mathf.Repeat(v * 2f, 1f) - 0.5f) * 2f;
            float r2 = lx * lx + ly * ly;
            if (r2 > 0.50f) { eye = 0f; return 0f; }
            float r = Mathf.Sqrt(r2);
            eye = 1f - SmoothStep(0.06f, 0.11f, r);
            float ang = Mathf.Atan2(ly, lx);
            float petal = 0.42f + 0.13f * Mathf.Cos(ang * 8f);
            float ring = 1f - SmoothStep(0.04f, 0.11f, Mathf.Abs(r - petal));
            float inner = 1f - SmoothStep(0.03f, 0.08f, Mathf.Abs(r - 0.20f));
            float spoke = r < petal ? (1f - SmoothStep(0.04f, 0.12f, Mathf.Abs(Mathf.Sin(ang * 4f)) * r)) * 0.8f : 0f;
            return Mathf.Clamp01(Mathf.Max(ring, Mathf.Max(inner, spoke)));
        }

        // ---- 5: ステンドグラス(カラー RGBA:ゴシック尖頭アーチ + 上部バラ窓 + ダイヤ格子) ----
        static void FillStainedGlass(Color[] px)
        {
            const float inv = 1f / Size;
            const float archW = 0.66f;
            const float archY = 0.04f;
            const float cxLeft = -0.28f, cxRight = 0.28f, radArch = archW + 0.28f;
            const float roseOuter = 0.28f;

            for (int y = 0; y < Size; y++)
            {
                float v = (y + 0.5f) * inv;
                float py = (v - 0.5f) * 2f;
                int row = y * Size;
                if (py <= -0.88f || py >= 0.95f)
                {
                    for (int x = 0; x < Size; x++) px[row + x] = Color.clear;
                    continue;
                }
                for (int x = 0; x < Size; x++)
                {
                    float u = (x + 0.5f) * inv;
                    float pxCoord = (u - 0.5f) * 2f;
                    float ax = Mathf.Abs(pxCoord);
                    if (ax >= archW) { px[row + x] = Color.clear; continue; }

                    float borderDist;
                    if (py > archY)
                    {
                        float dyA = py - archY;
                        float dL = Mathf.Sqrt((pxCoord - cxLeft) * (pxCoord - cxLeft) + dyA * dyA);
                        float dR = Mathf.Sqrt((pxCoord - cxRight) * (pxCoord - cxRight) + dyA * dyA);
                        float archDist = Mathf.Max(dL, dR) - radArch;
                        if (archDist >= 0f) { px[row + x] = Color.clear; continue; }
                        borderDist = -archDist;
                    }
                    else
                    {
                        borderDist = Mathf.Min(archW - ax, py + 0.88f);
                    }

                    float lead = SmoothStep(0.015f, 0.032f, borderDist);
                    float ry = py - 0.34f;
                    float rr = Mathf.Sqrt(pxCoord * pxCoord + ry * ry);
                    Color glassCol;
                    if (rr < roseOuter)
                    {
                        float ang = Mathf.Atan2(ry, pxCoord);
                        float spoke = Mathf.Abs(Mathf.Sin(ang * 4f)) * rr;
                        float ring1 = Mathf.Abs(rr - 0.11f);
                        float ring2 = Mathf.Abs(rr - roseOuter);
                        lead *= SmoothStep(0.010f, 0.022f, Mathf.Min(spoke, Mathf.Min(ring1, ring2)));
                        glassCol = rr < 0.11f
                            ? new Color(1.00f, 0.86f, 0.28f, 1f)
                            : RosePalette(Mathf.FloorToInt(Mathf.Repeat(ang / (Mathf.PI * 2f), 1f) * 8f));
                    }
                    else
                    {
                        lead *= SmoothStep(0.008f, 0.022f, rr - roseOuter);
                        lead *= SmoothStep(0.014f, 0.028f, Mathf.Min(ax, Mathf.Abs(py - 0.04f)));
                        float du = (pxCoord + py * 0.72f) * 4.2f;
                        float dv = (pxCoord - py * 0.72f) * 4.2f;
                        float cellEdge = Mathf.Min(0.5f - Mathf.Abs(Mathf.Repeat(du, 1f) - 0.5f),
                                                   0.5f - Mathf.Abs(Mathf.Repeat(dv, 1f) - 0.5f));
                        lead *= SmoothStep(0.035f, 0.075f, cellEdge);
                        int idx = Mathf.Abs(Mathf.FloorToInt(du) * 3 + Mathf.FloorToInt(dv) * 5 + (pxCoord >= 0f ? 1 : 0));
                        glassCol = LancetPalette(idx);
                    }

                    float shimmer = 0.88f + 0.12f * PeriodicNoise(u * 2f, v * 2f, 8);
                    px[row + x] = new Color(
                        Mathf.Clamp01(glassCol.r * shimmer),
                        Mathf.Clamp01(glassCol.g * shimmer),
                        Mathf.Clamp01(glassCol.b * shimmer),
                        Mathf.Clamp01(lead));
                }
            }
        }

        static Color RosePalette(int sector)
        {
            switch (sector & 7)
            {
                case 0: return new Color(0.98f, 0.24f, 0.34f, 1f);
                case 1: return new Color(1.00f, 0.72f, 0.18f, 1f);
                case 2: return new Color(0.22f, 0.62f, 1.00f, 1f);
                case 3: return new Color(0.76f, 0.32f, 0.96f, 1f);
                case 4: return new Color(0.98f, 0.28f, 0.42f, 1f);
                case 5: return new Color(0.20f, 0.84f, 0.68f, 1f);
                case 6: return new Color(0.28f, 0.52f, 1.00f, 1f);
                default: return new Color(1.00f, 0.56f, 0.22f, 1f);
            }
        }

        static Color LancetPalette(int idx)
        {
            switch (idx % 6)
            {
                case 0: return new Color(0.22f, 0.52f, 0.98f, 1f);
                case 1: return new Color(0.96f, 0.32f, 0.38f, 1f);
                case 2: return new Color(1.00f, 0.76f, 0.26f, 1f);
                case 3: return new Color(0.24f, 0.82f, 0.82f, 1f);
                case 4: return new Color(0.68f, 0.34f, 0.94f, 1f);
                default: return new Color(0.32f, 0.86f, 0.54f, 1f);
            }
        }

        // ---- 6: スポット円 ----
        static void FillSpot(Color[] px)
        {
            const float inv = 1f / Size;
            for (int y = 0; y < Size; y++)
            {
                float dy = (y + 0.5f) * inv - 0.5f;
                int row = y * Size;
                for (int x = 0; x < Size; x++)
                {
                    float dx = (x + 0.5f) * inv - 0.5f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float val = r >= 0.46f ? 0f : (1f - SmoothStep(0.32f, 0.46f, r)) * Mathf.Lerp(0.86f, 1.0f, 1f - SmoothStep(0f, 0.36f, r));
                    px[row + x] = new Color(val, val, val, 1f);
                }
            }
        }

        // ---- ノイズ・補助 --------------------------------------------------------

        static float SmoothStep(float e0, float e1, float x)
        {
            float t = Mathf.Clamp01((x - e0) / Mathf.Max(e1 - e0, 1e-5f));
            return t * t * (3f - 2f * t);
        }

        static float Hash1(float n) => Mathf.Repeat(Mathf.Sin(n * 127.1f) * 43758.5453f, 1f);

        static float Hash2(int x, int y, int period)
        {
            x %= period; if (x < 0) x += period;
            y %= period; if (y < 0) y += period;
            uint h = (uint)(x * 374761393 + y * 668265263 + period * 1442695041);
            h = (h ^ (h >> 13)) * 1274126177u;
            return (h ^ (h >> 16)) * (1f / 4294967295f);
        }

        static float PeriodicNoise(float u, float v, int period)
        {
            float x = u * period, y = v * period;
            int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
            float fx = x - ix, fy = y - iy;
            fx = fx * fx * (3f - 2f * fx);
            fy = fy * fy * (3f - 2f * fy);
            float a = Hash2(ix, iy, period);
            float b = Hash2(ix + 1, iy, period);
            float c = Hash2(ix, iy + 1, period);
            float d = Hash2(ix + 1, iy + 1, period);
            return a + (b - a) * fx + (c - a + (a - b - c + d) * fx) * fy;
        }

        static float PeriodicFbm3(float u, float v, int basePeriod)
        {
            return 0.57f * PeriodicNoise(u, v, basePeriod)
                 + 0.29f * PeriodicNoise(u, v, basePeriod * 2)
                 + 0.14f * PeriodicNoise(u, v, basePeriod * 4);
        }

        /// <summary>生成キャッシュを解放する(テスト・終了時用)</summary>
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
