# Vertical text: metrics, shaping and orientation

OneFont gives a caller everything it needs to stack glyphs in a vertical column: the font's vertical metrics, a shaping mode that returns each glyph's vertical advance and its offset from the vertical origin, and the Unicode property that says which characters stand upright. Line layout, column breaking, glyph rotation and text-combine-upright stay with the caller. Behavior is written here so another implementation can reproduce it; "font units" are `FontFace.UnitsPerEm` per em, y points up.

References: OpenType `vhea`, `vmtx`, `VORG`, `VVAR`, GSUB `vert`/`vrt2`, GPOS value records and the `vkrn`/`vpal`/`vhal` features; Unicode Standard Annex #50 (Vertical_Orientation); CSS Writing Modes Level 4 section 5.1 (`text-orientation: mixed`/`upright`), for the intent.

## Vertical metrics

`FontFace.HasVerticalMetrics` is true when the font has a `vhea` of at least 36 bytes and a `vmtx` holding `numOfLongVerMetrics` (at least 1) four-byte entries. Otherwise the font has none; a `VORG` or `VVAR` without them is not used. For a glyph id `g` (an id past the long metrics shares the last advance; an id below 0 or beyond the table reads like the nearest valid one):

| Value | Source |
|---|---|
| `GetVerticalAdvance(g)`, the distance the pen moves down the column, positive | `vmtx` advance height (`g` clamped to the last long metric), plus the `VVAR` advance height delta at a varied instance. |
| `GetVerticalOriginY(g)`, how far above the glyph's own origin the top of its cell lies | `VORG`: the entry for `g`, else `defaultVertOriginY`, plus the `VVAR` vertical origin delta. Without `VORG` (vmtx specification, "Vertical origin and advance height"): top side bearing plus the glyph's top, where the top side bearing is the `vmtx` value (0 when the table is too short to hold it) plus the `VVAR` top side bearing delta, and the top is the highest control point of the glyph's outline at the instance (0 for a glyph without outline). |
| `GetVerticalOriginX(g)` | Half the horizontal advance (`GetAdvance(g) >> 1`). The `vmtx` specification leaves the x origin to the implementation (it points at the `BASE` table); centering the glyph is what browsers do. |

A font without vertical metrics falls back as browsers do: every glyph's advance is the line's ascent minus descent (`FontMetrics.Ascender - FontMetrics.Descender`, or the units per em when that is not positive), the origin y is the ascent and the origin x is half the horizontal advance.

`VVAR` (version 1.0) is read for a varied instance (`WithVariations`, `WithNamedInstance`). Its advance height map may be absent (the glyph id is then the inner index in set 0); the top side bearing and vertical origin maps give no delta when absent. Deltas are rounded to whole font units, halves up, like the horizontal ones. The bottom side bearing map is not read. A `VVAR` whose header or store cannot be read is ignored, and so is a `VORG` that declares more records than it holds. The `gvar` phantom points that TrueType fonts without `VVAR` use to move vertical metrics are not applied (the advance height and top side bearing stay at the default instance's; the glyph's top follows the instance).

## Shaping a vertical run

`ShapingOptions.Vertical = true` shapes the run for a column; it works with every entry point (`ShapeRun` in its list and `ShapedRun` forms, `ShapeCodePoints`, `FontFallbackChain.ShapeRun`) and changes nothing else about them: clusters, script runs, Indic and Arabic reordering and the carried script behave as in a horizontal run.

**Features.** In a vertical run these are on unless the caller says otherwise: the shaper's own defaults, plus `vert`, `vrt2` and `vkrn`. These are off: `kern`, `curs` and `dist` for every script, and in the simple scripts (the generic shaper) also `liga`, `clig`, `calt` and `rclt`, which are horizontal-text features. `vpal` and `vhal` are off (they change the design of the glyphs; a caller opts in). `ShapingOptions.Features` and `Kerning` are applied after these defaults and win, so `FontFeature.Off("vrt2")` or `FontFeature.On("liga")` work in a vertical run. `vert` and `vrt2` run with the other substitutions in lookup-list order. The legacy `kern` table is never used in a vertical run.

**Positions.** A vertical run is shaped as a column whose pen starts at the top of the first glyph's cell:

- `ShapedGlyph.XAdvance` (and `CodePointGlyph.XAdvance`) is 0. GPOS value record adjustments to the horizontal advance are ignored.
- `YAdvance` is minus the glyph's advance height, in font units, so the pen moves down when it is added: `YAdvance = -(GetVerticalAdvance(g) + sum of the YAdvance fields of the GPOS value records that applied)`. A positive value record `YAdvance` therefore lengthens the glyph's advance height (OpenType, GPOS ValueRecord: "advance adjustment for vertical layout"; the `vmtx` advance height starts at the glyph's origin and advances downward), and a negative one such as the typical `vkrn` pair value tightens it. In a horizontal run `YAdvance` is 0 and the value records' `YAdvance` is ignored, as before.
- `XOffset` and `YOffset` place the glyph's own origin relative to the pen: `XOffset = -GetVerticalOriginX(g)` and `YOffset = -GetVerticalOriginY(g)` plus the `XPlacement` and `YPlacement` of the GPOS value records that applied. A caller draws the glyph with its origin at the pen plus these offsets, then adds `YAdvance` to the pen's y. The column's center line is the pen's x.
- A glyph the font's GDEF classes as a mark keeps no advance, as in a horizontal run, and is placed from its base's position: its offset is the base's offset plus the anchor difference of the mark-to-base, mark-to-ligature or mark-to-mark attachment, plus the vertical distance the pen travelled between the base and the mark (the mark's own pen lies lower by that much, so its offset is larger by it); no origin shift of its own is added. Cursive attachment is horizontal and is off by default.
- `ShapedCluster.YAdvance` and `ShapedClusterRange.YAdvance` are the sum of the cluster's glyphs; their `Advance` is 0. In a fallback chain each cluster's values are in its own face's font units.
- A vertical run ignores the `rightToLeft` flag's effect on glyph offsets (no `RtlShift`); the flag still selects mirrored glyphs and Arabic-style joining as in a horizontal run.

**Language.** `ShapingOptions.Language` maps BCP 47 tags as for horizontal text. Japanese and Korean have no mapping yet, so a caller that wants the font's Japanese (or Korean) forms in a vertical run passes the OpenType language system tag as given: `JAN` or `KOR` (the HarfBuzz comparison below names `JAN` for its `ja` cases).

Orienting characters is the caller's: the vertical run is for characters that stand upright. Sideways characters are shaped as horizontal runs and rotated by the caller.

## Vertical_Orientation

`UnicodeProperties.GetVerticalOrientation(codePoint)` returns the UAX #50 value from `VerticalOrientation.txt` of Unicode 17.0.0 (generated by `tools/gen_unicode_tables.py`; the test compares every code point with the file): `Upright` (U), `Rotated` (R; also any value outside the Unicode range), `TransformedUpright` (Tu) and `TransformedRotated` (Tr). For CSS `text-orientation: mixed`, U characters stand upright and R characters are set sideways; Tu and Tr characters use the font's vertical form if it has one (the `vert` substitution changes the glyph) and otherwise stand upright (Tu) or sideways (Tr). `text-orientation: upright` sets every character upright.

## Differences from HarfBuzz 15.0.0

Measured with uharfbuzz 0.57.0 (direction `ttb`); the committed expectations are in `tests/testdata/vertical/expected.json`, made by `tools/fonts/make-vertical-data.py`, and on the cases listed there glyph ids, clusters, advances and offsets are equal. The sign and unit conventions are HarfBuzz's: `x_advance` 0, `y_advance` negative, offsets from the vertical origin. The differences:

- **`vrt2`.** HarfBuzz leaves `vrt2` off in vertical text and applies `vert` only. OneFont turns both on. The OpenType feature registry describes `vrt2` as the vertical alternates feature that supersedes `vert` where a font has both. Fonts such as the Noto CJK ones define `vrt2` with the same substitutions as `vert`, so the result is the same; a font whose `vrt2` also rotates Latin glyphs would differ, and `FontFeature.Off("vrt2")` restores HarfBuzz's behavior.
- **`vkrn`.** HarfBuzz leaves `vkrn` off by default; OneFont turns it on (the registry lists `vkrn` as vertical kerning, the vertical counterpart of the default `kern`).
- **No vertical metrics.** The advance (ascent plus descent) and the x origin (half the advance) equal HarfBuzz's. For the y origin HarfBuzz centers the glyph's ink box in that advance; OneFont puts the origin at the ascent, the rule browsers use, so a glyph sits at the same height whatever its shape. OneFont's y offsets are therefore not compared with HarfBuzz's for such fonts.
- **`VVAR` top side bearing.** At a varied instance of a font with `VVAR` and no `VORG`, OneFont adds the top side bearing delta to the origin as the `VVAR` specification defines; HarfBuzz leaves the origin where the instance's outline puts it. Advance height and `VORG` origin deltas agree.
- **`gvar` phantom points.** Not applied (see above); HarfBuzz applies them to TrueType glyphs without `VVAR`.
- **Horizontal-only features.** HarfBuzz leaves `liga`, `clig`, `calt`, `rclt`, `curs`, `dist` and `kern` off in vertical text for every script; OneFont does so for the same features in the simple scripts and leaves the Arabic, Indic, Universal Shaping Engine and Thai/Lao shapers' own feature lists as they are, except for `kern`, `curs` and `dist`. Those shapers were not compared in vertical mode.

## Limits

Nothing here is read beyond the table it belongs to: `vhea` needs 36 bytes, `vmtx` must hold the declared long metrics, a `VORG` must hold its declared records, and a `VVAR`'s store and index maps are validated when the face is created (a failure drops the `VVAR`). No loop depends on font data except the binary search of `VORG` (at most 16 steps). Shaping budgets are those of horizontal shaping. A warmed-up vertical run through `ShapedRun` or `CodePointRun` allocates nothing; the per-glyph metrics of a varied instance are cached on the instance.
