"""Recovery 2026-11-22: root-offset check for the clips installed during the recovery, 12 at a time."""
import json, os, subprocess, sys, hashlib, io, glob
from concurrent.futures import ThreadPoolExecutor

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf8', errors='replace')
os.chdir(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))))
B = r"C:\Program Files\Blender Foundation\Blender 5.1\blender.exe"
S = os.path.abspath('_Blender/recover/root_check.py'); OUT = os.path.abspath('_Blender/recover/roots')
os.makedirs(OUT, exist_ok=True)
mine = sorted({p.replace(os.sep, '/').split('replaced/', 1)[1] for p in glob.glob('_Blender/recover/replaced/**/*.fbx', recursive=True)})
new = [p.replace(os.sep, '/') for p in glob.glob('Assets/06_Animation/Clips/ACT_10_Laugh_*.fbx') + glob.glob('Assets/06_Animation/Clips/ACT_09_NoteTaking_*.fbx')
       + glob.glob('Assets/06_Animation/Clips/ClaudeReview/*.fbx') + glob.glob('Assets/06_Animation/Clips/*/CT_04_clarity_recovery_*.fbx')
       + glob.glob('Assets/06_Animation/Clips/*/ACT_1[12]_*.fbx')]
clips = [p for p in sorted(set(mine + new)) if os.path.exists(p)]


def work(p):
    key = hashlib.md5((p + str(os.path.getsize(p)) + str(os.path.getmtime(p))).encode()).hexdigest()[:16]
    o = os.path.join(OUT, key + '.json')
    if not os.path.exists(o):
        subprocess.run([B, '-b', '--python', S, '--', os.path.abspath(p), o], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    return p, (json.load(open(o)) if os.path.exists(o) else None)


with ThreadPoolExecutor(12) as ex:
    res = list(ex.map(work, clips))
odd = 0
for p, d in res:
    if not d:
        print('FAILED', p); odd += 1; continue
    s0 = d['samples'][0]
    moved = max(abs(a - b) for s in d['samples'] for a, b in zip(s['loc'], s0['loc']))
    ok = all(abs(v) < 0.005 for v in s0['loc']) and moved < 0.005 and d['node'] == 'root' and abs(s0['scale'][0] - 0.01) < 1e-4 and all(abs(v) < 0.01 for v in s0['rot'])
    pel = s0['pelvis_world']
    if not ok or abs(pel[0]) > 0.15 or abs(pel[1]) > 0.25 or not (0.40 < pel[2] < 0.65):
        odd += 1
        print('ODD', p.replace('Assets/06_Animation/Clips/', ''), '| node', d['node'], '| loc', s0['loc'], '| rot', s0['rot'], '| scale', s0['scale'][0], '| moves', round(moved, 3), '| pelvis', pel)
print('checked', len(res), '| displaced or unusual:', odd)
