"""Recovery 2026-11-22: collect every path that `git status` reported as modified / untracked in the Codex session
before the deletion (2026-11-22 01:05Z), to know which tracked files had uncommitted changes.
python codex_git_status.py -> _Blender/recover/codex_status_before.json"""
import json, re, io, sys, collections

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf8', errors='replace')
p = r'C:/Users/BORA/.codex/sessions/2026/11/15/rollout-2026-11-15T05-39-13-01a1dbc9-1e7c-74d3-b4b2-de1b8730cbcf.jsonl'
row = re.compile(r'(?:^|\\n|\n)\s?( M|M |MM|\?\?|AM|A | D)\s("?)((?:Assets|Server|Packages|ProjectSettings)/[^\n\\"]+)\2')
state = {}
with open(p, 'rb') as f:
    for raw in f:
        if b' M Assets/' not in raw and b'?? Assets/' not in raw: continue
        try: o = json.loads(raw)
        except Exception: continue
        ts = o.get('timestamp', '')
        if not ('2026-11-19' <= ts < '2026-11-22T01:05'): continue
        pl = o.get('payload', {})
        if 'output' not in pl.get('type', ''): continue
        txt = json.dumps(pl, ensure_ascii=False)
        for st, _, path in row.findall(txt):
            path = path.strip()
            if path not in state or ts >= state[path][1]: state[path] = (st, ts)
json.dump(state, open('D:/Github/ReHear/_Blender/recover/codex_status_before.json', 'w', encoding='utf8'), indent=0, ensure_ascii=False)
mod = sorted(p for p, (s, _) in state.items() if 'M' in s and not p.endswith('.meta'))
new = sorted(p for p, (s, _) in state.items() if s == '??')
print('modified tracked (non-meta):', len(mod), '| untracked entries:', len(new))
c = collections.Counter('/'.join(p.split('/')[:2]) for p in mod)
for k, v in c.most_common(30): print(f'  {v:4} {k}')
print('--- modified, outside 06_Animation and 02_Scripts:')
for p in mod:
    if not p.startswith(('Assets/06_Animation', 'Assets/02_Scripts', 'Server/')): print('  ', state[p][1][5:16], p)
