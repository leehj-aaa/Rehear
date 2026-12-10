import bpy, re
sc = bpy.context.scene
base = r"D:\Github\ReHear\Assets\06_Animation\Clips"
CLIPS = [("01_F", base + r"\Female\CT_04_clarity_recovery_01_F.fbx", base + r"\Female\AL_01_stable_attention_F.fbx"),
         ("01_M", base + r"\Male\CT_04_clarity_recovery_01_M.fbx", base + r"\Male\AL_01_stable_attention_M.fbx"),
         ("02_F", base + r"\Female\CT_04_clarity_recovery_02_F.fbx", base + r"\Female\AL_01_stable_attention_F.fbx"),
         ("02_M", base + r"\Male\CT_04_clarity_recovery_02_M.fbx", base + r"\Male\AL_01_stable_attention_M.fbx")]
def imp(path):
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=path, automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
    objs = [o for o in bpy.data.objects if o not in before]
    return next(o for o in objs if o.type == "ARMATURE"), objs
def basename(n): return re.sub(r"\.\d{3}$", "", n)
def strip_object_fcurves(act):
    for layer in act.layers:
        for strip in layer.strips:
            for cb in strip.channelbags:
                for fc in [fc for fc in cb.fcurves if not fc.data_path.startswith("pose.bones")]: cb.fcurves.remove(fc)
bpy.ops.wm.read_factory_settings(use_empty=True); sc = bpy.context.scene; sc.render.fps = 30
log = []; ranges = []
for i, (tag, clip, donor) in enumerate(CLIPS):
    arm, objs = imp(clip)
    arm.name = f"root_{tag}"
    act = arm.animation_data.action; act.name = f"CT_04_clarity_recovery_{tag}"; strip_object_fcurves(act); ranges.append(act.frame_range)
    own = {basename(o.name) for o in objs if o.type == "MESH"}
    d_arm, d_objs = imp(donor)
    if d_arm.animation_data: d_arm.animation_data_clear()
    added = []
    for o in d_objs:
        if o.type != "MESH" or basename(o.name) in own:
            continue
        o.parent = arm; o.matrix_parent_inverse.identity(); o.location = (0, 0, 0); o.rotation_euler = (0, 0, 0)
        for m in o.modifiers:
            if m.type == "ARMATURE": m.object = arm
        if o.data.shape_keys:
            key = o.data.shape_keys
            if key.animation_data: key.animation_data_clear()
            for kb in key.key_blocks: kb.value = 0.0
        o.name = basename(o.name) + f"_{tag}"; added.append(basename(o.name))
        objs.append(o)
    for o in d_objs:
        if o not in objs: bpy.data.objects.remove(o, do_unlink=True)
    for o in objs:
        if o.type == "MESH" and o.name.split("_" + tag)[0] == o.name: o.name = basename(o.name) + f"_{tag}"
    col = bpy.data.collections.new(f"CT_04_clarity_recovery_{tag}"); sc.collection.children.link(col)
    for o in objs:
        for c in list(o.users_collection): c.objects.unlink(o)
        col.objects.link(o)
    arm.location = ((i - 1.5) * 1.2, 0.0, 0.0)
    log.append(f"{tag}: own {sorted(own)} + donor {len(added)} meshes -> {len([o for o in objs if o.type == 'MESH'])} meshes")
for a in list(bpy.data.actions):
    if a.users == 0: bpy.data.actions.remove(a)
for block in (bpy.data.meshes, bpy.data.armatures, bpy.data.materials, bpy.data.images):
    for d in list(block):
        if d.users == 0: block.remove(d)
sc.frame_start = int(min(r[0] for r in ranges)); sc.frame_end = int(max(r[1] for r in ranges)); sc.frame_set(60)
bpy.context.view_layer.objects.active = bpy.data.objects["root_01_M"]
bpy.ops.wm.save_as_mainfile(filepath=r"D:\Github\ReHear\_Blender\CT_04_clarity_recovery_Review.blend")
for line in log: print("[BUILD]", line, flush=True)
print("[BUILD] saved, frames", sc.frame_start, sc.frame_end, "objects", len(bpy.data.objects), flush=True)
