"""List armature objects (and their action frame ranges) in a .blend:  blender -b <file.blend> --python list_arms.py"""
import bpy
for o in bpy.data.objects:
    if o.type == "ARMATURE":
        a = o.animation_data.action if o.animation_data else None
        print("[ARM]", bpy.path.basename(bpy.data.filepath), "|", o.name, "|", a.name if a else None, "|",
              tuple(a.frame_range) if a else None, "| children", len([c for c in o.children if c.type == "MESH"]))
print("[SCENE]", bpy.context.scene.frame_start, bpy.context.scene.frame_end)
