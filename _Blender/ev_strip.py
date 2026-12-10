"""Time strips of an EV build: every character at several seconds, upper body from the front and from both sides.

blender -b --python ev_strip.py -- <build.blend> <out folder> <second> [second ...]
Writes <armature>_<view>_<sec>.png; ev_strip_sheet.py tiles them (rows: character x view, columns: time).
"""
import bpy, sys, os
from mathutils import Vector

args = sys.argv[sys.argv.index("--") + 1:]
src, out = args[0], args[1]; secs = [float(a) for a in args[2:]]
bpy.ops.wm.open_mainfile(filepath=src)
sc = bpy.context.scene; os.makedirs(out, exist_ok=True)
cam_data = bpy.data.cameras.new("C"); cam = bpy.data.objects.new("C", cam_data); sc.collection.objects.link(cam); sc.camera = cam
sc.render.engine = 'BLENDER_WORKBENCH'; sc.display.shading.light = 'STUDIO'; sc.display.shading.color_type = 'SINGLE'
sc.display.shading.single_color = (.8, .75, .7); sc.display.shading.show_cavity = True
sc.render.resolution_x, sc.render.resolution_y = 300, 340
for o in bpy.data.objects:
    if o.type == "FONT": o.hide_render = True
arms = [o for o in bpy.data.objects if o.type == "ARMATURE"]
for arm in arms:                      # one character at a time, so a neighbour never covers the view
    others = [o for a in arms if a != arm for o in bpy.data.objects if o.parent == a]
    for o in bpy.data.objects: o.hide_render = o in others or o.type == "FONT"
    sc.frame_set(1)
    chest = arm.matrix_world @ arm.pose.bones["spine_05"].head
    target = chest + Vector((0, 0, .05))
    for sec in secs:
        sc.frame_set(1 + int(round(sec * 30)))
        for view, off in (("front", (0, -1.45, .12)), ("left", (1.15, -.85, .15)), ("right", (-1.15, -.85, .15))):
            cam.location = target + Vector(off); cam_data.lens = 50
            cam.rotation_euler = (target - cam.location).to_track_quat('-Z', 'Y').to_euler()
            sc.render.filepath = os.path.join(out, f"{arm.name}_{view}_{sec:05.2f}.png")
            bpy.ops.render.render(write_still=True)
print("[STRIP] done", flush=True)
