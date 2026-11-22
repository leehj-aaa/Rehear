"""Review scene for the three CT_01 clips, each as the whole clip it is in the project, per gender:

    CT_01_comprehension_nod   CT_01_slide_speaker_tracking   CT_01_stable_comprehension     (M row, then F row)

Every character is its own clip file, so each keeps its own seated pose (leg spread, hand placement).
Clips start at frame 1 and repeat (the male clips are 6 s, the female ones 12 s).

blender -b --python ct01_review.py -- <out.blend> [folder with the clips; default: the new exports]
"""
import bpy, math, os, sys
from mathutils import Vector

args = sys.argv[sys.argv.index("--") + 1:]
out_blend = args[0]
FOLDER = args[1] if len(args) > 1 else r"D:\Github\ReHear\_Blender\Export\CT_01_nod_boost"
CLIPS = ["CT_01_comprehension_nod", "CT_01_slide_speaker_tracking", "CT_01_stable_comprehension"]

bpy.ops.wm.read_factory_settings(use_empty=True); sc = bpy.context.scene; sc.render.fps = 30
def fcurves_of(action):
    out = []
    for layer in action.layers:
        for strip in layer.strips:
            for cb in strip.channelbags: out.extend(cb.fcurves)
    return out
longest = 0; i = 0
for tag in ("M", "F"):
    for clip in CLIPS:
        name = f"{clip}_{tag}"
        before = set(bpy.data.objects)
        bpy.ops.import_scene.fbx(filepath=os.path.join(FOLDER, name + ".fbx"), automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
        objs = [o for o in bpy.data.objects if o not in before]
        arm = next(o for o in objs if o.type == "ARMATURE"); arm.name = "root_" + name
        act = arm.animation_data.action; act.name = name
        for layer in act.layers:                          # the object's own transform curves would pin every clip to the origin
            for strip in layer.strips:
                for cb in strip.channelbags:
                    for fc in [fc for fc in cb.fcurves if not fc.data_path.startswith("pose.bones")]: cb.fcurves.remove(fc)
        f0, f1 = (int(round(v)) for v in act.frame_range); longest = max(longest, f1 - f0)
        actions = [act] + [o.data.shape_keys.animation_data.action for o in objs if o.type == "MESH" and o.data.shape_keys
                           and o.data.shape_keys.animation_data and o.data.shape_keys.animation_data.action]
        for action in actions:
            for c in fcurves_of(action):
                for kp in c.keyframe_points: kp.co[0] += 1 - f0
                c.update()
                c.modifiers.new("CYCLES")                  # the clip repeats, as it does on a listener
        arm.location = ((i - 2.5) * 1.0 + (0.25 if tag == "F" else -0.25), 0, 0)
        col = bpy.data.collections.new(name); sc.collection.children.link(col)
        for o in objs:
            for c in list(o.users_collection): c.objects.unlink(o)
            col.objects.link(o)
        curve = bpy.data.curves.new(name + "_label", "FONT"); curve.body = name.replace("CT_01_", "CT_01_" + chr(10)); curve.align_x = "CENTER"; curve.size = .045
        text = bpy.data.objects.new(curve.name, curve); text.location = (arm.location.x, 0, 1.47); text.rotation_euler = (math.pi / 2, 0, 0); col.objects.link(text)
        print("[REVIEW]", name, "frames", f1 - f0, flush=True)
        i += 1
sc.frame_start, sc.frame_end = 1, longest; sc.frame_set(1)
sc.sync_mode = 'FRAME_DROP'                               # play at the real speed even if the viewport is slow
for o in bpy.data.objects: o.select_set(False)
bpy.ops.wm.save_as_mainfile(filepath=out_blend)
cam_data = bpy.data.cameras.new("C"); cam = bpy.data.objects.new("C", cam_data); sc.collection.objects.link(cam); sc.camera = cam
sc.render.engine = 'BLENDER_WORKBENCH'; sc.display.shading.light = 'STUDIO'; sc.display.shading.color_type = 'SINGLE'
sc.display.shading.single_color = (.78, .74, .7); sc.display.shading.show_cavity = True
os.makedirs(r"D:\Github\ReHear\_Blender\Review\CT_01_nod_boost", exist_ok=True)
for fr in (1, 40, 90, 150, 240):
    sc.frame_set(fr); sc.render.resolution_x, sc.render.resolution_y = 1900, 560
    target = Vector((0, 0, 0.78)); cam.location = target + Vector((0.2, -11.5, 0.9))
    cam.rotation_euler = (target - cam.location).to_track_quat('-Z', 'Y').to_euler(); cam_data.lens = 60
    sc.render.filepath = rf"D:\Github\ReHear\_Blender\Review\CT_01_nod_boost\clips_f{fr:03d}.png"; bpy.ops.render.render(write_still=True)
sc.frame_set(1)
print("[REVIEW] saved", out_blend, flush=True)
