"""Rank catalog clips by how awkward Unity's crossfade into and out of them is.
Inputs: Review/TRANSITIONS/poses/*.json (transition_pose_dump.py) and a catalog map (id, clip per gender, blend settings).
For each entry and gender: hand / elbow / knee travel (cm, relative to the pelvis) between the listening pose and the
clip's entry pose, and between the clip's exit pose and the listening pose; the blend time Unity uses; the resulting
peak hand speed (a smooth blend peaks at about 1.5x the mean speed); and whether the forearms change sides (folded or
crossed arms against hands on the lap: a straight crossfade drags the forearms through each other).
python transition_audit.py <catalog_map.json> <out folder>"""
import json, os, sys, math
cmap, out = sys.argv[1], sys.argv[2]
P = os.path.join(os.path.dirname(os.path.abspath(__file__)), "Review", "TRANSITIONS", "poses")
def load(path):
    n = os.path.basename(path)[:-4].replace(" ", "_"); f = os.path.join(P, n + ".json")
    return json.load(open(f)) if os.path.exists(f) else None
def rel(d, i):                     # joint -> position relative to the pelvis at sample i
    j = d["joints"]; p = d["pos"][i]; pel = p[j.index("pelvis")]
    return {n: [p[k][a] - pel[a] for a in range(3)] for k, n in enumerate(j)}
def dist(a, b): return math.dist(a, b)
def travel(a, b):
    return dict(hand=max(dist(a["hand_l"], b["hand_l"]), dist(a["hand_r"], b["hand_r"])),
                elbow=max(dist(a["lowerarm_l"], b["lowerarm_l"]), dist(a["lowerarm_r"], b["lowerarm_r"])),
                knee=max(dist(a["calf_l"], b["calf_l"]), dist(a["calf_r"], b["calf_r"])),
                head=dist(a["head"], b["head"]))
def side_axis(ref):                # the axis along which the two hands are apart in the listening pose
    d = [ref["hand_l"][a] - ref["hand_r"][a] for a in range(3)]; k = max(range(3), key=lambda a: abs(d[a]))
    return k, (1 if d[k] > 0 else -1)
def crossed(pose, axis, sign):     # wrists level with or past each other
    return (pose["hand_l"][axis] - pose["hand_r"][axis]) * sign < 6.0
entries = json.load(open(cmap)); rows = []
for g in "FM":
    ref_d = load(next(e[g] for e in entries if e["id"] == "BL_01.neutral_listening")); ref = rel(ref_d, 0)
    axis, sign = side_axis(ref)
    for e in entries:
        if not e[g]: continue
        d = load(e[g])
        if d is None: continue
        length = (d["range"][1] - d["range"][0]) / d["fps"]; n = len(d["pos"])
        hold = e["hold" + g]; looping_core = not e["oneShot"] and hold[1] <= hold[0]
        first, last = rel(d, 0), rel(d, n - 1)
        if hold[1] > hold[0]: kind = "entry/exit"
        elif e["oneShot"]: kind = "one-shot"
        elif e["id"].startswith(("ACT_", "QS_", "AP_")): kind = "action"
        else: kind = "posture loop"
        # blend times as AudienceAnimationPlayer.BeginTransition / OneShotReturnDuration choose them
        if e["blendIn"] > 0: tin = e["blendIn"]
        elif e["oneShot"]: tin = min(1.4, length * .25)
        elif kind == "posture loop": tin = 1.4
        else: tin = min(1.4, max(.45, length * .35))
        tout = e["blendOut"] if e["blendOut"] > 0 else (1.4 if kind == "posture loop" else min(1.25, length * .30))
        # reactions authored on the writing / typing loop start from and return to that loop, not the listening pose
        base = {"RX_01": "ACT_09.note_taking", "RX_07": "ACT_09.note_taking", "RX_08": "ACT_09.note_taking",
                "RX_13": "ACT_09.note_taking", "RX_02": "ACT_01.laptoptyping", "RX_14": "ACT_01.laptoptyping"}.get(e["id"][:5])
        ref_here = ref
        if base:
            bd = load(next(x[g] for x in entries if x["id"] == base))
            cands = [rel(bd, i) for i in range(len(bd["pos"]))]
            ref_here = min(cands, key=lambda c: travel(c, first)["hand"])
        ref_keep, ref = ref, ref_here
        tin_d = travel(ref, first)
        if kind in ("posture loop", "action"):       # left at any moment: worst and typical frame
            outs = [travel(rel(d, i), ref) for i in range(n)]
            tout_d = {k: max(o[k] for o in outs) for k in outs[0]}
            cross = any(crossed(rel(d, i), axis, sign) for i in range(n))
        else:
            tout_d = travel(last, ref); cross = crossed(first, axis, sign) or crossed(last, axis, sign)
        hold_cross = any(crossed(rel(d, i), axis, sign) for i in range(n))
        vin, vout = 1.5 * tin_d["hand"] / tin, 1.5 * tout_d["hand"] / tout
        score = max(vin, vout) + (60 if cross else 0) + 2 * max(tin_d["knee"], tout_d["knee"])
        ref = ref_keep
        rows.append(dict(id=e["id"], g=g, kind=kind, len=round(length, 1), tin=round(tin, 2), tout=round(tout, 2),
            hand_in=round(tin_d["hand"], 1), hand_out=round(tout_d["hand"], 1), elbow_in=round(tin_d["elbow"], 1),
            elbow_out=round(tout_d["elbow"], 1), knee=round(max(tin_d["knee"], tout_d["knee"]), 1),
            v_in=round(vin), v_out=round(vout), cross_at_blend=cross, arms_cross_in_clip=hold_cross, score=round(score),
            file=os.path.basename(e[g]), wrapped="EntryExit" in os.path.basename(e[g])))
rows.sort(key=lambda r: -r["score"])
os.makedirs(out, exist_ok=True)
json.dump(rows, open(os.path.join(out, "transition_audit.json"), "w"), indent=0)
with open(os.path.join(out, "transition_audit.csv"), "w", encoding="utf8") as f:
    cols = list(rows[0]); f.write(",".join(cols) + "\n")
    for r in rows: f.write(",".join(str(r[c]) for c in cols) + "\n")
print(f"{'id':38}{'g':2}{'kind':13}{'len':>5}{'Tin':>5}{'Tout':>5}{'hIn':>6}{'hOut':>6}{'vIn':>5}{'vOut':>5}{'knee':>6} cross")
for r in rows[:70]:
    print(f"{r['id']:38}{r['g']:2}{r['kind']:13}{r['len']:>5}{r['tin']:>5}{r['tout']:>5}{r['hand_in']:>6}{r['hand_out']:>6}{r['v_in']:>5}{r['v_out']:>5}{r['knee']:>6} {'X' if r['cross_at_blend'] else ''}")
