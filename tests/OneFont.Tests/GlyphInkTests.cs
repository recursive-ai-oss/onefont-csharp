using System.Buffers.Binary;

namespace OneFont.Tests;

/// <summary>Tight glyph bounds and band intercepts: glyphs of known geometry, real fonts against a brute-force scanline reference, limits.</summary>
public class GlyphInkTests
{
    // ----- glyph builders -----

    private sealed class Pt(int x, int y, bool on = true)
    {
        public int X { get; } = x;
        public int Y { get; } = y;
        public bool On { get; } = on;
    }

    /// <summary>A raw simple glyf entry: contours of points with 16-bit coordinate deltas.</summary>
    private static byte[] Simple(params Pt[][] contours)
    {
        var all = contours.SelectMany(c => c).ToArray();
        var ms = new MemoryStream();
        void I16(int v)
        {
            Span<byte> b = stackalloc byte[2];
            BinaryPrimitives.WriteInt16BigEndian(b, (short)v);
            ms.Write(b);
        }

        I16(contours.Length);
        I16(all.Min(p => p.X));
        I16(all.Min(p => p.Y));
        I16(all.Max(p => p.X));
        I16(all.Max(p => p.Y));
        int end = -1;
        foreach (Pt[] c in contours)
        {
            end += c.Length;
            I16(end);
        }

        I16(0);
        foreach (Pt p in all)
        {
            ms.WriteByte((byte)(p.On ? 1 : 0));
        }

        int prev = 0;
        foreach (Pt p in all)
        {
            I16(p.X - prev);
            prev = p.X;
        }

        prev = 0;
        foreach (Pt p in all)
        {
            I16(p.Y - prev);
            prev = p.Y;
        }

        return ms.ToArray();
    }

    /// <summary>A composite glyf entry: components placed by offset, each scaled uniformly (F2Dot14 given as an int).</summary>
    private static byte[] Composite(params (int Glyph, int Dx, int Dy, int Scale)[] parts)
    {
        var ms = new MemoryStream();
        void I16(int v)
        {
            Span<byte> b = stackalloc byte[2];
            BinaryPrimitives.WriteInt16BigEndian(b, (short)v);
            ms.Write(b);
        }

        I16(-1);
        I16(0);
        I16(0);
        I16(0);
        I16(0);
        for (int i = 0; i < parts.Length; i++)
        {
            // ARG_1_AND_2_ARE_WORDS | ARGS_ARE_XY_VALUES | WE_HAVE_A_SCALE | MORE_COMPONENTS
            I16(0x0001 | 0x0002 | 0x0008 | (i + 1 < parts.Length ? 0x0020 : 0));
            I16(parts[i].Glyph);
            I16(parts[i].Dx);
            I16(parts[i].Dy);
            I16(parts[i].Scale);
        }

        return ms.ToArray();
    }

    private static Pt[] Square(int x0, int y0, int x1, int y1, bool clockwise = false) => clockwise
        ? [new(x0, y0), new(x0, y1), new(x1, y1), new(x1, y0)]
        : [new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)];

    private static FontFace TrueTypeFace(params byte[][] glyphs) => FontFace.Load(MiniFont.TrueTypeHinted([[], .. glyphs], []));

    private static void AssertRanges(float[] expected, float[] actual, float tolerance = 0.01f)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.InRange(actual[i], expected[i] - tolerance, expected[i] + tolerance);
        }
    }

    // ----- known geometry -----

    [Fact]
    public void ARectangleHasExactBoundsAndBandIntervals()
    {
        FontFace f = TrueTypeFace(Simple(Square(100, 0, 300, 500)));
        GlyphBounds b = f.GetGlyphBounds(1);
        Assert.False(b.IsEmpty);
        Assert.Equal((100f, 0f, 300f, 500f), (b.MinX, b.MinY, b.MaxX, b.MaxY));
        AssertRanges([100, 300], f.GetGlyphIntercepts(1, 100, 200));
        AssertRanges([100, 300], f.GetGlyphIntercepts(1, -50, 20));
        AssertRanges([100, 300], f.GetGlyphIntercepts(1, 400, 900));
        Assert.Empty(f.GetGlyphIntercepts(1, 500, 600));   // touches the top edge only
        Assert.Empty(f.GetGlyphIntercepts(1, -100, 0));    // touches the bottom edge only
        Assert.Empty(f.GetGlyphIntercepts(1, 600, 700));
    }

    [Fact]
    public void ARingGivesTwoIntervalsAcrossItsCounter()
    {
        FontFace ring = TrueTypeFace(Simple(Square(0, 0, 100, 100), Square(30, 30, 70, 70, clockwise: true)));
        AssertRanges([0, 30, 70, 100], ring.GetGlyphIntercepts(1, 40, 60));
        AssertRanges([0, 100], ring.GetGlyphIntercepts(1, 10, 20));
        AssertRanges([0, 100], ring.GetGlyphIntercepts(1, 40, 80));   // the band reaches the solid top bar
        AssertRanges([0, 30, 70, 100], ring.GetGlyphIntercepts(1, 30, 70));

        // The same winding direction fills the inner square: nonzero winding has no counter.
        FontFace filled = TrueTypeFace(Simple(Square(0, 0, 100, 100), Square(30, 30, 70, 70)));
        AssertRanges([0, 100], filled.GetGlyphIntercepts(1, 40, 60));
    }

    [Fact]
    public void ADisjointPairOfBarsStaysTwoIntervalsAndOverlappingBarsMerge()
    {
        FontFace f = TrueTypeFace(
            Simple(Square(0, 0, 40, 100), Square(60, 0, 100, 100)),
            Simple(Square(0, 0, 60, 100), Square(40, 0, 100, 100)));
        AssertRanges([0, 40, 60, 100], f.GetGlyphIntercepts(1, 20, 30));
        AssertRanges([0, 100], f.GetGlyphIntercepts(2, 20, 30));
    }

    [Fact]
    public void AQuadraticBulgeIsBoundedByTheCurveNotItsControlPoint()
    {
        // On (0,0), off (50,200), on (100,0): y(t) = 400 t (1 - t), peak 100 at x = 50.
        FontFace f = TrueTypeFace(Simple([new Pt(0, 0), new Pt(50, 200, false), new Pt(100, 0)]));
        GlyphBounds b = f.GetGlyphBounds(1);
        Assert.Equal((0f, 0f, 100f, 100f), (b.MinX, b.MinY, b.MaxX, b.MaxY));

        // y >= 50 for t in [(1 - sqrt(.5))/2, (1 + sqrt(.5))/2], where x = 100 t.
        float lo = (float)(100 * (1 - Math.Sqrt(0.5)) / 2), hi = (float)(100 * (1 + Math.Sqrt(0.5)) / 2);
        AssertRanges([lo, hi], f.GetGlyphIntercepts(1, 50, 100));
        AssertRanges([lo, hi], f.GetGlyphIntercepts(1, 50, 400));
        Assert.Empty(f.GetGlyphIntercepts(1, 100, 200));
        AssertRanges([0, 100], f.GetGlyphIntercepts(1, 0, 10));
    }

    [Fact]
    public void ACubicArchIsBoundedByTheCurveAndItsBandIsSolvedExactly()
    {
        // (0,0) to (100,0) with controls (0,300) and (100,300): y = 900 t (1 - t), x = 100 t^2 (3 - 2 t); the peak is 225.
        var path = new GlyphOutlineBuilder();
        path.MoveTo(0, 0);
        path.CubicTo(0, 300, 100, 300, 100, 0);
        path.Close();
        var fb = new FontBuilder(1000);
        int g = fb.AddGlyph(path.ToOutline(), 500);
        fb.Map('A', g);
        FontFace f = FontFace.Load(fb.Build());

        GlyphBounds b = f.GetGlyphBounds(g);
        Assert.Equal(0f, b.MinX);
        Assert.Equal(100f, b.MaxX);
        Assert.Equal(0f, b.MinY);
        Assert.InRange(b.MaxY, 224.99f, 225.01f);

        // y >= 100 between the roots of 900 t (1 - t) = 100.
        double s = Math.Sqrt(1 - (4.0 * 100 / 900));
        double t1 = (1 - s) / 2, t2 = (1 + s) / 2;
        float x1 = (float)(100 * t1 * t1 * (3 - (2 * t1))), x2 = (float)(100 * t2 * t2 * (3 - (2 * t2)));
        AssertRanges([x1, x2], f.GetGlyphIntercepts(g, 100, 225));
        AssertRanges([x1, x2], f.GetGlyphIntercepts(g, 100, 1000));
        Assert.Empty(f.GetGlyphIntercepts(g, 225, 300));
    }

    [Fact]
    public void ACompositeUsesItsComponentsOffsetsAndScale()
    {
        // Glyph 1: 100 x 50 box. Glyph 2: that box at half size, moved by (200, 300) (the offset is not scaled).
        FontFace f = TrueTypeFace(Simple(Square(0, 0, 100, 50)), Composite((1, 200, 300, 0x2000)));
        GlyphBounds b = f.GetGlyphBounds(2);
        Assert.Equal((200f, 300f, 250f, 325f), (b.MinX, b.MinY, b.MaxX, b.MaxY));
        AssertRanges([200, 250], f.GetGlyphIntercepts(2, 310, 320));
        Assert.Empty(f.GetGlyphIntercepts(2, 0, 100));
        Assert.Empty(f.GetGlyphIntercepts(2, 330, 400));
    }

    [Fact]
    public void AnEmptyGlyphAndBadIdsGiveNothing()
    {
        FontFace f = TrueTypeFace(Simple(Square(0, 0, 10, 10)), []);
        Assert.True(f.GetGlyphBounds(0).IsEmpty);
        Assert.True(f.GetGlyphBounds(2).IsEmpty);
        Assert.True(f.GetGlyphBounds(-1).IsEmpty);
        Assert.True(f.GetGlyphBounds(1000).IsEmpty);
        Assert.True(default(GlyphBounds).IsEmpty);
        Assert.Equal(0, f.GetGlyphIntercepts(2, -100, 100, new float[8]));
        Assert.Empty(f.GetGlyphIntercepts(1000, -100, 100));
    }

    [Fact]
    public void BadBandsAndShortSpansFollowTheContract()
    {
        FontFace f = TrueTypeFace(Simple(Square(0, 0, 40, 100), Square(60, 0, 100, 100)));
        Span<float> big = stackalloc float[8];
        Assert.Equal(0, f.GetGlyphIntercepts(1, 50, 20, big));
        Assert.Equal(0, f.GetGlyphIntercepts(1, 20, 20, big));
        Assert.Equal(0, f.GetGlyphIntercepts(1, float.NaN, 20, big));
        Assert.Equal(0, f.GetGlyphIntercepts(1, 20, float.NaN, big));
        Assert.Equal(0, f.GetGlyphIntercepts(1, float.PositiveInfinity, float.PositiveInfinity, big));
        Assert.Equal(4, f.GetGlyphIntercepts(1, float.NegativeInfinity, float.PositiveInfinity, big));

        // Too short: the whole need is reported and only whole pairs are written.
        Span<float> small = stackalloc float[3];
        small.Fill(-7);
        Assert.Equal(4, f.GetGlyphIntercepts(1, 20, 30, small));
        Assert.Equal(0f, small[0]);
        Assert.Equal(40f, small[1]);
        Assert.Equal(-7f, small[2]);
        Assert.Equal(4, f.GetGlyphIntercepts(1, 20, 30, Span<float>.Empty));
    }

    [Fact]
    public void ACffFaceGivesTheSameAnswersAsTheOutline()
    {
        var path = new GlyphOutlineBuilder();
        path.MoveTo(0, 0);
        path.LineTo(200, 0);
        path.LineTo(200, 200);
        path.LineTo(0, 200);
        path.Close();
        path.MoveTo(60, 60);
        path.LineTo(60, 140);
        path.LineTo(140, 140);
        path.LineTo(140, 60);
        path.Close();
        var fb = new FontBuilder(1000);
        int g = fb.AddGlyph(path.ToOutline(), 500);
        fb.Map('O', g);
        FontFace f = FontFace.Load(fb.Build());
        AssertRanges([0, 60, 140, 200], f.GetGlyphIntercepts(g, 80, 120));
        AssertRanges([0, 200], f.GetGlyphIntercepts(g, 10, 30));
    }

    // ----- real fonts against references -----

    private static IEnumerable<(string Name, FontFace Face)> RealFaces()
    {
        yield return ("NotoSans", TestFonts.Noto);
        yield return ("NotoSans Bold", TestFonts.Public(TestFonts.BoldKern));
        yield return ("NotoSansCJK (CFF)", TestFonts.NotoCjk);
        yield return ("NotoSans Arabic", TestFonts.Public(BidiHarness.Arabic));
        yield return ("NotoSans Devanagari", TestFonts.Public("NotoSansDevanagari-Subset-Regular.ttf"));
        FontFace vf = TestFonts.Public("variable/NotoSans-Variable-Subset.ttf");
        yield return ("variable default", vf);
        yield return ("variable wght 900 wdth 80", vf.WithVariations(FontVariation.Weight(900), FontVariation.Width(80)));
        FontFace cff2 = TestFonts.Public("variable/NotoSansCJK-Variable-Subset.otf");
        yield return ("cff2 wght 900", cff2.WithVariations(FontVariation.Weight(900)));
        yield return ("synthetic variable glyf wght 800", FontFace.Load(File.ReadAllBytes(System.IO.Path.Combine(AppContext.BaseDirectory, "testdata", "synthetic", "variable-glyf.ttf"))).WithVariations(FontVariation.Weight(800)));
        yield return ("synthetic variable cff2 wght 800", FontFace.Load(File.ReadAllBytes(System.IO.Path.Combine(AppContext.BaseDirectory, "testdata", "synthetic", "variable-cff2.otf"))).WithVariations(FontVariation.Weight(800)));
    }

    [Fact]
    public void BoundsEqualTheOutlinesTightBoxOnEveryGlyphOfTheTestFonts()
    {
        int checkedGlyphs = 0, withInk = 0;
        foreach ((string name, FontFace face) in RealFaces())
        {
            for (int g = 0; g < face.GlyphCount; g++)
            {
                GlyphOutline o = face.GetOutline(g);
                GlyphBounds b = face.GetGlyphBounds(g);
                checkedGlyphs++;
                if (o.IsEmpty)
                {
                    Assert.True(b.IsEmpty, $"{name} glyph {g}");
                    continue;
                }

                (float x0, float y0, float x1, float y1) = o.TightBox();
                withInk++;
                Assert.False(b.IsEmpty, $"{name} glyph {g}");
                Assert.True(
                    Math.Abs(b.MinX - x0) <= 0.01f && Math.Abs(b.MinY - y0) <= 0.01f && Math.Abs(b.MaxX - x1) <= 0.01f && Math.Abs(b.MaxY - y1) <= 0.01f,
                    $"{name} glyph {g}: ({b.MinX},{b.MinY},{b.MaxX},{b.MaxY}) vs ({x0},{y0},{x1},{y1})");
            }
        }

        Assert.True(withInk > 1000, $"{withInk} glyphs with ink of {checkedGlyphs}");
    }

    [Fact]
    public void BoundsEqualFontToolsBoundsOnRealFonts()
    {
        // tests/testdata/glyphs/bounds.json: BoundsPen of fontTools (version recorded in the file), made by tools/fonts/make-glyph-bounds-data.py.
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "testdata", "glyphs", "bounds.json")));
        int glyphs = 0;
        foreach (var font in doc.RootElement.GetProperty("fonts").EnumerateObject())
        {
            FontFace face = TestFonts.Public(font.Name["fonts/".Length..]);
            int g = 0;
            foreach (var row in font.Value.EnumerateArray())
            {
                GlyphBounds b = face.GetGlyphBounds(g);
                if (row.ValueKind == System.Text.Json.JsonValueKind.Null)
                {
                    Assert.True(b.IsEmpty, $"{font.Name} glyph {g}");
                }
                else
                {
                    Assert.False(b.IsEmpty, $"{font.Name} glyph {g}");
                    float[] e = [.. row.EnumerateArray().Select(v => v.GetSingle())];
                    float[] a = [b.MinX, b.MinY, b.MaxX, b.MaxY];
                    for (int i = 0; i < 4; i++)
                    {
                        Assert.True(Math.Abs(a[i] - e[i]) <= 0.01f, $"{font.Name} glyph {g}: {string.Join(',', a)} vs {string.Join(',', e)}");
                    }

                    glyphs++;
                }

                g++;
            }

            Assert.Equal(face.GlyphCount, g);
        }

        Assert.True(glyphs > 1000, $"{glyphs} glyphs compared");
    }

    /// <summary>Flattens an outline and finds the filled x-ranges of a scanline by nonzero winding.</summary>
    private sealed class Scanner : IOutlineSink
    {
        private const int Steps = 48;
        private readonly List<(double X0, double Y0, double X1, double Y1)> _edges = [];
        private double _cx, _cy, _sx, _sy;
        private bool _open;

        public void MoveTo(float x, float y)
        {
            Close();
            _cx = _sx = x;
            _cy = _sy = y;
            _open = true;
        }

        public void LineTo(float x, float y)
        {
            _edges.Add((_cx, _cy, x, y));
            _cx = x;
            _cy = y;
        }

        public void QuadTo(float cx, float cy, float x, float y)
        {
            double px = _cx, py = _cy;
            for (int i = 1; i <= Steps; i++)
            {
                double t = (double)i / Steps, u = 1 - t;
                double qx = (u * u * px) + (2 * u * t * cx) + (t * t * x);
                double qy = (u * u * py) + (2 * u * t * cy) + (t * t * y);
                _edges.Add((_cx, _cy, qx, qy));
                _cx = qx;
                _cy = qy;
            }

            _cx = x;
            _cy = y;
        }

        public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y)
        {
            double px = _cx, py = _cy;
            for (int i = 1; i <= Steps; i++)
            {
                double t = (double)i / Steps, u = 1 - t;
                double qx = (u * u * u * px) + (3 * u * u * t * c1x) + (3 * u * t * t * c2x) + (t * t * t * x);
                double qy = (u * u * u * py) + (3 * u * u * t * c1y) + (3 * u * t * t * c2y) + (t * t * t * y);
                _edges.Add((_cx, _cy, qx, qy));
                _cx = qx;
                _cy = qy;
            }

            _cx = x;
            _cy = y;
        }

        public void Close()
        {
            if (_open)
            {
                _edges.Add((_cx, _cy, _sx, _sy));
                _cx = _sx;
                _cy = _sy;
                _open = false;
            }
        }

        public List<(double, double)> Scan(double y)
        {
            var crossings = new List<(double X, int Dir)>();
            foreach ((double x0, double y0, double x1, double y1) in _edges)
            {
                if (y0 <= y && y < y1)
                {
                    crossings.Add((x0 + ((y - y0) / (y1 - y0) * (x1 - x0)), 1));
                }
                else if (y1 <= y && y < y0)
                {
                    crossings.Add((x0 + ((y - y0) / (y1 - y0) * (x1 - x0)), -1));
                }
            }

            crossings.Sort((a, b) => a.X.CompareTo(b.X));
            var spans = new List<(double, double)>();
            int w = 0;
            double start = 0;
            foreach ((double x, int d) in crossings)
            {
                int before = w;
                w += d;
                if (before == 0 && w != 0)
                {
                    start = x;
                }
                else if (before != 0 && w == 0)
                {
                    spans.Add((start, x));
                }
            }

            return spans;
        }
    }

    private static List<(double Lo, double Hi)> Union(IEnumerable<(double Lo, double Hi)> spans)
    {
        var sorted = spans.OrderBy(s => s.Lo).ToList();
        var merged = new List<(double Lo, double Hi)>();
        foreach ((double lo, double hi) in sorted)
        {
            if (merged.Count > 0 && lo <= merged[^1].Hi)
            {
                merged[^1] = (merged[^1].Lo, Math.Max(merged[^1].Hi, hi));
            }
            else
            {
                merged.Add((lo, hi));
            }
        }

        return merged;
    }

    private static bool Covered(double x, List<(double Lo, double Hi)> spans, double slack) => spans.Any(s => x >= s.Lo - slack && x <= s.Hi + slack);

    [Fact]
    public void InterceptsAgreeWithAScanlineSamplingOfTheFlattenedOutlineOnEveryGlyph()
    {
        const int Samples = 160;
        int compared = 0;
        var problems = new List<string>();
        foreach ((string name, FontFace face) in RealFaces())
        {
            float em = face.UnitsPerEm;
            (float Bottom, float Top)[] bands = [(-0.15f * em, -0.05f * em), (0.38f * em, 0.46f * em), (0.2f * em, 0.205f * em), (-1f * em, 2f * em)];
            for (int g = 0; g < face.GlyphCount; g++)
            {
                GlyphOutline o = face.GetOutline(g);
                if (o.IsEmpty)
                {
                    continue;
                }

                var scanner = new Scanner();
                o.Write(scanner);
                scanner.Close();
                foreach ((float bottom, float top) in bands)
                {
                    float[] got = face.GetGlyphIntercepts(g, bottom, top);
                    GlyphBounds gb = face.GetGlyphBounds(g);
                    for (int i = 0; i < got.Length; i++)
                    {
                        Assert.True(got[i] >= gb.MinX - 0.01f && got[i] <= gb.MaxX + 0.01f && (i == 0 || got[i] >= got[i - 1]), $"{name} glyph {g}: intercepts outside the bounds or unordered");
                    }

                    var exact = new List<(double Lo, double Hi)>();
                    for (int i = 0; i < got.Length; i += 2)
                    {
                        exact.Add((got[i], got[i + 1]));
                    }

                    // Sampled ink inside the open band.
                    var sampled = new List<(double, double)>();
                    for (int k = 0; k < Samples; k++)
                    {
                        sampled.AddRange(scanner.Scan(bottom + ((k + 0.5) / Samples * (top - bottom))));
                    }

                    List<(double Lo, double Hi)> sampledUnion = Union(sampled);
                    compared++;

                    // Everything sampled lies in the answer (to within the flattening error) ...
                    foreach ((double lo, double hi) in sampledUnion)
                    {
                        if (hi - lo > 0.05 && (!Covered(lo + 0.025, exact, 0.5) || !Covered(hi - 0.025, exact, 0.5)))
                        {
                            problems.Add($"{name} glyph {g} band {bottom}..{top}: sampled [{lo},{hi}] not in [{string.Join(',', got)}]");
                        }
                    }

                    // ... and the answer holds nothing the sampling missed, except slivers thinner than a sample step.
                    foreach ((double lo, double hi) in exact)
                    {
                        double step = (top - bottom) / Samples;
                        bool near = sampledUnion.Any(s => s.Lo - (6 * step) - 2 <= hi && s.Hi + (6 * step) + 2 >= lo);
                        if (hi - lo > 2 && !near)
                        {
                            problems.Add($"{name} glyph {g} band {bottom}..{top}: [{lo},{hi}] has no sampled ink");
                        }
                    }
                }
            }
        }

        Assert.True(compared > 4000, $"{compared} comparisons");
        Assert.True(problems.Count == 0, $"{problems.Count} disagreements, first: " + string.Join(" | ", problems.Take(5)));
    }

    // ----- allocation, limits -----

    [Fact]
    public void BoundsAndInterceptsAllocateNothingOnceWarm()
    {
        FontFace noto = TestFonts.Noto;
        FontFace cjk = TestFonts.NotoCjk;
        int[] glyphs = [.. "Oagpy,;ÅÖ".Select(c => noto.GetGlyphIndex(c)).Where(g => g > 0)];
        int[] cjkGlyphs = [.. Enumerable.Range(1, Math.Min(40, cjk.GlyphCount - 1))];
        var buffer = new float[256];
        long Run()
        {
            long sum = 0;
            foreach (int g in glyphs)
            {
                sum += (long)noto.GetGlyphBounds(g).MaxX;
                sum += noto.GetGlyphIntercepts(g, -150, -50, buffer);
                sum += noto.GetGlyphIntercepts(g, 300, 450, buffer);
            }

            foreach (int g in cjkGlyphs)
            {
                sum += (long)cjk.GetGlyphBounds(g).MaxY;
                sum += cjk.GetGlyphIntercepts(g, -150, -50, buffer);
            }

            return sum;
        }

        for (int i = 0; i < 30; i++)
        {
            Run();
        }

        long allocated = long.MaxValue;
        for (int w = 0; w < 3; w++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 20; i++)
            {
                Run();
            }

            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void AHugeZigzagGlyphIsHandledInBoundedTime()
    {
        // 60,000 points zigzagging across the band: many crossings, one figure.
        var pts = new List<Pt>();
        for (int i = 0; i < 30000; i++)
        {
            pts.Add(new Pt(i % 1000, (i % 2 == 0) ? 0 : 900));
        }

        for (int i = 0; i < 30000; i++)
        {
            pts.Add(new Pt(999 - (i % 1000), (i % 2 == 0) ? 450 : 20));
        }

        FontFace f = TrueTypeFace(Simple([.. pts]));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        float[] r = f.GetGlyphIntercepts(1, 100, 300);
        GlyphBounds b = f.GetGlyphBounds(1);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
        Assert.False(b.IsEmpty);
        Assert.True(r.Length % 2 == 0);
    }

    [Fact]
    public void ADamagedGlyphGivesNothingInsteadOfThrowing()
    {
        // A simple glyph that claims 3 contours and ends before its points.
        byte[] broken = [0, 3, 0, 0, 0, 0, 0, 10, 0, 10, 0, 1, 0, 2];
        FontFace f = TrueTypeFace(broken);
        Assert.True(f.GetGlyphBounds(1).IsEmpty);
        Assert.Equal(0, f.GetGlyphIntercepts(1, -100, 100, new float[4]));
    }
}
