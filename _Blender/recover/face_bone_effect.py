"""What does a clip exported from the FT2 rig do to another woman's face? A Generic clip writes every bone's local
transform, so the bones under the head take FT2's placement. This poses <target> that way and measures how far the
head mesh moves, then writes a front view before and after.

blender -b --python face_bone_effect.py -- <FT2 model.fbx> <target model.fbx> <out prefix> [clip.fbx ...]
For each clip it also lists which bones under the head really move during the clip (so they must keep their curves).
"""
import bpy, math, sys
from mathutils import Vector

args = sys.argv[sys.argv.index("--") + 1:]
ref_path, target_path, prefix, clips = args[0], args[1], args[2], args[3:]


def load(path):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=path, automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
    return next(o for o in bpy.data.objects if o.type == "ARMATURE")


def rest_locals(arm):
    return {b.name: ((b.parent.matrix_local.inverted() @ b.matrix_local) if b.parent else b.matrix_local.copy())
            for b in arm.data.bones}


# ---- which head bones are animated in the clips
for clip in clips:
    arm = load(clip)
    under = {b.name for b in arm.data.bones["head"].children_recursive}
    act = arm.animation_data.action
    moving = {}
    for layer in act.layers:
        for strip in layer.strips:
            for cb in strip.channelbags:
                for fc in cb.fcurves:
                    if not fc.data_path.startswith('pose.bones["'): continue
                    name = fc.data_path.split('"')[1]
                    if name not in under: continue
                    vals = [kp.co[1] for kp in fc.keyframe_points]
                    span = max(vals) - min(vals)
                    kind = fc.data_path.rsplit(".", 1)[1]
                    limit = 0.02 if kind == "location" else 2e-3      # 0.2 mm (the rig is in cm) / about 0.2 degrees
                    if span > limit:
                        moving.setdefault(name, set()).add(kind)
    print("[EFFECT] clip", clip.replace("\\", "/").rsplit("/", 1)[1], "| head bones", len(under), "| animated:", len(moving),
          sorted((n, sorted(k)) for n, k in moving.items())[:30], flush=True)

# ---- the reference placement
ref = rest_locals(load(ref_path))
arm = load(target_path)
own = rest_locals(arm)
arm.animation_data_clear()                              # the model file carries a posed take; it would override the test pose
for pb in arm.pose.bones: pb.matrix_basis.identity()
under = [b.name for b in arm.data.bones["head"].children_recursive]
head_mesh = next(o for o in bpy.data.objects if o.type == "MESH" and "Skin_Head" in o.name)
sc = bpy.context.scene


def world_verts():
    dg = bpy.context.evaluated_depsgraph_get(); dg.update()
    ev = head_mesh.evaluated_get(dg); me = ev.to_mesh()
    out = [ev.matrix_world @ v.co for v in me.vertices]
    ev.to_mesh_clear()
    return out


def shot(path):
    heads = arm.matrix_world @ arm.pose.bones["head"].head
    cam_data = bpy.data.cameras.get("review") or bpy.data.cameras.new("review")
    cam = bpy.data.objects.get("review_cam")
    if cam is None:
        cam = bpy.data.objects.new("review_cam", cam_data); sc.collection.objects.link(cam)
    cam_data.lens = 85
    cam.location = heads + Vector((0.0, -0.95, 0.05)); cam.rotation_euler = (math.pi / 2, 0, 0)
    sc.camera = cam
    sc.render.engine = "BLENDER_WORKBENCH"
    sc.display.shading.light = "STUDIO"; sc.display.shading.color_type = "SINGLE"; sc.display.shading.single_color = (.78, .74, .7)
    sc.display.shading.show_cavity = True
    sc.render.resolution_x, sc.render.resolution_y = 900, 1000
    sc.render.filepath = path; sc.render.image_settings.file_format = "PNG"
    bpy.ops.render.render(write_still=True)


before = world_verts()
shot(prefix + "_own_rig.png")
changed = 0
for name in under:
    if name in ref:
        pb = arm.pose.bones[name]
        basis = own[name].inverted() @ ref[name]        # the clip writes FT2's local transform for this bone
        if (basis.translation.length > 1e-6) or abs(basis.to_quaternion().angle) > 1e-5:
            changed += 1
        pb.matrix_basis = basis
after = world_verts()
shot(prefix + "_ft2_placement.png")
moved = sorted(((a - b).length * 100, b) for a, b in zip(after, before))           # cm
big = [m for m in moved if m[0] >= 0.1]
zs = [b.z for _, b in moved]; z0, z1 = min(zs), max(zs)
print(f"[EFFECT] target {target_path.replace(chr(92), '/').rsplit('/', 1)[1]}: head bones re-placed {changed}/{len(under)}; "
      f"head vertices {len(moved)}, moved >= 1 mm: {len(big)} ({100 * len(big) / len(moved):.0f}%), "
      f"largest {moved[-1][0]:.2f} cm, mean of the moved {sum(m[0] for m in big) / max(1, len(big)):.2f} cm", flush=True)
# where on the face: thirds of the head mesh's height (bottom = chin and jaw, middle = mouth, cheeks, nose, top = eyes and forehead)
for label, lo, hi in (("chin / jaw / neck (lowest third)", 0, 1 / 3), ("mouth / cheeks / nose (middle)", 1 / 3, 2 / 3), ("eyes / forehead (top)", 2 / 3, 1.01)):
    part = [m for m, b in moved if lo <= (b.z - z0) / (z1 - z0) < hi]
    if part:
        print(f"[EFFECT]    {label}: largest {max(part):.2f} cm, mean {sum(part) / len(part):.2f} cm", flush=True)
# position only (rotations kept as the clip has them): what remains if the clip's position curves under the head are dropped
for name in under:
    if name in ref:
        pb = arm.pose.bones[name]; q = (own[name].inverted() @ ref[name]).to_quaternion()
        pb.matrix_basis = q.to_matrix().to_4x4()
rot_only = world_verts()
rest = sorted((a - b).length * 100 for a, b in zip(rot_only, before))
print(f"[EFFECT]    with the position curves dropped (rotation kept): largest {rest[-1]:.2f} cm, moved >= 1 mm: {sum(1 for r in rest if r >= .1)}", flush=True)
