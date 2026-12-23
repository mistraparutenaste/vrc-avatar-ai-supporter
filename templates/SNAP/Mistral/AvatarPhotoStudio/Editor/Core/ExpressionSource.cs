using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// アバターに入っている表情アニメを探す。
    /// VRChat の Avatar Descriptor の FX レイヤーの Animator Controller に入っているクリップのうち、
    /// 顔のメッシュ(シェイプキーがいちばん多いメッシュ)のシェイプキーを動かす .anim を表情として扱う
    /// (手の形ごとの表情・表情メニューなど)。服・小物のメッシュのシェイプキーだけを動かす切り替え(Arm_Belt_OFF など)は除く。
    /// VRChat SDK には依存しない(部品の型名と、保存されている設定の名前で読む)。
    /// </summary>
    public static class ExpressionSource
    {
        const string DescriptorType = "VRCAvatarDescriptor";
        const int FxLayerType = 5; // VRCAvatarDescriptor.AnimLayerType.FX

        /// <summary>アバターの FX の表情アニメの GUID(名前順ではない。重複なし)</summary>
        public static List<string> FindAvatarExpressionGuids(GameObject avatarRoot)
        {
            var face = AvatarClone.FindFaceMesh(avatarRoot);
            return FindAvatarExpressionGuids(avatarRoot, FacePath(avatarRoot, face), face != null ? face.sharedMesh : null);
        }

        internal static List<string> FindAvatarExpressionGuids(GameObject avatarRoot, string facePath, Mesh faceMesh)
        {
            var result = new List<string>();
            if (faceMesh == null) return result;
            var controller = FindFxController(avatarRoot);
            if (controller == null) return result;
            var seen = new HashSet<string>();
            foreach (var clip in ClipsOf(controller))
            {
                if (!MovesFace(clip, facePath, faceMesh)) continue;
                string path = AssetDatabase.GetAssetPath(clip);
                if (!path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase)) continue; // FBX・コントローラ内のクリップは対象外
                string guid = AssetDatabase.AssetPathToGUID(path);
                if (seen.Add(guid)) result.Add(guid);
            }
            return result;
        }

        /// <summary>顔のメッシュ(シェイプキーがいちばん多い SkinnedMeshRenderer)の、アバターのルートからのパス。無ければ null</summary>
        public static string FacePath(GameObject avatarRoot) => FacePath(avatarRoot, AvatarClone.FindFaceMesh(avatarRoot));

        internal static string FacePath(GameObject avatarRoot, SkinnedMeshRenderer face) =>
            face != null ? AnimationUtility.CalculateTransformPath(face.transform, avatarRoot.transform) : null;

        /// <summary>顔のメッシュのシェイプキーを動かすクリップか(表情の一覧に出すもの)</summary>
        public static bool MovesFace(AnimationClip clip, string facePath, Mesh faceMesh)
        {
            if (clip == null || facePath == null || faceMesh == null) return false;
            const string prefix = "blendShape.";
            foreach (var b in AnimationUtility.GetCurveBindings(clip))
                if (b.type == typeof(SkinnedMeshRenderer) && b.path == facePath
                    && b.propertyName.StartsWith(prefix, StringComparison.Ordinal)
                    && faceMesh.GetBlendShapeIndex(b.propertyName.Substring(prefix.Length)) >= 0) return true;
            return false;
        }

        /// <summary>
        /// コントローラ内のクリップ。AnimatorController はレイヤー・ステート・ブレンドツリーを自分でたどる
        /// (RuntimeAnimatorController.animationClips は、遷移先が壊れたコントローラだとエラーをログに出すため)
        /// </summary>
        static IEnumerable<AnimationClip> ClipsOf(RuntimeAnimatorController controller)
        {
            if (!(controller is AnimatorController ac))
            {
                foreach (var c in controller.animationClips) yield return c;
                yield break;
            }
            var motions = new List<Motion>();
            foreach (var layer in ac.layers) CollectMotions(layer.stateMachine, motions);
            foreach (var m in motions)
                foreach (var c in ClipsOf(m)) yield return c;
        }

        static void CollectMotions(AnimatorStateMachine sm, List<Motion> motions)
        {
            if (sm == null) return;
            foreach (var st in sm.states) if (st.state != null && st.state.motion != null) motions.Add(st.state.motion);
            foreach (var child in sm.stateMachines) CollectMotions(child.stateMachine, motions);
        }

        static IEnumerable<AnimationClip> ClipsOf(Motion motion)
        {
            if (motion is AnimationClip clip) { yield return clip; yield break; }
            if (motion is BlendTree tree)
                foreach (var child in tree.children)
                    if (child.motion != null)
                        foreach (var c in ClipsOf(child.motion)) yield return c;
        }

        /// <summary>Avatar Descriptor の FX レイヤーの Animator Controller。無ければ null</summary>
        public static RuntimeAnimatorController FindFxController(GameObject avatarRoot)
        {
            if (avatarRoot == null) return null;
            foreach (var mb in avatarRoot.GetComponents<MonoBehaviour>())
            {
                if (!IsAvatarDescriptor(mb)) continue;
                try
                {
                    var so = new SerializedObject(mb);
                    var layers = so.FindProperty("baseAnimationLayers");
                    if (layers == null || !layers.isArray) return null;
                    for (int i = 0; i < layers.arraySize; i++)
                    {
                        var layer = layers.GetArrayElementAtIndex(i);
                        var type = layer.FindPropertyRelative("type");
                        if (type == null || type.intValue != FxLayerType) continue;
                        return layer.FindPropertyRelative("animatorController")?.objectReferenceValue as RuntimeAnimatorController;
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[SNAP] アバターの表情を読めませんでした: {e.Message}");
                }
            }
            return null;
        }

        internal static bool IsAvatarDescriptor(UnityEngine.Object obj) =>
            obj != null && obj.GetType().Name == DescriptorType;
    }
}
