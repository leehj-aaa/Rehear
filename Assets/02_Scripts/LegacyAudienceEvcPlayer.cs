using Rehear.Evc.Audience;
using Rehear.Evc.Contracts;
using UnityEngine;

public class LegacyAudienceEvcPlayer :
    MonoBehaviour,
    IIntegratedCommandPlayer
{
    [SerializeField]
    private AudienceAnimationPlayer
        animationPlayer;

    public string Layer => "Body";
    private string lastGroup;
    private string lastVariation;
    public void Configure(AudienceAnimationPlayer player) => animationPlayer = player;

    private void Reset()
    {
        animationPlayer =
            GetComponent<
                AudienceAnimationPlayer>();
    }

    public bool TryPlayCommand(
        UnityCommandDto command,
        out string reason)
    {
        reason = string.Empty;

        if (command == null)
        {
            reason = "null_command";
            return false;
        }

        if (command.layer != Layer)
        {
            reason = "layer_mismatch";
            return false;
        }

        return TryPlayIntegratedCommand(command, out reason);
    }

    public bool TryPlayIntegratedCommand(UnityCommandDto command, out string reason)
    {
        reason = string.Empty;
        command.study_uses_baked_clip = false;
        if (animationPlayer == null)
        {
            reason =
                "legacy_animation_player_missing";

            return false;
        }

        if (command.layer == "GazeHead")
        {
            var gaze = animationPlayer.GetComponentInChildren<AudienceGazeController>();
            if (command.has_slide_focus && command.action_id == AudienceGazeController.SlideTransitionAction)
            {
                if (gaze && gaze.ApplyPointedSlideGaze(command.duration, command.slide_focus_x, command.slide_focus_y))
                    return true;
                reason = "pointed_slide_gaze_unavailable";
                return false;
            }
            if (gaze && gaze.ApplyServerGaze(command.action_id, command.duration)) return true;
            if (command.action_id is AudienceGazeController.SlideTransitionAction or AudienceGazeController.EyeContactAction)
            {
                reason = "slide_gaze_unavailable";
                return false;
            }
        }

        string variationId =
            command.selected_variation_id;

        if (string.IsNullOrWhiteSpace(
                variationId))
        {
            reason =
                "missing_selected_variation";

            return false;
        }

        // Several wire channels can refer to a single baked rig action.
        if (!string.IsNullOrEmpty(command.sync_group) && command.sync_group == lastGroup &&
            variationId == lastVariation)
        {
            command.study_uses_baked_clip = true;
            return true;
        }
        bool played =
            animationPlayer
                .PlayServerVariation(
                    variationId,
                    command.duration,
                    command.intensity,
                    command.study_request_id,
                    humor: command.action_id == "face.humor_smile"
                );

        if (!played)
        {
            reason =
                animationPlayer.PresentationSuppressionForCommand(variationId) ?? "unknown_variation:" + variationId;

            return false;
        }

        lastGroup = command.sync_group;
        lastVariation = variationId;
        command.study_uses_baked_clip = true;
        Debug.Log(
            "[EVC 청중 애니메이션 재생]" +
            "\nAgent ID: " +
            command.agent_id +
            "\nAction ID: " +
            command.action_id +
            "\nVariation ID: " +
            variationId
        );

        return true;
    }

    public void StopCommand()
    {
        lastGroup = lastVariation = null;
        if (animationPlayer) animationPlayer.StopAction();
    }
}
