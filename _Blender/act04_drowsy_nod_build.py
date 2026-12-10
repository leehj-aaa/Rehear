"""ACT_04 drowsy nod: the shipped clip is a held dozing pose (arms crossed, head bowed, about 2.6 deg of movement).
This layers the nod itself on it, additively, zero at the first and last frame so the clip still loops:

  0.2-0.9 s  fights sleep: the head comes up about 16 deg from the bowed pose, lids a little less heavy
  0.9-1.6 s  goes under: the head sinks about 18 deg in two stages (a small catch on the way), lolling to one side,
             shoulders sagging, mouth slack
  1.8-2.0 s  startles: the head jerks up about 24 deg in six frames, shoulders lift, eyes open, brows up
  2.0-2.9 s  awake: two blinks, lips pressed
  2.9-5.0 s  drifts back into the dozing pose

Unity plays the first 2.8-4.2 s of this clip (server duration 3 s, extended to the yawn / breath sound at 1.35 s), so
the drop and the startle sit inside the first two seconds. The crossed arms ride with the torso; legs are untouched.

blender -b --python act04_drowsy_nod_build.py -- <shipped.fbx> <work.blend>
"""
import bpy, math, sys
from mathutils import Vector, Matrix, Quaternion

src, out_blend = sys.argv[sys.argv.index("--") + 1:][:2]
# (frame after the clip start, value); eased between keys
UP_DEG = [(0, 0), (6, 0), (27, 16), (36, 9.5), (39, 10.5), (48, -2), (54, -2), (60, 22), (66, 18), (74, 14), (86, 14), (150, 0), (191, 0)]
LOLL = [(0, 0), (27, 0), (48, 6), (54, 6), (60, 0), (191, 0)]                      # head roll to one side while going under
SAG = [(0, 0), (27, -1.0), (48, 2.5), (54, 2.5), (60, -3.0), (74, -2.0), (86, -2.0), (150, 0), (191, 0)]   # torso forward (+) / upright (-)
SHRUG = [(0, 0), (27, 0), (54, -1.0), (60, 3.5), (70, 1.0), (86, 0.5), (150, 0), (191, 0)]
FACE = {
    "eyeBlink": [(0, 0), (27, -0.15), (48, 0.40), (54, 0.40), (59, -0.60), (66, -0.55), (70, 0.30), (73, -0.50), (80, 0.30), (84, -0.45), (110, -0.20), (150, 0), (191, 0)],
    "eyeWide": [(0, 0), (54, 0), (59, 0.50), (66, 0.30), (86, 0.10), (110, 0), (191, 0)],
    "browUp": [(0, 0), (27, 0.20), (48, 0), (54, 0), (59, 0.55), (70, 0.35), (86, 0.20), (150, 0), (191, 0)],
    "browDown": [(0, 0), (54, 0), (59, -0.50), (86, -0.35), (150, 0), (191, 0)],
    "jawOpen": [(0, 0), (40, 0), (48, 0.10), (54, 0.10), (59, 0.16), (64, 0.04), (80, 0), (191, 0)],
    "mouthFrown": [(0, 0), (54, 0), (59, -0.30), (86, -0.25), (150, 0), (191, 0)],
    "mouthPress": [(0, 0), (66, 0), (74, 0.30), (90, 0.20), (150, 0), (191, 0)]}
SHAPES = {"eyeBlinkLeft": ("eyeBlink", 1), "eyeBlinkRight": ("eyeBlink", 1), "eyeWideLeft": ("eyeWide", 1), "eyeWideRight": ("eyeWide", 1),
          "browInnerUp": ("browUp", 1), "browOuterUpLeft": ("browUp", .7), "browOuterUpRight": ("browUp", .7),
          "browDownLeft": ("browDown", 1), "browDownRight": ("browDown", 1), "jawOpen": ("jawOpen", 1),
          "mouthFrownLeft": ("mouthFrown", 1), "mouthFrownRight": ("mouthFrown", 1), "mouthPressLeft": ("mouthPress", 1), "mouthPressRight": ("mouthPress", 1)}

bpy.ops.wm.read_factory_settings(use_empty=True); sc = bpy.context.scene; sc.render.fps = 30; vl = bpy.context.view_layer
bpy.ops.import_scene.fbx(filepath=src, automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
arm = next(o for o in bpy.data.objects if o.type == "ARMATURE"); arm.name = "root"
meshes = [o for o in bpy.data.objects if o.type == "MESH" and o.parent == arm]
act = arm.animation_data.action
f0, f1 = (int(round(v)) for v in act.frame_range)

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
def curve(keys, t):
    if t <= keys[0][0]: return keys[0][1]
    for (t0, a), (t1, b) in zip(keys, keys[1:]):
        if t <= t1: return a + (b - a) * ss((t - t0) / (t1 - t0))
    return keys[-1][1]
def rot(axis, deg): return Matrix.Rotation(math.radians(deg), 3, axis)
def rotate_about_head(pb, R3):
    h = pb.matrix.to_translation(); M = pb.matrix.copy()
    pb.matrix = Matrix.Translation(h) @ R3.to_4x4() @ Matrix.Translation(-h) @ M

pbs = arm.pose.bones
for o in meshes: o.hide_viewport = True
fc = {}
for c in fcurves_of(act):
    if c.data_path.startswith("pose.bones"):
        fc[(c.data_path.split('"')[1], c.data_path.rsplit(".", 1)[1], c.array_index)] = c
bones = [b for b in ["spine_02", "spine_03", "neck_01", "head", "clavicle_l", "clavicle_r"] if (b, "rotation_quaternion", 0) in fc]
frames = list(range(f0, f1 + 1))
sc.frame_set(f0); R0 = pbs["head"].matrix.to_3x3()
axes = [Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1))]
best = max(((abs((R0 @ ax).y), i, 1 if (R0 @ ax).y < 0 else -1) for i, ax in enumerate(axes))); face_axis = axes[best[1]] * best[2]
def elevation():
    v = (pbs["head"].matrix.to_3x3() @ face_axis).normalized(); return math.degrees(math.asin(max(-1, min(1, v.z))))
before = {}
for f in frames:
    sc.frame_set(f); before[f] = elevation()

newq = {b: {} for b in bones}
for f in frames:
    sc.frame_set(f); t = f - f0
    up = curve(UP_DEG, t); loll = curve(LOLL, t); sag = curve(SAG, t); shrug = curve(SHRUG, t)
    # X: + folds forward / chin down, so lifting the head is negative; Y rolls the head to the side
    worlds = {"spine_02": rot('X', sag * 0.5), "spine_03": rot('X', sag * 0.5 - up * 0.10) @ rot('Y', loll * 0.15),
              "clavicle_l": rot('Y', -shrug), "clavicle_r": rot('Y', shrug),
              "neck_01": rot('X', -up * 0.30 - sag * 0.3) @ rot('Y', loll * 0.25),
              "head": rot('X', -up * 0.60 - sag * 0.2) @ rot('Y', loll * 0.60)}
    for bn, D in worlds.items(): rotate_about_head(pbs[bn], D)
    vl.update()
    for bn in bones: newq[bn][f] = pbs[bn].matrix_basis.to_quaternion()
for bn in bones:
    curves = [fc[(bn, "rotation_quaternion", ch)] for ch in range(4)]
    for f in frames:
        q = newq[bn][f]; ref_q = Quaternion([c.evaluate(f) for c in curves])
        if ref_q.dot(q) < 0: q = -q
        for ch in range(4): curves[ch].keyframe_points.insert(f, q[ch], options={'FAST'}).interpolation = 'LINEAR'
    for c in curves: c.update()
for o in meshes: o.hide_viewport = False

# ---- face, on top of the clip's own sleepy expression
touched = 0
for o in meshes:
    key = o.data.shape_keys
    if not key or not key.animation_data or not key.animation_data.action: continue
    cb = channelbag_of(key.animation_data.action, key.animation_data.action_slot)
    existing = {c.data_path.split('"')[1]: c for c in cb.fcurves if c.data_path.startswith("key_blocks")}
    for name, (env, gain) in SHAPES.items():
        if name not in key.key_blocks: continue
        c = existing.get(name)
        base = {f: (c.evaluate(f) if c else key.key_blocks[name].value) for f in frames}
        if c is None: c = cb.fcurves.new(f'key_blocks["{name}"].value', index=0, group_name="Face")
        for f in frames:
            c.keyframe_points.insert(f, max(0.0, min(1.0, base[f] + gain * curve(FACE[env], f - f0))), options={'FAST'}).interpolation = 'LINEAR'
        c.update()
    touched += 1

after = {}
for f in frames:
    sc.frame_set(f); after[f] = elevation()
rel = {f: after[f] - before[f] for f in frames}
top1 = max(frames[:40], key=lambda f: rel[f]); bottom = min(frames[30:60], key=lambda f: rel[f]); top2 = max(frames[50:75], key=lambda f: rel[f])
print("[ACT04]", {"clip_frames": [f0, f1], "head_before_range_deg": round(max(before.values()) - min(before.values()), 1),
      "lift_deg": round(rel[top1], 1), "drop_deg": round(rel[top1] - rel[bottom], 1), "drop_seconds": round((bottom - top1) / 30, 2),
      "startle_deg": round(rel[top2] - rel[bottom], 1), "startle_frames": top2 - bottom, "startle_at_s": round((bottom - f0) / 30, 2),
      "ends_unchanged": abs(rel[f0]) < 0.01 and abs(rel[f1]) < 0.01, "face_meshes": touched}, flush=True)
sc.frame_start, sc.frame_end = f0, f1; sc.frame_set(f0 + 48)
bpy.ops.wm.save_as_mainfile(filepath=out_blend)
print("[ACT04] saved", out_blend, flush=True)
