using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// Modular Avatar の Bone Proxy で骨に付ける小物(頭のリボン・手の持ち物など)を、複製の中で本当にその骨の子にする。
    ///
    /// Bone Proxy はアップロード(ビルド)のときに小物を骨の下へ移す仕組みで、編集中のシーンではアバターのルートなどに
    /// 置かれたままになっている。このツールはポーズを複製に当てるので、そのままだと座る・振り向くと小物だけが元の場所に残る。
    /// 複製を作った直後(元のアバターと同じ姿勢のとき)に付け替えるので、付け方(位置・向きを保つ等)は MA と同じ結果になる。
    /// MA には依存しない(部品の型名と、保存されている設定の名前で読む)。元のアバターには触れない。
    /// </summary>
    public static class BoneProxies
    {
        const string BoneProxyType = "ModularAvatarBoneProxy";
        const int NoBone = (int)HumanBodyBones.LastBone;

        // MA の BoneProxyAttachmentMode
        const int Unset = 0, AsChildAtRoot = 1, AsChildKeepWorldPose = 2, AsChildKeepPosition = 3, AsChildKeepRotation = 4;

        /// <summary>
        /// avatarRoot(複製)の中の Bone Proxy を、指定の骨の子へ付け替える。付け替えた小物の Transform を返す。
        /// animator は複製の Humanoid の Animator
        /// </summary>
        public static List<Transform> Attach(Transform avatarRoot, Animator animator)
        {
            var moved = new List<Transform>();
            if (avatarRoot == null) return moved;
            foreach (var mb in avatarRoot.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null || mb.GetType().Name != BoneProxyType) continue;
                try
                {
                    var so = new SerializedObject(mb);
                    int bone = so.FindProperty("boneReference")?.intValue ?? NoBone;
                    string subPath = so.FindProperty("subPath")?.stringValue ?? "";
                    int mode = so.FindProperty("attachmentMode")?.intValue ?? Unset;

                    Transform target = avatarRoot;
                    if (bone >= 0 && bone < NoBone)
                    {
                        target = animator != null && animator.isHuman ? animator.GetBoneTransform((HumanBodyBones)bone) : null;
                        if (target == null) continue;
                    }
                    if (!string.IsNullOrEmpty(subPath))
                    {
                        target = target.Find(subPath);
                        if (target == null) continue;
                    }

                    var t = mb.transform;
                    if (target == t || target.IsChildOf(t) || t.parent == target) continue;
                    t.SetParent(target, true);
                    switch (mode)
                    {
                        case AsChildKeepWorldPose:
                            break;
                        case AsChildKeepPosition:
                            t.localRotation = Quaternion.identity;
                            break;
                        case AsChildKeepRotation:
                            t.localPosition = Vector3.zero;
                            break;
                        default: // AsChildAtRoot・Unset
                            t.localPosition = Vector3.zero;
                            t.localRotation = Quaternion.identity;
                            break;
                    }
                    moved.Add(t);
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[SNAP] Bone Proxy を読めませんでした({mb.name}): {e.Message}");
                }
            }
            return moved;
        }
    }
}
