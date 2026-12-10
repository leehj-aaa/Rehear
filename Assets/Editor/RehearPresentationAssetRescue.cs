using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

[InitializeOnLoad]
internal static class RehearPresentationAssetRescue
{
    private const string Request = "Temp/RehearPresentationAssetRescue.request";
    private const string Report = "Temp/RehearPresentationAssetRescue.txt";
    private const string Manifest = "Temp/RehearPresentationTextureDependencies.txt";
    private static readonly Regex TextureGuid = new(@"- (_\w+):\s*m_Texture:\s*\{fileID:\s*-?\d+,\s*guid:\s*([0-9a-f]{32})", RegexOptions.Compiled);
    private static readonly string[] Scenes =
    {
        "Assets/01_Scene/Scene_02_Presentation.unity",
        "Assets/01_Scene/Scene_02_Presentation_Random.unity"
    };
    static RehearPresentationAssetRescue()
    {
        EditorApplication.update += RunWhenReady;
    }

    private static void RunWhenReady()
    {
        if (!File.Exists(Request) || !File.Exists(Manifest) || EditorApplication.isPlayingOrWillChangePlaymode ||
            EditorApplication.isUpdating || EditorApplication.isCompiling || AssetDatabase.IsAssetImportWorkerProcess()) return;
        bool verifyOnly = File.ReadAllText(Request).Trim() == "verify";
        File.Delete(Request);
        var report = new List<string> { DateTime.Now.ToString("O") };
        try
        {
            var actors = Directory.GetFiles("Assets/03_Prefabs/Audience/Presentation", "Aud_*.prefab")
                .Select(path => path.Replace('\\', '/')).OrderBy(path => path).ToArray();
            var props = Directory.GetFiles("Assets/Resources/AudienceProps", "*.prefab", SearchOption.AllDirectories)
                .Select(path => path.Replace('\\', '/'));
            var dependencies = AssetDatabase.GetDependencies(Scenes.Concat(actors).Concat(props).ToArray(), true);
            var materials = dependencies.Where(path => path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase) && File.Exists(path)).ToArray();
            var images = new HashSet<string>(File.ReadAllLines(Manifest).Where(path => path.Length > 0), StringComparer.OrdinalIgnoreCase);
            foreach (string dependency in dependencies)
                if (AssetImporter.GetAtPath(dependency) is TextureImporter) images.Add(dependency);

            var materialTextures = new Dictionary<string, List<(string Property, string Path)>>();
            foreach (string path in materials)
            {
                var sources = new List<(string Property, string Path)>();
                foreach (Match link in TextureGuid.Matches(File.ReadAllText(path)))
                {
                    string texturePath = AssetDatabase.GUIDToAssetPath(link.Groups[2].Value);
                    if (string.IsNullOrWhiteSpace(texturePath))
                    {
                        report.Add($"UNRESOLVED GUID {link.Groups[2].Value} in {path}");
                        continue;
                    }
                    sources.Add((link.Groups[1].Value, texturePath));
                    if (AssetImporter.GetAtPath(texturePath) is TextureImporter) images.Add(texturePath);
                }
                materialTextures.Add(path, sources);
            }

            report.Add($"Candidates: {actors.Length} audience prefabs, {materials.Length} materials, {images.Count} visual textures.");
            var texturesMissing = new HashSet<string>(images.Where(path => !AssetDatabase.LoadAssetAtPath<Texture>(path)), StringComparer.OrdinalIgnoreCase);
            foreach (string path in texturesMissing.OrderBy(path => path)) report.Add("UNLOADED " + path);
            var invalidMaterials = materialTextures.Where(pair => MissingTextureSlot(pair.Key, pair.Value, report)).Select(pair => pair.Key).ToArray();
            File.WriteAllLines(Report, report);

            var reimportable = texturesMissing.Where(File.Exists).ToArray();
            if (!verifyOnly) Import(reimportable);
            var affectedMaterials = materialTextures.Where(pair => pair.Value.Any(link => texturesMissing.Contains(link.Path)))
                .Select(pair => pair.Key).Concat(invalidMaterials).Distinct().ToArray();
            if (!verifyOnly) Import(affectedMaterials);
            if (!verifyOnly) report.Add($"REIMPORTED {reimportable.Length} textures and {affectedMaterials.Length} dependent materials.");
            foreach (string path in images.OrderBy(path => path))
                if (!AssetDatabase.LoadAssetAtPath<Texture>(path)) report.Add("STILL UNLOADED " + path);
            foreach (var pair in materialTextures)
                MissingTextureSlot(pair.Key, pair.Value, report, "STILL ");

            foreach (string path in actors)
            {
                var actor = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (!actor)
                {
                    report.Add("MISSING PREFAB " + path);
                    continue;
                }
                var renderers = actor.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                foreach (var renderer in renderers)
                {
                    if (!renderer.sharedMesh) report.Add($"MISSING MESH {actor.name}/{renderer.name}");
                    foreach (var material in renderer.sharedMaterials)
                    {
                        if (!material || !material.shader)
                        {
                            report.Add($"MISSING MATERIAL {actor.name}/{renderer.name}");
                            continue;
                        }
                        if (material.name.IndexOf("Skin_Arm", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            material.name.IndexOf("SkinArm", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            var texture = material.shader.name.Contains("AutodeskInteractive") ? material.GetTexture("_MainTex") :
                                material.HasProperty("_BaseMap") ? material.GetTexture("_BaseMap") : material.mainTexture;
                            report.Add($"ARM {actor.name}/{renderer.name}: {material.name} => {(texture ? AssetDatabase.GetAssetPath(texture) + Sample(texture) : "MISSING BASE MAP")}");
                        }
                    }
                }
            }
            report.Add("AUDIT FINISHED");
        }
        catch (Exception error) { report.Add(error.ToString()); }
        finally { File.WriteAllLines(Report, report); }
    }

    private static bool MissingTextureSlot(string path, List<(string Property, string Path)> links, List<string> report, string prefix = "")
    {
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (!material)
        {
            report.Add(prefix + "UNLOADED MATERIAL " + path);
            return true;
        }
        bool missing = false;
        foreach (var link in links)
        {
            // URP Lit uses _BaseMap. _MainTex in an upgraded URP Lit asset is an unused legacy slot.
            if (link.Property == "_MainTex" && material.shader && material.shader.name == "Universal Render Pipeline/Lit") continue;
            if (!material.HasProperty(link.Property) || material.GetTexture(link.Property)) continue;
            report.Add($"{prefix}MISSING SLOT {path} {link.Property} => {link.Path}");
            missing = true;
        }
        return missing;
    }

    private static string Sample(Texture texture)
    {
        var target = RenderTexture.GetTemporary(12, 12, 0, RenderTextureFormat.ARGB32);
        var previous = RenderTexture.active;
        var sample = new Texture2D(12, 12, TextureFormat.RGBA32, false);
        try
        {
            Graphics.Blit(texture, target);
            RenderTexture.active = target;
            sample.ReadPixels(new Rect(0, 0, 12, 12), 0, 0);
            var colors = sample.GetPixels32();
            return $"; {texture.width}x{texture.height}; RGB {colors.Average(c => c.r):F0}/{colors.Average(c => c.g):F0}/{colors.Average(c => c.b):F0}; white {colors.Count(c => c.r >= 250 && c.g >= 250 && c.b >= 250)}/{colors.Length}";
        }
        finally
        {
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(target);
            UnityEngine.Object.DestroyImmediate(sample);
        }
    }

    private static void Import(string[] paths)
    {
        if (paths.Length == 0) return;
        AssetDatabase.StartAssetEditing();
        try
        {
            foreach (string path in paths)
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.DontDownloadFromCacheServer);
        }
        finally { AssetDatabase.StopAssetEditing(); }
    }
}
