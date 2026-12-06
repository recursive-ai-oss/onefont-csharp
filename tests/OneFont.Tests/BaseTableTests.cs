using System.Buffers.Binary;

namespace OneFont.Tests;

/// <summary>The OpenType BASE table query (horizontal axis), checked against the values fontTools prints for the test fonts.</summary>
public class BaseTableTests
{
    private const string Diagnostic = "baseline/BaselineDiagnostic.ttf";
    private const string AlphabeticZero = "baseline/BaselineDiagnosticAlphabeticZero.ttf";

    [Theory]
    [InlineData("hang", 650)]
    [InlineData("icfb", 50)]
    [InlineData("icft", 650)]
    [InlineData("ideo", -50)]
    [InlineData("idtp", 750)]
    [InlineData("math", 450)]
    [InlineData("romn", 50)]
    public void ReadsEveryBaselineOfTheDiagnosticFont(string tag, int expected)
    {
        FontFace face = TestFonts.Public(Diagnostic);

        // DFLT is the only record; any other script falls back to it.
        Assert.True(face.TryGetBaseline(tag, "DFLT", out int units));
        Assert.Equal(expected, units);
        Assert.True(face.TryGetBaseline(tag, "latn", out units));
        Assert.Equal(expected, units);
        Assert.True(face.TryGetBaseline(tag, "hani", out units));
        Assert.Equal(expected, units);
    }

    [Fact]
    public void AlphabeticZeroVariantMovesRoman()
    {
        FontFace face = TestFonts.Public(AlphabeticZero);
        Assert.True(face.TryGetBaseline("romn", "latn", out int units));
        Assert.Equal(0, units);
        Assert.True(face.TryGetBaseline("ideo", "latn", out units));
        Assert.Equal(-50, units);
    }

    [Fact]
    public void UnknownBaselineIsFalse()
    {
        FontFace face = TestFonts.Public(Diagnostic);
        Assert.False(face.TryGetBaseline("alph", "DFLT", out int units));
        Assert.Equal(0, units);
    }

    [Fact]
    public void FontWithoutBaseTableIsFalse()
    {
        FontFace face = TestFonts.Noto;
        Assert.False(face.HasTable("BASE"));
        Assert.False(face.TryGetBaseline("romn", "latn", out int units));
        Assert.Equal(0, units);
    }

    [Fact]
    public void BadTagsAreArgumentErrors()
    {
        FontFace face = TestFonts.Public(Diagnostic);
        Assert.Throws<ArgumentNullException>(() => face.TryGetBaseline(null!, "latn", out _));
        Assert.Throws<ArgumentException>(() => face.TryGetBaseline("romnx", "latn", out _));
    }

    [Fact]
    public void QueriesDoNotAllocateOnceRead()
    {
        FontFace face = TestFonts.Public(Diagnostic);
        Assert.True(face.TryGetBaseline("romn", "latn", out _));
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            face.TryGetBaseline("ideo", "latn", out _);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void TruncatedTableNeverThrows()
    {
        byte[] font = TestFonts.Bytes(Diagnostic);
        int dirEntry = FindBaseEntry(font);
        int length = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(dirEntry + 12));

        for (int n = 0; n <= length; n++)
        {
            byte[] copy = (byte[])font.Clone();
            BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(dirEntry + 12), (uint)n);
            FontFace face = FontFace.Load(copy);
            foreach (string tag in new[] { "hang", "romn", "ideo" })
            {
                bool ok = face.TryGetBaseline(tag, "latn", out int units);
                Assert.True(ok || units == 0);
            }
        }

        Assert.True(FontFace.Load(font).TryGetBaseline("romn", "DFLT", out _));
    }

    [Fact]
    public void CorruptedTableNeverThrows()
    {
        byte[] font = TestFonts.Bytes(Diagnostic);
        int dirEntry = FindBaseEntry(font);
        int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(dirEntry + 8));
        int length = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(dirEntry + 12));

        foreach (byte fill in new byte[] { 0xFF, 0x00, 0x80, 0x7F })
        {
            for (int i = 0; i < length; i++)
            {
                byte[] copy = (byte[])font.Clone();
                copy[offset + i] = fill;
                FontFace face = FontFace.Load(copy);
                foreach (string tag in new[] { "hang", "icfb", "romn", "ideo", "math" })
                {
                    face.TryGetBaseline(tag, "latn", out _);
                    face.TryGetBaseline(tag, "DFLT", out _);
                }
            }
        }
    }

    private static int FindBaseEntry(byte[] font)
    {
        int numTables = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        for (int i = 0; i < numTables; i++)
        {
            int e = 12 + (i * 16);
            if (font[e] == 'B' && font[e + 1] == 'A' && font[e + 2] == 'S' && font[e + 3] == 'E')
            {
                return e;
            }
        }

        throw new InvalidOperationException("The test font has no BASE table.");
    }
}
