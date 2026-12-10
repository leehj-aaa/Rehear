"""Recovery 2026-11-22: rebuild a text file by replaying Codex's own patches (apply_patch format) on a known base.
python replay_patches.py <repo path> <base file> <since ISO time> [out file]
Base = a Claude file-history snapshot or the 11/14 commit. Prints which hunks applied."""
import json, os, sys, io, re

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf8', errors='replace')
os.chdir(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))))
target, base, since = sys.argv[1:4]
out = sys.argv[4] if len(sys.argv) > 4 else '_Blender/recover/replayed/' + target
text = open(base, encoding='utf-8-sig', errors='replace').read()
crlf = '\r\n' in text
lines = text.replace('\r\n', '\n').split('\n')
patches = json.load(open('.git/rehear-reviewed-catalog-check/OriginalAssetPatches.json', encoding='utf8'))


def hunks_for(patch, target):
    cur = None; hunks = []; h = None
    for ln in patch.split('\n'):
        ln = ln.rstrip('\r')
        if ln.startswith('*** Update File:') or ln.startswith('*** Add File:') or ln.startswith('*** Delete File:'):
            cur = ln.split(':', 1)[1].strip().replace('\\', '/'); h = None
            continue
        if ln.startswith('*** '): h = None; continue
        if cur is None or not cur.endswith(target): continue
        if ln.startswith('@@'):
            h = []; hunks.append(h); continue
        if h is None: h = []; hunks.append(h)
        if ln[:1] in (' ', '-', '+'): h.append((ln[0], ln[1:]))
        elif ln == '': h.append((' ', ''))
    return [h for h in hunks if any(k != ' ' for k, _ in h)]


def find(lines, old, start=0):
    n = len(old)
    for strip in (lambda s: s, lambda s: s.rstrip(), lambda s: s.strip()):
        o = [strip(x) for x in old]
        for i in range(start, len(lines) - n + 1):
            if [strip(x) for x in lines[i:i + n]] == o: return i
    return -1


ok = fail = 0
for p in patches:
    if p['time'] < since or not any(f.endswith(target) for f in p['files']): continue
    for h in hunks_for(p['patch'], target):
        old = [t for k, t in h if k in (' ', '-')]; new = [t for k, t in h if k in (' ', '+')]
        while old and old[-1] == '' and new and new[-1] == '': old.pop(); new.pop()
        i = find(lines, old) if old else len(lines)
        if i < 0:
            # already applied?
            if find(lines, new) >= 0: print(p['time'][:16], 'hunk already present'); ok += 1; continue
            fail += 1; print(p['time'][:16], 'HUNK DOES NOT APPLY:', (old[0] if old else '')[:90]); continue
        lines[i:i + len(old)] = new; ok += 1
os.makedirs(os.path.dirname(out), exist_ok=True)
open(out, 'w', encoding='utf8', newline='').write(('\r\n' if crlf else '\n').join(lines))
cur = open(target, encoding='utf-8-sig', errors='replace').read().replace('\r\n', '\n') if os.path.exists(target) else None
print(f'{target}: hunks applied {ok}, failed {fail} | result {len(lines)} lines | same as disk now: {cur == chr(10).join(lines)}')
