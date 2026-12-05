# Segmentation: line breaks, word boundaries and dictionary breaking

`TextSegmentation` finds line break opportunities (UAX #14), grapheme cluster, word and sentence boundaries (UAX #29), all on Unicode 17.0.0
data, and passes the conformance files (`LineBreakTest.txt`, `GraphemeBreakTest.txt`, `WordBreakTest.txt`, `SentenceBreakTest.txt`). Called
without options the methods apply the default rules and nothing else. This page describes the one optional extra, dictionary breaking, and
is written so that another implementation can reproduce it.

## What the rules leave open

Thai, Lao, Khmer and Burmese (Myanmar) are written without spaces between words. Their letters have Line_Break class SA, which UAX #14
rule LB1 resolves "by the implementation" (here: as AL, and as CM for marks, so a run of them has no opportunity at all), and their
Word_Break class is Other or Extend, so UAX #29's default rules put a boundary after every cluster. UAX #29 section 4 says a dictionary
may replace the default word rules for such scripts. Dictionary breaking does that, and only that:

- `GetLineBreakOpportunities(text, options)`, `GetLineBreakOpportunities(text, buffer, options)` and
  `FillLineBreakOpportunities(text, bytes, options)` with `LineBreakOptions.Dictionary = true` run the UAX #14 rules, then set an *allowed*
  opportunity at every word boundary the dictionary finds inside a run of SA letters, wherever the rules left none. Nothing else changes: every
  other position, mandatory breaks included, is as without the option. `null` options and `Dictionary = false` give exactly the plain result.
- `GetWordBoundaries(text, language)`, `FillWordStarts(text, language, starts)` and `GetNextWordBoundary(text, language, index)` give the UAX #29
  word boundaries with the dictionary's words inside SA runs. The overloads without a `language` parameter stay the pure default rules.
  `language` is a BCP 47 tag reserved for tailoring; today the script of each run decides, whatever the tag (and `null`) says.

## The method

**Runs.** A run is a maximal sequence of characters with Line_Break SA (Unicode 17.0.0) of one script: Thai U+0E01..0E3A and 0E40..0E4E; Lao
U+0E81..0EDF where SA; Khmer U+1780..17D3, 17D7, 17DC, 17DD; Burmese U+1000..103F, 1050..108F, 109A..109F, U+A9E0..A9EF and U+AA60..AA7F.
Digits, punctuation and spaces are not SA and end a run. For word boundaries, combining and format characters of other scripts that follow a
run stay with it (UAX #29 rule WB4).

**Where a word may start.** Inside a run, a boundary is only possible before a character that can start a word:

- never before a character whose Grapheme_Cluster_Break is Extend or SpacingMark (UAX #29 GB9, GB9a);
- Thai: never before U+0E30, 0E32, 0E45, 0E46 (following vowels and the repetition mark), nor after U+0E40..0E44 (prefixed vowels);
- Lao: never before U+0EB0, 0EB2, 0EB3, 0EBD, 0EC6, nor after U+0EC0..0EC4;
- Khmer: never after U+17D2 (coeng), nor before U+17D7;
- Burmese: never after U+1039 (virama), nor before a consonant that is followed by U+103A (asat), unless that asat is followed by U+1039
  (a kinzi).

**The cut.** Among the sequences of dictionary words and uncovered pieces that tile the run, with every cut at a possible boundary, choose
the one with the fewest uncovered characters. Among equals, the first word (at each position, left to right) is the longest. An *uncovered
piece* starts at a possible boundary where no word is chosen and extends to the next possible boundary; adjacent uncovered pieces are one
piece, so text that no word explains stays together and gets no cut inside it. Cuts fall before and after a word and before and after an
uncovered piece. The cut is computed for the whole run by dynamic programming from the end of the run; each position tries only the words that
start there (the longest word in the lists is 33 characters), so the work is linear in the run and the memory is linear too (a pooled
`long` and `int` per character).

**Matching.** Words are compared code unit for code unit: no normalization is done, so text whose marks come in another order than the list's
spelling does not match (uncovered pieces then stay together). A word is only taken if it lies inside the run.

## The data

The lists are the word lists of the ICU project's break iterator dictionaries (`thaidict.txt`, `laodict.txt`, `khmerdict.txt`,
`burmesedict.txt`, ICU release 78.1), used under the Unicode License v3 (THIRD-PARTY-NOTICES.md names the commit and the SHA-256 of each file,
and quotes the Lao and Burmese lists' own BSD licences). `tools/gen_dictionary_tables.py` fetches them at that commit, checks the hashes, drops
the words with a character outside the script's 256-code-point block (25 Khmer and 7 Burmese entries) and writes `src/OneFont/Unicode/Dictionaries/*.bin`:
a raw DEFLATE stream of the word count and the words, sorted by code point and front coded (shared prefix length, tail length, tail), one
byte per character (code point minus the block's base). The lists hold 26,383 Thai, 30,550 Lao, 81,003 Khmer and 41,113 Burmese words and add
about 540 KB to the package. A list is read on first use of its script, once per process, into two arrays (one byte per character and an offset per word);
looking up the words at a position narrows a range of the sorted words one character at a time with two binary searches.

## Known differences

- **Browsers.** Chrome 149's line breaking (the sentences recorded by the onefont conformance kit were taken from Chrome for Testing 156) agrees with this
  method for Thai and Burmese (boundary F1 0.96 and 0.97 on held-out Wikipedia text) but not for Lao (0.91) and Khmer (0.77): Chrome's own `Intl.Segmenter`
  also breaks `ມື້ນີ້` into `ມື້|ນີ້` and `ថ្ងៃនេះ` into `ថ្ងៃ|នេះ`, two entries of the very word lists used here, so its Lao and Khmer breaks do not
  come from those lists alone (the stock ICU 78.2 result, run through Node.js 22's `Intl.Segmenter`, does: this method agrees with it at F1 0.96 or better in
  all four scripts, and on all 24 kit sentences). Fourteen of the 24 kit sentences (all Lao and Khmer ones, `thai-4`, `burmese-1`) differ from the
  browser for this reason; the tests pin the stock-dictionary result for them. Chrome also keeps `ฝนตก` and `ရတာ` together in line breaking where
  its segmenter and this method cut after `ฝน` and `ရ`.
- **Compounds.** A list holds compounds (`ທຸກຄົນ`) and their parts (`ທຸກ`, `ຄົນ`); the cut takes the compound when the rest of the run is covered
  equally well, as the stock ICU dictionary segmenter does.
- **Other scripts of the same blocks.** Shan, Karen and other Myanmar-block letters are processed with the Burmese list; most are uncovered and stay together.
  Tai Tham, Cham, Tai Viet and other SA scripts are not covered: they stay as UAX #14 leaves them.
- **UAX #29 section 4 and LB1 are tailored, not changed:** every other boundary class, and every position outside the runs above, is the
  conformance-tested default.

## Agreement with black boxes

Measured on the first 240 code points of 1,443 paragraphs of Thai, Lao, Khmer and Burmese Wikipedia introductions (not committed), odd-numbered
paragraphs (held out: the method was fitted to the even-numbered ones and the 24 kit sentences), counting every position between two letters
of the same script; boundary precision/recall/F1 of this method against the reference:

| Script | Chrome 149 line breaks | ICU 78.2 word segmentation (Node.js 22.22.1) |
|---|---|---|
| Thai | 0.956 / 0.979 / 0.967 | 0.966 / 0.979 / 0.972 |
| Lao | 0.958 / 0.862 / 0.907 | 0.973 / 0.975 / 0.974 |
| Khmer | 0.762 / 0.774 / 0.768 | 0.976 / 0.968 / 0.972 |
| Burmese | 0.985 / 0.962 / 0.973 | 0.991 / 0.961 / 0.976 |

## Limits

- Time and memory are linear in the length of a run; a run of 800,000 letters takes well under a second.
- `GetNextWordBoundary(text, language, index)` inside a run costs the rest of the run, because the cut depends on all of it; walk a long run with
  `FillWordStarts` or `GetWordBoundaries`.
- The methods allocate nothing once the lists of the scripts in the text are loaded, apart from pooled buffers; the first call for a script
  inflates its list.
- Only `ArgumentException` (a buffer shorter than the text plus one) and `ArgumentOutOfRangeException` (`index`) leave the methods.
