#!/usr/bin/env python3
"""Trains the Japanese phrase-boundary model and writes it as src/OneFont/Unicode/PhraseData.g.cs.

The model is a linear classifier over hashed character features. For the position between two characters it looks at the
code points and character classes in a window of six (three before the position, three after), hashes about two dozen
features of that window into 2^17 buckets, adds the integer weights of the buckets and says "phrase boundary" when the sum is
above zero. Weights are trained as an L1-regularised logistic regression on bunsetsu boundaries from UD_Japanese-GSD
(BunsetuBILabel), then scaled to int8. Inference in the library is the same integer arithmetic, so results do not depend on
platform. `features()` and `classify()` below are the specification the C# code mirrors (docs/segmentation.md).

Usage:
  train.py fit  <data-dir> <out-dir> [--c 0.2] [--emit <PhraseData.g.cs>]   train, report held-out scores
  train.py predict <text...>                                               (needs --model <out-dir>/model.npz)
"""
import argparse
import json
import os
import random
import sys

import numpy as np

HASH_BITS = 17
TABLE = 1 << HASH_BITS
FNV_PRIME = 16777619
FNV_BASIS = 2166136261
M32 = 0xFFFFFFFF

OTHER, HIRA, KATA, HAN, LATIN, DIGIT, OPEN, CLOSE, STOP, SPACE, EDGE, MDOT, SYM = range(13)

_OPEN = {0x28, 0x5B, 0x7B, 0x3008, 0x300A, 0x300C, 0x300E, 0x3010, 0x3014, 0x3016, 0x3018, 0x301A, 0x301D,
         0xFF08, 0xFF3B, 0xFF5B, 0xFF5F, 0xFF62, 0x2018, 0x201C, 0xAB, 0x2039}
_CLOSE = {0x29, 0x5D, 0x7D, 0x3009, 0x300B, 0x300D, 0x300F, 0x3011, 0x3015, 0x3017, 0x3019, 0x301B, 0x301E, 0x301F,
          0xFF09, 0xFF3D, 0xFF5D, 0xFF60, 0xFF63, 0x2019, 0x201D, 0xBB, 0x203A}
_STOP = {0x3001, 0x3002, 0xFF0C, 0xFF0E, 0xFF61, 0xFF64}
_MDOT = {0x30FB, 0xFF65, 0xB7}
# White space and the invisible characters that mark where a line may or may not break (soft hyphen, ZWSP, ZWNJ, ZWJ, word joiner, BOM):
# the model never decides next to them.
_SPACE = {0x7F, 0xA0, 0xAD, 0x1680, 0x200B, 0x200C, 0x200D, 0x2028, 0x2029, 0x202F, 0x205F, 0x2060, 0x3000, 0xFEFF}


def classify(cp):
    """Character class of a code point; 0 stands for 'no character' (outside the text) and is EDGE."""
    if cp == 0:
        return EDGE
    if cp <= 0x20 or 0x7F <= cp <= 0xA0 or 0x2000 <= cp <= 0x200A or cp in _SPACE:
        return SPACE
    if cp in _OPEN:
        return OPEN
    if cp in _CLOSE:
        return CLOSE
    if cp in _STOP:
        return STOP
    if cp in _MDOT:
        return MDOT
    if 0x3041 <= cp <= 0x309F or 0x1B001 <= cp <= 0x1B16F or cp == 0x1F200:
        return HIRA
    if 0x30A1 <= cp <= 0x30FA or 0x30FC <= cp <= 0x30FF or 0x31F0 <= cp <= 0x31FF or 0xFF66 <= cp <= 0xFF9F or 0x32D0 <= cp <= 0x32FE:
        return KATA
    if (0x2E80 <= cp <= 0x2FDF or 0x3005 <= cp <= 0x3007 or 0x3021 <= cp <= 0x3029 or 0x3038 <= cp <= 0x303B
            or 0x3400 <= cp <= 0x4DBF or 0x4E00 <= cp <= 0x9FFF or 0xF900 <= cp <= 0xFAFF or 0x20000 <= cp <= 0x323AF):
        return HAN
    if 0x30 <= cp <= 0x39 or 0xFF10 <= cp <= 0xFF19:
        return DIGIT
    if (0x41 <= cp <= 0x5A or 0x61 <= cp <= 0x7A or 0xC0 <= cp <= 0x24F and cp not in (0xD7, 0xF7) or 0x1E00 <= cp <= 0x1EFF
            or 0xFF21 <= cp <= 0xFF3A or 0xFF41 <= cp <= 0xFF5A):
        return LATIN
    if (0x21 <= cp <= 0x7E or 0xA1 <= cp <= 0xBF or 0x2010 <= cp <= 0x2BFF or 0x3000 <= cp <= 0x303F or cp == 0x30A0
            or 0xFF00 <= cp <= 0xFFEF):
        return SYM
    return OTHER


def japanese_context(cp, cls):
    """True for kana, ideographs and the East Asian punctuation of Japanese text (not ASCII punctuation)."""
    return cls in (HIRA, KATA, HAN) or (cls in (OPEN, CLOSE, STOP, MDOT, SYM) and cp >= 0x3000)


def eligible(a, b):
    """Whether the model decides the position between code points a and b (0 = outside the text)."""
    ca, cb = classify(a), classify(b)
    if ca in (SPACE, EDGE) or cb in (SPACE, EDGE):
        return False
    if ca == KATA and cb == KATA:  # UAX #29 WB13: a run of katakana is one word
        return False
    return japanese_context(a, ca) or japanese_context(b, cb)


def _h(t, vals):
    h = ((FNV_BASIS ^ t) * FNV_PRIME) & M32
    for v in vals:
        h = ((h ^ v) * FNV_PRIME) & M32
    return (h ^ (h >> 15)) & (TABLE - 1)


def features(w):
    """Hash buckets of the features of the window w = code points at offsets -3..+2 around a position."""
    c = [classify(x) for x in w]
    f = []
    for k in range(6):
        f.append(_h(k, (w[k],)))
    for k in range(5):
        f.append(_h(6 + k, (w[k], w[k + 1])))
    for k in range(4):
        f.append(_h(11 + k, (w[k], w[k + 1], w[k + 2])))
    f.append(_h(15, (w[1], w[2], w[3], w[4])))
    for k in range(3):
        f.append(_h(16 + k, (c[1 + k], c[2 + k])))
    f.append(_h(19, (c[1], c[2], c[3], c[4])))
    f.append(_h(20, tuple(c)))
    f.append(_h(21, (c[2], w[3])))
    f.append(_h(22, (w[2], c[3])))
    f.append(_h(23, ()))  # bias
    return f


def window(cps, i):
    return [cps[j] if 0 <= j < len(cps) else 0 for j in range(i - 3, i + 3)]


def read_sentences(path):
    """Yields (text, labels) per sentence: labels[i] = 1 when a bunsetsu starts at character i."""
    with open(path, encoding="utf-8") as fh:
        text, toks = None, []
        for line in list(fh) + ["\n"]:
            line = line.rstrip("\n")
            if line.startswith("# text = "):
                text = line[9:]
            elif line == "":
                if text is not None and toks:
                    labels = [0] * len(text)
                    pos, ok = 0, True
                    for form, bi in toks:
                        at = text.find(form, pos)
                        if at < 0:
                            ok = False
                            break
                        if bi == "B":
                            labels[at] = 1
                        pos = at + len(form)
                    if ok:
                        yield text, labels
                text, toks = None, []
            elif not line.startswith("#"):
                p = line.split("\t")
                if "-" in p[0] or "." in p[0]:
                    continue
                bi = "I"
                for kv in p[9].split("|"):
                    if kv.startswith("BunsetuBILabel="):
                        bi = kv[15:]
                toks.append((p[1], bi))


def chunks(sentences, seed):
    """Joins runs of 1 to 3 consecutive sentences, so the model also sees sentence ends followed by more text."""
    rng = random.Random(seed)
    items = list(sentences)
    i = 0
    while i < len(items):
        n = rng.choice((1, 2, 3))
        grp = items[i:i + n]
        i += n
        yield "".join(t for t, _ in grp), [x for _, l in grp for x in l]


def build(chunked):
    rows, cols, ys = [], [], []
    n = 0
    for text, labels in chunked:
        cps = [ord(ch) for ch in text]
        for i in range(1, len(cps)):
            if not eligible(cps[i - 1], cps[i]):
                continue
            for b in features(window(cps, i)):
                rows.append(n)
                cols.append(b)
            ys.append(labels[i])
            n += 1
    return rows, cols, np.array(ys, dtype=np.int8), n


def sparse(rows, cols, n):
    from scipy.sparse import csr_matrix
    return csr_matrix((np.ones(len(rows), dtype=np.float32), (rows, cols)), shape=(n, TABLE))


def scores(x, q):
    return x.dot(q.astype(np.float32))


def prf(pred, gold):
    tp = int(np.sum((pred > 0) & (gold == 1)))
    fp = int(np.sum((pred > 0) & (gold == 0)))
    fn = int(np.sum((pred <= 0) & (gold == 1)))
    p = tp / max(tp + fp, 1)
    r = tp / max(tp + fn, 1)
    return p, r, 2 * p * r / max(p + r, 1e-9)


def varint(n):
    out = bytearray()
    while n >= 0x80:
        out.append((n & 0x7F) | 0x80)
        n >>= 7
    out.append(n)
    return out


def pack(q):
    """Sparse form of the weights: for each non-zero bucket, its distance from the previous one (varint) and the int8 weight."""
    out = bytearray()
    prev = 0
    for i in np.nonzero(q)[0]:
        out += varint(int(i) - prev)
        out.append(int(q[i]) & 0xFF)
        prev = int(i)
    return bytes(out)


def emit_cs(path, q, meta):
    data = pack(q)
    lines = []
    for k in range(0, len(data), 32):
        lines.append("        " + ", ".join(str(b) for b in data[k:k + 32]) + ",")
    body = "\n".join(lines)
    src = f"""// <auto-generated>
// Generated by tools/phrases/train.py; do not edit by hand.
// {meta}
// Trained on UD_Japanese-GSD (CC BY-SA 4.0) bunsetsu boundaries; see THIRD-PARTY-NOTICES.md.
// </auto-generated>
namespace OneFont.Unicode;

internal static class PhraseData
{{
    internal const int HashBits = {HASH_BITS};

    /// <summary>The non-zero weights: for each, the distance from the previous bucket (LEB128 varint) and the int8 weight.</summary>
    internal static ReadOnlySpan<byte> Packed => [
{body}
    ];
}}
"""
    with open(path, "w", encoding="utf-8", newline="\n") as fh:
        fh.write(src)
    return len(data)


def unpack(data):
    q = np.zeros(TABLE, dtype=np.int16)
    i = pos = 0
    while pos < len(data):
        n = shift = 0
        while True:
            b = data[pos]
            pos += 1
            n |= (b & 0x7F) << shift
            shift += 7
            if b < 0x80:
                break
        i += n
        v = data[pos]
        pos += 1
        q[i] = v - 256 if v > 127 else v
    return q


def predict(q, text):
    """Reference inference: offsets (in code points) of the boundaries inside text, where the model decides."""
    cps = [ord(ch) for ch in text]
    out = []
    for i in range(1, len(cps)):
        if eligible(cps[i - 1], cps[i]) and sum(int(q[b]) for b in features(window(cps, i))) > 0:
            out.append(i)
    return out


def fit(args):
    from sklearn.linear_model import LogisticRegression
    d = args.data
    train = list(chunks(read_sentences(os.path.join(d, "ja_gsd-ud-train.conllu")), 1))
    dev = list(chunks(read_sentences(os.path.join(d, "ja_gsd-ud-dev.conllu")), 2))
    test = list(chunks(read_sentences(os.path.join(d, "ja_gsd-ud-test.conllu")), 3))
    tr = build(train)
    xtr, ytr = sparse(tr[0], tr[1], tr[3]), tr[2]
    dv = build(dev)
    xdv, ydv = sparse(dv[0], dv[1], dv[3]), dv[2]
    ts = build(test)
    xts, yts = sparse(ts[0], ts[1], ts[3]), ts[2]
    print(f"positions: train {len(ytr)} dev {len(ydv)} test {len(yts)}; boundary rate {ytr.mean():.3f}", flush=True)
    best = None
    for c in args.c:
        clf = LogisticRegression(penalty="l1", solver="liblinear", C=c, max_iter=200)
        clf.fit(xtr, ytr)
        w = clf.coef_[0].astype(np.float64)
        scale = 127.0 / np.max(np.abs(w))
        q = np.rint(w * scale).astype(np.int16)
        # Bias bucket: the hash of the bias feature; shift it to the F1-best threshold on dev.
        bias = _h(23, ())
        bestshift, bestf = 0, -1
        for shift in range(-40, 41, 2):
            q2 = q.copy()
            q2[bias] = np.clip(q2[bias] + shift, -127, 127)
            f = prf(scores(xdv, q2), ydv)[2]
            if f > bestf:
                bestf, bestshift = f, shift
        q[bias] = np.clip(q[bias] + bestshift, -127, 127)
        nz = int(np.count_nonzero(q))
        pd, rd, fd = prf(scores(xdv, q), ydv)
        print(f"C={c}: nonzero {nz}, dev P {pd:.4f} R {rd:.4f} F1 {fd:.4f} (bias shift {bestshift})", flush=True)
        if best is None or fd > best[0] + args.min_gain:
            best = (fd, q, nz, c)
    fd, q, nz, c = best
    pt, rt, ft = prf(scores(xts, q), yts)
    print(f"chosen C={c}: nonzero {nz}; test P {pt:.4f} R {rt:.4f} F1 {ft:.4f} on {len(yts)} positions", flush=True)
    os.makedirs(args.out, exist_ok=True)
    np.save(os.path.join(args.out, "q.npy"), q)
    json.dump({"C": c, "nonzero": nz, "dev_f1": fd, "test_p": pt, "test_r": rt, "test_f1": ft, "test_positions": int(len(yts))},
              open(os.path.join(args.out, "metrics.json"), "w"), indent=1)
    if args.emit:
        size = emit_cs(args.emit, q, f"C={c}, {nz} non-zero weights; held-out (GSD test) boundary F1 {ft:.4f}")
        print(f"wrote {args.emit}: {size} data bytes")


def parity(args):
    """Writes, for each line of the samples file, the UTF-16 offsets the model decides (`eligible`) and keeps (`kept`).

    The library's tests compare its own output on those offsets with this reference."""
    q = np.load(args.q)
    with open(args.samples, encoding="utf-8") as fh, open(args.out, "w", encoding="utf-8", newline="\n") as out:
        for line in fh:
            text = line.rstrip("\n")
            if not text:
                continue
            cps = [ord(ch) for ch in text]
            u16 = [0]
            for cp in cps:
                u16.append(u16[-1] + (2 if cp > 0xFFFF else 1))
            elig = [i for i in range(1, len(cps)) if eligible(cps[i - 1], cps[i])]
            kept = set(predict(q, text))
            out.write(text + "\t" + ",".join(str(u16[i]) for i in elig) + "\t" + ",".join(str(u16[i]) for i in elig if i in kept) + "\n")


def main():
    ap = argparse.ArgumentParser()
    sub = ap.add_subparsers(dest="cmd", required=True)
    pp = sub.add_parser("parity")
    pp.add_argument("q")
    pp.add_argument("samples")
    pp.add_argument("out")
    f = sub.add_parser("fit")
    f.add_argument("data")
    f.add_argument("out")
    f.add_argument("--c", type=float, nargs="+", default=[0.2])
    f.add_argument("--min-gain", type=float, default=0.0)
    f.add_argument("--emit")
    args = ap.parse_args()
    if args.cmd == "fit":
        fit(args)
    else:
        parity(args)


if __name__ == "__main__":
    main()
