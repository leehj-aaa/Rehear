"""Recovery 2026-11-22: index the import artifacts that survive in the preserved old Library.
Dumps every artifact written between the 11/14 commit and the deletion (and smaller than 12 MB) with Unity's
binary2text and records which object classes and names it holds.
python index_artifacts.py -> _Blender/recover/art_index.json (text dumps in _Blender/recover/art/)"""
import os, re, json, subprocess, time, collections
from concurrent.futures import ThreadPoolExecutor

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
os.chdir(ROOT)
B2T = r"C:\Program Files\Unity\Hub\Editor\6000.3.9f1\Editor\Data\Tools\binary2text.exe"
BASE = '.git/rehear-reviewed-catalog-check/Library-Preserved-20261122-104453/Artifacts'
OUT = '_Blender/recover/art'
os.makedirs(OUT, exist_ok=True)
lo = time.mktime((2026, 11, 14, 22, 5, 0, 0, 0, -1)); hi = time.mktime((2026, 11, 22, 10, 5, 0, 0, 0, -1))
files = []
for d in os.scandir(BASE):
    if d.is_dir():
        for f in os.scandir(d.path):
            st = f.stat()
            if lo <= st.st_mtime < hi and st.st_size < 12_000_000: files.append((f.path, st.st_mtime, st.st_size))


def work(item):
    path, mtime, size = item
    name = os.path.basename(path)
    txt = os.path.join(OUT, name + '.txt')
    if not os.path.exists(txt):
        subprocess.run([B2T, os.path.abspath(path), os.path.abspath(txt)], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    if not os.path.exists(txt): return dict(file=name, mtime=mtime, size=size, classes={}, names=[], ok=False)
    t = open(txt, encoding='utf8', errors='replace').read()
    classes = collections.Counter(re.findall(r'^ID: -?\d+ \(ClassID: \d+\) (\w+)', t, re.M))
    names = []
    for m in re.finditer(r'^ID: (-?\d+) \(ClassID: \d+\) (\w+)[^\n]*\n(?:\t[^\n]*\n|\n){0,40}?\tm_Name "([^"]*)"', t, re.M):
        if m[3]: names.append((m[2], m[3]))
    ext = re.findall(r'GUID: (\w{32})', t[:20000])
    return dict(file=name, mtime=time.strftime('%m-%d %H:%M', time.localtime(mtime)), size=size, classes=dict(classes), names=names[:12], ext=len(ext), ok=True)


with ThreadPoolExecutor(10) as ex:
    idx = list(ex.map(work, files))
json.dump(idx, open('_Blender/recover/art_index.json', 'w', encoding='utf8'), indent=0, ensure_ascii=False)
kinds = collections.Counter()
for e in idx:
    c = e['classes']
    k = 'Material' if 'Material' in c else 'Prefab' if ('GameObject' in c and ('Prefab' in c or 'PrefabImporter' in c)) else 'Model' if 'Mesh' in c or 'ModelImporter' in c else 'Texture' if 'Texture2D' in c else 'Anim' if 'AnimationClip' in c else 'Script' if 'MonoScript' in c else ','.join(sorted(c))[:40]
    e['kind'] = k; kinds[k] += 1
json.dump(idx, open('_Blender/recover/art_index.json', 'w', encoding='utf8'), indent=0, ensure_ascii=False)
print('artifacts indexed', len(idx), dict(kinds.most_common(14)))
for e in sorted(idx, key=lambda e: e['mtime']):
    if e['kind'] in ('Material', 'Prefab') or 'SceneAsset' in e['classes'] or 'LightingDataAsset' in e['classes']:
        print(e['mtime'], e['kind'], e['size'], e['file'][:12], [n for _, n in e['names'][:3]])
