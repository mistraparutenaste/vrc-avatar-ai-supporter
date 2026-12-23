using System.Collections.Generic;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 付属のスタンプの画像をコードで作る(画像のファイルを同梱しない・著作物を含めない)。
    /// 形は符号付き距離で描くので、輪郭がなめらか。白い形(色はスタンプの色をかけて付ける)。
    /// 吹き出しは白の中身に灰色の縁、「NEW」は帯の上に文字を描く(文字は PhotoComposer が重ねる)
    /// </summary>
    public static class BuiltinStamps
    {
        public const int Size = 256;
        public static readonly string[] Labels = { "ハート", "星", "キラキラ", "吹き出し", "NEW" };

        static readonly Dictionary<BuiltinStamp, Texture2D> Cache = new Dictionary<BuiltinStamp, Texture2D>();

        /// <summary>スタンプの縦横比(幅 / 高さ)</summary>
        public static float Aspect(BuiltinStamp s) => s == BuiltinStamp.NewBadge ? 2.4f : s == BuiltinStamp.Bubble ? 1.25f : 1f;

        public static Texture2D Get(BuiltinStamp s)
        {
            if (Cache.TryGetValue(s, out var t) && t != null) return t;
            t = Make(s);
            Cache[s] = t;
            return t;
        }

        static Texture2D Make(BuiltinStamp s)
        {
            int w = Mathf.RoundToInt(Size * Mathf.Max(1f, Aspect(s))), h = Size;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, true, true)
            {
                name = "PhotoStudio_Stamp_" + s, hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp,
            };
            var px = new Color32[w * h];
            float aa = 1.5f / h; // 輪郭のなめらかさ(高さに対する割合)
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                // 座標:高さを -1〜1 にそろえる(横長のものは横に広い)
                var p = new Vector2((x + 0.5f - w * 0.5f) / (h * 0.5f), (y + 0.5f - h * 0.5f) / (h * 0.5f));
                Color c;
                switch (s)
                {
                    case BuiltinStamp.Heart: c = Fill(Heart(p * 0.62f + new Vector2(0f, 0.5f)) / 0.62f, aa); break;
                    case BuiltinStamp.Star: c = Fill(Star(p * 1.05f, 0.95f, 0.42f, 5), aa); break;
                    case BuiltinStamp.Sparkle: c = Fill(Star(p * 1.02f, 0.97f, 0.22f, 4), aa); break;
                    case BuiltinStamp.Bubble:
                    {
                        float d = Mathf.Min(Ellipse(p, new Vector2(1.15f, 0.78f), new Vector2(0f, 0.12f)), Tail(p));
                        float fill = Smooth(d + 0.06f, aa), edge = Smooth(d, aa);
                        var col = Color.Lerp(new Color(0.3f, 0.3f, 0.36f, 1f), Color.white, fill);
                        c = new Color(col.r, col.g, col.b, edge);
                        break;
                    }
                    default: c = Fill(RoundRect(p, new Vector2(Aspect(s) * 2f - 0.1f, 1.64f), 0.5f), aa); break; // 帯は画像いっぱい(座標は高さを -1〜1)
                }
                px[y * w + x] = c;
            }
            tex.SetPixels32(px);
            tex.Apply(true);
            return tex;
        }

        static Color Fill(float d, float aa) => new Color(1f, 1f, 1f, Smooth(d, aa));
        static float Smooth(float d, float aa) => Mathf.Clamp01(0.5f - d / (aa * 2f));

        // ---- 形(符号付き距離。中が負) ----

        static float Heart(Vector2 p)
        {
            // ハートの符号付き距離(下の頂点が (0,0)、上の丸の頂点が y≒1.1。Inigo Quilez の式)
            p.x = Mathf.Abs(p.x);
            if (p.y + p.x > 1f) return (p - new Vector2(0.25f, 0.75f)).magnitude - Mathf.Sqrt(2f) / 4f;
            float m = Mathf.Max(p.x + p.y, 0f) * 0.5f;
            float d = Mathf.Sqrt(Mathf.Min((p - new Vector2(0f, 1f)).sqrMagnitude, (p - new Vector2(m, m)).sqrMagnitude));
            return d * Mathf.Sign(p.x - p.y);
        }

        static float Star(Vector2 p, float outer, float inner, int n)
        {
            // 星形の多角形の符号付き距離(外の頂点と内の頂点を交互につなぐ)
            float best = float.MaxValue;
            bool inside = false;
            int count = n * 2;
            for (int i = 0; i < count; i++)
            {
                var a = Vertex(i, n, outer, inner);
                var b = Vertex(i + 1, n, outer, inner);
                best = Mathf.Min(best, SegDist(p, a, b));
                if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
            }
            return inside ? -best : best;
        }

        static Vector2 Vertex(int i, int n, float outer, float inner)
        {
            float ang = Mathf.PI * 0.5f + i * Mathf.PI / n;
            float r = i % 2 == 0 ? outer : inner;
            return new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * r;
        }

        static float SegDist(Vector2 p, Vector2 a, Vector2 b)
        {
            var ab = b - a;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Vector2.Dot(ab, ab));
            return (p - (a + ab * t)).magnitude;
        }

        static float Ellipse(Vector2 p, Vector2 r, Vector2 c)
        {
            var q = new Vector2((p.x - c.x) / r.x, (p.y - c.y) / r.y);
            return (q.magnitude - 1f) * Mathf.Min(r.x, r.y);
        }

        static float Tail(Vector2 p)
        {
            // 左下へのしっぽ(三角)
            var a = new Vector2(-0.55f, -0.35f); var b = new Vector2(-0.1f, -0.45f); var c = new Vector2(-0.85f, -0.95f);
            float d = Mathf.Min(SegDist(p, a, b), Mathf.Min(SegDist(p, b, c), SegDist(p, c, a)));
            bool inside = Cross(b - a, p - a) <= 0 && Cross(c - b, p - b) <= 0 && Cross(a - c, p - c) <= 0
                          || Cross(b - a, p - a) >= 0 && Cross(c - b, p - b) >= 0 && Cross(a - c, p - c) >= 0;
            return inside ? -d : d;
        }

        static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        static float RoundRect(Vector2 p, Vector2 size, float r)
        {
            var q = new Vector2(Mathf.Abs(p.x) - size.x * 0.5f + r, Mathf.Abs(p.y) - size.y * 0.5f + r);
            return new Vector2(Mathf.Max(q.x, 0f), Mathf.Max(q.y, 0f)).magnitude + Mathf.Min(Mathf.Max(q.x, q.y), 0f) - r;
        }
    }
}
