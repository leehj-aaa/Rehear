"""Recovery 2026-11-22: search Claude transcripts for tool calls / results that mention a pattern.
python find_in_transcripts.py <regex> [context chars] [max hits] [second regex that must also appear in the record]"""
import json, re, sys, glob, os, io

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf8', errors='replace')
pat = re.compile(sys.argv[1])
ctx = int(sys.argv[2]) if len(sys.argv) > 2 else 300
maxhits = int(sys.argv[3]) if len(sys.argv) > 3 else 20
also = re.compile(sys.argv[4]) if len(sys.argv) > 4 else None
hits = 0
for path in sorted(glob.glob(os.path.expanduser('~/.claude/projects/D--Github-ReHear/*.jsonl')), key=os.path.getmtime):
    with open(path, encoding='utf8', errors='replace') as f:
        for line in f:
            if not pat.search(line) or (also and not also.search(line)):
                continue
            try:
                o = json.loads(line)
            except Exception:
                continue
            ts = o.get('timestamp', '')
            texts = []
            msg = o.get('message', {})
            content = msg.get('content') if isinstance(msg, dict) else None
            if isinstance(content, str):
                texts.append(('text', content))
            elif isinstance(content, list):
                for c in content:
                    if not isinstance(c, dict): continue
                    if c.get('type') == 'tool_use': texts.append(('CALL ' + c.get('name', ''), json.dumps(c.get('input'), ensure_ascii=False)))
                    elif c.get('type') == 'tool_result':
                        r = c.get('content')
                        if isinstance(r, list): r = ' '.join(x.get('text', '') for x in r if isinstance(x, dict))
                        texts.append(('RESULT', str(r)))
                    elif c.get('type') == 'text': texts.append(('text', c.get('text', '')))
            for kind, t in texts:
                for m in pat.finditer(t):
                    if also and not also.search(t): break
                    a, b = max(0, m.start() - ctx), min(len(t), m.end() + ctx)
                    print(f'--- {os.path.basename(path)[:8]} {ts} {kind}')
                    print(t[a:b])
                    hits += 1
                    if hits >= maxhits: sys.exit()
                    break
