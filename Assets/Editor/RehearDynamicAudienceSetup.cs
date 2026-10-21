using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

[InitializeOnLoad]
public static class RehearDynamicAudienceSetup
{
    static RehearDynamicAudienceSetup() => EditorApplication.update += Poll;
    private static void Poll()
    {
        const string request = "Temp/RehearDynamicAudience.request";
        if (!System.IO.File.Exists(request) || EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode) return;
        System.IO.File.Delete(request);
        try { ConfigureScenes(); System.IO.File.WriteAllText("Temp/RehearDynamicAudience.result", "PASS"); }
        catch (Exception e) { System.IO.File.WriteAllText("Temp/RehearDynamicAudience.result", e.ToString()); }
    }
    [MenuItem("Rehear/Audience/Configure Dynamic Audience Scenes")]
    public static void ConfigureScenes()
    {
        var presentation = SceneManager.GetSceneByPath("Assets/01_Scene/Scene_02_Presentation.unity");
        if (!presentation.isLoaded) presentation = EditorSceneManager.OpenScene("Assets/01_Scene/Scene_02_Presentation.unity", OpenSceneMode.Additive);
        var seating = presentation.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<AudienceSeating>(true)).Single();
        string[] priority = { "rear_left", "rear_right", "middle_left", "middle_right", "front_left", "front_right",
            "wall_left_inner", "wall_right_inner", "wall_left_outer", "wall_right_outer" };
        var allSeats = seating.GetComponentsInChildren<AudienceSeat>(true);
        seating.seats = priority.Select(id => allSeats.Single(s => s.SeatId == id)).ToArray();
        var sourceChairs = presentation.GetRootGameObjects().Single(r => r.name == "Chair");
        BindChairs(seating, sourceChairs);
        EditorSceneManager.MarkSceneDirty(presentation);
        EditorSceneManager.SaveScene(presentation);

        var feedback = EditorSceneManager.OpenScene("Assets/01_Scene/Scene_03_Feedback.unity", OpenSceneMode.Additive);
        var owner = feedback.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<FeedbackAudienceApplause>(true)).Single();
        var oldSeating = owner.GetComponentInChildren<AudienceSeating>(true);
        var copy = UnityEngine.Object.Instantiate(seating.gameObject);
        SceneManager.MoveGameObjectToScene(copy, feedback);
        copy.name = seating.gameObject.name;
        copy.transform.SetParent(owner.transform, true);
        foreach (var binding in copy.GetComponents<PresentationAudienceBindings>()) UnityEngine.Object.DestroyImmediate(binding);
        UnityEngine.Object.DestroyImmediate(oldSeating.gameObject);
        foreach (var old in feedback.GetRootGameObjects().Where(r => r.name == "Chair").ToArray()) UnityEngine.Object.DestroyImmediate(old);
        var chairs = UnityEngine.Object.Instantiate(sourceChairs);
        chairs.name = "Chair";
        SceneManager.MoveGameObjectToScene(chairs, feedback);
        var copiedSeating = copy.GetComponent<AudienceSeating>();
        BindChairs(copiedSeating, chairs);
        var serialized = new SerializedObject(owner);
        serialized.FindProperty("seating").objectReferenceValue = copiedSeating;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        EditorSceneManager.MarkSceneDirty(feedback);
        EditorSceneManager.SaveScene(feedback);
        Debug.Log("Dynamic audience: presentation and feedback configured with ten ordered seats and unique chairs.");
    }

    private static void BindChairs(AudienceSeating seating, GameObject root)
    {
        var chairs = root.transform.Cast<Transform>().ToList();
        if (chairs.Count != 10) throw new InvalidOperationException("Expected ten prepared chairs.");
        foreach (var seat in seating.seats)
        {
            var chair = chairs.OrderBy(c => HorizontalDistance(c.position, seat.transform.position)).First();
            if (HorizontalDistance(chair.position, seat.transform.position) > 1f)
                throw new InvalidOperationException("No nearby chair for " + seat.SeatId);
            seat.chairRoot = chair.gameObject;
            seat.supportsLaptop = seat.row != "wall";
            chairs.Remove(chair);
            EditorUtility.SetDirty(seat);
        }
        EditorUtility.SetDirty(seating);
    }
    private static float HorizontalDistance(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).sqrMagnitude;
}


