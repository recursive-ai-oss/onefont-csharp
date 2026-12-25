# Using OneFont

The README has the shortest example. This page lists what the package covers and shows the rest of the API in use.

## What is in the package

- **Fonts.** TrueType (`glyf`), OpenType with CFF and CFF2 outlines and TrueType Collections: `cmap`, `head`, `hhea`, `hmtx`, `OS/2`, `name`, `post`, `kern`, GDEF, and in Apple's fonts `morx`, `kerx` and `ankr`. Variable fonts: `fvar`, `avar`, `gvar`, `HVAR`, `MVAR`, CFF2 `blend`, GPOS variation indices and FeatureVariations, through `face.WithVariations(FontVariation.Weight(700))` or `face.WithNamedInstance("Bold")`; outlines, advances, metrics and shaping all follow the instance. Every read is bounds-checked; damaged fonts raise `FontFormatException` or, for layout tables, are ignored.
- **Shaping.** The OpenType GSUB (types 1 to 8) and GPOS (types 1 to 9) engine with every lookup flag, features and BCP 47 language, and script shapers for Arabic (with Syriac and N'Ko), the Indic scripts, the Universal Shaping Engine scripts (Khmer, Myanmar, Sinhala, Tibetan, Balinese, Javanese and more), and Thai and Lao. Work, depth and growth budgets keep hostile fonts cheap.
- **Unicode.** UAX #9 bidi (levels and visual order), UAX #14 line break opportunities and UAX #29 grapheme, word and sentence boundaries, on Unicode 17 data, passing the official conformance files; optional dictionary word breaking for Thai, Lao, Khmer and Burmese ([segmentation.md](segmentation.md)).
- **Fallback.** A chain of up to 32 faces; each grapheme cluster is shaped with the first face that has its character, using that face's own tables.
- **Outlines.** Glyph outlines as move, line, quadratic and cubic segments through a small sink interface.
- **Vertical text.** Vertical metrics (`vhea`, `vmtx`, `VORG`, `VVAR`, with the browsers' fallback for a font without them), shaping for a vertical column (`ShapingOptions.Vertical`: `vert`, optional `vrt2` and `vkrn`, glyph advances and offsets from the vertical origin) and the Unicode Vertical_Orientation property (`UnicodeProperties.GetVerticalOrientation`). See [vertical.md](vertical.md).
- **Ink bounds and skip-ink intercepts.** `GetGlyphBounds` and `GetGlyphIntercepts` give a glyph's tight bounds and where its ink crosses a horizontal band, without drawing it. See [glyphs.md](glyphs.md).
- **Writing fonts.** Build an OpenType-CFF font from outlines, advances and a text-to-glyph map (`FontBuilder`), cut a TrueType or OpenType-CFF font down to the glyphs a document uses (`FontSubsetter`), and pack either as WOFF2 or WOFF (`WebFont`). See [building.md](building.md).

Not in this package: reading WOFF and WOFF2, drawing colour glyphs (a font with only bitmap or SVG glyphs loads, and its character map, advances, metrics and shaping work), hinting, line layout and rasterising. OneFont shapes and gives outlines; laying out lines and painting glyphs is up to you. [examples/ShapeToSvg](examples/ShapeToSvg/Program.cs) turns shaped runs into an SVG as a worked example.

## Examples

```csharp
using OneFont;

FontFace arabic = FontFace.Load(File.ReadAllBytes("NotoSansArabic-Regular.ttf"));

foreach (ShapedCluster cluster in TextShaping.ShapeRun("\u0627\u0644\u0633\u0644\u0627\u0645", arabic, rightToLeft: true))
{
    // Start and Length index the text; Advance and the glyphs' advances and offsets are in font units.
    foreach (ShapedGlyph g in cluster.Glyphs)
    {
        GlyphOutline outline = arabic.GetOutline(g.GlyphId);
        // outline.Write(sink, transform) replays move/line/quad/cubic segments.
    }
}

// Mixed-direction paragraph: levels, then display order of the runs or clusters.
byte[] levels = TextShaping.GetBidiLevels("abc \u05E9\u05DC\u05D5\u05DD def", TextDirection.Auto, out int paragraphLevel);
int[] visual = TextShaping.GetVisualOrder(levels);

// Where a line may end, and where a user-perceived character ends.
LineBreakOpportunity[] breaks = TextSegmentation.GetLineBreakOpportunities("well-known words");
int[] graphemes = TextSegmentation.GetGraphemeBoundaries("e\u0301a");
int[] words = TextSegmentation.GetWordBoundaries("It's 3.5 o'clock.");
LineBreakOpportunity[] thai = TextSegmentation.GetLineBreakOpportunities("\u0E09\u0E31\u0E19\u0E0A\u0E2D\u0E1A\u0E01\u0E34\u0E19", new LineBreakOptions { Dictionary = true });  // between the words of a Thai run
int[] sentences = TextSegmentation.GetSentenceBoundaries("Hello there. How are you?");

// A face chain shapes each cluster with the first face that has its character.
var chain = new FontFallbackChain([latin, cjk]);
IReadOnlyList<ShapedCluster> clusters = chain.ShapeRun("abc \u65E5\u672C");   // cluster.FaceIndex says which face
```

Sizes are never involved: advances, offsets and metrics are in the face's design units, so scale by `size / face.UnitsPerEm`. Features and language go in `ShapingOptions`:

```csharp
var options = new ShapingOptions { Language = "tr", Kerning = KerningMode.None };
options.Features.Add(FontFeature.On("smcp"));
TextShaping.ShapeRun("Small Caps", face, options: options);
```

Shaping many runs (a paragraph engine, a table) can reuse one result and allocate nothing per call:

```csharp
var run = new ShapedRun();
TextShaping.ShapeRun("Small Caps", face, run, options: options);
foreach (ShapedClusterRange cluster in run.Clusters)
{
    ReadOnlySpan<ShapedGlyph> glyphs = run.GlyphsOf(cluster);
}
```

A run is one face, one direction and one paragraph's worth of text. Splitting a paragraph into runs (by bidi level, by face) and placing them on lines is the caller's job; `tests/OneFont.Tests/MiniLayout.cs` is a short worked example.

More detail on the shaping rules, the limits, and where the output deliberately differs from SixLabors.Fonts is in [shaping.md](shaping.md).
