"""Give a hand-to-face clip arm clearance from the torso, so thick jackets and sweaters do not swallow the arm.

The clips were posed on the thin-blouse reference body; in Unity every listener plays the same bone transforms, so on
blazers and knit sweaters the face-arm sleeve merged into the jacket front and the forearm across the belly sank in.

Per frame, weighted by how close the face hand is to the head (1 at the hold, easing to 0 on the way in/out):
  * face arm: the elbow swings about the shoulder->wrist axis, out and forward, by ELBOW_CM at full weight. The hand
    keeps its exact armature-space transform, so the finger/chin contact does not move.
  * support arm (the other forearm, when it lies across the front of the body): the wrist comes forward by SUPPORT_CM
    and, if that hand holds the face-arm elbow, follows the elbow; two-bone solve with the elbow kept on its side.
    The hand keeps its orientation.

blender -b --python chin_clearance_fix.py -- <clip.fbx> <out.blend> [ELBOW_CM] [SUPPORT_CM]
Prints one [CHINFIX] JSON line.
"""
import bpy, sys, json, math
from mathutils import Matrix, Vector, Quaternion

args = sys.argv[sys.argv.index("--") + 1:]
clip, out_blend = args[0], args[1]
ELBOW_CM = float(args[2]) if len(args) > 2 else 5.0
SUPPORT_CM = float(args[3]) if len(args) > 3 else 3.5
CLAV_CM = float(args[4]) if len(args) > 4 else 2.0     # shoulders roll forward (protraction) at full weight

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=clip)
sc = bpy.context.scene
arm = next(o for o in bpy.data.objects if o.type == "ARMATURE")
act = arm.animation_data.action
f0, f1 = (int(round(v)) for v in act.frame_range)
sc.frame_start, sc.frame_end = f0, f1
P = arm.pose.bones
K = 1.0 / arm.matrix_world.to_scale()[0]          # armature units per metre (FBX import: 100, centimetres)
FWD = (arm.matrix_world.inverted().to_3x3() @ Vector((0, -1, 0))).normalized()   # character faces world -Y
UP = (arm.matrix_world.inverted().to_3x3() @ Vector((0, 0, 1))).normalized()
LAT = {"l": (arm.matrix_world.inverted().to_3x3() @ Vector((1, 0, 0))).normalized()}
LAT["r"] = -LAT["l"]
# which world side is "left" for this rig: upperarm_l lies at +X or -X
sc.frame_set(f0)
if (arm.matrix_world @ P["upperarm_l"].head).x < 0:
    LAT["l"], LAT["r"] = LAT["r"], LAT["l"]


def mats():
    return {n: P[n].matrix.copy() for n in P.keys()}


# ---- read the original motion -------------------------------------------------------------------------------------
orig = {}
for f in range(f0, f1 + 1):
    sc.frame_set(f)
    orig[f] = {n: P[n].matrix.copy() for n in ("head", "clavicle_l", "clavicle_r", "upperarm_l", "upperarm_r",
                                               "lowerarm_l", "lowerarm_r", "hand_l", "hand_r", "spine_03", "spine_05")}

def hand_head(f, s):
    return (orig[f]["hand_" + s].translation - orig[f]["head"].translation).length

dist = {s: [hand_head(f, s) for f in range(f0, f1 + 1)] for s in "lr"}
face = min("lr", key=lambda s: min(dist[s]))
sup = "r" if face == "l" else "l"
hold_d = min(dist[face])
hold_f = f0 + dist[face].index(hold_d)
NEAR, FAR = hold_d + .05 * K, hold_d + .24 * K


def smooth(x):
    x = max(0.0, min(1.0, x)); return x * x * (3 - 2 * x)


weight = {f: smooth((FAR - dist[face][f - f0]) / (FAR - NEAR)) for f in range(f0, f1 + 1)}

# support arm: does it cross the front of the body at the hold, and does its hand hold the face-arm elbow?
H = orig[hold_f]
mid = H["spine_03"].translation
sup_hand = H["hand_" + sup].translation
crosses = (sup_hand - mid).dot(LAT[sup]) < .06 * K          # hand is near or past the midline
holds_elbow = (sup_hand - H["lowerarm_" + face].translation).length < .14 * K


def rot_about(m, pivot, q):
    return Matrix.Translation(pivot) @ q.to_matrix().to_4x4() @ Matrix.Translation(-pivot) @ m


def swivel_sign(f):
    """+1/-1: direction of the elbow swing about shoulder->wrist that moves the elbow forward and outward."""
    o = orig[f]; s = o["upperarm_" + face].translation; w = o["hand_" + face].translation; e = o["lowerarm_" + face].translation
    axis = (w - s).normalized(); best = None
    for sg in (1, -1):
        q = Quaternion(axis, sg * math.radians(10))
        de = (q @ (e - s) + s) - e
        score = de.dot(FWD) + .6 * de.dot(LAT[face])
        if best is None or score > best[0]: best = (score, sg)
    return best[1]


SIGN = swivel_sign(hold_f)


def basis_for(name, target, parent_pose):
    b = arm.data.bones[name]
    if b.parent is None:
        return b.matrix_local.inverted() @ target
    return (b.parent.matrix_local.inverted() @ b.matrix_local).inverted() @ parent_pose.inverted() @ target


def two_bone(s, e, w_new, l1, l2, pole):
    d = w_new - s; dl = min(d.length, (l1 + l2) * .999); dn = d.normalized()
    a = (l1 * l1 - l2 * l2 + dl * dl) / (2 * dl); h = math.sqrt(max(l1 * l1 - a * a, 0.0))
    side = (pole - s) - dn * (pole - s).dot(dn); side.normalize()
    return s + dn * a + side * h


keyed = ("upperarm_" + face, "hand_" + face, "upperarm_" + sup, "lowerarm_" + sup, "hand_" + sup)
prev_q = {}
report = {"face": face, "support": sup, "hold_frame": hold_f, "crosses": crosses, "holds_elbow": holds_elbow,
          "sup_hand_to_elbow_cm": round((sup_hand - H["lowerarm_" + face].translation).length / K * 100, 1),
          "sup_hand_past_mid_cm": round((sup_hand - mid).dot(LAT[sup]) / K * 100, 1), "theta_deg_at_hold": 0,
          "elbow_cm_at_hold": 0, "support_move_cm_max": 0}
def solve_arm(o, side, clav_cm, wrist, pole):
    """Shoulder rolled forward by clav_cm, wrist placed at `wrist`, elbow on the `pole` side; the hand keeps its
    orientation. Returns new armature-space matrices and the new elbow position."""
    C = o["clavicle_" + side].translation; S = o["upperarm_" + side].translation
    E = o["lowerarm_" + side].translation; W = o["hand_" + side].translation
    l1, l2 = (E - S).length, (W - E).length
    cs = S - C; ax = cs.cross(FWD)
    qc = Quaternion(ax.normalized(), math.asin(min(.5, clav_cm / 100 * K / cs.length))) if ax.length > 1e-6 else Quaternion()
    S1 = qc @ cs + C; E0 = qc @ (E - C) + C; W0 = qc @ (W - C) + C
    E1 = two_bone(S1, E0, wrist, l1, l2, pole)
    q1 = (E0 - S1).rotation_difference(E1 - S1)
    ua = rot_about(rot_about(o["upperarm_" + side], C, qc), S1, q1)
    la = rot_about(rot_about(o["lowerarm_" + side], C, qc), S1, q1)
    W1 = q1 @ (W0 - S1) + S1
    la = rot_about(la, E1, (W1 - E1).rotation_difference(wrist - E1))
    hd = o["hand_" + side].copy(); hd.translation = wrist
    return {"clavicle_" + side: rot_about(o["clavicle_" + side], C, qc), "upperarm_" + side: ua,
            "lowerarm_" + side: la, "hand_" + side: hd}, E1


def key(name, target, parent_pose, f):
    pb = P[name]
    pb.matrix_basis = basis_for(name, target, parent_pose)
    if pb.rotation_mode == "QUATERNION":
        qq = pb.rotation_quaternion.copy()
        if name in prev_q: qq.make_compatible(prev_q[name])
        pb.rotation_quaternion = qq; prev_q[name] = qq
        pb.keyframe_insert("rotation_quaternion", frame=f)
    else:
        pb.keyframe_insert("rotation_euler", frame=f)
    pb.keyframe_insert("location", frame=f)
    pb.keyframe_insert("scale", frame=f)


report["CLAV_CM"] = CLAV_CM
for f in range(f0, f1 + 1):
    w = weight[f]
    if w <= 1e-4:
        continue
    o = orig[f]
    # face arm: elbow swings out/forward about shoulder->wrist, shoulder rolls forward, wrist and hand stay put
    S = o["upperarm_" + face].translation; W = o["hand_" + face].translation; E = o["lowerarm_" + face].translation
    axis = (W - S).normalized()
    r = ((E - S) - axis * (E - S).dot(axis)).length
    theta = 2 * math.asin(min(.99, ELBOW_CM / 100 * K * w / (2 * max(r, .02 * K))))
    q = Quaternion(axis, SIGN * theta)
    pole = q @ (E - S) + S + FWD * (CLAV_CM / 100 * K * w)
    new, E1 = solve_arm(o, face, CLAV_CM * w, W, pole)
    dE = E1 - E
    if f == hold_f:
        report["elbow_cm_at_hold"] = round(dE.length / K * 100, 1); report["theta_deg_at_hold"] = round(math.degrees(theta), 1)
        report["elbow_move_fwd_out_up_cm"] = [round(dE.dot(v) / K * 100, 1) for v in (FWD, LAT[face], UP)]
    if crosses:
        e2 = o["lowerarm_" + sup].translation; w2 = o["hand_" + sup].translation
        move = FWD * (SUPPORT_CM / 100 * K * w) + (dE if holds_elbow else Vector())
        n2, _ = solve_arm(o, sup, CLAV_CM * .7 * w, w2 + move, e2 + FWD * (SUPPORT_CM / 100 * K * w))
        new.update(n2)
        report["support_move_cm_max"] = max(report["support_move_cm_max"], round(move.length / K * 100, 1))
    for side in (face, sup):
        if "clavicle_" + side not in new:
            continue
        key("clavicle_" + side, new["clavicle_" + side], o["spine_05"], f)
        key("upperarm_" + side, new["upperarm_" + side], new["clavicle_" + side], f)
        key("lowerarm_" + side, new["lowerarm_" + side], new["upperarm_" + side], f)
        key("hand_" + side, new["hand_" + side], new["lowerarm_" + side], f)

# check: re-evaluate and confirm the face hand did not move
err = 0.0
for f in range(f0, f1 + 1, 3):
    sc.frame_set(f)
    err = max(err, (P["hand_" + face].matrix.translation - orig[f]["hand_" + face].translation).length)
report["face_hand_drift_mm"] = round(err / K * 1000, 2)
report.update({"frames": [f0, f1], "ELBOW_CM": ELBOW_CM, "SUPPORT_CM": SUPPORT_CM})
# the parents of the keyed bones must be what solve_arm assumed
for side in "lr":
    assert arm.data.bones["clavicle_" + side].parent.name == "spine_05"
    assert arm.data.bones["upperarm_" + side].parent.name == "clavicle_" + side
    assert arm.data.bones["lowerarm_" + side].parent.name == "upperarm_" + side
    assert arm.data.bones["hand_" + side].parent.name == "lowerarm_" + side
sc.frame_set(hold_f)
arm.name = "root"
bpy.ops.wm.save_as_mainfile(filepath=out_blend)
print("[CHINFIX]", json.dumps(report), flush=True)
