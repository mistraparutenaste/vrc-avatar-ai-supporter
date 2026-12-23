using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 撮影カメラを RenderTexture に描いて PNG に書き出す。
    ///
    /// 手順:出力の ss 倍の RenderTexture(ARGB32 / sRGB)へ Camera.Render()
    ///       → 1/2 ずつ縮小(2×2 平均)して出力サイズへ → ReadPixels → EncodeToPNG
    /// 透過モードでは背景を (0,0,0,0) でクリアし、アルファを保ったまま書き出す。
    /// 生成した RenderTexture / Texture2D は finally で必ず解放する。
    /// </summary>
    public static class ScreenshotCapturer
    {
        /// <summary>この値を超えるメモリを使いそうなら警告する</summary>
        public const long WarnBytes = 1024L * 1024 * 1024; // 1 GB

        /// <summary>撮影にかかる GPU/CPU メモリのおおよその見積もり(バイト)</summary>
        public static long EstimateBytes(int width, int height, int ss)
        {
            long big = (long)width * ss * height * ss;
            long bytes = big * (4 + 4);               // 色(ARGB32)+ 深度
            if (ss == 1) bytes *= 4;                  // 等倍のときは MSAA 4x
            long w = (long)width * ss, h = (long)height * ss;
            while (w > width) { w = Math.Max(width, w / 2); h = Math.Max(height, h / 2); bytes += w * h * 4; } // 縮小の中間
            bytes += (long)width * height * 4 * 3;     // 読み戻し・PNG 変換用の作業領域
            return bytes;
        }

        /// <summary>撮影できない設定なら理由を返す(できるなら null)</summary>
        public static string Validate(int width, int height, int ss)
        {
            if (width < 16 || height < 16) return "解像度が小さすぎます(16 以上にしてください)。";
            int max = SystemInfo.maxTextureSize;
            if ((long)width * ss > max || (long)height * ss > max)
                return $"{width * ss} × {height * ss} はこの GPU の上限({max})を超えます。解像度かスーパーサンプリングを下げてください。";
            return null;
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024f * 1024f * 1024f):0.0} GB";
            return $"{bytes / (1024f * 1024f):0} MB";
        }

        /// <summary>
        /// カメラを描いて Texture2D を返す(呼び出し側で DestroyImmediate すること)。
        /// 背景の反映は呼び出し側で StudioSceneManager.BeginRender のスコープ内から呼ぶ。
        /// </summary>
        public static Texture2D Render(Camera cam, int width, int height, int ss, bool transparent)
            => Render(cam, width, height, ss, transparent, null, null);

        /// <summary>
        /// beforeRender(描画の大きさ) はカメラの描画の前、afterDownscale(出力の大きさの絵) は縮小した後・読み出す前に呼ぶ
        /// (効果は出力の大きさでかけるので、プレビューと見た目がそろう)
        /// </summary>
        public static Texture2D Render(Camera cam, int width, int height, int ss, bool transparent,
            Action<int, int> beforeRender, Action<RenderTexture> afterDownscale)
        {
            if (cam == null) throw new ArgumentNullException(nameof(cam));
            string error = Validate(width, height, ss);
            if (error != null) throw new InvalidOperationException(error);

            RenderTexture big = null, cur = null, prevActive = RenderTexture.active;
            var prevTarget = cam.targetTexture;
            Texture2D tex = null;
            try
            {
                big = CreateRT(width * ss, height * ss, 24, ss == 1 ? 4 : 1);
                beforeRender?.Invoke(width * ss, height * ss);
                cam.targetTexture = big;
                cam.aspect = (float)width / height;
                cam.Render();
                cam.targetTexture = prevTarget;
                cam.ResetAspect();

                // 2×2 平均で半分ずつ縮小(バイリニアで正確に半分にすると 4 画素平均になる)
                cur = big;
                big = null;
                while (cur.width > width || cur.height > height)
                {
                    int nw = Math.Max(width, cur.width / 2);
                    int nh = Math.Max(height, cur.height / 2);
                    var next = CreateRT(nw, nh, 0, 1);
                    cur.filterMode = FilterMode.Bilinear;
                    Graphics.Blit(cur, next);
                    Free(cur);
                    cur = next;
                }

                afterDownscale?.Invoke(cur);
                RenderTexture.active = cur;
                tex = new Texture2D(width, height, transparent ? TextureFormat.RGBA32 : TextureFormat.RGB24, false, false);
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                tex.Apply(false);

                if (transparent) Unpremultiply(tex);
                return tex;
            }
            catch
            {
                if (tex != null) UnityEngine.Object.DestroyImmediate(tex);
                throw;
            }
            finally
            {
                if (cam != null && cam.targetTexture != prevTarget) { cam.targetTexture = prevTarget; cam.ResetAspect(); }
                RenderTexture.active = prevActive;
                Free(big);
                Free(cur);
            }
        }

        /// <summary>PNG として保存し、保存したファイルの絶対パスを返す</summary>
        public static string SavePng(Texture2D tex, string folder, string fileNameWithoutExt)
        {
            Directory.CreateDirectory(folder);
            string path = UniquePath(folder, fileNameWithoutExt, ".png");
            File.WriteAllBytes(path, tex.EncodeToPNG());
            return path;
        }

        /// <summary>{アバター名}_{ポーズ名}_{yyyyMMdd_HHmmss}</summary>
        public static string MakeFileName(string avatarName, string poseName, DateTime time)
        {
            string pose = string.IsNullOrEmpty(poseName) ? "NoPose" : poseName;
            return $"{Sanitize(avatarName)}_{Sanitize(pose)}_{time:yyyyMMdd_HHmmss}";
        }

        static string Sanitize(string s) => SanitizeFileName(s, "Avatar");

        /// <summary>ファイル名に使えない文字を _ に置換する</summary>
        internal static string SanitizeFileName(string s, string fallback = "Avatar")
        {
            if (string.IsNullOrEmpty(s)) return fallback;
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(s.Length);
            foreach (char c in s) sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            string r = sb.ToString().Trim();
            return string.IsNullOrEmpty(r) ? fallback : r;
        }

        static string UniquePath(string folder, string name, string ext)
        {
            string path = Path.Combine(folder, name + ext);
            for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{name}_{i}{ext}");
            return path;
        }

        static RenderTexture CreateRT(int w, int h, int depth, int msaa)
        {
            var desc = new RenderTextureDescriptor(w, h, RenderTextureFormat.ARGB32, depth)
            {
                sRGB = true,
                msaaSamples = msaa,
                useMipMap = false,
                autoGenerateMips = false,
            };
            var rt = new RenderTexture(desc) { name = "PhotoStudio_Capture", hideFlags = HideFlags.HideAndDontSave };
            rt.Create();
            return rt;
        }

        static void Free(RenderTexture rt)
        {
            if (rt == null) return;
            if (RenderTexture.active == rt) RenderTexture.active = null;
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
        }

        /// <summary>
        /// 透明な背景の上に描くと、輪郭の半透明画素は「黒と混ざった色 × 被覆率」(乗算済みアルファ)になる。
        /// PNG はストレートアルファなので、色をアルファで割り戻して輪郭の黒ずみを防ぐ。
        /// 合成はリニア空間で行われているので、リニアに戻してから割る。
        /// </summary>
        static void Unpremultiply(Texture2D tex)
        {
            var px = tex.GetPixels32();
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            var toLinear = new float[256];
            for (int i = 0; i < 256; i++) toLinear[i] = linear ? Mathf.GammaToLinearSpace(i / 255f) : i / 255f;

            for (int i = 0; i < px.Length; i++)
            {
                byte a = px[i].a;
                if (a == 0 || a == 255) continue;
                float inv = 255f / a;
                px[i].r = Encode(toLinear[px[i].r] * inv, linear);
                px[i].g = Encode(toLinear[px[i].g] * inv, linear);
                px[i].b = Encode(toLinear[px[i].b] * inv, linear);
            }
            tex.SetPixels32(px);
            tex.Apply(false);
        }

        static byte Encode(float v, bool linear)
        {
            v = Mathf.Clamp01(v);
            if (linear) v = Mathf.LinearToGammaSpace(v);
            return (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);
        }
    }
}
