"""Recovery 2026-11-22: find earlier auto-refresh reports ("OK <id> <gender>: <path>; seconds=...") quoted in the
Codex and Claude session logs, to learn each catalog clip's length before today's reimport.
python clip_seconds_history.py -> _Blender/recover/clip_seconds_before.json"""
import json, re, glob, os, io, sys

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf8', errors='replace')
row = re.compile(r'OK ([A-Z]{2,3}_\d+\.\w+) (Male|Female): (Assets/[^;\\"]+); seconds=([\d.]+)')
best = {}          # (id, gender) -> (timestamp, seconds, path)
files = [r'C:/Users/BORA/.codex/sessions/2026/11/15/rollout-2026-11-15T05-39-13-01a1dbc9-1e7c-74d3-b4b2-de1b8730cbcf.jsonl'] + \
        glob.glob(os.path.expanduser('~/.claude/projects/D--Github-ReHear/*.jsonl'))
for p in files:
    with open(p, 'rb') as f:
        for raw in f:
            if b'; seconds=' not in raw: continue
            m = re.search(rb'"timestamp":\s*"([^"]+)"', raw)
            ts = m.group(1).decode() if m else ''
            if not ts or ts >= '2026-11-22T01:05': continue            # before the deletion only
            for vid, g, path, sec in row.findall(raw.decode('utf8', 'replace')):
                k = (vid, g)
                if k not in best or ts > best[k][0]: best[k] = (ts, float(sec), path)
out = {f'{k[0]} {k[1]}': dict(time=v[0], seconds=v[1], path=v[2]) for k, v in sorted(best.items())}
json.dump(out, open('D:/Github/ReHear/_Blender/recover/clip_seconds_before.json', 'w', encoding='utf8'), indent=0)
print('entries with a recorded length before the deletion:', len(out))
now = {}
for line in open('D:/Github/ReHear/Temp/RehearAnimationRefresh.txt', encoding='utf8', errors='replace'):
    m = row.search(line)
    if m: now[f'{m[1]} {m[2]}'] = (float(m[4]), m[3])
diff = []
for k, v in out.items():
    if k in now and abs(now[k][0] - v['seconds']) > 0.02:
        diff.append((k, v['seconds'], now[k][0], v['time'][5:16], os.path.basename(v['path']), os.path.basename(now[k][1])))
print('lengths that differ now:', len(diff))
for d in diff: print(f'  {d[0]:44} before {d[1]:7.3f}s ({d[3]}) now {d[2]:7.3f}s  {d[4]}' + ('' if d[4] == d[5] else f' -> {d[5]}'))
