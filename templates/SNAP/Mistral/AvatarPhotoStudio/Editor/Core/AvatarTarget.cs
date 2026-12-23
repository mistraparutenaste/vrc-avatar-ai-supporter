using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 操作対象のアバター(シーン上の Humanoid)を表す共通の土台。
    /// 撮影ツール以外(将来のアバター改変ツール)からも使えるよう、UI やポーズ処理には依存しない。
    /// VRChat SDK のクラスにも依存しない(Animator と Humanoid 情報だけを見る)。
    /// </summary>
    public sealed class AvatarTarget
    {
        public GameObject Root { get; }
        public Animator Animator { get; }

        /// <summary>使えない理由。null なら使える(Root が null の「未指定」も null)</summary>
        public string Error { get; }

        /// <summary>Root が破棄されていないかも含めて判定する</summary>
        public bool IsValid => Error == null && Root != null && Animator != null;

        public bool IsEmpty => Root == null && Error == null;

        public string DisplayName => Root != null ? Root.name : "";

        AvatarTarget(GameObject root, Animator animator, string error)
        {
            Root = root;
            Animator = animator;
            Error = error;
        }

        public static readonly AvatarTarget None = new AvatarTarget(null, null, null);

        /// <summary>GameObject から対象を作る。例外は出さず、問題は Error に入れる</summary>
        public static AvatarTarget From(GameObject go)
        {
            if (go == null) return None;

            if (EditorUtility.IsPersistent(go))
                return new AvatarTarget(go, null, "プロジェクト内のプレハブではなく、シーン(Hierarchy)上のアバターを指定してください。");

            var animator = go.GetComponent<Animator>();
            if (animator == null)
                return new AvatarTarget(go, null, $"「{go.name}」に Animator がありません。アバターのルート(一番上のオブジェクト)を指定してください。");

            var avatar = animator.avatar;
            if (avatar == null)
                return new AvatarTarget(go, animator, $"「{go.name}」の Animator に Avatar が設定されていません。");

            if (!avatar.isHuman)
                return new AvatarTarget(go, animator, $"「{go.name}」は Humanoid ではありません。FBX の Rig 設定を Humanoid にしてください。");

            if (!avatar.isValid)
                return new AvatarTarget(go, animator, $"「{go.name}」の Humanoid 設定が不正です。FBX の Rig 設定を確認してください。");

            return new AvatarTarget(go, animator, null);
        }

        /// <summary>Humanoid ボーンの Transform。無ければ null</summary>
        public Transform GetBone(HumanBodyBones bone)
        {
            if (!IsValid || bone == HumanBodyBones.LastBone) return null;
            return Animator.GetBoneTransform(bone);
        }

        /// <summary>アバターの正面方向(ルートの forward を水平にしたもの)</summary>
        public Vector3 Forward
        {
            get
            {
                if (Root == null) return Vector3.forward;
                var f = Vector3.ProjectOnPlane(Root.transform.forward, Vector3.up);
                return f.sqrMagnitude < 1e-6f ? Vector3.forward : f.normalized;
            }
        }

        /// <summary>同じ GameObject を指しているか</summary>
        public bool Is(GameObject go) => Root != null && Root == go;

        /// <summary>シーンを跨いでも同じアバターだと分かる識別子(サムネイルのキャッシュ鍵などに使う)</summary>
        public string StableId
        {
            get
            {
                if (Root == null) return "";
                return GlobalObjectId.GetGlobalObjectIdSlow(Root).ToString();
            }
        }
    }
}
