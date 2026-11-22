import bpy
from mathutils import Matrix, Vector


RIG_NAME = "AL_02_SlightHeadTiltCheck_F"
LEFT_FOREARM = "lowerarm_l"
RIGHT_FOREARM = "lowerarm_r"
LEFT_HAND = "hand_l"
RIGHT_HAND = "hand_r"


rig = bpy.data.objects.get(RIG_NAME)
if rig is None or rig.type != "ARMATURE":
    raise RuntimeError(f"Armature not found: {RIG_NAME}")

if rig.animation_data is None or rig.animation_data.action is None:
    raise RuntimeError(f"No active action on {RIG_NAME}")

source_action = rig.animation_data.action
if not source_action.name.endswith("_HandsRelax_Work"):
    work_action = source_action.copy()
    work_action.name = source_action.name + "_HandsRelax_Work"
    rig.animation_data.action = work_action
else:
    work_action = source_action

scene = bpy.context.scene
start = int(round(work_action.frame_range[0]))
end = int(round(work_action.frame_range[1]))
current_frame = scene.frame_current

# About 1.25 cm outward, with a very small depth/height stagger so that the
# fingers rest beside one another rather than occupying the same space.
hand_offsets = {
    LEFT_FOREARM: (LEFT_HAND, Vector((1.25, -0.35, 0.30))),
    RIGHT_FOREARM: (RIGHT_HAND, Vector((-1.25, 0.35, 0.15))),
}

# Capture the unmodified evaluated pose first.  This prevents newly inserted
# keys from influencing the next frame while baking the correction.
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
            corrected_matrix = (
                Matrix.Translation(pivot)
                @ correction.to_matrix().to_4x4()
                @ Matrix.Translation(-pivot)
                @ forearm_matrix
            )
            forearm.matrix = corrected_matrix
            forearm.keyframe_insert(
                data_path="rotation_quaternion",
                frame=frame,
                group=forearm_name,
            )

scene.frame_set(current_frame)

# Keep the review object selected and the current pose visible.
bpy.ops.object.mode_set(mode="OBJECT") if bpy.context.object and bpy.context.object.mode != "OBJECT" else None
bpy.ops.object.select_all(action="DESELECT")
rig.hide_viewport = False
rig.hide_set(False)
rig.select_set(True)
bpy.context.view_layer.objects.active = rig

print(
    "AL02_HANDS_RELAX_DONE",
    source_action.name,
    work_action.name,
    (start, end),
    current_frame,
)
