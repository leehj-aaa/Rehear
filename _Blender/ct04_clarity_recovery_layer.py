"""CT_04 clarity recovery: "I don't get it... ah, NOW I get it" performance layer for the four characters
in CT_04_clarity_recovery_Review.blend (headless). Additive on top of the baked clip; fades out before the end
so the one-shot still returns cleanly to the idle pose in Unity.
"""
import bpy, math, os, sys
from mathutils import Vector, Matrix, Quaternion

SRC_BLEND = r"D:\Github\ReHear\_Blender\Backups\CT_04_clarity_recovery_Review_before_layer.blend"
BLEND = r"D:\Github\ReHear\_Blender\CT_04_clarity_recovery_Review.blend"
OUT = r"C:\Users\BORA\AppData\Local\Temp\claude\629a55d95521051f\20e8790c-6d9e-462b-9529-9df3867f6663\scratchpad\ct04"
os.makedirs(OUT, exist_ok=True)
bpy.ops.wm.open_mainfile(filepath=SRC_BLEND)
sc = bpy.context.scene
LOG = []
FACE_BASE = 0.8
# per character: timing of the base clip, and a distinct performance style
PARAMS = {
    # quick, light: short puzzle, snappy "oh", four small quick nods, big smile, hands open
    "02_F": dict(delay=0,  speed=1.20, sign=-1.0, conf_start=8,  conf_yaw=(1.0, 40.0), lean_in=3.0, lean_back=3.5,
                 ahapitch=5.0, jaw=0.16, eyewide=0.45, nods=(4.0, 4.5, 4.0, 3.0), period=9,  gest=+3, gesture="open",  smile=1.15, press_smile=0.0),
    # moderate: the reference performance
    "01_F": dict(delay=3,  speed=1.06, sign=+1.0, conf_start=12, conf_yaw=(1.5, 70.0), lean_in=4.5, lean_back=5.0,
                 ahapitch=7.0, jaw=0.22, eyewide=0.55, nods=(6.5, 5.0, 3.0), period=12, gest=-3, gesture="open",  smile=1.0,  press_smile=0.0),
    # slow thinker: long search with the head, leans in, big "OH" with the head back, two slow deep nods, finger point, little smile
    "01_M": dict(delay=12, speed=0.93, sign=-1.0, conf_start=14, conf_yaw=(4.0, 110.0), lean_in=6.5, lean_back=6.0,
                 ahapitch=9.5, jaw=0.32, eyewide=0.65, nods=(8.0, 5.0), period=16, gest=+2, gesture="point", smile=0.65, press_smile=0.0),
    # late, reserved: frowns longest, chin down, then a chin raise and lean back, one deep slow nod, palm-up turn, closed-mouth smile
    "02_M": dict(delay=24, speed=1.00, sign=+1.0, conf_start=22, conf_yaw=(2.0, 90.0), lean_in=5.0, lean_back=7.0,
                 ahapitch=6.5, jaw=0.10, eyewide=0.35, nods=(9.0, 3.0), period=20, gest=+4, gesture="palm",  smile=0.6,  press_smile=0.3)}
# the base clip's "aha" (source frame 54) lands at f0 + delay + (54 - f0) / speed
CHAR = {tag: (int(round(2 + p["delay"] + 52 / p["speed"])), p["sign"], 1.0) for tag, p in PARAMS.items()}

def time_warp(arm, delay, speed):
    """Re-sample every baked curve of this character (bones + shape keys): hold the first pose for `delay`
    frames, then play at `speed`. The clip end stays inside the take, which already holds a neutral pose."""
    f0, f1 = (int(round(v)) for v in arm.animation_data.action.frame_range)
    curves = list(fcurves_of(arm.animation_data.action))
    for o in bpy.data.objects:
        if o.type == "MESH" and o.parent == arm and o.data.shape_keys and o.data.shape_keys.animation_data and o.data.shape_keys.animation_data.action:
            curves += list(fcurves_of(o.data.shape_keys.animation_data.action))
    for c in curves:
        pts = c.keyframe_points
        if len(pts) < 2: continue
        src = [min(f1, max(f0, f0 + (kp.co[0] - f0 - delay) * speed)) for kp in pts]
        vals = [c.evaluate(t) for t in src]
        for kp, v in zip(pts, vals): kp.co[1] = v
        c.update()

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
def ss(x):
    x = max(0.0, min(1.0, x)); return x * x * (3 - 2 * x)
def pulse(f, start, attack, hold, release):
    if f < start: return 0.0
    if f < start + attack: return ss((f - start) / attack)
    if f < start + attack + hold: return 1.0
    return 1.0 - ss((f - start - attack - hold) / release)
def window(f, start, length, fade):
    return min(ss((f - start) / fade), ss((start + length - f) / fade), 1.0) if start <= f <= start + length else 0.0
def nod(f, start, period, amp):
    if f < start or f > start + period: return 0.0
    return amp * math.sin(math.pi * (f - start) / period)
def rot(axis, deg): return Matrix.Rotation(math.radians(deg), 3, axis)
def world_to_basis_q(pb, D):
    R = pb.matrix.to_3x3().normalized()
    return (R.inverted() @ D @ R).to_quaternion()

FING = {s: [f"{n}_{i:02d}_{s}" for n in ("index", "middle", "ring", "pinky") for i in (1, 2, 3)] for s in ("l", "r")}

def author(tag):
    arm = bpy.data.objects[f"root_{tag}"]
    act = arm.animation_data.action
    f0, f1 = (int(round(v)) for v in act.frame_range)
    A, sign, nodscale = CHAR[tag]
    P = PARAMS[tag]
    female = tag.endswith("F")
    time_warp(arm, P["delay"], P["speed"])
    fc = {}
    for c in fcurves_of(act):
        if c.data_path.startswith("pose.bones"):
            fc[(c.data_path.split('"')[1], c.data_path.rsplit(".", 1)[1], c.array_index)] = c
    def key_index(curve): return {int(round(kp.co[0])): i for i, kp in enumerate(curve.keyframe_points)}
    bones = ["spine_01", "spine_02", "spine_03", "neck_01", "head", "clavicle_l", "clavicle_r", "lowerarm_r", "hand_r", "hand_l"] + FING["r"] + FING["l"] + ["thumb_02_r", "thumb_03_r"]
    bones = [b for b in bones if (b, "rotation_quaternion", 0) in fc]
    kidx = {b: key_index(fc[(b, "rotation_quaternion", 0)]) for b in bones}
    newq = {b: {} for b in bones}

    # male "ah, right" point: forearm lift direction probe
    sc.frame_set(A); mw = arm.matrix_world
    fore = arm.pose.bones["lowerarm_r"]; hand = arm.pose.bones["hand_r"]
    fore_axis = ((mw @ fore.tail) - (mw @ fore.head)).normalized()
    def lifted_z(a):
        e = mw @ fore.head; return (e + rot('X', a) @ ((mw @ hand.head) - e)).z
    lift_sign = 1.0 if lifted_z(15) > lifted_z(-15) else -1.0
    palm = (mw @ arm.pose.bones["middle_01_r"].head) - (mw @ hand.head)
    sup_sign = 1.0 if (rot(fore_axis, 30) @ palm).z > (rot(fore_axis, -30) @ palm).z else -1.0

    for f in range(f0, f1 + 1):
        sc.frame_set(f)
        outro = ss((f1 - 4 - f) / 14.0)                       # everything additive fades before the clip ends
        breath = math.sin(2 * math.pi * f / 96.0)
        conf = window(f, P["conf_start"], A - 4 - P["conf_start"], 12)   # puzzled hold
        aha = pulse(f, A - 6, 6, 10, 22)                      # the realization snap
        back = pulse(f, A - 4, 10, 16, 34)                    # release: settle back
        smile = pulse(f, A + 2, 14, 34, 32)
        nods = sum(nod(f, A + 8 + k * (P["period"] + 2), P["period"], amp) for k, amp in enumerate(P["nods"]))
        settle = window(f, A + 46, f1 - A - 46, 16)
        g = pulse(f, A + P["gest"], 8, 12, 26)                # hand gesture
        # head
        yaw = -sign * 3.0 * conf + P["conf_yaw"][0] * math.sin(2 * math.pi * f / P["conf_yaw"][1]) * conf + sign * 1.0 * settle + 0.6 * math.sin(2 * math.pi * f / 150.0)
        pitch = 3.0 * conf - P["ahapitch"] * aha + nods + 1.0 * settle
        roll = sign * 5.5 * conf - sign * 2.0 * (smile - aha * 0.5) + sign * 1.5 * settle
        D_head = rot('Z', yaw) @ rot('X', pitch) @ rot('Y', roll)
        D_neck = rot('Z', yaw * 0.3) @ rot('X', pitch * 0.35) @ rot('Y', roll * 0.3)
        # torso: lean in while puzzled, snap back on the aha, relax back afterwards, breathe
        torso = P["lean_in"] * conf - P["lean_back"] * back - 1.5 * settle
        lateral = sign * (1.2 * conf - 0.8 * smile)
        D_s1 = rot('X', torso * 0.45) @ rot('Y', lateral * 0.5)
        D_s2 = rot('X', torso * 0.35 + 0.5 * breath) @ rot('Y', lateral * 0.5)
        D_s3 = rot('X', torso * 0.20 + 0.7 * breath) @ rot('Z', -sign * 1.5 * conf + sign * 1.0 * smile)
        shrug = 1.3 * conf - 1.0 * aha
        D_cl = rot('Y', -shrug); D_cr = rot('Y', shrug)
        worlds = {"head": D_head, "neck_01": D_neck, "spine_01": D_s1, "spine_02": D_s2, "spine_03": D_s3, "clavicle_l": D_cl, "clavicle_r": D_cr}
        if P["gesture"] == "open":
            # hands clasped in the lap: open the fingers and turn the top hand palm-up ("I see")
            worlds["hand_r"] = rot(fore_axis, sup_sign * 22.0 * g)
            ext_r = -12.0 * g; ext_l = -8.0 * g; index_extra = 0.0
        elif P["gesture"] == "point":
            # hands on the thighs: lift the right forearm and point the index finger ("ah, right!")
            worlds["lowerarm_r"] = rot('X', lift_sign * 24.0 * g)
            worlds["hand_r"] = rot('X', lift_sign * 12.0 * g)
            ext_r = 6.0 * g; ext_l = 0.0; index_extra = -30.0 * g
        else:
            # hands on the thighs: small lift and a palm-up turn ("so that's it")
            worlds["lowerarm_r"] = rot('X', lift_sign * 10.0 * g)
            worlds["hand_r"] = rot(fore_axis, sup_sign * 35.0 * g)
            ext_r = -10.0 * g; ext_l = 0.0; index_extra = 0.0
        for b in bones:
            pb = arm.pose.bones[b]; q = pb.matrix_basis.to_quaternion()
            if b in worlds:
                D = worlds[b]
                if outro < 1.0:  # scale the world delta toward identity for the outro
                    D = D.to_quaternion().slerp(Quaternion(), 1.0 - outro).to_matrix()
                q = q @ world_to_basis_q(pb, D)
            elif b in FING["r"] or b in FING["l"] or b.startswith("thumb_"):
                side = b[-1]; seg = int(b.split("_")[1]); scale = {1: 0.6, 2: 1.0, 3: 0.7}[seg]
                ang = (ext_r if side == "r" else ext_l) * scale
                if b.startswith("index_") and side == "r": ang += index_extra * scale
                if b.startswith("thumb_"): ang = -4.0 * g
                q = q @ Quaternion((0, 0, 1), math.radians(ang * outro))
            newq[b][f] = q
    for b in bones:
        prev = None
        for f in range(f0, f1 + 1):
            q = newq[b][f]
            if prev is not None and prev.dot(q) < 0: q = -q
            prev = q
            i = kidx[b].get(f)
            if i is None: continue
            for ch in range(4): fc[(b, "rotation_quaternion", ch)].keyframe_points[i].co[1] = q[ch]
        for ch in range(4): fc[(b, "rotation_quaternion", ch)].update()

    # ---- face
    SCALED = {"browDownLeft", "browDownRight", "browInnerUp", "mouthSmileLeft", "mouthSmileRight", "jawOpen", "eyeWideLeft", "eyeWideRight"}
    def face_add(f):
        outro = ss((f1 - 4 - f) / 14.0)
        conf = window(f, P["conf_start"], A - 4 - P["conf_start"], 12); aha = pulse(f, A - 6, 6, 10, 22); smile = pulse(f, A + 2, 14, 34, 32) * P["smile"]
        settle = window(f, A + 46, f1 - A - 46, 16)
        blink = pulse(f, A + 50 + P["delay"] % 7, 3, 2, 4) + pulse(f, P["conf_start"] + 8, 3, 1, 4)
        raise_ = 0.55 * aha + 0.18 * smile
        out = {"browDownLeft": 0.38 * conf, "browDownRight": 0.38 * conf, "browInnerUp": 0.22 * conf + 0.6 * aha + 0.15 * smile,
               "browOuterUpLeft": raise_, "browOuterUpRight": raise_,
               "eyeSquintLeft": 0.30 * conf + 0.12 * smile, "eyeSquintRight": 0.30 * conf + 0.12 * smile,
               "eyeWideLeft": P["eyewide"] * aha, "eyeWideRight": P["eyewide"] * aha,
               "jawOpen": P["jaw"] * aha, "mouthFunnel": 0.08 * aha,
               "mouthPressLeft": 0.28 * conf + P["press_smile"] * smile, "mouthPressRight": 0.28 * conf + P["press_smile"] * smile, "mouthFrownLeft": 0.12 * conf, "mouthFrownRight": 0.12 * conf,
               "mouthPucker": 0.10 * conf,
               "mouthSmileLeft": 0.42 * smile + 0.12 * settle, "mouthSmileRight": 0.40 * smile + 0.12 * settle,
               "cheekSquintLeft": 0.22 * smile, "cheekSquintRight": 0.22 * smile, "mouthDimpleLeft": 0.15 * smile, "mouthDimpleRight": 0.15 * smile,
               "eyeBlinkLeft": 0.9 * blink, "eyeBlinkRight": 0.9 * blink}
        return {k: v * outro for k, v in out.items()}, conf
    names = set(face_add(f0)[0].keys()) | SCALED
    touched = 0
    for o in bpy.data.objects:
        if o.type != "MESH" or o.parent != arm or not o.data.shape_keys: continue
        key = o.data.shape_keys
        if not key.animation_data or not key.animation_data.action: continue
        cb = channelbag_of(key.animation_data.action, key.animation_data.action_slot)
        existing = {c.data_path.split('"')[1]: c for c in cb.fcurves if c.data_path.startswith("key_blocks")}
        curves = {}
        for n in names:
            if n not in key.key_blocks: continue
            c = existing.get(n)
            if c is None:
                c = cb.fcurves.new(f'key_blocks["{n}"].value', index=0, group_name="Face")
                c.keyframe_points.add(f1 - f0 + 1)
                for i, f in enumerate(range(f0, f1 + 1)): c.keyframe_points[i].co = (f, 0.0)
            curves[n] = (c, key_index(c))
        for f in range(f0, f1 + 1):
            add, conf = face_add(f)
            for n, (c, idx) in curves.items():
                i = idx.get(f)
                if i is None: continue
                kp = c.keyframe_points[i]; v = kp.co[1]
                if n in SCALED: v *= FACE_BASE
                kp.co[1] = max(0.0, min(1.0, v + add.get(n, 0.0)))
        for c, _ in curves.values(): c.update()
        touched += 1
    LOG.append(f"{tag}: delay {P['delay']} speed {P['speed']} aha@{A} bones {len(bones)} face meshes {touched} lift {lift_sign:+.0f} sup {sup_sign:+.0f}")

for tag in ("01_F", "01_M", "02_F", "02_M"): author(tag)
sc.frame_set(56)
bpy.ops.wm.save_as_mainfile(filepath=BLEND)

# ---- review renders
cam_data = bpy.data.cameras.new("C"); cam = bpy.data.objects.new("C", cam_data); sc.collection.objects.link(cam); sc.camera = cam
sc.render.engine = 'BLENDER_WORKBENCH'; sc.display.shading.light = 'STUDIO'; sc.render.resolution_percentage = 100
def shot(name, target, offset, lens, frame, w, h, only=None, single=False):
    sc.frame_set(frame); sc.render.resolution_x, sc.render.resolution_y = w, h
    sc.display.shading.color_type = 'SINGLE' if single else 'MATERIAL'; sc.display.shading.single_color = (0.78, 0.74, 0.72)
    for o in bpy.data.objects:
        if o.type == "MESH": o.hide_render = bool(only) and o.parent != only
    cam.location = target + offset; cam.rotation_euler = (target - cam.location).to_track_quat('-Z', 'Y').to_euler(); cam_data.lens = lens
    sc.render.filepath = f"{OUT}/{name}.png"; bpy.ops.render.render(write_still=True)
for label, fr in (("confused", 34), ("aha", 58), ("nod", 70), ("settle", 108)):
    shot(f"row_{label}_f{fr}", Vector((0, 0, 0.6)), Vector((1.5, -6.0, 1.4)), 45, fr, 1400, 700)
for tag in ("01_F", "01_M"):
    arm = bpy.data.objects[f"root_{tag}"]; mw = arm.matrix_world
    for label, fr in (("confused", 34), ("aha", CHAR[tag][0] + 4), ("smile", CHAR[tag][0] + 24)):
        sc.frame_set(fr); eye = (mw @ arm.pose.bones["eye.L"].head + mw @ arm.pose.bones["eye.R"].head) / 2
        shot(f"{tag}_face_{label}_f{fr}", eye + Vector((0, 0, -0.03)), Vector((0, -0.62, 0.06)), 75, fr, 800, 800, arm, True)
    sc.frame_set(CHAR[tag][0] + 8); chest = mw @ arm.pose.bones["spine_03"].head
    shot(f"{tag}_body_aha_f{CHAR[tag][0]+8}", chest + Vector((0, 0, -0.15)), Vector((1.6, -1.8, 0.5)), 45, CHAR[tag][0] + 8, 800, 800, arm)
    shot(f"{tag}_body_confused_f34", chest + Vector((0, 0, -0.15)), Vector((1.6, -1.8, 0.5)), 45, 34, 800, 800, arm)
for line in LOG: print("[CT04]", line, flush=True)
print("[CT04] saved + rendered", flush=True)
