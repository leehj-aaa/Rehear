"""AL_01 agreement_nod (male): the first real nod sits 5.1 s into a one-shot that Unity plays from its first frame,
so the listener agrees five seconds after the point he agrees with. (The female clip nods at 1.9 s and is left alone.)

This retimes the clip and authors no pose: the quiet lead-in is dropped (the first frames ease from the shipped start
pose straight into the moment just before the nod), everything from the nod on plays at its authored speed, and the
time gained goes to the settle at the end. First and last frame, clip length and every pose come from the shipped
clip (leg spread, hands and face included), so it still loops.

blender -b --python al01_nod_earlier.py -- <shipped.fbx> <work.blend>
"""
import bpy, math, sys
from mathutils import Vector

src, out_blend = sys.argv[sys.argv.index("--") + 1:][:2]
LEAD = 10                    # frames that ease from the start pose into the nod
BEFORE_NOD = 8               # frames of the lead-in kept in front of the first downward movement
DIP = 4.0                    # degrees below the resting pitch that count as a nod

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
def head_dip():
    """Degrees the face points below where it points on the first frame, per frame."""
    sc.frame_set(f0); R0 = pbs["head"].matrix.to_3x3(); axes = [Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1))]
    fi = max(range(3), key=lambda i: abs((R0 @ axes[i]).y)); fwd = axes[fi] * (1 if (R0 @ axes[fi]).y < 0 else -1)
    pitch = {}
    for f in range(f0, f1 + 1):
        sc.frame_set(f); v = (pbs["head"].matrix.to_3x3() @ fwd).normalized(); pitch[f] = math.degrees(math.asin(max(-1, min(1, v.z))))
    return {f: pitch[f0] - pitch[f] for f in pitch}
def nods(dip):
    out = []; inside = False
    for f in range(f0, f1 + 1):
        if dip[f] > DIP and not inside: inside = True; out.append([f, f, dip[f], f])     # start, peak, depth, end
        elif inside:
            if dip[f] > out[-1][2]: out[-1][1], out[-1][2] = f, dip[f]
            out[-1][3] = f
            if dip[f] < DIP / 2: inside = False
    return out
before = head_dip(); found = nods(before)
first = found[0]
# Where the head starts going down for the first nod: the highest point it reaches in the two seconds before the
# bottom of the nod (it drifts a little lower long before, which is not the nod).
window = range(max(f0, first[1] - 60), first[1] + 1)
level = min(before[f] for f in window)
on = max(f for f in window if before[f] <= level + 0.5)
A = max(0, on - f0 - BEFORE_NOD)                 # the lead-in ends here in the shipped clip
E = min(n, found[-1][3] - f0 + 15)               # the last nod is over here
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
after = head_dip()
t = lambda f: round((f - f0) / 30, 2)
print("[AL01]", {"clip_frames": [f0, f1], "lead_in_dropped_s": round(A / 30, 2), "first_nod_starts_down_s": round((on - f0) / 30, 2),
      "nods_before (peak s, deg)": [(t(x[1]), round(x[2])) for x in found],
      "nods_after (peak s, deg)": [(t(x[1]), round(x[2])) for x in nods(after)],
      "ends_same": abs(after[f1] - before[f1]) < 1e-3}, flush=True)
# Blender's FBX round trip moves a take one frame later; keep the shipped timing.
for action in actions:
    for c in fcurves_of(action):
        for kp in c.keyframe_points: kp.co[0] -= 1
        c.update()
sc.frame_start, sc.frame_end = f0 - 1, f1 - 1; sc.frame_set(f0 - 1)
bpy.ops.wm.save_as_mainfile(filepath=out_blend)
print("[AL01] saved", out_blend, flush=True)
