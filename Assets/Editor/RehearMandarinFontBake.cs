using System;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;

internal static class RehearMandarinFontBake
{
    private const string Folder = "Assets/Resources/Study/Fonts/";
    private const string Output = Folder + "RehearMandarinUI.asset";
    private const string Translations = "Assets/Resources/Study/ChineseInterface.json";

    [Serializable] private sealed class Entry { public string text; }
    [Serializable] private sealed class Table { public Entry[] entries; }

    [InitializeOnLoadMethod]
    private static void ScheduleInitialBake()
    {
        EditorApplication.delayCall += () =>
        {
            if (!EditorApplication.isPlayingOrWillChangePlaymode && !AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(Output))
                Bake();
        };
    }

    [MenuItem("Rehear/Study/Bake Mandarin UI Font")]
    private static void Bake()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) return;
        var source = AssetDatabase.LoadAssetAtPath<Font>(Folder + "RehearMandarinSans.otf");
        var translations = AssetDatabase.LoadAssetAtPath<TextAsset>(Translations);
        if (!source || !translations) throw new InvalidOperationException("Mandarin font or translations are missing.");
        var table = JsonUtility.FromJson<Table>(translations.text);
        var characters = new string(string.Concat(table.entries.Select(e => e.text))
            .Concat("第轮演讲问题还剩次分钟人个0123456789")
            .Where(c => !char.IsControl(c)).Distinct().OrderBy(c => c).ToArray());
        var asset = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(Output);
        if (!asset)
        {
            asset = TMP_FontAsset.CreateFontAsset(source, 42, 5, GlyphRenderMode.SDFAA, 2048, 2048);
            if (!asset) throw new InvalidOperationException("Could not create Mandarin font asset.");
            asset.name = "RehearMandarinUI";
            AssetDatabase.CreateAsset(asset, Output);
        }
        asset.TryAddCharacters(characters, out var missing);
        if (!string.IsNullOrEmpty(missing))
            throw new InvalidOperationException("Mandarin UI glyphs missing: " + missing);
        foreach (var texture in asset.atlasTextures.Where(texture => texture))
        {
            if (!AssetDatabase.Contains(texture)) AssetDatabase.AddObjectToAsset(texture, asset);
            EditorUtility.SetDirty(texture);
        }
        if (!AssetDatabase.Contains(asset.material)) AssetDatabase.AddObjectToAsset(asset.material, asset);
        var settings = new SerializedObject(asset);
        var clearOnBuild = settings.FindProperty("m_ClearDynamicDataOnBuild");
        if (clearOnBuild != null)
        {
            clearOnBuild.boolValue = false;
            settings.ApplyModifiedPropertiesWithoutUndo();
        }
        EditorUtility.SetDirty(asset);
        EditorUtility.SetDirty(asset.material);
        AssetDatabase.SaveAssets();
        Debug.Log($"ReHear Mandarin UI bake complete: {characters.Length} requested characters, {asset.atlasTextureCount} atlases.");
    }
}
