using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// Modular Avatar の Shape Changer(服の下の体の貫通消し・シェイプキー変更)を、撮影用の複製にだけ反映する。
    ///
    /// MA には依存しない(部品の型名 ModularAvatarShapeChanger と、保存されている設定の名前で読む)。
    ///   - Set    … 対象 SkinnedMeshRenderer のシェイプキーの値を、複製の基準値として設定する
    ///   - Delete … 複製の sharedMesh を一時コピーし、対象シェイプキーで動く頂点を含む三角形を除外する(元のメッシュは無傷)
    /// 生成した一時メッシュは tempMeshes に追加するので、呼び出し側(AvatarClone.Dispose)で必ず DestroyImmediate すること。
    /// </summary>
    public static class ShapeChangers
    {
        const string ShapeChangerType = "ModularAvatarShapeChanger";
        const string AvatarRootPath = "$$$AVATAR_ROOT$$$";
        const float DefaultThreshold = 0.0001f;

        public struct SetOverride
        {
            public SkinnedMeshRenderer Renderer;
            public int ShapeIndex;
            public float Value;
        }

        struct DeleteSpec
        {
            public int ShapeIndex;
            public float Threshold;
        }

        /// <summary>アバター配下に ModularAvatarShapeChanger があるか(同期時の再構築判定用)</summary>
        public static bool HasAny(Transform avatarRoot)
        {
            if (avatarRoot == null) return false;
            foreach (var mb in avatarRoot.GetComponentsInChildren<MonoBehaviour>(true))
                if (IsShapeChanger(mb)) return true;
            return false;
        }

        public static bool IsShapeChanger(MonoBehaviour mb) => mb != null && mb.GetType().Name == ShapeChangerType;

        /// <summary>
        /// avatarRoot(複製)の中の有効な ModularAvatarShapeChanger を適用する。
        /// 適用した件数(Set + Delete)を返す。Delete で生成した一時メッシュは tempMeshes へ追加し、
        /// Set(および Delete のフォールバック)で設定した値は setOverrides へ記録する。
        /// </summary>
        public static int Apply(Transform avatarRoot, List<Mesh> tempMeshes, List<SetOverride> setOverrides = null)
        {
            if (avatarRoot == null) return 0;
            int applied = 0;
            var deletes = new Dictionary<SkinnedMeshRenderer, List<DeleteSpec>>();

            foreach (var mb in avatarRoot.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (!IsShapeChanger(mb)) continue;
                try
                {
                    using (var so = new SerializedObject(mb))
                    {
                        bool inverted = ReadBool(so, "Inverted", false) || ReadBool(so, "m_inverted", false);
                        bool active = mb.gameObject.activeInHierarchy;
                        if (inverted ? active : !active) continue;

                        float compThreshold = ReadFloat(so, "Threshold", ReadFloat(so, "m_threshold", DefaultThreshold));
                        if (compThreshold <= 0f) compThreshold = DefaultThreshold;

                        var shapes = so.FindProperty("m_shapes") ?? so.FindProperty("Shapes");
                        if (shapes == null || !shapes.isArray) continue;

                        for (int i = 0; i < shapes.arraySize; i++)
                        {
                            var elem = shapes.GetArrayElementAtIndex(i);
                            if (elem == null) continue;

                            var smr = ResolveTarget(avatarRoot, elem);
                            if (smr == null || smr.sharedMesh == null) continue;

                            string shapeName = ReadString(elem, "ShapeName") ?? ReadString(elem, "shapeName");
                            if (string.IsNullOrEmpty(shapeName)) continue;

                            int idx = smr.sharedMesh.GetBlendShapeIndex(shapeName);
                            if (idx < 0) continue;

                            if (IsDeleteMode(elem))
                            {
                                float th = ReadFloat(elem, "Threshold", compThreshold);
                                if (th <= 0f) th = compThreshold;
                                if (!deletes.TryGetValue(smr, out var list))
                                {
                                    list = new List<DeleteSpec>();
                                    deletes[smr] = list;
                                }
                                list.Add(new DeleteSpec { ShapeIndex = idx, Threshold = th });
                                applied++;
                            }
                            else
                            {
                                float value = Mathf.Clamp(ReadFloat(elem, "Value", ReadFloat(elem, "value", 100f)), 0f, 100f);
                                smr.SetBlendShapeWeight(idx, value);
                                setOverrides?.Add(new SetOverride { Renderer = smr, ShapeIndex = idx, Value = value });
                                applied++;
                            }
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[SNAP] Shape Changer を読めませんでした({mb.name}): {e.Message}");
                }
            }

            foreach (var kv in deletes)
                ApplyDeletes(kv.Key, kv.Value, tempMeshes, setOverrides);

            return applied;
        }

        static void ApplyDeletes(SkinnedMeshRenderer smr, List<DeleteSpec> specs, List<Mesh> tempMeshes, List<SetOverride> setOverrides)
        {
            var src = smr.sharedMesh;
            if (src == null || specs == null || specs.Count == 0) return;

            Mesh copy = null;
            try
            {
                int vCount = src.vertexCount;
                if (vCount == 0) return;

                var deleted = new bool[vCount];
                var deltas = new Vector3[vCount];
                bool anyVertex = false;

                foreach (var spec in specs)
                {
                    if (spec.ShapeIndex < 0 || spec.ShapeIndex >= src.blendShapeCount) continue;
                    int frames = src.GetBlendShapeFrameCount(spec.ShapeIndex);
                    if (frames <= 0) continue;
                    src.GetBlendShapeFrameVertices(spec.ShapeIndex, frames - 1, deltas, null, null);
                    float thSq = spec.Threshold * spec.Threshold;
                    for (int v = 0; v < vCount; v++)
                    {
                        if (deltas[v].sqrMagnitude > thSq)
                        {
                            deleted[v] = true;
                            anyVertex = true;
                        }
                    }
                }

                if (!anyVertex) return;

                copy = Object.Instantiate(src);
                copy.name = src.name + "_SNAP_ShapeChanger";
                copy.hideFlags = HideFlags.HideAndDontSave;

                bool changed = false;
                var kept = new List<int>();
                for (int s = 0; s < copy.subMeshCount; s++)
                {
                    if (copy.GetTopology(s) != MeshTopology.Triangles) continue;
                    var tris = copy.GetTriangles(s);
                    kept.Clear();
                    for (int t = 0; t + 2 < tris.Length; t += 3)
                    {
                        int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                        if (deleted[a] || deleted[b] || deleted[c]) continue;
                        kept.Add(a);
                        kept.Add(b);
                        kept.Add(c);
                    }
                    if (kept.Count != tris.Length)
                    {
                        copy.SetTriangles(kept, s, false);
                        changed = true;
                    }
                }

                if (!changed)
                {
                    Object.DestroyImmediate(copy);
                    return;
                }

                smr.sharedMesh = copy;
                tempMeshes?.Add(copy);
            }
            catch (Exception e)
            {
                if (copy != null) Object.DestroyImmediate(copy);
                // メッシュの読み取りに失敗した場合はシェイプキー 100 適用へフォールバック
                foreach (var spec in specs)
                    if (spec.ShapeIndex >= 0 && spec.ShapeIndex < src.blendShapeCount)
                    {
                        smr.SetBlendShapeWeight(spec.ShapeIndex, 100f);
                        setOverrides?.Add(new SetOverride { Renderer = smr, ShapeIndex = spec.ShapeIndex, Value = 100f });
                    }
                Debug.LogWarning($"[SNAP] Shape Changer の Delete 適用に失敗したためシェイプキー適用へ切り替えました({smr.name}): {e.Message}");
            }
        }

        static SkinnedMeshRenderer ResolveTarget(Transform avatarRoot, SerializedProperty elem)
        {
            var objProp = elem.FindPropertyRelative("Object") ?? elem.FindPropertyRelative("m_object") ?? elem.FindPropertyRelative("targetRenderer");
            if (objProp == null) return null;

            if (objProp.propertyType == SerializedPropertyType.ObjectReference)
            {
                if (objProp.objectReferenceValue is SkinnedMeshRenderer directSmr && directSmr.transform.IsChildOf(avatarRoot)) return directSmr;
                if (objProp.objectReferenceValue is GameObject directGo && directGo.transform.IsChildOf(avatarRoot)) return directGo.GetComponent<SkinnedMeshRenderer>();
            }

            var targetObj = objProp.FindPropertyRelative("targetObject")?.objectReferenceValue as GameObject;
            if (targetObj != null && targetObj.transform.IsChildOf(avatarRoot))
            {
                var smr = targetObj.GetComponent<SkinnedMeshRenderer>();
                if (smr != null) return smr;
            }

            string path = objProp.FindPropertyRelative("referencePath")?.stringValue;
            if (!string.IsNullOrEmpty(path))
            {
                var t = path == AvatarRootPath ? avatarRoot : avatarRoot.Find(path);
                if (t != null) return t.GetComponent<SkinnedMeshRenderer>();
            }

            return null;
        }

        static bool IsDeleteMode(SerializedProperty elem)
        {
            var p = elem.FindPropertyRelative("ChangeType") ?? elem.FindPropertyRelative("changeType");
            if (p == null) return true;
            if (p.propertyType == SerializedPropertyType.Enum)
            {
                int idx = p.enumValueIndex;
                var names = p.enumNames;
                if (names != null && idx >= 0 && idx < names.Length)
                    return names[idx].IndexOf("Delete", StringComparison.OrdinalIgnoreCase) >= 0;
                return p.intValue == 0;
            }
            if (p.propertyType == SerializedPropertyType.Integer) return p.intValue == 0;
            return true;
        }

        static string ReadString(SerializedProperty parent, string name)
        {
            var p = parent.FindPropertyRelative(name);
            return p != null && p.propertyType == SerializedPropertyType.String ? p.stringValue : null;
        }

        static float ReadFloat(SerializedObject so, string name, float def)
        {
            var p = so.FindProperty(name);
            return p != null && p.propertyType == SerializedPropertyType.Float ? p.floatValue : def;
        }

        static float ReadFloat(SerializedProperty parent, string name, float def)
        {
            var p = parent.FindPropertyRelative(name);
            if (p == null) return def;
            if (p.propertyType == SerializedPropertyType.Float) return p.floatValue;
            if (p.propertyType == SerializedPropertyType.Integer) return p.intValue;
            return def;
        }

        static bool ReadBool(SerializedObject so, string name, bool def)
        {
            var p = so.FindProperty(name);
            return p != null && p.propertyType == SerializedPropertyType.Boolean ? p.boolValue : def;
        }
    }
}
