"""Face close-ups over time for an EV build: blender -b --python ev_face_strip.py -- <build.blend> <out.png> <sec> [sec ...]
One row per character, one column per second; the camera sits in front of the head as it is at the start."""
import bpy, sys, os
from mathutils import Vector

args = sys.argv[sys.argv.index("--") + 1:]
src, out = args[0], args[1]; secs = [float(a) for a in args[2:]]
bpy.ops.wm.open_mainfile(filepath=src)
sc = bpy.context.scene
cam_data = bpy.data.cameras.new("C"); cam = bpy.data.objects.new("C", cam_data); sc.collection.objects.link(cam); sc.camera = cam
sc.render.engine = 'BLENDER_WORKBENCH'; sc.display.shading.light = 'STUDIO'; sc.display.shading.color_type = 'SINGLE'
sc.display.shading.single_color = (.8, .75, .7); sc.display.shading.show_cavity = True
sc.render.resolution_x, sc.render.resolution_y = 300, 330
arms = sorted([o for o in bpy.data.objects if o.type == "ARMATURE"], key=lambda o: o.name)
tmp = os.path.join(os.path.dirname(out), "_face_tmp"); os.makedirs(tmp, exist_ok=True)
files = []
for r, arm in enumerate(arms):
    others = [o for a in arms if a != arm for o in bpy.data.objects if o.parent == a]
    for o in bpy.data.objects: o.hide_render = o in others or o.type == "FONT"
    sc.frame_set(1)
    hp = arm.matrix_world @ arm.pose.bones["head"].head + Vector((0, -.06, .03))
    cam.location = hp + Vector((0, -.62, .0)); cam_data.lens = 85
    cam.rotation_euler = (hp - cam.location).to_track_quat('-Z', 'Y').to_euler()
    for c, sec in enumerate(secs):
        sc.frame_set(1 + int(round(sec * 30)))
        f = os.path.join(tmp, f"{r}_{c}.png"); sc.render.filepath = f; bpy.ops.render.render(write_still=True); files.append((r, c, f, sec))
import json
json.dump(files, open(os.path.join(tmp, "index.json"), "w"))
print("[FACE] done", flush=True)
