"""AL_01 active_following (female): natural hands.

The shipped clip holds both hands stiff between the thighs, fingers straight and crossing at the tips, and they stay
that way for the whole clip. Here each hand rests on its own thigh, palm down, fingers closed loosely from an open
hand, and they are alive: the right hand lifts a little, slides forward and resettles once, the left taps two fingers
once, and the fingers breathe. Every added movement is zero on the first and last frame, so the clip still loops.

Body, head, legs and face are the shipped clip; only the arms, hands and fingers are re-posed. The hands ride on the
thighs, so they stay planted when the legs or the torso shift.

blender -b --python al01_active_following_hands.py -- <shipped.fbx> <work.blend> [preview <folder>]
"""
import bpy, math, re, sys
from mathutils import Vector, Matrix, Quaternion

args = sys.argv[sys.argv.index("--") + 1:]
src, out_blend = args[:2]
PREVIEW = args[3] if len(args) > 3 and args[2] == "preview" else None
# Armature space, cm (x: her left is +, y: front is -, z: up), at the first frame.
# W wrist, E where the elbow points, F the way the fingers point, N the way the palm faces
# curl: degrees each index joint closes from the open hand | thumb: share of the clip's own thumb pose kept
# together: how far the fanned-out fingers of the open hand are brought together (1 = parallel)
ARMS = {"l": dict(W=(8.3, -22.0, 56.2), E=(21, -3, 67), F=(-.05, -1, -.10), N=(0, 0, -1), curl=(7, 9, 6), thumb=.9, together=1.0),
        "r": dict(W=(-7.6, -24.0, 56.1), E=(-20, -3, 67), F=(.07, -1, -.11), N=(0, 0, -1), curl=(6, 8, 5), thumb=.9, together=.9)}
MORE = {"index": 1.0, "middle": 1.08, "ring": 1.2, "pinky": 1.35}
UP = Vector((0, 0, 1))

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
def ss(x):
    x = max(0.0, min(1.0, x)); return x * x * (3 - 2 * x)
def bump(u, a, b):                                   # 0 at a and b, 1 in the middle, smooth
    if u <= a or u >= b: return 0.0
    return math.sin(math.pi * (u - a) / (b - a)) ** 2
def rotate_about_head(pb, R3):
    h = pb.matrix.to_translation(); M = pb.matrix.copy()
    pb.matrix = Matrix.Translation(h) @ R3.to_4x4() @ Matrix.Translation(-h) @ M
def set_world_rot(pb, q):
    loc, _, sca = pb.matrix.decompose(); pb.matrix = Matrix.LocRotScale(loc, q, sca)
def head(name): return pbs[name].matrix.to_translation()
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
def twist_angle(q, axis): return 2.0 * math.atan2(Vector((q.x, q.y, q.z)).dot(axis), q.w)
def wrap(a):
    while a > math.pi: a -= 2 * math.pi
    while a < -math.pi: a += 2 * math.pi
    return a

for o in meshes: o.hide_viewport = True
fc = {}
for c in fcurves_of(act):
    if c.data_path.startswith("pose.bones"):
        fc[(c.data_path.split('"')[1], c.data_path.rsplit(".", 1)[1], c.array_index)] = c
cal = {}
for s in ("l", "r"):
    lo = arm.data.bones[f"lowerarm_{s}"]; hb = arm.data.bones[f"hand_{s}"]
    cal[f"hand_axis_{s}"] = (hb.matrix_local.to_3x3().inverted() @ (hb.head_local - lo.head_local)).normalized()
    tw = sorted([bn for bn in arm.data.bones if bn.name.startswith("lowerarm_twist") and bn.name.endswith("_" + s)], key=lambda bn: (bn.head_local - hb.head_local).length)
    cal[f"twist_{s}"] = [(bn.name, (bn.matrix_local.to_3x3().inverted() @ (hb.head_local - lo.head_local)).normalized(), frac) for bn, frac in zip(tw, (0.7, 0.35))]
twist_names = [t[0] for s in ("l", "r") for t in cal[f"twist_{s}"]]
fingers = {s: sorted(b.name for b in pbs if re.fullmatch(rf"(index|middle|ring|pinky)_0[123]_{s}", b.name)) for s in ("l", "r")}
thumbs = {s: sorted(b.name for b in pbs if re.fullmatch(rf"thumb_0[123]_{s}", b.name)) for s in ("l", "r")}
bones = [b for b in [f"{nm}_{s}" for s in ("l", "r") for nm in ("upperarm", "lowerarm", "hand")] + twist_names
         + fingers["l"] + fingers["r"] + thumbs["l"] + thumbs["r"] if (b, "rotation_quaternion", 0) in fc]

# ---- first frame: where the palm is on this rig, the wrist rotation of the resting pose, the knuckle axes
sc.frame_set(f0); vl.update()
assert head("upperarm_l").x > head("upperarm_r").x, "ARMS is written for a rig whose left is +x"
T0inv = {s: pbs[f"thigh_{s}"].matrix.inverted() for s in ("l", "r")}
knee_dir = {s: (head(f"calf_{s}") - head(f"thigh_{s}")).normalized() for s in ("l", "r")}
palm_local, hand_goal, finger_axis = {}, {}, {}
for s in ("l", "r"):
    H = head(f"hand_{s}"); Fc = (head(f"middle_01_{s}") - H).normalized()
    Nc = (head(f"middle_01_{s}") - H).cross(head(f"thumb_01_{s}") - H)       # palm side: the thumb sits on the inner edge
    if s == "r": Nc = -Nc
    Nc = (Nc - Fc * Nc.dot(Fc)).normalized()
    palm_local[s] = pbs[f"hand_{s}"].matrix.to_3x3().inverted() @ Nc
    Ft = Vector(ARMS[s]["F"]).normalized(); Nt = Vector(ARMS[s]["N"]); Nt = (Nt - Ft * Nt.dot(Ft)).normalized()
    cur = Matrix((Fc, Nc, Fc.cross(Nc))).transposed(); new = Matrix((Ft, Nt, Ft.cross(Nt))).transposed()
    hand_goal[s] = (new @ cur.transposed()).to_quaternion() @ pbs[f"hand_{s}"].matrix.to_quaternion()
    rest = arm.data.bones
    palm = (rest[f"hand_{s}"].matrix_local.to_3x3() @ palm_local[s]).normalized()
    across = rest[f"index_01_{s}"].head_local - rest[f"pinky_01_{s}"].head_local
    for name in fingers[s]:
        b = rest[name]; nxt = name[:-4] + "0%d_" % min(3, int(name[-3]) + 1) + s; prv = name[:-4] + "0%d_" % (int(name[-3]) - 1) + s
        d = ((rest[nxt].head_local - b.head_local) if nxt != name else (b.head_local - rest[prv].head_local)).normalized()
        axis = (across - d * across.dot(d)).normalized()
        if (Quaternion(axis, math.radians(20)) @ d).dot(palm) < 0: axis = -axis
        finger_axis[name] = b.matrix_local.to_3x3().inverted() @ axis

# ---- the life in the hands; all of it is zero at both ends of the clip
def u_of(f): return (f - f0) / n
def lift(s, u): return 1.6 * bump(u, .30, .47) if s == "r" else 0.0                                   # cm up
def slide(s, u): return 1.4 * ss((u - .31) / .10) * (1.0 - ss((u - .60) / .30)) if s == "r" else 0.0   # cm towards the knee, then back
def turn(s, u): return 5.0 * bump(u, .30, .50) if s == "r" else 2.0 * bump(u, .62, .82)                # degrees the wrist rolls
def open_(s, u): return 6.0 * bump(u, .29, .45) if s == "r" else 0.0                                  # fingers straighten while lifting
def tap(name, s, u):
    if s != "l" or name.split("_")[0] not in ("index", "middle") or name[-4:-2] != "01": return 0.0
    late = 0.012 if name.startswith("middle") else 0.0
    return 9.0 * (bump(u - late, .655, .705) + 0.8 * bump(u - late, .715, .765))                      # two light taps
def breathe(s, u): return 1.5 * math.sin(2 * math.pi * (2 * u + (0.0 if s == "l" else 0.3))) * math.sin(math.pi * u) ** 2

def layout():
    return {"wrist_l": [round(v, 1) for v in head("hand_l")], "wrist_r": [round(v, 1) for v in head("hand_r")],
            "elbow_l": [round(v, 1) for v in head("lowerarm_l")], "elbow_r": [round(v, 1) for v in head("lowerarm_r")],
            "tip_l": [round(v, 1) for v in head("middle_03_l")], "tip_r": [round(v, 1) for v in head("middle_03_r")]}
before = layout()

# ---- the lap as it really is: the height of the thighs (and whatever cloth lies on them) under the hands
def sample_lap():
    """Top surface of the lap on a half-centimetre grid, with the arms lifted out of the way."""
    for o in meshes: o.hide_viewport = False
    for s, side in (("l", 1.0), ("r", -1.0)):
        want = Vector((side * 0.7, 0.2, 0.7)).normalized()
        rotate_about_head(pbs[f"upperarm_{s}"], (head(f"lowerarm_{s}") - head(f"upperarm_{s}")).rotation_difference(want).to_matrix()); vl.update()
        rotate_about_head(pbs[f"lowerarm_{s}"], (head(f"hand_{s}") - head(f"lowerarm_{s}")).rotation_difference(want).to_matrix()); vl.update()
    dg = bpy.context.evaluated_depsgraph_get(); dg.update()
    mw = arm.matrix_world; inv = mw.inverted(); down = (mw.to_3x3() @ Vector((0, 0, -1))).normalized(); grid = {}
    for ix in range(-36, 37):
        for iy in range(-92, -24):
            hit, loc, nor, idx, obj, _ = sc.ray_cast(dg, mw @ Vector((ix * .5, iy * .5, 68.0)), down)
            if hit: grid[(ix, iy)] = (inv @ loc).z
    for o in meshes: o.hide_viewport = True
    sc.frame_set(f0); vl.update()
    return grid
LAP = sample_lap()
def clear(p, radius):
    """Height above the lap, taking the highest point within half a centimetre so a finger never ends up in a fold."""
    ix, iy = int(round(p.x * 2)), int(round(p.y * 2))
    near = [LAP[k] for k in ((ix + a, iy + b) for a in (-1, 0, 1) for b in (-1, 0, 1)) if k in LAP]
    return 99.0 if not near else p.z - max(near) - radius
FOUR = ("index", "middle", "ring", "pinky")
def clearances(s):
    """How far the knuckles, the rest of each finger and the wrist are above the lap (their own thickness taken off)."""
    out = {"wrist": clear(head(f"hand_{s}"), 1.4), "thumb": clear(head(f"thumb_03_{s}"), .8)}
    for nm in FOUR:
        p1, p2, p3 = (head(f"{nm}_0{k}_{s}") for k in (1, 2, 3)); tip = p3 + (p3 - p2).normalized() * (p3 - p2).length * .85
        thin = .85 if nm == "pinky" else 1.0
        out[nm] = (clear(p1, .95 * thin), min(clear(p2, .8 * thin), clear(p3, .7 * thin), clear(tip, .6 * thin)))
    return out
# what the fit below decides: where across the thigh the hand sits, a roll and a pitch of the palm so the heel and both
# edges of the hand lie on the thigh, the wrist height, and how far each finger closes so it lies on the cloth, not in it
FIT = {s: {"dx": 0.0, "dz": 0.0, "roll": 0.0, "pitch": 0.0, "finger": {nm: 0.0 for nm in FOUR}} for s in ("l", "r")}

def pose_hand(s, u, thumb_q, ref_hq=None):
    ride = pbs[f"thigh_{s}"].matrix @ T0inv[s]; ride_q = ride.to_quaternion()
    along = (ride.to_3x3() @ knee_dir[s]).normalized()
    wrist = ride @ (Vector(ARMS[s]["W"]) + Vector((FIT[s]["dx"], 0, FIT[s]["dz"]))) + UP * lift(s, u) + along * slide(s, u)
    two_bone_ik(f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}", wrist, Vector(ARMS[s]["E"]) - head(f"upperarm_{s}"))
    points = (ride.to_3x3() @ Vector(ARMS[s]["F"])).normalized()
    across = points.cross(UP).normalized()
    roll = (Quaternion(along, math.radians(turn(s, u) * (1 if s == "l" else -1))) @ Quaternion(points, math.radians(FIT[s]["roll"]))
            @ Quaternion(across, math.radians(FIT[s]["pitch"])))
    set_world_rot(pbs[f"hand_{s}"], roll @ ride_q @ hand_goal[s]); vl.update()
    if ref_hq is not None:
        d_tw = wrap(twist_angle(pbs[f"hand_{s}"].matrix_basis.to_quaternion(), cal[f"hand_axis_{s}"]) - twist_angle(ref_hq, cal[f"hand_axis_{s}"]))
        for name, axis, frac in cal[f"twist_{s}"]:
            tb = pbs[name]; tb.rotation_quaternion = tb.rotation_quaternion @ Quaternion(axis, frac * d_tw)
    for name in fingers[s]:
        nm = name.split("_")[0]
        deg = ARMS[s]["curl"][int(name[-3]) - 1] * MORE[nm] - open_(s, u) + breathe(s, u) - tap(name, s, u)
        if name[-4:-2] == "01": deg += FIT[s]["finger"][nm]
        pbs[name].rotation_quaternion = Quaternion(finger_axis[name], math.radians(deg))
    for name in thumbs[s]: pbs[name].rotation_quaternion = Quaternion().slerp(thumb_q[name], ARMS[s]["thumb"])
    # The open hand of the rig has its fingers fanned out; a resting hand keeps them nearly together. Turn each
    # finger towards the middle finger inside the palm plane, most of the way.
    vl.update()
    palm = (pbs[f"hand_{s}"].matrix.to_3x3() @ palm_local[s]).normalized()
    def along_finger(nm):
        d = head(f"{nm}_02_{s}") - head(f"{nm}_01_{s}"); return (d - palm * d.dot(palm)).normalized()
    mid = along_finger("middle")
    for nm in ("index", "ring", "pinky"):
        d = along_finger(nm); ang = math.atan2(palm.dot(d.cross(mid)), d.dot(mid))
        rotate_about_head(pbs[f"{nm}_01_{s}"], Matrix.Rotation(ang * ARMS[s]["together"], 3, palm))
    vl.update()

# ---- fit the resting hands to the lap on the first frame
thumb0 = {name: pbs[name].rotation_quaternion.copy() for s in ("l", "r") for name in thumbs[s]}
fit_log = {}
for s in ("l", "r"):
    def scan(key, values, cost):
        best = None
        for v in values:
            FIT[s][key] = float(v); pose_hand(s, 0.0, thumb0); k = cost(clearances(s))
            if best is None or k < best[0]: best = (k, float(v))
        FIT[s][key] = best[1]
    edges = lambda c: abs(c["index"][0] - c["pinky"][0])
    scan("dx", [x * .5 for x in range(-6, 7)], edges)                 # on the crest of the thigh, not on its slope
    scan("roll", range(-12, 13, 2), edges)                            # both edges of the hand at the same height
    scan("pitch", range(-16, 17, 2), lambda c: abs(c["wrist"] - c["middle"][0]))   # heel and knuckles both down
    for _ in range(3):                                  # lowest knuckle (or the heel of the hand) just touching
        pose_hand(s, 0.0, thumb0); c = clearances(s)
        FIT[s]["dz"] -= min(min(c[nm][0] for nm in FOUR), c["wrist"]) - 0.1
    lo = {nm: -30.0 for nm in FOUR}; hi = {nm: 22.0 for nm in FOUR}
    for _ in range(8):                                  # each finger closed as far as it can without entering the cloth
        for nm in FOUR: FIT[s]["finger"][nm] = (lo[nm] + hi[nm]) / 2
        pose_hand(s, 0.0, thumb0); c = clearances(s)
        for nm in FOUR:
            if c[nm][1] >= 0.05: lo[nm] = FIT[s]["finger"][nm]
            else: hi[nm] = FIT[s]["finger"][nm]
    for nm in FOUR: FIT[s]["finger"][nm] = lo[nm]
    pose_hand(s, 0.0, thumb0); c = clearances(s)
    fit_log[s] = {"dx": FIT[s]["dx"], "roll": FIT[s]["roll"], "pitch": FIT[s]["pitch"], "dz": round(FIT[s]["dz"], 1), "finger_deg": {nm: round(v) for nm, v in FIT[s]["finger"].items()},
                  "clear_cm": {k: (round(v, 1) if not isinstance(v, tuple) else (round(v[0], 1), round(v[1], 1))) for k, v in c.items()}}
sc.frame_set(f0); vl.update()

todo = frames[:1] if PREVIEW else frames
newq = {b: {} for b in bones}; lowest = {"l": 99.0, "r": 99.0}
for f in todo:
    sc.frame_set(f); vl.update(); u = u_of(f)
    ref_hq = {s: pbs[f"hand_{s}"].matrix_basis.to_quaternion() for s in ("l", "r")}
    thumb_q = {name: pbs[name].rotation_quaternion.copy() for s in ("l", "r") for name in thumbs[s]}
    for s in ("l", "r"):
        pose_hand(s, u, thumb_q, ref_hq[s])
        c = clearances(s); lowest[s] = min(lowest[s], min(min(c[nm]) for nm in FOUR))
    for bn in bones: newq[bn][f] = pbs[bn].matrix_basis.to_quaternion()
    if f == f0: after = layout()
for bn in bones:
    curves = [fc[(bn, "rotation_quaternion", ch)] for ch in range(4)]
    prev = None
    for f in todo:
        q = newq[bn][f]
        if prev is None: prev = Quaternion([c.evaluate(f) for c in curves])
        if prev.dot(q) < 0: q = -q
        prev = q
        for ch in range(4): curves[ch].keyframe_points.insert(f, q[ch], options={'FAST'}).interpolation = 'LINEAR'
    for c in curves: c.update()
for o in meshes: o.hide_viewport = False
if PREVIEW:                          # one posed (keyed) frame, nothing saved
    sc.frame_set(f0)
    cam_data = bpy.data.cameras.new("C"); cam = bpy.data.objects.new("C", cam_data); sc.collection.objects.link(cam); sc.camera = cam
    sc.render.engine = 'BLENDER_WORKBENCH'; sc.display.shading.light = 'STUDIO'; sc.display.shading.color_type = 'SINGLE'
    sc.display.shading.single_color = (.78, .74, .7); sc.display.shading.show_cavity = True
    sc.render.resolution_x, sc.render.resolution_y = 640, 560
    for view, off, lens, tz in (("front", (0, -.95, .28), 85, .57), ("top", (0, -.28, 1.0), 85, .57), ("left", (.8, -.6, .32), 85, .57),
                                ("right", (-.8, -.6, .32), 85, .57), ("body", (0, -2.6, .25), 60, .78), ("side", (2.4, -.3, .15), 60, .78)):
        target = Vector((0, -.27 if tz < .6 else 0, tz)); cam.location = target + Vector(off); cam_data.lens = lens
        cam.rotation_euler = (target - cam.location).to_track_quat('-Z', 'Y').to_euler()
        sc.render.filepath = rf"{PREVIEW}\AF_{view}.png"; bpy.ops.render.render(write_still=True)
    print("[AL01HANDS] preview", {"after": after, "fit": fit_log}, flush=True)
    sys.exit(0)

def pose(f):
    sc.frame_set(f); vl.update(); return {b: head(b).copy() for b in ("hand_l", "hand_r", "middle_03_l", "middle_03_r", "lowerarm_l", "lowerarm_r")}
a, b = pose(f0), pose(f1)
travel = {s: round(max((pose(f)[f"hand_{s}"] - a[f"hand_{s}"]).length for f in frames[::3]), 1) for s in ("l", "r")}
print("[AL01HANDS]", {"clip_frames": [f0, f1], "before": before, "after": after, "first_to_last_cm": round(max((a[k] - b[k]).length for k in a), 3),
      "hand_travel_cm": travel, "fit": fit_log, "lowest_finger_clearance_cm_over_clip": {k: round(v, 2) for k, v in lowest.items()}}, flush=True)
# Blender's FBX round trip moves a take one frame later; keep the shipped timing.
actions = [act] + [o.data.shape_keys.animation_data.action for o in meshes if o.data.shape_keys
                   and o.data.shape_keys.animation_data and o.data.shape_keys.animation_data.action]
for action in actions:
    for c in fcurves_of(action):
        for kp in c.keyframe_points: kp.co[0] -= 1
        c.update()
sc.frame_start, sc.frame_end = f0 - 1, f1 - 1; sc.frame_set(f0 - 1)
bpy.ops.wm.save_as_mainfile(filepath=out_blend)
print("[AL01HANDS] saved", out_blend, flush=True)
