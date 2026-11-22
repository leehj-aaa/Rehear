"""Recovery 2026-11-22: read the clip range (firstFrame/lastFrame) that Unity had stored at import time from the
surviving old import artifacts of animation FBX files. Tells what the metas said before the deletion.
python clip_artifact_ranges.py [max files]"""
import os, re, subprocess, sys, time, io, tempfile
from concurrent.futures import ThreadPoolExecutor

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf8', errors='replace')
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
os.chdir(ROOT)
B2T = r"C:\Program Files\Unity\Hub\Editor\6000.3.9f1\Editor\Data\Tools\binary2text.exe"
BASE = '.git/rehear-reviewed-catalog-check/Library-Preserved-20261122-104453/Artifacts'
cut = time.mktime((2026, 11, 22, 10, 5, 0, 0, 0, -1)); lo = time.mktime((2026, 11, 14, 22, 5, 0, 0, 0, -1))
maxn = int(sys.argv[1]) if len(sys.argv) > 1 else 40
cands = []
for d in os.scandir(BASE):
    if d.is_dir():
        for f in os.scandir(d.path):
            st = f.stat()
            if lo <= st.st_mtime < cut and 15_000_000 < st.st_size < 130_000_000:
                with open(f.path, 'rb') as fh: head = fh.read(400_000)
                if b'ModelImporter' in head: cands.append((st.st_mtime, st.st_size, f.path))
cands.sort(reverse=True)
print('animation model artifacts written 11/14..deletion:', len(cands))


def work(c):
    mtime, size, path = c
    tmp = os.path.join(tempfile.gettempdir(), 'rh_' + os.path.basename(path) + '.txt')
    subprocess.run([B2T, os.path.abspath(path), tmp], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    info = dict(first=None, last=None, take=None, stop=None, meshes=set())
    try:
        section = None
        with open(tmp, encoding='utf8', errors='replace') as f:
            for line in f:
                if line.startswith('ID: '):
                    section = line.split(') ')[-1].strip()
                    continue
                if section == 'ModelImporter':
                    m = re.match(r'\s+(firstFrame|lastFrame) (-?[\d.]+)', line)
                    if m and info['first' if m[1] == 'firstFrame' else 'last'] is None: info['first' if m[1] == 'firstFrame' else 'last'] = float(m[2])
                    m = re.match(r'\s+takeName "([^"]*)"', line)
                    if m and info['take'] is None: info['take'] = m[1]
                elif section == 'AnimationClip':
                    m = re.match(r'\s+m_StopTime ([\d.]+)', line)
                    if m and info['stop'] is None: info['stop'] = float(m[1])
                elif section in ('SkinnedMeshRenderer', 'GameObject'):
                    m = re.match(r'\tm_Name "((?:FT2|MY2|FK2|MU2|ME2|MG2|FF2|FM2|FH2)_Skin_Head[^"]*)"', line)
                    if m: info['meshes'].add(m[1][:3])
    finally:
        try: os.remove(tmp)
        except OSError: pass
    return mtime, size, os.path.basename(path)[:10], info


with ThreadPoolExecutor(4) as ex:
    for mtime, size, name, i in ex.map(work, cands[:maxn]):
        print(time.strftime('%m-%d %H:%M', time.localtime(mtime)), f'{size:>10}', name, f"range {i['first']}..{i['last']}", f"clip seconds {i['stop']}", ''.join(sorted(i['meshes'])))
