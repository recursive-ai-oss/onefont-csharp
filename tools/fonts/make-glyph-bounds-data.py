#!/usr/bin/env python3
"""Records the exact ink bounds of every glyph of some committed test fonts, to compare FontFace.GetGlyphBounds with.

Usage: make-glyph-bounds-data.py <repo>/tests/testdata

The bounds come from fontTools' BoundsPen (the extents of the curves, not of their control points), run as a black box over
the font bytes; nothing here reads this library. Requires fontTools. The output, tests/testdata/glyphs/bounds.json, is
committed and records the fontTools version; this script documents how it was made.
"""
import json
import os
import sys

import fontTools
from fontTools.pens.boundsPen import BoundsPen
from fontTools.ttLib import TTFont

testdata = sys.argv[1]
FONTS = [
    "fonts/NotoSans-Subset-Regular.ttf",
    "fonts/NotoSans-Subset-Bold-kern.ttf",
    "fonts/NotoSansCJK-Subset.otf",
    "fonts/NotoSansArabic-Subset-Regular.ttf",
    "fonts/NotoSansDevanagari-Subset-Regular.ttf",
    "fonts/variable/NotoSans-Variable-Subset.ttf",
    "fonts/variable/NotoSansCJK-Variable-Subset.otf",
]
out = {"tool": "fontTools " + fontTools.version + " BoundsPen", "fonts": {}}
for rel in FONTS:
    font = TTFont(os.path.join(testdata, rel))
    glyphs = font.getGlyphSet()
    rows = []
    for gid, name in enumerate(font.getGlyphOrder()):
        pen = BoundsPen(glyphs)
        glyphs[name].draw(pen)
        rows.append(None if pen.bounds is None else [round(v, 3) for v in pen.bounds])
    out["fonts"][rel] = rows
os.makedirs(os.path.join(testdata, "glyphs"), exist_ok=True)
with open(os.path.join(testdata, "glyphs", "bounds.json"), "w") as f:
    json.dump(out, f, separators=(",", ":"))
    f.write("\n")
