"""Tile ev_strip stills. python ev_strip_sheet.py <folder> [views...]  -> one sheet per character: rows = views, columns = time."""
import sys, os, glob
from PIL import Image, ImageDraw

d = sys.argv[1]; views = sys.argv[2:] or ["front", "left", "right"]
fs = glob.glob(os.path.join(d, "root_*.png"))
chars = sorted({os.path.basename(f).rsplit("_", 2)[0] for f in fs})
secs = sorted({os.path.basename(f).rsplit("_", 1)[1][:-4] for f in fs})
sz = (220, 250)
for ch in chars:
    sheet = Image.new("RGB", (sz[0] * len(secs), sz[1] * len(views)), "white"); dr = ImageDraw.Draw(sheet)
    for r, v in enumerate(views):
        for c, s in enumerate(secs):
            p = os.path.join(d, f"{ch}_{v}_{s}.png")
            if os.path.exists(p): sheet.paste(Image.open(p).convert("RGB").resize(sz), (c * sz[0], r * sz[1]))
            dr.text((c * sz[0] + 4, r * sz[1] + 4), f"{s}s", fill=(255, 255, 0))
    out = os.path.join(d, f"sheet_{ch}.png"); sheet.save(out); print(out)
