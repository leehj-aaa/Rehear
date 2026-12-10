using Rehear.Evc.Audience;
using Rehear.Evc.Contracts;
using UnityEngine;

public class LegacyAudienceEvcPlayer : MonoBehaviour, IIntegratedCommandPlayer, IRawCommandPlayer, IAudienceBackgroundGesturePlayer
{
	[SerializeField]
	private AudienceAnimationPlayer animationPlayer;

	private string lastGroup;

	private string lastVariation;

	public string Layer => "Body";

	public void Configure(AudienceAnimationPlayer player)
	{
		animationPlayer = player;
	}

	private void Reset()
	{
		animationPlayer = GetComponent<AudienceAnimationPlayer>();
	}

	public bool TryPlayCommand(UnityCommandDto command, out string reason)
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
			reason = "legacy_animation_player_missing";
			return false;
		}
		if (command.layer == "Face" && AudienceAnimationPlayer.IsContextualMicroExpression(command.selected_variation_id))
		{
			if (animationPlayer.PlayContextualMicroExpression(command.selected_variation_id, command.duration, command.intensity, command.study_request_id, command.AuthoredIntensity))
			{
				command.study_uses_baked_clip = true;
				return true;
			}
			reason = "contextual_expression_unavailable";
			return false;
		}
		if (command.layer == "Face" && AudienceAnimationPlayer.IsProposalReviewFace(command.action_id))
		{
			if (animationPlayer.PlayProposalReviewFace(command.action_id, command.duration, command.intensity, command.study_request_id, command.backchannel_vocal))
			{
				return true;
			}
			reason = "proposal_scrutiny_face_unavailable";
			return false;
		}
		if (command.layer == "Body" && AudienceAnimationPlayer.IsRecordingReview(command.selected_variation_id))
		{
			if (animationPlayer.TryPlayRecordingReview(command.selected_variation_id, command.study_request_id, command.backchannel_vocal))
			{
				command.study_uses_baked_clip = true;
				return true;
			}
			if (command.selected_variation_id is "RX_26.note_doubt" or "RX_27.typing_doubt" &&
				animationPlayer.PlayServerVariation("FX_19.sidelong_doubt", 3.4f, command.intensity,
					command.study_request_id, faceOnly: true, vocalCue: BackchannelVocalCue.Silent, authoredIntensity: command.AuthoredIntensity))
			{
				return true;
			}
			reason = "recording_review_not_ready";
			return false;
		}
		string action_id;
		if (command.layer == "GazeHead")
		{
			AudienceGazeController componentInChildren = animationPlayer.GetComponentInChildren<AudienceGazeController>();
			if (command.action_id == "gaze_head.recording_slide_compare")
			{
				if ((bool)componentInChildren && componentInChildren.TryCompareRecordingWithSlide(command.duration))
				{
					return true;
				}
				reason = "recording_slide_compare_unavailable";
				return false;
			}
			if (command.action_id == "gaze_head.typing_slide_check")
			{
				if ((bool)componentInChildren && componentInChildren.TryLookUpFromTyping(command.duration))
				{
					return true;
				}
				reason = "typing_slide_look_unavailable";
				return false;
			}
			if (command.action_id == "gaze_head.slide_comprehension_prepare")
			{
				if ((bool)componentInChildren && componentInChildren.PrepareSlideComprehension(command.duration, Time.unscaledTime))
				{
					return true;
				}
				reason = "slide_comprehension_gaze_unavailable";
				return false;
			}
			if (command.action_id == "slide_laser_glance")
			{
				if ((bool)componentInChildren && command.has_slide_focus && componentInChildren.ApplySlideLaserGaze(command.duration, command.slide_focus_x, command.slide_focus_y))
				{
					return true;
				}
				reason = "slide_laser_gaze_unavailable";
				return false;
			}
			if (command.has_slide_focus && command.action_id == "slide_transition_glance")
			{
				if ((bool)componentInChildren && componentInChildren.ApplyPointedSlideGaze(command.duration, command.slide_focus_x, command.slide_focus_y))
				{
					return true;
				}
				reason = "pointed_slide_gaze_unavailable";
				return false;
			}
			if ((bool)componentInChildren && componentInChildren.ApplyServerGaze(command.action_id, command.duration))
			{
				return true;
			}
			action_id = command.action_id;
			if (action_id == "gaze_head.presenter_mutual_gaze" || action_id == "gaze_head.presenter_mutual_gaze_then_away")
			{
				reason = "mutual_gaze_unavailable";
				return false;
			}
			action_id = command.action_id;
			switch (action_id)
			{
			default:
				if (!(action_id == "gaze_head.presenter_brief_aversion"))
				{
					break;
				}
				goto case "slide_transition_glance";
			case "slide_transition_glance":
			case "gaze_head.slide_transition_refresh":
			case "gaze_head.attentive_slide_check":
			case "gaze_head.appraisal_slide_to_presenter":
			case "gaze_head.appraisal_presenter_eye_contact":
			case "gaze_head.delayed_gaze_return":
			case "gaze_head.presenter_eye_contact":
			case "gaze_head.presenter_attention_drift":
			case "gaze_head.presenter_attention_return":
			case "gaze_head.attention_slide_refocus":
				reason = "slide_gaze_unavailable";
				return false;
			}
		}
		string text = command.selected_variation_id;
		if (command.layer == "Body" &&
			(text is "RX_09.neighbor_glance_l" or "RX_09.neighbor_glance_r" or
				"RX_18.puzzled_neighbor_l" or "RX_18.puzzled_neighbor_r") &&
			animationPlayer.TryGetComponent<AudienceSeatAssignment>(out var component) &&
			component.TryGetConversationVariation(out var variation))
		{
			text = text.Substring(0, text.Length - 1) + variation[variation.Length - 1];
		}
		if (string.IsNullOrWhiteSpace(text))
		{
			reason = "missing_selected_variation";
			return false;
		}
		bool flag = command.layer == "Face" && text == "EM_01.approving_smile";
		if (!string.IsNullOrEmpty(command.sync_group) && command.sync_group == lastGroup && text == lastVariation)
		{
			command.study_uses_baked_clip = true;
			return true;
		}
		AudienceAnimationPlayer audienceAnimationPlayer = animationPlayer;
		string variationId = text;
		float duration = command.duration;
		float intensity = command.intensity;
		string study_request_id = command.study_request_id;
		action_id = command.action_id;
		if (!audienceAnimationPlayer.PlayServerVariation(variationId, duration, intensity, study_request_id, action_id == "face.humor_smile" || action_id == "body.laugh", command.layer == "Face" && (text != "EM_01.approving_smile" || command.action_id == "face.eye_contact_smile"), command.sustainedQuiet, command.sustainedSilence, command.logicalContradiction, command.backchannel_vocal, clarificationAnswer: false, command.groundedCriticalAppraisal, command.AuthoredIntensity))
		{
			reason = animationPlayer.PresentationSuppressionForCommand(text, command.sustainedQuiet, command.logicalContradiction, command.groundedCriticalAppraisal) ?? ("unknown_variation:" + text);
			return false;
		}
		if (!flag)
		{
			lastGroup = command.sync_group;
			lastVariation = text;
		}
		if (command.layer == "Body" && text == "CT_01.comprehension_nod")
		{
			animationPlayer.GetComponentInChildren<AudienceGazeController>()?.ReturnToPresenterForComprehension(command.action_id == "body.slide_comprehension_return", Time.unscaledTime);
		}
		command.study_uses_baked_clip = true;
		return true;
	}

	public void StopCommand()
	{
		lastGroup = (lastVariation = null);
		if ((bool)animationPlayer)
		{
			animationPlayer.StopAction();
		}
	}

	public void YieldBackgroundGesture()
	{
		if ((bool)animationPlayer)
		{
			animationPlayer.YieldBackgroundGesture();
		}
	}
}
