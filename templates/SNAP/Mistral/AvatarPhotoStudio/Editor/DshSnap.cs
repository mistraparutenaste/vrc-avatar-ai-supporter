using System;
using System.IO;
using System.Linq;
using AvatarPhotoStudio.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using AvatarTarget = AvatarPhotoStudio.Editor.AvatarTarget;

namespace DSH.Editor
{
    // Runs in SNAP's editor-only assembly. No dependency from normal DSH helpers.
    public static class DshSnap
    {
        [Serializable] sealed class Request
        {
            public string scene = "", avatar = "", frame = "", background = "";
            public int width = 0, height = 0, pose = 0;
            public float yaw = 0;
        }

        [Serializable] sealed class Result
        {
            public string task = "Snap", image, avatar, pose, error, version = StudioInfo.Version;
            public bool ok;
            public int width, height;
        }

        public static void Capture()
        {
            string path = Environment.GetEnvironmentVariable("DSH_UNITY_RESULT_PATH");
            var result = new Result();
            try
            {
                var request = JsonUtility.FromJson<Request>(File.ReadAllText(
                    Environment.GetEnvironmentVariable("DSH_UNITY_REQUEST_PATH")));
                Shoot(request, result, Path.Combine(Path.GetDirectoryName(path), "photo.png"));
                result.ok = true;
            }
            catch (Exception ex)
            {
                result.error = ex.Message;
                Debug.LogException(ex);
            }
            File.WriteAllText(path, JsonUtility.ToJson(result, true));
        }

        static string Hierarchy(Transform t) => t.parent ? Hierarchy(t.parent) + "/" + t.name : t.name;

        static void Shoot(Request r, Result result, string file)
        {
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null)
                throw new InvalidOperationException("SNAP requires the Built-in Render Pipeline.");
            var scene = EditorSceneManager.OpenScene(r.scene, OpenSceneMode.Single);
            var targets = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Animator>())
                .Select(a => AvatarTarget.From(a.gameObject)).Where(t => t.IsValid).ToArray();
            var matches = targets.Where(t => string.IsNullOrEmpty(r.avatar) || t.Root.name == r.avatar ||
                Hierarchy(t.Root.transform) == r.avatar).ToArray();
            if (matches.Length != 1)
                throw new InvalidOperationException("Specify one active Humanoid with --avatar. Candidates: " +
                    string.Join(", ", targets.Take(30).Select(t => Hierarchy(t.Root.transform))));
            result.avatar = Hierarchy(matches[0].Root.transform);
            using (var studio = new StudioSceneManager())
            {
                if (!studio.Build(matches[0])) throw new InvalidOperationException("Could not build the preview scene.");
                if (r.pose != 0)
                {
                    var poses = new PoseLibrary();
                    poses.SetFolder(CameraPresetStore.BundledPosesFolder());
                    var pose = poses.All.Single(p => p.Name.StartsWith(r.pose.ToString("00") + "_"));
                    if (!new PoseApplier(studio).Apply(pose.Clip, 0f, out string reason))
                        throw new InvalidOperationException(reason);
                    result.pose = pose.Name;
                }
                bool alpha = r.background == "transparent";
                var settings = new StudioSettings { Width = r.width, Height = r.height,
                    Background = alpha ? BackgroundMode.Transparent : BackgroundMode.SolidColor };
                if (!alpha && !ColorUtility.TryParseHtmlString(r.background, out settings.BackgroundColor))
                    throw new InvalidOperationException("Invalid background.");
                settings.ApplyCleanDefaultLighting();
                var camera = studio.Camera;
                var orbit = new OrbitCameraController();
                if (!orbit.Frame(studio.Clone.Target, (FramingPreset)Enum.Parse(typeof(FramingPreset), r.frame),
                        camera.fieldOfView, settings.OutputAspect))
                    throw new InvalidOperationException("Could not frame the avatar.");
                orbit.Yaw += r.yaw;
                orbit.ApplyTo(camera.transform);
                Texture2D tex = null;
                try
                {
                    using (studio.BeginRender(settings, orbit.Pivot, settings.OutputAspect))
                        tex = ScreenshotCapturer.Render(camera, r.width, r.height, 1, alpha);
                    byte[] png = tex.EncodeToPNG();
                    if (!tex.LoadImage(png) || tex.width != r.width || tex.height != r.height)
                        throw new InvalidDataException("PNG round-trip failed.");
                    var pixels = tex.GetPixels32();
                    if (!pixels.Any(p => p.a > 0) || pixels.All(p => p.Equals(pixels[0])))
                        throw new InvalidDataException("Blank render. Check the mesh and framing.");
                    using (var output = File.Open(file, FileMode.CreateNew, FileAccess.Write))
                        output.Write(png, 0, png.Length);
                    result.image = file;
                    result.width = tex.width;
                    result.height = tex.height;
                }
                finally { if (tex) UnityEngine.Object.DestroyImmediate(tex); }
            }
        }
    }
}
