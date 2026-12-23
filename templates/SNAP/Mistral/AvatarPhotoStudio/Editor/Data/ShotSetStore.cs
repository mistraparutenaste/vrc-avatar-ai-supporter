using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 撮影セット:カメラ・ライト・背景・効果・書き出しサイズ(と、選べばポーズ・表情・手の形)の組み合わせ。
    /// カメラはアバターのルートからの相対値なので、別のアバター・別の位置でも同じ構図になる。
    /// </summary>
    [Serializable]
    public sealed class ShotSet
    {
        public string Name;
        /// <summary>見た目に関わる設定(StudioSettings を JSON にしたもの。読むときは CopyLookFrom で必要な値だけ写す)</summary>
        public string SettingsJson;
        public CameraPreset Camera;

        // ポーズ・表情(IncludesPose のときだけ使う)
        public bool IncludesPose;
        public string PoseGuid;
        public float PoseTime;
        public bool Mirror;
        public List<HumanBodyBones> OffsetBones = new List<HumanBodyBones>();
        public List<Quaternion> OffsetRotations = new List<Quaternion>();
        public int LeftHand, RightHand;
        public float[] LeftFingers = new float[0], RightFingers = new float[0];
        public string ExpressionGuid;

        // メンバーと並び(IncludesCast のときだけ使う。v0.9 までの撮影セットには無く、false で読み込まれる)
        public bool IncludesCast;
        public SubjectLayout Layout;
        public float LayoutSpacing = SubjectLayouts.DefaultSpacing;
        public List<ShotSubject> Subjects = new List<ShotSubject>();
    }

    /// <summary>撮影セットの被写体 1 人分(アバター・配置・表示と、ポーズ込みならポーズ・表情・目線)</summary>
    [Serializable]
    public sealed class ShotSubject
    {
        public string AvatarId;     // シーン上の識別子(GlobalObjectId)
        public string AvatarName;   // 見つからないときに名前で探す・メッセージに出す
        public SubjectPlacement Placement;
        public bool Visible = true;

        public string PoseGuid;
        public float PoseTime;
        public bool Mirror;
        public List<HumanBodyBones> OffsetBones = new List<HumanBodyBones>();
        public List<Quaternion> OffsetRotations = new List<Quaternion>();
        public int LeftHand, RightHand;
        public float[] LeftFingers = new float[0], RightFingers = new float[0];
        public string ExpressionGuid;
        public float ExpressionStrength = 1f;
        public bool GazeOn;
        public float GazeHead = 0.5f, GazeEyes = 1f;
        public int GazeAt = -1;
        // 揺れ(v0.10 から。古い撮影セットでは既定 = 揺らす・調整なし)
        public bool SwayOff;
        public List<SwayTweak> SwayTweaks = new List<SwayTweak>();
    }

    /// <summary>
    /// 撮影セットの保存先(ツールのフォルダ内の Presets/ShotSets.asset)。.unitypackage には含めないので、更新しても消えない
    /// </summary>
    public sealed class ShotSetStore : ScriptableObject
    {
        public List<ShotSet> Sets = new List<ShotSet>();

        const string FileName = "ShotSets.asset";

        public static ShotSetStore Find()
        {
            foreach (var guid in AssetDatabase.FindAssets("t:" + nameof(ShotSetStore)))
            {
                var store = AssetDatabase.LoadAssetAtPath<ShotSetStore>(AssetDatabase.GUIDToAssetPath(guid));
                if (store != null) return store;
            }
            return null;
        }

        public static ShotSetStore FindOrCreate()
        {
            var store = Find();
            if (store != null) return store;
            store = CreateInstance<ShotSetStore>();
            string folder = CameraPresetStore.PresetsFolder();
            DropImporter.EnsureFolder(folder);
            AssetDatabase.CreateAsset(store, folder + "/" + FileName);
            AssetDatabase.SaveAssets();
            return store;
        }

        public void Save(ShotSet set)
        {
            Undo.RecordObject(this, "撮影セットを保存");
            int i = Sets.FindIndex(p => p.Name == set.Name);
            if (i >= 0) Sets[i] = set; else Sets.Add(set);
            EditorUtility.SetDirty(this);
            AssetDatabase.SaveAssetIfDirty(this);
        }

        public void Remove(string name)
        {
            Undo.RecordObject(this, "撮影セットを削除");
            Sets.RemoveAll(p => p.Name == name);
            EditorUtility.SetDirty(this);
            AssetDatabase.SaveAssetIfDirty(this);
        }
    }
}
