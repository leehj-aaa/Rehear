import bpy
from math import radians
from mathutils import Matrix


ARMATURE_NAME = "root"
ACTION_NAME = "ACT_02_PhotoSlide_Female_WORK"
BACKUP_NAME = "ACT_02_PhotoSlide_Female_BEFORE_LEG_ADJUST"
FRAME_START = 5
FRAME_END = 410


armature = bpy.data.objects[ARMATURE_NAME]
action = bpy.data.actions[ACTION_NAME]

# Keep a reversible copy of the untouched female work action.
if BACKUP_NAME not in bpy.data.actions:
    backup = action.copy()
    backup.name = BACKUP_NAME
    backup.use_fake_user = True

scene = bpy.context.scene
original_frame = scene.frame_current

# Apply a small armature-space adduction around each hip. This changes only
# pose keyframes; it does not edit the armature hierarchy, rest pose or object pivot.
corrections = {
    # Incremental correction applied after the first 6-degree pass.
    # Resulting female clip total: 18 degrees inward per thigh.
    "thigh_l": radians(12.0),
    "thigh_r": radians(-12.0),
}

for frame in range(FRAME_START, FRAME_END + 1):
    scene.frame_set(frame)
    for bone_name, angle in corrections.items():
        pose_bone = armature.pose.bones[bone_name]
        hip = pose_bone.head.copy()
        correction = (
            Matrix.Translation(hip)
            @ Matrix.Rotation(angle, 4, "Y")
            @ Matrix.Translation(-hip)
        )
        pose_bone.matrix = correction @ pose_bone.matrix
        pose_bone.keyframe_insert(
            data_path="rotation_quaternion",
            frame=frame,
            group=bone_name,
        )

scene.frame_set(original_frame)
bpy.context.view_layer.objects.active = armature
armature.select_set(True)
bpy.ops.wm.save_as_mainfile(filepath=bpy.data.filepath)
print("LEG_ADJUST_DONE", corrections, "root", tuple(armature.location))
