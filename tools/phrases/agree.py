#!/usr/bin/env python3
"""Measures the phrase model on held-out text: against the corpus bunsetsu labels and against BudouX (run as a black box).

Usage: agree.py <data-dir> <q.npy>      (needs the `budoux` package for the agreement rows)
Positions counted are those the model decides (between two non-space characters, at least one Japanese).
"""
import os
import sys

import numpy as np

import train as t


def prf(pred, gold):
    tp = len(pred & gold)
    p = tp / max(len(pred), 1)
    r = tp / max(len(gold), 1)
    return p, r, 2 * p * r / max(p + r, 1e-9)


def main():
    d, qpath = sys.argv[1], sys.argv[2]
    q = np.load(qpath)
    try:
        import budoux
        parser = budoux.load_default_japanese_parser()
        print("budoux", getattr(budoux, "__version__", "?"))
    except ImportError:
        parser = None
    for name in ("ja_gsd-ud-test.conllu", "ja_pud-ud-test.conllu"):
        ours, gold, bx, pos = set(), set(), set(), 0
        for si, (text, labels) in enumerate(t.read_sentences(os.path.join(d, name))):
            cps = [ord(c) for c in text]
            elig = {i for i in range(1, len(cps)) if t.eligible(cps[i - 1], cps[i])}
            pred = set(t.predict(q, text))
            ours |= {(si, i) for i in pred}
            gold |= {(si, i) for i in elig if labels[i]}
            if parser:
                off = 0
                for chunk in parser.parse(text)[:-1]:
                    off += len(chunk)
                    if off in elig:
                        bx.add((si, off))
            pos += len(elig)
        p, r, f = prf(ours, gold)
        print(f"{name}: {pos} positions; ours vs bunsetsu gold P {p:.4f} R {r:.4f} F1 {f:.4f}")
        if parser:
            p, r, f = prf(bx, gold)
            print(f"  BudouX vs bunsetsu gold P {p:.4f} R {r:.4f} F1 {f:.4f}")
            p, r, f = prf(ours, bx)
            print(f"  ours vs BudouX (BudouX as reference) P {p:.4f} R {r:.4f} F1 {f:.4f}; phrases/100 chars ours {100*len(ours)/pos:.1f} BudouX {100*len(bx)/pos:.1f} gold {100*len(gold)/pos:.1f}")


if __name__ == "__main__":
    main()
