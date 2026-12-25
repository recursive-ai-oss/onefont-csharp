namespace OneFont.Tests;

/// <summary>A character the font lacks is shown with the parts of its canonical decomposition the font has.</summary>
public class DecompositionTests
{
    // Glyph n + 1 stands for character n.
    private static readonly int[] Letters = [0x0041, 0x0065, 0x0113, 0x0301, 0x0304, 0x030A];

    private static FontFace Font(params int[] characters) => FontFace.Load(AatFont.BuildFor(characters));

    private static string Shape(int[] characters, string text) =>
        string.Concat(TextShaping.ShapeRun(text, Font(characters)).SelectMany(c => c.Glyphs.ToArray())
            .Select(g => g.GlyphId == 0 ? '?' : (char)characters[g.GlyphId - 1]));

    [Theory]
    [InlineData("\u1E17", "\u0113\u0301")] // e with macron and acute: the font has e with macron
    [InlineData("\u212B", "A\u030A")] // the angstrom sign stands for one character, itself composed
    [InlineData("\u00E9", "e\u0301")]
    [InlineData("\u00E8", "?")] // no grave accent in the font
    public void AMissingCharacterIsSpelledWithItsParts(string typed, string expected) => Assert.Equal(expected, Shape(Letters, typed));

    [Fact]
    public void ItIsTakenApartNoFurtherThanNeeded() => Assert.Equal("e\u0304\u0301", Shape([0x0065, 0x0301, 0x0304], "\u1E17"));

    [Fact]
    public void ThePartsShareTheCharactersCluster()
    {
        IReadOnlyList<ShapedCluster> clusters = TextShaping.ShapeRun("A\u1E17A", Font(Letters));
        Assert.Equal([(0, 1, 1), (1, 1, 2), (2, 1, 1)], clusters.Select(c => (c.Start, c.Length, c.Glyphs.ToArray().Length)));
    }

    [Fact]
    public void AChainPrefersAFaceWithTheCharacterItself()
    {
        var chain = new FontFallbackChain([Font(0x0061), Font(Letters), Font(0x00E9)]);
        Assert.Equal(2, chain.SelectFace(0x00E9)); // a later face draws it composed, as before
        Assert.Equal(1, chain.SelectFace(0x1E17)); // no face has it: the first that can spell it
        Assert.Equal(0, chain.SelectFace(0x00E8));
    }
}
