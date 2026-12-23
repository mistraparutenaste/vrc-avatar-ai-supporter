using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 撮影・プレビューの効果(環境遮蔽・被写界深度・ブルーム・色の調整・トーンカーブ・周辺減光・光の演出)。
    /// Post Processing のパッケージには頼らず、このツールのシェーダー(Shaders/PhotoStudioPost.shader)で描いた絵に後からかける。
    ///   1. BeforeRender … 被写界深度・環境遮蔽を使うときだけ、深度だけをもう 1 回描いて「視点からの距離」にしておく
    ///   2. Apply        … 描き終えた RenderTexture に、環境遮蔽を求めて → 被写界深度 → ブルーム・光の筋 → 環境遮蔽・色の調整・
    ///                     レンズフレア・光の漏れ・周辺減光・粒子感 の順にかけて書き戻す
    /// 環境遮蔽は深度だけから求める(左右対の点を比べ、平らな面・斜めの面は暗くせず、くぼみ・物の重なりだけを暗くする)。
    /// ぼけの大きさは画像の高さに対する割合で決めるので、プレビューと書き出し(出力の大きさで処理する)で見た目がそろう。
    /// </summary>
    public sealed class PostEffects : IDisposable
    {
        const string ShaderName = "Hidden/SNAPPhotoStudio/Post";
        const int PassDepth = 0, PassDof = 1, PassPrefilter = 2, PassDown = 3, PassUp = 4, PassFinal = 5, PassAo = 6, PassAoBlur = 7,
                  PassRaysMask = 8, PassRaysBlur = 9, PassDrama = 10;
        const int MaxDepthSize = 2048;   // 深度を写す大きさの上限(スーパーサンプリングで巨大にならないように)
        const int BloomLevels = 6;

        Material _mat;
        float _bloomScale = 1f;
        RenderTexture _depth, _depthRaw, _dummyColor;
        bool _depthReady;
        float _focal = 1.866f;   // 0.5 / tan(縦の画角 / 2)。深度から求めた距離を、画面の高さに対する割合に直す
        float _far = 1000f;
        // SP7: 3D ワールド座標復元用のカメラ基底
        Vector3 _camPos, _camRight, _camUp, _camFwd;
        float _camTanHalfFov = 0.268f, _camAspect = 1f, _camOrthoSize;

        /// <summary>何かの効果がかかる設定か</summary>
        public static bool Active(StudioSettings s) => s != null && (s.DofOn || s.HasColorEffects || UsesAo(s) || s.HasLightFx || s.HasDramaPost);

        static bool UsesAo(StudioSettings s) => s.AoStrength > 1e-3f;

        /// <summary>深度(視点からの距離)が要る設定か(光の筋・フレア・ゴボ・霧は深度を使う)</summary>
        static bool NeedsDepth(StudioSettings s) => s.DofOn || UsesAo(s) || s.RaysStrength > 1e-3f || s.FlareStrength > 1e-3f || s.HasGobo || s.HasFog;

        Material Mat
        {
            get
            {
                if (_mat != null) return _mat;
                var shader = Shader.Find(ShaderName);
                if (shader == null || !shader.isSupported) return null;
                _mat = new Material(shader) { name = "PhotoStudio_Post", hideFlags = HideFlags.HideAndDontSave };
                return _mat;
            }
        }

        /// <summary>シェーダーが使えるか(見つからない・この GPU で使えないときは効果をかけない)</summary>
        public bool Available => Mat != null;

        /// <summary>
        /// カメラの描画の前に呼ぶ(width × height は描画先の大きさ)。被写界深度を使うときは、
        /// 同じカメラで深度だけの描画をもう 1 回して、視点からの距離(m)を写しておく
        /// (カメラの深度テクスチャはこの撮影用シーンでは使えなかったため、深度バッファを直接読む)
        /// </summary>
        public void BeforeRender(Camera cam, StudioSettings s, int width, int height)
        {
            _depthReady = false;
            if (cam == null || s == null || !NeedsDepth(s) || Mat == null) return;
            var camT = cam.transform;
            _camPos = camT.position;
            _camRight = camT.right;
            _camUp = camT.up;
            _camFwd = camT.forward;
            _camTanHalfFov = Mathf.Tan(Mathf.Max(1f, cam.fieldOfView) * 0.5f * Mathf.Deg2Rad);
            _camAspect = (float)width / Mathf.Max(1, height);
            _camOrthoSize = cam.orthographic ? cam.orthographicSize : 0f;
            _focal = 0.5f / _camTanHalfFov;
            _far = cam.farClipPlane;
            float scale = Mathf.Min(1f, MaxDepthSize / (float)Mathf.Max(1, Mathf.Max(width, height)));
            int w = Mathf.Max(16, Mathf.RoundToInt(width * scale)), h = Mathf.Max(16, Mathf.RoundToInt(height * scale));
            if (_depth == null || _depth.width != w || _depth.height != h)
            {
                FreeDepth();
                _depth = new RenderTexture(w, h, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear)
                {
                    name = "PhotoStudio_Depth", hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
                };
                _depth.Create();
                _depthRaw = new RenderTexture(w, h, 24, RenderTextureFormat.Depth)
                {
                    name = "PhotoStudio_DepthRaw", hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point,
                };
                _depthRaw.Create();
                _dummyColor = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32) { name = "PhotoStudio_DepthColor", hideFlags = HideFlags.HideAndDontSave };
                _dummyColor.Create();
            }
            var prevTarget = cam.targetTexture;
            var prevActive = RenderTexture.active;
            try
            {
                // 被写界深度のときだけ、演出の粒も深度に書く(手前の粒が前ボケになる。環境遮蔽だけなら粒は入れない)
                Shader.SetGlobalFloat(FxDepthPassId, s.DofOn ? 1f : 0f);
                cam.SetTargetBuffers(_dummyColor.colorBuffer, _depthRaw.depthBuffer);
                cam.aspect = (float)width / height;
                cam.Render();
            }
            finally
            {
                Shader.SetGlobalFloat(FxDepthPassId, 0f);
                cam.targetTexture = prevTarget;
                cam.ResetAspect();
                RenderTexture.active = prevActive;
            }
            // 深度バッファの値 → 視点からの距離(LinearEyeDepth と同じ式。逆 Z の環境も考える)
            float n = cam.nearClipPlane, f = cam.farClipPlane;
            Vector4 z = SystemInfo.usesReversedZBuffer
                ? new Vector4(-1f + f / n, 1f, (-1f + f / n) / f, 1f / f)
                : new Vector4(1f - f / n, f / n, (1f - f / n) / f, (f / n) / f);
            _mat.SetTexture("_DepthRaw", _depthRaw);
            _mat.SetVector("_ZParams", z);
            _mat.SetVector("_ZOrtho", new Vector4(cam.orthographic ? 1f : 0f, n, f, SystemInfo.usesReversedZBuffer ? 1f : 0f));
            Graphics.Blit(null, _depth, _mat, PassDepth);
            RenderTexture.active = prevActive;
            _depthReady = true;
        }

        static readonly int FxDepthPassId = Shader.PropertyToID("_APS_FxDepthPass");

        /// <summary>描き終えた target に効果をかけて書き戻す。focusDistance = ピントを合わせる距離(m)</summary>
        public void Apply(RenderTexture target, StudioSettings s, float focusDistance) => Apply(target, s, focusDistance, default);

        /// <summary>light = 光の演出の光源の位置など(StudioSceneManager が決める)</summary>
        public void Apply(RenderTexture target, StudioSettings s, float focusDistance, LightFxInfo light)
        {
            if (target == null || !Active(s) || Mat == null) return;
            var temps = new List<RenderTexture>();
            RenderTexture Temp(RenderTextureDescriptor d) { var t = RenderTexture.GetTemporary(d); t.filterMode = FilterMode.Bilinear; t.wrapMode = TextureWrapMode.Clamp; temps.Add(t); return t; }
            var prevActive = RenderTexture.active;
            try
            {
                int w = target.width, h = target.height;
                var desc = new RenderTextureDescriptor(w, h, RenderTextureFormat.ARGB32, 0) { sRGB = true, msaaSamples = 1 };
                var cur = Temp(desc);
                Graphics.Blit(target, cur);

                // 環境遮蔽:深度の大きさで求めて、深度を見ながらぼかす(色にかけるのは仕上げで)
                Texture ao = Texture2D.blackTexture;
                if (UsesAo(s) && _depthReady && _depth != null)
                {
                    var adesc = new RenderTextureDescriptor(_depth.width, _depth.height, RenderTextureFormat.R8, 0) { sRGB = false, msaaSamples = 1 };
                    var raw = Temp(adesc);
                    var smooth = Temp(adesc);
                    _mat.SetTexture("_DepthTex", _depth);
                    _mat.SetVector("_Ao", new Vector4(s.AoRadius, s.AoStrength, _focal, (float)_depth.width / _depth.height));
                    _mat.SetFloat("_AoFar", _far * 0.9f);
                    Graphics.Blit(null, raw, _mat, PassAo);
                    Graphics.Blit(raw, smooth, _mat, PassAoBlur);
                    ao = smooth;
                }

                // SP7: 3D 空間ゴボ投影 ＆ 足元ミスト / 深度フォグ(DoF の前にかけて自然にボケさせる)
                if ((s.HasGobo || s.HasFog) && _depthReady && _depth != null)
                {
                    var next = Temp(desc);
                    _mat.SetTexture("_DepthTex", _depth);
                    float maxDepth = light.DramaValid && light.GoboMaxDepth > 0.1f ? light.GoboMaxDepth : _far * 0.9f;
                    _mat.SetVector("_CamPos", _camPos);
                    _mat.SetVector("_CamRight", _camRight);
                    _mat.SetVector("_CamUp", _camUp);
                    _mat.SetVector("_CamFwd", _camFwd);
                    _mat.SetVector("_CamProj", new Vector4(_camTanHalfFov, _camAspect, _camOrthoSize, maxDepth));
                    _mat.SetFloat("_FogFar", _far * 0.9f);

                    if (s.HasGobo)
                    {
                        Vector3 gOrigin = light.DramaValid ? light.GoboOrigin : (_camPos + _camFwd * Mathf.Max(1f, focusDistance));
                        Vector3 gRight = light.DramaValid && light.GoboRight.sqrMagnitude > 1e-4f ? light.GoboRight : _camRight;
                        Vector3 gUp = light.DramaValid && light.GoboUp.sqrMagnitude > 1e-4f ? light.GoboUp : _camUp;
                        _mat.SetTexture("_GoboTex", GoboPatterns.Get(s.GoboKind));
                        _mat.SetVector("_GoboOrigin", gOrigin);
                        _mat.SetVector("_GoboRight", gRight);
                        _mat.SetVector("_GoboUp", gUp);
                        _mat.SetVector("_GoboParams", new Vector4(
                            Mathf.Clamp01(s.GoboStrength),
                            1f / Mathf.Max(0.2f, s.GoboScale),
                            Mathf.Clamp01(s.GoboSoftness),
                            GoboPatterns.IsColor(s.GoboKind) ? 1f : 0f));
                        _mat.SetVector("_GoboOffset", new Vector4(s.GoboOffset.x, s.GoboOffset.y, 0f, 0f));
                        _mat.SetColor("_GoboColor", s.GoboColor);
                    }
                    else
                    {
                        _mat.SetTexture("_GoboTex", Texture2D.whiteTexture);
                        _mat.SetVector("_GoboParams", Vector4.zero);
                    }

                    if (s.HasFog)
                    {
                        bool keepFogAlpha = light.DramaValid ? light.KeepDramaAlpha : light.KeepAlpha;
                        _mat.SetVector("_FogParams", new Vector4(
                            Mathf.Clamp01(s.FogStrength),
                            s.FogMode,
                            Mathf.Max(0.08f, s.FogHeight),
                            Mathf.Max(0.1f, s.FogStart)));
                        _mat.SetVector("_FogParams2", new Vector4(
                            (light.DramaValid ? light.FloorY : 0f) + s.FogOffsetY,
                            Mathf.Max(0.5f, s.FogRange),
                            light.DramaValid ? light.FogPhase : 0f,
                            keepFogAlpha ? 1f : 0f));
                        _mat.SetColor("_FogColor", s.FogColor);
                    }
                    else
                    {
                        _mat.SetVector("_FogParams", Vector4.zero);
                    }

                    Graphics.Blit(cur, next, _mat, PassDrama);
                    cur = next;
                }

                if (s.DofOn && _depthReady && _depth != null)
                {
                    var next = Temp(desc);
                    _mat.SetTexture("_DepthTex", _depth);
                    float focus = Mathf.Max(0.05f, focusDistance);
                    _mat.SetVector("_Focus", new Vector4(focus, s.DofRange, Mathf.Max(0.05f, focus * 0.6f), s.DofStrength * 0.03f * h));
                    Graphics.Blit(cur, next, _mat, PassDof);
                    cur = next;
                }

                Texture bloom = Texture2D.blackTexture;
                if (s.BloomIntensity > 0.001f)
                {
                    _mat.SetVector("_Bloom", new Vector4(s.BloomIntensity, s.BloomThreshold, 0f, 0f));
                    _mat.SetFloat("_BloomSampleScale", 1f);
                    var levels = new List<RenderTexture>();
                    int bw = Mathf.Max(1, w / 2), bh = Mathf.Max(1, h / 2);
                    var bdesc = new RenderTextureDescriptor(bw, bh, RenderTextureFormat.ARGBHalf, 0) { sRGB = false, msaaSamples = 1 };
                    var first = Temp(bdesc);
                    Graphics.Blit(cur, first, _mat, PassPrefilter);
                    levels.Add(first);
                    for (int i = 1; i < BloomLevels && bw > 8 && bh > 8; i++)
                    {
                        bw /= 2; bh /= 2;
                        bdesc.width = bw; bdesc.height = bh;
                        var down = Temp(bdesc);
                        Graphics.Blit(levels[levels.Count - 1], down, _mat, PassDown);
                        levels.Add(down);
                    }
                    var up = levels[levels.Count - 1];
                    for (int i = levels.Count - 2; i >= 0; i--)
                    {
                        var d = levels[i].descriptor;
                        var sum = Temp(d);
                        _mat.SetTexture("_BaseTex", levels[i]);
                        Graphics.Blit(up, sum, _mat, PassUp);
                        up = sum;
                    }
                    bloom = up;
                    _bloomScale = 1f / levels.Count; // 段の数だけ足し合わせているので平均に戻す
                }

                // SP7: ブラックミスト(低しきい値・広半径の映画的ハイライトにじみ)
                Texture mist = Texture2D.blackTexture;
                if (s.BlackMist > 1e-3f)
                {
                    _mat.SetVector("_Bloom", new Vector4(1f, 0.30f, 0f, 0f));
                    _mat.SetFloat("_BloomSampleScale", 1.45f);
                    int mw = Mathf.Max(8, w / 4), mh = Mathf.Max(8, h / 4);
                    var mdesc = new RenderTextureDescriptor(mw, mh, RenderTextureFormat.ARGBHalf, 0) { sRGB = false, msaaSamples = 1 };
                    var m0 = Temp(mdesc);
                    Graphics.Blit(cur, m0, _mat, PassPrefilter);
                    var mLevels = new List<RenderTexture> { m0 };
                    for (int i = 1; i < 3 && mw > 8 && mh > 8; i++)
                    {
                        mw /= 2; mh /= 2;
                        mdesc.width = mw; mdesc.height = mh;
                        var md = Temp(mdesc);
                        Graphics.Blit(mLevels[mLevels.Count - 1], md, _mat, PassDown);
                        mLevels.Add(md);
                    }
                    var mUp = mLevels[mLevels.Count - 1];
                    for (int i = mLevels.Count - 2; i >= 0; i--)
                    {
                        var sum = Temp(mLevels[i].descriptor);
                        _mat.SetTexture("_BaseTex", mLevels[i]);
                        Graphics.Blit(mUp, sum, _mat, PassUp);
                        mUp = sum;
                    }
                    mist = mUp;
                    _mat.SetFloat("_BloomSampleScale", 1f);
                }

                // 光の筋:被写体より奥の所 × 光源のまわりの明るさ を ¼ の大きさで抜き出し、光源へ向かって放射状にぼかす
                Texture rays = Texture2D.blackTexture;
                bool useRays = s.RaysStrength > 1e-3f && _depthReady && _depth != null;
                bool useFlare = s.FlareStrength > 1e-3f && _depthReady && _depth != null;
                _mat.SetVector("_LightUv", new Vector4(light.LightUv.x, light.LightUv.y, light.SubjectFar > 0f ? light.SubjectFar : _far * 0.5f, (float)w / h));
                if (useRays)
                {
                    var rdesc = new RenderTextureDescriptor(Mathf.Max(8, w / 4), Mathf.Max(8, h / 4), RenderTextureFormat.ARGBHalf, 0) { sRGB = false, msaaSamples = 1 };
                    var mask = Temp(rdesc);
                    var blur1 = Temp(rdesc);
                    var blur2 = Temp(rdesc);
                    _mat.SetTexture("_DepthTex", _depth);
                    Graphics.Blit(cur, mask, _mat, PassRaysMask);
                    _mat.SetFloat("_RaysStep", Mathf.Lerp(0.25f, 1f, s.RaysLength));
                    Graphics.Blit(mask, blur1, _mat, PassRaysBlur);
                    _mat.SetFloat("_RaysStep", Mathf.Lerp(0.25f, 1f, s.RaysLength) * 0.22f);
                    Graphics.Blit(blur1, blur2, _mat, PassRaysBlur);
                    rays = blur2;
                }
                bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
                var raysColor = linear ? s.RaysColor.linear : s.RaysColor;
                _mat.SetTexture("_RaysTex", rays);
                _mat.SetVector("_Rays", useRays ? new Vector4(raysColor.r, raysColor.g, raysColor.b, 0f) * s.RaysStrength * 0.5f : Vector4.zero);
                _mat.SetFloat("_Flare", useFlare ? s.FlareStrength : 0f);
                if (useFlare) _mat.SetTexture("_DepthTex", _depth);
                _mat.SetVector("_Leak", new Vector4(s.LeakStrength, s.LeakSide, 0f, 0f));
                _mat.SetColor("_LeakColor", s.LeakColor); // ガンマのまま(仕上げのガンマの色に重ねる)
                _mat.SetVector("_Grain", new Vector4(s.Grain, Mathf.Max(1f, h / 1080f), light.GrainFrame % 997, 0f));
                // 透過で光を残すのは、光の筋・フレア・光の漏れがあるときだけ(ほかの効果だけなら今までと同じ書き出し)
                _mat.SetFloat("_FxKeepAlpha", light.KeepAlpha && (useRays || useFlare || s.LeakStrength > 1e-3f) ? 1f : 0f);

                _mat.SetTexture("_AoTex", ao);
                _mat.SetTexture("_BloomTex", bloom);
                _mat.SetVector("_Bloom", new Vector4(s.BloomIntensity * _bloomScale, s.BloomThreshold, 0f, 0f));
                _mat.SetTexture("_MistTex", mist);
                _mat.SetFloat("_BlackMist", s.BlackMist > 1e-3f ? Mathf.Clamp01(s.BlackMist) * 0.72f : 0f);
                if (s.HasForeground)
                {
                    bool keepFgAlpha = light.DramaValid ? light.KeepDramaAlpha : light.KeepAlpha;
                    _mat.SetTexture("_FgTex", ForegroundFrames.Get(s.ForegroundKind));
                    _mat.SetVector("_FgParams", new Vector4(
                        Mathf.Clamp01(s.ForegroundStrength),
                        Mathf.Clamp(s.ForegroundScale, 0.6f, 1.5f),
                        Mathf.Clamp01(s.ForegroundBlur),
                        keepFgAlpha ? 1f : 0f));
                    _mat.SetVector("_FgOffset", new Vector4(s.ForegroundOffset.x, s.ForegroundOffset.y, 0f, 0f));
                    _mat.SetColor("_FgColor", s.ForegroundColor);
                }
                else
                {
                    _mat.SetTexture("_FgTex", Texture2D.blackTexture);
                    _mat.SetVector("_FgParams", Vector4.zero);
                    _mat.SetVector("_FgOffset", Vector4.zero);
                    _mat.SetColor("_FgColor", Color.white);
                }
                _mat.SetVector("_Grade", new Vector4(s.Exposure, s.Contrast, s.Saturation, s.Temperature));
                _mat.SetVector("_Grade2", new Vector4(s.Tint, s.Vignette, (float)w / h, 0f));
                _mat.SetVector("_Tone", new Vector4(s.ToneShadows, s.ToneHighlights, s.ToneBlack, 0f));
                Graphics.Blit(cur, target, _mat, PassFinal);
            }
            finally
            {
                RenderTexture.active = prevActive;
                foreach (var t in temps) RenderTexture.ReleaseTemporary(t);
            }
        }

        /// <summary>光の演出・SP7 ドラマ演出のための、撮影用シーンから決まる値</summary>
        public struct LightFxInfo
        {
            public Vector2 LightUv;      // 光源の画面上の位置(0〜1。外も可)
            public float SubjectFar;     // これより遠い所を「被写体より奥」とみなす(カメラの向きに沿った m)
            public int GrainFrame;       // 動画:粒子感をコマごとに変える(0 = 写真と同じ)
            public bool KeepAlpha;       // 透過の背景で、光を半透明で残す
            // SP7: ゴボ・霧・前景ボケ
            public bool DramaValid;
            public Vector3 GoboOrigin;
            public Vector3 GoboRight;
            public Vector3 GoboUp;
            public float GoboMaxDepth;
            public float FloorY;
            public float FogPhase;
            public bool KeepDramaAlpha;
        }

        void FreeDepth()
        {
            foreach (var rt in new[] { _depth, _depthRaw, _dummyColor })
            {
                if (rt == null) continue;
                rt.Release();
                Object.DestroyImmediate(rt);
            }
            _depth = _depthRaw = _dummyColor = null;
            _depthReady = false;
        }

        public void Dispose()
        {
            FreeDepth();
            if (_mat != null) Object.DestroyImmediate(_mat);
            _mat = null;
        }
    }
}
