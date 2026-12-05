# Synthetic test fonts

Small fonts made for testing, with a few empty or rectangular glyphs. They are original designs, not copies of any other font, and are dedicated to the public domain under CC0 1.0 (`CC0.txt`) by Recursive AI, LLC. They are used only by the tests and are not part of any package.

| File | Licence | SHA-256 | What it holds |
|---|---|---|---|
| `lookup-gsub-context.ttf` | CC0-1.0 | `69eb4ed7005ec9a3019ec79a0e072a59d02580607772a3c48472b31786ecb6df` | GSUB types 5 and 6 (formats 1 to 3), nested lookups, extension wrapping. Features `ss01` to `ss15`. |
| `lookup-gsub-flags-nogdef.ttf` | CC0-1.0 | `2ad247b6ef2f3d57b14d8a416be5bfa8dbff36d51aef16699785a7d8be8ab8ac` | Lookups with the different LookupFlag settings, in a font with no GDEF table. Features `ss01` to `ss15`. |
| `lookup-gpos-attach.ttf` | CC0-1.0 | `28cbcdfaf663c684335d0c15def875ffae58c24c3a3d174413bd4f1b10e0a7de` | GPOS cursive, mark-to-base, mark-to-ligature and mark-to-mark attachment, GDEF classes and mark attachment classes, a GSUB ligature. Mark glyphs have a non-zero `hmtx` advance. |
| `doubling-context.ttf` | CC0-1.0 | `7e79e08db6d7c52ca611bee8c0e5eedb9da879de27a2bae48d5fe250b9c99c19` | A contextual GSUB lookup that doubles every `A` each time it runs, so a long run grows to the engine's cap. |
| `variable-glyf.ttf` | CC0-1.0 | `f77c1074f98aa4855211b3f24e5b80fdbef4f20c0109b1dc1ce70d04f5aa508b` | TrueType outlines with `gvar`, `HVAR`, `MVAR`, axes `wght` 100-400-900 and `wdth` 75-100-125. `fsSelection` bit 7 is set and `hhea` equals the OS/2 typographic values. |
| `variable-cff2.otf` | CC0-1.0 | `43a7505d853141729bdb08c4888d7bb0a0536ee784a851ec60f33b5815007884` | CFF2 outlines with `vsindex`, two font dictionaries chosen by an FDSelect of format 3, and `HVAR`. |
| `variable-cff2-fdselect4.otf` | CC0-1.0 | `e3f095670846346db0c259c862b13678afe80f24eaffe55955e9111b906af3c3` | `variable-cff2.otf` with the FDSelect rewritten in format 4. |
| `Vertical.ttf` | CC0-1.0 | `acc70e4ab8dac1b2f2077d3a4d9985e22b0465c58327a4d3e0c85d85dde4f13a` | Rectangles with `vhea` and `vmtx` (advance heights 900 and 1000) and no `VORG`; GSUB `vert` (A, U+3002), `vrt2` (U+4E8C, U+3002), horizontal `kern`, GPOS `vkrn` and `vpal`. Made by `tools/fonts/make-vertical-fonts.py`. |
| `Vertical-None.ttf` | CC0-1.0 | `8540a08598494608ec5344a86c528345f3b38ecd5d38861cbd62007c93644eaa` | `Vertical.ttf` without `vhea` and `vmtx`: a font with no vertical metrics. |
| `VerticalVar.ttf` | CC0-1.0 | `426a428fe35c7c702d12249f958531396dfbb4ca621550d64da4e491cb8765a8` | `Vertical.ttf` with a `wght` axis and a `VVAR` (advance heights +100, ideograph top side bearings +30 and A's -20 at weight 900). |
| `VerticalVar-Vorg.ttf` | CC0-1.0 | `06cd5aadb1579d8b6ebc36cebd76ae112d0664b8523b4149f20e9e3794cf277e` | The same with a `VORG` table and a `VVAR` vertical origin map (+25 for the ideographs at weight 900). |

The vertical fonts were made by `tools/fonts/make-vertical-fonts.py` with fontTools' font builder, feature compiler and variation builders; `tests/testdata/vertical/expected.json` holds HarfBuzz's output for them and for the committed Noto CJK subsets (`tools/fonts/make-vertical-data.py`).

The files were built with fontTools as a black box (its font builder, feature compiler, variation builder and TTX text input). The family name strings were shortened in place (same length) and the table checksums recomputed; no table other than `name` and the `head` checksum adjustment differs.
