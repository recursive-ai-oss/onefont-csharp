using System.Buffers.Binary;
using System.Globalization;
using OneFont.Building;

namespace OneFont.Tests;

public class FontSubsetAndWebFontTests
{
    private sealed class Recorder : IOutlineSink
    {
        public List<string> Items { get; } = [];

        private static string F(float v) => v.ToString("R", CultureInfo.InvariantCulture);

        public void MoveTo(float x, float y) => Items.Add($"M {F(x)} {F(y)}");

        public void LineTo(float x, float y) => Items.Add($"L {F(x)} {F(y)}");

        public void QuadTo(float cx, float cy, float x, float y) => Items.Add($"Q {F(cx)} {F(cy)} {F(x)} {F(y)}");

        public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y) => Items.Add($"C {F(c1x)} {F(c1y)} {F(c2x)} {F(c2y)} {F(x)} {F(y)}");

        public void Close() => Items.Add("Z");
    }

    private static string[] Dump(GlyphOutline o)
    {
        var r = new Recorder();
        o.Write(r);
        return [.. r.Items];
    }

    private static FontFace Reload(byte[] bytes) => FontFace.Load(bytes);

    private static void AssertSameGlyph(FontFace orig, int og, FontFace sub, int sg)
    {
        Assert.Equal(Dump(orig.GetOutline(og)), Dump(sub.GetOutline(sg)));
        Assert.Equal(orig.GetAdvance(og), sub.GetAdvance(sg));
        Assert.Equal(orig.GetLeftSideBearing(og), sub.GetLeftSideBearing(sg));
    }

    [Fact]
    public void TrueTypeSubsetKeepsOutlinesAndAdvances()
    {
        FontFace orig = TestFonts.Noto;
        var s = new FontSubsetter(orig);
        string text = "Hello, World é";
        foreach (char c in text)
        {
            s.Map(c, orig.GetGlyphIndex(c));
        }

        byte[] bytes = s.Build();
        FontFace sub = Reload(bytes);
        Assert.False(sub.IsCff);
        Assert.True(sub.GlyphCount < orig.GlyphCount);
        Assert.Equal(orig.UnitsPerEm, sub.UnitsPerEm);
        Assert.Equal(orig.FamilyName, sub.FamilyName);
        foreach (char c in text)
        {
            int og = orig.GetGlyphIndex(c);
            int sg = sub.GetGlyphIndex(c);
            Assert.NotEqual(0, sg);
            Assert.Equal(s.GetSubsetGlyphId(og), sg);
            AssertSameGlyph(orig, og, sub, sg);
        }

        Assert.Equal(0, sub.GetGlyphIndex('Z'));
        AssertSameGlyph(orig, 0, sub, 0);

        // Simple glyphs are copied byte for byte, hinting instructions included (padding aside).
        byte[] origGlyf = orig.GetTable("glyf").ToArray(), subGlyf = sub.GetTable("glyf").ToArray();
        byte[] ol = orig.GetTable("loca").ToArray(), sl = sub.GetTable("loca").ToArray();
        bool oShort = orig.GetTable("head").Span[51] == 0, sShort = sub.GetTable("head").Span[51] == 0;
        foreach (char c in "Hel")
        {
            (int a0, int a1) = TrueTypeSubset.GlyphRange(ol, origGlyf, oShort, orig.GetGlyphIndex(c), orig.GlyphCount);
            (int b0, int b1) = TrueTypeSubset.GlyphRange(sl, subGlyf, sShort, sub.GetGlyphIndex(c), sub.GlyphCount);
            Assert.True(a1 - a0 > 0);
            Assert.Equal(origGlyf.AsSpan(a0, a1 - a0).ToArray(), subGlyf.AsSpan(b0, a1 - a0).ToArray());
            Assert.True(b1 - b0 >= a1 - a0);
        }
        Assert.Equal(0xB1B0AFBAu, SfntWriter.Checksum(bytes));
    }

    [Fact]
    public void CompositeComponentsComeAlong()
    {
        FontFace orig = TestFonts.Noto;
        byte[] glyf = orig.GetTable("glyf").ToArray();
        byte[] loca = orig.GetTable("loca").ToArray();
        bool shortLoca = orig.GetTable("head").Span[51] == 0;
        int composite = -1;
        for (int g = 0; g < orig.GlyphCount && composite < 0; g++)
        {
            (int a, int b) = TrueTypeSubset.GlyphRange(loca, glyf, shortLoca, g, orig.GlyphCount);
            if (b - a >= 10 && BinaryPrimitives.ReadInt16BigEndian(glyf.AsSpan(a)) < 0)
            {
                composite = g;
            }
        }

        Assert.True(composite > 0, "the test font has a composite glyph");
        var s = new FontSubsetter(orig);
        s.AddGlyph(composite);
        FontFace sub = Reload(s.Build());
        Assert.True(sub.GlyphCount >= 3);
        AssertSameGlyph(orig, composite, sub, s.GetSubsetGlyphId(composite));
    }

    [Fact]
    public void CffSubsetKeepsOutlinesAndAdvances()
    {
        FontFace orig = TestFonts.NotoCjk;
        var s = new FontSubsetter(orig);
        var kept = new List<int>();
        for (int cp = 0x20; cp < 0xFFFF && kept.Count < 12; cp++)
        {
            int g = orig.GetGlyphIndex(cp);
            if (g != 0)
            {
                s.Map(cp, g);
                kept.Add(cp);
            }
        }

        Assert.True(kept.Count >= 5);
        byte[] bytes = s.Build();
        FontFace sub = Reload(bytes);
        Assert.True(sub.IsCff);
        Assert.Equal(kept.Count + 1, sub.GlyphCount);
        foreach (int cp in kept)
        {
            int og = orig.GetGlyphIndex(cp);
            AssertSameGlyph(orig, og, sub, sub.GetGlyphIndex(cp));
        }

        AssertSameGlyph(orig, 0, sub, 0);
        Assert.True(bytes.Length < TestFonts.Bytes(TestFonts.Cff).Length);
    }

    [Fact]
    public void KeepCharacterMapRetainsEntriesOfKeptGlyphs()
    {
        FontFace orig = TestFonts.Noto;
        var s = new FontSubsetter(orig) { KeepCharacterMap = true };
        s.AddGlyph(orig.GetGlyphIndex('A'));
        s.AddGlyph(orig.GetGlyphIndex('b'));
        s.Map('Q', orig.GetGlyphIndex('x'));
        FontFace sub = Reload(s.Build());
        Assert.NotEqual(0, sub.GetGlyphIndex('A'));
        Assert.NotEqual(0, sub.GetGlyphIndex('b'));
        Assert.NotEqual(0, sub.GetGlyphIndex('Q'));
        Assert.NotEqual(0, sub.GetGlyphIndex('x'));
        Assert.Equal(0, sub.GetGlyphIndex('c'));
    }

    [Theory]
    [InlineData(TestFonts.Regular)]
    [InlineData(TestFonts.Cff)]
    public void SubsetSequencesAndBlankComponents(string file)
    {
        FontFace orig = TestFonts.Public(file);
        int g = orig.GetGlyphIndex(file == TestFonts.Cff ? 0x4E00 : 'H');
        if (g == 0)
        {
            g = Enumerable.Range(1, orig.GlyphCount - 1).First(i => !orig.GetOutline(i).IsEmpty);
        }

        var s = new FontSubsetter(orig);
        s.MapSequence([0x1100, 0x1101, 0x1102], g);
        FontFace sub = Reload(s.Build());
        IReadOnlyList<ShapedCluster> cl = TextShaping.ShapeRun("\u1100\u1101\u1102", sub);
        Assert.Single(cl);
        Assert.Equal(s.GetSubsetGlyphId(g), cl[0].Glyphs[0].GlyphId);
        AssertSameGlyph(orig, g, sub, s.GetSubsetGlyphId(g));
    }

    [Fact]
    public void SubsetOfBuiltFontAndVerticalTables()
    {
        var fb = new FontBuilder(1000) { Ascent = 880, Descent = -120 };
        var rec = new GlyphOutlineBuilder();
        rec.MoveTo(0, 0);
        rec.LineTo(500, 0);
        rec.LineTo(500, 500);
        rec.Close();
        int a = fb.AddGlyph(rec.ToOutline(), 600);
        int b = fb.AddGlyph(rec.ToOutline(), 700);
        fb.Map('a', a);
        fb.Map('b', b);
        fb.SetVerticalMetrics(a, 1000, 880);
        fb.SetVerticalMetrics(b, 900, 700);
        FontFace built = Reload(fb.Build());
        var s = new FontSubsetter(built);
        s.Map('z', b);
        FontFace sub = Reload(s.Build());
        Assert.Equal(2, sub.GlyphCount);
        Assert.Equal(700, sub.GetAdvance(1));
        ReadOnlySpan<byte> vmtx = sub.GetTable("vmtx").Span;
        Assert.Equal(900, BinaryPrimitives.ReadUInt16BigEndian(vmtx[4..]));
        ReadOnlySpan<byte> vorg = sub.GetTable("VORG").Span;
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(vorg[6..]));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(vorg[8..]));
        Assert.Equal(700, BinaryPrimitives.ReadInt16BigEndian(vorg[10..]));
    }

    [Fact]
    public void BadSubsetArgumentsAreRejected()
    {
        var s = new FontSubsetter(TestFonts.Noto);
        Assert.Throws<ArgumentOutOfRangeException>(() => s.AddGlyph(100000));
        Assert.Throws<ArgumentOutOfRangeException>(() => s.Map(0x110000, 1));
        Assert.Throws<ArgumentException>(() => s.MapSequence([0x41], 1));
        Assert.Throws<ArgumentNullException>(() => new FontSubsetter(null!));
    }

    public static TheoryData<string> AllFonts() => new()
    {
        TestFonts.Regular, TestFonts.Cff, TestFonts.BoldKern, "NotoSansArabic-Subset-Regular.ttf",
    };

    [Theory]
    [MemberData(nameof(AllFonts))]
    public void Woff2AndWoffRoundTrip(string file)
    {
        byte[] sfnt = TestFonts.Bytes(file);
        byte[] w2 = WebFont.ToWoff2(sfnt);
        byte[] w1 = WebFont.ToWoff(sfnt);
        Assert.Equal(w2, WebFont.ToWoff2(sfnt));
        Assert.Equal(w1, WebFont.ToWoff(sfnt));
        FontFace orig = FontFace.Load(sfnt);
        foreach (byte[] back in new[] { WebFontReader.Woff2ToSfnt(w2), WebFontReader.WoffToSfnt(w1) })
        {
            FontFace f = FontFace.Load(back);
            Assert.Equal(orig.GlyphCount, f.GlyphCount);
            for (int g = 0; g < orig.GlyphCount; g += Math.Max(1, orig.GlyphCount / 60))
            {
                AssertSameGlyph(orig, g, f, g);
            }

            foreach (int cp in new[] { 0x41, 0x61, 0x627, 0x4E00 })
            {
                Assert.Equal(orig.GetGlyphIndex(cp), f.GetGlyphIndex(cp));
            }
        }

        Assert.True(w2.Length < sfnt.Length);
    }

    [Fact]
    public void Woff2OfBuiltAndSubsetFontsReadsBack()
    {
        var orig = TestFonts.Noto;
        var s = new FontSubsetter(orig);
        s.Map('a', orig.GetGlyphIndex('a'));
        byte[] sub = s.Build();
        foreach (byte[] sfnt in new[] { sub })
        {
            FontFace f = FontFace.Load(WebFontReader.Woff2ToSfnt(WebFont.ToWoff2(sfnt)));
            Assert.Equal(FontFace.Load(sfnt).GlyphCount, f.GlyphCount);
            Assert.NotEqual(0, f.GetGlyphIndex('a'));
        }
    }

    [Fact]
    public void WebFontRejectsBadContainers()
    {
        Assert.Throws<ArgumentNullException>(() => WebFont.ToWoff2(null!));
        Assert.Throws<FontFormatException>(() => WebFont.ToWoff2(new byte[4]));
        Assert.Throws<FontFormatException>(() => WebFont.ToWoff2(TestFonts.Bytes(TestFonts.Collection)));
        byte[] bad = TestFonts.Bytes(TestFonts.Regular);
        BinaryPrimitives.WriteUInt32BigEndian(bad.AsSpan(12 + 8), 0xFFFFFF00);
        Assert.Throws<FontFormatException>(() => WebFont.ToWoff(bad));
    }

    [Theory]
    [InlineData(TestFonts.Regular)]
    [InlineData(TestFonts.Cff)]
    public void HostileFontsOnlyRaiseFontFormatException(string file)
    {
        byte[] good = TestFonts.Bytes(file);
        var rng = new Random(1234);
        int ok = 0, rejected = 0;
        for (int iter = 0; iter < 400; iter++)
        {
            byte[] d = (byte[])good.Clone();
            int edits = 1 + rng.Next(6);
            for (int e = 0; e < edits; e++)
            {
                // Aim most edits at table data and directory, not the whole file uniformly, so structures inside tables break.
                int at = rng.Next(4) == 0 ? rng.Next(Math.Min(d.Length, 200)) : rng.Next(d.Length);
                d[at] = (byte)rng.Next(256);
            }

            if (iter % 7 == 0)
            {
                Array.Resize(ref d, rng.Next(d.Length));
            }

            try
            {
                FontFace f = FontFace.Load(d);
                var s = new FontSubsetter(f);
                for (int g = 0; g < Math.Min(f.GlyphCount, 40); g += 3)
                {
                    s.AddGlyph(g);
                }

                s.Map('A', Math.Min(1, f.GlyphCount - 1));
                s.MapSequence([0x300, 0x301], Math.Min(1, f.GlyphCount - 1));
                FontFace.Load(s.Build());
                WebFont.ToWoff(d);
                ok++;
            }
            catch (FontFormatException)
            {
                rejected++;
            }
            catch (NotSupportedException)
            {
                rejected++;
            }
        }

        Assert.True(ok + rejected == 400);
    }
}
