using System.Text.Json;
using OneFont.Fonts;

namespace OneFont.Tests;

/// <summary>Variable fonts: instances of real fonts against answers recorded from other implementations (see tools/fonts/make-variation-data.py).</summary>
public class VariationTests
{
    private static readonly Lazy<JsonDocument> Expected = new(() =>
        JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", "variations", "expected.json"))));

    public static TheoryData<string, int> Instances()
    {
        var data = new TheoryData<string, int>();
        foreach (JsonProperty font in Expected.Value.RootElement.EnumerateObject())
        {
            int n = font.Value.GetProperty("instances").GetArrayLength();
            for (int i = 0; i < n; i++)
            {
                data.Add(font.Name, i);
            }
        }

        return data;
    }

    private static (FontFace Face, JsonElement Item, JsonElement Font) Open(string font, int index)
    {
        JsonElement f = Expected.Value.RootElement.GetProperty(font);
        JsonElement item = f.GetProperty("instances")[index];
        var vars = new List<FontVariation>();
        foreach (JsonProperty p in item.GetProperty("location").EnumerateObject())
        {
            vars.Add(new FontVariation(p.Name, (float)p.Value.GetDouble()));
        }

        return (TestFonts.Public(font).WithVariations(vars.ToArray()), item, f);
    }

    [Theory]
    [MemberData(nameof(Instances))]
    public void AdvancesAreExactlyTheReferenceOnes(string font, int index)
    {
        (FontFace face, JsonElement item, _) = Open(font, index);
        JsonElement adv = item.GetProperty("advances");
        for (int g = 0; g < adv.GetArrayLength(); g++)
        {
            Assert.True(adv[g].GetInt32() == face.GetAdvance(g), $"{font} instance {index} glyph {g}");
        }
    }

    [Theory]
    [MemberData(nameof(Instances))]
    public void LeftSideBearingsAreWithinOneUnit(string font, int index)
    {
        (FontFace face, JsonElement item, _) = Open(font, index);
        JsonElement lsb = item.GetProperty("lsb");
        for (int g = 0; g < lsb.GetArrayLength(); g++)
        {
            Assert.True(Math.Abs(lsb[g].GetInt32() - face.GetLeftSideBearing(g)) <= 1, $"{font} instance {index} glyph {g}");
        }
    }

    [Theory]
    [MemberData(nameof(Instances))]
    public void OutlinesMatchTheReferenceWithinRounding(string font, int index)
    {
        (FontFace face, JsonElement item, _) = Open(font, index);
        foreach (JsonProperty g in item.GetProperty("outlines").EnumerateObject())
        {
            List<float[]> expected = Canonical(g.Value);
            List<float[]> actual = Canonical(face.GetOutline(int.Parse(g.Name, System.Globalization.CultureInfo.InvariantCulture)));
            Assert.True(expected.Count == actual.Count, $"{font} instance {index} glyph {g.Name}: {expected.Count} segments expected, {actual.Count} found");
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.Equal(expected[i].Length, actual[i].Length);
                for (int k = 0; k < expected[i].Length; k++)
                {
                    Assert.True(Math.Abs(expected[i][k] - actual[i][k]) <= (k == 0 ? 0 : 0.51f), $"{font} instance {index} glyph {g.Name} segment {i}");
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Instances))]
    public void ShapingMatchesTheReference(string font, int index)
    {
        (FontFace face, JsonElement item, _) = Open(font, index);
        foreach (JsonElement shape in item.GetProperty("shapes").EnumerateArray())
        {
            string text = shape.GetProperty("text").GetString()!;
            var actual = new List<(int, int, int, int)>();
            foreach (ShapedCluster c in TextShaping.ShapeRun(text, face))
            {
                foreach (ShapedGlyph g in c.Glyphs)
                {
                    actual.Add((g.GlyphId, g.XAdvance, g.XOffset, g.YOffset));
                }
            }

            JsonElement expected = shape.GetProperty("glyphs");
            Assert.True(expected.GetArrayLength() == actual.Count, $"{font} instance {index} \"{text}\": glyph count");
            for (int i = 0; i < actual.Count; i++)
            {
                (int id, int adv, int xo, int yo) = actual[i];
                JsonElement e = expected[i];
                Assert.True(e[0].GetInt32() == id && e[1].GetInt32() == adv && e[2].GetInt32() == xo && e[3].GetInt32() == yo,
                    $"{font} instance {index} \"{text}\" glyph {i}: expected {e}, got {id},{adv},{xo},{yo}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Instances))]
    public void NormalizedCoordinatesFollowAvar(string font, int index)
    {
        (FontFace face, JsonElement item, _) = Open(font, index);
        float[] actual = face.GetNormalizedCoordinates();
        JsonElement expected = item.GetProperty("normalized");
        for (int a = 0; a < expected.GetArrayLength(); a++)
        {
            float e = (float)expected[a].GetDouble();
            float got = actual.Length == 0 ? 0 : actual[a];
            Assert.True(Math.Abs(e - got) <= 1f / 8192, $"{font} instance {index} axis {a}: {e} vs {got}");
            if (actual.Length > 0)
            {
                Assert.Equal(0, ((double)actual[a] * 16384) % 1); // on the 2.14 grid
            }
        }
    }

    [Theory]
    [MemberData(nameof(Instances))]
    public void FontWideMetricsFollowMvar(string font, int index)
    {
        (FontFace face, JsonElement item, _) = Open(font, index);
        JsonElement m = item.GetProperty("metrics");
        FontData d = face.Data;
        Assert.Equal(m.GetProperty("ascender").GetInt32(), d.Ascender);
        Assert.Equal(m.GetProperty("descender").GetInt32(), d.Descender);
        Assert.Equal(m.GetProperty("lineGap").GetInt32(), d.LineGap);
        Assert.Equal(m.GetProperty("underlinePosition").GetInt32(), d.UnderlinePosition);
        Assert.Equal(m.GetProperty("underlineThickness").GetInt32(), d.UnderlineThickness);
        Assert.Equal(m.GetProperty("strikeoutPosition").GetInt32(), d.StrikeoutPosition);
        Assert.Equal(m.GetProperty("strikeoutSize").GetInt32(), d.StrikeoutSize);
        Assert.Equal(m.GetProperty("subscriptYOffset").GetInt32(), d.SubscriptYOffset);
        Assert.Equal(m.GetProperty("superscriptYOffset").GetInt32(), d.SuperscriptYOffset);
        if (m.TryGetProperty("xHeight", out JsonElement xh))
        {
            Assert.Equal(xh.GetInt32(), d.XHeight);
            Assert.Equal(m.GetProperty("capHeight").GetInt32(), d.CapHeight);
        }
    }

    [Theory]
    [MemberData(nameof(Instances))]
    public void WithoutHvarAdvancesComeFromPhantomPoints(string font, int index)
    {
        JsonElement f = Expected.Value.RootElement.GetProperty(font);
        JsonElement item = f.GetProperty("instances")[index];
        if (!item.TryGetProperty("advancesNoHvar", out JsonElement adv))
        {
            return;
        }

        byte[] bytes = SfntTools.Rename(TestFonts.Bytes(font), "HVAR", "XVAR");
        var vars = item.GetProperty("location").EnumerateObject().Select(p => new FontVariation(p.Name, (float)p.Value.GetDouble())).ToArray();
        FontFace face = FontFace.Load(bytes).WithVariations(vars);
        JsonElement lsb = item.GetProperty("lsbNoHvar");
        for (int g = 0; g < adv.GetArrayLength(); g++)
        {
            Assert.True(Math.Abs(adv[g].GetInt32() - face.GetAdvance(g)) <= 1, $"{font} instance {index} glyph {g}: advance {adv[g]} vs {face.GetAdvance(g)}");
            Assert.True(Math.Abs(lsb[g].GetInt32() - face.GetLeftSideBearing(g)) <= 2, $"{font} instance {index} glyph {g}: lsb {lsb[g]} vs {face.GetLeftSideBearing(g)}");
        }
    }

    [Fact]
    public void WeightChangesOutlinesAndAdvances()
    {
        FontFace regular = TestFonts.Public("variable/NotoSans-Variable-Subset.ttf");
        FontFace bold = regular.WithVariations(FontVariation.Weight(700));
        int a = regular.GetGlyphIndex('A');
        Assert.True(bold.GetAdvance(a) > regular.GetAdvance(a));
        Assert.NotEqual(Describe(regular.GetOutline(a)), Describe(bold.GetOutline(a)));
        Assert.Equal(700, bold.Weight);
        Assert.True(bold.IsBold);
        Assert.Equal(400, regular.Weight);
    }

    [Fact]
    public void DefaultInstanceIsTheLoadedFace()
    {
        FontFace face = TestFonts.Public("variable/NotoSans-Variable-Subset.ttf");
        Assert.Same(face, face.WithVariations(ReadOnlySpan<FontVariation>.Empty));
        Assert.Same(face, face.WithVariations(FontVariation.Weight(400), FontVariation.Width(100)));
        Assert.Same(face, face.WithVariations(new FontVariation("zzzz", 3), new FontVariation("wght", float.NaN)));
        Assert.Empty(face.GetNormalizedCoordinates());
        Assert.Same(face, face.WithNamedInstance("Regular"));
    }

    [Fact]
    public void DefaultInstanceOfAVariableFontReadsLikeAFontWithoutVariations()
    {
        // The same bytes with the variation tables renamed away are an ordinary font: every answer must agree.
        byte[] bytes = TestFonts.Bytes("variable/NotoSans-Variable-Subset.ttf");
        FontFace plain = FontFace.Load(SfntTools.Rename(SfntTools.Rename(SfntTools.Rename(bytes, "fvar", "xvar"), "gvar", "xgvr"), "HVAR", "XVAR"));
        FontFace variable = FontFace.Load(bytes);
        Assert.False(plain.IsVariable);
        Assert.True(variable.IsVariable);
        for (int g = 0; g < variable.GlyphCount; g++)
        {
            Assert.Equal(plain.GetAdvance(g), variable.GetAdvance(g));
            Assert.Equal(plain.GetLeftSideBearing(g), variable.GetLeftSideBearing(g));
            Assert.Equal(Describe(plain.GetOutline(g)), Describe(variable.GetOutline(g)));
        }

        Assert.Equal(plain.Metrics.Ascender, variable.Metrics.Ascender);
        Assert.Equal(plain.Metrics.XHeight, variable.Metrics.XHeight);
        string text = "AVAWay Toy fi \u00c0\u00c9";
        Assert.Equal(Run(plain, text), Run(variable, text));
    }

    [Fact]
    public void ValuesAreClampedAndUnknownTagsIgnored()
    {
        FontFace face = TestFonts.Public("variable/NotoSans-Variable-Subset.ttf");
        FontFace max = face.WithVariations(FontVariation.Weight(900));
        FontFace beyond = face.WithVariations(FontVariation.Weight(5000), new FontVariation("nope", 1));
        FontFace min = face.WithVariations(FontVariation.Weight(100));
        FontFace below = face.WithVariations(FontVariation.Weight(-40));
        Assert.Equal(max.GetNormalizedCoordinates(), beyond.GetNormalizedCoordinates());
        Assert.Equal(min.GetNormalizedCoordinates(), below.GetNormalizedCoordinates());
        Assert.Equal(1f, max.GetNormalizedCoordinates()[0]);
        Assert.Equal(-1f, min.GetNormalizedCoordinates()[0]);
        int a = face.GetGlyphIndex('A');
        Assert.Equal(Describe(max.GetOutline(a)), Describe(beyond.GetOutline(a)));
        Assert.Equal(900, beyond.Variations[0].Value);
    }

    [Fact]
    public void LaterValueForATagWinsAndCallsDoNotAccumulate()
    {
        FontFace face = TestFonts.Public("variable/NotoSans-Variable-Subset.ttf");
        FontFace twice = face.WithVariations(FontVariation.Weight(300), FontVariation.Weight(700));
        FontFace once = face.WithVariations(FontVariation.Weight(700));
        Assert.Equal(once.GetNormalizedCoordinates(), twice.GetNormalizedCoordinates());

        // A second call starts from the defaults again: the width of the first call is gone.
        FontFace narrow = face.WithVariations(FontVariation.Width(62.5f));
        FontFace bold = narrow.WithVariations(FontVariation.Weight(700));
        Assert.Equal(once.GetNormalizedCoordinates(), bold.GetNormalizedCoordinates());
    }

    [Fact]
    public void AxesAndNamedInstancesAreListed()
    {
        FontFace face = TestFonts.Public("variable/NotoSans-Variable-Subset.ttf");
        Assert.True(face.IsVariable);
        Assert.Equal(["wght", "wdth"], face.Axes.Select(a => a.Tag));
        FontAxis w = face.Axes[0];
        Assert.Equal((100f, 400f, 900f), (w.Minimum, w.Default, w.Maximum));
        Assert.Equal("Weight", w.Name);
        Assert.False(w.IsHidden);
        FontAxis wd = face.Axes[1];
        Assert.Equal((62.5f, 100f, 100f), (wd.Minimum, wd.Default, wd.Maximum));
        Assert.Contains(face.NamedInstances, i => i.Name == "Bold" && i.Coordinates.Any(c => c.Tag == "wght" && c.Value == 700));
        Assert.All(face.NamedInstances, i => Assert.Equal(2, i.Coordinates.Count));
        Assert.Equal(["wght", "wdth"], face.Variations.Select(v => v.Tag));
        Assert.Equal([400f, 100f], face.Variations.Select(v => v.Value));
    }

    [Fact]
    public void NamedInstanceEqualsItsCoordinates()
    {
        FontFace face = TestFonts.Public("variable/NotoSans-Variable-Subset.ttf");
        FontNamedInstance bold = face.NamedInstances.First(i => i.Name == "Bold");
        FontFace byName = face.WithNamedInstance("bold");
        FontFace byIndex = face.WithNamedInstance(face.NamedInstances.ToList().IndexOf(bold));
        FontFace byValues = face.WithVariations(bold.Coordinates.ToArray());
        Assert.Equal(byValues.GetNormalizedCoordinates(), byName.GetNormalizedCoordinates());
        Assert.Equal(byValues.GetNormalizedCoordinates(), byIndex.GetNormalizedCoordinates());
        int a = face.GetGlyphIndex('A');
        Assert.Equal(byValues.GetAdvance(a), byName.GetAdvance(a));
        Assert.Throws<ArgumentException>(() => face.WithNamedInstance("No such instance"));
        Assert.Throws<ArgumentOutOfRangeException>(() => face.WithNamedInstance(999));
        Assert.Throws<ArgumentNullException>(() => face.WithNamedInstance(null!));
    }

    [Fact]
    public void FacesThatAreNotVariableIgnoreVariations()
    {
        FontFace face = TestFonts.Noto;
        Assert.False(face.IsVariable);
        Assert.Empty(face.Axes);
        Assert.Empty(face.NamedInstances);
        Assert.Empty(face.Variations);
        Assert.Same(face, face.WithVariations(FontVariation.Weight(700)));
        Assert.Throws<ArgumentOutOfRangeException>(() => face.WithNamedInstance(0));
    }

    [Fact]
    public void DictionaryOverloadTakesTagsAndValues()
    {
        FontFace face = TestFonts.Public("variable/NotoSans-Variable-Subset.ttf");
        FontFace a = face.WithVariations(new Dictionary<string, float> { ["wght"] = 700, ["wdth"] = 80 });
        FontFace b = face.WithVariations(FontVariation.Weight(700), FontVariation.Width(80));
        Assert.Equal(b.GetNormalizedCoordinates(), a.GetNormalizedCoordinates());
        Assert.Throws<ArgumentNullException>(() => face.WithVariations((IEnumerable<KeyValuePair<string, float>>)null!));
    }

    [Fact]
    public void FeatureVariationsSwapLookupsAtTheirCoordinates()
    {
        // The test font draws "a" as "e" from weight 600 (normalized 0.5 and up) through a FeatureVariations record on rvrn.
        FontFace face = TestFonts.Public("variable/SchibstedGrotesk-wght-FeatureVariations.ttf");
        int a = face.GetGlyphIndex('a'), e = face.GetGlyphIndex('e');
        int Shaped(FontFace f) => TextShaping.ShapeRun("a", f)[0].Glyphs[0].GlyphId;
        Assert.Equal(a, Shaped(face));
        Assert.Equal(a, Shaped(face.WithVariations(FontVariation.Weight(500))));
        Assert.Equal(e, Shaped(face.WithVariations(FontVariation.Weight(900))));
    }

    [Fact]
    public void Cff2OutlinesBlendAtTheInstance()
    {
        FontFace face = TestFonts.Public("variable/NotoSansCJK-Variable-Subset.otf");
        Assert.True(face.IsCff);
        int g = face.GetGlyphIndex(0x65E5);
        string light = Describe(face.GetOutline(g));
        string heavy = Describe(face.WithVariations(FontVariation.Weight(900)).GetOutline(g));
        Assert.NotEqual(light, heavy);
        Assert.Equal(light, Describe(face.WithVariations(FontVariation.Weight(100)).GetOutline(g)));
    }

    [Fact]
    public void Cff2VsIndexSelectsTheItemVariationData()
    {
        // Two ItemVariationData with one region each: data 0 uses region 0 (grows with the axis), data 1 uses region 1 (grows towards -1).
        // At +0.5 the first scales its delta by 0.5 and the second by 0; vsindex picks which one blend uses.
        FontFace face0 = FontFace.Load(SyntheticCff2.Build(vsindex: null)).WithVariations(new FontVariation("wght", 750));
        FontFace face1 = FontFace.Load(SyntheticCff2.Build(vsindex: 1)).WithVariations(new FontVariation("wght", 750));
        Assert.Equal(0.5f, face0.GetNormalizedCoordinates()[0]);
        Assert.Equal("M100,0 L300,0 Z", Describe(FontFace.Load(SyntheticCff2.Build(vsindex: null)).GetOutline(1)));
        Assert.Equal("M125,0 L325,0 Z", Describe(face0.GetOutline(1)));
        Assert.Equal("M100,0 L300,0 Z", Describe(face1.GetOutline(1)));
    }

    [Fact]
    public void GvarTuplesHandleSharedPrivateAndIntermediateRegions()
    {
        long work = 0;
        // A square with four points. Tuple 0 (shared points 0 and 2, peak 1) moves x of those two; tuple 1 (private points, intermediate
        // region 0.2 to 0.8 with peak 0.5) moves y of point 3 only.
        byte[] gvar = SyntheticGvar.Build();
        GvarTable table = GvarTable.Create(gvar, 1)!;
        float[] ox = [0, 100, 100, 0];
        float[] oy = [0, 0, 100, 100];
        int[] ends = [3];

        float[] dx = new float[8], dy = new float[8];
        Assert.True(table.GetDeltas(0, [1f], ox, oy, ends, dx, dy, ref work));
        // Full coordinate: tuple 0 at scalar 1. Points 1 and 3 are interpolated from the touched ones (same x, so they take that delta).
        Assert.Equal([10f, 30f, 30f, 10f], dx[..4]);
        Assert.Equal([0f, 0f, 0f, 0f], dy[..4]);

        // Coordinate 0.5: tuple 0 scales by 0.5, tuple 1 sits on its peak.
        dx = new float[8]; dy = new float[8];
        Assert.True(table.GetDeltas(0, [0.5f], ox, oy, ends, dx, dy, ref work));
        Assert.Equal([5f, 15f, 15f, 5f], dx[..4]);
        Assert.Equal([80f, 80f, 80f, 80f], dy[..4]); // one touched point moves its whole contour

        // Coordinate 0.35 is halfway up the intermediate region: its scalar is (0.35 - 0.2) / (0.5 - 0.2) = 0.5.
        dx = new float[8]; dy = new float[8];
        Assert.True(table.GetDeltas(0, [0.35f], ox, oy, ends, dx, dy, ref work));
        Assert.Equal(40f, dy[0], 2);

        // Outside the region (0.9 is past its end) the intermediate tuple does nothing.
        dx = new float[8]; dy = new float[8];
        Assert.True(table.GetDeltas(0, [0.9f], ox, oy, ends, dx, dy, ref work));
        Assert.Equal(0f, dy[0]);

        // The default coordinate changes nothing; a glyph without data reports false.
        dx = new float[8]; dy = new float[8];
        Assert.False(table.GetDeltas(0, [0f], ox, oy, ends, dx, dy, ref work));
        Assert.All(dx, v => Assert.Equal(0f, v));
        Assert.False(table.GetDeltas(1, [1f], ox, oy, ends, new float[8], new float[8], ref work));
    }

    [Fact]
    public void UntouchedPointsAreInterpolatedBetweenTouchedOnes()
    {
        long work = 0;
        byte[] gvar = SyntheticGvar.BuildIup();
        GvarTable table = GvarTable.Create(gvar, 1)!;
        // Points on a line in x: 0, 40, 100, 200, with deltas given for the first and last only (10 and 30).
        float[] ox = [0, 40, 100, 200];
        float[] oy = [0, 0, 50, 50];
        float[] dx = new float[8], dy = new float[8];
        Assert.True(table.GetDeltas(0, [1f], ox, oy, [3], dx, dy, ref work));
        Assert.Equal(10f, dx[0]);
        Assert.Equal(10f + (20f * 40 / 200), dx[1], 3);
        Assert.Equal(10f + (20f * 100 / 200), dx[2], 3);
        Assert.Equal(30f, dx[3]);
    }

    [Fact]
    public void ConcurrentReadersOfOneInstanceAgree()
    {
        FontFace face = TestFonts.Public("variable/NotoSans-Variable-Subset.ttf").WithVariations(FontVariation.Weight(650), FontVariation.Width(80));
        string[] expected = Enumerable.Range(0, face.GlyphCount).Select(g => face.GetAdvance(g) + ":" + Describe(face.GetOutline(g))).ToArray();
        FontFace fresh = TestFonts.Public("variable/NotoSans-Variable-Subset.ttf").WithVariations(FontVariation.Weight(650), FontVariation.Width(80));
        Parallel.For(0, 8, _ =>
        {
            for (int g = fresh.GlyphCount - 1; g >= 0; g--)
            {
                Assert.Equal(expected[g], fresh.GetAdvance(g) + ":" + Describe(fresh.GetOutline(g)));
            }

            TextShaping.ShapeRun("AVAWay Toy fi", fresh);
        });
    }

    [Theory]
    [InlineData("fvar")]
    [InlineData("avar")]
    [InlineData("gvar")]
    [InlineData("HVAR")]
    [InlineData("MVAR")]
    [InlineData("GDEF")]
    [InlineData("GPOS")]
    [InlineData("GSUB")]
    [InlineData("glyf")]
    public void DamagedVariationTablesNeverCrash(string tag)
    {
        foreach (string font in new[] { "variable/Newsreader-opsz-wght-Subset.ttf", "variable/NotoSans-Variable-Subset.ttf" })
        {
            DamageTable(TestFonts.Bytes(font), tag);
        }
    }

    private static void DamageTable(byte[] original, string tag)
    {
        if (!SfntTools.Has(original, tag))
        {
            return;
        }

        int length = SfntTools.Length(original, tag);
        foreach (int cut in new[] { 0, 2, 6, 7, 11, 15, 19, 31, 63, length / 3, length / 2, length - 1 })
        {
            if (cut >= length)
            {
                continue;
            }

            Exercise(SfntTools.Truncate(original, tag, cut));
        }

        // Hostile bytes inside the table: every byte position in a prefix replaced by 0xFF and by 0x00.
        for (int fill = 0; fill < 2; fill++)
        {
            foreach (int at in new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 16, 18, 20, 22, 24, 28, 32, 40 })
            {
                if (at < length)
                {
                    Exercise(SfntTools.Poke(original, tag, at, fill == 0 ? (byte)0xFF : (byte)0));
                }
            }
        }
    }

    private static void Exercise(byte[] font)
    {
        try
        {
            FontFace face = FontFace.Load(font);
            foreach (FontFace f in new[] { face, face.WithVariations(FontVariation.Weight(700), FontVariation.OpticalSize(10)) })
            {
                for (int g = 0; g < f.GlyphCount; g++)
                {
                    f.GetAdvance(g);
                    f.GetLeftSideBearing(g);
                    try
                    {
                        f.GetOutline(g);
                    }
                    catch (FontFormatException)
                    {
                    }
                }

                _ = f.Metrics.Ascender;
                try
                {
                    TextShaping.ShapeRun("AVAWay Toy fi", f);
                }
                catch (FontFormatException)
                {
                }
            }
        }
        catch (FontFormatException)
        {
        }
    }

    private static string Run(FontFace face, string text)
    {
        var sb = new System.Text.StringBuilder();
        foreach (ShapedCluster c in TextShaping.ShapeRun(text, face))
        {
            foreach (ShapedGlyph g in c.Glyphs)
            {
                sb.Append(g).Append(';');
            }
        }

        return sb.ToString();
    }

    private static string Describe(GlyphOutline o)
    {
        var sink = new Sink();
        o.Write(sink);
        return string.Join(" ", sink.Ops.Select(op => op.Verb + string.Join(",", op.Values.Select(v => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)))));
    }

    // Segments as verb plus values, with closing lines that return to the start dropped, so outlines compare whatever way a library closes.
    private static List<float[]> Canonical(GlyphOutline o)
    {
        var sink = new Sink();
        o.Write(sink);
        return Canonical(sink.Ops.Select(op => (op.Verb, op.Values)));
    }

    private static List<float[]> Canonical(JsonElement ops) =>
        Canonical(ops.EnumerateArray().Select(op => (op[0].GetString()![0], op.EnumerateArray().Skip(1).Select(v => (float)v.GetDouble()).ToArray())));

    private static List<float[]> Canonical(IEnumerable<(char Verb, float[] Values)> ops)
    {
        var result = new List<float[]>();
        float px = 0, py = 0;
        foreach ((char verb, float[] v) in ops)
        {
            if (verb == 'Z')
            {
                continue;
            }

            if (verb == 'L' && Math.Abs(v[0] - px) < 0.01f && Math.Abs(v[1] - py) < 0.01f)
            {
                continue; // a line that does not move
            }

            result.Add([verb, .. v]);
            px = v[^2];
            py = v[^1];
        }

        // Drop a line that only returns to its contour's start point when the contour is closed anyway.
        var cleaned = new List<float[]>();
        for (int i = 0; i < result.Count; i++)
        {
            bool last = i + 1 == result.Count || result[i + 1][0] == 'M';
            if (last && result[i][0] == 'L')
            {
                int start = cleaned.FindLastIndex(s => s[0] == 'M');
                if (start >= 0 && Math.Abs(cleaned[start][1] - result[i][1]) < 0.01f && Math.Abs(cleaned[start][2] - result[i][2]) < 0.01f)
                {
                    continue;
                }
            }

            cleaned.Add(result[i]);
        }

        return cleaned;
    }

    private sealed class Sink : IOutlineSink
    {
        public List<(char Verb, float[] Values)> Ops { get; } = [];

        public void MoveTo(float x, float y) => Ops.Add(('M', [x, y]));

        public void LineTo(float x, float y) => Ops.Add(('L', [x, y]));

        public void QuadTo(float cx, float cy, float x, float y) => Ops.Add(('Q', [cx, cy, x, y]));

        public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y) => Ops.Add(('C', [c1x, c1y, c2x, c2y, x, y]));

        public void Close() => Ops.Add(('Z', []));
    }
}
