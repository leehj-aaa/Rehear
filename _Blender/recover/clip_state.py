"""Recovery 2026-11-22: compare every clip that was dumped last night (Review/TRANSITIONS/poses) with what is on disk.
python clip_state.py  ->  _Blender/recover/clip_state.json
For each reference dump: original path, whether the file exists, whether it was rewritten after the deletion,
and every same-named FBX elsewhere in the repo (candidate sources)."""
import os, json, glob, time, hashlib

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
os.chdir(ROOT)
CUT = time.mktime((2026, 11, 22, 10, 4, 0, 0, 0, -1))


def md5(p):
    h = hashlib.md5()
    with open(p, 'rb') as f:
        for b in iter(lambda: f.read(1 << 20), b''):
            h.update(b)
    return h.hexdigest()


# index every FBX outside Assets/Library by basename
index = {}
for base in ('_Blender', '.git/rehear-reviewed-catalog-check'):
    for d, dirs, fs in os.walk(base):
        for f in fs:
            if f.lower().endswith('.fbx'):
                index.setdefault(f.lower(), []).append((d + '/' + f).replace(os.sep, '/'))

out = []
for ref in sorted(glob.glob('_Blender/Review/TRANSITIONS/poses/*.json')):
    d = json.load(open(ref))
    p = d['clip'].replace(os.sep, '/').replace('\\', '/')
    rel = p.split('/ReHear/', 1)[1]
    e = dict(ref=ref.replace(os.sep, '/'), path=rel, exists=os.path.exists(rel), meta=os.path.exists(rel + '.meta'))
    if e['exists']:
        e['mtime'] = time.strftime('%m-%d %H:%M', time.localtime(os.path.getmtime(rel)))
        e['rewritten'] = os.path.getmtime(rel) >= CUT
        e['size'] = os.path.getsize(rel)
    cands = []
    for c in index.get(os.path.basename(rel).lower(), []):
        cands.append(dict(path=c, size=os.path.getsize(c),
                          mtime=time.strftime('%m-%d %H:%M', time.localtime(os.path.getmtime(c)))))
    e['candidates'] = sorted(cands, key=lambda c: c['mtime'], reverse=True)
    out.append(e)

json.dump(out, open('_Blender/recover/clip_state.json', 'w'), indent=1)
ok = [e for e in out if e['exists'] and not e['rewritten']]
rew = [e for e in out if e['exists'] and e['rewritten']]
mis = [e for e in out if not e['exists']]
print('reference clips', len(out), '| untouched', len(ok), '| rewritten after deletion', len(rew), '| missing', len(mis))
print('--- missing')
for e in mis:
    print(' ', e['path'], '| candidates:', len(e['candidates']), '|', '; '.join(c['mtime'] + ' ' + c['path'] for c in e['candidates'][:3]))
print('--- rewritten')
for e in rew:
    print(' ', e['path'], e['size'], '| cand', len(e['candidates']), '|', '; '.join(c['mtime'] + ' ' + str(c['size']) for c in e['candidates'][:4]))
