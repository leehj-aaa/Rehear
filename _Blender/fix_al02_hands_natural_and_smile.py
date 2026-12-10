import bpy
from math import radians
from mathutils import Matrix, Vector


RIG_NAME = "AL_02_SlightHeadTiltCheck_F"
HEAD_NAME = "FT2_Skin_Head_Heels_up.002"
SOURCE_ACTION_NAME = "root.002|Scene.001_NeckBack_Work"
HAND_ACTION_NAME = SOURCE_ACTION_NAME + "_HandsNatural_Work"
SMILE_ACTION_NAME = "Key.029|Scene_Smile_Work"

LEFT_FOREARM = "lowerarm_l"
RIGHT_FOREARM = "lowerarm_r"
LEFT_HAND = "hand_l"
RIGHT_HAND = "hand_r"


rig = bpy.data.objects.get(RIG_NAME)
if rig is None or rig.type != "ARMATURE":
    raise RuntimeError(f"Armature not found: {RIG_NAME}")

source_action = bpy.data.actions.get(SOURCE_ACTION_NAME)
if source_action is None:
    raise RuntimeError(f"Source action not found: {SOURCE_ACTION_NAME}")

# Always rebuild from the preserved neck-corrected action.  This avoids stacking
# corrections from the earlier hand test.
rig.animation_data_create()
rig.animation_data.action = source_action
old_hand_action = bpy.data.actions.get(HAND_ACTION_NAME)
if old_hand_action is not None:
    bpy.data.actions.remove(old_hand_action)
hand_action = source_action.copy()
hand_action.name = HAND_ACTION_NAME
rig.animation_data.action = hand_action

scene = bpy.context.scene
start = int(round(hand_action.frame_range[0]))
end = int(round(hand_action.frame_range[1]))

# Separate the wrists onto their own thighs.  The small depth/height differences
# keep the pose from looking perfectly mirrored.
hand_offsets = {
    LEFT_FOREARM: (LEFT_HAND, Vector((2.75, -0.20, 0.18))),
    RIGHT_FOREARM: (RIGHT_HAND, Vector((-3.10, 0.18, 0.08))),
}

# The imported pose aims both palms diagonally toward the centre.  Rotate each
# complete hand around its own wrist so the fingers point mostly forward instead.
# No IK, wrist target, or per-finger correction is used.
hand_yaw = {
    LEFT_HAND: radians(28.0),
    RIGHT_HAND: radians(-28.0),
}

# Capture the untouched evaluated pose before baking any corrections.
samples = {}
for frame in range(start, end + 1):
    scene.frame_set(frame)
    frame_sample = {}
    for forearm_name, (hand_name, offset) in hand_offsets.items():
        forearm = rig.pose.bones[forearm_name]
        hand = rig.pose.bones[hand_name]
        frame_sample[forearm_name] = (
            forearm.matrix.copy(),
            hand.matrix.translation.copy(),
            offset.copy(),
        )
    samples[frame] = frame_sample

for frame in range(start, end + 1):
    scene.frame_set(frame)

    # First move each wrist outward using only the corresponding forearm bone.
    for forearm_name, (forearm_matrix, hand_position, offset) in samples[frame].items():
        forearm = rig.pose.bones[forearm_name]
        pivot = forearm_matrix.translation.copy()
        current_vector = hand_position - pivot
        target_vector = hand_position + offset - pivot

        if current_vector.length > 1e-6 and target_vector.length > 1e-6:
            correction = current_vector.rotation_difference(target_vector)
            forearm.matrix = (
                Matrix.Translation(pivot)
                @ correction.to_matrix().to_4x4()
                @ Matrix.Translation(-pivot)
                @ forearm_matrix
            )
            forearm.keyframe_insert(
                data_path="rotation_quaternion",
                frame=frame,
                group=forearm_name,
            )

    bpy.context.view_layer.update()

    # Then yaw the complete hands away from the centre.  Fingers retain the
    # authored animation relative to their palms.
    for hand_name, angle in hand_yaw.items():
        hand = rig.pose.bones[hand_name]
        hand_matrix = hand.matrix.copy()
        pivot = hand_matrix.translation.copy()
        hand.matrix = (
            Matrix.Translation(pivot)
            @ Matrix.Rotation(angle, 4, "Z")
            @ Matrix.Translation(-pivot)
            @ hand_matrix
        )
        hand.keyframe_insert(
            data_path="rotation_quaternion",
            frame=frame,
            group=hand_name,
        )

# Add a restrained positive expression on a copy of the imported facial action.
head = bpy.data.objects.get(HEAD_NAME)
if head is None or head.type != "MESH" or head.data.shape_keys is None:
    raise RuntimeError(f"Head shape keys not found: {HEAD_NAME}")

shape_keys = head.data.shape_keys
shape_keys.animation_data_create()
base_face_action = shape_keys.animation_data.action
old_smile_action = bpy.data.actions.get(SMILE_ACTION_NAME)
if old_smile_action is not None:
    if shape_keys.animation_data.action == old_smile_action:
        shape_keys.animation_data.action = None
    bpy.data.actions.remove(old_smile_action)

if base_face_action is not None and base_face_action.name != SMILE_ACTION_NAME:
    smile_action = base_face_action.copy()
    smile_action.name = SMILE_ACTION_NAME
else:
    smile_action = bpy.data.actions.new(SMILE_ACTION_NAME)
shape_keys.animation_data.action = smile_action

smile_left = shape_keys.key_blocks.get("faceit_cc_mouthSmileLeft") or shape_keys.key_blocks.get("mouthSmileLeft")
smile_right = shape_keys.key_blocks.get("faceit_cc_mouthSmileRight") or shape_keys.key_blocks.get("mouthSmileRight")
cheek_left = shape_keys.key_blocks.get("faceit_cc_cheekSquintLeft") or shape_keys.key_blocks.get("cheekSquintLeft")
cheek_right = shape_keys.key_blocks.get("faceit_cc_cheekSquintRight") or shape_keys.key_blocks.get("cheekSquintRight")

if smile_left is None or smile_right is None:
    raise RuntimeError("Smile shape keys were not found")

# Matching values at the first and last frames keep the loop seamless.  Slight
# left/right differences prevent a mechanical mirrored smile.  The jaw and mouth
# opening keys are deliberately untouched.
smile_keys = [
    (5, 0.035, 0.040, 0.010, 0.012),
    (48, 0.090, 0.105, 0.025, 0.030),
    (92, 0.235, 0.265, 0.070, 0.082),
    (142, 0.105, 0.120, 0.030, 0.035),
    (198, 0.190, 0.215, 0.055, 0.064),
    (247, 0.075, 0.085, 0.020, 0.024),
    (314, 0.265, 0.245, 0.084, 0.074),
    (357, 0.090, 0.100, 0.026, 0.030),
    (389, 0.035, 0.040, 0.010, 0.012),
]

for frame, left_value, right_value, cheek_l_value, cheek_r_value in smile_keys:
    smile_left.value = left_value
    smile_left.keyframe_insert(data_path="value", frame=frame)
    smile_right.value = right_value
    smile_right.keyframe_insert(data_path="value", frame=frame)
    if cheek_left is not None:
        cheek_left.value = cheek_l_value
        cheek_left.keyframe_insert(data_path="value", frame=frame)
    if cheek_right is not None:
        cheek_right.value = cheek_r_value
        cheek_right.keyframe_insert(data_path="value", frame=frame)

# Show a smile peak for visual review.
scene.frame_set(92)
bpy.ops.object.mode_set(mode="OBJECT") if bpy.context.object and bpy.context.object.mode != "OBJECT" else None
bpy.ops.object.select_all(action="DESELECT")
rig.hide_viewport = False
rig.hide_set(False)
rig.select_set(True)
bpy.context.view_layer.objects.active = rig

print(
    "AL02_HANDS_SMILE_DONE",
    hand_action.name,
    smile_action.name,
    (start, end),
    scene.frame_current,
)
