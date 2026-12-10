"""Opened together with a review scene: frames every character from the front at chest height, hides the bone overlay,
saves that view into the file, writes one still of the viewport and starts looping playback.

  blender <review.blend> --python open_review_view.py -- <still.png> [firstFrame lastFrame]

Without a frame range the scene's own range is kept.
"""
import sys

import bpy
from mathutils import Quaternion, Vector

args = sys.argv[sys.argv.index("--") + 1:]


def setup():
    window = bpy.context.window_manager.windows[0]
    area = next((a for a in window.screen.areas if a.type == "VIEW_3D"), None)
    if area is None:
        return .5
    region = next(r for r in area.regions if r.type == "WINDOW")
    space = area.spaces.active
    scene = window.scene
    if len(args) > 2:
        scene.frame_start, scene.frame_end = int(args[1]), int(args[2])
    scene.frame_set((scene.frame_start + scene.frame_end) // 2)
    heads = [rig.matrix_world @ rig.pose.bones["head"].head for rig in scene.objects
             if rig.type == "ARMATURE" and "head" in rig.pose.bones]
    centre = sum(heads, Vector()) / len(heads) if heads else Vector((0, 0, 1.1))
    width = max((head.x for head in heads), default=0) - min((head.x for head in heads), default=0)
    view = space.region_3d
    view.view_perspective = "PERSP"
    view.view_rotation = Quaternion((1, 0, 0), 1.5708)      # looking along +Y, at the characters' faces
    view.view_location = centre + Vector((0, 0, -.22))
    view.view_distance = 1.4 + width * 1.05
    space.lens = 70
    space.shading.type = "SOLID"
    space.shading.light = "STUDIO"
    space.shading.color_type = "SINGLE"     # the skin material's viewport colour is black, which hides hands and faces
    space.shading.single_color = (.78, .74, .7)
    space.shading.show_cavity = True
    space.overlay.show_bones = False
    for obj in scene.objects:
        obj.select_set(False)
    with bpy.context.temp_override(window=window, area=area, region=region):
        bpy.ops.wm.save_mainfile()
        scene.render.filepath = args[0]
        scene.render.image_settings.file_format = "PNG"
        bpy.ops.render.opengl(write_still=True, view_context=True)
        scene.frame_set(scene.frame_start)
        bpy.ops.screen.animation_play()
    return None


bpy.app.timers.register(setup, first_interval=1.5)
