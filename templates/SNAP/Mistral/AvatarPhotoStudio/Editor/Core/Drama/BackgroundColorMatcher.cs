using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 背景画像・Skybox・グラデーション・単色・スタジオ壁の色を解析し、
    /// このツールのライト(環境光・メイン光・後ろからの光・影の色)を背景へ自然に馴染ませる 1 クリック同化ユーティリティ。
    /// アバターの肌色が濁らないよう彩度・明度を穏やかに整え、いつでも直前のライト状態へ戻せるスナップショットを提供する。
    /// </summary>
    public static class BackgroundColorMatcher
    {
        public struct SampledColors
        {
            public Color Top;
            public Color Mid;
            public Color Bottom;
            public bool Valid;
        }

        [System.Serializable]
        public struct LightSnapshot
        {
            public bool Valid;
            public int LightingMode;
            public Color AmbientColor;
            public Color KeyColor;
            public Color RimColor;
            public Color ShadowColor;

            public static LightSnapshot Capture(StudioSettings s) => new LightSnapshot
            {
                Valid = s != null,
                LightingMode = s != null ? s.LightingMode : 1,
                AmbientColor = s != null ? s.AmbientColor : Color.gray,
                KeyColor = s != null ? s.KeyColor : Color.white,
                RimColor = s != null ? s.RimColor : Color.white,
                ShadowColor = s != null ? s.ShadowColor : Color.black,
            };

            public void Restore(StudioSettings s)
            {
                if (!Valid || s == null) return;
                s.LightingMode = LightingMode;
                s.AmbientColor = AmbientColor;
                s.KeyColor = KeyColor;
                s.RimColor = RimColor;
                s.ShadowColor = ShadowColor;
            }
        }

        /// <summary>現在の背景モードから上・中・下の代表色をサンプリングする</summary>
        public static SampledColors SampleBackground(StudioSettings s, Camera skyboxCam = null, Material sceneSkybox = null)
        {
            if (s == null) return default;
            switch (s.Background)
            {
                case BackgroundMode.SolidColor:
                    return new SampledColors { Top = s.BackgroundColor, Mid = s.BackgroundColor, Bottom = s.BackgroundColor, Valid = true };

                case BackgroundMode.StudioWall:
                    return new SampledColors { Top = s.StudioWallColor, Mid = s.StudioWallColor, Bottom = s.StudioWallColor, Valid = true };

                case BackgroundMode.Gradient:
                {
                    Color mid = Color.Lerp(s.GradBottom, s.GradTop, 0.5f);
                    mid = Color.Lerp(mid, s.GradGlowColor, Mathf.Clamp01(s.GradGlow) * 0.45f);
                    return new SampledColors { Top = s.GradTop, Mid = mid, Bottom = s.GradBottom, Valid = true };
                }

                case BackgroundMode.Image:
                    return SampleTexture(s.LoadBackgroundTexture());

                case BackgroundMode.Skybox:
                {
                    var mat = s.LoadSkybox() ?? sceneSkybox;
                    if (skyboxCam != null)
                    {
                        var rendered = SampleSkyboxCamera(skyboxCam, mat);
                        if (rendered.Valid) return rendered;
                    }
                    return SampleSkyboxMaterial(mat);
                }

                case BackgroundMode.Transparent:
                default:
                    return default;
            }
        }

        /// <summary>任意の Texture2D(読み取り不可インポート設定でも可)を上・中・下の 3 帯で平均解析する</summary>
        public static SampledColors SampleTexture(Texture tex)
        {
            if (tex == null) return default;
            const int w = 32, h = 16;
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var read = new Texture2D(w, h, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
            var prev = RenderTexture.active;
            try
            {
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                read.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                read.Apply(false, false);
                return AverageBands(read.GetPixels(), w, h);
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                Object.DestroyImmediate(read);
            }
        }

        static SampledColors SampleSkyboxCamera(Camera baseCam, Material skyboxMat)
        {
            const int w = 32, h = 16;
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var read = new Texture2D(w, h, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
            var go = new GameObject("SNAP_SkySample") { hideFlags = HideFlags.HideAndDontSave };
            var prev = RenderTexture.active;
            try
            {
                var c = go.AddComponent<Camera>();
                c.enabled = false;
                c.transform.SetPositionAndRotation(baseCam.transform.position, baseCam.transform.rotation);
                c.fieldOfView = 75f;
                c.aspect = (float)w / h;
                c.cullingMask = 0; // Skybox だけ描く
                c.clearFlags = CameraClearFlags.Skybox;
                c.allowHDR = false;
                if (skyboxMat != null)
                {
                    var sb = go.AddComponent<Skybox>();
                    sb.material = skyboxMat;
                }
                c.targetTexture = rt;
                c.Render();
                c.targetTexture = null;

                RenderTexture.active = rt;
                read.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                read.Apply(false, false);
                return AverageBands(read.GetPixels(), w, h);
            }
            catch
            {
                return default;
            }
            finally
            {
                RenderTexture.active = prev;
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(read);
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        static SampledColors SampleSkyboxMaterial(Material mat)
        {
            if (mat == null) return default;
            Color top = new Color(0.55f, 0.72f, 0.92f, 1f);
            Color bot = new Color(0.32f, 0.34f, 0.38f, 1f);
            bool found = false;
            if (mat.HasProperty("_SkyTint")) { top = mat.GetColor("_SkyTint"); found = true; }
            else if (mat.HasProperty("_Tint")) { top = mat.GetColor("_Tint"); found = true; }
            else if (mat.HasProperty("_Color")) { top = mat.GetColor("_Color"); found = true; }
            if (mat.HasProperty("_GroundColor")) { bot = mat.GetColor("_GroundColor"); found = true; }
            else if (found) bot = top * 0.65f;
            if (!found) return default;
            return new SampledColors { Top = top, Mid = Color.Lerp(bot, top, 0.5f), Bottom = bot, Valid = true };
        }

        public static SampledColors AverageBands(Color[] px, int w, int h)
        {
            if (px == null || px.Length < w * h || w <= 0 || h <= 0) return default;
            Color bot = default, mid = default, top = default;
            int nBot = 0, nMid = 0, nTop = 0;
            int y1 = h / 3, y2 = (h * 2) / 3;
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    Color c = px[row + x];
                    if (y < y1) { bot += c; nBot++; }
                    else if (y < y2) { mid += c; nMid++; }
                    else { top += c; nTop++; }
                }
            }
            if (nBot > 0) bot /= nBot;
            if (nMid > 0) mid /= nMid;
            if (nTop > 0) top /= nTop;
            bot.a = mid.a = top.a = 1f;
            return new SampledColors { Top = top, Mid = mid, Bottom = bot, Valid = true };
        }

        /// <summary>サンプリングした背景色を、肌が綺麗に保たれる範囲でツールライトへ適用する</summary>
        public static bool ApplyToSettings(StudioSettings s, SampledColors c)
        {
            if (s == null || !c.Valid) return false;
            s.LightingMode = 1;

            // 環境光:上・中・下の加重平均を、彩度控えめ＆明度 0.16〜0.56 に整える
            Color avg = c.Top * 0.50f + c.Mid * 0.35f + c.Bottom * 0.15f;
            float lum = Luminance(avg);
            Color desat = Color.Lerp(new Color(lum, lum, lum, 1f), avg, 0.62f);
            float targetLum = Mathf.Lerp(0.18f, 0.54f, Mathf.Clamp01(lum));
            float scale = lum > 1e-4f ? targetLum / lum : 1f;
            s.AmbientColor = ClampColor(desat * scale, 0.08f, 0.68f);

            // メイン光:上・中の色味を白へ 36% 混ぜて明るく正規化(顔色が破綻しない)
            Color keySrc = NormalizePeak(Color.Lerp(c.Top, c.Mid, 0.5f));
            s.KeyColor = ClampColor(Color.Lerp(Color.white, keySrc, 0.36f), 0.55f, 1f);

            // 後ろからの光(リム):背景の色味を強め(68%)に拾って境界を馴染ませる
            Color rimSrc = NormalizePeak(Color.Lerp(c.Top, c.Mid, 0.35f));
            s.RimColor = ClampColor(Color.Lerp(Color.white, rimSrc, 0.68f), 0.35f, 1f);

            // 影の色:下部カラーを暗く落とした自然な色影
            Color sh = Color.Lerp(new Color(0.08f, 0.08f, 0.12f, 1f), c.Bottom * 0.30f, 0.72f);
            s.ShadowColor = ClampColor(sh, 0.03f, 0.34f);
            return true;
        }

        static float Luminance(Color c) => c.r * 0.2126f + c.g * 0.7152f + c.b * 0.0722f;

        static Color NormalizePeak(Color c)
        {
            float peak = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
            if (peak < 1e-4f) return Color.white;
            return new Color(c.r / peak, c.g / peak, c.b / peak, 1f);
        }

        static Color ClampColor(Color c, float min, float max) => new Color(
            Mathf.Clamp(c.r, min, max),
            Mathf.Clamp(c.g, min, max),
            Mathf.Clamp(c.b, min, max),
            1f);
    }
}
