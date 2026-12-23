using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 影だけを受ける床。撮影用シーンのアバターの足元に見えない床を置き、影の所だけを描く(→ Shaders/PhotoStudioShadowFloor.shader)。
    ///
    /// - 影はライトの影には頼らず、このクラスで計算する。そのため「シーンのライト」「このツールのライト」のどちらでも使え、
    ///   濃さ・色・ぼけ・向きを自由に変えられる。透過の背景では影の部分だけが半透明で残る
    /// - 計算には 2 枚の地図を使う。どちらも撮影用シーンの影用カメラで、アバターだけを専用のシェーダーで描く
    ///   1. 光の向きから見たアバターの形と距離 … 床の影。遮る物から離れるほどぼけを広げる(足元はくっきり)
    ///   2. 床の下から見上げたアバターの形と高さ … 接地影。床に近い所ほど濃い
    /// - 床の高さは「自動」なら、アバターの足元(元の位置)と体のいちばん低い所の低いほう。座る・寝るポーズで体が床に沈まない
    /// </summary>
    public sealed class ShadowFloor : IDisposable
    {
        const string FloorShaderName = "Hidden/SNAPPhotoStudio/ShadowFloor";
        const string CasterShaderName = "Hidden/SNAPPhotoStudio/ShadowCaster";
        const int DirMapSize = 2048;
        const int ContactMapSize = 1024;
        const int LowestMapSize = 128;
        const float FloorSize = 200f;          // 床の板の大きさ(m)。地平線まで見えるように大きく
        const float MinElevation = 12f;        // 光の高さの下限(度)。低すぎると影が無限に伸びる
        const float BoundsMargin = 0.45f;      // 骨の位置に足す余白(m)。髪・服・耳など
        const float BelowFloor = 0.05f;        // 接地影のカメラを床のどれだけ下に置くか(m)

        GameObject _floor;
        MeshRenderer _floorRenderer;
        Material _floorMat;
        Camera _cam;
        Shader _caster;
        RenderTexture _dirMap, _contactMap, _lowestMap;
        Texture2D _readback;

        // キャッシュ:カメラだけ動いたときに、床の高さの GPU 同期リードバックや影の地図の再描画を省く
        ulong _geomKey;
        bool _lowestValid, _dirValid, _contactValid;
        float _cachedLowest, _cachedContactFloorY, _cachedContactSpread;
        Vector3 _cachedDir;
        Bounds _cachedDirBounds, _cachedContactBounds;
        // 影マップ共有用(StudioCyclorama へ同じパラメータを渡す)
        Vector3 _dirOrigin, _dirRight, _dirUp, _dirFwd;
        Vector4 _dirMapVec;
        Vector3 _ctOrigin, _ctRight, _ctUp;
        Vector4 _ctMapVec;

        void InvalidateCache() => _lowestValid = _dirValid = _contactValid = false;

        /// <summary>直近の描画での床の高さ(ワールドの y)。テスト用</summary>
        public float FloorY { get; private set; }

        /// <summary>直近の描画で使った光の向き(光が進む向き)。テスト用</summary>
        public Vector3 LightDirection { get; private set; }

        /// <summary>単体影床の描画コンポーネント(反射床の反転カメラから隠すため)</summary>
        public MeshRenderer FloorRenderer => _floorRenderer;

        /// <summary>影マップが生成済みか(スタジオ壁への影共有に使う)</summary>
        public bool HasMaps => _dirValid && _contactValid && _dirMap != null && _contactMap != null;

        /// <summary>シェーダーが使えるか</summary>
        public bool Available
        {
            get
            {
                var f = Shader.Find(FloorShaderName);
                var c = Shader.Find(CasterShaderName);
                return f != null && f.isSupported && c != null && c.isSupported && MapFormat() != null;
            }
        }

        /// <summary>
        /// 床を置き、影の地図を描き直す。描画(BeginRender)の中で、ライトが決まった後に呼ぶ。
        /// on が false か、使えないときは床を隠す。hide は影の地図に写さないもの(背景の板)
        /// </summary>
        public void Update(Scene scene, AvatarClone clone, StudioSettings s, Vector3 lightDir, Renderer hide)
        {
            var list = new System.Collections.Generic.List<AvatarClone>();
            if (clone != null && clone.IsValid) list.Add(clone);
            Update(scene, list, clone != null && clone.Source != null ? clone.Source.transform.position.y : 0f, s, lightDir, hide);
        }

        /// <summary>
        /// 複数人:clones 全員の影を 1 枚の床に描く。groundY はステージの足元の高さ(床の高さの基準)
        /// </summary>
        public void Update(Scene scene, System.Collections.Generic.IReadOnlyList<AvatarClone> clones, float groundY, StudioSettings s, Vector3 lightDir, Renderer hide)
            => Update(scene, clones, groundY, s, lightDir, false, true, hide);

        /// <summary>
        /// スタジオ壁対応版:forceCompute = true なら FloorShadow オフでも影マップと FloorY を計算し、
        /// renderFloor = false で単体影床を隠して二重影を防ぐ。hides は影マップ描画時に隠す背景・壁・反射床
        /// </summary>
        public void Update(
            Scene scene,
            System.Collections.Generic.IReadOnlyList<AvatarClone> clones,
            float groundY,
            StudioSettings s,
            Vector3 lightDir,
            bool forceCompute,
            bool renderFloor,
            params Renderer[] hides)
        {
            bool on = s != null && (s.FloorShadow || forceCompute) && clones != null && clones.Count > 0 && scene.IsValid();
            if (!on || !Ensure(scene))
            {
                if (_floorRenderer != null) _floorRenderer.enabled = false;
                return;
            }

            var bounds = AvatarBounds(clones[0]);
            for (int i = 1; i < clones.Count; i++) bounds.Encapsulate(AvatarBounds(clones[i]));
            // 置き場所を上下させた人がいれば、いちばん低い人の足元を基準にする
            foreach (var c in clones) groundY = Mathf.Min(groundY, c.GroundPosition.y);

            ulong geomKey = ComputeGeometryKey(clones);
            if (geomKey != _geomKey)
            {
                _geomKey = geomKey;
                InvalidateCache();
            }

            lightDir = ClampElevation(lightDir);
            LightDirection = lightDir;

            bool needLowest = s.FloorHeightMode == 0 && !_lowestValid;
            float floorY = s.FloorHeightMode == 0
                ? (_lowestValid ? Mathf.Min(groundY, _cachedLowest) : groundY)
                : groundY + s.FloorHeight;
            bool needDir = !_dirValid || Vector3.Dot(_cachedDir, lightDir) < 0.999999f || !SameBounds(_cachedDirBounds, bounds);
            bool needContact = needLowest || !_contactValid || Mathf.Abs(_cachedContactFloorY - floorY) > 1e-4f
                || Mathf.Abs(_cachedContactSpread - s.ContactSpread) > 1e-4f || !SameBounds(_cachedContactBounds, bounds);

            if (needLowest || needDir || needContact)
            {
                int hideCount = hides != null ? hides.Length : 0;
                bool[] prevHide = hideCount > 0 ? new bool[hideCount] : null;
                for (int i = 0; i < hideCount; i++)
                {
                    if (hides[i] != null) { prevHide[i] = hides[i].enabled; hides[i].enabled = false; }
                }
                _floorRenderer.enabled = false;
                var prevActive = RenderTexture.active;
                try
                {
                    if (needLowest)
                    {
                        _cachedLowest = LowestPoint(bounds);
                        _lowestValid = true;
                        floorY = Mathf.Min(groundY, _cachedLowest);
                        needContact = !_contactValid || Mathf.Abs(_cachedContactFloorY - floorY) > 1e-4f
                            || Mathf.Abs(_cachedContactSpread - s.ContactSpread) > 1e-4f || !SameBounds(_cachedContactBounds, bounds);
                    }
                    if (needDir)
                    {
                        RenderDirMap(bounds, lightDir);
                        _cachedDir = lightDir;
                        _cachedDirBounds = bounds;
                        _dirValid = true;
                    }
                    if (needContact)
                    {
                        RenderContactMap(bounds, floorY, s);
                        _cachedContactFloorY = floorY;
                        _cachedContactSpread = s.ContactSpread;
                        _cachedContactBounds = bounds;
                        _contactValid = true;
                    }
                }
                finally
                {
                    RenderTexture.active = prevActive;
                    for (int i = 0; i < hideCount; i++)
                    {
                        if (hides[i] != null) hides[i].enabled = prevHide[i];
                    }
                }
            }
            FloorY = floorY;
            SetFloorParams(s, bounds, floorY);
            _floorRenderer.enabled = renderFloor && s.FloorShadow;
        }

        /// <summary>生成済みの影マップと影パラメータを外部マテリアル(StudioCyclorama)へ共有する</summary>
        public void ApplyToMaterial(Material mat, StudioSettings s)
        {
            if (mat == null || !HasMaps || s == null) return;
            mat.SetTexture("_DirTex", _dirMap);
            mat.SetVector("_DirOrigin", _dirOrigin);
            mat.SetVector("_DirRight", _dirRight);
            mat.SetVector("_DirUp", _dirUp);
            mat.SetVector("_DirFwd", _dirFwd);
            mat.SetVector("_DirMap", _dirMapVec);
            mat.SetTexture("_ContactTex", _contactMap);
            mat.SetVector("_CtOrigin", _ctOrigin);
            mat.SetVector("_CtRight", _ctRight);
            mat.SetVector("_CtUp", _ctUp);
            mat.SetVector("_CtMap", _ctMapVec);

            var c = s.ShadowColor;
            c.a = 1f;
            mat.SetColor("_ShadowColor", c);
            float soft = Mathf.Clamp01(s.ShadowSoftness);
            // スタジオ壁で床の影がオフのときも、ライトの影が有効なら自然な柔らかい接地・落ち影を落とす
            float dirStr = s.FloorShadow ? Mathf.Clamp01(s.ShadowStrength) : (s.Shadows ? 0.42f : 0f);
            float ctStr = s.FloorShadow ? Mathf.Clamp01(s.ContactStrength) : (s.Shadows ? 0.55f : 0f);
            mat.SetVector("_Shadow", new Vector4(dirStr, Mathf.Lerp(0.002f, 0.04f, soft),
                Mathf.Lerp(0.01f, 0.45f, soft), ctStr));
            mat.SetVector("_Contact", new Vector4(Mathf.Max(0.01f, s.ContactHeight), Mathf.Max(0.005f, s.ContactSpread), 0f, 0f));
        }

        static ulong ComputeGeometryKey(System.Collections.Generic.IReadOnlyList<AvatarClone> clones)
        {
            unchecked
            {
                ulong h = 1469598103934665603UL;
                void Mix(int v) { h ^= (uint)v; h *= 1099511628211UL; }
                void MixV(Vector3 v)
                {
                    Mix(Mathf.RoundToInt(v.x * 1000f));
                    Mix(Mathf.RoundToInt(v.y * 1000f));
                    Mix(Mathf.RoundToInt(v.z * 1000f));
                }
                Mix(clones.Count);
                for (int i = 0; i < clones.Count; i++)
                {
                    var c = clones[i];
                    if (c == null || !c.IsValid) { Mix(-1); continue; }
                    Mix(c.Root.GetInstanceID());
                    Mix(c.Revision);
                    MixV(c.GroundPosition);
                    var t = c.Target;
                    for (var bone = HumanBodyBones.Hips; bone < HumanBodyBones.LastBone; bone++)
                    {
                        var tr = t.GetBone(bone);
                        if (tr != null) MixV(tr.position);
                    }
                }
                return h;
            }
        }

        static bool SameBounds(in Bounds a, in Bounds b) =>
            (a.center - b.center).sqrMagnitude < 1e-8f && (a.extents - b.extents).sqrMagnitude < 1e-8f;

        // ---- 準備 ----------------------------------------------------------------

        bool Ensure(Scene scene)
        {
            var fmt = MapFormat();
            if (fmt == null) return false;
            if (_floor != null && _floor.scene == scene && _cam != null && _caster != null && _floorMat != null) return EnsureMaps(fmt.Value);

            DestroyObjects();
            var floorShader = Shader.Find(FloorShaderName);
            _caster = Shader.Find(CasterShaderName);
            if (floorShader == null || !floorShader.isSupported || _caster == null || !_caster.isSupported) return false;

            _floor = GameObject.CreatePrimitive(PrimitiveType.Quad);
            _floor.name = "ShadowFloor";
            _floor.hideFlags = HideFlags.HideAndDontSave;
            var col = _floor.GetComponent<Collider>();
            if (col != null) Object.DestroyImmediate(col);
            SceneManager.MoveGameObjectToScene(_floor, scene);
            _floorRenderer = _floor.GetComponent<MeshRenderer>();
            _floorRenderer.shadowCastingMode = ShadowCastingMode.Off;
            _floorRenderer.receiveShadows = false;
            _floorRenderer.lightProbeUsage = LightProbeUsage.Off;
            _floorRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _floorMat = new Material(floorShader) { name = "PhotoStudio_ShadowFloor", hideFlags = HideFlags.HideAndDontSave };
            _floorRenderer.sharedMaterial = _floorMat;
            _floorRenderer.enabled = false;
            _floor.transform.rotation = Quaternion.Euler(90f, 0f, 0f);   // Quad を寝かせて床にする
            _floor.transform.localScale = new Vector3(FloorSize, FloorSize, 1f);

            var camGo = EditorUtility.CreateGameObjectWithHideFlags("ShadowCamera", HideFlags.HideAndDontSave);
            SceneManager.MoveGameObjectToScene(camGo, scene);
            _cam = camGo.AddComponent<Camera>();
            _cam.enabled = false;
            _cam.scene = scene;
            _cam.orthographic = true;
            _cam.aspect = 1f;
            _cam.clearFlags = CameraClearFlags.SolidColor;
            _cam.backgroundColor = new Color(0f, 1f, 0f, 0f);   // 何もない(R = 0)
            _cam.allowHDR = false;
            _cam.allowMSAA = false;
            _cam.renderingPath = RenderingPath.Forward;
            _cam.cullingMask = ~0;
            return EnsureMaps(fmt.Value);
        }

        bool EnsureMaps(RenderTextureFormat fmt)
        {
            bool recreated = false;
            _dirMap = EnsureMap(_dirMap, DirMapSize, fmt, "PhotoStudio_ShadowDir", ref recreated);
            _contactMap = EnsureMap(_contactMap, ContactMapSize, fmt, "PhotoStudio_ShadowContact", ref recreated);
            _lowestMap = EnsureMap(_lowestMap, LowestMapSize, fmt, "PhotoStudio_ShadowLowest", ref recreated);
            if (recreated) InvalidateCache();
            return _dirMap != null && _contactMap != null && _lowestMap != null;
        }

        static RenderTexture EnsureMap(RenderTexture rt, int size, RenderTextureFormat fmt, string name, ref bool recreated)
        {
            if (rt != null && rt.IsCreated()) return rt;
            recreated = true;
            if (rt == null)
                rt = new RenderTexture(size, size, 24, fmt, RenderTextureReadWrite.Linear)
                {
                    name = name, hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
                };
            return rt.Create() ? rt : null;
        }

        static RenderTextureFormat? MapFormat()
        {
            if (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGHalf)) return RenderTextureFormat.RGHalf;
            if (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf)) return RenderTextureFormat.ARGBHalf;
            if (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBFloat)) return RenderTextureFormat.ARGBFloat;
            return null;
        }

        // ---- 地図を描く ----------------------------------------------------------

        /// <summary>アバターの大きさ(骨の位置 + 余白)。メッシュの大きさは姿勢に追従しないことがあるので骨で決める</summary>
        internal static Bounds AvatarBounds(AvatarClone clone)
        {
            var t = clone.Target;
            var hips = t.GetBone(HumanBodyBones.Hips);
            var b = new Bounds(hips != null ? hips.position : clone.Root.transform.position, Vector3.zero);
            for (var bone = HumanBodyBones.Hips; bone < HumanBodyBones.LastBone; bone++)
            {
                var tr = t.GetBone(bone);
                if (tr != null) b.Encapsulate(tr.position);
            }
            b.Expand(BoundsMargin * 2f);
            return b;
        }

        static Vector3 ClampElevation(Vector3 dir)
        {
            if (dir.sqrMagnitude < 1e-8f) dir = Quaternion.Euler(50f, -30f, 0f) * Vector3.forward;
            dir.Normalize();
            var flat = new Vector3(dir.x, 0f, dir.z);
            float elev = Mathf.Asin(Mathf.Clamp(-dir.y, -1f, 1f)) * Mathf.Rad2Deg;
            if (elev >= MinElevation) return dir;
            if (flat.sqrMagnitude < 1e-8f) flat = Vector3.forward;
            flat.Normalize();
            float r = MinElevation * Mathf.Deg2Rad;
            return flat * Mathf.Cos(r) + Vector3.down * Mathf.Sin(r);
        }

        void Draw(RenderTexture target, Vector3 position, Quaternion rotation, float halfSize, float range)
        {
            var t = _cam.transform;
            t.SetPositionAndRotation(position, rotation);
            _cam.orthographicSize = halfSize;
            _cam.nearClipPlane = 0.001f;
            _cam.farClipPlane = range;
            _cam.targetTexture = target;
            Shader.SetGlobalVector("_APS_CasterOrigin", position);
            Shader.SetGlobalVector("_APS_CasterDir", t.forward);
            Shader.SetGlobalFloat("_APS_CasterRange", range);
            _cam.RenderWithShader(_caster, "RenderType");
            _cam.targetTexture = null;
        }

        void RenderDirMap(Bounds b, Vector3 dir)
        {
            float r = b.extents.magnitude;
            var up = Mathf.Abs(dir.y) > 0.99f ? Vector3.forward : Vector3.up;
            var rot = Quaternion.LookRotation(dir, up);
            var pos = b.center - dir * (r + 0.5f);
            float range = 2f * r + 1f;
            float half = r * 1.02f;
            Draw(_dirMap, pos, rot, half, range);

            var t = _cam.transform;
            _dirOrigin = pos; _dirRight = t.right; _dirUp = t.up; _dirFwd = t.forward;
            _dirMapVec = new Vector4(1f / (2f * half), range, 2f * half / DirMapSize, 0f);
            _floorMat.SetTexture("_DirTex", _dirMap);
            _floorMat.SetVector("_DirOrigin", _dirOrigin);
            _floorMat.SetVector("_DirRight", _dirRight);
            _floorMat.SetVector("_DirUp", _dirUp);
            _floorMat.SetVector("_DirFwd", _dirFwd);
            _floorMat.SetVector("_DirMap", _dirMapVec);
        }

        Quaternion LookUp => Quaternion.LookRotation(Vector3.up, Vector3.forward);

        void RenderContactMap(Bounds b, float floorY, StudioSettings s)
        {
            float half = Mathf.Max(b.extents.x, b.extents.z) + s.ContactSpread + 0.1f;
            var pos = new Vector3(b.center.x, floorY - BelowFloor, b.center.z);
            float range = Mathf.Max(0.2f, b.max.y - pos.y + 0.1f);
            Draw(_contactMap, pos, LookUp, half, range);

            var t = _cam.transform;
            _ctOrigin = pos; _ctRight = t.right; _ctUp = t.up;
            _ctMapVec = new Vector4(1f / (2f * half), range, BelowFloor, 0f);
            _floorMat.SetTexture("_ContactTex", _contactMap);
            _floorMat.SetVector("_CtOrigin", _ctOrigin);
            _floorMat.SetVector("_CtRight", _ctRight);
            _floorMat.SetVector("_CtUp", _ctUp);
            _floorMat.SetVector("_CtMap", _ctMapVec);
        }

        /// <summary>体のいちばん低い所(ワールドの y)。床の下から見上げた小さな地図を読み出して探す</summary>
        float LowestPoint(Bounds b)
        {
            float half = Mathf.Max(b.extents.x, b.extents.z) + 0.05f;
            var pos = new Vector3(b.center.x, b.min.y - 1f, b.center.z);
            float range = b.size.y + 2f;
            Draw(_lowestMap, pos, LookUp, half, range);

            float min = float.MaxValue;
            void Scan(Color[] px) { foreach (var c in px) if (c.r > 0.5f && c.g < min) min = c.g; }
            float Result() => min == float.MaxValue ? float.MaxValue : pos.y + min * range;
            try
            {
                if (SystemInfo.supportsAsyncGPUReadback)
                {
                    var req = AsyncGPUReadback.Request(_lowestMap, 0, TextureFormat.RGBAFloat);
                    req.WaitForCompletion();
                    if (!req.hasError)
                    {
                        var data = req.GetData<Color>();
                        for (int i = 0; i < data.Length; i++)
                        {
                            var c = data[i];
                            if (c.r > 0.5f && c.g < min) min = c.g;
                        }
                        return Result();
                    }
                }
                if (_readback == null)
                    _readback = new Texture2D(LowestMapSize, LowestMapSize, TextureFormat.RGBAFloat, false, true) { hideFlags = HideFlags.HideAndDontSave };
                RenderTexture.active = _lowestMap;
                _readback.ReadPixels(new Rect(0, 0, LowestMapSize, LowestMapSize), 0, 0, false);
                _readback.Apply(false);
                Scan(_readback.GetPixels());
            }
            catch (Exception e)
            {
                Debug.LogWarning("[SNAP] 床の高さを自動で決められませんでした(足元の高さを使います): " + e.Message);
                return float.MaxValue;
            }
            return Result();
        }

        void SetFloorParams(StudioSettings s, Bounds b, float floorY)
        {
            _floor.transform.position = new Vector3(b.center.x, floorY, b.center.z);
            var c = s.ShadowColor;
            c.a = 1f;
            _floorMat.SetColor("_ShadowColor", c);
            // ぼけ 0〜1 → いちばん近い所のぼけ(m)と、遮る物から 1 m 離れたときに広がるぼけ(m)
            float soft = Mathf.Clamp01(s.ShadowSoftness);
            _floorMat.SetVector("_Shadow", new Vector4(Mathf.Clamp01(s.ShadowStrength), Mathf.Lerp(0.002f, 0.04f, soft),
                Mathf.Lerp(0.01f, 0.45f, soft), Mathf.Clamp01(s.ContactStrength)));
            _floorMat.SetVector("_Contact", new Vector4(Mathf.Max(0.01f, s.ContactHeight), Mathf.Max(0.005f, s.ContactSpread), 0f, 0f));
        }

        // ---- 後始末 --------------------------------------------------------------

        void DestroyObjects()
        {
            InvalidateCache();
            if (_floor != null) Object.DestroyImmediate(_floor);
            if (_cam != null) { _cam.targetTexture = null; Object.DestroyImmediate(_cam.gameObject); }
            if (_floorMat != null) Object.DestroyImmediate(_floorMat);
            _floor = null;
            _floorRenderer = null;
            _cam = null;
            _floorMat = null;
        }

        static void Free(ref RenderTexture rt)
        {
            if (rt == null) return;
            if (RenderTexture.active == rt) RenderTexture.active = null;
            rt.Release();
            Object.DestroyImmediate(rt);
            rt = null;
        }

        public void Dispose()
        {
            DestroyObjects();
            Free(ref _dirMap);
            Free(ref _contactMap);
            Free(ref _lowestMap);
            if (_readback != null) Object.DestroyImmediate(_readback);
            _readback = null;
        }
    }
}
