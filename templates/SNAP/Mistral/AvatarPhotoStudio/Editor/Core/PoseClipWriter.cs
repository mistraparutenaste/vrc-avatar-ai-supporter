using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// アバターの今の姿勢を、Humanoid の筋肉の値(マッスル)のアニメーションクリップにする。
    /// 筋肉の値で持つので、体格の違うほかのアバターにもそのまま使える(付属のポーズと同じ形)。
    /// 表情・目線・服の骨は含めない。
    /// </summary>
    public static class PoseClipWriter
    {
        /// <summary>avatar の今の姿勢をクリップにする(1 コマ)。作れなければ null</summary>
        public static AnimationClip FromHumanoid(AvatarTarget avatar)
        {
            if (avatar == null || !avatar.IsValid) return null;
            var pose = new HumanPose();
            using (var handler = new HumanPoseHandler(avatar.Animator.avatar, avatar.Root.transform))
                handler.GetHumanPose(ref pose);

            var clip = new AnimationClip { frameRate = 60f };
            for (int i = 0; i < HumanTrait.MuscleCount && i < pose.muscles.Length; i++)
                Set(clip, ClipName(HumanTrait.MuscleName[i]), pose.muscles[i]);
            Set(clip, "RootT.x", pose.bodyPosition.x);
            Set(clip, "RootT.y", pose.bodyPosition.y);
            Set(clip, "RootT.z", pose.bodyPosition.z);
            Set(clip, "RootQ.x", pose.bodyRotation.x);
            Set(clip, "RootQ.y", pose.bodyRotation.y);
            Set(clip, "RootQ.z", pose.bodyRotation.z);
            Set(clip, "RootQ.w", pose.bodyRotation.w);
            return clip;
        }

        /// <summary>clip を path(Assets/…/名前.anim)に保存する。同じ名前があれば上書きする(GUID は保つ)</summary>
        public static AnimationClip Save(AnimationClip clip, string path)
        {
            clip.name = System.IO.Path.GetFileNameWithoutExtension(path);
            var existing = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            if (existing != null)
            {
                EditorUtility.CopySerialized(clip, existing);
                existing.name = clip.name;
                EditorUtility.SetDirty(existing);
                Object.DestroyImmediate(clip);
                clip = existing;
            }
            else AssetDatabase.CreateAsset(clip, path);
            AssetDatabase.SaveAssets();
            // 筋肉のカーブを持つクリップは、取り込み直すと Humanoid のクリップとして扱われる
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            return AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        }

        static void Set(AnimationClip clip, string property, float value)
        {
            var binding = EditorCurveBinding.FloatCurve("", typeof(Animator), property);
            AnimationUtility.SetEditorCurve(clip, binding, AnimationCurve.Constant(0f, 0f, value));
        }

        /// <summary>HumanTrait の筋肉名を AnimationClip のプロパティ名に変える(指だけ書き方が違う)</summary>
        static string ClipName(string muscle)
        {
            var m = Regex.Match(muscle, @"^(Left|Right) (Thumb|Index|Middle|Ring|Little) (\d) Stretched$");
            if (m.Success) return $"{m.Groups[1].Value}Hand.{m.Groups[2].Value}.{m.Groups[3].Value} Stretched";
            m = Regex.Match(muscle, @"^(Left|Right) (Thumb|Index|Middle|Ring|Little) Spread$");
            if (m.Success) return $"{m.Groups[1].Value}Hand.{m.Groups[2].Value}.Spread";
            return muscle;
        }
    }
}
