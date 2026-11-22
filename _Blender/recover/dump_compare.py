"""Recovery 2026-11-22: dump key joints of FBX files in parallel and compare with last night's reference dumps.
python dump_compare.py <jobs.json> <result.json> [workers]
jobs.json: list of {"fbx": path, "ref": reference dump json, "tag": free text}
A match means the same frame range and every joint within 0.05 cm on every sampled frame."""
import json, os, subprocess, sys, hashlib
from concurrent.futures import ThreadPoolExecutor

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
os.chdir(ROOT)
B = r"C:\Program Files\Blender Foundation\Blender 5.1\blender.exe"
DUMP = os.path.join(ROOT, "_Blender", "transition_pose_dump.py")
OUT = os.path.join(ROOT, "_Blender", "recover", "dumps")
os.makedirs(OUT, exist_ok=True)


def dump(fbx):
    key = hashlib.md5((fbx + str(os.path.getsize(fbx)) + str(os.path.getmtime(fbx))).encode()).hexdigest()[:16]
    out = os.path.join(OUT, key + ".json")
    if not os.path.exists(out):
        subprocess.run([B, "-b", "--python", DUMP, "--", os.path.abspath(fbx), out],
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    return json.load(open(out)) if os.path.exists(out) else None


def compare(a, b):
    if a is None: return dict(match=False, why="dump failed")
    if a["range"] != b["range"]: return dict(match=False, why=f"range {a['range']} vs {b['range']}")
    worst = 0.0; joint = ""
    for fa, fb in zip(a["pos"], b["pos"]):
        for j, (pa, pb) in enumerate(zip(fa, fb)):
            d = max(abs(x - y) for x, y in zip(pa, pb))
            if d > worst: worst, joint = d, a["joints"][j]
    return dict(match=worst <= 0.05, why=f"max {worst:.2f} cm at {joint}")


def work(job):
    r = compare(dump(job["fbx"]), json.load(open(job["ref"])))
    return {**job, **r}


jobs = json.load(open(sys.argv[1]))
workers = int(sys.argv[3]) if len(sys.argv) > 3 else 10
with ThreadPoolExecutor(workers) as ex:
    res = list(ex.map(work, jobs))
json.dump(res, open(sys.argv[2], "w"), indent=1)
bad = [r for r in res if not r["match"]]
print("compared", len(res), "| match", len(res) - len(bad), "| differ", len(bad))
for r in bad:
    print("  DIFF", r["fbx"], "|", r["why"], "|", r.get("tag", ""))
