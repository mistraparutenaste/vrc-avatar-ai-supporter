using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 鏡面・水面リフレクション床(Planar Reflection)。
    /// 反転カメラ + 斜めクリップ行列(CalculateObliqueMatrix) + GL.invertCulling で床面下の鏡像を 1 パス描画し、
    /// ラフネスぼけ・さざ波(動画ループ対応)・濡れた路面・大理石・距離フェード付きで床へ合成する。
    /// 単色・画像・Skybox・透過・グラデ・スタジオ壁のどの背景とも組み合わせられる。
    /// </summary>
    public sealed class ReflectionFloor : IDisposable
    {
        const string ShaderName = "Hidden/SNAPPhotoStudio/ReflectionFloor";
        const float FloorSize = 60f;
        const float FloorOffsetY = 0.0008f;

        GameObject _floor;
        MeshRenderer _renderer;
        Material _mat;
        Camera _reflCam;
        Skybox _reflSkybox;
        RenderTexture _rt;
        RenderTexture _thumbRt;

        /// <summary>反射床の描画コンポーネント(影マップ生成時は隠す)</summary>
        public MeshRenderer Renderer => _renderer;

        public bool Available
        {
            get
            {
                var sh = Shader.Find(ShaderName);
                return sh != null && sh.isSupported;
            }
        }

        public void Update(
            Scene scene,
            Camera mainCam,
            Skybox mainSkybox,
            StudioSettings s,
            float aspect,
            Vector3 center,
            float floorY,
            float ripplePhase,
            bool highRes,
            params Renderer[] hideDuringReflection)
            => Update(scene, mainCam, mainSkybox, s, aspect, center, floorY, ripplePhase, highRes, false, hideDuringReflection);

        /// <summary>thumbnailMode = true のときは雰囲気見本専用の軽量 256px RT を使い、メイン RT の再確保を避けて高速化する</summary>
        public void Update(
            Scene scene,
            Camera mainCam,
            Skybox mainSkybox,
            StudioSettings s,
            float aspect,
            Vector3 center,
            float floorY,
            float ripplePhase,
            bool highRes,
            bool thumbnailMode,
            params Renderer[] hideDuringReflection)
        {
            bool transparentHide = s != null && s.Background == BackgroundMode.Transparent && s.ReflectionTransparent == 1;
            bool camAbove = mainCam != null && mainCam.transform.position.y > floorY + 0.01f;
            bool on = s != null && s.ReflectionOn && !transparentHide && camAbove && scene.IsValid();

            if (!on || !Ensure(scene))
            {
                if (_renderer != null) _renderer.enabled = false;
                return;
            }

            aspect = Mathf.Max(0.05f, aspect);
            int maxDim = thumbnailMode ? 256 : (highRes ? 1024 : (s.PreviewQuality == 0 ? 512 : s.PreviewQuality == 1 ? 768 : 1024));
            int rw, rh;
            if (aspect >= 1f)
            {
                rw = maxDim;
                rh = Mathf.Clamp(Mathf.RoundToInt(maxDim / aspect), 64, maxDim);
            }
            else
            {
                rh = maxDim;
                rw = Mathf.Clamp(Mathf.RoundToInt(maxDim * aspect), 64, maxDim);
            }
            var targetRt = thumbnailMode ? EnsureRT(ref _thumbRt, rw, rh, "PhotoStudio_ReflectionThumb")
                                         : EnsureRT(ref _rt, rw, rh, "PhotoStudio_Reflection");
            if (targetRt == null)
            {
                _renderer.enabled = false;
                return;
            }

            _floor.transform.position = new Vector3(center.x, floorY + FloorOffsetY, center.z);

            // 反転カメラ設定(y = floorY に関する鏡映)
            _reflCam.CopyFrom(mainCam);
            _reflCam.enabled = false;
            _reflCam.scene = scene;
            _reflCam.allowHDR = false;
            _reflCam.allowMSAA = false;
            _reflCam.aspect = aspect;

            switch (s.Background)
            {
                case BackgroundMode.Transparent:
                    _reflCam.clearFlags = CameraClearFlags.SolidColor;
                    _reflCam.backgroundColor = new Color(0f, 0f, 0f, 0f);
                    _reflSkybox.enabled = false;
                    break;
                case BackgroundMode.Skybox:
                    _reflCam.clearFlags = CameraClearFlags.Skybox;
                    _reflCam.backgroundColor = WithAlpha(s.BackgroundColor, 1f);
                    _reflSkybox.material = mainSkybox != null ? mainSkybox.material : null;
                    _reflSkybox.enabled = mainSkybox != null && mainSkybox.enabled && _reflSkybox.material != null;
                    break;
                case BackgroundMode.World:
                    _reflCam.clearFlags = mainCam.clearFlags == CameraClearFlags.Skybox ? CameraClearFlags.Skybox : CameraClearFlags.SolidColor;
                    _reflCam.backgroundColor = WithAlpha(s.BackgroundColor, 1f);
                    _reflSkybox.material = null;
                    _reflSkybox.enabled = false;
                    break;
                case BackgroundMode.Gradient:
                    _reflCam.clearFlags = CameraClearFlags.SolidColor;
                    _reflCam.backgroundColor = WithAlpha(s.GradTop, 1f);
                    _reflSkybox.enabled = false;
                    break;
                case BackgroundMode.StudioWall:
                    _reflCam.clearFlags = CameraClearFlags.SolidColor;
                    _reflCam.backgroundColor = WithAlpha(s.StudioWallColor, 1f);
                    _reflSkybox.enabled = false;
                    break;
                default:
                    _reflCam.clearFlags = CameraClearFlags.SolidColor;
                    _reflCam.backgroundColor = WithAlpha(s.BackgroundColor, 1f);
                    _reflSkybox.enabled = false;
                    break;
            }

            Matrix4x4 refl = Matrix4x4.identity;
            refl.m11 = -1f;
            refl.m13 = 2f * floorY;

            var cp = mainCam.transform.position;
            var cf = mainCam.transform.forward;
            var cu = mainCam.transform.up;
            _reflCam.transform.position = new Vector3(cp.x, 2f * floorY - cp.y, cp.z);
            var rf = new Vector3(cf.x, -cf.y, cf.z);
            var ru = new Vector3(cu.x, -cu.y, cu.z);
            if (rf.sqrMagnitude > 1e-6f && ru.sqrMagnitude > 1e-6f)
                _reflCam.transform.rotation = Quaternion.LookRotation(rf.normalized, ru.normalized);
            _reflCam.worldToCameraMatrix = mainCam.worldToCameraMatrix * refl;

            Matrix4x4 baseProj = mainCam.orthographic
                ? Matrix4x4.Ortho(-mainCam.orthographicSize * aspect, mainCam.orthographicSize * aspect,
                    -mainCam.orthographicSize, mainCam.orthographicSize, mainCam.nearClipPlane, mainCam.farClipPlane)
                : Matrix4x4.Perspective(mainCam.fieldOfView, aspect, mainCam.nearClipPlane, mainCam.farClipPlane);
            _reflCam.projectionMatrix = baseProj;
            if (!mainCam.orthographic)
            {
                var clipPlane = CameraSpacePlane(_reflCam, new Vector3(0f, floorY, 0f), Vector3.up, 1f);
                var oblique = _reflCam.CalculateObliqueMatrix(clipPlane);
                if (IsFinite(oblique)) _reflCam.projectionMatrix = oblique;
            }

            // 自身と影床を隠して反転カメラで 1 パス描画
            int hideCount = hideDuringReflection != null ? hideDuringReflection.Length : 0;
            bool[] prevEnabled = hideCount > 0 ? new bool[hideCount] : null;
            for (int i = 0; i < hideCount; i++)
            {
                var r = hideDuringReflection[i];
                if (r != null) { prevEnabled[i] = r.enabled; r.enabled = false; }
            }
            _renderer.enabled = false;

            var prevActive = RenderTexture.active;
            bool prevInvert = GL.invertCulling;
            try
            {
                _reflCam.targetTexture = targetRt;
                GL.invertCulling = true;
                _reflCam.Render();
            }
            finally
            {
                GL.invertCulling = prevInvert;
                _reflCam.targetTexture = null;
                RenderTexture.active = prevActive;
                for (int i = 0; i < hideCount; i++)
                {
                    if (hideDuringReflection[i] != null) hideDuringReflection[i].enabled = prevEnabled[i];
                }
            }

            float baseOpacity = BaseFloorOpacity(s);
            bool keepAlpha = s.Background == BackgroundMode.Transparent;

            _mat.SetTexture("_ReflTex", targetRt);
            _mat.SetColor("_FloorColor", WithAlpha(s.ReflectionColor, 1f));
            _mat.SetVector("_ReflParams", new Vector4(
                Mathf.Clamp01(s.ReflectionStrength),
                Mathf.Clamp01(s.ReflectionRoughness),
                Mathf.Max(0.4f, s.ReflectionFade),
                s.ReflectionStyle));
            _mat.SetVector("_RippleParams", new Vector4(
                Mathf.Clamp01(s.ReflectionRipple),
                Mathf.Max(0.5f, s.ReflectionRippleScale),
                ripplePhase,
                keepAlpha ? 1f : 0f));
            _mat.SetVector("_FloorCenter", new Vector4(center.x, floorY, center.z, baseOpacity));
            _renderer.enabled = true;
        }

        public void Hide()
        {
            if (_renderer != null) _renderer.enabled = false;
        }

        static float BaseFloorOpacity(StudioSettings s)
        {
            if (s.Background == BackgroundMode.Transparent) return 0f;
            if (s.Background == BackgroundMode.StudioWall) return 0.25f * Mathf.Clamp01(s.ReflectionStrength);
            float baseStyle;
            switch (s.ReflectionStyle)
            {
                case 1: baseStyle = 0.48f; break; // 濡れた路面
                case 2: baseStyle = 0.36f; break; // 水鏡
                case 3: baseStyle = 0.62f; break; // 大理石
                default: baseStyle = 0.55f; break; // 鏡面
            }
            return baseStyle * Mathf.Clamp01(0.45f + s.ReflectionStrength * 0.55f);
        }

        static Vector4 CameraSpacePlane(Camera cam, Vector3 pos, Vector3 normal, float sideSign)
        {
            Vector3 offsetPos = pos + normal * 0.002f;
            Matrix4x4 m = cam.worldToCameraMatrix;
            Vector3 cpos = m.MultiplyPoint(offsetPos);
            Vector3 cnormal = m.MultiplyVector(normal).normalized * sideSign;
            return new Vector4(cnormal.x, cnormal.y, cnormal.z, -Vector3.Dot(cpos, cnormal));
        }

        static bool IsFinite(Matrix4x4 m)
        {
            for (int i = 0; i < 16; i++)
                if (float.IsNaN(m[i]) || float.IsInfinity(m[i])) return false;
            return true;
        }

        bool Ensure(Scene scene)
        {
            if (_floor != null && _floor.scene == scene && _mat != null && _reflCam != null && _renderer != null) return true;
            DestroyObjects();
            var shader = Shader.Find(ShaderName);
            if (shader == null || !shader.isSupported) return false;

            _floor = GameObject.CreatePrimitive(PrimitiveType.Quad);
            _floor.name = "ReflectionFloor";
            _floor.hideFlags = HideFlags.HideAndDontSave;
            var col = _floor.GetComponent<Collider>();
            if (col != null) Object.DestroyImmediate(col);
            SceneManager.MoveGameObjectToScene(_floor, scene);
            _renderer = _floor.GetComponent<MeshRenderer>();
            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.lightProbeUsage = LightProbeUsage.Off;
            _renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _mat = new Material(shader) { name = "PhotoStudio_ReflectionFloor", hideFlags = HideFlags.HideAndDontSave };
            _renderer.sharedMaterial = _mat;
            _renderer.enabled = false;
            _floor.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            _floor.transform.localScale = new Vector3(FloorSize, FloorSize, 1f);

            var camGo = EditorUtility.CreateGameObjectWithHideFlags("ReflectionCamera", HideFlags.HideAndDontSave);
            SceneManager.MoveGameObjectToScene(camGo, scene);
            _reflCam = camGo.AddComponent<Camera>();
            _reflCam.enabled = false;
            _reflCam.scene = scene;
            _reflSkybox = camGo.AddComponent<Skybox>();
            _reflSkybox.enabled = false;
            return true;
        }

        static RenderTexture EnsureRT(ref RenderTexture rt, int w, int h, string rtName)
        {
            if (rt != null && rt.IsCreated() && rt.width == w && rt.height == h) return rt;
            FreeSingleRT(ref rt);
            rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            {
                name = rtName,
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            return rt.Create() ? rt : null;
        }

        static Color WithAlpha(Color c, float a) { c.a = a; return c; }

        void DestroyObjects()
        {
            if (_floor != null) Object.DestroyImmediate(_floor);
            if (_reflCam != null) { _reflCam.targetTexture = null; Object.DestroyImmediate(_reflCam.gameObject); }
            if (_mat != null) Object.DestroyImmediate(_mat);
            _floor = null;
            _renderer = null;
            _reflCam = null;
            _reflSkybox = null;
            _mat = null;
        }

        static void FreeSingleRT(ref RenderTexture rt)
        {
            if (rt == null) return;
            if (RenderTexture.active == rt) RenderTexture.active = null;
            rt.Release();
            Object.DestroyImmediate(rt);
            rt = null;
        }

        void FreeRT()
        {
            FreeSingleRT(ref _rt);
            FreeSingleRT(ref _thumbRt);
        }

        public void Dispose()
        {
            DestroyObjects();
            FreeRT();
        }
    }
}
