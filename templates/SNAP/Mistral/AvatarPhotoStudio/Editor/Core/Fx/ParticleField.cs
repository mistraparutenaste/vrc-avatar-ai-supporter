using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>粒を並べる枠(カメラと、見えている全員の体の範囲から決める → StudioSceneManager)</summary>
    public struct FxFrame
    {
        public Vector3 CamPos, CamRight, CamUp, CamForward;
        public float TanHalfFov;     // 縦の画角の半分の tan
        public float Aspect;         // 書き出しの横 / 縦
        public Vector3 Center;       // 全員の体の範囲の中心
        public float Radius;         // 体の範囲の水平の半径(m)
        public float MinY, MaxY;     // 体の範囲の高さ(ワールドの y)
        // 動画:時刻 Time(秒)で粒を動かす。動きは Period(秒。動画の長さ)でちょうど整数回まわる(ループのつなぎ目が見えない)
        public bool Animate;
        public float Time, Period;
    }

    /// <summary>
    /// 粒の層 1 つ分。設定(FxLayer)と枠(FxFrame)から粒を並べ、カメラから見て奥から順の 1 枚のメッシュにして撮影用シーンに置く。
    /// 粒 i の乱数は種と i だけで決まるので、同じ設定・同じカメラなら同じ絵になり、量を増やしても既存の粒は動かない
    /// </summary>
    public sealed class ParticleField : IDisposable
    {
        const string ShaderName = "Hidden/SNAPPhotoStudio/Particle";
        const float NearLimit = 0.25f;   // カメラにこれより近くには置かない(m)

        GameObject _go;
        MeshRenderer _renderer;
        Mesh _mesh;
        Material _mat;

        readonly List<Vector3> _verts = new List<Vector3>();
        readonly List<Vector2> _uvs = new List<Vector2>();
        readonly List<Vector4> _data = new List<Vector4>();
        readonly List<Color> _colors = new List<Color>();
        readonly List<int> _indices = new List<int>();
        Particle[] _particles = Array.Empty<Particle>();
        float[] _keys = Array.Empty<float>();
        int[] _order = Array.Empty<int>();

        struct Particle { public Vector3 Pos; public float Size, Rot, Aspect; public Color Color; }

        /// <summary>直近に置いた粒の数(テスト用)</summary>
        public int Count { get; private set; }

        /// <summary>粒メッシュの Renderer(環境光プローブ撮影時に一時非表示にする用)</summary>
        public Renderer Renderer => _renderer;

        /// <summary>直近に置いた粒の中心(テスト用。並べ替える前の順)</summary>
        public Vector3[] LastPositions { get; private set; } = Array.Empty<Vector3>();

        /// <summary>シェーダーが使えるか</summary>
        public static bool Available
        {
            get { var s = Shader.Find(ShaderName); return s != null && s.isSupported; }
        }

        /// <summary>
        /// 粒を並べ直して描けるようにする。show が false(オフ・透過で残さない)なら隠す。
        /// lightTint はふつうの粒を染めるライトの色(ガンマ)、keepAlpha は光る粒の明るさをアルファに入れるか
        /// </summary>
        public void Update(Scene scene, FxLayer layer, in FxFrame frame, Color lightTint, bool keepAlpha, bool show)
        {
            if (!show || layer == null || !layer.Active || !scene.IsValid())
            {
                if (_renderer != null) _renderer.enabled = false;
                Count = 0;
                return;
            }
            if (!Ensure(scene)) return;

            var kind = FxKinds.Of(layer.Kind);
            int count = FxKinds.CountOf(layer);
            _cell = kind.Cell;
            Build(layer, kind, frame, count);
            Sort(frame.CamPos, count);
            Upload(count);

            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            _mat.mainTexture = FxTextures.Atlas;
            _mat.SetVector("_Grid", new Vector4(FxTextures.AtlasColumns, FxTextures.AtlasRows, 0f, 0f));
            _mat.SetFloat("_Glow", layer.Glow);
            _mat.SetFloat("_Additive", kind.Glow ? 1f : 0f);
            _mat.SetFloat("_KeepAlpha", keepAlpha ? 1f : 0f);
            _mat.SetFloat("_Lit", kind.Lit);
            _mat.SetColor("_LightTint", linear ? lightTint.linear : lightTint);
            _renderer.enabled = count > 0;
            Count = count;
        }

        /// <summary>層の粒を並べる(位置・大きさ・向き・色)</summary>
        void Build(FxLayer layer, FxKind kind, in FxFrame f, int count)
        {
            if (_particles.Length < count) { _particles = new Particle[count]; _keys = new float[count]; _order = new int[count]; }
            if (LastPositions.Length != count) LastPositions = new Vector3[count];
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;

            // 被写体の中心までの奥行き(カメラの向きに沿って)
            float zc = Mathf.Max(NearLimit + 0.1f, Vector3.Dot(f.Center - f.CamPos, f.CamForward));
            float r0 = Mathf.Max(0.15f, f.Radius);
            var flatFwd = Vector3.ProjectOnPlane(f.CamForward, Vector3.up);
            if (flatFwd.sqrMagnitude < 1e-6f) flatFwd = Vector3.ProjectOnPlane(f.CamUp, Vector3.up);
            flatFwd.Normalize();
            var flatRight = Vector3.Cross(Vector3.up, flatFwd);
            float spread = layer.Spread;
            var offset = layer.Offset;
            bool hasOffset = offset.sqrMagnitude > 1e-8f;
            Vector3 worldOffset = hasOffset
                ? f.CamRight * offset.x + Vector3.up * offset.y + f.CamForward * offset.z
                : Vector3.zero;
            float layerOpacity = Mathf.Clamp01(layer.Opacity);

            for (int i = 0; i < count; i++)
            {
                var rng = new Rng(layer.Seed, layer.Kind, i);
                int region = layer.Region;
                if (region == FxRegion.All)
                {
                    float pick = rng.Next();
                    region = pick < 0.35f ? FxRegion.Front : pick < 0.7f ? FxRegion.Around : FxRegion.Back;
                }
                else rng.Next(); // 範囲を変えても、ほかの乱数の並びは変えない

                float a = rng.Next(), b = rng.Next(), c = rng.Next();
                // 動画:降る・昇る(範囲の上下を回る)・左右にゆれる。動きの乱数は並べ方の乱数と別にする(時刻なしの並びを変えない)
                float fade = 1f, spin = 0f, twinkle = 1f, flip = 1f;
                if (f.Animate)
                {
                    var m = new Rng(layer.Seed, layer.Kind + 1000, i);
                    float m1 = m.Next(), m2 = m.Next(), m3 = m.Next(), m4 = m.Next();
                    float period = Mathf.Max(0.1f, f.Period);
                    float phase = f.Time / period;
                    if (Mathf.Abs(kind.Fall) > 1e-5f)
                    {
                        // 1 本の動画で何周するか(整数。粒ごとに少し速さを変える)
                        int cycles = Mathf.Max(1, Mathf.RoundToInt(Mathf.Abs(kind.Fall) * period * Mathf.Lerp(0.75f, 1.25f, m1)));
                        c = Mathf.Repeat(c - Mathf.Sign(kind.Fall) * cycles * phase, 1f);
                        // 範囲の上下の端では小さくして消す(折り返しで粒が飛ばないように)
                        fade = Mathf.SmoothStep(0f, 1f, c / 0.08f) * Mathf.SmoothStep(0f, 1f, (1f - c) / 0.08f);
                    }
                    if (kind.Wobble > 0f)
                    {
                        int wc = Mathf.Max(1, Mathf.RoundToInt(period * Mathf.Lerp(0.25f, 0.6f, m2)));
                        float w = Mathf.Sin((wc * phase + m3) * Mathf.PI * 2f) * kind.Wobble;
                        if (region == FxRegion.Front || region == FxRegion.Back) b += w; else a += w;
                    }
                    if (kind.Spin)
                    {
                        int sc = Mathf.Max(1, Mathf.RoundToInt(period * Mathf.Lerp(0.2f, 0.7f, m4)));
                        spin = (m4 < 0.5f ? -1f : 1f) * sc * phase * Mathf.PI * 2f;
                        flip = Mathf.Abs(Mathf.Cos((sc * phase + m1) * Mathf.PI * 2f)); // 3D で裏返る(縦横比が変わる)
                    }
                    if (kind.Twinkle > 0f)
                    {
                        int tc = Mathf.Max(1, Mathf.RoundToInt(period * Mathf.Lerp(0.5f, 1.5f, m3)));
                        float s = 0.5f + 0.5f * Mathf.Sin((tc * phase + m2) * Mathf.PI * 2f);
                        twinkle = 1f - kind.Twinkle * (1f - s * s);
                    }
                }
                Vector3 pos;
                float sizeScale = 1f;
                switch (region)
                {
                    case FxRegion.Front:
                    {
                        // カメラの手前 25 cm 〜 被写体の少し手前。奥寄りに多く置く
                        float zNear = Mathf.Max(NearLimit, zc * 0.22f);
                        float zFar = Mathf.Max(zNear + 0.05f, zc - r0 * 0.7f);
                        float z = Mathf.Lerp(zNear, zFar, Mathf.Sqrt(a));
                        pos = InFrustum(f, z, b, c, Mathf.Min(spread, 2f) * 1.05f);
                        sizeScale = Mathf.Clamp(z / zc, 0.35f, 1f);
                        break;
                    }
                    case FxRegion.Back:
                    {
                        float z0 = zc + r0 * 0.7f;
                        float z = z0 + (0.1f + (1.4f + 2f * spread) * a);
                        pos = InFrustum(f, z, b, c, 1.1f);
                        break;
                    }
                    default:
                    {
                        // 被写体を囲む筒
                        float ang = a * Mathf.PI * 2f;
                        float rad = r0 * 0.6f + (0.15f + 0.75f * spread) * Mathf.Sqrt(b);
                        float y = Mathf.Lerp(f.MinY - 0.05f, f.MaxY + 0.25f * spread, c);
                        var center = new Vector3(f.Center.x, 0f, f.Center.z);
                        pos = center + (flatRight * Mathf.Sin(ang) + flatFwd * Mathf.Cos(ang)) * rad + Vector3.up * y;
                        break;
                    }
                }

                if (hasOffset)
                {
                    pos += worldOffset;
                    // カメラの真後ろ・近すぎへ回り込まないように最小奥行きだけ守る
                    float zNow = Vector3.Dot(pos - f.CamPos, f.CamForward);
                    if (zNow < NearLimit) pos += f.CamForward * (NearLimit - zNow);
                }

                // 大きさは小さめが多くなるように(2 つの乱数の積を混ぜる)
                float s1 = rng.Next(), s2 = rng.Next();
                float size = kind.BaseSize * layer.Size * Mathf.Lerp(kind.SizeMin, kind.SizeMax, (s1 * s2 + s2) * 0.5f) * sizeScale * fade * twinkle;
                float rot = rng.Next() * Mathf.PI * 2f + spin;
                float tilt = rng.Next(); // 傾かない種類でも乱数の並びをそろえる
                float aspect = kind.Tilt ? Mathf.Lerp(0.35f, 1f, tilt) * Mathf.Lerp(0.25f, 1f, flip) : 1f;
                float hue = (rng.Next() - 0.5f) * 0.16f * layer.Variety;
                float val = (rng.Next() - 0.5f) * 0.4f * layer.Variety;
                float opacity = (kind.Glow ? 1f : Mathf.Lerp(kind.Opacity.x, kind.Opacity.y, rng.Next())) * layerOpacity;

                var col = kind.Palette ? (i % 6 == 0 ? layer.Color : FxKinds.ConfettiColors[i % 6]) : layer.Color;
                col = Vary(col, hue, val);
                if (linear) col = col.linear;
                col.a = opacity;

                _particles[i] = new Particle { Pos = pos, Size = size, Rot = rot, Aspect = aspect, Color = col };
                LastPositions[i] = pos;
            }
        }

        /// <summary>カメラから z(m)の奥行きで、画角の中の (u, v)(0〜1)× coverage の位置</summary>
        static Vector3 InFrustum(in FxFrame f, float z, float u, float v, float coverage)
        {
            float halfH = z * f.TanHalfFov, halfW = halfH * f.Aspect;
            float x = (u * 2f - 1f) * halfW * coverage;
            float y = (v * 2f - 1f) * halfH * coverage;
            return f.CamPos + f.CamForward * z + f.CamRight * x + f.CamUp * y;
        }

        static Color Vary(Color c, float hue, float val)
        {
            Color.RGBToHSV(c, out float h, out float s, out float v);
            var o = Color.HSVToRGB(Mathf.Repeat(h + hue, 1f), s, Mathf.Clamp01(v + val), true);
            o.a = c.a;
            return o;
        }

        /// <summary>カメラから遠い順に並べる(奥から描くと、重なりが正しくなる)</summary>
        void Sort(Vector3 camPos, int count)
        {
            for (int i = 0; i < count; i++)
            {
                _order[i] = i;
                _keys[i] = -(_particles[i].Pos - camPos).sqrMagnitude;
            }
            Array.Sort(_keys, _order, 0, count);
        }

        void Upload(int count)
        {
            _verts.Clear(); _uvs.Clear(); _data.Clear(); _colors.Clear(); _indices.Clear();
            for (int k = 0; k < count; k++)
            {
                var p = _particles[_order[k]];
                var d = new Vector4(p.Size, p.Rot, p.Aspect, _cell);
                int baseIndex = _verts.Count;
                for (int corner = 0; corner < 4; corner++)
                {
                    _verts.Add(p.Pos);
                    _uvs.Add(new Vector2(corner == 0 || corner == 3 ? -1f : 1f, corner < 2 ? -1f : 1f));
                    _data.Add(d);
                    _colors.Add(p.Color);
                }
                _indices.Add(baseIndex); _indices.Add(baseIndex + 2); _indices.Add(baseIndex + 1);
                _indices.Add(baseIndex); _indices.Add(baseIndex + 3); _indices.Add(baseIndex + 2);
            }
            _mesh.Clear();
            _mesh.indexFormat = _verts.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            _mesh.SetVertices(_verts);
            _mesh.SetUVs(0, _uvs);
            _mesh.SetUVs(1, _data);
            _mesh.SetColors(_colors);
            _mesh.SetTriangles(_indices, 0, false);
            // 板は頂点シェーダーで広げるので、範囲は大きくとって画面の外と判定されないようにする
            _mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 100000f);
        }

        int _cell;   // 今の層の粒の形(アトラスのマス)

        bool Ensure(Scene scene)
        {
            if (_go != null && _go.scene == scene && _mat != null && _mesh != null) return true;
            Dispose();
            var shader = Shader.Find(ShaderName);
            if (shader == null || !shader.isSupported) return false;
            _go = EditorUtility.CreateGameObjectWithHideFlags("PhotoStudio_Fx", HideFlags.HideAndDontSave);
            SceneManager.MoveGameObjectToScene(_go, scene);
            _mesh = new Mesh { name = "PhotoStudio_FxMesh", hideFlags = HideFlags.HideAndDontSave };
            _mesh.MarkDynamic();
            _go.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _renderer = _go.AddComponent<MeshRenderer>();
            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.lightProbeUsage = LightProbeUsage.Off;
            _renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            _mat = new Material(shader) { name = "PhotoStudio_FxMaterial", hideFlags = HideFlags.HideAndDontSave };
            _renderer.sharedMaterial = _mat;
            return true;
        }

        public void Dispose()
        {
            if (_go != null) Object.DestroyImmediate(_go);
            if (_mesh != null) Object.DestroyImmediate(_mesh);
            if (_mat != null) Object.DestroyImmediate(_mat);
            _go = null; _mesh = null; _mat = null; _renderer = null;
            Count = 0;
        }

        /// <summary>種・種類・番号だけで決まる乱数(xorshift)</summary>
        struct Rng
        {
            uint _s;
            public Rng(int seed, int kind, int index)
            {
                uint h = (uint)seed * 0x9E3779B1u ^ (uint)(kind + 1) * 0x85EBCA77u ^ (uint)(index + 1) * 0xC2B2AE3Du;
                h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15;
                _s = h == 0 ? 0x6D2B79F5u : h;
            }
            public float Next()
            {
                _s ^= _s << 13; _s ^= _s >> 17; _s ^= _s << 5;
                return (_s & 0xFFFFFF) / 16777216f;
            }
        }
    }
}
