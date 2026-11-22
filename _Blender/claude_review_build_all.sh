#!/usr/bin/env bash
# Build, export and verify every ClaudeReview clip.
#   bash _Blender/claude_review_build_all.sh [only-label-substring]
# Blends go to Assets/06_Animation/Clips/ClaudeReview/Blend~ (the "~" keeps Unity from importing .blend files),
# FBX files to Assets/06_Animation/Clips/ClaudeReview, reports to Blend~/*.json and Blend~/verify.txt.
set -euo pipefail
cd "$(dirname "$0")/.."
B="/c/Program Files/Blender Foundation/Blender 5.1/blender.exe"
OUT="Assets/06_Animation/Clips/ClaudeReview"
BL="$OUT/Blend~"
ONLY="${1:-}"
mkdir -p "$BL"
w() { cygpath -w "$PWD/$1"; }
run() { "$B" -b --python "$(w _Blender/$1)" -- "${@:2}" 2>&1 | grep -E "^\[(FOLD|NOTE|TYPE|EXPORT|VERIFY)\]|Traceback|Error:" || true; }

builds=(
  "fold CT_05_trying_to_understand CT_05_TryingToUnderstand_EntryExit"
  "fold EM_07_closed_posture_negative EM_07_ClosedPosture_EntryExit"
  "fold CT_05_confused_glance CT_05_ConfusedGlance_EntryExit"
  "fold CT_05_head_tilt_recheck CT_05_HeadTiltRecheck_EntryExit"
  "fold AL_03_low_engagement_positive AL_03_LowEngagement_EntryExit"
  # 2026-11-22 transition audit: the remaining clips that hold folded / crossed arms from the first frame
  "fold CT_06_confused_skeptical CT_06_ConfusedSkeptical_EntryExit"
  "fold CT_06_furrowed_head_tilt CT_06_FurrowedHeadTilt_EntryExit"
  "fold CT_06_skeptical_slide_check CT_06_SkepticalSlideCheck_EntryExit"
  "fold CT_07_lost_understanding CT_07_LostUnderstanding_EntryExit"
  "fold CT_07_low_response_flat CT_07_LowResponseFlat_EntryExit"
  "fold CT_07_off_target_gaze CT_07_OffTargetGaze_EntryExit"
  "fold CT_08_collapsed_posture_confusion CT_08_CollapsedPosture_EntryExit"
  "fold CT_08_gaze_withdrawal_confusion CT_08_GazeWithdrawalConfusion_EntryExit"
  "fold CT_08_strong_confusion_disengagement CT_08_StrongConfusion_EntryExit"
  "fold EM_05_restrained_disagreement EM_05_RestrainedDisagreement_EntryExit"
  "fold EM_05_skeptical_monitoring EM_05_SkepticalMonitoring_EntryExit"
  "fold EM_07_disengaged_negative EM_07_DisengagedNegative_EntryExit"
  "fold EM_07_gaze_withdrawal_negative EM_07_GazeWithdrawalNegative_EntryExit"
  "fold AL_03_passive_acceptance AL_03_PassiveAcceptance_EntryExit"
  "note - ACT_09_NoteTakingLoop"
  "type - ACT_01_TypingPauseLook"
)
for b in "${builds[@]}"; do
  set -- $b; kind=$1; src=$2; label=$3
  [[ -n "$ONLY" && "$label" != *"$ONLY"* ]] && continue
  blend="$BL/$label.blend"
  case $kind in
    fold) run claude_review_fold_entry.py "$src" "$label" "$(w "$blend")" ;;
    note) run claude_review_notetaking.py "$(w "$blend")" ;;
    type) run claude_review_typing.py "$(w "$blend")" ;;
  esac
  rm -f "$blend"1
  for tag in F M; do
    fbx="$OUT/${label}_$tag.fbx"
    run claude_review_export.py "$(w "$blend")" "root_${label}_$tag" "$(w "$fbx")"
    if [[ ! -f "$fbx.meta" ]]; then
      guid=$(python -c "import uuid;print(uuid.uuid4().hex)" 2>/dev/null || "/d/Github/ReHear/Server/AzureSpeech/.venv/Scripts/python.exe" -c "import uuid;print(uuid.uuid4().hex)")
      sed "s/^guid: .*/guid: $guid/" Assets/06_Animation/Clips/ACT_12_Yawn_01_F.fbx.meta > "$fbx.meta"
    fi
    if [[ $label == ACT_01* && $tag == F ]]; then ref=Assets/06_Animation/Clips/ACT_01_LaptopTyping.fbx
    elif [[ $tag == F ]]; then ref=Assets/06_Animation/Clips/Female/BL_01_neutral_listening_F.fbx
    else ref=Assets/06_Animation/Clips/Male/BL_01_neutral_listening_M.fbx; fi
    run verify_clip_fbx.py "$(w "$blend")" "root_${label}_$tag" "$(w "$fbx")" "$(w "$ref")" | tee -a "$BL/verify.txt"
  done
done
