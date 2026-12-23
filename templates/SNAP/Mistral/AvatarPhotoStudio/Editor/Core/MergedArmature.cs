using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// Modular Avatar の Merge Armature で着せた服の骨と、対応する体の骨を探す。
    ///
    /// 編集モードでは MA のスクリプトが服の骨を体の骨に追従させている(体の骨から見た服の骨の位置・向きを保つ)。
    /// このツールはポーズをアバターの複製に当て、複製ではスクリプトを止めているので、服の骨を自分で追従させる(→ AvatarClone)。
    /// MA には依存しない(部品の型名と、保存されている設定の名前で読む)。
    /// </summary>
    public static class MergedArmature
    {
        const string MergeArmatureType = "ModularAvatarMergeArmature";
        const string AvatarRootPath = "$$$AVATAR_ROOT$$$";

        /// <summary>(体の骨, 服の骨) の組。親の骨が先に並ぶので、この順に動かせば子の骨もずれない</summary>
        public static List<(Transform baseBone, Transform merged)> Collect(Transform avatarRoot)
        {
            var list = new List<(Transform, Transform)>();
            if (avatarRoot == null) return list;
            foreach (var mb in avatarRoot.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (!IsMergeArmature(mb)) continue;
                try
                {
                    var so = new SerializedObject(mb);
                    string prefix = so.FindProperty("prefix")?.stringValue ?? "";
                    string suffix = so.FindProperty("suffix")?.stringValue ?? "";
                    var baseRoot = (so.FindProperty("mergeTarget.targetObject")?.objectReferenceValue as GameObject)?.transform;
                    if (baseRoot == null || !baseRoot.IsChildOf(avatarRoot))
                    {
                        string path = so.FindProperty("mergeTarget.referencePath")?.stringValue;
                        if (string.IsNullOrEmpty(path)) continue;
                        baseRoot = path == AvatarRootPath ? avatarRoot : avatarRoot.Find(path);
                    }
                    if (baseRoot == null || baseRoot == mb.transform || baseRoot.IsChildOf(mb.transform)) continue;
                    Scan(mb.transform, baseRoot, prefix, suffix, list);
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[SNAP] 服の骨を読めませんでした({mb.name}): {e.Message}");
                }
            }
            return list;
        }

        static void Scan(Transform merge, Transform baseBone, string prefix, string suffix, List<(Transform, Transform)> list)
        {
            for (int i = 0; i < merge.childCount; i++)
            {
                var t = merge.GetChild(i);
                if (HasMergeArmature(t)) continue; // 入れ子の Merge Armature は、その部品の設定で別に集める
                string n = t.name;
                if (n.Length <= prefix.Length + suffix.Length
                    || !n.StartsWith(prefix, StringComparison.Ordinal) || !n.EndsWith(suffix, StringComparison.Ordinal)) continue;
                string baseName = n.Substring(prefix.Length, n.Length - prefix.Length - suffix.Length);
                Transform b = null;
                for (int k = 0; k < baseBone.childCount; k++)
                    if (baseBone.GetChild(k).name == baseName) { b = baseBone.GetChild(k); break; }
                if (b == null) continue; // 服だけにある骨は、親の骨と一緒に動く
                list.Add((b, t));
                Scan(t, b, prefix, suffix, list);
            }
        }

        static bool IsMergeArmature(MonoBehaviour mb) => mb != null && mb.GetType().Name == MergeArmatureType;

        static bool HasMergeArmature(Transform t)
        {
            foreach (var mb in t.GetComponents<MonoBehaviour>()) if (IsMergeArmature(mb)) return true;
            return false;
        }
    }
}
