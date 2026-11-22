"""Richer positive facial expression for a listening clip (written for AL_01 active_following).

The clip's own face animation stays and is made stronger (smile, cheeks, eyes, brows swing further from where they
start), and a few extra positive beats are added in between: a warm smile, a brow flash of interest, a narrowed-eye
"I see" smile. Everything is zero on the first and last frame, so the clip still loops, and every face mesh of the
character gets the same curves (the shared face needs them on each mesh).

blender -b --python face_positive_boost.py -- <clip.fbx | work.blend> <out.blend> [render folder]

A .fbx input is moved one frame earlier before saving (the FBX round trip moves a take one frame later); a .blend
input is taken as already prepared.
"""
import bpy, math, os, sys

args = sys.argv[sys.argv.index("--") + 1:]
src, out_blend = args[:2]
RENDER = args[2] if len(args) > 2 else None
# how much further the clip's own expression swings from its first-frame value
GAIN = {"mouthSmileLeft": 1.55, "mouthSmileRight": 1.55, "cheekSquintLeft": 1.4, "cheekSquintRight": 1.4,
        "eyeSquintLeft": 1.2, "eyeSquintRight": 1.2, "browInnerUp": 1.25, "browOuterUpLeft": 1.3, "browOuterUpRight": 1.3,
        "mouthDimpleLeft": 1.3, "mouthDimpleRight": 1.3}
# extra beats; each is (shape: amount) at its peak
BEATS = {"warm": {"mouthSmileLeft": .34, "mouthSmileRight": .30, "cheekSquintLeft": .30, "cheekSquintRight": .28, "eyeSquintLeft": .20,
                  "eyeSquintRight": .20, "mouthDimpleLeft": .14, "mouthDimpleRight": .12, "browOuterUpLeft": .08, "browOuterUpRight": .08},
         "interest": {"browInnerUp": .30, "browOuterUpLeft": .36, "browOuterUpRight": .32, "eyeWideLeft": .22, "eyeWideRight": .22,
                      "mouthSmileLeft": .16, "mouthSmileRight": .18, "jawOpen": .05, "mouthUpperUpLeft": .05, "mouthUpperUpRight": .05},
         "i_see": {"mouthSmileLeft": .26, "mouthSmileRight": .20, "eyeSquintLeft": .30, "eyeSquintRight": .28, "cheekSquintLeft": .22,
                   "cheekSquintRight": .20, "mouthPressLeft": .12, "mouthPressRight": .10, "browDownLeft": .06, "browDownRight": .06,
                   "noseSneerLeft": .06, "noseSneerRight": .05}}
LIMIT = {"mouthSmileLeft": .92, "mouthSmileRight": .92}

if src.lower().endswith(".blend"):
    bpy.ops.wm.open_mainfile(filepath=src); from_fbx = False
else:
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=src, automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True); from_fbx = True
sc = bpy.context.scene; sc.render.fps = 30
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
def bump(u, a, b):
    if u <= a or u >= b: return 0.0
    x = (u - a) / (b - a)                       # quick to arrive, slower to fade, like a real expression
    return math.sin(math.pi * x ** 0.75) ** 2

# beats spread over the clip, away from its ends; one every 2 seconds or so, each about 1.6 s long
seconds = n / 30.0
count = max(3, int(round(seconds / 2.1)))
kinds = ["interest", "warm", "i_see", "warm", "interest", "i_see"]
beats = []
for i in range(count):
    centre = (0.10 + 0.82 * (i + 0.5) / count) + (0.012 if i % 2 else -0.012)
    half = min(0.8 / seconds, 0.41 / count)
    beats.append((kinds[i % len(kinds)], max(0.03, centre - half), min(0.97, centre + half)))
def added(name, u):
    return sum(BEATS[kind].get(name, 0.0) * bump(u, a, b) for kind, a, b in beats)
names = set(GAIN) | {nm for kind in BEATS.values() for nm in kind}

report = {}; touched = 0
for o in meshes:
    key = o.data.shape_keys
    if not key or not key.animation_data or not key.animation_data.action: continue
    action = key.animation_data.action; cb = channelbag_of(action, key.animation_data.action_slot)
    existing = {c.data_path.split('"')[1]: c for c in cb.fcurves if c.data_path.startswith("key_blocks")}
    for name in sorted(names):
        if name not in key.key_blocks: continue
        c = existing.get(name)
        old = [c.evaluate(f) for f in range(f0, f1 + 1)] if c else [0.0] * (n + 1)
        if c is None: c = cb.fcurves.new(f'key_blocks["{name}"].value', index=0, group_name="Face")
        start = old[0]; gain = GAIN.get(name, 1.0); top = LIMIT.get(name, 1.0)
        new = []
        for k, v in enumerate(old):
            u = k / n; edge = min(1.0, u / 0.04, (1 - u) / 0.04)          # the gain fades in so the ends stay as shipped
            new.append(max(0.0, min(top, start + (v - start) * (1 + (gain - 1) * edge) + added(name, u))))
        new[-1] = old[-1]
        pts = c.keyframe_points
        while len(pts): pts.remove(pts[0], fast=True)
        pts.add(n + 1)
        for k, v in enumerate(new):
            pts[k].co = (f0 + k, v); pts[k].interpolation = 'LINEAR'
        c.update()
        if name in ("mouthSmileLeft", "cheekSquintLeft", "browOuterUpLeft", "browInnerUp", "eyeSquintLeft", "eyeWideLeft"):
            report[name] = (round(max(old), 2), round(max(new), 2), round(sum(1 for v in old if v > .25) / 30, 1), round(sum(1 for v in new if v > .25) / 30, 1))
    touched += 1
print("[FACEBOOST]", os.path.basename(src), {"seconds": round(seconds, 1), "face_meshes": touched,
      "beats (kind, from s, to s)": [(k, round(a * seconds, 1), round(b * seconds, 1)) for k, a, b in beats],
      "shape: (max before, max after, seconds above .25 before, after)": report}, flush=True)
if from_fbx:
    actions = [act] + [o.data.shape_keys.animation_data.action for o in meshes if o.data.shape_keys
                       and o.data.shape_keys.animation_data and o.data.shape_keys.animation_data.action]
    for action in actions:
        for c in fcurves_of(action):
            for kp in c.keyframe_points: kp.co[0] -= 1
            c.update()
    f0 -= 1; f1 -= 1
sc.frame_start, sc.frame_end = f0, f1; sc.frame_set(f0)
bpy.ops.wm.save_as_mainfile(filepath=out_blend)
print("[FACEBOOST] saved", out_blend, flush=True)
if RENDER:
    os.makedirs(RENDER, exist_ok=True)
    from mathutils import Vector
    cam_data = bpy.data.cameras.new("C"); cam = bpy.data.objects.new("C", cam_data); sc.collection.objects.link(cam); sc.camera = cam
    sc.render.engine = 'BLENDER_WORKBENCH'; sc.display.shading.light = 'STUDIO'; sc.display.shading.color_type = 'SINGLE'
    sc.display.shading.single_color = (.78, .74, .7); sc.display.shading.show_cavity = True
    sc.render.resolution_x, sc.render.resolution_y = 420, 420; cam_data.lens = 85
    tag = os.path.splitext(os.path.basename(out_blend))[0]
    shots = [("start", 0.0)] + [(kind, (a + (b - a) * 0.42)) for kind, a, b in beats]
    for i, (kind, u) in enumerate(shots):
        sc.frame_set(f0 + int(round(u * n)))
        head = arm.matrix_world @ arm.pose.bones["head"].head; target = head + Vector((0, 0, .05))
        cam.location = target + Vector((0.05, -.8, .02)); cam.rotation_euler = (target - cam.location).to_track_quat('-Z', 'Y').to_euler()
        sc.render.filepath = os.path.join(RENDER, f"{tag}_face_{i}_{kind}.png"); bpy.ops.render.render(write_still=True)
    sc.frame_set(f0)
