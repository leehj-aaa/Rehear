import bpy

# These are populated by the two FBX imports in the current Blender session.
hy_arm = next(obj for obj in HY_OBJS if obj.type == "ARMATURE")
source_arm = next(obj for obj in AN_OBJS if obj.type == "ARMATURE")

# Copy only the action. The Hyeonseo armature data, bone hierarchy, rest pose,
# object transform and root pivot remain the ones imported from Aud_W_01.fbx.
source_action = source_arm.animation_data.action
female_action = source_action.copy()
female_action.name = "ACT_02_PhotoSlide_Female_WORK"
female_action.use_fake_user = True
if not hy_arm.animation_data:
    hy_arm.animation_data_create()
hy_arm.animation_data.action = female_action

master = bpy.data.collections.new("ACT_02_PhotoSlide_Female")
work = bpy.data.collections.new("HYEONSEO_WORK__KEEP_GENERIC_RIG")
source = bpy.data.collections.new("SOURCE_PhotoSlide__LOCKED")
bpy.context.scene.collection.children.link(master)
master.children.link(work)
master.children.link(source)

for obj in HY_OBJS:
    for collection in list(obj.users_collection):
        collection.objects.unlink(obj)
    work.objects.link(obj)

for obj in AN_OBJS:
    for collection in list(obj.users_collection):
        collection.objects.unlink(obj)
    source.objects.link(obj)

# Preserve the original clip as a hidden reference, and protect the target
# armature object's origin/pivot from accidental object-mode transforms.
source.hide_viewport = True
source.hide_render = True
hy_arm.lock_location = (True, True, True)
hy_arm.lock_rotation = (True, True, True)
hy_arm.lock_scale = (True, True, True)
hy_arm.show_in_front = True

scene = bpy.context.scene
scene.frame_start = 5
scene.frame_end = 410
scene.frame_set(170)

for obj in bpy.context.selected_objects:
    obj.select_set(False)
for obj in HY_OBJS:
    obj.select_set(True)
bpy.context.view_layer.objects.active = hy_arm

bpy.ops.wm.save_as_mainfile(
    filepath=r"D:\Github\ReHear\_Blender\ACT_02_PhotoSlide_Female_Work.blend"
)
print(
    "READY",
    bpy.data.filepath,
    hy_arm.name,
    female_action.name,
    tuple(hy_arm.matrix_world.translation),
)
