using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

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
        var presentation = ReloadClean("Assets/01_Scene/Scene_02_Presentation.unity");
        var source = presentation.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<AudienceSeating>(true)).Single();
        var sourceRoom = presentation.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<ConferenceSeatLayout>(true)).Single();
        source.seats = sourceRoom.OrderedSeats;
        for (int i = 0; i < 10; i++)
        {
            sourceRoom.SeatPool[i].chairRoot = sourceRoom.Chairs[i].gameObject;
            sourceRoom.SeatPool[i].supportsLaptop = true;
        }
        EditorSceneManager.MarkSceneDirty(presentation);
        EditorSceneManager.SaveScene(presentation);

        var feedback = ReloadClean("Assets/01_Scene/Scene_03_Feedback.unity");
        var owner = feedback.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<FeedbackAudienceApplause>(true)).Single();
        var oldSeating = owner.GetComponentInChildren<AudienceSeating>(true);
        var feedbackTable = feedback.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Transform>(true))
            .Single(t => t.name == sourceRoom.Table.name);
        var mapping = new Dictionary<Transform, Transform>();
        GameObject Copy(GameObject original)
        {
            var clone = Object.Instantiate(original);
            clone.name = original.name;
            SceneManager.MoveGameObjectToScene(clone, feedback);
            var from = original.GetComponentsInChildren<Transform>(true);
            var to = clone.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < from.Length; i++) mapping.Add(from[i], to[i]);
            return clone;
        }
        Object.DestroyImmediate(oldSeating.gameObject);
        foreach (var room in feedback.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<ConferenceSeatLayout>(true)).ToArray()) Object.DestroyImmediate(room.gameObject);
        foreach (var root in feedback.GetRootGameObjects().Where(r => r.name == "Chair").ToArray()) Object.DestroyImmediate(root);
        var actors = Copy(source.gameObject);
        actors.transform.SetParent(owner.transform, true);
        foreach (var binding in actors.GetComponents<PresentationAudienceBindings>()) Object.DestroyImmediate(binding);
        Copy(presentation.GetRootGameObjects().Single(r => r.name == "Chair"));
        var roomCopy = Copy(sourceRoom.gameObject).GetComponent<ConferenceSeatLayout>();
        var seating = actors.GetComponent<AudienceSeating>();
        seating.seats = source.seats.Select(s => mapping[s.transform].GetComponent<AudienceSeat>()).ToArray();
        foreach (var seat in sourceRoom.SeatPool)
        {
            var target = mapping[seat.transform].GetComponent<AudienceSeat>();
            target.chairRoot = mapping[seat.chairRoot.transform].gameObject;
            target.supportsLaptop = seat.supportsLaptop;
        }
        var serialized = new SerializedObject(roomCopy);
        serialized.FindProperty("table").objectReferenceValue = feedbackTable;
        serialized.FindProperty("audienceSeating").objectReferenceValue = seating;
        Remap(serialized.FindProperty("chairs"), sourceRoom.Chairs.Select(t => (Object)mapping[t]).ToArray());
        Remap(serialized.FindProperty("seatPool"), sourceRoom.SeatPool.Select(s => (Object)mapping[s.transform].GetComponent<AudienceSeat>()).ToArray());
        var originalRoom = new SerializedObject(sourceRoom);
        var existing = originalRoom.FindProperty("existingActors");
        Remap(serialized.FindProperty("existingActors"), Enumerable.Range(0, existing.arraySize)
            .Select(i => (Object)mapping[(Transform)existing.GetArrayElementAtIndex(i).objectReferenceValue]).ToArray());
        serialized.ApplyModifiedPropertiesWithoutUndo();
        feedbackTable.SetPositionAndRotation(sourceRoom.Table.position, sourceRoom.Table.rotation);
        feedbackTable.localScale = sourceRoom.Table.localScale;
        GameObjectUtility.SetStaticEditorFlags(feedbackTable.gameObject, GameObjectUtility.GetStaticEditorFlags(sourceRoom.Table.gameObject));
        var applause = new SerializedObject(owner);
        applause.FindProperty("seating").objectReferenceValue = seating;
        applause.ApplyModifiedPropertiesWithoutUndo();
        EditorSceneManager.MarkSceneDirty(feedback);
        EditorSceneManager.SaveScene(feedback);
        SceneManager.SetActiveScene(presentation);
        Debug.Log("Dynamic audience integration: ten unique models and matching conference furniture in presentation/feedback.");
    }
    private static void Remap(SerializedProperty property, Object[] values)
    {
        property.arraySize = values.Length;
        for (int i = 0; i < values.Length; i++) property.GetArrayElementAtIndex(i).objectReferenceValue = values[i];
    }
    private static Scene ReloadClean(string path)
    {
        var scene = SceneManager.GetSceneByPath(path);
        if (scene.isLoaded)
        {
            if (scene.isDirty) throw new InvalidOperationException("Save pending scene edits before integration: " + path);
            EditorSceneManager.CloseScene(scene, true);
        }
        return EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
    }
}

