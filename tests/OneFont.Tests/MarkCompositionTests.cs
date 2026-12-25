namespace OneFont.Tests;

/// <summary>A letter and its marks reach the font in canonical order and composed where the font has the letter.</summary>
public class MarkCompositionTests
{
    // Glyph n + 1 stands for character n.
    private static readonly int[] Characters =
        [0x0065, 0x00E9, 0x00EA, 0x0301, 0x0302, 0x0323, 0x034F, 0x0623, 0x0627, 0x0628, 0x064E, 0x0651, 0x0654, 0x1EB9, 0x1EC7];

    [Theory]
    [InlineData("e\u0301", "\u00E9", false)]
    [InlineData("e\u0302\u0323", "\u1EC7", false)] // the dot below goes first, by combining class
    [InlineData("\u00EA\u0323", "\u1EC7", false)] // a letter typed composed is taken apart for it
    [InlineData("\u00E9\u0323", "\u1EB9\u0301", false)]
    [InlineData("e\u034F\u0301", "e\u034F\u0301", false)] // the grapheme joiner keeps them apart
    [InlineData("\u0627\u064E\u0654", "\u0623\u064E", true)]
    [InlineData("\u0628\u064E\u0651", "\u0628\u0651\u064E", true)] // shadda ahead of the vowel (UAX #53)
    public void MarksAreOrderedAndComposed(string typed, string expected, bool rightToLeft)
    {
        FontFace face = FontFace.Load(AatFont.BuildFor(Characters));
        IEnumerable<ShapedGlyph> glyphs = TextShaping.ShapeRun(typed, face, rightToLeft).SelectMany(c => c.Glyphs.ToArray());
        Assert.Equal(expected, string.Concat(glyphs.Select(g => (char)Characters[g.GlyphId - 1])));
    }
}
