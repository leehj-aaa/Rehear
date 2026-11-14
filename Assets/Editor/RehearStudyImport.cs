using System;
using System.IO;
using System.Linq;
using Rehear.Evc.Presentation;
using UnityEditor;
using UnityEngine;

internal static class RehearStudyImport
{
    [MenuItem("Rehear/Study/Import PDF into Deck 1")]
    private static void ImportDeck1() => Import("deck1");

    [MenuItem("Rehear/Study/Import PDF into Deck 2")]
    private static void ImportDeck2() => Import("deck2");

    [MenuItem("Rehear/Study/Open Logs Folder")]
    private static void OpenLogsFolder()
    {
        Directory.CreateDirectory(StudyRecorder.Root);
        EditorUtility.RevealInFinder(StudyRecorder.Root);
    }

    [MenuItem("Rehear/Study/Export Logs to CSV")]
    private static void ExportLogs()
    {
        var output = EditorUtility.OpenFolderPanel("Choose a folder for the CSV files", "", "");
        if (string.IsNullOrEmpty(output)) return;
        try
        {
            StudyPdfImport.RunPython(StudyLauncher.ExportScriptPath, StudyRecorder.Root, "--out", output);
            EditorUtility.RevealInFinder(output);
        }
        catch (Exception exception)
        {
            EditorUtility.DisplayDialog("Study logs", exception.Message, "OK");
        }
    }

    private static void Import(string field)
    {
        var launcher = UnityEngine.Object.FindFirstObjectByType<StudyLauncher>();
        if (!launcher || EditorApplication.isPlayingOrWillChangePlaymode)
        {
            EditorUtility.DisplayDialog("Study slides", "Open Scene_Study in Edit Mode first.", "OK");
            return;
        }

        var pdf = EditorUtility.OpenFilePanel("Choose the presentation PDF", "", "pdf");
        if (string.IsNullOrEmpty(pdf)) return;
        var id = Guid.NewGuid().ToString("N");
        var staging = Path.GetFullPath(Path.Combine("Temp", "study-pdf-" + id));
        var destination = "Assets/StudySlides/" + id;
        try
        {
            var pages = StudyPdfImport.Render(pdf, staging);
            Directory.CreateDirectory("Assets/StudySlides");
            Directory.Move(staging, destination);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            var textures = pages.Select(path => AssetDatabase.LoadAssetAtPath<Texture2D>(
                destination + "/" + Path.GetFileName(path))).ToArray();
            if (textures.Length == 0 || textures.Any(texture => !texture))
                throw new InvalidOperationException("Unity could not load the rendered pages.");

            var serialized = new SerializedObject(launcher);
            var deck = serialized.FindProperty(field);
            deck.arraySize = textures.Length;
            for (int i = 0; i < textures.Length; i++) deck.GetArrayElementAtIndex(i).objectReferenceValue = textures[i];
            serialized.ApplyModifiedProperties();
            Selection.activeGameObject = launcher.gameObject;
        }
        catch (Exception exception)
        {
            EditorUtility.DisplayDialog("Study slides",
                "PDF import failed. Check the PDF and make sure Python with PyMuPDF is available.\n\n" +
                exception.Message, "OK");
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

}
