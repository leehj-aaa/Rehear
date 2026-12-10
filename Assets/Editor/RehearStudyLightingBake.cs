using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

[InitializeOnLoad]
internal static class RehearStudyLightingBake
{
    private const string Request = "Temp/RehearStudyFullLighting.request";
    private const string Report = "Temp/RehearStudyLightingBake.txt";
    private const string StudyScene = "Assets/01_Scene/Scene_Study.unity";
    private const string TutorialScene = "Assets/01_Scene/Scene_00_5_Tutorial.unity";
    private const string PresentationLighting = "Assets/Settings/PresentationRoom/Presentation Room Lighting.lighting";
    private static readonly Queue<string> pendingScenes = new Queue<string>();
    private static string bakingScene;
    private static bool baking;
    private static bool bakeCompleted;
    private static double nextProgress;

    static RehearStudyLightingBake()
    {
        EditorApplication.update += Tick;
        Lightmapping.bakeCompleted += () => bakeCompleted = true;
    }

    private static void Tick()
    {
        if (EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode)
            return;

        try
        {
            if (!baking)
            {
                if (Lightmapping.isRunning || !File.Exists(Request)) return;
                var command = File.ReadAllText(Request).Trim();
                File.Delete(Request);
                File.WriteAllText(Report, string.Empty);
                if (SceneManager.sceneCount != 1 || SceneManager.GetActiveScene().isDirty)
                    throw new InvalidOperationException("Save the open scene before starting the lighting bake.");
                pendingScenes.Clear();
                pendingScenes.Enqueue(TutorialScene);
                if (command == "study")
                {
                    pendingScenes.Enqueue("Assets/01_Scene/Scene_02_Presentation.unity");
                    pendingScenes.Enqueue("Assets/01_Scene/Scene_02_Presentation_Random.unity");
                }
                StartBake();
                return;
            }

            if (Lightmapping.isRunning)
            {
                if (EditorApplication.timeSinceStartup >= nextProgress)
                {
                    Log($"PROGRESS {Path.GetFileNameWithoutExtension(bakingScene)} {Lightmapping.buildProgress:P0}");
                    nextProgress = EditorApplication.timeSinceStartup + 15;
                }
                return;
            }

            CompleteBake();
        }
        catch (Exception error)
        {
            Log("FAIL " + error.Message);
            baking = false;
            pendingScenes.Clear();
            Debug.LogException(error);
        }
    }

    private static void StartBake()
    {
        var scene = SceneManager.GetActiveScene();
        bakingScene = pendingScenes.Dequeue();
        if (scene.path != bakingScene) scene = EditorSceneManager.OpenScene(bakingScene);
        var settings = AssetDatabase.LoadAssetAtPath<LightingSettings>(PresentationLighting);
        if (!settings) throw new InvalidOperationException("Could not load the presentation lighting settings.");

        if (bakingScene != TutorialScene)
        {
            var layout = scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<ConferenceSeatLayout>(true)).Single();
            layout.SetSeatCount(layout.SeatCount);
            Log($"LAYOUT {scene.name} seats={layout.ActiveSeats.Length}");
        }
        Lightmapping.lightingSettings = settings;
        var existingData = AssetDatabase.GetAssetPath(Lightmapping.lightingDataAsset);
        if (!string.IsNullOrEmpty(existingData) && !existingData.StartsWith(Path.ChangeExtension(bakingScene, null) + "/", StringComparison.Ordinal))
            Lightmapping.lightingDataAsset = null;
        baking = true;
        bakeCompleted = false;
        nextProgress = EditorApplication.timeSinceStartup + 15;
        if (!Lightmapping.BakeAsync()) throw new InvalidOperationException($"Unity could not start baking {scene.name}.");
        Log($"START {scene.name} settings={AssetDatabase.GetAssetPath(settings)}");
    }

    private static void CompleteBake()
    {
        var scene = SceneManager.GetActiveScene();
        if (scene.path != bakingScene || !bakeCompleted)
            throw new InvalidOperationException($"Bake was interrupted for {bakingScene}.");

        var data = AssetDatabase.GetAssetPath(Lightmapping.lightingDataAsset);
        var maps = LightmapSettings.lightmaps;
        int mappedRenderers = scene.GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<MeshRenderer>(true))
            .Count(renderer => renderer.lightmapIndex >= 0 && renderer.lightmapIndex < maps.Length);
        var expectedFolder = Path.ChangeExtension(scene.path, null) + "/";
        if (!data.StartsWith(expectedFolder, StringComparison.Ordinal) || maps.Length == 0 ||
            maps.Any(map => !map.lightmapColor) || mappedRenderers == 0)
            throw new InvalidOperationException($"Incomplete bake for {scene.name}: data={data}, maps={maps.Length}, renderers={mappedRenderers}.");

        if (!EditorSceneManager.SaveScene(scene)) throw new InvalidOperationException($"Could not save {scene.name}.");
        Log($"PASS {scene.name} maps={maps.Length} mappedRenderers={mappedRenderers} probes={LightmapSettings.lightProbes?.count ?? 0} data={data}");

        if (pendingScenes.Count != 0)
        {
            StartBake();
            return;
        }

        baking = false;
        EditorSceneManager.OpenScene(StudyScene);
        EditorApplication.ExecuteMenuItem("Window/General/Game");
        EditorApplication.delayCall += EditorApplication.EnterPlaymode;
        Log("COMPLETE. Opened experiment registration.");
    }

    private static void Log(string message) => File.AppendAllText(Report, $"{DateTime.Now:HH:mm:ss} {message}\n");
}
