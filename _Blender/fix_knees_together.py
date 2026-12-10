import bpy
from math import cos, pi, sqrt
from mathutils import Matrix, Vector


ARMATURE_NAME = "root"
WORK_ACTION_NAME = "ACT_02_PhotoSlide_Female_WORK"
BACKUP_ACTION_NAME = "ACT_02_PhotoSlide_Female_BEFORE_LEG_ADJUST"
FRAME_START = 5
FRAME_END = 410
ELBOW_SHOULDER_CLEARANCE = 2.0
ELBOW_MAX_OUTWARD_OFFSET = 5.0
LOOP_BLEND_START = 380

armature = bpy.data.objects[ARMATURE_NAME]
backup = bpy.data.actions[BACKUP_ACTION_NAME]

# Start again from the untouched imported animation so the earlier, incorrect
# foot-inward correction is completely discarded.
old_work = bpy.data.actions.get(WORK_ACTION_NAME)
if old_work is not None:
    old_work.name = WORK_ACTION_NAME + "_WRONG_DIRECTION"

work = backup.copy()
work.name = WORK_ACTION_NAME
armature.animation_data.action = work

if old_work is not None and old_work.users == 0:
    bpy.data.actions.remove(old_work)

scene = bpy.context.scene
original_frame = scene.frame_current

legs = {
    "l": {
        "thigh": "thigh_l",
        "calf": "calf_l",
        "foot": "foot_l",
        "knee_x": 7.5,
    },
    "r": {
        "thigh": "thigh_r",
        "calf": "calf_r",
        "foot": "foot_r",
        "knee_x": -7.5,
    },
}


def rotate_pose_bone_point_toward(pose_bone, current_point, target_point):
    pivot = pose_bone.head.copy()
    current_vec = current_point - pivot
    target_vec = target_point - pivot
    if current_vec.length < 1e-6 or target_vec.length < 1e-6:
        return
    target_vec.normalize()
    target_vec *= current_vec.length
    delta = current_vec.rotation_difference(target_vec)
    correction = (
        Matrix.Translation(pivot)
        @ delta.to_matrix().to_4x4()
        @ Matrix.Translation(-pivot)
    )
    pose_bone.matrix = correction @ pose_bone.matrix


for frame in range(FRAME_START, FRAME_END + 1):
    scene.frame_set(frame)

    original_knees = {
        side: armature.pose.bones[data["calf"]].head.copy()
        for side, data in legs.items()
    }
    original_feet = {
        side: armature.pose.bones[data["foot"]].head.copy()
        for side, data in legs.items()
    }

    for side, data in legs.items():
        thigh = armature.pose.bones[data["thigh"]]
        hip = thigh.head.copy()
        original_knee = original_knees[side]
        hip_to_knee_length = (original_knee - hip).length

        dx = data["knee_x"] - hip.x
        dy = original_knee.y - hip.y
        remaining = max(
            hip_to_knee_length * hip_to_knee_length - dx * dx - dy * dy,
            1e-6,
        )
        knee_dz_sign = 1.0 if original_knee.z >= hip.z else -1.0
        target_knee = Vector(
            (
                data["knee_x"],
                original_knee.y,
                hip.z + knee_dz_sign * sqrt(remaining),
            )
        )

        rotate_pose_bone_point_toward(thigh, original_knee, target_knee)
        thigh.keyframe_insert(
            data_path="rotation_quaternion",
            frame=frame,
            group=data["thigh"],
        )
        bpy.context.view_layer.update()

        calf = armature.pose.bones[data["calf"]]
        moved_foot = armature.pose.bones[data["foot"]].head.copy()
        rotate_pose_bone_point_toward(calf, moved_foot, original_feet[side])
        calf.keyframe_insert(
            data_path="rotation_quaternion",
            frame=frame,
            group=data["calf"],
        )
        bpy.context.view_layer.update()

    # During the photo gesture, keep the left elbow outside the shoulder instead
    # of ending the correction at a fixed frame. Counter-rotate only the forearm
    # so the existing hand/phone animation stays in place. The wrist/hand bone
    # and IK controls are deliberately untouched.
    upperarm = armature.pose.bones["upperarm_l"]
    lowerarm = armature.pose.bones["lowerarm_l"]
    hand = armature.pose.bones["hand_l"]
    original_elbow = lowerarm.head.copy()
    original_hand = hand.head.copy()
    required_offset = max(
        0.0,
        upperarm.head.x + ELBOW_SHOULDER_CLEARANCE - original_elbow.x,
    )
    outward_offset = min(required_offset, ELBOW_MAX_OUTWARD_OFFSET)
    if outward_offset > 1e-5:
        target_elbow = original_elbow + Vector((outward_offset, 0.0, 0.0))

        rotate_pose_bone_point_toward(upperarm, original_elbow, target_elbow)
        upperarm.keyframe_insert(
            data_path="rotation_quaternion",
            frame=frame,
            group="upperarm_l",
        )
        bpy.context.view_layer.update()

        moved_hand = hand.head.copy()
        rotate_pose_bone_point_toward(lowerarm, moved_hand, original_hand)
        lowerarm.keyframe_insert(
            data_path="rotation_quaternion",
            frame=frame,
            group="lowerarm_l",
        )
        bpy.context.view_layer.update()

# Make the clip actually loop: over the final second, blend every visibly
# changing pose bone back to its corrected first-frame pose. The armature
# object and the root bone are intentionally excluded so the Generic rig and
# its pivot remain untouched.
scene.frame_set(FRAME_START)
bpy.context.view_layer.update()
start_basis = {
    bone.name: bone.matrix_basis.copy()
    for bone in armature.pose.bones
    if bone.name != "root"
}

scene.frame_set(FRAME_END)
bpy.context.view_layer.update()
loop_bones = []
for bone in armature.pose.bones:
    if bone.name == "root":
        continue
    start_matrix = start_basis[bone.name]
    end_matrix = bone.matrix_basis
    if any(
        abs(start_matrix[row][column] - end_matrix[row][column]) > 1e-5
        for row in range(4)
        for column in range(4)
    ):
        loop_bones.append(bone.name)

loop_samples = {}
for frame in range(LOOP_BLEND_START, FRAME_END + 1):
    scene.frame_set(frame)
    bpy.context.view_layer.update()
    loop_samples[frame] = {
        name: armature.pose.bones[name].matrix_basis.copy()
        for name in loop_bones
    }

for frame in range(LOOP_BLEND_START, FRAME_END + 1):
    t = (frame - LOOP_BLEND_START) / (FRAME_END - LOOP_BLEND_START)
    blend = 0.5 - 0.5 * cos(pi * t)
    scene.frame_set(frame)
    for name in loop_bones:
        bone = armature.pose.bones[name]
        current_location, current_rotation, current_scale = (
            loop_samples[frame][name].decompose()
        )
        start_location, start_rotation, start_scale = start_basis[name].decompose()
        bone.matrix_basis = Matrix.LocRotScale(
            current_location.lerp(start_location, blend),
            current_rotation.slerp(start_rotation, blend),
            current_scale.lerp(start_scale, blend),
        )
        bone.keyframe_insert(data_path="location", frame=frame, group=name)
        if bone.rotation_mode == "QUATERNION":
            rotation_path = "rotation_quaternion"
        elif bone.rotation_mode == "AXIS_ANGLE":
            rotation_path = "rotation_axis_angle"
        else:
            rotation_path = "rotation_euler"
        bone.keyframe_insert(data_path=rotation_path, frame=frame, group=name)
        bone.keyframe_insert(data_path="scale", frame=frame, group=name)
    bpy.context.view_layer.update()

scene.frame_set(original_frame)
bpy.ops.wm.save_as_mainfile(filepath=bpy.data.filepath)
print(
    "KNEES_TOGETHER_DONE",
    "frame",
    original_frame,
    "knees",
    tuple(round(armature.pose.bones[name].head.x, 3) for name in ("calf_l", "calf_r")),
    "feet",
    tuple(round(armature.pose.bones[name].head.x, 3) for name in ("foot_l", "foot_r")),
    "left_elbow_x",
    round(armature.pose.bones["lowerarm_l"].head.x, 3),
)
