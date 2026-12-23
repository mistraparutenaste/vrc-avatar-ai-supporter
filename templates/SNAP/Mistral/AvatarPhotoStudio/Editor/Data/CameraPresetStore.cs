using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>名前付きのカメラ位置。アバターのルートからの相対値で持つので、別のアバター・別の位置でも使える</summary>
    [Serializable]
    public sealed class CameraPreset
    {
        public string Name;
        public Vector3 LocalPosition;
        public Quaternion LocalRotation = Quaternion.identity;
        public float FieldOfView = StudioSceneManager.DefaultFov;
        public float OrbitDistance = 3f;
    }

    /// <summary>
    /// カメラプリセットの保存先(ScriptableObject)。ツールのフォルダ内の Presets/CameraPresets.asset に置く
    /// (既定は Assets/Mistral/AvatarPhotoStudio/Presets/)。.unitypackage には含めないので、更新で取り込み直しても消えない。
    /// エディタ専用アセンブリのクラスなので、アバターのビルドには含まれない。
    /// </summary>
    public sealed class CameraPresetStore : ScriptableObject
    {
        public List<CameraPreset> Presets = new List<CameraPreset>();

        const string FallbackToolFolder = "Assets/Mistral/AvatarPhotoStudio";
        const string FileName = "CameraPresets.asset";

        /// <summary>既存のストアを探す(移動されていても見つける)。無ければ null(作るのは保存するときだけ)</summary>
        public static CameraPresetStore Find()
        {
            foreach (var guid in AssetDatabase.FindAssets("t:" + nameof(CameraPresetStore)))
            {
                var store = AssetDatabase.LoadAssetAtPath<CameraPresetStore>(AssetDatabase.GUIDToAssetPath(guid));
                if (store != null) return store;
            }
            return null;
        }

        public static CameraPresetStore FindOrCreate()
        {
            var store = Find();
            if (store != null) return store;

            store = CreateInstance<CameraPresetStore>();
            string folder = PresetsFolder();
            EnsureFolder(folder);
            AssetDatabase.CreateAsset(store, folder + "/" + FileName);
            AssetDatabase.SaveAssets();
            return store;
        }

        /// <summary>カメラプリセットの保存先フォルダ(ツールのフォルダ内の Presets/)</summary>
        public static string PresetsFolder() => ToolFolder() + "/Presets";

        /// <summary>同梱のポーズのフォルダ(ツールのフォルダ内の Poses/)</summary>
        public static string BundledPosesFolder() => ToolFolder() + "/Poses";

        /// <summary>このスクリプトの場所(…/AvatarPhotoStudio/Editor/Data/)から …/AvatarPhotoStudio を求める(フォルダを移動されても追従)</summary>
        public static string ToolFolder()
        {
            // 画面を描くたびに呼ばれるので覚えておく(フォルダが移動されたら InvalidateToolFolder で忘れる)
            if (_toolFolder != null) return _toolFolder;
            var tmp = CreateInstance<CameraPresetStore>();
            try
            {
                string scriptPath = AssetDatabase.GetAssetPath(MonoScript.FromScriptableObject(tmp));
                var toolDir = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(scriptPath ?? "")));
                if (!string.IsNullOrEmpty(toolDir) && toolDir.Replace(Path.DirectorySeparatorChar, '/').StartsWith("Assets/"))
                    return _toolFolder = toolDir.Replace(Path.DirectorySeparatorChar, '/');
            }
            finally { DestroyImmediate(tmp); }
            return _toolFolder = FallbackToolFolder;
        }

        static string _toolFolder;

        /// <summary>プロジェクトが変わったとき(ツールのフォルダが移動されたかもしれない)</summary>
        public static void InvalidateToolFolder() => _toolFolder = null;

        static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            string parent = Path.GetDirectoryName(folder)?.Replace(Path.DirectorySeparatorChar, '/');
            if (!string.IsNullOrEmpty(parent)) EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }

        public void Save(CameraPreset preset)
        {
            Undo.RecordObject(this, "カメラプリセットを保存");
            int i = Presets.FindIndex(p => p.Name == preset.Name);
            if (i >= 0) Presets[i] = preset; else Presets.Add(preset);
            EditorUtility.SetDirty(this);
            AssetDatabase.SaveAssetIfDirty(this);
        }

        public void Remove(string name)
        {
            Undo.RecordObject(this, "カメラプリセットを削除");
            Presets.RemoveAll(p => p.Name == name);
            EditorUtility.SetDirty(this);
            AssetDatabase.SaveAssetIfDirty(this);
        }

        public static CameraPreset Capture(string name, Transform avatarRoot, Camera cam, float orbitDistance)
        {
            return new CameraPreset
            {
                Name = name,
                LocalPosition = avatarRoot.InverseTransformPoint(cam.transform.position),
                LocalRotation = Quaternion.Inverse(avatarRoot.rotation) * cam.transform.rotation,
                FieldOfView = cam.fieldOfView,
                OrbitDistance = orbitDistance,
            };
        }

        public static void ApplyTo(CameraPreset preset, Transform avatarRoot, Camera cam)
        {
            cam.transform.SetPositionAndRotation(
                avatarRoot.TransformPoint(preset.LocalPosition),
                avatarRoot.rotation * preset.LocalRotation);
            cam.fieldOfView = preset.FieldOfView;
        }
    }
}
