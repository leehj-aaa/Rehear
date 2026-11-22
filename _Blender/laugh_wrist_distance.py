"""How far is a gesture clip's arm from each listening pose, joint by joint?  (plain Python, reads the JSON written by
dump_arm_local_rotations.py)

  python laugh_wrist_distance.py <dump_dir> <gesture clip stem> <side l|r> [<listening clip stem> ...]

For every listening clip it prints the largest angle between the listening pose's parent-relative joint rotation (any
frame) and the gesture's (frames where the gesture is only partly blended in: the first 45 and the last 30), plus the
largest over the whole gesture. A cross-fade between rotations near 180 degrees apart spins the joint within a frame.
"""
import json, math, os, sys

dump, gesture, side = sys.argv[1:4]
others = sys.argv[4:] or sorted(f[:-5] for f in os.listdir(dump) if f.endswith(".json") and f[:-5] != gesture and not f.startswith("ACT_"))


def load(stem):
    return json.load(open(os.path.join(dump, stem + ".json")))


def angle(a, b):
    d = abs(sum(x * y for x, y in zip(a, b)))
    return math.degrees(2 * math.acos(min(1.0, d)))


g = load(gesture)
n = len(g["bones"]["hand_" + side])
blend = list(range(0, min(45, n))) + list(range(max(0, n - 30), n))
print(f"{gesture}: {n} frames; side {side}")
print(f"{'listening clip':44s} {'hand blend':>10s} {'frame':>5s} {'hand all':>8s} {'lowerarm':>8s} {'upperarm':>8s}")
worst = {}
for stem in others:
    o = load(stem)
    row = {}
    for bone in ("hand", "lowerarm", "upperarm"):
        A = g["bones"][f"{bone}_{side}"]
        B = o["bones"][f"{bone}_{side}"]
        best_blend, at = 0.0, 0
        for i in blend:
            for q in B:
                v = angle(A[i], q)
                if v > best_blend:
                    best_blend, at = v, i
        best_all = max(angle(a, q) for a in A for q in B)
        row[bone] = (best_blend, at, best_all)
    print(f"{stem:44s} {row['hand'][0]:10.1f} {row['hand'][1]:5d} {row['hand'][2]:8.1f} {row['lowerarm'][2]:8.1f} {row['upperarm'][2]:8.1f}")
    for bone in row:
        worst[bone] = max(worst.get(bone, 0.0), row[bone][2])
    worst["hand blend"] = max(worst.get("hand blend", 0.0), row["hand"][0])
print("largest:", {k: round(v, 1) for k, v in worst.items()})
