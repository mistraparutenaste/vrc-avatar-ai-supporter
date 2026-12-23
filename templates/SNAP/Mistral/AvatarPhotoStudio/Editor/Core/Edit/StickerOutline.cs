using System;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 白フチステッカーの「縁取りの型」を作る。不透明な画素からの距離(正確なユークリッド距離。Felzenszwalb の距離変換)を求め、
    /// 距離が太さ以内の所を 1(端は 1px でなめらかに)にする。写真の部分(元のアルファ)も含む。
    /// 結果は R の値だけを使う Texture2D(呼び出し側で破棄する)。
    /// </summary>
    public static class StickerOutline
    {
        const float Inf = 1e20f;

        /// <summary>アルファ(下の行から、width × height)から縁取りの型を作る。radiusPx = 縁取りの太さ(px)</summary>
        public static Texture2D Build(Color32[] px, int width, int height, float radiusPx)
        {
            var d2 = DistanceField(px, width, height, out var alpha);
            return BuildFromDistance(d2, alpha, width, height, radiusPx);
        }

        /// <summary>不透明画素からの二乗距離場と元のアルファを求める(太さスライダー変更時に再利用する)</summary>
        public static float[] DistanceField(Color32[] px, int width, int height, out byte[] alpha)
        {
            int n = width * height;
            var f = new float[n];
            alpha = new byte[n];
            for (int i = 0; i < n; i++)
            {
                byte a = px[i].a;
                alpha[i] = a;
                f[i] = a >= 128 ? 0f : Inf;
            }
            return Transform2D(f, width, height);
        }

        /// <summary>計算済みの距離場から、指定の太さ(radiusPx)の縁取りマスクを作る</summary>
        public static Texture2D BuildFromDistance(float[] d2, byte[] alpha, int width, int height, float radiusPx)
        {
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, true, true)
            {
                name = "PhotoStudio_StickerMask", hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
            };
            int n = width * height;
            var outPx = new Color32[n];
            for (int i = 0; i < n; i++)
            {
                float d = Mathf.Sqrt(d2[i]);
                float edge = Mathf.Clamp01(radiusPx + 0.5f - d);
                float cov = Mathf.Max(edge, alpha[i] / 255f);
                byte v = (byte)Mathf.Clamp(Mathf.RoundToInt(cov * 255f), 0, 255);
                outPx[i] = new Color32(v, v, v, v);
            }
            tex.SetPixels32(outPx);
            tex.Apply(true);
            return tex;
        }

        /// <summary>縁取りの被覆率(0〜1)。テスト用に公開</summary>
        public static float[] Coverage(Color32[] px, int width, int height, float radiusPx)
        {
            int n = width * height;
            var d2 = DistanceField(px, width, height, out var alpha);
            var cov = new float[n];
            for (int i = 0; i < n; i++)
            {
                float d = Mathf.Sqrt(d2[i]);
                float edge = Mathf.Clamp01(radiusPx + 0.5f - d);
                cov[i] = Mathf.Max(edge, alpha[i] / 255f);
            }
            return cov;
        }

        /// <summary>2 次元の二乗距離(列ごと → 行ごとに 1 次元の距離変換)</summary>
        static float[] Transform2D(float[] f, int w, int h)
        {
            int max = Math.Max(w, h);
            var line = new float[max];
            var outLine = new float[max];
            var v = new int[max];
            var z = new float[max + 1];
            // 列ごと
            for (int x = 0; x < w; x++)
            {
                for (int y = 0; y < h; y++) line[y] = f[y * w + x];
                Transform1D(line, h, outLine, v, z);
                for (int y = 0; y < h; y++) f[y * w + x] = outLine[y];
            }
            // 行ごと
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                Array.Copy(f, row, line, 0, w);
                Transform1D(line, w, outLine, v, z);
                Array.Copy(outLine, 0, f, row, w);
            }
            return f;
        }

        static void Transform1D(float[] f, int n, float[] d, int[] v, float[] z)
        {
            int k = 0;
            v[0] = 0;
            z[0] = float.NegativeInfinity;
            z[1] = float.PositiveInfinity;
            for (int q = 1; q < n; q++)
            {
                double s = Intersect(f, q, v[k]);
                while (k > 0 && s <= z[k])
                {
                    k--;
                    s = Intersect(f, q, v[k]);
                }
                k++;
                v[k] = q;
                z[k] = (float)s;
                z[k + 1] = float.PositiveInfinity;
            }
            k = 0;
            for (int q = 0; q < n; q++)
            {
                while (z[k + 1] < q) k++;
                int p = v[k];
                d[q] = (q - p) * (float)(q - p) + f[p];
            }
        }

        /// <summary>放物線 q と p の交わる位置(倍精度で計算する:Inf 同士の引き算で値が消えないように)</summary>
        static double Intersect(float[] f, int q, int p)
        {
            return (((double)f[q] + (double)q * q) - ((double)f[p] + (double)p * p)) / (2.0 * q - 2.0 * p);
        }
    }
}
