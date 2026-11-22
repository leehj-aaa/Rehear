"""Add rows to a review scene (ev_review.py output) where clips play on real audience characters, bones copied the way
Unity copies them (armature-space pose of the clip skeleton), so clothing problems show. Body only: the face curves of
the clip are not carried over.

blender -b --python chin_outfit_rows.py -- <review.blend> <first row> <clip.fbx>@<character.fbx>[|note] ... [ROW ...] [- ...]
"""
import bpy, math, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import chin_clearance_lib as L

args = sys.argv[sys.argv.index("--") + 1:]
blend, row, specs = args[0], int(args[1]), args[2:]
bpy.ops.wm.open_mainfile(filepath=blend)
sc = bpy.context.scene
slots = []; x = 0.0
for spec in specs:
    if spec == "-": x += .4; continue
    if spec == "ROW": row += 1; x = 0.0; continue
    pair, _, note = spec.partition("|"); clip, ch = pair.split("@"); slots.append((clip, ch, note, x, row)); x += 1.05
centre = max(s[3] for s in slots) / 2
length = sc.frame_end
for clip, ch, note, x, r in slots:
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=clip)
    tmp = [o for o in bpy.data.objects if o not in before]
    carm = next(o for o in tmp if o.type == "ARMATURE")
    f0, f1 = (int(round(v)) for v in carm.animation_data.action.frame_range)
    frames = []
    for f in range(f0, f1 + 1):
        sc.frame_set(f); frames.append(L.clip_mats(carm))
    world = carm.matrix_world.copy()
    for o in tmp: bpy.data.objects.remove(o, do_unlink=True)
    c = L.Character(ch)
    arm = c.arm; arm.matrix_world = world
    cname = os.path.basename(clip)[:-4]; chname = c.name[:8]
    arm.name = f"root_{cname}_{chname}" + ("_" + note.strip("()") if note else "")
    act = bpy.data.actions.new(arm.name); arm.animation_data_create(); arm.animation_data.action = act
    data = {pb.name: {"location": [], "rotation_quaternion": [], "scale": []} for pb in c.order}
    for i, m in enumerate(frames):
        c.pose_from(m, world)
        for pb in c.order:
            loc, rot, scl = pb.matrix_basis.decompose()
            d = data[pb.name]
            if d["rotation_quaternion"]:
                rot.make_compatible(d["rotation_quaternion"][-1])
            d["location"].append(loc); d["rotation_quaternion"].append(rot); d["scale"].append(scl)
    for pb in c.order:
        pb.rotation_mode = "QUATERNION"
        for prop, vals in data[pb.name].items():
            for idx in range(len(vals[0])):
                fc = act.fcurve_ensure_for_datablock(arm, f'pose.bones["{pb.name}"].{prop}', index=idx, group_name=pb.name)
                fc.keyframe_points.add(len(vals))
                co = []
                for k, v in enumerate(vals): co += [1 + k, v[idx]]
                fc.keyframe_points.foreach_set("co", co)
                for kp in fc.keyframe_points: kp.interpolation = "LINEAR"
                fc.update(); fc.modifiers.new("CYCLES")
    length = max(length, f1 - f0 + 1)
    arm.location = (x - centre, 0, r * 1.9)
    col = bpy.data.collections.new(arm.name[5:]); sc.collection.children.link(col)
    for o in c.objects:
        for cc in list(o.users_collection): cc.objects.unlink(o)
        col.objects.link(o)
    body = cname + "\n" + "on " + c.name + ("\n" + note if note else "")
    curve = bpy.data.curves.new(arm.name + "_label", "FONT"); curve.body = body; curve.align_x = "CENTER"; curve.size = .04
    text = bpy.data.objects.new(curve.name, curve); text.location = (arm.location.x, -0.35, r * 1.9 - 0.06)
    text.rotation_euler = (math.pi / 2, 0, 0); col.objects.link(text)
    print("[OUTFIT]", cname, chname, note, flush=True)
sc.frame_start, sc.frame_end = 1, length; sc.frame_set(1)
for o in bpy.data.objects: o.select_set(False)
bpy.ops.wm.save_as_mainfile(filepath=blend)
print("[OUTFIT] saved", blend, flush=True)
