using System;
using System.Collections.Generic;
using System.IO;
using DSH.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class CheckStyle
{
    private const string Folder = "Assets/DSH/Accessories/Bow";
    private const string Ref = "Assets/Cloth.mat";
    private const string ScenePath = "Assets/Test.unity";

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new Exception("Style check failed: " + message);
    }

    // Optional local evidence for comparing the two states with identical lighting.
    static void Render(string label)
    {
        var output = Environment.GetEnvironmentVariable("DSH_TEST_STYLE_OUTPUT");
        if (string.IsNullOrEmpty(output)) return;
        var camera = new GameObject("Camera").AddComponent<Camera>();
        camera.transform.position = new Vector3(.035f, .003f, .32f);
        camera.transform.LookAt(new Vector3(0, -.023f, 0));
        camera.orthographic = true;
        camera.orthographicSize = .061f;
        camera.nearClipPlane = .01f;
        camera.farClipPlane = 1f;
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = new Color(.38f, .43f, .53f);
        var light = new GameObject("Key").AddComponent<Light>();
        light.type = LightType.Directional;
        light.transform.forward = new Vector3(-.6f, -.7f, -.5f);
        light.intensity = 1.05f;
        var texture = RenderTexture.GetTemporary(1024, 768, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default, 4);
        var previous = RenderTexture.active;
        var frame = new Texture2D(1024, 768, TextureFormat.RGB24, false);
        camera.targetTexture = texture;
        camera.Render();
        RenderTexture.active = texture;
        frame.ReadPixels(new Rect(0, 0, 1024, 768), 0, 0);
        frame.Apply();
        RenderTexture.active = previous;
        File.WriteAllBytes(Path.Combine(output, label + ".png"), frame.EncodeToPNG());
        camera.targetTexture = null;
        RenderTexture.ReleaseTemporary(texture);
        UnityEngine.Object.DestroyImmediate(frame);
        UnityEngine.Object.DestroyImmediate(camera.gameObject);
        UnityEngine.Object.DestroyImmediate(light.gameObject);
    }

    public static void Run()
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        var avatar = new GameObject("Avatar");
        var holder = new GameObject(DshAccessory.HolderPrefix + "Bow");
        holder.transform.SetParent(avatar.transform);
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/DSH/Models/HeartBow.dshmesh");
        var item = (GameObject)PrefabUtility.InstantiatePrefab(asset, holder.transform);
        var original = asset.GetComponent<Renderer>().sharedMaterials;
        var output = new Dictionary<string, object>();
        bool Match(string style, bool save) => DshAccessoryStyle.Apply(
            avatar, item, asset, "Bow", style, new List<GameObject>(), save, output);
        Require(!Match("auto", false), "no shader should keep the original");
        Render("Standard");
        var shirt = new GameObject("Cloth");
        shirt.transform.SetParent(avatar.transform);
        var shader = Shader.Find("Hidden/lilToonOutline");
        Require(shader != null, "lilToon package unavailable");
        var cloth = new Material(shader);
        cloth.SetColor("_Color", Color.green);
        cloth.SetFloat("_UseShadow", 1);
        cloth.SetFloat("_ShadowStrength", .63f);
        cloth.SetFloat("_OutlineWidth", .042f);
        cloth.SetFloat("_UseRim", 1);
        cloth.SetFloat("_UseEmission", 1);
        cloth.SetTexture("_MainTex", Texture2D.blackTexture);
        AssetDatabase.CreateAsset(cloth, Ref);
        shirt.AddComponent<MeshRenderer>().sharedMaterial = cloth;
        var ignored = new GameObject("Inactive");
        ignored.transform.SetParent(avatar.transform);
        var other = new Material(Shader.Find("lilToon"));
        AssetDatabase.CreateAsset(other, "Assets/Other.mat");
        ignored.AddComponent<MeshRenderer>().sharedMaterials = new[] { other, other, other };
        ignored.SetActive(false);
        var transparent = new GameObject("Transparent");
        transparent.transform.SetParent(avatar.transform);
        var glass = new Material(other) { renderQueue = 3000 };
        AssetDatabase.CreateAsset(glass, "Assets/Glass.mat");
        transparent.AddComponent<MeshRenderer>().sharedMaterials = new[] { glass, glass, glass };
        Require(Match("auto", false), "preview");
        Require(Directory.GetFiles(Folder, "*.mat").Length == 0, "capture wrote assets");
        void CheckSlots()
        {
            var slots = item.GetComponent<Renderer>().sharedMaterials;
            Require(slots.Length == 3, "material count");
            for (int i = 0; i < slots.Length; ++i)
            {
                var m = slots[i];
                Require(m != cloth && m.shader == shader, "shader");
                Require(m.GetColor("_Color") == original[i].GetColor("_Color"), "palette");
                Require(Mathf.Approximately(m.GetFloat("_ShadowStrength"), .63f), "shadow");
                Require(Mathf.Approximately(m.GetFloat("_OutlineWidth"), .042f), "outline");
                Require(m.GetFloat("_UseRim") == 1 && m.GetFloat("_UseEmission") == 0, "rim or emission");
                Require(m.GetTexture("_MainTex") == null, "borrowed texture");
            }
        }
        CheckSlots();
        Require(Match(Ref, true), "apply");
        CheckSlots();
        Require(EditorSceneManager.SaveScene(avatar.scene, ScenePath), "saving");
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        avatar = EditorSceneManager.OpenScene(ScenePath).GetRootGameObjects()[0];
        item = avatar.transform.Find(DshAccessory.HolderPrefix + "Bow").GetChild(0).gameObject;
        CheckSlots();
        Render("lilToon");
        Require(!Match("auto", true), "re-apply after reload");
        Require(Directory.GetFiles(Folder, "*.mat").Length == 3, "cache");
        Require(Match("original", true), "reset");
        Require(item.GetComponent<Renderer>().sharedMaterials[0] == original[0], "restored");
        Require(cloth.GetColor("_Color") == Color.green && cloth.GetFloat("_UseEmission") == 1, "source modified");
        Require(asset.GetComponent<Renderer>().sharedMaterial.shader.name == "Standard", "model modified");
        Debug.Log("DSH verified material matching");
    }
}
