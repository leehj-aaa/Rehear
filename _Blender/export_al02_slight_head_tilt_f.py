import bpy
import shutil
from pathlib import Path


RIG_NAME = "AL_02_SlightHeadTiltCheck_F"
REFERENCE_RIG_NAME = "AL_02_AttentiveSlideCheck_F"
OUTPUT = Path(
    r"D:\Github\ReHear\Assets\06_Animation\Clips\Female\AL_02_slight_head_tilt_check_F.fbx"
)
BACKUP = Path(
    r"D:\Github\ReHear\_Blender\Backups\AL_02_slight_head_tilt_check_F_before_handfix.fbx"
)
EXPECTED_ACTION = "root.002|Scene.001_NeckBack_Work_HandsFolded_Work"
FRAME_START = 5
FRAME_END = 389


rig = bpy.data.objects.get(RIG_NAME)
reference = bpy.data.objects.get(REFERENCE_RIG_NAME)
if rig is None or rig.type != "ARMATURE":
    raise RuntimeError(f"Missing armature: {RIG_NAME}")
if reference is None or reference.type != "ARMATURE":
    raise RuntimeError(f"Missing reference armature: {REFERENCE_RIG_NAME}")

# Refuse to overwrite the Unity clip unless the Generic hierarchy and the
# armature pivot are exactly compatible with the known-good female clip.
rig_bones = {bone.name for bone in rig.data.bones}
reference_bones = {bone.name for bone in reference.data.bones}
if rig_bones != reference_bones or len(rig_bones) != 285:
    missing = sorted(reference_bones - rig_bones)
    extra = sorted(rig_bones - reference_bones)
    raise RuntimeError(
        f"Generic hierarchy mismatch: bones={len(rig_bones)}, "
        f"missing={missing[:10]}, extra={extra[:10]}"
    )

for label, rig_values, reference_values in (
    ("location", rig.location, reference.location),
    ("rotation", rig.rotation_euler, reference.rotation_euler),
    ("scale", rig.scale, reference.scale),
):
    if any(abs(a - b) > 1e-7 for a, b in zip(rig_values, reference_values)):
        raise RuntimeError(f"Armature base {label} differs from the reference female FBX")

roots = sorted(bone.name for bone in rig.data.bones if bone.parent is None)
expected_roots = ["MCH-eyes_parent", "ik_foot_root", "ik_hand_root", "pelvis"]
if roots != expected_roots:
    raise RuntimeError(f"Unexpected Generic root bones: {roots}")

action = bpy.data.actions.get(EXPECTED_ACTION)
if action is None:
    raise RuntimeError(f"Missing corrected action: {EXPECTED_ACTION}")

if rig.animation_data is None:
    rig.animation_data_create()
rig.animation_data.action = action

export_objects = [rig] + [
    obj for obj in rig.children_recursive if obj.type == "MESH"
]
if len(export_objects) != 16:
    raise RuntimeError(
        f"Unexpected export object count: {len(export_objects)} (expected 1 rig + 15 meshes)"
    )

scene = bpy.context.scene
scene.frame_start = FRAME_START
scene.frame_end = FRAME_END
scene.frame_set(FRAME_START)

# The two review characters are separated in this .blend with delta X offsets.
# Those offsets are viewport-only and must not be baked into the Unity FBX pivot.
saved_delta_location = rig.delta_location.copy()
saved_delta_rotation = rig.delta_rotation_euler.copy()
saved_delta_scale = rig.delta_scale.copy()
rig.delta_location = (0.0, 0.0, 0.0)
rig.delta_rotation_euler = (0.0, 0.0, 0.0)
rig.delta_scale = (1.0, 1.0, 1.0)
bpy.context.view_layer.update()

OUTPUT.parent.mkdir(parents=True, exist_ok=True)
BACKUP.parent.mkdir(parents=True, exist_ok=True)
if OUTPUT.exists() and not BACKUP.exists():
    shutil.copy2(OUTPUT, BACKUP)

bpy.ops.object.mode_set(mode="OBJECT") if bpy.context.object and bpy.context.object.mode != "OBJECT" else None
bpy.ops.object.select_all(action="DESELECT")
for obj in export_objects:
    obj.hide_set(False)
    obj.hide_viewport = False
    obj.hide_render = False
    obj.select_set(True)
bpy.context.view_layer.objects.active = rig

try:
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
finally:
    rig.delta_location = saved_delta_location
    rig.delta_rotation_euler = saved_delta_rotation
    rig.delta_scale = saved_delta_scale
    bpy.context.view_layer.update()

if "FINISHED" not in result or not OUTPUT.exists() or OUTPUT.stat().st_size < 1_000_000:
    raise RuntimeError(f"FBX export failed: {result}")

print(
    "AL02_SLIGHT_HEAD_TILT_F_EXPORT_DONE",
    str(OUTPUT),
    "bytes", OUTPUT.stat().st_size,
    "bones", len(rig_bones),
    "roots", roots,
    "meshes", len(export_objects) - 1,
    "frames", FRAME_START, FRAME_END,
    "base_pivot", tuple(round(v, 6) for v in (*rig.location, *rig.rotation_euler, *rig.scale)),
)
