"""Stills of an EV posture build: every character at one second, front / three-quarter / face close-up.

blender -b --python ev_check.py -- <build.blend> <out folder> <second>
"""
import bpy, sys, os
from mathutils import Vector

src, out, sec = sys.argv[sys.argv.index("--") + 1:][:3]
bpy.ops.wm.open_mainfile(filepath=src)
sc = bpy.context.scene; sc.frame_set(1 + int(float(sec) * 30))
os.makedirs(out, exist_ok=True)
cam_data = bpy.data.cameras.new("C"); cam = bpy.data.objects.new("C", cam_data); sc.collection.objects.link(cam); sc.camera = cam
sc.render.engine = 'BLENDER_WORKBENCH'; sc.display.shading.light = 'STUDIO'; sc.display.shading.color_type = 'MATERIAL'
sc.display.shading.show_cavity = True; sc.render.resolution_x, sc.render.resolution_y = 520, 560
for o in bpy.data.objects:
    if o.type == "FONT": o.hide_render = True
for arm in [o for o in bpy.data.objects if o.type == "ARMATURE"]:
    hp = arm.matrix_world @ arm.pose.bones["head"].head
    chest = arm.matrix_world @ arm.pose.bones["spine_03"].head
    for view, target, off, lens in (("front", chest + Vector((0, 0, .12)), (0, -2.4, .25), 55),
                                    ("q34", chest + Vector((0, 0, .12)), (1.5, -1.8, .3), 55),
                                    ("q34b", chest + Vector((0, 0, .12)), (-1.5, -1.8, .3), 55),
                                    ("face", hp + Vector((0, 0, -.05)), (.3, -.9, .0), 80),
                                    ("side", hp + Vector((0, 0, -.12)), (1.0, -.1, 0), 70)):
        cam.location = target + Vector(off); cam_data.lens = lens
        cam.rotation_euler = (target - cam.location).to_track_quat('-Z', 'Y').to_euler()
        sc.render.filepath = os.path.join(out, f"{arm.name}_{view}.png"); bpy.ops.render.render(write_still=True)
print("[CHECK] done", out, flush=True)
