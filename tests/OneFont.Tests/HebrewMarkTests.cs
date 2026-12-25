namespace OneFont.Tests;

/// <summary>
/// The order Hebrew points reach a font in, whatever order they were typed in, and the presentation forms a letter takes in a font
/// that does not position marks. Glyph n + 1 of a test font stands for character n of <see cref="Characters"/>.
/// </summary>
public class HebrewMarkTests
{
    private static readonly int[] Characters =
        [0x0591, 0x05AE, 0x05B0, 0x05B4, 0x05B7, 0x05B8, 0x05BC, 0x05BD, 0x05C1, 0x05C7, 0x05D0, 0x05D9, 0x05DC, 0x05E9, 0xFB1D, 0xFB2A, 0xFB2C, 0xFB49];

    private static int Glyph(char c) => Array.IndexOf(Characters, c) + 1;

    private static FontFace Font(params (string Tag, byte[] Data)[] tables) => FontFace.Load(AatFont.BuildFor(Characters, tables));

    // A GPOS table whose one feature has an (empty-handed) pair lookup: what matters is which feature it is.
    private static (string, byte[]) Gpos(string feature) =>
        ("GPOS", LayoutFont.Table(true, [new FeatureSpec(feature, 0)], [new LookupSpec(1, 0, new Blob().U16(1).Ref(Blob.Cov(0)).U16(0).Build())]));

    private static string Shape(FontFace face, string text, ShapingOptions? options = null) =>
        string.Concat(TextShaping.ShapeRun(text, face, true, options).SelectMany(c => c.Glyphs.ToArray()).Select(g => (char)Characters[g.GlyphId - 1]));

    [Theory]
    [InlineData("\u05E9\u05B4\u05C1", "\u05E9\u05C1\u05B4")] // shin dot ahead of the vowel
    [InlineData("\u05E9\u05B8\u05BC\u05C1", "\u05E9\u05C1\u05BC\u05B8")] // then dagesh
    [InlineData("\u05DC\u05B4\u05B7", "\u05DC\u05B7\u05B4")] // patah ahead of hiriq
    [InlineData("\u05DC\u05B7\u05B4\u05BD", "\u05DC\u05B7\u05BD\u05B4")] // meteg between them
    [InlineData("\u05DC\u05B8\u05B0\u0591", "\u05DC\u05B8\u0591\u05B0")] // or an accent below
    [InlineData("\u05DC\u05C7\u05B0\u0591", "\u05DC\u05C7\u0591\u05B0")]
    [InlineData("\u05DC\u05AE\u0591", "\u05DC\u0591\u05AE")] // accents alone go by combining class
    [InlineData("\u05DC\u0591\u05B4", "\u05DC\u05B4\u0591")] // points ahead of accents
    public void PointsReachTheFontInItsOrder(string typed, string expected) => Assert.Equal(expected, Shape(Font(Gpos("mark")), typed));

    [Fact]
    public void TheFontsCompositionSeesTheDotNextToItsLetter()
    {
        // ccmp composes shin and shin dot only when they are neighbors, as the Hebrew fonts that draw them as one glyph do.
        byte[] ligatures = new Blob().U16(1).Ref(Blob.Cov(Glyph('\u05E9'))).U16(1)
            .Ref(new Blob().U16(1).Ref(new Blob().U16(Glyph('\uFB2A'), 2, Glyph('\u05C1')))).Build();
        byte[] gsub = LayoutFont.Table(false, [new FeatureSpec("ccmp", 0)], [new LookupSpec(4, 0, ligatures)]);
        Assert.Equal("\uFB2A\u05B4", Shape(Font(("GSUB", gsub), Gpos("mark")), "\u05E9\u05B4\u05C1"));
    }

    [Theory]
    [InlineData("\u05E9\u05B4\u05C1", "\uFB2A\u05B4")]
    [InlineData("\u05E9\u05B8\u05BC\u05C1", "\uFB2C\u05B8")] // one form after another
    [InlineData("\u05E9\u05BC", "\uFB49")]
    [InlineData("\u05D9\u05B4\u05B7", "\uFB1D\u05B7")] // the vowel between does not block hiriq
    [InlineData("\u05D0\u05B7", "\u05D0\u05B7")] // the font has no such form
    public void WithoutMarkPositioningALetterTakesItsPoints(string typed, string expected)
    {
        Assert.Equal(expected, Shape(Font(), typed));
        Assert.Equal(expected, Shape(Font(Gpos("kern")), typed));
    }

    [Fact]
    public void AMarkFeatureKeepsPointsApartUnlessItIsSwitchedOff()
    {
        FontFace face = Font(Gpos("mark"));
        Assert.Equal("\u05E9\u05C1", Shape(face, "\u05E9\u05C1"));
        var off = new ShapingOptions();
        off.Features.Add(FontFeature.Off("mark"));
        Assert.Equal("\uFB2A", Shape(face, "\u05E9\u05C1", off));
    }

    [Theory]
    [InlineData("\uFB2C\u05B8", "\u05E9\u05C1\u05BC\u05B8")]
    [InlineData("\uFB1D\u05B8", "\u05D9\u05B8\u05B4")]
    [InlineData("\uFB49\u05B0", "\u05E9\u05BC\u05B0")]
    public void APresentationFormWithPointsIsTakenApartWhereMarksArePositioned(string typed, string expected)
    {
        Assert.Equal(expected, Shape(Font(Gpos("mark")), typed));
        Assert.Equal(expected, Shape(Font(Gpos("mark")), expected));
    }

    [Fact]
    public void APresentationFormStaysWithoutPointsOrWithoutMarkPositioning()
    {
        Assert.Equal("\uFB2A", Shape(Font(Gpos("mark")), "\uFB2A"));
        Assert.Equal("\uFB2C\u05B8", Shape(Font(), "\uFB2C\u05B8"));
    }

    [Fact]
    public void ComposedAndMovedMarksStayInTheirLettersCluster()
    {
        IReadOnlyList<ShapedCluster> clusters = TextShaping.ShapeRun("\u05E9\u05B4\u05C1\u05DC", Font(), true);
        Assert.Equal([(0, 3, 2), (3, 1, 1)], clusters.Select(c => (c.Start, c.Length, c.Glyphs.ToArray().Length)));
    }

    [Fact]
    public void ARowOfMoreThanThirtyTwoMarksStaysAsTyped()
    {
        FontFace face = Font(Gpos("mark"));
        string marks = new('\u05B4', 31);
        Assert.Equal("\u05E9\u05C1" + marks, Shape(face, "\u05E9" + marks + "\u05C1"));
        Assert.Equal("\u05E9" + marks + "\u05B4\u05C1", Shape(face, "\u05E9" + marks + "\u05B4\u05C1"));
    }
}
