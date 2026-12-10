"""Rebake ACT_09 NoteTaking onto a reference Generic rig (root + meshes), merge the authored
pencil-grip finger rotations from NoteHandTransfer.fbx, and close the clip into a seamless loop.

blender -b --python rebuild_notetaking_v2.py -- REF.fbx SRC.fbx FINGERS.fbx OUT.fbx OUT.blend LOOP_FRAMES RENDER_DIR
"""
import bpy, sys, time, math
from pathlib import Path
from mathutils import Matrix, Quaternion, Vector

argv = sys.argv[sys.argv.index("--")+1:]
REF, SRC, MOCAP, OUT_FBX, OUT_BLEND = (Path(a) for a in argv[:5])
LOOP_K = int(argv[5])
RENDER_DIR = Path(argv[6]) if len(argv) > 6 else None
GRIP_FRAME_OFFSET = int(argv[7]) if len(argv) > 7 else 17   # frame index inside the MoCap clip used as the static pen grip
FINGER_PREFIXES = ("thumb_", "index_", "middle_", "ring_", "pinky_")
t0 = time.time()
def log(*a): print("[REBUILD]", f"{time.time()-t0:6.1f}s", *a, flush=True)

def action_fcurves(a):
    if hasattr(a, "fcurves"): return list(a.fcurves)
    fcs = []
    for layer in a.layers:
        for strip in layer.strips:
            for cb in strip.channelbags: fcs.extend(cb.fcurves)
    return fcs

def rest_rel(bone):
    return (bone.parent.matrix_local.inverted() @ bone.matrix_local) if bone.parent else bone.matrix_local.copy()

def pose_local(pb):
    return (pb.parent.matrix.inverted() @ pb.matrix) if pb.parent else pb.matrix.copy()

def import_fbx(path):
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=str(path), automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
    objs = [o for o in bpy.data.objects if o not in before]
    arm = next(o for o in objs if o.type == "ARMATURE")
    return arm, objs

def smoothstep(x):
    x = max(0.0, min(1.0, x)); return x * x * (3 - 2 * x)

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
scene.render.fps = 30

# ---- reference rig + meshes
ref, ref_objs = import_fbx(REF)
assert ref.name == "root", ref.name
ref_meshes = [o for o in ref_objs if o.type == "MESH"]
log("reference", REF.name, len(ref.data.bones), "bones", len(ref_meshes), "meshes")
for o in bpy.data.objects:
    if o.animation_data: o.animation_data_clear()
    if o.type == "MESH" and o.data.shape_keys and o.data.shape_keys.animation_data:
        o.data.shape_keys.animation_data_clear()
for a in list(bpy.data.actions): bpy.data.actions.remove(a)
for pb in ref.pose.bones:
    pb.matrix_basis = Matrix.Identity(4); pb.rotation_mode = 'QUATERNION'

# ---- body motion source and finger source
src, src_objs = import_fbx(SRC)
src_action = src.animation_data.action
s0, s1 = (int(round(v)) for v in src_action.frame_range)
fin, fin_objs = import_fbx(MOCAP)
fin_action = fin.animation_data.action
g0, g1 = (int(round(v)) for v in fin_action.frame_range)
log("source", src.name, "frames", s0, s1, "| mocap grip source", fin.name, "frames", g0, g1, "bones", len(fin.data.bones))

names = [b.name for b in ref.data.bones]
assert set(names) == {b.name for b in src.data.bones}, "bone names differ"
for n in names:
    rp = ref.data.bones[n].parent; op = src.data.bones[n].parent
    assert (rp.name if rp else None) == (op.name if op else None), f"parent differs {n}"
finger_bones = [n for n in names if n.startswith(FINGER_PREFIXES) and n in fin.data.bones]
assert len(finger_bones) == 38, finger_bones

# Static pen grip: the MoCap finger joint rotations expressed in each parent bone's frame, re-applied to
# the reference rig in its own bone frames (bone axes differ between rigs, so raw local copies are wrong).
def rest_rel_q(arm, n):
    b = arm.data.bones[n]; return ((b.parent.matrix_local.inverted() @ b.matrix_local) if b.parent else b.matrix_local).to_quaternion()
scene.frame_set(g0 + GRIP_FRAME_OFFSET)
grip_local_q = {}
for n in finger_bones:
    rr_s = rest_rel_q(fin, n); rr_t = rest_rel_q(ref, n)
    joint = rr_s @ fin.pose.bones[n].matrix_basis.to_quaternion() @ rr_s.inverted()
    basis_t = rr_t.inverted() @ joint @ rr_t
    grip_local_q[n] = rr_t @ basis_t          # parent-relative rotation on the reference rig
log("static pen grip taken from mocap frame", g0 + GRIP_FRAME_OFFSET, "for", len(finger_bones), "finger bones")

# ---- sample local (parent-relative) transforms per frame
N = s1 - s0 + 1
samples = {n: [None] * N for n in names}           # (t, q, s) in the FBX-local space
for k in range(N):
    scene.frame_set(s0 + k)
    src_local = {n: pose_local(src.pose.bones[n]) for n in names}
    for n in names:
        t, q, s = src_local[n].decompose()
        if n in finger_bones:
            q = grip_local_q[n].copy()
        samples[n][k] = (t, q, s)
log("sampled", N, "frames")

# ---- seamless loop: ease the last LOOP_K frames into the first pose
if LOOP_K > 0:
    for n in names:
        t1, q1, sc1 = samples[n][0]
        for k in range(N - LOOP_K, N):
            w = smoothstep((k - (N - 1 - LOOP_K)) / LOOP_K)
            t, q, s = samples[n][k]
            if q.dot(q1) < 0: q1 = -q1
            samples[n][k] = (t.lerp(t1, w), q.slerp(q1, w), s.lerp(sc1, w))
    log("loop blend applied over last", LOOP_K, "frames")

# ---- convert to pose basis on the reference rig and write the action
rest_ref = {n: rest_rel(ref.data.bones[n]) for n in names}
curves = {n: {"location": [[0.0]*N for _ in range(3)], "rotation_quaternion": [[0.0]*N for _ in range(4)], "scale": [[0.0]*N for _ in range(3)]} for n in names}
for n in names:
    inv = rest_ref[n].inverted(); prev = None
    for k in range(N):
        t, q, s = samples[n][k]
        local = Matrix.Translation(t) @ q.to_matrix().to_4x4() @ Matrix.Diagonal((s.x, s.y, s.z, 1.0))
        loc, rot, sca = (inv @ local).decompose()
        if prev is not None and prev.dot(rot) < 0: rot = -rot
        prev = rot
        c = curves[n]
        for i in range(3): c["location"][i][k] = loc[i]; c["scale"][i][k] = sca[i]
        for i in range(4): c["rotation_quaternion"][i][k] = rot[i]

action = bpy.data.actions.new("ACT_09_NoteTaking")
slot = action.slots.new(id_type='OBJECT', name=ref.name)
layer = action.layers.new("Layer"); strip = layer.strips.new(type='KEYFRAME')
fcurves = strip.channelbag(slot, ensure=True).fcurves
ref.animation_data_create(); ref.animation_data.action = action; ref.animation_data.action_slot = slot
for n in names:
    for path, chans in (("location", 3), ("rotation_quaternion", 4), ("scale", 3)):
        for i in range(chans):
            fc = fcurves.new('pose.bones["%s"].%s' % (n, path), index=i, group_name=n)
            fc.keyframe_points.add(N)
            co = [0.0] * (2 * N); vals = curves[n][path][i]
            for k in range(N): co[2*k] = 1 + k; co[2*k+1] = vals[k]
            fc.keyframe_points.foreach_set("co", co)
            for kp in fc.keyframe_points: kp.interpolation = 'LINEAR'
            fc.update()
log("action written", len(action_fcurves(action)), "fcurves, frames 1..", N)
scene.frame_start, scene.frame_end = 1, N

# ---- park the source rigs in an excluded collection, then export the reference character only
park = bpy.data.collections.new("SOURCE_rigs_DO_NOT_EXPORT"); scene.collection.children.link(park)
for o in src_objs + fin_objs:
    for c in list(o.users_collection): c.objects.unlink(o)
    park.objects.link(o); o.hide_render = True
src.name = "root_NoteTaking_body_source"; fin.name = "root_MoCap_WriteLetter_grip_source"
src_action.name = "SOURCE_body"; fin_action.name = "SOURCE_fingers"
bpy.context.view_layer.layer_collection.children[park.name].exclude = True

bpy.ops.object.select_all(action="DESELECT")
for o in [ref] + ref_meshes: o.hide_set(False); o.select_set(True)
bpy.context.view_layer.objects.active = ref
scene.frame_set(1)
OUT_FBX.parent.mkdir(parents=True, exist_ok=True)
res = bpy.ops.export_scene.fbx(
    filepath=str(OUT_FBX), use_selection=True, object_types={"ARMATURE", "MESH"},
    global_scale=1.0, apply_unit_scale=True, apply_scale_options="FBX_SCALE_NONE", use_space_transform=True,
    axis_forward="-Z", axis_up="Y", use_mesh_modifiers=True, mesh_smooth_type="OFF", add_leaf_bones=False,
    primary_bone_axis="Y", secondary_bone_axis="X", use_armature_deform_only=False, armature_nodetype="NULL",
    bake_anim=True, bake_anim_use_all_bones=True, bake_anim_use_nla_strips=False, bake_anim_use_all_actions=False,
    bake_anim_force_startend_keying=True, bake_anim_step=1.0, bake_anim_simplify_factor=0.0,
    path_mode="AUTO", embed_textures=False)
assert "FINISHED" in res and OUT_FBX.exists(), "export failed %s" % res
log("exported", OUT_FBX, OUT_FBX.stat().st_size, "bytes")
for o in [ref] + ref_meshes: o.select_set(False)

# ---- review renders (workbench): full body + right-hand close-up at mid clip
if RENDER_DIR:
    RENDER_DIR.mkdir(parents=True, exist_ok=True)
    cam_data = bpy.data.cameras.new("ReviewCam"); cam = bpy.data.objects.new("ReviewCam", cam_data)
    scene.collection.objects.link(cam); scene.camera = cam
    scene.render.engine = 'BLENDER_WORKBENCH'; scene.display.shading.light = 'STUDIO'; scene.display.shading.color_type = 'MATERIAL'
    scene.render.resolution_x, scene.render.resolution_y, scene.render.resolution_percentage = 900, 700, 100
    def aim(target, offset, lens):
        cam.location = target + offset
        cam.rotation_euler = (target - cam.location).to_track_quat('-Z', 'Y').to_euler(); cam_data.lens = lens
    def shoot(tag, frame):
        scene.frame_set(frame)
        pts = [o.matrix_world @ Vector(c) for o in ref_meshes for c in o.bound_box]
        lo = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
        hi = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
        center = (lo + hi) / 2; size = max(hi - lo)
        aim(center, Vector((size*1.1, -size*1.6, size*0.5)), 40)
        scene.render.filepath = str(RENDER_DIR / f"{tag}_body_f{frame:03d}.png"); bpy.ops.render.render(write_still=True)
        hand = ref.matrix_world @ ref.pose.bones["middle_01_r"].head
        aim(hand, Vector((-0.25, -0.35, 0.45)), 60)
        scene.render.filepath = str(RENDER_DIR / f"{tag}_hand_f{frame:03d}.png"); bpy.ops.render.render(write_still=True)
    for f in (1, 60, N): shoot(OUT_FBX.stem, f)
    bpy.data.objects.remove(cam); bpy.data.cameras.remove(cam_data)
    log("renders written to", RENDER_DIR)

scene.frame_set(1)
bpy.ops.wm.save_as_mainfile(filepath=str(OUT_BLEND))
log("saved", OUT_BLEND)

# ---- verify by re-importing the export
bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
new, new_objs = import_fbx(OUT_FBX); old, _ = import_fbx(SRC)
log("verify: exported armature node =", new.name, "objects", len(new_objs), "meshes", sum(o.type == "MESH" for o in new_objs))
new.name, old.name = "NEW", "OLD"
n0 = int(new.animation_data.action.frame_range[0])
worst_body = (0, None, None); worst_fing = (0, None, None); first = {}; last = {}
for k in range(N):
    scene.frame_set(n0 + k); ln = {pb.name: pose_local(pb) for pb in new.pose.bones}
    if k == 0: first = {n: m.decompose() for n, m in ln.items()}
    if k == N - 1: last = {n: m.decompose() for n, m in ln.items()}
    if k >= N - LOOP_K: continue
    scene.frame_set(s0 + k); lo = {pb.name: pose_local(pb) for pb in old.pose.bones}
    for n in names:
        ta, ra, sa = ln[n].decompose()
        if n in finger_bones:
            rb = grip_local_q[n]; tb = lo[n].decompose()[0]
        else:
            tb, rb, sb = lo[n].decompose()
        ang = ra.rotation_difference(rb).angle; ang = math.degrees(min(ang, 2*math.pi - ang))
        d = max(ang, (ta - tb).length)
        tgt = worst_fing if n in finger_bones else worst_body
        if d > tgt[0]:
            if n in finger_bones: worst_fing = (d, n, k)
            else: worst_body = (d, n, k)
closure = max((math.degrees(min(first[n][1].rotation_difference(last[n][1]).angle, 2*math.pi - first[n][1].rotation_difference(last[n][1]).angle)), n) for n in names)
log("VERIFY body bones vs original (deg/cm, bone, frame):", worst_body)
log("VERIFY finger bones vs authored grip (deg, bone, frame):", worst_fing)
log("VERIFY loop closure last-vs-first frame max rotation (deg, bone):", closure)
# bend direction of the right-hand finger joints: negative X in the hand frame = folding toward the palm (same sign as ACT_01 typing)
scene.frame_set(n0 + 59)
h = new.matrix_world @ new.pose.bones["hand_r"].matrix
hx = (h.to_3x3() @ Vector((1, 0, 0))).normalized()
rows = []
for n1, n2 in (("hand_r","index_01_r"),("index_01_r","index_02_r"),("index_02_r","index_03_r"),("middle_01_r","middle_02_r"),("ring_01_r","ring_02_r"),("pinky_01_r","pinky_02_r"),("thumb_01_r","thumb_02_r")):
    d1 = (new.matrix_world @ new.pose.bones[n1].tail - new.matrix_world @ new.pose.bones[n1].head).normalized()
    d2 = (new.matrix_world @ new.pose.bones[n2].tail - new.matrix_world @ new.pose.bones[n2].head).normalized()
    rows.append((n2, round(math.degrees(d1.angle(d2)), 1), round((d2 - d1).dot(hx), 2)))
log("VERIFY right-hand bends (joint, deg, palm-dir X<0 = inward):", rows)
log("DONE")
