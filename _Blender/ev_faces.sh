#!/usr/bin/env bash
# Face close-up strips of built EV blends: [FACE_SECS="0.0 1.0 ..."] bash _Blender/ev_faces.sh <tag> <label ...>  -> Review/EV/<tag>/face_<label>.png
cd "$(dirname "$0")"; B="/c/Program Files/Blender Foundation/Blender 5.1/blender.exe"; TAG="$1"; shift
for L in "$@"; do ( mkdir -p "Review/EV/$TAG/$L"
  "$B" -b --python ev_face_strip.py -- "$(cygpath -w "$PWD/Review/EV/$L.blend")" "$(cygpath -w "$PWD/Review/EV/$TAG/$L/face.png")" ${FACE_SECS:-0.0 2.4 3.6 4.6 5.8 6.2} >/dev/null 2>&1
  python - "$TAG" "$L" <<'PYEOF'
import json,sys
from PIL import Image, ImageDraw
tag,L=sys.argv[1:3]; d=f"Review/EV/{tag}/{L}/_face_tmp"; idx=json.load(open(d+"/index.json"))
rows=max(i[0] for i in idx)+1; cols=max(i[1] for i in idx)+1
sheet=Image.new("RGB",(250*cols,275*rows)); dr=ImageDraw.Draw(sheet)
for r,c,f,sec in idx:
    sheet.paste(Image.open(f).convert("RGB").resize((250,275)),(c*250,r*275)); dr.text((c*250+4,r*275+4),f"{sec}s",fill=(255,255,0))
sheet.save(f"Review/EV/{tag}/face_{L}.png")
PYEOF
) & done; wait
