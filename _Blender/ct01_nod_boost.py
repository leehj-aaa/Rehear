"""CT_01 comprehension nod: a larger first nod for the male clip and a second take, "double nod with a slight lean in",
for both genders.

Unity does not play these clips whole in the study. AudienceAnimationPlayer.PlayClip (authoredStudyNod) plays one
window of the FBX, given as fractions of the clip length:
    single  F .09-.205   M .16-.36      (already in the code; the first authored nod and its settle)
    double  F .223-.383  M .667-.983    (new: a stretch where the shipped clip holds its head still)
So everything here is authored inside those windows, additive on the shipped clip and zero at the window edges;
frames outside the windows are untouched and the loop stays seamless.

  single: the male nod dipped 5 deg below where it started; an extra nod on the same beat takes it to about 12.
          For both genders the chest now folds with the nod (the shoulders dip) and the head tilts slightly.
  double: the torso leans in and shifts a little to one side, the shoulders rise, the head nods two or three times
          with the chest going with each nod, one hand lifts off the lap and resettles, both slide towards the knees.
          The two characters use different beats. The head stays on the speaker throughout.

blender -b --python ct01_nod_boost.py -- <F|M> <shipped.fbx> <work.blend>
then export_act10_laugh_single.py -- <work.blend> root <out.fbx> <shipped.fbx> spine_01
"""
import bpy, math, sys
from mathutils import Vector, Matrix, Quaternion

tag, src, out_blend = sys.argv[sys.argv.index("--") + 1:][:3]
WINDOWS = {"F": dict(single=(.09, .205), double=(.223, .383)), "M": dict(single=(.16, .36), double=(.667, .983))}
# single: degrees added at the bottom of the existing nod | lean: torso degrees | nods: (start frame in the window, period, degrees)
# The first build moved only the head: seen from the front (where the presenter stands) a forward lean barely shows.
# What does show from the front is sideways and vertical movement, so every take also carries the body:
#   body: degrees the chest folds with each nod (the shoulders dip) | sway: degrees the torso shifts to one side with the lean
#   shrug: degrees the shoulders rise as the listener leans in, dropping a little below afterwards
#   tilt / turn: head roll and yaw during the take | slide: cm each resting hand slides towards its knee with the lean
#   lift: cm one hand lifts off the lap and resettles (side, cm, frame in the window)
#   lean_at: (start, attack, hold) of the lean in frames; the two characters do not move on the same beat
# CT_01 is understanding, not agreement: head work with light torso life and small hand adjustments. The lean stays
# slight (the lean-in beat belongs to AL_01); the body shows through sway, shoulders and one resettling hand.
# Sizes are set by what reads from the presenter's distance: in the review view 1 cm is about 3 pixels, so the first
# pass (shoulders 1-2 cm) could not be seen. Shoulders now travel about 4 cm in the double take and 2 cm in the single.
#   single_sway / single_shrug / single_lift: the same, smaller, for the single take
TUNE = {"M": dict(single=7.0, single_body=5.0, single_tilt=2.5, single_sway=3.0, single_shrug=2.5, single_lift=("l", 2.2, 14),
                  lean=5.0, lean_at=(3, 14, 22), nods=((11, 17, 10.0), (32, 15, 6.0)), brow=0.22,
                  body=0.35, sway=6.0, shrug=4.5, tilt=-3.5, turn=3.0, slide={"l": 4.0, "r": 1.5}, lift=("r", 4.0, 30)),
        "F": dict(single=0.0, single_body=4.5, single_tilt=-2.5, single_sway=-2.8, single_shrug=2.2, single_lift=("r", 2.0, 20),
                  lean=4.5, lean_at=(0, 10, 16), nods=((5, 13, 9.0), (18, 12, 6.5), (33, 14, 3.5)), brow=0.20,
                  body=0.32, sway=-5.5, shrug=4.0, tilt=4.0, turn=-3.5, slide={"l": 1.5, "r": 3.5}, lift=("l", 3.5, 8))}[tag]
UP, FWD, LEFT = Vector((0, 0, 1)), Vector((0, -1, 0)), Vector((1, 0, 0))

bpy.ops.wm.read_factory_settings(use_empty=True); sc = bpy.context.scene; sc.render.fps = 30; vl = bpy.context.view_layer
bpy.ops.import_scene.fbx(filepath=src, automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
arm = next(o for o in bpy.data.objects if o.type == "ARMATURE"); arm.name = "root"
meshes = [o for o in bpy.data.objects if o.type == "MESH" and o.parent == arm]
act = arm.animation_data.action
f0, f1 = (int(round(v)) for v in act.frame_range); n = f1 - f0
def frames_of(window): return f0 + round(n * window[0]), f0 + round(n * window[1])
(a1, b1), (a2, b2) = frames_of(WINDOWS[tag]["single"]), frames_of(WINDOWS[tag]["double"])

def fcurves_of(action):
    out = []
    for layer in action.layers:
        for strip in layer.strips:
            for cb in strip.channelbags: out.extend(cb.fcurves)
    return out
def ss(x):
    x = max(0.0, min(1.0, x)); return x * x * (3 - 2 * x)
def pulse(f, start, attack, hold, release):
    if f < start: return 0.0
    if f < start + attack: return ss((f - start) / attack)
    if f < start + attack + hold: return 1.0
    return 1.0 - ss((f - start - attack - hold) / release)
def nshape(u):
    """One nod: quick chin-down (38% of the period), slower eased return."""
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

# where the shipped single nod bottoms out, so the extra nod lands on the same beat
def head_elevation(f):
    sc.frame_set(f); R = pbs["head"].matrix.to_3x3()
    return max((abs((R @ ax).y), math.degrees(math.asin(max(-1, min(1, ((R @ ax) * (1 if (R @ ax).y < 0 else -1)).z))))) for ax in (Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1))))[1]
before = {f: head_elevation(f) for f in range(a1, b1 + 1)}
bottom = min(before, key=before.get)
P1 = 26; s1 = bottom - round(0.38 * P1)

def edge1(f): return min(ss((f - a1) / 3.0), ss((b1 - f) / 3.0), 1.0) if a1 <= f <= b1 else 0.0
def beat1(f): return nshape((f - s1) / P1) * edge1(f)                       # the shipped single nod's own beat
def single(f): return TUNE["single"] * beat1(f)                             # extra chin-down on the shipped nod
LA = TUNE["lean_at"]
def lean(f): return pulse(f, a2 + LA[0], LA[1], LA[2], max(8, b2 - a2 - sum(LA) - 3)) if a2 <= f <= b2 else 0.0
def edge2(f): return min(ss((f - a2) / 3.0), ss((b2 - f) / 4.0), 1.0) if a2 <= f <= b2 else 0.0
def beats2(f): return sum((deg / TUNE["nods"][0][2]) * nshape((f - a2 - start) / period) for start, period, deg in TUNE["nods"]) * edge2(f)
def double(f): return TUNE["nods"][0][2] * beats2(f)
def after2(f):                                                               # the settle once the nods are done
    last = a2 + TUNE["nods"][-1][0] + TUNE["nods"][-1][1]
    return pulse(f, last - 4, 8, 4, max(6, b2 - last - 10)) * edge2(f)
def lift(f, s):
    side, cm, at = TUNE["lift"]; side1, cm1, at1 = TUNE["single_lift"]
    return ((cm * nshape((f - a2 - at) / 18.0) * edge2(f) if s == side else 0.0) +
            (cm1 * nshape((f - a1 - at1) / 16.0) * edge1(f) if s == side1 else 0.0))
def body1(f):                                                                # the single take's own, slower body beat
    return math.sin(math.pi * (f - a1) / (b1 - a1)) ** 2 if a1 <= f <= b1 else 0.0

newq = {b: {} for b in bones}
touched = sorted(set(range(a1, b1 + 1)) | set(range(a2, b2 + 1)))
for f in touched:
    sc.frame_set(f)
    nod = single(f) + double(f); e = lean(f); ln = TUNE["lean"] * e
    fold = TUNE["single_body"] * beat1(f) + TUNE["body"] * TUNE["nods"][0][2] * beats2(f)   # the chest goes with the nod
    sway = TUNE["sway"] * e + TUNE["single_sway"] * body1(f)
    shrug = TUNE["shrug"] * e - 0.9 * after2(f) + 0.35 * fold + TUNE["single_shrug"] * body1(f)
    roll = TUNE["tilt"] * (0.55 * e + 0.45 * beats2(f)) + TUNE["single_tilt"] * beat1(f)
    yaw = TUNE["turn"] * e
    ref = {}
    for s in ("l", "r"):
        ref[f"hand_{s}"] = pbs[f"hand_{s}"].matrix.copy(); ref[f"abend_{s}"] = bend_dir(f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}")
        ref[f"hq_{s}"] = pbs[f"hand_{s}"].matrix_basis.to_quaternion()
        ref[f"knee_{s}"] = (pbs[f"calf_{s}"].matrix.to_translation() - pbs[f"thigh_{s}"].matrix.to_translation()).normalized()
    # positive X rotation = forward / chin down in character space (as in act11 / act12 builds); Y = lean to the side
    worlds = {"spine_01": rot('X', ln * 0.40) @ rot('Y', sway * 0.5),
              "spine_02": rot('X', ln * 0.35 + fold * 0.45) @ rot('Y', sway * 0.5),
              "spine_03": rot('X', ln * 0.25 + fold * 0.55),
              "clavicle_l": rot('Y', -shrug), "clavicle_r": rot('Y', shrug),
              # the face stays on the speaker while the torso leans, sways and folds
              "neck_01": rot('Z', yaw * 0.3) @ rot('X', nod * 0.30 - ln * 0.25 - fold * 0.3) @ rot('Y', roll * 0.3 - sway * 0.4),
              "head": rot('Z', yaw) @ rot('X', nod * 0.64 - ln * 0.75 - fold * 0.5) @ rot('Y', roll - sway * 0.6)}
    for bn, D in worlds.items(): rotate_about_head(pbs[bn], D)
    vl.update()
    for s in ("l", "r"):                         # hands rest where the clip has them, sliding a little as the body comes forward
        near = min(("l", "r"), key=lambda u: (ref[f"hand_{s}"].to_translation() - pbs[f"calf_{u}"].matrix.to_translation()).length)
        target = ref[f"hand_{s}"].to_translation() + ref[f"knee_{near}"] * (TUNE["slide"].get(s, 0.0) * e) + UP * lift(f, s)
        two_bone_ik(f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}", target, ref[f"abend_{s}"])
        set_world_rot(pbs[f"hand_{s}"], ref[f"hand_{s}"].to_quaternion()); vl.update()
        d_tw = wrap(twist_angle(pbs[f"hand_{s}"].matrix_basis.to_quaternion(), cal[f"hand_axis_{s}"]) - twist_angle(ref[f"hq_{s}"], cal[f"hand_axis_{s}"]))
        for name, axis, frac in cal[f"twist_{s}"]:
            tb = pbs[name]; tb.rotation_quaternion = tb.rotation_quaternion @ Quaternion(axis, frac * d_tw)
    vl.update()
    for bn in bones: newq[bn][f] = pbs[bn].matrix_basis.to_quaternion()
for bn in bones:
    curves = [fc[(bn, "rotation_quaternion", ch)] for ch in range(4)]
    for f in touched:
        q = newq[bn][f]
        ref_q = Quaternion([c.evaluate(f) for c in curves])
        if ref_q.dot(q) < 0: q = -q               # stay on the shipped curve's side of the sphere
        for ch in range(4): curves[ch].keyframe_points.insert(f, q[ch], options={'FAST'}).interpolation = 'LINEAR'
    for c in curves: c.update()
for o in meshes: o.hide_viewport = False

# ---- face: a small "I see" in the double take (brows lift on the lean, a slight smile through the nods)
def face_add(f):
    e = lean(f)
    return {"browInnerUp": TUNE["brow"] * e, "browOuterUpLeft": 0.6 * TUNE["brow"] * e, "browOuterUpRight": 0.6 * TUNE["brow"] * e,
            "mouthSmileLeft": 0.10 * e, "mouthSmileRight": 0.10 * e, "eyeSquintLeft": 0.10 * e, "eyeSquintRight": 0.10 * e}
names = set(face_add(a2).keys())
for o in meshes:
    key = o.data.shape_keys
    if not key or not key.animation_data or not key.animation_data.action: continue
    existing = {c.data_path.split('"')[1]: c for c in fcurves_of(key.animation_data.action) if c.data_path.startswith("key_blocks")}
    for name in names:
        c = existing.get(name)
        if c is None or name not in key.key_blocks: continue
        vals = {f: max(0.0, min(1.0, c.evaluate(f) + face_add(f)[name])) for f in range(a2, b2 + 1)}
        for f, v in vals.items(): c.keyframe_points.insert(f, v, options={'FAST'}).interpolation = 'LINEAR'
        c.update()

after = {f: head_elevation(f) for f in range(f0, f1 + 1)}
def swing(a, b): return round(after[a] - min(after[f] for f in range(a, b + 1)), 1)
sc.frame_set(a2); chest0 = pbs["spine_03"].matrix.to_translation().copy(); hand0 = {s: pbs[f"hand_{s}"].matrix.to_translation().copy() for s in "lr"}
head0 = pbs["head"].matrix.to_translation().copy(); sh0 = pbs["upperarm_l"].matrix.to_translation().copy()
reach = head_reach = shoulder_reach = slip = 0.0
for f in range(a2, b2 + 1):
    sc.frame_set(f); reach = max(reach, chest0.y - pbs["spine_03"].matrix.to_translation().y)
    head_reach = max(head_reach, head0.y - pbs["head"].matrix.to_translation().y)
    shoulder_reach = max(shoulder_reach, sh0.y - pbs["upperarm_l"].matrix.to_translation().y)
def front_travel(a, b):
    out = {}
    for name in ("upperarm_l", "upperarm_r", "hand_l", "hand_r", "head"):
        sc.frame_set(a); p0 = pbs[name].matrix.to_translation().copy(); side = up = 0.0
        for f in range(a, b + 1):
            sc.frame_set(f); p = pbs[name].matrix.to_translation()
            side = max(side, abs(p.x - p0.x)); up = max(up, abs(p.z - p0.z))
        out[name] = (round(side, 1), round(up, 1))
    return out
front, front1 = front_travel(a2, b2), front_travel(a1, b1)
print("[NODBOOST]", tag, {"clip_frames": [f0, f1], "single_window": [a1, b1], "double_window": [a2, b2],
      "single_dip_before_deg": round(before[a1] - min(before.values()), 1), "single_dip_after_deg": swing(a1, b1),
      "double_first_dip_deg": swing(a2, b2), "double_chest_forward_cm": round(reach, 1), "double_shoulder_forward_cm": round(shoulder_reach, 1), "double_head_forward_cm": round(head_reach, 1),
      "double_front_view_cm": front, "single_front_view_cm": front1, "window_edges_unchanged": all(abs(after[f] - (before.get(f, after[f]))) < 0.05 for f in (a1, b1))}, flush=True)
sc.frame_start, sc.frame_end = f0, f1; sc.frame_set(a2 + 12)
for marker, frame in (("single_in", a1), ("single_out", b1), ("double_in", a2), ("double_out", b2)): sc.timeline_markers.new(marker, frame=frame)
bpy.ops.wm.save_as_mainfile(filepath=out_blend)
print("[NODBOOST] saved", out_blend, flush=True)
