#!/usr/bin/env bash
# Recovery 2026-11-22: rebuild ClaudeReview clips into a staging folder (not into Assets), several at once.
#   bash _Blender/recover/build_staged.sh "<kind> <src> <label>" ...
# Sources are read from Assets/06_Animation/Clips (they must already be the morning versions).
set -uo pipefail
cd "$(dirname "$0")/../.."
B="/c/Program Files/Blender Foundation/Blender 5.1/blender.exe"
OUT="_Blender/recover/out/Assets/06_Animation/Clips/ClaudeReview"
BL="$OUT/Blend~"
mkdir -p "$BL"
w() { cygpath -w "$PWD/$1"; }
run() { "$B" -b --python "$(w _Blender/$1)" -- "${@:2}" 2>&1 | grep -E "^\[(FOLD|NOTE|TYPE|EXPORT|VERIFY)\]|Traceback|Error:" || true; }
one() {
  set -- $1; kind=$1; src=$2; label=$3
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
  done
  echo "[DONE] $label"
}
for b in "$@"; do one "$b" > "$BL/$(echo "$b" | awk '{print $3}').log" 2>&1 & done
wait
cat "$BL"/*.log | cut -c1-220
ls -la "$OUT" | awk '{print $5, $9}'
