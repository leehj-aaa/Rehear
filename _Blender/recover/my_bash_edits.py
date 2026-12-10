"""Recovery 2026-11-22: list the Bash commands of last night's session that wrote to a given file.
python my_bash_edits.py <file name fragment> [since ISO] [until ISO]  -> prints each command in full"""
import json, os, sys, io

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf8', errors='replace')
frag = sys.argv[1]
since = sys.argv[2] if len(sys.argv) > 2 else '2026-11-21T12'
until = sys.argv[3] if len(sys.argv) > 3 else '2026-11-22T01'
p = os.path.expanduser('~/.claude/projects/D--Github-ReHear/5ca2474f-9d80-4909-a9e1-09f99909b9ff.jsonl')
seen = set()
with open(p, encoding='utf8', errors='replace') as f:
    for line in f:
        if frag not in line or '"tool_use"' not in line: continue
        try: o = json.loads(line)
        except Exception: continue
        ts = o.get('timestamp', '')
        if not (since <= ts < until): continue
        for c in (o.get('message', {}).get('content') or []):
            if not isinstance(c, dict) or c.get('type') != 'tool_use': continue
            inp = c.get('input') or {}
            cmd = inp.get('command') or ''
            if c.get('name') in ('Edit', 'Write') and frag in str(inp.get('file_path', '')):
                key = json.dumps(inp, sort_keys=True)
                if key in seen: continue
                seen.add(key)
                print(f'=== {ts} {c["name"]}'); print(json.dumps(inp, ensure_ascii=False, indent=1)[:6000])
            elif frag in cmd and any(k in cmd for k in ('.write(', 'sed -i', "open(p, 'w", 'open(p,"w', 'newline=', '> ' + frag)):
                if cmd in seen: continue
                seen.add(cmd)
                print(f'=== {ts} Bash'); print(cmd)
