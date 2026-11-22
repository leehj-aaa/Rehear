"""Contact sheet of ev_hands_check renders: one row per armature/hand/second, columns front/out/top.
python ev_hand_sheet.py <folder> [only hands: l r]"""
import sys, os, glob
from PIL import Image

d = sys.argv[1]
fs = sorted(glob.glob(os.path.join(d, "root_*.png")))
rows = sorted({"_".join(os.path.basename(f).split("_")[:-1]) for f in fs})
sz = (300, 300)
sheet = Image.new("RGB", (sz[0] * 3, sz[1] * len(rows)), "white")
for r, row in enumerate(rows):
    for c, v in enumerate(("front", "out", "top")):
        p = os.path.join(d, f"{row}_{v}.png")
        if os.path.exists(p): sheet.paste(Image.open(p).convert("RGB").resize(sz), (c * sz[0], r * sz[1]))
out = os.path.join(d, "sheet.png"); sheet.save(out); print(out, len(rows))
