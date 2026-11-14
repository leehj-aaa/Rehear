using Rehear.Evc.Presentation;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

[InitializeOnLoad]
internal static class RehearStudyRoundOverlay
{
    private static GUIStyle label;

    static RehearStudyRoundOverlay() => SceneView.duringSceneGui += Draw;

    private static void Draw(SceneView view)
    {
        if (!EditorApplication.isPlaying || !AudienceExperiment.IsStudyRound(SceneManager.GetActiveScene().name))
            return;

        var study = AudienceExperiment.Study;
        string condition = study.Condition == "A" ? "A · 프레임워크 적용" : "B · 비연동";
        if (study.Condition == "B")
            condition += study.ControlTrace == null ? " (랜덤)" : " (사전 스케줄)";

        Handles.BeginGUI();
        label ??= new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter };
        label.normal.textColor = Color.white;
        var badge = new Rect(Mathf.Max(4, view.position.width - 365), 10, 240, 26);
        EditorGUI.DrawRect(badge, new Color(.10f, .12f, .16f, .95f));
        GUI.Label(badge, $"{study.Round}회차   {condition}", label);
        Handles.EndGUI();
    }
}
