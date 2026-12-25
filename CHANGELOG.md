# Changelog

All notable changes are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project follows [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [1.12.0] - 2026-12-25

### Fixed

- Fonts with no `GPOS` table, such as Hack: accents and vowel points are now placed over, under or beside their letter from the glyphs' boxes, instead of staying where the font drew them.
- Indic scripts now take a font's contextual alternates (`rclt` and `rlig`), so that for example Noto Serif Bengali draws the word-final forms of its vowel signs.
- Spaces and the non-breaking hyphen that a font lacks (U+00A0, U+2000 to U+200A, U+202F, U+205F, U+3000, U+2011) are shown with its space or hyphen glyph at their own widths, not as a missing-glyph box; a fallback chain does the same when no face has them.
- Pointed Hebrew typed in the usual order: the points now reach the font in the order it expects, whatever order they were typed in. In fonts such as Liberation Serif the shin dot landed on the wrong arm, so shin read as sin. Fonts that cannot position marks show letters with points as the composed forms they have.
- Myanmar: a kinzi was drawn as stacked letters in fonts such as Noto Sans Myanmar, and a dot below could stay apart from the medial it belongs with. The syllable is now reordered before the font's features apply, and the features that build a syllable stay inside it, so that the consonant after a kinzi (as in မင်္ဂလာ) is not stacked under it.
- Myanmar: an anusvara after a below-base vowel now comes before it, and a mark on a digit no longer gets a dotted circle.
- Sinhala, Balinese, Javanese and other scripts: a vowel sign written before its consonant jumped back over a visible virama to the previous letter, as in Sinhala පේයෝ.
- Devanagari and other Indic scripts: a reph before a consonant with a visible virama now sits on that consonant, as in शार्ड्स, not on the last one.
- A zero width non-joiner or combining grapheme joiner no longer stops a mark from attaching to its letter, or a pair from kerning; a zero width joiner no longer stops kerning.
- A mark attached to its letter kept a placement an earlier lookup had given it, which moved the tone marks of Noto Looped Thai off their place before tall vowels.
- Khmer: a register shifter before a vowel written both in front and above took the wrong form; the front part is now moved before the font’s features apply.
- Kannada, Telugu, Oriya and Bengali: vowel signs now go on the right side of a subjoined consonant, so that for example the Kannada i sign joins its consonant (ಯಲ್ಲಿ) instead of hanging on the one below. After an independent vowel, a sign stays behind a consonant that joins nothing before it.
- Tibetan: the visarga (U+0F7F) after a space-like tsheg was drawn on a dotted circle.
- Letters typed with separate accents, such as Vietnamese in decomposed form, now use the composed letter the font has, with marks in canonical order. Arabic hamza and madda compose with their letter, and shadda comes before the vowel signs.
- An accented or otherwise composed character the font lacks, such as U+1E17, was a missing-glyph box although the font had the letter and the accent. It is now shown with them, also through `FontFallbackChain` when no face has the character itself.
- Hebrew presentation forms (U+FB1D-U+FB4E) typed with points after them: the points are now ordered together with the one inside the form.

### Changed

- The API is the same as in 1.11.0, but glyphs and positions differ for the text described above, so recorded glyph output and reference images with such text need to be remade.

## [1.11.0] - 2026-12-25

### Added

- **Apple's `morx` table.** Fonts with `morx` are shaped through it: rearrangement, contextual, ligature, noncontextual and insertion subtables, with `ShapingOptions.Features` mapped to Apple's feature types. Thai in Thonburi combines its vowels and tone marks instead of drawing them apart, ligatures such as "fi" form in Apple's Latin fonts, and Apple's Arabic and Indic fonts get their forms.
- **Positioning in Apple's fonts.** On a face with `morx`: the `kerx` table (formats 0, 1, 2, 4 and 6, with `ankr`), which takes the place of `GPOS`, and Apple's version 1.0 `kern` table (formats 0 to 3). Marks and kerning lie where macOS puts them, apart from the differences listed in `docs/shaping.md`.
- **Arabic and Hebrew marks on a face with `morx`** are prepared as macOS does it: hamza and madda composed, shadda ahead of the vowels, Hebrew points in Apple's order and, in fonts that cannot position them, composed into presentation forms.

### Fixed

- A mark no longer attaches to a letter or mark further back when the font's mark lookup ignores base glyphs or ligatures. In Android's Noto Sans Thai every upper vowel and tone mark of a run could pile up on its first letter.

### Changed

- A face with a `morx` table is shaped through it even when it also has `GSUB`, as macOS does, and its text is not reordered first. Fonts without `morx` shape as before, apart from the mark fix above.
- Shaping is faster than in 1.10.1, most of all for Devanagari: lookups step over the glyphs they cannot start at in one pass, pair and context classes are remembered, and lookups without flags find a neighboring glyph directly. Output and limits are unchanged.

## [1.10.1] - 2026-12-24

### Fixed

**Small hostile fonts could take minutes, or gigabytes of memory.** Fonts of 1 MB or less, some under 1 KB, could do this while loading, shaping, measuring, subsetting or packing. Each step had a limit, but nothing added the steps up. Now the work is summed and limited; `docs/shaping.md` lists the limits. Real fonts and long honest texts give the same output as before.

- **Shaping:** ligature entries and context rules that cannot match, thousands of empty or repeated lookups, long stretches of ignored glyphs, and many marks on one base. The limits on work and on added glyphs now hold for a whole call, where text that alternated between scripts got new ones for every run. They grow with the length of the text.
- **Glyphs and variations:** many glyphs sharing one large outline or one block of variation data, and damaged glyphs, which were read again at every occurrence in vertical text. The outline cache is now limited by size as well as by count.
- **Loading:** CFF dictionaries that share data, and many names pointing at one long string.
- `FontSubsetter` and `WebFont` throw `FontFormatException` for a font whose glyphs or tables share so many bytes that the output would be many times the size of the input.

Also fixed:

- A variation selector no longer keeps a ligature from forming: `3 U+FE0F U+20E3` gives the keycap glyph, as `3 U+20E3` does.

### Changed

- Lookup subtables that cannot start at a glyph are passed over without being tried, so some fonts, such as Noto Serif Tibetan, shape several times faster.
- Keeping count of the work costs some speed on ordinary text. Compared with 1.10.0, medians on a busy machine were 2 to 10% slower for Latin, 3% for Arabic and 14% for emoji. The spread between runs was about as large.

### Known issue

- OneFont does not read `morx`, the table that many of Apple's fonts use instead of `GSUB`. Thai in Thonburi comes out wrong: vowels and tone marks stand after their consonant on dotted circles. The `fi` and `fl` ligatures are missing in fonts such as Helvetica, Times and Palatino. This is not new in this version.

## [1.10.0] - 2026-12-13

- Faster shaping of short runs, with the same glyphs, clusters, advances and offsets: a lookup now remembers the glyphs any of its subtables can start at, so glyphs it cannot touch are passed over without trying each subtable (the work budget is charged as before); the last shape plan is reused without hashing; Latin-1 character-map results and GDEF glyph classes are remembered per face; runs under 256 characters prepare their code points on the stack; text below U+0300 finds its grapheme clusters without property lookups. In a benchmark of 20000 different labels ("Item number N") this takes about 5.7 µs per string to about 1.1 µs in a full-size Latin font, and a mixed Latin, Arabic and Devanagari paragraph set runs about nine times faster. `bench/OneFont.Benchmarks` gains `digest` and `distinct` modes, and a test compares the shaped output of every test font over a text corpus with a digest recorded before the change.

## [1.9.0] - 2026-12-11

- Fixed: the `dist` feature now runs by default in Arabic-script, Thai and other horizontal text (it already did in the Indic and Universal Shaping Engine shapers). Nastaliq fonts such as Noto Nastaliq Urdu keep their word and space adjustments there, so Urdu lines were laid out with spaces and word ends too wide.
- Fixed: in right-to-left text a cursive attachment now puts the connection's shift on the glyph that leaves it (the later glyph's advance is its entry anchor, the earlier glyph moves left by its exit anchor), so each glyph's advance and offset in a chain of three or more connected glyphs describe where it really sits. The glyphs end up in the same places on screen as before.
- Fixed: in a font with no GDEF glyph classes, a combining mark (such as U+0670 ARABIC LETTER SUPERSCRIPT ALEF) is now zero-width after positioning, as it already was when GDEF classed it as a mark; it used to keep its `hmtx` advance and draw as a full letter.
- Fixed: a glyph made by a substitution whose first character is a zero width joiner or non-joiner (a ligature of ZWJ and the next character, as emoji fonts build family sequences) is no longer dropped from the run; only the character's own cmap glyph (or glyph 0) is hidden.
- Added `FontFace.HasOutlines`. A font with no `glyf`, `CFF ` or `CFF2` table (color emoji fonts that carry only `CBDT`/`CBLC`, `sbix` or `SVG ` glyphs) now loads instead of throwing `FontFormatException`: every glyph has an empty outline and empty ink bounds, and the character map, advances, metrics, names and shaping work as for any other font. `cmap`, `head`, `hhea`, `maxp` and `hmtx` are still required. A `glyf` table without `loca` (or the reverse) is still an error.

## [1.8.0] - 2026-12-06

- Added `FontFace.TryGetBaseline(baselineTag, scriptTag, out units)`: the coordinate of a baseline (`romn`, `ideo`, `hang`, `math`, `icfb`, `icft`, `idtp`, ...) from the horizontal axis of the OpenType `BASE` table, in font units, with the `DFLT` script record as the fallback for a script the font does not list. The table is read on the first query and queries allocate nothing; a missing, malformed or truncated table gives `false`. The vertical axis, reference points and device tables are not read.
- Added vertical metrics: `FontFace.HasVerticalMetrics`, `GetVerticalAdvance`, `GetVerticalOriginX` and `GetVerticalOriginY` read `vhea`/`vmtx`, `VORG` and, at a variable font's instance, `VVAR` deltas (advance heights, top side bearings, vertical origins). A font without vertical metrics gets the browsers' fallback: the line's ascent plus descent as the advance, the origin at the ascent and centered horizontally.
- Added vertical shaping: `ShapingOptions.Vertical` turns on GSUB `vert` (`vrt2` and GPOS `vkrn` stay off unless asked for with `Features`, as in HarfBuzz), turns off the horizontal-text features (`kern`, `curs`, `dist` and, in the simple scripts, `liga`, `clig`, `calt`, `rclt`), and gives every glyph a zero `XAdvance`, a negative `YAdvance` (new on `ShapedGlyph`, `CodePointGlyph`, `ShapedCluster` and `ShapedClusterRange`; 0 in horizontal runs) and offsets measured from the vertical origin, through `ShapeRun`, the reusable `ShapedRun`, `ShapeCodePoints` and `FontFallbackChain`. A warmed-up vertical run allocates nothing. `ShapedGlyph` and `CodePointGlyph` gain a constructor with the vertical advance. Documentation: `docs/vertical.md`, including the measured differences from HarfBuzz.
- Added `UnicodeProperties.GetVerticalOrientation` and the `VerticalOrientation` enum: the UAX #50 Vertical_Orientation property (U, R, Tu, Tr) from the Unicode 17.0.0 data, to split a mixed run into upright and sideways pieces.
- `WithVariations` now applies `VVAR` to the vertical metrics.
- Language tags `ja` and `ko` now select the font's `JAN ` and `KOR ` language systems (OpenType language system tag registry), which changes horizontal `locl` substitutions for those languages in fonts that have them.

## [1.7.0] - 2026-12-05

- Added `FontFace.GetGlyphBounds`, which gives a glyph's tight ink bounds (`GlyphBounds`, in font units) at the face's variation instance, and `FontFace.GetGlyphIntercepts`, which gives the x-intervals where a glyph's ink lies inside a horizontal band (for `text-decoration-skip-ink`). Both work for TrueType (simple and composite), CFF and CFF2 glyphs and need no new outline once the glyph's outline is cached; the span form of `GetGlyphIntercepts` allocates nothing once warm. Documentation: `docs/glyphs.md`.
- Added dictionary word breaking for Thai, Lao, Khmer and Burmese, the scripts written without spaces between words. `LineBreakOptions` (`Dictionary`) with new `TextSegmentation.GetLineBreakOpportunities`, `GetLineBreakOpportunities(text, Span<LineBreakOpportunity>, options)` and `FillLineBreakOpportunities` overloads adds a break opportunity between the words of such a run; `GetWordBoundaries(text, language)`, `FillWordStarts(text, language, starts)` and `GetNextWordBoundary(text, language, index)` add the same word boundaries to UAX #29's. The existing overloads are unchanged. The words come from the ICU project's dictionary word lists (Unicode License v3, credited in THIRD-PARTY-NOTICES.md), kept as about 540 KB of embedded data, and the cut is the one that leaves the least text outside a word. Filling is allocation-free once the lists are loaded and takes time linear in the text. Method, data and known differences in docs/segmentation.md.
- Added `TextSegmentation.GetPhraseBoundaries(text, language)` and `FillPhraseStarts(text, language, starts)`: Japanese phrase boundaries (a content word with the particles and auxiliaries attached, the units of CSS Text 4 `word-break: auto-phrase`). For a `ja` language the boundaries inside runs of kana, ideographs and East Asian punctuation come from a small integer linear model trained on the bunsetsu labels of UD Japanese-GSD (CC BY-SA 4.0; about 10 KB of weights, no allocation, linear time); everywhere else, and for any other language, they are the UAX #29 word boundaries. Held-out boundary F1 on the corpus is 0.98, and the output agrees with BudouX on real text at F1 0.92 to 0.95. Method, data and limits in `docs/segmentation.md`; training code in `tools/phrases/`. `LineBreakOptions.Phrases` and `Language` make the line-break overloads keep, inside Japanese runs, only the opportunities that are phrase starts (CSS Text 4 `word-break: auto-phrase`); they combine with `Dictionary`, and without a `ja` language the result is unchanged. For other languages the phrase methods return the word boundaries of `GetWordBoundaries(text, language)`.

## [1.7.0-preview.4] - 2026-12-05

- Prerelease of 1.7.0, with the changes listed under 1.7.0.

## [1.6.0] - 2026-12-03

- Added font building: `FontBuilder` makes an OpenType font with CFF outlines from glyph outlines, advances, a caller-supplied code point to glyph map, ligature sequences (a run of code points to one glyph, through a GSUB lookup under `ccmp` and `rlig`, which browsers apply even when `font-variant-ligatures: none` or `letter-spacing` is set) and optional vertical metrics (`vhea`, `vmtx`, `VORG`). `GlyphOutlineBuilder` creates `GlyphOutline` values from path segments.
- Added `FontSubsetter`: cuts a TrueType or OpenType-CFF font to a set of glyphs, renumbers them, and replaces the character map with the caller's mapping (or keeps the font's own entries for the kept glyphs). Hinting programs are kept. Malformed input raises `FontFormatException`.
- Added `WebFont.ToWoff2` and `WebFont.ToWoff`: pack any single sfnt into WOFF 2.0 (Brotli) or WOFF 1.0. Output is deterministic.
- Added the `subset` fuzz target and `tools/WebFontCheck`, which loads built, subset and packed fonts in a headless browser and checks them against OneFont's own reading, and opens them with fontTools.
- Documentation: `docs/building.md`. Reading WOFF and WOFF2 fonts is still not supported.

## [1.5.1] - 2026-12-02

- Fixed CFF2 fonts whose FDSelect uses format 4 failing to load with "Unknown FDSelect format"; they now read like their format 3 equivalents.
- Fixed shaping time on long runs that a lookup grows: inserting or deleting a glyph moved the whole rest of the run, so a 100,000-character run through a lookup that doubles it each pass took minutes. The run buffer now keeps a gap at the point being edited, and the same run shapes in well under a second. Output is unchanged.
- Fixed `MVAR` `hasc`, `hdsc` and `hlgp` not reaching `FontMetrics` at a variable instance when the font asks for its typographic metrics: the deltas now apply to both the `hhea` and the OS/2 typographic values. The tags `tasc`, `tdsc` and `tlgp`, which are not in the specification, are no longer read.
- Fixed a cursive attachment lookup with the RightToLeft flag ignoring it: the last glyph of the chain now stays on the baseline.
- Fixed glyphs the font's GDEF classes as marks keeping their `hmtx` advance in the generic and Arabic shapers; they now have none after positioning, so a mark's attachment is computed from a zero advance.
- Fixed a contextual lookup whose first record grows the run: a later record's sequence index counted the old run and landed on the wrong glyph. Indices now count through the run as it is.
- Fixed lookups with a mark attachment type in a font that has no GDEF table not skipping marks.
- Documentation: the fallback chain holds at most 32 faces (the README and `docs/shaping.md` say so).

## [1.5.0] - 2026-12-02

- Added variable fonts. `FontFace.WithVariations(params ReadOnlySpan<FontVariation>)` (and an overload taking tag and value pairs), `WithNamedInstance(int)` / `WithNamedInstance(string)` return a face whose outlines, advances, left side bearings, metrics and shaping come from the chosen instance; `IsVariable`, `Axes` (`FontAxis`), `NamedInstances` (`FontNamedInstance`), `Variations` and `GetNormalizedCoordinates()` describe it. `FontVariation` (`Tag`, `Value`) has `Weight`, `Width`, `Italic`, `Slant` and `OpticalSize` for the CSS properties that map to registered axes. Values are clamped to the axis range, unknown tags are ignored, and a call that gives the default instance returns the same face, so existing results do not change. Read: `fvar`, `avar` (version 1 maps), `gvar` (shared and private points, intermediate regions, IUP, composite offsets, phantom points), `HVAR` (advances and bearings; phantom points without it), `MVAR`, GPOS variation indices in value records and anchors, `FeatureVariations` in GSUB and GPOS, and CFF2 outlines with `blend` and `vsindex`. Not applied: `avar` version 2, `cvar` and hinting, `VVAR`, GDEF caret variations, `STAT`, and `FeatureVariations` conditions other than axis ranges. Details in docs/shaping.md.
- CFF2 fonts now load (they raised `FontFormatException` before).
- Fixed GPOS device offsets in pair positioning format 1 being read from the wrong table; they are read from the pair set (only variation-index deltas depend on them).
- Added the `variation` fuzz target (hostile variable fonts at arbitrary axis values).
- Added `ShapingOptions.Script`: an OpenType script tag that forces the script of the whole run (for example `arab` for a run of digits). It is used by `ShapeRun` on faces and fallback chains and by `ShapeCodePoints`; 0, the default, works the script out from the text as before.
- Fixed Chinese language tags (`zh`, `zh-CN`, `zh-TW`, `zh-HK`, `zh-Hans`, `zh-Hant`, `zh-Bopo`): they now select the `ZHS`, `ZHT`, `ZHH` and `ZHP` language systems, so a CJK font's Chinese `locl` applies. Ideographs, kana and Hangul are now shaped under the `hani`, `kana` and `hang` script tables, which is where those language systems live.
- Fixed Myanmar shaping to follow Microsoft's Myanmar script document: a kinzi goes directly after the base consonant instead of the front of the cluster; a kinzi with no consonant after it gets a dotted circle; medial ra goes behind the pre-base vowel (the vowel comes first); a medial consonant after a vowel sign starts a new cluster with a dotted circle; ZWJ and ZWNJ end a cluster, so a vowel after one is a cluster of its own.
- Documentation: `docs/shaping.md` describes the word and sentence boundary API, and its `ShapedRun` section names `GlyphStart` (it said `FirstGlyph`). The package description mentions word and sentence boundaries. Package validation is set in one place.

## [1.4.0] - 2026-11-05

- Added UAX #29 word and sentence boundaries to `TextSegmentation`, next to the grapheme API: `GetWordBoundaries`, `FillWordStarts` and `GetNextWordBoundary` (section 4), and `GetSentenceBoundaries`, `FillSentenceStarts` and `GetNextSentenceBoundary` (section 5). They follow the default rules with no tailoring on the Unicode 17.0.0 data, and `WordBreakTest.txt` and `SentenceBreakTest.txt` of that release pass in full. Both walk the text once, in time linear in its length.
- The table generator now also produces the Word_Break and Sentence_Break tables and copies the two new conformance files; it records the SHA-256 of its inputs in the generated file.
- Existing behaviour and output are unchanged.
- Package validation against the last published version (1.3.0) runs on every pack.

## [1.3.0] - 2026-10-24

- Added a `TextShaping.ShapeCodePoints` overload that fills a reusable `CodePointRun` (`Count`, `Glyphs`, indexer) instead of a `List<CodePointGlyph>`: the same glyphs and carried script, no allocation per call once the run has grown. The list overload gives identical output and now shares the code.

## [1.2.0] - 2026-10-24

- Added `TextShaping.ShapeCodePoints`: shapes a run given as code points with caller-supplied cluster values and a script carried from run to run (`ref uint script`), so digits and spaces after Arabic take the Arabic script. It returns `CodePointGlyph` values in the shaper's own order, each with its code point and cluster.
- Added `ShapedRun.Origins` (`ShapedGlyphOrigin`): for every glyph of a run the first code point it stands for, its cluster offset and its position in the shaper's order before clusters were put in logical order.
- Added code point bidi: `TextShaping.ResolveBidiLevels` (keeps the rule X9 marker `TextShaping.BidiRemoved` instead of filling it) and `TextShaping.ResetTrailingWhitespace` (rule L1 per line). `GetVisualOrder(levels, order)` accepts levels with the marker and returns how many characters are shown.
- Added `TextSegmentation.IsEastAsianWide`, `FillLineBreakOpportunities` and `FillGraphemeStarts` (one byte per UTF-16 offset), and `UnicodeProperties.GetJoiningKind` / `IsSyllableScript`.
- Added `FontFace.GetTable` and `HasTable`: the raw bytes of any table (`COLR`, `CPAL`, `vhea`, `vmtx`, `VORG`, `fpgm`, `prep`, `cvt ` and so on).
- Existing behaviour and output are unchanged; the 1.0.0 digests still match.

## [1.1.0] - 2026-10-24

- Added `ShapedRun`, `ShapedClusterRange` and the `TextShaping.ShapeRun(text, face, result, ...)` and `FontFallbackChain.ShapeRun(text, result, ...)` overloads: the same clusters and glyphs as the list API in flat, reusable arrays, with no allocation per call once warm. The list API is built on the same path and allocates under a third as much as before (about 75 bytes per character instead of about 270 for Latin).
- Shaping reuses glyph buffers, lookup engines and syllable work arrays per thread, and `ShapingOptions` caches its feature set. Output is unchanged: the tests compare against digests made by 1.0.0.
- Added buffer overloads `TextShaping.GetBidiLevels(text, direction, levels, out paragraphLevel)`, `TextShaping.GetVisualOrder(levels, order)` and `TextSegmentation.GetLineBreakOpportunities(text, opportunities)`.

## [1.0.0] - 2026-10-23

- First version. Fonts: TrueType, OpenType with CFF outlines, TrueType Collections. Shaping: GSUB and GPOS with every lookup type and flag; Arabic, Indic, Universal Shaping Engine, Thai and Lao shapers. Unicode 17: bidi levels and order (UAX #9), line break opportunities (UAX #14), grapheme boundaries (UAX #29). Font fallback chain. Glyph outlines through a sink.
- `TextShaping.ShapeRun` returns clusters that start at offset 0 and follow each other to the end of the text, even when the shaper drops characters (a joiner before an Indic letter).

[1.9.0]: https://github.com/recursive-ai-oss/onefont-csharp/releases/tag/v1.9.0
[1.8.0]: https://github.com/recursive-ai-oss/onefont-csharp/releases/tag/v1.8.0
[1.7.0]: https://github.com/recursive-ai-oss/onefont-csharp/releases/tag/v1.7.0
[1.7.0-preview.4]: https://github.com/recursive-ai-oss/onefont-csharp/releases/tag/v1.7.0-preview.4
[1.6.0]: https://github.com/recursive-ai-oss/onefont-csharp/releases/tag/v1.6.0
[1.5.1]: https://github.com/recursive-ai-oss/onefont-csharp/releases/tag/v1.5.1
[1.5.0]: https://github.com/recursive-ai-oss/onefont-csharp/releases/tag/v1.5.0
[1.4.0]: https://github.com/recursive-ai-oss/onefont-csharp/releases/tag/v1.4.0
[1.3.0]: https://github.com/recursive-ai-oss/onefont-csharp/releases/tag/v1.3.0
[1.2.0]: https://github.com/recursive-ai-oss/onefont-csharp/releases/tag/v1.2.0
[1.1.0]: https://github.com/recursive-ai-oss/onefont-csharp/releases/tag/v1.1.0
[1.0.0]: https://github.com/recursive-ai-oss/onefont-csharp/releases/tag/v1.0.0
