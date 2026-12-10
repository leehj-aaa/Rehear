"""Recovery 2026-11-22: pull the most recent full `git status --short` listing out of the Claude transcripts
(taken before the deletion) and save the list of tracked-but-modified and untracked paths.
python last_git_status.py  ->  _Blender/recover/git_status_before.json"""
import json, re, glob, os, io, sys

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf8', errors='replace')
best = []
line_re = re.compile(r'^( M|M |MM|\?\?| D|D |A |AM|R ) (.+)$')
for path in glob.glob(os.path.expanduser('~/.claude/projects/D--Github-ReHear/*.jsonl')):
    with open(path, encoding='utf8', errors='replace') as f:
        for line in f:
            if ' M Assets/' not in line: continue
            try: o = json.loads(line)
            except Exception: continue
            ts = o.get('timestamp', '')
            if not ts or ts >= '2026-11-22T01:00': continue          # only before the deletion (10:05 KST)
            content = o.get('message', {}).get('content') if isinstance(o.get('message'), dict) else None
            if not isinstance(content, list): continue
            for c in content:
                if not isinstance(c, dict) or c.get('type') != 'tool_result': continue
                r = c.get('content')
                if isinstance(r, list): r = '\n'.join(x.get('text', '') for x in r if isinstance(x, dict))
                rows = [m.groups() for m in (line_re.match(l) for l in str(r).split('\n')) if m]
                if len(rows) >= 30: best.append((ts, len(rows), rows))
best.sort()
for ts, n, _ in best[-12:]: print(ts, n)
# union of the listings from the last two days, newest state wins
state = {}
for ts, n, rows in best:
    if ts < '2026-11-20': continue
    for st, p in rows: state[p.strip().strip('"')] = (st, ts)
json.dump(state, open('D:/Github/ReHear/_Blender/recover/git_status_before.json', 'w'), indent=0, ensure_ascii=False)
mod = [p for p, (st, _) in state.items() if 'M' in st]
new = [p for p, (st, _) in state.items() if st == '??']
print('modified tracked', len(mod), '| untracked', len(new))
import collections
print(collections.Counter('/'.join(p.split('/')[:2]) for p in mod).most_common(25))
