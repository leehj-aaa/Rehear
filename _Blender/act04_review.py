"""Review scene for ACT_04_DrowsyNod: the shipped clip and the new one side by side, each the whole clip, repeating.

blender -b --python act04_review.py -- <out.blend>
"""
import bpy, math, os, sys
from mathutils import Vector

out_blend = sys.argv[sys.argv.index("--") + 1]
TAKES = [(r"D:\Github\ReHear\_Blender\fbx_backup\act04_before_nod\ACT_04_DrowsyNod.fbx", "ACT_04_DrowsyNod", "(before)"),
         (r"D:\Github\ReHear\_Blender\Export\ACT_04_DrowsyNod\ACT_04_DrowsyNod.fbx", "ACT_04_DrowsyNod", "")]
OUT = r"D:\Github\ReHear\_Blender\Review\ACT_04_DrowsyNod"
os.makedirs(OUT, exist_ok=True)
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
    act = arm.animation_data.action
    for layer in act.layers:
        for strip in layer.strips:
            for cb in strip.channelbags:
                for fc in [fc for fc in cb.fcurves if not fc.data_path.startswith("pose.bones")]: cb.fcurves.remove(fc)
    f0, f1 = (int(round(v)) for v in act.frame_range); length = max(length, f1 - f0)
    for action in [act] + [o.data.shape_keys.animation_data.action for o in objs if o.type == "MESH" and o.data.shape_keys
                           and o.data.shape_keys.animation_data and o.data.shape_keys.animation_data.action]:
        for c in fcurves_of(action):
            for kp in c.keyframe_points: kp.co[0] += 1 - f0
            c.update()
    arm.location = ((i - 0.5) * 1.2, 0, 0)
    col = bpy.data.collections.new(arm.name[5:]); sc.collection.children.link(col)
    for o in objs:
        for c in list(o.users_collection): c.objects.unlink(o)
        col.objects.link(o)
    curve = bpy.data.curves.new(arm.name + "_label", "FONT"); curve.body = name + (chr(10) + note if note else ""); curve.align_x = "CENTER"; curve.size = .05
    text = bpy.data.objects.new(curve.name, curve); text.location = (arm.location.x, 0, 1.40); text.rotation_euler = (math.pi / 2, 0, 0); col.objects.link(text)
sc.frame_start, sc.frame_end = 1, length + 1; sc.frame_set(1); sc.sync_mode = 'FRAME_DROP'
for o in bpy.data.objects: o.select_set(False)
bpy.ops.wm.save_as_mainfile(filepath=out_blend)
cam_data = bpy.data.cameras.new("C"); cam = bpy.data.objects.new("C", cam_data); sc.collection.objects.link(cam); sc.camera = cam
sc.render.engine = 'BLENDER_WORKBENCH'; sc.display.shading.light = 'STUDIO'; sc.display.shading.color_type = 'SINGLE'
sc.display.shading.single_color = (.78, .74, .7); sc.display.shading.show_cavity = True
for fr, tag in ((1, "start"), (28, "lifted"), (52, "bottom"), (61, "startle"), (85, "awake")):
    for view, off, lens in (("front", Vector((0.1, -4.6, 0.4)), 60), ("side", Vector((-5.2, -0.3, 0.3)), 60)):
        sc.frame_set(fr); sc.render.resolution_x, sc.render.resolution_y = 900, 600
        target = Vector((0, 0, 0.78)); cam.location = target + off; cam.rotation_euler = (target - cam.location).to_track_quat('-Z', 'Y').to_euler(); cam_data.lens = lens
        sc.render.filepath = rf"{OUT}\{view}_{fr:03d}_{tag}.png"; bpy.ops.render.render(write_still=True)
sc.frame_set(1)
print("[ACT04REVIEW] saved", out_blend, flush=True)
