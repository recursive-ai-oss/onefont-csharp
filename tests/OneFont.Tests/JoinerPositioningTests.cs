namespace OneFont.Tests;

/// <summary>Positioning looks through joiners, which take no room.</summary>
public class JoinerPositioningTests
{
    // Glyph n + 1 stands for character n.
    private static readonly int[] Characters = [0x0061, 0x0301, 0x034F, 0x200C, 0x200D];

    private static int Glyph(int c) => Array.IndexOf(Characters, c) + 1;

    [Theory]
    [InlineData("a\u200Ca")]
    [InlineData("a\u200Da")]
    [InlineData("a\u034Fa")]
    public void APairKernsAcrossAJoiner(string text)
    {
        // PairPos format 1: the pair (a, a) moves the second letter closer.
        byte[] pair = new Blob().U16(1).Ref(Blob.Cov(Glyph(0x61))).U16(4, 0, 1).Ref(new Blob().U16(1, Glyph(0x61), 0xFFCE)).Build();
        byte[] gpos = LayoutFont.Table(true, [new FeatureSpec("kern", 0)], [new LookupSpec(2, 0, pair)]);
        FontFace face = FontFace.Load(AatFont.BuildFor(Characters, ("GPOS", gpos)));
        IReadOnlyList<ShapedCluster> clusters = TextShaping.ShapeRun(text, face);
        ShapedGlyph first = clusters[0].Glyphs.ToArray()[0];
        Assert.Equal(face.GetAdvance(first.GlyphId) - 50, first.XAdvance);
    }

    [Theory]
    [InlineData("a\u200C\u0301", true)]
    [InlineData("a\u034F\u0301", true)]
    [InlineData("a\u200D\u0301", false)]
    public void AMarkReachesItsLetterAcrossANonJoiner(string text, bool attaches)
    {
        // MarkBasePos format 1: the accent's anchor goes 300 units above the letter's origin.
        byte[] sub = new Blob().U16(1).Ref(Blob.Cov(Glyph(0x301))).Ref(Blob.Cov(Glyph(0x61))).U16(1)
            .Ref(new Blob().U16(1, 0).Ref(Blob.Anchor(0, 0))).Ref(new Blob().U16(1).Ref(Blob.Anchor(0, 300))).Build();
        byte[] gpos = LayoutFont.Table(true, [new FeatureSpec("mark", 0)], [new LookupSpec(4, 0, sub)]);
        FontFace face = FontFace.Load(AatFont.BuildFor(Characters, ("GPOS", gpos)));
        ShapedGlyph mark = TextShaping.ShapeRun(text, face).SelectMany(c => c.Glyphs.ToArray()).Last();
        Assert.Equal(attaches ? 300 : 0, mark.YOffset);
    }

    [Theory]
    [InlineData(true, 0)] // placed, then attached: the anchors replace the placement
    [InlineData(false, -60)] // attached, then placed: the placement adds
    public void AttachingAMarkReplacesAnEarlierPlacement(bool placedFirst, int x)
    {
        byte[] place = new Blob().U16(1).Ref(Blob.Cov(Glyph(0x301))).U16(1, 0xFFC4).Build();
        byte[] attach = new Blob().U16(1).Ref(Blob.Cov(Glyph(0x301))).Ref(Blob.Cov(Glyph(0x61))).U16(1)
            .Ref(new Blob().U16(1, 0).Ref(Blob.Anchor(0, 0))).Ref(new Blob().U16(1).Ref(Blob.Anchor(0, 300))).Build();
        LookupSpec single = new(1, 0, place), mark = new(4, 0, attach);
        byte[] gpos = LayoutFont.Table(true, [new FeatureSpec("mark", 0, 1)], placedFirst ? [single, mark] : [mark, single]);
        FontFace face = FontFace.Load(AatFont.BuildFor(Characters, ("GPOS", gpos)));
        ShapedGlyph accent = TextShaping.ShapeRun("a\u0301", face).SelectMany(c => c.Glyphs.ToArray()).Last();
        Assert.Equal((x - face.GetAdvance(Glyph(0x61)), 300), (accent.XOffset, accent.YOffset));
    }
}
