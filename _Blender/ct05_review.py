"""Review scene for every CT_05 clip, per gender, each the whole clip, labelled with its file name:

    CT_05_confused_glance   CT_05_head_tilt_recheck (before)   CT_05_head_tilt_recheck   CT_05_trying_to_understand

confused_glance and trying_to_understand are the clips in the project as they are; head_tilt_recheck is shown as
shipped (before) and as rebuilt (tilt right at the start, feet and folded arms re-posed).

blender -b --python ct05_review.py -- <out.blend>
"""
import bpy, math, os, sys
from mathutils import Vector

out_blend = sys.argv[sys.argv.index("--") + 1]
BEFORE = r"D:\Github\ReHear\_Blender\fbx_backup\ct05_before_retime"
AFTER = r"D:\Github\ReHear\_Blender\Export\CT_05_head_tilt_recheck"
CLIPS = r"D:\Github\ReHear\Assets\06_Animation\Clips"
TAKES = []
for tag, folder in (("M", "Male"), ("F", "Female")):
    TAKES += [(os.path.join(CLIPS, folder), f"CT_05_confused_glance_{tag}", ""), (BEFORE, f"CT_05_head_tilt_recheck_{tag}", "(before)"),
              (AFTER, f"CT_05_head_tilt_recheck_{tag}", ""), (os.path.join(CLIPS, folder), f"CT_05_trying_to_understand_{tag}", "")]
OUT = r"D:\Github\ReHear\_Blender\Review\CT_05_head_tilt_recheck"
os.makedirs(OUT, exist_ok=True)
bpy.ops.wm.read_factory_settings(use_empty=True); sc = bpy.context.scene; sc.render.fps = 30
def fcurves_of(action):
    out = []
    for layer in action.layers:
        for strip in layer.strips:
            for cb in strip.channelbags: out.extend(cb.fcurves)
    return out
length = 0
for i, (folder, name, note) in enumerate(TAKES):
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=os.path.join(folder, name + ".fbx"), automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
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
            c.modifiers.new("CYCLES")                      # the clip repeats, as it does on a listener
    arm.location = ((i - 3.5) * 1.0 + (.2 if i > 3 else -.2), 0, 0)
    col = bpy.data.collections.new(arm.name[5:]); sc.collection.children.link(col)
    for o in objs:
        for c in list(o.users_collection): c.objects.unlink(o)
        col.objects.link(o)
    curve = bpy.data.curves.new(arm.name + "_label", "FONT"); curve.body = name.replace("CT_05_", "CT_05_" + chr(10)) + (chr(10) + note if note else ""); curve.align_x = "CENTER"; curve.size = .045
    text = bpy.data.objects.new(curve.name, curve); text.location = (arm.location.x, 0, 1.46); text.rotation_euler = (math.pi / 2, 0, 0); col.objects.link(text)
sc.frame_start, sc.frame_end = 1, length + 1; sc.frame_set(1); sc.sync_mode = 'FRAME_DROP'
for o in bpy.data.objects: o.select_set(False)
bpy.ops.wm.save_as_mainfile(filepath=out_blend)
cam_data = bpy.data.cameras.new("C"); cam = bpy.data.objects.new("C", cam_data); sc.collection.objects.link(cam); sc.camera = cam
sc.render.engine = 'BLENDER_WORKBENCH'; sc.display.shading.light = 'STUDIO'; sc.display.shading.color_type = 'SINGLE'
sc.display.shading.single_color = (.78, .74, .7); sc.display.shading.show_cavity = True
for fr, tag in ((1, "start"), (31, "1s"), (58, "new_peak"), (150, "F_old_peak"), (176, "M_old_peak")):
    sc.frame_set(fr); sc.render.resolution_x, sc.render.resolution_y = 2000, 480
    target = Vector((0, 0, 0.82)); cam.location = target + Vector((0, -11.5, 0.25)); cam.rotation_euler = (target - cam.location).to_track_quat('-Z', 'Y').to_euler(); cam_data.lens = 60
    sc.render.filepath = rf"{OUT}\front_{fr:03d}_{tag}.png"; bpy.ops.render.render(write_still=True)
# close-ups of the crossed arms and the feet, shipped next to new, to check the pose variation for clipping
arms = [o for o in bpy.data.objects if o.type == "ARMATURE" and "head_tilt" in o.name]
for fr in (1, 58):
    sc.frame_set(fr); sc.render.resolution_x, sc.render.resolution_y = 700, 700
    for a in arms:
        x = a.location.x
        for tag, target, off, lens in (("arms_front", Vector((x, 0, 0.92)), Vector((0, -2.0, 0.15)), 70), ("arms_side", Vector((x, 0, 0.92)), Vector((1.5, -1.5, 0.3)), 70),
                                       ("feet_front", Vector((x, -0.55, 0.15)), Vector((0, -1.9, 0.9)), 60), ("feet_side", Vector((x, -0.5, 0.15)), Vector((1.7, -0.9, 0.5)), 60)):
            cam.location = target + off; cam.rotation_euler = (target - cam.location).to_track_quat('-Z', 'Y').to_euler(); cam_data.lens = lens
            sc.render.filepath = rf"{OUT}\close_{a.name[5:]}_{tag}_{fr:03d}.png"; bpy.ops.render.render(write_still=True)
sc.frame_set(1)
print("[CT05REVIEW] saved", out_blend, flush=True)
