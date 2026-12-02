# Variable test fonts

All four fonts are licensed under the SIL Open Font License 1.1 and none keeps a Reserved Font Name that its subset would breach (Newsreader, Schibsted Grotesk and the Noto fonts declare none; the Noto CJK subset keeps the name Noto Sans CJK JP). Subsets are made with fontTools `pyftsubset` and no hinting.

| File | Source | Licence | Recipe |
|---|---|---|---|
| `Newsreader-opsz-wght-Subset.ttf` | Newsreader `opsz,wght` variable TrueType, https://github.com/productiontype/Newsreader | OFL-1.1 (`OFL-Newsreader.txt`) | `tools/fonts/make-variation-data.py` (subset of Basic Latin letters, a few digits and accents, all layout features) |
| `SchibstedGrotesk-wght-Subset.ttf` | Schibsted Grotesk `wght` variable TrueType, https://github.com/schibsted/schibsted-grotesk | OFL-1.1 (`OFL-SchibstedGrotesk.txt`) | same script, plus four arrows |
| `SchibstedGrotesk-wght-FeatureVariations.ttf` | the Schibsted Grotesk subset with one `FeatureVariations` record added by the script (`rvrn`: a becomes e from weight 600) | OFL-1.1 (`OFL-SchibstedGrotesk.txt`) | same script |
| `NotoSans-Variable-Subset.ttf` | Noto Sans `wdth,wght` variable TrueType, https://github.com/notofonts/notofonts.github.io/raw/main/fonts/NotoSans/googlefonts/variable/NotoSans%5Bwdth%2Cwght%5D.ttf (SHA-256 of the upstream file `e0890ec6da515d47b9d7cdb8b4ded1d9255fc4e5254ae03f9a579da6cb354717`) | OFL-1.1 (`OFL-Noto.txt`) | `pyftsubset NotoSans[wdth,wght].ttf --unicodes='U+0020-007E,U+00C0-00FF,U+0131,U+0391-0394,U+03B1-03B4,U+0416,U+0434,U+2019,U+FB01-FB02' --layout-features='kern,liga,ccmp,locl,mark,mkmk' --glyph-names --notdef-outline --no-hinting --name-IDs='*'` |
| `NotoSansCJK-Variable-Subset.otf` | Noto Sans CJK JP variable OpenType with CFF2 outlines, https://github.com/notofonts/noto-cjk/raw/main/Sans/Variable/OTF/NotoSansCJKjp-VF.otf (SHA-256 of the upstream file `ab2728702f90d2ae900309f299dc3c2b075010888a1a8a67fbd5b4c6aff713a0`) | OFL-1.1 (`OFL-Noto.txt`; copyright 2014-2021 Adobe) | `pyftsubset NotoSansCJKjp-VF.otf --unicodes='U+0020-007E,U+3001-3002,U+3041-3046,U+30A1-30A6,U+4E00,U+4E8C,U+65E5,U+672C,U+8A9E,U+6C38,U+FF21-FF26' --layout-features='kern,palt,halt,vert,locl,ccmp' --no-hinting --name-IDs='*'` |

`../../variations/expected.json` holds the answers the tests compare with. `tools/fonts/make-variation-data.py` records them from the font bytes with two other implementations run as black boxes: HarfBuzz (advances and shaping, through the `uharfbuzz` wheel) and the fontTools instancer (outlines, left side bearings, metrics, normalized coordinates). Nothing in it reads this library.

The Newsreader and Schibsted subsets are rebuilt by the script from the upstream fonts, so they differ byte for byte from run to run only in the `head` timestamps.
