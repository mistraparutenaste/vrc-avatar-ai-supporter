using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace DSH.Editor
{
    // Data only. Reimporting a .dshmesh never runs the Python source.
    [ScriptedImporter(1, "dshmesh")]
    public sealed class DshMeshImporter : ScriptedImporter
    {
        [Serializable]
        private class Model
        {
            public int version;
            public Part[] parts;
        }

        [Serializable]
        private class Part
        {
            public float[] xyz;
            public int[] triangles;
            public string color;
        }

        private static bool Valid(float x) => Mathf.Abs(x) <= 10f;

        public override void OnImportAsset(AssetImportContext ctx)
        {
            if (new FileInfo(ctx.assetPath).Length > 16 * 1024 * 1024)
                throw new InvalidDataException("DSH mesh exceeds 16 MiB.");
            var model = JsonUtility.FromJson<Model>(File.ReadAllText(ctx.assetPath));
            if (model == null || model.version != 1 || model.parts == null ||
                model.parts.Length < 1 || model.parts.Length > 16)
                throw new InvalidDataException("Expected a version 1 DSH mesh with 1–16 parts.");

            var vertices = new List<Vector3>();
            var colors = new Color[model.parts.Length];
            int indices = 0;
            for (int i = 0; i < model.parts.Length; ++i)
            {
                var p = model.parts[i];
                if (p == null || p.xyz == null || p.xyz.Length < 9 || p.xyz.Length % 3 != 0 ||
                    p.triangles == null || p.triangles.Length < 3 || p.triangles.Length % 3 != 0 ||
                    p.color == null || p.color.Length != 7 || p.color[0] != '#' ||
                    !ColorUtility.TryParseHtmlString(p.color, out colors[i]))
                    throw new InvalidDataException($"Invalid DSH mesh part {i}.");
                int offset = vertices.Count;
                indices += p.triangles.Length;
                if (offset + p.xyz.Length / 3 > 65535 || indices > 131072 * 3)
                    throw new InvalidDataException("DSH mesh exceeds vertex or triangle limit.");
                for (int j = 0; j < p.xyz.Length; j += 3)
                {
                    if (!Valid(p.xyz[j]) || !Valid(p.xyz[j+1]) || !Valid(p.xyz[j+2]))
                        throw new InvalidDataException("Coordinate outside ±10 metres.");
                    vertices.Add(new Vector3(p.xyz[j], p.xyz[j+1], p.xyz[j+2]));
                }
                for (int j = 0; j < p.triangles.Length; ++j)
                {
                    if (p.triangles[j] < 0 || p.triangles[j] >= p.xyz.Length / 3)
                        throw new InvalidDataException($"Invalid vertex index in part {i}.");
                    p.triangles[j] += offset;
                }
            }

            var shader = Shader.Find("Standard");
            if (shader == null) throw new InvalidOperationException("Standard shader is missing.");
            string name = Path.GetFileNameWithoutExtension(ctx.assetPath);
            var mesh = new Mesh { name = name };
            mesh.SetVertices(vertices);
            mesh.subMeshCount = model.parts.Length;
            var materials = new Material[model.parts.Length];
            for (int i = 0; i < materials.Length; ++i)
            {
                mesh.SetTriangles(model.parts[i].triangles, i, false);
                materials[i] = new Material(shader) { name = $"{name}_{i}", color = colors[i] };
                ctx.AddObjectToAsset($"material_{i}", materials[i]);
            }
            mesh.RecalculateBounds();
            mesh.RecalculateNormals();
            ctx.AddObjectToAsset("mesh", mesh);
            var root = new GameObject(name);
            root.AddComponent<MeshFilter>().sharedMesh = mesh;
            root.AddComponent<MeshRenderer>().sharedMaterials = materials;
            ctx.AddObjectToAsset("root", root);
            ctx.SetMainObject(root);
        }
    }
}
