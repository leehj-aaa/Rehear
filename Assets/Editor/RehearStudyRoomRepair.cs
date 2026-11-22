using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

[InitializeOnLoad]
internal static class RehearStudyRoomRepair
{
    private const string Request = "Temp/RehearStudyRoomRepair.request";
    private const string Report = "Temp/RehearStudyRoomRepair.txt";
    private const string Tutorial = "Assets/01_Scene/Scene_00_5_Tutorial.unity";
    private static readonly string[] TutorialActors =
    {
        "Aud_M_01_MY2_SmartCasual", "Aud_W_01_FT2_Business", "Aud_W_03_FF2_Casual",
        "Aud_M_03_MU2_SmartCasual", "Aud_W_02_FK2_Business", "Aud_M_02_MU2_Casual"
    };

    static RehearStudyRoomRepair() => EditorApplication.update += Poll;

    private static void Poll()
    {
        if (!File.Exists(Request) || EditorApplication.isCompiling || EditorApplication.isUpdating ||
            EditorApplication.isPlayingOrWillChangePlaymode || Lightmapping.isRunning) return;

        var command = File.ReadAllText(Request).Trim();
        File.Delete(Request);
        try
        {
            if (command == "tutorial") RestoreTutorialAudience();
            else if (command == "verify-rooms") VerifyPresentationRooms();
        }
        catch (Exception error)
        {
            File.WriteAllText(Report, error.ToString());
        }
    }

    private static void RestoreTutorialAudience()
    {
        if (SceneManager.sceneCount != 1 || SceneManager.GetActiveScene().isDirty)
            throw new InvalidOperationException("Save the open scene before restoring the tutorial audience.");
        var scene = SceneManager.GetActiveScene().path == Tutorial
            ? SceneManager.GetActiveScene() : EditorSceneManager.OpenScene(Tutorial);
        var roots = scene.GetRootGameObjects();
        var manager = roots.SelectMany(root => root.GetComponentsInChildren<TutorialManager>(true)).Single();
        var presentation = roots.SelectMany(root => root.GetComponentsInChildren<PresentationManager>(true)).Single();
        var camera = roots.SelectMany(root => root.GetComponentsInChildren<Camera>(true)).First(c => c.CompareTag("MainCamera"));
        var chairs = roots.Single(root => root.name == "Chair").transform;
        var chairTransforms = Enumerable.Range(0, TutorialActors.Length)
            .Select(i => chairs.Find(i == 0 ? "Chair" : $"Chair ({i})")).ToArray();
        var prefabs = TutorialActors.Select(name =>
            AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/03_Prefabs/Audience/Presentation/{name}.prefab")).ToArray();
        var applause = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/08_Audio/applause_loop.wav");
        if (chairTransforms.Any(chair => !chair) || prefabs.Any(prefab => !prefab ||
            !prefab.GetComponent<AudienceSeatedPose>() || !prefab.GetComponent<AudienceAnimationPlayer>()) ||
            !applause || !presentation.slideScreen)
            throw new InvalidOperationException("The tutorial requires its six chairs, seated audience prefabs, slide, and applause.");

        var settings = new SerializedObject(manager);
        var existing = settings.FindProperty("practiceAudience").objectReferenceValue as GameObject;
        if (existing)
        {
            if (existing.GetComponentsInChildren<AudienceAnimationPlayer>(true).Length != TutorialActors.Length)
                throw new InvalidOperationException("The tutorial has an incomplete practice audience.");
            File.WriteAllText(Report, "PASS tutorial already has six connected audience members.");
            return;
        }
        var audience = new GameObject("Audience");
        audience.SetActive(false);
        try
        {
            for (int i = 0; i < prefabs.Length; i++)
            {
                var chair = chairTransforms[i];
                var anchor = new GameObject($"Practice seat {i + 1}");
                anchor.transform.SetParent(audience.transform, false);
                var chairFacing = Quaternion.LookRotation(Vector3.ProjectOnPlane(chair.right, Vector3.up));
                anchor.transform.SetPositionAndRotation(chair.position + Vector3.up * .545f, chairFacing);
                var seat = anchor.AddComponent<AudienceSeat>();
                seat.row = "practice";
                seat.side = (i + 1).ToString();
                seat.SetBackrest(chair);
                var actor = (GameObject)PrefabUtility.InstantiatePrefab(prefabs[i], audience.transform);
                var pose = actor.GetComponent<AudienceSeatedPose>();
                var rotation = chairFacing * pose.facingCorrection;
                var offset = rotation * Vector3.Scale(pose.localHip, actor.transform.localScale);
                actor.transform.SetPositionAndRotation(anchor.transform.position - offset, rotation);
                var assignment = actor.GetComponent<AudienceSeatAssignment>() ?? actor.AddComponent<AudienceSeatAssignment>();
                assignment.Assign(seat);
                seat.Assign(assignment, false);
                if (actor.TryGetComponent<AudienceGazeController>(out var gaze))
                    gaze.ConfigureTargets(camera.transform, presentation.slideScreen.transform.parent);
                actor.GetComponent<AudienceAnimationPlayer>().SampleEditorSeatedPose();
            }
            settings.FindProperty("practiceAudience").objectReferenceValue = audience;
            settings.FindProperty("speechApplauseSound").objectReferenceValue = applause;
            settings.ApplyModifiedProperties();
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene))
                throw new InvalidOperationException("Could not save the tutorial audience.");
            File.WriteAllText(Report, "PASS six tutorial audience members in the authored chairs, with presenter gaze and closing applause.");
        }
        catch
        {
            UnityEngine.Object.DestroyImmediate(audience);
            throw;
        }
    }

    private static void VerifyPresentationRooms()
    {
        using var report = new StreamWriter(Report);
        foreach (var suffix in new[] { "", "_Random" })
        {
            var path = $"Assets/01_Scene/Scene_02_Presentation{suffix}.unity";
            var scene = EditorSceneManager.OpenPreviewScene(path);
            try
            {
                var layout = scene.GetRootGameObjects()
                    .SelectMany(root => root.GetComponentsInChildren<ConferenceSeatLayout>(true)).Single();
                layout.SetSeatCount(10);
                var table = layout.Table;
                var tabletop = table.GetComponent<MeshFilter>().sharedMesh.bounds;
                int overlapping = layout.ActiveSeats.Count(seat =>
                {
                    var local = table.InverseTransformPoint(seat.transform.position);
                    return local.x > tabletop.min.x && local.x < tabletop.max.x &&
                           local.z > tabletop.min.z && local.z < tabletop.max.z;
                });
                if (overlapping != 0) throw new InvalidOperationException($"{path}: {overlapping} seats inside the tabletop footprint.");
                report.WriteLine($"PASS {path}: 10 seats, 0 inside the tabletop footprint.");
                var presentation = scene.GetRootGameObjects()
                    .SelectMany(root => root.GetComponentsInChildren<PresentationManager>(true)).Single();
                var display = presentation.deskScreen.rectTransform;
                report.WriteLine($"Display: {display.TransformVector(Vector3.right * display.rect.width).magnitude:F3} m.");
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }
    }
}
