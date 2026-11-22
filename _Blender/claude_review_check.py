"""Check and picture a ClaudeReview build .blend.

For every character (armature root_<label>) listed in the build's .json report:
  - pops: the largest frame-to-frame joint jump (cm/s) and bone rotation speed (deg/s), with where it happens
  - seat: how far the pelvis and both ankles move from the first frame (cm)
  - clearance: the closest the two forearms come to each other, and a forearm to a thigh, inside each named segment
  - strips: front and side renders of evenly spaced frames of each named segment, composed side by side

blender -b --python claude_review_check.py -- <build.blend> <render dir> [segments=entry,exit] [frames per strip=6]
"""
import bpy, sys, os, json, math
import numpy as np
from mathutils import Vector

args = sys.argv[sys.argv.index("--") + 1:]
BLEND, OUT = args[:2]
SEGS = args[2].split(",") if len(args) > 2 else ["entry", "exit"]
NSTRIP = int(args[3]) if len(args) > 3 else 6
os.makedirs(OUT, exist_ok=True)
bpy.ops.wm.open_mainfile(filepath=BLEND)
sc = bpy.context.scene; vl = bpy.context.view_layer
report = json.load(open(BLEND.replace(".blend", ".json")))
JOINTS = ["pelvis", "spine_03", "head", "hand_l", "hand_r", "lowerarm_l", "lowerarm_r", "calf_l", "calf_r", "foot_l", "foot_r",
          "index_03_l", "index_03_r"]


def seg_dist(p1, p2, q1, q2, steps=16):
    best = 1e9
    for i in range(steps + 1):
        p = p1.lerp(p2, i / steps)
        for j in range(steps + 1): best = min(best, (p - q1.lerp(q2, j / steps)).length)
    return best


results = {}
for label, info in report.items():
    arm = bpy.data.objects[info["armature"]]; pbs = arm.pose.bones
    meshes = [o for o in bpy.data.objects if o.type == "MESH" and o.parent == arm]
    for o in meshes: o.hide_viewport = True
    f0, f1 = info["frames"]
    h = lambda n: pbs[n].matrix.to_translation().copy()
    prev = None; prevq = None
    worst_joint = (0, "", 0); worst_rot = (0, "", 0)
    first = None; drift = {"pelvis": 0, "foot_l": 0, "foot_r": 0}
    clear = {}
    for f in range(f0, f1 + 1):
        sc.frame_set(f); vl.update()
        pos = {j: h(j) for j in JOINTS}
        q = {pb.name: pb.matrix.to_quaternion() for pb in pbs if not pb.name.startswith(("DEF", "MCH", "ORG", "ik_", "lid", "brow", "lip", "cheek", "nose", "jaw", "chin", "tongue", "teeth", "master", "eye"))}
        if first is None: first = pos
        for j in drift: drift[j] = max(drift[j], (pos[j] - first[j]).length)
        if prev:
            for j in JOINTS:
                v = (pos[j] - prev[j]).length * 30
                if v > worst_joint[0]: worst_joint = (round(v, 1), j, f)
            for b, qq in q.items():
                a = math.degrees(prevq[b].rotation_difference(qq).angle) * 30
                a = min(a, abs(360 * 30 - a))
                if a > worst_rot[0]: worst_rot = (round(a), b, f)
        prev, prevq = pos, q
        for seg in SEGS:
            if seg in info and info[seg][0] <= f <= info[seg][1]:
                fa = seg_dist(pos["lowerarm_l"], pos["hand_l"], pos["lowerarm_r"], pos["hand_r"])
                ft = min(seg_dist(pos[f"lowerarm_{s}"], pos[f"hand_{s}"], h(f"thigh_{t}"), pos[f"calf_{t}"]) for s in "lr" for t in "lr")
                c = clear.setdefault(seg, {"forearms_min": (1e9, 0), "forearm_thigh_min": (1e9, 0), "forearms_end": 0})
                if fa < c["forearms_min"][0]: c["forearms_min"] = (round(fa, 1), f)
                if ft < c["forearm_thigh_min"][0]: c["forearm_thigh_min"] = (round(ft, 1), f)
                if f in (info[seg][0], info[seg][1]): c.setdefault("forearms_at_ends", []).append(round(fa, 1))
    results[label] = dict(fastest_joint_cm_s=worst_joint, fastest_bone_deg_s=worst_rot,
                          drift_cm={k: round(v, 2) for k, v in drift.items()}, clearance=clear)
    print("[CHECK]", label, json.dumps(results[label]), flush=True)
    for o in meshes: o.hide_viewport = False

# ---- strips
cam_data = bpy.data.cameras.new("C"); cam = bpy.data.objects.new("C", cam_data); sc.collection.objects.link(cam); sc.camera = cam
sc.render.engine = 'BLENDER_WORKBENCH'; sc.display.shading.light = 'STUDIO'; sc.display.shading.color_type = 'SINGLE'
sc.display.shading.single_color = (.78, .74, .7); sc.display.shading.show_cavity = True
sc.render.resolution_x, sc.render.resolution_y = 420, 560
for o in bpy.data.objects:
    if o.type == "FONT": o.hide_render = True
for label, info in report.items():
    arm = bpy.data.objects[info["armature"]]
    others = [o for o in bpy.data.objects if o.type in ("MESH", "ARMATURE") and o.parent != arm and o != arm]
    for o in others: o.hide_render = True
    centre = arm.matrix_world @ arm.pose.bones["pelvis"].head
    for seg in SEGS + info.get("strips_extra", []):
        if seg not in info: continue
        a, b = info[seg]
        frames = [round(a + (b - a) * i / (NSTRIP - 1)) for i in range(NSTRIP)]
        for view, off, lens in (("front", Vector((0, -2.4, .32)), 55), ("side", Vector((-2.3, -.9, .25)), 55)):
            tiles = []
            for f in frames:
                sc.frame_set(f)
                target = centre + Vector((0, -.12, .28)); cam.location = target + off; cam_data.lens = lens
                cam.rotation_euler = (target - cam.location).to_track_quat('-Z', 'Y').to_euler()
                path = os.path.join(OUT, f"_tile.png"); sc.render.filepath = path; bpy.ops.render.render(write_still=True)
                img = bpy.data.images.load(path, check_existing=False)
                px = np.array(img.pixels[:], dtype=np.float32).reshape(img.size[1], img.size[0], 4)
                tiles.append(px); bpy.data.images.remove(img)
            strip = np.concatenate(tiles, axis=1)
            out = bpy.data.images.new("strip", strip.shape[1], strip.shape[0], alpha=True)
            out.pixels = strip.ravel(); out.filepath_raw = os.path.join(OUT, f"{label}_{seg}_{view}.png"); out.file_format = "PNG"; out.save()
            bpy.data.images.remove(out)
            print("[STRIP]", label, seg, view, frames, flush=True)
    for o in others: o.hide_render = False
json.dump(results, open(os.path.join(OUT, "check.json"), "w"), indent=1)
