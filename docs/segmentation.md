# Text segmentation notes

Behavior that is not obvious from the API documentation, written so that another implementation can reproduce it.

## Japanese phrase boundaries

`TextSegmentation.GetPhraseBoundaries(text, language)` and `FillPhraseStarts(text, language, starts)` find the phrase boundaries CSS Text Level 4 uses
for `word-break: auto-phrase` (and `word-space-transform: auto-phrase`): a phrase is a content word with the particles and auxiliaries attached to it
(a bunsetsu-like unit). `私は|学生です。` is two phrases; `今日は|天気が|いいですね。` is three.

### Which text, which language

- The language is a BCP 47 tag. It is Japanese when its primary subtag is `ja`, compared by ASCII case and followed by the end of the tag, `-` or `_`
  (`ja`, `ja-JP`, `JA_jp`; not `jav`). Any other language, or `null`, gives exactly the word boundaries of `GetWordBoundaries` for that language.
- For Japanese the candidates are the UAX #29 word boundaries (UAX #29 section 4.1.1 on the whole text, so the Latin words, digit runs, katakana
  words and white space the default rules keep together or apart stay that way). A candidate is kept unless the model removes it.
- The model decides a candidate only when, with *a* the code point before it and *b* the one after it (an unpaired surrogate is its own code point):
  neither is white space, or outside the text; they are not both katakana (class below); and at least one of them is Japanese: kana, an ideograph, or
  an East Asian punctuation or symbol at U+3000 or above. Every other candidate is kept (a boundary beside white space, inside Latin text, between
  two non-Japanese characters). So a phrase boundary is always a UAX #29 word boundary, never the reverse.

### The model

A linear classifier over hashed features of the six code points around the candidate: `w[0..5]` are the code points at offsets -3, -2, -1, 0, +1, +2
from the candidate (`w[2]` is *a*, `w[3]` is *b*; 0 where the text ends). `c[k]` is the character class of `w[k]`:

| class | value | members |
|---|---|---|
| other | 0 | everything not listed |
| hiragana | 1 | U+3041-309F, U+1B001-1B16F, U+1F200 |
| katakana | 2 | U+30A1-30FA, U+30FC-30FF (including the prolonged sound mark), U+31F0-31FF, U+FF66-FF9F, U+32D0-32FE |
| ideograph | 3 | U+2E80-2FDF, U+3005-3007, U+3021-3029, U+3038-303B, U+3400-4DBF, U+4E00-9FFF, U+F900-FAFF, U+20000-323AF |
| Latin | 4 | A-Z a-z, U+C0-24F except U+D7 and U+F7, U+1E00-1EFF, fullwidth Latin letters |
| digit | 5 | 0-9 and fullwidth digits |
| open | 6 | `( [ {`, U+3008 300A 300C 300E 3010 3014 3016 3018 301A 301D, U+FF08 FF3B FF5B FF5F FF62, U+2018 201C AB 2039 |
| close | 7 | `) ] }`, U+3009 300B 300D 300F 3011 3015 3017 3019 301B 301E 301F, U+FF09 FF3D FF5D FF60 FF63, U+2019 201D BB 203A |
| stop | 8 | U+3001 3002 FF0C FF0E FF61 FF64 |
| space | 9 | U+0-20, U+7F-A0, U+2000-200A, U+1680 2028 2029 202F 205F 3000 |
| edge | 10 | no character (0) |
| middle dot | 11 | U+30FB FF65 B7 |
| symbol | 12 | the rest of U+21-7E, U+A1-BF, U+2010-2BFF, U+3000-303F, U+30A0, U+FF00-FFEF |

(The classes are tested in the order space, open, close, stop, middle dot, hiragana, katakana, ideograph, digit, Latin, symbol, other.)

The features, each a hash bucket (`type` first, then the listed values):

- 0-5: `w[k]` for k = 0..5
- 6-10: `(w[k], w[k+1])` for k = 0..4
- 11-14: `(w[k], w[k+1], w[k+2])` for k = 0..3
- 15: `(w[1], w[2], w[3], w[4])`
- 16-18: `(c[k+1], c[k+2])` for k = 0..2
- 19: `(c[1], c[2], c[3], c[4])`; 20: `(c[0] ... c[5])`
- 21: `(c[2], w[3])`; 22: `(w[2], c[3])`
- 23: the bias, no values

The hash of a feature is 32-bit FNV-1a-like arithmetic on `uint`: `h = (2166136261 xor type) * 16777619`, then for each value `h = (h xor value) * 16777619`
(wrapping), and the bucket is `(h xor (h >> 15)) and 0x1FFFF`: a table of 2^17 signed bytes. The sum of the table entries of all 24 features is the score;
the candidate stays a boundary when the score is above 0 (integer arithmetic only, so the result is the same on every platform).

The table ships as `Unicode/PhraseData.g.cs`: for each non-zero entry in increasing bucket order, the distance from the previous non-zero bucket
(first: from 0) as a LEB128 varint, then the weight as one byte (two's complement). It holds 5,292 non-zero weights in 10.6 KB and is expanded to a
128 KB array on first use.

Cost: a constant number of table reads per candidate, no allocation, linear in the text (the UAX #29 walk is linear too). A 800,000-character text
segments in about the time of four 200,000-character ones; `PhraseTests` checks the scaling.

### Training and data

`tools/phrases/fetch.py` downloads Universal Dependencies Japanese-GSD (CC BY-SA 4.0, commit pinned, SHA-256 checked) and `tools/phrases/train.py fit`
trains the weights. A bunsetsu starts at a token whose `BunsetuBILabel` is `B`; the label of a position is 1 when a bunsetsu starts at the character
after it. Training positions are the ones the model decides (above), taken from the train file joined into runs of one to three consecutive sentences
(so sentence ends are followed by more text, as in a paragraph). The fit is an L1-regularised logistic regression (liblinear, C = 2, chosen on the dev
file from C between 0.05 and 5: C = 0.5 loses 0.002 F1, C = 5 gains 0.0002), scaled so the largest weight is 127, with the bias weight shifted in steps of 2 to
the F1-best threshold on dev. scikit-learn, numpy and scipy (current releases) ran the fit on Python 3.13; the library does not depend on them. Corpus credit and licence
are in THIRD-PARTY-NOTICES.md. `tests/testdata/phrases/parity.tsv` holds the reference implementation's decisions for the sample sentences next to it,
and the library's tests compare its own output with them.

### Measured agreement

Boundaries are compared over the positions the model decides. Gold is the corpus' bunsetsu labels. BudouX 0.10.5 (`load_default_japanese_parser`) was
run as an external program, as a black box; no code or data of it is used. UD_Japanese-PUD (Wikipedia and news sentences, translated; not used in training)
stands in for real text. "Ours" is the reference implementation of the model (identical to the library by the parity test).

| text | positions | ours vs gold P / R / F1 | BudouX vs gold P / R / F1 | ours vs BudouX P / R / F1 |
|---|---|---|---|---|
| GSD test (held out) | 18,511 | 0.978 / 0.979 / **0.978** | 0.916 / 0.913 / 0.914 | 0.916 / 0.920 / **0.918** |
| PUD (never seen) | 38,856 | 0.978 / 0.988 / **0.983** | 0.938 / 0.959 / 0.948 | 0.959 / 0.947 / **0.953** |

On the file the fit was selected on, the dev file, F1 is 0.980; on the training-style test positions (runs of up to three sentences) it is 0.980.
Boundaries per 100 positions: ours 21.7 (GSD) and 23.3 (PUD), BudouX 21.6 and 23.6, corpus 21.7 and 23.1.

The agreement with BudouX is below the agreement with the corpus because the two follow different definitions: the corpus' bunsetsu are exact
particle-and-auxiliary units, and BudouX's phrases are what its model learned from another, browser-oriented segmentation. The model here is closer to
the corpus than BudouX is. The remaining disagreement is where the two draw the unit differently; it is not a defect of either.

### Known limits

- Phrases are bunsetsu-like, learned from news and blog text of one treebank. Classical Japanese, dialect, poetry, and text with unusual
  punctuation will segment less well; there is no dictionary and no tailoring.
- Katakana runs are one word in UAX #29 and stay one phrase, so a long katakana compound is never split, and a katakana word followed by hiragana
  or Han splits only as the model decides.
- A boundary is never put inside a UAX #29 word. Digits and Latin letters stay whole with their neighbours the way UAX #29 keeps them.
- Chinese and Korean are not segmented here; the result for them is the UAX #29 word boundaries.
