using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace DSH.Editor
{
    /// <summary>Match the lighting of an avatar without inheriting its textures or render state.</summary>
    internal static class DshAccessoryStyle
    {
        // Reuse DshMaterialEdit for type and keyword handling. Only transfer lighting-related values.
        private static readonly string[] Lighting = {
            "_UseShadow", "_ShadowStrength", "_ShadowColor", "_ShadowBorder", "_ShadowBlur",
            "_Shadow2ndColor", "_Shadow2ndBorder", "_Shadow2ndBlur",
            "_Shadow3rdColor", "_Shadow3rdBorder", "_Shadow3rdBlur",
            "_ShadowBorderColor", "_ShadowBorderRange", "_ShadowMainStrength", "_ShadowEnvStrength",
            "_AsUnlit", "_LightMinLimit", "_LightMaxLimit", "_MonochromeLighting",
            "_UseRim", "_RimColor", "_RimBorder", "_RimBlur", "_RimFresnelPower", "_RimEnableLighting",
            "_OutlineColor", "_OutlineWidth", "_LightingShadowColor", "_LightingMinLightBrightness",
            "_LightingCap", "_EnableOutlines", "_LineColor", "_LineWidth", "_OutlineTintMix",
            "_EnableRimLighting", "_RimLightColor", "_RimWidth", "_RimStrength"
        };

        private static bool Visible(Renderer renderer, GameObject avatar, List<GameObject> ignored)
        {
            if (!renderer.enabled || !(renderer is MeshRenderer || renderer is SkinnedMeshRenderer)) return false;
            // The root can be inactive while the capture helper prepares a copy.
            for (var t = renderer.transform; t != null && t != avatar.transform; t = t.parent)
                if (!t.gameObject.activeSelf || ignored.Contains(t.gameObject) ||
                    t.name.StartsWith(DshAccessory.HolderPrefix, StringComparison.Ordinal)) return false;
            return true;
        }

        private static bool Compatible(Material mat)
        {
            if (mat == null || mat.shader == null || !mat.HasProperty("_Color") ||
                DshAvatarScene.IsLocked(mat.shader) || mat.renderQueue >= 2450 ||
                mat.GetTag("RenderType", false, "Opaque") != "Opaque") return false;
            string shader = mat.shader.name;
            // Never select a transparent, stencil, fur, refraction or multi-pass variant by accident.
            if (DshAvatarScene.ShaderFamily(mat.shader) == "lilToon")
                return shader == "lilToon" || shader == "Hidden/lilToonOutline" ||
                       shader == "Hidden/lilToonLite" || shader == "Hidden/lilToonLiteOutline";
            return DshAvatarScene.ShaderFamily(mat.shader) == "Poiyomi" &&
                   (!mat.HasProperty("_Mode") || mat.GetFloat("_Mode") == 0);
        }

        private static Material Select(GameObject avatar, string style, List<GameObject> ignored)
        {
            var slots = avatar.GetComponentsInChildren<Renderer>(true)
                .Where(r => Visible(r, avatar, ignored)).SelectMany(r => r.sharedMaterials)
                .Where(Compatible).ToArray();
            if (style != "auto")
                return slots.FirstOrDefault(m => AssetDatabase.GetAssetPath(m) == style)
                    ?? throw new InvalidOperationException($"'{style}' must be an opaque supported material on a visible avatar mesh.");

            // Count slots, not triangles. Prefer the most common shader in the winning family.
            var family = slots.GroupBy(m => DshAvatarScene.ShaderFamily(m.shader))
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).FirstOrDefault();
            if (family == null) return null;
            return family.GroupBy(m => m.shader).OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key.name, StringComparer.Ordinal).First()
                .GroupBy(m => m).OrderByDescending(g => g.Count())
                .ThenBy(g => AssetDatabase.GetAssetPath(g.Key), StringComparer.Ordinal)
                .ThenBy(g => g.Key.name, StringComparer.Ordinal).First().Key;
        }

        private static DshMaterialEdit.Edit[] Read(Material source)
        {
            var kinds = DshMaterialEdit.AllowedFor(source.shader);
            var edits = new List<DshMaterialEdit.Edit>();
            foreach (var key in Lighting)
            {
                if (!kinds.TryGetValue(key, out var kind) || !source.HasProperty(key)) continue;
                int index = source.shader.FindPropertyIndex(key);
                if (index < 0) continue;
                var type = source.shader.GetPropertyType(index);
                if (kind == "color" && type == ShaderPropertyType.Color)
                {
                    var c = source.GetColor(key);
                    edits.Add(new DshMaterialEdit.Edit { property = key, kind = kind, x = c.r, y = c.g, z = c.b, w = c.a });
                }
                else if (kind != "color" && (type == ShaderPropertyType.Float || type == ShaderPropertyType.Range ||
                                            type == ShaderPropertyType.Int))
                    edits.Add(new DshMaterialEdit.Edit { property = key, kind = kind,
                        x = type == ShaderPropertyType.Int ? source.GetInteger(key) : source.GetFloat(key) });
            }
            return edits.ToArray();
        }

        private static Material Styled(Material original, Material reference, DshMaterialEdit.Edit[] edits,
                                       string folder, bool save)
        {
            var color = original.GetColor("_Color");
            var signature = AssetDatabase.GetAssetPath(reference.shader) + "|" + reference.shader.name + "|" +
                JsonUtility.ToJson(color) + "|" + string.Join("|", edits.Select(e => JsonUtility.ToJson(e)));
            // Never overwrite materials: a different palette or avatar style gets its own asset.
            var name = "DSHStyle_" + Hash128.Compute(signature);
            var path = folder + "/" + name + ".mat";
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing != null)
            {
                if (existing.shader != reference.shader || existing.GetColor("_Color") != color)
                    throw new InvalidOperationException($"Modified material at '{path}'. Move it aside and retry.");
                return existing;
            }
            if (File.Exists(path) || File.Exists(path + ".meta"))
                throw new InvalidOperationException($"Cannot safely create '{path}'.");
            var material = new Material(reference.shader) { name = name };
            material.SetColor("_Color", color);
            DshMaterialEdit.Apply(material, edits);
            if (save) AssetDatabase.CreateAsset(material, path);
            return material;
        }

        // Called for the render copy, the saved instance and the verification reload.
        public static bool Apply(GameObject avatar, GameObject item, GameObject asset, string name,
                                 string style, List<GameObject> ignored, bool save, Dictionary<string, object> result)
        {
            var folder = "Assets/DSH/Accessories/" + name;
            if (save && (!AssetDatabase.IsValidFolder(folder) || name.Contains("/") || name.Contains("\\")))
                throw new InvalidOperationException("A managed accessory recipe folder is required.");
            var reference = style == "original" ? null : Select(avatar, style, ignored);
            var edits = reference != null ? Read(reference) : Array.Empty<DshMaterialEdit.Edit>();
            var report = new Dictionary<string, object> {
                { "mode", style }, { "shader", reference == null ? "original" : reference.shader.name },
                { "reference", reference == null ? "" : AssetDatabase.GetAssetPath(reference) },
                { "properties", edits.Select(e => e.property).ToArray() }
            };
            result["materialStyle"] = report;
            if (reference == null && style == "auto")
                report["warning"] = "No compatible visible opaque toon material. Using the model's original materials.";

            var changed = false;
            int slots = 0;
            var cache = new Dictionary<Material, Material>();
            foreach (var renderer in item.GetComponentsInChildren<Renderer>(true))
            {
                var relative = AnimationUtility.CalculateTransformPath(renderer.transform, item.transform);
                var source = (relative == "" ? asset.transform : asset.transform.Find(relative))?.GetComponent<Renderer>();
                if (source == null) throw new InvalidOperationException($"No model renderer for '{relative}'.");
                var materials = source.sharedMaterials;
                for (int i = 0; i < materials.Length; i++)
                {
                    var original = materials[i];
                    if (original == null || original.shader == null || original.shader.name == "Hidden/InternalErrorShader")
                        throw new InvalidOperationException("Missing original material or shader.");
                    if (reference == null) continue;
                    if (original.shader.name != "Standard" || original.mainTexture != null || original.renderQueue >= 2450)
                        throw new InvalidOperationException("Styling expects untextured, opaque Standard slots. Use materialStyle original.");
                    if (!cache.TryGetValue(original, out var styled))
                        cache[original] = styled = Styled(original, reference, edits, folder, save);
                    materials[i] = styled;
                    slots++;
                }
                if (renderer.sharedMaterials.SequenceEqual(materials)) continue;
                renderer.sharedMaterials = materials;
                if (save)
                {
                    EditorUtility.SetDirty(renderer);
                    if (PrefabUtility.IsPartOfPrefabInstance(renderer))
                        PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
                }
                changed = true;
            }
            report["styledSlots"] = slots;
            return changed;
        }
    }
}
