using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Review of the listening poses that cross the legs. It reuses the "Review All Animations" preview, limited to
/// those poses and with short holds, so each one shows the legs crossing (basic pose -> pose) and uncrossing
/// (pose -> basic pose) a few seconds apart, and it loops until the review is closed.
/// </summary>
public sealed partial class RehearAudienceMotionPreview
{
    const float LegReviewHoldSeconds = 4f;
    static readonly string[] CrossedLegPoses =
    {
        "EM_07.closed_posture_negative", "EM_07.disengaged_negative", "EM_05.cold_monitoring",
        "AL_03.low_engagement_positive", "AL_03.passive_acceptance"
    };
    static bool legReview;

    [InitializeOnLoadMethod]
    static void RegisterLegReview()
    {
        EditorApplication.update += TickLegReview;
        SceneView.duringSceneGui += DrawLegReviewOverlay;
    }

    [MenuItem("Rehear/Audience/Review Crossed-Leg Transitions")]
    static void StartLegReview()
    {
        StartReview();
        reviewEntries = reviewEntries.Where(entry => CrossedLegPoses.Contains(entry.variationId))
            .OrderBy(entry => Array.IndexOf(CrossedLegPoses, entry.variationId)).ToArray();
        if (reviewEntries.Length == 0) throw new InvalidOperationException("No crossed-leg listening poses are registered.");
        legReview = true;
        reviewAuto = true;
        SelectReview(0);
    }

    static void TickLegReview()
    {
        if (!legReview) return;
        if (!root || !reviewMode) { legReview = false; return; }
        // The shared review holds every clip for its full length; here only the two transitions matter.
        if (reviewDuration > LegReviewHoldSeconds) reviewDuration = LegReviewHoldSeconds;
        // Loop over the poses instead of stopping after the last one.
        if (!reviewAuto && reviewStatus == "전체 순서 재생 완료") { reviewAuto = true; SelectReview(0); }
    }

    static void DrawLegReviewOverlay(SceneView view)
    {
        if (!legReview || !reviewMode || !root) return;
        Handles.BeginGUI();
        GUI.Box(new Rect(16, 156, 496, 30), GUIContent.none);
        GUI.Label(new Rect(26, 161, 480, 22), "다리 꼰 자세 전환 점검 · 다리를 꼴 때(시작)와 풀 때(약 6초 뒤)를 보세요", EditorStyles.boldLabel);
        Handles.EndGUI();
    }
}
