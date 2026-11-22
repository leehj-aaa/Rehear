"""ACT_11 confusion one-shots: two styles x F/M, 180-frame loop-safe clips on a retimed listening loop.

  01 lean  : frowns, leans the upper body in and squints at the slides ("I can't make that out"), peers harder once.
  02 point : raises one hand and follows three items on the slide with the index finger, working it out.

Same method as em08_laugh_build.py: torso and head are layered on the base clip, hands are placed with two-bone IK
(planted on the lap unless they act), the face is added on top of the base clip's shape-key curves.

blender -b --python act11_confusion_build.py -- [OUT_BLEND] [RENDER_DIR] [comma list of VAR_TAG to build]
"""
import bpy, math, os, sys
from mathutils import Vector, Matrix, Quaternion

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
base = r"D:\Github\ReHear\Assets\06_Animation\Clips"
OUT_BLEND = argv[0] if len(argv) > 0 else r"D:\Github\ReHear\_Blender\ACT_11_confusion_Review.blend"
OUT = argv[1] if len(argv) > 1 else r"D:\Github\ReHear\_Blender\Review\ACT_11_confusion"
ONLY = set(argv[2].split(",")) if len(argv) > 2 and argv[2] else None
os.makedirs(OUT, exist_ok=True)
L = 180
UP, FWD, LEFT = Vector((0, 0, 1)), Vector((0, -1, 0)), Vector((1, 0, 0))     # character space: faces -Y, its left is +X
NAME = {"01": "Lean", "02": "Point"}
# base listening poses with both hands resting on the lap / thighs and the legs uncrossed
BASE = {("01", "F"): "AL_01_stable_attention", ("01", "M"): "BL_01_neutral_listening",
        ("02", "F"): "BL_01_neutral_listening", ("02", "M"): "CT_02_closed_comprehension"}
# on: onset frame | torso/extra: forward lean in degrees (first lean / the harder second look) | neck: chin pushed forward
# tilt/yaw: head roll and turn | slide: cm the resting hands slide towards the knees | legs: foot offsets in cm (x, +back, up)
# hand: the pointing hand | reach: wrist from the shoulder in cm (forward, up, inward) | aim: finger direction (up, inward)
# Every clip has its own timing, in frames after its onset:
#   lean / more / raise / doubt = (start, attack, hold, release) of the lean, the harder second look, the raised hand
#   and the "still not sure" face | blink: the two blinks before peering harder
#   way: where the finger is, (frame, (cm outward, cm up)) | taps: the frames it taps an item
# In Unity a one-shot blends in over 1.2-1.5 s and only one listener reacts at a time, shortly after the slide problem:
#   - nothing may wait: every clip starts moving within the first half second (a late onset only delays the reaction)
#   - a beat that must be seen (a tap, the harder look) comes after about 1.2 s, when the clip is fully blended in
# Every clip also moves differently:
#   sway: degrees the torso leans to the side | twist: degrees one shoulder comes forward (+ = right shoulder)
#   slide: cm each resting hand slides towards its knee | shake: a small head shake (start, cycles, frames per cycle, degrees)
#   face: extra shape-key values on top of the shared expression
TUNE = {
    # quick to react: in within a second, leans a little to one side, peers harder early, then shakes her head slightly
    ("01", "F"): dict(on=8, lean=(0, 24, 70, 34), more=(44, 14, 22, 20), blink=(38, 45), shake=(70, 2, 12, 2.6),
                      torso=12.0, extra=4.0, neck=5.0, tilt=5.0, yaw=3.0, sway=2.5, slide={"l": 3.0, "r": 3.0}, shrug=1.5,
                      legs={"l": (0, 6, 0), "r": (0, 6, 0)}, face={"mouthLowerDownLeft": 0.12, "mouthLowerDownRight": 0.12, "jawOpen": 0.05}),
    # leans in more slowly: one shoulder comes forward, one hand braces on the knee, chin out; gives up with raised brows
    ("01", "M"): dict(on=12, lean=(0, 36, 62, 40), more=(54, 16, 22, 18), blink=(46, 55), doubt=(100, 10, 10, 16),
                      torso=15.0, extra=5.0, neck=6.5, tilt=-3.5, yaw=-2.0, twist=5.0, slide={"l": 7.0, "r": 1.0}, shrug=2.0,
                      legs={"r": (0, 9, 0)}, face={"noseSneerLeft": 0.14, "noseSneerRight": 0.14, "mouthUpperUpLeft": 0.12, "mouthUpperUpRight": 0.12}),
    # brisk: the hand comes up at once, then goes down a list with three even taps close to the body, hand down early
    ("02", "F"): dict(on=4, lean=(0, 22, 96, 30), more=(68, 12, 16, 18), raise_=(2, 18, 92, 24), doubt=(98, 10, 14, 18),
                      way=[(0, (2.0, 5.0)), (42, (2.0, 5.0)), (52, (0.5, 0.0)), (62, (0.5, 0.0)), (72, (-1.0, -5.5)), (84, (-1.0, -5.5)),
                           (102, (1.0, 3.0)), (999, (1.0, 3.0))], taps=(34, 56, 76),
                      torso=5.0, extra=2.0, neck=3.0, tilt=4.0, yaw=0.0, slide={}, shrug=0.8, legs={},
                      hand="r", reach=(30.0, -1.0, 5.0), aim=(0.40, 0.14), sweep=0.85, face={"mouthPucker": 0.10}),
    # hesitant: taps the start of a line, follows it across, taps its end twice, shakes his head as the hand comes down
    ("02", "M"): dict(on=14, lean=(0, 30, 94, 30), more=(82, 14, 18, 20), raise_=(2, 26, 96, 28), doubt=(112, 10, 14, 18),
                      way=[(0, (-9.0, 1.0)), (40, (-9.0, 1.0)), (62, (-1.0, 0.4)), (84, (8.0, 0.0)), (102, (8.0, 0.0)),
                           (120, (0.0, 1.5)), (999, (0.0, 1.5))], taps=(30, 88, 97), shake=(110, 2, 11, 2.6),
                      torso=7.0, extra=2.5, neck=4.0, tilt=-4.0, yaw=0.0, slide={}, shrug=1.0, legs={"r": (0, 7, 0)},
                      hand="l", reach=(34.0, 2.0, 6.0), aim=(0.36, 0.10), sweep=1.0, face={"mouthShrugLower": 0.16, "mouthRollLower": 0.10})}
# index stays straight, the other fingers close (degrees of flexion per segment)
POINT_CURL = {"index": (5, 5, 3), "middle": (70, 82, 45), "ring": (74, 84, 48), "pinky": (76, 82, 45)}

bpy.ops.wm.read_factory_settings(use_empty=True); sc = bpy.context.scene; sc.render.fps = 30
vl = bpy.context.view_layer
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
    layer = action.layers.new("Layer"); strip = layer.strips.new(type='KEYFRAME'); return strip.channelbag(slot, ensure=True)
def ss(x):
    x = max(0.0, min(1.0, x)); return x * x * (3 - 2 * x)
def pulse(f, start, attack, hold, release):
    if f < start: return 0.0
    if f < start + attack: return ss((f - start) / attack)
    if f < start + attack + hold: return 1.0
    return 1.0 - ss((f - start - attack - hold) / release)
def bump(t, centre, width): return math.exp(-((t - centre) / width) ** 2)
def rot(axis, deg): return Matrix.Rotation(math.radians(deg), 3, axis)
def key_index(curve): return {int(round(kp.co[0])): i for i, kp in enumerate(curve.keyframe_points)}
def rotate_about_head(pb, R3):
    h = pb.matrix.to_translation(); M = pb.matrix.copy()
    pb.matrix = Matrix.Translation(h) @ R3.to_4x4() @ Matrix.Translation(-h) @ M
def set_world_rot(pb, q):
    loc, _, sca = pb.matrix.decompose(); pb.matrix = Matrix.LocRotScale(loc, q, sca)
def frame3(d, n):
    d = d.normalized(); n = (n - d * n.dot(d)).normalized(); c = d.cross(n)
    return Matrix((d, n, c)).transposed()
def two_bone_ik(arm, root, mid, end, target, pole_dir):
    up, fo, hd = arm.pose.bones[root], arm.pose.bones[mid], arm.pose.bones[end]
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
def bend_dir(arm, root, mid, end):
    S = arm.pose.bones[root].matrix.to_translation(); E = arm.pose.bones[mid].matrix.to_translation(); H = arm.pose.bones[end].matrix.to_translation()
    ax = (H - S).normalized(); v = (E - S) - ax * (E - S).dot(ax)
    return v.normalized() if v.length > 1e-4 else Vector((0, 0, -1))
def twist_angle(q, axis): return 2.0 * math.atan2(Vector((q.x, q.y, q.z)).dot(axis), q.w)
def wrap(a):
    while a > math.pi: a -= 2 * math.pi
    while a < -math.pi: a += 2 * math.pi
    return a
def trace(way, t):
    for (t0, a), (t1, b) in zip(way, way[1:]):
        if t <= t1:
            w = ss((t - t0) / (t1 - t0)); return a[0] + (b[0] - a[0]) * w, a[1] + (b[1] - a[1]) * w
    return way[-1][1]
def face_actions(arm):
    return [o.data.shape_keys.animation_data.action for o in bpy.data.objects
            if o.type == "MESH" and o.parent == arm and o.data.shape_keys and o.data.shape_keys.animation_data and o.data.shape_keys.animation_data.action]

def prepare_base(arm, f0, blend=26):
    """Keep the first L frames of the base clip and ease its tail into the first frame (loop-safe)."""
    groups = {}
    for act in [arm.animation_data.action] + face_actions(arm):
        for c in fcurves_of(act): groups.setdefault((act.name, c.data_path), []).append(c)
    for (_, path), curves in groups.items():
        vals = [[c.evaluate(f0 + k) for k in range(L)] for c in curves]
        first = [v[0] for v in vals]
        quat = path.endswith("rotation_quaternion") and len(curves) == 4
        for k in range(L - blend, L):
            w = ss((k - (L - 1 - blend)) / blend)
            tgt = first
            if quat and sum(vals[i][k] * first[i] for i in range(4)) < 0: tgt = [-x for x in first]
            for i in range(len(curves)): vals[i][k] = vals[i][k] * (1 - w) + tgt[i] * w
        for c, v in zip(curves, vals):
            pts = c.keyframe_points
            for i in range(len(pts) - 1, L - 1, -1): pts.remove(pts[i])
            while len(pts) < L: pts.add(1)
            for k in range(L):
                pts[k].co = (f0 + k, v[k]); pts[k].interpolation = 'LINEAR'
            c.update()

def clip_name(var, tag): return f"ACT_11_Confused_{var}_{tag}"          # the FBX file name, like ACT_10_Laugh_01_F

def import_character(tag, var, x):
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=os.path.join(base, "Female" if tag == "F" else "Male", BASE[(var, tag)] + "_" + tag + ".fbx"),
                             automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
    objs = [o for o in bpy.data.objects if o not in before]
    arm = next(o for o in objs if o.type == "ARMATURE"); arm.name = f"root_{NAME[var]}_{tag}"
    act = arm.animation_data.action; act.name = clip_name(var, tag)
    for layer in act.layers:
        for strip in layer.strips:
            for cb in strip.channelbags:
                for fc in [fc for fc in cb.fcurves if not fc.data_path.startswith("pose.bones")]: cb.fcurves.remove(fc)
    prepare_base(arm, int(round(act.frame_range[0])))
    arm.location = (x, 0, 0)
    col = bpy.data.collections.new(clip_name(var, tag)); sc.collection.children.link(col)
    for o in objs:
        for c in list(o.users_collection): c.objects.unlink(o)
        col.objects.link(o)
    curve = bpy.data.curves.new(clip_name(var, tag) + "_label", "FONT"); curve.body = f"{var} {NAME[var].upper()}  {tag}"; curve.align_x = "CENTER"; curve.size = .06
    text = bpy.data.objects.new(curve.name, curve); text.location = (x, 0, 1.42); text.rotation_euler = (math.pi / 2, 0, 0); col.objects.link(text)
    return arm

LOG = []
def calibrate(arm, f0):
    """Measure the chest frame and the geometry of both hands once."""
    sc.frame_set(f0); vl.update()
    pb = arm.pose.bones; cal = {}
    chest = pb.get("spine_05") or pb["spine_03"]
    cal["chest_bone"] = chest.name; cal["chest_axes"] = [chest.matrix.to_3x3().inverted() @ v for v in (UP, FWD, LEFT)]
    for s in ("l", "r"):
        hd = pb[f"hand_{s}"]; R = hd.matrix.to_3x3(); h = hd.matrix.to_translation()
        a = pb[f"middle_01_{s}"].matrix.to_translation() - h; b = pb[f"thumb_01_{s}"].matrix.to_translation() - h
        n = a.cross(b); n = (n if s == "l" else -n).normalized()                 # palm normal (thumb on the inner side)
        cal[f"fd_{s}"] = R.inverted() @ a.normalized(); cal[f"pn_{s}"] = R.inverted() @ (n - a.normalized() * n.dot(a.normalized())).normalized()
        # flexion sign about local Z: does +Z move the fingertip towards the palm side?
        mid = pb[f"middle_01_{s}"]; q0 = mid.rotation_quaternion.copy(); tip0 = pb[f"middle_03_{s}"].matrix.to_translation()
        mid.rotation_quaternion = q0 @ Quaternion((0, 0, 1), math.radians(15)); vl.update()
        cal[f"flex_{s}"] = 1.0 if (pb[f"middle_03_{s}"].matrix.to_translation() - tip0).dot(n) > 0 else -1.0
        mid.rotation_quaternion = q0; vl.update()
        # thumb: the local rotation that brings its tip across the palm, under the base of the index finger
        goal = pb[f"index_01_{s}"].matrix.to_translation() + n * 2.5 + a.normalized() * 1.0
        for seg in ("01", "02"):
            tb = pb[f"thumb_{seg}_{s}"]; q0 = tb.rotation_quaternion.copy(); best = None
            for axis in ((1, 0, 0), (0, 1, 0), (0, 0, 1)):
                for sgn in (1.0, -1.0):
                    tb.rotation_quaternion = q0 @ Quaternion(axis, math.radians(sgn * 18)); vl.update()
                    d = (pb[f"thumb_03_{s}"].tail - goal).length
                    if best is None or d < best[0]: best = (d, Vector(axis) * sgn)
            tb.rotation_quaternion = q0; vl.update(); cal[f"thumb_{seg}_{s}"] = best[1]
        lo = arm.data.bones[f"lowerarm_{s}"]; hb = arm.data.bones[f"hand_{s}"]
        cal[f"hand_axis_{s}"] = (hb.matrix_local.to_3x3().inverted() @ (hb.head_local - lo.head_local)).normalized()
        tw = sorted([bn for bn in arm.data.bones if bn.name.startswith("lowerarm_twist") and bn.name.endswith("_" + s)], key=lambda bn: (bn.head_local - hb.head_local).length)
        cal[f"twist_{s}"] = [(bn.name, (bn.matrix_local.to_3x3().inverted() @ (hb.head_local - lo.head_local)).normalized(), frac) for bn, frac in zip(tw, (0.7, 0.35))]
    LOG.append(f"  cal {arm.name}: chest {chest.name} | flex l/r {cal['flex_l']:+.0f}/{cal['flex_r']:+.0f} | thumb r {tuple(cal['thumb_01_r'])} {tuple(cal['thumb_02_r'])} | twist {[t[0] for t in cal['twist_r']]}")
    return cal

def author(arm, var, tag):
    T = TUNE[(var, tag)]; point = var == "02"
    act = arm.animation_data.action
    f0 = int(round(act.frame_range[0])); f1 = f0 + L - 1; on = f0 + T["on"]
    cal = calibrate(arm, f0)
    meshes = [o for o in bpy.data.objects if o.type == "MESH" and o.parent == arm]
    for o in meshes: o.hide_viewport = True                              # no mesh evaluation while posing
    pbs = arm.pose.bones
    fc = {}
    for c in fcurves_of(act):
        if c.data_path.startswith("pose.bones"):
            fc[(c.data_path.split('"')[1], c.data_path.rsplit(".", 1)[1], c.array_index)] = c
    fingers = {s: [f"{n}_{i:02d}_{s}" for n in ("index", "middle", "ring", "pinky") for i in (1, 2, 3)] + [f"thumb_0{i}_{s}" for i in (1, 2, 3)] for s in ("l", "r")}
    twist_names = [t[0] for s in ("l", "r") for t in cal[f"twist_{s}"]]
    bones = [b for b in ["spine_01", "spine_02", "spine_03", "neck_01", "head", "clavicle_l", "clavicle_r", "upperarm_l", "upperarm_r", "lowerarm_l", "lowerarm_r",
                         "hand_l", "hand_r", "thigh_l", "thigh_r", "calf_l", "calf_r", "foot_l", "foot_r"] + fingers["l"] + fingers["r"] + twist_names
             if (b, "rotation_quaternion", 0) in fc]
    kidx = {b: key_index(fc[(b, "rotation_quaternion", 0)]) for b in bones}
    newq = {b: {} for b in bones}
    def outro(f): return ss((f1 - 3 - f) / 12.0)
    def env(name):
        spec = T.get(name)
        return (lambda f: pulse(f, on + spec[0], *spec[1:]) * outro(f)) if spec else (lambda f: 0.0)
    lean_env, more_env, raise_env, doubt_env = env("lean"), env("more"), env("raise_"), env("doubt")
    way, taps = T.get("way"), T.get("taps", ())
    def tap(t): return sum(bump(t, c, 3.2) for c in taps)
    def shake(t):
        if "shake" not in T: return 0.0
        t0, cycles, period, deg = T["shake"]; x = (t - t0) / (cycles * period)
        return deg * math.sin(2 * math.pi * (t - t0) / period) * math.sin(math.pi * x) if 0.0 < x < 1.0 else 0.0
    legs = T["legs"]; hand_side = T.get("hand"); side_sign = 1.0 if hand_side == "l" else -1.0
    def pose_frame(f):
        sc.frame_set(f)
        t = f - on; e = lean_env(f); m = more_env(f); p_hand = raise_env(f); tx, ty = trace(way, t) if way else (0.0, 0.0); tx *= T.get("sweep", 1.0)
        ref = {}
        for s in ("l", "r"):
            ref[f"hand_{s}"] = pbs[f"hand_{s}"].matrix.copy(); ref[f"foot_{s}"] = pbs[f"foot_{s}"].matrix.copy()
            ref[f"abend_{s}"] = bend_dir(arm, f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}")
            ref[f"lbend_{s}"] = bend_dir(arm, f"thigh_{s}", f"calf_{s}", f"foot_{s}")
            ref[f"hq_{s}"] = pbs[f"hand_{s}"].matrix_basis.to_quaternion()
            ref[f"thigh_dir_{s}"] = (pbs[f"calf_{s}"].matrix.to_translation() - pbs[f"thigh_{s}"].matrix.to_translation()).normalized()
            ref[f"thigh_{s}"] = pbs[f"thigh_{s}"].matrix.copy()
        # ---- torso / head (additive, world-space, each in the frame of its unmoved parent)
        torso = T["torso"] * e + T["extra"] * m
        neck = T["neck"] * e + 2.0 * m
        twist = T.get("twist", 0.0) * e; sway = T.get("sway", 0.0) * e
        search = math.sin(2 * math.pi * (f - f0) / 84.0) * e
        pitch = -0.8 * torso - 0.6 * neck + 0.9 * tap(t) * p_hand          # the face stays on the slides; a small nod on each tap
        yaw = T["yaw"] * e + 1.6 * search + side_sign * 0.35 * tx * p_hand + shake(t) * outro(f) - 0.8 * twist   # follows the finger, stays on the slides
        roll = T["tilt"] * (e - 1.6 * m) + (-1.5 * T["tilt"] * doubt_env(f) if point else 0.0)
        turn = side_sign * -3.0 * p_hand                                    # the pointing shoulder comes forward
        worlds = {"head": rot('Z', yaw) @ rot('X', pitch) @ rot('Y', roll), "neck_01": rot('Z', yaw * 0.3) @ rot('X', neck) @ rot('Y', roll * 0.3),
                  "spine_01": rot('X', torso * 0.40) @ rot('Y', sway * 0.5), "spine_02": rot('Z', twist * 0.5) @ rot('X', torso * 0.35) @ rot('Y', sway * 0.5),
                  "spine_03": rot('Z', turn + twist * 0.5) @ rot('X', torso * 0.25)}
        sh = T["shrug"] * (e + 0.6 * m); worlds["clavicle_l"] = rot('Y', -sh); worlds["clavicle_r"] = rot('Y', sh)
        for bn, D in worlds.items(): rotate_about_head(pbs[bn], D)
        vl.update()
        # ---- legs
        for s, off in legs.items():
            base_pos = ref[f"foot_{s}"].to_translation(); base_q = ref[f"foot_{s}"].to_quaternion()
            two_bone_ik(arm, f"thigh_{s}", f"calf_{s}", f"foot_{s}", base_pos + Vector(off) * e, ref[f"lbend_{s}"])
            set_world_rot(pbs[f"foot_{s}"], base_q)
        vl.update()
        # ---- arms: every hand is IK-placed; planted unless it points
        for s in ("l", "r"):
            own = LEFT * (1.0 if s == "l" else -1.0)
            base_m = ref[f"hand_{s}"]
            near = min(("l", "r"), key=lambda u: (base_m.to_translation() - (ref[f"thigh_{u}"].to_translation() + ref[f"thigh_dir_{u}"] * 28.0)).length)
            knee0 = ref[f"thigh_{near}"].to_translation() + ref[f"thigh_dir_{near}"] * 28.0
            if (base_m.to_translation() - knee0).length < 26.0 and near in legs:   # a hand on a thigh follows that thigh
                base_m = pbs[f"thigh_{near}"].matrix @ ref[f"thigh_{near}"].inverted() @ base_m
            thigh_now = (pbs[f"calf_{near}"].matrix.to_translation() - pbs[f"thigh_{near}"].matrix.to_translation()).normalized()
            base_pos = base_m.to_translation(); base_q = base_m.to_quaternion()
            tgt_pos, tgt_q, pole = base_pos + thigh_now * (T["slide"].get(s, 0.0) * e), base_q, ref[f"abend_{s}"]
            pointing = s == hand_side and p_hand > 0.0005
            if pointing:
                R = pbs[cal["chest_bone"]].matrix.to_3x3(); U, F_, Lf = [(R @ v).normalized() for v in cal["chest_axes"]]
                own_w = Lf * (1.0 if s == "l" else -1.0)
                direction = (F_ + U * T["aim"][0] - own_w * (T["aim"][1] - 0.012 * tx)).normalized()
                wrist = (pbs[f"upperarm_{s}"].matrix.to_translation() + F_ * T["reach"][0] + U * (T["reach"][1] + ty) - own_w * (T["reach"][2] - tx)
                         + direction * (1.8 * tap(t)))
                R_t = frame3(direction, -U * 0.75 - own_w * 0.65) @ frame3(cal[f"fd_{s}"], cal[f"pn_{s}"]).transposed()   # palm down and inward
                tgt_pos = base_pos.lerp(wrist, p_hand) + FWD * (5.0 * math.sin(math.pi * p_hand))
                tgt_q = base_q.slerp(R_t.to_quaternion(), p_hand)
                pole = ref[f"abend_{s}"].lerp((own * 0.55 + FWD * 0.1 - UP).normalized(), p_hand)
            two_bone_ik(arm, f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}", tgt_pos, pole)
            set_world_rot(pbs[f"hand_{s}"], tgt_q); vl.update()
            # forearm twist follows the wrist so the forearm does not candy-wrap
            d_tw = wrap(twist_angle(pbs[f"hand_{s}"].matrix_basis.to_quaternion(), cal[f"hand_axis_{s}"]) - twist_angle(ref[f"hq_{s}"], cal[f"hand_axis_{s}"]))
            for name, axis, frac in cal[f"twist_{s}"]:
                tb = pbs[name]; tb.rotation_quaternion = tb.rotation_quaternion @ Quaternion(axis, frac * d_tw)
            if pointing:
                shape = ss(p_hand * 1.7)                                     # the hand shape is ready before the arm arrives
                for name, curl in POINT_CURL.items():
                    for seg, deg in zip(("01", "02", "03"), curl):
                        pb = pbs[f"{name}_{seg}_{s}"]
                        pb.rotation_quaternion = pb.rotation_quaternion.slerp(Quaternion((0, 0, 1), math.radians(cal[f"flex_{s}"] * deg)), shape)
                for seg, deg in (("01", 16.0), ("02", 22.0)):
                    pb = pbs[f"thumb_{seg}_{s}"]; pb.rotation_quaternion = pb.rotation_quaternion @ Quaternion(cal[f"thumb_{seg}_{s}"], math.radians(deg * shape))
        vl.update()
    for f in range(f0, f1 + 1):
        pose_frame(f)
        for bn in bones: newq[bn][f] = pbs[bn].matrix_basis.to_quaternion()
    for bn in bones:
        prev = None
        for f in range(f0, f1 + 1):
            q = newq[bn][f]
            if prev is not None and prev.dot(q) < 0: q = -q
            prev = q; i = kidx[bn].get(f)
            if i is None: continue
            for ch in range(4): fc[(bn, "rotation_quaternion", ch)].keyframe_points[i].co[1] = q[ch]
        for ch in range(4): fc[(bn, "rotation_quaternion", ch)].update()
    for o in meshes: o.hide_viewport = False
    # ---- face (a: the side the head tilts to works harder, so the face is not symmetric)
    a_, b_ = ("Left", "Right") if T["tilt"] > 0 else ("Right", "Left")
    gain = 1.0 if tag == "F" else 1.18                                    # the male brow ridge shows the same value less
    # the base pose may be smiling, or pressing its lips (which reads as a smirk on the male face)
    def no_smile(e): return {"mouthSmileLeft": -0.7 * e, "mouthSmileRight": -0.7 * e}
    def face_core(f):
        t = f - on; e = lean_env(f); m = more_env(f); g = doubt_env(f)
        if point:
            talk = tap(t) * raise_env(f)
            return {f"browDown{a_}": gain * (0.66 * e + 0.2 * m), f"browDown{b_}": gain * 0.36 * e, f"browOuterUp{b_}": 0.30 * e,
                    "browInnerUp": 0.10 * e + 0.30 * g, f"eyeSquint{a_}": 0.45 * e + 0.2 * m, f"eyeSquint{b_}": 0.30 * e + 0.2 * m,
                    f"cheekSquint{a_}": 0.2 * e, "mouthPressLeft": -0.6 * e, "mouthPressRight": -0.6 * e, "mouthPucker": 0.18 * e + 0.10 * talk,
                    "jawOpen": 0.08 * talk, "mouthShrugLower": 0.38 * g, "mouthFrownLeft": 0.30 * e + 0.22 * g, "mouthFrownRight": 0.30 * e + 0.22 * g,
                    f"noseSneer{a_}": 0.15 * e, **no_smile(e)}
        blink = 0.9 * max(0.0, *(1.0 - abs(t - c) / 3.0 for c in T["blink"])) * e     # blinks twice, then peers harder
        return {f"browDown{a_}": gain * (0.72 * e + 0.25 * m), f"browDown{b_}": gain * (0.62 * e + 0.25 * m) - 0.3 * g, "browInnerUp": 0.10 * e + 0.35 * g, "mouthShrugLower": 0.30 * g, **no_smile(e),
                f"eyeSquint{a_}": 0.52 * e + 0.36 * m, f"eyeSquint{b_}": 0.44 * e + 0.36 * m, "cheekSquintLeft": 0.24 * e + 0.2 * m, "cheekSquintRight": 0.24 * e + 0.2 * m,
                f"noseSneer{a_}": 0.20 * e + 0.2 * m, f"noseSneer{b_}": 0.14 * e + 0.2 * m, "mouthFrownLeft": 0.24 * e, "mouthFrownRight": 0.24 * e,
                "mouthUpperUpLeft": 0.10 * e + 0.12 * m, "mouthUpperUpRight": 0.10 * e + 0.12 * m, "jawOpen": 0.05 * e + 0.05 * m, "jawForward": 0.20 * e,
                "mouthPucker": 0.08 * e, "eyeBlinkLeft": blink, "eyeBlinkRight": blink}
    def face_add(f):
        out = face_core(f); e = lean_env(f)
        for k_, v in T.get("face", {}).items(): out[k_] = out.get(k_, 0.0) + v * e
        return out
    names = set(face_add(f0).keys()); touched = 0
    for o in meshes:
        key = o.data.shape_keys
        if not key or not key.animation_data or not key.animation_data.action: continue
        cb = channelbag_of(key.animation_data.action, key.animation_data.action_slot)
        existing = {c.data_path.split('"')[1]: c for c in cb.fcurves if c.data_path.startswith("key_blocks")}
        curves = {}
        for n in names:
            if n not in key.key_blocks: continue
            c = existing.get(n)
            if c is None:
                c = cb.fcurves.new(f'key_blocks["{n}"].value', index=0, group_name="Face"); c.keyframe_points.add(f1 - f0 + 1)
                for i, f in enumerate(range(f0, f1 + 1)): c.keyframe_points[i].co = (f, 0.0)
            curves[n] = (c, key_index(c))
        for f in range(f0, f1 + 1):
            add = face_add(f)
            for n, (c, idx) in curves.items():
                i = idx.get(f)
                if i is None: continue
                kp = c.keyframe_points[i]; kp.co[1] = max(0.0, min(1.0, kp.co[1] + add[n]))
        for c, _ in curves.values(): c.update()
        touched += 1
    LOG.append(f"{clip_name(var, tag)} (base {BASE[(var, tag)]}): onset {T['on']}f, lean {T['lean']}, more {T['more']}, taps {taps}, hand={hand_side or 'planted'} legs={legs or 'base'}, face meshes {touched}")

order = [(v, t) for v in ("01", "02") for t in ("F", "M") if not ONLY or f"{v}_{t}" in ONLY]
arms = {}
for i, (var, tag) in enumerate(order):
    arms[(var, tag)] = import_character(tag, var, (i - (len(order) - 1) / 2) * 1.1)
cols = {key: clip_name(*key) for key in arms}
for key, arm in arms.items():
    for other, name in cols.items(): vl.layer_collection.children[name].exclude = other != key
    author(arm, *key)
for name in cols.values(): vl.layer_collection.children[name].exclude = False
# align every action to start at frame 1 so all characters play over the same range
for arm in arms.values():
    shift = 1 - int(round(arm.animation_data.action.frame_range[0]))
    if shift:
        for act in [arm.animation_data.action] + face_actions(arm):
            for c in fcurves_of(act):
                for kp in c.keyframe_points: kp.co[0] += shift
                c.update()
f0 = 1
sc.frame_start, sc.frame_end = f0, f0 + L - 1; sc.frame_set(f0 + 70)
for o in bpy.data.objects: o.select_set(False)
bpy.ops.wm.save_as_mainfile(filepath=OUT_BLEND)
# ---- review renders
cam_data = bpy.data.cameras.new("C"); cam = bpy.data.objects.new("C", cam_data); sc.collection.objects.link(cam); sc.camera = cam
sc.render.engine = 'BLENDER_WORKBENCH'; sc.display.shading.light = 'STUDIO'; sc.display.shading.color_type = 'SINGLE'
sc.display.shading.single_color = (.78, .74, .7); sc.display.shading.show_cavity = True
def shot(name, target, offset, lens, frame, w, h, only=None):
    sc.frame_set(frame); sc.render.resolution_x, sc.render.resolution_y = w, h
    for o in bpy.data.objects:
        if o.type in ("MESH", "FONT"): o.hide_render = bool(only) and o.parent != only
    cam.location = target + offset; cam.rotation_euler = (target - cam.location).to_track_quat('-Z', 'Y').to_euler(); cam_data.lens = lens
    sc.render.filepath = f"{OUT}/{name}.png"; bpy.ops.render.render(write_still=True)
for (var, tag), arm in arms.items():
    T = TUNE[(var, tag)]; fr = f0 + T["on"] + (T["taps"][1] if var == "02" else T["more"][0] + T["more"][1] + 6); mw = arm.matrix_world; sc.frame_set(fr)
    chest = mw @ arm.pose.bones["spine_03"].head + Vector((0, 0, -0.10)); head = mw @ arm.pose.bones["head"].head
    stem = f"{NAME[var]}_{tag}"
    shot(f"{stem}_q34", chest, Vector((1.5, -1.9, 0.45)), 50, fr, 560, 660, arm)
    shot(f"{stem}_side", chest, Vector((-2.6, -0.2, 0.2)), 50, fr, 560, 660, arm)
    shot(f"{stem}_face", head + Vector((0, 0, 0.06)), Vector((0.12, -0.85, 0.02)), 85, fr, 520, 520, arm)
    if var == "02":
        hand = mw @ arm.pose.bones[f"hand_{TUNE[(var, tag)]['hand']}"].head
        shot(f"{stem}_hand", hand, Vector((0.45 * (1 if TUNE[(var, tag)]['hand'] == 'l' else -1), -0.55, 0.25)), 85, fr, 520, 520, arm)
for fr in (f0, f0 + 30, f0 + 62, f0 + 88, f0 + 120, f0 + 150):
    shot(f"row_f{fr:03d}", Vector((0, 0, 0.72)), Vector((0.2, -7.2, 1.0)), 60, fr, 1700, 620)
for line in LOG: print("[ACT11]", line, flush=True)
print("[ACT11] saved", OUT_BLEND, flush=True)
