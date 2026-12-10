import bpy
from math import radians
from mathutils import Matrix, Vector


RIG_NAME = "AL_02_SlightHeadTiltCheck_F"
SOURCE_ACTION_NAME = "root.002|Scene.001_NeckBack_Work"
WORK_ACTION_NAME = SOURCE_ACTION_NAME + "_HandsFolded_Work"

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

# Rebuild directly from the preserved animation.  In particular, none of the
# previous hand-bone yaw correction is retained.
rig.animation_data_create()
rig.animation_data.action = source_action
old_work = bpy.data.actions.get(WORK_ACTION_NAME)
if old_work is not None:
    bpy.data.actions.remove(old_work)
work_action = source_action.copy()
work_action.name = WORK_ACTION_NAME
rig.animation_data.action = work_action

scene = bpy.context.scene
start = int(round(work_action.frame_range[0]))
end = int(round(work_action.frame_range[1]))

# Keep the authored wrist and finger rotations.  Only bring the hands slightly
# together, with the left hand a little higher/forward so they read as softly
# folded instead of occupying the exact same plane.
hand_offsets = {
    # Left hand rests a full hand thickness above and slightly in front of the
    # right hand, so the finger meshes cannot weave through one another.
    LEFT_FOREARM: (LEFT_HAND, Vector((-1.30, -0.38, -0.32))),
    # Right hand is the lower support and stays close to the thighs.
    RIGHT_FOREARM: (RIGHT_HAND, Vector((0.10, 0.08, -1.18))),
}

# Roll each palm around its actual wrist-to-middle-finger direction.  The sign
# is chosen per frame so the index side finishes above the pinky side in world Z.
hand_edge_roll = {
    LEFT_HAND: ("middle_01_l", "index_01_l", "pinky_01_l", radians(16.0)),
    RIGHT_HAND: ("middle_01_r", "index_01_r", "pinky_01_r", radians(16.0)),
}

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

    # Roll around the real longitudinal hand axis.  Test both directions and
    # keep the one that produces a visible index-to-pinky downward diagonal.
    for hand_name, (middle_name, index_name, pinky_name, angle) in hand_edge_roll.items():
        hand = rig.pose.bones[hand_name]
        hand_matrix = hand.matrix.copy()
        pivot = hand_matrix.translation.copy()
        middle_position = rig.pose.bones[middle_name].matrix.translation.copy()
        index_position = rig.pose.bones[index_name].matrix.translation.copy()
        pinky_position = rig.pose.bones[pinky_name].matrix.translation.copy()
        axis = middle_position - pivot
        if axis.length < 1e-6:
            continue
        axis.normalize()

        positive_rotation = Matrix.Rotation(angle, 4, axis)
        negative_rotation = Matrix.Rotation(-angle, 4, axis)
        positive_3x3 = positive_rotation.to_3x3()
        negative_3x3 = negative_rotation.to_3x3()

        positive_index_z = (pivot + positive_3x3 @ (index_position - pivot)).z
        positive_pinky_z = (pivot + positive_3x3 @ (pinky_position - pivot)).z
        negative_index_z = (pivot + negative_3x3 @ (index_position - pivot)).z
        negative_pinky_z = (pivot + negative_3x3 @ (pinky_position - pivot)).z

        if positive_index_z - positive_pinky_z >= negative_index_z - negative_pinky_z:
            roll_rotation = positive_rotation
        else:
            roll_rotation = negative_rotation

        hand.matrix = (
            Matrix.Translation(pivot)
            @ roll_rotation
            @ Matrix.Translation(-pivot)
            @ hand_matrix
        )
        hand.keyframe_insert(
            data_path="rotation_quaternion",
            frame=frame,
            group=hand_name,
        )

scene.frame_set(92)
bpy.ops.object.mode_set(mode="OBJECT") if bpy.context.object and bpy.context.object.mode != "OBJECT" else None
bpy.ops.object.select_all(action="DESELECT")
rig.hide_viewport = False
rig.hide_set(False)
rig.select_set(True)
bpy.context.view_layer.objects.active = rig

print("AL02_HANDS_FOLDED_DONE", work_action.name, (start, end), scene.frame_current)
