"""Dump key joint positions of a clip FBX (armature space, cm) at every 5th frame, for the transition audit.
blender -b --python transition_pose_dump.py -- <clip.fbx> <out.json>"""
import bpy, sys, json
clip, out = sys.argv[sys.argv.index("--") + 1:][:2]
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=clip)
arm = next(o for o in bpy.data.objects if o.type == "ARMATURE")
for o in list(bpy.data.objects):
    if o.type == "MESH": bpy.data.objects.remove(o, do_unlink=True)
sc = bpy.context.scene
f0, f1 = (int(round(v)) for v in arm.animation_data.action.frame_range)
J = ["hand_l", "hand_r", "lowerarm_l", "lowerarm_r", "calf_l", "calf_r", "foot_l", "foot_r", "head", "spine_05", "pelvis"]
k = 100.0 * arm.matrix_world.to_scale()[0]          # armature units -> cm
frames = sorted(set(range(f0, f1 + 1, 5)) | {f0, f1})
res = {"clip": clip, "range": [f0, f1], "fps": sc.render.fps, "frames": frames, "joints": J, "pos": []}
for f in frames:
    sc.frame_set(f)
    res["pos"].append([[round(c * k, 2) for c in arm.pose.bones[j].matrix.translation] for j in J])
json.dump(res, open(out, "w"))
print("[DUMP]", clip)
