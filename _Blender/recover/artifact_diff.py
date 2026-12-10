"""Recovery 2026-11-22: compare a surviving old import artifact of a prefab with the artifact Unity made today from
the file on disk.  python artifact_diff.py <old artifact text dump> <root name> [max lines]
Finds today's artifact in the new Library by root name, dumps it, and prints per-object property differences."""
import os, re, sys, subprocess, io, collections

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf8', errors='replace')
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
os.chdir(ROOT)
B2T = r"C:\Program Files\Unity\Hub\Editor\6000.3.9f1\Editor\Data\Tools\binary2text.exe"
NEW = r"C:\Users\BORA\AppData\Local\ReHearEditorRecovery\20261122-113630\Library\Artifacts"
old_txt, root = sys.argv[1], sys.argv[2]
maxlines = int(sys.argv[3]) if len(sys.argv) > 3 else 120


def parse(path):
    t = open(path, encoding='utf8', errors='replace').read()
    ext = re.findall(r'path\((\d+)\): "([^"]*)" GUID: (\w+) Type: (\d+)', t)
    extmap = {int(i): g for i, _, g, _ in ext}
    objs = {}
    for m in re.finditer(r'^ID: (-?\d+) \(ClassID: (\d+)\) (\w+)[^\n]*\n((?:\t[^\n]*\n|\n)*)', t, re.M):
        objs[m[1]] = (m[3], m[4])
    return objs, extmap


def flatten(body, extmap):
    """lines -> {path: value}; PPtr file ids are replaced by the external GUID so two dumps are comparable."""
    out = {}; stack = []; counts = collections.Counter()
    lines = body.split('\n'); i = 0
    while i < len(lines):
        ln = lines[i]; i += 1
        if not ln.strip(): continue
        depth = len(ln) - len(ln.lstrip('\t'))
        s = ln.strip()
        m = re.match(r'(\S+)\s*(.*?)\s*\(([^()]*(?:\([^()]*\))?[^()]*)\)\s*$', s)
        if not m:
            m2 = re.match(r'(data|\S+) \((\w+)\) #(\d+): (.*)$', s)
            if m2: out['/'.join(stack[:depth - 1] + [f'{m2[1]}#{m2[3]}'])] = m2[4]
            continue
        name, val = m[1], m[2]
        stack = stack[:depth - 1] + [name]
        key = '/'.join(stack)
        counts[key] += 1
        if counts[key] > 1: key += f'~{counts[key]}'; stack[-1] = key.split('/')[-1]
        if val != '': out[key] = val
    # resolve PPtrs
    res = {}
    for k, v in out.items():
        if k.endswith('/m_FileID'):
            base = k[:-9]; fid = int(v); pid = out.get(base + '/m_PathID', '0')
            res[base] = ('ext:' + extmap.get(fid, '?') if fid else 'local') + ':' + pid if pid != '0' else 'null'
        elif k.endswith('/m_PathID') and (k[:-9] + '/m_FileID') in out: continue
        else: res[k] = v
    return res


old_objs, old_ext = parse(old_txt)
# find today's artifact
want = root.encode()
size_old = None
cands = []
for d in os.scandir(NEW):
    if not d.is_dir(): continue
    for f in os.scandir(d.path):
        st = f.stat()
        if 20_000 < st.st_size < 3_000_000:
            with open(f.path, 'rb') as fh: b = fh.read()
            if want in b and b'PrefabImporter' in b: cands.append((f.path, st.st_size, st.st_mtime))

print('today candidates:', [(os.path.basename(p)[:10], s) for p, s, _ in cands])
gos_old = sum(1 for c, _ in old_objs.values() if c == 'GameObject')
best = None
for p, s, _ in cands:
    txt = os.path.join('_Blender/recover/art/new', os.path.basename(p) + '.txt')
    os.makedirs(os.path.dirname(txt), exist_ok=True)
    if not os.path.exists(txt): subprocess.run([B2T, p, os.path.abspath(txt)], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    if not os.path.exists(txt): print('  ', os.path.basename(p)[:10], 'could not be dumped'); continue
    o, e = parse(txt)
    shared = len(set(o) & set(old_objs))
    print('  ', os.path.basename(p)[:10], 'objects', len(o), 'gameobjects', sum(1 for c, _ in o.values() if c == 'GameObject'), 'ids shared with old', shared)
    if best is None or shared > best[0]: best = (shared, o, e, p)
if not best: sys.exit('no artifact of this prefab found in the new Library')
_, new_objs, new_ext, p = best
print('old objects', len(old_objs), 'gameobjects', gos_old, '| new objects', len(new_objs))
only_old = [i for i in old_objs if i not in new_objs]; only_new = [i for i in new_objs if i not in old_objs]
print('objects only in OLD (morning):', len(only_old), collections.Counter(old_objs[i][0] for i in only_old).most_common(8))
print('objects only in NEW (disk now):', len(only_new), collections.Counter(new_objs[i][0] for i in only_new).most_common(8))
n = 0; changed = collections.Counter()
for i in old_objs:
    if i not in new_objs: continue
    a = flatten(old_objs[i][1], old_ext); b = flatten(new_objs[i][1], new_ext)
    d = [(k, a.get(k), b.get(k)) for k in sorted(set(a) | set(b)) if a.get(k) != b.get(k)]
    if d:
        changed[old_objs[i][0]] += 1
        nm = a.get('m_Name', '')
        for k, x, y in d[:12]:
            if n < maxlines: print(f'  {old_objs[i][0]} {i} {nm}: {k}: morning={x} | now={y}')
            n += 1
print('objects with changed properties by class:', dict(changed), '| changed properties:', n)
