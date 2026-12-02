#!/usr/bin/env python3
"""Builds the variable-font test data: tests/testdata/fonts/variable/*.ttf (subsets of OFL fonts) and
tests/testdata/variations/expected.json (the answers to compare with).

Usage: make-variation-data.py <Newsreader-opsz.ttf> <SchibstedGrotesk-wght.ttf> <repo>/tests/testdata

The two input fonts are the TrueType variable fonts of Newsreader and Schibsted Grotesk (SIL OFL 1.1, no Reserved
Font Name). NotoSans-Variable-Subset.ttf and NotoSansCJK-Variable-Subset.otf, subsets of Noto Sans and Noto Sans CJK JP,
are committed beside them (made with the pyftsubset recipe in tests/testdata/fonts/variable/SOURCE.md).

The expectations are recorded from the font bytes by two other implementations, run as black boxes: HarfBuzz
(through the uharfbuzz wheel) for advances and shaping, and the fontTools instancer for outlines, left side bearings,
metrics and normalized coordinates. Nothing here reads this library. Requires fontTools and uharfbuzz.
The output is committed; this script documents how it was made.
"""
import json
import os
import sys

import uharfbuzz as hb
from fontTools import subset
from fontTools.pens.basePen import decomposeQuadraticSegment
from fontTools.pens.recordingPen import DecomposingRecordingPen
from fontTools.ttLib import TTFont
from fontTools.varLib import instancer
from fontTools.varLib.featureVars import addFeatureVariations
from fontTools.varLib.models import normalizeValue, piecewiseLinearMap

newsreader, schibsted, testdata = sys.argv[1:4]
fonts_dir = os.path.join(testdata, "fonts", "variable")
os.makedirs(fonts_dir, exist_ok=True)

LATIN = "U+0020,U+002C-002E,U+0030-0033,U+0041,U+0045,U+0054,U+0056,U+0057,U+0059,U+0061-007A,U+00C5,U+00C9,U+00E9"


def make_subset(src, unicodes, out):
    opts = subset.Options()
    opts.layout_features = ["*"]
    opts.name_IDs = ["*"]
    opts.notdef_outline = True
    opts.glyph_names = True
    opts.hinting = False
    opts.drop_tables += ["DSIG"]
    font = TTFont(src)
    s = subset.Subsetter(opts)
    s.populate(unicodes=subset.parse_unicodes(unicodes))
    s.subset(font)
    font.save(os.path.join(fonts_dir, out))


make_subset(newsreader, LATIN + ",U+2014,U+2019", "Newsreader-opsz-wght-Subset.ttf")
make_subset(schibsted, LATIN + ",U+2190-2193", "SchibstedGrotesk-wght-Subset.ttf")

# A font whose GSUB has FeatureVariations: from weight 600 up, "a" is drawn as "e" (feature rvrn).
fv = TTFont(os.path.join(fonts_dir, "SchibstedGrotesk-wght-Subset.ttf"))
addFeatureVariations(fv, [([{"wght": (0.5, 1.0)}], {"a": "e"})])
fv.save(os.path.join(fonts_dir, "SchibstedGrotesk-wght-FeatureVariations.ttf"))

SHAPES = ["AVAWay Toy", "Ta, We. 1203", "Hamburgefonstiv \u00c9\u00e9 \u00c5"]

# font file -> (instances, glyph ids whose outlines are recorded, strings to shape, strip HVAR variant instances)
PLAN = {
    "variable/Newsreader-opsz-wght-Subset.ttf": dict(
        shapes=SHAPES,
        instances=[{}, {"wght": 700}, {"wght": 200, "opsz": 6}, {"wght": 333, "opsz": 40}, {"wght": 800, "opsz": 72},
                   {"opsz": 9.5}, {"wght": 1500, "opsz": 1}, {"wght": 567}, {"wght": 615, "opsz": 52}],
        no_hvar=[{"wght": 700}, {"wght": 333, "opsz": 40}],
    ),
    "variable/SchibstedGrotesk-wght-Subset.ttf": dict(
        shapes=SHAPES + ["Wave \u2192 \u2191 fi"],
        instances=[{}, {"wght": 700}, {"wght": 900}, {"wght": 550}, {"wght": 425.7}, {"wght": 773}, {"wght": 100}],
        no_hvar=[{"wght": 700}, {"wght": 425.7}],
    ),
    "variable/SchibstedGrotesk-wght-FeatureVariations.ttf": dict(
        shapes=["a e banana"],
        instances=[{}, {"wght": 500}, {"wght": 600}, {"wght": 900}],
        no_hvar=[],
    ),
    "variable/NotoSans-Variable-Subset.ttf": dict(
        shapes=["AVAWay Toy", "Ta, We. 1203 fi", "\u00c0\u00c9 caf\u00e9 \u0391\u03b1\u0416\u0434"],
        instances=[{}, {"wght": 100}, {"wght": 700}, {"wght": 900, "wdth": 62.5}, {"wght": 650, "wdth": 80}, {"wdth": 30, "wght": 50}],
        no_hvar=[{"wght": 700}, {"wght": 900, "wdth": 62.5}],
    ),
    "variable/NotoSansCJK-Variable-Subset.otf": dict(
        shapes=["AVAWay Toy", "\u65e5\u672c\u8a9e\u3002 \u3042\u3044\u3046"],
        instances=[{}, {"wght": 350}, {"wght": 900}, {"wght": 250}],
        no_hvar=[],
    ),
}


def flat_outline(glyph_set, order, gid):
    pen = DecomposingRecordingPen(glyph_set)
    glyph_set[order[gid]].draw(pen)
    ops = []
    for op, args in pen.value:
        if op == "moveTo":
            ops.append(["M"] + list(args[0]))
        elif op == "lineTo":
            ops.append(["L"] + list(args[0]))
        elif op == "qCurveTo":
            if args[-1] is None:
                continue
            for c, p in decomposeQuadraticSegment(args):
                ops.append(["Q"] + list(c) + list(p))
        elif op == "curveTo":
            ops.append(["C"] + [v for pt in args for v in pt])
    return ops


def normalized(tt, loc):
    result = []
    segs = tt["avar"].segments if "avar" in tt else {}
    for ax in tt["fvar"].axes:
        v = min(max(loc.get(ax.axisTag, ax.defaultValue), ax.minValue), ax.maxValue)
        n = normalizeValue(v, (ax.minValue, ax.defaultValue, ax.maxValue))
        if ax.axisTag in segs:
            n = piecewiseLinearMap(n, segs[ax.axisTag])
        result.append(round(n, 6))
    return result


def hb_run(font, text, loc):
    face = hb.Face(hb.Blob.from_file_path(font))
    f = hb.Font(face)
    f.set_variations(loc)
    b = hb.Buffer()
    b.add_str(text)
    b.guess_segment_properties()
    hb.shape(f, b, {"kern": True, "liga": True})
    return [[i.codepoint, p.x_advance, p.x_offset, p.y_offset] for i, p in zip(b.glyph_infos, b.glyph_positions)]


def metrics(tt):
    os2, hhea, post = tt["OS/2"], tt["hhea"], tt["post"]
    m = dict(ascender=hhea.ascent, descender=hhea.descent, lineGap=hhea.lineGap, underlinePosition=post.underlinePosition,
             underlineThickness=post.underlineThickness, strikeoutPosition=os2.yStrikeoutPosition, strikeoutSize=os2.yStrikeoutSize,
             subscriptYOffset=os2.ySubscriptYOffset, superscriptYOffset=os2.ySuperscriptYOffset)
    if os2.version >= 2:
        m.update(xHeight=os2.sxHeight, capHeight=os2.sCapHeight)
    return m


expected = {}
for rel, plan in PLAN.items():
    path = os.path.join(testdata, "fonts", rel)
    base = TTFont(path)
    order = base.getGlyphOrder()
    n = len(order)
    # Glyphs to draw: every glyph that has a cmap entry, so composites and sparse (IUP) glyphs are both covered.
    cmap = base.getBestCmap()
    mapped = sorted({order.index(name) for name in cmap.values()})
    gids = mapped[:14]
    if "glyf" in base:
        gids += [g for g in mapped if base["glyf"][order[g]].isComposite()][:6]
    gids = sorted(set(gids))
    entry = dict(glyphCount=n, outlineGlyphs=gids, instances=[])
    for loc in plan["instances"]:
        inst = instancer.instantiateVariableFont(TTFont(path), loc, inplace=False)
        gs = inst.getGlyphSet()
        hbface = hb.Face(hb.Blob.from_file_path(path))
        hbf = hb.Font(hbface)
        hbf.set_variations(loc)
        item = dict(
            location=loc,
            normalized=normalized(base, loc),
            advances=[hbf.get_glyph_h_advance(g) for g in range(n)],
            lsb=[inst["hmtx"][order[g]][1] for g in range(n)],
            metrics=metrics(inst),
            outlines={str(g): flat_outline(gs, order, g) for g in gids},
            shapes=[dict(text=t, glyphs=hb_run(path, t, loc)) for t in plan["shapes"]],
        )
        if loc in plan["no_hvar"]:
            # The same instance of a copy without HVAR: advances then come from the gvar phantom points.
            stripped = TTFont(path)
            del stripped["HVAR"]
            ti = instancer.instantiateVariableFont(stripped, loc, inplace=False)
            item["advancesNoHvar"] = [ti["hmtx"][order[g]][0] for g in range(n)]
            item["lsbNoHvar"] = [ti["hmtx"][order[g]][1] for g in range(n)]
        entry["instances"].append(item)
    expected[rel] = entry

out = os.path.join(testdata, "variations")
os.makedirs(out, exist_ok=True)
with open(os.path.join(out, "expected.json"), "w") as fh:
    json.dump(expected, fh, separators=(",", ":"))
