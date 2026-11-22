"""Do the women's models share the face bones' rest placement? A Generic clip writes every bone's local position, so a
clip exported from the FT2 rig pulls another face onto FT2's jaw / cheek / lip bone placement where these differ.

blender -b --python face_bone_rest.py -- <out.json> <label=model-or-clip.fbx> ...
The first file is the reference. Reports, for the bones under the head, how far each rest position is from the reference.
"""
import bpy, json, sys

args = sys.argv[sys.argv.index("--") + 1:]
out, specs = args[0], args[1:]
result = {}
for spec in specs:
    label, path = spec.split("=", 1)
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=path, automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
    arm = next(o for o in bpy.data.objects if o.type == "ARMATURE")
    bones = arm.data.bones
    head = bones.get("head")
    under = {b.name for b in head.children_recursive} if head else set()
    rest = {}
    for b in bones:
        local = (b.parent.matrix_local.inverted() @ b.matrix_local) if b.parent else b.matrix_local
        rest[b.name] = [round(v * 100, 3) for v in local.translation]            # cm, in the parent's space
    animated = {}
    act = arm.animation_data.action if arm.animation_data else None
    if act:
        for layer in act.layers:
            for strip in layer.strips:
                for cb in strip.channelbags:
                    for fc in cb.fcurves:
                        if fc.data_path.startswith('pose.bones["') and fc.data_path.endswith("location"):
                            name = fc.data_path.split('"')[1]
                            vals = [kp.co[1] for kp in fc.keyframe_points]
                            lo, hi = animated.get(name, (0.0, 0.0))
                            animated[name] = (min(lo, min(vals)), max(hi, max(vals)))
    result[label] = dict(bones=len(bones), under_head=sorted(under), rest=rest,
                         location_curves={k: [round(v[0] * 100, 3), round(v[1] * 100, 3)] for k, v in animated.items()})
    print("[REST]", label, "bones", len(bones), "under head", len(under), "bones with location curves", len(animated), flush=True)
json.dump(result, open(out, "w", encoding="utf8"))

ref_label = specs[0].split("=", 1)[0]
ref = result[ref_label]
for label, data in result.items():
    if label == ref_label:
        continue
    rows = []
    for name in ref["under_head"]:
        if name in data["rest"]:
            a, b = ref["rest"][name], data["rest"][name]
            d = sum((x - y) ** 2 for x, y in zip(a, b)) ** .5
            rows.append((d, name))
    rows.sort(reverse=True)
    moved = [r for r in rows if r[0] >= 0.05]
    print(f"[REST] {label} vs {ref_label}: head bones compared {len(rows)}, differing by >= 0.5 mm: {len(moved)}; largest (cm): "
          + ", ".join(f"{n} {d:.2f}" for d, n in rows[:14]), flush=True)
    body = []
    for name, a in ref["rest"].items():
        if name not in ref["under_head"] and name in data["rest"]:
            b = data["rest"][name]
            body.append((sum((x - y) ** 2 for x, y in zip(a, b)) ** .5, name))
    body.sort(reverse=True)
    print(f"[REST]    body bones: largest difference (cm): " + ", ".join(f"{n} {d:.2f}" for d, n in body[:6]), flush=True)
    if data["location_curves"]:
        face = {n: v for n, v in data["location_curves"].items() if n in ref["under_head"]}
        print(f"[REST]    {label} is a clip: location curves on {len(data['location_curves'])} bones, {len(face)} of them under the head", flush=True)
