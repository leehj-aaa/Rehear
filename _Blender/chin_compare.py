"""Render a hand-to-face clip frame on every audience character of its gender, before and after a fix.
blender -b --python chin_compare.py -- <outdir> <tag> <frame> <clip.fbx|build.blend> [...more frames as f1,f2]
Writes <outdir>/<tag>__<character>__<view>__f<frame>.png (front, side, low3q)."""
import bpy, sys, os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import chin_clearance_lib as L
from mathutils import Vector
a = sys.argv[sys.argv.index("--") + 1:]
out, tag, frames, src = a[0], a[1], [int(x) for x in a[2].split(",")], a[3]
os.makedirs(out, exist_ok=True)
if src.endswith(".blend"):
    bpy.ops.wm.open_mainfile(filepath=src)
    carm = bpy.data.objects["root"]
else:
    bpy.ops.wm.read_factory_settings(use_empty=True); bpy.ops.import_scene.fbx(filepath=src)
    carm = next(o for o in bpy.data.objects if o.type == "ARMATURE")
for o in list(bpy.data.objects):
    if o.type == "MESH": bpy.data.objects.remove(o, do_unlink=True)
sc = bpy.context.scene
female = os.path.basename(src).split(".")[0].endswith("_F")
chars = [L.Character(c) for c in L.characters(female)]
cd = bpy.data.cameras.new("C"); cam = bpy.data.objects.new("C", cd); sc.collection.objects.link(cam); sc.camera = cam
sc.render.engine = 'BLENDER_WORKBENCH'; sc.display.shading.light = 'STUDIO'; sc.display.shading.color_type = 'MATERIAL'
sc.display.shading.show_cavity = True; sc.render.resolution_x = sc.render.resolution_y = 420
for f in frames:
    sc.frame_set(f); m = L.clip_mats(carm)
    for c in chars:
        for o in c.objects: o.hide_render = True
    for c in chars:
        for o in c.objects: o.hide_render = False
        c.pose_from(m, carm.matrix_world); bpy.context.view_layer.update()
        hp = c.arm.matrix_world @ c.arm.pose.bones["head"].head + Vector((0, 0, -.17))
        for v, off in {"front": Vector((0, -1.05, .02)), "side": Vector((-.85, -.6, .02)), "side2": Vector((.85, -.6, .02))}.items():
            cam.location = hp + off; cd.lens = 55
            cam.rotation_euler = (hp - cam.location).to_track_quat('-Z', 'Y').to_euler()
            sc.render.filepath = os.path.join(out, f"{tag}__{c.name[:8]}__{v}__f{f}.png")
            bpy.ops.render.render(write_still=True)
        for o in c.objects: o.hide_render = True
print("[COMPARE] done", tag)
