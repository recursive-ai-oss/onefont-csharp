using System.Diagnostics;
using OneFont.Fonts;
using OneFont.Shaping;

namespace OneFont.Tests;

/// <summary>
/// Small fonts that would cost seconds or gigabytes if work were counted per step only: each test checks that a budget or a limit
/// cuts the cost off, mostly by looking at what is no longer applied past it.
/// </summary>
public class HostileShapingTests
{
    private static readonly int[] Advances = [.. Enumerable.Repeat(100, 12)];

    // Glyph 1 becomes glyph 2: put after a costly lookup, it shows whether the budget ran out.
    private static LookupSpec Marker() => new(1, 0, new Blob().U16(1).Ref(Blob.Cov(1)).U16(1).Build());

    private static List<ShapedRunGlyph> Shape(LookupSpec[] lookups, int length)
    {
        byte[] gsub = LayoutFont.Table(false, [new FeatureSpec("ccmp", [.. Enumerable.Range(0, lookups.Length)])], lookups);
        FontData face = LayoutFont.Face(LayoutFont.Font(Advances, null, gsub));
        var output = new List<ShapedRunGlyph>();
        TextShaper.ShapeGlyphs(face, [.. Enumerable.Repeat(1, length)], 0, FeatureSet.Empty, output);
        return output;
    }

    // A context on glyph 1 whose one rule set lists the same rule many times.
    private static LookupSpec Context(int rules, Blob rule)
    {
        var set = new Blob().U16(rules);
        for (int i = 0; i < rules; i++)
        {
            set.Ref(rule);
        }

        return new LookupSpec(5, 0, new Blob().U16(1).Ref(Blob.Cov(1)).U16(1).Ref(set).Build());
    }

    [Fact]
    public void LigatureEntriesThatCannotMatchAreWork()
    {
        var ligature = new Blob().U16(3, 0); // no components
        var set = new Blob().U16(30000);
        for (int i = 0; i < 30000; i++)
        {
            set.Ref(ligature);
        }

        var lookup = new LookupSpec(4, 0, new Blob().U16(1).Ref(Blob.Cov(1)).U16(1).Ref(set).Build());
        Assert.All(Shape([lookup, Marker()], 20000), g => Assert.Equal(1, g.GlyphId));
        Assert.All(Shape([lookup, Marker()], 8), g => Assert.Equal(2, g.GlyphId));
    }

    [Fact]
    public void IgnoredGlyphsWalkedForALaterComponentStopALigatureSet()
    {
        // 30,000 entries of three components; the first two match and the third is looked for past a long stretch of ignored
        // marks, once per entry. The walking is work, so the set is left off when the run's budget is spent.
        const int Marks = 20_000;
        var ligature = new Blob().U16(2, 3, 1, 9);
        var set = new Blob().U16(30000);
        for (int i = 0; i < 30000; i++)
        {
            set.Ref(ligature);
        }

        var lookup = new LookupSpec(4, 8, new Blob().U16(1).Ref(Blob.Cov(1)).U16(1).Ref(set).Build());
        byte[] gdef = LayoutFont.Gdef([(1, 1, 1), (3, 3, 3)]);
        byte[] gsub = LayoutFont.Table(false, [new FeatureSpec("ccmp", 0)], [lookup]);
        FontData face = LayoutFont.Face(LayoutFont.Font(Advances, gdef, gsub));
        var output = new List<ShapedRunGlyph>();
        TextShaper.ShapeGlyphs(face, [1, 1, .. Enumerable.Repeat(3, Marks), 1], 0, FeatureSet.Empty, output);

        long budget = 65536 + (1025L * (Marks + 3));
        Assert.InRange(ShapeScratch.Current.Budget.GsubExtra, budget / 2, budget + 100_000);
    }

    [Fact]
    public void ContextRulesThatDoNotMatchAreWork()
    {
        LookupSpec lookup = Context(30000, new Blob().U16(2, 0, 9));
        Assert.All(Shape([lookup, Marker()], 5000), g => Assert.Equal(1, g.GlyphId));
    }

    [Fact]
    public void LookupRecordsThatChangeNothingAreWork()
    {
        var rule = new Blob().U16(1, 15000);
        for (int i = 0; i < 15000; i++)
        {
            rule.U16(0, 2); // position 0, the lookup without subtables
        }

        byte[] gsub = LayoutFont.Table(false, [new FeatureSpec("ccmp", 0, 1)], [Context(1, rule), Marker(), new LookupSpec(1, 0)]);
        FontData face = LayoutFont.Face(LayoutFont.Font(Advances, null, gsub));
        var output = new List<ShapedRunGlyph>();
        TextShaper.ShapeGlyphs(face, [.. Enumerable.Repeat(1, 8000)], 0, FeatureSet.Empty, output);
        Assert.All(output, g => Assert.Equal(1, g.GlyphId));
    }

    [Fact]
    public void ManyLookupsOverALongRunStopAtTheVisitLimit()
    {
        LookupSpec[] lookups = [.. Enumerable.Range(0, 5000).Select(_ => new LookupSpec(1, 0)), Marker()];
        Assert.All(Shape(lookups, 60000), g => Assert.Equal(1, g.GlyphId));
    }

    [Fact]
    public void GlyphsSkippedThroughAMarkFilteringSetAreCounted()
    {
        // 8,000 lookups that skip every mark their set does not list (glyph 2 is such a mark), then the marker.
        byte[] gdef = LayoutFont.Gdef([(1, 1, 1), (2, 2, 3)], markSets: [[9]]);
        var body = new Bytes().U16(1, 0x10, 1, 10, 0).U16(1, 6, 1).Add(LayoutFont.Coverage(9));
        FontData face = LayoutFont.Face(LayoutFont.Font(Advances, gdef, SharedLookups(8000, body, Marker())));
        var output = new List<ShapedRunGlyph>();

        // 'A' followed by marks: the walk over them for 8,000 lookups passes 2^28 only because each asks the set.
        TextShaper.ShapeGlyphs(face, [1, .. Enumerable.Repeat(2, 10_000)], 0, FeatureSet.Empty, output);
        Assert.Equal(1, output[0].GlyphId);
        output.Clear();
        TextShaper.ShapeGlyphs(face, [1, .. Enumerable.Repeat(2, 100)], 0, FeatureSet.Empty, output);
        Assert.Equal(2, output[0].GlyphId);
    }

    [Fact]
    public void RunsOfOneCallShareOneBudget()
    {
        // 30,000 subtables that do not cover the glyph in front of the one that does: each 'A' costs 30,000 steps.
        byte[] other = new Blob().U16(3).Ref(Blob.Cov(1)).U16(1).Build();
        byte[] match = new Blob().U16(1).Ref(Blob.Cov(1)).U16(1).Build();
        var body = new Bytes().U16(1, 0, 30000);
        for (int i = 0; i < 30000; i++)
        {
            body.U16(i < 29999 ? 60006 : 60006 + other.Length);
        }

        FontFace face = FontFace.Load(LayoutFont.Font(Advances, null, SharedLookups(1, body.Add(other).Add(match))));
        IReadOnlyList<ShapedCluster> clusters = TextShaping.ShapeRun(string.Concat(Enumerable.Repeat("A\u03B1", 5000)), face);
        Assert.Equal(2, clusters[0].Glyphs[0].GlyphId);
        Assert.Equal(1, clusters[^2].Glyphs[0].GlyphId);
        Assert.InRange(ShapeScratch.Current.Budget.GsubWork, 1, ShapeBudget.MinWork + 100_000);
    }

    [Fact]
    public void ALongCallOfManyRunsShapesAsItsPiecesDo()
    {
        // 200 subtables are tried for each 'A': 80 million attempts over this text, more than 2^26.
        byte[] other = new Blob().U16(3).Ref(Blob.Cov(1)).U16(1).Build();
        byte[] match = new Blob().U16(1).Ref(Blob.Cov(1)).U16(1).Build();
        var body = new Bytes().U16(1, 0, 200);
        for (int i = 0; i < 200; i++)
        {
            body.U16(i < 199 ? 406 : 406 + other.Length);
        }

        FontFace face = FontFace.Load(LayoutFont.Font(Advances, null, SharedLookups(1, body.Add(other).Add(match))));
        string piece = string.Concat(Enumerable.Repeat("A\u03B1", 1000));
        string text = string.Concat(Enumerable.Repeat(piece, 400));
        var run = new ShapedRun();
        TextShaping.ShapeRun(piece, face, run);
        int[] expected = [.. run.Glyphs.ToArray().Select(g => g.GlyphId)];
        TextShaping.ShapeRun(text, face, run);
        Assert.Equal(Enumerable.Repeat(expected, 400).SelectMany(g => g), run.Glyphs.ToArray().Select(g => g.GlyphId));
    }

    [Fact]
    public void RunsOfOneCallShareOneGrowthLimit()
    {
        var sequence = new Blob().U16(260);
        for (int i = 0; i < 260; i++)
        {
            sequence.U16(2);
        }

        byte[] multiple = new Blob().U16(1).Ref(Blob.Cov(1)).U16(1).Ref(sequence).Build();
        byte[] gsub = LayoutFont.Table(false, [new FeatureSpec("ccmp", 0)], [new LookupSpec(2, 0, multiple)]);
        FontFace face = FontFace.Load(LayoutFont.Font(Advances, null, gsub));
        string text = string.Concat(Enumerable.Repeat("A\u03B1", 2000));
        int glyphs = TextShaping.ShapeRun(text, face).Sum(c => c.Glyphs.Length);
        Assert.InRange(glyphs, text.Length, (9 * text.Length) + 256);
    }

    [Fact]
    public void ALongStackOfMarksIsNotWalkedOncePerMark()
    {
        // Glyph 1 is the base, glyph 2 a mark placed on it.
        byte[] markBase = new Blob().U16(1).Ref(Blob.Cov(2)).Ref(Blob.Cov(1)).U16(1)
            .Ref(new Blob().U16(1, 0).Ref(Blob.Anchor(10, 20)))
            .Ref(new Blob().U16(1).Ref(Blob.Anchor(100, 200))).Build();
        byte[] gdef = LayoutFont.Gdef([(1, 1, 1), (2, 2, 3)]);
        byte[] gpos = LayoutFont.Table(true, [new FeatureSpec("mark", 0)], [new LookupSpec(4, 0, markBase)]);
        FontData face = LayoutFont.Face(LayoutFont.Font(Advances, gdef, null, gpos));
        int[] run = [1, .. Enumerable.Repeat(2, 200_000)];
        var output = new List<ShapedRunGlyph>();
        var time = Stopwatch.StartNew();
        TextShaper.ShapeGlyphs(face, run, 0, FeatureSet.Empty, output);
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(10), $"{time.Elapsed}"); // under 1 s; walking back each time takes over 20 s
        Assert.Equal(180, output[^1].YOffset);
    }

    [Fact]
    public void AnIndicSyllableIsNotScannedPastItsLongestLength()
    {
        const byte Consonant = 1;
        const byte Matra = 8;
        Assert.Equal(3, IndicShaper.MatchSyllable([Consonant, Matra, Matra], 0, 3, out _));
        byte[] categories = [Consonant, .. Enumerable.Repeat(Matra, 1000)];
        Assert.InRange(IndicShaper.MatchSyllable(categories, 0, categories.Length, out _), 1, SyllableSupport.MaxSyllable + 1);
    }

    [Fact]
    public void APlanRunsALimitedNumberOfLookups()
    {
        FontData face = LayoutFont.Face(LayoutFont.Font(Advances, null, SharedLookups(9000, new Bytes().U16(1, 0, 0))));
        ShapePlan plan = ShapePlan.Build(face.Layout, GenericShaper.Instance, Tag.Latn, 0, FeatureSet.Empty);
        Assert.Equal(ShapePlan.MaxLookups, plan.Gsub.Sum(stage => stage.Length));
    }

    [Fact]
    public void LookupsSharingTheirSubtablesAreReadWithinALimit()
    {
        var body = new Bytes().U16(1, 0, 30000);
        for (int i = 0; i < 30000; i++)
        {
            body.U16(60006);
        }

        LayoutTable table = LayoutTable.Create(SharedLookups(100, body), isGpos: false)!;
        Assert.NotNull(table.GetLookup(0));
        Assert.Null(table.GetLookup(99));
    }

    [Fact]
    public void FirstGlyphSetsAreWorkedOutWithinALimit()
    {
        byte[] everything = LayoutFont.CoverageRanges((0, 65535));
        var body = new Bytes().U16(1, 0, 1, 8).U16(1, 6, 0).Add(everything);
        LayoutTable table = LayoutTable.Create(SharedLookups(400, body), isGpos: false)!;
        Assert.NotNull(table.GetLookup(0)!.FirstGlyphs);
        for (int i = 1; i < 399; i++)
        {
            table.GetLookup(i);
        }

        Assert.Null(table.GetLookup(399)!.FirstGlyphs);
    }

    [Fact]
    public void FeatureVariationConditionsAreReadWithinALimit()
    {
        const int Records = 201;
        const int Conditions = 1000;
        byte[] lookups = SharedLookups(1, new Bytes().U16(1, 0, 0));

        // Version 1.1: the header grows by the 32-bit offset to the variations, so the three list offsets move with it.
        var table = new Bytes().U16(1, 1, lookups[5] + 4, lookups[7] + 4, ((lookups[8] << 8) | lookups[9]) + 4).U32((uint)(lookups.Length + 4)).Add(lookups[10..]);
        var variations = new Bytes().U16(1, 0).U32(Records);
        int sets = 8 + (8 * Records);
        int longSet = 2 + (4 * Conditions) + 16;
        for (int r = 0; r < Records - 1; r++)
        {
            variations.U32((uint)sets).U32((uint)(sets + longSet + 2));
        }

        // The last record has no conditions, so it applies when the walk gets that far.
        variations.U32((uint)(sets + longSet)).U32((uint)(sets + longSet + 2));
        variations.U16(Conditions);
        for (int i = 0; i < Conditions; i++)
        {
            // All but the last condition holds at coordinate 1; the last asks for 0.
            variations.U32((uint)(2 + (4 * Conditions) + (i < Conditions - 1 ? 0 : 8)));
        }

        variations.U16(1, 0, 0x4000, 0x4000).U16(1, 0, 0, 0).U16(0).U16(1, 0, 0);
        byte[] data = table.Add(variations);
        Assert.False(LayoutTable.Create(data, isGpos: false, [1f])!.HasFeatureSubstitutions);
    }

    [Fact]
    public void AVariationSelectorTheLigatureDoesNotListDoesNotBlockIt()
    {
        // A (glyph 1) and B (glyph 2) make glyph 3; the font has no glyph for U+FE0F, as for the keycap sequence 3 FE0F 20E3.
        byte[] ligature = new Blob().U16(1).Ref(Blob.Cov(1)).U16(1).Ref(new Blob().U16(1).Ref(new Blob().U16(3, 2, 2))).Build();
        byte[] gsub = LayoutFont.Table(false, [new FeatureSpec("ccmp", 0)], [new LookupSpec(4, 0, ligature)]);
        FontFace face = FontFace.Load(LayoutFont.Font(Advances, null, gsub));
        foreach (string text in new[] { "AB", "A\uFE0FB", "A\uFE0F\uFE0FB" })
        {
            IReadOnlyList<ShapedCluster> clusters = TextShaping.ShapeRun(text, face);
            ShapedGlyph glyph = Assert.Single(clusters.SelectMany(c => c.Glyphs.ToArray()));
            Assert.Equal(3, glyph.GlyphId);
            Assert.Equal(text.Length, clusters.Sum(c => c.Length));
        }
    }

    [Theory]
    [InlineData(32, 8, true)] // many axes, few regions: ordinary work, every lookup applies
    [InlineData(1, 64, false)] // sixteen regions are a unit, so these deltas use the run's other-work budget up
    public void VariationDeltasAreWorkByTheirRegions(int axes, int regions, bool allApply)
    {
        const int Lookups = 500;

        var fvar = new Bytes().U16(1, 0, 16, 2, axes, 20, 0, 4 + (4 * axes));
        for (int a = 0; a < axes; a++)
        {
            fvar.Add(LayoutFont.Tag($"ax{a / 10}{a % 10}")).U32(100u << 16).U32(400u << 16).U32(900u << 16).U16(0, 256);
        }

        // Every region peaks at the first axis' maximum; only the first one has a delta, of 1.
        var list = new Bytes().U16(axes, regions);
        for (int r = 0; r < regions; r++)
        {
            for (int a = 0; a < axes; a++)
            {
                list.U16(0, a == 0 ? 0x4000 : 0, a == 0 ? 0x4000 : 0);
            }
        }

        var data = new Bytes().U16(1, 0, regions);
        for (int r = 0; r < regions; r++)
        {
            data.U16(r);
        }

        var deltas = new byte[regions + (regions % 2)];
        deltas[0] = 1;
        data.Add(deltas);
        var store = new Bytes().U16(1).U32(12).U16(1).U32((uint)(12 + list.Length)).Add(list).Add(data);
        byte[] gdef = new Bytes().U16(1, 3, 0, 0, 0, 0, 0).U32(18).Add(store);

        // Single positioning: an x advance of 0 with four variation indices, all pointing at the same delta.
        byte[] position = new Bytes().U16(1, 16, 0x00F4, 0, 22, 22, 22, 22).Add(LayoutFont.Coverage(1)).U16(0, 0, 0x8000);
        byte[] gpos = LayoutFont.Table(true, [new FeatureSpec("kern", [.. Enumerable.Range(0, Lookups)])], [.. Enumerable.Repeat(new LookupSpec(1, 0, position), Lookups)]);
        FontFace face = FontFace.Load(LayoutFont.Font(Advances, gdef, null, gpos, null, fvar)).WithVariations(new FontVariation("ax00", 900));

        IReadOnlyList<ShapedCluster> clusters = TextShaping.ShapeRun(new string('A', 100), face);
        int advance = clusters[^1].Glyphs[0].XAdvance;
        if (allApply)
        {
            Assert.Equal(Advances[1] + Lookups, advance);
        }
        else
        {
            Assert.InRange(advance, Advances[1] + 1, Advances[1] + Lookups - 1);
        }
    }

    // A GSUB whose one feature lists `count` lookups that all point at the same lookup table.
    private static byte[] SharedLookups(int count, Bytes lookup, LookupSpec? then = null)
    {
        int shared = count;
        count += then is null ? 0 : 1;
        var scripts = new Bytes().U16(1).Add(LayoutFont.Tag("DFLT")).U16(8).U16(4, 0).U16(0, 0xFFFF, 1, 0);
        var features = new Bytes().U16(1).Add(LayoutFont.Tag("ccmp")).U16(8).U16(0, count);
        for (int i = 0; i < count; i++)
        {
            features.U16(i);
        }

        var list = new Bytes().U16(count);
        for (int i = 0; i < count; i++)
        {
            list.U16(i < shared ? 2 + (2 * count) : 2 + (2 * count) + lookup.Length);
        }

        int featureAt = 10 + scripts.Length;
        return new Bytes().U16(1, 0, 10, featureAt, featureAt + features.Length).Add(scripts).Add(features).Add(list).Add(lookup).Add(then is null ? [] : new Bytes().U16(then.Type, then.Flags, 1, 8).Add(then.Subtables[0]));
    }
}
