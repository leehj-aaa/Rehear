"""CT_05 head_tilt_recheck: the shipped clips already tilt the head 17 deg (F) / 20 deg (M), but only 3.3 s (F) /
4.3 s (M) after the clip starts, and Unity plays this one-shot from its first frame. A listener therefore sits still
for seconds before the tilt that is supposed to answer something just said.

This retimes the clip and authors no pose: the quiet lead-in is dropped (the first frames ease from the shipped start
pose straight into the moment just before the tilt), the tilt plays at its authored speed, and the time gained is
given to the settle at the end. First and last frame, clip length and every pose come from the shipped clip (leg
spread, hands and face included), so it still loops.

blender -b --python ct05_tilt_earlier.py -- <shipped.fbx> <work.blend>
"""
import bpy, math, sys
from mathutils import Vector

src, out_blend = sys.argv[sys.argv.index("--") + 1:][:2]
LEAD = 10                    # frames that ease from the start pose into the tilt
BEFORE_TILT = 10             # frames of the lead-in kept in front of the first head movement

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
def ss(x):
    x = max(0.0, min(1.0, x)); return x * x * (3 - 2 * x)

pbs = arm.pose.bones
for o in meshes: o.hide_viewport = True
def head_roll():
    out = {}
    sc.frame_set(f0); R0 = pbs["head"].matrix.to_3x3(); axes = [Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1))]
    fi = max(range(3), key=lambda i: abs((R0 @ axes[i]).y)); fwd = axes[fi] * (1 if (R0 @ axes[fi]).y < 0 else -1)
    ui = max((i for i in range(3) if i != fi), key=lambda i: abs((R0 @ axes[i]).z)); up = axes[ui] * (1 if (R0 @ axes[ui]).z > 0 else -1)
    for f in range(f0, f1 + 1):
        sc.frame_set(f); R = pbs["head"].matrix.to_3x3(); v = (R @ fwd).normalized(); u = (R @ up).normalized()
        side = Vector((0, 0, 1)).cross(v).normalized(); out[f] = math.degrees(math.atan2(u.dot(side), u.z))
    return out
def tilt_timing(roll):
    moving = [f for f in roll if abs(roll[f] - roll[f0]) > 1.5]; peak = max(roll, key=lambda f: abs(roll[f] - roll[f0]))
    return moving[0] - f0, peak - f0, moving[-1] - f0, roll[peak] - roll[f0]
before = head_roll(); on, peak, end, deg = tilt_timing(before)
A = max(0, on - BEFORE_TILT)                 # the lead-in ends here in the shipped clip
E = min(n, end + 12)                         # the tilt and its return end here
def source(k):
    """Shipped-clip frame shown at new frame k (both counted from the clip start)."""
    if k <= E - A: return A + k
    return E + (k - (E - A)) * (n - E) / (n - (E - A))

actions = [act] + [o.data.shape_keys.animation_data.action for o in meshes if o.data.shape_keys
                   and o.data.shape_keys.animation_data and o.data.shape_keys.animation_data.action]
for action in actions:
    for c in fcurves_of(action):
        start = c.evaluate(f0)
        values = [c.evaluate(f0 + source(k)) for k in range(n + 1)]
        for k in range(LEAD): values[k] = start + (values[k] - start) * ss(k / LEAD)
        pts = c.keyframe_points
        while len(pts): pts.remove(pts[0], fast=True)
        pts.add(n + 1)
        for k, v in enumerate(values):
            pts[k].co = (f0 + k, v); pts[k].interpolation = 'LINEAR'
        c.update()
for o in meshes: o.hide_viewport = False
after = head_roll(); on2, peak2, end2, deg2 = tilt_timing(after)
print("[CT05]", {"clip_frames": [f0, f1], "tilt_before (start, peak, end s)": [round(x / 30, 2) for x in (on, peak, end)], "tilt_deg": round(deg, 1),
      "tilt_after (start, peak, end s)": [round(x / 30, 2) for x in (on2, peak2, end2)], "tilt_deg_after": round(deg2, 1),
      "ends_same": abs(after[f0] - before[f0]) < 1e-4 and abs(after[f1] - before[f1]) < 1e-4}, flush=True)
# Blender's FBX round trip moves a take one frame later; keep the shipped timing.
for action in actions:
    for c in fcurves_of(action):
        for kp in c.keyframe_points: kp.co[0] -= 1
        c.update()
sc.frame_start, sc.frame_end = f0 - 1, f1 - 1; sc.frame_set(f0 - 1)
bpy.ops.wm.save_as_mainfile(filepath=out_blend)
print("[CT05] saved", out_blend, flush=True)
