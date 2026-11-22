using System;
using UnityEngine;

public sealed class AudienceSeatAssignment : MonoBehaviour
{
	[SerializeField]
	private AudienceSeat seat;

	public AudienceSeat Seat => seat;

	public void Assign(AudienceSeat value)
	{
		seat = value;
	}

	public static bool IsSideConversation(string action)
	{
		if (string.IsNullOrWhiteSpace(action))
		{
			return false;
		}
		string text = action.Trim().ToLowerInvariant().Replace("_", "")
			.Replace(" ", "")
			.Replace("-", "");
		return text.StartsWith("act08", StringComparison.Ordinal) || text.Contains("sideconversation");
	}

	public bool TryGetConversationVariation(out string variation)
	{
		variation = null;
		if (!isActiveAndEnabled || !seat || !seat.gameObject.activeInHierarchy || seat.row != "rear" || seat.Occupant != this)
		{
			return false;
		}
		AudienceSeat conversationPartner = seat.conversationPartner;
		if (!conversationPartner || !conversationPartner.gameObject.activeInHierarchy || conversationPartner == seat || conversationPartner.row != "rear" || conversationPartner.side == seat.side || conversationPartner.conversationPartner != seat || !conversationPartner.Occupant || conversationPartner.Occupant.Seat != conversationPartner || !conversationPartner.Occupant.gameObject.activeInHierarchy)
		{
			return false;
		}
		float num = Vector3.Dot(conversationPartner.transform.position - seat.transform.position, seat.transform.right);
		if (Mathf.Abs(num) < 0.01f)
		{
			return false;
		}
		variation = ((num > 0f) ? "ACT_08.side_conversation_r" : "ACT_08.side_conversation_l");
		return true;
	}

	public bool Allows(string action)
	{
		if (string.IsNullOrWhiteSpace(action))
		{
			return true;
		}
		string text = action.ToLowerInvariant();
		string variation;
		if (IsSideConversation(action))
		{
			return TryGetConversationVariation(out variation);
		}
		if (text is "rx_09.neighbor_glance_l" or "rx_09.neighbor_glance_r" or
			"rx_18.puzzled_neighbor_l" or "rx_18.puzzled_neighbor_r")
		{
			return TryGetConversationVariation(out variation);
		}
		if (text == "dx_04.cheek_slump" || text == "body.cheek_slump")
		{
			if (!seat || seat.row == "rear" || !seat.Tabletop || seat.HasLaptop || seat.HasNotebook)
			{
				return false;
			}
			Vector3 vector = seat.Tabletop.bounds.ClosestPoint(seat.transform.position);
			return Vector3.ProjectOnPlane(vector - seat.transform.position, Vector3.up).sqrMagnitude <= 0.36f;
		}
		if (!text.StartsWith("act_09", StringComparison.Ordinal))
		{
			switch (text)
			{
			default:
				if (!(text == "rx_13.note_nod"))
				{
					if (text.StartsWith("act_01", StringComparison.Ordinal) || text.Contains("laptoptyping") || text == "rx_02.typing_compare" || text == "rx_14.typing_nod")
					{
						return (bool)seat && seat.HasLaptop;
					}
					if (text == "em_09.chin_on_clasped_hands" || text == "body.chin_on_clasped_hands")
					{
						return !seat || (!seat.HasLaptop && !seat.TakesNotes);
					}
					return true;
				}
				break;
			case "body.note_taking":
			case "rx_01.pen_pause_look":
			case "rx_07.underline":
			case "rx_08.pen_rest_lean_back":
				break;
			}
		}
		return (bool)seat && (bool)seat.laptopAnchor && seat.TakesNotes;
	}
}
