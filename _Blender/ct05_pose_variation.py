"""CT_05 head_tilt_recheck: give the clip its own, slightly different seated pose.

Works on the retimed work file from ct05_tilt_earlier.py. The same small offset is applied on every frame, so the
motion, its timing and the loop are untouched; only how the listener sits differs a little:

  feet   knees a little wider, feet a little further out or tucked in, toes turned a few degrees
  arms   the arms are folded again, in a way people actually sit, and differently for each listener:
         M  one forearm over the other, the under hand tucked between chest and upper arm, the other hand lying
            relaxed on the opposite upper arm
         F  lower and looser: forearms stacked at the stomach, one hand under the opposite elbow, the other draped
            over the opposite forearm
         The folded arms ride on the chest (spine_03), so breathing and leaning carry them along.

blender -b --python ct05_pose_variation.py -- <F|M> <work.blend> [preview <folder>]
"""
import bpy, math, re, sys
from mathutils import Vector, Matrix, Quaternion

args = sys.argv[sys.argv.index("--") + 1:]
tag, blend = args[:2]
PREVIEW = args[3] if len(args) > 3 and args[2] == "preview" else None
# knee: degrees the knee swings outwards | move: cm the foot shifts (x to the listener's own outside, y forwards)
# toe_out / toe_up: degrees
TUNE = {"M": dict(knee=dict(l=5.0, r=4.0), move=dict(l=(1.2, 1.8), r=(0.8, 1.0)), toe_out=dict(l=9.0, r=5.0), toe_up=dict(l=0.0, r=5.0)),
        "F": dict(knee=dict(l=3.5, r=4.5), move=dict(l=(0.6, -2.2), r=(1.0, -1.4)), toe_out=dict(l=-5.0, r=7.0), toe_up=dict(l=4.0, r=0.0))}[tag]
# Folded arms at the first frame, armature space in cm (x: the listener's left is +, y: front is -, z: up).
# E elbow, W wrist, F the way the fingers point, N the way the palm faces
# curl: degrees each index joint closes from the open hand (the other fingers a little more) | thumb: share of the clip's own thumb pose kept
ARMS = {"M": {"r": dict(E=(-15, -5, 73), W=(6.5, -1.5, 79), F=(11, 6.5, 3.5), N=(-.2, 1, -.1), curl=(30, 35, 20), thumb=.2),
              "l": dict(E=(17.5, -9, 74.2), W=(-8, -10, 77), F=(-7, -.5, 2), N=(.3, 1, -.1), curl=(32, 38, 24), thumb=.2)},
        "F": {"r": dict(E=(-17, -5.5, 74.8), W=(5, -12, 71.5), F=(7, 1, 0), N=(0, .3, .95), curl=(28, 30, 20), thumb=.2),
              "l": dict(E=(17.5, -7, 76.8), W=(-4.5, -15, 78.5), F=(-7, 1.5, .5), N=(0, .5, -.85), curl=(40, 45, 25), thumb=.2)}}[tag]
UP = Vector((0, 0, 1))

bpy.ops.wm.open_mainfile(filepath=blend)
sc = bpy.context.scene; vl = bpy.context.view_layer
arm = next(o for o in bpy.data.objects if o.type == "ARMATURE")
meshes = [o for o in bpy.data.objects if o.type == "MESH" and o.parent == arm]
act = arm.animation_data.action
f0, f1 = (int(round(v)) for v in act.frame_range); frames = list(range(f0, f1 + 1))
pbs = arm.pose.bones

def fcurves_of(action):
    out = []
    for layer in action.layers:
        for strip in layer.strips:
            for cb in strip.channelbags: out.extend(cb.fcurves)
    return out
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
def bend_dir(root, mid, end):
    S = head(root); E = head(mid); H = head(end)
    ax = (H - S).normalized(); v = (E - S) - ax * (E - S).dot(ax)
    return v.normalized() if v.length > 1e-4 else Vector((0, 0, -1))
def twist_angle(q, axis): return 2.0 * math.atan2(Vector((q.x, q.y, q.z)).dot(axis), q.w)
def wrap(a):
    while a > math.pi: a -= 2 * math.pi
    while a < -math.pi: a += 2 * math.pi
    return a
def seg_dist(p, a, b):
    ab = b - a; t = max(0.0, min(1.0, (p - a).dot(ab) / ab.length_squared)); return (p - (a + ab * t)).length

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
bones = [b for b in [f"{n}_{s}" for s in ("l", "r") for n in ("thigh", "calf", "foot", "upperarm", "lowerarm", "hand")] + twist_names
         + fingers["l"] + fingers["r"] + thumbs["l"] + thumbs["r"] if (b, "rotation_quaternion", 0) in fc]

# ---- what is what on this rig, read from the first frame
sc.frame_set(f0); vl.update()
out_x = {"l": 1.0 if head("thigh_l").x > head("thigh_r").x else -1.0}; out_x["r"] = -out_x["l"]
toe = {s: (head(f"ball_{s}") - head(f"foot_{s}")).normalized() if f"ball_{s}" in pbs else Vector((0, -1, 0)) for s in ("l", "r")}
def leg_pole(s, deg):
    axis = (head(f"foot_{s}") - head(f"thigh_{s}")).normalized()
    return Quaternion(axis, math.radians(deg)) @ bend_dir(f"thigh_{s}", f"calf_{s}", f"foot_{s}")
knee_sign = {}
for s in ("l", "r"):                 # which way round the leg the knee goes outwards
    knee_sign[s] = 1.0 if (leg_pole(s, 5.0).x - leg_pole(s, -5.0).x) * out_x[s] > 0 else -1.0
assert out_x["l"] > 0, "ARMS is written for a rig whose left is +x"
C0inv = pbs["spine_03"].matrix.inverted()
palm_local = {}; palm_bend = {}
hand_goal = {}                       # wrist rotation of the folded pose, from where the fingers point and the palm faces
for s in ("l", "r"):
    H = head(f"hand_{s}"); Fc = (head(f"middle_01_{s}") - H).normalized()
    Nc = (head(f"index_01_{s}") - H).cross(head(f"pinky_01_{s}") - H)
    # curled fingers close towards the palm (bone heads only: the imported tails do not point along the finger)
    bend = sum(((head(f"{n}_03_{s}") - head(f"{n}_01_{s}")) for n in ("index", "middle", "ring", "pinky")), Vector()); bend -= Fc * bend.dot(Fc)
    palm_bend[s] = bend.length / 4
    if Nc.dot(bend) < 0: Nc = -Nc
    palm_local[s] = pbs[f"hand_{s}"].matrix.to_3x3().inverted() @ Nc
    Nc = (Nc - Fc * Nc.dot(Fc)).normalized()
    Ft = Vector(ARMS[s]["F"]).normalized(); Nt = Vector(ARMS[s]["N"]); Nt = (Nt - Ft * Nt.dot(Ft)).normalized()
    cur = Matrix((Fc, Nc, Fc.cross(Nc))).transposed(); new = Matrix((Ft, Nt, Ft.cross(Nt))).transposed()
    hand_goal[s] = (new @ cur.transposed()).to_quaternion() @ pbs[f"hand_{s}"].matrix.to_quaternion()
# Fingers are set from the open hand, each joint closing about its own knuckle axis, so they close cleanly instead of
# inheriting the clenched grip the clip had on the old pose.
MORE = {"index": 1.0, "middle": 1.06, "ring": 1.14, "pinky": 1.22}
finger_q = {}
for s in ("l", "r"):
    rest = arm.data.bones
    palm = (rest[f"hand_{s}"].matrix_local.to_3x3() @ palm_local[s]).normalized()
    across = rest[f"index_01_{s}"].head_local - rest[f"pinky_01_{s}"].head_local
    for name in fingers[s]:
        b = rest[name]; nxt = name[:-4] + "0%d_" % min(3, int(name[-3]) + 1) + s; prv = name[:-4] + "0%d_" % (int(name[-3]) - 1) + s
        d = ((rest[nxt].head_local - b.head_local) if nxt != name else (b.head_local - rest[prv].head_local)).normalized()
        axis = (across - d * across.dot(d)).normalized()
        if (Quaternion(axis, math.radians(20)) @ d).dot(palm) < 0: axis = -axis
        local = b.matrix_local.to_3x3().inverted() @ axis
        finger_q[name] = Quaternion(local, math.radians(ARMS[s]["curl"][int(name[-3]) - 1] * MORE[name.split("_")[0]]))
def layout():
    return {"knee_gap": round((head("calf_l") - head("calf_r")).length, 1), "foot_l": [round(v, 1) for v in head("foot_l")], "foot_r": [round(v, 1) for v in head("foot_r")],
            "elbow_l": [round(v, 1) for v in head("lowerarm_l")], "elbow_r": [round(v, 1) for v in head("lowerarm_r")],
            "hand_l": [round(v, 1) for v in head("hand_l")], "hand_r": [round(v, 1) for v in head("hand_r")]}
before = layout()

newq = {b: {} for b in bones}
todo = frames[:1] if PREVIEW else frames
for f in todo:
    sc.frame_set(f); vl.update()
    # legs: knees out, feet shifted and turned
    for s in ("l", "r"):
        foot = pbs[f"foot_{s}"]; ref = foot.matrix.copy()
        t = (head(f"ball_{s}") - head(f"foot_{s}")).normalized() if f"ball_{s}" in pbs else toe[s]
        mx, my = TUNE["move"][s]
        target = ref.to_translation() + Vector((mx * out_x[s], -my, 0.0))
        pole = leg_pole(s, knee_sign[s] * TUNE["knee"][s])
        two_bone_ik(f"thigh_{s}", f"calf_{s}", f"foot_{s}", target, pole)
        side = t.cross(UP)
        D = Quaternion(UP, math.radians(TUNE["toe_out"][s] * out_x[s])) @ (Quaternion(side.normalized(), math.radians(TUNE["toe_up"][s])) if side.length > 1e-4 else Quaternion())
        set_world_rot(foot, D @ ref.to_quaternion()); vl.update()
    # arms: folded again, carried by the chest
    ref_hq = {s: pbs[f"hand_{s}"].matrix_basis.to_quaternion() for s in ("l", "r")}
    ride = pbs["spine_03"].matrix @ C0inv; ride_q = ride.to_quaternion()
    for s in ("l", "r"):
        two_bone_ik(f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}", ride @ Vector(ARMS[s]["W"]), ride @ Vector(ARMS[s]["E"]) - head(f"upperarm_{s}"))
        set_world_rot(pbs[f"hand_{s}"], ride_q @ hand_goal[s]); vl.update()
    for s in ("l", "r"):
        d_tw = wrap(twist_angle(pbs[f"hand_{s}"].matrix_basis.to_quaternion(), cal[f"hand_axis_{s}"]) - twist_angle(ref_hq[s], cal[f"hand_axis_{s}"]))
        for name, axis, frac in cal[f"twist_{s}"]:
            tb = pbs[name]; tb.rotation_quaternion = tb.rotation_quaternion @ Quaternion(axis, frac * d_tw)
        for name in fingers[s]: pbs[name].rotation_quaternion = finger_q[name]
        for name in thumbs[s]: pbs[name].rotation_quaternion = Quaternion().slerp(pbs[name].rotation_quaternion, ARMS[s]["thumb"])
    vl.update()
    for bn in bones: newq[bn][f] = pbs[bn].matrix_basis.to_quaternion()
    if f == f0: after = layout()
for bn in bones:
    curves = [fc[(bn, "rotation_quaternion", ch)] for ch in range(4)]
    for f in todo:
        q = newq[bn][f]
        ref_q = Quaternion([c.evaluate(f) for c in curves])
        if ref_q.dot(q) < 0: q = -q
        for ch in range(4): curves[ch].keyframe_points.insert(f, q[ch], options={'FAST'}).interpolation = 'LINEAR'
    for c in curves: c.update()
if PREVIEW:                          # one posed (keyed) frame, five views, nothing saved
    sc.frame_set(f0)
    for o in meshes: o.hide_viewport = False
    cam_data = bpy.data.cameras.new("C"); cam = bpy.data.objects.new("C", cam_data); sc.collection.objects.link(cam); sc.camera = cam
    sc.render.engine = 'BLENDER_WORKBENCH'; sc.display.shading.light = 'STUDIO'; sc.display.shading.color_type = 'SINGLE'
    sc.display.shading.single_color = (.78, .74, .7); sc.display.shading.show_cavity = True
    sc.render.resolution_x, sc.render.resolution_y = 640, 640; cam_data.lens = 70
    for view, off in (("front", (0, -2.0, .12)), ("left", (1.5, -1.4, .3)), ("right", (-1.5, -1.4, .3)), ("top", (0, -1.1, 1.6)), ("room", (0, -4.6, .35)), ("hands_front", (0, -1.0, .08)), ("hands_left", (.75, -.7, .15)), ("hands_right", (-.75, -.7, .15)), ("hands_top", (0, -.5, .85))):
        target = Vector((0, -.06, .77)) if view.startswith("hands") else Vector((0, 0, .80)) if view != "room" else Vector((0, 0, .75)); cam.location = target + Vector(off)
        cam_data.lens = 85 if view.startswith("hands") else 70
        cam.rotation_euler = (target - cam.location).to_track_quat('-Z', 'Y').to_euler()
        sc.render.filepath = rf"{PREVIEW}\{tag}_{view}.png"; bpy.ops.render.render(write_still=True)
    print("[CT05POSE]", tag, "preview", {"before": before, "after": after, "finger_bend_cm": {s: round(palm_bend[s], 1) for s in palm_bend}}, flush=True)
    sys.exit(0)
for o in meshes: o.hide_viewport = False

# ---- report
def pose(f):
    sc.frame_set(f); vl.update(); return {b: head(b).copy() for b in ("foot_l", "foot_r", "calf_l", "calf_r", "hand_l", "hand_r", "lowerarm_l", "lowerarm_r")}
a, b = pose(f0), pose(f1)
print("[CT05POSE]", tag, {"fingers": [len(fingers["l"]), len(fingers["r"])], "thumbs": [len(thumbs["l"]), len(thumbs["r"])],
      "before": before, "after": after, "first_to_last_cm": round(max((a[k] - b[k]).length for k in a), 3)}, flush=True)
sc.frame_set(f0)
bpy.ops.wm.save_as_mainfile(filepath=blend)
print("[CT05POSE] saved", blend, flush=True)
