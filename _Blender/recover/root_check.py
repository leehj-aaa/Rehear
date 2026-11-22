"""Recovery 2026-11-22: does a clip FBX carry an offset on the rig object itself (position / rotation / scale of the
armature node, constant or animated)? Unity plays that on the character root, so a baked review-scene offset would
throw the listener off their chair.   blender -b --python root_check.py -- <clip.fbx> <out.json>"""
import bpy, sys, json
clip, out = sys.argv[sys.argv.index("--") + 1:][:2]
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=clip)
arm = next(o for o in bpy.data.objects if o.type == "ARMATURE")
sc = bpy.context.scene
act = arm.animation_data.action if arm.animation_data else None
f0, f1 = (int(round(v)) for v in act.frame_range) if act else (1, 1)
obj_curves = []
if act:
    for layer in act.layers:
        for strip in layer.strips:
            for bag in strip.channelbags:
                for fc in bag.fcurves:
                    if not fc.data_path.startswith("pose.bones"): obj_curves.append(fc.data_path)
rows = []
for f in sorted({f0, (f0 + f1) // 2, f1}):
    sc.frame_set(f)
    m = arm.matrix_world
    loc = [round(v, 4) for v in m.to_translation()]
    rot = [round(v, 3) for v in m.to_euler()]
    scl = [round(v, 5) for v in m.to_scale()]
    pel = arm.pose.bones.get("pelvis")
    wp = [round(v, 4) for v in (m @ pel.matrix).to_translation()] if pel else None
    rows.append(dict(frame=f, loc=loc, rot=rot, scale=scl, pelvis_world=wp))
json.dump(dict(clip=clip, node=arm.name, parent=arm.parent.name if arm.parent else None, range=[f0, f1],
               object_curves=sorted(set(obj_curves)), samples=rows), open(out, "w"))
print("[ROOT]", clip)
