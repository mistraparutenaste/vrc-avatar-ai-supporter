using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace DSH.Editor
{
    // Batch-only. Load saved objects and inspect serialized references without applying changes.
    public static class DshVerify
    {
        [Serializable] sealed class Request { public string[] files = null; }
        [Serializable] sealed class Result { public bool ok; public string task = "Verify", error; }

        public static void Run()
        {
            var result = new Result();
            try
            {
                var request = JsonUtility.FromJson<Request>(File.ReadAllText(
                    Environment.GetEnvironmentVariable("DSH_UNITY_REQUEST_PATH")));
                foreach (string file in request.files)
                {
                    if (file.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                    {
                        var scene = EditorSceneManager.OpenScene(file, OpenSceneMode.Single);
                        if (!scene.IsValid() || !scene.isLoaded) throw new InvalidDataException(file);
                        foreach (var root in scene.GetRootGameObjects()) InspectTree(file, root);
                    }
                    else
                    {
                        var asset = AssetDatabase.LoadMainAssetAtPath(file);
                        if (!asset) throw new InvalidDataException("Failed to load " + file);
                        if (asset is GameObject root) InspectTree(file, root);
                        else Inspect(file, asset);
                    }
                }
                result.ok = true;
            }
            catch (Exception ex) { result.error = ex.Message; }
            File.WriteAllText(Environment.GetEnvironmentVariable("DSH_UNITY_RESULT_PATH"), JsonUtility.ToJson(result));
        }

        static void InspectTree(string file, GameObject root)
        {
            foreach (var component in root.GetComponentsInChildren<Component>(true))
            {
                if (!component) throw new InvalidDataException(file + ": missing script under " + root.name);
                Inspect(file, component);
            }
        }

        static void Inspect(string file, UnityEngine.Object obj)
        {
            using (var serialized = new SerializedObject(obj))
            {
                var prop = serialized.GetIterator();
                // SerializeReference graphs can contain cycles. Visit each managed object once.
                var seen = new HashSet<long>();
                bool descend = true;
                while (prop.Next(descend))
                {
                    descend = prop.propertyType == SerializedPropertyType.Generic ||
                        (prop.propertyType == SerializedPropertyType.ManagedReference && seen.Add(prop.managedReferenceId));
                    if (prop.propertyType == SerializedPropertyType.ObjectReference &&
                        !prop.objectReferenceValue && prop.objectReferenceInstanceIDValue != 0)
                        throw new InvalidDataException(file + ": missing reference at " + obj.name + "." + prop.propertyPath);
                }
            }
        }
    }
}
