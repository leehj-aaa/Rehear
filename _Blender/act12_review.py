"""Review scene for the four ACT_12 yawn clips as they are in the project, labelled with their file names:

    ACT_12_Yawn_01_M   ACT_12_Yawn_02_M   ACT_12_Yawn_01_F   ACT_12_Yawn_02_F

01 yawns into a hand, 02 is the bare one (the male 02 is a suppressed, closed-mouth yawn). Each clip repeats.

blender -b --python act12_review.py -- <out.blend>
"""
import bpy, math, os, sys

out_blend = sys.argv[sys.argv.index("--") + 1]
CLIPS = os.path.join("D:" + os.sep, "Github", "ReHear", "Assets", "06_Animation", "Clips")
NAMES = ["ACT_12_Yawn_01_M", "ACT_12_Yawn_02_M", "ACT_12_Yawn_01_F", "ACT_12_Yawn_02_F"]
# optional: -- <out.blend> <new ACT_12_Yawn_02_M.fbx> <shipped copy of it>  -> shows the shipped one as "(before)" next to the new one
NEW_02M, OLD_02M = (sys.argv[sys.argv.index("--") + 2:] + [None, None])[:2]
TAKES = []
for name in NAMES:
    if name == "ACT_12_Yawn_02_M" and NEW_02M:
        TAKES += [(OLD_02M, name, "(before)"), (NEW_02M, name, "")]
    else:
        TAKES.append((os.path.join(CLIPS, name + ".fbx"), name, ""))
bpy.ops.wm.read_factory_settings(use_empty=True); sc = bpy.context.scene; sc.render.fps = 30
def fcurves_of(action):
    out = []
    for layer in action.layers:
        for strip in layer.strips:
            for cb in strip.channelbags: out.extend(cb.fcurves)
    return out
length = 0
for i, (path, name, note) in enumerate(TAKES):
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=path, automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
    objs = [o for o in bpy.data.objects if o not in before]
    arm = next(o for o in objs if o.type == "ARMATURE"); arm.name = "root_" + name + ("_before" if note else "")
    act = arm.animation_data.action; act.name = name
    for layer in act.layers:                              # the object's own transform curves would pin every clip to the origin
        for strip in layer.strips:
            for cb in strip.channelbags:
                for fc in [fc for fc in cb.fcurves if not fc.data_path.startswith("pose.bones")]: cb.fcurves.remove(fc)
    f0, f1 = (int(round(v)) for v in act.frame_range); length = max(length, f1 - f0)
    for action in [act] + [o.data.shape_keys.animation_data.action for o in objs if o.type == "MESH" and o.data.shape_keys
                           and o.data.shape_keys.animation_data and o.data.shape_keys.animation_data.action]:
        for c in fcurves_of(action):
            for kp in c.keyframe_points: kp.co[0] += 1 - f0
            c.update()
            c.modifiers.new("CYCLES")
    arm.location = ((i - (len(TAKES) - 1) / 2) * 1.05, 0, 0)
    col = bpy.data.collections.new(arm.name[5:]); sc.collection.children.link(col)
    for o in objs:
        for c in list(o.users_collection): c.objects.unlink(o)
        col.objects.link(o)
    curve = bpy.data.curves.new(arm.name + "_label", "FONT"); curve.body = name + (chr(10) + note if note else ""); curve.align_x = "CENTER"; curve.size = .05
    text = bpy.data.objects.new(curve.name, curve); text.location = (arm.location.x, 0, 1.42); text.rotation_euler = (math.pi / 2, 0, 0); col.objects.link(text)
    print("[ACT12REVIEW]", name, "frames", f1 - f0, flush=True)
sc.frame_start, sc.frame_end = 1, length + 1; sc.frame_set(1); sc.sync_mode = 'FRAME_DROP'
for o in bpy.data.objects: o.select_set(False)
bpy.ops.wm.save_as_mainfile(filepath=out_blend)
print("[ACT12REVIEW] saved", out_blend, flush=True)
