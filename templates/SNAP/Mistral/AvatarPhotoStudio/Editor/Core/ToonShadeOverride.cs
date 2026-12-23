using System.Collections.Generic;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 体の陰(トゥーンシェーダーの影色・境目)を、撮影用の複製にだけ濃く・くっきりさせる。
    ///
    /// - マテリアルそのもの(アセット)は変えない。複製のレンダラーに MaterialPropertyBlock で値を上書きするだけなので、
    ///   元のアバター・マテリアルには何も残らない(複製を消せば消える)
    /// - 値は、そのマテリアルにもともと入っている影色・境目から計算する(色味はそのままで暗くする)
    /// - 対応:lilToon(_ShadowColor・_ShadowBorder を持つもの)と UTS(_1st_ShadeColor を持つもの)。
    ///   影をオフにしているマテリアル(顔など)は、作者の意図としてそのままにする
    /// - ロックした Poiyomi など、値がシェーダーに焼き込まれているものには効かない
    /// </summary>
    public sealed class ToonShadeOverride
    {
        // 陰の色を濃くするときの、いちばん暗くしたときの明るさ(元の色に掛ける)
        const float MinShadeBrightness = 0.25f;
        const float SharpLilBlur = 0.01f;       // lilToon の境目のぼけを、いちばんくっきりにしたときの値
        const float SharpUtsFeather = 0.0001f;  // UTS の境目のぼけを、いちばんくっきりにしたときの値

        readonly MaterialPropertyBlock _block = new MaterialPropertyBlock();
        readonly List<Material> _materials = new List<Material>();
        bool _applied;
        readonly List<AvatarClone> _appliedClones = new List<AvatarClone>();
        readonly List<AvatarClone> _one = new List<AvatarClone>(1);
        ulong _lastKey;
        bool _hasKey;

        static readonly int IdShadowColor = Shader.PropertyToID("_ShadowColor");
        static readonly int IdShadow2ndColor = Shader.PropertyToID("_Shadow2ndColor");
        static readonly int IdShadow3rdColor = Shader.PropertyToID("_Shadow3rdColor");
        static readonly int IdShadowBorder = Shader.PropertyToID("_ShadowBorder");
        static readonly int IdShadowBlur = Shader.PropertyToID("_ShadowBlur");
        static readonly int IdShadow2ndBlur = Shader.PropertyToID("_Shadow2ndBlur");
        static readonly int IdShadowStrength = Shader.PropertyToID("_ShadowStrength");
        static readonly int IdShadowMainStrength = Shader.PropertyToID("_ShadowMainStrength");
        static readonly int IdShadowReceive = Shader.PropertyToID("_ShadowReceive");
        static readonly int IdLightMinLimit = Shader.PropertyToID("_LightMinLimit");
        static readonly int IdUseShadow = Shader.PropertyToID("_UseShadow");
        static readonly int IdUts1stShade = Shader.PropertyToID("_1st_ShadeColor");
        static readonly int IdUts2ndShade = Shader.PropertyToID("_2nd_ShadeColor");
        static readonly int IdUtsBaseStep = Shader.PropertyToID("_BaseColor_Step");
        static readonly int IdUtsSysShadow = Shader.PropertyToID("_Tweak_SystemShadowsLevel");
        static readonly int IdUtsBaseFeather = Shader.PropertyToID("_BaseShade_Feather");
        static readonly int IdUts1st2ndFeather = Shader.PropertyToID("_1st2nd_Shades_Feather");

        /// <summary>キャッシュを忘れる(アセットのマテリアルが変わったとき用)</summary>
        public void Invalidate() => _hasKey = false;

        /// <summary>直近に当てたときの、対応しているマテリアルの数(UI の表示用)</summary>
        public int Supported { get; private set; }
        /// <summary>直近に調べた、複製のマテリアルの数(UI の表示用)</summary>
        public int Total { get; private set; }

        public static bool Active(StudioSettings s) => s != null && (s.ToonShadeDarken > 1e-3f || s.ToonShadeSharp > 1e-3f);

        /// <summary>描画の前に呼ぶ。設定が 0 なら、前に当てた上書きを外す</summary>
        public void Apply(AvatarClone clone, StudioSettings s)
        {
            _one.Clear();
            if (clone != null) _one.Add(clone);
            Apply(_one, s);
        }

        /// <summary>複数人:clones 全員の複製に当てる</summary>
        public void Apply(IReadOnlyList<AvatarClone> clones, StudioSettings s)
        {
            bool any = false;
            foreach (var c in clones) if (c != null && c.IsValid) { any = true; break; }
            if (!any) { _applied = false; _appliedClones.Clear(); _hasKey = false; return; }
            bool active = Active(s);
            ulong key = StateKey(clones, active, s.ToonShadeDarken, s.ToonShadeSharp);
            if (_hasKey && key == _lastKey) return;

            if (!active && !_applied)
            {
                Count(clones);
                _lastKey = key;
                _hasKey = true;
                return;
            }

            int supported = 0, total = 0;
            foreach (var clone in clones)
            {
                if (clone == null || !clone.IsValid) continue;
                foreach (var r in clone.Root.GetComponentsInChildren<Renderer>(true))
                {
                    if (!(r is SkinnedMeshRenderer) && !(r is MeshRenderer)) continue;
                    r.GetSharedMaterials(_materials);
                    for (int i = 0; i < _materials.Count; i++)
                    {
                        var m = _materials[i];
                        if (m == null) continue;
                        total++;
                        _block.Clear();
                        bool ok = active && Fill(m, s, _block);
                        if (Kind(m) != ShaderKind.None && IsShadowOn(m)) supported++;
                        // 上書きしないマテリアルにも空のブロックを入れて、前に当てた値を消す
                        r.SetPropertyBlock(_block, i);
                    }
                }
            }
            Supported = supported;
            Total = total;
            _applied = active;
            _appliedClones.Clear();
            _appliedClones.AddRange(clones);
            _lastKey = key;
            _hasKey = true;
        }

        static ulong StateKey(IReadOnlyList<AvatarClone> clones, bool active, float darken, float sharp)
        {
            unchecked
            {
                ulong h = 1469598103934665603UL;
                void Mix(int v) { h ^= (uint)v; h *= 1099511628211UL; }
                Mix(active ? 1 : 0);
                Mix(Mathf.RoundToInt(darken * 10000f));
                Mix(Mathf.RoundToInt(sharp * 10000f));
                Mix(clones.Count);
                for (int i = 0; i < clones.Count; i++)
                {
                    var c = clones[i];
                    if (c == null || !c.IsValid) { Mix(-1); continue; }
                    Mix(c.Root.GetInstanceID());
                    Mix(c.Revision);
                }
                return h;
            }
        }

        void Count(IReadOnlyList<AvatarClone> clones)
        {
            int supported = 0, total = 0;
            foreach (var clone in clones)
            {
                if (clone == null || !clone.IsValid) continue;
                foreach (var r in clone.Root.GetComponentsInChildren<Renderer>(true))
                {
                    if (!(r is SkinnedMeshRenderer) && !(r is MeshRenderer)) continue;
                    r.GetSharedMaterials(_materials);
                    foreach (var m in _materials)
                    {
                        if (m == null) continue;
                        total++;
                        if (Kind(m) != ShaderKind.None && IsShadowOn(m)) supported++;
                    }
                }
            }
            Supported = supported;
            Total = total;
        }

        enum ShaderKind { None, LilToon, Uts }

        static ShaderKind Kind(Material m)
        {
            if (m.HasProperty(IdShadowColor) && m.HasProperty(IdShadowBorder) && m.HasProperty(IdShadowBlur)) return ShaderKind.LilToon;
            if (m.HasProperty(IdUts1stShade) && m.HasProperty(IdUtsBaseStep)) return ShaderKind.Uts;
            return ShaderKind.None;
        }

        /// <summary>そのマテリアルで影(陰)を使っているか。lilToon は「影」の設定、UTS はいつも使う</summary>
        static bool IsShadowOn(Material m)
        {
            if (m.HasProperty(IdUseShadow)) return m.GetFloat(IdUseShadow) > 0.5f;
            return true;
        }

        /// <summary>m の陰を設定に合わせた値を block に入れる。対応していなければ false</summary>
        static bool Fill(Material m, StudioSettings s, MaterialPropertyBlock block)
        {
            var kind = Kind(m);
            if (kind == ShaderKind.None || !IsShadowOn(m)) return false;
            float d = s.ToonShadeDarken, k = s.ToonShadeSharp;
            float dark = Mathf.Lerp(1f, MinShadeBrightness, d);

            if (kind == ShaderKind.LilToon)
            {
                Darken(m, block, IdShadowColor, dark);
                Darken(m, block, IdShadow2ndColor, dark);
                Darken(m, block, IdShadow3rdColor, dark);
                LerpFloat(m, block, IdShadowStrength, 1f, d);       // 影色をそのまま使う
                LerpFloat(m, block, IdShadowMainStrength, 0f, d);   // 影に元の色を混ぜない(混ぜると明るく濁る)
                LerpFloat(m, block, IdShadowReceive, 1f, d);        // ライトの落とす影(腕が体に落とす影など)を受ける
                LerpFloat(m, block, IdLightMinLimit, 0f, d);        // 暗い所の明るさの下限を下げる
                LerpFloat(m, block, IdShadowBlur, SharpLilBlur, k);
                LerpFloat(m, block, IdShadow2ndBlur, SharpLilBlur, k);
            }
            else
            {
                Darken(m, block, IdUts1stShade, dark);
                Darken(m, block, IdUts2ndShade, dark);
                LerpFloat(m, block, IdUtsSysShadow, -0.5f, d * 0.5f); // ライトの落とす影を少し濃く
                LerpFloat(m, block, IdUtsBaseFeather, SharpUtsFeather, k);
                LerpFloat(m, block, IdUts1st2ndFeather, SharpUtsFeather, k);
            }
            return true;
        }

        static void Darken(Material m, MaterialPropertyBlock block, int id, float amount)
        {
            if (!m.HasProperty(id)) return;
            var c = m.GetColor(id);
            block.SetColor(id, new Color(c.r * amount, c.g * amount, c.b * amount, c.a));
        }

        static void LerpFloat(Material m, MaterialPropertyBlock block, int id, float to, float t)
        {
            if (!m.HasProperty(id) || t <= 0f) return;
            block.SetFloat(id, Mathf.Lerp(m.GetFloat(id), to, t));
        }
    }
}
