using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public sealed partial class RehearAudienceMotionPreview
{
    static void ApplyStudyRoomLayout()
    {
        const string source = "Assets/01_Scene/Scene_02_Presentation.unity";
        const string control = "Assets/01_Scene/Scene_02_Presentation_Random.unity";
        var scene = EditorSceneManager.GetActiveScene();
        if (scene.path != source || Lightmapping.isRunning || EditorApplication.isPlaying)
            throw new InvalidOperationException("Open the presentation scene in edit mode after baking.");
        StopPreview();
        if (!EditorSceneManager.SaveScene(scene)) throw new IOException("Scene save failed.");
        string current = File.ReadAllText(source);
        File.WriteAllText("Temp/RoomBeforeRightOnlyRepair.unity", current);
        string baseline = File.ReadAllText("Temp/RoomOriginalB.unity").Replace("\r\n", "\n");
        current = current.Replace("\r\n", "\n");
        string[] ids = { "1549835153", "752286343", "379533804", "370264741", "1140829979",
            "2049165911", "1170421502", "1567394691", "255084156", "1300384958", "623741505",
            "396972865", "536339719", "1146512427", "1489654610", "1945967524", "1331594700", "742431513" };
        string Document(string text, string id)
        {
            var header = Regex.Match(text, @"^--- !u!\d+ &" + id + @"\b[^\n]*", RegexOptions.Multiline);
            if (!header.Success) throw new InvalidOperationException("Missing pose " + id);
            int end = text.IndexOf("\n--- !u!", header.Index + header.Length, StringComparison.Ordinal);
            return text.Substring(header.Index, (end < 0 ? text.Length : end + 1) - header.Index);
        }
        foreach (string id in ids)
        {
            string original = Document(baseline, id), doc = Document(current, id), repaired = doc;
            if (doc.StartsWith("--- !u!4 "))
                foreach (string field in new[] { "m_LocalPosition", "m_LocalRotation" })
                    repaired = Regex.Replace(repaired, "^  " + field + @":.*$",
                        Regex.Match(original, "^  " + field + @":.*$", RegexOptions.Multiline).Value, RegexOptions.Multiline);
            else
            {
                string target = id == "1549835153" ? "3203477177316021711" : "8168487589396971586";
                string pattern = @"(    - target: \{fileID: " + target + @",[^\n]+\n      propertyPath: m_LocalPosition.z\n      value: )[^\n]+";
                repaired = Regex.Replace(repaired, pattern, Regex.Match(original, pattern).Value);
            }
            current = current.Replace(doc, repaired);
        }
        File.WriteAllText(source, current);
        AssetDatabase.ImportAsset(source);
        scene = EditorSceneManager.OpenScene(source);
        var layout = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<ConferenceSeatLayout>(true)).Single();
        var seats = layout.SeatPool;
        var actors = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<AudienceSeatAssignment>(true))
            .Where(a => a.Seat && seats.Contains(a.Seat)).ToArray();
        var oldSeats = seats.Select(s => s.transform.position).ToArray();
        var oldActors = actors.Select(a => a.transform.position).ToArray();
        var rotations = actors.Select(a => a.transform.rotation).ToArray();
        var desks = seats.Select(s => s.laptopAnchor.position).ToArray();
        var offsets = new Vector3[seats.Length];
        int[] right = { 5, 7, 4 };
        for (int i = 0; i < seats.Length; i++)
        {
            int slot = Array.IndexOf(right, i);
            var delta = Vector3.forward * (slot < 0 ? 0f : .05f * (3 - slot));
            layout.Chairs[i].position += delta;
            seats[i].transform.position += delta;
            seats[i].laptopAnchor.position = desks[i];
            offsets[i] = seats[i].transform.InverseTransformPoint(desks[i] + delta);
        }
        for (int i = 0; i < actors.Length; i++)
            actors[i].transform.position = oldActors[i] + actors[i].Seat.transform.position - oldSeats[Array.IndexOf(seats, actors[i].Seat)];
        var settings = new SerializedObject(layout);
        settings.FindProperty("rightFrontSpread").floatValue = .15f;
        var offsetProperty = settings.FindProperty("laptopOffsets");
        offsetProperty.arraySize = offsets.Length;
        for (int i = 0; i < offsets.Length; i++) offsetProperty.GetArrayElementAtIndex(i).vector3Value = offsets[i];
        settings.ApplyModifiedPropertiesWithoutUndo();
        var all = layout.Chairs.Concat(seats.Select(s => s.transform)).Concat(seats.Select(s => s.laptopAnchor))
            .Concat(actors.Select(a => a.transform)).ToArray();
        foreach (var item in all) { EditorUtility.SetDirty(item); PrefabUtility.RecordPrefabInstancePropertyModifications(item); }
        EditorUtility.SetDirty(layout);
        EditorSceneManager.MarkSceneDirty(scene);
        if (!EditorSceneManager.SaveScene(scene)) throw new IOException("Scene save failed.");
        string saved = File.ReadAllText(source);
        const string mode = "  useRandomAudienceReactions: 0";
        if (saved.Split(new[] { mode }, StringSplitOptions.None).Length != 2) throw new InvalidOperationException("A/B mode missing.");
        File.WriteAllText(control, saved.Replace(mode, "  useRandomAudienceReactions: 1"));
        AssetDatabase.ImportAsset(control);
        File.WriteAllText("Temp/RehearStudyRoomLayout.txt", "PASS: original actor positions/rotations restored; right seats only, WORLD +Z.\n" +
            string.Join("\n", seats.Select((s,i) => s.SeatId + ": " + (s.transform.position-oldSeats[i]).ToString("F3"))) + "\n" +
            string.Join("\n", actors.Select((a,i) => a.Seat.SeatId + " actor: " + (a.transform.position-oldActors[i]).ToString("F3") +
                " rotation change=" + Quaternion.Angle(rotations[i], a.transform.rotation))));
        SceneView.RepaintAll();
    }
}
