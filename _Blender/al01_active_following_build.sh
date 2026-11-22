#!/bin/bash
# AL_01 active_following: F gets natural hands, then both F and M get the richer positive face; export both.
cd /d/Github/ReHear
B="/c/Program Files/Blender Foundation/Blender 5.1/blender.exe"; R=D:/Github/ReHear/_Blender; X="$R/Export/AL_01_active_following"
"$B" -b --python _Blender/al01_active_following_hands.py -- "$R/fbx_backup/al01_before_retime/AL_01_active_following_F.fbx" "$X/AL_01_active_following_F_work.blend" 2>&1 | grep "^\[AL01HANDS\] {\|Error\|Traceback\|line [0-9]" | sed 's/.*.first_to_last/first_to_last/' | cut -c1-900
"$B" -b --python _Blender/face_positive_boost.py -- "$X/AL_01_active_following_F_work.blend" "$X/AL_01_active_following_F_work.blend" "$R/Review/AL_01/face" 2>&1 | grep "^\[FACEBOOST\] AL\|Error\|Traceback\|line [0-9]" | cut -c1-900
"$B" -b --python _Blender/face_positive_boost.py -- "$R/fbx_backup/al01_before_retime/AL_01_active_following_M.fbx" "$X/AL_01_active_following_M_work.blend" "$R/Review/AL_01/face" 2>&1 | grep "^\[FACEBOOST\] AL\|Error\|Traceback\|line [0-9]" | cut -c1-900
for t in F M; do "$B" -b --python _Blender/export_act10_laugh_single.py -- "$X/AL_01_active_following_${t}_work.blend" root "$X/AL_01_active_following_$t.fbx" 2>&1 | grep "^\[EXPORT1\]\|Error\|Traceback" | cut -c1-200; done
