"""Compare a re-exported chin clip with its original FBX: same frame range, rig, meshes and shape-key curves; bones
other than the arms/clavicles identical everywhere; arm bones identical where the fix weight is zero; face hand fixed.
blender -b --python chin_verify.py -- <original.fbx> <new.fbx>"""
import bpy, sys, json
orig_p, new_p = sys.argv[sys.argv.index("--") + 1:][:2]
def load(p):
    bpy.ops.wm.read_factory_settings(use_empty=True); bpy.ops.import_scene.fbx(filepath=p)
    arm = next(o for o in bpy.data.objects if o.type == "ARMATURE"); sc = bpy.context.scene
    f0, f1 = (int(round(v)) for v in arm.animation_data.action.frame_range)
    shapes = {}
    for m in bpy.data.objects:
        if m.type == "MESH" and m.data.shape_keys and m.data.shape_keys.animation_data and m.data.shape_keys.animation_data.action:
            a = m.data.shape_keys.animation_data.action
            fcs = [fc for l in a.layers for s in l.strips for b in s.channelbags for fc in b.fcurves]
            shapes[m.name.split(".")[0]] = {fc.data_path: [round(fc.evaluate(f), 4) for f in range(f0, f1 + 1, 7)] for fc in fcs}
    rig = {b.name: (b.parent.name if b.parent else None, [x for r in b.matrix_local for x in r]) for b in arm.data.bones}
    poses = {}
    for f in range(f0, f1 + 1):
        sc.frame_set(f); poses[f] = {pb.name: pb.matrix.copy() for pb in arm.pose.bones}
    meshes = sorted(m.name.split(".")[0] for m in bpy.data.objects if m.type == "MESH")
    return (f0, f1), rig, poses, shapes, meshes
r0, rig0, p0, s0, m0 = load(orig_p); r1, rig1, p1, s1, m1 = load(new_p)
ARMS = {n + s for n in ("clavicle_", "upperarm_", "lowerarm_", "hand_") for s in "lr"}
other = changed_frames = 0.0; changed = set(); hand = {"l": 0.0, "r": 0.0}
for f in range(r0[0], r0[1] + 1):
    a, b = p0[f], p1[f]
    for n in a:
        d = max(abs(a[n][i][j] - b[n][i][j]) for i in range(3) for j in range(4))
        if n in ARMS:
            if d > 1e-3: changed.add(f)
        else:
            # descendants of the arms move with them; everything else must be identical
            if not any(x in n for x in ("upperarm", "lowerarm", "hand", "thumb", "index", "middle", "ring", "pinky")):
                other = max(other, d)
    for s in "lr":
        hand[s] = max(hand[s], (a["hand_" + s].translation - b["hand_" + s].translation).length)
rig_diff = max(max(abs(x - y) for x, y in zip(rig0[k][1], rig1[k][1])) for k in rig0) if set(rig0) == set(rig1) else 9
rig_same = set(rig0) == set(rig1) and all(rig0[k][0] == rig1[k][0] for k in rig0) and rig_diff < 1e-2
res = {"range_same": r0 == r1, "range": r1, "rig_same": rig_same, "rig_rest_diff": round(rig_diff, 5), "meshes_same": m0 == m1,
       "shape_curves_same": s0 == s1, "n_shape_meshes": len(s0), "max_other_bone_diff": round(other, 5),
       "changed_frames": [min(changed), max(changed), len(changed)] if changed else None,
       "hand_move_cm": {s: round(v, 2) for s, v in hand.items()}}
import math
def speed(p, n):
    fs = sorted(p); return max(math.degrees(p[a][n].to_quaternion().rotation_difference(p[b][n].to_quaternion()).angle)
                               for a, b in zip(fs, fs[1:]))
def accel(p, n):
    fs = sorted(p); v = [p[b][n].translation - p[a][n].translation for a, b in zip(fs, fs[1:])]
    return max((y - x).length for x, y in zip(v, v[1:]))
res["max_deg_per_frame_before_after"] = {n: [round(speed(p0, n), 2), round(speed(p1, n), 2)] for n in sorted(ARMS)}
res["max_elbow_accel_before_after"] = {n: [round(accel(p0, n), 3), round(accel(p1, n), 3)] for n in ("lowerarm_l", "lowerarm_r")}
res["ok"] = res["range_same"] and res["rig_same"] and res["meshes_same"] and res["shape_curves_same"] and other < 1e-3
print("[CHINVERIFY]", json.dumps(res), flush=True)
