"""Recovery 2026-11-22: compare the script list of last night's successful compile (01:46, after Claude's edits)
with the scripts on disk now."""
import re, os

os.chdir(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))))
BS = chr(92)
known = set()
for name in ('Assembly-CSharp.rsp', 'Assembly-CSharp-Editor.rsp'):
    t = open('_Blender/recover/morning_dll/' + name, encoding='utf8', errors='replace').read()
    srcs = [s.strip().strip('"').replace(BS, '/') for s in re.findall(r'^"?((?:Assets|Packages)[^\r\n"]*\.cs)"?\s*$', t, re.M)]
    miss = [s for s in srcs if not os.path.exists(s)]
    known |= set(srcs)
    print(name, 'sources', len(srcs), '| missing on disk now', len(miss))
    for m in miss: print('   MISSING', m)
extra = []
for base in ('Assets/02_Scripts', 'Assets/Editor'):
    for d, _, fs in os.walk(base):
        for f in fs:
            p = (d + '/' + f).replace(os.sep, '/')
            if f.endswith('.cs') and p not in known: extra.append(p)
print('on disk but not in last night compile:', len(extra))
for e in extra[:40]: print('   NEW', e)
