"""Recovery 2026-11-22: list each clip FBX's animation take name and what its .meta expects.
Unity builds a clip from the take named in the meta's clipAnimations; a re-export that names the take after the
Blender scene ("All 18") instead of "Scene" leaves that clip without motion.   python take_names.py"""
import glob, re, os, collections, io, sys, mmap

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf8', errors='replace')
os.chdir(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))))
pat = re.compile(rb'([\x20-\x7e]{1,60})\x00\x01AnimStack')
c = collections.Counter(); odd = []
for f in sorted(glob.glob('Assets/06_Animation/Clips/**/*.fbx', recursive=True)):
    with open(f, 'rb') as fh:
        mm = mmap.mmap(fh.fileno(), 0, access=mmap.ACCESS_READ)
        i = mm.find(b'\x00\x01AnimStack'); takes = set()
        while i != -1:
            j = i
            while j > 0 and 0x20 <= mm[j - 1] <= 0x7e and i - j < 60: j -= 1
            takes.add(mm[j:i].decode('latin1')); i = mm.find(b'\x00\x01AnimStack', i + 1)
        mm.close()
    takes = sorted(takes)
    meta = open(f + '.meta', encoding='utf8', errors='replace').read() if os.path.exists(f + '.meta') else ''
    want = [w.strip() for w in re.findall(r'takeName: (.+)', meta)]
    c[tuple(takes)] += 1
    if (want and want[0] not in takes) or takes != ['Scene']:
        odd.append((f.replace(os.sep, '/').replace('Assets/06_Animation/Clips/', ''), takes, want))
print(c.most_common(10))
print('clips whose take is not "Scene":', len(odd))
for o in odd: print('  ', 'MISMATCH' if (o[2] and o[2][0] not in o[1]) else 'default  ', o[0], '| take', o[1], '| meta expects', o[2] or 'the file\'s own take')
