"""Entry and exit for a held arms-crossed / hand-on-chin clip (CT_05 trying_to_understand and similar).

The shipped clips hold their pose from the first frame to the last, so Unity's crossfade had to invent the fold and the
forearms passed through each other. Here the clip is wrapped as

    [entry: listening pose -> first frame]  [the clip itself]  [exit: last frame -> listening pose]

The entry starts from the gender's BL_01 listening pose. The arm that ends underneath moves first; the arm that lies on
top follows a moment later and travels along a curve in front of it. Hips stay on the seat and both feet stay planted
where the listening pose has them (the legs keep the listening pose for the whole clip, as Unity's leg hold already
does for one-shot reactions). The exit lets the top arm go first.

blender -b --python claude_review_fold_entry.py -- <clip name, e.g. CT_05_trying_to_understand> <out label> <out.blend> [render dir]
"""
import bpy, sys, os, json, math
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import claude_review_lib as L
from mathutils import Vector

args = sys.argv[sys.argv.index("--") + 1:]
CLIP, LABEL, OUT_BLEND = args[:3]
RENDER = args[3] if len(args) > 3 else None
# seconds: entry / exit length; arcs in cm (forward, up, out) for the arm underneath and the arm on top
TUNE = {"M": dict(entry=1.60, exit=1.70, under=(3.0, 5.0, 1.0), over=(2.0, 8.5, 1.0)),
        "F": dict(entry=1.40, exit=1.50, under=(2.5, 4.5, 1.0), over=(2.0, 7.0, 1.0))}
bpy.ops.wm.read_factory_settings(use_empty=True)
sc = bpy.context.scene; sc.render.fps = L.FPS
report = {}

for gi, tag in enumerate(("F", "M")):
    T = TUNE[tag]
    listen = L.Clip(L.gpath(tag, "BL_01_neutral_listening"))
    mid = listen.n // 2
    A, faceA = listen.at(mid), listen.face_at(mid)
    clip = L.Clip(L.gpath(tag, CLIP))
    label = f"{LABEL}_{tag}"
    arm, meshes, col = L.container(tag, label, x=gi * 0.9, src=L.gpath(tag, CLIP))
    work = L.Work(arm)
    under, over = L.under_over(work, clip.at(0))
    n_in, n_out = int(round(T["entry"] * L.FPS)) + 1, int(round(T["exit"] * L.FPS)) + 1
    plan_in = dict(spine=(.22, 1.0), head=(.25, 1.0), legs="A", fingers_late=.58,
                   arms={under: (0.0, .62) + T["under"], over: (.32, 1.0) + T["over"]})
    plan_out = dict(spine=(0.0, .78), head=(0.0, .75), legs="A", fingers_late=.0, fingers_early=.30,
                    arms={over: (0.0, .66) + T["over"], under: (.34, 1.0) + T["under"]})
    mA = work.measure(A)
    middle, fmid = [], []
    for k in range(clip.n):
        pose = L.blend_pose(clip.at(k), A, lambda b: 1.0 if L.is_leg(b) else 0.0)
        work.set(pose); work.plant_legs(mA)
        middle.append(work.get()); fmid.append(clip.face_at(k))
    # the clip body already has the listening legs, so entry and exit only move the upper body
    entry, fin = L.transition(work, A, middle[0], n_in, plan_in, faceA, clip.face_at(0))
    leave, fout = L.transition(work, middle[-1], A, n_out, plan_out, clip.face_at(clip.n - 1), faceA)
    # entry's last frame is the clip's first frame and the clip's last frame is exit's first: drop the duplicates
    poses = entry[:-1] + middle + leave[1:]
    faces = fin[:-1] + fmid + fout[1:]
    L.write_clip(arm, poses, faces, meshes, start=1, name=label)
    e0, e1 = 1, 1 + n_in - 1               # entry frames (inclusive), clip body, exit
    b0, b1 = e1, e1 + clip.n - 1
    x0, x1 = b1, b1 + n_out - 1
    report[label] = dict(frames=[1, len(poses)], seconds=round((len(poses) - 1) / L.FPS, 2),
                         entry=[e0, e1], body=[b0, b1], exit=[x0, x1], under_arm=under, over_arm=over, armature=arm.name)
    print("[FOLD]", label, json.dumps(report[label]), flush=True)
    L.show(meshes)

sc.frame_set(1)
os.makedirs(os.path.dirname(OUT_BLEND), exist_ok=True)
bpy.ops.wm.save_as_mainfile(filepath=OUT_BLEND)
json.dump(report, open(OUT_BLEND.replace(".blend", ".json"), "w"), indent=1)
print("[FOLD] saved", OUT_BLEND, flush=True)
