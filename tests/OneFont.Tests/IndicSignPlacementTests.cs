namespace OneFont.Tests;

/// <summary>Which side of a subjoined consonant a vowel sign goes, script by script.</summary>
public class IndicSignPlacementTests
{
    // The private-use character is the subjoined form the font makes of virama and the second consonant.
    [Theory]
    [InlineData(0x0CA8, 0x0CCD, 0x0CC1, true)]
    [InlineData(0x0CA8, 0x0CCD, 0x0CBF, true)] // the i sign meets its base, for the fonts that draw the two as one
    [InlineData(0x0CA8, 0x0CCD, 0x0CC3, false)]
    [InlineData(0x0C28, 0x0C4D, 0x0C41, true)]
    [InlineData(0x0C28, 0x0C4D, 0x0C43, false)]
    [InlineData(0x0B28, 0x0B4D, 0x0B3F, true)]
    [InlineData(0x0B28, 0x0B4D, 0x0B01, true)]
    public void ASignTakesItsSideOfTheSubjoinedConsonant(int consonant, int virama, int sign, bool signFirst)
    {
        int[] characters = [.. new[] { consonant, virama, sign, 0x25CC, 0xE000 }.Order()];
        int Glyph(int c) => Array.IndexOf(characters, c) + 1;
        byte[] subjoined = new Blob().U16(1).Ref(Blob.Cov(Glyph(virama))).U16(1)
            .Ref(new Blob().U16(1).Ref(new Blob().U16(Glyph(0xE000), 2, Glyph(consonant)))).Build();
        byte[] gsub = LayoutFont.Table(false, [new FeatureSpec("blwf", 0)], [new LookupSpec(4, 0, subjoined)]);
        FontFace face = FontFace.Load(AatFont.BuildFor(characters, ("GSUB", gsub)));
        string text = string.Concat(new[] { consonant, virama, consonant, sign }.Select(c => (char)c));
        int[] expected = signFirst ? [consonant, sign, 0xE000] : [consonant, 0xE000, sign];
        IEnumerable<ShapedGlyph> glyphs = TextShaping.ShapeRun(text, face).SelectMany(c => c.Glyphs.ToArray());
        Assert.Equal(expected, glyphs.Select(g => characters[g.GlyphId - 1]));
    }

    // After an independent vowel a consonant that the font joins to nothing is not the base, so a sign typed after it stays there.
    [Theory]
    [InlineData(0x0C85, 0x0CCD, 0x0CA8, 0x0CC1)]
    [InlineData(0x0C05, 0x0C4D, 0x0C28, 0x0C41)]
    [InlineData(0x0B07, 0x0B4D, 0x0B28, 0x0B41)]
    [InlineData(0x0987, 0x09CD, 0x09B2, 0x09E2)]
    public void AfterAVowelASignStaysBehindAConsonantThatJoinsNothing(int vowel, int virama, int consonant, int sign)
    {
        int[] characters = [.. new[] { vowel, consonant, virama, sign, 0x25CC }.Order()];
        FontFace face = FontFace.Load(AatFont.BuildFor(characters, ("GSUB", LayoutFont.Table(false, [], []))));
        string text = string.Concat(new[] { vowel, virama, consonant, sign }.Select(c => (char)c));
        IEnumerable<ShapedGlyph> glyphs = TextShaping.ShapeRun(text, face).SelectMany(c => c.Glyphs.ToArray());
        Assert.Equal([vowel, virama, consonant, sign], glyphs.Select(g => characters[g.GlyphId - 1]));
    }
}
