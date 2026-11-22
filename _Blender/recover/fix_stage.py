"""Recovery 2026-11-22: mechanical fixes for decompiler output that does not compile as written.
Run after restore_scripts.py. Each fix keeps the behaviour of the compiled reference."""
import glob, os, re

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
os.chdir(ROOT)
n = 0
for p in glob.glob('_Blender/recover/stage_src/**/*.cs', recursive=True):
    t = open(p, encoding='utf8').read(); o = t
    # async try/finally is lowered to catch(object) + rethrow; C# needs an Exception type
    t = re.sub(r'catch \(object (\w+)\)', r'catch (Exception \1)', t)
    t = re.sub(r'(if \(!\((\w+) is Exception \w+\)\)\s*\{\s*)throw \2;', r'\1throw (Exception)\2;', t)
    if t != o:
        if 'using System;' not in t: t = 'using System;\n' + t
        open(p, 'w', encoding='utf8', newline='\n').write(t); n += 1; print('[FIX]', p.replace(os.sep, '/').split('stage_src/')[1])
print('files fixed', n)
