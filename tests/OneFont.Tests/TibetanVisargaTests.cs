namespace OneFont.Tests;

public class TibetanVisargaTests
{
    // Glyph n + 1 stands for character n.
    private static readonly int[] Characters = [0x0F0B, 0x0F51, 0x0F7F, 0x25CC];

    [Theory]
    [InlineData("\u0F7F")]
    [InlineData("\u0F51\u0F0B\u0F7F")]
    public void TheVisargaNeedsNoDottedCircle(string text)
    {
        FontFace face = FontFace.Load(AatFont.BuildFor(Characters));
        IEnumerable<ShapedGlyph> glyphs = TextShaping.ShapeRun(text, face).SelectMany(c => c.Glyphs.ToArray());
        Assert.Equal(text, string.Concat(glyphs.Select(g => (char)Characters[g.GlyphId - 1])));
    }
}
