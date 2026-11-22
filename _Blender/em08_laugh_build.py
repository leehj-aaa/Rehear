"""EM_08.laugh v3: four laugh styles x F/M, 150-frame loop-safe one-shots on a retimed BL_01_neutral_listening loop.

Arms/legs are posed with two-bone IK against measured contact points (lips, sternum) and explicit hand
orientation (finger direction + palm normal) and elbow pole. Hands that are not gesturing stay planted where
the base clip has them (lap / thighs) while the torso laughs.

blender -b --python build_em08_laugh_v3.py -- [OUT_BLEND] [RENDER_DIR] [comma list of VAR_TAG to build]
"""
import bpy, math, os, sys
from mathutils import Vector, Matrix, Quaternion

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
base = r"D:\Github\ReHear\Assets\06_Animation\Clips"
# every character starts from a different existing listening pose
BASE = {("01", "F"): "AL_03_passive_acceptance", ("02", "F"): "BL_01_neutral_listening", ("03", "F"): "CT_03_understood_low_engagement", ("04", "F"): "AL_01_stable_attention",
        ("01", "M"): "AL_03_low_engagement_positive", ("02", "M"): "BL_01_neutral_listening", ("03", "M"): "EM_01_positive_monitoring", ("04", "M"): "CT_02_closed_comprehension"}
def src_path(var, tag): return os.path.join(base, "Female" if tag == "F" else "Male", BASE[(var, tag)] + "_" + tag + ".fbx")
PLANT = {("01", "F"): False, ("01", "M"): False}      # crossed arms ride with the torso; everyone else keeps hands planted
BOW_SCALE = {("03", "M"): 0.55}                        # already leaning forward in its base pose
OUT_BLEND = argv[0] if len(argv) > 0 else r"D:\Github\ReHear\_Blender\EM_08_laugh_Review.blend"
OUT = argv[1] if len(argv) > 1 else r"C:\Users\BORA\AppData\Local\Temp\claude\629a55d95521051f\20e8790c-6d9e-462b-9529-9df3867f6663\scratchpad\em08v3"
ONLY = set(argv[2].split(",")) if len(argv) > 2 and argv[2] else None
os.makedirs(OUT, exist_ok=True)
L = 150
UP, FWD, LEFT = Vector((0, 0, 1)), Vector((0, -1, 0)), Vector((1, 0, 0))     # character space: faces -Y, its left is +X

STYLE = {
    "01": dict(name="chuckle", pulses=3, period=7.0, jaw=0.30, smile=0.85, squint=0.55, head_back=-2.0, bow=2.0, bounce=1.4, shoulder=1.5, turn=4.0, hold=14, recover=40),
    "02": dict(name="hearty",  pulses=5, period=6.5, jaw=0.55, smile=0.95, squint=0.75, head_back=-11.0, bow=-1.0, bounce=2.4, shoulder=3.0, turn=0.0, hold=22, recover=48),
    "03": dict(name="bowing",  pulses=4, period=7.5, jaw=0.45, smile=0.90, squint=0.65, head_back=5.0, bow=10.0, bounce=1.0, shoulder=2.2, turn=-3.0, hold=18, recover=44),
    "04": dict(name="cover",   pulses=4, period=7.0, jaw=0.28, smile=0.80, squint=0.80, head_back=5.0, bow=4.0, bounce=1.2, shoulder=2.4, turn=7.0, hold=20, recover=46)}
ONSET = {("01", "F"): 8, ("01", "M"): 24, ("02", "F"): 16, ("02", "M"): 34, ("03", "F"): 5, ("03", "M"): 20, ("04", "F"): 29, ("04", "M"): 12}
GENDER = {"F": dict(sign=+1.0, scale=0.9), "M": dict(sign=-1.0, scale=1.1)}
# hand action per character: side -> action; anything not listed stays planted
HANDS = {("02", "F"): {"r": "chest"}, ("02", "M"): {"l": "brace", "r": "brace"}, 
         ("04", "F"): {"r": "cover"}, ("04", "M"): {"l": "cover"}}
# foot offsets in cm (x: +left, y: + back, z: up)
LEGS = {("02", "F"): {"l": (0, -16, 0), "r": (0, 4, 0)}, ("02", "M"): {"r": (-3, -20, 0)},
        ("03", "F"): {"l": (0, 9, 0), "r": (0, 9, 0)}, ("03", "M"): {"l": (0, 9, 0)},
        ("04", "F"): {"r": (2, 8, 0)}, ("04", "M"): {"l": (0, 10, 0), "r": (0, -6, 0)}}

# Mouth-covering hand, tunable per character. The defaults are the original pose.
#   palm_tilt: degrees the palm is turned from facing the mouth towards facing down (about the finger direction)
#   dir_up:    how much the fingers point upward across the mouth
#   hint:      elbow direction (outward, forward, up)
#   delay/attack: frames the hand starts later than the laugh pose / takes to arrive
#   out/fwd/down: wrist offset in cm from the default spot (outward, in front of the lips, lower)
#   curl:      degrees each of the first two finger segments is flexed (7 = flat hand, about 40 = loose fist)
#   reach:     how far along the fingers the lips sit, in cm past the knuckles (2.5 = finger bases)
COVER_DEFAULT = dict(palm_tilt=0.0, dir_up=0.48, hint=(1.0, 0.30, -0.60), delay=0, attack=14, out=0.0, fwd=0.0, down=0.0,
                     curl=7.0, reach=2.5)
# 04_M: with the palm flat against the mouth the left wrist sat about half a turn (140-180 deg) away from every male
# listening pose, and the cross-fade into the laugh spun it within a frame from four of them. He now laughs into the
# thumb side of a loose fist, elbow kept low: the wrist stays within about 115 deg of all 21 listening poses.
# Measure with dump_arm_local_rotations.py + laugh_wrist_distance.py before changing this.
COVER = {("04", "M"): dict(palm_tilt=105, dir_up=0.7, curl=32, reach=1.0, fwd=1.5, down=-3.0, hint=(0.8, 0.4, -1.2))}
COVER_JSON = os.environ.get("LAUGH_COVER")            # optional override: {"04_M": {...}} for tuning runs
if COVER_JSON:
    import json as _json
    COVER.update({tuple(k.split("_")): v for k, v in _json.loads(COVER_JSON).items()})
PROBE = os.environ.get("LAUGH_PROBE")                 # JSON list of cover settings to try on one frame; nothing is written
PROBE_DIR = os.environ.get("LAUGH_PROBE_DIR")         # folder written by dump_arm_local_rotations.py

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
def twist_angle(q, axis):
    return 2.0 * math.atan2(Vector((q.x, q.y, q.z)).dot(axis), q.w)
def wrap(a):
    while a > math.pi: a -= 2 * math.pi
    while a < -math.pi: a += 2 * math.pi
    return a

def prepare_base(arm, f0, blend=26):
    """Keep the first L frames of the base clip and ease its tail into the first frame (loop-safe)."""
    groups = {}
    actions = [arm.animation_data.action] + [o.data.shape_keys.animation_data.action for o in bpy.data.objects
               if o.type == "MESH" and o.parent == arm and o.data.shape_keys and o.data.shape_keys.animation_data and o.data.shape_keys.animation_data.action]
    for act in actions:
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

def import_character(tag, var, x):
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=src_path(var, tag), automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
    objs = [o for o in bpy.data.objects if o not in before]
    arm = next(o for o in objs if o.type == "ARMATURE"); arm.name = f"root_{var}_{tag}"
    act = arm.animation_data.action; act.name = f"EM_08_laugh_{var}_{tag}"
    for layer in act.layers:
        for strip in layer.strips:
            for cb in strip.channelbags:
                for fc in [fc for fc in cb.fcurves if not fc.data_path.startswith("pose.bones")]: cb.fcurves.remove(fc)
    f0 = int(round(act.frame_range[0]))
    prepare_base(arm, f0)
    arm.location = (x, 0, 0)
    col = bpy.data.collections.new(f"EM_08_laugh_{var}_{tag}"); sc.collection.children.link(col)
    for o in objs:
        for c in list(o.users_collection): c.objects.unlink(o)
        col.objects.link(o)
    return arm

LOG = []
def calibrate(arm, f0):
    """Measure contact points and hand geometry once, with this character's meshes evaluated."""
    sc.frame_set(f0); vl.update(); dg = bpy.context.evaluated_depsgraph_get()
    meshes = [o for o in bpy.data.objects if o.type == "MESH" and o.parent == arm]
    def cast(origin, direction, only=None):
        best = None
        for o in meshes:
            if only and only not in o.name: continue
            ok, loc, nor, idx = o.ray_cast(origin, direction, distance=200.0, depsgraph=dg)
            if ok and (best is None or (loc - origin).length < (best - origin).length): best = loc.copy()
        return best
    pb = arm.pose.bones; cal = {}
    head = pb["head"]; Hm = head.matrix
    lipT = pb.get("lip.T") or pb.get("lip.T.L"); lipB = pb.get("lip.B") or pb.get("lip.B.L")
    m0 = (lipT.matrix.to_translation() + lipB.matrix.to_translation()) / 2 if lipT and lipB else Hm.to_translation() + Vector((0, -9, 1.5))
    m0.x = Hm.to_translation().x
    hit = cast(Vector((m0.x, m0.y - 40, m0.z)), Vector((0, 1, 0)), "Skin_Head") or m0
    cal["mouth_loc"] = Hm.inverted() @ hit
    cal["head_axes"] = [Hm.to_3x3().inverted() @ v for v in (UP, FWD, LEFT)]
    chest_bone = pb.get("spine_05") or pb["spine_03"]; Cm = chest_bone.matrix; c0 = Cm.to_translation()
    chit = cast(Vector((c0.x, c0.y - 80, c0.z - 7.0)), Vector((0, 1, 0))) or (c0 + Vector((0, -12, -7.0)))
    cal["chest_bone"] = chest_bone.name; cal["chest_loc"] = Cm.inverted() @ chit
    cal["chest_axes"] = [Cm.to_3x3().inverted() @ v for v in (UP, FWD, LEFT)]
    for s in ("l", "r"):
        hd = pb[f"hand_{s}"]; R = hd.matrix.to_3x3(); h = hd.matrix.to_translation()
        a = pb[f"middle_01_{s}"].matrix.to_translation() - h; b = pb[f"thumb_01_{s}"].matrix.to_translation() - h
        n = a.cross(b); n = n if s == "l" else -n                     # palm normal (geometry: thumb on the inner side)
        cal[f"kd_{s}"] = a.length
        cal[f"fd_{s}"] = R.inverted() @ a.normalized(); cal[f"pn_{s}"] = R.inverted() @ (n - a.normalized() * n.dot(a.normalized())).normalized()
        # finger flexion sign about local Z: does +Z rotation move the fingertip toward the palm side?
        mid = pb[f"middle_01_{s}"]; q0 = mid.rotation_quaternion.copy(); tip0 = pb[f"middle_03_{s}"].matrix.to_translation()
        mid.rotation_quaternion = q0 @ Quaternion((0, 0, 1), math.radians(15)); vl.update()
        moved = pb[f"middle_03_{s}"].matrix.to_translation() - tip0
        cal[f"flex_{s}"] = 1.0 if moved.dot(n.normalized()) > 0 else -1.0
        mid.rotation_quaternion = q0; vl.update()
        lo = arm.data.bones[f"lowerarm_{s}"]; hb = arm.data.bones[f"hand_{s}"]
        cal[f"hand_axis_{s}"] = (hb.matrix_local.to_3x3().inverted() @ (hb.head_local - lo.head_local)).normalized()
        tw = sorted([bn for bn in arm.data.bones if bn.name.startswith("lowerarm_twist") and bn.name.endswith("_" + s)], key=lambda bn: (bn.head_local - hb.head_local).length)
        cal[f"twist_{s}"] = [(bn.name, (bn.matrix_local.to_3x3().inverted() @ (hb.head_local - lo.head_local)).normalized(), frac) for bn, frac in zip(tw, (0.7, 0.35))]
    LOG.append(f"  cal {arm.name}: mouth z {hit.z:.1f} y {hit.y:.1f} | chest({chest_bone.name}) z {chit.z:.1f} y {chit.y:.1f} | head z {Hm.to_translation().z:.1f} | kd {cal['kd_r']:.1f} flex l/r {cal['flex_l']:+.0f}/{cal['flex_r']:+.0f} twist {[t[0] for t in cal['twist_r']]}")
    return cal

def author(arm, var, tag):
    S = STYLE[var]; G = GENDER[tag]; sign = G["sign"]; k = G["scale"]
    act = arm.animation_data.action
    f0 = int(round(act.frame_range[0])); f1 = f0 + L - 1
    on = f0 + ONSET[(var, tag)]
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
    laugh_len = S["pulses"] * S["period"]
    tail_p = S["period"] * 1.35; tail = (0.55, 0.3, 0.14)        # slower, weaker after-chuckles
    t_end = on + 3 + laugh_len + tail_p * len(tail)
    release = 26.0                                              # torso/head settle in under a second
    def env(f): return pulse(f, on, 6, laugh_len, release)
    def pose_env(f): return pulse(f, on - 3, 14, laugh_len + S["hold"], 22.0)
    def beat(f):
        t = f - on - 3
        if t < 0 or f > t_end: return 0.0
        if t <= laugh_len: return 0.5 - 0.5 * math.cos(2 * math.pi * t / S["period"])
        i = int((t - laugh_len) / tail_p)
        return tail[min(i, len(tail) - 1)] * (0.5 - 0.5 * math.cos(2 * math.pi * (t - laugh_len) / tail_p))
    def after(f): return pulse(f, on + laugh_len, 14, 16, 30.0)
    def outro(f): return ss((f1 - 3 - f) / 12.0)
    hands = HANDS.get((var, tag), {}); legs = LEGS.get((var, tag), {})
    cv = dict(COVER_DEFAULT, **COVER.get((var, tag), {}))
    def cover_env(f): return pulse(f, on - 3 + cv["delay"], cv["attack"], laugh_len + S["hold"] - cv["delay"], 22.0)
    def pose_frame(f):
        sc.frame_set(f)
        e = env(f) * k; b = beat(f) * k * max(env(f), 0.35 if f <= t_end else 0.0); o_ = outro(f); a = after(f); p = pose_env(f) * o_
        # ---- base references before anything moves
        ref = {}
        for s in ("l", "r"):
            ref[f"hand_{s}"] = pbs[f"hand_{s}"].matrix.copy(); ref[f"foot_{s}"] = pbs[f"foot_{s}"].matrix.copy()
            ref[f"abend_{s}"] = bend_dir(arm, f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}")
            ref[f"lbend_{s}"] = bend_dir(arm, f"thigh_{s}", f"calf_{s}", f"foot_{s}")
            ref[f"hq_{s}"] = pbs[f"hand_{s}"].matrix_basis.to_quaternion()
            ref[f"thigh_dir_{s}"] = (pbs[f"calf_{s}"].matrix.to_translation() - pbs[f"thigh_{s}"].matrix.to_translation()).normalized()
            ref[f"thigh_{s}"] = pbs[f"thigh_{s}"].matrix.copy()
        # ---- torso / head (additive, world-space, each in the frame of its unmoved parent)
        cover = "cover" in hands.values()
        pitch = S["head_back"] * e + S["bounce"] * 1.6 * b + 2.0 * a
        yaw = sign * S["turn"] * e + 1.0 * math.sin(2 * math.pi * (f - f0) / 60.0) * e
        roll = sign * (2.5 * e + 1.5 * b)
        worlds = {"head": rot('Z', yaw) @ rot('X', pitch) @ rot('Y', roll), "neck_01": rot('Z', yaw * 0.3) @ rot('X', pitch * 0.35) @ rot('Y', roll * 0.3)}
        torso = S["bow"] * BOW_SCALE.get((var, tag), 1.0) * e + S["bounce"] * b - 2.0 * a
        worlds["spine_01"] = rot('X', torso * 0.45); worlds["spine_02"] = rot('X', torso * 0.35) @ rot('Y', sign * 0.8 * e); worlds["spine_03"] = rot('X', torso * 0.2 + 0.8 * b)
        sh = S["shoulder"] * (0.6 * e + b); worlds["clavicle_l"] = rot('Y', -sh); worlds["clavicle_r"] = rot('Y', sh)
        for bn, D in worlds.items():
            if o_ < 1.0: D = D.to_quaternion().slerp(Quaternion(), 1.0 - o_).to_matrix()
            rotate_about_head(pbs[bn], D)
        vl.update()
        # ---- legs
        for s, off in legs.items():
            base_pos = ref[f"foot_{s}"].to_translation(); base_q = ref[f"foot_{s}"].to_quaternion()
            two_bone_ik(arm, f"thigh_{s}", f"calf_{s}", f"foot_{s}", base_pos + Vector(off) * p, ref[f"lbend_{s}"])
            set_world_rot(pbs[f"foot_{s}"], base_q)
        vl.update()
        # ---- arms: every hand is IK-placed; planted unless it has an action
        p_all = p
        for s in ("l", "r"):
            p = p_all
            if not PLANT.get((var, tag), True) and s not in hands: continue
            own = LEFT * (1.0 if s == "l" else -1.0)                      # this arm's outward direction
            base_m = ref[f"hand_{s}"]
            # a hand resting on a thigh follows that thigh when the leg moves
            near = min(("l", "r"), key=lambda t: (base_m.to_translation() - (ref[f"thigh_{t}"].to_translation() + ref[f"thigh_dir_{t}"] * 28.0)).length)
            knee0 = ref[f"thigh_{near}"].to_translation() + ref[f"thigh_dir_{near}"] * 28.0
            if (base_m.to_translation() - knee0).length < 26.0 and near in legs:
                base_m = pbs[f"thigh_{near}"].matrix @ ref[f"thigh_{near}"].inverted() @ base_m
            thigh_now = (pbs[f"calf_{near}"].matrix.to_translation() - pbs[f"thigh_{near}"].matrix.to_translation()).normalized()
            base_pos = base_m.to_translation(); base_q = base_m.to_quaternion()
            tgt_pos, tgt_q, pole, curl_relax = base_pos, base_q, ref[f"abend_{s}"], 0.0
            action = hands.get(s)
            palm = None
            if action == "cover": p = cover_env(f) * o_                      # the covering hand has its own timing
            if action in ("cover", "chest") and p > 0.0005:
                if action == "cover":
                    M = pbs["head"].matrix; R = M.to_3x3(); U, F_, Lf = [(R @ v).normalized() for v in cal["head_axes"]]
                    anchor = M @ cal["mouth_loc"]; own_w = Lf * (1.0 if s == "l" else -1.0)
                    direction = (U * cv["dir_up"] - own_w * 0.88).normalized()    # fingers lie across the mouth, slightly upward
                    wrist = anchor + F_ * (3.0 + cv["fwd"]) - U * (1.2 + cv["down"]) + own_w * cv["out"] - direction * (cal[f"kd_{s}"] + cv["reach"])  # lips under the finger bases
                    hint = own * cv["hint"][0] + FWD * cv["hint"][1] + UP * cv["hint"][2]
                    tilt = math.radians(cv["palm_tilt"]); palm = -F_ * math.cos(tilt) - U * math.sin(tilt)
                else:
                    cb_ = pbs[cal["chest_bone"]]; M = cb_.matrix; R = M.to_3x3(); U, F_, Lf = [(R @ v).normalized() for v in cal["chest_axes"]]
                    anchor = M @ cal["chest_loc"]; own_w = Lf * (1.0 if s == "l" else -1.0)
                    direction = (U * 0.40 - own_w * 0.92).normalized()            # hand lies across the sternum
                    wrist = anchor + F_ * 2.4 + own_w * 1.0 - direction * (cal[f"kd_{s}"] * 0.55)
                    hint = own * 0.9 + FWD * 0.15 - UP * 1.0
                R_t = frame3(direction, palm if palm is not None else -F_) @ frame3(cal[f"fd_{s}"], cal[f"pn_{s}"]).transposed()
                tgt_pos = base_pos.lerp(wrist, p) + FWD * (7.0 * math.sin(math.pi * p))   # arc out in front of the body
                tgt_q = base_q.slerp(R_t.to_quaternion(), p)
                pole = ref[f"abend_{s}"].lerp(hint.normalized(), p)
                curl_relax = p * (0.0 if action == "cover" else 0.55)
            elif action == "brace":
                tgt_pos = base_pos - thigh_now * (5.0 * p)
            elif action == "knee":
                tgt_pos = base_pos + thigh_now * (4.0 * p); pole = ref[f"abend_{s}"].lerp((ref[f"abend_{s}"] + own * 0.7).normalized(), p)
            two_bone_ik(arm, f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}", tgt_pos, pole)
            set_world_rot(pbs[f"hand_{s}"], tgt_q); vl.update()
            # forearm twist follows the wrist so the forearm does not candy-wrap
            d_tw = wrap(twist_angle(pbs[f"hand_{s}"].matrix_basis.to_quaternion(), cal[f"hand_axis_{s}"]) - twist_angle(ref[f"hq_{s}"], cal[f"hand_axis_{s}"]))
            for name, axis, frac in cal[f"twist_{s}"]:
                tb = pbs[name]; tb.rotation_quaternion = tb.rotation_quaternion @ Quaternion(axis, frac * d_tw)
            if curl_relax > 0.0:
                for fb in fingers[s]:
                    pb = pbs[fb]; q = pb.rotation_quaternion.copy()
                    relaxed = Quaternion((0, 0, 1), math.radians(cal[f"flex_{s}"] * (10.0 if "thumb" not in fb else 0.0)))
                    pb.rotation_quaternion = q.slerp(relaxed, 0.75 * curl_relax)
            if action in ("cover", "chest") and p > 0.0005:
                # bring the fingers together: align index/ring/pinky with the middle finger inside the palm plane
                vl.update()
                n_w = (pbs[f"hand_{s}"].matrix.to_3x3() @ cal[f"pn_{s}"]).normalized()
                def fdir(name): return (pbs[f"{name}_02_{s}"].matrix.to_translation() - pbs[f"{name}_01_{s}"].matrix.to_translation()).normalized()
                dm = fdir("middle"); dm_p = (dm - n_w * dm.dot(n_w)).normalized()
                for name in ("index", "ring", "pinky"):
                    d = fdir(name); d_p = (d - n_w * d.dot(n_w)).normalized()
                    ang = math.atan2(n_w.dot(d_p.cross(dm_p)), d_p.dot(dm_p))
                    rotate_about_head(pbs[f"{name}_01_{s}"], Matrix.Rotation(ang * 0.9 * p, 3, n_w))
                if action == "cover":
                    for name in ("index", "middle", "ring", "pinky"):
                        for seg in ("01", "02"):
                            pb = pbs[f"{name}_{seg}_{s}"]; pb.rotation_quaternion = pb.rotation_quaternion @ Quaternion((0, 0, 1), math.radians(cal[f"flex_{s}"] * cv["curl"] * p))
        vl.update()
    frames = range(f0, f1 + 1)
    if PROBE:
        import json as _json
        side = next(s_ for s_, a_ in hands.items() if a_ == "cover")
        listening = {}
        for name in sorted(os.listdir(PROBE_DIR)):
            if name.endswith(".json") and not name.startswith("ACT_"):
                d_ = _json.load(open(os.path.join(PROBE_DIR, name)))
                listening[name[:-5]] = {b_: [Quaternion(q_) for q_ in d_["bones"][f"{b_}_{side}"]] for b_ in ("hand", "lowerarm", "upperarm")}
        probe_frames = [on + 18, on + 4, on + 8]
        for trial in _json.loads(PROBE):
            cv = dict(COVER_DEFAULT, **trial)
            out_ = []
            for f in probe_frames:
                pose_frame(f)
                row = {}
                for b_ in ("hand", "lowerarm", "upperarm"):
                    pb_ = pbs[f"{b_}_{side}"]; q = (pb_.parent.matrix.inverted() @ pb_.matrix).to_quaternion()
                    far = max(((math.degrees(2.0 * math.acos(min(1.0, abs(q.dot(o_q))))), n_) for n_, v_ in listening.items() for o_q in v_[b_]), key=lambda t_: t_[0])
                    row[b_] = far
                out_.append(row)
            print("[PROBE]", _json.dumps(trial), "| peak hand %.1f (%s) lowerarm %.1f upperarm %.1f | +4f hand %.1f | +8f hand %.1f" % (
                out_[0]["hand"][0], out_[0]["hand"][1].replace("_M", ""), out_[0]["lowerarm"][0], out_[0]["upperarm"][0], out_[1]["hand"][0], out_[2]["hand"][0]), flush=True)
        return
    for f in frames:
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
    # ---- face
    def face_add(f):
        e = env(f); b = beat(f) * max(e, 0.35 if f <= t_end else 0.0); o_ = outro(f); a = after(f)
        jaw = S["jaw"] * (0.35 * e + 0.65 * b); smile = S["smile"] * e + 0.45 * a; sq = S["squint"] * (0.7 * e + 0.3 * b)
        out = {"jawOpen": jaw, "mouthSmileLeft": smile, "mouthSmileRight": smile * 0.95, "mouthStretchLeft": 0.25 * b, "mouthStretchRight": 0.25 * b,
               "mouthUpperUpLeft": 0.3 * e, "mouthUpperUpRight": 0.3 * e, "mouthDimpleLeft": 0.35 * smile, "mouthDimpleRight": 0.35 * smile,
               "cheekSquintLeft": 0.75 * sq, "cheekSquintRight": 0.75 * sq, "eyeSquintLeft": sq, "eyeSquintRight": sq,
               "eyeBlinkLeft": 0.35 * e * (S["squint"] > 0.6), "eyeBlinkRight": 0.35 * e * (S["squint"] > 0.6),
               "browInnerUp": 0.25 * e, "browOuterUpLeft": 0.2 * e, "browOuterUpRight": 0.2 * e, "noseSneerLeft": 0.15 * b, "noseSneerRight": 0.15 * b}
        return {k_: v * o_ for k_, v in out.items()}
    names = set(face_add(f0).keys()); touched = 0
    for o in meshes:
        if not o.data.shape_keys: continue
        key = o.data.shape_keys
        if not key.animation_data or not key.animation_data.action: continue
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
    LOG.append(f"{var}_{tag} ({S['name']}, base {BASE[(var, tag)]}): onset {on - f0}f, hands={hands or 'planted'} legs={legs or 'base'}, face meshes {touched}")

order = [(v, t) for v in ("01", "02", "03", "04") for t in ("F", "M") if not ONLY or f"{v}_{t}" in ONLY]
arms = {}
for i, (var, tag) in enumerate(order):
    arms[(var, tag)] = import_character(tag, var, (i - (len(order) - 1) / 2) * 1.1)
cols = {key: f"EM_08_laugh_{key[0]}_{key[1]}" for key in arms}
for key, arm in arms.items():
    for other, name in cols.items(): vl.layer_collection.children[name].exclude = other != key
    author(arm, *key)
if PROBE:
    print("[PROBE] done", flush=True); sys.exit(0)
for name in cols.values(): vl.layer_collection.children[name].exclude = False
# align every action to start at frame 1 so all characters play over the same range
for arm in arms.values():
    acts = [arm.animation_data.action] + [o.data.shape_keys.animation_data.action for o in bpy.data.objects
            if o.type == "MESH" and o.parent == arm and o.data.shape_keys and o.data.shape_keys.animation_data and o.data.shape_keys.animation_data.action]
    shift = 1 - int(round(arm.animation_data.action.frame_range[0]))
    if shift:
        for act in acts:
            for c in fcurves_of(act):
                for kp in c.keyframe_points: kp.co[0] += shift
                c.update()
f0 = 1
sc.frame_start, sc.frame_end = f0, f0 + L - 1; sc.frame_set(f0 + 40)
vl.objects.active = list(arms.values())[-1]
bpy.ops.wm.save_as_mainfile(filepath=OUT_BLEND)
# ---- review renders
cam_data = bpy.data.cameras.new("C"); cam = bpy.data.objects.new("C", cam_data); sc.collection.objects.link(cam); sc.camera = cam
sc.render.engine = 'BLENDER_WORKBENCH'; sc.display.shading.light = 'STUDIO'; sc.display.shading.color_type = 'MATERIAL'
def shot(name, target, offset, lens, frame, w, h, only=None):
    sc.frame_set(frame); sc.render.resolution_x, sc.render.resolution_y = w, h
    for o in bpy.data.objects:
        if o.type == "MESH": o.hide_render = bool(only) and o.parent != only
    cam.location = target + offset; cam.rotation_euler = (target - cam.location).to_track_quat('-Z', 'Y').to_euler(); cam_data.lens = lens
    sc.render.filepath = f"{OUT}/{name}.png"; bpy.ops.render.render(write_still=True)
for (var, tag), arm in arms.items():
    fr = f0 + ONSET[(var, tag)] + 18; mw = arm.matrix_world; sc.frame_set(fr)
    chest = mw @ arm.pose.bones["spine_03"].head + Vector((0, 0, -0.12))
    shot(f"{var}_{tag}_front", chest, Vector((0, -2.6, 0.25)), 50, fr, 640, 760, arm)
    shot(f"{var}_{tag}_q34", chest, Vector((1.6, -1.9, 0.5)), 50, fr, 640, 760, arm)
    shot(f"{var}_{tag}_side", chest, Vector((-2.6, -0.2, 0.25)), 50, fr, 640, 760, arm)
    if any(a_ in ("cover", "chest") for a_ in HANDS.get((var, tag), {}).values()):
        head = mw @ arm.pose.bones["head"].head
        shot(f"{var}_{tag}_close", head + Vector((0, 0, -0.08)), Vector((0.35, -0.95, 0.1)), 70, fr, 700, 700, arm)
        shot(f"{var}_{tag}_mid", chest, Vector((1.6, -1.9, 0.5)), 50, f0 + ONSET[(var, tag)] + 4, 640, 760, arm)
if not ONLY:
    for fr in (f0 + 2, f0 + 22, f0 + 45, f0 + 80, f0 + 120):
        shot(f"row_f{fr}", Vector((0, 0, 0.55)), Vector((0.3, -9.5, 1.4)), 45, fr, 1800, 650)
for line in LOG: print("[EM08]", line, flush=True)
print("[EM08] saved", OUT_BLEND, flush=True)
