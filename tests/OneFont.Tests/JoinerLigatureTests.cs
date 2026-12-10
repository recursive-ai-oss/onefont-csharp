using OneFont;

namespace OneFont.Tests;

public class JoinerLigatureTests
{
    private static GlyphOutline Box()
    {
        var b = new GlyphOutlineBuilder();
        b.MoveTo(0, 0);
        b.LineTo(400, 0);
        b.LineTo(400, 700);
        b.Close();
        return b.ToOutline();
    }

    private static (FontFace Face, int[] Glyphs) Font(bool mapJoiner, bool mapSelector)
    {
        var fb = new FontBuilder(1000);
        int a = fb.AddGlyph(Box(), 500);
        int b = fb.AddGlyph(Box(), 600);
        int c = fb.AddGlyph(Box(), 700);
        int l1 = fb.AddGlyph(Box(), 800);
        int l2 = fb.AddGlyph(Box(), 900);
        int zwj = fb.AddGlyph(null, 300);
        int vs = fb.AddGlyph(null, 250);
        fb.Map('A', a);
        fb.Map('B', b);
        fb.Map('C', c);
        if (mapJoiner)
        {
            fb.Map(0x200D, zwj);
        }

        if (mapSelector)
        {
            fb.Map(0xFE0F, vs);
        }

        fb.MapSequence([0x200D, 'B'], l1);
        fb.MapSequence([0x200D, 'C'], l2);
        return (FontFace.Load(fb.Build()), [a, b, c, l1, l2, zwj, vs]);
    }

    private static int[] Glyphs(FontFace face, string text) =>
        [.. TextShaping.ShapeRun(text, face).SelectMany(cl => cl.Glyphs.ToArray().Select(g => g.GlyphId))];

    [Fact]
    public void ALigatureThatStartsWithAJoinerKeepsItsGlyph()
    {
        (FontFace face, int[] g) = Font(true, false);
        Assert.Equal([g[0], g[3]], Glyphs(face, "A\u200DB"));
    }

    [Fact]
    public void JoinerLigaturesInAChainAllSurvive()
    {
        (FontFace face, int[] g) = Font(true, false);
        Assert.Equal([g[0], g[3], g[4]], Glyphs(face, "A\u200DB\u200DC"));
        IReadOnlyList<ShapedCluster> run = TextShaping.ShapeRun("A\u200DB\u200DC", face);
        // Clusters follow grapheme boundaries (a joiner extends the letter before it) and still cover the text in order.
        Assert.Equal([(0, 2), (2, 3)], run.Select(c => (c.Start, c.Length)));
        Assert.Equal(500 + 800 + 900, run.Sum(c => c.Advance));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AJoinerLeftAsItsOwnGlyphIsHidden(bool mapped)
    {
        (FontFace face, int[] g) = Font(mapped, false);
        Assert.Equal([g[0], g[0]], Glyphs(face, "A\u200DA"));
        Assert.Equal([g[0], g[0]], Glyphs(face, "A\u200C\u200DA"));
    }

    [Fact]
    public void AMappedSelectorStaysAGlyphOfItsOwnForTheCaller()
    {
        // OneFont reports a selector that survives as its own glyph; hiding it (no room, no drawing) is the caller's call.
        (FontFace face, int[] g) = Font(true, true);
        Assert.Equal([g[0], g[6], g[2]], Glyphs(face, "A\uFE0FC"));
    }
}
