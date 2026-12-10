"""Contact sheet of ev_check stills: one row per character.  python ev_sheet.py <folder> [views...]"""
import sys, os, glob
from PIL import Image

folder = sys.argv[1]
views = sys.argv[2:] or ["front", "q34", "q34b", "face", "side"]
rows = sorted({os.path.basename(p).rsplit("_", 1)[0] for p in glob.glob(os.path.join(folder, "root_*.png"))})
sz = (260, 280)
sheet = Image.new("RGB", (sz[0] * len(views), sz[1] * len(rows)), "white")
for r, name in enumerate(rows):
    for c, v in enumerate(views):
        p = os.path.join(folder, f"{name}_{v}.png")
        if os.path.exists(p):
            sheet.paste(Image.open(p).convert("RGB").resize(sz), (c * sz[0], r * sz[1]))
out = os.path.join(folder, "sheet.png"); sheet.save(out); print(out, rows)
