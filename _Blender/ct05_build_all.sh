#!/bin/bash
# CT_05 head_tilt_recheck: retime, pose variation, export, for both clips.
cd /d/Github/ReHear
B="/c/Program Files/Blender Foundation/Blender 5.1/blender.exe"
R=D:/Github/ReHear/_Blender
for t in F M; do
  W="$R/Export/CT_05_head_tilt_recheck/CT_05_head_tilt_recheck_${t}_work.blend"
  "$B" -b --python _Blender/ct05_tilt_earlier.py -- "$R/fbx_backup/ct05_before_retime/CT_05_head_tilt_recheck_$t.fbx" "$W" 2>&1 | grep "^\[CT05\] {\|Error\|Traceback\|line [0-9]" | cut -c1-420
  "$B" -b --python _Blender/ct05_pose_variation.py -- $t "$W" 2>&1 | grep "^\[CT05POSE\] [FM]\|Error\|Traceback\|line [0-9]" | cut -c1-1200
  "$B" -b --python _Blender/export_act10_laugh_single.py -- "$W" root "$R/Export/CT_05_head_tilt_recheck/CT_05_head_tilt_recheck_$t.fbx" 2>&1 | grep "^\[EXPORT1\]\|Error\|Traceback" | cut -c1-200
done
