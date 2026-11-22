"""CT_01 slide_speaker_tracking and stable_comprehension: let the body go with what the head already does.

Each shipped clip keeps its own seated pose (leg spread, hand placement, finger shapes): only the upper body is
layered, additively, and every added value is zero at the first and last frame so the loop stays seamless.
The head's own motion is read from the shipped clip and is not changed; the torso follows it:

  slide_speaker_tracking  the shoulders turn part of the way with each look to the slide and back to the speaker,
                          with a slight lean to that side; the chest goes with the small nods.
  stable_comprehension    stays stable: quiet breathing, one slow shift of weight, the chest going with the
                          clip's own small nods. No new head movement.
Both get one small hand adjustment (a hand lifts a little off the lap and resettles).

blender -b --python ct01_body_layer.py -- <F|M> <tracking|stable> <shipped.fbx> <work.blend>
"""
import bpy, math, sys
from mathutils import Vector, Matrix, Quaternion

tag, kind, src, out_blend = sys.argv[sys.argv.index("--") + 1:][:4]
# turn: share of the head's turn the torso takes | side: degrees of lean towards the side looked at, per 10 deg of turn
# fold: degrees the chest folds per degree the head dips | breath: chest degrees, cycles over the clip
# shift: one slow weight shift (degrees, +left) | lift: (hand, cm, where in the clip 0-1)
TUNE = {("tracking", "F"): dict(turn=0.45, side=1.7, fold=0.40, breath=(0.5, 3), shift=0.0, lift=("r", 2.2, 0.62)),
        ("tracking", "M"): dict(turn=0.50, side=1.9, fold=0.40, breath=(0.5, 2), shift=0.0, lift=("l", 2.2, 0.55)),
        ("stable", "F"): dict(turn=0.0, side=0.0, fold=0.45, breath=(0.8, 3), shift=-3.0, lift=("l", 1.8, 0.40)),
        ("stable", "M"): dict(turn=0.0, side=0.0, fold=0.45, breath=(0.8, 2), shift=3.2, lift=("r", 1.8, 0.60))}[(kind, tag)]
UP = Vector((0, 0, 1))

bpy.ops.wm.read_factory_settings(use_empty=True); sc = bpy.context.scene; sc.render.fps = 30; vl = bpy.context.view_layer
bpy.ops.import_scene.fbx(filepath=src, automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
arm = next(o for o in bpy.data.objects if o.type == "ARMATURE"); arm.name = "root"
meshes = [o for o in bpy.data.objects if o.type == "MESH" and o.parent == arm]
act = arm.animation_data.action
f0, f1 = (int(round(v)) for v in act.frame_range); n = f1 - f0

def fcurves_of(action):
    out = []
    for layer in action.layers:
        for strip in layer.strips:
            for cb in strip.channelbags: out.extend(cb.fcurves)
    return out
def ss(x):
    x = max(0.0, min(1.0, x)); return x * x * (3 - 2 * x)
def nshape(u):
    if u <= 0.0 or u >= 1.0: return 0.0
    return ss(u / 0.38) if u < 0.38 else 1.0 - ss((u - 0.38) / 0.62)
def rot(axis, deg): return Matrix.Rotation(math.radians(deg), 3, axis)
def rotate_about_head(pb, R3):
    h = pb.matrix.to_translation(); M = pb.matrix.copy()
    pb.matrix = Matrix.Translation(h) @ R3.to_4x4() @ Matrix.Translation(-h) @ M
def set_world_rot(pb, q):
    loc, _, sca = pb.matrix.decompose(); pb.matrix = Matrix.LocRotScale(loc, q, sca)
def two_bone_ik(root, mid, end, target, pole_dir):
    up, fo, hd = pbs[root], pbs[mid], pbs[end]
    S = up.matrix.to_translation(); E = fo.matrix.to_translation(); H = hd.matrix.to_translation()
    a = (E - S).length; b = (H - E).length
    d = target - S; reach = max(abs(a - b) + 0.5, min(d.length, (a + b) * 0.999)); axis = d.normalized()
    pole = pole_dir - axis * pole_dir.dot(axis)
    if pole.length < 1e-4: pole = (E - S) - axis * (E - S).dot(axis)
    pole.normalize()
    along = (a * a - b * b + reach * reach) / (2 * reach)
    E2 = S + axis * along + pole * math.sqrt(max(0.0, a * a - along * along))
    rotate_about_head(up, (E - S).rotation_difference(E2 - S).to_matrix()); vl.update()
    E = fo.matrix.to_translation(); H = hd.matrix.to_translation()
    rotate_about_head(fo, (H - E).rotation_difference(S + axis * reach - E).to_matrix()); vl.update()
def bend_dir(root, mid, end):
    S = pbs[root].matrix.to_translation(); E = pbs[mid].matrix.to_translation(); H = pbs[end].matrix.to_translation()
    ax = (H - S).normalized(); v = (E - S) - ax * (E - S).dot(ax)
    return v.normalized() if v.length > 1e-4 else Vector((0, 0, -1))
def twist_angle(q, axis): return 2.0 * math.atan2(Vector((q.x, q.y, q.z)).dot(axis), q.w)
def wrap(a):
    while a > math.pi: a -= 2 * math.pi
    while a < -math.pi: a += 2 * math.pi
    return a

pbs = arm.pose.bones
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
bones = [b for b in ["spine_01", "spine_02", "spine_03", "neck_01", "head", "clavicle_l", "clavicle_r", "upperarm_l", "upperarm_r",
                     "lowerarm_l", "lowerarm_r", "hand_l", "hand_r"] + twist_names if (b, "rotation_quaternion", 0) in fc]

# ---- what the head does in the shipped clip
frames = list(range(f0, f1 + 1))
sc.frame_set(f0); R0 = pbs["head"].matrix.to_3x3()
axes = [Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1))]
best = max(((abs((R0 @ ax).y), i, 1 if (R0 @ ax).y < 0 else -1) for i, ax in enumerate(axes))); face = axes[best[1]] * best[2]
yaw, pitch = {}, {}
for f in frames:
    sc.frame_set(f); v = (pbs["head"].matrix.to_3x3() @ face).normalized()
    yaw[f] = math.degrees(math.atan2(v.x, -v.y)); pitch[f] = math.degrees(math.asin(max(-1, min(1, v.z))))
def smooth(values, half):
    return {f: sum(values[min(f1, max(f0, g))] for g in range(f - half, f + half + 1)) / (2 * half + 1) for f in frames}
level = smooth(pitch, 30)                                   # where the head rests, so a nod is a dip below it
dip = smooth({f: max(0.0, level[f] - pitch[f]) for f in frames}, 2)
turn = smooth({f: yaw[f] - yaw[f0] for f in frames}, 3)     # + looks to the character's left

def edge(f): return min(ss((f - f0) / 14.0), ss((f1 - f) / 14.0), 1.0)
B_deg, B_cycles = TUNE["breath"]
def breath(f): return math.sin(2 * math.pi * B_cycles * (f - f0) / n)        # whole cycles: zero at both ends
def shift(f):                                                               # one slow weight shift through the middle
    u = (f - f0) / n
    return ss((u - 0.18) / 0.22) * (1.0 - ss((u - 0.62) / 0.22))
L_side, L_cm, L_at = TUNE["lift"]
def lift(f, s): return L_cm * nshape((f - f0 - L_at * n) / 18.0) * edge(f) if s == L_side else 0.0

newq = {b: {} for b in bones}
for f in frames:
    sc.frame_set(f)
    e = edge(f)
    ty = TUNE["turn"] * turn[f] * e                         # torso turn
    sd = TUNE["side"] * turn[f] / 10.0 * e + TUNE["shift"] * shift(f) * e      # lean to the side
    fold = TUNE["fold"] * dip[f] * e + B_deg * breath(f) * e
    shrug = 0.9 * B_deg * breath(f) * e + 0.3 * TUNE["fold"] * dip[f] * e
    ref = {}
    for s in ("l", "r"):
        ref[f"hand_{s}"] = pbs[f"hand_{s}"].matrix.copy(); ref[f"abend_{s}"] = bend_dir(f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}")
        ref[f"hq_{s}"] = pbs[f"hand_{s}"].matrix_basis.to_quaternion()
    # Z turns, X folds forward, Y leans to the side; neck and head take the opposite so the head keeps its own motion
    worlds = {"spine_01": rot('Z', ty * 0.30) @ rot('Y', sd * 0.5),
              "spine_02": rot('Z', ty * 0.35) @ rot('X', fold * 0.45) @ rot('Y', sd * 0.5),
              "spine_03": rot('Z', ty * 0.35) @ rot('X', fold * 0.55),
              "clavicle_l": rot('Y', -shrug), "clavicle_r": rot('Y', shrug),
              "neck_01": rot('Z', -ty * 0.3) @ rot('X', -fold * 0.3) @ rot('Y', -sd * 0.4),
              "head": rot('Z', -ty * 0.7) @ rot('X', -fold * 0.7) @ rot('Y', -sd * 0.6)}
    for bn, D in worlds.items(): rotate_about_head(pbs[bn], D)
    vl.update()
    for s in ("l", "r"):                         # hands stay where the clip rests them; one resettles once
        two_bone_ik(f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}", ref[f"hand_{s}"].to_translation() + UP * lift(f, s), ref[f"abend_{s}"])
        set_world_rot(pbs[f"hand_{s}"], ref[f"hand_{s}"].to_quaternion()); vl.update()
        d_tw = wrap(twist_angle(pbs[f"hand_{s}"].matrix_basis.to_quaternion(), cal[f"hand_axis_{s}"]) - twist_angle(ref[f"hq_{s}"], cal[f"hand_axis_{s}"]))
        for name, axis, frac in cal[f"twist_{s}"]:
            tb = pbs[name]; tb.rotation_quaternion = tb.rotation_quaternion @ Quaternion(axis, frac * d_tw)
    vl.update()
    for bn in bones: newq[bn][f] = pbs[bn].matrix_basis.to_quaternion()
for bn in bones:
    curves = [fc[(bn, "rotation_quaternion", ch)] for ch in range(4)]
    for f in frames:
        q = newq[bn][f]
        ref_q = Quaternion([c.evaluate(f) for c in curves])
        if ref_q.dot(q) < 0: q = -q
        for ch in range(4): curves[ch].keyframe_points.insert(f, q[ch], options={'FAST'}).interpolation = 'LINEAR'
    for c in curves: c.update()
for o in meshes: o.hide_viewport = False

# ---- report: what changed as seen from the front, and that the head kept its own motion
def travel(name):
    sc.frame_set(f0); p0 = pbs[name].matrix.to_translation().copy(); side = up = 0.0
    for f in frames[::2]:
        sc.frame_set(f); p = pbs[name].matrix.to_translation(); side = max(side, abs(p.x - p0.x)); up = max(up, abs(p.z - p0.z))
    return round(side, 1), round(up, 1)
head_err = 0.0
for f in frames[::3]:
    sc.frame_set(f); v = (pbs["head"].matrix.to_3x3() @ face).normalized()
    head_err = max(head_err, abs(math.degrees(math.atan2(v.x, -v.y)) - yaw[f]), abs(math.degrees(math.asin(max(-1, min(1, v.z)))) - pitch[f]))
print("[CT01BODY]", tag, kind, {"clip_frames": [f0, f1], "head_turn_range_deg": round(max(turn.values()) - min(turn.values()), 1),
      "largest_head_dip_deg": round(max(dip.values()), 1), "front_view_cm (side, up)": {b: travel(b) for b in ("upperarm_l", "upperarm_r", "hand_l", "hand_r")},
      "head_direction_changed_deg": round(head_err, 2)}, flush=True)
sc.frame_start, sc.frame_end = f0, f1; sc.frame_set(f0)
bpy.ops.wm.save_as_mainfile(filepath=out_blend)
print("[CT01BODY] saved", out_blend, flush=True)
