using System.Buffers.Binary;

namespace OneFont.Tests;

/// <summary>
/// Fonts with a morx table, built here. The expected glyphs and positions are what CoreText gives for the same bytes, except: CoreText
/// ignores a noncontextual lookup of format 10, drops glyph numbers past the last glyph only from drawing, and keeps kerning when
/// "kern=0" asks for none. Clusters are ours: they never run backwards, so glyphs that a table moves past each other share one.
/// </summary>
public class AatTests
{
    private static readonly Dictionary<string, string> Expected = new()
    {
        ["noncontextual-lookup0"] = "40@0,0/0 2@900,0/1 3@1420,0/2 41@1950,0/3 w=2860",
        ["noncontextual-lookup2"] = "40@0,0/0 2@900,0/1 3@1420,0/2 41@1950,0/3 w=2860",
        ["noncontextual-lookup4"] = "40@0,0/0 2@900,0/1 3@1420,0/2 41@1950,0/3 w=2860",
        ["noncontextual-lookup6"] = "40@0,0/0 2@900,0/1 3@1420,0/2 41@1950,0/3 w=2860",
        ["noncontextual-lookup8"] = "40@0,0/0 2@900,0/1 3@1420,0/2 41@1950,0/3 w=2860",
        ["noncontextual-lookup10"] = "40@0,0/0 2@900,0/1 3@1420,0/2 41@1950,0/3 w=2860",
        ["glyph-past-last"] = "40@0,0/0 3@900,0/2 w=1430",
        ["ligature-past-last"] = "41@0,0/0 w=910",
        ["glyph-left-past-last"] = "3@0,0/0 3@530,0/2 w=1060",
        ["noncontextual-delete"] = "1@0,0/0 3@510,0/2 w=1040",
        ["ligature-two"] = "30@0,0/0 4@800,0/2 w=1340",
        ["ligature-three"] = "31@0,0/0 4@810,0/3 w=1350",
        ["ligature-mark-between"] = "31@0,0/0 4@810,0/1 4@1350,0/3 1@1890,0/5 w=2400",
        ["ligature-store-first"] = "32@0,0/0 31@820,0/1 4@1630,0/3 w=2170",
        ["ligature-rtl-layout"] = "30@0,0/0 w=800",
        ["ligature-rtl-layout-unmatched"] = "2@0,0/1 1@520,0/0 w=1030",
        ["ligature-rtl-logical"] = "30@0,0/0 w=800",
        ["ligature-rtl-descending"] = "30@0,0/0 w=800",
        ["ligature-ltr-descending"] = "30@0,0/0 w=800",
        ["ligature-ltr-logical-descending"] = "30@0,0/0 w=800",
        ["contextual"] = "40@0,0/0 41@900,0/1 3@1810,0/2 40@2340,0/3 41@3240,0/4 w=4150",
        ["contextual-end"] = "3@0,0/0 42@530,0/1 w=1450",
        ["rearrange1"] = "5@0,0/0 2@550,0/1 3@1070,0/1 4@1600,0/1 1@2140,0/1 6@2650,0/5 w=3210",
        ["rearrange2"] = "5@0,0/0 4@550,0/1 1@1090,0/1 2@1600,0/1 3@2120,0/1 6@2650,0/5 w=3210",
        ["rearrange3"] = "5@0,0/0 4@550,0/1 2@1090,0/1 3@1610,0/1 1@2140,0/1 6@2650,0/5 w=3210",
        ["rearrange4"] = "5@0,0/0 3@550,0/1 4@1080,0/1 1@1620,0/1 2@2130,0/1 6@2650,0/5 w=3210",
        ["rearrange5"] = "5@0,0/0 3@550,0/1 4@1080,0/1 2@1620,0/1 1@2140,0/1 6@2650,0/5 w=3210",
        ["rearrange6"] = "5@0,0/0 3@550,0/1 4@1080,0/1 1@1620,0/1 2@2130,0/1 6@2650,0/5 w=3210",
        ["rearrange7"] = "5@0,0/0 4@550,0/1 3@1090,0/1 1@1620,0/1 2@2130,0/1 6@2650,0/5 w=3210",
        ["rearrange8"] = "5@0,0/0 3@550,0/1 4@1080,0/1 2@1620,0/1 1@2140,0/1 6@2650,0/5 w=3210",
        ["rearrange9"] = "5@0,0/0 4@550,0/1 3@1090,0/1 2@1620,0/1 1@2140,0/1 6@2650,0/5 w=3210",
        ["rearrange10"] = "5@0,0/0 4@550,0/1 3@1090,0/1 1@1620,0/1 2@2130,0/1 6@2650,0/5 w=3210",
        ["rearrange11"] = "5@0,0/0 4@550,0/1 3@1090,0/1 2@1620,0/1 1@2140,0/1 6@2650,0/5 w=3210",
        ["rearrange12"] = "5@0,0/0 3@550,0/1 4@1080,0/1 1@1620,0/1 2@2130,0/1 6@2650,0/5 w=3210",
        ["rearrange13"] = "5@0,0/0 3@550,0/1 4@1080,0/1 2@1620,0/1 1@2140,0/1 6@2650,0/5 w=3210",
        ["rearrange14"] = "5@0,0/0 4@550,0/1 3@1090,0/1 1@1620,0/1 2@2130,0/1 6@2650,0/5 w=3210",
        ["rearrange15"] = "5@0,0/0 4@550,0/1 3@1090,0/1 2@1620,0/1 1@2140,0/1 6@2650,0/5 w=3210",
        ["rearrange-descending"] = "5@0,0/0 2@550,0/1 3@1070,0/1 1@1600,0/1 4@2110,0/1 6@2650,0/5 w=3210",
        ["insert-current-after"] = "3@0,0/0 1@530,0/1 50@1040,0/1 3@2040,0/2 w=2570",
        ["insert-current-before"] = "3@0,0/0 50@530,0/1 1@1530,0/1 3@2040,0/2 w=2570",
        ["insert-current-two-after"] = "3@0,0/0 1@530,0/1 50@1040,0/1 52@2040,0/1 3@3060,0/2 w=3590",
        ["insert-marked-before"] = "3@0,0/0 53@530,0/1 1@1560,0/1 3@2070,0/2 2@2600,0/3 3@3120,0/4 w=3650",
        ["insert-marked-after"] = "3@0,0/0 1@530,0/1 53@1040,0/1 3@2070,0/2 2@2600,0/3 3@3120,0/4 w=3650",
        ["insert-both"] = "3@0,0/0 53@530,0/1 1@1560,0/1 50@2070,0/1 3@3070,0/2 2@3600,0/3 52@4120,0/3 3@5140,0/4 w=5670",
        ["insert-end"] = "2@0,0/0 3@520,0/1 w=1050",
        ["insert-descending"] = "3@0,0/0 1@530,0/1 50@1040,0/1 3@2040,0/2 w=2570",
        ["insert-rtl"] = "3@0,0/2 1@530,0/1 50@1040,0/1 3@2040,0/0 w=2570",
        ["insert-rtl-logical"] = "3@0,0/2 1@530,0/1 50@1040,0/1 3@2040,0/0 w=2570",
        ["insert-two-rtl-logical"] = "3@0,0/2 1@530,0/1 50@1040,0/1 52@2040,0/1 3@3060,0/0 w=3590",
        ["insert-two-descending"] = "3@0,0/0 1@530,0/1 50@1040,0/1 52@2040,0/1 3@3060,0/2 w=3590",
        ["insert-marked-descending"] = "3@0,0/0 2@530,0/1 3@1050,0/2 53@1580,0/3 1@2610,0/3 3@3120,0/4 w=3650",
        ["rearrange-rtl"] = "5@0,0/5 2@550,0/1 3@1070,0/1 4@1600,0/1 1@2140,0/1 6@2650,0/0 w=3210",
        ["rearrange-rtl-logical"] = "6@0,0/5 3@560,0/1 2@1090,0/1 1@1610,0/1 4@2120,0/1 5@2660,0/0 w=3210",
        ["rearrange9-descending"] = "5@0,0/0 1@550,0/1 3@1060,0/1 2@1590,0/1 4@2110,0/1 6@2650,0/5 w=3210",
        ["stay-after"] = "3@0,0/0 1@530,0/1 51@1040,0/1 52@2050,0/1 3@3070,0/2 w=3600",
        ["stay-after-end"] = "3@0,0/0 1@530,0/1 51@1040,0/1 52@2050,0/1 w=3070",
        ["stay-after-long"] = "1@0,0/0 51@510,0/0 52@1520,0/0 3@2540,0/1 3@3070,0/2 3@3600,0/3 3@4130,0/4 3@4660,0/5 3@5190,0/6 3@5720,0/7 3@6250,0/8 w=6780",
        ["contextual-end-current"] = "1@0,0/0 3@510,0/1 w=1040",
        ["features-default"] = "1@0,0/0 41@510,0/1 3@1420,0/2 w=1950",
        ["features-on"] = "40@0,0/0 41@900,0/1 42@1810,0/2 w=2730",
        ["features-off"] = "1@0,0/0 2@510,0/1 3@1030,0/2 w=1560",
        ["features-on-off"] = "1@0,0/0 41@510,0/1 3@1420,0/2 w=1950",
        ["vertical-only-off"] = "1@0,0/0 2@510,0/1 w=1030",
        ["gpos-under-morx"] = "1@0,0/0 2@310,0/1 1@830,0/2 2@1140,0/3 w=1660",
        ["morx-over-gsub"] = "1@0,0/0 2@510,0/1 w=1030",
        ["kerx1-odd"] = "1@-50,0/0 2@429,0/1 3@949,0/2 4@1479,0/3 w=2019",
        ["kerx1-short"] = "1@0,0/0 2@480,0/1 3@1000,0/2 4@1530,0/3 w=2070",
        ["marks-shadda"] = "18@0,0/0 20@0,0/0 17@0,0/0 w=670",
        ["marks-hamza"] = "18@0,0/0 15@0,0/0 w=650",
        ["marks-hamza-after-shadda"] = "20@0,0/0 15@0,0/0 w=650",
        ["marks-hamza-missing"] = "20@0,0/0 19@0,0/0 15@0,0/0 w=650",
        ["marks-modifiers"] = "19@0,0/0 21@0,0/0 22@0,0/0 17@0,0/0 w=670",
        ["marks-no-letter"] = "20@0,0/0 18@0,0/0 1@0,0/0 w=510",
        ["marks-two-letters"] = "19@0,0/3 20@0,0/3 17@0,0/3 18@670,0/0 20@670,0/0 17@670,0/0 w=1340",
        ["marks-hebrew-order"] = "2@0,0/0 5@0,0/0 11@0,0/0 w=610",
        ["marks-hebrew-shin"] = "25@0,0/0 w=750",
        ["marks-hebrew-bet"] = "4@0,0/0 26@0,0/0 w=760",
        ["marks-hebrew-positioned-vowel"] = "3@0,0/0 12@0,0/0 w=620",
        ["marks-hebrew-positioned-dagesh"] = "4@0,0/0 5@0,0/0 10@0,0/0 w=600",
        ["marks-hebrew-vowel"] = "23@0,0/0 w=730",
        ["marks-hebrew-kern"] = "26@0,0/0 w=760",
        ["marks-positioned-hamza"] = "20@0,0/0 15@0,0/0 w=650",
        ["marks-positioned-shadda"] = "18@0,0/0 20@0,0/0 17@0,0/0 w=670",
        ["marks-hebrew-bare"] = "4@0,0/0 7@0,0/0 14@0,0/0 w=640",
        ["marks-hebrew-meteg"] = "3@0,0/0 6@0,0/0 4@0,0/0 13@0,0/0 w=630",
        ["marks-hebrew-accents-alone"] = "9@0,0/0 8@0,0/0 11@0,0/0 w=610",
        ["marks-hebrew-accents"] = "8@0,0/0 9@0,0/0 2@0,0/0 11@0,0/0 w=610",
        ["deleted-kerx0"] = "1@0,0/0 2@410,0/2 3@980,0/4 w=1510",
        ["deleted-kern0"] = "1@0,0/0 2@410,0/2 3@980,0/4 w=1510",
        ["deleted-kern1"] = "1@-100,0/0 w=410",
        ["deleted-kern1-after"] = "1@0,0/0 w=510",
        ["deleted-kern1-rtl"] = "1@-100,0/0 w=410",
        ["deleted-kerx1"] = "1@-98,0/0 w=412",
        ["deleted-kern1-pushed"] = "1@0,0/0 2@510,0/2 w=1030",
        ["deleted-kerx4"] = "1@0,0/0 2@80,690/2 3@1030,0/3 w=1560",
        ["kerx0"] = "1@0,0/0 2@410,0/1 3@980,0/2 1@1510,0/3 w=2020",
        ["kerx0-rtl"] = "1@0,0/2 2@410,0/1 3@980,0/0 w=1510",
        ["kerx0-off"] = "1@0,0/0 2@510,0/1 3@1030,0/2 1@1560,0/3 w=2070",
        ["kerx0-cross"] = "1@0,0/0 2@510,100/1 3@1030,100/2 1@1560,100/3 w=2070",
        ["kerx2"] = "1@0,0/0 2@410,0/1 3@980,0/2 1@1510,0/3 w=2020",
        ["kerx6"] = "1@0,0/0 2@410,0/1 3@980,0/2 1@1510,0/3 w=2020",
        ["kerx1"] = "1@-49,0/0 2@431,0/1 3@951,0/2 4@1481,0/3 w=2021",
        ["kerx1-end"] = "1@-50,0/0 2@430,0/1 3@950,0/2 4@1480,0/3 w=2020",
        ["kerx1-rtl"] = "1@-49,0/3 2@431,0/2 3@951,0/1 4@1481,0/0 w=2021",
        ["kerx1-cross"] = "1@0,201/0 2@510,301/1 3@1030,301/2 4@1560,301/3 w=2100",
        ["kerx4-anchors"] = "1@0,0/0 2@80,690/1 3@1030,0/2 w=1560",
        ["kerx4-coordinates"] = "1@0,0/0 2@80,690/1 3@1030,0/2 w=1560",
        ["kern0"] = "1@0,0/0 2@410,0/1 3@980,0/2 1@1510,0/3 w=2020",
        ["kern1"] = "1@-50,0/0 2@430,0/1 3@950,0/2 4@1480,0/3 w=2020",
        ["kern1-cross"] = "1@0,200/0 2@510,300/1 3@1030,300/2 4@1560,300/3 w=2100",
        ["kern1-rtl"] = "1@-50,0/3 2@430,0/2 3@950,0/1 4@1480,0/0 w=2020",
        ["kern1-cross-rtl"] = "1@0,200/3 2@510,300/2 3@1030,300/1 4@1560,300/0 w=2100",
        ["kern0-rtl"] = "1@0,0/3 2@410,0/2 3@980,0/1 1@1510,0/0 w=2020",
        ["kern1-cross-reset"] = "1@0,0/0 2@510,100/1 3@1030,100/2 4@1560,100/3 1@2100,100/4 2@2610,200/5 3@3130,200/6 4@3660,200/7 w=4200",
        ["kern1-cross-end"] = "1@0,200/0 2@510,300/1 3@1030,300/2 4@1560,300/3 4@2100,300/4 w=2640",
        ["start-morx"] = "40@0,0/0 w=900",
        ["start-kern"] = "1@-100,0/0 w=410",
        ["start-kern-rtl"] = "1@-100,0/0 w=410",
        ["kern2"] = "1@0,0/0 2@410,0/1 3@980,0/2 1@1510,0/3 w=2020",
        ["kern3"] = "1@0,0/0 2@410,0/1 3@980,0/2 1@1510,0/3 w=2020",
        ["kerx-over-gpos"] = "1@0,0/0 2@510,0/1 1@960,0/2 2@1470,0/3 w=1990",
    };

    public static TheoryData<string> Names => [.. Expected.Keys];

    private static AatCase Case(string name) => AatCases.All.Single(c => c.Name == name);

    [Theory]
    [MemberData(nameof(Names))]
    public void ShapesAsMacOSDoes(string name) => Assert.Equal(Expected[name], Case(name).Shape());

    [Fact]
    public void EveryCaseIsExpectedOrBounded() => Assert.Equal(["stay-before"], AatCases.All.Select(c => c.Name).Where(n => !Expected.ContainsKey(n)));

    private static int Count(byte[] font, string text)
    {
        var run = new ShapedRun();
        TextShaping.ShapeRun(text, FontFace.Load(font), run);
        return run.GlyphCount;
    }

    [Fact]
    public void InsertionThatNeverAdvancesStopsAtTheRunsGrowthLimit()
    {
        var run = new ShapedRun();
        TextShaping.ShapeRun("CAC", FontFace.Load(Case("stay-before").Font()), run);
        Assert.InRange(run.GlyphCount, 100, (8 * 3) + 256);
    }

    [Fact]
    public void MachineThatNeverAdvancesStopsWhenTheBudgetIsUsedUp()
    {
        // Glyph 'A' keeps the machine where it is; a later subtable still has to find the budget spent.
        byte[] stuck = AatFont.Subtable(0, AatFont.Rearrangement([(1, 4)], [[0, 0, 0, 0, 1], [0, 0, 0, 0, 1]], (0, 0), (0, 0x4000)));
        byte[] after = AatFont.Subtable(4, AatFont.Noncontextual(6, (2, 40)));
        Assert.StartsWith("1@0,0/0 2@", new AatCase("stuck", () => AatFont.Build(("morx", AatFont.Simple(stuck, after))), "AB").Shape(), StringComparison.Ordinal);
    }

    [Fact]
    public void ThousandsOfSubtablesOverALongRunAreBounded()
    {
        byte[] one = AatFont.Subtable(4, AatFont.Noncontextual(6, (1, 2)));
        byte[] last = AatFont.Subtable(4, AatFont.Noncontextual(6, (2, 3)));
        byte[] font = AatFont.Build(("morx", AatFont.Simple([.. Enumerable.Repeat(one, 5000), last])));

        // 4096 subtables are read; the rest do not run.
        Assert.StartsWith("2@", new AatCase("many", () => font, "A").Shape(), StringComparison.Ordinal);
        Assert.Equal(100_000, Count(font, new string('A', 100_000)));
    }

    [Fact]
    public void LongTextThroughManySubtablesIsShapedWhole()
    {
        // As many subtables as the largest of Apple's fonts has and more, over more text than the smallest budget covers.
        byte[] idle = AatFont.Subtable(4, AatFont.Noncontextual(6, (3, 4)));
        byte[] last = AatFont.Subtable(4, AatFont.Noncontextual(6, (1, 2)));
        byte[] font = AatFont.Build(("morx", AatFont.Simple([.. Enumerable.Repeat(idle, 200), last])));

        var run = new ShapedRun();
        TextShaping.ShapeRun(new string('A', 600_000), FontFace.Load(font), run);
        Assert.Equal(2, run.Glyphs[^1].GlyphId);
    }

    [Fact]
    public void TurningARunRoundIsPaidFor()
    {
        // State tables that stop at once, in alternating directions, before a substitution of 'A'.
        byte[] stops = AatFont.Subtable(0, new byte[16]);
        byte[] turned = AatFont.Subtable(0, new byte[16], coverage: 0x40000000);
        byte[] last = AatFont.Subtable(4, AatFont.Noncontextual(6, (1, 2)));
        byte[] font = AatFont.Build(("morx", AatFont.Simple([.. Enumerable.Range(0, 4000).Select(i => (i & 1) == 0 ? turned : stops), last])));

        Assert.StartsWith("2@", new AatCase("short", () => font, "A").Shape(), StringComparison.Ordinal);
        Assert.StartsWith("1@", new AatCase("long", () => font, new string('A', 100_000)).Shape(), StringComparison.Ordinal);
    }

    [Fact]
    public void GlyphsMovedByInsertionsArePaidFor()
    {
        // A machine that stays at the last glyph and inserts at both ends of the run.
        int[][] states = [[0, 0, 0, 0, 1, 0, 0], [0, 0, 0, 0, 1, 0, 0], [2, 2, 2, 2, 2, 3, 2], [0, 0, 0, 0, 0, 4, 0]];
        byte[] insertion = AatFont.Insertion(
            [(1, 4), (2, 5), (3, 6)],
            states,
            [(0, 0, 0, 0), (2, 0x8000, 0, 0), (2, 0, 0, 0), (3, 0x4000, 0, 0), (3, 0x4000 | 0x0800 | 0x0400 | (1 << 5) | 1, 0, 0)],
            2);
        byte[] font = AatFont.Build(("morx", AatFont.Simple(AatFont.Subtable(5, insertion))));

        Assert.InRange(Count(font, "A" + new string('C', 99_998) + "B"), 100_001, 105_000);
    }

    [Fact]
    public void FourByteLookupValuePastTheGlyphNumbersIsIgnored()
    {
        byte[] lookup = AatFont.Join(AatFont.Words(10, 4, 1, 1), AatFont.Longs(0xFFFFFFFF));
        byte[] font = AatFont.Build(("morx", AatFont.Simple(AatFont.Subtable(4, lookup))));

        Assert.Equal("1@0,0/0 2@510,0/1 w=1030", new AatCase("four-byte", () => font, "AB").Shape());
    }

    [Fact]
    public void KerningSubtablesOfTheOtherDirectionArePaidFor()
    {
        byte[] vertical = AatFont.KernSubtable(0, AatFont.KernPairs((1, 1, 5)), 0x8000);
        byte[] horizontal = AatFont.KernSubtable(0, AatFont.KernPairs((1, 1, -100)));
        byte[] font = AatFont.Build(
            ("morx", AatFont.Simple(AatFont.Subtable(4, AatFont.Noncontextual(6, (2, 3))))),
            ("kern", AatFont.Kern([.. Enumerable.Repeat(vertical, 4000), horizontal])));

        // Every "AA" is a run of its own between the Greek letters; the later ones find the call's budget used up.
        var run = new ShapedRun();
        TextShaping.ShapeRun(string.Concat(Enumerable.Repeat("AA\u03B1", 20_000)), FontFace.Load(font), run);
        Assert.Equal(410, run.Glyphs[0].XAdvance);
        Assert.Equal(510, run.Glyphs[^3].XAdvance);
    }

    [Fact]
    public void DamagedTablesNeverThrow()
    {
        foreach (AatCase c in AatCases.All)
        {
            byte[] font = c.Font();
            foreach (string tag in (string[])["morx", "kerx", "kern", "ankr"])
            {
                (int at, int length) = Table(font, tag);
                for (int i = at; i < at + length; i++)
                {
                    byte keep = font[i];
                    foreach (byte value in (byte[])[0, 1, 0x7F, 0xFF])
                    {
                        font[i] = value;
                        Count(font, c.Text);
                    }

                    font[i] = keep;
                }
            }
        }
    }

    [Fact]
    public void ShapingAWarmedUpMorxRunAllocatesNothing()
    {
        var faces = AatCases.All.Where(c => c.Name is "ligature-mark-between" or "contextual" or "rearrange1" or "insert-both" or "features-on" or "ligature-rtl-layout"
            or "kerx1" or "kern1-cross" or "kerx4-anchors" or "marks-hamza" or "marks-hebrew-shin" or "deleted-kern0")
            .Select(c => (Face: FontFace.Load(c.Font()), c.Text, c.Rtl)).ToArray();
        var run = new ShapedRun();
        var options = new ShapingOptions();
        options.Features.Add(FontFeature.On("smcp"));
        long allocated = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            foreach ((FontFace face, string text, bool rtl) in faces)
            {
                TextShaping.ShapeRun(text, face, run, rtl, options);
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
    }

    private static (int Offset, int Length) Table(byte[] font, string tag)
    {
        int tables = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        for (int i = 0; i < tables; i++)
        {
            ReadOnlySpan<byte> record = font.AsSpan(12 + (16 * i), 16);
            if (System.Text.Encoding.ASCII.GetString(record[..4]) == tag)
            {
                return (BinaryPrimitives.ReadInt32BigEndian(record[8..]), BinaryPrimitives.ReadInt32BigEndian(record[12..]));
            }
        }

        return default;
    }
}
