using System.Text;
using OneFont;

namespace OneFont.Tests;

public class NoOutlineTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BitmapOnlyFontLoadsAndShapes(bool sbix)
    {
        FontFace face = FontFace.Load(MiniFont.BitmapOnly(sbix));
        Assert.False(face.HasOutlines);
        Assert.False(face.IsCff);
        Assert.Equal(2, face.GlyphCount);
        Assert.Equal(1, face.GetGlyphIndex(0x41));
        Assert.Equal(600, face.GetAdvance(1));

        IReadOnlyList<ShapedCluster> run = TextShaping.ShapeRun("AA", face);
        Assert.Equal(2, run.Count);
        Assert.All(run, c => Assert.Equal(1, c.Glyphs[0].GlyphId));
        Assert.All(run, c => Assert.Equal(600, c.Advance));

        Assert.True(face.GetOutline(1).IsEmpty);
        Assert.True(face.GetOutline(99).IsEmpty);
    }

    [Fact]
    public void MissingRequiredTableStillThrows()
    {
        byte[] font = MiniFont.BitmapOnly(false);
        int at = Encoding.ASCII.GetString(font).IndexOf("hmtx", StringComparison.Ordinal);
        font[at] = (byte)'x';
        Assert.Throws<FontFormatException>(() => FontFace.Load(font));
    }

    [Fact]
    public void OutlineFontsHaveOutlines()
    {
        Assert.True(FontFace.Load(TestFonts.Bytes(TestFonts.Regular)).HasOutlines);
        Assert.True(FontFace.Load(TestFonts.Bytes(TestFonts.Cff)).HasOutlines);
    }
}
