"""Performance layer for the 18 nod/listening characters in ReHear_Nods_Compare.blend.

Escalating richness:  CT_01 understanding  <  AL_01 agreement  <  EM_01 approval.
  CT_01  varied head work (slow deep nod, "I see" dip, anticipation nod, double nods, slide/speaker looks),
         light torso life, tiny hand adjustments, small "aha" / brow / soft-smile expressions.
  AL_01  stronger nod series carried by the upper body and lean-in beats, shoulders open.  NO hand gestures.
         Brow flashes, "fair point" lips, one-sided and warm smiles.
  EM_01  full agreement: nod series + deep nods, lean-in and settle, open-palm hand gestures (one hand at a time),
         the richest face: broad / eye / nose-scrunch / parted-lip smiles, brow flashes, affirming blinks.

How it stays natural
  * every nod is planned with jittered period, size and spacing, a small chin lift in, damped repeats, its own
    slight turn/tilt; neck and chest trail the head; the head stays level while the torso leans
  * where the original clip already nods, the added nod is attenuated (never a nod on top of a nod)
  * wrists are IK-planted where the original clip rests them, raised onto the lap surface where the clip had
    them inside the thigh; gestures lift off from that pose
  * expressions come from a palette shuffled per character (eyes, brows, mouth, nose), soft-added on the clip's own

Additive on the baked loop clips; every added value is zero at the first and last frame so the loops stay seamless.
Always authored on the pristine actions in Backups/ReHear_Nods_Compare_before_layer.blend, so it is re-runnable.
Runs inside the open file (bpy): set GROUPS / SAVE in the exec globals.
"""
import bpy, math, time, random
from mathutils import Vector, Matrix, Quaternion
from mathutils.bvhtree import BVHTree

GROUPS = tuple(globals().get("GROUPS", ("CT_01", "AL_01", "EM_01")))
SAVE = bool(globals().get("SAVE", False))
BACKUP = r"D:\Github\ReHear\_Blender\Backups\ReHear_Nods_Compare_before_layer.blend"   # pristine actions (restored before authoring)
sc = bpy.context.scene
LOG = []
T0 = time.time()
XA, YA, ZA = Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1))
UP = ZA                                   # characters face -Y; world +X is the character's left

# ------------------------------------------------------------------ envelopes
def ss(x):
    x = max(0.0, min(1.0, x)); return x * x * (3 - 2 * x)
def pulse(f, start, attack, hold, release):
    if f < start: return 0.0
    if f < start + attack: return ss((f - start) / attack)
    if f < start + attack + hold: return 1.0
    return 1.0 - ss((f - start - attack - hold) / release)
def window(f, start, length, fade):
    return min(ss((f - start) / fade), ss((start + length - f) / fade), 1.0) if start <= f <= start + length else 0.0
def halfsine(f, s, P, A):
    return A * math.sin(math.pi * (f - s) / P) if s <= f <= s + P else 0.0
def rot(axis, deg): return Matrix.Rotation(math.radians(deg), 3, axis)

def nshape(u):
    """One nod: quick chin-down (38% of the period), slower eased return."""
    if u <= 0.0 or u >= 1.0: return 0.0
    return ss(u / 0.38) if u < 0.38 else 1.0 - ss((u - 0.38) / 0.62)
def dshape(u):
    """One slow emphatic nod with a short hold at the bottom."""
    if u <= 0.0 or u >= 1.0: return 0.0
    return ss(u / 0.42) if u < 0.42 else (1.0 if u < 0.52 else 1.0 - ss((u - 0.52) / 0.48))
SERIES = {"double": (1.0, 0.62), "triple": (1.0, 0.65, 0.42), "quad": (1.0, 0.62, 0.42, 0.30)}   # damped, never bobble-head
def nod_span(kind, P):
    if kind in SERIES:
        n = len(SERIES[kind]); return int(sum(P * (1.0 - 0.07 * i) for i in range(n)) * 1.15) + 4 * n + 26
    return {"deep": P, "dip": min(P, 10) + 32, "anticip": P + 7, "slowlong": P + 44}[kind]
def nod_plan(kind, s, P, A, rng):
    """f -> degrees for one nod moment.  Period, size and spacing of every nod are jittered (no two nods are
    alike, nothing lands on a fixed beat); a small chin lift leads in and the head rides a touch low until it is over."""
    parts, low, lift = [], None, None
    if kind in SERIES:
        t = s
        for i, a in enumerate(SERIES[kind]):
            Pi = P * (1.0 - 0.07 * i) * rng.uniform(0.9, 1.15)
            parts.append((t, Pi, A * a * rng.uniform(0.86, 1.12), nshape))
            t += Pi + (rng.uniform(1.5, 4.0) if rng.random() < 0.35 else 0.0)
        low = (s + 2, 10, max(0.0, t - s - 10), 22, 0.12 * A); lift = (s - 6, 8, -0.10 * A)
    elif kind == "deep":     parts.append((s, P, A, dshape)); lift = (s - 6, 8, -0.10 * A)
    elif kind == "anticip":  parts.append((s + 7, P, A, dshape)); lift = (s, 9, -0.25 * A)
    elif kind == "dip":      low = (s, 10, min(P, 10), 22, A)                       # chin down briefly: "I see"
    elif kind == "slowlong": low = (s, 16, P, 28, A)
    else: raise ValueError(kind)
    def value(f):
        v = sum(a * shape((f - t) / Pi) for t, Pi, a, shape in parts)
        if low: v += low[4] * pulse(f, low[0], low[1], low[2], low[3])
        if lift: v += halfsine(f, lift[0], lift[1], lift[2])
        return v
    return value
def smooth(a):
    return [a[0]] + [0.25 * a[i - 1] + 0.5 * a[i] + 0.25 * a[i + 1] for i in range(1, len(a) - 1)] + [a[-1]]

# ------------------------------------------------------------------ action helpers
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
    layer = action.layers.new("Layer"); strip = layer.strips.new(type='KEYFRAME')
    return strip.channelbag(slot, ensure=True)
def write_dense(curve, f0, values):
    pts = curve.keyframe_points; pts.clear(); pts.add(len(values))
    flat = []
    for i, v in enumerate(values): flat += [f0 + i, v]
    pts.foreach_set("co", flat)
    for p in pts: p.interpolation = 'LINEAR'
    curve.update()

def rig_actions(arm):
    """(owner animation_data, action) for the rig and its meshes' shape keys."""
    out = [(arm.animation_data, arm.animation_data.action)]
    for o in bpy.data.objects:
        if o.type == "MESH" and o.parent == arm and o.data.shape_keys:
            ad = o.data.shape_keys.animation_data
            if ad and ad.action: out.append((ad, ad.action))
    return out

def restore_from_backup(names):
    """Swap every action used by these rigs for the pristine copy in BACKUP (all users re-pointed), so the
    layer is always authored on the original clip, however many times it runs."""
    wanted = {}
    for name in names:
        for ad, act in rig_actions(bpy.data.objects[name]): wanted[act.name] = act
    for old in wanted.values(): old.name = "OLD_" + old.name
    with bpy.data.libraries.load(BACKUP, link=False) as (src, dst):
        missing = [n for n in wanted if n not in src.actions]
        if missing: raise RuntimeError(f"backup lacks actions: {missing[:5]}")
        dst.actions = list(wanted)
    fresh = {a.name: a for a in dst.actions}
    owners = [o.animation_data for o in bpy.data.objects if o.animation_data] + [k.animation_data for k in bpy.data.shape_keys if k.animation_data]
    for ad in owners:
        if ad.action and ad.action.name.startswith("OLD_") and ad.action.name[4:] in fresh:
            new = fresh[ad.action.name[4:]]; ad.action = new
            if new.slots: ad.action_slot = new.slots[0]
    for old in wanted.values():
        if old.users: LOG.append(f"warning: {old.name} still has {old.users} users")
        bpy.data.actions.remove(old)
    return len(fresh)

# ------------------------------------------------------------------ styles
GROUP = {
    "CT_01": dict(body_nod=0.12, sway=0.7, breath=0.6, shoulders=0.6, micro=0.8, nod_scale=0.80, lean=0.8),
    "AL_01": dict(body_nod=0.25, sway=0.9, breath=0.7, shoulders=1.2, micro=1.0, nod_scale=0.75, lean=0.8),
    "EM_01": dict(body_nod=0.35, sway=1.0, breath=0.8, shoulders=1.6, micro=1.1, nod_scale=0.80, lean=0.8),
}
# Positive facial expressions (ARKit shape keys): weights, (attack, hold, release) frames, lead vs the nod start.
# "@S" / "@W" = the character's strong / weak side (Left or Right, from the rig's `side`).
def LR(name, v, w=None): return {name + "Left": v, name + "Right": v if w is None else w}
EXPR = {
    "soft_smile":     ({**LR("mouthSmile", .45, .42), **LR("mouthDimple", .15), **LR("cheekSquint", .18), **LR("eyeSquint", .08)}, (14, 30, 36), 0),
    "broad_smile":    ({**LR("mouthSmile", .75, .72), **LR("cheekSquint", .45), **LR("eyeSquint", .25), **LR("noseSneer", .10), **LR("mouthUpperUp", .10),
                        **LR("mouthDimple", .20), "jawOpen": .06, "browInnerUp": .10}, (12, 34, 40), 0),
    "lip_part_smile": ({**LR("mouthSmile", .55), **LR("mouthLowerDown", .10), **LR("cheekSquint", .25), **LR("eyeSquint", .12), "jawOpen": .10}, (12, 24, 30), 2),
    "asym_smile":     ({"mouthSmile@S": .55, "mouthSmile@W": .25, "mouthDimple@S": .20, "cheekSquint@S": .28, "cheekSquint@W": .10, "eyeSquint@S": .14,
                        "mouth@S": .08}, (12, 26, 32), 0),
    "eye_smile":      ({**LR("eyeSquint", .35), **LR("cheekSquint", .40), **LR("mouthSmile", .30), **LR("noseSneer", .06)}, (14, 36, 40), 2),
    "nose_scrunch":   ({**LR("noseSneer", .30), **LR("cheekSquint", .35), **LR("eyeSquint", .25), **LR("mouthSmile", .50), **LR("mouthUpperUp", .12)}, (8, 12, 22), 4),
    "brow_flash":     ({"browInnerUp": .45, **LR("browOuterUp", .50), **LR("eyeWide", .22), **LR("mouthSmile", .20)}, (6, 8, 16), -5),
    "one_brow":       ({"browOuterUp@S": .55, "browOuterUp@W": .12, "browInnerUp": .20, "mouthSmile@S": .30, "mouthSmile@W": .15, "eyeSquint@W": .10}, (8, 14, 20), -3),
    "impressed":      ({**LR("mouthPress", .35), "mouthShrugLower": .40, "mouthShrugUpper": .15, **LR("browOuterUp", .35), "browInnerUp": .25,
                        **LR("mouthSmile", .20)}, (10, 20, 26), 0),                                   # "yeah, fair point" lips + raised brows
    "aha":            ({**LR("eyeWide", .30), "browInnerUp": .35, **LR("browOuterUp", .30), "jawOpen": .08, **LR("mouthSmile", .25)}, (7, 10, 22), -6),
    "slow_blink":     ({**LR("eyeBlink", .90), **LR("mouthSmile", .15), **LR("cheekSquint", .10)}, (4, 4, 7), 3),     # affirming blink on the down-stroke
}
QUICK = ("brow_flash", "slow_blink", "aha", "one_brow")
IDLE = ("soft_smile", "eye_smile", "one_brow", "slow_blink", "asym_smile")
FACE_STYLE = {   # gain = expression strength, overlay = chance of a second quick expression on a nod, idle = chance of one between nods
    "CT_01": dict(base_smile=0.03, base_brow=0.03, gain=0.60, overlay=0.25, idle=0.5,
                  palette=["aha", "brow_flash", "soft_smile", "slow_blink", "impressed", "one_brow", "eye_smile"]),
    "AL_01": dict(base_smile=0.10, base_brow=0.05, gain=0.85, overlay=0.6, idle=0.75,
                  palette=["brow_flash", "soft_smile", "impressed", "asym_smile", "eye_smile", "broad_smile", "one_brow", "lip_part_smile"]),
    "EM_01": dict(base_smile=0.22, base_brow=0.07, gain=1.00, overlay=1.0, idle=1.0,
                  palette=["broad_smile", "eye_smile", "nose_scrunch", "lip_part_smile", "asym_smile", "impressed", "brow_flash", "soft_smile"]),
}
GEST_TIMING = {"open": (14, 28, 28), "lift": (12, 20, 24), "point": (12, 24, 26), "adjust": (8, 6, 16)}
def G(hand, kind, frac, strength=0.7):
    return dict(hand=hand, kind=kind, frac=frac, strength=strength)
# nods: (frac, kind, amplitude deg, period frames) | looks: (frac, yaw deg, attack, hold, release, pitch deg)
# tilt: (frac, length frac, roll deg) | leans: (frac, deg, attack, hold, release) | gestures: G(hand, kind, frac, strength)
RIGS = {
    # ---------------- CT_01 understanding
    "CT_01_comprehension_nod_M": dict(side=+1, nods=[(0.18, "anticip", 7.0, 22), (0.62, "double", 4.5, 13)], looks=[],
        tilt=[(0.15, 0.35, 2.5)], leans=[(0.16, 2.0, 16, 30, 40)], gestures=[G("r", "adjust", 0.55, 0.8)]),
    "CT_01_comprehension_nod_F": dict(side=-1, nods=[(0.12, "deep", 7.5, 26), (0.42, "dip", 5.0, 14), (0.74, "double", 4.5, 14)], looks=[],
        tilt=[(0.38, 0.30, 3.0)], leans=[(0.10, 2.5, 18, 40, 50), (0.70, 1.5, 14, 30, 40)], gestures=[G("l", "adjust", 0.30, 0.7), G("r", "adjust", 0.80, 0.6)]),
    "CT_01_slide_speaker_tracking_M": dict(side=-1, nods=[(0.46, "double", 4.0, 12), (0.80, "deep", 5.0, 16)],
        looks=[(0.10, -12.0, 14, 40, 16, -1.5), (0.62, -8.0, 10, 20, 14, -1.0)], tilt=[(0.50, 0.25, 2.0)], leans=[], gestures=[G("r", "adjust", 0.35, 0.7)]),
    "CT_01_slide_speaker_tracking_F": dict(side=+1, nods=[(0.33, "double", 4.5, 13), (0.68, "anticip", 6.0, 20)],
        looks=[(0.08, 13.0, 16, 60, 18, -1.5), (0.50, 9.0, 12, 36, 16, -1.0), (0.82, 6.0, 10, 18, 14, 0.0)], tilt=[], leans=[(0.30, 2.0, 16, 50, 50)],
        gestures=[G("l", "adjust", 0.42, 0.7), G("r", "adjust", 0.75, 0.6)]),
    "CT_01_stable_comprehension_M": dict(side=+1, nods=[(0.25, "dip", 4.5, 12), (0.65, "double", 3.5, 12)], looks=[],
        tilt=[(0.10, 0.60, 2.5)], leans=[(0.20, 1.8, 20, 50, 50)], gestures=[G("l", "adjust", 0.50, 0.6)]),
    "CT_01_stable_comprehension_F": dict(side=-1, nods=[(0.15, "double", 3.5, 13), (0.45, "slowlong", 5.0, 16), (0.78, "deep", 5.0, 20)], looks=[],
        tilt=[(0.35, 0.40, 3.0)], leans=[(0.40, 2.5, 24, 60, 60)], gestures=[G("r", "adjust", 0.25, 0.6), G("l", "adjust", 0.68, 0.7)]),
    # ---------------- AL_01 agreement (no hand gestures: the agreement is in the nods and the upper body)
    "AL_01_agreement_nod_F": dict(side=+1, nods=[(0.12, "triple", 10.0, 14), (0.60, "double", 8.0, 14)], looks=[],
        tilt=[(0.55, 0.30, 2.5)], leans=[(0.10, 4.5, 14, 36, 40), (0.58, 3.0, 12, 24, 36)], gestures=[]),
    "AL_01_agreement_nod_M": dict(side=-1, nods=[(0.08, "triple", 10.5, 15), (0.40, "deep", 9.0, 22), (0.66, "quad", 8.0, 13)], looks=[],
        tilt=[(0.38, 0.25, 2.5)], leans=[(0.07, 5.0, 14, 50, 44), (0.64, 4.0, 12, 44, 44)],
        gestures=[]),
    "AL_01_active_following_F": dict(side=-1, nods=[(0.10, "double", 7.5, 13), (0.38, "double", 8.0, 13), (0.70, "triple", 7.0, 12)],
        looks=[(0.36, -6.0, 10, 20, 12, 0.0)], tilt=[], leans=[(0.08, 4.0, 16, 110, 40)], gestures=[]),
    "AL_01_active_following_M": dict(side=+1, nods=[(0.08, "double", 8.0, 14), (0.30, "deep", 9.0, 22), (0.52, "double", 8.0, 13), (0.76, "triple", 7.5, 13)],
        looks=[(0.28, 7.0, 12, 30, 14, 0.0), (0.60, -5.0, 10, 20, 12, 0.0)], tilt=[], leans=[(0.06, 4.5, 18, 120, 50), (0.72, 3.5, 12, 50, 44)],
        gestures=[]),
    "AL_01_stable_attention_F": dict(side=+1, nods=[(0.20, "deep", 7.5, 20), (0.62, "double", 6.5, 13)], looks=[],
        tilt=[(0.10, 0.50, 2.5)], leans=[(0.18, 3.0, 16, 40, 40)], gestures=[]),
    "AL_01_stable_attention_M": dict(side=-1, nods=[(0.14, "double", 7.0, 14), (0.42, "deep", 8.5, 22), (0.72, "triple", 6.5, 13)], looks=[],
        tilt=[(0.60, 0.30, 3.0)], leans=[(0.40, 3.5, 16, 50, 46)], gestures=[]),
    # ---------------- EM_01 approval (hand gestures one hand at a time - never both hands up)
    "EM_01_soft_approval_nod_F": dict(side=+1, nods=[(0.08, "triple", 12.0, 15), (0.36, "deep", 11.0, 24), (0.56, "quad", 10.0, 14), (0.82, "double", 9.0, 14)], looks=[],
        tilt=[(0.34, 0.20, 3.0)], leans=[(0.06, 6.0, 16, 60, 50), (0.24, -2.5, 20, 40, 60), (0.54, 5.0, 14, 70, 50)],
        gestures=[G("r", "open", 0.09, 0.85), G("l", "adjust", 0.40, 0.8), G("r", "open", 0.57, 0.8), G("r", "adjust", 0.84, 0.7)]),
    "EM_01_soft_approval_nod_M_V4": dict(side=-1, nods=[(0.07, "quad", 11.5, 14), (0.34, "triple", 11.0, 15), (0.60, "deep", 12.0, 26), (0.80, "double", 9.0, 14)], looks=[],
        tilt=[(0.46, 0.20, -2.5)], leans=[(0.05, 6.5, 16, 56, 50), (0.32, 5.0, 14, 60, 50), (0.58, 4.0, 14, 50, 50)],
        gestures=[G("r", "open", 0.08, 0.85), G("l", "open", 0.35, 0.75), G("r", "lift", 0.61, 0.6), G("r", "adjust", 0.82, 0.7)]),
    "EM_01_approving_smile_F": dict(side=-1, nods=[(0.12, "double", 9.5, 14), (0.40, "triple", 10.5, 14), (0.70, "deep", 11.0, 24), (0.86, "double", 8.0, 13)], looks=[],
        tilt=[(0.08, 0.50, 3.5), (0.66, 0.25, -2.5)], leans=[(0.10, 4.5, 16, 50, 50), (0.38, 6.0, 14, 70, 50)],
        gestures=[G("l", "adjust", 0.14, 0.8), G("r", "open", 0.41, 0.85), G("l", "open", 0.71, 0.75), G("r", "adjust", 0.88, 0.6)]),
    "EM_01_approving_smile_M": dict(side=+1, nods=[(0.10, "triple", 10.5, 14), (0.44, "deep", 12.0, 26), (0.64, "quad", 9.5, 13), (0.86, "deep", 8.0, 18)], looks=[],
        tilt=[(0.30, 0.40, 3.0)], leans=[(0.08, 5.5, 16, 50, 50), (0.42, 6.5, 14, 80, 50)],
        gestures=[G("r", "open", 0.11, 0.85), G("l", "open", 0.45, 0.8), G("r", "lift", 0.66, 0.6), G("l", "adjust", 0.80, 0.8)]),
    "EM_01_positive_monitoring_F": dict(side=+1, nods=[(0.10, "double", 8.0, 14), (0.33, "triple", 10.0, 14), (0.58, "deep", 11.0, 24), (0.80, "double", 8.5, 13)],
        looks=[(0.20, 6.0, 12, 30, 14, 0.0)], tilt=[(0.55, 0.25, 3.0)], leans=[(0.30, 5.0, 16, 70, 50), (0.78, 3.5, 12, 40, 44)],
        gestures=[G("r", "adjust", 0.12, 0.8), G("l", "open", 0.34, 0.75), G("l", "adjust", 0.60, 0.8), G("r", "lift", 0.81, 0.55)]),
    "EM_01_positive_monitoring_M": dict(side=-1, nods=[(0.08, "deep", 10.0, 24), (0.30, "quad", 9.5, 13), (0.55, "double", 9.0, 14), (0.76, "triple", 10.0, 14)],
        looks=[(0.42, -6.0, 12, 26, 14, 0.0)], tilt=[], leans=[(0.06, 4.5, 16, 60, 50), (0.53, 5.5, 14, 60, 50)],
        gestures=[G("l", "adjust", 0.10, 0.8), G("l", "open", 0.31, 0.75), G("r", "open", 0.56, 0.7), G("r", "adjust", 0.78, 0.7)]),
}
FINGERS = ("index", "middle", "ring", "pinky")
FINGER_W = {"index": 1.0, "middle": 0.9, "ring": 0.8, "pinky": 0.8}
SEG_W = {1: 0.6, 2: 1.0, 3: 0.7}

# ------------------------------------------------------------------ rig context (manual FK, no depsgraph)
class Rig:
    def __init__(self, arm):
        self.arm = arm; self.act = arm.animation_data.action
        self.f0, self.f1 = (int(round(v)) for v in self.act.frame_range); self.L = self.f1 - self.f0
        self.fc = {}
        for c in fcurves_of(self.act):
            if c.data_path.startswith("pose.bones"):
                self.fc[(c.data_path.split('"')[1], c.data_path.rsplit(".", 1)[1], c.array_index)] = c
        need = {"head", "neck_01", "neck_02"} | {f"spine_0{i}" for i in range(1, 6)}
        for s in ("r", "l"):
            need |= {f"clavicle_{s}", f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}", f"thigh_{s}", f"calf_{s}", f"thumb_02_{s}", f"thumb_03_{s}"}
            need |= {f"{n}_{i:02d}_{s}" for n in FINGERS for i in (1, 2, 3)}
        bones = arm.data.bones; full = set()
        for n in need:
            b = bones[n]
            while b is not None: full.add(b.name); b = b.parent
        def depth(n):
            d = 0; b = bones[n]
            while b.parent: d += 1; b = b.parent
            return d
        self.order = sorted(full, key=depth)
        self.parent = {n: (bones[n].parent.name if bones[n].parent else None) for n in self.order}
        self.offset = {n: (bones[n].parent.matrix_local.inverted() @ bones[n].matrix_local if bones[n].parent else bones[n].matrix_local.copy()) for n in self.order}
        # per-frame basis of every bone in the chain
        self.loc, self.quat, self.scl = {}, {}, {}
        for n in self.order:
            L_, Q_, S_ = [], [], []
            for f in range(self.f0, self.f1 + 1):
                L_.append(Vector([self.fc[(n, "location", i)].evaluate(f) if (n, "location", i) in self.fc else 0.0 for i in range(3)]))
                Q_.append(Quaternion([self.fc[(n, "rotation_quaternion", i)].evaluate(f) if (n, "rotation_quaternion", i) in self.fc else (1.0 if i == 0 else 0.0) for i in range(4)]))
                S_.append(Vector([self.fc[(n, "scale", i)].evaluate(f) if (n, "scale", i) in self.fc else 1.0 for i in range(3)]))
            self.loc[n], self.quat[n], self.scl[n] = L_, Q_, S_
    def fk(self, f, deltas, out_q=None):
        """Pose matrices (armature space) at frame f with `deltas` applied: {bone: [('world', Matrix3) | ('local', Quaternion) | ('abs', Matrix3)]}.
        World deltas are converted with the bone's already-moved parents, so they are exact world-axis rotations."""
        i = f - self.f0; pose = {}
        for n in self.order:
            p = self.parent[n]
            pm = (pose[p] @ self.offset[n]) if p else self.offset[n]
            q = self.quat[n][i]; d = deltas.get(n)
            if d:
                basis = Matrix.LocRotScale(self.loc[n][i], q, self.scl[n][i])
                R = (pm @ basis).to_3x3().normalized(); Ri = R.inverted()
                for kind, val in d:
                    if kind == "abs": q = (pm.to_3x3().normalized().inverted() @ val).to_quaternion()   # exact armature-space orientation
                    else: q = q @ ((Ri @ val @ R).to_quaternion() if kind == "world" else val)
                if out_q is not None: out_q[n] = q
            pose[n] = pm @ Matrix.LocRotScale(self.loc[n][i], q, self.scl[n][i])
        return pose

# hand points that must stay above the lap: (bone, clearance in cm = half thickness of the hand / finger there)
LIFT_PTS = (("hand", 1.5), ("index_01", 1.0), ("middle_01", 1.0), ("ring_01", 1.0), ("pinky_01", 1.0),
            ("index_03", 0.6), ("middle_03", 0.6), ("ring_03", 0.6), ("pinky_03", 0.6), ("thumb_03", 0.6))
def lap_surface(arm, frame):
    """BVH (armature space, cm) of the character's lap: the faces of its meshes skinned mostly to thighs / calves,
    deformed at `frame` (the legs barely move in these seated clips)."""
    sc.frame_set(frame); dg = bpy.context.evaluated_depsgraph_get()
    inv = arm.matrix_world.inverted(); verts, polys = [], []
    for o in bpy.data.objects:
        if o.type != "MESH" or o.parent != arm: continue
        gi = {vg.index for vg in o.vertex_groups if vg.name.startswith(("thigh", "calf"))}
        if not gi: continue
        leg = [sum(ge.weight for ge in v.groups if ge.group in gi) > 0.5 for v in o.data.vertices]
        if not any(leg): continue
        ev = o.evaluated_get(dg); me = ev.to_mesh()
        if len(me.vertices) == len(leg):
            M = inv @ ev.matrix_world; n0 = len(verts)
            verts.extend(M @ v.co for v in me.vertices)
            polys.extend(tuple(n0 + i for i in pl.vertices) for pl in me.polygons if all(leg[i] for i in pl.vertices))
        ev.to_mesh_clear()
    return BVHTree.FromPolygons(verts, polys) if polys else None
def wrap_max(a, r): n = len(a); return [max(a[(i + k) % n] for k in range(-r, r + 1)) for i in range(n)]
def wrap_smooth(a): n = len(a); return [0.25 * a[i - 1] + 0.5 * a[i] + 0.25 * a[(i + 1) % n] for i in range(n)]

I3 = Matrix.Identity(3)
def plant(S, E0, W0, T):
    """Two-bone IK: rotations (upper arm, forearm; armature space) that carry the wrist from W0 to T while the
    shoulder sits at S.  The elbow keeps its own side (pole = the current elbow direction), so it simply bends."""
    l1 = (E0 - S).length; l2 = (W0 - E0).length; v = T - S
    if v.length < 1e-6: return I3, I3
    d = max(abs(l1 - l2) + 1e-3, min(l1 + l2 - 1e-3, v.length)); n = v.normalized()
    pole = (E0 - S) - n * (E0 - S).dot(n)
    if pole.length < 1e-6: return I3, I3
    pole.normalize()
    a = (l1 * l1 - l2 * l2 + d * d) / (2 * d); h = math.sqrt(max(0.0, l1 * l1 - a * a))
    E1 = S + n * a + pole * h
    K_up = (E0 - S).rotation_difference(E1 - S).to_matrix()
    K_fo = (K_up @ (W0 - E0)).rotation_difference(S + n * d - E1).to_matrix()
    return K_up, K_fo

def probe_arm(rig, fr, s):
    base = rig.fk(fr, {})
    side_x = -1.0 if s == "r" else 1.0
    hand, fore, upper = f"hand_{s}", f"lowerarm_{s}", f"upperarm_{s}"
    hp = base[hand].translation; ep = base[fore].translation
    a = (hp - ep).normalized()                                  # forearm axis (elbow -> wrist)
    best = None
    for t in ("r", "l"):                                        # palm faces the nearest thigh
        p1 = base[f"thigh_{t}"].translation; p2 = base[f"calf_{t}"].translation; seg = p2 - p1
        tt = max(0.0, min(1.0, (hp - p1).dot(seg) / seg.length_squared)); q = p1 + seg * tt
        if best is None or (q - hp).length < best[0]: best = ((q - hp).length, q)
    n = (best[1] - hp).normalized()                             # palm normal
    medial = Vector((-side_x, 0, 0))
    def sup_score(sign): nn = rot(a, sign * 45) @ n; return nn.dot(UP) + nn.dot(medial)
    sup = 1.0 if sup_score(1) >= sup_score(-1) else -1.0
    e = a.cross(n).normalized()                                 # wrist flexion axis
    tip = f"middle_03_{s}"; t0 = base[tip].translation
    def moved(deltas, b): return rig.fk(fr, deltas)[b].translation
    ext = 1.0 if (moved({hand: [("world", rot(e, 15))]}, tip) - t0).dot(-n) > (moved({hand: [("world", rot(e, -15))]}, tip) - t0).dot(-n) else -1.0
    lift = 1.0 if moved({fore: [("world", rot(XA, 10))]}, hand).z > moved({fore: [("world", rot(XA, -10))]}, hand).z else -1.0
    out = Vector((side_x, 0, 0))
    abd = 1.0 if (moved({upper: [("world", rot(YA, 8))]}, fore) - ep).dot(out) > (moved({upper: [("world", rot(YA, -8))]}, fore) - ep).dot(out) else -1.0
    # forearm swing about the vertical axis that carries the hand outward (unclasping)
    spread = 1.0 if (moved({fore: [("world", rot(ZA, 10))]}, hand) - hp).dot(out) > (moved({fore: [("world", rot(ZA, -10))]}, hand) - hp).dot(out) else -1.0
    fs = {}
    qz = Quaternion((0, 0, 1), math.radians(12))
    for fn in FINGERS + ("thumb",):
        segs = [f"{fn}_{i:02d}_{s}" for i in ((2, 3) if fn == "thumb" else (1, 2, 3))]
        tb = segs[-1]; b0 = base[tb].translation
        dp = moved({b: [("local", qz)] for b in segs}, tb) - b0
        dm = moved({b: [("local", qz.inverted())] for b in segs}, tb) - b0
        fs[fn] = 1.0 if dp.dot(-n) > dm.dot(-n) else -1.0
    return dict(a=a, e=e, n=n, sup=sup, ext=ext, lift=lift, abd=abd, spread=spread, fingers=fs)

# ------------------------------------------------------------------ author one character
def author(name, P):
    arm = bpy.data.objects[name]; group = name[:5]; S = GROUP[group]; FS = FACE_STYLE[group]; rng = random.Random(name)
    rig = Rig(arm); f0, f1, L = rig.f0, rig.f1, rig.L
    side = P["side"]
    def place(frac, span):
        s = f0 + int(frac * L)
        return max(f0 + 10, min(s, f1 - 10 - span))
    nods = [(place(fr, nod_span(k, Pd)), k, A, Pd, nod_span(k, Pd)) for fr, k, A, Pd in P["nods"]]
    kept = []
    for nd in sorted(nods):                                              # short clips: never stack one nod moment on the previous one
        if kept and nd[0] < kept[-1][0] + kept[-1][4] - 24: continue
        kept.append(nd)
    nods = kept
    looks = [(place(fr, at + ho + re), yaw, at, ho, re, pit) for fr, yaw, at, ho, re, pit in P["looks"]]
    tilts = [(place(fr, int(ln * L)), int(ln * L), deg) for fr, ln, deg in P["tilt"]]
    leans = [(place(fr, at + ho + re), deg, at, ho, re) for fr, deg, at, ho, re in P["leans"]]
    # hands apart on the thighs, or clasped in the lap?  (clasped: only the top hand may leave, or both rise together)
    base = rig.fk(f0 + 5, {})
    tip_gap = (base["middle_03_r"].translation - base["middle_03_l"].translation).length      # armature units = cm
    clasped = tip_gap < 12.0
    top = "r" if base["middle_02_r"].translation.z > base["middle_02_l"].translation.z else "l"
    gests = []
    for g in P["gestures"]:
        at, ho, re = GEST_TIMING[g["kind"]]
        s = place(g["frac"], at + ho + re + 4)
        if clasped:
            if g["kind"] == "adjust" or g["hand"] == "both":
                for k, h in enumerate(("r", "l")):
                    gests.append(dict(hand=h, kind="c_both" if g["hand"] == "both" else "c_adjust", s=s, at=at, ho=ho, re=re, strength=g["strength"]))
            else:
                gests.append(dict(hand=top, kind="c_" + g["kind"], s=s, at=at, ho=ho, re=re, strength=g["strength"]))
            continue
        hands = ("r", "l") if g["hand"] == "both" else (g["hand"],)
        for k, h in enumerate(hands):
            gests.append(dict(hand=h, kind=g["kind"], s=s + 4 * k, at=at, ho=ho, re=re, strength=g["strength"] * (1.0 if k == 0 else 0.9)))
    lifting = []                                                         # one hand in the air at a time
    for g in sorted(gests, key=lambda g: g["s"]):
        if "adjust" in g["kind"]: continue
        if lifting and g["s"] < lifting[-1]["s"] + lifting[-1]["at"] + lifting[-1]["ho"] + lifting[-1]["re"] + 10: g["drop"] = True
        else: lifting.append(g)
    gests = [g for g in gests if not g.get("drop")]
    probes = {}
    for g in gests:
        key = (g["hand"], g["s"])
        if key not in probes: probes[key] = probe_arm(rig, g["s"], g["hand"])
        g["probe"] = probes[key]
    breaths = max(1, int(round(L / 105.0)))
    phase = 0.37 if side < 0 else 0.0
    # ---- lap clearance: how far each wrist must rise so no part of the hand is inside the thigh (0 where the clip is clean)
    N = L + 1; base_poses = [rig.fk(f0 + i, {}) for i in range(N)]
    lap = lap_surface(arm, f0 + 5); lift_arr = {"r": [0.0] * N, "l": [0.0] * N}; DOWN = Vector((0, 0, -1))
    if lap is not None:
        for s_ in ("r", "l"):
            for i in range(N):
                k = 0.0
                for bn, margin in LIFT_PTS:
                    pt = base_poses[i][f"{bn}_{s_}"].translation
                    hit = lap.ray_cast(Vector((pt.x, pt.y, pt.z + 40.0)), DOWN, 60.0)[0]
                    if hit is not None: k = max(k, hit.z + margin - pt.z)
                lift_arr[s_][i] = min(k, 12.0)
            a_ = wrap_max(lift_arr[s_], 4)
            for _ in range(4): a_ = wrap_smooth(a_)
            lift_arr[s_] = a_
    # ---- nods: one jittered plan per moment; each moment also carries its own slight turn and tilt
    nod_arr = [0.0] * N; env_arr = [0.0] * N; nyaw = [0.0] * N; nroll = [0.0] * N
    for s, k, A, Pd, sp in nods:
        A2 = A * S["nod_scale"]; plan = nod_plan(k, s, Pd, A2, rng); yo = rng.uniform(-2.2, 2.2); ro = rng.uniform(-1.6, 1.6)
        for i in range(N):
            f = f0 + i; e = pulse(f, s - 2, 12, max(0, sp - 30), 26)
            nod_arr[i] += plan(f); env_arr[i] += A2 * e; nyaw[i] += yo * e; nroll[i] += ro * e
    nod_arr = smooth(smooth(nod_arr))
    # the clip's own nods: where the original head is already dipping, add less (never stack a nod on a nod)
    tl = [math.degrees(math.atan2(-u.y, u.z)) for u in (bp["head"].to_3x3().normalized() @ XA for bp in base_poses)]
    med = sorted(tl)[N // 2]; dev = wrap_max([max(0.0, t - med) for t in tl], 6)
    for _ in range(3): dev = wrap_smooth(dev)
    att = [max(0.2, 1.0 - d_ / 9.0) for d_ in dev]
    nod_arr = [v * a_ for v, a_ in zip(nod_arr, att)]; env_arr = [v * a_ for v, a_ in zip(env_arr, att)]
    # ---- face: a different positive expression on every nod moment, quick overlays, and quiet ones in between
    events = []
    def add_event(kind, at, gain):
        w, (ea, eh, er), lead = EXPR[kind]
        st = max(f0 + 8, min(int(at + lead), f1 - 10 - (ea + eh + er)))
        strong, weak = ("Left", "Right") if side > 0 else ("Right", "Left")
        events.append((st, ea, eh, er, {kn.replace("@S", strong).replace("@W", weak): v * gain for kn, v in w.items()}, kind))
    palette = FS["palette"][:]; rng.shuffle(palette)
    for j, (s, k, A, Pd, sp) in enumerate(nods):
        kind = palette[j % len(palette)]
        add_event(kind, s, FS["gain"] * rng.uniform(0.85, 1.15))
        if kind not in QUICK and rng.random() < FS["overlay"]:
            add_event(rng.choice(("brow_flash", "slow_blink", "one_brow")), s + rng.uniform(0.1, 0.5) * sp, FS["gain"] * 0.8)
    edges = [f0 + 10] + [v for s, k, A, Pd, sp in sorted(nods) for v in (s, s + sp)] + [f1 - 10]
    for gap_start, gap_end in zip(edges[::2], edges[1::2]):
        if gap_end - gap_start > 60 and rng.random() < FS["idle"]:
            add_event(rng.choice(IDLE), gap_start + rng.uniform(0.3, 0.6) * (gap_end - gap_start), FS["gain"] * 0.6)
    def face_at(f, u, gw):
        acc = {}
        for st, ea, eh, er, w, kind in events:
            e = pulse(f, st, ea, eh, er)
            if e <= 0.0: continue
            for kn, v in w.items(): acc[kn] = 1.0 - (1.0 - acc.get(kn, 0.0)) * (1.0 - min(1.0, v * e))
        b = FS["base_smile"] * (1.0 + 0.2 * math.sin(2 * math.pi * (u + 0.1 + phase)))
        for kn, v in (("mouthSmileLeft", b), ("mouthSmileRight", 0.95 * b), ("cheekSquintLeft", 0.35 * b), ("cheekSquintRight", 0.35 * b),
                      ("eyeSquintLeft", 0.15 * b), ("eyeSquintRight", 0.15 * b), ("browInnerUp", FS["base_brow"])):
            acc[kn] = 1.0 - (1.0 - acc.get(kn, 0.0)) * (1.0 - v)
        return {kn: v * gw for kn, v in acc.items()}
    newq = {}; touched = set(); face_frames = []
    for f in range(f0, f1 + 1):
        u = (f - f0) / L; gw = window(f, f0, L, 10); i = f - f0
        nodv = nod_arr[i]; nneck = nod_arr[max(0, i - 1)] * gw      # the neck trails the head by a frame,
        nenv = env_arr[max(0, i - 3)]                               # the chest by three
        torso = sum(deg * pulse(f, s, at, ho, re) for s, deg, at, ho, re in leans)
        yaw = sum(yw * pulse(f, s, at, ho, re) for s, yw, at, ho, re, pit in looks)
        look_pitch = sum(pit * pulse(f, s, at, ho, re) for s, yw, at, ho, re, pit in looks)
        roll = side * sum(deg * window(f, s, ln, min(30, ln // 3)) for s, ln, deg in tilts)
        sway = S["sway"] * math.sin(2 * math.pi * (u + phase)); br = S["breath"] * math.sin(2 * math.pi * breaths * u)
        mic = S["micro"]
        yaw += mic * 0.8 * math.sin(2 * math.pi * (2 * u + phase)) + nyaw[i]; roll += mic * 0.5 * math.sin(2 * math.pi * (u + 0.25 + phase)) + nroll[i]
        pitch_life = mic * 0.4 * math.sin(2 * math.pi * (3 * u + phase))
        lat = side * sway
        # gestures -> per-arm accumulators
        arms = {"r": dict(lift=0, abd=0, sup=0, ext=0, spread=0, fing={k: 0.0 for k in FINGERS}, thumb=0, shrug=0, probe=None),
                "l": dict(lift=0, abd=0, sup=0, ext=0, spread=0, fing={k: 0.0 for k in FINGERS}, thumb=0, shrug=0, probe=None)}
        gest_env = 0.0
        for g in gests:
            e = g["strength"] * pulse(f, g["s"], g["at"], g["ho"], g["re"])
            if e < 1e-4: continue
            A_ = arms[g["hand"]]; A_["probe"] = g["probe"]; k = g["kind"]
            bob = 1.0 + (0.15 * math.sin(2 * math.pi * 2 * (f - g["s"] - g["at"]) / g["ho"]) if g["s"] + g["at"] <= f <= g["s"] + g["at"] + g["ho"] else 0.0)
            if k == "open":
                A_["lift"] += 28 * e * bob; A_["abd"] += 6 * e; A_["sup"] += 60 * e; A_["ext"] += 18 * e; A_["thumb"] += 8 * e; A_["shrug"] += 1.5 * e
                for fn in FINGERS: A_["fing"][fn] += 14 * e * FINGER_W[fn]
                gest_env = max(gest_env, e)
            elif k == "lift":
                A_["lift"] += 15 * e * bob; A_["sup"] += 24 * e; A_["ext"] += 12 * e; A_["thumb"] += 4 * e; A_["shrug"] += 0.8 * e
                for fn in FINGERS: A_["fing"][fn] += 8 * e * FINGER_W[fn]
                gest_env = max(gest_env, 0.7 * e)
            elif k == "point":
                A_["lift"] += 22 * e * bob; A_["sup"] += 38 * e; A_["ext"] += 8 * e; A_["thumb"] += 4 * e
                A_["fing"]["index"] += 18 * e
                for fn in ("middle", "ring", "pinky"): A_["fing"][fn] -= 10 * e
                gest_env = max(gest_env, e)
            elif k == "adjust":
                A_["lift"] += 2.5 * e; A_["sup"] += 8 * e; A_["ext"] += 3 * e
                for fn in FINGERS: A_["fing"][fn] += 7 * e * FINGER_W[fn]
            # ---- clasped hands: unclasp -> gesture -> clasp again.  Lift first; the outward swing, palm turn and
            #      finger opening come in with e^2 so the hands clear each other before they turn.
            elif k == "c_open":      # top hand lifts off, swings a little outward and shows the palm
                A_["lift"] += 24 * e * bob; A_["spread"] += 8 * e * e; A_["sup"] += 45 * e * e; A_["ext"] += 12 * e; A_["thumb"] += 6 * e; A_["shrug"] += 1.2 * e
                for fn in FINGERS: A_["fing"][fn] += 10 * e * e * FINGER_W[fn]
                gest_env = max(gest_env, e)
            elif k == "c_lift":
                A_["lift"] += 14 * e * bob; A_["spread"] += 4 * e * e; A_["sup"] += 18 * e * e; A_["ext"] += 9 * e; A_["thumb"] += 4 * e; A_["shrug"] += 0.8 * e
                for fn in FINGERS: A_["fing"][fn] += 6 * e * e * FINGER_W[fn]
                gest_env = max(gest_env, 0.7 * e)
            elif k == "c_point":
                A_["lift"] += 22 * e * bob; A_["spread"] += 6 * e * e; A_["sup"] += 32 * e * e; A_["ext"] += 8 * e; A_["thumb"] += 4 * e
                A_["fing"]["index"] += 16 * e * e
                for fn in ("middle", "ring", "pinky"): A_["fing"][fn] -= 6 * e * e
                gest_env = max(gest_env, e)
            elif k == "c_both":      # both hands part, open palm-up ("exactly"), then fold again
                A_["lift"] += 17 * e * bob; A_["spread"] += 14 * e * e; A_["sup"] += 50 * e * e; A_["ext"] += 9 * e; A_["thumb"] += 6 * e; A_["shrug"] += 1.5 * e
                for fn in FINGERS: A_["fing"][fn] += 10 * e * e * FINGER_W[fn]
                gest_env = max(gest_env, e)
            elif k == "c_adjust":    # thumbs move, hands settle
                A_["lift"] += 1.5 * e; A_["thumb"] += 8 * e
        # degrees -> world/local deltas (all scaled by the loop guard)
        nodv *= gw; nenv *= gw; torso *= gw * S["lean"]; yaw *= gw; roll *= gw; lat *= gw; br *= gw; look_pitch *= gw; pitch_life *= gw
        bn = S["body_nod"] * nenv
        head_pitch = 0.72 * nodv + look_pitch - 0.85 * torso - 0.5 * bn + pitch_life     # eyes stay on the speaker while the body leans
        open_sh = S["shoulders"] * max(0.0, min(1.0, torso / 5.0))
        D = {
            "head":    [("world", rot(ZA, yaw) @ rot(XA, head_pitch) @ rot(YA, roll - 0.3 * lat))],
            "neck_02": [("world", rot(ZA, 0.15 * yaw) @ rot(XA, 0.10 * nneck) @ rot(YA, 0.15 * roll))],
            "neck_01": [("world", rot(ZA, 0.25 * yaw) @ rot(XA, 0.20 * nneck - 0.1 * torso) @ rot(YA, 0.25 * roll))],
            "spine_05": [("world", rot(XA, 0.40 * bn))],
            "spine_04": [("world", rot(XA, 0.35 * bn + 0.15 * torso))],
            "spine_03": [("world", rot(XA, 0.25 * bn + 0.25 * torso + 0.7 * br) @ rot(ZA, 0.4 * lat))],
            "spine_02": [("world", rot(XA, 0.30 * torso + 0.5 * br) @ rot(YA, 0.5 * lat))],
            "spine_01": [("world", rot(XA, 0.30 * torso) @ rot(YA, 0.5 * lat))],
        }
        for s_, A_ in arms.items():
            side_x = -1.0 if s_ == "r" else 1.0
            D[f"clavicle_{s_}"] = [("world", rot(ZA, side_x * open_sh) @ rot(YA, -side_x * (gw * A_["shrug"] + 0.4 * br)))]
        # Hands stay where the original clip rests them (on the thighs / in the lap), raised by the lap clearance where
        # the clip had them inside the thigh: the torso may lean and nod, the elbows bend, the wrists do not sink or
        # slide.  Gestures then lift off from that planted pose.
        base = base_poses[i]; pose0 = rig.fk(f, D)
        for s_, A_ in arms.items():
            up, fo, ha = f"upperarm_{s_}", f"lowerarm_{s_}", f"hand_{s_}"
            K_up, K_fo = plant(pose0[up].translation, pose0[fo].translation, pose0[ha].translation, base[ha].translation + Vector((0, 0, lift_arr[s_][i])))
            pr = A_["probe"]; G_up = G_fo = G_ha = I3
            if pr is not None:
                G_up = rot(YA, pr["abd"] * A_["abd"] * gw)
                G_fo = rot(ZA, pr["spread"] * A_["spread"] * gw) @ rot(XA, pr["lift"] * A_["lift"] * gw)
                G_ha = rot(pr["a"], pr["sup"] * A_["sup"] * gw) @ rot(pr["e"], pr["ext"] * A_["ext"] * gw)
            D[up] = [("world", G_up @ K_up)]; D[fo] = [("world", G_fo @ K_fo)]
            D[ha] = [("abs", G_ha @ G_fo @ G_up @ base[ha].to_3x3().normalized())]
            if pr is None: continue
            for fn in FINGERS:
                for i in (1, 2, 3):
                    D[f"{fn}_{i:02d}_{s_}"] = [("local", Quaternion((0, 0, 1), math.radians(pr["fingers"][fn] * A_["fing"][fn] * SEG_W[i] * gw)))]
            for i in (2, 3):
                D[f"thumb_{i:02d}_{s_}"] = [("local", Quaternion((0, 0, 1), math.radians(pr["fingers"]["thumb"] * A_["thumb"] * (0.6 if i == 2 else 0.4) * gw)))]
        out_q = {}
        rig.fk(f, D, out_q)
        for b, q in out_q.items():
            newq.setdefault(b, {})[f] = q; touched.add(b)
        face_frames.append(face_at(f, u, gw))
    # ---- write bones (continuity-fixed quaternions, dense LINEAR keys)
    cb = channelbag_of(rig.act, arm.animation_data.action_slot)
    for b in sorted(touched):
        qs = []; prev = None
        for f in range(f0, f1 + 1):
            q = newq[b].get(f)
            if q is None: q = rig.quat[b][f - f0]
            if prev is not None and prev.dot(q) < 0: q = -q
            prev = q; qs.append(q)
        for ch in range(4):
            c = rig.fc.get((b, "rotation_quaternion", ch))
            if c is None:
                c = cb.fcurves.new(f'pose.bones["{b}"].rotation_quaternion', index=ch, group_name=b); rig.fc[(b, "rotation_quaternion", ch)] = c
            write_dense(c, f0, [q[ch] for q in qs])
    # ---- write face (soft-additive on the clip's own expression)
    names = sorted({kn for fd in face_frames for kn in fd}); meshes = 0
    for o in bpy.data.objects:
        if o.type != "MESH" or o.parent != arm or not o.data.shape_keys: continue
        key = o.data.shape_keys
        if not key.animation_data or not key.animation_data.action: continue
        cbk = channelbag_of(key.animation_data.action, key.animation_data.action_slot)
        existing = {c.data_path.split('"')[1]: c for c in cbk.fcurves if c.data_path.startswith("key_blocks")}
        for n in names:
            if n not in key.key_blocks: continue
            c = existing.get(n)
            orig = [c.evaluate(f) for f in range(f0, f1 + 1)] if c else [0.0] * (f1 - f0 + 1)
            if c is None: c = cbk.fcurves.new(f'key_blocks["{n}"].value', index=0, group_name="Face")
            vals = []
            for v, fd in zip(orig, face_frames):
                a = max(0.0, fd.get(n, 0.0)); vals.append(max(0.0, min(1.0, v + a * (1.0 - min(1.0, max(0.0, v))))))
            write_dense(c, f0, vals)
        meshes += 1
    LOG.append(f"{name}: frames {f0}-{f1} ({L / 30:.1f}s) {'clasped(top ' + top + ')' if clasped else 'hands apart'} nods {[(s, k) for s, k, A, Pd, sp in nods]} faces {[(e[0], e[5]) for e in sorted(events, key=lambda e: e[0])]} gestures {[(g['hand'], g['kind'], g['s']) for g in gests]} bones {len(touched)} face meshes {meshes} lap lift cm r {max(lift_arr['r']):.1f} l {max(lift_arr['l']):.1f}")

todo = [name for name in RIGS if name[:5] in GROUPS]
LOG.append(f"restored {restore_from_backup(todo)} actions from backup")
for name in todo: author(name, RIGS[name])
if SAVE:
    bpy.context.preferences.filepaths.save_version = 0
    bpy.ops.wm.save_mainfile()
result = {"log": LOG, "seconds": round(time.time() - T0, 1), "saved": SAVE}
