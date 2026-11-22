"""CT_01 comprehension nod: the "aha" on the face, on the beat of the sound that already plays with it.

Unity plays one window of this clip (AudienceAnimationPlayer.PlayClip, authoredStudyNod) and starts the listener's
comprehension sound ("aha") part-way through it:
    single  F .09-.205  sound at 30 % of the window     M .16-.36    sound at 48 %
    double  F .223-.383 sound at 26 %                   M .667-.983  sound at 26 %
The double take already nods twice, quickly. What it lacked is the face of an "aha": brows up, eyes a little wider and
the mouth opening slightly as the sound starts, then settling into a small smile. That is added here inside the double
window, at full strength; a blink that the clip happens to have on that beat is held back so the eyes are open for it. The female single take, which had no mouth movement at all on the sound, gets a light
version (the male single take already opens the mouth there).

The double take also bobbed: two or three small quick nods in little more than a second (up to 90 deg/s), which
read as fidgety. Its quick head-and-chest bobbing is smoothed away (the slower lean, sway and hand movement stay) and
one unhurried nod is put in its place, reaching its lowest point just after the sound starts.

Face curves change on every face mesh; bone rotations change only inside the double window. Everything is unchanged
at the window edges and outside the windows.

The takes also threw the body about: the torso swung to one side, the shoulders jumped and a hand came off the lap,
all within half a second (the user: "suddenly lurches to one side, suddenly jerks the shoulders"). With the clip from
before that body movement was added as a reference, the body (everything except head and neck) is taken most of the
way back to it inside every window and what is left is slowed down.

blender -b --python ct01_aha.py -- <F|M> <clip.fbx> <work.blend> [clip from before the body movement was added]
"""
import bpy, math, sys
from mathutils import Matrix, Quaternion

args = sys.argv[sys.argv.index("--") + 1:]
tag, src, out_blend = args[:3]
CALM = args[3] if len(args) > 3 else None
WINDOWS = {"F": [(.09, .205), (.223, .383)], "M": [(.16, .36), (.667, .983)]}[tag]     # every window Unity plays
KEEP = .30                    # share of the added body movement that stays
# (window start, window end, where in it the sound starts, strength)
TAKES = {"F": [(.09, .205, .30, .55), (.223, .383, .26, 1.0)], "M": [(.667, .983, .26, 1.0)]}[tag]
AHA = {"jawOpen": .16, "mouthFunnel": .10, "mouthLowerDownLeft": .10, "mouthLowerDownRight": .10, "mouthUpperUpLeft": .05, "mouthUpperUpRight": .05,
       "browInnerUp": .28, "browOuterUpLeft": .32, "browOuterUpRight": .30, "eyeWideLeft": .22, "eyeWideRight": .22}
AFTER = {"mouthSmileLeft": .16, "mouthSmileRight": .14, "cheekSquintLeft": .12, "cheekSquintRight": .12}   # the small smile it settles into
BROWS = {"browInnerUp", "browOuterUpLeft", "browOuterUpRight", "eyeWideLeft", "eyeWideRight"}
SMOOTH = 4.5                  # frames (standard deviation) the quick bobbing is averaged over
NOD = 9.0                     # degrees of the one nod; (starts, lowest, back up, settled) in seconds after the sound starts
NOD_AT = (-.12, .20, .68, 1.00)

calm = {}
if CALM:                      # bone rotations of the calm clip inside the windows, read before the clip itself is loaded
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=CALM, automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
    ref = next(o for o in bpy.data.objects if o.type == "ARMATURE"); ract = ref.animation_data.action
    r0, r1 = (int(round(v)) for v in ract.frame_range); rn = r1 - r0; curves = {}
    for layer in ract.layers:
        for strip in layer.strips:
            for cb in strip.channelbags:
                for c in cb.fcurves:
                    if c.data_path.startswith("pose.bones") and c.data_path.endswith("rotation_quaternion"):
                        curves.setdefault(c.data_path.split('"')[1], [None] * 4)[c.array_index] = c
    for a, b in WINDOWS:
        for k in range(int(round(a * rn)), int(round(b * rn)) + 1):
            for bone, cs in curves.items():
                if all(cs): calm.setdefault(bone, {})[k] = tuple(c.evaluate(r0 + k) for c in cs)
bpy.ops.wm.read_factory_settings(use_empty=True); sc = bpy.context.scene; sc.render.fps = 30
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
def channelbag_of(action, slot):
    for layer in action.layers:
        for strip in layer.strips:
            return strip.channelbag(slot, ensure=True)
def ss(x):
    x = max(0.0, min(1.0, x)); return x * x * (3 - 2 * x)
def added(name, k):
    """Amount added to a shape at clip frame k (counted from the clip start)."""
    total = 0.0
    for a, b, cue, strength in TAKES:
        fa, fb = a * n, b * n
        if not fa < k < fb: continue
        t = (k - fa) / 30.0; at = cue * (fb - fa) / 30.0; edge = min(1.0, (k - fa) / 3.0, (fb - k) / 3.0)
        if name in AHA:
            # the mouth opens just before the sound and closes within half a second; the brows hold a little longer
            hold, fall = (.22, .55) if name in BROWS else (.10, .40)
            total += AHA[name] * strength * ss((t - (at - .20)) / .18) * (1.0 - ss((t - at - hold) / fall)) * edge
        if name in AFTER:
            total += AFTER[name] * strength * ss((t - at - .15) / .35) * (1.0 - ss((t - at - .95) / .45)) * edge
    return total

def eyes_open(k):
    """How far a blink that happens to fall on the "aha" is held back (0 = not at all): the eyes are open for it."""
    most = 0.0
    for a, b, cue, strength in TAKES:
        fa, fb = a * n, b * n
        if not fa < k < fb: continue
        t = (k - fa) / 30.0; at = cue * (fb - fa) / 30.0; edge = min(1.0, (k - fa) / 3.0, (fb - k) / 3.0)
        most = max(most, .9 * strength * ss((t - (at - .30)) / .20) * (1.0 - ss((t - at - .30) / .40)) * edge)
    return most

# ---- the head: no bobbing, one unhurried nod
vl = bpy.context.view_layer; pbs = arm.pose.bones
for o in meshes: o.hide_viewport = True
a, b, cue, _ = TAKES[-1]; fa, fb = f0 + int(round(a * n)), f0 + int(round(b * n)); cue_s = cue * (fb - fa) / 30.0
def head_pitch():
    R0 = None; out = {}
    for f in range(fa, fb + 1):
        sc.frame_set(f); M = pbs["head"].matrix.to_3x3()
        if R0 is None:
            from mathutils import Vector
            axes = [Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1))]
            fi = max(range(3), key=lambda i: abs((M @ axes[i]).y)); fwd = axes[fi] * (1 if (M @ axes[fi]).y < 0 else -1); R0 = fwd
        v = (M @ R0).normalized(); out[f] = math.degrees(math.asin(max(-1, min(1, v.z))))
    return out
def nods_in(pitch):
    base = pitch[fa]; dips = []; inside = False
    for f in range(fa, fb + 1):
        d = base - pitch[f]
        if d > 3 and not inside: inside = True; dips.append([f, d])
        elif inside:
            if d > dips[-1][1]: dips[-1] = [f, d]
            if d < 1.5: inside = False
    speed = max(abs(pitch[f + 1] - pitch[f]) for f in range(fa, fb)) * 30
    return [(round((d[0] - fa) / 30, 2), round(d[1])) for d in dips], round(speed)
before_nods = nods_in(head_pitch())
def body_travel():
    """Per window: how far the shoulders and hands get from where the window starts (cm) and their top speed (cm/s)."""
    out = []
    for a, b in WINDOWS:
        wa, wb = f0 + int(round(a * n)), f0 + int(round(b * n)); track = {}
        for f in range(wa, wb + 1):
            sc.frame_set(f); track[f] = {bn: pbs[bn].matrix.to_translation().copy() for bn in ("upperarm_l", "upperarm_r", "hand_l", "hand_r")}
        far = {bn: max((track[f][bn] - track[wa][bn]).length for f in track) for bn in track[wa]}
        fast = {bn: max((track[f + 1][bn] - track[f][bn]).length for f in range(wa, wb)) * 30 for bn in track[wa]}
        out.append({"shoulders_cm": round(max(far["upperarm_l"], far["upperarm_r"]), 1), "shoulders_cm_s": round(max(fast["upperarm_l"], fast["upperarm_r"])),
                    "hands_cm": round(max(far["hand_l"], far["hand_r"]), 1), "hands_cm_s": round(max(fast["hand_l"], fast["hand_r"]))})
    return out
before_body = body_travel()
kernel = [math.exp(-.5 * (i / SMOOTH) ** 2) for i in range(-13, 14)]; ksum = sum(kernel)
quats = {}
for c in fcurves_of(act):
    if c.data_path.startswith("pose.bones") and c.data_path.endswith("rotation_quaternion"):
        quats.setdefault(c.data_path.split('"')[1], [None] * 4)[c.array_index] = c
# the body goes most of the way back to the calm clip, in every window
calmed = 0
for bone, curves in quats.items():
    if bone in ("head", "neck_01") or bone not in calm or any(c is None for c in curves): continue
    changed = False
    for k, ref_q in calm[bone].items():
        f = f0 + k; cur = Quaternion([c.evaluate(f) for c in curves]); ref_q = Quaternion(ref_q)
        if ref_q.dot(cur) < 0: ref_q = -ref_q
        if cur.rotation_difference(ref_q).angle < 1e-4: continue
        q = ref_q.slerp(cur, KEEP); changed = True
        for ch in range(4): curves[ch].keyframe_points.insert(f, q[ch], options={'FAST'}).interpolation = 'LINEAR'
    if changed:
        calmed += 1
        for c in curves: c.update()
# and what is left of it moves slowly, in the windows that are not smoothed as a whole below
for a_, b_ in WINDOWS[:-1]:
    wa, wb = f0 + int(round(a_ * n)), f0 + int(round(b_ * n))
    for bone, curves in quats.items():
        if bone in ("head", "neck_01") or bone not in calm or any(c is None for c in curves): continue
        old = {f: [c.evaluate(min(f1, max(f0, f))) for c in curves] for f in range(wa - 13, wb + 14)}
        for f in range(wa + 1, wb):
            w = min(1.0, (f - wa) / 7.0, (wb - f) / 7.0); w = w * w * (3 - 2 * w)
            avg = [sum(kernel[i + 13] * old[f + i][ch] for i in range(-13, 14)) / ksum for ch in range(4)]
            q = [old[f][ch] * (1 - w) + avg[ch] * w for ch in range(4)]; length = math.sqrt(sum(x * x for x in q)) or 1.0
            for ch in range(4): curves[ch].keyframe_points.insert(f, q[ch] / length, options={'FAST'}).interpolation = 'LINEAR'
        for c in curves: c.update()
for bone, curves in quats.items():
    if any(c is None for c in curves): continue
    span = range(fa - 13, fb + 14)
    old = {f: [c.evaluate(min(f1, max(f0, f))) for c in curves] for f in span}
    for f in range(fa + 1, fb):
        w = min(1.0, (f - fa) / 7.0, (fb - f) / 7.0); w = w * w * (3 - 2 * w)     # nothing changes at the window edges
        avg = [sum(kernel[i + 13] * old[f + i][ch] for i in range(-13, 14)) / ksum for ch in range(4)]
        q = [old[f][ch] * (1 - w) + avg[ch] * w for ch in range(4)]
        length = math.sqrt(sum(x * x for x in q)) or 1.0
        for ch in range(4): curves[ch].keyframe_points.insert(f, q[ch] / length, options={'FAST'}).interpolation = 'LINEAR'
    for c in curves: c.update()
def ease(x):
    x = max(0.0, min(1.0, x)); return x * x * (3 - 2 * x)
def nod(t):                                    # 0..1: down smoothly, back up more slowly
    t0, t1, t2, t3 = (cue_s + x for x in NOD_AT)
    return ease((t - t0) / (t1 - t0)) * (1.0 - ease((t - t1) / (t2 - t1))) - 0.08 * math.sin(math.pi * max(0.0, min(1.0, (t - t2) / (t3 - t2))))
def rotate_about_head(pb, R3):
    h = pb.matrix.to_translation(); M = pb.matrix.copy()
    pb.matrix = Matrix.Translation(h) @ R3.to_4x4() @ Matrix.Translation(-h) @ M
added_q = {"neck_01": {}, "head": {}}
for f in range(fa + 1, fb):
    sc.frame_set(f); vl.update()
    deg = NOD * nod((f - fa) / 30.0) * min(1.0, (f - fa) / 4.0, (fb - f) / 4.0)
    rotate_about_head(pbs["neck_01"], Matrix.Rotation(math.radians(deg * .30), 3, 'X')); vl.update()
    rotate_about_head(pbs["head"], Matrix.Rotation(math.radians(deg * .70), 3, 'X')); vl.update()
    for bone in added_q: added_q[bone][f] = pbs[bone].matrix_basis.to_quaternion()
for bone, values in added_q.items():
    curves = quats[bone]; prev = None
    for f in sorted(values):
        q = values[f]
        if prev is None: prev = Quaternion([c.evaluate(f - 1) for c in curves])
        if prev.dot(q) < 0: q = -q
        prev = q
        for ch in range(4): curves[ch].keyframe_points.insert(f, q[ch], options={'FAST'}).interpolation = 'LINEAR'
    for c in curves: c.update()
after_nods = nods_in(head_pitch())
after_body = body_travel()
for o in meshes: o.hide_viewport = False
print("[AHA]", tag, {"double take nods (s into it, deg) and peak deg/s before": before_nods, "after": after_nods}, flush=True)
print("[AHA]", tag, {"bones calmed": calmed, "body per window before": before_body, "after": after_body}, flush=True)

names = set(AHA) | set(AFTER) | {"eyeBlinkLeft", "eyeBlinkRight"}; report = {}; touched = 0
for o in meshes:
    key = o.data.shape_keys
    if not key or not key.animation_data or not key.animation_data.action: continue
    cb = channelbag_of(key.animation_data.action, key.animation_data.action_slot)
    existing = {c.data_path.split('"')[1]: c for c in cb.fcurves if c.data_path.startswith("key_blocks")}
    for name in sorted(names):
        if name not in key.key_blocks: continue
        c = existing.get(name)
        old = [c.evaluate(f0 + k) for k in range(n + 1)] if c else [0.0] * (n + 1)
        if c is None: c = cb.fcurves.new(f'key_blocks["{name}"].value', index=0, group_name="Face")
        if name.startswith("eyeBlink"): new = [v * (1.0 - eyes_open(k)) for k, v in enumerate(old)]
        else: new = [max(0.0, min(1.0, v + added(name, k))) for k, v in enumerate(old)]
        pts = c.keyframe_points
        while len(pts): pts.remove(pts[0], fast=True)
        pts.add(n + 1)
        for k, v in enumerate(new):
            pts[k].co = (f0 + k, v); pts[k].interpolation = 'LINEAR'
        c.update()
        if name in ("jawOpen", "browOuterUpLeft", "mouthSmileLeft"):
            a, b, cue, _ = TAKES[-1]; fa, fb = int(a * n), int(b * n)
            report[name] = (round(max(old[fa:fb]), 2), round(max(new[fa:fb]), 2), round((new[fa:fb].index(max(new[fa:fb]))) / 30, 2))
        outside = max(abs(x - y) for k, (x, y) in enumerate(zip(old, new)) if not any(a * n < k < b * n for a, b, _, _ in TAKES))
        assert outside < 1e-4, (name, outside)        # re-sampling the curve per frame leaves rounding noise only
    touched += 1
a, b, cue, _ = TAKES[-1]
print("[AHA]", tag, {"face_meshes": touched, "double_take_sound_at_s": round(cue * (b - a) * n / 30, 2),
      "in double take (max before, max after, at s)": report}, flush=True)
actions = [act] + [o.data.shape_keys.animation_data.action for o in meshes if o.data.shape_keys
                   and o.data.shape_keys.animation_data and o.data.shape_keys.animation_data.action]
for action in actions:                          # the FBX round trip moves a take one frame later; keep the shipped timing
    for c in fcurves_of(action):
        for kp in c.keyframe_points: kp.co[0] -= 1
        c.update()
sc.frame_start, sc.frame_end = f0 - 1, f1 - 1; sc.frame_set(f0 - 1)
bpy.ops.wm.save_as_mainfile(filepath=out_blend)
print("[AHA] saved", out_blend, flush=True)
