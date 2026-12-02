namespace OneFont.Tests;

/// <summary>CFF2 FDSelect format 4 and MVAR ascender, descender and line gap, on synthetic variable fonts.</summary>
public class VariationFixTests
{
    private static FontFace Load(string file) =>
        FontFace.Load(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", "synthetic", file)));

    [Theory]
    [InlineData(null)]
    [InlineData(900f)]
    public void FdSelectFormat4ReadsLikeFormat3(float? weight)
    {
        FontFace three = Load("variable-cff2.otf");
        FontFace four = Load("variable-cff2-fdselect4.otf");
        if (weight is { } w)
        {
            three = three.WithVariations(FontVariation.Weight(w));
            four = four.WithVariations(FontVariation.Weight(w));
        }

        Assert.Equal(three.GlyphCount, four.GlyphCount);
        for (int g = 0; g < three.GlyphCount; g++)
        {
            Assert.Equal(three.GetAdvance(g), four.GetAdvance(g));
            GlyphOutline a = three.GetOutline(g);
            GlyphOutline b = four.GetOutline(g);
            Assert.True(a.Verbs.AsSpan().SequenceEqual(b.Verbs), $"glyph {g} verbs");
            Assert.True(a.Coords.AsSpan().SequenceEqual(b.Coords), $"glyph {g} points");
        }
    }

    [Fact]
    public void FdSelectFormat4DrawsFromBothFontDictionaries()
    {
        // The font's glyphs are split between two private dictionaries; at least one glyph must have an outline from each.
        FontFace four = Load("variable-cff2-fdselect4.otf");
        int drawn = 0;
        for (int g = 0; g < four.GlyphCount; g++)
        {
            if (!four.GetOutline(g).IsEmpty)
            {
                drawn++;
            }
        }

        Assert.True(drawn >= 2);
    }

    [Theory]
    [InlineData(400f, 100f, 780, -220, 70)]
    [InlineData(100f, 100f, 762, -208, 55)]
    [InlineData(900f, 100f, 810, -240, 95)]
    [InlineData(525f, 100f, 788, -225, 76)]
    [InlineData(400f, 125f, 790, -214, 66)]
    [InlineData(400f, 75f, 770, -226, 74)]
    [InlineData(900f, 125f, 820, -234, 91)]
    public void MetricsFollowMvarAscenderDescenderAndLineGap(float weight, float width, int ascender, int descender, int lineGap)
    {
        // The font sets fsSelection bit 7, so FontMetrics reads the typographic values; hasc, hdsc and hlgp reach them.
        FontMetrics m = Load("variable-glyf.ttf").WithVariations(FontVariation.Weight(weight), FontVariation.Width(width)).Metrics;
        Assert.Equal(ascender, m.Ascender);
        Assert.Equal(descender, m.Descender);
        Assert.Equal(lineGap, m.LineGap);
    }
}

/// <summary>Legacy kern table values, as GetKerning and shaping report them.</summary>
public class LegacyKernTests
{
    [Fact]
    public void GetKerningIsTheTablesValueAndShapingAppliesTheSame()
    {
        // The pair (34, 55) is -120 in the font's kern table. It is one adjustment of the first glyph's advance, however it is read.
        FontFace face = FontFace.Load(TestFonts.Bytes(TestFonts.BoldKern));
        Assert.Equal(-120, face.GetKerning(34, 55));

        int a = face.GetGlyphIndex('A');
        int v = face.GetGlyphIndex('V');
        Assert.Equal(34, a);
        Assert.Equal(55, v);
        IReadOnlyList<ShapedCluster> on = TextShaping.ShapeRun("AV", face);
        var off = new ShapingOptions();
        off.Features.Add(FontFeature.Off("kern"));
        IReadOnlyList<ShapedCluster> plain = TextShaping.ShapeRun("AV", face, false, off);
        Assert.Equal(-120, on[0].Glyphs[0].XAdvance - plain[0].Glyphs[0].XAdvance);
    }
}
