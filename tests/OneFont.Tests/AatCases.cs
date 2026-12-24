using static OneFont.Tests.AatFont;

namespace OneFont.Tests;

/// <summary>One text shaped with one built AAT font. <see cref="Features"/> are "tag=value" settings separated by spaces.</summary>
internal sealed record AatCase(string Name, Func<byte[]> Font, string Text, bool Rtl = false, string Features = "")
{
    /// <summary>The glyphs from left to right as "glyph@x,y/cluster", then the width.</summary>
    public string Shape()
    {
        FontFace face = FontFace.Load(Font());
        var options = new ShapingOptions();
        foreach (string f in Features.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            options.Features.Add(new FontFeature(f[..4], int.Parse(f[5..], System.Globalization.CultureInfo.InvariantCulture)));
        }

        return Format(face, Text, Rtl, options);
    }

    /// <summary>Shapes like <see cref="Shape()"/> with a face already loaded.</summary>
    public static string Format(FontFace face, string text, bool rtl, ShapingOptions options)
    {
        var run = new ShapedRun();
        TextShaping.ShapeRun(text, face, run, rtl, options);
        var s = new System.Text.StringBuilder();
        int x = 0;
        ReadOnlySpan<ShapedClusterRange> clusters = run.Clusters;
        for (int c = 0; c < clusters.Length; c++)
        {
            ShapedClusterRange cluster = clusters[rtl ? clusters.Length - 1 - c : c];
            for (int g = 0; g < cluster.GlyphCount; g++)
            {
                ShapedGlyph glyph = run.Glyphs[cluster.GlyphStart + (rtl ? cluster.GlyphCount - 1 - g : g)];
                s.Append(System.Globalization.CultureInfo.InvariantCulture, $"{glyph.GlyphId}@{x + glyph.XOffset},{glyph.YOffset}/{cluster.Start} ");
                x += glyph.XAdvance;
            }
        }

        return s.Append(System.Globalization.CultureInfo.InvariantCulture, $"w={x}").ToString();
    }
}

/// <summary>
/// The fonts and texts of the AAT tests. 'A' is glyph 1, 'B' 2 and so on; glyph g advances 500 + 10 g units; classes 0 to 3 are
/// end of text, out of bounds, deleted glyph and end of line.
/// </summary>
internal static class AatCases
{
    private const int Push = 0x8000;
    private const int Act = 0x2000;
    private const int Stay = 0x4000;
    private const uint Vertical = 0x80000000;
    private const uint Descending = 0x40000000;
    private const uint Logical = 0x10000000;

    private static byte[] Font(params byte[][] subtables) => Build(("morx", Simple(subtables)));

    private static readonly (int, int)[] Abcd = [(1, 4), (2, 5), (3, 6), (4, 7)];

    // 'A' 'B' makes glyph 30 and 'A' 'B' 'C' glyph 31, with any 'D' between ignored.
    private static byte[] Ligatures(uint coverage = 0, bool storeFirst = false) => Font(Subtable(2, Ligature(
        Abcd,
        [
            [0, 0, 0, 0, 1, 0, 0, 0],
            [0, 0, 0, 0, 1, 0, 0, 0],
            [0, 0, 5, 0, 1, 2, 0, 5],
            [4, 4, 6, 0, 4, 4, 3, 6],
        ],
        [(0, 0, 0), (2, Push, 0), (3, Push, 0), (0, Push | Act, 2), (0, Act | Stay, 0), (2, 0, 0), (3, 0, 0)],
        storeFirst ? [0, 0x80000000, 0, 0x40000000, 0x8000000A] : [0, 0x80000000, 0, 0, 0x80000000],
        [0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1],
        [30, 31, 32]), coverage: coverage));

    // Marks an 'A'; a 'B' after it, or the end of the text, then substitutes the marked glyph, and the 'B' too.
    private static byte[] Contextual() => Font(Subtable(1, AatFont.Contextual(
        [(1, 4), (2, 5)],
        [[0, 0, 0, 0, 1, 0], [0, 0, 0, 0, 1, 0], [3, 0, 0, 0, 1, 2]],
        [(0, 0, -1, -1), (2, Push, -1, -1), (0, 0, 0, 1), (0, 0, 2, -1)],
        Lookup(6, (1, 40)), Lookup(8, (2, 41)), Lookup(2, (1, 42)))));

    // Marks from 'A' to 'D' and rearranges with the given verb.
    private static byte[] Rearrange(int verb, uint coverage = 0) => Font(Subtable(0, Rearrangement(
        [(1, 4), (4, 5)],
        [[0, 0, 0, 0, 1, 0], [0, 0, 0, 0, 1, 0], [0, 2, 2, 0, 2, 3]],
        (0, 0), (2, 0x8000), (2, 0), (0, 0x2000 | verb)), coverage: coverage));

    // At 'A' inserts glyphs by `flags` there; at 'B' by `second`, with the glyph marked at 'A'. Glyph 50 after an insertion is
    // noticed: it gets glyph 51 inserted before it.
    private static byte[] Insert(int first, int second, uint coverage = 0) => Font(Subtable(5, Insertion(
        [(1, 4), (2, 5), (50, 6)],
        [[0, 0, 0, 0, 1, 2, 3], [0, 0, 0, 0, 1, 2, 3]],
        [(0, 0, -1, -1), (0, first, 0, -1), (0, second, 1, 2), (0, 0x0800 | (1 << 5), 3, -1)],
        50, 52, 53, 51), coverage: coverage));

    // At 'A' inserts glyph 52 and does not advance; at glyph 52 inserts glyph 51 before it.
    private static byte[] Stay1(int flags) => Font(Subtable(5, Insertion(
        [(1, 4), (52, 5)],
        [[0, 0, 0, 0, 1, 2], [0, 0, 0, 0, 3, 2]],
        [(0, 0, -1, -1), (1, Stay | flags, 0, -1), (0, 0x0800 | (1 << 5), 1, -1), (0, 0, -1, -1)],
        52, 51)));

    private static byte[] Selected() => Build(
        ("morx", Morx(Chain(
            4,
            [(37, 1, 2, 0xFFFFFFFF), (37, 0, 0, 0xFFFFFFFD), (1, 2, 4, 0xFFFFFFFF), (1, 3, 0, 0xFFFFFFFB), (35, 2, 8, 0xFFFFFFFF), (35, 3, 0, 0xFFFFFFF7), (0, 1, 0, 0)],
            Subtable(4, Noncontextual(6, (1, 40)), 2),
            Subtable(4, Noncontextual(6, (2, 41)), 4),
            Subtable(4, Noncontextual(6, (3, 42)), 8)))),
        ("feat", Feat((1, false, [2]), (35, false, [2]), (37, true, [0, 1]))));

    private static byte[] Identity() => Simple(Subtable(4, Noncontextual(6, (26, 26))));

    private static byte[] Positioning() => LayoutFont.Table(true, [new("kern", 0)], [new LookupSpec(2, 0, new Bytes().U16(1, 12, 4, 0, 1, 18).Add(LayoutFont.Coverage(1)).U16(1, 2, -200 & 0xFFFF))]);

    private static byte[] Substitution() => LayoutFont.Table(false, [new("liga", 0)], [new LookupSpec(1, 0, new Bytes().U16(2, 8, 1, 45).Add(LayoutFont.Coverage(1)))]);

    public static readonly AatCase[] All =
    [
        .. new[] { 0, 2, 4, 6, 8, 10 }.Select(f => new AatCase($"noncontextual-lookup{f}", () => Font(Subtable(4, Noncontextual(f, (1, 40), (2, 0), (4, 41)))), "ABCD")),
        new("glyph-past-last", () => Font(Subtable(4, Noncontextual(6, (1, 1000), (2, 2000))), Subtable(4, Noncontextual(6, (1000, 40)))), "ABC"),
        new("ligature-past-last", () => Font(Subtable(4, Noncontextual(6, (1, 1000), (2, 2000))), Subtable(4, Noncontextual(2, (2000, 41)))), "AAB"),
        new("glyph-left-past-last", () => Font(Subtable(4, Noncontextual(6, (1, 1000)))), "CAC"),
        new("noncontextual-delete", () => Font(Subtable(4, Noncontextual(6, (2, 0xFFFF)))), "ABC"),
        new("ligature-two", () => Ligatures(), "ABD"),
        new("ligature-three", () => Ligatures(), "ABCD"),
        new("ligature-mark-between", () => Ligatures(), "ADBDCA"),
        new("ligature-store-first", () => Ligatures(storeFirst: true), "ABCD"),
        new("ligature-rtl-layout", () => Ligatures(), "BA", Rtl: true),
        new("ligature-rtl-layout-unmatched", () => Ligatures(), "AB", Rtl: true),
        new("ligature-rtl-logical", () => Ligatures(Logical), "AB", Rtl: true),
        new("ligature-rtl-descending", () => Ligatures(Descending), "AB", Rtl: true),
        new("ligature-ltr-descending", () => Ligatures(Descending), "BA"),
        new("ligature-ltr-logical-descending", () => Ligatures(Descending | Logical), "BA"),
        new("contextual", Contextual, "ABCAB"),
        new("contextual-end", Contextual, "CA"),
        .. new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 }.Select(v => new AatCase($"rearrange{v}", () => Rearrange(v), "EABCDF")),
        new("rearrange-descending", () => Rearrange(1, Descending), "EDBCAF"),
        new("insert-current-after", () => Insert(1 << 5, 0), "CAC"),
        new("insert-current-before", () => Insert(0x0800 | (1 << 5), 0), "CAC"),
        new("insert-current-two-after", () => Insert(2 << 5, 0), "CAC"),
        new("insert-marked-before", () => Insert(0x8000, 0x0400 | 1), "CACBC"),
        new("insert-marked-after", () => Insert(0x8000, 1), "CACBC"),
        new("insert-both", () => Insert(0x8000 | (1 << 5), 0x0400 | 1 | (1 << 5)), "CACBC"),
        new("insert-end", () => Font(Subtable(5, Insertion([(1, 4)], [[1, 0, 0, 0, 0], [1, 0, 0, 0, 0]], [(0, 0, -1, -1), (0, 1 << 5, 0, -1)], 50))), "BC"),
        new("insert-descending", () => Insert(1 << 5, 0, Descending), "CAC"),
        new("insert-rtl", () => Insert(1 << 5, 0), "CAC", Rtl: true),
        new("insert-rtl-logical", () => Insert(1 << 5, 0, Logical), "CAC", Rtl: true),
        new("insert-two-rtl-logical", () => Insert(2 << 5, 0, Logical), "CAC", Rtl: true),
        new("insert-two-descending", () => Insert(2 << 5, 0, Descending), "CAC"),
        new("insert-marked-descending", () => Insert(0x8000, 0x0400 | 1, Descending), "CBCAC"),
        new("rearrange-rtl", () => Rearrange(1), "FDCBAE", Rtl: true),
        new("rearrange-rtl-logical", () => Rearrange(1, Logical), "EABCDF", Rtl: true),
        new("rearrange9-descending", () => Rearrange(9, Descending), "EDBCAF"),
        new("stay-after", () => Stay1(1 << 5), "CAC"),
        new("stay-before", () => Stay1(0x0800 | (1 << 5)), "CAC"),
        new("stay-after-end", () => Stay1(1 << 5), "CA"),
        new("stay-after-long", () => Stay1(1 << 5), "ACCCCCCCC"),
        new("contextual-end-current", () => Font(Subtable(1, AatFont.Contextual([(1, 4)], [[1, 0, 0, 0, 0], [1, 0, 0, 0, 0]], [(0, 0, -1, -1), (0, 0, -1, 0)], Lookup(6, (3, 44))))), "AC"),
        new("features-default", () => Selected(), "ABC"),
        new("features-on", () => Selected(), "ABC", Features: "smcp=1 ss01=1"),
        new("features-off", () => Selected(), "ABC", Features: "liga=0"),
        new("features-on-off", () => Selected(), "ABC", Features: "smcp=0 ss01=0 liga=1"),
        new("vertical-only-off", () => Font(Subtable(4, Noncontextual(6, (1, 40)), coverage: Vertical)), "AB"),
        new("gpos-under-morx", () => Build(("morx", Identity()), ("GPOS", Positioning())), "ABAB"),
        new("morx-over-gsub", () => Build(("morx", Identity()), ("GSUB", Substitution())), "AB"),
    ];
}
