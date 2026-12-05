#!/usr/bin/env python3
"""Generates src/OneFont/Unicode/Dictionaries/{thai,lao,khmer,burmese}.bin: the word lists for dictionary breaking.

Usage: gen_dictionary_tables.py [--cache DIR] [--out DIR]

The word lists are the dictionary data files of the ICU project (Unicode License v3; the Lao and Burmese lists carry a
further BSD licence in their own headers, see THIRD-PARTY-NOTICES.md). They are fetched at a pinned commit, each checked
against its SHA-256, into --cache (default ./dict-cache, never committed). Only those four data files are read.

Each .bin is a raw DEFLATE stream (RFC 1951) of:
  uint32 LE    number of words
  per word     shared (bytes shared with the previous word), tail (number of further bytes), tail bytes
Words are byte strings of labels, sorted ordinally and without duplicates; a label is the code point minus the script's
base (Thai U+0E00, Lao U+0E80, Khmer U+1780, Burmese U+1000). Words with a character outside base..base+255 are left out.
"""
import argparse
import hashlib
import os
import sys
import urllib.request
import zlib

COMMIT = "049e0d6a420629ac7db77256987d083a563287b5"  # unicode-org/icu release-78.1
BASE_URL = "https://raw.githubusercontent.com/unicode-org/icu/" + COMMIT + "/icu4c/source/data/brkitr/dictionaries/"

# name, file, SHA-256 of the file, base code point
LISTS = [
    ("Thai", "thaidict.txt", "3166abde40c0f44ab91c28f5ce96d7d1472cb7882e1c0bda0a72f8f69dba4274", 0x0E00),
    ("Lao", "laodict.txt", "3c876934a3fa81031d2333525eafaca6a7c9f842e3b98f18c38880420afb5d36", 0x0E80),
    ("Khmer", "khmerdict.txt", "87bee2d17cd5148aa36957eb05409eefc124de8ad519b81b789298ef3e60b5d9", 0x1780),
    ("Burmese", "burmesedict.txt", "61d8abc3d9102b2f9bf0c9f44db0d7ab89b18172d8cd26832e4c83174bd8673b", 0x1000),
]


def fetch(cache, file, sha):
    os.makedirs(cache, exist_ok=True)
    path = os.path.join(cache, file)
    if not os.path.exists(path):
        url = BASE_URL + file
        print("fetching", url, file=sys.stderr)
        urllib.request.urlretrieve(url, path)
    data = open(path, "rb").read()
    got = hashlib.sha256(data).hexdigest()
    if got != sha:
        sys.exit(f"{file}: SHA-256 {got} is not the pinned {sha}")
    return data.decode("utf-8")


def words_of(text, base):
    """Words of one list that fit the table's alphabet; returns (words, skipped)."""
    words = set()
    skipped = 0
    for line in text.replace("\ufeff", "").splitlines():
        w = line.strip()
        if not w or w.startswith("#"):
            continue
        if any(not (base <= ord(c) < base + 256) for c in w):
            skipped += 1
            continue
        words.add(w)
    return sorted(words), skipped


def build(words, base):
    """The table of one list: sorted, front coded, deflated. Returns (table bytes, raw size)."""
    labelled = sorted(bytes(ord(c) - base for c in w) for w in words)
    out = bytearray(len(labelled).to_bytes(4, "little"))
    prev = b""
    longest = 0
    for w in labelled:
        assert 0 < len(w) < 256
        longest = max(longest, len(w))
        shared = 0
        while shared < len(prev) and shared < len(w) and prev[shared] == w[shared]:
            shared += 1
        out.append(shared)
        out.append(len(w) - shared)
        out += w[shared:]
        prev = w
    co = zlib.compressobj(9, zlib.DEFLATED, -15)
    packed = co.compress(bytes(out)) + co.flush()
    return packed, len(out), longest


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--cache", default=os.path.join(os.getcwd(), "dict-cache"))
    ap.add_argument("--out", default=os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "src", "OneFont", "Unicode", "Dictionaries"))
    a = ap.parse_args()
    os.makedirs(a.out, exist_ok=True)
    for name, file, sha, base in LISTS:
        text = fetch(a.cache, file, sha)
        words, skipped = words_of(text, base)
        packed, raw, longest = build(words, base)
        with open(os.path.join(a.out, name.lower() + ".bin"), "wb") as f:
            f.write(packed)
        print(f"{name}: {len(words)} words, {skipped} outside the alphabet, longest {longest}, {raw} bytes, {len(packed)} deflated", file=sys.stderr)


if __name__ == "__main__":
    main()
