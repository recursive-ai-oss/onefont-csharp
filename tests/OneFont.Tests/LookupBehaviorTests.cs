using System.Diagnostics;
using System.Text;
using OneFont.Shaping;

namespace OneFont.Tests;

/// <summary>
/// Lookup behaviour that the specification fixes and a lookup font can show: the lookup flags with and without GDEF, the
/// RightToLeft cursive flag, mark advances, and the sequence index of nested lookup records. The fonts are small synthetic ones
/// (`testdata/synthetic`); results are written as glyph id, cluster start, offset and advance: <c>gid=cluster@dx,dy+advance</c>.
/// </summary>
public class LookupBehaviorTests
{
    private static string Synthetic(string file) => Path.Combine(AppContext.BaseDirectory, "testdata", "synthetic", file);

    private static FontFace Load(string file) => FontFace.Load(File.ReadAllBytes(Synthetic(file)));

    internal static string Describe(IReadOnlyList<ShapedCluster> clusters)
    {
        var sb = new StringBuilder("[");
        foreach (ShapedCluster c in clusters)
        {
            foreach (ShapedGlyph g in c.Glyphs)
            {
                if (sb.Length > 1)
                {
                    sb.Append('|');
                }

                sb.Append(g.GlyphId).Append('=').Append(c.Start);
                if (g.XOffset != 0 || g.YOffset != 0)
                {
                    sb.Append('@').Append(g.XOffset).Append(',').Append(g.YOffset);
                }

                sb.Append('+').Append(g.XAdvance);
            }
        }

        return sb.Append(']').ToString();
    }

    private static string Shape(string font, string text, bool rtl, params string[] features)
    {
        var options = new ShapingOptions();
        foreach (string f in features)
        {
            options.Features.Add(f[0] == '-' ? FontFeature.Off(f[1..]) : FontFeature.On(f));
        }

        return Describe(TextShaping.ShapeRun(text, Load(font), rtl, options));
    }

    // gsub-context: lookup 11 grows the run (a becomes aa) and then applies a second record at index 1.
    [Fact]
    public void NestedRecordIndexCountsThroughTheGrownRun()
    {
        // Record 1 maps b to b.1 at sequence index 1. After record 0 the run is a a b, so index 1 is the second a and nothing changes.
        Assert.Equal("[1=0+500|1=0+500|2=1+510]", Shape("lookup-gsub-context.ttf", "ab", false, "ss04"));
    }

    [Fact]
    public void NestedRecordIndexBeforeGrowthStillHitsTheMatchedGlyph()
    {
        // The records run the other way round: b becomes b.1 first, then a becomes a a.
        Assert.Equal("[1=0+500|1=0+500|7=1+611]", Shape("lookup-gsub-context.ttf", "ab", false, "ss05"));
    }

    [Fact]
    public void NestedLigatureStillClosesTheMatch()
    {
        Assert.Equal("[11=0+900|11=2+900]", Shape("lookup-gsub-context.ttf", "abab", false, "ss14"));
    }

    // gsub-flags-nogdef: with no GDEF table no mark belongs to a class, so a mark attachment type skips every mark.
    [Theory]
    [InlineData("ss03", "a\u0300b", "[9=0+900|5=0+0]")]
    [InlineData("ss03", "a\u0300\u0301b", "[9=0+900|5=0+0|6=0+0]")]
    [InlineData("ss03", "a\u0301\u0300b", "[9=0+900|6=0+0|5=0+0]")]
    [InlineData("ss03", "a\u0302b", "[9=0+900|7=0+0]")]
    [InlineData("ss05", "a\u0300b", "[9=0+900|5=0+0]")]
    [InlineData("ss05", "a\u0302b", "[9=0+900|7=0+0]")]
    [InlineData("ss09", "\u0301", "[6=0+0]")]
    [InlineData("ss09", "\u0300\u0301\u0302", "[5=0+0|6=0+0|7=0+0]")]
    public void MarkAttachmentTypeSkipsEveryMarkWithoutGdef(string feature, string text, string expected) =>
        Assert.Equal(expected, Shape("lookup-gsub-flags-nogdef.ttf", text, false, feature));

    [Fact]
    public void MarkFilteringSetAloneNamesNothingWithoutGdef()
    {
        // ss04 is a mark filtering set lookup. A font with no GDEF has no sets, so no mark is skipped and the mark blocks the ligature.
        string shaped = Shape("lookup-gsub-flags-nogdef.ttf", "a\u0300b", false, "ss04");
        Assert.StartsWith("[1=0+500|5=0+0|2=2+", shaped, StringComparison.Ordinal);
    }

    // gpos-attach: a GDEF mark takes no advance of its own (glyph 11 has 300 in hmtx).
    [Theory]
    [InlineData("a\u0302", "[1=0+500|11=0@-260,620+0]", "-liga")]
    [InlineData("a\u0302\u0302", "[1=0+500|11=0@-260,620+0|11=0@-260,620+0]", "-liga")]
    [InlineData("a\u0300\u0300", "[1=0+500|9=0@-250,600+0|9=0@-250,800+0]", "-liga")]
    [InlineData("a\u0300\u0302", "[1=0+500|9=0@-250,600+0|11=0@-260,820+0]", "-liga")]
    [InlineData("a\u0300\u0302\u0302", "[1=0+500|9=0@-250,600+0|11=0@-260,820+0|11=0@-260,620+0]", "-liga")]
    [InlineData("a\u0302\u0300", "[1=0+500|11=0@-260,620+0|9=0@-250,600+0]", "-liga")]
    public void MarkGlyphsKeepNoAdvance(string text, string expected, string feature) =>
        Assert.Equal(expected, Shape("lookup-gpos-attach.ttf", text, false, feature));

    [Fact]
    public void MarkAdvanceIsZeroEvenWhenMarkPositioningIsOff()
    {
        // Zeroing follows the GDEF class, not the mark feature: the marks are not placed here but still take no room.
        Assert.Equal("[1=0+500|11=0@-260,620+0|12=0+0]", Shape("lookup-gpos-attach.ttf", "a\u0302\u0303", false, "-mark", "-liga", "ss04"));
    }

    // Cursive attachment, GPOS LookupType 3, RightToLeft flag (ss02 runs the same chain as curs with the flag set).
    [Fact]
    public void CursiveWithoutTheFlagKeepsTheFirstGlyphOnTheBaseline() =>
        Assert.Equal("[4=0+500|5=1@0,20+520|6=2@0,50+550]", Shape("lookup-gpos-attach.ttf", "def", false));

    [Fact]
    public void CursiveWithTheRightToLeftFlagKeepsTheLastGlyphOnTheBaseline() =>
        Assert.Equal("[4=0@0,-50+500|5=1@0,-30+520|6=2+550]", Shape("lookup-gpos-attach.ttf", "def", false, "-curs", "ss02"));

    [Fact]
    public void CursiveFlagChangesTheVerticalPlacementInARightToLeftRun()
    {
        // The chain d e f set right to left (Hebrew letters mapped to the same glyphs): the vertical offsets are measured from the
        // last glyph with the flag and from the first without. Clusters come in logical order, d e f.
        static int[] Ys(IReadOnlyList<ShapedCluster> clusters) => [.. clusters.SelectMany(c => c.Glyphs.ToArray()).Select(g => g.YOffset)];

        FontFace face = Load("lookup-gpos-attach.ttf");
        var flagged = new ShapingOptions();
        flagged.Features.Add(FontFeature.Off("curs"));
        flagged.Features.Add(FontFeature.On("ss02"));
        Assert.Equal([-50, -30, 0], Ys(TextShaping.ShapeRun("\u05D3\u05D4\u05D5", face, true, flagged)));
        Assert.Equal([0, 20, 50], Ys(TextShaping.ShapeRun("\u05D3\u05D4\u05D5", face, true)));
    }
}
