#!/usr/bin/env python3
"""Records HarfBuzz's vertical (top to bottom) shaping of the test fonts in tests/testdata/vertical/expected.json.

Usage: make-vertical-data.py <repo-root>
Requires uharfbuzz (HarfBuzz as a black box: nothing of its source is read; only its output is recorded).
Each case is a text, a font (and variation instance), the feature settings given to both engines and HarfBuzz's glyphs for direction
ttb: glyph id, cluster, x advance, y advance, x offset, y offset. The tests shape the same case with ShapingOptions.Vertical and compare.
vrt2 and vkrn are off by default in both engines; most cases set them explicitly, the cases noted as defaults set nothing.
"""
import json
import os
import sys

import uharfbuzz as hb

root = sys.argv[1]
FONTS = {
    "cjk": "tests/testdata/fonts/NotoSansCJK-Subset.otf",
    "cjkvar": "tests/testdata/fonts/variable/NotoSansCJK-Variable-Subset.otf",
    "vert": "tests/testdata/synthetic/Vertical.ttf",
    "vertnone": "tests/testdata/synthetic/Vertical-None.ttf",
    "vertvar": "tests/testdata/synthetic/VerticalVar.ttf",
    "vertvarvorg": "tests/testdata/synthetic/VerticalVar-Vorg.ttf",
}

JA = "\u65e5\u672c\u8a9e"
CASES = []


def case(font, text, features, variations=None, script="Hani", language="ja", note="", ignore="", plain=False):
    # Cases give vrt2 and vkrn explicitly unless they are the defaults cases; both engines leave them off by default.
    if not plain:
        features = {"vrt2": True, **features}
    CASES.append(dict(font=font, text=text, features=features, variations=variations or {}, script=script, language=language, note=note, ignore=ignore))


case("cjk", JA, {}, note="defaults", plain=True)
case("vert", "\u4e00\u4e8c\u65e5", {}, note="defaults", plain=True)
case("vert", "A\u3002\u4e8c", {}, note="defaults", plain=True)
for vkrn in (True, False):
    case("cjk", JA, {"vkrn": vkrn})
    case("cjk", "\u3048\u3064\u3084\u3048\u3064", {"vkrn": vkrn})
case("cjk", "\u3001\u3002\u300c\u300d\u30fc\u2026\u3042", {"vkrn": True}, note="punctuation with vert forms")
case("cjk", "\u3041\u3043\u3045\u3063\u3083", {"vkrn": True}, note="small kana")
case("cjk", "\u65e5A\u672cB", {"vkrn": True}, note="Latin in a CJK font")
case("cjk", "AV\u65e5", {"vkrn": True, "kern": True}, note="horizontal kerning never applies down a column")
case("cjk", JA, {"vkrn": False, "vert": False, "vrt2": False}, note="vertical forms off")
case("cjk", "\u3001\u3002\u300c\u300d", {"vkrn": False, "vert": False, "vrt2": False}, note="vertical forms off")
case("cjk", "\u3048\u3064\u65e5\u672c", {"vkrn": True, "vpal": True}, note="proportional vertical alternates")
case("cjk", "\u3048\u3064\u65e5\u672c", {"vkrn": True, "vhal": True}, note="vertical halfwidth alternates")
case("cjk", "AV", {"vkrn": True}, script="Latn", language="en")

for w in (100, 400, 900):
    case("cjkvar", JA + "\u3042\u3002A", {"vkrn": True}, {"wght": w})

VT = "\u4e00\u4e8c\u65e5"
for vkrn in (True, False):
    case("vert", VT, {"vkrn": vkrn})
    case("vert", "A V", {"vkrn": vkrn})
case("vert", "\u3002\u4e8c\u4e00", {"vkrn": True})
case("vert", VT, {"vkrn": True, "kern": True})
case("vert", VT, {"vkrn": True, "vpal": True})
case("vert", "A\u3002\u4e8c", {"vkrn": False, "vert": False}, note="vert off; vrt2 on")
case("vert", "A\u3002\u4e8c", {"vkrn": False, "vert": False, "vrt2": False})
case("vert", "A\u3002\u4e8c", {"vkrn": False, "vrt2": False}, note="vrt2 off; vert on")
# No vhea or vmtx: HarfBuzz centers the glyph's ink in the cell, this library puts the origin at the ascent; y is not compared.
case("vertnone", VT + "A V", {"vkrn": True}, ignore="y")
for w in (100, 400, 900):
    # VVAR top side bearing deltas are applied here (OpenType VVAR) and not by HarfBuzz: the y offsets of wght 900 are not compared.
    case("vertvar", "A" + VT + "\u3002 ", {"vkrn": True}, {"wght": w}, ignore="y" if w == 900 else "")
    case("vertvarvorg", "A" + VT + "\u3002 ", {"vkrn": True}, {"wght": w})

out = []
for c in CASES:
    fo = hb.Font(hb.Face(hb.Blob.from_file_path(os.path.join(root, FONTS[c["font"]]))))
    if c["variations"]:
        fo.set_variations(c["variations"])
    buf = hb.Buffer()
    buf.add_str(c["text"])
    buf.direction = "ttb"
    buf.script = c["script"]
    buf.language = c["language"]
    hb.shape(fo, buf, c["features"])
    c["glyphs"] = [[i.codepoint, i.cluster, p.x_advance, p.y_advance, p.x_offset, p.y_offset] for i, p in zip(buf.glyph_infos, buf.glyph_positions)]
    out.append(c)

here = os.path.join(root, "tests", "testdata", "vertical", "expected.json")
with open(here, "w", encoding="utf-8", newline="\n") as f:
    f.write('{\n  "engine": "HarfBuzz %s via uharfbuzz %s, direction ttb",\n  "fonts": %s,\n  "cases": [\n' % (hb.version_string(), hb.__version__, json.dumps(FONTS)))
    f.write(",\n".join("    " + json.dumps(c, ensure_ascii=True) for c in out))
    f.write("\n  ]\n}\n")
print(len(out), "cases", file=sys.stderr)
