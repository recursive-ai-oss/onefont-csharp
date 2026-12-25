namespace OneFont.Tests;

/// <summary>Where a reph goes when a consonant before the base keeps its virama.</summary>
public class RephPlacementTests
{
    // Glyph n + 1 stands for character n; the private-use character is the reph.
    private static readonly int[] Characters = [0x0921, 0x0930, 0x0938, 0x094D, 0x25CC, 0xE000];

    private static int Glyph(int c) => Array.IndexOf(Characters, c) + 1;

    [Theory]
    [InlineData("\u0930\u094D\u0921\u094D\u0938", "\u0921\u094D\uE000\u0938")]
    [InlineData("\u0930\u094D\u0938", "\u0938\uE000")]
    public void TheRephStaysWithAVisibleVirama(string text, string expected)
    {
        byte[] reph = new Blob().U16(1).Ref(Blob.Cov(Glyph(0x0930))).U16(1)
            .Ref(new Blob().U16(1).Ref(new Blob().U16(Glyph(0xE000), 2, Glyph(0x094D)))).Build();
        byte[] gsub = LayoutFont.Table(false, [new FeatureSpec("rphf", 0)], [new LookupSpec(4, 0, reph)]);
        FontFace face = FontFace.Load(AatFont.BuildFor(Characters, ("GSUB", gsub)));
        IEnumerable<ShapedGlyph> glyphs = TextShaping.ShapeRun(text, face).SelectMany(c => c.Glyphs.ToArray());
        Assert.Equal(expected, string.Concat(glyphs.Select(g => (char)Characters[g.GlyphId - 1])));
    }
}
