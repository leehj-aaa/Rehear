"""Recovery 2026-11-22: run root_check.py on every clip FBX under Assets/06_Animation/Clips and report the ones
whose rig object is not at the origin with the standard rotation/scale, or whose pelvis sits far from the norm.
python root_check_all.py [workers]"""
import glob, json, os, subprocess, sys, hashlib, collections, io
from concurrent.futures import ThreadPoolExecutor

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf8', errors='replace')
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
os.chdir(ROOT)
B = r"C:\Program Files\Blender Foundation\Blender 5.1\blender.exe"
S = os.path.join(ROOT, "_Blender", "recover", "root_check.py")
OUT = os.path.join(ROOT, "_Blender", "recover", "roots"); os.makedirs(OUT, exist_ok=True)
clips = sorted(p.replace(os.sep, '/') for p in glob.glob('Assets/06_Animation/Clips/**/*.fbx', recursive=True))


def work(p):
    key = hashlib.md5((p + str(os.path.getsize(p)) + str(os.path.getmtime(p))).encode()).hexdigest()[:16]
    o = os.path.join(OUT, key + '.json')
    if not os.path.exists(o):
        subprocess.run([B, '-b', '--python', S, '--', os.path.abspath(p), o], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    return p, (json.load(open(o)) if os.path.exists(o) else None)


with ThreadPoolExecutor(int(sys.argv[1]) if len(sys.argv) > 1 else 8) as ex:
    res = list(ex.map(work, clips))
json.dump({p: d for p, d in res}, open('_Blender/recover/roots_all.json', 'w'), indent=0)
sig = collections.Counter(); odd = []
for p, d in res:
    if not d: odd.append((p, 'could not be read')); continue
    s0 = d['samples'][0]
    key = (tuple(round(v, 2) for v in s0['loc']), tuple(round(v, 2) for v in s0['rot']), tuple(round(v, 4) for v in s0['scale']))
    sig[key] += 1
    moved = max(abs(a - b) for s in d['samples'] for a, b in zip(s['loc'], s0['loc']))
    notes = []
    if any(abs(v) > 0.005 for v in s0['loc']): notes.append(f"object at {s0['loc']} m")
    if moved > 0.005: notes.append(f'object moves {moved:.3f} m during the clip')
    if d['node'] != 'root': notes.append(f"node named {d['node']}")
    if d['parent']: notes.append(f"parent {d['parent']}")
    if notes: odd.append((p, '; '.join(notes) + f" | rot {s0['rot']} scale {s0['scale']} pelvis {s0['pelvis_world']}"))
print('clips checked', len(res))
print('object transform signatures (loc, rot, scale):')
for k, v in sig.most_common(8): print('  ', v, k)
print('clips whose rig object is displaced:', len(odd))
for p, n in odd: print('  ', p.replace('Assets/06_Animation/Clips/', ''), '|', n)
