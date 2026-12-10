"""Dump parent-relative arm joint rotations of clip FBXs, frame by frame, to JSON (one file per clip, cached).
Used to check how far a gesture's wrist/elbow rotation is from the listening poses it gets cross-faded with:
a cross-fade between joint rotations close to 180 degrees apart spins the joint within a frame.

  blender -b --python dump_arm_local_rotations.py -- <out_dir> <clip.fbx> [<clip.fbx> ...]
"""
import bpy, sys, os, json

args = sys.argv[sys.argv.index("--") + 1:]
out_dir, files = args[0], args[1:]
os.makedirs(out_dir, exist_ok=True)
BONES = ["clavicle_l", "upperarm_l", "lowerarm_l", "hand_l", "clavicle_r", "upperarm_r", "lowerarm_r", "hand_r"]
for path in files:
    out = os.path.join(out_dir, os.path.splitext(os.path.basename(path))[0] + ".json")
    if os.path.exists(out) and os.path.getmtime(out) > os.path.getmtime(path):
        print("[DUMP] cached", os.path.basename(path), flush=True)
        continue
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=path, automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
    arm = next(o for o in bpy.data.objects if o.type == "ARMATURE")
    for o in bpy.data.objects:
        if o.type == "MESH":
            o.hide_viewport = True
    f0, f1 = (int(round(v)) for v in arm.animation_data.action.frame_range)
    sc = bpy.context.scene
    step = 1 if f1 - f0 <= 200 else 3
    data = {"frames": [f0, f1], "step": step, "bones": {b: [] for b in BONES},
            "world": {b: [] for b in ("hand_l", "hand_r", "lowerarm_l", "lowerarm_r")}}
    for f in range(f0, f1 + 1, step):
        sc.frame_set(f)
        bpy.context.view_layer.update()
        for b in BONES:
            pb = arm.pose.bones[b]
            q = (pb.parent.matrix.inverted() @ pb.matrix).to_quaternion()
            data["bones"][b].append([round(q.w, 5), round(q.x, 5), round(q.y, 5), round(q.z, 5)])
        for b in data["world"]:
            m = arm.matrix_world @ arm.pose.bones[b].matrix
            data["world"][b].append([round(v, 4) for v in m.to_translation()] + [round(v, 5) for v in m.to_quaternion()])
    json.dump(data, open(out, "w"))
    print("[DUMP]", os.path.basename(path), f0, f1, "step", step, flush=True)
print("[DUMP] DONE", flush=True)
