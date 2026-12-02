using System.Buffers.Binary;
using System.Globalization;
using OneFont.Building;

namespace OneFont.Tests;

public class FontBuildingTests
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

    private static GlyphOutline Box(float x0, float y0, float x1, float y1)
    {
        var b = new GlyphOutlineBuilder();
        b.MoveTo(x0, y0);
        b.LineTo(x1, y0);
        b.LineTo(x1, y1);
        b.LineTo(x0, y1);
        b.Close();
        return b.ToOutline();
    }

    private static GlyphOutline Blob(float s)
    {
        var b = new GlyphOutlineBuilder();
        b.MoveTo(100, 0);
        b.CubicTo(100 + s, 0.25f, 600.5f, 300 - s, 600.5f, 400.75f);
        b.CubicTo(600.5f, 500, 300.25f, 700.5f, 100, 700.5f);
        b.Close();
        b.MoveTo(200, 100);
        b.LineTo(250, 100);
        b.LineTo(250, 150);
        b.Close();
        return b.ToOutline();
    }

    private static FontBuilder Sample(out int[] gids)
    {
        var fb = new FontBuilder(1000) { FamilyName = "Test Face", StyleName = "Regular", Ascent = 880, Descent = -120 };
        int a = fb.AddGlyph(Box(50, 0, 450, 700), 500);
        int b = fb.AddGlyph(Blob(150), 700);
        int space = fb.AddGlyph(null, 250);
        int lig = fb.AddGlyph(Blob(80), 1100);
        int supp = fb.AddGlyph(Box(10, 10, 300, 300), 333);
        fb.Map('a', a);
        fb.Map('b', b);
        fb.Map(' ', space);
        fb.Map(0x1F600, supp);
        fb.Map('f', fb.AddGlyph(Box(0, 0, 200, 700), 300));
        fb.Map('i', fb.AddGlyph(Box(0, 0, 100, 700), 250));
        fb.MapSequence([(int)'f', 'f', 'i'], lig);
        gids = [a, b, space, lig, supp];
        return fb;
    }

    [Fact]
    public void BuiltFontReadsBack()
    {
        FontBuilder fb = Sample(out int[] g);
        byte[] bytes = fb.Build();
        FontFace f = FontFace.Load(bytes);
        Assert.True(f.IsCff);
        Assert.Equal(1000, f.UnitsPerEm);
        Assert.Equal("Test Face", f.FamilyName);
        Assert.Equal(880, f.Metrics.Ascender);
        Assert.Equal(-120, f.Metrics.Descender);
        Assert.Equal(g[0], f.GetGlyphIndex('a'));
        Assert.Equal(g[1], f.GetGlyphIndex('b'));
        Assert.Equal(g[4], f.GetGlyphIndex(0x1F600));
        Assert.Equal(0, f.GetGlyphIndex('z'));
        Assert.Equal(500, f.GetAdvance(g[0]));
        Assert.Equal(700, f.GetAdvance(g[1]));
        Assert.Equal(250, f.GetAdvance(g[2]));
        Assert.Equal(1100, f.GetAdvance(g[3]));
        Assert.Equal(500, f.GetAdvance(0));
        Assert.Equal(Dump(Box(50, 0, 450, 700)), Dump(f.GetOutline(g[0])));
        Assert.Equal(Dump(Blob(150)), Dump(f.GetOutline(g[1])));
        Assert.True(f.GetOutline(g[2]).IsEmpty);
        Assert.Equal(50, f.GetLeftSideBearing(g[0]));
    }

    [Fact]
    public void QuadraticSegmentsAreStoredAsExactCubics()
    {
        var b = new GlyphOutlineBuilder();
        b.MoveTo(0, 0);
        b.QuadTo(300, 600, 600, 0);
        b.Close();
        var fb = new FontBuilder(1000);
        int g = fb.AddGlyph(b.ToOutline(), 600);
        fb.Map('q', g);
        FontFace f = FontFace.Load(fb.Build());
        string[] d = Dump(f.GetOutline(g));
        Assert.Equal("M 0 0", d[0]);
        Assert.StartsWith("C ", d[1]);

        // A quadratic p0,q,p1 equals the cubic p0, p0+2/3(q-p0), p1+2/3(q-p1), p1.
        string[] c = d[1].Split(' ');
        Assert.Equal(200f, float.Parse(c[1], CultureInfo.InvariantCulture), 0.01f);
        Assert.Equal(400f, float.Parse(c[2], CultureInfo.InvariantCulture), 0.01f);
        Assert.Equal(400f, float.Parse(c[3], CultureInfo.InvariantCulture), 0.01f);
        Assert.Equal(400f, float.Parse(c[4], CultureInfo.InvariantCulture), 0.01f);
        Assert.Equal(600f, float.Parse(c[5], CultureInfo.InvariantCulture), 0.01f);
    }

    [Fact]
    public void SequenceBecomesOneGlyphWithoutLigatureFeatures()
    {
        FontBuilder fb = Sample(out int[] g);
        FontFace f = FontFace.Load(fb.Build());

        // liga and clig switched off, as font-variant-ligatures: none does: the required ligature lookup still applies.
        var off = new ShapingOptions();
        off.Features.Add(FontFeature.Off("liga"));
        off.Features.Add(FontFeature.Off("clig"));
        foreach (ShapingOptions? o in new ShapingOptions?[] { null, off })
        {
            IReadOnlyList<ShapedCluster> cl = TextShaping.ShapeRun("ffi", f, false, o);
            Assert.Single(cl);
            Assert.Equal(3, cl[0].Length);
            Assert.Single(cl[0].Glyphs.ToArray());
            Assert.Equal(g[3], cl[0].Glyphs[0].GlyphId);
            Assert.Equal(1100, cl[0].Advance);
        }

        // Only part of the sequence stays as it is.
        IReadOnlyList<ShapedCluster> two = TextShaping.ShapeRun("ff", f);
        Assert.Equal(2, two.Count);
    }

    [Fact]
    public void LongestSequenceWinsAndComponentsGetBlankGlyphs()
    {
        var fb = new FontBuilder(1000);
        int x = fb.AddGlyph(Box(0, 0, 100, 100), 100);
        int y = fb.AddGlyph(Box(0, 0, 200, 200), 200);
        fb.MapSequence([0x41, 0x42], x);
        fb.MapSequence([0x41, 0x42, 0x43], y);
        FontFace f = FontFace.Load(fb.Build());
        Assert.NotEqual(0, f.GetGlyphIndex(0x41));
        Assert.Equal(0, f.GetAdvance(f.GetGlyphIndex(0x41)));
        Assert.Equal(y, TextShaping.ShapeRun("ABC", f)[0].Glyphs[0].GlyphId);
        Assert.Equal(x, TextShaping.ShapeRun("AB", f)[0].Glyphs[0].GlyphId);
    }

    [Fact]
    public void ManySequencesSplitIntoExtensionSubtables()
    {
        var fb = new FontBuilder(1000);
        var ligs = new Dictionary<int, int>();
        for (int i = 0; i < 6000; i++)
        {
            fb.Map(0x4E00 + i, fb.AddGlyph(null, 500));
        }

        for (int i = 0; i < 200; i++)
        {
            fb.Map(0x2000 + i, fb.AddGlyph(null, 100));
        }

        for (int i = 0; i < 6000; i++)
        {
            int lg = fb.AddGlyph(Box(0, 0, 10 + (i % 90), 10), 500);
            fb.MapSequence([0x4E00 + i, 0x2000 + (i % 200), 0x4E00 + ((i + 1) % 6000)], lg);
            ligs[i] = lg;
        }

        byte[] bytes = fb.Build();
        FontFace f = FontFace.Load(bytes);
        foreach (int i in new[] { 0, 1, 777, 3000, 5999 })
        {
            string text = char.ConvertFromUtf32(0x4E00 + i) + char.ConvertFromUtf32(0x2000 + (i % 200)) + char.ConvertFromUtf32(0x4E00 + ((i + 1) % 6000));
            IReadOnlyList<ShapedCluster> cl = TextShaping.ShapeRun(text, f);
            Assert.Single(cl);
            Assert.Equal(ligs[i], cl[0].Glyphs[0].GlyphId);
        }

        byte[] gsub = f.GetTable("GSUB").ToArray();
        Assert.True(gsub.Length > 60_000);
        Assert.True(BuildAndWoff2(fb).Length > 0);
    }

    private static byte[] BuildAndWoff2(FontBuilder fb) => WebFont.ToWoff2(fb.Build());

    [Fact]
    public void VerticalMetricsAreWritten()
    {
        var fb = new FontBuilder(1000) { Ascent = 880, Descent = -120 };
        int g = fb.AddGlyph(Box(0, -50, 900, 800), 1000);
        int h = fb.AddGlyph(Box(0, 0, 500, 500), 500);
        fb.Map('x', g);
        fb.Map('y', h);
        fb.SetVerticalMetrics(g, 1000, 880);
        fb.SetVerticalMetrics(h, 600, 700);
        FontFace f = FontFace.Load(fb.Build());
        Assert.True(f.HasTable("vhea"));
        ReadOnlySpan<byte> vmtx = f.GetTable("vmtx").Span;
        Assert.Equal(1000, BinaryPrimitives.ReadUInt16BigEndian(vmtx[(4 * g)..]));
        Assert.Equal(880 - 800, BinaryPrimitives.ReadInt16BigEndian(vmtx[((4 * g) + 2)..]));
        Assert.Equal(600, BinaryPrimitives.ReadUInt16BigEndian(vmtx[(4 * h)..]));
        Assert.Equal(700 - 500, BinaryPrimitives.ReadInt16BigEndian(vmtx[((4 * h) + 2)..]));
        ReadOnlySpan<byte> vorg = f.GetTable("VORG").Span;
        Assert.Equal(880, BinaryPrimitives.ReadInt16BigEndian(vorg[4..]));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(vorg[6..]));
        Assert.Equal(h, BinaryPrimitives.ReadUInt16BigEndian(vorg[8..]));
        Assert.Equal(700, BinaryPrimitives.ReadInt16BigEndian(vorg[10..]));
    }

    [Fact]
    public void OutputIsDeterministicAndChecksumsHold()
    {
        byte[] a = Sample(out _).Build();
        byte[] b = Sample(out _).Build();
        Assert.Equal(a, b);
        Assert.Equal(0xB1B0AFBAu, SfntWriter.Checksum(a));
        int n = BinaryPrimitives.ReadUInt16BigEndian(a.AsSpan(4));
        for (int i = 0; i < n; i++)
        {
            int e = 12 + (16 * i);
            uint sum = BinaryPrimitives.ReadUInt32BigEndian(a.AsSpan(e + 4));
            int off = (int)BinaryPrimitives.ReadUInt32BigEndian(a.AsSpan(e + 8));
            int len = (int)BinaryPrimitives.ReadUInt32BigEndian(a.AsSpan(e + 12));
            if (BinaryPrimitives.ReadUInt32BigEndian(a.AsSpan(e)) != SfntWriter.Tag("head"))
            {
                Assert.Equal(sum, SfntWriter.Checksum(a.AsSpan(off, len)));
            }
        }
    }

    [Fact]
    public void BadInputIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FontBuilder(8));
        var fb = new FontBuilder(1000);
        Assert.Throws<ArgumentOutOfRangeException>(() => fb.AddGlyph(null, 70000));
        Assert.Throws<ArgumentOutOfRangeException>(() => fb.Map(0xD800, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => fb.Map('a', 5));
        Assert.Throws<ArgumentException>(() => fb.MapSequence([0x41], 0));
        Assert.Throws<ArgumentException>(() => fb.AddGlyph(Box(0, 0, 90000, 10), 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GlyphOutlineBuilder().MoveTo(float.NaN, 0));
    }

    [Fact]
    public void BuilderEmptyFontIsValid()
    {
        FontFace f = FontFace.Load(new FontBuilder(2048).Build());
        Assert.Equal(1, f.GlyphCount);
        Assert.Equal(2048, f.UnitsPerEm);
    }
}
