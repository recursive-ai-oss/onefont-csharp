#!/usr/bin/env python3
"""Records HarfBuzz's shaping of Urdu strings with Noto Nastaliq Urdu as the expectation file for NastaliqTests.

HarfBuzz runs as a compiled black box (the uharfbuzz wheel); nothing of its source is used. Usage:

    python tools/fonts/make-nastaliq-expected.py tests/testdata/nastaliq/NotoNastaliqUrdu-Regular.ttf > tests/testdata/nastaliq/expected.txt

Each line is `name|code points in hex|glyph:cluster:advance:xOffset:yOffset,...` in logical order (the right-to-left output of
HarfBuzz reversed), at the font's units per em, no scaling.
"""
import sys
import uharfbuzz as hb

ISSUE = "\u06a9\u06c1 \u067e\u06cc\u0686\u06cc\u062f\u06af\u06cc\u060c \u0679\u06be\u06cc\u06a9\u06cc\u062f\u0627\u0631\u060c \u0628\u0646\u062a\u06cc \u062a\u06cc\u062a\u0644\u06cc\u060c \u0646\u0633\u062a\u0639\u0644\u06cc\u0642 \u0627\u0648\u0631 \u0645\u062d\u0645\u062f"

CASES = [("issue-line", ISSUE)]
for i, w in enumerate(ISSUE.split(" ")):
    CASES.append((f"issue-word-{i}", w))
CASES += [
    ("issue-word-with-space", "\u06a9\u06c1 \u067e"),
    ("hai", "\u06c1\u06d2"),
    ("aur", "\u0627\u0648\u0631"),
    ("thekedar", "\u0679\u06be\u06cc\u06a9\u06cc\u062f\u0627\u0631"),
    # A hah in the middle of a cursive chain: its exit anchor is not zero, so the shift of the chain is booked on it.
    ("chain-middle-hah", "\u0641\u064e\u062e\u0651\u0691\u060c"),
    ("yeh-barree-hamza", "\u06d3\u0644\u06cc"),
    ("marks", "\u0645\u062d\u0645\u062f \u06cc\u062d\u06cc\u06cc\u0670 \u0628\u0646\u064e\u0627\u06cc"),
]

face = hb.Face(hb.Blob.from_file_path(sys.argv[1]))
font = hb.Font(face)
print(f"# HarfBuzz {hb.version_string()} via uharfbuzz {hb.__version__}; font {sys.argv[1].split('/')[-1]}; right to left, upem {face.upem}")
for name, text in CASES:
    buf = hb.Buffer()
    buf.add_str(text)
    buf.direction = "rtl"
    buf.script = "Arab"
    hb.shape(font, buf, {})
    rows = list(zip(buf.glyph_infos, buf.glyph_positions))
    rows.reverse()
    glyphs = ",".join(f"{i.codepoint}:{i.cluster}:{p.x_advance}:{p.x_offset}:{p.y_offset}" for i, p in rows)
    print(f"{name}|{' '.join('%04X' % ord(c) for c in text)}|{glyphs}")
