"""Export one laugh character from a laugh build .blend as a Unity clip FBX (full rig + meshes, regardless of what is
hidden), then check the result against a reference FBX: every bone outside the listed arm must be unchanged.

  blender -b --python export_act10_laugh_single.py -- <build.blend> <armature object> <out.fbx> [<reference.fbx> <arm root bone>]
"""
import bpy, sys, os, json

args = sys.argv[sys.argv.index("--") + 1:]
src, arm_name, out_path = args[:3]
reference, arm_root = (args[3], args[4]) if len(args) >= 5 else (None, None)


def fcurves_of(action):
    out = []
    for layer in action.layers:
        for strip in layer.strips:
            for bag in strip.channelbags:
                out.extend(bag.fcurves)
    return out


def snapshot(arm, meshes, frames):
    sc = bpy.context.scene
    data = {}
    for frame in frames:
        sc.frame_set(frame)
        bpy.context.view_layer.update()
        bones = {pb.name: [list(row) for row in pb.matrix] for pb in arm.pose.bones}
        shapes = {}
        for mesh in meshes:
            keys = mesh.data.shape_keys
            if not keys or not keys.animation_data or not keys.animation_data.action:
                continue
            base = mesh.name.split(".")[0]
            for fc in fcurves_of(keys.animation_data.action):
                shapes[base + "|" + fc.data_path.split('"')[1]] = fc.evaluate(frame)
        data[frame] = (bones, shapes)
    return data


def load_fbx(path):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=path, automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
    arm = next(o for o in bpy.data.objects if o.type == "ARMATURE")
    meshes = [o for o in bpy.data.objects if o.type == "MESH"]
    for o in meshes:
        o.hide_viewport = True
    return arm, meshes


bpy.ops.wm.open_mainfile(filepath=src)
sc = bpy.context.scene
arm = bpy.data.objects[arm_name]
meshes = [o for o in bpy.data.objects if o.type == "MESH" and o.parent == arm]
# Everything is exported regardless of what is hidden in the file.
for o in bpy.data.objects:
    o.hide_set(False)
    o.hide_viewport = False
for b in arm.data.bones:
    b.hide = False
for bc in getattr(arm.data, "collections_all", []):
    bc.is_visible = True
f0, f1 = (int(round(v)) for v in arm.animation_data.action.frame_range)
arm.location = (0.0, 0.0, 0.0)
arm.name = "root"
for o in bpy.context.view_layer.objects:
    o.select_set(False)
for o in [arm] + meshes:
    o.select_set(True)
bpy.context.view_layer.objects.active = arm
sc.frame_start, sc.frame_end = f0, f1
sc.frame_set(f0)
tmp = out_path + ".tmp.fbx"
bpy.ops.export_scene.fbx(
    filepath=tmp, use_selection=True, object_types={"ARMATURE", "MESH"},
    global_scale=1.0, apply_unit_scale=True, apply_scale_options="FBX_SCALE_NONE", use_space_transform=True,
    axis_forward="-Z", axis_up="Y", use_mesh_modifiers=True, mesh_smooth_type="OFF", add_leaf_bones=False,
    primary_bone_axis="Y", secondary_bone_axis="X", use_armature_deform_only=False, armature_nodetype="NULL",
    bake_anim=True, bake_anim_use_all_bones=True, bake_anim_use_nla_strips=False, bake_anim_use_all_actions=False,
    bake_anim_force_startend_keying=True, bake_anim_step=1.0, bake_anim_simplify_factor=0.0,
    path_mode="AUTO", embed_textures=False)
info = {"exported_frames": [f0, f1], "bones": len(arm.data.bones), "meshes": len(meshes)}

ok = True
if reference:
    new_arm, new_meshes = load_fbx(tmp)
    n0, n1 = (int(round(v)) for v in new_arm.animation_data.action.frame_range)
    frames = sorted(set(range(n0, n1 + 1, 6)) | {n0, n1})
    new = snapshot(new_arm, new_meshes, frames)
    new_info = {"node": new_arm.name, "bones": len(new_arm.data.bones), "meshes": len(new_meshes), "frames": [n0, n1]}
    changed_set = {b.name for b in new_arm.data.bones if b.name == arm_root or any(p.name == arm_root for p in b.parent_recursive)}
    ref_arm, ref_meshes = load_fbx(reference)
    r0, r1 = (int(round(v)) for v in ref_arm.animation_data.action.frame_range)
    ref = snapshot(ref_arm, ref_meshes, frames)
    ref_info = {"node": ref_arm.name, "bones": len(ref_arm.data.bones), "meshes": len(ref_meshes), "frames": [r0, r1]}
    other_pos = other_rot = arm_rot = shape = 0.0
    worst_other = ""
    for frame in frames:
        b0, s0 = ref[frame]
        b1, s1 = new[frame]
        for name, m0 in b0.items():
            m1 = b1[name]
            pos = max(abs(m0[i][3] - m1[i][3]) for i in range(3))
            rot = max(abs(m0[i][j] - m1[i][j]) for i in range(3) for j in range(3))
            if name in changed_set:
                arm_rot = max(arm_rot, rot)
            else:
                if pos > other_pos or rot > other_rot:
                    worst_other = name
                other_pos = max(other_pos, pos)
                other_rot = max(other_rot, rot)
        for key, v0 in s0.items():
            shape = max(shape, abs(v0 - s1.get(key, 1e9)))
    info.update({"new": new_info, "reference": ref_info, "arm_bones_changed": len(changed_set),
                 "other_bones_max_position_difference_cm": round(other_pos, 5), "other_bones_max_rotation_matrix_difference": round(other_rot, 6),
                 "worst_other_bone": worst_other, "arm_max_rotation_matrix_difference": round(arm_rot, 4),
                 "face_curves_compared": len(ref[frames[0]][1]), "face_max_difference": round(shape, 6)})
    ok = (new_info == ref_info and other_pos < 0.02 and other_rot < 2e-3 and shape < 1e-3)
if ok:
    os.replace(tmp, out_path)
else:
    os.remove(tmp)
info["written"] = ok
print("[EXPORT1]", json.dumps(info), flush=True)
