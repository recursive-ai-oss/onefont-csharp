namespace OneFont.Tests;

/// <summary>A vowel sign written before its consonant stays behind a virama that shows.</summary>
public class PreBaseVowelTests
{
    // Glyph n + 1 stands for character n; the private-use character is the conjunct the font makes.
    private static readonly int[] Characters = [0x0DB4, 0x0DBA, 0x0DCA, 0x0DCF, 0x0DD9, 0x25CC, 0xE000];

    private static int Glyph(int c) => Array.IndexOf(Characters, c) + 1;

    [Theory]
    [InlineData("\u0DB4\u0DCA\u0DBA\u0DD9", false, "\u0DB4\u0DCA\u0DD9\u0DBA")]
    [InlineData("\u0DB4\u0DDA\u0DBA\u0DDD", false, "\u0DD9\u0DB4\u0DCA\u0DD9\u0DBA\u0DCF\u0DCA")]
    [InlineData("\u0DB4\u0DCA\u0DBA\u0DD9", true, "\u0DD9\uE000")] // a conjunct takes the vowel in front of it
    public void APreBaseVowelStopsAtAVisibleVirama(string text, bool conjunct, string expected)
    {
        byte[] ligature = new Blob().U16(1).Ref(Blob.Cov(Glyph(0x0DB4))).U16(1)
            .Ref(new Blob().U16(1).Ref(new Blob().U16(Glyph(0xE000), 3, Glyph(0x0DCA), Glyph(0x0DBA)))).Build();
        byte[] gsub = LayoutFont.Table(false, [new FeatureSpec(conjunct ? "akhn" : "zzzz", 0)], [new LookupSpec(4, 0, ligature)]);
        FontFace face = FontFace.Load(AatFont.BuildFor(Characters, ("GSUB", gsub)));
        IEnumerable<ShapedGlyph> glyphs = TextShaping.ShapeRun(text, face).SelectMany(c => c.Glyphs.ToArray());
        Assert.Equal(expected, string.Concat(glyphs.Select(g => (char)Characters[g.GlyphId - 1])));
    }
}
