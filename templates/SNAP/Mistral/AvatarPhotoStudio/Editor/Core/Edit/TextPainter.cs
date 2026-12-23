using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// OS のフォントで文字を描く(日本語も出る)。Font.CreateDynamicFontFromOSFont で作ったフォントの文字の画像を、
    /// GL の四角で描き先(RenderTexture)へ並べる。
    ///
    /// 大きさの決め方:EditLayer.Size × 短い辺 = 1 行の高さ(行の間隔)。1 行の高さの中に、上の余白 0.15・上 0.88・下 0.27(em)を取る。
    /// 縁取り・影は、同じ文字を少しずつずらして「大きいほう」で重ねてから(何度描いても濃くならない)、まとめて重ねる。
    /// </summary>
    public sealed class TextPainter : IDisposable
    {
        const float LinePitchEm = 1.3f;     // 1 行の高さ(em)
        const float BaselineEm = 1.03f;     // 行の上端からベースラインまで(em)
        const int MaxRequestSize = 160;     // フォントの文字の画像を作る大きさの上限(px)
        const int MinRequestSize = 12;

        /// <summary>日本語の出るフォントを探す順番(最初に見つかったものを既定にする)</summary>
        static readonly string[] JapaneseFonts =
        {
            "Yu Gothic UI", "Yu Gothic", "Meiryo UI", "Meiryo", "BIZ UDPGothic", "MS UI Gothic", "MS PGothic", "MS Gothic",
            "Hiragino Sans", "Hiragino Kaku Gothic ProN", "Hiragino Kaku Gothic Pro", "Noto Sans CJK JP", "Noto Sans JP", "IPAexGothic", "TakaoPGothic",
        };

        static string[] _installed;
        static string _default;

        /// <summary>OS に入っているフォントの名前(名前順)</summary>
        public static string[] InstalledFonts
        {
            get
            {
                if (_installed == null)
                {
                    try { _installed = Font.GetOSInstalledFontNames().Distinct().OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray(); }
                    catch { _installed = Array.Empty<string>(); }
                }
                return _installed;
            }
        }

        /// <summary>既定のフォント(日本語の出るもの。見つからなければ Arial)</summary>
        public static string DefaultFont
        {
            get
            {
                if (_default != null) return _default;
                var set = new HashSet<string>(InstalledFonts, StringComparer.OrdinalIgnoreCase);
                _default = JapaneseFonts.FirstOrDefault(set.Contains) ?? (InstalledFonts.Length > 0 ? InstalledFonts[0] : "Arial");
                return _default;
            }
        }

        readonly Dictionary<string, Font> _fonts = new Dictionary<string, Font>();

        public Font GetFont(string name)
        {
            if (string.IsNullOrEmpty(name)) name = DefaultFont;
            if (_fonts.TryGetValue(name, out var f) && f != null) return f;
            // 日本語のフォントを後ろに足して、選んだフォントに無い字(漢字など)も出るようにする
            var names = new List<string> { name };
            if (!string.Equals(name, DefaultFont, StringComparison.OrdinalIgnoreCase)) names.Add(DefaultFont);
            f = Font.CreateDynamicFontFromOSFont(names.ToArray(), 64);
            if (f != null) f.hideFlags = HideFlags.HideAndDontSave;
            _fonts[name] = f;
            return f;
        }

        /// <summary>文字のまとまりの大きさ(px)。lineHeight = 1 行の高さ(px)</summary>
        public Vector2 Measure(string text, string fontName, bool bold, float lineHeight)
        {
            var font = GetFont(fontName);
            if (font == null || string.IsNullOrEmpty(text)) return new Vector2(lineHeight * 0.5f, lineHeight);
            int req = RequestSize(lineHeight);
            var style = bold ? FontStyle.Bold : FontStyle.Normal;
            font.RequestCharactersInTexture(text, req, style);
            float s = lineHeight / (req * LinePitchEm);
            var lines = SplitLines(text);
            float w = 0f;
            foreach (var line in lines) w = Mathf.Max(w, LineWidth(font, line, req, style) * s);
            return new Vector2(Mathf.Max(w, lineHeight * 0.3f), lines.Length * lineHeight);
        }

        static string[] SplitLines(string text) => text.Replace("\r\n", "\n").Split('\n');

        static int RequestSize(float lineHeight) => Mathf.Clamp(Mathf.RoundToInt(lineHeight / LinePitchEm), MinRequestSize, MaxRequestSize);

        static float LineWidth(Font font, string line, int req, FontStyle style)
        {
            float w = 0f;
            foreach (char c in line)
                if (font.GetCharacterInfo(c, out var ci, req, style)) w += ci.advance;
            return w;
        }

        /// <summary>
        /// 文字を 1 つ描く(描き先は乗算済みアルファの RenderTexture。呼び出し側で RenderTexture.active にしておく必要はない)。
        /// tmpA・tmpB は描き先と同じ大きさの作業用(中身は消える)
        /// </summary>
        public void Draw(Material mat, RenderTexture target, RenderTexture tmpA, RenderTexture tmpB, EditLayer l, float lineHeight,
            Vector2 center, float rotationDeg)
        {
            var font = GetFont(l.Font);
            if (font == null || string.IsNullOrEmpty(l.Text) || l.Opacity <= 0f) return;
            int req = RequestSize(lineHeight);
            var style = l.Bold ? FontStyle.Bold : FontStyle.Normal;
            // 文字の画像は、要求した文字を全部入れ直すと前の UV がずれるので、先に全部頼んでから並べる
            font.RequestCharactersInTexture(l.Text, req, style);
            var glyphs = Layout(font, l.Text, req, style, lineHeight, l.Align, center, rotationDeg);
            var fontTex = font.material != null ? font.material.mainTexture : null;
            if (fontTex == null || glyphs.Count == 0) return;

            // まとまり(tmpB)に 影 → 縁取り → 文字 の順で重ね、最後に不透明度をかけて描き先へ
            Clear(tmpB);
            float outline = l.Outline * lineHeight;
            if (l.Shadow && l.ShadowColor.a > 0f)
            {
                var off = l.ShadowOffset * lineHeight;
                DrawPart(mat, fontTex, tmpA, tmpB, glyphs, l.ShadowColor, off, outline);
            }
            if (outline > 0.25f && l.OutlineColor.a > 0f) DrawPart(mat, fontTex, tmpA, tmpB, glyphs, l.OutlineColor, Vector2.zero, outline);
            DrawPart(mat, fontTex, tmpA, tmpB, glyphs, l.Color, Vector2.zero, 0f);

            mat.SetVector(PhotoComposer.ColorId, new Vector4(1, 1, 1, l.Opacity));
            Graphics.Blit(tmpB, target, mat, PhotoComposer.PassPremulOver);
        }

        /// <summary>1 つの色の部分(影・縁取り・文字)を tmpA に「大きいほう」で描いてから、色の不透明度で tmpB に重ねる</summary>
        static void DrawPart(Material mat, Texture fontTex, RenderTexture tmpA, RenderTexture tmpB, List<Glyph> glyphs, Color color, Vector2 offset, float radius)
        {
            Clear(tmpA);
            var prev = RenderTexture.active;
            RenderTexture.active = tmpA;
            GL.PushMatrix();
            GL.LoadPixelMatrix(0, tmpA.width, 0, tmpA.height);
            mat.mainTexture = fontTex;
            mat.SetVector(PhotoComposer.ColorId, new Vector4(color.r, color.g, color.b, 1f));
            mat.SetPass(PhotoComposer.PassGlyphMax);
            GL.Begin(GL.QUADS);
            if (radius <= 0f) Emit(glyphs, offset);
            else
            {
                // 縁取り:外の輪 16 方向 + 内の輪 8 方向
                int outer = radius > 6f ? 24 : 16;
                for (int k = 0; k < outer; k++)
                {
                    float a = k * Mathf.PI * 2f / outer;
                    Emit(glyphs, offset + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * radius);
                }
                for (int k = 0; k < 8; k++)
                {
                    float a = (k + 0.5f) * Mathf.PI / 4f;
                    Emit(glyphs, offset + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * radius * 0.5f);
                }
                Emit(glyphs, offset);
            }
            GL.End();
            GL.PopMatrix();
            RenderTexture.active = prev;
            mat.SetVector(PhotoComposer.ColorId, new Vector4(1, 1, 1, color.a));
            Graphics.Blit(tmpA, tmpB, mat, PhotoComposer.PassPremulOver);
        }

        static void Clear(RenderTexture rt)
        {
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            GL.Clear(false, true, Color.clear);
            RenderTexture.active = prev;
        }

        struct Glyph { public Vector2 p0, p1, p2, p3; public Vector2 uv0, uv1, uv2, uv3; }

        static void Emit(List<Glyph> glyphs, Vector2 off)
        {
            foreach (var g in glyphs)
            {
                GL.TexCoord(g.uv0); GL.Vertex3(g.p0.x + off.x, g.p0.y + off.y, 0);
                GL.TexCoord(g.uv1); GL.Vertex3(g.p1.x + off.x, g.p1.y + off.y, 0);
                GL.TexCoord(g.uv2); GL.Vertex3(g.p2.x + off.x, g.p2.y + off.y, 0);
                GL.TexCoord(g.uv3); GL.Vertex3(g.p3.x + off.x, g.p3.y + off.y, 0);
            }
        }

        /// <summary>文字の四角を並べる(center = まとまりの中心(px)、rotation = 反時計回りの度)</summary>
        static List<Glyph> Layout(Font font, string text, int req, FontStyle style, float lineHeight, int align, Vector2 center, float rotationDeg)
        {
            var list = new List<Glyph>();
            float s = lineHeight / (req * LinePitchEm);
            var lines = SplitLines(text);
            var widths = lines.Select(line => LineWidth(font, line, req, style) * s).ToArray();
            float blockW = Mathf.Max(widths.Length > 0 ? widths.Max() : 0f, lineHeight * 0.3f);
            float blockH = lines.Length * lineHeight;
            var rot = Quaternion.Euler(0, 0, rotationDeg);
            Vector2 Tr(float x, float y) // まとまりの左下を 0 とした座標 → 描き先の座標
            {
                var v = rot * new Vector3(x - blockW * 0.5f, y - blockH * 0.5f, 0f);
                return new Vector2(center.x + v.x, center.y + v.y);
            }

            for (int i = 0; i < lines.Length; i++)
            {
                float pen = (blockW - widths[i]) * align * 0.5f;
                float baseline = blockH - i * lineHeight - BaselineEm * req * s;
                foreach (char c in lines[i])
                {
                    if (!font.GetCharacterInfo(c, out var ci, req, style)) continue;
                    float x0 = pen + ci.minX * s, x1 = pen + ci.maxX * s;
                    float y0 = baseline + ci.minY * s, y1 = baseline + ci.maxY * s;
                    if (x1 > x0 && y1 > y0)
                    {
                        list.Add(new Glyph
                        {
                            p0 = Tr(x0, y0), p1 = Tr(x1, y0), p2 = Tr(x1, y1), p3 = Tr(x0, y1),
                            uv0 = ci.uvBottomLeft, uv1 = ci.uvBottomRight, uv2 = ci.uvTopRight, uv3 = ci.uvTopLeft,
                        });
                    }
                    pen += ci.advance * s;
                }
            }
            return list;
        }

        public void Dispose()
        {
            foreach (var f in _fonts.Values) if (f != null) UnityEngine.Object.DestroyImmediate(f);
            _fonts.Clear();
        }
    }
}
