using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>揺れものの 1 本分の設定(PhysBone 1 つ分)。PhysBoneReader が読む。テストでは直接作ってもよい</summary>
    public sealed class SwayChainDef
    {
        public string Name = "";
        public Transform Root;
        public readonly List<Transform> Ignore = new List<Transform>();
        /// <summary>末端の骨の先に足す点(骨から見た位置)。0 なら末端の骨は回さない(VRChat と同じ)</summary>
        public Vector3 Endpoint;
        /// <summary>Dynamic Bone の末端の延長(末端の骨の手前の骨の長さに対する比)。0 なら延ばさない</summary>
        public float EndLength;
        /// <summary>子が複数ある骨の扱い:0 = 根元は回さない(Ignore), 1 = 最初の子(First), 2 = 平均(Average)</summary>
        public int MultiChild;
        /// <summary>Advanced(Gravity Falloff を使う)</summary>
        public bool Advanced;
        /// <summary>PhysBone 1.1(Gravity が「真下を向く割合」になる版)</summary>
        public bool Version11;
        public float Pull = 0.2f, Stiffness = 0.2f, Gravity, GravityFalloff, Radius;
        public AnimationCurve PullCurve, StiffnessCurve, GravityCurve, FalloffCurve, RadiusCurve, MaxAngleCurve;
        /// <summary>角度の制限:0 = なし, 1 = 角度, 2 = ヒンジ, 3 = 極(ヒンジ・極は角度の制限として近似する)</summary>
        public int LimitType;
        public float MaxAngle = 45f;
        /// <summary>半径の倍率(PhysBone の Transform の拡大率)</summary>
        public float Scale = 1f;
        public readonly List<SwayCollider> Colliders = new List<SwayCollider>();
        /// <summary>部位。null なら名前から推定する</summary>
        public SwayGroup? Group;
    }

    /// <summary>コライダー 1 つ(PhysBone の Collider)。位置・向き・大きさは Transform から見た値</summary>
    public sealed class SwayCollider
    {
        public Transform Transform;
        /// <summary>0 = 球, 1 = カプセル, 2 = 平面</summary>
        public int Shape;
        public bool Inside;
        public float Radius = 0.05f, Height;
        public Vector3 Position;
        public Quaternion Rotation = Quaternion.identity;
        /// <summary>カプセルの軸(Transform から見た向き)。PhysBone は Y</summary>
        public Vector3 Axis = Vector3.up;
    }

    /// <summary>
    /// アバター(撮影用の複製)の VRChat PhysBone・コライダーの設定を読む。
    /// VRChat SDK には依存しない:部品の型の名前(VRCPhysBone / VRCPhysBoneCollider)で探し、SerializedObject で項目を名前で読む。
    /// SDK の版で項目が無ければ既定値を使う。Dynamic Bone(DynamicBone / DynamicBoneCollider)も同じように読む
    /// </summary>
    public static class PhysBoneReader
    {
        /// <summary>root の下の揺れもの。読めなかった部品の数は unreadable に入る</summary>
        public static List<SwayChainDef> Read(GameObject root, out int unreadable)
        {
            unreadable = 0;
            var list = new List<SwayChainDef>();
            if (root == null) return list;
            var colliders = new Dictionary<Object, SwayCollider>();
            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null || !mb.gameObject.activeInHierarchy) continue;
                string type = mb.GetType().Name;
                try
                {
                    SwayChainDef def = null;
                    if (type == "VRCPhysBone") def = ReadPhysBone(mb, colliders);
                    else if (type == "DynamicBone") def = ReadDynamicBone(mb, colliders, list);
                    if (def != null && def.Root != null) list.Add(def);
                }
                catch (Exception)
                {
                    unreadable++;
                }
            }
            return list;
        }

        /// <summary>揺れものの部品があるか(型の名前だけで調べる。軽い)</summary>
        public static bool HasAny(GameObject root)
        {
            if (root == null) return false;
            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                string type = mb.GetType().Name;
                if (type == "VRCPhysBone" || type == "DynamicBone") return true;
            }
            return false;
        }

        // ---- VRChat PhysBone ----------------------------------------------------

        static SwayChainDef ReadPhysBone(MonoBehaviour mb, Dictionary<Object, SwayCollider> cache)
        {
            using (var so = new SerializedObject(mb))
            {
                var def = new SwayChainDef
                {
                    Name = mb.gameObject.name,
                    Root = Ref<Transform>(so, "rootTransform") ?? mb.transform,
                    Endpoint = Vec(so, "endpointPosition", Vector3.zero),
                    MultiChild = Int(so, "multiChildType", 0),
                    Advanced = Int(so, "integrationType", 0) == 1,
                    Version11 = Int(so, "version", 0) >= 1,
                    Pull = Float(so, "pull", 0.2f),
                    Stiffness = Float(so, "stiffness", 0.2f),
                    Gravity = Float(so, "gravity", 0f),
                    GravityFalloff = Float(so, "gravityFalloff", 0f),
                    Radius = Float(so, "radius", 0f),
                    PullCurve = Curve(so, "pullCurve"),
                    StiffnessCurve = Curve(so, "stiffnessCurve"),
                    GravityCurve = Curve(so, "gravityCurve"),
                    FalloffCurve = Curve(so, "gravityFalloffCurve"),
                    RadiusCurve = Curve(so, "radiusCurve"),
                    LimitType = Int(so, "limitType", 0),
                    MaxAngle = Float(so, "maxAngleX", 45f),
                    MaxAngleCurve = Curve(so, "maxAngleXCurve"),
                    Scale = MaxAbs(mb.transform.lossyScale),
                };
                if (def.LimitType == 3) def.MaxAngle = Mathf.Max(def.MaxAngle, Float(so, "maxAngleZ", def.MaxAngle));
                var ignore = so.FindProperty("ignoreTransforms");
                if (ignore != null && ignore.isArray)
                    for (int i = 0; i < ignore.arraySize; i++)
                        if (ignore.GetArrayElementAtIndex(i).objectReferenceValue is Transform t && t != null) def.Ignore.Add(t);
                var cols = so.FindProperty("colliders");
                if (cols != null && cols.isArray)
                    for (int i = 0; i < cols.arraySize; i++)
                    {
                        var c = cols.GetArrayElementAtIndex(i).objectReferenceValue as MonoBehaviour;
                        var sc = c != null ? PhysBoneCollider(c, cache) : null;
                        if (sc != null) def.Colliders.Add(sc);
                    }
                return def;
            }
        }

        static SwayCollider PhysBoneCollider(MonoBehaviour c, Dictionary<Object, SwayCollider> cache)
        {
            if (cache.TryGetValue(c, out var hit)) return hit;
            SwayCollider sc = null;
            if (c.GetType().Name == "VRCPhysBoneCollider")
            {
                using (var so = new SerializedObject(c))
                {
                    var t = Ref<Transform>(so, "rootTransform") ?? c.transform;
                    sc = new SwayCollider
                    {
                        Transform = t,
                        Shape = Int(so, "shapeType", 0),
                        Inside = Bool(so, "insideBounds", false),
                        Radius = Float(so, "radius", 0.05f),
                        Height = Float(so, "height", 0f),
                        Position = Vec(so, "position", Vector3.zero),
                        Rotation = Quat(so, "rotation"),
                    };
                }
            }
            cache[c] = sc;
            return sc;
        }

        // ---- Dynamic Bone -------------------------------------------------------

        static SwayChainDef ReadDynamicBone(MonoBehaviour mb, Dictionary<Object, SwayCollider> cache, List<SwayChainDef> list)
        {
            using (var so = new SerializedObject(mb))
            {
                // Dynamic Bone の重力は 1 コマあたりの移動量(m)。PhysBone の Gravity に近い値へ直す
                var g = Vec(so, "m_Gravity", Vector3.zero) + Vec(so, "m_Force", Vector3.zero);
                float endLength = Float(so, "m_EndLength", 0f);
                var def = new SwayChainDef
                {
                    Name = mb.gameObject.name,
                    Root = Ref<Transform>(so, "m_Root"),
                    Pull = Float(so, "m_Elasticity", 0.1f),
                    Stiffness = Float(so, "m_Stiffness", 0.1f),
                    Gravity = Mathf.Clamp(-g.y * 10f, -1f, 1f),
                    Radius = Float(so, "m_Radius", 0f),
                    Endpoint = Vec(so, "m_EndOffset", Vector3.zero),
                    MultiChild = 2,
                    Scale = MaxAbs(mb.transform.lossyScale),
                };
                // m_EndLength(末端の骨の長さに対する比)は、末端の骨の向きが分からないと点にできない。末端の 1 つ手前の向きで延ばす(SwayRig)
                def.EndLength = def.Endpoint == Vector3.zero ? Mathf.Max(0f, endLength) : 0f;
                var ex = so.FindProperty("m_Exclusions");
                if (ex != null && ex.isArray)
                    for (int i = 0; i < ex.arraySize; i++)
                        if (ex.GetArrayElementAtIndex(i).objectReferenceValue is Transform t && t != null) def.Ignore.Add(t);
                var cols = so.FindProperty("m_Colliders");
                if (cols != null && cols.isArray)
                    for (int i = 0; i < cols.arraySize; i++)
                    {
                        var c = cols.GetArrayElementAtIndex(i).objectReferenceValue as MonoBehaviour;
                        var sc = c != null ? DynamicBoneCollider(c, cache) : null;
                        if (sc != null) def.Colliders.Add(sc);
                    }
                // 新しい版は根元を複数持てる(m_Roots)。2 本目からは同じ設定で別の 1 本にする
                var roots = so.FindProperty("m_Roots");
                if (roots != null && roots.isArray)
                    for (int i = 0; i < roots.arraySize; i++)
                    {
                        if (!(roots.GetArrayElementAtIndex(i).objectReferenceValue is Transform r) || r == null || r == def.Root) continue;
                        if (def.Root == null) { def.Root = r; continue; }
                        var more = Copy(def);
                        more.Root = r;
                        list.Add(more);
                    }
                return def;
            }
        }

        static SwayChainDef Copy(SwayChainDef d)
        {
            var c = new SwayChainDef
            {
                Name = d.Name, Root = d.Root, Endpoint = d.Endpoint, EndLength = d.EndLength, MultiChild = d.MultiChild, Advanced = d.Advanced, Version11 = d.Version11,
                Pull = d.Pull, Stiffness = d.Stiffness, Gravity = d.Gravity, GravityFalloff = d.GravityFalloff, Radius = d.Radius,
                LimitType = d.LimitType, MaxAngle = d.MaxAngle, Scale = d.Scale, Group = d.Group,
            };
            c.Ignore.AddRange(d.Ignore);
            c.Colliders.AddRange(d.Colliders);
            return c;
        }

        static SwayCollider DynamicBoneCollider(MonoBehaviour c, Dictionary<Object, SwayCollider> cache)
        {
            if (cache.TryGetValue(c, out var hit)) return hit;
            SwayCollider sc = null;
            string type = c.GetType().Name;
            if (type == "DynamicBoneCollider" || type == "DynamicBonePlaneCollider")
            {
                using (var so = new SerializedObject(c))
                {
                    int dir = Int(so, "m_Direction", 1);
                    var axis = dir == 0 ? Vector3.right : dir == 2 ? Vector3.forward : Vector3.up;
                    sc = new SwayCollider
                    {
                        Transform = c.transform,
                        Shape = type == "DynamicBonePlaneCollider" ? 2 : Float(so, "m_Height", 0f) > 0f ? 1 : 0,
                        Inside = Int(so, "m_Bound", 0) == 1,
                        Radius = Float(so, "m_Radius", 0.05f),
                        Height = Float(so, "m_Height", 0f),
                        Position = Vec(so, "m_Center", Vector3.zero),
                        Axis = axis,
                    };
                    if (sc.Shape == 2) sc.Rotation = Quaternion.FromToRotation(Vector3.up, axis);
                }
            }
            cache[c] = sc;
            return sc;
        }

        // ---- 項目を名前で読む(無ければ既定値) -----------------------------------

        static float Float(SerializedObject so, string name, float def)
        {
            var p = so.FindProperty(name);
            if (p == null) return def;
            switch (p.propertyType)
            {
                case SerializedPropertyType.Float: return p.floatValue;
                case SerializedPropertyType.Integer: return p.intValue;
                default: return def;
            }
        }

        static int Int(SerializedObject so, string name, int def)
        {
            var p = so.FindProperty(name);
            if (p == null) return def;
            switch (p.propertyType)
            {
                case SerializedPropertyType.Enum:
                case SerializedPropertyType.Integer: return p.intValue;
                case SerializedPropertyType.Boolean: return p.boolValue ? 1 : 0;
                default: return def;
            }
        }

        static bool Bool(SerializedObject so, string name, bool def)
        {
            var p = so.FindProperty(name);
            if (p == null) return def;
            switch (p.propertyType)
            {
                case SerializedPropertyType.Boolean: return p.boolValue;
                case SerializedPropertyType.Enum:
                case SerializedPropertyType.Integer: return p.intValue != 0;
                default: return def;
            }
        }

        static Vector3 Vec(SerializedObject so, string name, Vector3 def)
        {
            var p = so.FindProperty(name);
            return p != null && p.propertyType == SerializedPropertyType.Vector3 ? p.vector3Value : def;
        }

        static Quaternion Quat(SerializedObject so, string name)
        {
            var p = so.FindProperty(name);
            if (p == null || p.propertyType != SerializedPropertyType.Quaternion) return Quaternion.identity;
            var q = p.quaternionValue;
            float m = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
            return m < 1e-6f ? Quaternion.identity : q.normalized;
        }

        static AnimationCurve Curve(SerializedObject so, string name)
        {
            var p = so.FindProperty(name);
            if (p == null || p.propertyType != SerializedPropertyType.AnimationCurve) return null;
            var c = p.animationCurveValue;
            return c != null && c.length > 0 ? c : null;
        }

        static T Ref<T>(SerializedObject so, string name) where T : Object
        {
            var p = so.FindProperty(name);
            return p != null && p.propertyType == SerializedPropertyType.ObjectReference ? p.objectReferenceValue as T : null;
        }

        static float MaxAbs(Vector3 v) => Mathf.Max(1e-4f, Mathf.Max(Mathf.Abs(v.x), Mathf.Max(Mathf.Abs(v.y), Mathf.Abs(v.z))));
    }
}
