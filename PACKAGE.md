# OneFont

Font loading, OpenType text shaping and subsetting for .NET in pure C#, with no native dependencies.

[![NuGet](https://img.shields.io/nuget/v/RecursiveAI.OneFont)](https://www.nuget.org/packages/RecursiveAI.OneFont) A stable 1.x release on nuget.org (1.9.0). It also returns glyph outlines and implements the Unicode bidirectional, line-break and text-segmentation algorithms.

![Devanagari and Arabic shaped by OneFont and drawn from its glyph outlines](https://raw.githubusercontent.com/recursive-ai-oss/onefont-csharp/main/docs/img/shaping.png)

*Two lines shaped by OneFont: Devanagari conjuncts, a reordered vowel sign and a reph, then connected right-to-left Arabic. Each glyph is an outline read from the font file and written as an SVG path by [a short C# program](https://github.com/recursive-ai-oss/onefont-csharp/blob/main/docs/examples/ShapeToSvg/Program.cs); no rendering library is involved.*

## Why OneFont

Shaping turns text into the right glyphs in the right places (a *cluster* is the group of characters and glyphs that belong together, such as a consonant with its vowel sign). For Arabic, Devanagari, Thai and the like that means joining forms, reordering and positioning marks, which a character-to-glyph lookup gets wrong. In .NET the usual routes are HarfBuzzSharp, which wraps the native HarfBuzz library and needs its binary for every platform you ship (and is usually paired with SkiaSharp or FreeType for outlines), and SixLabors.Fonts, which is managed. OneFont is also managed, and it is one package with no dependencies:

- **Nothing native.** Safe C#, no packages beyond .NET. It runs wherever .NET does, NativeAOT and trimmed builds included, with no per-platform binaries.
- **Complex scripts.** Shaping uses the font's OpenType GSUB (glyph substitution) and GPOS (glyph positioning) tables, with dedicated shapers for Arabic (with Syriac and N'Ko), the Indic scripts, the Universal Shaping Engine ("USE", used for Khmer, Myanmar, Sinhala, Tibetan, Balinese, Javanese and more), Thai and Lao, plus Hebrew, Latin, Greek and Cyrillic, vertical text and variable fonts.
- **The Unicode algorithms with it.** Bidirectional reordering, line-break opportunities, grapheme, word and sentence boundaries, and dictionary word breaking for Thai, Lao, Khmer and Burmese.
- **Fonts out as well as in.** Cut a font down to the glyphs a document uses (to embed in a PDF, say), build a font from outlines, and write WOFF and WOFF2 (reading them is not supported).
- **Hostile input is bounded.** Every read is bounds-checked and work is capped; damaged fonts raise `FontFormatException` or are ignored, and the public surface is fuzzed.

## Limits

OneFont shapes text and gives you outlines. It does not rasterise or lay out lines: to put pixels on a screen, hand the outlines to a rasteriser, as the example above does with SVG. It does not draw colour glyphs (a colour-emoji font loads, and its character map, advances, metrics and shaping work, but its bitmap and SVG glyphs are not read), does not read WOFF or WOFF2 files (it only writes them), and does no hinting.

## Install

```
dotnet add package RecursiveAI.OneFont
```

Targets `net10.0`. No runtime dependencies.

## Shape some text

```csharp
using System;
using System.IO;
using OneFont;

// Any .ttf, .otf or .ttc file; Noto Sans Devanagari is free from fonts.google.com/noto.
FontFace face = FontFace.Load(File.ReadAllBytes("NotoSansDevanagari-Regular.ttf"));

foreach (ShapedCluster cluster in TextShaping.ShapeRun("\u0915\u094D\u0937\u093F", face))   // क्षि
{
    foreach (ShapedGlyph g in cluster.Glyphs)
    {
        Console.WriteLine($"glyph {g.GlyphId}  advance {g.XAdvance}  offset {g.XOffset},{g.YOffset}");
    }
}
```

Four code points come back as two glyphs: the conjunct and the reordered vowel sign. Advances and offsets are in the font's design units (`face.UnitsPerEm`); scale by `size / face.UnitsPerEm`. `face.GetOutline(glyphId)` replays a glyph as move, line, quadratic and cubic segments.

More: [what the package covers, with further examples](https://github.com/recursive-ai-oss/onefont-csharp/blob/main/docs/usage.md) (right-to-left and bidi, fallback chains, features and language, subsetting, vertical text), [shaping rules and limits](https://github.com/recursive-ai-oss/onefont-csharp/blob/main/docs/shaping.md), [segmentation](https://github.com/recursive-ai-oss/onefont-csharp/blob/main/docs/segmentation.md), [glyph bounds](https://github.com/recursive-ai-oss/onefont-csharp/blob/main/docs/glyphs.md), [building and subsetting fonts](https://github.com/recursive-ai-oss/onefont-csharp/blob/main/docs/building.md), [vertical text](https://github.com/recursive-ai-oss/onefont-csharp/blob/main/docs/vertical.md).

## How it was checked

- Shaping is compared with SixLabors.Fonts 2.1.3, used through its public API, on Latin, Greek, Cyrillic, Arabic, Hebrew and 17 complex scripts (1,042 cases); every difference is listed with its reason in [shaping.md](https://github.com/recursive-ai-oss/onefont-csharp/blob/main/docs/shaping.md). Vertical text, variable fonts and Nastaliq Urdu are checked against HarfBuzz 15's output on the committed test fonts.
- `LineBreakTest`, `GraphemeBreakTest`, `WordBreakTest`, `SentenceBreakTest`, `BidiTest` and `BidiCharacterTest` of Unicode 17 pass in full.
- Built and packed fonts are loaded in a browser as `@font-face` and compared with the outlines OneFont reads back ([building.md](https://github.com/recursive-ai-oss/onefont-csharp/blob/main/docs/building.md)).
- A fuzz target runs hostile fonts and text through the whole public surface ([fuzz](https://github.com/recursive-ai-oss/onefont-csharp/blob/main/fuzz/README.md)).

## License

`MIT OR Apache-2.0`, Copyright (c) Recursive AI, LLC. See [THIRD-PARTY-NOTICES.md](https://github.com/recursive-ai-oss/onefont-csharp/blob/main/THIRD-PARTY-NOTICES.md) for the data the package embeds.
