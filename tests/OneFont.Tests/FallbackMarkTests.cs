namespace OneFont.Tests;

/// <summary>
/// Marks in a font with no GPOS table are placed by the glyphs' boxes. The expected offsets are what a reference shaper gives for the
/// same font.
/// </summary>
public class FallbackMarkTests
{
    private static GlyphOutline Box(int x0, int y0, int x1, int y1)
    {
        var b = new GlyphOutlineBuilder();
        b.MoveTo(x0, y0);
        b.LineTo(x0, y1);
        b.LineTo(x1, y1);
        b.LineTo(x1, y0);
        b.Close();
        return b.ToOutline();
    }

    // Letters 600 wide with a box from (130, 0) to (270, 450); marks with no advance, drawn from (-250, 500) to (-50, 650).
    private static FontFace Font()
    {
        var fb = new FontBuilder(1000) { FamilyName = "Marks", StyleName = "Regular" };
        foreach (int letter in new[] { 0x61, 0x5D1, 0x628 })
        {
            fb.Map(letter, fb.AddGlyph(Box(130, 0, 270, 450), 600));
        }

        foreach (int mark in new[] { 0x301, 0x302, 0x315, 0x31B, 0x323, 0x327, 0x345, 0x35C, 0x300, 0x5B8, 0x5B9, 0x5BC, 0x5BD, 0x5BF, 0x5C1, 0x5C2, 0x64E })
        {
            fb.Map(mark, fb.AddGlyph(Box(-250, 500, mark == 0x300 ? -49 : -50, 650), 0));
        }

        return FontFace.Load(fb.Build());
    }

    private static (int X, int Y)[] Marks(string text, bool rtl = false)
    {
        ShapedGlyph[] glyphs = [.. TextShaping.ShapeRun(text, Font(), rtl).SelectMany(c => c.Glyphs.ToArray())];
        return [.. glyphs.Skip(1).Select(g => (g.XOffset, g.YOffset))];
    }

    [Theory]
    [InlineData("a\u0301", -150, 12)] // above
    [InlineData("a\u0300", -151, 12)] // one unit wider: the half unit goes to the left
    [InlineData("a\u0323", -150, -712)] // below
    [InlineData("a\u0327", -150, -650)] // attached below: no gap
    [InlineData("a\u031B", 50, -25)] // attached above, to the right: comes down half the way
    [InlineData("a\u0315", 50, 12)] // above, to the right
    [InlineData("a\u035C", 150, -712)] // below two letters
    [InlineData("a\u0345", -150, 0)] // centered only
    public void AMarkGoesWhereItsCombiningClassSays(string text, int x, int y) => Assert.Equal([(x, y)], Marks(text));

    [Fact]
    public void MarksOfOneClassStackAndAnotherClassStartsAtTheLetter()
    {
        Assert.Equal([(-150, 12), (-150, 224)], Marks("a\u0301\u0302"));
        Assert.Equal([(-150, -712), (-150, 12)], Marks("a\u0323\u0301"));
    }

    [Theory]
    [InlineData("a\u00AD\u0301")]
    [InlineData("a\u200B\u0301")]
    [InlineData("a\u2060\u0301")]
    [InlineData("a\uFE0F\u0301")]
    public void AnInvisibleCharacterIsNotTheLetterOfAMark(string text)
    {
        ShapedGlyph[] glyphs = [.. TextShaping.ShapeRun(text, Font()).SelectMany(c => c.Glyphs.ToArray())];
        int pen = glyphs[..^1].Sum(g => g.XAdvance);
        Assert.Equal((-150 + 600, 12), (pen + glyphs[^1].XOffset, glyphs[^1].YOffset));
    }

    [Fact]
    public void ATallStackOfMarksStaysAboveItsLetter()
    {
        var fb = new FontBuilder(1000) { FamilyName = "Tall", StyleName = "Regular" };
        fb.Map(0x61, fb.AddGlyph(Box(0, 0, 100, 450), 600));
        fb.Map(0x301, fb.AddGlyph(Box(0, -16000, 100, 16000), 0));
        FontFace face = FontFace.Load(fb.Build());
        ShapedGlyph[] glyphs = [.. TextShaping.ShapeRun("a" + new string('\u0301', 70_000), face).SelectMany(c => c.Glyphs.ToArray())];
        Assert.All(glyphs.Skip(1), g => Assert.True(g.YOffset > 0));
    }

    [Theory]
    [InlineData("\u05D1\u05B8", 450, -712)]
    [InlineData("\u05D1\u05C1", 650, 12)] // shin dot: to the right
    [InlineData("\u05D1\u05C2", 250, 12)] // sin dot: to the left
    [InlineData("\u05D1\u05BC", 450, 0)] // dagesh: inside the letter
    [InlineData("\u05D1\u05BF", 450, -25)] // rafe: just above
    [InlineData("\u0628\u064E", 450, 12)]
    public void PointsAndVowelSignsHaveTheirOwnPlaces(string text, int x, int y) => Assert.Equal([(x, y)], Marks(text, rtl: true));

}
