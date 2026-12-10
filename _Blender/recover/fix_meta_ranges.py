"""Recovery 2026-11-22: clip FBXs that were re-exported from Blender after the 11/14 commit play their whole take,
but their metas came back from git with the 11/14 firstFrame/lastFrame. Set the range to the file's own take
(Blender import range - 1 = Unity frame numbers), exactly as the backed-up CT_05 metas show (2..360 -> 4..362).
python fix_meta_ranges.py [apply]"""
import json, os, re, subprocess, sys, hashlib
from concurrent.futures import ThreadPoolExecutor

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
os.chdir(ROOT)
APPLY = len(sys.argv) > 1 and sys.argv[1] == "apply"
B = r"C:\Program Files\Blender Foundation\Blender 5.1\blender.exe"
DUMP = os.path.join(ROOT, "_Blender", "transition_pose_dump.py")
OUT = os.path.join(ROOT, "_Blender", "recover", "dumps")
before = json.load(open("_Blender/recover/git_status_before.json"))
clips = sorted(p for p in before if p.endswith(".fbx") and "CT_04" not in p)


def take(fbx):
    key = hashlib.md5((fbx + str(os.path.getsize(fbx)) + str(os.path.getmtime(fbx))).encode()).hexdigest()[:16]
    out = os.path.join(OUT, key + ".json")
    if not os.path.exists(out):
        subprocess.run([B, "-b", "--python", DUMP, "--", os.path.abspath(fbx), out], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    return json.load(open(out))["range"]


with ThreadPoolExecutor(10) as ex:
    ranges = dict(zip(clips, ex.map(take, clips)))
pair = re.compile(r"^(\s+firstFrame: )(-?[\d.]+)(\s*\r?\n\s+lastFrame: )(-?[\d.]+)", re.M)
for p in clips:
    m = p + ".meta"
    t = open(m, encoding="utf8", newline="").read()
    found = pair.findall(t)
    a, b = ranges[p][0] - 1, ranges[p][1] - 1
    if len(found) != 1:
        print(f"[META] {os.path.basename(p)}: {len(found)} explicit clips, take {a}..{b} - left alone"); continue
    old = (float(found[0][1]), float(found[0][3]))
    if old == (a, b):
        print(f"[META] {os.path.basename(p)}: already {a}..{b}"); continue
    print(f"[META] {os.path.basename(p)}: {old[0]:g}..{old[1]:g} -> {a}..{b}" + ("" if APPLY else "  (dry run)"))
    if APPLY:
        bak = "_Blender/recover/replaced/" + m
        os.makedirs(os.path.dirname(bak), exist_ok=True)
        if not os.path.exists(bak): open(bak, "w", encoding="utf8", newline="").write(t)
        open(m, "w", encoding="utf8", newline="").write(pair.sub(lambda g: f"{g[1]}{a}{g[3]}{b}", t, count=1))
