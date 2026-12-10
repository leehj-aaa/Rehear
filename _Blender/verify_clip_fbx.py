"""Check an exported clip FBX twice: it must play exactly what the build .blend shows, and it must carry the same
Generic rig as an existing clip (same node name, bones, parents, rest pose, meshes and shape keys), so Unity treats it
as the shared rig and every listener of that gender can play it.

  blender -b --python verify_clip_fbx.py -- <build.blend> <armature object> <clip.fbx> <reference clip.fbx>

Prints one [VERIFY] line of JSON; "ok" is true only when everything matches.
"""
import bpy, json, sys

build, arm_name, clip, reference = sys.argv[sys.argv.index("--") + 1:][:4]


def fcurves_of(action):
    return [fc for layer in action.layers for strip in layer.strips for bag in strip.channelbags for fc in bag.fcurves]


def base(name):
    head, _, tail = name.rpartition(".")
    return head if head and tail.isdigit() else name


def motion(arm, meshes, frames):
    scene = bpy.context.scene
    out = []
    for frame in frames:
        scene.frame_set(frame)
        bpy.context.view_layer.update()
        shapes = {}
        for mesh in meshes:
            keys = mesh.data.shape_keys
            if keys and keys.animation_data and keys.animation_data.action:
                for fc in fcurves_of(keys.animation_data.action):
                    shapes[base(mesh.name) + "|" + fc.data_path.split('"')[1]] = fc.evaluate(frame)
        out.append(({pb.name: [list(row) for row in pb.matrix] for pb in arm.pose.bones}, shapes))
    return out


def rig(arm, meshes):
    return {"node": arm.name,
            "bones": {b.name: (b.parent.name if b.parent else None, [list(row) for row in b.matrix_local]) for b in arm.data.bones},
            "meshes": {base(m.name): sorted(k.name for k in m.data.shape_keys.key_blocks) if m.data.shape_keys else [] for m in meshes}}


def load_fbx(path):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=path, automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
    arm = next(o for o in bpy.data.objects if o.type == "ARMATURE")
    meshes = [o for o in bpy.data.objects if o.type == "MESH"]
    for o in meshes:
        o.hide_viewport = True
    return arm, meshes


bpy.ops.wm.open_mainfile(filepath=build)
arm = bpy.data.objects[arm_name]
meshes = [o for o in bpy.data.objects if o.type == "MESH" and o.parent == arm]
for o in bpy.data.objects:
    if o.type == "MESH":
        o.hide_viewport = True
f0, f1 = (int(round(v)) for v in arm.animation_data.action.frame_range)
frames = sorted(set(range(f0, f1 + 1, 5)) | {f0, f1})
authored = motion(arm, meshes, frames)

new_arm, new_meshes = load_fbx(clip)
n0, n1 = (int(round(v)) for v in new_arm.animation_data.action.frame_range)
shift = n0 - f0                                  # Blender's FBX importer starts a take one frame later than it was exported
exported = motion(new_arm, new_meshes, [frame + shift for frame in frames])
new_rig = rig(new_arm, new_meshes)
position = rotation = shape = 0.0
worst = ""
for (bones0, shapes0), (bones1, shapes1) in zip(authored, exported):
    for name, m0 in bones0.items():
        m1 = bones1[name]
        p = max(abs(m0[i][3] - m1[i][3]) for i in range(3))
        r = max(abs(m0[i][j] - m1[i][j]) for i in range(3) for j in range(3))
        if p > position or r > rotation:
            worst = name
        position, rotation = max(position, p), max(rotation, r)
    for key, value in shapes0.items():
        shape = max(shape, abs(value - shapes1.get(key, 1e9)))
face_curves = len(authored[0][1])
moving_face = sum(1 for key in authored[0][1] if max(s[key] for _, s in authored) - min(s[key] for _, s in authored) > .02)

ref_arm, ref_meshes = load_fbx(reference)
ref_rig = rig(ref_arm, ref_meshes)
shared = [(m0, new_rig["bones"][name][1]) for name, (_, m0) in ref_rig["bones"].items() if name in new_rig["bones"]]
rest_position = max((abs(m0[i][3] - m1[i][3]) for m0, m1 in shared for i in range(3)), default=1e9)        # cm
rest_rotation = max((abs(m0[i][j] - m1[i][j]) for m0, m1 in shared for i in range(3) for j in range(3)), default=1e9)
same_bones = set(ref_rig["bones"]) == set(new_rig["bones"])
same_parents = same_bones and all(ref_rig["bones"][name][0] == new_rig["bones"][name][0] for name in ref_rig["bones"])
info = {"clip": clip.replace("\\", "/").rsplit("/", 1)[1], "node": new_rig["node"], "bones": len(new_rig["bones"]), "meshes": len(new_rig["meshes"]),
        "frames": n1 - n0 + 1, "authored_frames": f1 - f0 + 1,
        "pose_max_position_difference_cm": round(position, 5), "pose_max_rotation_matrix_difference": round(rotation, 6), "worst_bone": worst,
        "face_curves": face_curves, "face_curves_moving": moving_face, "face_max_difference": round(shape, 6),
        "reference": reference.replace("\\", "/").rsplit("/", 1)[1], "same_node_name": new_rig["node"] == ref_rig["node"] == "root",
        "same_bones": same_bones, "same_parents": same_parents, "rest_pose_max_position_difference_cm": round(rest_position, 5),
        "rest_pose_max_rotation_matrix_difference": round(rest_rotation, 6),
        "same_meshes_and_shape_keys": new_rig["meshes"] == ref_rig["meshes"]}
info["ok"] = (info["same_node_name"] and same_bones and same_parents and rest_position < .02 and rest_rotation < 2e-3 and info["same_meshes_and_shape_keys"]
              and info["frames"] == info["authored_frames"] and position < .02 and rotation < 2e-3 and shape < 1e-3)
print("[VERIFY]", json.dumps(info), flush=True)
