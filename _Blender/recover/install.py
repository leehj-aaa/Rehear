"""Recovery 2026-11-22: copy verified clip files into Assets and give missing ones a meta with their ORIGINAL guid.
python install.py <src fbx> <dest path under repo> [guid]   (several triples allowed, guid "-" = keep existing meta)
The meta template is a surviving ClaudeReview meta (Generic rig, no avatar, default take) - the same template every
clip made since 2026-11-16 used."""
import os, re, shutil, sys

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
os.chdir(ROOT)
TEMPLATE = open('Assets/06_Animation/Clips/ClaudeReview/CT_06_ConfusedSkeptical_EntryExit_F.fbx.meta', encoding='utf8').read()
assert re.search(r'^guid: [0-9a-f]{32}$', TEMPLATE, re.M)
a = sys.argv[1:]
for src, dest, guid in zip(a[0::3], a[1::3], a[2::3]):
    os.makedirs(os.path.dirname(dest), exist_ok=True)
    if os.path.exists(dest):
        bak = '_Blender/recover/replaced/' + dest
        os.makedirs(os.path.dirname(bak), exist_ok=True)
        if not os.path.exists(bak): shutil.copy2(dest, bak)
    shutil.copy2(src, dest)
    note = 'meta kept'
    if guid != '-' and not os.path.exists(dest + '.meta'):
        assert re.fullmatch(r'[0-9a-f]{32}', guid), guid
        with open(dest + '.meta', 'w', encoding='utf8', newline='\n') as f:
            f.write(re.sub(r'^guid: [0-9a-f]{32}$', 'guid: ' + guid, TEMPLATE, count=1, flags=re.M))
        note = 'meta written ' + guid
    print('[INSTALL]', dest, os.path.getsize(dest), note)
