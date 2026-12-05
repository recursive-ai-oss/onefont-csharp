#!/usr/bin/env python3
"""Fetches the corpora the phrase model is trained and measured on, at pinned revisions, and checks their SHA-256.

  UD_Japanese-GSD  (CC BY-SA 4.0)  train, dev and test: bunsetsu labels (BunsetuBILabel) on every token.
  UD_Japanese-PUD  (CC BY-SA 3.0 text)  test: used only as held-out text for the agreement measurement.

Usage: fetch.py <directory>
"""
import hashlib
import os
import sys
import urllib.request

GSD = "c662dc96ed5ee5ac0fc8b5e44261557e431f50e6"
PUD = "cf69c5c100e8dfd2439f6e97924188db83ae39d7"
FILES = [
    ("UD_Japanese-GSD", GSD, "ja_gsd-ud-train.conllu", "99f67fd88257e7cfe81d81c4b8ee98aff85fc22bb525d907475a2856c8cfa9f3"),
    ("UD_Japanese-GSD", GSD, "ja_gsd-ud-dev.conllu", "18d266e29336ef619787a928d89d20f2e64188be70d5b37829e3aadc5bb6b841"),
    ("UD_Japanese-GSD", GSD, "ja_gsd-ud-test.conllu", "5f50ee6ed45c7ebda3787e593eaf5e9a225f25e53f6b4b32df778031862c843f"),
    ("UD_Japanese-GSD", GSD, "LICENSE.txt", "899b1804a12ebc090b96339614eede1b64b686721b650a71430b55b5235f7f79"),
    ("UD_Japanese-PUD", PUD, "ja_pud-ud-test.conllu", "7ac51383189bdf5513102f9f8ac7ee1b967d5449f8c2dc1a9108fa21a8f1a688"),
]


def main():
    out = sys.argv[1]
    os.makedirs(out, exist_ok=True)
    for repo, rev, name, sha in FILES:
        path = os.path.join(out, name)
        if not os.path.exists(path) or hashlib.sha256(open(path, "rb").read()).hexdigest() != sha:
            url = f"https://raw.githubusercontent.com/UniversalDependencies/{repo}/{rev}/{name}"
            with urllib.request.urlopen(url, timeout=120) as r:
                data = r.read()
            open(path, "wb").write(data)
        got = hashlib.sha256(open(path, "rb").read()).hexdigest()
        if got != sha:
            sys.exit(f"{name}: SHA-256 {got} does not match the pinned {sha}")
        print(f"{name}: ok")


if __name__ == "__main__":
    main()
