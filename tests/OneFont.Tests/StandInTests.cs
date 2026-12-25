namespace OneFont.Tests;

/// <summary>A space or a non-breaking hyphen the font lacks is shown with the font's space or hyphen, at the right width.</summary>
public class StandInTests
{
    // Glyph n + 1 stands for character n and is 510 + 10 n units wide in an em of 1000.
    private static readonly int[] Characters = [0x0020, 0x002E, 0x0034, 0x2010];

    private static FontFace Font(params int[] characters) => FontFace.Load(AatFont.BuildFor(characters));

    private static ShapedGlyph Shape(int[] characters, char typed) => TextShaping.ShapeRun(typed.ToString(), Font(characters))[0].Glyphs[0];

    [Theory]
    [InlineData('\u00A0', 510)] // as wide as the space
    [InlineData('\u2000', 500)]
    [InlineData('\u2001', 1000)]
    [InlineData('\u2004', 333)]
    [InlineData('\u2005', 250)]
    [InlineData('\u2006', 167)]
    [InlineData('\u2007', 530)] // as wide as a digit
    [InlineData('\u2008', 520)] // as wide as the period
    [InlineData('\u2009', 200)]
    [InlineData('\u200A', 63)]
    [InlineData('\u202F', 255)] // half a space
    [InlineData('\u205F', 222)] // four eighteenths of an em
    [InlineData('\u3000', 1000)]
    public void ASpaceTheFontLacksHasItsOwnWidth(char space, int width) =>
        Assert.Equal((1, width), (Shape(Characters, space).GlyphId, Shape(Characters, space).XAdvance));

    [Fact]
    public void TheNonBreakingHyphenIsTheHyphen() => Assert.Equal((4, 540), (Shape(Characters, '\u2011').GlyphId, Shape(Characters, '\u2011').XAdvance));

    [Fact]
    public void WithoutASpaceOrHyphenTheGlyphStaysMissing()
    {
        Assert.Equal(0, Shape([0x002E], '\u00A0').GlyphId);
        Assert.Equal(0, Shape([0x002D], '\u2011').GlyphId);
        Assert.False(TextShaping.ShapeRun("\u2009", Font(Characters))[0].HasMissingGlyph);
    }

    [Fact]
    public void ItAlsoWorksInAScriptWithItsOwnShaper()
    {
        IReadOnlyList<ShapedCluster> clusters = TextShaping.ShapeRun("\u0915\u00A0\u0915", Font(0x0020, 0x0915));
        Assert.Equal([2, 1, 2], clusters.SelectMany(c => c.Glyphs.ToArray()).Select(g => g.GlyphId));
    }

    [Fact]
    public void AChainPrefersAFaceWithTheSpaceItself()
    {
        var chain = new FontFallbackChain([Font(0x0061), Font(0x0020), Font(0x2009)]);
        Assert.Equal(2, chain.SelectFace(0x2009));
        Assert.Equal(1, chain.SelectFace(0x00A0));
        ShapedCluster space = chain.ShapeRun("a\u00A0")[1];
        Assert.Equal((1, 1, 510), (space.FaceIndex, space.Glyphs[0].GlyphId, space.Glyphs[0].XAdvance));
    }
}
