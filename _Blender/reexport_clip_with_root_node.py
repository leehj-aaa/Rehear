"""Re-export an audience clip FBX whose armature node is not named `root` (Unity then cannot bind the body curves
to the shared rig). The animation is not edited: the file is imported, the armature renamed, and exported with the
project's standard settings; the result is re-imported and compared bone by bone with the original.

  blender -b --python reexport_clip_with_root_node.py -- <clip.fbx> <backup.fbx>
"""
import bpy, sys, os, shutil, json

args = sys.argv[sys.argv.index("--") + 1:]
src, backup = args[:2]
# Optional: the clip range Unity plays (the firstFrame/lastFrame of the .meta). The take is then exported with exactly
# that range, so the trim lives in the file and no importer can stretch the clip back to the full take.
unity_range = (int(args[2]), int(args[3])) if len(args) >= 4 else None


def load(path):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=path, automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
    arm = next(o for o in bpy.data.objects if o.type == "ARMATURE")
    meshes = [o for o in bpy.data.objects if o.type == "MESH"]
    return arm, meshes


def fcurves(action):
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
        bones = {pb.name: [list(row) for row in (arm.matrix_world @ pb.matrix)] for pb in arm.pose.bones}
        shapes = {}
        for mesh in meshes:
            keys = mesh.data.shape_keys
            if not keys or not keys.animation_data or not keys.animation_data.action:
                continue
            base = mesh.name.split(".")[0]
            for fc in fcurves(keys.animation_data.action):
                shapes[base + "|" + fc.data_path.split('"')[1]] = fc.evaluate(frame)
        data[frame] = (bones, shapes)
    return data


arm, meshes = load(src)
old_name = arm.name
action = arm.animation_data.action
f0, f1 = (int(round(v)) for v in action.frame_range)
c0, c1 = (max(f0, unity_range[0] + 1), min(f1, unity_range[1] + 1)) if unity_range else (f0, f1)
frames = sorted({c0, c0 + (c1 - c0) // 4, (c0 + c1) // 2, c0 + 3 * (c1 - c0) // 4, c1})
before = snapshot(arm, meshes, frames)
info = {"file": os.path.basename(src), "old_node": old_name, "bones": len(arm.data.bones), "meshes": len(meshes), "frames": [f0, f1]}

if not os.path.exists(backup):
    shutil.copy2(src, backup)

# Everything is exported regardless of what is hidden in the file.
for o in bpy.data.objects:
    o.hide_set(False)
    o.hide_viewport = False
for b in arm.data.bones:
    b.hide = False
for bc in getattr(arm.data, "collections_all", []):
    bc.is_visible = True
arm.name = "root"
# Blender's FBX importer places a take one frame later than the exporter wrote it. Shift the keys back by that frame
# so the re-exported take occupies exactly the frames of the original and Unity's clip ranges stay valid.
actions = {action} | {m.data.shape_keys.animation_data.action for m in meshes
                      if m.data.shape_keys and m.data.shape_keys.animation_data and m.data.shape_keys.animation_data.action}
for act in actions:
    for fc in fcurves(act):
        for key in fc.keyframe_points:
            key.co.x -= 1.0
            key.handle_left.x -= 1.0
            key.handle_right.x -= 1.0
        fc.update()
sc = bpy.context.scene
# After the shift a scene frame equals the frame number Unity shows for the take.
e0, e1 = unity_range if unity_range else (f0 - 1, f1 - 1)
sc.frame_start, sc.frame_end = e0, e1
sc.frame_set(e0)
for o in bpy.context.view_layer.objects:
    o.select_set(False)
for o in [arm] + meshes:
    o.select_set(True)
bpy.context.view_layer.objects.active = arm
tmp = src + ".tmp.fbx"
bpy.ops.export_scene.fbx(
    filepath=tmp, use_selection=True, object_types={"ARMATURE", "MESH"},
    global_scale=1.0, apply_unit_scale=True, apply_scale_options="FBX_SCALE_NONE", use_space_transform=True,
    axis_forward="-Z", axis_up="Y", use_mesh_modifiers=True, mesh_smooth_type="OFF", add_leaf_bones=False,
    primary_bone_axis="Y", secondary_bone_axis="X", use_armature_deform_only=False, armature_nodetype="NULL",
    bake_anim=True, bake_anim_use_all_bones=True, bake_anim_use_nla_strips=False, bake_anim_use_all_actions=False,
    bake_anim_force_startend_keying=True, bake_anim_step=1.0, bake_anim_simplify_factor=0.0,
    path_mode="AUTO", embed_textures=False)

arm2, meshes2 = load(tmp)
action2 = arm2.animation_data.action
after = snapshot(arm2, meshes2, frames)
worst_pos = worst_rot = worst_shape = 0.0
worst_bone = ""
for frame in frames:
    b0, s0 = before[frame]
    b1, s1 = after[frame]
    for name, m0 in b0.items():
        m1 = b1[name]
        pos = max(abs(m0[i][3] - m1[i][3]) for i in range(3))
        rot = max(abs(m0[i][j] - m1[i][j]) for i in range(3) for j in range(3))
        if pos > worst_pos or rot > worst_rot:
            worst_bone = name
        worst_pos = max(worst_pos, pos)
        worst_rot = max(worst_rot, rot)
    for key, v0 in s0.items():
        worst_shape = max(worst_shape, abs(v0 - s1.get(key, 1e9)))
info.update({"new_node": arm2.name, "new_bones": len(arm2.data.bones), "new_meshes": len(meshes2),
             "new_frames": [int(round(v)) for v in action2.frame_range], "scale": [round(v, 4) for v in arm2.scale],
             "max_bone_position_error_m": round(worst_pos, 6), "max_bone_rotation_matrix_error": round(worst_rot, 6),
             "max_shape_key_error": round(worst_shape, 6), "worst_bone": worst_bone, "compared_frames": frames,
             "compared_shape_curves": len(before[frames[0]][1])})
ok = (info["new_node"] == "root" and info["new_bones"] == info["bones"] and info["new_meshes"] == info["meshes"] and
      info["new_frames"] == ([unity_range[0] + 1, unity_range[1] + 1] if unity_range else info["frames"]) and worst_pos < 1e-3 and worst_rot < 1e-3 and worst_shape < 1e-3)
if ok:
    os.replace(tmp, src)
else:
    os.remove(tmp)
info["replaced"] = ok
print("[REEXPORT]", json.dumps(info), flush=True)
