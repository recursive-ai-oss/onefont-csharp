namespace OneFont.Tests;

/// <summary>A Khmer pre-base vowel is out of the way before the font's features see the cluster.</summary>
public class KhmerReorderTests
{
    // Glyph n + 1 stands for character n; the private-use character is the form the font's ligature makes.
    private static readonly int[] Characters = [0x1780, 0x17B8, 0x17C1, 0x17C9, 0x25CC, 0xE000];

    private static int Glyph(int c) => Array.IndexOf(Characters, c) + 1;

    [Fact]
    public void TheShifterMeetsTheAboveVowel()
    {
        byte[] ligature = new Blob().U16(1).Ref(Blob.Cov(Glyph(0x17C9))).U16(1)
            .Ref(new Blob().U16(1).Ref(new Blob().U16(Glyph(0xE000), 2, Glyph(0x17B8)))).Build();
        byte[] gsub = LayoutFont.Table(false, [new FeatureSpec("blwf", 0)], [new LookupSpec(4, 0, ligature)]);
        FontFace face = FontFace.Load(AatFont.BuildFor(Characters, ("GSUB", gsub)));
        IEnumerable<ShapedGlyph> glyphs = TextShaping.ShapeRun("\u1780\u17C9\u17C1\u17B8", face).SelectMany(c => c.Glyphs.ToArray());
        Assert.Equal("\u17C1\u1780\uE000", string.Concat(glyphs.Select(g => (char)Characters[g.GlyphId - 1])));
    }
}
