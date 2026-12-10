"""Export the layered nod clips of ReHear_Nods_Compare.blend to the Unity clip FBXs (same file names).

Headless:  blender -b --python export_nods_layer_fbx.py -- [--out <dir>] [stem ...]

For every clip the ORIGINAL FBX (kept in _Blender/fbx_backup/nods_before_layer) is imported fresh, so the node names,
the 285-bone Generic rig, the rest pose and all 15 meshes are exactly the shipped ones (nothing can be hidden or
renamed).  The layered bone and shape-key curves are then loaded from the .blend and written into the take at the
frames Unity already reads (the .fbx.meta clip windows stay valid); frames outside that window keep the original data.

Frame conventions: the Blender importer puts Unity frame U at Blender frame U + 1, the exporter writes Blender
frame B as Unity frame B.  All curves are therefore rebuilt in Unity frames before the export.
"""
import bpy, sys, json, math, re, shutil, time
from pathlib import Path

ROOT = Path(r"D:\Github\ReHear")
BLEND = ROOT / "_Blender" / "ReHear_Nods_Compare.blend"
MANIFEST = ROOT / "_Blender" / "nods_export_manifest.json"
BACKUP = ROOT / "_Blender" / "fbx_backup" / "nods_before_layer"
CLIPS = ROOT / "Assets" / "06_Animation" / "Clips"
argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
OUT = None
if "--out" in argv:
    i = argv.index("--out"); OUT = Path(argv[i + 1]); del argv[i:i + 2]
ONLY = set(argv)
UNTOUCHED = [('pose.bones["pelvis"].location', 0), ('pose.bones["pelvis"].location', 1), ('pose.bones["pelvis"].location', 2)] + \
            [(f'pose.bones["{b}"].rotation_quaternion', i) for b in ("foot_l", "foot_r", "ball_l", "ball_r", "thigh_l", "thigh_r", "calf_r") for i in range(4)]
CHECK = [(f'pose.bones["{b}"].rotation_quaternion', i) for b in ("head", "spine_03", "hand_r", "lowerarm_l", "pelvis") for i in range(4)]

def base_name(n): return re.sub(r"\.\d{3}$", "", n)        # the shipped FBXs carry Blender suffixes (MY2_Skin_Head.005)
def fcurves_of(action):
    out = []
    for layer in action.layers:
        for strip in layer.strips:
            for cb in strip.channelbags: out.extend(cb.fcurves)
    return out
def bag_of(ad):
    for layer in ad.action.layers:
        for strip in layer.strips: return strip.channelbag(ad.action_slot, ensure=True)
    return ad.action.layers.new("Layer").strips.new(type="KEYFRAME").channelbag(ad.action_slot, ensure=True)
def write_dense(curve, f0, values):
    pts = curve.keyframe_points; pts.clear(); pts.add(len(values))
    flat = [0.0] * (2 * len(values))
    flat[0::2] = [float(f0 + i) for i in range(len(values))]; flat[1::2] = values
    pts.foreach_set("co", flat); pts.foreach_set("interpolation", [1] * len(values)); curve.update()     # 1 = LINEAR
def import_fbx(path):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.context.scene.render.fps = 30
    bpy.ops.import_scene.fbx(filepath=str(path), use_anim=True, automatic_bone_orientation=False, use_prepost_rot=True)
    arms = [o for o in bpy.data.objects if o.type == "ARMATURE"]
    assert len(arms) == 1, [o.name for o in arms]
    return arms[0], [o for o in bpy.data.objects if o.type == "MESH"]

def merge(cb, lay, imp_curves, uoff, N, R0, R1, keep_original_outside, group):
    """Rebuild every curve of this channelbag in Unity frames: layered data inside the clip, original outside."""
    lay_curves = {(c.data_path, c.array_index): c for c in fcurves_of(lay)} if lay else {}
    n = 0
    for key in set(lay_curves) | set(imp_curves):
        lc, ic = lay_curves.get(key), imp_curves.get(key)
        vals = []
        for U in range(R0, R1 + 1):
            c = U - uoff
            if lc is not None and 1 <= c <= N: v = lc.evaluate(c)
            elif ic is not None and (keep_original_outside or lc is None): v = ic.evaluate(U + 1)
            else: v = lc.evaluate(min(max(c, 1), N))
            vals.append(v)
        if ic is None:
            ic = cb.fcurves.new(key[0], index=key[1], group_name=group); imp_curves[key] = ic
        write_dense(ic, R0, vals); n += 1
    return n

def export_clip(m):
    t0 = time.time(); stem = m["stem"]; N = m["frames"][1]; kind = m["kind"]
    dst = CLIPS / m["folder"] / f"{stem}.fbx"; src = BACKUP / m["folder"] / f"{stem}.fbx"
    if not src.exists():
        src.parent.mkdir(parents=True, exist_ok=True); shutil.copy2(dst, src)              # first run: keep the shipped clip
    out = (OUT / f"{stem}.fbx") if OUT else dst
    arm, meshes = import_fbx(src); sc = bpy.context.scene
    assert arm.name == "root" and len(arm.data.bones) == 285, (arm.name, len(arm.data.bones))
    assert sorted(base_name(o.name) for o in meshes) == sorted(m["meshes"]), (sorted(o.name for o in meshes), m["meshes"])
    rest = {b.name: b.matrix_local.copy() for b in arm.data.bones}; arm_scale = tuple(arm.scale)
    ad = arm.animation_data; a0, a1 = (int(round(v)) for v in ad.action.frame_range)
    names = [m["action"]] + list(m["key_actions"].values())
    with bpy.data.libraries.load(str(BLEND), link=False) as (s_, d_):
        missing = [n for n in names if n not in s_.actions]
        assert not missing, missing
        d_.actions = names
    lay = d_.actions[0]; lay_keys = dict(zip(m["key_actions"].keys(), d_.actions[1:]))
    cb = bag_of(ad); imp = {(c.data_path, c.array_index): c for c in cb.fcurves}
    lay_map = {(c.data_path, c.array_index): c for c in fcurves_of(lay)}
    # ---- where does layered frame c sit in the shipped take?  (Unity frame U = c + uoff)
    info = {}
    if kind == "v4":                                   # baked from the Unity V4 .anim, not from this FBX
        uoff = 1 if stem.endswith("_F") else -1
    else:
        ref = [k for k in UNTOUCHED if k in imp and k in lay_map]; best = None
        for shift in range(a0 - 4, a1 - N + 5):
            cost = sum(abs(lay_map[k].evaluate(c) - imp[k].evaluate(c + shift)) for k in ref for c in range(1, N + 1, 4)) / (len(ref) * len(range(1, N + 1, 4)))
            if best is None or cost < best[0]: best = (cost, shift)
        info["match_cost"] = round(best[0], 6)
        assert best[0] < 2e-3, f"{stem}: the layered clip does not line up with the shipped FBX (cost {best[0]:.5f} at shift {best[1]})"
        uoff = best[1] - 1
    if kind == "v4": R0, R1 = 1 + uoff, N + uoff
    else: R0, R1 = min(a0 - 1, 1 + uoff), max(a1 - 1, N + uoff)
    expect = {k: [lay_map[k].evaluate(c) for c in (1, N // 3, N // 2, N - 5)] for k in CHECK if k in lay_map}
    n_b = merge(cb, lay, imp, uoff, N, R0, R1, kind != "v4", "Layer")
    n_k = 0; face_expect = None
    for o in meshes:
        key = o.data.shape_keys
        if key is None: continue
        lk = lay_keys.get(base_name(o.name))
        if key.animation_data is None or key.animation_data.action is None:
            if lk is None: continue
            kad = key.animation_data_create(); act = bpy.data.actions.new(f"Key|{o.name}"); kad.action = act
            kad.action_slot = act.slots.new("KEY", key.name)
        kad = key.animation_data; kcb = bag_of(kad)
        kimp = {(c.data_path, c.array_index): c for c in kcb.fcurves}
        if lk is not None and "Skin_Head" in o.name:
            lkm = {(c.data_path, c.array_index): c for c in fcurves_of(lk)}
            face_expect = (o.name, {k[0]: [lkm[k].evaluate(c) for c in (1, N // 3, N // 2, N - 5)] for k in lkm if any(s in k[0] for s in ("mouthSmileLeft", "browInnerUp", "eyeBlinkLeft", "noseSneerLeft"))})
        n_k += merge(kcb, lk, kimp, uoff, N, R0, R1, kind != "v4", "Face")
    # ---- export: armature + every mesh, nothing hidden, the project's FBX settings
    for o in bpy.data.objects: o.hide_set(False); o.hide_viewport = False; o.select_set(False)
    for b in arm.data.bones: b.hide = False
    for col in arm.data.collections_all: col.is_visible = True
    for o in [arm] + meshes: o.select_set(True)
    bpy.context.view_layer.objects.active = arm
    sc.frame_start, sc.frame_end = R0, R1; sc.frame_set(R0)
    out.parent.mkdir(parents=True, exist_ok=True)
    res = bpy.ops.export_scene.fbx(
        filepath=str(out), use_selection=True, object_types={"ARMATURE", "MESH"}, global_scale=1.0, apply_unit_scale=True,
        apply_scale_options="FBX_SCALE_NONE", use_space_transform=True, axis_forward="-Z", axis_up="Y", use_mesh_modifiers=True,
        mesh_smooth_type="OFF", add_leaf_bones=False, primary_bone_axis="Y", secondary_bone_axis="X", use_armature_deform_only=False,
        armature_nodetype="NULL", bake_anim=True, bake_anim_use_all_bones=True, bake_anim_use_nla_strips=False,
        bake_anim_use_all_actions=False, bake_anim_force_startend_keying=True, bake_anim_step=1.0, bake_anim_simplify_factor=0.0,
        path_mode="AUTO", embed_textures=False)
    assert "FINISHED" in res and out.exists(), res
    # ---- verify the written file: same rig, same take frames, the layered values where Unity reads them
    arm2, meshes2 = import_fbx(out)
    b0, b1 = (int(round(v)) for v in arm2.animation_data.action.frame_range)
    rest_err = max(max(abs(a - b) for ra, rb in zip(rest[b.name], b.matrix_local) for a, b in zip(ra, rb)) for b in arm2.data.bones)
    cur = {(c.data_path, c.array_index): c for c in fcurves_of(arm2.animation_data.action)}
    err = 0.0
    for bone_path in {k[0] for k in expect}:
        for j, c in enumerate((1, N // 3, N // 2, N - 5)):
            qa = [expect[(bone_path, i)][j] for i in range(4)]; qb = [cur[(bone_path, i)].evaluate(c + uoff + 1) for i in range(4)]
            dot = abs(sum(x * y for x, y in zip(qa, qb))); err = max(err, math.degrees(2 * math.acos(min(1.0, dot))))
    face_err = None
    if face_expect:
        o2 = next(o for o in meshes2 if o.name == face_expect[0]); kc = {c.data_path: c for c in fcurves_of(o2.data.shape_keys.animation_data.action)}
        face_err = max(abs(v - kc[p].evaluate(c + uoff + 1)) for p, vs in face_expect[1].items() for v, c in zip(vs, (1, N // 3, N // 2, N - 5)))
    info.update(stem=stem, out=str(out), kind=kind, layered_frames=N, unity_first=1 + uoff, unity_last=N + uoff, take=[R0, R1], shipped_take=[a0 - 1, a1 - 1],
                reimport_take=[b0 - 1, b1 - 1], node=arm2.name, bones=len(arm2.data.bones), meshes=len(meshes2), scale_same=tuple(arm2.scale) == arm_scale,
                rest_err=round(rest_err, 6), bone_err_deg=round(err, 4), face_err=None if face_err is None else round(face_err, 5),
                bone_curves=n_b, key_curves=n_k, mb=round(out.stat().st_size / 1e6, 1), seconds=round(time.time() - t0, 1))
    ok = (arm2.name == "root" and len(arm2.data.bones) == 285 and len(meshes2) == 15 and info["scale_same"] and rest_err < 1e-3 and err < 0.2
          and (face_err is None or face_err < 0.01) and [b0 - 1, b1 - 1] == [R0, R1])
    info["ok"] = bool(ok)
    return info

for m in json.loads(MANIFEST.read_text(encoding="utf-8")):
    if ONLY and m["stem"] not in ONLY: continue
    try: row = export_clip(m)
    except Exception as ex: row = {"stem": m["stem"], "ok": False, "error": f"{type(ex).__name__}: {ex}"[:600]}
    print("[NODS_EXPORT]", json.dumps(row), flush=True)
print("[NODS_EXPORT] DONE", flush=True)
