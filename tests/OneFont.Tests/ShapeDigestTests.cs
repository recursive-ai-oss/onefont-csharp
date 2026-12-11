using OneFont.Benchmarks;
using OneFont.Unicode;

namespace OneFont.Tests;

/// <summary>Shaping gives the same glyphs, clusters, advances and offsets as it did before it was made faster.</summary>
public class ShapeDigestTests
{
    [Fact]
    public void EveryTestFontAndTextShapesAsRecorded()
    {
        string data = Path.Combine(AppContext.BaseDirectory, "testdata");
        string[] expected = File.ReadAllLines(Path.Combine(data, "shaping", "digest.txt"));
        List<string> actual = DigestTool.Lines(data, null);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void GraphemeStartsOfShortCharactersMatchTheRules()
    {
        // Below U+0300 the cluster boundaries come from a shortcut; check it against the full rules for every pair, with CR and LF
        // in the mix.
        var starts = new byte[8];
        var text = new char[2];
        for (int a = 0; a < 0x300; a++)
        {
            for (int b = 0; b < 0x300; b++)
            {
                text[0] = (char)a;
                text[1] = (char)b;
                Graphemes.Fill(text, starts);
                int firstLength = Graphemes.NextLength(text);
                Assert.Equal(firstLength == 2 ? 0 : 1, starts[1]);
                Assert.Equal(1, starts[0]);
                Assert.Equal(1, starts[2]);
            }
        }
    }
}
