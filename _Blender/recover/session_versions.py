"""Recovery 2026-11-22: which version strings did the most recent study sessions record?
Looks at the newest session folders under 사용자 로그 (newest first)."""
import os, re, io, sys, time

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf8', errors='replace')
root = 'D:/Github/ReHear/사용자 로그'
dirs = [os.path.join(root, d) for d in os.listdir(root) if re.fullmatch(r'[0-9a-f]{32}', d)]
dirs.sort(key=os.path.getmtime, reverse=True)
pat = re.compile(rb'"(mapping_rule_version|animation_set_version|reaction_policy_version|framework_version|condition)"\s*:\s*"([^"]*)"')
for d in dirs[:int(sys.argv[1]) if len(sys.argv) > 1 else 8]:
    found = {}
    for f in sorted(os.listdir(d)):
        p = os.path.join(d, f)
        if not os.path.isfile(p) or os.path.getsize(p) > 30_000_000: continue
        with open(p, 'rb') as fh: b = fh.read(400_000)
        for k, v in pat.findall(b): found.setdefault(k.decode(), set()).add(v.decode('utf8', 'replace'))
    print(time.strftime('%m-%d %H:%M', time.localtime(os.path.getmtime(d))), os.path.basename(d)[:8], {k: sorted(v) for k, v in found.items()})
