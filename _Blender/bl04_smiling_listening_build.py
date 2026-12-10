"""New looping variation BL_04.smiling_listening (F/M): warm, sustained smile while listening, built on
BL_01_neutral_listening. Every added motion is periodic over the clip so the loop stays seamless.
"""
import bpy, math, os, json
from mathutils import Vector, Matrix, Quaternion

base = r"D:\Github\ReHear\Assets\06_Animation\Clips"
SRC = {"F": base + r"\Female\BL_01_neutral_listening_F.fbx", "M": base + r"\Male\BL_01_neutral_listening_M.fbx"}
OUT_BLEND = r"D:\Github\ReHear\_Blender\BL_04_smiling_listening_Review.blend"
OUT = r"C:\Users\BORA\AppData\Local\Temp\claude\629a55d95521051f\20e8790c-6d9e-462b-9529-9df3867f6663\scratchpad\bl04"
os.makedirs(OUT, exist_ok=True)
STYLE = {"F": dict(sign=+1.0, smile=0.55, beats=(0.28, 0.66), tilt=3.0, nods=(0.40, 0.78), nod_amp=3.5, phase=0.0),
         "M": dict(sign=-1.0, smile=0.45, beats=(0.18, 0.60), tilt=2.0, nods=(0.33,), nod_amp=4.0, phase=0.37)}

bpy.ops.wm.read_factory_settings(use_empty=True); sc = bpy.context.scene; sc.render.fps = 30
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
def nod(f, start, period, amp):
    if f < start or f > start + period: return 0.0
    return amp * math.sin(math.pi * (f - start) / period)
def rot(axis, deg): return Matrix.Rotation(math.radians(deg), 3, axis)
def world_to_basis_q(pb, D):
    R = pb.matrix.to_3x3().normalized(); return (R.inverted() @ D @ R).to_quaternion()

def imp(tag, x):
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=SRC[tag], automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
    objs = [o for o in bpy.data.objects if o not in before]
    arm = next(o for o in objs if o.type == "ARMATURE"); arm.name = f"root_{tag}"
    act = arm.animation_data.action; act.name = f"BL_04_smiling_listening_{tag}"
    for layer in act.layers:
        for strip in layer.strips:
            for cb in strip.channelbags:
                for fc in [fc for fc in cb.fcurves if not fc.data_path.startswith("pose.bones")]: cb.fcurves.remove(fc)
    arm.location = (x, 0, 0)
    col = bpy.data.collections.new(f"BL_04_smiling_listening_{tag}"); sc.collection.children.link(col)
    for o in objs:
        for c in list(o.users_collection): c.objects.unlink(o)
        col.objects.link(o)
    return arm

LOG = []
def author(tag, arm):
    S = STYLE[tag]; sign = S["sign"]
    act = arm.animation_data.action
    f0, f1 = (int(round(v)) for v in act.frame_range); L = f1 - f0   # loop period in frames (last frame == first frame)
    def per(f, cycles, phase=0.0): return math.sin(2 * math.pi * (cycles * (f - f0) / L + phase + S["phase"]))
    fc = {}
    for c in fcurves_of(act):
        if c.data_path.startswith("pose.bones"):
            fc[(c.data_path.split('"')[1], c.data_path.rsplit(".", 1)[1], c.array_index)] = c
    def key_index(curve): return {int(round(kp.co[0])): i for i, kp in enumerate(curve.keyframe_points)}
    bones = [b for b in ("spine_01", "spine_02", "spine_03", "neck_01", "head", "clavicle_l", "clavicle_r") if (b, "rotation_quaternion", 0) in fc]
    kidx = {b: key_index(fc[(b, "rotation_quaternion", 0)]) for b in bones}
    newq = {b: {} for b in bones}
    beats = [f0 + int(L * p) for p in S["beats"]]
    nods = [f0 + int(L * p) for p in S["nods"]]
    for f in range(f0, f1 + 1):
        sc.frame_set(f)
        warm = sum(pulse(f, b, 14, 20, 30) for b in beats)                 # smile widening beats (fully inside the loop)
        nodv = sum(nod(f, n, 14, S["nod_amp"]) for n in nods)
        breath = per(f, 3)                                                  # 3 breaths per loop
        sway = per(f, 1); sway2 = per(f, 2, 0.25)
        yaw = 1.2 * sway + sign * 1.0 * warm
        pitch = 1.0 * warm + nodv - 0.6 * breath
        roll = sign * (S["tilt"] + 1.2 * sway2) + sign * 1.5 * warm
        D_head = rot('Z', yaw) @ rot('X', pitch) @ rot('Y', roll)
        D_neck = rot('Z', yaw * 0.3) @ rot('X', pitch * 0.35) @ rot('Y', roll * 0.3)
        D_s1 = rot('X', -1.5 - 0.6 * warm) @ rot('Y', sign * 0.8 * sway)
        D_s2 = rot('X', -1.0 + 0.5 * breath) @ rot('Y', sign * 0.6 * sway)
        D_s3 = rot('X', 0.7 * breath) @ rot('Z', sign * 1.0 * sway2)
        D_cl = rot('Y', 0.6 * breath - 0.8 * warm); D_cr = rot('Y', -0.6 * breath + 0.8 * warm)
        worlds = {"head": D_head, "neck_01": D_neck, "spine_01": D_s1, "spine_02": D_s2, "spine_03": D_s3, "clavicle_l": D_cl, "clavicle_r": D_cr}
        for b in bones:
            pb = arm.pose.bones[b]; newq[b][f] = pb.matrix_basis.to_quaternion() @ world_to_basis_q(pb, worlds[b])
    for b in bones:
        prev = None
        for f in range(f0, f1 + 1):
            q = newq[b][f]
            if prev is not None and prev.dot(q) < 0: q = -q
            prev = q; i = kidx[b].get(f)
            if i is None: continue
            for ch in range(4): fc[(b, "rotation_quaternion", ch)].keyframe_points[i].co[1] = q[ch]
        for ch in range(4): fc[(b, "rotation_quaternion", ch)].update()
    # face: sustained warm smile with slow life, bigger on the beats
    def face_add(f):
        warm = sum(pulse(f, b, 14, 20, 30) for b in beats); life = 0.06 * per(f, 2, 0.1)
        s = S["smile"] + life + 0.28 * warm
        return {"mouthSmileLeft": s, "mouthSmileRight": s * 0.95, "cheekSquintLeft": 0.45 * s, "cheekSquintRight": 0.45 * s,
                "eyeSquintLeft": 0.22 * s, "eyeSquintRight": 0.22 * s, "mouthDimpleLeft": 0.3 * s, "mouthDimpleRight": 0.3 * s,
                "browInnerUp": 0.08 + 0.12 * warm, "browOuterUpLeft": 0.06 * warm, "browOuterUpRight": 0.06 * warm,
                "mouthPressLeft": 0.08 * s, "mouthPressRight": 0.08 * s, "jawOpen": 0.04 * warm}
    names = set(face_add(f0).keys()); touched = 0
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
    LOG.append(f"{tag}: frames {f0}-{f1} (loop {L}f = {L/30:.1f}s) beats {beats} nods {nods} face meshes {touched}")

arms = {tag: imp(tag, x) for tag, x in (("F", -0.6), ("M", 0.6))}
for tag, arm in arms.items(): author(tag, arm)
f_act = arms["F"].animation_data.action; m_act = arms["M"].animation_data.action
sc.frame_start = int(min(f_act.frame_range[0], m_act.frame_range[0])); sc.frame_end = int(max(f_act.frame_range[1], m_act.frame_range[1]))
sc.frame_set(sc.frame_start + 40)
bpy.context.view_layer.objects.active = arms["M"]
bpy.ops.wm.save_as_mainfile(filepath=OUT_BLEND)
# review renders
cam_data = bpy.data.cameras.new("C"); cam = bpy.data.objects.new("C", cam_data); sc.collection.objects.link(cam); sc.camera = cam
sc.render.engine = 'BLENDER_WORKBENCH'; sc.display.shading.light = 'STUDIO'
def shot(name, target, offset, lens, frame, w, h, only=None, single=False):
    sc.frame_set(frame); sc.render.resolution_x, sc.render.resolution_y = w, h
    sc.display.shading.color_type = 'SINGLE' if single else 'MATERIAL'; sc.display.shading.single_color = (0.78, 0.74, 0.72)
    for o in bpy.data.objects:
        if o.type == "MESH": o.hide_render = bool(only) and o.parent != only
    cam.location = target + offset; cam.rotation_euler = (target - cam.location).to_track_quat('-Z', 'Y').to_euler(); cam_data.lens = lens
    sc.render.filepath = f"{OUT}/{name}.png"; bpy.ops.render.render(write_still=True)
mid = sc.frame_start + (sc.frame_end - sc.frame_start) // 2
shot("pair_mid", Vector((0, 0, 0.6)), Vector((0.8, -4.0, 1.0)), 45, mid, 1200, 700)
for tag, arm in arms.items():
    mw = arm.matrix_world; L = int(arm.animation_data.action.frame_range[1] - arm.animation_data.action.frame_range[0]); f0 = int(arm.animation_data.action.frame_range[0])
    for label, fr in (("rest", f0 + 5), ("beat", f0 + int(L * STYLE[tag]["beats"][0]) + 20)):
        sc.frame_set(fr); eye = (mw @ arm.pose.bones["eye.L"].head + mw @ arm.pose.bones["eye.R"].head) / 2
        shot(f"{tag}_face_{label}_f{fr}", eye + Vector((0, 0, -0.03)), Vector((0, -0.62, 0.06)), 75, fr, 800, 800, arm, True)
for line in LOG: print("[BL04]", line, flush=True)
print("[BL04] saved", OUT_BLEND, "range", sc.frame_start, sc.frame_end, flush=True)
