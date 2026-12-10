"""Recovery 2026-11-22: build replacement source files, from decompiled reference assemblies, for exactly the
classes that differ from the reference build.

  python restore_scripts.py <asm name> <diff json> <decompiled dir> <default new-file dir>

Reads the assembly's source list from Library/Bee/artifacts/*/<asm>.rsp, finds every source file that declares a
differing top-level type, and writes its replacement to _Blender/recover/stage_src/<same path>: the decompiled text
of all top-level types that file declared. Types that have no file on disk get a new file in <default dir>.
Writes _Blender/recover/stage_<asm>.json (replaced / added files, warnings). Nothing under Assets is touched."""
import glob, json, os, re, sys

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
os.chdir(ROOT)
BS = chr(92)
asm, diff_json, decomp, newdir = sys.argv[1:5]
STAGE = '_Blender/recover/stage_src'
rsp = glob.glob(f'Library/Bee/artifacts/*/{asm}.rsp')[0]
sources = [s.strip().strip('"').replace(BS, '/') for s in open(rsp, encoding='utf8', errors='replace').read().splitlines()
           if s.strip().strip('"').lower().endswith('.cs') and s.strip().strip('"').replace(BS, '/').startswith('Assets/')]
d = json.load(open(diff_json, encoding='utf-8-sig'))
top = lambda n: n.split('+')[0]
SKIP = ('<PrivateImplementationDetails>', 'UnitySourceGeneratedAssemblyMonoScriptTypes_v1', '<Module>')
differing = sorted({top(n) for n in list(d['diff'].keys()) + list(d['lost'])} - set(SKIP))

# decompiled index: full type name -> file
dec = {}
for p in glob.glob(decomp + '/**/*.cs', recursive=True):
    p = p.replace(os.sep, '/')
    if '/Properties/' in p: continue
    t = open(p, encoding='utf-8-sig').read()
    ns = re.search(r'^namespace ([\w.]+)', t, re.M)
    dec[(ns[1] + '.' if ns else '') + os.path.basename(p)[:-3]] = p


def strip_code(t):
    """Remove comments, strings and char literals so braces can be counted."""
    out = []; i = 0; n = len(t)
    while i < n:
        c = t[i]; nxt = t[i + 1] if i + 1 < n else ''
        if c == '/' and nxt == '/':
            j = t.find('\n', i); j = n if j < 0 else j; i = j; continue
        if c == '/' and nxt == '*':
            j = t.find('*/', i + 2); j = n - 2 if j < 0 else j; out.append('\n' * t.count('\n', i, j)); i = j + 2; continue
        if c == '@' and nxt == '"' or (c == '$' and nxt == '@' and i + 2 < n and t[i + 2] == '"') or (c == '@' and nxt == '$' and i + 2 < n and t[i + 2] == '"'):
            j = t.index('"', i) + 1
            while j < n:
                if t[j] == '"':
                    if j + 1 < n and t[j + 1] == '"': j += 2; continue
                    break
                j += 1
            out.append('""' + '\n' * t.count('\n', i, j)); i = j + 1; continue
        if c == '"':
            j = i + 1
            while j < n and t[j] != '"':
                j += 2 if t[j] == BS else 1
            out.append('""'); i = j + 1; continue
        if c == "'":
            j = i + 1
            while j < n and t[j] != "'":
                j += 2 if t[j] == BS else 1
            out.append("''"); i = j + 1; continue
        out.append(c); i += 1
    return ''.join(out)


decl = re.compile(r'\b(class|struct|enum|interface|record)\s+(\w+)')
dele = re.compile(r'\bdelegate\s+[\w<>\[\],.\s]+?\s+(\w+)\s*\(')


def top_types(path):
    """Full names of the top-level types a source file declares."""
    t = strip_code(open(path, encoding='utf-8-sig', errors='replace').read())
    res = []; depth = 0; ns_stack = []; pos = 0
    for m in re.finditer(r'[{}]|\bnamespace\s+([\w.]+)\s*(;)?|\b(?:class|struct|enum|interface|record)\s+\w+|\bdelegate\s+[\w<>\[\],.\s]+?\s+\w+\s*\(', t):
        s = m.group(0)
        if s == '{': depth += 1
        elif s == '}':
            depth -= 1
            while ns_stack and ns_stack[-1][1] > depth: ns_stack.pop()
        elif s.startswith('namespace'):
            if m.group(2): ns_stack.append((m.group(1), -1))            # file-scoped namespace
            else: ns_stack.append((m.group(1), depth + 1))
        else:
            if depth == sum(1 for _, dd in ns_stack if dd > 0):
                name = (decl.search(s) or dele.search(s))
                name = name.group(2) if name.re is decl else name.group(1)
                ns = '.'.join(n for n, _ in ns_stack)
                res.append((ns + '.' if ns else '') + name)
    return res


def merge(files):
    usings = []; bodies = []
    for f in files:
        t = open(f, encoding='utf-8-sig').read().replace('\r\n', '\n')
        lines = t.split('\n'); k = 0
        while k < len(lines) and (lines[k].startswith('using ') or not lines[k].strip()):
            if lines[k].startswith('using ') and lines[k] not in usings: usings.append(lines[k])
            k += 1
        bodies.append('\n'.join(lines[k:]).strip('\n'))
    return '\n'.join(sorted(usings)) + '\n\n' + '\n\n'.join(bodies) + '\n'


declared = {}                      # type -> [files]
per_file = {}
for s in sources:
    if not os.path.exists(s): continue
    tt = top_types(s); per_file[s] = tt
    for x in tt: declared.setdefault(x, []).append(s)

report = dict(asm=asm, differing=differing, replaced={}, added={}, removed=[], warnings=[])
todo_files = sorted({f for t in differing for f in declared.get(t, [])})
covered = set()
for f in todo_files:
    types = list(dict.fromkeys(per_file[f]))
    have = [t for t in types if t in dec and t not in covered]
    for t in types:
        if t not in dec: report['warnings'].append(f'{f}: declares {t}, which the reference build does not have (dropped)')
    if not have:
        report['removed'].append(f); continue          # e.g. a second partial file: its type is already written elsewhere
    covered |= set(have)
    out = STAGE + '/' + f
    os.makedirs(os.path.dirname(out), exist_ok=True)
    open(out, 'w', encoding='utf8', newline='\n').write(merge([dec[t] for t in have]))
    report['replaced'][f] = have
for t in differing:
    if t in covered: continue
    if t not in dec:
        report['warnings'].append(f'{t}: differs but is not in the reference build (exists only on disk now)'); continue
    f = newdir.rstrip('/') + '/' + '/'.join(dec[t].split('/')[3:]) if False else newdir.rstrip('/') + '/' + t.split('.')[-1] + '.cs'
    out = STAGE + '/' + f
    os.makedirs(os.path.dirname(out), exist_ok=True)
    open(out, 'w', encoding='utf8', newline='\n').write(merge([dec[t]]))
    report['added'][f] = [t]; covered.add(t)
json.dump(report, open(f'_Blender/recover/stage_{asm}.json', 'w'), indent=1)
print(asm, '| sources', len(sources), '| differing top-level types', len(differing))
print('replace', len(report['replaced']), '| add', len(report['added']), '| drop', len(report['removed']))
for f, tt in report['replaced'].items(): print('  REPLACE', f, '<-', ', '.join(x.split('.')[-1] for x in tt)[:150])
for f, tt in report['added'].items(): print('  ADD    ', f, '<-', tt)
for f in report['removed']: print('  DROP   ', f)
for w in report['warnings']: print('  WARN   ', w)
