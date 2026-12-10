using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

public sealed partial class RehearAudienceMotionPreview
{
    static void PrepareBlankNotebooks()
    {
        const string output = "Assets/Resources/AudienceProps";
        if (File.Exists("Temp/RehearOriginalNotebookMaterials.ready") && File.ReadAllText("Temp/RehearOriginalNotebookMaterials.ready") == "seat-yaw-90") return;
        // Reuse each original material's unprinted paper region; retain cover UVs and all material settings.
        var blank = new[] {
            new Rect(.39f, .41f, .22f, .35f), new Rect(.36f, .015f, .20f, .09f),
            new Rect(.43f, .05f, .17f, .25f), new Rect(.03f, .76f, .45f, .20f),
            new Rect(.34f, .04f, .38f, .32f)
        };
        var printed = new[] {
            new Rect(0, .39f, .37f, .61f), new Rect(0, .41f, .84f, .59f),
            new Rect(0, .44f, .90f, .56f), new Rect(0, 0, 1, .72f), new Rect(0, .40f, .72f, .60f)
        };
        var report = new List<string>();
        for (int i = 1; i <= 5; i++)
        {
            string name = $"Note_{i:000}";
            var original = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/G-Star/UltimateNotes/Prefabs/{name}.prefab");
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(original);
            try
            {
                foreach (var collider in instance.GetComponentsInChildren<Collider>()) Object.DestroyImmediate(collider);
                var filter = instance.GetComponentInChildren<MeshFilter>();
                var source = filter.sharedMesh;
                var bounds = source.bounds;
                int thin = Enumerable.Range(0, 3).OrderBy(a => bounds.size[a]).First();
                var axis = Vector3.zero; axis[thin] = 1;
                var rotation = Quaternion.FromToRotation(axis, Vector3.up);
                rotation = Quaternion.Euler(0, 90, 0) * rotation;
                var vertices = source.vertices.Select(v => rotation * (v - bounds.center)).ToArray();
                var flat = new Bounds(vertices[0], Vector3.zero);
                foreach (var vertex in vertices) flat.Encapsulate(vertex);
                float scale = .27f / Mathf.Max(flat.size.x, flat.size.z);
                for (int v = 0; v < vertices.Length; v++) vertices[v] = (vertices[v] - Vector3.up * flat.min.y) * scale;
                var uv = source.uv;
                for (int v = 0; v < uv.Length; v++)
                {
                    var region = printed[i - 1];
                    if (i == 2 && uv[v].x > .30f && uv[v].x < .91f && uv[v].y < .41f) region = new Rect(.30f, 0, .61f, .41f);
                    if (region.Contains(uv[v])) uv[v] = blank[i - 1].position + Vector2.Scale(blank[i - 1].size,
                        new Vector2((uv[v].x - region.x) / region.width, (uv[v].y - region.y) / region.height));
                }
                var mesh = Object.Instantiate(source); mesh.name = name + " blank pages";
                mesh.vertices = vertices; mesh.uv = uv;
                mesh.normals = source.normals.Select(n => rotation * n).ToArray();
                mesh.RecalculateBounds(); mesh.RecalculateTangents();
                string meshPath = $"{output}/{name}.asset";
                var saved = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
                if (saved) { EditorUtility.CopySerialized(mesh, saved); Object.DestroyImmediate(mesh); }
                else { AssetDatabase.CreateAsset(mesh, meshPath); saved = mesh; }
                filter.sharedMesh = saved;
                filter.transform.localPosition = Vector3.zero; filter.transform.localRotation = Quaternion.identity; filter.transform.localScale = Vector3.one;
                PrefabUtility.SaveAsPrefabAsset(instance, $"{output}/{name}.prefab");
                report.Add($"{name}: original material={filter.GetComponent<Renderer>().sharedMaterial.name}, yaw=90; blank paper UVs");
            }
            finally { Object.DestroyImmediate(instance); }
        }
        AssetDatabase.SaveAssets();
        File.WriteAllLines("Temp/RehearBlankNotebooks.txt", report);
        File.WriteAllText("Temp/RehearOriginalNotebookMaterials.ready", "seat-yaw-90");
    }
}
