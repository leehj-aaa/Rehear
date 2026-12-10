"""Build a side-by-side review scene of the male laugh 4 clip before and after the wrist fix.

  blender -b --python laugh04_wristfix_compare_build.py -- <before.fbx> <after.fbx> <out.blend> <firstFrame> <lastFrame>

Both clips are imported exactly as Unity gets them (full rig, meshes, face shape keys). The original stands on the
viewer's left, the fixed clip on the right, each with a floating label, and the frame range is the one Unity plays.
"""
import sys

import bpy
from mathutils import Vector

before_path, after_path, out_path, first, last = sys.argv[sys.argv.index("--") + 1:]
bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
scene.render.fps = 30


def load(path, label, x):
    known = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=path, use_anim=True, automatic_bone_orientation=False)
    added = [obj for obj in bpy.data.objects if obj not in known]
    group = bpy.data.collections.new(label)
    scene.collection.children.link(group)
    # The take keys the rig object's own transform, so the offset goes on a parent.
    stand = bpy.data.objects.new(label + "_stand", None)
    stand.location.x = x
    group.objects.link(stand)
    for obj in added:
        for owner in list(obj.users_collection):
            owner.objects.unlink(obj)
        group.objects.link(obj)
        if obj.parent is None:
            obj.parent = stand
        obj.select_set(False)
    rig = next(obj for obj in added if obj.type == "ARMATURE")
    rig.name = label
    scene.frame_set(int(first))
    bpy.context.view_layer.update()
    head = rig.matrix_world @ rig.pose.bones["head"].head
    curve = bpy.data.curves.new(label + "_label", "FONT")
    curve.body = label
    curve.align_x = "CENTER"
    curve.size = .055
    text = bpy.data.objects.new(label + "_label", curve)
    text.location = Vector((head.x, head.y, head.z + .26))
    text.rotation_euler = (1.5708, 0, 0)
    group.objects.link(text)
    return rig, added


before, _ = load(before_path, "BEFORE (palm over mouth)", -.45)
after, _ = load(after_path, "AFTER (fist at mouth)", .45)
scene.frame_start, scene.frame_end = int(first), int(last)
scene.frame_set(int(first))
bpy.context.view_layer.update()

report = {}
for rig in (before, after):
    action = rig.animation_data.action if rig.animation_data else None
    report[rig.name] = (action.name if action else None, tuple(round(v) for v in action.frame_range) if action else None,
                        len(rig.data.bones))
print("COMPARE", report)
print("MESHES", sorted((obj.name, bool(obj.data.shape_keys and obj.data.shape_keys.animation_data)) for obj in bpy.data.objects
                       if obj.type == "MESH"))
bpy.ops.wm.save_as_mainfile(filepath=out_path)
print("SAVED", out_path)
