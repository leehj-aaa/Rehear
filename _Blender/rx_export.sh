#!/usr/bin/env bash
# Export built reaction blends (Review/EV/<label>.blend) to review FBX files and verify the rig.
#   bash _Blender/rx_export.sh <out folder under _Blender/Export> <label> [label ...]
# Clips built on a prop loop are verified against that loop, the others against the neutral listening loop.
set -uo pipefail
cd "$(dirname "$0")/.."
B="/c/Program Files/Blender Foundation/Blender 5.1/blender.exe"
w() { cygpath -w "$PWD/$1"; }
OUT="_Blender/Export/$1"; shift; mkdir -p "$OUT"
for L in "$@"; do for tag in F M; do (
  folder=$([[ $tag == F ]] && echo Female || echo Male)
  fbx="$OUT/${L}_$tag.fbx"
  "$B" -b --python "$(w _Blender/claude_review_export.py)" -- "$(w _Blender/Review/EV/$L.blend)" "root_${L}_$tag" "$(w $fbx)" >/dev/null 2>&1
  case "$L" in
    RX_07_*|RX_08_*|RX_01_*|RX_13_*|RX_25_*|RX_26_*) ref="Assets/06_Animation/Clips/ACT_09_NoteTaking_$tag.fbx" ;;
    # the typing loop is one shared female-rig file; the male build sits in the male listening rig
    RX_02_*|RX_14_*|RX_27_*) ref=$([[ $tag == F ]] && echo "Assets/06_Animation/Clips/ACT_01_LaptopTyping.fbx" || echo "Assets/06_Animation/Clips/Male/BL_01_neutral_listening_M.fbx") ;;
    *) ref="Assets/06_Animation/Clips/$folder/BL_01_neutral_listening_$tag.fbx" ;;
  esac
  echo "$L $tag $("$B" -b --python "$(w _Blender/verify_clip_fbx.py)" -- "$(w _Blender/Review/EV/$L.blend)" "root_${L}_$tag" "$(w $fbx)" "$(w $ref)" 2>&1 | grep -o '"ok": [a-z]*\|"bones": [0-9]*' | tr '\n' ' ')"
) & done; wait; done
