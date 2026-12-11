using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace OneFont.Tests;

/// <summary>
/// Urdu text in a Nastaliq font: cursive chains that step along the word, the distance (dist) lookups that tighten spaces and
/// words, and the mark rule for U+0670. Expectations are recorded from a compiled HarfBuzz (see tools/fonts/make-nastaliq-expected.py).
/// </summary>
public class NastaliqTests
{
    private static string DataPath(params string[] parts) => Path.Combine([AppContext.BaseDirectory, "testdata", "nastaliq", .. parts]);

    private static FontFace NotoNastaliq() => FontFace.Load(File.ReadAllBytes(DataPath("NotoNastaliqUrdu-Regular.ttf")));

    private static string Decode(string hex) =>
        string.Concat(hex.Split(' ').Select(h => char.ConvertFromUtf32(int.Parse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture))));

    private static string Dump(string text, FontFace face, bool rtl, ShapingOptions? options = null)
    {
        var run = new ShapedRun();
        TextShaping.ShapeRun(text, face, run, rtl, options);
        var sb = new StringBuilder();
        for (int i = 0; i < run.GlyphCount; i++)
        {
            ShapedGlyph g = run.Glyphs[i];
            if (i > 0)
            {
                sb.Append(',');
            }

            sb.Append(CultureInfo.InvariantCulture, $"{g.GlyphId}:{run.Origins[i].Cluster}:{g.XAdvance}:{g.XOffset}:{g.YOffset}");
        }

        return sb.ToString();
    }

    public static TheoryData<string, string, string> Recorded()
    {
        var data = new TheoryData<string, string, string>();
        foreach (string line in File.ReadAllLines(DataPath("expected.txt")))
        {
            if (line.StartsWith('#') || line.Length == 0)
            {
                continue;
            }

            string[] f = line.Split('|');
            data.Add(f[0], f[1], f[2]);
        }

        return data;
    }

    // The distance lookups (dist) are on in Arabic-script text, and a cursive chain's shift is booked on the glyph that
    // leaves the connection (OpenType GPOS LookupType 3, RIGHT_TO_LEFT flag), so the whole line equals the reference glyph for glyph.
    [Theory]
    [MemberData(nameof(Recorded))]
    public void ShapesLikeTheReference(string name, string codePoints, string expected)
    {
        _ = name;
        Assert.Equal(expected, Dump(Decode(codePoints), NotoNastaliq(), rtl: true));
    }

    [Fact]
    public void LanguageUrduChangesNothingHere()
    {
        string text = Decode("06A9 06C1 0020 067E 06CC 0686 06CC 062F 06AF 06CC 060C");
        FontFace face = NotoNastaliq();
        Assert.Equal(Dump(text, face, true), Dump(text, face, true, new ShapingOptions { Language = "ur" }));
    }

    [Fact]
    public void TheSpaceBeforeAWordIsTightenedByDist()
    {
        // In the font, a distance lookup takes 100 units off the space (whose own advance is 180) that precedes a word whose
        // first letter is followed by one of the tall connecting strokes.
        var run = new ShapedRun();
        TextShaping.ShapeRun(Decode("06A9 06C1 0020 067E 06CC 0686 06CC 062F 06AF 06CC 060C"), NotoNastaliq(), run, true);
        ShapedClusterRange space = run.Clusters.ToArray().Single(c => c.Start == 2);
        Assert.Equal(80, space.Advance);
    }

    [Fact]
    public void ACharacterTheFontLacksIsReported()
    {
        // U+4E00 has no glyph in the font: its cluster says so (and its glyph is 0), so a caller can tell a blank box from a letter.
        var run = new ShapedRun();
        TextShaping.ShapeRun(Decode("06A9 4E00"), NotoNastaliq(), run, true);
        ShapedClusterRange[] clusters = run.Clusters.ToArray();
        Assert.False(clusters[0].HasMissingGlyph);
        Assert.True(clusters[^1].HasMissingGlyph);
        Assert.Contains(run.GlyphsOf(clusters[^1]).ToArray(), g => g.GlyphId == 0);
    }

    // The font file with its GDEF table renamed away (its glyph classes are then unknown) and the advance of the glyph of
    // U+0670 set to 400, as a font that leaves a superscript alef as a spacing glyph would have it.
    private static FontFace WithoutGdefAndASpacingAlef(out int glyph)
    {
        byte[] font = File.ReadAllBytes(DataPath("NotoNastaliqUrdu-Regular.ttf"));
        glyph = FontFace.Load(font).GetGlyphIndex(0x670);
        int tables = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        int hmtx = -1;
        for (int i = 0; i < tables; i++)
        {
            int rec = 12 + (16 * i);
            string tag = Encoding.ASCII.GetString(font, rec, 4);
            if (tag == "GDEF")
            {
                Encoding.ASCII.GetBytes("XDEF", font.AsSpan(rec, 4));
            }
            else if (tag == "hmtx")
            {
                hmtx = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(rec + 8));
            }
        }

        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(hmtx + (4 * glyph)), 400);
        return FontFace.Load(font);
    }

    // A glyph classed as a mark takes no room of its own. Without GDEF glyph classes the class comes from the Unicode general
    // category, and U+0670 ARABIC LETTER SUPERSCRIPT ALEF is a nonspacing mark (Mn), so it is zero-width however the font's hmtx
    // is filled in.
    [Fact]
    public void SuperscriptAlefIsAZeroWidthMarkWithoutGdefClasses()
    {
        FontFace face = WithoutGdefAndASpacingAlef(out int alef);
        Assert.NotEqual(0, alef);
        var run = new ShapedRun();
        TextShaping.ShapeRun(Decode("0628 0670"), face, run, true);
        ShapedGlyph[] glyphs = run.Glyphs.ToArray();
        Assert.Contains(glyphs, g => g.GlyphId == alef);
        Assert.All(glyphs.Where(g => g.GlyphId == alef), g => Assert.Equal(0, g.XAdvance));
    }

    // The same font with its GDEF table keeps the class the font gives the glyph; here the glyph is a mark there too.
    [Fact]
    public void SuperscriptAlefIsAZeroWidthMarkWithGdefClasses()
    {
        FontFace face = NotoNastaliq();
        int alef = face.GetGlyphIndex(0x670);
        var run = new ShapedRun();
        TextShaping.ShapeRun(Decode("0628 0670"), face, run, true);
        Assert.All(run.Glyphs.ToArray().Where(g => g.GlyphId == alef), g => Assert.Equal(0, g.XAdvance));
    }

    // A font that may not be redistributed: set ONEFONT_JAMEEL_NOORI to its path to run this.
    [Fact]
    public void JameelNooriKeepsSuperscriptAlefInsideTheWord()
    {
        string? path = Environment.GetEnvironmentVariable("ONEFONT_JAMEEL_NOORI");
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return;
        }

        FontFace face = FontFace.Load(File.ReadAllBytes(path));
        int alef = face.GetGlyphIndex(0x670);
        Assert.NotEqual(0, alef);
        string text = Decode("0645 062D 0645 062F 0020 06CC 062D 06CC 06CC 0670 0020 0628 0646 0020 0645 062D 0645 062F 0020 067E 0631 0648 06CC 0632");
        var run = new ShapedRun();
        TextShaping.ShapeRun(text, face, run, true);
        Assert.All(run.Clusters.ToArray(), c => Assert.False(c.HasMissingGlyph));

        // The word with the alef is shaped as one cluster (the font ligates the whole word), so no cluster is a lone alef...
        ShapedClusterRange word = run.Clusters.ToArray().Single(c => c.Start == 5);
        Assert.Equal(5, word.Length);

        // ...and wherever a glyph is the font's own glyph for U+0670 it takes no room and sits on a letter.
        Assert.All(run.Glyphs.ToArray().Where(g => g.GlyphId == alef), g => Assert.Equal(0, g.XAdvance));

        // The same marks after a single letter attach rather than stand on the baseline in a box of their own.
        var small = new ShapedRun();
        TextShaping.ShapeRun(Decode("06CC 0670"), face, small, true);
        Assert.All(small.Glyphs.ToArray().Where(g => g.GlyphId == alef), g => Assert.Equal(0, g.XAdvance));
        Assert.Contains(small.Glyphs.ToArray(), g => g.GlyphId == alef);
    }
}
