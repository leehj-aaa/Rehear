#!/usr/bin/env bash
# Export built EV posture blends to the Unity clips they ship as (EM_09, reserved evaluation) and verify the rig.
#   bash _Blender/ev_export.sh [builder label ...]      (no label = all eight)
# Builder labels (Review/EV/<label>.blend) keep their working names; the shipped files are
# Assets/06_Animation/Clips/{Female,Male}/EM_09_<name>_{F,M}.fbx. Existing .meta files (GUIDs) are kept.
set -uo pipefail
cd "$(dirname "$0")/.."
B="/c/Program Files/Blender Foundation/Blender 5.1/blender.exe"
w() { cygpath -w "$PWD/$1"; }
declare -A NAME=(
  [EV_01_evaluating_cheek]=evaluating_cheek [EV_02_chin_stroke]=chin_stroke [EV_03_finger_to_lips]=finger_to_lips
  [EV_04_chin_on_clasped_hands]=chin_on_clasped_hands [EV_05_lean_back_weigh]=lean_back_weigh
  [EV_06_lean_in_clasped]=lean_in_clasped [EV_07_still_scrutiny]=still_scrutiny [EV_08_hmm_tilt]=hmm_tilt)
LABELS=("$@"); [[ ${#LABELS[@]} -eq 0 ]] && LABELS=("${!NAME[@]}")
for L in "${LABELS[@]}"; do for tag in F M; do (
  folder=$([[ $tag == F ]] && echo Female || echo Male)
  fbx="Assets/06_Animation/Clips/$folder/EM_09_${NAME[$L]}_$tag.fbx"
  "$B" -b --python "$(w _Blender/claude_review_export.py)" -- "$(w _Blender/Review/EV/$L.blend)" "root_${L}_$tag" "$(w $fbx)" >/dev/null 2>&1
  if [[ ! -f "$fbx.meta" ]]; then
    guid=$(python -c "import uuid;print(uuid.uuid4().hex)")
    sed "s/^guid: .*/guid: $guid/" Assets/06_Animation/Clips/ACT_12_Yawn_01_F.fbx.meta > "$fbx.meta"
  fi
  ref="Assets/06_Animation/Clips/$folder/BL_01_neutral_listening_$tag.fbx"
  "$B" -b --python "$(w _Blender/verify_clip_fbx.py)" -- "$(w _Blender/Review/EV/$L.blend)" "root_${L}_$tag" "$(w $fbx)" "$(w $ref)" 2>&1 | grep -o '"clip": "[^"]*"\|"ok": [a-z]*' | tr '\n' ' '; echo
) & done; done; wait
