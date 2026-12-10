"""Export one character of a ClaudeReview build .blend as a Unity clip FBX: the full 285-bone rig named "root" and all
of its meshes, whatever is hidden in the file, at the origin (the review offset is removed).

blender -b --python claude_review_export.py -- <build.blend> <armature object> <out.fbx>
"""
import bpy, sys, os, json

src, arm_name, out_path = sys.argv[sys.argv.index("--") + 1:][:3]
bpy.ops.wm.open_mainfile(filepath=src)
sc = bpy.context.scene
arm = bpy.data.objects[arm_name]
meshes = [o for o in bpy.data.objects if o.type == "MESH" and o.parent == arm]
for o in bpy.data.objects:
    o.hide_set(False); o.hide_viewport = False
for b in arm.data.bones: b.hide = False
for bc in getattr(arm.data, "collections_all", []): bc.is_visible = True
holder = arm.parent
if holder is not None:
    holder.location = (0.0, 0.0, 0.0)
    bpy.context.view_layer.update()
    mw = arm.matrix_world.copy(); arm.parent = None; arm.matrix_world = mw
for o in bpy.data.objects:
    if o.type == "ARMATURE" and o.name == "root" and o != arm: o.name = "root_other"
arm.name = "root"
for o in bpy.context.view_layer.objects: o.select_set(False)
for o in [arm] + meshes: o.select_set(True)
bpy.context.view_layer.objects.active = arm
f0, f1 = (int(round(v)) for v in arm.animation_data.action.frame_range)
sc.frame_start, sc.frame_end = f0, f1
sc.frame_set(f0)
os.makedirs(os.path.dirname(out_path), exist_ok=True)
bpy.ops.export_scene.fbx(
    filepath=out_path, use_selection=True, object_types={"ARMATURE", "MESH"},
    global_scale=1.0, apply_unit_scale=True, apply_scale_options="FBX_SCALE_NONE", use_space_transform=True,
    axis_forward="-Z", axis_up="Y", use_mesh_modifiers=True, mesh_smooth_type="OFF", add_leaf_bones=False,
    primary_bone_axis="Y", secondary_bone_axis="X", use_armature_deform_only=False, armature_nodetype="NULL",
    bake_anim=True, bake_anim_use_all_bones=True, bake_anim_use_nla_strips=False, bake_anim_use_all_actions=False,
    bake_anim_force_startend_keying=True, bake_anim_step=1.0, bake_anim_simplify_factor=0.0,
    path_mode="AUTO", embed_textures=False)
print("[EXPORT]", json.dumps({"out": out_path, "frames": [f0, f1], "bones": len(arm.data.bones), "meshes": len(meshes)}), flush=True)
