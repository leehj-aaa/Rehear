"""ACT_12 yawn one-shots for a bored listener: two styles x F/M, 180-frame loop-safe clips on a retimed listening loop.

  01 cover : yawns into a hand.   F: flat right hand across the mouth, chin lowered, turned slightly away.
                                  M: the thumb side of a loose left fist, head tipping back a little.
  02 bare  : no hand.             F: a small open yawn turned aside, shoulders rising with the breath, then resettles.
                                  M: a wide open yawn, head tipping back, shoulders lifting, shaken off after.

Same method as em08_laugh_build.py / act11_confusion_build.py: torso and head are layered on the base clip, hands are
placed with two-bone IK (planted on the lap unless they act), the face is added on top of the base clip's shape-key
curves. The mouth-covering hand reuses the two poses that EM_08 laugh 04 already proved against every listening pose.

blender -b --python act12_yawn_build.py -- [OUT_BLEND] [RENDER_DIR] [comma list of VAR_TAG to build]
"""
import bpy, math, os, sys
from mathutils import Vector, Matrix, Quaternion

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
base = r"D:\Github\ReHear\Assets\06_Animation\Clips"
OUT_BLEND = argv[0] if len(argv) > 0 else r"D:\Github\ReHear\_Blender\ACT_12_yawn_Review.blend"
OUT = argv[1] if len(argv) > 1 else r"D:\Github\ReHear\_Blender\Review\ACT_12_yawn"
ONLY = set(argv[2].split(",")) if len(argv) > 2 and argv[2] else None
os.makedirs(OUT, exist_ok=True)
L = 180
UP, FWD, LEFT = Vector((0, 0, 1)), Vector((0, -1, 0)), Vector((1, 0, 0))     # character space: faces -Y, its left is +X
NAME = {"01": "Cover", "02": "Bare"}
# the covering characters start from the listening poses EM_08 laugh 04 covers the mouth from
BASE = {("01", "F"): "AL_01_stable_attention", ("01", "M"): "CT_02_closed_comprehension",
        ("02", "F"): "BL_01_neutral_listening", ("02", "M"): "BL_01_neutral_listening"}
# on: onset frame | yawn: (attack, hold, release) of the yawn itself, in frames | jaw: peak jawOpen
# back: head pitch at the peak in degrees (negative tips the head back, positive lowers the chin)
# turn / tilt: head yaw and roll at the peak | chest: degrees the torso lifts with the breath | shrug: shoulder rise
# dip: degrees the head comes forward once the yawn is over | shake: a small head shake (start, cycles, period, degrees)
# slide: cm each resting hand slides along its thigh while resettling | hand: the covering hand
# In Unity a one-shot blends in over 1.2-1.5 s, so the eyes and the breath start at once and the open mouth comes later.
TUNE = {
    # polite: the hand is up before the mouth is fully open, chin down into it, eyes shut, two blinks after
    ("01", "F"): dict(on=8, yawn=(30, 20, 24), jaw=0.70, back=4.0, turn=5.0, tilt=3.0, chest=3.0, shrug=2.5, dip=2.0,
                      slide={}, hand="r"),
    # slower and bigger: head tips back behind the fist, shoulders lift, a long release
    ("01", "M"): dict(on=12, yawn=(36, 26, 30), jaw=0.85, back=-5.0, turn=-3.0, tilt=-2.0, chest=4.5, shrug=3.5, dip=3.0,
                      slide={}, hand="l"),
    # small and quick: turns her head aside instead of covering, shoulders rise and drop, then shifts in the seat
    ("02", "F"): dict(on=6, yawn=(28, 16, 22), jaw=0.50, back=-5.0, turn=9.0, tilt=4.0, chest=5.0, shrug=4.5, dip=2.5,
                      slide={"l": 2.5, "r": 2.5}, hand=None),
    # big and unguarded: the mouth opens wide, the head tips back and the shoulders lift, a long release, then he shakes it
    # off. (The first version held the yawn in behind closed lips; in the room that read as dozing, not as a yawn.)
    ("02", "M"): dict(on=10, yawn=(34, 28, 30), jaw=0.82, back=-8.0, turn=-6.0, tilt=-3.0, chest=6.0, shrug=4.0, dip=3.0,
                      slide={"l": 2.0}, shake=(104, 2, 12, 2.2), hand=None)}
# Mouth-covering hand (see em08_laugh_build.py). F: flat palm facing the mouth. M: thumb side of a loose fist, which
# keeps the left wrist within reach of every male listening pose during the cross-fade.
#   delay/attack: frames after the onset the hand starts / takes to arrive | down: cm lower, for the dropped jaw
COVER = {("01", "F"): dict(palm_tilt=0.0, dir_up=0.48, hint=(1.0, 0.30, -0.60), curl=7.0, reach=2.5, fwd=0.6, down=0.8, out=0.0,
                           delay=2, attack=22),
         ("01", "M"): dict(palm_tilt=105, dir_up=0.7, hint=(0.8, 0.4, -1.2), curl=32, reach=1.0, fwd=1.8, down=-2.2, out=0.0,
                           delay=6, attack=26)}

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
def twist_angle(q, axis): return 2.0 * math.atan2(Vector((q.x, q.y, q.z)).dot(axis), q.w)
def wrap(a):
    while a > math.pi: a -= 2 * math.pi
    while a < -math.pi: a += 2 * math.pi
    return a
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

def clip_name(var, tag): return f"ACT_12_Yawn_{var}_{tag}"                # the FBX file name, like ACT_10_Laugh_01_F

def import_character(tag, var, x):
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=os.path.join(base, "Female" if tag == "F" else "Male", BASE[(var, tag)] + "_" + tag + ".fbx"),
                             automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
    objs = [o for o in bpy.data.objects if o not in before]
    arm = next(o for o in objs if o.type == "ARMATURE"); arm.name = f"root_Yawn_{NAME[var]}_{tag}"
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
    curve = bpy.data.curves.new(clip_name(var, tag) + "_label", "FONT"); curve.body = f"YAWN {var} {NAME[var].upper()}  {tag}"; curve.align_x = "CENTER"; curve.size = .06
    text = bpy.data.objects.new(curve.name, curve); text.location = (x, 0, 1.42); text.rotation_euler = (math.pi / 2, 0, 0); col.objects.link(text)
    return arm

LOG = []
def calibrate(arm, f0):
    """Measure the lips and the geometry of both hands once, with this character's meshes evaluated."""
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
    Hm = pb["head"].matrix
    lipT = pb.get("lip.T") or pb.get("lip.T.L"); lipB = pb.get("lip.B") or pb.get("lip.B.L")
    m0 = (lipT.matrix.to_translation() + lipB.matrix.to_translation()) / 2 if lipT and lipB else Hm.to_translation() + Vector((0, -9, 1.5))
    m0.x = Hm.to_translation().x
    hit = cast(Vector((m0.x, m0.y - 40, m0.z)), Vector((0, 1, 0)), "Skin_Head") or m0
    cal["mouth_loc"] = Hm.inverted() @ hit
    cal["head_axes"] = [Hm.to_3x3().inverted() @ v for v in (UP, FWD, LEFT)]
    for s in ("l", "r"):
        hd = pb[f"hand_{s}"]; R = hd.matrix.to_3x3(); h = hd.matrix.to_translation()
        a = pb[f"middle_01_{s}"].matrix.to_translation() - h; b = pb[f"thumb_01_{s}"].matrix.to_translation() - h
        n = a.cross(b); n = n if s == "l" else -n                     # palm normal (thumb on the inner side)
        cal[f"kd_{s}"] = a.length
        cal[f"fd_{s}"] = R.inverted() @ a.normalized(); cal[f"pn_{s}"] = R.inverted() @ (n - a.normalized() * n.dot(a.normalized())).normalized()
        mid = pb[f"middle_01_{s}"]; q0 = mid.rotation_quaternion.copy(); tip0 = pb[f"middle_03_{s}"].matrix.to_translation()
        mid.rotation_quaternion = q0 @ Quaternion((0, 0, 1), math.radians(15)); vl.update()
        cal[f"flex_{s}"] = 1.0 if (pb[f"middle_03_{s}"].matrix.to_translation() - tip0).dot(n.normalized()) > 0 else -1.0
        mid.rotation_quaternion = q0; vl.update()
        lo = arm.data.bones[f"lowerarm_{s}"]; hb = arm.data.bones[f"hand_{s}"]
        cal[f"hand_axis_{s}"] = (hb.matrix_local.to_3x3().inverted() @ (hb.head_local - lo.head_local)).normalized()
        tw = sorted([bn for bn in arm.data.bones if bn.name.startswith("lowerarm_twist") and bn.name.endswith("_" + s)], key=lambda bn: (bn.head_local - hb.head_local).length)
        cal[f"twist_{s}"] = [(bn.name, (bn.matrix_local.to_3x3().inverted() @ (hb.head_local - lo.head_local)).normalized(), frac) for bn, frac in zip(tw, (0.7, 0.35))]
    LOG.append(f"  cal {arm.name}: mouth z {hit.z:.1f} y {hit.y:.1f} | head z {Hm.to_translation().z:.1f} | kd {cal['kd_r']:.1f} flex l/r {cal['flex_l']:+.0f}/{cal['flex_r']:+.0f}")
    return cal

def author(arm, var, tag):
    T = TUNE[(var, tag)]; suppressed = T.get("suppressed", False)
    act = arm.animation_data.action
    f0 = int(round(act.frame_range[0])); f1 = f0 + L - 1; on = f0 + T["on"]
    A, H, R_ = T["yawn"]; peak = on + A + H // 2; end = on + A + H + R_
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
                         "hand_l", "hand_r"] + fingers["l"] + fingers["r"] + twist_names
             if (b, "rotation_quaternion", 0) in fc]
    kidx = {b: key_index(fc[(b, "rotation_quaternion", 0)]) for b in bones}
    newq = {b: {} for b in bones}
    def outro(f): return ss((f1 - 3 - f) / 12.0)
    def yawn(f): return pulse(f, on, A, H, R_) * outro(f)                  # the yawn: jaw, head, eyes
    def breath(f): return pulse(f, f0 + 2, T["on"] + A - 2, H, R_ * 0.6) * outro(f)   # the breath starts at once and is let go sooner
    def after(f): return pulse(f, end - 8, 14, 16, 34) * outro(f)          # settling once it is over
    def shake(f):
        if "shake" not in T: return 0.0
        t0, cycles, period, deg = T["shake"]; x = (f - f0 - t0) / (cycles * period)
        return deg * math.sin(2 * math.pi * (f - f0 - t0) / period) * math.sin(math.pi * x) if 0.0 < x < 1.0 else 0.0
    side = T.get("hand"); cv = COVER.get((var, tag))
    def cover_env(f):
        return pulse(f, on + cv["delay"], cv["attack"], A + H - cv["delay"] - cv["attack"] + R_ * 0.35, 24.0) * outro(f) if cv else 0.0
    def pose_frame(f):
        sc.frame_set(f)
        y = yawn(f); b = breath(f); a = after(f)
        ref = {}
        for s in ("l", "r"):
            ref[f"hand_{s}"] = pbs[f"hand_{s}"].matrix.copy()
            ref[f"abend_{s}"] = bend_dir(arm, f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}")
            ref[f"hq_{s}"] = pbs[f"hand_{s}"].matrix_basis.to_quaternion()
            ref[f"thigh_dir_{s}"] = (pbs[f"calf_{s}"].matrix.to_translation() - pbs[f"thigh_{s}"].matrix.to_translation()).normalized()
            ref[f"thigh_{s}"] = pbs[f"thigh_{s}"].matrix.copy()
        # ---- torso / head (additive, world-space, each in the frame of its unmoved parent)
        torso = -T["chest"] * b + 1.6 * a                                    # the chest lifts with the breath, sinks a little after
        tremor = 0.5 * math.sin(2 * math.pi * (f - f0) / 9.0) * ss((y - 0.85) / 0.15)   # the strain at the top of a yawn
        pitch = T["back"] * y + T["dip"] * a + tremor - 0.5 * torso
        yaw = T["turn"] * (0.35 * b + 0.65 * y) + shake(f) * outro(f)
        roll = T["tilt"] * (0.4 * b + 0.6 * y)
        worlds = {"head": rot('Z', yaw) @ rot('X', pitch) @ rot('Y', roll), "neck_01": rot('Z', yaw * 0.3) @ rot('X', pitch * 0.35) @ rot('Y', roll * 0.3),
                  "spine_01": rot('X', torso * 0.35), "spine_02": rot('X', torso * 0.35), "spine_03": rot('X', torso * 0.30)}
        sh = T["shrug"] * (0.75 * b + 0.25 * y) - 1.0 * a                    # shoulders rise with the breath and drop below where they were
        worlds["clavicle_l"] = rot('Y', -sh); worlds["clavicle_r"] = rot('Y', sh)
        for bn, D in worlds.items(): rotate_about_head(pbs[bn], D)
        vl.update()
        # ---- arms: every hand is IK-placed; planted on the lap unless it covers the mouth
        for s in ("l", "r"):
            own = LEFT * (1.0 if s == "l" else -1.0)
            base_m = ref[f"hand_{s}"]
            near = min(("l", "r"), key=lambda u: (base_m.to_translation() - (ref[f"thigh_{u}"].to_translation() + ref[f"thigh_dir_{u}"] * 28.0)).length)
            base_pos = base_m.to_translation(); base_q = base_m.to_quaternion()
            tgt_pos, tgt_q, pole = base_pos + ref[f"thigh_dir_{near}"] * (-T["slide"].get(s, 0.0) * a), base_q, ref[f"abend_{s}"]
            p = cover_env(f) if s == side else 0.0
            if p > 0.0005:
                M = pbs["head"].matrix; R = M.to_3x3(); U, F_, Lf = [(R @ v).normalized() for v in cal["head_axes"]]
                anchor = M @ cal["mouth_loc"]; own_w = Lf * (1.0 if s == "l" else -1.0)
                direction = (U * cv["dir_up"] - own_w * 0.88).normalized()    # fingers lie across the mouth, slightly upward
                wrist = anchor + F_ * (3.0 + cv["fwd"]) - U * (1.2 + cv["down"]) + own_w * cv["out"] - direction * (cal[f"kd_{s}"] + cv["reach"])
                hint = own * cv["hint"][0] + FWD * cv["hint"][1] + UP * cv["hint"][2]
                tilt = math.radians(cv["palm_tilt"]); palm = -F_ * math.cos(tilt) - U * math.sin(tilt)
                R_t = frame3(direction, palm) @ frame3(cal[f"fd_{s}"], cal[f"pn_{s}"]).transposed()
                tgt_pos = base_pos.lerp(wrist, p) + FWD * (7.0 * math.sin(math.pi * p))   # arc out in front of the body
                tgt_q = base_q.slerp(R_t.to_quaternion(), p)
                pole = ref[f"abend_{s}"].lerp(hint.normalized(), p)
            two_bone_ik(arm, f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}", tgt_pos, pole)
            set_world_rot(pbs[f"hand_{s}"], tgt_q); vl.update()
            # forearm twist follows the wrist so the forearm does not candy-wrap
            d_tw = wrap(twist_angle(pbs[f"hand_{s}"].matrix_basis.to_quaternion(), cal[f"hand_axis_{s}"]) - twist_angle(ref[f"hq_{s}"], cal[f"hand_axis_{s}"]))
            for name, axis, frac in cal[f"twist_{s}"]:
                tb = pbs[name]; tb.rotation_quaternion = tb.rotation_quaternion @ Quaternion(axis, frac * d_tw)
            if p > 0.0005:
                # bring the fingers together: align index/ring/pinky with the middle finger inside the palm plane
                vl.update()
                n_w = (pbs[f"hand_{s}"].matrix.to_3x3() @ cal[f"pn_{s}"]).normalized()
                def fdir(name): return (pbs[f"{name}_02_{s}"].matrix.to_translation() - pbs[f"{name}_01_{s}"].matrix.to_translation()).normalized()
                dm = fdir("middle"); dm_p = (dm - n_w * dm.dot(n_w)).normalized()
                for name in ("index", "ring", "pinky"):
                    d = fdir(name); d_p = (d - n_w * d.dot(n_w)).normalized()
                    ang = math.atan2(n_w.dot(d_p.cross(dm_p)), d_p.dot(dm_p))
                    rotate_about_head(pbs[f"{name}_01_{s}"], Matrix.Rotation(ang * 0.9 * p, 3, n_w))
                for name in ("index", "middle", "ring", "pinky"):
                    for seg in ("01", "02"):
                        pb = pbs[f"{name}_{seg}_{s}"]; pb.rotation_quaternion = pb.rotation_quaternion @ Quaternion((0, 0, 1), math.radians(cal[f"flex_{s}"] * cv["curl"] * p))
        vl.update()
    gap = None
    for f in range(f0, f1 + 1):
        pose_frame(f)
        for bn in bones: newq[bn][f] = pbs[bn].matrix_basis.to_quaternion()
        if side and f == peak:                                              # how far the knuckles sit in front of the lips
            M = pbs["head"].matrix; mouth = M @ cal["mouth_loc"]; F_ = (M.to_3x3() @ cal["head_axes"][1]).normalized()
            k = pbs[f"middle_01_{side}"].matrix.to_translation()
            gap = ((k - mouth).dot(F_), (k - mouth - F_ * (k - mouth).dot(F_)).length)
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
    a_, b_ = ("Left", "Right") if T["tilt"] >= 0 else ("Right", "Left")    # the side the head tilts to works a little harder
    def blinks(f, centres): return max(0.0, *(1.0 - abs(f - c) / 3.5 for c in centres))
    def face_add(f):
        y = yawn(f); b = breath(f); a = after(f)
        rise = b * (1.0 - y)                                               # the breath before the mouth opens: heavy lids, lifted brows
        top = ss((y - 0.45) / 0.45)                                        # the squeezed top of the yawn
        shut = ss((y - 0.25) / 0.45)
        wet = blinks(f, (end + 4, end + 16)) * outro(f)                    # two slow blinks to clear the eyes
        out = {"eyeBlinkLeft": 0.30 * rise + 0.92 * shut + 0.9 * wet, "eyeBlinkRight": 0.30 * rise + 0.92 * shut + 0.9 * wet,
               "browInnerUp": 0.45 * rise + 0.15 * top + 0.20 * a, f"browDown{a_}": 0.42 * top, f"browDown{b_}": 0.34 * top,
               "browOuterUpLeft": 0.12 * a, "browOuterUpRight": 0.12 * a,
               "eyeSquintLeft": 0.55 * y + 0.18 * a, "eyeSquintRight": 0.55 * y + 0.18 * a,
               "cheekSquintLeft": 0.45 * top, "cheekSquintRight": 0.45 * top,
               f"noseSneer{a_}": 0.32 * top, f"noseSneer{b_}": 0.26 * top,
               "mouthSmileLeft": -0.7 * max(y, b * 0.6), "mouthSmileRight": -0.7 * max(y, b * 0.6)}
        if suppressed:
            out.update({"jawOpen": T["jaw"] * y, "mouthClose": T["jaw"] * y, "jawForward": 0.15 * y,       # the jaw drops, the lips stay shut
                        "mouthPressLeft": 0.45 * y, "mouthPressRight": 0.45 * y,
                        "mouthRollLower": 0.25 * y, "mouthRollUpper": 0.22 * y, "cheekPuff": 0.30 * top,
                        "mouthFrownLeft": 0.22 * y, "mouthFrownRight": 0.22 * y, "browInnerUp": 0.45 * rise + 0.40 * top + 0.20 * a,
                        f"noseSneer{a_}": 0.50 * y, f"noseSneer{b_}": 0.44 * y,                    # the nostrils take the air
                        "mouthPucker": 0.30 * a, "mouthFunnel": 0.12 * a})                         # blows it out afterwards
        else:
            jaw = T["jaw"] * (y ** 1.25)
            out.update({"jawOpen": jaw, "mouthFunnel": 0.38 * y * (1.0 - 0.4 * top), "mouthStretchLeft": 0.26 * top, "mouthStretchRight": 0.26 * top,
                        "mouthLowerDownLeft": 0.22 * y, "mouthLowerDownRight": 0.22 * y, "mouthUpperUpLeft": 0.14 * top, "mouthUpperUpRight": 0.14 * top,
                        "mouthPressLeft": 0.30 * a, "mouthPressRight": 0.30 * a, "mouthRollLower": 0.14 * a})   # closes and presses the lips after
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
    LOG.append(f"{clip_name(var, tag)} (base {BASE[(var, tag)]}): onset {T['on']}f, yawn {T['yaw'] if False else T['yawn']}, peak frame {peak - f0 + 1}, over by frame {end - f0 + 1}, "
               f"hand={side or 'planted'}" + (f" knuckles {gap[0]:.1f} cm in front of the lips, {gap[1]:.1f} cm off centre" if gap else "") + f", face meshes {touched}")
    return peak - f0

order = [(v, t) for v in ("01", "02") for t in ("F", "M") if not ONLY or f"{v}_{t}" in ONLY]
arms = {}; peaks = {}
for i, (var, tag) in enumerate(order):
    arms[(var, tag)] = import_character(tag, var, (i - (len(order) - 1) / 2) * 1.1)
cols = {key: clip_name(*key) for key in arms}
for key, arm in arms.items():
    for other, name in cols.items(): vl.layer_collection.children[name].exclude = other != key
    peaks[key] = author(arm, *key)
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
sc.frame_start, sc.frame_end = f0, f0 + L - 1; sc.frame_set(f0 + 50)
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
    fr = f0 + peaks[(var, tag)]; mw = arm.matrix_world; sc.frame_set(fr)
    chest = mw @ arm.pose.bones["spine_03"].head + Vector((0, 0, -0.10)); head = mw @ arm.pose.bones["head"].head
    stem = f"{NAME[var]}_{tag}"
    shot(f"{stem}_q34", chest, Vector((1.5, -1.9, 0.45)), 50, fr, 560, 660, arm)
    shot(f"{stem}_side", chest, Vector((-2.6, -0.2, 0.2)), 50, fr, 560, 660, arm)
    shot(f"{stem}_face", head + Vector((0, 0, 0.04)), Vector((0.12, -0.85, 0.02)), 85, fr, 520, 520, arm)
    shot(f"{stem}_face_side", head + Vector((0, 0, 0.02)), Vector((-0.85, -0.25, 0.02)), 85, fr, 520, 520, arm)
for fr in (f0, f0 + 20, f0 + 45, f0 + 62, f0 + 85, f0 + 110, f0 + 150):
    shot(f"row_f{fr:03d}", Vector((0, 0, 0.72)), Vector((0.2, -7.2, 1.0)), 60, fr, 1700, 620)
sc.frame_set(f0 + 50)
for line in LOG: print("[ACT12]", line, flush=True)
print("[ACT12] saved", OUT_BLEND, flush=True)
