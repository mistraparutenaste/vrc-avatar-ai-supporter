using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 光と影を受けるミニスタジオ背景(R 付き曲面ホリゾント壁・床)。
    /// コードで生成した 1 枚のシームレス曲面メッシュを撮影用シーンに置き、
    /// 既存の ShadowFloor が描いた影マップ(_DirTex / _ContactTex)を共有して、
    /// 足元から R 曲面を登って後ろの壁までアバターの影が自然に落ちるようにする。
    /// </summary>
    public sealed class StudioCyclorama : IDisposable
    {
        const string ShaderName = "Hidden/SNAPPhotoStudio/Cyclorama";
        const float Width = 28f;
        const float FrontFloorDepth = 9f;
        const float WallHeight = 14f;
        const int WidthSegs = 12;
        const int CurveSegs = 20;

        GameObject _go;
        MeshFilter _filter;
        MeshRenderer _renderer;
        Mesh _mesh;
        Material _mat;
        float _builtDist = -1f;

        /// <summary>スタジオ壁の描画コンポーネント(影マップ描画時は隠す)</summary>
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
            StudioSettings s,
            Camera cam,
            Pose stage,
            Vector3 center,
            float floorY,
            Vector3 lightDir,
            Color lightCol,
            Color ambientCol,
            ShadowFloor shadowFloor,
            bool alreadyLinear = false)
        {
            bool on = s != null && s.Background == BackgroundMode.StudioWall && scene.IsValid();
            if (!on || !Ensure(scene))
            {
                if (_renderer != null) _renderer.enabled = false;
                return;
            }

            float dist = Mathf.Clamp(s.StudioWallDistance, 0.8f, 8.0f);
            if (_mesh == null || Mathf.Abs(_builtDist - dist) > 0.01f)
            {
                BuildMesh(dist);
                _builtDist = dist;
            }

            // 向き:カメラ追従ならカメラの正面を向く(壁が常にカメラの奥に立つ)、ステージ固定ならアバターの正面を向く
            Quaternion rot;
            if (s.StudioWallFollowCamera && cam != null)
            {
                var face = Vector3.ProjectOnPlane(-cam.transform.forward, Vector3.up);
                rot = face.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(face.normalized, Vector3.up) : stage.rotation;
            }
            else
            {
                rot = stage.rotation;
            }

            _go.transform.SetPositionAndRotation(new Vector3(center.x, floorY, center.z), rot);

            bool convert = !alreadyLinear && QualitySettings.activeColorSpace == ColorSpace.Linear;
            Color lCol = convert ? lightCol.linear : lightCol;
            Color aCol = convert ? ambientCol.linear : ambientCol;

            bool hasShadow = shadowFloor != null && shadowFloor.HasMaps;
            _mat.SetColor("_WallColor", WithAlpha(s.StudioWallColor, 1f));
            _mat.SetVector("_WallParams", new Vector4(s.StudioWallStyle, Mathf.Clamp01(s.StudioWallTexStrength), floorY, hasShadow ? 1f : 0f));
            _mat.SetVector("_WallLightDir", lightDir.sqrMagnitude > 1e-6f ? lightDir.normalized : Vector3.down);
            _mat.SetVector("_WallLightCol", new Vector4(lCol.r, lCol.g, lCol.b, 1f));
            _mat.SetVector("_WallAmbient", new Vector4(aCol.r, aCol.g, aCol.b, 1f));

            if (hasShadow) shadowFloor.ApplyToMaterial(_mat, s);
            _renderer.enabled = true;
        }

        public void Hide()
        {
            if (_renderer != null) _renderer.enabled = false;
        }

        bool Ensure(Scene scene)
        {
            if (_go != null && _go.scene == scene && _mat != null && _renderer != null && _filter != null) return true;
            Dispose();
            var shader = Shader.Find(ShaderName);
            if (shader == null || !shader.isSupported) return false;

            _go = EditorUtility.CreateGameObjectWithHideFlags("StudioCyclorama", HideFlags.HideAndDontSave);
            SceneManager.MoveGameObjectToScene(_go, scene);
            _filter = _go.AddComponent<MeshFilter>();
            _renderer = _go.AddComponent<MeshRenderer>();
            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.lightProbeUsage = LightProbeUsage.Off;
            _renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _mat = new Material(shader) { name = "PhotoStudio_Cyclorama", hideFlags = HideFlags.HideAndDontSave };
            _renderer.sharedMaterial = _mat;
            _renderer.enabled = false;
            return true;
        }

        void BuildMesh(float wallDist)
        {
            if (_mesh == null)
                _mesh = new Mesh { name = "PhotoStudio_CycloramaMesh", hideFlags = HideFlags.HideAndDontSave };
            else
                _mesh.Clear();

            // プロファイル:手前床 (+FrontFloorDepth) → R 開始位置 → 1/4 円弧 → 垂直壁 (WallHeight)
            // ローカル +Z がカメラ側(手前)、-Z が後ろの壁、+Y が上
            float radius = Mathf.Clamp(wallDist * 0.55f, 0.45f, 1.8f);
            float curveStartZ = -(wallDist - radius);

            const int floorSegs = 6;
            const int wallSegs = 6;
            int rows = floorSegs + CurveSegs + wallSegs + 1;
            int cols = WidthSegs + 1;

            var profPos = new Vector2[rows];   // (z, y)
            var profNorm = new Vector2[rows];  // (nz, ny)
            var profArc = new float[rows];     // 弧長(m。z=0 付近を 0 に)

            int idx = 0;
            // 1. 水平床(z: +FrontFloorDepth -> curveStartZ)
            for (int i = 0; i < floorSegs; i++)
            {
                float t = i / (float)floorSegs;
                float z = Mathf.Lerp(FrontFloorDepth, curveStartZ, t);
                profPos[idx] = new Vector2(z, 0f);
                profNorm[idx] = new Vector2(0f, 1f);
                profArc[idx] = -z;
                idx++;
            }
            // 2. R 曲面(theta: 0 -> PI/2)
            float arcBase = -curveStartZ;
            for (int i = 0; i <= CurveSegs; i++)
            {
                float theta = (i / (float)CurveSegs) * (Mathf.PI * 0.5f);
                float c = Mathf.Cos(theta), sn = Mathf.Sin(theta);
                float z = curveStartZ - radius * sn;
                float y = radius * (1f - c);
                profPos[idx] = new Vector2(z, y);
                profNorm[idx] = new Vector2(sn, c);
                profArc[idx] = arcBase + radius * theta;
                idx++;
            }
            // 3. 垂直の後ろ壁(y: radius -> WallHeight)
            float wallArcBase = arcBase + radius * (Mathf.PI * 0.5f);
            for (int i = 1; i <= wallSegs; i++)
            {
                float t = i / (float)wallSegs;
                float y = Mathf.Lerp(radius, WallHeight, t);
                profPos[idx] = new Vector2(-wallDist, y);
                profNorm[idx] = new Vector2(1f, 0f);
                profArc[idx] = wallArcBase + (y - radius);
                idx++;
            }

            var verts = new Vector3[rows * cols];
            var norms = new Vector3[rows * cols];
            var uvs = new Vector2[rows * cols];
            for (int r = 0; r < rows; r++)
            {
                float z = profPos[r].x, y = profPos[r].y;
                var n = new Vector3(0f, profNorm[r].y, profNorm[r].x).normalized;
                float vArc = profArc[r];
                for (int c = 0; c < cols; c++)
                {
                    float x = Mathf.Lerp(-Width * 0.5f, Width * 0.5f, c / (float)WidthSegs);
                    int vi = r * cols + c;
                    verts[vi] = new Vector3(x, y, z);
                    norms[vi] = n;
                    uvs[vi] = new Vector2(x, vArc);
                }
            }

            var tris = new int[(rows - 1) * (cols - 1) * 6];
            int ti = 0;
            for (int r = 0; r < rows - 1; r++)
            {
                for (int c = 0; c < cols - 1; c++)
                {
                    int i00 = r * cols + c;
                    int i01 = i00 + 1;
                    int i10 = i00 + cols;
                    int i11 = i10 + 1;
                    // 表(法線 +Y / +Z)向きになる巻き順
                    tris[ti++] = i00; tris[ti++] = i01; tris[ti++] = i10;
                    tris[ti++] = i01; tris[ti++] = i11; tris[ti++] = i10;
                }
            }

            _mesh.vertices = verts;
            _mesh.normals = norms;
            _mesh.uv = uvs;
            _mesh.triangles = tris;
            _mesh.RecalculateBounds();
            _filter.sharedMesh = _mesh;
        }

        static Color WithAlpha(Color c, float a) { c.a = a; return c; }

        public void Dispose()
        {
            if (_go != null) Object.DestroyImmediate(_go);
            if (_mesh != null) Object.DestroyImmediate(_mesh);
            if (_mat != null) Object.DestroyImmediate(_mat);
            _go = null;
            _filter = null;
            _renderer = null;
            _mesh = null;
            _mat = null;
            _builtDist = -1f;
        }
    }
}
