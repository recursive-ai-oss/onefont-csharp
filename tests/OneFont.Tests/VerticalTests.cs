using System.Text.Json;

namespace OneFont.Tests;

/// <summary>
/// Vertical text: vertical metrics (<c>vhea</c>, <c>vmtx</c>, <c>VORG</c>, <c>VVAR</c> and the fallback), vertical shaping and the
/// Vertical_Orientation property. Expected glyphs for the real and synthetic fonts come from HarfBuzz (direction ttb), recorded by
/// <c>tools/fonts/make-vertical-data.py</c>; the values the specifications fix are written out by hand.
/// </summary>
public class VerticalTests
{
    private const string Cjk = "fonts/NotoSansCJK-Subset.otf";
    private const string Plain = "synthetic/Vertical.ttf";
    private const string None = "synthetic/Vertical-None.ttf";
    private const string Var = "synthetic/VerticalVar.ttf";
    private const string VarVorg = "synthetic/VerticalVar-Vorg.ttf";

    private static string Path(string relative) => System.IO.Path.Combine(AppContext.BaseDirectory, "testdata", relative);

    private static FontFace Load(string relative, params (string Tag, float Value)[] variations)
    {
        FontFace face = FontFace.Load(File.ReadAllBytes(Path(relative)));
        return variations.Length == 0 ? face : face.WithVariations(variations.Select(v => new FontVariation(v.Tag, v.Value)).ToArray());
    }

    private static ShapingOptions Vertical(params string[] features)
    {
        var o = new ShapingOptions { Vertical = true };
        foreach (string f in features)
        {
            o.Features.Add(f[0] == '-' ? FontFeature.Off(f[1..]) : FontFeature.On(f));
        }

        return o;
    }

    private static List<CodePointGlyph> Shape(FontFace face, string text, ShapingOptions? options)
    {
        var cps = new List<int>();
        var offsets = new List<int>();
        for (int i = 0; i < text.Length; i += char.IsSurrogatePair(text, i) ? 2 : 1)
        {
            cps.Add(char.ConvertToUtf32(text, i));
            offsets.Add(i);
        }

        var list = new List<CodePointGlyph>();
        uint script = 0;
        TextShaping.ShapeCodePoints(face, [.. cps], [.. offsets], list, false, options, ref script);
        return list;
    }

    // ---- UAX #50 ----

    [Fact]
    public void VerticalOrientationMatchesTheUnicodeDataFileForEveryCodePoint()
    {
        var expected = new VerticalOrientation[0x110000];
        foreach (string raw in File.ReadLines(Path("unicode/VerticalOrientation.txt")))
        {
            string line = raw.Split('#')[0].Trim();
            if (line.Length == 0)
            {
                continue;
            }

            string[] parts = line.Split(';', StringSplitOptions.TrimEntries);
            string[] range = parts[0].Split("..");
            int lo = Convert.ToInt32(range[0], 16);
            int hi = Convert.ToInt32(range[^1], 16);
            var value = parts[1] switch
            {
                "R" => VerticalOrientation.Rotated,
                "U" => VerticalOrientation.Upright,
                "Tr" => VerticalOrientation.TransformedRotated,
                "Tu" => VerticalOrientation.TransformedUpright,
                _ => throw new InvalidOperationException(parts[1]),
            };
            for (int c = lo; c <= hi; c++)
            {
                expected[c] = value;
            }
        }

        var wrong = new List<string>();
        for (int c = 0; c < expected.Length; c++)
        {
            if (UnicodeProperties.GetVerticalOrientation(c) != expected[c])
            {
                wrong.Add($"U+{c:X4}");
            }
        }

        Assert.Empty(wrong);
    }

    [Theory]
    [InlineData(0x41, VerticalOrientation.Rotated)]
    [InlineData(0xE01, VerticalOrientation.Rotated)]
    [InlineData(0xA7, VerticalOrientation.Upright)]
    [InlineData(0x3042, VerticalOrientation.Upright)]
    [InlineData(0x4E00, VerticalOrientation.Upright)]
    [InlineData(0x20000, VerticalOrientation.Upright)]
    [InlineData(0x1F600, VerticalOrientation.Upright)]
    [InlineData(0x2065, VerticalOrientation.Upright)]
    [InlineData(0x3001, VerticalOrientation.TransformedUpright)]
    [InlineData(0x3041, VerticalOrientation.TransformedUpright)]
    [InlineData(0xFF01, VerticalOrientation.TransformedUpright)]
    [InlineData(0x300C, VerticalOrientation.TransformedRotated)]
    [InlineData(0x30FC, VerticalOrientation.TransformedRotated)]
    [InlineData(-1, VerticalOrientation.Rotated)]
    [InlineData(0x110000, VerticalOrientation.Rotated)]
    public void VerticalOrientationSpotChecks(int codePoint, VerticalOrientation expected) =>
        Assert.Equal(expected, UnicodeProperties.GetVerticalOrientation(codePoint));

    // ---- vertical metrics ----

    [Fact]
    public void VmtxWithoutVorgPutsTheOriginAtTheTopSideBearingPlusTheGlyphTop()
    {
        FontFace face = Load(Plain);
        Assert.True(face.HasVerticalMetrics);
        int a = face.GetGlyphIndex('A');
        int ideo = face.GetGlyphIndex(0x4E00);
        int sun = face.GetGlyphIndex(0x65E5);
        Assert.Equal(900, face.GetVerticalAdvance(a));
        Assert.Equal(1000, face.GetVerticalAdvance(ideo));

        // OpenType vmtx: origin y = topSideBearing + yMax. A: 40 + 700; U+4E00: 420 + 380; U+65E5: 20 + 820; the space has no outline: 0 + 0.
        Assert.Equal(740, face.GetVerticalOriginY(a));
        Assert.Equal(800, face.GetVerticalOriginY(ideo));
        Assert.Equal(840, face.GetVerticalOriginY(sun));
        Assert.Equal(0, face.GetVerticalOriginY(face.GetGlyphIndex(' ')));

        // The x origin centers the glyph: half its horizontal advance.
        Assert.Equal(300, face.GetVerticalOriginX(a));
        Assert.Equal(500, face.GetVerticalOriginX(ideo));
    }

    [Fact]
    public void VorgGivesTheOriginAndItsDefault()
    {
        FontFace face = Load(Cjk);
        Assert.True(face.HasVerticalMetrics);
        int g = face.GetGlyphIndex(0x65E5);
        Assert.Equal(1000, face.GetVerticalAdvance(g));
        Assert.Equal(880, face.GetVerticalOriginY(g));
        Assert.Equal(500, face.GetVerticalOriginX(g));
        Assert.Equal(1000, face.GetVerticalAdvance(face.GetGlyphIndex('A')));
    }

    [Fact]
    public void AFontWithoutVerticalMetricsUsesTheAscentAndDescent()
    {
        FontFace face = Load(None);
        Assert.False(face.HasVerticalMetrics);
        int a = face.GetGlyphIndex('A');
        Assert.Equal(face.Metrics.Ascender - face.Metrics.Descender, face.GetVerticalAdvance(a));
        Assert.Equal(1000, face.GetVerticalAdvance(a));
        Assert.Equal(face.GetVerticalAdvance(a), face.GetVerticalAdvance(face.GetGlyphIndex(0x4E00)));
        Assert.Equal(face.Metrics.Ascender, face.GetVerticalOriginY(a));
        Assert.Equal(300, face.GetVerticalOriginX(a));

        FontFace latin = TestFonts.Noto;
        Assert.False(latin.HasVerticalMetrics);
        Assert.Equal(1362, latin.GetVerticalAdvance(latin.GetGlyphIndex('A')));
        Assert.Equal(1069, latin.GetVerticalOriginY(latin.GetGlyphIndex('A')));
    }

    [Fact]
    public void VvarMovesAdvanceHeightsAndTopSideBearings()
    {
        FontFace def = Load(Var);
        FontFace bold = Load(Var, ("wght", 900));
        FontFace mid = Load(Var, ("wght", 650));
        int a = def.GetGlyphIndex('A');
        int ideo = def.GetGlyphIndex(0x4E00);

        Assert.Equal(900, def.GetVerticalAdvance(a));
        Assert.Equal(1000, def.GetVerticalAdvance(ideo));
        Assert.Equal(800, def.GetVerticalOriginY(ideo));

        // At wght 900 the advance height grows by 100 and the ideographs' top side bearing by 30 while A's shrinks by 20 (VVAR).
        Assert.Equal(1000, bold.GetVerticalAdvance(a));
        Assert.Equal(1100, bold.GetVerticalAdvance(ideo));
        Assert.Equal(830, bold.GetVerticalOriginY(ideo));
        Assert.Equal(720, bold.GetVerticalOriginY(a));

        // Half way (650 of 400..900) the region's scalar is 0.5: +50 and +15.
        Assert.Equal(1050, mid.GetVerticalAdvance(ideo));
        Assert.Equal(815, mid.GetVerticalOriginY(ideo));
    }

    [Fact]
    public void VvarMovesTheVorgOrigins()
    {
        FontFace def = Load(VarVorg);
        FontFace bold = Load(VarVorg, ("wght", 900));
        int ideo = def.GetGlyphIndex(0x4E00);
        int stop = def.GetGlyphIndex(0x3002);
        int a = def.GetGlyphIndex('A');
        Assert.Equal(850, def.GetVerticalOriginY(ideo)); // the table's default
        Assert.Equal(780, def.GetVerticalOriginY(stop)); // an entry
        Assert.Equal(875, bold.GetVerticalOriginY(ideo));
        Assert.Equal(805, bold.GetVerticalOriginY(stop));
        Assert.Equal(850, bold.GetVerticalOriginY(a)); // no delta for A
        Assert.Equal(1100, bold.GetVerticalAdvance(ideo));
    }

    [Fact]
    public void DamagedVerticalTablesAreIgnoredNotRead()
    {
        // vhea declaring more long metrics than vmtx holds: no vertical metrics at all.
        byte[] font = File.ReadAllBytes(Path(Plain));
        PatchU16(font, "vhea", 34, 0xFFFF);
        FontFace bad = FontFace.Load(font);
        Assert.False(bad.HasVerticalMetrics);
        Assert.Equal(1000, bad.GetVerticalAdvance(bad.GetGlyphIndex('A')));

        // A VORG that declares more records than it holds is ignored: the origin is then the top side bearing plus the glyph's top.
        byte[] vorg = File.ReadAllBytes(Path(VarVorg));
        PatchU16(vorg, "VORG", 6, 0xFFFF);
        FontFace noVorg = FontFace.Load(vorg);
        Assert.True(noVorg.HasVerticalMetrics);
        Assert.Equal(800, noVorg.GetVerticalOriginY(noVorg.GetGlyphIndex(0x4E00)));

        // A VVAR whose store offset points outside the table leaves the default instance's metrics at every instance.
        byte[] vvar = File.ReadAllBytes(Path(Var));
        PatchU16(vvar, "VVAR", 4, 0x7FFF);
        FontFace noStore = FontFace.Load(vvar).WithVariations(new FontVariation("wght", 900));
        Assert.Equal(1000, noStore.GetVerticalAdvance(noStore.GetGlyphIndex(0x4E00)));

        // A vmtx shorter than the glyph count: the missing top side bearings read as 0 and nothing throws.
        byte[] shortVmtx = File.ReadAllBytes(Path(Plain));
        PatchU16(shortVmtx, "vhea", 34, 2);
        FontFace few = FontFace.Load(shortVmtx);
        Assert.True(few.HasVerticalMetrics);
        int last = few.GlyphCount - 1;
        Assert.Equal(1000, few.GetVerticalAdvance(last));
        _ = few.GetVerticalOriginY(last);
        _ = few.GetVerticalAdvance(-5);
        _ = few.GetVerticalOriginY(70000);
    }

    // Overwrites a 16-bit big-endian field inside a table of an sfnt (the directory is parsed here, not by the library).
    private static void PatchU16(byte[] font, string tag, int offsetInTable, int value)
    {
        int tables = (font[4] << 8) | font[5];
        for (int i = 0; i < tables; i++)
        {
            int e = 12 + (16 * i);
            if (System.Text.Encoding.ASCII.GetString(font, e, 4) == tag)
            {
                int start = (font[e + 8] << 24) | (font[e + 9] << 16) | (font[e + 10] << 8) | font[e + 11];
                font[start + offsetInTable] = (byte)(value >> 8);
                font[start + offsetInTable + 1] = (byte)value;
                return;
            }
        }

        throw new InvalidOperationException(tag);
    }

    // ---- shaping ----

    [Fact]
    public void VertAndVrt2SubstituteInVerticalRunsOnly()
    {
        FontFace face = Load(Plain);
        int a = face.GetGlyphIndex('A');
        int two = face.GetGlyphIndex(0x4E8C);
        int stop = face.GetGlyphIndex(0x3002);

        List<CodePointGlyph> v = Shape(face, "A\u4E8C\u3002", Vertical("vrt2"));
        Assert.Equal([a + 1, two + 1, stop + 1], v.Select(g => g.GlyphId)); // A.vert, uni4E8C.vrt2, uni3002.vert

        // vrt2 is off unless asked for.
        Assert.Equal([a + 1, two, stop + 1], Shape(face, "A\u4E8C\u3002", Vertical()).Select(g => g.GlyphId));

        List<CodePointGlyph> h = Shape(face, "A\u4E8C\u3002", new ShapingOptions());
        Assert.Equal([a, two, stop], h.Select(g => g.GlyphId));
        Assert.All(h, g => Assert.Equal(0, g.YAdvance));
    }

    [Fact]
    public void FeatureSettingsStillWinInAVerticalRun()
    {
        FontFace face = Load(Plain);
        int a = face.GetGlyphIndex('A');
        int two = face.GetGlyphIndex(0x4E8C);
        Assert.Equal([a, two], Shape(face, "A\u4E8C", Vertical("-vert")).Select(g => g.GlyphId));
        Assert.Equal([a, two + 1], Shape(face, "A\u4E8C", Vertical("-vert", "vrt2")).Select(g => g.GlyphId));
        Assert.Equal([a + 1, two + 1], Shape(face, "A\u4E8C", Vertical("vrt2")).Select(g => g.GlyphId));

        // vert asked for in a horizontal run works too.
        var horizontal = new ShapingOptions();
        horizontal.Features.Add(FontFeature.On("vert"));
        Assert.Equal([a + 1], Shape(face, "A", horizontal).Select(g => g.GlyphId));
    }

    [Fact]
    public void GlyphsCarryTheirVerticalAdvanceAndTheOffsetFromTheVerticalOrigin()
    {
        FontFace face = Load(Plain);
        List<CodePointGlyph> run = Shape(face, "\u4E00\u65E5A", Vertical("-vkrn"));
        int a = face.GetGlyphIndex('A') + 1; // A.vert: advance height 900, top side bearing 40, yMax 700; advance width 600
        CodePointGlyph[] expected =
        [
            new(face.GetGlyphIndex(0x4E00), 0, 0x4E00, 0, -500, -800, -1000),
            new(face.GetGlyphIndex(0x65E5), 1, 0x65E5, 0, -500, -840, -1000),
            new(a, 2, 'A', 0, -300, -740, -900),
        ];
        Assert.Equal(expected, run);
    }

    [Fact]
    public void VerticalKerningAppliesAndHorizontalKerningDoesNot()
    {
        FontFace face = Load(Plain);
        const string pair = "\u4E00\u4E8C";

        // vkrn (-120 on the first glyph's advance height) applies when asked for; the horizontal kern pair of the same glyphs (-60) never does.
        Assert.Equal([-1000, -1000], Shape(face, pair, Vertical()).Select(g => g.YAdvance)); // off by default
        List<CodePointGlyph> v = Shape(face, pair, Vertical("vkrn"));
        Assert.Equal([-880, -1000], v.Select(g => g.YAdvance));
        Assert.Equal([0, 0], v.Select(g => g.XAdvance));

        // The user can ask for kern with vkrn off: kern never reaches the advances of a vertical run.
        List<CodePointGlyph> off = Shape(face, pair, Vertical("kern"));
        Assert.Equal([-1000, -1000], off.Select(g => g.YAdvance));

        // A horizontal run is kerned and has no vertical advance.
        List<CodePointGlyph> h = Shape(face, pair, new ShapingOptions());
        Assert.Equal([940, 1000], h.Select(g => g.XAdvance));
        Assert.Equal([0, 0], h.Select(g => g.YAdvance));

        // A positive value lengthens the advance (the second vkrn pair): the advance height 1000 plus 70.
        Assert.Equal([-1070, -1000], Shape(face, "\u4E8C\u65E5", Vertical("vkrn")).Select(g => g.YAdvance));
    }

    [Fact]
    public void LigaturesAndContextualFeaturesOfHorizontalTextAreOffInTheSimpleScripts()
    {
        FontFace noto = TestFonts.Public(TestFonts.Shaping);
        Assert.Single(Shape(noto, "fi", new ShapingOptions())); // the font ligates fi in a horizontal run
        Assert.Equal(2, Shape(noto, "fi", new ShapingOptions { Vertical = true }).Count);

        // ...unless the caller asks for the ligature.
        Assert.Single(Shape(noto, "fi", Vertical("liga")));
    }

    [Fact]
    public void ARunWithoutVerticalMetricsStacksAtTheLineHeight()
    {
        FontFace face = Load(None);
        List<CodePointGlyph> run = Shape(face, "A\u4E00", Vertical("-vkrn"));
        Assert.Equal(0, run[0].XAdvance);
        Assert.Equal(-1000, run[0].YAdvance);
        Assert.Equal(-1000, run[1].YAdvance);
        Assert.Equal(-300, run[0].XOffset); // the glyph's own origin is half its advance left of the column's center line
        Assert.Equal(-800, run[0].YOffset); // and the ascent below the top of its cell
        Assert.Equal(-500, run[1].XOffset);
    }

    [Fact]
    public void MarksAttachRelativeToTheirBaseInAColumn()
    {
        // lookup-gpos-attach.ttf has no vertical metrics: advance height 800 + 200, origin at the ascent 800, x origin 250 (a is 500 wide).
        // Horizontally the mark m3 sits at (-260, 620) from the pen after 'a': anchor difference (240, 620) less the base advance.
        FontFace face = FontFace.Load(File.ReadAllBytes(Path("synthetic/lookup-gpos-attach.ttf")));
        List<CodePointGlyph> run = Shape(face, "a\u0302", Vertical("-liga"));
        Assert.Equal(
            [
                new CodePointGlyph(1, 0, 'a', 0, -250, -800, -1000),
                new CodePointGlyph(11, 1, 0x302, 0, -10, 820, 0), // base offset + anchor difference; the column advance puts its own pen 1000 lower
            ],
            run);
    }

    [Fact]
    public void ClustersSumTheirGlyphsVerticalAdvances()
    {
        FontFace face = Load(Plain);
        IReadOnlyList<ShapedCluster> clusters = TextShaping.ShapeRun("\u4E00\u65E5A", face, false, Vertical("-vkrn"));
        Assert.Equal([-1000, -1000, -900], clusters.Select(c => c.YAdvance));
        Assert.All(clusters, c => Assert.Equal(0, c.Advance));

        var run = new ShapedRun();
        TextShaping.ShapeRun("\u4E00\u65E5A", face, run, false, Vertical("-vkrn"));
        Assert.Equal(clusters.Select(c => c.YAdvance), run.Clusters.ToArray().Select(c => c.YAdvance));
        Assert.Equal(clusters.SelectMany(c => c.Glyphs.ToArray()), run.Glyphs.ToArray());
        Assert.Equal(-900, run.Glyphs[2].YAdvance);
    }

    [Fact]
    public void TheFallbackChainShapesEachClusterVerticallyWithItsOwnFace()
    {
        FontFace plain = Load(Plain);
        FontFace cjk = Load(Cjk);
        var chain = new FontFallbackChain([plain, cjk]);
        IReadOnlyList<ShapedCluster> clusters = chain.ShapeRun("A\u3042\u4E00", false, Vertical("-vkrn"));
        Assert.Equal([0, 1, 0], clusters.Select(c => c.FaceIndex));
        Assert.Equal([-900, -1000, -1000], clusters.Select(c => c.YAdvance));
        Assert.All(clusters, c => Assert.Equal(0, c.Advance));

        var run = new ShapedRun();
        chain.ShapeRun("A\u3042\u4E00", run, false, Vertical("-vkrn"));
        Assert.Equal(clusters.Select(c => c.YAdvance), run.Clusters.ToArray().Select(c => c.YAdvance));
    }

    [Fact]
    public void ShapingAWarmedUpVerticalRunAllocatesNothing()
    {
        FontFace cjk = Load(Cjk);
        FontFace plain = Load(Plain);
        FontFace bold = Load(Var, ("wght", 900));
        var chain = new FontFallbackChain([plain, cjk]);
        ShapingOptions options = Vertical();
        string text = string.Join('\u3002', Enumerable.Repeat("\u65E5\u672C\u8A9E\u3042\u3044\u3046\u3048\u3064\u3084A\u4E00\u4E8C", 40));
        var run = new ShapedRun();
        var points = new CodePointRun();
        int[] cps = [.. text.Select(c => (int)c)];
        int[] clusters = [.. Enumerable.Range(0, cps.Length)];

        (string Name, Action Call)[] calls =
        [
            ("cjk", () => TextShaping.ShapeRun(text, cjk, run, false, options)),
            ("no-vorg", () => TextShaping.ShapeRun(text, plain, run, false, options)),
            ("variable", () => TextShaping.ShapeRun(text, bold, run, false, options)),
            ("chain", () => chain.ShapeRun(text, run, false, options)),
            ("code points", () => { uint s = 0; TextShaping.ShapeCodePoints(cjk, cps, clusters, points, false, options, ref s); }),
        ];
        var report = new List<string>();
        foreach ((string name, Action call) in calls)
        {
            for (int i = 0; i < 10; i++)
            {
                call();
            }

            // As in the horizontal check: tiered compilation can charge the first window, a real allocation shows in every one.
            long allocated = long.MaxValue;
            for (int attempt = 0; attempt < 3 && allocated != 0; attempt++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 20; i++)
                {
                    call();
                }

                allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
            }

            if (allocated != 0)
            {
                report.Add($"{name}: {allocated / 20} bytes per call");
            }
        }

        Assert.Empty(report);
    }

    // ---- HarfBuzz agreement ----

    public static IEnumerable<object[]> HarfBuzzCases()
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path("vertical/expected.json")));
        int n = 0;
        foreach (JsonElement c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            yield return [n++, c.GetRawText()];
        }
    }

    [Theory]
    [MemberData(nameof(HarfBuzzCases))]
    public void GlyphsAdvancesAndOffsetsEqualHarfBuzzTopToBottom(int index, string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement c = doc.RootElement;
        string fontKey = c.GetProperty("font").GetString()!;
        string file = fontKey switch
        {
            "cjk" => Cjk,
            "cjkvar" => "fonts/variable/NotoSansCJK-Variable-Subset.otf",
            "vert" => Plain,
            "vertnone" => None,
            "vertvar" => Var,
            "vertvarvorg" => VarVorg,
            _ => throw new InvalidOperationException(fontKey),
        };
        var variations = c.GetProperty("variations").EnumerateObject().Select(p => (p.Name, (float)p.Value.GetDouble())).ToArray();
        FontFace face = Load(file, variations);
        var options = new ShapingOptions { Vertical = true, Language = c.GetProperty("language").GetString() };
        foreach (JsonProperty f in c.GetProperty("features").EnumerateObject())
        {
            options.Features.Add(new FontFeature(f.Name, f.Value.GetBoolean() ? 1 : 0));
        }

        string ignore = c.GetProperty("ignore").GetString()!;
        string text = c.GetProperty("text").GetString()!;
        List<CodePointGlyph> ours = Shape(face, text, options);
        JsonElement[] hb = [.. c.GetProperty("glyphs").EnumerateArray()];
        string label = $"case {index} ({fontKey}, {c.GetProperty("note").GetString()})";
        Assert.True(hb.Length == ours.Count, $"{label}: glyph count {ours.Count}, HarfBuzz {hb.Length}");
        for (int i = 0; i < hb.Length; i++)
        {
            int[] h = [.. hb[i].EnumerateArray().Select(e => e.GetInt32())];
            CodePointGlyph g = ours[i];
            Assert.True(h[0] == g.GlyphId, $"{label} glyph {i}: id {g.GlyphId}, HarfBuzz {h[0]}");
            Assert.True(h[1] == g.Cluster, $"{label} glyph {i}: cluster {g.Cluster}, HarfBuzz {h[1]}");
            Assert.True(h[2] == g.XAdvance, $"{label} glyph {i}: x advance {g.XAdvance}, HarfBuzz {h[2]}");
            Assert.True(h[3] == g.YAdvance, $"{label} glyph {i}: y advance {g.YAdvance}, HarfBuzz {h[3]}");
            Assert.True(h[4] == g.XOffset, $"{label} glyph {i}: x offset {g.XOffset}, HarfBuzz {h[4]}");
            if (ignore != "y")
            {
                Assert.True(h[5] == g.YOffset, $"{label} glyph {i}: y offset {g.YOffset}, HarfBuzz {h[5]}");
            }
        }
    }
}
