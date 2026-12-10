import bpy, sys, glob, os, json
base = r"D:\Github\ReHear\Assets\06_Animation\Clips"
files = sorted(glob.glob(base + r"\*.fbx") + glob.glob(base + r"\Female\*.fbx") + glob.glob(base + r"\Male\*.fbx"))
skip = {"CT_04_clarity_recovery_01_F", "CT_04_clarity_recovery_02_F", "CT_04_clarity_recovery_01_M", "CT_04_clarity_recovery_02_M"}
def fcurves(a):
    out = []
    for layer in a.layers:
        for strip in layer.strips:
            for cb in strip.channelbags: out.extend(cb.fcurves)
    return out
rows = []
for path in files:
    stem = os.path.splitext(os.path.basename(path))[0]
    if stem in skip: continue
    try:
        bpy.ops.wm.read_factory_settings(use_empty=True)
        bpy.ops.import_scene.fbx(filepath=path, automatic_bone_orientation=False, ignore_leaf_bones=False, use_anim=True)
        arms = [o for o in bpy.data.objects if o.type == "ARMATURE"]; meshes = [o for o in bpy.data.objects if o.type == "MESH"]
        arm = arms[0] if arms else None
        act = arm.animation_data.action if arm and arm.animation_data else None
        animated = len({fc.data_path.split('"')[1] for fc in fcurves(act) if fc.data_path.startswith("pose.bones")}) if act else 0
        rows.append({"file": os.path.relpath(path, base), "node": arm.name if arm else None, "armatures": len(arms), "bones": len(arm.data.bones) if arm else 0,
                     "meshes": len(meshes), "animated_bones": animated, "frames": [int(v) for v in act.frame_range] if act else None,
                     "shape_meshes": sum(1 for m in meshes if m.data.shape_keys)})
    except Exception as ex:
        rows.append({"file": os.path.relpath(path, base), "error": str(ex)[:200]})
    print("[AUDIT]", json.dumps(rows[-1]), flush=True)
out = r"C:\Users\BORA\AppData\Local\Temp\claude\629a55d95521051f\20e8790c-6d9e-462b-9529-9df3867f6663\scratchpad\clip_audit.json"
open(out, "w").write(json.dumps(rows, indent=1)); print("[AUDIT] DONE", len(rows), flush=True)
