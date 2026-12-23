using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 撮った写真に編集内容(PhotoEditDoc)を当てて、仕上がりの絵を作る。すべて GPU(Shaders/PhotoStudioEdit.shader)。
    ///   1. 切り抜き・回転・反転(+ ステッカーの余白)
    ///   2. フィルタ(付属の色のセット × 強さ)→ 色の調整 + LUT
    ///   3. 白フチステッカー(縁取りの型は CPU の距離変換)。ここから乗算済みアルファ
    ///   4. スタンプ・文字(重ねた順)
    ///   5. フレーム → 透かし
    ///   6. 真っすぐなアルファに戻す
    /// 色は PNG の値のまま扱う(テクスチャ・描き先をリニア扱いで作り、値を変換しない)。
    /// プレビューは長辺を縮めた大きさで同じ手順を通す。大きさはすべて「短い辺に対する割合」で決めるので、保存と見た目がそろう。
    /// </summary>
    public sealed class PhotoComposer : IDisposable
    {
        public const string ShaderName = "Hidden/SNAPPhotoStudio/Edit";
        public const int PassTransform = 0, PassGrade = 1, PassSticker = 2, PassQuad = 3, PassGlyph = 4, PassPremultiply = 5,
            PassUnpremultiply = 6, PassFill = 7, PassPremulOver = 8, PassGlyphMax = 9, PassToDisplay = 10;

        public static readonly int ColorId = Shader.PropertyToID("_Color");
        static readonly int UVXId = Shader.PropertyToID("_UVX"), UVYId = Shader.PropertyToID("_UVY");
        static readonly int A0Id = Shader.PropertyToID("_A0"), A1Id = Shader.PropertyToID("_A1"), A2Id = Shader.PropertyToID("_A2");
        static readonly int SplitSId = Shader.PropertyToID("_SplitS"), SplitHId = Shader.PropertyToID("_SplitH");
        static readonly int FrameId = Shader.PropertyToID("_Frame"), LutId = Shader.PropertyToID("_Lut"), LutParamsId = Shader.PropertyToID("_LutParams");
        static readonly int MaskId = Shader.PropertyToID("_Mask"), StickerColorId = Shader.PropertyToID("_StickerColor");
        static readonly int ShadowParamsId = Shader.PropertyToID("_ShadowParams"), BgColorId = Shader.PropertyToID("_BgColor");

        Material _mat;
        Texture3D _identityLut;
        Texture3D _lut;
        string _lutPath, _lutError;
        DateTime _lutTime;
        Texture2D _mask;
        string _maskKey;
        string _distKey;
        float[] _distField;
        byte[] _distAlpha;
        int _distW, _distH;
        RenderTexture _proxy;
        string _proxyKey;
        readonly Dictionary<string, (Texture2D tex, DateTime time)> _images = new Dictionary<string, (Texture2D, DateTime)>();
        public readonly TextPainter Text = new TextPainter();

        public Material Mat
        {
            get
            {
                if (_mat != null) return _mat;
                var shader = Shader.Find(ShaderName);
                if (shader == null || !shader.isSupported) return null;
                _mat = new Material(shader) { name = "PhotoStudio_Edit", hideFlags = HideFlags.HideAndDontSave };
                return _mat;
            }
        }

        /// <summary>シェーダーが使えるか</summary>
        public bool Available => Mat != null;

        /// <summary>直近の LUT の読み込みの失敗の理由(無ければ null)</summary>
        public string LutError => _lutError;

        // ---- 画像の読み込み ----

        /// <summary>PNG / JPG を読む(値を変換しないリニア扱い。呼び出し側で破棄する)。hasAlpha = 透明な画素があるか</summary>
        public static Texture2D LoadImage(string path, out bool hasAlpha)
        {
            hasAlpha = false;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false, true)
            {
                name = Path.GetFileName(path), hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
            };
            if (!tex.LoadImage(File.ReadAllBytes(path), false)) { Object.DestroyImmediate(tex); return null; }
            hasAlpha = HasTransparency(tex);
            return tex;
        }

        /// <summary>はっきり透明な画素(アルファ 250 未満)が全体の 0.5% 以上あるか</summary>
        public static bool HasTransparency(Texture2D tex)
        {
            if (tex.format == TextureFormat.RGB24) return false;
            var px = tex.GetPixels32();
            int count = 0, need = Mathf.Max(1, px.Length / 200);
            for (int i = 0; i < px.Length; i += 3)
                if (px[i].a < 250 && ++count * 3 >= need) return true;
            return false;
        }

        /// <summary>スタンプ・フレーム・透かしの画像(パスごとに覚える。ファイルが変われば読み直す)</summary>
        public Texture2D GetImage(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string full = ResolvePath(path);
            if (!File.Exists(full)) return null;
            var time = File.GetLastWriteTimeUtc(full);
            if (_images.TryGetValue(full, out var e) && e.tex != null && e.time == time) return e.tex;
            if (e.tex != null) Object.DestroyImmediate(e.tex);
            var tex = LoadImage(full, out _);
            if (tex != null)
            {
                // 縮小してもギザギザしないようにミップマップを付ける
                var mip = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, true, true)
                {
                    name = tex.name, hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear,
                };
                mip.SetPixels32(tex.GetPixels32());
                mip.Apply(true);
                Object.DestroyImmediate(tex);
                tex = mip;
            }
            _images[full] = (tex, time);
            return tex;
        }

        /// <summary>Assets/ からのパスはプロジェクトの場所に足す</summary>
        public static string ResolvePath(string path)
        {
            if (string.IsNullOrEmpty(path) || Path.IsPathRooted(path)) return path;
            return Path.Combine(Directory.GetParent(Application.dataPath).FullName, path);
        }

        // ---- 大きさ ----

        /// <summary>回転した後の元の画像の大きさ</summary>
        public static Vector2Int RotatedSize(int srcW, int srcH, int rotate90) => (rotate90 & 1) == 1 ? new Vector2Int(srcH, srcW) : new Vector2Int(srcW, srcH);

        /// <summary>仕上がりの大きさ(元の大きさで描いたとき)と、ステッカーの余白(px)</summary>
        public static Vector2Int OutputSize(int srcW, int srcH, PhotoEditDoc d, bool srcHasAlpha, out int pad)
        {
            var r = RotatedSize(srcW, srcH, d.Rotate90);
            int w = Mathf.Max(1, Mathf.RoundToInt(d.Crop.width * r.x));
            int h = Mathf.Max(1, Mathf.RoundToInt(d.Crop.height * r.y));
            pad = 0;
            if (d.Sticker && srcHasAlpha)
            {
                float shortSide = Mathf.Min(w, h);
                float extra = d.StickerWidth + (d.StickerShadow ? d.StickerShadowOffset.magnitude + d.StickerShadowBlur * 0.03f : 0f);
                pad = Mathf.CeilToInt(extra * shortSide) + 2;
            }
            return new Vector2Int(w + pad * 2, h + pad * 2);
        }

        /// <summary>重ねる物の中心(px)と大きさ(px)。W×H = 仕上がりの大きさ</summary>
        public (Vector2 center, Vector2 size) LayerBox(EditLayer l, float W, float H)
        {
            float shortSide = Mathf.Min(W, H);
            float h = l.Size * shortSide;
            Vector2 size;
            switch (l.Kind)
            {
                case EditLayerKind.Text: size = Text.Measure(l.Text, l.Font, l.Bold, h); break;
                case EditLayerKind.BuiltinStamp: size = new Vector2(h * BuiltinStamps.Aspect(l.Stamp), h); break;
                default:
                {
                    var tex = GetImage(l.ImagePath);
                    float aspect = tex != null ? (float)tex.width / tex.height : 1f;
                    size = new Vector2(h * aspect, h);
                    break;
                }
            }
            var p = new Vector2(l.Position.x * W, l.Position.y * H);
            var center = new Vector2(p.x + (1 - l.Align) * size.x * 0.5f, p.y - l.VAlign * size.y * 0.5f);
            return (center, size);
        }

        // ---- 合成 ----

        /// <summary>
        /// 仕上がりを描く(真っすぐなアルファの RenderTexture。呼び出し側で Release・破棄する)。
        /// watermark = 透かしの設定(null なら入れない)。maxLongSide = 長辺の上限(0 なら元の大きさ)
        /// </summary>
        public RenderTexture Compose(Texture2D src, bool srcHasAlpha, PhotoEditDoc doc, EditSettings watermark, int maxLongSide = 0)
        {
            if (src == null) throw new ArgumentNullException(nameof(src));
            var mat = Mat;
            if (mat == null) throw new InvalidOperationException("仕上げのシェーダーが見つからないか、この環境では使えません。");
            doc.Sanitize();

            var full = OutputSize(src.width, src.height, doc, srcHasAlpha, out int fullPad);
            float scale = maxLongSide > 0 ? Mathf.Min(1f, maxLongSide / (float)Mathf.Max(full.x, full.y)) : 1f;
            int W = Mathf.Max(1, Mathf.RoundToInt(full.x * scale)), H = Mathf.Max(1, Mathf.RoundToInt(full.y * scale));
            float pad = fullPad * scale;
            bool sticker = doc.Sticker && srcHasAlpha;

            var prevActive = RenderTexture.active;
            RenderTexture a = null, b = null, tmpA = null, tmpB = null;
            var result = NewRT(W, H);
            try
            {
                // 1. 切り抜き・回転・反転
                var source = Proxy(src, scale);
                a = Temp(W, H);
                SetTransform(mat, doc, W, H, pad);
                Graphics.Blit(source, a, mat, PassTransform);

                // 2. 色
                mat.SetVector(FrameId, new Vector4((float)W / H, 0.37f, full.y / 1.6f, 0f));
                mat.SetTexture(LutId, IdentityLut);
                mat.SetVector(LutParamsId, Vector4.zero);
                if (doc.Filter > 0 && doc.FilterAmount > 0f)
                {
                    b = Temp(W, H);
                    SetGrade(mat, PhotoFilters.All[doc.Filter].adjust, doc.FilterAmount);
                    Graphics.Blit(a, b, mat, PassGrade);
                    (a, b) = (b, a);
                }
                var lut = LoadLut(doc.LutPath);
                if (!doc.Adjust.IsIdentity || (lut != null && doc.LutAmount > 0f))
                {
                    if (b == null) b = Temp(W, H);
                    SetGrade(mat, doc.Adjust, 1f);
                    if (lut != null && doc.LutAmount > 0f)
                    {
                        mat.SetTexture(LutId, lut);
                        mat.SetVector(LutParamsId, new Vector4(doc.LutAmount, lut.width, 0, 0));
                    }
                    Graphics.Blit(a, b, mat, PassGrade);
                    (a, b) = (b, a);
                    mat.SetVector(LutParamsId, Vector4.zero);
                }

                // 3. ステッカー(ここから乗算済み)
                if (sticker)
                {
                    float shortSide = Mathf.Min(W, H) - pad * 2f;
                    var mask = StickerMask(a, doc, doc.StickerWidth * shortSide, src);
                    mat.SetTexture(MaskId, mask);
                    mat.SetVector(StickerColorId, Vec(doc.StickerColor));
                    var off = doc.StickerShadowOffset * shortSide;
                    mat.SetVector(ShadowParamsId, doc.StickerShadow
                        ? new Vector4(off.x / W, off.y / H, doc.StickerShadowBlur * 0.03f * shortSide / H, doc.StickerShadowStrength)
                        : Vector4.zero);
                    mat.SetVector(BgColorId, doc.StickerBackground ? Vec(doc.StickerBackgroundColor, 1f) : Vector4.zero);
                    Graphics.Blit(a, result, mat, PassSticker);
                }
                else Graphics.Blit(a, result, mat, PassPremultiply);

                // 4. スタンプ・文字
                bool needText = doc.Layers.Exists(l => l.Kind == EditLayerKind.Text || (l.Kind == EditLayerKind.BuiltinStamp && l.Stamp == BuiltinStamp.NewBadge))
                                || (watermark != null && watermark.WatermarkKind == 0);
                if (needText) { tmpA = Temp(W, H); tmpB = Temp(W, H); }
                foreach (var l in doc.Layers) DrawLayer(mat, result, tmpA, tmpB, l, W, H);

                // 5. フレーム → 透かし
                DrawFrame(mat, result, doc, W, H);
                if (watermark != null && watermark.HasWatermark)
                {
                    var wm = watermark.WatermarkLayer((float)W / H, out _);
                    DrawLayer(mat, result, tmpA, tmpB, wm, W, H);
                }

                // 6. 真っすぐなアルファに戻す
                if (b == null) b = Temp(W, H);
                Graphics.Blit(result, b, mat, PassUnpremultiply);
                Graphics.Blit(b, result);
                return result;
            }
            catch
            {
                Free(result);
                throw;
            }
            finally
            {
                RenderTexture.active = prevActive;
                Release(a); Release(b); Release(tmpA); Release(tmpB);
            }
        }

        /// <summary>仕上がりを Texture2D で返す(値はそのまま PNG に書ける。呼び出し側で破棄する)</summary>
        public Texture2D ComposeToTexture(Texture2D src, bool srcHasAlpha, PhotoEditDoc doc, EditSettings watermark, int maxLongSide = 0)
        {
            var rt = Compose(src, srcHasAlpha, doc, watermark, maxLongSide);
            try { return ReadBack(rt); }
            finally { Free(rt); }
        }

        /// <summary>RenderTexture を読み戻す(RGBA32・リニア扱い = 値がそのまま)</summary>
        public static Texture2D ReadBack(RenderTexture rt)
        {
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave, name = "PhotoStudio_Edited" };
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
            tex.Apply(false);
            RenderTexture.active = prev;
            return tex;
        }

        /// <summary>
        /// プレビュー表示用:リニア扱いの RenderTexture を sRGB 扱いの RenderTexture へ GPU 内で直接写す(ReadPixels と CPU コピーを行わない)。
        /// dst が null か大きさが違えば作り直す
        /// </summary>
        public RenderTexture ToDisplayRT(RenderTexture linearRt, RenderTexture dst)
        {
            if (linearRt == null || Mat == null) return dst;
            if (dst == null || !dst.IsCreated() || dst.width != linearRt.width || dst.height != linearRt.height)
            {
                Free(dst);
                dst = new RenderTexture(linearRt.width, linearRt.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                {
                    hideFlags = HideFlags.HideAndDontSave, name = "PhotoStudio_EditPreview", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
                };
                dst.Create();
            }
            var prev = RenderTexture.active;
            Graphics.Blit(linearRt, dst, Mat, PassToDisplay);
            RenderTexture.active = prev;
            return dst;
        }

        /// <summary>
        /// 画面に出す用に、同じ値を sRGB 扱いのテクスチャへ写す(リニアの色空間のプロジェクトでも、GUI で正しい色に見える)。
        /// dst が null か大きさが違えば作り直す
        /// </summary>
        public static Texture2D ToDisplay(Texture2D linearTex, Texture2D dst)
        {
            if (dst == null || dst.width != linearTex.width || dst.height != linearTex.height)
            {
                if (dst != null) Object.DestroyImmediate(dst);
                dst = new Texture2D(linearTex.width, linearTex.height, TextureFormat.RGBA32, false, false)
                {
                    hideFlags = HideFlags.HideAndDontSave, name = "PhotoStudio_EditPreview", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
                };
            }
            dst.SetPixels32(linearTex.GetPixels32());
            dst.Apply(false);
            return dst;
        }

        /// <summary>PNG にする(透明な画素が無ければアルファを書かない)</summary>
        public static byte[] EncodePng(Texture2D tex, bool keepAlpha)
        {
            if (keepAlpha) return tex.EncodeToPNG();
            var rgb = new Texture2D(tex.width, tex.height, TextureFormat.RGB24, false, true);
            try
            {
                rgb.SetPixels32(tex.GetPixels32());
                rgb.Apply(false);
                return rgb.EncodeToPNG();
            }
            finally { Object.DestroyImmediate(rgb); }
        }

        // ---- 1. 切り抜き・回転・反転 ----

        /// <summary>
        /// 出力の uv → 元の画像の uv の 1 次式をシェーダーに渡す。
        /// 出力の uv → 切り抜き(余白を除く)→ 表示の向きの uv → 反転を戻す → 回転を戻す → 元の uv
        /// </summary>
        static void SetTransform(Material mat, PhotoEditDoc d, int W, int H, float pad)
        {
            // 出力の u → 表示の向きの x:x = cx + cw * (u*W - pad) / (W - 2pad)
            float iw = Mathf.Max(1f, W - pad * 2f), ih = Mathf.Max(1f, H - pad * 2f);
            var m = new Affine(d.Crop.width * W / iw, 0f, d.Crop.x - d.Crop.width * pad / iw,
                               0f, d.Crop.height * H / ih, d.Crop.y - d.Crop.height * pad / ih);
            if (d.FlipX) m = new Affine(-1, 0, 1, 0, 1, 0) * m;
            if (d.FlipY) m = new Affine(1, 0, 0, 0, -1, 1) * m;
            m = Unrotate(d.Rotate90) * m;
            mat.SetVector(UVXId, new Vector4(m.a, m.b, m.c, 0));
            mat.SetVector(UVYId, new Vector4(m.d, m.e, m.f, 0));
        }

        /// <summary>表示の向き(右回りに k × 90° 回したもの)の uv → 元の uv</summary>
        static Affine Unrotate(int k)
        {
            switch (k & 3)
            {
                case 1: return new Affine(0, -1, 1, 1, 0, 0);    // sx = 1 - ry, sy = rx
                case 2: return new Affine(-1, 0, 1, 0, -1, 1);   // sx = 1 - rx, sy = 1 - ry
                case 3: return new Affine(0, 1, 0, -1, 0, 1);    // sx = ry, sy = 1 - rx
                default: return new Affine(1, 0, 0, 0, 1, 0);
            }
        }

        /// <summary>2 次元の 1 次式(x' = a x + b y + c, y' = d x + e y + f)</summary>
        public readonly struct Affine
        {
            public readonly float a, b, c, d, e, f;
            public Affine(float a, float b, float c, float d, float e, float f) { this.a = a; this.b = b; this.c = c; this.d = d; this.e = e; this.f = f; }
            public static Affine operator *(Affine p, Affine q) => new Affine(
                p.a * q.a + p.b * q.d, p.a * q.b + p.b * q.e, p.a * q.c + p.b * q.f + p.c,
                p.d * q.a + p.e * q.d, p.d * q.b + p.e * q.e, p.d * q.c + p.e * q.f + p.f);
            public Vector2 Apply(Vector2 v) => new Vector2(a * v.x + b * v.y + c, d * v.x + e * v.y + f);
        }

        /// <summary>テスト用:出力の uv が元の画像のどこを指すか</summary>
        public static Vector2 SourceUv(PhotoEditDoc d, int W, int H, float pad, Vector2 uv)
        {
            float iw = Mathf.Max(1f, W - pad * 2f), ih = Mathf.Max(1f, H - pad * 2f);
            var m = new Affine(d.Crop.width * W / iw, 0f, d.Crop.x - d.Crop.width * pad / iw, 0f, d.Crop.height * H / ih, d.Crop.y - d.Crop.height * pad / ih);
            if (d.FlipX) m = new Affine(-1, 0, 1, 0, 1, 0) * m;
            if (d.FlipY) m = new Affine(1, 0, 0, 0, -1, 1) * m;
            return (Unrotate(d.Rotate90) * m).Apply(uv);
        }

        /// <summary>縮小して描くときは、元の画像を先に半分ずつ縮めておく(細かい模様のちらつきを防ぐ)</summary>
        Texture Proxy(Texture2D src, float scale)
        {
            if (scale > 0.6f) return src;
            int w = Mathf.Max(1, Mathf.CeilToInt(src.width * scale * 1.5f)), h = Mathf.Max(1, Mathf.CeilToInt(src.height * scale * 1.5f));
            string key = src.GetInstanceID() + "/" + src.imageContentsHash + "/" + w + "x" + h;
            if (_proxy != null && _proxyKey == key) return _proxy;
            Free(_proxy);
            RenderTexture cur = null;
            Texture from = src;
            int cw = src.width, ch = src.height;
            while (cw / 2 >= w && ch / 2 >= h)
            {
                cw /= 2; ch /= 2;
                var next = Temp(cw, ch);
                Graphics.Blit(from, next);
                Release(cur);
                cur = next;
                from = next;
            }
            _proxy = NewRT(cw, ch);
            Graphics.Blit(from, _proxy);
            Release(cur);
            _proxyKey = key;
            return _proxy;
        }

        // ---- 2. 色 ----

        static void SetGrade(Material mat, ColorAdjust c, float amount)
        {
            mat.SetVector(A0Id, new Vector4(c.Exposure, c.Contrast, c.Saturation, c.Temperature));
            mat.SetVector(A1Id, new Vector4(c.Tint, c.Shadows, c.Highlights, c.Fade));
            mat.SetVector(A2Id, new Vector4(c.Vignette, c.Grain, c.Sepia ? 1f : 0f, amount));
            mat.SetVector(SplitSId, Vec(c.SplitShadow));
            mat.SetVector(SplitHId, Vec(c.SplitHighlight));
        }

        Texture3D IdentityLut => _identityLut != null ? _identityLut : (_identityLut = CubeLut.Identity());

        Texture3D LoadLut(string path)
        {
            if (string.IsNullOrEmpty(path)) { _lutError = null; return null; }
            string full = ResolvePath(path);
            DateTime time = File.Exists(full) ? File.GetLastWriteTimeUtc(full) : default;
            if (_lutPath == full && _lutTime == time) return _lut;
            if (_lut != null) Object.DestroyImmediate(_lut);
            _lut = CubeLut.Load(full, out _lutError);
            _lutPath = full;
            _lutTime = time;
            return _lut;
        }

        // ---- 3. ステッカー ----

        Texture2D StickerMask(RenderTexture transformed, PhotoEditDoc d, float radiusPx, Texture2D src)
        {
            string baseKey = $"{src.GetInstanceID()}/{src.imageContentsHash}/{transformed.width}x{transformed.height}/{d.Crop}/{d.Rotate90}/{d.FlipX}/{d.FlipY}";
            string key = $"{baseKey}/{radiusPx:0.00}";
            if (_mask != null && _maskKey == key) return _mask;
            if (_mask != null) Object.DestroyImmediate(_mask);
            // 太さ以外の形が同じなら、距離変換(Transform2D)と ReadBack を再利用する
            if (_distField == null || _distAlpha == null || _distKey != baseKey || _distW != transformed.width || _distH != transformed.height)
            {
                var read = ReadBack(transformed);
                try { _distField = StickerOutline.DistanceField(read.GetPixels32(), read.width, read.height, out _distAlpha); }
                finally { Object.DestroyImmediate(read); }
                _distW = transformed.width;
                _distH = transformed.height;
                _distKey = baseKey;
            }
            _mask = StickerOutline.BuildFromDistance(_distField, _distAlpha, _distW, _distH, radiusPx);
            _maskKey = key;
            return _mask;
        }

        // ---- 4. 重ねる物 ----

        void DrawLayer(Material mat, RenderTexture target, RenderTexture tmpA, RenderTexture tmpB, EditLayer l, int W, int H)
        {
            if (l == null || l.Opacity <= 0f) return;
            var (center, size) = LayerBox(l, W, H);
            switch (l.Kind)
            {
                case EditLayerKind.Text:
                    if (tmpA != null) Text.Draw(mat, target, tmpA, tmpB, l, l.Size * Mathf.Min(W, H), center, l.Rotation);
                    break;
                case EditLayerKind.BuiltinStamp:
                    DrawQuad(mat, target, BuiltinStamps.Get(l.Stamp), center, size, l.Rotation, new Rect(0, 0, 1, 1), Vec(l.Tint, l.Opacity));
                    if (l.Stamp == BuiltinStamp.NewBadge && tmpA != null)
                    {
                        var label = EditLayer.NewText("NEW");
                        label.Color = Color.white; label.Outline = 0f; label.Bold = true; label.Opacity = l.Opacity;
                        Text.Draw(mat, target, tmpA, tmpB, label, size.y * 0.62f, center, l.Rotation);
                    }
                    break;
                default:
                    var tex = GetImage(l.ImagePath);
                    if (tex != null) DrawQuad(mat, target, tex, center, size, l.Rotation, new Rect(0, 0, 1, 1), new Vector4(1, 1, 1, l.Opacity));
                    break;
            }
        }

        /// <summary>画像の四角を描く(center・size は px、rotation は反時計回りの度、uv = 画像のどこを使うか)。乗算済みで重ねる</summary>
        public static void DrawQuad(Material mat, RenderTexture target, Texture tex, Vector2 center, Vector2 size, float rotation, Rect uv, Vector4 color)
        {
            var prev = RenderTexture.active;
            RenderTexture.active = target;
            GL.PushMatrix();
            GL.LoadPixelMatrix(0, target.width, 0, target.height);
            mat.mainTexture = tex;
            mat.SetVector(ColorId, color);
            mat.SetPass(PassQuad);
            var rot = Quaternion.Euler(0, 0, rotation);
            Vector3 P(float x, float y) { var v = rot * new Vector3(x * size.x * 0.5f, y * size.y * 0.5f, 0); return new Vector3(center.x + v.x, center.y + v.y, 0); }
            GL.Begin(GL.QUADS);
            GL.TexCoord2(uv.xMin, uv.yMin); GL.Vertex(P(-1, -1));
            GL.TexCoord2(uv.xMax, uv.yMin); GL.Vertex(P(1, -1));
            GL.TexCoord2(uv.xMax, uv.yMax); GL.Vertex(P(1, 1));
            GL.TexCoord2(uv.xMin, uv.yMax); GL.Vertex(P(-1, 1));
            GL.End();
            GL.PopMatrix();
            RenderTexture.active = prev;
        }

        /// <summary>単色の四角(px、左下原点)を重ねる</summary>
        public static void FillRect(Material mat, RenderTexture target, Rect r, Color color)
        {
            DrawQuad(mat, target, Texture2D.whiteTexture, r.center, r.size, 0f, new Rect(0, 0, 1, 1), Vec(color));
        }

        // ---- 5. フレーム ----

        void DrawFrame(Material mat, RenderTexture target, PhotoEditDoc d, int W, int H)
        {
            if (!string.IsNullOrEmpty(d.FramePath))
            {
                var tex = GetImage(d.FramePath);
                if (tex != null) DrawQuad(mat, target, tex, new Vector2(W * 0.5f, H * 0.5f), new Vector2(W, H), 0f, new Rect(0, 0, 1, 1), Vector4.one);
                return;
            }
            float s = Mathf.Min(W, H);
            var c = d.FrameColor;
            switch (d.Frame)
            {
                case BuiltinFrame.Polaroid:
                {
                    float side = s * 0.045f, bottom = s * 0.16f;
                    FillRect(mat, target, new Rect(0, 0, W, bottom), c);
                    FillRect(mat, target, new Rect(0, H - side, W, side), c);
                    FillRect(mat, target, new Rect(0, bottom, side, H - bottom - side), c);
                    FillRect(mat, target, new Rect(W - side, bottom, side, H - bottom - side), c);
                    break;
                }
                case BuiltinFrame.Line:
                {
                    float m = s * 0.035f, t = Mathf.Max(1f, s * 0.005f);
                    FillRect(mat, target, new Rect(m, m, W - m * 2, t), c);
                    FillRect(mat, target, new Rect(m, H - m - t, W - m * 2, t), c);
                    FillRect(mat, target, new Rect(m, m + t, t, H - m * 2 - t * 2), c);
                    FillRect(mat, target, new Rect(W - m - t, m + t, t, H - m * 2 - t * 2), c);
                    break;
                }
                case BuiltinFrame.Cinema:
                {
                    // 横長なら 2.35:1 になるまで、縦長なら高さの 8% ずつ、上下を黒くする
                    float bar = W / (float)H > 1.2f ? Mathf.Max(0f, (H - W / 2.35f) * 0.5f) : H * 0.08f;
                    if (bar < H * 0.04f) bar = H * 0.04f;
                    FillRect(mat, target, new Rect(0, 0, W, bar), Color.black);
                    FillRect(mat, target, new Rect(0, H - bar, W, bar), Color.black);
                    break;
                }
            }
        }

        // ---- 道具 ----

        public static Vector4 Vec(Color c) => new Vector4(c.r, c.g, c.b, c.a);
        public static Vector4 Vec(Color c, float a) => new Vector4(c.r, c.g, c.b, c.a * a);

        public static RenderTexture NewRT(int w, int h)
        {
            var rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
            {
                name = "PhotoStudio_Edit", hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
            };
            rt.Create();
            return rt;
        }

        public static RenderTexture Temp(int w, int h)
        {
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            rt.filterMode = FilterMode.Bilinear;
            rt.wrapMode = TextureWrapMode.Clamp;
            return rt;
        }

        public static void Release(RenderTexture rt)
        {
            if (rt == null) return;
            if (RenderTexture.active == rt) RenderTexture.active = null;
            RenderTexture.ReleaseTemporary(rt);
        }

        public static void Free(RenderTexture rt)
        {
            if (rt == null) return;
            if (RenderTexture.active == rt) RenderTexture.active = null;
            rt.Release();
            Object.DestroyImmediate(rt);
        }

        public void Dispose()
        {
            if (_mat != null) Object.DestroyImmediate(_mat);
            if (_identityLut != null) Object.DestroyImmediate(_identityLut);
            if (_lut != null) Object.DestroyImmediate(_lut);
            if (_mask != null) Object.DestroyImmediate(_mask);
            Free(_proxy);
            foreach (var e in _images.Values) if (e.tex != null) Object.DestroyImmediate(e.tex);
            _images.Clear();
            Text.Dispose();
            _mat = null; _identityLut = null; _lut = null; _mask = null; _proxy = null; _lutPath = null; _maskKey = null; _proxyKey = null;
            _distKey = null; _distField = null; _distAlpha = null;
        }
    }
}
