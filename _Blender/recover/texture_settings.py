"""Recovery 2026-11-22: compare the import settings stored in surviving texture artifacts (the morning state)
with the .meta files on disk now.   python texture_settings.py"""
import json, os, re, glob, io, sys, collections

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf8', errors='replace')
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
os.chdir(ROOT)
idx = json.load(open('_Blender/recover/art_index.json', encoding='utf8'))
reverted = [p for p in json.load(open('_Blender/recover/tracked_modified_state.json', encoding='utf8'))['REVERTED to 11/14 (identical to the old commit)'] if p.endswith('.png.meta')]
by_name = collections.defaultdict(list)
for p in reverted: by_name[os.path.basename(p)[:-9]].append(p)


def importer(txt):
    t = open(txt, encoding='utf8', errors='replace').read()
    m = re.search(r'^ID: -?\d+ \(ClassID: 1006\) TextureImporter\n((?:\t[^\n]*\n|\n)*)', t, re.M)
    if not m: return None, None
    body = m[1]
    top = dict(re.findall(r'^\t(m_\w+) (-?[\d.]+) \(', body, re.M))
    plats = []
    for pm in re.finditer(r'm_BuildTarget "([^"]*)"[^\n]*\n((?:\t\t\t[^\n]*\n)*)', body):
        plats.append((pm[1], dict(re.findall(r'(m_\w+) (-?[\d.]+) \(', pm[2]))))
    name = re.search(r'ClassID: 28\) Texture2D\n(?:\t[^\n]*\n|\n)*?\tm_Name "([^"]*)"', t)
    tex = re.search(r'ClassID: 28\) Texture2D\n((?:\t[^\n]*\n|\n)*)', t)
    dims = dict(re.findall(r'^\t(m_Width|m_Height|m_TextureFormat|m_MipCount) (-?\d+)', tex[1], re.M)) if tex else {}
    return dict(name=name[1] if name else None, top=top, plats=plats, dims=dims), body


def meta_settings(path):
    t = open(path, encoding='utf8', errors='replace').read()
    top = dict(re.findall(r'^  (\w+): (-?[\d.]+)\s*$', t, re.M))
    plats = []
    for pm in re.finditer(r'^  - serializedVersion: \d+\s*\n((?:    [^\n]*\n)*)', t, re.M):
        d = dict(re.findall(r'^    (\w+): ([^\n]*)$', pm[1], re.M))
        if 'buildTarget' in d: plats.append((d['buildTarget'].strip(), d))
    return top, plats


seen = 0
for e in sorted(idx, key=lambda e: str(e['mtime'])):
    if e.get('kind') != 'Texture': continue
    imp, _ = importer(os.path.join('_Blender/recover/art', e['file'] + '.txt'))
    if not imp or not imp['name']: continue
    paths = by_name.get(imp['name'], [])
    tag = 'REVERTED-META' if paths else 'other'
    if not paths: continue
    seen += 1
    for p in paths:
        top, plats = meta_settings(p)
        print(f"== {e['mtime']} {imp['name']}  -> {p}")
        print('   morning texture:', imp['dims'])
        mp = {k: v for k, v in imp['plats']}
        np_ = {k: v for k, v in plats}
        for target in sorted(set(mp) | set(np_)):
            a = mp.get(target, {}); b = np_.get(target, {})
            keys = [('m_MaxTextureSize', 'maxTextureSize'), ('m_TextureFormat', 'textureFormat'), ('m_TextureCompression', 'textureCompression'), ('m_CompressionQuality', 'compressionQuality'), ('m_Overridden', 'overridden'), ('m_ResizeAlgorithm', 'resizeAlgorithm')]
            diff = [(mk, a.get(mk), b.get(nk)) for mk, nk in keys if str(a.get(mk)) != str(b.get(nk))]
            print(f"   target {target or 'Default':12} morning {dict((k, a.get(k)) for k, _ in keys[:5])} | now {dict((nk, b.get(nk)) for _, nk in keys[:5])}" + ('   <-- DIFFERENT' if diff else ''))
        for mk, nk in (('m_EnableMipMap', 'enableMipMap'), ('m_sRGBTexture', 'sRGBTexture'), ('m_IsReadable', 'isReadable'), ('m_StreamingMipmaps', 'streamingMipmaps'), ('m_TextureType', 'textureType'), ('m_AlphaIsTransparency', 'alphaIsTransparency'), ('m_NPOTScale', 'nPOTScale')):
            if mk in imp['top'] and nk in top and str(imp['top'][mk]) != str(top[nk]): print(f'   {nk}: morning {imp["top"][mk]} | now {top[nk]}   <-- DIFFERENT')
print('texture artifacts matching a reverted meta:', seen, 'of', len(reverted), 'reverted png metas')
