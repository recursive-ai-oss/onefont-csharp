namespace OneFont.Tests;

/// <summary>A Myanmar syllable is in its display order before the font's features see it.</summary>
public class MyanmarReorderTests
{
    // Glyph n + 1 stands for character n; the private-use characters are the glyphs the font's ligatures make.
    private static readonly int[] Characters = [0x1000, 0x1002, 0x1004, 0x1015, 0x1019, 0x101C, 0x1021, 0x102C, 0x102D, 0x102F, 0x1031, 0x1036, 0x1037, 0x1039, 0x103A, 0x103D, 0x103E, 0x1047, 0x25CC, 0xE000, 0xE001, 0xE002, 0xE003];

    private static int Glyph(int c) => Array.IndexOf(Characters, c) + 1;

    private static LookupSpec Ligature(int result, params int[] parts) =>
        new(4, 0, new Blob().U16(1).Ref(Blob.Cov(Glyph(parts[0]))).U16(1)
            .Ref(new Blob().U16(1).Ref(new Blob().U16([Glyph(result), parts.Length, .. parts.Skip(1).Select(Glyph)]))).Build());

    [Theory]
    [InlineData("\u1004\u103A\u1039\u1000", "\u1000\uE001")] // the kinzi is formed; its virama does not make a subjoined ka
    [InlineData("\u1000\u103D\u1031\u1037", "\u1031\u1000\uE002")] // medial wa and the dot below meet once the vowel has moved
    [InlineData("\u1019\u1004\u103A\u1039\u1002\u101C\u102C", "\u1019\u1002\uE001\u101C\u102C")] // mingala: la stays on the line
    [InlineData("\u1021\u1004\u103A\u1039\u1002\u101C\u102D\u1015\u103A", "\u1021\u1002\uE001\u101C\u102D\u1015\u103A")] // angaleik
    [InlineData("\u1000\u102F\u1036", "\u1000\u1036\u102F")] // anusvara ahead of the below vowel
    [InlineData("\u1047\u103E", "\u1047\u103E")] // a digit carries a medial without a dotted circle
    public void TheFeaturesSeeTheReorderedSyllable(string text, string expected)
    {
        byte[] gsub = LayoutFont.Table(false,
            [new FeatureSpec("abvs", 1, 2), new FeatureSpec("blwf", 0, 3)],
            [Ligature(0xE000, 0x1039, 0x1000), Ligature(0xE001, 0x1004, 0x103A, 0x1039), Ligature(0xE002, 0x103D, 0x1037), Ligature(0xE003, 0x1039, 0x101C)]);
        FontFace face = FontFace.Load(AatFont.BuildFor(Characters, ("GSUB", gsub)));
        IEnumerable<ShapedGlyph> glyphs = TextShaping.ShapeRun(text, face).SelectMany(c => c.Glyphs.ToArray());
        Assert.Equal(expected, string.Concat(glyphs.Select(g => (char)Characters[g.GlyphId - 1])));
    }
}
