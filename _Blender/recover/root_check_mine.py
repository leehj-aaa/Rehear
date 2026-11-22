"""Recovery 2026-11-22: root-offset check for the clips installed during the recovery (plus a few untouched clips
as a baseline), one Blender at a time.  python root_check_mine.py"""
import json, os, subprocess, sys, hashlib, io, glob

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf8', errors='replace')
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
os.chdir(ROOT)
B = r"C:\Program Files\Blender Foundation\Blender 5.1\blender.exe"
S = os.path.join(ROOT, "_Blender", "recover", "root_check.py")
OUT = os.path.join(ROOT, "_Blender", "recover", "roots"); os.makedirs(OUT, exist_ok=True)
mine = sorted({p.replace(os.sep, '/').split('replaced/', 1)[1] for p in glob.glob('_Blender/recover/replaced/**/*.fbx', recursive=True)})
new = [p.replace(os.sep, '/') for p in glob.glob('Assets/06_Animation/Clips/ACT_10_Laugh_*.fbx') + glob.glob('Assets/06_Animation/Clips/ACT_09_NoteTaking_*.fbx')
       + glob.glob('Assets/06_Animation/Clips/ClaudeReview/*.fbx')]
base = ['Assets/06_Animation/Clips/Female/BL_01_neutral_listening_F.fbx', 'Assets/06_Animation/Clips/Male/BL_01_neutral_listening_M.fbx',
        'Assets/06_Animation/Clips/Male/CT_03_delayed_gaze_return_M.fbx', 'Assets/06_Animation/Clips/Female/CT_03_delayed_gaze_return_F.fbx',
        'Assets/06_Animation/Clips/Female/DX_01_watch_check_F.fbx', 'Assets/06_Animation/Clips/Male/RX_01_pen_pause_look_M.fbx']
clips = base + [p for p in sorted(set(mine + new)) if p not in base and os.path.exists(p)]
print('clips to check', len(clips), flush=True)
for p in clips:
    key = hashlib.md5((p + str(os.path.getsize(p)) + str(os.path.getmtime(p))).encode()).hexdigest()[:16]
    o = os.path.join(OUT, key + '.json')
    if not os.path.exists(o):
        subprocess.run([B, '-b', '--python', S, '--', os.path.abspath(p), o], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    if not os.path.exists(o): print('FAILED', p, flush=True); continue
    d = json.load(open(o)); s0 = d['samples'][0]
    moved = max(abs(a - b) for s in d['samples'] for a, b in zip(s['loc'], s0['loc']))
    flag = 'OK ' if (all(abs(v) < 0.005 for v in s0['loc']) and moved < 0.005 and d['node'] == 'root') else 'ODD'
    print(flag, p.replace('Assets/06_Animation/Clips/', ''), '| node', d['node'], '| loc', s0['loc'], '| rot', s0['rot'], '| scale', s0['scale'][0], '| moves', round(moved, 3), '| pelvis', s0['pelvis_world'], '| obj curves', len(d['object_curves']), flush=True)
