#!/usr/bin/env python3
"""Loads the fonts written by WebFontCheck in a headless browser and checks them.

For every font, in raw, WOFF and WOFF2 form, the browser must report the font loaded (so its font sanitizer accepted it).
For every text the page shows, the browser must draw what OneFont reads back from the same font (outline overlap), the copied
text must equal the page text, and the measured widths must match the font's advances. Ligature sequences must still be
applied with font-variant-ligatures: none and letter-spacing. fontTools opens every file as a second, independent reader.

usage: check.py --chrome PATH --dir DIR      (DIR holds WebFontCheck's output; needs numpy, pillow, scipy, fonttools, brotli)
"""
import argparse, base64, io, json, os, subprocess, sys, tempfile, html

import numpy as np
from PIL import Image, ImageDraw
from scipy import ndimage

MIME = {"woff2": "font/woff2", "woff": "font/woff", "otf": "font/otf", "ttf": "font/ttf"}
FORMAT = {"woff2": "woff2", "woff": "woff", "otf": "opentype", "ttf": "truetype"}
ROW = 110
LEFT = 20


def rowlist(cases):
    """The cases, then one extra row per case that has a reference: the same text in the source font."""
    rows = list(cases["cases"])
    for c in cases["cases"]:
        if "refText" in c:
            rows.append({"id": c["id"] + "@ref", "font": c["font"], "family": "R_" + c["font"], "text": c["refText"], "css": c["css"]})
    return rows


def page(dirname, cases, fmt_kind):
    faces, rows = [], []
    for name, ext in cases["fonts"].items():
        e = {"woff2": "woff2", "woff": "woff", "raw": ext}[fmt_kind]
        data = open(os.path.join(dirname, f"{name}.{e}"), "rb").read()
        b64 = base64.b64encode(data).decode()
        faces.append(f'@font-face{{font-family:"F_{name}";src:url(data:{MIME[e]};base64,{b64}) format("{FORMAT[e]}");}}')
    for name, ext in cases["references"].items():
        data = open(os.path.join(dirname, f"ref-{name}.{ext}"), "rb").read()
        faces.append(f'@font-face{{font-family:"R_{name}";src:url(data:{MIME[ext]};base64,{base64.b64encode(data).decode()}) format("{FORMAT[ext]}");}}')
    for i, c in enumerate(rowlist(cases)):
        style = f'font-kerning:none;text-rendering:geometricPrecision;top:{10 + i * ROW}px;font-family:\'{c.get("family", "F_" + c["font"])}\',serif;{c["css"]}'
        rows.append(f'<div class="row" id="r{i}" style="{style}"><span class="t" id="t{i}">{html.escape(c["text"])}</span><i class="p" id="p{i}"></i></div>')
    families = [f"F_{n}" for n in cases["fonts"]]
    script = """
(async () => {
  const cases = %s, fams = %s, out = {fonts: [], cases: []};
  const copied = [];
  document.addEventListener('copy', e => { copied.push(getSelection().toString()); e.preventDefault(); });
  for (let i = 0; i < cases.length; i++) {
    const c = cases[i];
    try { await document.fonts.load('64px "' + c.family + '"', c.text); } catch (e) { out.loadError = String(e); }
  }
  await document.fonts.ready;
  for (const f of document.fonts) out.fonts.push([f.family, f.status]);
  for (let i = 0; i < cases.length; i++) {
    const t = document.getElementById('t' + i), p = document.getElementById('p' + i);
    const r = t.getBoundingClientRect(), pr = p.getBoundingClientRect();
    const range = document.createRange(); range.selectNodeContents(t);
    const s = getSelection(); s.removeAllRanges(); s.addRange(range);
    const ok = document.execCommand('copy');
    out.cases.push({left: r.left, width: r.width, height: r.height, baseline: pr.bottom, selection: s.toString(), copied: copied[copied.length - 1], copyOk: ok});
  }
  getSelection().removeAllRanges();
  document.getElementById('out').textContent = JSON.stringify(out);
})();
""" % (json.dumps([{"family": c.get("family", "F_" + c["font"]), "text": c["text"]} for c in rowlist(cases)]), json.dumps(families))
    return ("<!doctype html><meta charset=utf-8><style>body{margin:0;background:#fff;color:#000}"
            ".row{position:absolute;left:%dpx;font-size:64px;line-height:100px;white-space:pre;height:100px}"
            ".p{display:inline-block;width:0;height:0;vertical-align:baseline}"
            "#out{position:absolute;top:-9999px}%s</style>%s<pre id=out></pre><script>%s</script>"
            % (LEFT, "".join(faces), "".join(rows), script))


def run_chrome(chrome, args, timeout=120):
    base = [chrome, "--headless=new", "--no-sandbox", "--disable-gpu", "--hide-scrollbars", "--force-device-scale-factor=1",
            "--disable-dev-shm-usage", "--no-first-run", "--user-data-dir=" + tempfile.mkdtemp(prefix="wfc-")]
    return subprocess.run(base + args, capture_output=True, timeout=timeout)


def raster(polys, ox, oy, w, h):
    ss = 4
    im = Image.new("L", (w * ss, h * ss), 0)
    d = ImageDraw.Draw(im)
    for poly in polys:
        d.polygon([((x + ox) * ss, (y + oy) * ss) for x, y in poly], fill=255)
    return np.asarray(im.resize((w, h), Image.BOX), dtype=np.float32) / 255.0


def check_format(chrome, dirname, cases, kind, workdir, failures, log):
    path = os.path.join(workdir, f"page-{kind}.html")
    open(path, "w", encoding="utf-8").write(page(dirname, cases, kind))
    url = "file://" + path
    r = run_chrome(chrome, ["--virtual-time-budget=20000", "--dump-dom", url])
    dom = r.stdout.decode("utf-8", "replace")
    marker = '<pre id="out">'
    if marker not in dom:
        failures.append(f"[{kind}] no result in page: {r.stderr.decode()[-300:]}")
        return
    res = json.loads(html.unescape(dom.split(marker, 1)[1].split("</pre>", 1)[0]))
    if "loadError" in res:
        failures.append(f"[{kind}] font load error: {res['loadError']}")
    for fam, status in res["fonts"]:
        log(f"[{kind}] {fam}: {status}")
        if status != "loaded":
            failures.append(f"[{kind}] {fam} status {status}")
    height = ROW * len(rowlist(cases)) + 40
    shot = os.path.join(workdir, f"shot-{kind}.png")
    run_chrome(chrome, ["--virtual-time-budget=20000", f"--screenshot={shot}", f"--window-size=1400,{height}", url])
    img = np.asarray(Image.open(shot).convert("L"), dtype=np.float32) / 255.0
    ink = 1.0 - img
    rows = rowlist(cases)
    nmain = len(cases["cases"])
    for i, (c, m) in enumerate(zip(cases["cases"], res["cases"])):
        cid = f"[{kind}] {c['id']}"
        if m["selection"] != c["text"] or (m.get("copied") is not None and m["copied"] != c["text"]):
            failures.append(f"{cid}: copied text {m.get('copied')!r} selection {m['selection']!r} != {c['text']!r}")
        top, bottom = 10 + i * ROW, 10 + (i + 1) * ROW
        if c["pixels"]:
            if abs(m["width"] - c["width"]) > 1.0:
                failures.append(f"{cid}: width {m['width']:.2f} != advances {c['width']:.2f}")
            ox, oy = m["left"], m["baseline"]
            exp = raster(c["polygons"], ox, oy, 1400, height)
            region = (slice(max(0, top - 5), bottom + 5), slice(0, 1400))
            e, a = exp[region] > 0.5, ink[region] > 0.5
            inter, union = np.logical_and(e, a).sum(), np.logical_or(e, a).sum()
            iou = inter / union if union else 1.0
            log(f"{cid}: width {m['width']:.2f}/{c['width']:.2f} overlap {iou:.3f} ink {int(e.sum())}px")
            # Hinted fonts (the Noto subsets) are drawn with the browser's rasterizer settings, so only unhinted outlines are held to a tight overlap;
            # the subsets are checked against the source font's own rendering instead.
            if iou < (0.5 if "refText" in c else 0.85):
                failures.append(f"{cid}: drawn glyphs overlap OneFont's outlines only {iou:.3f}")
        if "refText" in c:
            j = nmain + [k for k, r in enumerate(rows[nmain:]) if r["id"] == c["id"] + "@ref"][0]
            rtop = 10 + j * ROW
            ga, gb = ink[top:bottom, :], ink[rtop:rtop + ROW, :]
            l1 = float(np.abs(ga - gb).sum() / max(ga.sum(), 1e-9))
            mx = float(np.abs(ga - gb).max())
            log(f"{cid}: against the source font: {float(ga.sum()):.0f} ink, relative difference {l1:.4f}, largest pixel difference {mx:.3f}")
            # Glyph data is byte-identical to the source's; the few percent that can differ come from the browser's automatic hinting of a hinted
            # font, which calibrates itself on the characters the font maps (a subset maps few). Unhinted drawing matches exactly.
            if ga.sum() == 0 or l1 > 0.03:
                failures.append(f"{cid}: differs from the source font's rendering of the same glyphs (relative difference {l1:.4f})")
        if "components" in c:
            a = ink[top:bottom, :] > 0.5
            _, n = ndimage.label(a)
            log(f"{cid}: ink components {n}")
            if n != c["components"]:
                failures.append(f"{cid}: {n} ink components, expected {c['components']}")
        if "verticalHeight" in c:
            log(f"{cid}: vertical height {m['height']:.2f} expected {c['verticalHeight']:.2f}")
            if abs(m["height"] - c["verticalHeight"]) > 1.0:
                failures.append(f"{cid}: vertical height {m['height']:.2f} != {c['verticalHeight']:.2f}")


def check_fonttools(dirname, cases, failures, log):
    from fontTools.ttLib import TTFont
    from fontTools.pens.boundsPen import BoundsPen
    for fn in sorted(os.listdir(dirname)):
        if not fn.endswith((".otf", ".ttf", ".woff", ".woff2")):
            continue
        try:
            f = TTFont(os.path.join(dirname, fn))
            f.saveXML(io.StringIO())
            gs = f.getGlyphSet()
            for g in f.getGlyphOrder():
                gs[g].draw(BoundsPen(gs))
            log(f"fontTools {fn}: {len(f.getGlyphOrder())} glyphs, tables {sorted(f.keys())}")
        except Exception as e:  # noqa: BLE001
            failures.append(f"fontTools {fn}: {type(e).__name__}: {e}")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--chrome", required=True)
    ap.add_argument("--dir", required=True)
    ap.add_argument("--shots", help="copy the screenshots here")
    a = ap.parse_args()
    cases = json.load(open(os.path.join(a.dir, "cases.json")))
    failures, lines = [], []
    log = lambda s: (lines.append(s), print(s, flush=True))
    work = tempfile.mkdtemp(prefix="wfc-work-")
    check_fonttools(a.dir, cases, failures, log)
    for kind in ("woff2", "woff", "raw"):
        check_format(a.chrome, a.dir, cases, kind, work, failures, log)
    if a.shots:
        import shutil
        os.makedirs(a.shots, exist_ok=True)
        for fn in os.listdir(work):
            if fn.endswith(".png"):
                shutil.copy(os.path.join(work, fn), a.shots)
    print("FAILURES:" if failures else "ALL OK")
    for f in failures:
        print("  " + f)
    sys.exit(1 if failures else 0)


main()
