using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Compilation;
using UnityEditor.SceneManagement;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

[InitializeOnLoad]
internal static class RehearOpenXRLoaderRecovery
{
    private const string RequestPath = "Temp/RehearOpenXRLoaderRecovery.request";
    private const string ReportPath = "Temp/RehearOpenXRLoaderRecovery.txt";
    private const string LoaderPath = "Packages/com.unity.xr.openxr/RuntimeLoaders/windows/x64/openxr_loader.dll";

    static RehearOpenXRLoaderRecovery() => EditorApplication.update += RepairWhenRequested;

    private static void RepairWhenRequested()
    {
        if (EditorApplication.isCompiling || EditorApplication.isUpdating ||
            EditorApplication.isPlayingOrWillChangePlaymode || !File.Exists(RequestPath)) return;

        var command = File.ReadAllText(RequestPath).Trim();
        File.Delete(RequestPath);
        if (command == "open-study")
        {
            if (EditorSceneManager.GetActiveScene().isDirty)
            {
                File.WriteAllText("Temp/RehearStudyOpening.txt", "BLOCKED: Unity has unsaved scene changes.");
                return;
            }
            EditorSceneManager.OpenScene("Assets/01_Scene/Scene_Study.unity");
            EditorApplication.ExecuteMenuItem("Window/General/Game");
            EditorApplication.delayCall += EditorApplication.EnterPlaymode;
            File.WriteAllText("Temp/RehearStudyOpening.txt", "Opened Scene_Study and requested Play.");
            return;
        }
        if (command == "restore-rendering")
        {
            const string compatibility = "URP_COMPATIBILITY_MODE";
            var symbols = PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.Standalone);
            var hasCompatibility = symbols.Split(';').Contains(compatibility);
            var enabled = GraphicsSettings.GetRenderPipelineSettings<RenderGraphSettings>()?.enableRenderCompatibilityMode;
            if (!hasCompatibility)
                PlayerSettings.SetScriptingDefineSymbols(NamedBuildTarget.Standalone, symbols + ";" + compatibility);
            else if (enabled != true)
                CompilationPipeline.RequestScriptCompilation();
            File.WriteAllText("Temp/RehearRenderingRecovery.txt", $"Standalone define present before request={hasCompatibility}; compatibility active before request={enabled}");
            return;
        }
        var diagnostics = new List<string>();
        try
        {
            AssetDatabase.ImportAsset(LoaderPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var importer = AssetImporter.GetAtPath(LoaderPath) as PluginImporter;
            var resolver = AppDomain.CurrentDomain.GetAssemblies()
                .Select(assembly => assembly.GetType("UnityEditor.XR.OpenXR.Features.OpenXRChooseRuntimeLibraries"))
                .FirstOrDefault(type => type != null);
            var helper = resolver?.Assembly.GetType("UnityEditor.XR.OpenXR.Features.FeatureHelpersInternal");
            var info = helper?.GetMethod("GetAllFeatureInfo")?.Invoke(null, new object[] { BuildTargetGroup.Standalone });
            var features = info?.GetType().GetField("Features")?.GetValue(info) as IEnumerable;
            foreach (PluginImporter candidate in PluginImporter.GetAllImporters())
            {
                if (candidate.assetPath.EndsWith("openxr_loader.dll", StringComparison.OrdinalIgnoreCase))
                    diagnostics.Add($"Candidate {candidate.GetCompatibleWithPlatform(BuildTarget.StandaloneWindows64)} {candidate.assetPath}");
            }
            if (features != null)
            {
                foreach (object entry in features)
                {
                    var path = entry.GetType().GetField("PluginPath")?.GetValue(entry) as string;
                    if (!string.IsNullOrEmpty(path) && !Path.GetDirectoryName(LoaderPath).Contains(path)) continue;
                    var feature = entry.GetType().GetField("Feature")?.GetValue(entry);
                    diagnostics.Add($"Rejecting feature {feature?.GetType().FullName}: '{path}'");
                }
            }
            var chooseLoader = resolver?.GetMethod("DefineEditorLoaderLibraryPath", BindingFlags.Public | BindingFlags.Static);
            var loader = chooseLoader?.Invoke(null, null) as string;
            var result = !string.IsNullOrWhiteSpace(loader) && File.Exists(loader) ? "PASS" : "FAIL";
            File.WriteAllText(ReportPath, $"{result}: importer={importer != null}, Win64={importer?.GetCompatibleWithPlatform(BuildTarget.StandaloneWindows64)}, selected={loader}");
        }
        catch (Exception error)
        {
            var importer = AssetImporter.GetAtPath(LoaderPath) as PluginImporter;
            File.WriteAllText(ReportPath, $"FAIL: importer={importer != null}, Win64={importer?.GetCompatibleWithPlatform(BuildTarget.StandaloneWindows64)}\n{error.GetBaseException()}");
        }
        File.AppendAllLines(ReportPath, diagnostics);
    }
}
