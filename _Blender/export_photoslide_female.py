import bpy
from pathlib import Path


OUTPUT = Path(r"D:\Github\ReHear\Assets\06_Animation\Clips\ACT_02_PhotoSlide_F.fbx")
EXPORT_COLLECTION = "HYEONSEO_WORK__KEEP_GENERIC_RIG"
ARMATURE_NAME = "root"
ACTION_NAME = "ACT_02_PhotoSlide_Female_WORK"


collection = bpy.data.collections.get(EXPORT_COLLECTION)
armature = bpy.data.objects.get(ARMATURE_NAME)
action = bpy.data.actions.get(ACTION_NAME)

if collection is None:
    raise RuntimeError(f"Missing export collection: {EXPORT_COLLECTION}")
if armature is None or armature.type != "ARMATURE":
    raise RuntimeError(f"Missing armature: {ARMATURE_NAME}")
if action is None:
    raise RuntimeError(f"Missing action: {ACTION_NAME}")

# Export only the authored female character. The source/reference character is
# deliberately excluded so Unity sees the same 285-bone Generic hierarchy as
# the existing female action FBXs.
bpy.ops.object.select_all(action="DESELECT")
export_objects = [
    obj for obj in collection.all_objects
    if obj.type in {"ARMATURE", "MESH"}
]
for obj in export_objects:
    obj.hide_set(False)
    obj.select_set(True)

bpy.context.view_layer.objects.active = armature
if armature.animation_data is None:
    armature.animation_data_create()
armature.animation_data.action = action

scene = bpy.context.scene
scene.frame_start = 5
scene.frame_end = 410
scene.frame_set(scene.frame_start)

OUTPUT.parent.mkdir(parents=True, exist_ok=True)

result = bpy.ops.export_scene.fbx(
    filepath=str(OUTPUT),
    use_selection=True,
    object_types={"ARMATURE", "MESH"},
    global_scale=1.0,
    apply_unit_scale=True,
    apply_scale_options="FBX_SCALE_NONE",
    use_space_transform=True,
    axis_forward="-Z",
    axis_up="Y",
    use_mesh_modifiers=True,
    mesh_smooth_type="OFF",
    add_leaf_bones=False,
    primary_bone_axis="Y",
    secondary_bone_axis="X",
    use_armature_deform_only=False,
    armature_nodetype="NULL",
    bake_anim=True,
    bake_anim_use_all_bones=True,
    bake_anim_use_nla_strips=False,
    bake_anim_use_all_actions=False,
    bake_anim_force_startend_keying=True,
    bake_anim_step=1.0,
    bake_anim_simplify_factor=0.0,
    path_mode="AUTO",
    embed_textures=False,
)

if "FINISHED" not in result or not OUTPUT.exists():
    raise RuntimeError(f"FBX export failed: {result}")

print(
    "PHOTOSLIDE_FEMALE_EXPORT_DONE",
    OUTPUT,
    "objects", len(export_objects),
    "bones", len(armature.data.bones),
    "frames", scene.frame_start, scene.frame_end,
)
