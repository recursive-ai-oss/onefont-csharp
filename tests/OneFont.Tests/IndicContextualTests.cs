namespace OneFont.Tests;

/// <summary>Indic runs take a font's contextual alternates (rclt), which fonts use for word-final forms of vowel signs.</summary>
public class IndicContextualTests
{
    // Glyph n + 1 stands for character n; the last one stands for the word-final form of the vowel sign.
    private static readonly int[] Characters = [0x0020, 0x0995, 0x09BE, 0x200C, 0xE000];

    private static int Glyph(int c) => Array.IndexOf(Characters, c) + 1;

    [Theory]
    [InlineData("\u0995\u09BE", true)]
    [InlineData("\u0995\u09BE \u0995", true)]
    [InlineData("\u0995\u09BE\u0995", false)]
    [InlineData("\u0995\u09BE\u200C\u0995", false)] // the letter after the non-joiner still follows
    public void AVowelSignTakesItsFinalFormOnlyAtTheEndOfAWord(string text, bool final)
    {
        // Chained context format 3: before a letter nothing happens; otherwise the sign is replaced.
        byte[] before = new Blob().U16(3, 0, 1).Ref(Blob.Cov(Glyph(0x09BE))).U16(1).Ref(Blob.Cov(Glyph(0x0995))).U16(0).Build();
        byte[] elsewhere = new Blob().U16(3, 0, 1).Ref(Blob.Cov(Glyph(0x09BE))).U16(0, 1, 0, 1).Build();
        byte[] single = new Blob().U16(1).Ref(Blob.Cov(Glyph(0x09BE))).U16(Glyph(0xE000) - Glyph(0x09BE)).Build();
        byte[] gsub = LayoutFont.Table(false, [new FeatureSpec("rclt", 0)], [new LookupSpec(6, 0, before, elsewhere), new LookupSpec(1, 0, single)]);
        FontFace face = FontFace.Load(AatFont.BuildFor(Characters, ("GSUB", gsub)));

        int[] glyphs = [.. TextShaping.ShapeRun(text, face).SelectMany(c => c.Glyphs.ToArray()).Select(g => g.GlyphId)];

        Assert.Equal(Glyph(final ? 0xE000 : 0x09BE), glyphs[1]);
    }
}
