"""Reset both EM_05.restrained_disagreement characters from the source FBXs and apply the performance layer v2.

Beats 1 & 3: lean in slightly, then settle back while shaking the head "no"; brows furrow and lips press hard.
Beat 2: look away with a lateral weight shift, small shoulder shrug and a slight hand turn (right hand on top).
Face contrast: the original expression is scaled down and briefly relaxed before each beat, so the furrow reads.
Male: right thigh opened so the crossed shin clears the left shin.
"""
import bpy, math
from mathutils import Vector, Matrix, Quaternion

sc = bpy.context.scene
LOG = []
SRC = {"F": (r"D:\Github\ReHear\Assets\06_Animation\Clips\Female\EM_05_restrained_disagreement_F.fbx", -0.6),
       "M": (r"D:\Github\ReHear\Assets\06_Animation\Clips\Male\EM_05_restrained_disagreement_M.fbx", 0.6)}
BEATS = {"M": (85, 255, 440), "F": (110, 245, 465)}
GESTURE = 0.65          # "slight" hand gesture
GESTURE_START = {"M": 265, "F": 365}   # staggered: the two listeners never gesture together
FACE_BASE = 0.65        # scale of the clip's original expression curves

# ---------------------------------------------------------------- reset
for o in list(bpy.data.objects):
    if o.type in {"ARMATURE", "MESH"}: bpy.data.objects.remove(o, do_unlink=True)
for c in list(bpy.data.collections): bpy.data.collections.remove(c)
for a in list(bpy.data.actions): bpy.data.actions.remove(a)
for block in (bpy.data.meshes, bpy.data.armatures, bpy.data.materials, bpy.data.images):
    for d in list(block):
        if d.users == 0: block.remove(d)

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

def import_character(tag):
    path, x = SRC[tag]
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=path, automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
    objs = [o for o in bpy.data.objects if o not in before]
    arm = next(o for o in objs if o.type == "ARMATURE"); arm.name = f"root_{tag}"
    act = arm.animation_data.action; act.name = f"EM_05_restrained_disagreement_{tag}"
    for layer in act.layers:
        for strip in layer.strips:
            for cb in strip.channelbags:
                for fc in [fc for fc in cb.fcurves if not fc.data_path.startswith("pose.bones")]: cb.fcurves.remove(fc)
    arm.location = (x, 0.0, 0.0)
    col = bpy.data.collections.new(f"EM_05_restrained_disagreement_{tag}"); sc.collection.children.link(col)
    for o in objs:
        for c in list(o.users_collection): c.objects.unlink(o)
        col.objects.link(o)
    return arm

# ---------------------------------------------------------------- envelopes
def ss(x):
    x = max(0.0, min(1.0, x)); return x * x * (3 - 2 * x)
def pulse(f, start, attack, hold, release):
    if f < start: return 0.0
    if f < start + attack: return ss((f - start) / attack)
    if f < start + attack + hold: return 1.0
    return 1.0 - ss((f - start - attack - hold) / release)
def window(f, start, length, fade):
    return min(ss((f - start) / fade), ss((start + length - f) / fade), 1.0) if start <= f <= start + length else 0.0
def shake(f, start, period, cycles, amp, fade=0.35):
    if f < start or f > start + period * cycles: return 0.0
    t = (f - start) / period
    return amp * min(1.0, ss(t / fade), ss((cycles - t) / fade)) * math.sin(2 * math.pi * t)
def rot(axis, deg): return Matrix.Rotation(math.radians(deg), 3, axis)
def world_to_basis_q(pb, D):
    R = pb.matrix.to_3x3().normalized()
    return (R.inverted() @ D @ R).to_quaternion()

FINGERS = [f"{n}_{i:02d}_r" for n in ("index", "middle", "ring", "pinky") for i in (1, 2, 3)]
THUMB = ["thumb_02_r", "thumb_03_r"]

def author(tag, arm):
    act = arm.animation_data.action
    f0, f1 = (int(round(v)) for v in act.frame_range)
    b1, b2, b3 = BEATS[tag]
    hold_start, hold_end = f0 + 25, f1 - 50
    sign = 1.0 if tag == "M" else -1.0

    fc = {}
    for c in fcurves_of(act):
        if c.data_path.startswith("pose.bones"):
            fc[(c.data_path.split('"')[1], c.data_path.rsplit(".", 1)[1], c.array_index)] = c
    def key_index(curve): return {int(round(kp.co[0])): i for i, kp in enumerate(curve.keyframe_points)}
    bones = ["spine_01", "spine_02", "spine_03", "neck_01", "head", "clavicle_l", "clavicle_r", "lowerarm_r", "hand_r"] + FINGERS + THUMB
    if tag == "M": bones.append("thigh_r")
    bones = [b for b in bones if (b, "rotation_quaternion", 0) in fc]
    kidx = {b: key_index(fc[(b, "rotation_quaternion", 0)]) for b in bones}
    newq = {b: {} for b in bones}

    # gesture direction probes at beat 2
    sc.frame_set(b2)
    hand = arm.pose.bones["hand_r"]; fore = arm.pose.bones["lowerarm_r"]; mw = arm.matrix_world
    fore_axis = ((mw @ fore.tail) - (mw @ fore.head)).normalized()
    ua = arm.pose.bones["upperarm_l"]; p1, p2 = mw @ ua.head, mw @ ua.tail; h = mw @ hand.head
    t = max(0.0, min(1.0, (h - p1).dot(p2 - p1) / (p2 - p1).length_squared)); palm = ((p1 + (p2 - p1) * t) - h).normalized()
    want = Vector((0, -0.7, 0.7)).normalized()
    sup_sign = 1.0 if (rot(fore_axis, 40) @ palm).dot(want) > (rot(fore_axis, -40) @ palm).dot(want) else -1.0
    lift_axis = Vector((0, 1, 0))
    def lifted_z(a):
        e = mw @ fore.head; return (e + rot(lift_axis, a) @ ((mw @ hand.head) - e)).z
    lift_sign = 1.0 if lifted_z(10) > lifted_z(-10) else -1.0

    def lean_pair(f, b):
        # lean in, then settle back further than neutral; head shake rides on the way back
        fwd = pulse(f, b - 6, 12, 8, 16)
        back = pulse(f, b + 16, 18, 34, 46)
        return fwd, back

    for f in range(f0, f1 + 1):
        sc.frame_set(f)
        hold = window(f, hold_start, hold_end - hold_start, 30)
        breath = math.sin(2 * math.pi * f / 135.0)
        sway = math.sin(2 * math.pi * f / 300.0)
        fwd1, back1 = lean_pair(f, b1); fwd3, back3 = lean_pair(f, b3)
        p1_ = pulse(f, b1, 10, 24, 30); p2_ = pulse(f, b2, 14, 40, 40); p3_ = pulse(f, b3, 10, 30, 36)
        look = pulse(f, b2 - 4, 16, 34, 26)
        shrug = pulse(f, b2 + 6, 12, 18, 45)
        g = GESTURE * pulse(f, GESTURE_START[tag], 14, 22, 26)
        g_extra = pulse(f, GESTURE_START[tag] - 2, 10, 30, 30)

        # head: chin-up/tilt hold; shakes while settling back; look-away at beat 2
        yaw = shake(f, b1 + 14, 11, 2.0, 5.5) + shake(f, b3 + 12, 13, 2.0, 6.5) + shake(f, b2 + 58, 12, 1.0, 3.0)
        yaw += sign * 9.0 * look + 0.8 * math.sin(2 * math.pi * f / 210.0)
        pitch = -3.0 * hold + 2.5 * look - 4.0 * (fwd1 + fwd3) + 1.0 * (back1 + back3)
        roll = sign * (3.5 * hold + 2.0 * p3_) - sign * 1.5 * look
        D_head = rot('Z', yaw) @ rot('X', pitch) @ rot('Y', roll)
        D_neck = rot('Z', yaw * 0.35) @ rot('X', pitch * 0.3) @ rot('Y', roll * 0.3)
        # torso: hold lean-back, lean-in/settle-back on beats 1 & 3, lateral shift on beat 2, breathing + slow sway
        torso = 9.0 * (fwd1 + fwd3) - 6.0 * (back1 + back3) - 2.0 * hold - 1.5 * p2_
        lateral = sign * (2.0 * look + 0.9 * sway)
        D_s1 = rot('X', torso * 0.45) @ rot('Y', lateral * 0.5)
        D_s2 = rot('X', torso * 0.35 + 0.5 * breath) @ rot('Y', lateral * 0.5)
        D_s3 = rot('X', torso * 0.20 + 0.7 * breath) @ rot('Z', -sign * 2.0 * look + 1.5 * (fwd1 + fwd3) + sign * 1.2 * g_extra)
        D_cl = rot('Y', -3.0 * shrug); D_cr = rot('Y', 3.0 * shrug)
        D_fore = rot(lift_axis, lift_sign * 9.0 * g)
        D_hand = rot(fore_axis, sup_sign * 38.0 * g) @ rot(lift_axis, lift_sign * 10.0 * g)
        tap = sum(pulse(f, b1 - 6 + k * 13, 4, 2, 6) for k in range(2)) + pulse(f, b3 + 20, 4, 2, 6)
        ext = -16.0 * tap - 14.0 * g + 12.0 * pulse(f, b3 - 4, 10, 30, 30)
        worlds = {"head": D_head, "neck_01": D_neck, "spine_01": D_s1, "spine_02": D_s2, "spine_03": D_s3,
                  "clavicle_l": D_cl, "clavicle_r": D_cr, "lowerarm_r": D_fore, "hand_r": D_hand}
        for b in bones:
            pb = arm.pose.bones[b]; q = pb.matrix_basis.to_quaternion()
            if b in worlds: q = q @ world_to_basis_q(pb, worlds[b])
            elif b in FINGERS:
                seg = int(b.split("_")[1]); q = q @ Quaternion((0, 0, 1), math.radians(ext * {1: 0.6, 2: 1.0, 3: 0.7}[seg]))
            elif b in THUMB: q = q @ Quaternion((0, 0, 1), math.radians(-6.0 * g))
            elif b == "thigh_r": q = q @ (rot('Y', 8.0) @ rot('Z', 6.0)).to_quaternion()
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

    # ---- face (ARKit shape keys): scale the original, relax right before each beat, then furrow + press hard
    SCALED = {"browDownLeft", "browDownRight", "mouthPressLeft", "mouthPressRight", "mouthFrownLeft", "mouthFrownRight",
              "browInnerUp", "eyeSquintLeft", "eyeSquintRight", "noseSneerLeft", "noseSneerRight", "mouthShrugLower"}
    def face_add(f):
        hold = window(f, hold_start, hold_end - hold_start, 30)
        p1_ = pulse(f, b1, 10, 24, 30); p2_ = pulse(f, b2, 14, 40, 40); p3_ = pulse(f, b3, 10, 30, 36)
        look = pulse(f, b2 - 4, 16, 34, 26)
        relax = max(pulse(f, b - 26, 8, 8, 8) for b in (b1, b2, b3))
        furrow = 0.30 * hold + 0.60 * p1_ + 0.40 * p2_ + 0.65 * p3_
        press = 0.22 * hold + 0.55 * p1_ + 0.60 * p2_ + 0.60 * p3_
        out = {"browDownLeft": furrow, "browDownRight": furrow, "browInnerUp": 0.25 * p1_ + 0.32 * p3_,
               "mouthPressLeft": press, "mouthPressRight": press,
               "mouthFrownLeft": 0.10 * hold + 0.22 * p1_ + 0.32 * p3_, "mouthFrownRight": 0.10 * hold + 0.22 * p1_ + 0.32 * p3_,
               "mouthShrugLower": 0.28 * press, "mouthRollLower": 0.18 * press, "mouthRollUpper": 0.10 * press,
               "eyeSquintLeft": 0.10 * hold + 0.30 * p1_ + 0.22 * p3_, "eyeSquintRight": 0.10 * hold + 0.30 * p1_ + 0.22 * p3_,
               "cheekSquintLeft": 0.15 * p1_ + 0.12 * p3_, "cheekSquintRight": 0.15 * p1_ + 0.12 * p3_,
               "noseSneerLeft": 0.08 * p3_, "noseSneerRight": 0.08 * p3_, "jawForward": 0.08 * p3_}
        side_out, side_in = ("eyeLookOutLeft", "eyeLookInRight") if sign > 0 else ("eyeLookOutRight", "eyeLookInLeft")
        out[side_out] = 0.35 * look; out[side_in] = 0.35 * look
        return out, relax
    touched = 0
    names = set(face_add(f0)[0].keys()) | SCALED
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
            add, relax = face_add(f)
            for n, (c, idx) in curves.items():
                i = idx.get(f)
                if i is None: continue
                kp = c.keyframe_points[i]; v = kp.co[1]
                if n in SCALED: v *= FACE_BASE * (1.0 - 0.85 * relax)
                kp.co[1] = max(0.0, min(1.0, v + add.get(n, 0.0) * (1.0 - 0.9 * relax)))
        for c, _ in curves.values(): c.update()
        touched += 1
    LOG.append(f"{tag}: bones {len(bones)}, shape-key meshes {touched}, beats {BEATS[tag]}, frames {f0}-{f1}, sup {sup_sign:+.0f} lift {lift_sign:+.0f}")

arms = {tag: import_character(tag) for tag in ("F", "M")}
for tag, arm in arms.items(): author(tag, arm)
f_act = arms["F"].animation_data.action; m_act = arms["M"].animation_data.action
sc.frame_start = int(min(f_act.frame_range[0], m_act.frame_range[0])); sc.frame_end = int(max(f_act.frame_range[1], m_act.frame_range[1]))
sc.render.fps = 30
sc.frame_set(BEATS["M"][0] + 20)
for o in bpy.context.view_layer.objects: o.select_set(False)
bpy.context.view_layer.objects.active = arms["M"]
bpy.ops.wm.save_mainfile()
result = {"log": LOG, "saved": bpy.data.filepath, "range": [sc.frame_start, sc.frame_end]}
