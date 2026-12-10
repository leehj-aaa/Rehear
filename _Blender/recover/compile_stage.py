"""Recovery 2026-11-22: compile an assembly offline with the staged replacement sources swapped in.
python compile_stage.py <asm name> [name=path of a referenced dll to swap] ...
Uses Unity's own response file from Library/Bee and Unity's Roslyn; writes _Blender/recover/build/<asm>.dll."""
import glob, json, os, subprocess, sys

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
os.chdir(ROOT)
BS = chr(92)
asm = sys.argv[1]
swap = dict(a.split('=', 1) for a in sys.argv[2:])
U = r"C:\Program Files\Unity\Hub\Editor\6000.3.9f1\Editor\Data"
rsp = glob.glob(f'Library/Bee/artifacts/*/{asm}.rsp')[0]
rep = json.load(open(f'_Blender/recover/stage_{asm}.json')) if os.path.exists(f'_Blender/recover/stage_{asm}.json') else dict(replaced={}, added={}, removed=[])
os.makedirs('_Blender/recover/build', exist_ok=True)
out = []
for line in open(rsp, encoding='utf8', errors='replace').read().splitlines():
    s = line.strip(); bare = s.strip('"').replace(BS, '/')
    low = s.lower()
    if low.startswith(('-refout', '/refout', '-analyzer', '/analyzer', '-out', '/out', '-additionalfile', '/additionalfile', '-ruleset', '/ruleset', '-pdb', '/pdb', '-generatedfilesout', '/generatedfilesout')):
        continue
    if bare in rep['replaced']: out.append('"' + os.path.abspath('_Blender/recover/stage_src/' + bare) + '"'); continue
    if bare in rep['removed']: continue
    done = False
    for name, path in swap.items():
        if low.startswith(('-r:', '-reference:', '/r:', '/reference:')) and bare.replace(BS, '/').lower().endswith('/' + name.lower()):
            out.append(f'-r:"{os.path.abspath(path)}"'); done = True
    if not done: out.append(line)
for f in rep['added']: out.append('"' + os.path.abspath('_Blender/recover/stage_src/' + f) + '"')
dll = os.path.abspath(f'_Blender/recover/build/{asm}.dll')
out.append(f'-out:"{dll}"'); out.append('-debug-')
tmp = os.path.abspath(f'_Blender/recover/build/{asm}.rsp')
open(tmp, 'w', encoding='utf8').write('\n'.join(out) + '\n')
r = subprocess.run([U + r"\NetCoreRuntime\dotnet.exe", U + r"\DotNetSdkRoslyn\csc.dll", '@' + tmp], capture_output=True, text=True, encoding='utf8', errors='replace')
errs = [l for l in (r.stdout + r.stderr).splitlines() if ': error ' in l or l.startswith('error ')]
print(asm, 'errors', len(errs), '| dll', os.path.exists(dll) and os.path.getsize(dll))
seen = set()
for e in errs:
    k = e.split(': error ')[-1][:160]
    if k in seen: continue
    seen.add(k); print('  ', e.replace(ROOT + BS, '')[:300])
    if len(seen) >= 40: break
