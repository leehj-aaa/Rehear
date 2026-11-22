"""Recovery 2026-11-22: verify clip FBX files sit at the origin (rig node 'root', no offset, scale 0.01) and, when a
reference dump exists, that the motion still matches it.  Low parallelism so the machine stays usable.
python verify_origin.py <workers> <fbx> [<fbx> ...]      (or a glob in quotes)"""
import glob, json, os, subprocess, sys, io
from concurrent.futures import ThreadPoolExecutor

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf8', errors='replace')
os.chdir(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))))
B = r"C:\Program Files\Blender Foundation\Blender 5.1\blender.exe"
ROOTS = os.path.abspath('_Blender/recover/root_check.py'); DUMP = os.path.abspath('_Blender/transition_pose_dump.py')
TMP = os.path.abspath('_Blender/recover/verify_tmp'); os.makedirs(TMP, exist_ok=True)
workers = int(sys.argv[1])
files = []
for a in sys.argv[2:]: files += sorted(glob.glob(a, recursive=True)) or [a]
files = [f.replace(os.sep, '/') for f in files if f.lower().endswith('.fbx')]


def run(script, fbx, out):
    if os.path.exists(out): os.remove(out)
    subprocess.run([B, '-b', '--python', script, '--', os.path.abspath(fbx), out], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    return json.load(open(out)) if os.path.exists(out) else None


def work(p):
    name = os.path.basename(p)[:-4]
    d = run(ROOTS, p, os.path.join(TMP, name + '.root.json'))
    if not d: return p, 'FAILED to read', False
    s0 = d['samples'][0]
    moved = max(abs(a - b) for s in d['samples'] for a, b in zip(s['loc'], s0['loc']))
    ok = all(abs(v) < 0.005 for v in s0['loc']) and moved < 0.005 and d['node'] == 'root' and abs(s0['scale'][0] - .01) < 1e-4 and all(abs(v) < 0.01 for v in s0['rot'])
    note = f"root at {s0['loc']} m, pelvis {s0['pelvis_world']}"
    ref = '_Blender/Review/TRANSITIONS/poses/' + name + '.json'
    if os.path.exists(ref):
        a = run(DUMP, p, os.path.join(TMP, name + '.pose.json')); b = json.load(open(ref))
        if not a or a['range'] != b['range']: note += ' | motion: range differs from last night'
        else:
            worst = max(abs(x - y) for fa, fb in zip(a['pos'], b['pos']) for pa, pb in zip(fa, fb) for x, y in zip(pa, pb))
            note += f' | motion vs last night: max {worst:.2f} cm'
    return p, note, ok


with ThreadPoolExecutor(workers) as ex:
    res = list(ex.map(work, files))
bad = [r for r in res if not r[2]]
for p, note, ok in res:
    if not ok or len(res) <= 30: print('OK ' if ok else 'BAD', p.replace('Assets/06_Animation/Clips/', ''), '|', note)
print('checked', len(res), '| not at origin:', len(bad))
