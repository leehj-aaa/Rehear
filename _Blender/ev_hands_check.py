"""Hand close-ups and finger measurements for EV builds (or any clip blend).

blender -b --python ev_hands_check.py -- <build.blend> <out folder> <second> [second ...]

Per armature and second: both hands from the front, from outside and from above (camera aimed at the hand).
Prints [HANDS] JSON per armature: over every frame, the closest approach between neighbouring fingers (segment to
segment, cm), the thumb to the index finger, and the most backward bend of any finger joint (deg, negative = bent
back against the palm side).
"""
import bpy, sys, os, json, math
from mathutils import Vector
from mathutils.geometry import intersect_line_line

args = sys.argv[sys.argv.index("--") + 1:]
src, out = args[0], args[1]; secs = [float(a) for a in args[2:]]
bpy.ops.wm.open_mainfile(filepath=src)
sc = bpy.context.scene; vl = bpy.context.view_layer
os.makedirs(out, exist_ok=True)
F = ("index", "middle", "ring", "pinky")


def seg_dist(a0, a1, b0, b1):
    best = 1e9
    for i in range(9):
        p = a0.lerp(a1, i / 8)
        d = b1 - b0; t = max(0.0, min(1.0, (p - b0).dot(d) / max(d.length_squared, 1e-9)))
        best = min(best, (p - (b0 + d * t)).length)
    return best


def finger_chain(P, mw, nm, s):
    hs = [mw @ P[f"{nm}_0{k}_{s}"].head for k in (1, 2, 3)]
    tip = hs[2] + (hs[2] - hs[1]) * .85
    return hs + [tip]


arms = [o for o in bpy.data.objects if o.type == "ARMATURE"]
f0, f1 = sc.frame_start, sc.frame_end
for arm in arms:
    P = arm.pose.bones
    worst = {"adjacent_cm": (99, None), "thumb_index_cm": (99, None), "back_bend_deg": (99, None)}
    for f in range(f0, f1 + 1, 2):
        sc.frame_set(f); mw = __import__('mathutils').Matrix.Identity(4)   # armature space = cm
        for s in ("l", "r"):
            ch = {nm: finger_chain(P, mw, nm, s) for nm in F + ("thumb",)}
            H = mw @ P[f"hand_{s}"].head
            # palm side: where the fingers would close to (cross of index/pinky base vectors, signed by the base pose)
            for a, b in (("index", "middle"), ("middle", "ring"), ("ring", "pinky")):
                d = min(seg_dist(ch[a][i], ch[a][i + 1], ch[b][i], ch[b][i + 1]) for i in (1, 2))
                if d < worst["adjacent_cm"][0]: worst["adjacent_cm"] = (round(d, 2), f"{s} {a}-{b} f{f}")
            d = min(seg_dist(ch["thumb"][i], ch["thumb"][i + 1], ch["index"][j], ch["index"][j + 1]) for i in (1, 2) for j in (0, 1, 2))
            if d < worst["thumb_index_cm"][0]: worst["thumb_index_cm"] = (round(d, 2), f"{s} f{f}")
            nrm = (ch["index"][0] - H).cross(ch["pinky"][0] - H)
            for nm in F:
                c = ch[nm]
                for i in (0, 1):
                    u, v = c[i + 1] - c[i], c[i + 2] - c[i + 1]
                    side = u.cross(v).dot((ch["index"][0] - ch["pinky"][0]))
                    ang = math.degrees(u.angle(v)) * (1 if side >= 0 else -1) * (1 if s == "l" else -1)
                    if ang < worst["back_bend_deg"][0]: worst["back_bend_deg"] = (round(ang, 1), f"{s} {nm} j{i + 2} f{f}")
    print("[HANDS]", arm.name, json.dumps(worst), flush=True)

cam_data = bpy.data.cameras.new("C"); cam = bpy.data.objects.new("C", cam_data); sc.collection.objects.link(cam); sc.camera = cam
sc.render.engine = 'BLENDER_WORKBENCH'; sc.display.shading.light = 'STUDIO'; sc.display.shading.color_type = 'SINGLE'
sc.display.shading.single_color = (.8, .75, .7); sc.display.shading.show_cavity = True
sc.render.resolution_x, sc.render.resolution_y = 420, 420
for o in bpy.data.objects:
    if o.type == "FONT": o.hide_render = True
for sec in secs:
    sc.frame_set(1 + int(sec * 30))
    for arm in arms:
        P = arm.pose.bones; mw = arm.matrix_world
        for s in ("l", "r"):
            c = (mw @ P[f"hand_{s}"].head + mw @ P[f"middle_02_{s}"].head) * .5
            side = 1 if s == "l" else -1
            for view, off in (("front", (0, -.42, .05)), ("out", (side * .40, -.15, .05)), ("top", (0, -.18, .38))):
                cam.location = c + Vector(off); cam_data.lens = 70
                cam.rotation_euler = (c - cam.location).to_track_quat('-Z', 'Y').to_euler()
                sc.render.filepath = os.path.join(out, f"{arm.name}_{s}_{sec:.1f}_{view}.png")
                bpy.ops.render.render(write_still=True)
print("[HANDS] done", flush=True)
