"""Recovery 2026-11-22: export one character of a review .blend as a Unity clip FBX, with its keys shifted so the file
has the same frame numbering as the clip that was installed (metas keep their firstFrame/lastFrame).

  blender -b --python export_shifted.py -- <build.blend> <armature object> <out.fbx> <frame shift> [scene name]

Same export settings as export_act10_laugh_single.py: full 285-bone rig and all child meshes, whatever is hidden."""
import bpy, sys, json

src, arm_name, out_path, shift = sys.argv[sys.argv.index("--") + 1:][:4]
scene_name = sys.argv[sys.argv.index("--") + 5] if len(sys.argv) > sys.argv.index("--") + 5 else None
shift = int(shift)


def fcurves_of(action):
    out = []
    for layer in action.layers:
        for strip in layer.strips:
            for bag in strip.channelbags:
                out.extend(bag.fcurves)
    return out


bpy.ops.wm.open_mainfile(filepath=src)
if scene_name: bpy.context.window.scene = bpy.data.scenes[scene_name]
sc = bpy.context.scene
arm = bpy.data.objects[arm_name]
meshes = [o for o in bpy.data.objects if o.type == "MESH" and o.parent == arm]
for o in bpy.data.objects:
    o.hide_set(False) if o.name in bpy.context.view_layer.objects else None
    o.hide_viewport = False
for b in arm.data.bones:
    b.hide = False
for bc in getattr(arm.data, "collections_all", []):
    bc.is_visible = True

f0, f1 = (int(round(v)) for v in arm.animation_data.action.frame_range)
actions = {arm.animation_data.action}
for m in meshes:
    k = m.data.shape_keys
    if k and k.animation_data and k.animation_data.action: actions.add(k.animation_data.action)
if shift:
    for a in actions:
        for fc in fcurves_of(a):
            for kp in fc.keyframe_points:
                kp.co.x += shift; kp.handle_left.x += shift; kp.handle_right.x += shift
            fc.update()
    f0, f1 = f0 + shift, f1 + shift

arm.location = (0.0, 0.0, 0.0)
arm.name = "root"
for o in bpy.context.view_layer.objects:
    o.select_set(False)
for o in [arm] + meshes:
    o.select_set(True)
bpy.context.view_layer.objects.active = arm
sc.frame_start, sc.frame_end = f0, f1
sc.frame_set(f0)
bpy.ops.export_scene.fbx(
    filepath=out_path, use_selection=True, object_types={"ARMATURE", "MESH"},
    global_scale=1.0, apply_unit_scale=True, apply_scale_options="FBX_SCALE_NONE", use_space_transform=True,
    axis_forward="-Z", axis_up="Y", use_mesh_modifiers=True, mesh_smooth_type="OFF", add_leaf_bones=False,
    primary_bone_axis="Y", secondary_bone_axis="X", use_armature_deform_only=False, armature_nodetype="NULL",
    bake_anim=True, bake_anim_use_all_bones=True, bake_anim_use_nla_strips=False, bake_anim_use_all_actions=False,
    bake_anim_force_startend_keying=True, bake_anim_step=1.0, bake_anim_simplify_factor=0.0,
    path_mode="AUTO", embed_textures=False)
print("[EXPORT2]", json.dumps({"out": out_path, "frames": [f0, f1], "bones": len(arm.data.bones), "meshes": len(meshes),
                               "face_actions": len(actions) - 1}), flush=True)
