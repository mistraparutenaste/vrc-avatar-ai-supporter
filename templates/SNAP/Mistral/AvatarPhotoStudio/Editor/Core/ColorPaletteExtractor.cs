using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// アバターの透過描画(またはピクセル配列)から、代表色カラーパレット(4〜8 色)と #RRGGBB を自動抽出する。
    /// 外部依存なし。メディアンカットで色空間を分割したのち、近すぎる色をまとめて肌・髪・目・服の代表色がバランスよく並ぶように選ぶ。
    /// </summary>
    public static class ColorPaletteExtractor
    {
        const int MaxSamples = 16384;
        const byte AlphaCutoff = 200;

        struct Bucket
        {
            public List<Color32> Colors;
            public int MinR, MaxR, MinG, MaxG, MinB, MaxB;

            public int RangeR => MaxR - MinR;
            public int RangeG => MaxG - MinG;
            public int RangeB => MaxB - MinB;
            public int MaxRange => Math.Max(RangeR, Math.Max(RangeG, RangeB));
            public float SplitScore => MaxRange * Mathf.Sqrt(Colors.Count);
        }

        struct Candidate
        {
            public Color Color;
            public int Weight;
            public float Prominence;
        }

        /// <summary>Texture2D から代表色を count 個抽出する(不透明画素のみ対象)</summary>
        public static List<Color> Extract(Texture2D tex, int count = 6)
        {
            if (tex == null) return new List<Color>();
            return ExtractFromPixels(tex.GetPixels32(), count);
        }

        /// <summary>Color32 配列から代表色を count 個抽出する(純粋計算・テスト用にも使用)</summary>
        public static List<Color> ExtractFromPixels(Color32[] pixels, int count = 6)
        {
            count = Mathf.Clamp(count, 1, 12);
            var result = new List<Color>();
            if (pixels == null || pixels.Length == 0) return result;

            int stride = Math.Max(1, pixels.Length / MaxSamples);
            var samples = new List<Color32>(Math.Min(pixels.Length, MaxSamples));
            for (int i = 0; i < pixels.Length; i += stride)
            {
                var p = pixels[i];
                if (p.a >= AlphaCutoff) samples.Add(p);
            }
            // ストライドで見つからなかった場合(アバターがごく小さい等)は全走査する
            if (samples.Count == 0 && stride > 1)
            {
                for (int i = 0; i < pixels.Length; i++)
                    if (pixels[i].a >= AlphaCutoff) samples.Add(pixels[i]);
            }
            if (samples.Count == 0) return result;

            int targetBuckets = Mathf.Clamp(count * 3, 12, 24);
            var buckets = new List<Bucket> { MakeBucket(samples) };

            while (buckets.Count < targetBuckets)
            {
                int bestIdx = -1;
                float bestScore = 0f;
                for (int i = 0; i < buckets.Count; i++)
                {
                    if (buckets[i].Colors.Count < 2 || buckets[i].MaxRange <= 2) continue;
                    float sc = buckets[i].SplitScore;
                    if (sc > bestScore) { bestScore = sc; bestIdx = i; }
                }
                if (bestIdx < 0) break;

                var b = buckets[bestIdx];
                int channel = b.RangeR >= b.RangeG && b.RangeR >= b.RangeB ? 0 : (b.RangeG >= b.RangeB ? 1 : 2);
                b.Colors.Sort((x, y) => Channel(x, channel).CompareTo(Channel(y, channel)));
                int mid = b.Colors.Count / 2;
                var left = b.Colors.GetRange(0, mid);
                var right = b.Colors.GetRange(mid, b.Colors.Count - mid);
                buckets[bestIdx] = MakeBucket(left);
                buckets.Add(MakeBucket(right));
            }

            var candidates = new List<Candidate>(buckets.Count);
            foreach (var b in buckets)
            {
                if (b.Colors.Count == 0) continue;
                long sr = 0, sg = 0, sb = 0;
                foreach (var c in b.Colors) { sr += c.r; sg += c.g; sb += c.b; }
                float n = b.Colors.Count;
                var col = new Color(sr / (255f * n), sg / (255f * n), sb / (255f * n), 1f);
                Color.RGBToHSV(col, out _, out float sat, out float val);
                // 極端な白飛び・黒つぶれより、衣装・髪・肌の固有色をやや優先する
                float toneBoost = val > 0.08f && val < 0.96f ? 1f : 0.72f;
                float satBoost = 0.75f + 0.35f * sat;
                candidates.Add(new Candidate { Color = col, Weight = b.Colors.Count, Prominence = b.Colors.Count * toneBoost * satBoost });
            }
            candidates.Sort((a, b) => b.Prominence.CompareTo(a.Prominence));

            // 近い色を省きながら代表色を選ぶ(足りない場合は距離しきい値を緩める。採用済み候補は再追加しない)
            float[] thresholds = { 0.22f, 0.14f, 0.08f, 0.03f, 0f };
            var used = new bool[candidates.Count];
            foreach (float minDist in thresholds)
            {
                float minSq = minDist * minDist;
                for (int idx = 0; idx < candidates.Count && result.Count < count; idx++)
                {
                    if (used[idx]) continue;
                    var c = candidates[idx];
                    if (TooClose(result, c.Color, minSq)) continue;
                    used[idx] = true;
                    result.Add(c.Color);
                }
                if (result.Count >= count) break;
            }

            // 見た目が整うよう、明るい色→濃い色の順(同程度なら色相順)に軽く並べる
            result.Sort((a, b) =>
            {
                float la = a.r * 0.299f + a.g * 0.587f + a.b * 0.114f;
                float lb = b.r * 0.299f + b.g * 0.587f + b.b * 0.114f;
                return lb.CompareTo(la);
            });
            return result;
        }

        /// <summary>#RRGGBB 形式の HEX 文字列(大文字)</summary>
        public static string ToHex(Color c)
        {
            int r = Mathf.Clamp(Mathf.RoundToInt(c.r * 255f), 0, 255);
            int g = Mathf.Clamp(Mathf.RoundToInt(c.g * 255f), 0, 255);
            int b = Mathf.Clamp(Mathf.RoundToInt(c.b * 255f), 0, 255);
            return $"#{r:X2}{g:X2}{b:X2}";
        }

        static Bucket MakeBucket(List<Color32> colors)
        {
            int minR = 255, maxR = 0, minG = 255, maxG = 0, minB = 255, maxB = 0;
            for (int i = 0; i < colors.Count; i++)
            {
                var c = colors[i];
                if (c.r < minR) minR = c.r; if (c.r > maxR) maxR = c.r;
                if (c.g < minG) minG = c.g; if (c.g > maxG) maxG = c.g;
                if (c.b < minB) minB = c.b; if (c.b > maxB) maxB = c.b;
            }
            return new Bucket { Colors = colors, MinR = minR, MaxR = maxR, MinG = minG, MaxG = maxG, MinB = minB, MaxB = maxB };
        }

        static byte Channel(Color32 c, int ch) => ch == 0 ? c.r : (ch == 1 ? c.g : c.b);

        static bool TooClose(List<Color> chosen, Color c, float minSq)
        {
            if (minSq <= 0f) return false;
            for (int i = 0; i < chosen.Count; i++)
            {
                float dr = chosen[i].r - c.r;
                float dg = chosen[i].g - c.g;
                float db = chosen[i].b - c.b;
                // 知覚に近い重み付き距離
                float sq = dr * dr * 0.30f + dg * dg * 0.59f + db * db * 0.11f;
                if (sq < minSq * 0.33f) return true;
            }
            return false;
        }
    }
}
