"""CT_05 trying_to_understand: a thinking pose.

This is the reaction for a listener who is still with the talk but has not got it yet (clarity low, engagement there,
no negative judgement). The shipped clip sits back with the arms folded, which reads as closed rather than as thinking.
Here one hand comes up to the chin about a second into the clip, the chin rests on the loosely closed fingers for
four to five seconds while the other hand supports that elbow, and both go back to the folded arms. The head tips a
little onto the hand and the brows draw together slightly.

The clip's own body, head and leg motion is kept; the arms, hands and fingers are re-solved on top of it, and all of it
is zero on the first and last frame.

blender -b --python ct05_thinking_pose.py -- <F|M> <clip.fbx> <work.blend> [preview <folder>]
"""
import bpy, math, re, sys
from mathutils import Vector, Matrix, Quaternion

args = sys.argv[sys.argv.index("--") + 1:]
tag, src, out_blend = args[:3]
PREVIEW = args[4] if len(args) > 4 and args[3] == "preview" else None
# hand: which hand goes to the chin | knuckle: where the knuckles sit from the tip of the chin (forward, down) in cm
# up / back / in: the way the hand points from wrist to knuckles (head space) | elbow: where the elbow of that arm hangs
# from its shoulder (to its own side, forward, down) | cup: the supporting hand from that elbow (towards the middle, back, down)
TUNE = {"M": dict(hand="l", knuckle=(1.0, 2.4), up=.92, back=.30, inn=.12, elbow=(.20, .75, .62), cup=(4.5, 1.0, 4.8), curl=(55, 70, 45), tip=4.0, roll=3.0),
        "F": dict(hand="r", knuckle=(1.0, 2.2), up=.92, back=.28, inn=.14, elbow=(.18, .75, .64), cup=(4.0, 1.0, 4.4), curl=(52, 66, 42), tip=3.5, roll=3.0)}[tag]
IN, FULL, HOLD, OUT = 0.5, 1.6, 6.2, 7.5      # seconds: starts up, is on the chin, starts down, is back
MORE = {"index": .85, "middle": 1.0, "ring": 1.08, "pinky": 1.15}
FACE = {"browDownLeft": .16, "browDownRight": .14, "eyeSquintLeft": .12, "eyeSquintRight": .12, "mouthPressLeft": .10, "mouthPressRight": .10}
UP, FWD = Vector((0, 0, 1)), Vector((0, -1, 0))

bpy.ops.wm.read_factory_settings(use_empty=True); sc = bpy.context.scene; sc.render.fps = 30; vl = bpy.context.view_layer
bpy.ops.import_scene.fbx(filepath=src, automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
arm = next(o for o in bpy.data.objects if o.type == "ARMATURE"); arm.name = "root"
meshes = [o for o in bpy.data.objects if o.type == "MESH" and o.parent == arm]
act = arm.animation_data.action
f0, f1 = (int(round(v)) for v in act.frame_range); n = f1 - f0; frames = list(range(f0, f1 + 1))
pbs = arm.pose.bones

def fcurves_of(action):
    out = []
    for layer in action.layers:
        for strip in layer.strips:
            for cb in strip.channelbags: out.extend(cb.fcurves)
    return out
def channelbag_of(action, slot):
    for layer in action.layers:
        for strip in layer.strips:
            return strip.channelbag(slot, ensure=True)
def ss(x):
    x = max(0.0, min(1.0, x)); return x * x * (3 - 2 * x)
def on_chin(t): return ss((t - IN) / (FULL - IN)) * (1.0 - ss((t - HOLD) / (OUT - HOLD)))
def rotate_about_head(pb, R3):
    h = pb.matrix.to_translation(); M = pb.matrix.copy()
    pb.matrix = Matrix.Translation(h) @ R3.to_4x4() @ Matrix.Translation(-h) @ M
def set_world_rot(pb, q):
    loc, _, sca = pb.matrix.decompose(); pb.matrix = Matrix.LocRotScale(loc, q, sca)
def head(name): return pbs[name].matrix.to_translation()
def frame3(d, nrm):
    d = d.normalized(); nrm = (nrm - d * nrm.dot(d)).normalized(); return Matrix((d, nrm, d.cross(nrm))).transposed()
def two_bone_ik(root, mid, end, target, pole_dir):
    up, fo = pbs[root], pbs[mid]
    S = head(root); E = head(mid); H = head(end)
    a = (E - S).length; b = (H - E).length
    d = target - S; reach = max(abs(a - b) + 0.5, min(d.length, (a + b) * 0.999)); axis = d.normalized()
    pole = pole_dir - axis * pole_dir.dot(axis)
    if pole.length < 1e-4: pole = (E - S) - axis * (E - S).dot(axis)
    pole.normalize()
    along = (a * a - b * b + reach * reach) / (2 * reach)
    E2 = S + axis * along + pole * math.sqrt(max(0.0, a * a - along * along))
    rotate_about_head(up, (E - S).rotation_difference(E2 - S).to_matrix()); vl.update()
    E = head(mid); H = head(end)
    rotate_about_head(fo, (H - E).rotation_difference(S + axis * reach - E).to_matrix()); vl.update()
def bend_dir(root, mid, end):
    S = head(root); E = head(mid); H = head(end)
    ax = (H - S).normalized(); v = (E - S) - ax * (E - S).dot(ax)
    return v.normalized() if v.length > 1e-4 else Vector((0, 0, -1))
def twist_angle(q, axis): return 2.0 * math.atan2(Vector((q.x, q.y, q.z)).dot(axis), q.w)
def wrap(a):
    while a > math.pi: a -= 2 * math.pi
    while a < -math.pi: a += 2 * math.pi
    return a

T = TUNE["hand"]; S_ = "r" if T == "l" else "l"            # thinking hand, supporting hand
side = {"l": 1.0, "r": -1.0}                               # the listener's left is +x
# ---- the face: where the chin is, in the head's own space (found on the mesh, with the meshes shown once)
sc.frame_set(f0); vl.update()
assert head("upperarm_l").x > head("upperarm_r").x
dg = bpy.context.evaluated_depsgraph_get(); dg.update()
Hm = pbs["head"].matrix.copy(); R = Hm.to_3x3()
axes = [Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1))]
fi = max(range(3), key=lambda i: abs((R @ axes[i]).y)); face_l = axes[fi] * (1 if (R @ axes[fi]).y < 0 else -1)      # out of the face
ui = max((i for i in range(3) if i != fi), key=lambda i: abs((R @ axes[i]).z)); up_l = axes[ui] * (1 if (R @ axes[ui]).z > 0 else -1)
left_l = up_l.cross(face_l) * -1.0
if (R @ left_l).x < 0: left_l = -left_l
mw = arm.matrix_world; inv = mw.inverted()
def cast_face(drop):
    """Hit on the character looking straight at the face, 'drop' cm below the head bone (None once past the chin)."""
    o = Hm.to_translation() + (R @ face_l) * 40.0 - (R @ up_l) * drop
    hit, loc, nor, idx, obj, _ = sc.ray_cast(dg, mw @ o, (mw.to_3x3() @ -(R @ face_l)).normalized())
    return inv @ loc if hit else None
# Going down the face from the mouth, the surface suddenly falls back where the chin ends and the throat begins.
chin = None; drop = 1.5; previous = None; profile = []
while drop < 13.0:
    hit = cast_face(drop)
    depth = (hit - Hm.to_translation()).dot(R @ face_l) if hit is not None else -99.0
    profile.append((drop, round(depth, 1)))
    if previous is not None and depth < previous[1] - 1.5:
        chin = (previous[0], previous[2]); break
    if hit is not None: previous = (hit, depth, drop)
    drop += 0.25
assert chin is not None, ("no chin found on the face profile", profile)
chin_local = Hm.inverted() @ chin[0]
for o in meshes: o.hide_viewport = True

fc = {}
for c in fcurves_of(act):
    if c.data_path.startswith("pose.bones"):
        fc[(c.data_path.split('"')[1], c.data_path.rsplit(".", 1)[1], c.array_index)] = c
cal = {}; rest = arm.data.bones
for s in ("l", "r"):
    lo = rest[f"lowerarm_{s}"]; hb = rest[f"hand_{s}"]
    cal[f"hand_axis_{s}"] = (hb.matrix_local.to_3x3().inverted() @ (hb.head_local - lo.head_local)).normalized()
    tw = sorted([bn for bn in rest if bn.name.startswith("lowerarm_twist") and bn.name.endswith("_" + s)], key=lambda bn: (bn.head_local - hb.head_local).length)
    cal[f"twist_{s}"] = [(bn.name, (bn.matrix_local.to_3x3().inverted() @ (hb.head_local - lo.head_local)).normalized(), frac) for bn, frac in zip(tw, (0.7, 0.35))]
    # Finger direction and palm side in the hand's own space. The clip's hands grip the folded arms, so the way the
    # fingers are bent on the first frame says which side the palm is on (bone heads only: the imported tails lie).
    H = head(f"hand_{s}"); a = head(f"middle_01_{s}") - H
    nrm = (head(f"index_01_{s}") - H).cross(head(f"pinky_01_{s}") - H)
    bent = sum(((head(f"{nm}_03_{s}") - head(f"{nm}_01_{s}")) for nm in ("index", "middle", "ring", "pinky")), Vector()); bent -= a.normalized() * bent.dot(a.normalized())
    if nrm.dot(bent) < 0: nrm = -nrm
    Rh = pbs[f"hand_{s}"].matrix.to_3x3().inverted()
    cal[f"fd_{s}"] = Rh @ a.normalized(); cal[f"pn_{s}"] = Rh @ (nrm - a.normalized() * nrm.dot(a.normalized())).normalized(); cal[f"kd_{s}"] = a.length
    cal[f"bent_{s}"] = bent.length / 4
twist_names = [t[0] for s in ("l", "r") for t in cal[f"twist_{s}"]]
fingers = {s: sorted(b.name for b in pbs if re.fullmatch(rf"(index|middle|ring|pinky)_0[123]_{s}", b.name)) for s in ("l", "r")}
thumbs = {s: sorted(b.name for b in pbs if re.fullmatch(rf"thumb_0[123]_{s}", b.name)) for s in ("l", "r")}
bones = [b for b in ["neck_01", "head"] + [f"{nm}_{s}" for s in ("l", "r") for nm in ("upperarm", "lowerarm", "hand")] + twist_names
         + fingers["l"] + fingers["r"] + thumbs["l"] + thumbs["r"] if (b, "rotation_quaternion", 0) in fc]
finger_q = {}                # closed fingers from the open hand: loosely for the thinking hand, cupping for the other
flipped = []
for s, curl in ((T, TUNE["curl"]), (S_, (38, 48, 30))):
    palm = (rest[f"hand_{s}"].matrix_local.to_3x3() @ cal[f"pn_{s}"]).normalized()
    across = rest[f"index_01_{s}"].head_local - rest[f"pinky_01_{s}"].head_local
    palm_w = (pbs[f"hand_{s}"].matrix.to_3x3() @ cal[f"pn_{s}"]).normalized()
    for nm in ("index", "middle", "ring", "pinky"):
        axes_ = {}
        for seg in (1, 2, 3):
            name = f"{nm}_0{seg}_{s}"; b = rest[name]
            nxt = f"{nm}_0{min(3, seg + 1)}_{s}"; prv = f"{nm}_0{seg - 1}_{s}"
            d = ((rest[nxt].head_local - b.head_local) if nxt != name else (b.head_local - rest[prv].head_local)).normalized()
            axis = (across - d * across.dot(d)).normalized()
            if (Quaternion(axis, math.radians(20)) @ d).dot(palm) < 0: axis = -axis
            axes_[seg] = b.matrix_local.to_3x3().inverted() @ axis
        # check on the posed hand that the axis really closes the finger towards the palm, joint by joint
        for seg in (1, 2):
            name = f"{nm}_0{seg}_{s}"; probe = f"{nm}_0{seg + 1}_{s}"; keep = pbs[name].rotation_quaternion.copy()
            pbs[name].rotation_quaternion = Quaternion(); vl.update(); p0 = head(probe).copy()
            pbs[name].rotation_quaternion = Quaternion(axes_[seg], math.radians(30)); vl.update(); p1 = head(probe).copy()
            pbs[name].rotation_quaternion = keep; vl.update()
            if (p1 - p0).dot(palm_w) < 0:
                axes_[seg] = -axes_[seg]; flipped.append(name)
                if seg == 2: axes_[3] = -axes_[3]
        for seg in (1, 2, 3):
            finger_q[f"{nm}_0{seg}_{s}"] = Quaternion(axes_[seg], math.radians(curl[seg - 1] * MORE[nm]))
sc.frame_set(f0); vl.update()

def pose_frame(f, p):
    """Arms for frame f with the hand 'p' of the way to the chin."""
    ref = {}
    for s in ("l", "r"):
        ref[f"hand_{s}"] = pbs[f"hand_{s}"].matrix.copy(); ref[f"bend_{s}"] = bend_dir(f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}")
        ref[f"hq_{s}"] = pbs[f"hand_{s}"].matrix_basis.to_quaternion()
    ref_fingers = {name: pbs[name].rotation_quaternion.copy() for s in ("l", "r") for name in fingers[s] + thumbs[s]}
    # the head tips a little onto the hand
    Rh = pbs["head"].matrix.to_3x3(); left_w = (Rh @ left_l).normalized(); face_w = (Rh @ face_l).normalized()
    rotate_about_head(pbs["head"], Matrix.Rotation(math.radians(TUNE["tip"] * p), 3, left_w) @ Matrix.Rotation(math.radians(-TUNE["roll"] * p * side[T]), 3, face_w)); vl.update()
    M = pbs["head"].matrix; Rh = M.to_3x3(); up_w, face_w, left_w = [(Rh @ v).normalized() for v in (up_l, face_l, left_l)]
    inward = -left_w * side[T]
    # thinking hand: knuckles just under and in front of the chin, hand pointing up from the wrist, palm to the throat
    points = (up_w * TUNE["up"] - face_w * TUNE["back"] + inward * TUNE["inn"]).normalized()
    knuckle = M @ chin_local + face_w * TUNE["knuckle"][0] - up_w * TUNE["knuckle"][1]
    wrist = knuckle - points * cal[f"kd_{T}"]
    goal_q = (frame3(points, -face_w) @ frame3(cal[f"fd_{T}"], cal[f"pn_{T}"]).transposed()).to_quaternion()
    base = ref[f"hand_{T}"]
    target = base.to_translation().lerp(wrist, p) + FWD * (6.0 * math.sin(math.pi * p))          # out in front of the chest on the way
    hang = (Vector((side[T] * TUNE["elbow"][0], -TUNE["elbow"][1], -TUNE["elbow"][2]))).normalized()
    two_bone_ik(f"upperarm_{T}", f"lowerarm_{T}", f"hand_{T}", target, ref[f"bend_{T}"].lerp(hang, p))
    set_world_rot(pbs[f"hand_{T}"], base.to_quaternion().slerp(goal_q, p)); vl.update()
    for name in fingers[T]: pbs[name].rotation_quaternion = ref_fingers[name].slerp(finger_q[name], p)
    for name in thumbs[T]: pbs[name].rotation_quaternion = ref_fingers[name].slerp(Quaternion().slerp(ref_fingers[name], .5), p)
    vl.update()
    # supporting hand: under that elbow, palm up
    elbow = head(f"lowerarm_{T}")
    cup = elbow + Vector((-side[T] * TUNE["cup"][0], TUNE["cup"][1], -TUNE["cup"][2]))
    cup_q = (frame3(Vector((side[T], -.25, .05)), UP) @ frame3(cal[f"fd_{S_}"], cal[f"pn_{S_}"]).transposed()).to_quaternion()
    base = ref[f"hand_{S_}"]
    two_bone_ik(f"upperarm_{S_}", f"lowerarm_{S_}", f"hand_{S_}", base.to_translation().lerp(cup - Vector((side[T], -.25, .05)).normalized() * cal[f"kd_{S_}"] * .6, p), ref[f"bend_{S_}"])
    set_world_rot(pbs[f"hand_{S_}"], base.to_quaternion().slerp(cup_q, p)); vl.update()
    for name in fingers[S_]: pbs[name].rotation_quaternion = ref_fingers[name].slerp(finger_q[name], p)
    for s in ("l", "r"):
        d_tw = wrap(twist_angle(pbs[f"hand_{s}"].matrix_basis.to_quaternion(), cal[f"hand_axis_{s}"]) - twist_angle(ref[f"hq_{s}"], cal[f"hand_axis_{s}"]))
        for name, axis, frac in cal[f"twist_{s}"]:
            tb = pbs[name]; tb.rotation_quaternion = tb.rotation_quaternion @ Quaternion(axis, frac * d_tw)
    vl.update()
    return (head(f"middle_01_{T}") - M @ chin_local).length

todo = [f0 + int(FULL * 30) + 20] if PREVIEW else frames
newq = {b: {} for b in bones}; gap = {}
for f in todo:
    sc.frame_set(f); vl.update()
    p = 1.0 if PREVIEW else on_chin((f - f0) / 30.0)
    if p > 0.0005: gap[f] = pose_frame(f, p)
    for bn in bones: newq[bn][f] = pbs[bn].matrix_basis.to_quaternion()
for bn in bones:
    curves = [fc[(bn, "rotation_quaternion", ch)] for ch in range(4)]; prev = None
    for f in todo:
        q = newq[bn][f]
        if prev is None: prev = Quaternion([c.evaluate(f - 1) for c in curves])
        if prev.dot(q) < 0: q = -q
        prev = q
        for ch in range(4): curves[ch].keyframe_points.insert(f, q[ch], options={'FAST'}).interpolation = 'LINEAR'
    for c in curves: c.update()
for o in meshes: o.hide_viewport = False
if PREVIEW:
    f = todo[0]; sc.frame_set(f)
    cam_data = bpy.data.cameras.new("C"); cam = bpy.data.objects.new("C", cam_data); sc.collection.objects.link(cam); sc.camera = cam
    sc.render.engine = 'BLENDER_WORKBENCH'; sc.display.shading.light = 'STUDIO'; sc.display.shading.color_type = 'SINGLE'
    sc.display.shading.single_color = (.78, .74, .7); sc.display.shading.show_cavity = True
    sc.render.resolution_x, sc.render.resolution_y = 560, 600
    hp = arm.matrix_world @ pbs["head"].head
    for view, off, lens, tz in (("front", (0, -2.6, .15), 60, .86), ("left", (2.0, -1.6, .3), 60, .86), ("right", (-2.0, -1.6, .3), 60, .86),
                                ("face", (.25, -1.0, -.05), 85, None), ("face_side", (1.0, -.35, .0), 85, None), ("top", (0, -1.1, 1.5), 60, .86),
                                ("cup", (0, -1.0, .25), 85, "elbow"), ("cup_low", (.3 * side[T], -.9, -.35), 85, "elbow")):
        ep = arm.matrix_world @ pbs[f"lowerarm_{T}"].head
        target = ep if tz == "elbow" else Vector((0, 0, tz)) if tz else hp + Vector((0, 0, -.06)); cam.location = target + Vector(off); cam_data.lens = lens
        cam.rotation_euler = (target - cam.location).to_track_quat('-Z', 'Y').to_euler()
        sc.render.filepath = rf"{PREVIEW}\TH_{tag}_{view}.png"; bpy.ops.render.render(write_still=True)
    print("[THINKPOSE]", tag, "preview", {"chin_found_cm_below_head_bone": round(chin[1], 1), "knuckle_to_chin_cm": round(gap[f], 1),
          "wrist": [round(v, 1) for v in head(f"hand_{T}")], "elbow": [round(v, 1) for v in head(f"lowerarm_{T}")],
          "support_hand": [round(v, 1) for v in head(f"hand_{S_}")], "fingers_bent_cm": [round(cal["bent_l"], 1), round(cal["bent_r"], 1)], "finger_axes_flipped": flipped}, flush=True)
    sys.exit(0)

# the face while thinking, on every face mesh
for o in meshes:
    key = o.data.shape_keys
    if not key or not key.animation_data or not key.animation_data.action: continue
    cb = channelbag_of(key.animation_data.action, key.animation_data.action_slot)
    existing = {c.data_path.split('"')[1]: c for c in cb.fcurves if c.data_path.startswith("key_blocks")}
    for name, amount in FACE.items():
        if name not in key.key_blocks: continue
        c = existing.get(name)
        old = [c.evaluate(f) for f in frames] if c else [0.0] * (n + 1)
        if c is None: c = cb.fcurves.new(f'key_blocks["{name}"].value', index=0, group_name="Face")
        pts = c.keyframe_points
        while len(pts): pts.remove(pts[0], fast=True)
        pts.add(n + 1)
        for k, v in enumerate(old):
            pts[k].co = (f0 + k, max(0.0, min(1.0, v + amount * on_chin(k / 30.0)))); pts[k].interpolation = 'LINEAR'
        c.update()
held = [f for f in gap if on_chin((f - f0) / 30.0) > .98]
print("[THINKPOSE]", tag, {"clip_s": round(n / 30, 1), "hand": T, "seconds_on_chin": round(len(held) / 30, 1),
      "knuckle_to_chin_cm_while_held": [round(min(gap[f] for f in held), 1), round(max(gap[f] for f in held), 1)]}, flush=True)
actions = [act] + [o.data.shape_keys.animation_data.action for o in meshes if o.data.shape_keys
                   and o.data.shape_keys.animation_data and o.data.shape_keys.animation_data.action]
for action in actions:                          # the FBX round trip moves a take one frame later; keep the shipped timing
    for c in fcurves_of(action):
        for kp in c.keyframe_points: kp.co[0] -= 1
        c.update()
sc.frame_start, sc.frame_end = f0 - 1, f1 - 1; sc.frame_set(f0 - 1)
bpy.ops.wm.save_as_mainfile(filepath=out_blend)
print("[THINKPOSE] saved", out_blend, flush=True)
