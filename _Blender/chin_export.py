"""Export a chin_clearance_fix build (.blend made from an imported clip FBX) back to a Unity clip FBX with the full
285-bone rig and all meshes. Blender's FBX importer starts a take one frame later than the file, so every action
(armature and shape keys) is moved back one frame first: the exported take has the original frame numbers and the
clip ranges in the Unity .meta stay valid.
blender -b --python chin_export.py -- <build.blend> <out.fbx>"""
import bpy, sys, os, json
src, out_path = sys.argv[sys.argv.index("--") + 1:][:2]
bpy.ops.wm.open_mainfile(filepath=src)
sc = bpy.context.scene
arm = bpy.data.objects["root"]
meshes = [o for o in bpy.data.objects if o.type == "MESH"]
for o in bpy.data.objects:
    o.hide_set(False); o.hide_viewport = False
for b in arm.data.bones: b.hide = False
for bc in getattr(arm.data, "collections_all", []): bc.is_visible = True
def fcurves(action):
    return [fc for layer in action.layers for strip in layer.strips for bag in strip.channelbags for fc in bag.fcurves]
acts = {arm.animation_data.action}
for m in meshes:
    k = m.data.shape_keys
    if k and k.animation_data and k.animation_data.action: acts.add(k.animation_data.action)
for a in acts:
    for fc in fcurves(a):
        for kp in fc.keyframe_points:
            kp.co.x -= 1; kp.handle_left.x -= 1; kp.handle_right.x -= 1
        fc.update()
f0, f1 = (int(round(v)) for v in arm.animation_data.action.frame_range)
sc.frame_start, sc.frame_end = f0, f1
for o in bpy.context.view_layer.objects: o.select_set(False)
for o in [arm] + meshes: o.select_set(True)
bpy.context.view_layer.objects.active = arm
sc.frame_set(f0)
bpy.ops.export_scene.fbx(
    filepath=out_path, use_selection=True, object_types={"ARMATURE", "MESH"},
    global_scale=1.0, apply_unit_scale=True, apply_scale_options="FBX_SCALE_NONE", use_space_transform=True,
    axis_forward="-Z", axis_up="Y", use_mesh_modifiers=True, mesh_smooth_type="OFF", add_leaf_bones=False,
    primary_bone_axis="Y", secondary_bone_axis="X", use_armature_deform_only=False, armature_nodetype="NULL",
    bake_anim=True, bake_anim_use_all_bones=True, bake_anim_use_nla_strips=False, bake_anim_use_all_actions=False,
    bake_anim_force_startend_keying=True, bake_anim_step=1.0, bake_anim_simplify_factor=0.0,
    path_mode="AUTO", embed_textures=False)
print("[CHINEXPORT]", json.dumps({"out": out_path, "frames": [f0, f1], "bones": len(arm.data.bones), "meshes": len(meshes),
      "shape_actions": len(acts) - 1}), flush=True)
