"""AL_01 active_following: lean in with interest.

Active following is the reaction a listener gives when attention is at its best, but the clip only moved the head and
face. Here the upper body comes forward about 6 cm early in the clip, stays there for a couple of seconds and goes
back, the head staying up on the presenter and the brows lifting with it. The hands stay where the clip rests them
(arms re-solved), so the listener leans over her or his own lap rather than sliding the hands along it.

Everything added is zero on the first and last frame; legs, hands, fingers and the rest of the face are untouched.

blender -b --python al01_lean_in.py -- <clip.fbx> <work.blend> [degrees]
"""
import bpy, math, sys
from mathutils import Vector, Matrix, Quaternion

args = sys.argv[sys.argv.index("--") + 1:]
src, out_blend = args[:2]
LEAN = float(args[2]) if len(args) > 2 else 9.0   # degrees at the waist at the peak (9 is about 6 cm at the shoulders)
RISE, HOLD, BACK = (0.35, 1.20), 2.70, 4.00   # seconds: starts / is fully in, starts back, is back
BROWS = {"browInnerUp": .16, "browOuterUpLeft": .18, "browOuterUpRight": .16, "eyeWideLeft": .10, "eyeWideRight": .10}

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
def lean(t):                            # 0..1 over the clip, in seconds from its start
    return ss((t - RISE[0]) / (RISE[1] - RISE[0])) * (1.0 - ss((t - HOLD) / (BACK - HOLD)))
def rot(axis, deg): return Matrix.Rotation(math.radians(deg), 3, axis)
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
bones = [b for b in ["spine_01", "spine_02", "spine_03", "neck_01", "head", "upperarm_l", "upperarm_r", "lowerarm_l", "lowerarm_r",
                     "hand_l", "hand_r"] + twist_names if (b, "rotation_quaternion", 0) in fc]

def measure():
    out = {}
    for f in frames:
        sc.frame_set(f); out[f] = (head("neck_01").copy(), head("hand_l").copy(), head("hand_r").copy())
    return out
before = measure()
newq = {b: {} for b in bones}
for f in frames:
    sc.frame_set(f); vl.update()
    P = LEAN * lean((f - f0) / 30.0)
    if P < 0.01:
        for bn in bones: newq[bn][f] = pbs[bn].matrix_basis.to_quaternion()
        continue
    ref = {}
    for s in ("l", "r"):
        ref[f"hand_{s}"] = pbs[f"hand_{s}"].matrix.copy(); ref[f"bend_{s}"] = bend_dir(f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}")
        ref[f"hq_{s}"] = pbs[f"hand_{s}"].matrix_basis.to_quaternion()
    # X is the listener's side-to-side axis: a positive turn about it brings the shoulders forward (-Y)
    for bn, share in (("spine_01", .60), ("spine_02", .25), ("spine_03", .15)): rotate_about_head(pbs[bn], rot('X', P * share))
    vl.update()
    # the head stays up on the presenter: the neck and head give most of the lean back, the chin comes forward a little
    rotate_about_head(pbs["neck_01"], rot('X', -P * .35)); vl.update()
    rotate_about_head(pbs["head"], rot('X', -P * .50)); vl.update()
    for s in ("l", "r"):                        # hands stay where the clip rests them
        two_bone_ik(f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}", ref[f"hand_{s}"].to_translation(), ref[f"bend_{s}"])
        set_world_rot(pbs[f"hand_{s}"], ref[f"hand_{s}"].to_quaternion()); vl.update()
        d_tw = wrap(twist_angle(pbs[f"hand_{s}"].matrix_basis.to_quaternion(), cal[f"hand_axis_{s}"]) - twist_angle(ref[f"hq_{s}"], cal[f"hand_axis_{s}"]))
        for name, axis, frac in cal[f"twist_{s}"]:
            tb = pbs[name]; tb.rotation_quaternion = tb.rotation_quaternion @ Quaternion(axis, frac * d_tw)
    vl.update()
    for bn in bones: newq[bn][f] = pbs[bn].matrix_basis.to_quaternion()
for bn in bones:
    curves = [fc[(bn, "rotation_quaternion", ch)] for ch in range(4)]
    prev = None
    for f in frames:
        q = newq[bn][f]
        if prev is None: prev = Quaternion([c.evaluate(f) for c in curves])
        if prev.dot(q) < 0: q = -q
        prev = q
        for ch in range(4): curves[ch].keyframe_points.insert(f, q[ch], options={'FAST'}).interpolation = 'LINEAR'
    for c in curves: c.update()
for o in meshes: o.hide_viewport = False
# brows lift with the lean, on every face mesh
for o in meshes:
    key = o.data.shape_keys
    if not key or not key.animation_data or not key.animation_data.action: continue
    cb = channelbag_of(key.animation_data.action, key.animation_data.action_slot)
    existing = {c.data_path.split('"')[1]: c for c in cb.fcurves if c.data_path.startswith("key_blocks")}
    for name, amount in BROWS.items():
        if name not in key.key_blocks: continue
        c = existing.get(name)
        old = [c.evaluate(f) for f in frames] if c else [0.0] * (n + 1)
        if c is None: c = cb.fcurves.new(f'key_blocks["{name}"].value', index=0, group_name="Face")
        pts = c.keyframe_points
        while len(pts): pts.remove(pts[0], fast=True)
        pts.add(n + 1)
        for k, v in enumerate(old):
            pts[k].co = (f0 + k, max(0.0, min(1.0, v + amount * lean(k / 30.0)))); pts[k].interpolation = 'LINEAR'
        c.update()
after = measure()
forward = {f: -(after[f][0].y - before[f][0].y) for f in frames}
peak = max(forward, key=forward.get)
print("[LEANIN]", {"clip_s": round(n / 30, 1), "shoulders_forward_cm": round(forward[peak], 1), "at_s": round((peak - f0) / 30, 1),
      "down_cm": round(before[peak][0].z - after[peak][0].z, 1),
      "seconds_at_least_3cm_forward": round(sum(1 for v in forward.values() if v >= 3) / 30, 1),
      "hands_moved_cm": round(max(max((after[f][1] - before[f][1]).length, (after[f][2] - before[f][2]).length) for f in frames), 2),
      "ends_unchanged": forward[f0] == 0 and abs(forward[f1]) < 1e-6}, flush=True)
actions = [act] + [o.data.shape_keys.animation_data.action for o in meshes if o.data.shape_keys
                   and o.data.shape_keys.animation_data and o.data.shape_keys.animation_data.action]
for action in actions:                          # the FBX round trip moves a take one frame later; keep the shipped timing
    for c in fcurves_of(action):
        for kp in c.keyframe_points: kp.co[0] -= 1
        c.update()
sc.frame_start, sc.frame_end = f0 - 1, f1 - 1; sc.frame_set(f0 - 1)
bpy.ops.wm.save_as_mainfile(filepath=out_blend)
print("[LEANIN] saved", out_blend, flush=True)
