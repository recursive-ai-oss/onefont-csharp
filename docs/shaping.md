# Shaping, bidi and segmentation: what OneFont does

This page describes behavior that goes beyond the API docs: which tables are read, in what order features run, the limits that protect against hostile fonts, and where the output deliberately differs from SixLabors.Fonts 2.1.3, which the tests use as a black-box reference through its public API.

## Shaping

Code points go through the font's character map, then GSUB substitutions, then GPOS positioning. A face with a `morx` table takes another path (see "Fonts with a morx table"). The result is a run of glyphs with advances and offsets in font design units.

- **Tables.** `GDEF` glyph classes, mark attachment classes and mark glyph sets. `GSUB` lookup types 1 single, 2 multiple, 3 alternate, 4 ligature, 5 context, 6 chained context (all three formats of each), 7 extension and 8 reverse chaining single. `GPOS` types 1 single, 2 pair (formats 1 and 2), 3 cursive, 4 mark-to-base, 5 mark-to-ligature, 6 mark-to-mark, 7 context, 8 chained context and 9 extension. All lookup flags apply: ignore base glyphs, ligatures and marks, mark attachment type, and mark filtering sets (a filtering set wins over an attachment type). Device tables that depend on the pixel size are skipped, since outlines are unhinted. Variation-index tables inside value records and anchors add the instance of a variable font (see "Variable fonts"). What a mark attaches to is found apart from the ignore flags (see "Mark attachment").
- **Lookup order.** Lookups of the enabled features run in lookup-list order, as the OpenType specification says, in two stages: `ccmp` and `locl` first, then everything else. So `smcp` on `fi` changes the letters to small capitals before `liga` looks for a ligature, and no ligature forms. SixLabors.Fonts ligates first.
- **Script and language.** Each stretch of one script (spaces, digits and punctuation join the stretch they are in; combining marks follow their base; nothing substitutes or kerns across a change of script) is shaped with that script's feature set, falling back to `DFLT`, `dflt`, then `latn` when the font lacks the script. `ShapingOptions.Language` (a BCP 47 tag such as `sr`, `ro`, `tr`, or an OpenType language tag in capitals such as `SRB`) picks the font's language system for the script; a language the font does not have uses the script's default. Chinese tags select the registry's Chinese language systems: `zh` and `zh-Hans`/`zh-CN`/`zh-SG` give `ZHS`, `zh-Hant`/`zh-TW`/`zh-MO` give `ZHT`, `zh-HK` and `zh-Hant-HK` give `ZHH`, and `zh-Bopo` or a `pinyin`/`wadegile` variant gives `ZHP`; a run of ideographs, kana or Hangul is shaped under the `hani`, `kana` or `hang` script table, where a CJK font keeps those language systems. `ShapingOptions.Script` (an OpenType script tag, 0 by default) forces the script of the whole run instead of working it out from the characters, so `123` with `arab` gets the Arabic digit behaviour.
- **Features.** Vertical runs (`ShapingOptions.Vertical`) have their own defaults, in docs/vertical.md. The defaults for horizontal text are `ccmp`, `locl`, `rlig`, `liga`, `clig`, `calt`, `rclt`, `kern`, `mark`, `mkmk`, `curs` and `dist`. `ShapingOptions.Features` takes `FontFeature` settings in order, later ones replacing earlier ones: `FontFeature.On("smcp")`, `FontFeature.Off("liga")`, or a value (`new FontFeature("salt", 2)` picks the second alternate; a value past the font's alternates leaves the glyph alone). `Kerning = KerningMode.None` is the same as `Off("kern")`, and an explicit `kern` setting wins over it. A tag the font does not have does nothing. A feature outside the default stages (`smcp`, `onum`, `dlig`, `ss01`...) runs in the second stage with the defaults.
- **Marks.** A mark is placed from the anchors of the font's `mark` and `mkmk` lookups: on the base, on a ligature's component, or on the mark before it. In the generic and Arabic shapers a glyph classed as a mark (by the font's GDEF table, or, in a font with no GDEF glyph classes, by the Unicode general category Mn, Mc or Me of its character: U+0670 is a mark in either case) has no advance after positioning, whatever its `hmtx` says (Microsoft's Universal Shaping Engine document states the same rule for glyphs classed as marks); a font that wants a spacing glyph classes it as a base. The Indic, Universal Shaping Engine and Thai shapers leave mark advances as the font and their own features set them. A font whose GDEF table classes glyphs but leaves one unclassified keeps that glyph's advance. A combining sequence the font composes through `ccmp` is substituted before positioning. Kerning does not cross a change of direction.
- **Lookup flags.** Every flag of OpenType's LookupFlag is honoured. In a font with no GDEF table a lookup with a mark attachment type skips every mark (no mark belongs to a class), and the mark filtering set bit names nothing, so it skips none. A cursive attachment lookup with the RightToLeft flag keeps the last glyph of the chain on the baseline and moves the earlier ones; without it the first stays. In a right-to-left run a cursive connection sets the later glyph's advance to its entry anchor's x and moves the earlier glyph left by its exit anchor's x, shortening that glyph's advance by the same amount, so a glyph in the middle of a chain ends with entry less exit as its advance and minus its exit as its x offset; the anchors meet either way, and this is how the shift is booked in the reference. The `dist` feature is on by default for every script the generic, Arabic and Thai shapers handle (the Indic and USE shapers already had it), because fonts such as Nastaliq put their word-spacing adjustments there. The records of a contextual lookup run in order, each on the run as the earlier ones left it: after a record has inserted or deleted glyphs, a later record's sequence index counts again from the start of the match through the glyphs the run has now.
- **Mark attachment.** The ignore flags (base glyphs, ligatures, marks) say which glyphs a lookup passes over when it matches a sequence; they do not move a mark onto an earlier letter. Mark-to-base and mark-to-ligature attach to the closest preceding glyph that is not a mark. Mark-to-mark attaches to the closest preceding glyph that the mark filtering set or mark attachment type does not leave out, and only if that glyph is a mark (GDEF class 3, or a combining mark in a font without glyph classes). A default ignorable character that the flags skip is passed over in both searches. Cursive attachment follows all the flags.
- **Clusters.** `ShapedCluster` covers the characters from its `Start` to the next cluster. A ligature is one cluster for several characters. A base and its combining marks, and the glyphs of one character the font splits into several, share one cluster, as grapheme clusters do. A zero width non-joiner, a zero width space and a soft hyphen are not shaped as part of a run by a caller that splits runs there (see below), so nothing ligates or kerns across them.
- **Variation selectors in ligatures.** A ligature matches across a variation selector (U+FE00 to U+FE0F, U+E0100 to U+E01EF) that it does not list as a component, and the selector goes into the ligature. A ligature that lists the selector matches it as written.
- **Limits.** Fonts are untrusted. Every read is bounds-checked and a subtable that cannot be read is skipped. Shaping does not throw on damaged layout tables; a damaged GSUB, GPOS or GDEF header means the table is ignored, as if the font had none; damaged glyph data raises `FontFormatException` when an outline is read. A table that exhausts a budget applies no further lookups, and the run keeps what it has. A *run* is one stretch of one script in one face (syllable shapers cut long ones into pieces of about 2,048 glyphs); a *call* is one `ShapeRun` or `ShapeCodePoints`.

  | Bound | Value |
  |---|---|
  | Subtable attempts of one table (GSUB or GPOS, counted apart) on one run | 65,536 + (1,024 + the lookups in the plan, at most 2,048) per character, at most the larger of 2^26 and 128 per character |
  | Other work of one table on one run (below) | the same amount, counted apart |
  | Subtable attempts of one table in one call, all runs together | 256 per character, and never less than 2^26 |
  | Other work of one table in one call | 128 per character, and never less than 2^26 |
  | Glyphs walked over by one table's lookups in one call (each lookup costs the run's glyphs plus 8, and 4 more for each mark it looks up in a mark filtering set or attachment class) | 384 per character, and never less than 2^28 |
  | Glyphs one run may grow to | 8 per character plus 256 |
  | Glyphs one call may add | 7 per character plus 256, at most the larger of 2^20 and twice the text length |
  | Nesting of context lookups | 6 |
  | Lookups one plan runs per table (the lowest indices) | 8,192 |
  | Lookup indices read from feature tables for one plan | 2^18 |
  | Feature variation records and conditions read | 65,536; past it no features are substituted |
  | Subtables listed by the lookups of one table | 2^18; lookups past it, by index, are not applied |
  | Glyphs in one syllable that is still reordered | 256 |
  | `morx` work on one run | 65,536 + 1,024 per glyph the run starts with, at most the larger of 2^26 and 288 per character |
  | `morx` work in one call, all runs together | 288 per character, and never less than 2^26 |
  | `morx` subtables, and feature entries, read | 4,096 each |
  | `kerx` or Apple `kern` work on one run, and in one call | as for `morx`, counted apart |
  | `kerx` or Apple `kern` subtables read | 4,096 |
  | Combining marks of one letter that are reordered on a `morx` face | 32; a longer row stays as typed |

  `morx` work is one unit for each transition of a state machine (also one that stays on its glyph), each glyph a noncontextual subtable looks at, each ligature action, each glyph rearranged or inserted, and each subtable considered, and each feature entry of a chain. Turning the run round for a subtable of the other direction costs one for every two glyphs (not needed for noncontextual subtables, which work in either order); each glyph record moved to open room for an insertion costs one; moving records to reorder or merge costs a fraction of that. When it is used up, the remaining machines do not run. The growth limits above hold for `morx` insertions; an insertion past them is left out. `kerx` and `kern` work is one unit for each subtable considered (also one for the other direction, which does not run), each glyph of a pair subtable, each transition of a state machine and each value taken from a list; when it is used up, the remaining subtables do not run.

  A subtable tried is one attempt. A subtable that fails to read counts as 2,048, one of a type the engine cannot use as 1. A lookup passed over because no subtable can start at the glyph counts its subtables against the run and 1 against the call. A subtable passed over because it cannot start at the glyph counts 1 against the run and an eighth against the call. Other work, in units: four ligature entries or components compared, one; four glyphs of a context rule compared, one; each context rule or lookup record past the 64th, one; four ignored glyphs stepped over at once, one; four glyphs a multiple substitution reads, one; 64 glyph records moved by an edit, one; sixteen regions of a variation delta, one (a delta over more than 64 regions is summed once and remembered, and counts one). Questions a syllable shaper asks the font (would this feature change these two glyphs) are charged to the GSUB call sum. Inserting and deleting glyphs inside a run costs time in proportion to the distance from the previous edit, not to the length of the run.

Not done: canonical reordering and composition of combining marks (a mark sequence is shaped as typed; the font's own `ccmp` handles the compositions it has), contour-point anchors, feature ranges inside a string, and the `mort` and `trak` tables.

The paragraph-level work around the shaper (splitting a paragraph into runs of one direction, dropping format characters, ending a run at a zero width non-joiner, zero width space or soft hyphen, carrying the script from run to run) belongs to the caller. `tests/OneFont.Tests/MiniLayout.cs` is a short, complete example.

What a font can ask for by pointing at the same bytes many times is also bounded:

| Bound | Value | Above it |
|---|---|---|
| Glyph program work for shaping, per face or instance (charstring operators, outline and `gvar` points, variation regions of advances and vertical metrics) | 2^26 (67 million) | glyphs not yet worked out keep the default advance and have no box (side bearings are counted apart, up to the same value) |
| `gvar` work for one outline, composite components included (points per tuple applied, axes per tuple read) | 4 million | the glyph is invalid (`FontFormatException`) |
| Path segments of cached outlines, per face or instance | 2^21 | the cache is emptied and filled again |
| GPOS deltas over variation rows of more than 64 regions, per shaping call | 2^26 regions summed | further rows not already remembered give no delta |
| Bytes of different name strings decoded | 8 times the `name` table plus 64 KiB | further names are absent |
| Bytes of CFF font and private dictionaries parsed | 2 times the table plus 64 KiB | the font is invalid |
| Bytes of glyphs, charstrings, dictionaries and subroutines `FontSubsetter` copies | 8 times their table plus 64 KiB | `FontFormatException` |
| Total size of the tables `WebFont` packs | twice the file plus 64 KiB | `FontFormatException` |

A glyph is worked out once, a damaged one too. A CFF `roll` counts one operator for each value it moves, and a CFF2 blend that asks for region scalars one for each region.

## Fonts with a morx table

A face with a `morx` table (version 2 or 3) that has at least one readable subtable is shaped through it, also when it has `GSUB`, as macOS does; `GSUB` is then not used. Faces without one are shaped as described above. This holds on every platform. The reference is Apple's TrueType Reference Manual, and for what it leaves open the behavior of CoreText, observed as a black box on fonts built for the purpose.

- **Text reaches the table as typed**, but for the marks of Arabic and Hebrew letters (below). No script shaper splits, reorders or adds characters first: there is no Thai or Lao SARA AM split, no Indic or Universal Shaping Engine reordering, and no dotted circle. Right-to-left mirroring still applies.
- **Arabic marks.** The marks that follow a letter are put in canonical order; a hamza or madda is composed with its letter (U+0622-U+0626, U+06C0, U+06C2, U+06D3) if no mark of its combining class stands before it, and when the font lacks the composed letter the marks stay as typed; then, as in UAX #53, shadda goes first and the modifier combining marks that begin the run of class 220, and that of class 230, go ahead of it.
- **Hebrew points.** When a letter's marks include a point, they are ordered: shin dot, sin dot, dagesh, rafe, holam, hataf segol, hataf patah, hataf qamats, tsere, segol, patah, qamats (and qamats qatan), sheva, hiriq, qubuts, meteg, then the other marks by combining class. After patah or qamats, a meteg or a mark of class 220 goes before a sheva or hiriq. In a font with neither `GPOS` nor `kerx`, the letter then takes its points, one after another, into the presentation forms of U+FB1D-U+FB4E that the font has.
- **Clusters of moved marks.** A letter whose marks were reordered or composed shares one cluster with them.
- **Subtables.** Rearrangement, contextual, ligature, noncontextual and insertion, with lookup formats 0, 2, 4, 6, 8 and 10. Chains and subtables run in table order. A state machine starts in the start-of-text state.
- **Order.** A subtable walks the glyphs in layout order (left to right on screen, so from the end of a right-to-left run); coverage bit `0x10000000` asks for logical order, and `0x40000000` turns the chosen order round. "Before" and "after" of an insertion, the order of inserted glyphs and the first and last glyph of a rearrangement are those of layout order.
- **Direction.** Bit `0x80000000` marks a subtable for vertical text only, and `0x20000000` one for both directions.
- **Glyph numbers.** A lookup value of 0 means no substitution. `0xFFFF` deletes the glyph; `kerx` and `kern` state machines still see it, in class 2. Other numbers past the font's last glyph can be used by a font to mark a glyph for a later subtable; any that are left when the table is done are removed.
- **At the end of the text** a contextual subtable can still substitute the marked glyph, and nothing else: there is no current glyph to substitute or insert at.
- **Ligatures.** An action marked "last" stores as well. A store deletes the other glyphs popped since the previous store; glyphs between the components stay. A subtable remembers 64 glyphs.
- **Clusters.** A ligature takes the first of its components' characters. Glyphs that a subtable moves past each other share one cluster, and an inserted glyph joins the cluster of the glyph it was inserted at, so clusters never run backwards. CoreText reports each moved or inserted glyph's own character index.
- **Features.** `ShapingOptions.Features` are turned into the feature type and selector pairs of Apple's Font Feature Registry, and each chain's feature entries turn subtables on or off, later entries taking precedence; without settings the chain's default flags apply. Turning off a nonexclusive feature asks for its "off" selector; turning off an exclusive one asks for the default selector the `feat` table names. Tags that have a pair: `rlig liga dlig clig hlig vert vrt2 tnum pnum sups subs ordn sinf afrc frac zero mgrk trad smpl jp78 jp83 jp90 expt jp04 hojo nlck tnam onum lnum pwid fwid hwid twid qwid palt halt ruby ital case cpsp ss01`-`ss20 calt swsh cswh smcp pcap c2sc c2pc`. Other tags do nothing. A vertical run asks for vertical substitution unless `vert` or `vrt2` is turned off.
- **Positioning with `kerx`.** A face with a `kerx` table is positioned by it, and not by `GPOS` or a `kern` table. Subtables run in order; vertical ones apply to vertical runs only. Formats: 0, 2 and 6 (pairs; a deleted glyph is passed over), 1 (a state table that gives a stack of glyphs their values) and 4 (a state table that attaches a glyph to a marked one, by `ankr` anchor points or by coordinates; attachment by outline points is not applied, and attachments are placed in horizontal runs only). Cross-stream values accumulate until reset. Subtables with variation tuples are not read.
- **Positioning with Apple's `kern`.** Without `kerx`, a version 1.0 `kern` table applies when `GPOS` does not kern: formats 0, 1, 2 and 3, as above.
- **Other positioning.** `GPOS` and the version 0 `kern` table apply as for any face. On a face `GPOS` does not position, marks keep the advances the font gives them.
- **`Kerning = KerningMode.None`** leaves kerning values out; attachments and cross-stream shifts still apply.

Known differences from CoreText:

- It ignores a noncontextual lookup of format 10, which is applied here, and stops an insertion that keeps feeding itself at another length.
- It kerns when asked not to (`KerningMode.None`).
- It reads the `prop` table and does not kern across some marks (in Baghdad, beside a letter whose neighbor carries a vowel).
- In a font with no anchor positioning it centers marks over their letters itself, and does not kern a mark against the glyph to its right.
- It composes other letters with their marks too (such as `e` and U+0301 into U+00E9); only the Arabic and Hebrew compositions above are made here.
- A tone mark on its own in Sathu, Ayuthaya, Krungthep and Silom gives its line a width in CoreText, and none here.
- In Mishafi, a few marks inside a long ligature take another form.
- A repeated hamza or other modifier mark around a vowel is ordered differently.

## Shaping many runs without allocating

`TextShaping.ShapeRun` and `FontFallbackChain.ShapeRun` return a list of `ShapedCluster` objects: one object per cluster, with its glyphs. That is convenient and costs about 75 bytes per character (1.0.0 spent about 270). A caller that shapes thousands of runs (a paragraph engine, a table of cells) can pass a `ShapedRun` instead:

```csharp
var run = new ShapedRun();                       // keep it; its arrays grow once and are reused
TextShaping.ShapeRun(text, face, run, rightToLeft: false, options);
foreach (ShapedClusterRange cluster in run.Clusters)
{
    ReadOnlySpan<ShapedGlyph> glyphs = run.GlyphsOf(cluster);
    // cluster.Start, Length, FaceIndex, Advance, HasMissingGlyph
}
```

- **Same values.** Cluster `i` of the `ShapedRun` has the start, length, face, advance, missing-glyph flag and glyphs of cluster `i` of the list. The glyphs of all clusters sit in `run.Glyphs`, cluster after cluster in logical order, and `GlyphStart` and `GlyphCount` say which belong to a cluster. A cluster the shaper dropped every character of has `GlyphCount` 0.
- **Replaced on every call.** The call clears the result first and, if it throws `FontFormatException`, leaves it empty. The spans are valid until the next call with the same `ShapedRun`. A `ShapedRun` belongs to one thread at a time; any number of threads may shape concurrently, each with its own.
- **Nothing per call.** Once the result and the calling thread have warmed up, the call allocates no managed memory for Latin, Arabic or Indic text, with or without options and through a fallback chain. The shaper keeps a little state per thread (glyph buffers, the lookup engines, the sort space for cluster order); it is trimmed when a run grows it past 16,384 glyphs, so one huge run does not pin memory in an idle thread. The 1.0 list is built from the same path, so it allocates only the cluster objects, one shared glyph array and the list.
- **Options.** A `ShapingOptions` object caches the feature set built from its settings and rebuilds it when `Kerning` or `Features` change, so reusing one object across calls costs nothing; a new object per call costs one small allocation if it has settings.
- **Beside it.** `TextShaping.GetBidiLevels(text, direction, levels, out paragraphLevel)`, `GetVisualOrder(levels, order)` and `TextSegmentation.GetLineBreakOpportunities(text, opportunities)` fill buffers the caller owns.

`tests/OneFont.Tests/ShapedRunTests.cs` checks both forms against digests made by the 1.0.0 build over every test face and a fixed corpus, so a change to either path that moves a glyph, advance, offset or cluster boundary fails.

## Direction and right-to-left text

`TextShaping.GetBidiLevels` runs the Unicode Bidirectional Algorithm (UAX #9, Unicode 17 data) on one paragraph; the official `BidiTest.txt` and `BidiCharacterTest.txt` pass in full and are committed as test data. `TextDirection.Auto` takes the paragraph direction from the first strong character and falls back to left to right; `LeftToRight` and `RightToLeft` force the paragraph level, and the algorithm still reorders embedded runs of the other direction. `GetVisualOrder` applies rule L2 to levels per character or per cluster. Brackets are mirrored by the shaper (rule L4 and bracket pairs, rule N0), by code point, or through the font's `rtlm` feature when it has one. Explicit embeddings, overrides and isolates up to depth 125 are honored. Embedding depth is bounded at 125 and the bracket stack at 63, as the algorithm says, and hostile text lays out in time linear in its length.

### Arabic and Hebrew

Arabic, Syriac and N'Ko go through a joining shaper. Each letter's form comes from the Joining_Type of its neighbours (transparent marks and ZWJ/ZWNJ are looked through or break the join as Unicode says), and the form features run in this order: `ccmp`, `locl`, `rtlm`; then `isol`, `fina`, `fin2`, `fin3`, `medi`, `med2`, `init` (each only on the letters of its form); then `rlig`; then `calt`; then `liga`, `clig`, `rclt`, `mset`; and `kern`, `mark`, `mkmk`, `curs` for positioning. Lam-alef and other ligatures come from the font's lookups, so a font without them gets plain joined forms. Digits after Arabic text pick up the Arabic script's lookups. Syriac Alaph forms (`fin2`, `fin3`, `med2` selection) are not implemented. Cursive attachment in right-to-left runs is implemented but no test font has `curs`, so it is untested.

Hebrew needs no joining: the generic shaper and the bidirectional algorithm place the letters, and points and cantillation marks attach through the font's `mark` and `mkmk` lookups.

A right-to-left run is shaped in logical order with offsets given for display order. The caller reverses the glyphs of the run (and of each cluster) when it reorders a line; `MiniLayout` shows how.

Agreement with SixLabors.Fonts 2.1.3 is tested on a merged Noto Sans / Noto Sans Arabic / Noto Sans Hebrew subset: glyph ids are equal and glyph origins agree to 0.01 px except in these deliberate cases.

- **Kerning across Hebrew points.** The font's kern lookup ignores marks, so we kern the letters on either side of a point; SixLabors.Fonts does not. Up to 2 px at 40 px; identical with kerning off.
- **The space after a Hebrew letter** across a change of direction is 10 font units wider in SixLabors.Fonts; we use the font's advance.
- **Direction controls.** SixLabors.Fonts gives embedding, isolate and override controls a 0.6 em advance each; we give them none. Glyph ids still agree.
- **Forced direction.** With a forced left-to-right direction SixLabors.Fonts does no reordering at all, and with right-to-left it reverses the whole line. We apply UAX #9 with the paragraph level forced.
- **Fallback faces.** With a fallback face SixLabors.Fonts applies the primary font's GDEF and GPOS to fallback glyph ids. `FontFallbackChain` shapes each face with its own tables.

## Complex scripts: Indic, Southeast Asian and the Universal Shaping Engine

Three shapers are chosen by the script of a run. Script tags and the character properties come from generated Unicode tables (`tools/gen_unicode_tables.py`, Unicode 17.0.0: Script, Indic_Syllabic_Category, Indic_Positional_Category and the canonical two-part decompositions).

- **Indic shaper:** Devanagari, Bengali, Gurmukhi, Gujarati, Oriya, Tamil, Telugu, Kannada and Malayalam, following Microsoft's Indic script-development documents (the v2 tags `dev2`, `bng2`... first, then the v1 tags). Text is cut into syllables, split vowels are decomposed, the base consonant is found, a reph is moved, pre-base matras go to the front, and features run in the documented order: `locl`, `ccmp`, then `nukt`, `akhn`, `rphf`, `rkrf`, `pref`, `blwf`, `abvf`, `half`, `pstf`, `vatu`, `cjct`, then `init`, `pres`, `abvs`, `blws`, `psts`, `haln`, `dist`, `abvm`, `blwm` with the default positioning features. A mark with no base gets a dotted circle (U+25CC) as its base.
- **Universal Shaping Engine shaper:** Khmer, Myanmar, Sinhala, Tibetan, Balinese, Javanese and the other scripts of the USE list, from the USE specification, with Khmer and Myanmar specifics: coeng + ro, pre-base vowels and medials, the Khmer split vowels, kinzi and stacked consonants. Myanmar follows Microsoft's Myanmar script document for cluster shape and order: a kinzi goes directly after the base, medial ra goes just before the base behind the pre-base vowel, a kinzi with no base after it gets a dotted circle as its base, a medial consonant that follows a vowel sign starts a new (broken) cluster with a dotted circle, and ZWJ and ZWNJ are the last item of their cluster, so a vowel after one is shaped as a cluster of its own. As for every script, the joiner glyphs themselves are not part of the output.
- **Thai and Lao:** SARA AM (U+0E33, U+0EB3) is split into NIKHAHIT and SARA AA, and the nikhahit moves in front of the tone mark that precedes it, as the Thai script document says.
- **Limits.** A syllable is cut after 48 glyphs; runs over 4,096 glyphs are shaped in pieces of 2,048 glyphs cut at syllable boundaries, so the cost is linear.
- **Choices that follow the documents, not the reference.** ZWJ and ZWNJ are never skipped by lookup flags; their glyphs are removed before positioning. ZWJ after a consonant and halant asks for the half form, ZWNJ denies it. A reph forms only when the font's `rphf` changes Ra + halant. Malayalam needs a ZWJ for a reph. The base consonant is found with probes of the font's `pref`, `blwf` and `pstf` lookups. A syllable's characters share one cluster value.

### Agreement with SixLabors.Fonts

Checked through its public API with 17 Noto subsets (`tests/testdata/fonts/Noto*-Subset-Regular.ttf`) on 1,042 cases (`tests/testdata/complex/*.txt`). Glyph ids must be equal and glyph origins within 0.01 font units. The reference throws on 26 of the cases; those are not compared. Every difference is listed in `tests/testdata/complex/known-differences.txt` with a reason; the test fails if a listed case starts to match or an unlisted one differs.

- **broken-cluster.** A mark without a base: we insert the dotted circle first, in logical order, and the mark follows it (a pre-base matra moves in front of the circle as it would in front of a consonant). The reference puts the circle after the mark.
- **myanmar-reorder.** The reference does no reordering for Myanmar. We follow the Myanmar script document: the pre-base vowel E (U+1031) moves to the start of the cluster and medial Ra (U+103C) to just before the base, so E comes first; a consonant + asat + virama before a consonant is a kinzi, which is placed directly after the base (not at the front, as a reph is) so the font's above-base lookups see base, kinzi, vowel; and a virama joins two consonants into the font's stacked form.
- **tibetan-extra-glyph.** For U+0F40 followed by U+0F73 or U+0F81 we output the consonant with aa, then the vowel sign; the reference appends an extra dotted circle.
- **joiner-kerning.** ZWJ and ZWNJ glyphs are removed after substitution, so pair adjustment sees the neighbors next to each other. Only the character's own unsubstituted cmap glyph (or glyph 0) is removed: a glyph a substitution made stays, with its cluster and advance, even when its first character is one of these (a ligature of ZWJ and the next character, as emoji fonts build family sequences).
- **ignore-marks-pair, below-mark-offset.** Malayalam i/ii: a pair lookup with IgnoreMarks does not apply to a second glyph the GDEF table calls a mark (OpenType lookup flags); the reference applies it. Gujarati u/uu/vocalic r: the font's contextual `dist`/`blwm` single positioning applies in ours and not in the reference.
- **sara-am.** The nikhahit goes in front of the tone mark; the reference leaves them overlapping.
- **kannada-conjunct.** We form the font's conjunct and conjunct + matra ligatures; the reference breaks the ligature.
- **bengali-form, contextual-form, prebase-reorder.** The font's contextual variants or the ordering follow the font's tables and the documents in ours; the reference skips them. Some members were not derived from a rule in the documents, so treat those as unproven and not as known errors of the reference.

A font with the older v1 script tags only is shaped through the v1 tags; the v1-specific behaviors of older engines are not reproduced.

## Callers that split text into runs themselves

A layout that cuts a paragraph into runs by direction, face or style, and keeps its own cluster numbers, uses the code point entry points. They give the same results the clustered API is built on.

- **`TextShaping.ShapeCodePoints(face, codePoints, clusters, output, rightToLeft, options, ref script)`** shapes one run and appends `CodePointGlyph` values (glyph id, the caller's cluster value, the first code point, advance, offsets) in the order the shaper produced them. `script` is the script of the text before the run, as an OpenType script tag, 0 at the start of a paragraph: characters with no script of their own (spaces, digits, punctuation) take it, and it is updated to the script the run ends in. Pass the same variable along the paragraph. With the Noto bidi test subset, `123` after Arabic shapes to glyphs 1853, 2232, 2215, and 18, 19, 20 when the script starts fresh. Values that are not scalar values are shaped as U+FFFD.
- **`TextShaping.ShapeCodePoints(face, codePoints, clusters, result, rightToLeft, options, ref script)`** with a `CodePointRun` as `result` gives exactly the same glyphs and the same carried script, but replaces what `result` held instead of appending, and keeps its array between calls: once it has grown to the longest run, a call allocates nothing. Read `result.Glyphs` (or `result[i]`) before the next call; one `CodePointRun` per thread. If the call throws, `result` is left empty. The list overload shares the same shaping path.
- **`ShapedRun.Origins`** holds, for each glyph of a run shaped by `ShapeRun`, the first code point it stands for, the offset of its cluster and `ShaperIndex`, its position in the shaper's order. Indic shapers move glyphs, and the run lists clusters in logical order; `ShaperIndex` tells where each glyph was before that.
- **Bidi on code points.** `TextShaping.ResolveBidiLevels(codePoints, direction, levels)` returns the paragraph level and writes one level per code point; characters removed by rule X9 (LRE, RLE, LRO, RLO, PDF and boundary neutrals) get `TextShaping.BidiRemoved` (255) where `GetBidiLevels` gives them the previous level. `ResetTrailingWhitespace(codePoints, levels, paragraphLevel)` applies rule L1 to one line (trailing white space and isolate controls, and white space before separators, go back to the paragraph level). `GetVisualOrder(levels, order)` skips removed entries and returns how many characters are shown. Give the shaper the removed characters too, each at the level of the character before it: joiners and tag characters are among them and change what is drawn.
- **Segmentation fills.** `FillLineBreakOpportunities`, `FillGraphemeStarts`, `FillWordStarts` and `FillSentenceStarts` write one byte per UTF-16 offset (`text.Length + 1` entries); `IsEastAsianWide(codePoint)` is the East_Asian_Width Fullwidth, Wide or Halfwidth test.
- **Properties.** `UnicodeProperties.GetJoiningKind` is the Joining_Type; `IsSyllableScript` is true for scripts shaped in reordering syllables (Indic scripts, Khmer, Myanmar, Tibetan and the other Universal Shaping Engine scripts), false for Thai, Lao and everything else.
- **Raw tables.** `FontFace.GetTable("COLR")` gives the bytes of a table as stored, empty when the font has none (`HasTable` tells an empty table from a missing one). The bytes are not validated.

## Line breaking, graphemes, words and sentences

`TextSegmentation.GetLineBreakOpportunities` is the Unicode line breaking algorithm, UAX #14, Unicode 17.0 data, default rules as written, with the small kana of class CJ treated as NS (the annex's strict reading). All of `LineBreakTest.txt`, `GraphemeBreakTest.txt`, `WordBreakTest.txt` and `SentenceBreakTest.txt` pass; the tests read the unmodified files from `tests/testdata/unicode`.

- **What breaks.** After spaces, hyphens and dashes, around the soft hyphen, after the zero width space, between ideographs and kana but not before closing punctuation or small kana, after a solidus before a letter, between emoji sequences and flag pairs but never inside one, and after hard breaks. It does not break in "$1,234.56", "-5.25", "12.5%", inside a word, after an opening bracket or quote even across spaces, before a closing bracket or quote, around the no-break space or the word joiner, or inside a Korean syllable block.
- **Thai, Lao, Khmer, Myanmar.** UAX #14 without dictionaries: their letters are class SA and are treated as letters, so there is an opportunity only at spaces, punctuation and explicit zero width spaces.
- **Grapheme clusters.** `GetGraphemeBoundaries` and `GetGraphemeLength` follow UAX #29 extended grapheme clusters (combining marks, emoji ZWJ sequences and modifiers, flags, Hangul jamo and syllables, Indic conjuncts).
- **Words.** `GetWordBoundaries` is UAX #29 section 4 (rules WB1 to WB999, no tailoring). Letters, digits and the punctuation that joins them stay together ("can't", "3.14"); white space and other symbols are segments of their own. The segments include punctuation and white space, so keep only those holding a letter or digit if you want words. It returns the UTF-16 start of each segment followed by `text.Length` (`[0]` for empty text). It never puts a boundary inside a surrogate pair.
- **Sentences.** `GetSentenceBoundaries` is UAX #29 section 5 (rules SB1 to SB998, no tailoring and no abbreviation list). A sentence ends after its terminator, any closing quotes or brackets, and the white space that follows (it keeps that space), unless the rules read the full stop as part of a number, an initial or a lower-case continuation. The result has the same shape as for words.
- **Walking and filling.** `GetNextWordBoundary(text, index)` and `GetNextSentenceBoundary(text, index)` return the end of the segment starting at a boundary, so a caller can walk a text one segment at a time. The cost is proportional to the segment (rule SB8 may look ahead to the next terminator). `FillWordStarts` and `FillSentenceStarts` write 1 at each segment start and 0 elsewhere into a caller buffer of at least `text.Length + 1` bytes. Each pass over the text is linear in its length.

## Fallback

A chain holds 1 to 32 faces (`FontFallbackChain.MaxFaces`); the constructor throws `ArgumentException` for an empty list or a longer one. (The 256 in "Fonts" below is the limit on faces inside one font collection, not on a chain.) `FontFallbackChain` picks, per grapheme cluster, the first face with a glyph for the cluster's first character, shapes each stretch of one face with that face's own tables, and keeps characters that no face covers on the first face (its missing-glyph box). Invisible characters (controls, zero width spaces and joiners, soft hyphens, bidi controls) stay with the face of the cluster before them.

## Fonts

TrueType (`glyf`), OpenType with CFF (CFF1) outlines, and TrueType Collections; `cmap` (a Unicode subtable is required), `head`, `hhea`, `hmtx`, `maxp`, `OS/2`, `name`, `post`, `kern`, the vertical metrics tables `vhea`, `vmtx` and `VORG` (with `VVAR` at a variable font instance) and the horizontal axis of `BASE`. Variable fonts are read for TrueType (`glyf` with `gvar`) and CFF2 outlines (see "Variable fonts"). Vertical text is shaped with `ShapingOptions.Vertical` (zero `XAdvance`, negative `YAdvance`; see `vertical.md`). Not read: WOFF, WOFF2, color tables, hinting instructions.

Bounds: at most 256 faces per collection, 256 tables per face, 128 MiB per table, 8,192 cached outlines per face, 2^18 segments per outline. Every offset and length from the font is range-checked.

## Variable fonts

A variable font loads at its default instance, as a font without variations does. `FontFace.WithVariations` returns another face over the same bytes whose outlines, advances, left side bearings, font-wide metrics and shaping all come from the instance you ask for.

```csharp
FontFace face = FontFace.Load(bytes);
FontFace bold = face.WithVariations(FontVariation.Weight(700));              // font-weight: 700
FontFace text = face.WithVariations(FontVariation.Weight(450), FontVariation.OpticalSize(16));
FontFace named = face.WithNamedInstance("Bold");
foreach (FontAxis axis in face.Axes) { /* Tag, Name, Minimum, Default, Maximum, IsHidden */ }
```

- **Values.** `FontVariation(tag, value)` takes the value in the axis's own units (700 for `wght`, 75 for `wdth`, the size for `opsz`). Every axis starts at its default, then the values you pass are set (a call does not add to an earlier one), so the result depends only on the arguments. A value is clamped to the axis's range; a tag the font has no axis for, and a value that is not a finite number, are ignored. When the values give the default instance the call returns the same face. A face that is not variable returns itself.
- **CSS mapping.** `font-weight` is `FontVariation.Weight`, `font-stretch` as a percentage is `Width`, `font-style: italic` is `Italic`, `font-style: oblique <angle>` is `Slant` (CSS and the `slnt` axis use opposite signs; `Slant` flips it), `font-optical-sizing: auto` is `OpticalSize` with the font size in CSS pixels, and each pair of `font-variation-settings` is `new FontVariation(tag, value)`. Settings later in `font-variation-settings` win over the ones derived from the other properties, as they do in CSS, when you pass them last.
- **Normalization.** OpenType 1.9: clamp to `[min, max]`, map to -1..1 around the default, apply the `avar` segment map, round to the 2.14 grid. The arithmetic is 16.16 fixed point with rounding to nearest, so the same value gives the same coordinate on every platform. `GetNormalizedCoordinates()` returns them (empty at the default instance).
- **Named instances.** `NamedInstances` lists the `fvar` instances; `WithNamedInstance(index or name)` is the same as passing that instance's coordinates. A name matches ignoring case, the first match wins.
- **What changes with the instance.**
  - `glyf` outlines through `gvar`: shared tuples, private and shared point numbers, intermediate regions, packed deltas, interpolation of untouched points (IUP) in simple glyphs, and component offsets and phantom points of composite glyphs.
  - CFF2 outlines: `blend` and `vsindex` against the font's variation store.
  - Advances and left side bearings through `HVAR` (its advance and LSB mappings); without `HVAR` from the `gvar` phantom points.
  - `MVAR`: ascender, descender and line gap (`hasc`, `hdsc`, `hlgp`, which the specification ties to the OS/2 typographic values; the deltas also apply to the `hhea` fields, which `FontMetrics` reads when the font does not ask for the typographic ones) and the clipping ascent and descent (`hcla`, `hcld`), x-height, cap height, underline and strikeout position and size, subscript and superscript sizes and offsets. `FontFace.Weight` and `IsBold` follow the `wght` value of the instance.
  - `GPOS`: variation indices in the device tables of value records and anchors (GDEF 1.3 variation store).
  - `GSUB` and `GPOS` `FeatureVariations`: the first record whose conditions hold swaps feature tables. The `rvrn` feature is switched on for such a face and runs in the first stage with `ccmp` and `locl`, in lookup order.
- **Rounding.** An interpolated advance, bearing, metric or positioning value is the default plus the delta, with the delta rounded to a whole font unit (halves up); a mark or cursive attachment rounds the difference of two anchors once. Outline coordinates are not rounded. Advances and shaping equal HarfBuzz 15's on the committed test fonts (about 160 random instances of 200 characters each, none different); outlines equal the fontTools instancer's within the instancer's own rounding to whole units.
- **Not applied.** `avar` version 2 (its extra mappings are ignored; the version 1 maps apply), `cvar` and hinting instructions, the `gvar` phantom points that would move vertical metrics (`VVAR` is applied; docs/vertical.md), variation indices in GDEF ligature carets, `STAT`, and `FeatureVariations` conditions other than axis ranges (a record with another condition type does not match). WOFF and WOFF2 stay unread.
- **Damaged tables.** A variation table whose header cannot be read is ignored, as if the font had none (an `fvar` that cannot be read makes the font not variable). Data that fails while a glyph is read makes `GetOutline` throw `FontFormatException`, as damaged `glyf` data does; a damaged `HVAR` or phantom point leaves that glyph's advance at the default. Bounds: at most 64 axes, 4,096 named instances, 4,095 tuples per glyph.
