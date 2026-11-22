#!/usr/bin/env bash
# Rebuild posture clips and render the audit pictures.
#   [STRIP_SECS="1.0 1.4 ..."] [HOLD_SEC=4.3] bash _Blender/ev_audit.sh <tag> <label> [label ...]
# Writes Review/EV/<tag>/<label>/: time strips (sheet_root_*.png) and big close-ups of every hand at the hold
# (hands/sheet.png), and prints the build report numbers.
set -uo pipefail
cd "$(dirname "$0")"
B="/c/Program Files/Blender Foundation/Blender 5.1/blender.exe"
TAG="$1"; shift
for L in "$@"; do (
  "$B" -b --python ev_posture_build.py -- "$(cygpath -w "$PWD/Review/EV/$L.blend")" "$L" > "Review/EV/$L.full.log" 2>&1
  grep -E '^\[EV\] [A-Z]|Traceback|Error|line [0-9]+' "Review/EV/$L.full.log" > "Review/EV/$L.log"
  rm -rf "Review/EV/$TAG/$L"
  "$B" -b --python ev_strip.py -- "$(cygpath -w "$PWD/Review/EV/$L.blend")" "$(cygpath -w "$PWD/Review/EV/$TAG/$L")" ${STRIP_SECS:-1.0 1.4 1.8 4.3 7.0 7.5} >/dev/null 2>&1
  python ev_strip_sheet.py "Review/EV/$TAG/$L" >/dev/null
  "$B" -b --python ev_hands_check.py -- "$(cygpath -w "$PWD/Review/EV/$L.blend")" "$(cygpath -w "$PWD/Review/EV/$TAG/$L/hands")" ${HOLD_SEC:-4.3} >/dev/null 2>&1
  python ev_hand_sheet.py "Review/EV/$TAG/$L/hands" >/dev/null
) & done; wait
for L in "$@"; do for g in F M; do
  line=$(grep " $g {" "Review/EV/$L.log")
  echo "$L $g $(echo "$line" | grep -o '"min_face_clear": [-0-9.]*' ) $(echo "$line" | grep -o '"max_twist_deg": {[^}]*}') $(echo "$line" | grep -o '"max_wrist_bend": {[^}]*}') $(echo "$line" | grep -o '"contact_gap": [^]]*\]') $(echo "$line" | grep -o '"table": {[^}]*}')"
done; done
for L in "$@"; do grep -h -B2 -A8 'Traceback' "Review/EV/$L.full.log" | tail -14; done | head -40
