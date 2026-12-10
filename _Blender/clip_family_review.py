"""Review scene for any set of clip FBXs side by side, each the whole clip, repeating, labelled with its file name.

blender -b --python clip_family_review.py -- <out.blend> <clip.fbx>[|note] <clip.fbx>[|note] ...

A note such as "(before)" goes under the file name. Put a bare "-" between two groups to leave a gap (male / female).
"""
import bpy, math, os, sys

args = sys.argv[sys.argv.index("--") + 1:]
out_blend, specs = args[0], args[1:]
bpy.ops.wm.read_factory_settings(use_empty=True); sc = bpy.context.scene; sc.render.fps = 30
def fcurves_of(action):
    out = []
    for layer in action.layers:
        for strip in layer.strips:
            for cb in strip.channelbags: out.extend(cb.fcurves)
    return out
slots = []; x = 0.0
for spec in specs:
    if spec == "-": x += .4; continue
    path, _, note = spec.partition("|"); slots.append((path, note, x)); x += 1.05
centre = (slots[0][2] + slots[-1][2]) / 2
length = 0
for path, note, x in slots:
    name = os.path.splitext(os.path.basename(path))[0]
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=path, automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
    objs = [o for o in bpy.data.objects if o not in before]
    arm = next(o for o in objs if o.type == "ARMATURE"); arm.name = "root_" + name + ("_" + note.strip("()") if note else "")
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
            c.modifiers.new("CYCLES")                     # the clip repeats, as it does on a listener
    arm.location = (x - centre, 0, 0)
    col = bpy.data.collections.new(arm.name[5:]); sc.collection.children.link(col)
    for o in objs:
        for c in list(o.users_collection): c.objects.unlink(o)
        col.objects.link(o)
    family = name.split("_")[0] + "_" + name.split("_")[1] + "_"
    body = name.replace(family, family + chr(10), 1) + (chr(10) + note if note else "")
    curve = bpy.data.curves.new(arm.name + "_label", "FONT"); curve.body = body; curve.align_x = "CENTER"; curve.size = .045
    text = bpy.data.objects.new(curve.name, curve); text.location = (arm.location.x, 0, 1.47); text.rotation_euler = (math.pi / 2, 0, 0); col.objects.link(text)
    print("[FAMILY]", name, note, "seconds", round((f1 - f0) / 30, 1), flush=True)
sc.frame_start, sc.frame_end = 1, length + 1; sc.frame_set(1); sc.sync_mode = 'FRAME_DROP'
for o in bpy.data.objects: o.select_set(False)
bpy.ops.wm.save_as_mainfile(filepath=out_blend)
print("[FAMILY] saved", out_blend, flush=True)
