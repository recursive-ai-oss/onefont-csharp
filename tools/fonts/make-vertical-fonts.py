#!/usr/bin/env python3
"""Builds the vertical-text test fonts in tests/testdata/synthetic.

Usage: make-vertical-fonts.py <outdir>
Requires fontTools. The output is committed; this script documents how it was made. The fonts are original designs (a few
rectangles), dedicated to the public domain under CC0 1.0 (tests/testdata/synthetic/CC0.txt).

Vertical.ttf     TrueType outlines with vhea and vmtx but no VORG (so the vertical origin is the top side bearing plus the glyph's top),
                 horizontal kern, GSUB vert (A and the ideographic full stop), GSUB vrt2 (U+4E8C only), GPOS vkrn and vpal.
Vertical-None.ttf  The same font without vhea and vmtx: no vertical metrics at all.
VerticalVar.ttf  Vertical.ttf with a wght axis (100-400-900) and a VVAR whose deltas (at wght 900) are +100 to every advance height,
                 +30 to the top side bearing of the ideographs and -20 to A, and no VORG.
VerticalVar-Vorg.ttf  The same with a VORG table (default origin 850, an entry of 780 for the ideographic full stop) and a VVAR
                 vertical origin map: +25 at wght 900 for the ideographs.
"""
import os
import sys

from fontTools.feaLib.builder import addOpenTypeFeaturesFromString
from fontTools.fontBuilder import FontBuilder
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.ttLib import TTFont

out = sys.argv[1]

UPEM = 1000
ASC, DESC = 800, -200


def rect(x0, y0, x1, y1):
    pen = TTGlyphPen(None)
    pen.moveTo((x0, y0))
    pen.lineTo((x0, y1))
    pen.lineTo((x1, y1))
    pen.lineTo((x1, y0))
    pen.closePath()
    return pen.glyph()


def empty():
    return TTGlyphPen(None).glyph()


# name: (unicode, horizontal advance, outline box or None, advance height, top side bearing)
# The top side bearing is chosen so that tsb + yMax differs from the ascent for most glyphs.
GLYPHS = {
    ".notdef": (None, 500, (50, 0, 450, 700), 1000, 100),
    "space": (0x20, 300, None, 1000, 0),
    "A": (0x41, 600, (50, 0, 550, 700), 900, 40),
    "A.vert": (None, 600, (50, 0, 550, 700), 900, 40),
    "V": (0x56, 640, (30, 0, 610, 700), 900, 40),
    "uni4E00": (0x4E00, 1000, (60, 300, 940, 380), 1000, 420),
    "uni4E8C": (0x4E8C, 1000, (100, -50, 900, 760), 1000, 30),
    "uni4E8C.vrt2": (None, 1000, (100, -50, 900, 760), 1000, 30),
    "uni3002": (0x3002, 1000, (80, 0, 280, 200), 1000, 560),
    "uni3002.vert": (None, 1000, (550, 450, 750, 650), 1000, 150),
    "uni65E5": (0x65E5, 1000, (80, -80, 920, 820), 1000, 20),
}

order = list(GLYPHS)
fb = FontBuilder(UPEM, isTTF=True)
fb.setupGlyphOrder(order)
fb.setupCharacterMap({v[0]: n for n, v in GLYPHS.items() if v[0] is not None})
fb.setupGlyf({n: (rect(*v[2]) if v[2] else empty()) for n, v in GLYPHS.items()})
fb.setupHorizontalMetrics({n: (v[1], v[2][0] if v[2] else 0) for n, v in GLYPHS.items()})
fb.setupHorizontalHeader(ascent=ASC, descent=DESC)
fb.setupVerticalMetrics({n: (v[3], v[4]) for n, v in GLYPHS.items()})
fb.setupVerticalHeader(ascent=500, descent=-500)
fb.setupNameTable({"familyName": "OneFont Vertical Test", "styleName": "Regular"})
fb.setupOS2(sTypoAscender=ASC, sTypoDescender=DESC, usWinAscent=ASC, usWinDescent=-DESC, sTypoLineGap=0)
fb.setupPost()

fea = """
languagesystem DFLT dflt;
languagesystem hani dflt;
languagesystem latn dflt;
feature vert { sub A by A.vert; sub uni3002 by uni3002.vert; } vert;
feature vrt2 { sub uni4E8C by uni4E8C.vrt2; sub uni3002 by uni3002.vert; } vrt2;
feature kern { pos A V -80; pos uni4E00 uni4E8C -60; } kern;
feature vkrn { pos uni4E00 uni4E8C <0 0 0 -120>; pos uni4E8C uni65E5 <0 0 0 70>; } vkrn;
feature vpal { pos uni65E5 <0 30 0 -40>; } vpal;
"""
addOpenTypeFeaturesFromString(fb.font, fea)
fb.save(os.path.join(out, "Vertical.ttf"))

none = TTFont(os.path.join(out, "Vertical.ttf"))
del none["vhea"]
del none["vmtx"]
none.save(os.path.join(out, "Vertical-None.ttf"))


# ---- the variable fonts: VVAR deltas, written with fontTools' variation builders
from fontTools.ttLib import newTable
from fontTools.ttLib.tables import otTables as ot
from fontTools.varLib import builder

IDEO = {n for n in order if n.startswith("uni")}


def make_variable(with_vorg):
    f = TTFont(os.path.join(out, "Vertical.ttf"))
    fvb = FontBuilder(font=f)
    fvb.setupFvar([("wght", 100, 400, 900, "Weight")], [])
    n = len(order)
    # One variation region: wght from the default (400) to 900, full effect at 900. Items: advance height by glyph id, then top
    # side bearing, then vertical origin.
    region = builder.buildVarRegionList([{"wght": (0, 1.0, 1.0)}], ["wght"])
    adv = [100 for _ in order]
    tsb = [30 if g in IDEO else (-20 if g.startswith("A") else 0) for g in order]
    org = [25 if g in IDEO else 0 for g in order]
    data = builder.buildVarData([0], [[v] for v in adv + tsb + org], optimize=False)
    store = builder.buildVarStore(region, [data])
    vvar = newTable("VVAR")
    t = ot.VVAR()
    t.Version = 0x00010000
    t.VarStore = store
    t.AdvHeightMap = None  # absent: glyph id is the item index in set 0
    t.TsbMap = ot.VarIdxMap()
    t.TsbMap.mapping = {g: n + i for i, g in enumerate(order)}
    t.BsbMap = None
    t.VOrgMap = None
    if with_vorg:
        t.VOrgMap = ot.VarIdxMap()
        t.VOrgMap.mapping = {g: (2 * n) + i for i, g in enumerate(order)}
    vvar.table = t
    f["VVAR"] = vvar
    if with_vorg:
        vorg = newTable("VORG")
        vorg.majorVersion = 1
        vorg.minorVersion = 0
        vorg.defaultVertOriginY = 850
        vorg.VOriginRecords = {"uni3002": 780}
        vorg.numVertOriginYMetrics = 1
        f["VORG"] = vorg
    return f


make_variable(False).save(os.path.join(out, "VerticalVar.ttf"))
make_variable(True).save(os.path.join(out, "VerticalVar-Vorg.ttf"))
