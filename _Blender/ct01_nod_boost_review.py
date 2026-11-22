"""Review scene for ct01_nod_boost.py: each character plays only the window Unity plays in the study, at Unity's speed.

Six takes side by side: the shipped male nod, the new male nod, and the new double take, then the same for the female
(her single nod now carries the body too). Each take starts on its own frame, as listeners do in the room, and eases
back to the pose it started from the way Unity blends a finished nod back into listening, so the scene loops cleanly.

blender -b --python ct01_nod_boost_review.py -- <out.blend>
"""
import bpy, math, os, sys

out_blend = sys.argv[sys.argv.index("--") + 1]
NEW = r"D:\Github\ReHear\_Blender\Export\CT_01_nod_boost"
OLD = r"D:\Github\ReHear\_Blender\fbx_backup\ct01_before_nod_boost"
WINDOWS = {"F": dict(single=(.09, .205), double=(.223, .383)), "M": dict(single=(.16, .36), double=(.667, .983))}
PLAY = {"single": 1.45, "double": 1.9}                    # seconds Unity plays each window for
# Labels carry the real clip name. "take 1" / "take 2" are the two stretches of that one clip Unity plays as
# CT_01.comprehension_nod; they are not separate catalog entries.
TAKES = [("M", OLD, "single", "CT_01_comprehension_nod_M|before"), ("M", NEW, "single", "CT_01_comprehension_nod_M|take 1"),
         ("M", NEW, "double", "CT_01_comprehension_nod_M|take 2"),
         ("F", OLD, "single", "CT_01_comprehension_nod_F|before"), ("F", NEW, "single", "CT_01_comprehension_nod_F|take 1"),
         ("F", NEW, "double", "CT_01_comprehension_nod_F|take 2")]
STARTS = [8, 8, 30, 20, 20, 46]                           # before/after pairs start together so they can be compared
RETURN = 16                                               # frames to ease back to the starting pose
def ss(x):
    x = max(0.0, min(1.0, x)); return x * x * (3 - 2 * x)

bpy.ops.wm.read_factory_settings(use_empty=True); sc = bpy.context.scene; sc.render.fps = 30
def fcurves_of(action):
    out = []
    for layer in action.layers:
        for strip in layer.strips:
            for cb in strip.channelbags: out.extend(cb.fcurves)
    return out
longest = 0
for i, (tag, folder, take, label) in enumerate(TAKES):
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=os.path.join(folder, f"CT_01_comprehension_nod_{tag}.fbx"), automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
    objs = [o for o in bpy.data.objects if o not in before]
    arm = next(o for o in objs if o.type == "ARMATURE"); arm.name = "root_" + label.replace("|", "_").replace(" ", "_")
    act = arm.animation_data.action; f0, f1 = (int(round(v)) for v in act.frame_range); n = f1 - f0
    for layer in act.layers:                              # the object's own transform curves would pin every take to the origin
        for strip in layer.strips:
            for cb in strip.channelbags:
                for fc in [fc for fc in cb.fcurves if not fc.data_path.startswith("pose.bones")]: cb.fcurves.remove(fc)
    a, b = (f0 + round(n * w) for w in WINDOWS[tag][take])
    START = STARTS[i]
    frames = round(PLAY[take] * 30); scale = frames / (b - a); longest = max(longest, START + frames + RETURN)
    actions = [act] + [o.data.shape_keys.animation_data.action for o in objs if o.type == "MESH" and o.data.shape_keys
                       and o.data.shape_keys.animation_data and o.data.shape_keys.animation_data.action]
    for action in actions:
        for c in fcurves_of(action):
            first, last = c.evaluate(a), c.evaluate(b)
            keep = [(START + (kp.co[0] - a) * scale, kp.co[1]) for kp in c.keyframe_points if a <= kp.co[0] <= b]
            pts = c.keyframe_points
            while len(pts): pts.remove(pts[0], fast=True)
            # hold the window's first pose before it, then ease the last pose back into the first
            back = [(START + frames + k, last + (first - last) * ss(k / RETURN)) for k in range(1, RETURN + 1)]
            for t, v in [(1, first)] + keep + back + [(400, first)]:
                pts.insert(t, v, options={'FAST'}).interpolation = 'LINEAR'
            c.update()
    arm.location = ((i - (len(TAKES) - 1) / 2) * 1.0 + (0.2 if tag == "F" else -0.2), 0, 0)
    col = bpy.data.collections.new(label.replace("|", " ")); sc.collection.children.link(col)
    for o in objs:
        for c in list(o.users_collection): c.objects.unlink(o)
        col.objects.link(o)
    curve = bpy.data.curves.new(label.replace("|", " ") + "_label", "FONT"); curve.body = label.replace("|", chr(10))
    curve.align_x = "CENTER"; curve.size = .042
    text = bpy.data.objects.new(curve.name, curve); text.location = (arm.location.x, 0, 1.47); text.rotation_euler = (math.pi / 2, 0, 0); col.objects.link(text)
    print("[REVIEW]", label, "source frames", (a, b), "played over", frames, "frames", flush=True)
sc.frame_start, sc.frame_end = 1, longest + 8; sc.frame_set(40)
for o in bpy.data.objects: o.select_set(False)
bpy.ops.wm.save_as_mainfile(filepath=out_blend)
# stills at the bottom of the first nod, for a quick check
cam_data = bpy.data.cameras.new("C"); cam = bpy.data.objects.new("C", cam_data); sc.collection.objects.link(cam); sc.camera = cam
sc.render.engine = 'BLENDER_WORKBENCH'; sc.display.shading.light = 'STUDIO'; sc.display.shading.color_type = 'SINGLE'
sc.display.shading.single_color = (.78, .74, .7); sc.display.shading.show_cavity = True
from mathutils import Vector
os.makedirs(r"D:\Github\ReHear\_Blender\Review\CT_01_nod_boost", exist_ok=True)
for fr in (1, 24, 34, 48, 62, 76, longest + 8):
    sc.frame_set(fr); sc.render.resolution_x, sc.render.resolution_y = 1900, 560
    target = Vector((0, 0, 0.78)); cam.location = target + Vector((0.2, -11.5, 0.9))
    cam.rotation_euler = (target - cam.location).to_track_quat('-Z', 'Y').to_euler(); cam_data.lens = 60
    sc.render.filepath = rf"D:\Github\ReHear\_Blender\Review\CT_01_nod_boost\row_f{fr:03d}.png"; bpy.ops.render.render(write_still=True)
for fr, name in ((26, "side_single"), (48, "side_double")):
    sc.frame_set(fr); sc.render.resolution_x, sc.render.resolution_y = 1900, 620
    target = Vector((0, 0, 0.95)); cam.location = target + Vector((-9.0, -0.6, 0.3))
    cam.rotation_euler = (target - cam.location).to_track_quat('-Z', 'Y').to_euler(); cam_data.lens = 70
    sc.render.filepath = rf"D:\Github\ReHear\_Blender\Review\CT_01_nod_boost\{name}.png"; bpy.ops.render.render(write_still=True)
sc.frame_set(40)
print("[REVIEW] saved", out_blend, flush=True)
