"""Shared tools for the ClaudeReview clip builds (Blender 5.1, headless).

Poses are dicts  bone -> (location Vector, rotation Quaternion, scale Vector)  of pose-bone matrix_basis, sampled from
clip FBXs by evaluating their F-curves. A clip is built frame by frame on one live "work" armature (the container,
imported from a clip of the right gender so it carries that gender's meshes): a base pose is set, IK and layers are
solved on top, and the resulting basis of every bone is stored. At the end every F-curve of the container action is
rewritten with the new frames, so the exported FBX keeps the shared 285-bone Generic rig and the face curves.

Armature space: centimetres, the listener's left is +x, forward is -y, up is +z.
"""
import bpy, math, os, re
from mathutils import Vector, Matrix, Quaternion

CLIPS = r"D:\Github\ReHear\Assets\06_Animation\Clips"
REVIEW = os.path.join(CLIPS, "ClaudeReview")
UP, FWD, LEFT = Vector((0, 0, 1)), Vector((0, -1, 0)), Vector((1, 0, 0))
SIDE = {"l": 1.0, "r": -1.0}
FPS = 30


def gpath(tag, name):
    return os.path.join(CLIPS, "Female" if tag == "F" else "Male", f"{name}_{tag}.fbx")


def fcurves_of(action):
    return [fc for layer in action.layers for strip in layer.strips for bag in strip.channelbags for fc in bag.fcurves]


def bag_of(action, slot):
    for layer in action.layers:
        for strip in layer.strips:
            return strip.channelbag(slot, ensure=True)


def clamp01(x): return max(0.0, min(1.0, x))
def ss(x): x = clamp01(x); return x * x * (3 - 2 * x)
def sms(x): x = clamp01(x); return x * x * x * (x * (6 * x - 15) + 10)
def win(t, a, b): return sms((t - a) / (b - a)) if b > a else (1.0 if t >= b else 0.0)
def base_name(name):
    head, _, tail = name.rpartition(".")
    return head if head and tail.isdigit() else name


# ---------------------------------------------------------------- bone groups
def is_leg(b): return re.match(r"(thigh|calf|foot|ball)_", b) is not None or b.startswith("ik_foot")
def arm_side(b):
    m = re.match(r"(clavicle|upperarm|lowerarm|hand|thumb|index|middle|ring|pinky)(_twist)?.*_([lr])$", b)
    return m.group(3) if m else None
def is_finger(b): return re.match(r"(thumb|index|middle|ring|pinky)_", b) is not None
def is_spine(b): return b.startswith("spine_")
def is_head(b): return not (is_leg(b) or arm_side(b) or is_spine(b) or b in ("pelvis",) or b.startswith("ik_"))


# ---------------------------------------------------------------- sampling
class Clip:
    """Every frame of a clip FBX as basis dicts, plus its face values; the imported objects are removed again."""

    def __init__(self, path, keep=False):
        before = set(bpy.data.objects)
        bpy.ops.import_scene.fbx(filepath=path, automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
        self.objects = [o for o in bpy.data.objects if o not in before]
        self.arm = next(o for o in self.objects if o.type == "ARMATURE")
        self.meshes = [o for o in self.objects if o.type == "MESH"]
        self.path = path
        act = self.arm.animation_data.action
        self.f0, self.f1 = (int(round(v)) for v in act.frame_range)
        self.n = self.f1 - self.f0 + 1
        self.bones = [pb.name for pb in self.arm.pose.bones]
        ch = {}
        for c in fcurves_of(act):
            if c.data_path.startswith("pose.bones"):
                ch[(c.data_path.split('"')[1], c.data_path.rsplit(".", 1)[1], c.array_index)] = c
        self.frames = []
        for k in range(self.n):
            f = self.f0 + k; pose = {}
            for b in self.bones:
                loc = Vector([ch[(b, "location", i)].evaluate(f) if (b, "location", i) in ch else 0.0 for i in range(3)])
                q = Quaternion([ch[(b, "rotation_quaternion", i)].evaluate(f) if (b, "rotation_quaternion", i) in ch else (1.0 if i == 0 else 0.0) for i in range(4)])
                sc = Vector([ch[(b, "scale", i)].evaluate(f) if (b, "scale", i) in ch else 1.0 for i in range(3)])
                q.normalize(); pose[b] = (loc, q, sc)
            self.frames.append(pose)
        self.face = []
        fcs = {}
        for m in self.meshes:
            key = m.data.shape_keys
            if key and key.animation_data and key.animation_data.action:
                for c in fcurves_of(key.animation_data.action):
                    if c.data_path.startswith("key_blocks"):
                        fcs[base_name(m.name) + "|" + c.data_path.split('"')[1]] = c
        for k in range(self.n):
            self.face.append({name: c.evaluate(self.f0 + k) for name, c in fcs.items()})
        if not keep:
            for o in self.objects: bpy.data.objects.remove(o)

    def at(self, k): return self.frames[max(0, min(self.n - 1, k))]
    def face_at(self, k): return self.face[max(0, min(self.n - 1, k))] if self.face else {}


def blend_pose(A, B, w):
    """w: a number or a function bone -> weight."""
    out = {}
    for b, (la, qa, sa) in A.items():
        lb, qb, sb = B[b]
        x = w(b) if callable(w) else w
        if x <= 0: out[b] = (la, qa, sa); continue
        if x >= 1: out[b] = (lb, qb, sb); continue
        if qa.dot(qb) < 0: qb = -qb
        out[b] = (la.lerp(lb, x), qa.slerp(qb, x), sa.lerp(sb, x))
    return out


def blend_face(A, B, w):
    keys = set(A) | set(B)
    return {k: A.get(k, 0.0) * (1 - w) + B.get(k, 0.0) * w for k in keys}


# ---------------------------------------------------------------- live armature
class Work:
    def __init__(self, arm):
        self.arm = arm; self.pbs = arm.pose.bones; self.vl = bpy.context.view_layer
        rest = arm.data.bones
        self.cal = {}
        for s in ("l", "r"):
            lo, hb = rest[f"lowerarm_{s}"], rest[f"hand_{s}"]
            self.cal[f"hand_axis_{s}"] = (hb.matrix_local.to_3x3().inverted() @ (hb.head_local - lo.head_local)).normalized()

    def set(self, pose):
        for b, (l, q, s) in pose.items():
            pb = self.pbs.get(b)
            if pb is not None: pb.matrix_basis = Matrix.LocRotScale(l, q, s)
        self.vl.update()

    def get(self):
        out = {}
        for pb in self.pbs:
            l, q, s = pb.matrix_basis.decompose(); out[pb.name] = (l, q.normalized(), s)
        return out

    def head(self, b): return self.pbs[b].matrix.to_translation()
    def rot(self, b): return self.pbs[b].matrix.to_quaternion()

    def rotate_about_head(self, b, R3):
        pb = self.pbs[b]; h = pb.matrix.to_translation(); M = pb.matrix.copy()
        pb.matrix = Matrix.Translation(h) @ R3.to_4x4() @ Matrix.Translation(-h) @ M
        self.vl.update()

    def set_world_rot(self, b, q):
        pb = self.pbs[b]; loc, _, sca = pb.matrix.decompose(); pb.matrix = Matrix.LocRotScale(loc, q, sca); self.vl.update()

    def bend_dir(self, root, mid, end):
        S, E, H = self.head(root), self.head(mid), self.head(end)
        ax = (H - S).normalized(); v = (E - S) - ax * (E - S).dot(ax)
        return v.normalized() if v.length > 1e-4 else Vector((0, 0, -1))

    def two_bone_ik(self, root, mid, end, target, pole_dir):
        S, E, H = self.head(root), self.head(mid), self.head(end)
        a = (E - S).length; b = (H - E).length
        d = target - S; reach = max(abs(a - b) + 0.5, min(d.length, (a + b) * 0.999)); axis = d.normalized()
        pole = pole_dir - axis * pole_dir.dot(axis)
        if pole.length < 1e-4: pole = (E - S) - axis * (E - S).dot(axis)
        pole.normalize()
        along = (a * a - b * b + reach * reach) / (2 * reach)
        E2 = S + axis * along + pole * math.sqrt(max(0.0, a * a - along * along))
        self.rotate_about_head(root, (E - S).rotation_difference(E2 - S).to_matrix())
        E, H = self.head(mid), self.head(end)
        self.rotate_about_head(mid, (H - E).rotation_difference(S + axis * reach - E).to_matrix())

    def measure(self, pose):
        """Positions and directions of the limbs in a pose (armature space)."""
        self.set(pose); m = {}
        for s in ("l", "r"):
            m[f"wrist_{s}"] = self.head(f"hand_{s}").copy(); m[f"hq_{s}"] = self.rot(f"hand_{s}")
            m[f"elbow_{s}"] = self.head(f"lowerarm_{s}").copy(); m[f"abend_{s}"] = self.bend_dir(f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}")
            m[f"ankle_{s}"] = self.head(f"foot_{s}").copy(); m[f"fq_{s}"] = self.rot(f"foot_{s}")
            m[f"knee_{s}"] = self.head(f"calf_{s}").copy(); m[f"lbend_{s}"] = self.bend_dir(f"thigh_{s}", f"calf_{s}", f"foot_{s}")
            m[f"shoulder_{s}"] = self.head(f"upperarm_{s}").copy()
        for b in ("pelvis", "spine_03", "spine_05", "head", "neck_01"):
            m[b] = self.head(b).copy()
        return m

    def plant_legs(self, mA):
        """Put both feet back where they are in measurement mA (the hips may have moved)."""
        for s in ("l", "r"):
            self.two_bone_ik(f"thigh_{s}", f"calf_{s}", f"foot_{s}", mA[f"ankle_{s}"], mA[f"lbend_{s}"])
            self.set_world_rot(f"foot_{s}", mA[f"fq_{s}"])


# ---------------------------------------------------------------- staged transition
def transition(work, A, B, n, plan, faceA=None, faceB=None):
    """Frames from pose A to pose B, one arm after the other along arcs.

    plan keys:
      spine, head: (start, end) in 0..1 of the transition
      arms: {side: (start, end, arc_forward_cm, arc_up_cm, arc_out_cm)} - the hand travels along a curve that bulges
            forward/up/out, so a forearm passes in front of the other instead of through it
      legs: "A" (feet stay planted where A has them, legs from A) or {side: (start, end, lift_cm, forward_cm)}
      fingers_late: share of each arm's window before the fingers start to change (default .45)
    Returns (poses, faces).
    """
    mA, mB = work.measure(A), work.measure(B)
    legs_A = plan.get("legs", "A") == "A"
    arms = plan["arms"]; late = plan.get("fingers_late", .45)
    out, faces = [], []
    for k in range(n):
        t = k / (n - 1) if n > 1 else 1.0
        sp = win(t, *plan["spine"]); hd = win(t, *plan["head"])
        def weight(b):
            if b == "pelvis": return sp          # the hips rock with the torso; with legs "A" the feet are re-planted
            if is_leg(b):
                if legs_A: return 0.0
                s = b[-1]
                if s not in plan["legs"]: return sp
                a0, a1 = plan["legs"][s][:2]; return win(t, a0, a1)
            s = arm_side(b)
            if s:
                a0, a1 = arms[s][:2]
                if is_finger(b):
                    if "fingers_early" in plan: return win(t, a0, a0 + plan["fingers_early"] * (a1 - a0))
                    return win(t, a0 + late * (a1 - a0), a1)
                return win(t, a0, a1)
            if is_spine(b): return sp
            return hd
        pose = blend_pose(A, B, weight)
        work.set(pose)
        # legs
        if legs_A:
            work.plant_legs(mA)
        else:
            for s in ("l", "r"):
                a0, a1, lift, fwd = plan["legs"][s]
                u = clamp01((t - a0) / (a1 - a0)); e = sms(u)
                target = mA[f"ankle_{s}"].lerp(mB[f"ankle_{s}"], e) + (UP * lift + FWD * fwd) * math.sin(math.pi * e)
                pole = mA[f"lbend_{s}"].lerp(mB[f"lbend_{s}"], e).normalized()
                work.two_bone_ik(f"thigh_{s}", f"calf_{s}", f"foot_{s}", target, pole)
                work.set_world_rot(f"foot_{s}", mA[f"fq_{s}"].slerp(mB[f"fq_{s}"] if mA[f"fq_{s}"].dot(mB[f"fq_{s}"]) >= 0 else -mB[f"fq_{s}"], e))
        # arms: a hand that has not started yet stays where it rests in A; afterwards it follows its arc to B
        for s in ("l", "r"):
            a0, a1, fwd, up, outw = arms[s]
            u = clamp01((t - a0) / (a1 - a0)); e = sms(u)
            bulge = math.sin(math.pi * e)
            target = mA[f"wrist_{s}"].lerp(mB[f"wrist_{s}"], e) + (FWD * fwd + UP * up + LEFT * SIDE[s] * outw) * bulge
            pole = mA[f"abend_{s}"].lerp(mB[f"abend_{s}"], e)
            pole = (pole + (FWD * .25 + LEFT * SIDE[s] * .35) * bulge).normalized()   # the elbow swings out a little on the way
            work.two_bone_ik(f"upperarm_{s}", f"lowerarm_{s}", f"hand_{s}", target, pole)
            qa, qb = mA[f"hq_{s}"], mB[f"hq_{s}"]
            if qa.dot(qb) < 0: qb = -qb
            work.set_world_rot(f"hand_{s}", qa.slerp(qb, sms((u - .1) / .8)))
        out.append(work.get())
        if faceA is not None:
            faces.append(blend_face(faceA, faceB, win(t, .15, 1.0)))
    return out, faces


def under_over(work, pose):
    """In a folded pose: (under side, over side). The forearm further forward lies over the other."""
    work.set(pose)
    mid = {s: (work.head(f"lowerarm_{s}") + work.head(f"hand_{s}")) * .5 for s in ("l", "r")}
    over = "l" if mid["l"].y < mid["r"].y else "r"
    return ("r" if over == "l" else "l"), over


# ---------------------------------------------------------------- writing the result
def write_clip(arm, poses, faces, meshes, start=1, name=None):
    """Rewrite every F-curve of the container action (bones and face) with the given frames."""
    act = arm.animation_data.action
    if name: act.name = name
    n = len(poses)
    frames = [start + k for k in range(n)]
    for c in fcurves_of(act):
        path = c.data_path
        if path.startswith("pose.bones"):
            b = path.split('"')[1]; prop = path.rsplit(".", 1)[1]; i = c.array_index
            if b not in poses[0]: continue
            vals = []; prev = None
            for p in poses:
                l, q, s = p[b]
                if prop == "rotation_quaternion":
                    if prev is not None and prev.dot(q) < 0: q = -q
                    prev = q; vals.append(q[i])
                elif prop == "location": vals.append(l[i])
                elif prop == "scale": vals.append(s[i])
                else: vals.append(c.evaluate(c.keyframe_points[0].co[0]) if len(c.keyframe_points) else 0.0)
        else:
            v0 = c.keyframe_points[0].co[1] if len(c.keyframe_points) else 0.0
            vals = [v0] * n
        _set_points(c, frames, vals)
    for m in meshes:
        key = m.data.shape_keys
        if not key or not key.animation_data or not key.animation_data.action: continue
        kact = key.animation_data.action
        bag = bag_of(kact, key.animation_data.action_slot)
        have = {c.data_path.split('"')[1]: c for c in bag.fcurves if c.data_path.startswith("key_blocks")}
        mb = base_name(m.name)
        wanted = {k.split("|", 1)[1] for f in faces for k in f if k.split("|", 1)[0] == mb}
        for shape in wanted | set(have):
            if shape not in key.key_blocks: continue
            c = have.get(shape) or bag.fcurves.new(f'key_blocks["{shape}"].value', index=0, group_name="Face")
            vals = [clamp01(f.get(mb + "|" + shape, 0.0)) for f in faces] if faces else [0.0] * n
            _set_points(c, frames, vals)
    bpy.context.scene.frame_start, bpy.context.scene.frame_end = frames[0], frames[-1]


def _set_points(c, frames, vals):
    pts = c.keyframe_points
    while len(pts) > len(frames): pts.remove(pts[len(pts) - 1], fast=True)
    if len(pts) < len(frames): pts.add(len(frames) - len(pts))
    co = []
    for f, v in zip(frames, vals): co += [f, v]
    pts.foreach_set("co", co)
    pts.foreach_set("interpolation", [bpy.types.Keyframe.bl_rna.properties["interpolation"].enum_items["LINEAR"].value] * len(frames))
    c.update()


def container(tag, label, x=0.0, src=None):
    """Import the gender's character (meshes + rig + action) to carry a new clip."""
    path = src or gpath(tag, "BL_01_neutral_listening")
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=path, automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
    objs = [o for o in bpy.data.objects if o not in before]
    arm = next(o for o in objs if o.type == "ARMATURE"); arm.name = "root_" + label
    meshes = [o for o in objs if o.type == "MESH"]
    col = bpy.data.collections.new(label); bpy.context.scene.collection.children.link(col)
    for o in objs:
        for c in list(o.users_collection): c.objects.unlink(o)
        col.objects.link(o)
    # The FBX action also animates the armature object, so offset the character for review with a parent instead.
    holder = bpy.data.objects.new("holder_" + label, None); col.objects.link(holder); holder.location.x = x
    for o in objs:
        if o.parent is None: o.parent = holder
    curve = bpy.data.curves.new(label + "_label", "FONT"); curve.body = label; curve.align_x = "CENTER"; curve.size = .05
    text = bpy.data.objects.new(curve.name, curve); text.location = (x, 0, 1.45); text.rotation_euler = (math.pi / 2, 0, 0); col.objects.link(text)
    for o in meshes: o.hide_viewport = True           # fast while solving; shown again before saving
    return arm, meshes, col


def show(meshes):
    for o in meshes: o.hide_viewport = False
