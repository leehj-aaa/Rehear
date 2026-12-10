"""Export a ct01_nod_boost.py work file as the Unity clip FBX and verify it against the shipped FBX:
same node, bones, meshes and frame range; nothing differs outside the two authored windows; inside them only the
upper body (spine_01 and below it) and the listed face shapes differ.

blender -b --python ct01_nod_boost_export.py -- <F|M> <work.blend> <shipped.fbx> <out.fbx>
"""
import bpy, sys, os, json

args = sys.argv[sys.argv.index("--") + 1:]
tag, src, reference, out_path = args[:4]
WHOLE = len(args) > 4 and args[4] in ("whole", "whole-face")
ANY_FACE = len(args) > 4 and args[4] == "whole-face"   # act04_drowsy_nod_build.py also animates the face       # ct01_body_layer.py clips: layered over the whole clip, ends untouched
WINDOWS = {"F": ((.09, .205), (.223, .383)), "M": ((.16, .36), (.667, .983))}
FACE = {"browInnerUp", "browOuterUpLeft", "browOuterUpRight", "mouthSmileLeft", "mouthSmileRight", "eyeSquintLeft", "eyeSquintRight"}


def fcurves_of(action):
    out = []
    for layer in action.layers:
        for strip in layer.strips:
            for bag in strip.channelbags: out.extend(bag.fcurves)
    return out


def actions_of(arm, meshes):
    return [arm.animation_data.action] + [o.data.shape_keys.animation_data.action for o in meshes if o.data.shape_keys
                                          and o.data.shape_keys.animation_data and o.data.shape_keys.animation_data.action]


def load_fbx(path):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=path, automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
    arm = next(o for o in bpy.data.objects if o.type == "ARMATURE")
    meshes = [o for o in bpy.data.objects if o.type == "MESH"]
    for o in meshes: o.hide_viewport = True
    return arm, meshes


def snapshot(arm, meshes, frames):
    sc = bpy.context.scene; data = {}
    for frame in frames:
        sc.frame_set(frame); bpy.context.view_layer.update()
        bones = {pb.name: [list(row) for row in pb.matrix] for pb in arm.pose.bones}
        shapes = {}
        for mesh in meshes:
            keys = mesh.data.shape_keys
            if not keys or not keys.animation_data or not keys.animation_data.action: continue
            for fc in fcurves_of(keys.animation_data.action):
                shapes[mesh.name.split(".")[0] + "|" + fc.data_path.split('"')[1]] = fc.evaluate(frame)
        data[frame] = (bones, shapes)
    return data


ref_arm, ref_meshes = load_fbx(reference)
r0, r1 = (int(round(v)) for v in ref_arm.animation_data.action.frame_range)
frames = list(range(r0, r1 + 1))
ref = snapshot(ref_arm, ref_meshes, frames)
ref_info = {"node": ref_arm.name, "bones": len(ref_arm.data.bones), "meshes": len(ref_meshes), "frames": [r0, r1]}

bpy.ops.wm.open_mainfile(filepath=src)
sc = bpy.context.scene
arm = bpy.data.objects["root"]
meshes = [o for o in bpy.data.objects if o.type == "MESH" and o.parent == arm]
for o in bpy.data.objects:
    o.hide_set(False); o.hide_viewport = False                        # everything is exported regardless of what is hidden
for b in arm.data.bones: b.hide = False
for bc in getattr(arm.data, "collections_all", []): bc.is_visible = True
# Blender's FBX round trip moves a take one frame later; export one frame earlier so the file keeps the shipped timing.
for action in actions_of(arm, meshes):
    for c in fcurves_of(action):
        for kp in c.keyframe_points: kp.co[0] -= 1
        c.update()
f0, f1 = (int(round(v)) for v in arm.animation_data.action.frame_range)
arm.location = (0.0, 0.0, 0.0)
for o in bpy.context.view_layer.objects: o.select_set(False)
for o in [arm] + meshes: o.select_set(True)
bpy.context.view_layer.objects.active = arm
sc.frame_start, sc.frame_end = f0, f1; sc.frame_set(f0)
tmp = out_path + ".tmp.fbx"
bpy.ops.export_scene.fbx(
    filepath=tmp, use_selection=True, object_types={"ARMATURE", "MESH"},
    global_scale=1.0, apply_unit_scale=True, apply_scale_options="FBX_SCALE_NONE", use_space_transform=True,
    axis_forward="-Z", axis_up="Y", use_mesh_modifiers=True, mesh_smooth_type="OFF", add_leaf_bones=False,
    primary_bone_axis="Y", secondary_bone_axis="X", use_armature_deform_only=False, armature_nodetype="NULL",
    bake_anim=True, bake_anim_use_all_bones=True, bake_anim_use_nla_strips=False, bake_anim_use_all_actions=False,
    bake_anim_force_startend_keying=True, bake_anim_step=1.0, bake_anim_simplify_factor=0.0,
    path_mode="AUTO", embed_textures=False)

new_arm, new_meshes = load_fbx(tmp)
n0, n1 = (int(round(v)) for v in new_arm.animation_data.action.frame_range)
new_info = {"node": new_arm.name, "bones": len(new_arm.data.bones), "meshes": len(new_meshes), "frames": [n0, n1]}
upper = {b.name for b in new_arm.data.bones if b.name == "spine_01" or any(p.name == "spine_01" for p in b.parent_recursive)}
info = {"new": new_info, "reference": ref_info}
ok = new_info == ref_info
if ok:
    new = snapshot(new_arm, new_meshes, frames)
    n = r1 - r0
    spans = [(r0 + 1, r1 - 1)] if WHOLE else [(r0 + round(n * a), r0 + round(n * b)) for a, b in WINDOWS[tag]]
    inside = lambda f: any(a <= f <= b for a, b in spans)
    out_pos = out_rot = out_face = low_pos = low_rot = other_face = up_rot = face_in = 0.0
    worst = ""
    for f in frames:
        (b0, s0), (b1, s1) = ref[f], new[f]
        for name, m0 in b0.items():
            m1 = b1[name]
            pos = max(abs(m0[i][3] - m1[i][3]) for i in range(3)); rot = max(abs(m0[i][j] - m1[i][j]) for i in range(3) for j in range(3))
            if not inside(f):
                if pos > out_pos: worst = f"{name}@{f}"
                out_pos = max(out_pos, pos); out_rot = max(out_rot, rot)
            elif name not in upper:
                low_pos = max(low_pos, pos); low_rot = max(low_rot, rot)
            else:
                up_rot = max(up_rot, rot)
        for key, v0 in s0.items():
            d = abs(v0 - s1.get(key, 1e9))
            if not inside(f): out_face = max(out_face, d)
            elif key.split("|")[1] in FACE: face_in = max(face_in, d)
            else: other_face = max(other_face, d)
    info.update({"windows": spans, "outside_windows_max_position_cm": round(out_pos, 4), "outside_windows_max_rotation": round(out_rot, 5),
                 "outside_windows_max_face": round(out_face, 5), "worst_outside": worst,
                 "inside_lower_body_max_position_cm": round(low_pos, 4), "inside_lower_body_max_rotation": round(low_rot, 5),
                 "inside_other_face_max": round(other_face, 5), "inside_upper_body_max_rotation": round(up_rot, 3), "inside_face_max": round(face_in, 3)})
    ok = out_pos < 0.02 and out_rot < 2e-3 and out_face < 1e-3 and low_pos < 0.02 and low_rot < 2e-3 and (ANY_FACE or other_face < 1e-3)
if ok: os.replace(tmp, out_path)
else: os.remove(tmp)
info["written"] = ok
print("[NODEXPORT]", tag, json.dumps(info), flush=True)
