"""Recovery 2026-11-22: find which armature in a .blend is the source of a clip, by comparing key joints with last
night's reference dumps.   blender -b <file.blend> --python scan_blend.py -- <refs dir> <out.json> [name filter regex]
For every armature whose action has the same length as a reference, sample the reference's frames (shifted by the
range offset) and report the largest joint difference in cm."""
import bpy, sys, json, glob, os, re

refs_dir, out = sys.argv[sys.argv.index("--") + 1:][:2]
flt = sys.argv[sys.argv.index("--") + 3] if len(sys.argv) > sys.argv.index("--") + 3 else ""
refs = []
for p in glob.glob(os.path.join(refs_dir, "*.json")):
    name = os.path.basename(p)[:-5]
    if flt and not re.search(flt, name): continue
    d = json.load(open(p)); d["name"] = name; refs.append(d)
by_len = {}
for r in refs: by_len.setdefault(r["range"][1] - r["range"][0], []).append(r)

for o in list(bpy.data.objects):
    if o.type == "MESH": bpy.data.objects.remove(o, do_unlink=True)
res = []
blend = bpy.data.filepath
for sc in bpy.data.scenes:
    bpy.context.window.scene = sc
    arms = [o for o in sc.objects if o.type == "ARMATURE" and o.animation_data and o.animation_data.action and "hand_l" in o.pose.bones]
    cache = {}
    def pos(f):
        if f not in cache:
            sc.frame_set(f)
            cache[f] = {a.name: [[c * 100.0 * a.matrix_world.to_scale()[0] for c in a.pose.bones[j].matrix.translation] for j in J] for a in arms}
        return cache[f]
    for a in arms:
        f0, f1 = (int(round(v)) for v in a.animation_data.action.frame_range)
        for r in by_len.get(f1 - f0, []):
            J = r["joints"]
            if any(j not in a.pose.bones for j in J): continue
            d0 = r["range"][0] - f0
            worst = 0.0
            # cheap first pass on three frames, full pass only when those agree
            frames = r["frames"]
            for subset in ([frames[0], frames[len(frames) // 2], frames[-1]], frames):
                worst = 0.0
                for f in subset:
                    cur = pos(f - d0)[a.name]; ref = r["pos"][frames.index(f)]
                    worst = max(worst, max(abs(x - y) for pa, pb in zip(cur, ref) for x, y in zip(pa, pb)))
                    if worst > 0.5: break
                if worst > 0.5: break
            if worst <= 0.5:
                res.append(dict(ref=r["name"], blend=blend, scene=sc.name, arm=a.name, action=a.animation_data.action.name,
                                blend_range=[f0, f1], ref_range=r["range"], worst_cm=round(worst, 3)))
json.dump(res, open(out, "w"), indent=1)
print("[SCAN]", os.path.basename(blend), "matches", len(res))
