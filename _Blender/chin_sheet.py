"""Compose before/after renders: rows = characters, columns = view x (before, after). python chin_sheet.py <dir> <frame> <out.png> <view...>"""
import sys, glob, os
from PIL import Image, ImageDraw
d, frame, outp, views = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4:]
chars = sorted({os.path.basename(p).split("__")[1] for p in glob.glob(os.path.join(d, f"after__*__f{frame}.png"))})
S = 300; img = Image.new("RGB", (S * 2 * len(views), S * len(chars) + 20), "black"); dr = ImageDraw.Draw(img)
for ci, c in enumerate(chars):
    for vi, v in enumerate(views):
        for k, tag in enumerate(("before", "after")):
            p = os.path.join(d, f"{tag}__{c}__{v}__f{frame}.png")
            if os.path.exists(p):
                img.paste(Image.open(p).resize((S, S)), ((vi * 2 + k) * S, 20 + ci * S))
            if ci == 0: dr.text(((vi * 2 + k) * S + 5, 4), f"{v} {tag}", fill="white")
    dr.text((5, 24 + ci * S), c, fill="yellow")
img.save(outp); print(outp)
