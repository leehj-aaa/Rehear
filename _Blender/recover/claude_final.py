"""Recovery 2026-11-22: rebuild the exact content of every file Claude edited, as it was right after Claude's last
edit, from the session transcripts (each Edit/Write result stores the full original file).
python claude_final.py <since ISO time> -> _Blender/recover/claude_final/<repo path>, index.json"""
import json, os, sys, glob, io

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf8', errors='replace')
since = sys.argv[1] if len(sys.argv) > 1 else '2026-11-14'
ROOT = 'D:/Github/ReHear/'
OUT = ROOT + '_Blender/recover/claude_final/'
final = {}
for path in sorted(glob.glob(os.path.expanduser('~/.claude/projects/D--Github-ReHear/*.jsonl')), key=os.path.getmtime):
    with open(path, encoding='utf8', errors='replace') as f:
        for line in f:
            if '"toolUseResult"' not in line or ('originalFile' not in line and '"type":"create"' not in line and '"content"' not in line):
                continue
            try: o = json.loads(line)
            except Exception: continue
            ts = o.get('timestamp', '')
            r = o.get('toolUseResult')
            if not isinstance(r, dict) or ts < since: continue
            fp = r.get('filePath')
            if not fp: continue
            fp = fp.replace('\\', '/')
            if not fp.lower().startswith(ROOT.lower()): continue
            rel = fp[len(ROOT):]
            if rel.startswith(('_Blender/', 'Library/', 'Temp/')): continue
            if 'originalFile' in r and r.get('originalFile') is not None and 'oldString' in r:
                src = r['originalFile']; old, new = r['oldString'], r['newString']
                if r.get('replaceAll'): out = src.replace(old, new)
                else:
                    if old not in src: out = None
                    else: out = src.replace(old, new, 1)
                if out is None: print('!! edit does not apply', ts, rel); continue
            elif r.get('type') in ('create', 'update') and isinstance(r.get('content'), str):
                out = r['content']
            else:
                continue
            final[rel] = (ts, out, os.path.basename(path)[:8])
index = {}
for rel, (ts, out, sess) in sorted(final.items(), key=lambda kv: kv[1][0]):
    p = OUT + rel
    os.makedirs(os.path.dirname(p), exist_ok=True)
    open(p, 'w', encoding='utf8', newline='').write(out)
    cur = ROOT + rel
    state = 'MISSING'
    if os.path.exists(cur):
        c = open(cur, encoding='utf8', errors='replace', newline='').read()
        state = 'same' if c == out else ('same-ignoring-line-endings' if c.replace('\r\n', '\n') == out.replace('\r\n', '\n') else 'DIFFERENT')
    index[rel] = dict(last_edit=ts, session=sess, chars=len(out), disk=state)
    print(ts[:19], sess, f'{state:27}', rel)
json.dump(index, open(OUT + 'index.json', 'w'), indent=1)
