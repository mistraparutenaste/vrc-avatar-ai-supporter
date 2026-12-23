using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// ドラッグ&ドロップ・「取り込む…」で渡されたものを、ポーズ(.anim)や背景の画像にする。
    ///   ポーズ:.anim / FBX(Mixamo などのアニメーション入り)/ .unitypackage(BOOTH のポーズ集など)
    ///           プロジェクトの外(エクスプローラー)からでもよい。外のファイルは Assets/PhotoStudio_Imported にコピーする
    ///   画像  :png / jpg など。プロジェクトの外のものは同じくコピーする
    /// 元のファイルは書き換えない(FBX を Humanoid にするときは、コピーを作ってそちらの設定を変える)。
    /// </summary>
    public static class DropImporter
    {
        public const string Root = "Assets/PhotoStudio_Imported";
        public const string PoseFolder = Root + "/Poses";
        public const string ModelFolder = Root + "/Poses/_Source";
        public const string BackgroundFolder = Root + "/Backgrounds";

        static readonly string[] ImageExts = { ".png", ".jpg", ".jpeg", ".tga", ".psd", ".tif", ".tiff", ".bmp", ".exr", ".hdr", ".gif" };
        static readonly string[] ModelExts = { ".fbx", ".dae" };

        public sealed class Result
        {
            public readonly List<AnimationClip> Clips = new List<AnimationClip>();
            public readonly List<string> Problems = new List<string>();
            /// <summary>.unitypackage の取り込みを始めた(終わったらコールバックが呼ばれる)</summary>
            public bool PackageStarted;
        }

        static string Ext(string path) => string.IsNullOrEmpty(path) ? "" : Path.GetExtension(path).ToLowerInvariant();
        public static bool IsImagePath(string path) => ImageExts.Contains(Ext(path));
        static bool IsModelPath(string path) => ModelExts.Contains(Ext(path));
        public static bool IsPosePath(string path) => Ext(path) == ".anim" || Ext(path) == ".unitypackage" || IsModelPath(path);

        // ---- ドラッグ中の判定 ----------------------------------------------------

        public static bool CarriesImage(Object[] objects, string[] paths) =>
            (objects ?? new Object[0]).Any(o => o is Texture2D) || (paths ?? new string[0]).Any(IsImagePath);

        public static bool CarriesPose(Object[] objects, string[] paths) =>
            (objects ?? new Object[0]).Any(o => o is AnimationClip) || (paths ?? new string[0]).Any(IsPosePath);

        // ---- ポーズ --------------------------------------------------------------

        /// <summary>
        /// 渡されたものからポーズのクリップを集める(必要ならプロジェクトへコピー・変換する)。
        /// .unitypackage は Unity の取り込み画面を出し、終わったら onPackageDone を呼ぶ(中止したら null)
        /// </summary>
        public static Result ImportPoses(Object[] objects, string[] paths, Action<List<AnimationClip>> onPackageDone)
        {
            var result = new Result();
            var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // 処理したアセットのパス

            foreach (var o in objects ?? new Object[0])
            {
                string path = AssetDatabase.GetAssetPath(o);
                if (string.IsNullOrEmpty(path)) continue;
                if (o is AnimationClip clip)
                {
                    if (Ext(path) == ".anim") { result.Clips.Add(clip); done.Add(path); }
                    else if (IsModelPath(path)) { FromModel(path, clip.name, result); done.Add(path); } // FBX の中のクリップだけ
                }
                else if (IsPosePath(path) && done.Add(path)) ImportFile(path, result, onPackageDone);
            }

            foreach (var raw in paths ?? new string[0])
            {
                if (!IsPosePath(raw)) continue;
                string path = ToProjectPath(raw) ?? raw;
                if (!done.Add(path)) continue;
                ImportFile(path, result, onPackageDone);
            }
            return result;
        }

        static void ImportFile(string path, Result result, Action<List<AnimationClip>> onPackageDone)
        {
            bool inProject = path.StartsWith("Assets/", StringComparison.Ordinal) || path.StartsWith("Packages/", StringComparison.Ordinal);
            string ext = Ext(path);
            string name = Path.GetFileName(path);

            if (ext == ".unitypackage")
            {
                string abs = inProject ? Path.GetFullPath(path) : path;
                if (!File.Exists(abs)) { result.Problems.Add($"{name} が見つかりませんでした。"); return; }
                if (result.PackageStarted) { result.Problems.Add($"{name}: .unitypackage は 1 つずつ取り込んでください。"); return; }
                result.PackageStarted = true;
                ImportPackage(abs, onPackageDone);
                return;
            }

            if (!inProject)
            {
                if (!File.Exists(path)) { result.Problems.Add($"{name} が見つかりませんでした。"); return; }
                string folder = IsModelPath(path) ? ModelFolder : PoseFolder;
                path = CopyIntoProject(path, folder);
                if (path == null) { result.Problems.Add($"{name} をプロジェクトにコピーできませんでした。"); return; }
            }

            if (ext == ".anim")
            {
                var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
                if (clip != null) result.Clips.Add(clip);
                else result.Problems.Add($"{name} を読み込めませんでした。");
            }
            else if (IsModelPath(path)) FromModel(path, null, result);
        }

        static IEnumerable<AnimationClip> ClipsIn(string modelPath) =>
            AssetDatabase.LoadAllAssetsAtPath(modelPath).OfType<AnimationClip>()
                .Where(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal));

        /// <summary>FBX のアニメーションを Humanoid の .anim として書き出す。onlyClip を指定したらその名前のクリップだけ</summary>
        static void FromModel(string modelPath, string onlyClip, Result result)
        {
            string modelName = Path.GetFileNameWithoutExtension(modelPath);
            var importer = AssetImporter.GetAtPath(modelPath) as ModelImporter;
            if (importer == null) { result.Problems.Add($"{modelName}: モデルとして読み込めませんでした。"); return; }
            if (!ClipsIn(modelPath).Any())
            {
                result.Problems.Add($"{modelName}: アニメーションが入っていません(アバターのモデルではなく、ポーズ・モーションの FBX を入れてください)。");
                if (modelPath.StartsWith(ModelFolder + "/", StringComparison.Ordinal)) AssetDatabase.DeleteAsset(modelPath); // 自分でコピーしたものは片付ける
                return;
            }

            string source = modelPath;
            if (importer.animationType != ModelImporterAnimationType.Human)
            {
                // 元の FBX の設定は変えない。取り込み用のコピーを Humanoid にする
                if (!modelPath.StartsWith(ModelFolder + "/", StringComparison.Ordinal))
                {
                    EnsureFolder(ModelFolder);
                    source = AssetDatabase.GenerateUniqueAssetPath(ModelFolder + "/" + Path.GetFileName(modelPath));
                    if (!AssetDatabase.CopyAsset(modelPath, source)) { result.Problems.Add($"{modelName}: コピーを作れませんでした。"); return; }
                }
                var copy = (ModelImporter)AssetImporter.GetAtPath(source);
                copy.animationType = ModelImporterAnimationType.Human;
                copy.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
                copy.importAnimation = true;
                copy.materialImportMode = ModelImporterMaterialImportMode.None;
                copy.SaveAndReimport();
            }

            var clips = ClipsIn(source).Where(c => onlyClip == null || c.name == onlyClip).ToList();
            int before = result.Clips.Count;
            foreach (var clip in clips)
            {
                if (!clip.humanMotion)
                {
                    result.Problems.Add($"{modelName}: Humanoid のアニメーションにできませんでした(骨の名前が人型として認識できない FBX です)。");
                    continue;
                }
                EnsureFolder(PoseFolder);
                string label = clips.Count > 1 ? modelName + "_" + clip.name : modelName; // 1 つだけならファイル名で(Mixamo の「mixamo.com」などを付けない)
                string path = AssetDatabase.GenerateUniqueAssetPath(PoseFolder + "/" + SafeName(label) + ".anim");
                var anim = CopyCurves(clip);
                anim.name = Path.GetFileNameWithoutExtension(path);
                AssetDatabase.CreateAsset(anim, path);
                result.Clips.Add(AssetDatabase.LoadAssetAtPath<AnimationClip>(path));
            }
            if (result.Clips.Count > before) AssetDatabase.SaveAssets();
        }

        /// <summary>FBX の中のクリップを、編集できる .anim 用のクリップにする(Humanoid の筋肉のカーブをそのまま写す)</summary>
        static AnimationClip CopyCurves(AnimationClip src)
        {
            var dst = new AnimationClip { frameRate = src.frameRate > 0f ? src.frameRate : 30f };
            foreach (var b in AnimationUtility.GetCurveBindings(src))
            {
                var curve = AnimationUtility.GetEditorCurve(src, b);
                if (curve != null) AnimationUtility.SetEditorCurve(dst, b, curve);
            }
            foreach (var b in AnimationUtility.GetObjectReferenceCurveBindings(src))
                AnimationUtility.SetObjectReferenceCurve(dst, b, AnimationUtility.GetObjectReferenceCurve(src, b));
            var settings = AnimationUtility.GetAnimationClipSettings(src);
            AnimationUtility.SetAnimationClipSettings(dst, settings);
            return dst;
        }

        /// <summary>取り込み中のパッケージ(Unity の取り込み画面が開いているもの)</summary>
        sealed class PendingPackage
        {
            public string Name;
            public HashSet<string> Before;
            public Action<List<AnimationClip>> Done;
        }

        static readonly List<PendingPackage> Pending = new List<PendingPackage>();

        /// <summary>
        /// .unitypackage を Unity の取り込み画面で取り込み、増えた .anim を done に渡す(やめた・失敗は null)。
        /// 続けて取り込んだときも、終わった知らせはパッケージの名前で見分け、
        /// 先に終わった取り込みで増えたクリップは、まだ終わっていない取り込みの結果に入れない
        /// </summary>
        static void ImportPackage(string file, Action<List<AnimationClip>> done)
        {
            if (Pending.Count == 0)
            {
                AssetDatabase.importPackageCompleted += OnPackageCompleted;
                AssetDatabase.importPackageCancelled += OnPackageCancelled;
                AssetDatabase.importPackageFailed += OnPackageFailed;
            }
            Pending.Add(new PendingPackage
            {
                Name = Path.GetFileNameWithoutExtension(file),
                Before = new HashSet<string>(AssetDatabase.FindAssets("t:AnimationClip")),
                Done = done,
            });
            AssetDatabase.ImportPackage(file, true); // 中身を確かめられるよう、Unity の取り込み画面を出す
        }

        /// <summary>名前の合う取り込み中のパッケージを 1 つ外して返す(無ければ null)</summary>
        static PendingPackage TakePending(string packageName)
        {
            int i = Pending.FindIndex(p => string.Equals(p.Name, packageName, StringComparison.OrdinalIgnoreCase));
            if (i < 0 && Pending.Count == 1) i = 0; // 名前の付け方が違っても、1 つだけなら それの知らせ
            if (i < 0) return null;
            var p = Pending[i];
            Pending.RemoveAt(i);
            if (Pending.Count == 0)
            {
                AssetDatabase.importPackageCompleted -= OnPackageCompleted;
                AssetDatabase.importPackageCancelled -= OnPackageCancelled;
                AssetDatabase.importPackageFailed -= OnPackageFailed;
            }
            return p;
        }

        static void OnPackageCompleted(string packageName)
        {
            var p = TakePending(packageName);
            if (p == null) return;
            var addedGuids = AssetDatabase.FindAssets("t:AnimationClip").Where(g => !p.Before.Contains(g)).ToList();
            foreach (var other in Pending) other.Before.UnionWith(addedGuids); // 他の取り込みの結果には入れない
            var added = addedGuids
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => Ext(path) == ".anim")
                .Select(AssetDatabase.LoadAssetAtPath<AnimationClip>)
                .Where(c => c != null)
                .ToList();
            p.Done?.Invoke(added);
        }

        static void OnPackageCancelled(string packageName) => TakePending(packageName)?.Done?.Invoke(null);

        static void OnPackageFailed(string packageName, string error) => TakePending(packageName)?.Done?.Invoke(null);

        // ---- 背景の画像 ----------------------------------------------------------

        /// <summary>渡されたものから背景に使う画像を 1 枚選ぶ(外のファイルはコピーする)。だめなら null と理由</summary>
        public static Texture2D ImportImage(Object[] objects, string[] paths, out string problem)
        {
            problem = null;
            var tex = (objects ?? new Object[0]).OfType<Texture2D>().FirstOrDefault(t => !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(t)));
            if (tex != null) return tex;

            string raw = (paths ?? new string[0]).FirstOrDefault(IsImagePath);
            if (raw == null) { problem = "画像のファイルではありません。"; return null; }
            string path = ToProjectPath(raw);
            if (path == null)
            {
                if (!File.Exists(raw)) { problem = Path.GetFileName(raw) + " が見つかりませんでした。"; return null; }
                path = CopyIntoProject(raw, BackgroundFolder);
                if (path == null) { problem = Path.GetFileName(raw) + " をプロジェクトにコピーできませんでした。"; return null; }
                if (AssetImporter.GetAtPath(path) is TextureImporter ti)
                {
                    // 写真をきれいに出すための設定(コピーしたものだけ。元の画像の設定は変えない)
                    ti.textureType = TextureImporterType.Default;
                    ti.npotScale = TextureImporterNPOTScale.None;
                    ti.maxTextureSize = 4096;
                    ti.textureCompression = TextureImporterCompression.Uncompressed;
                    ti.wrapMode = TextureWrapMode.Clamp;
                    ti.SaveAndReimport();
                }
            }
            tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (tex == null) problem = Path.GetFileName(raw) + " を画像として読み込めませんでした。";
            return tex;
        }

        // ---- 共通 ----------------------------------------------------------------

        /// <summary>絶対パスや Assets/… を、プロジェクト内のパス(Assets/…)にする。外なら null</summary>
        public static string ToProjectPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string p = path.Replace('\\', '/');
            if (p.StartsWith("Assets/", StringComparison.Ordinal) || p.StartsWith("Packages/", StringComparison.Ordinal)) return p;
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "..")).Replace('\\', '/').TrimEnd('/') + "/";
            if (p.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                string rel = p.Substring(root.Length);
                if (rel.StartsWith("Assets/", StringComparison.Ordinal)) return rel;
            }
            return null;
        }

        static string CopyIntoProject(string file, string folder)
        {
            try
            {
                EnsureFolder(folder);
                string dst = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + SafeName(Path.GetFileNameWithoutExtension(file)) + Ext(file));
                File.Copy(file, Path.GetFullPath(dst));
                AssetDatabase.ImportAsset(dst, ImportAssetOptions.ForceSynchronousImport);
                return dst;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AvatarPhotoStudio] コピーに失敗しました: " + ex.Message);
                return null;
            }
        }

        public static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            string parent = Path.GetDirectoryName(folder).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }

        static string SafeName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.Trim().Trim('.');
            return string.IsNullOrEmpty(name) ? "pose" : name;
        }
    }
}
