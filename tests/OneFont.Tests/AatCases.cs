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

    private static byte[] Kerned(params byte[][] subtables) => Build(("morx", Identity()), ("kerx", Kerx(subtables)));

    private static byte[] OldKern(params byte[][] subtables) => Build(("morx", Identity()), ("kern", AatFont.Kern(subtables)));

    // kerx format 1: pushes 'A' and 'B', and at 'C' gives them the values listed.
    private static byte[] Stacked(uint coverage, params int[] values) => Kerned(AatFont.KerxSubtable(
        1,
        State(
            [(1, 4), (2, 5), (3, 6)],
            [[0, 0, 0, 0, 1, 1, 2], [0, 0, 0, 0, 1, 1, 2]],
            [Words(0, 0, 0xFFFF), Words(0, 0x8000, 0xFFFF), Words(0, 0, 0)],
            4, data => Longs(data), Words(values)),
        coverage));

    // kern format 1 (Apple): 16-bit offsets, byte classes, states named by their offset.
    private static byte[] StackedOld(int coverage, params int[] values)
    {
        const int Header = 10;
        byte[] classes = [.. Words(1, 3), 4, 4, 5, 0];
        int states = Header + classes.Length;
        int entries = states + 16;
        int table = entries + 12;
        byte[] rows = [0, 0, 0, 0, 1, 2, 0, 0, 0, 0, 0, 0, 1, 2, 0, 0];
        return OldKern(KernSubtable(1, Join(Words(8, Header, states, entries, table), classes, rows, Words(states, 0, states, 0x8000, states, table), Words(values)), coverage));
    }

    private static byte[] StartKern()
    {
        const int Header = 10;
        byte[] classes = [.. Words(1, 1), 4, 0];
        int states = Header + classes.Length;
        int entries = states + (3 * 6);
        int values = entries + (5 * 4);
        byte[] rows = [0, 0, 1, 0, 2, 0, 0, 0, 1, 0, 3, 0, 0, 0, 1, 0, 4, 0];
        return OldKern(KernSubtable(1, Join(Words(6, Header, states, entries, values), classes, rows, Words(states, 0, states + 12, 0, states, 0x8000 | values, states, 0x8000 | (values + 2), states, 0x8000 | (values + 4)), Words(-99, -199, -299))));
    }

    // kerx format 4: marks an 'A' and attaches a following 'B' to it with the action given.
    private static byte[] Attached(uint type, int action, byte[] actions) => Build(
        ("morx", Identity()),
        ("kerx", Kerx(AatFont.KerxSubtable(4, State(
            [(1, 4), (2, 5)],
            [[0, 0, 0, 0, 1, 2], [0, 0, 0, 0, 1, 2]],
            [Words(0, 0, 0xFFFF), Words(0, 0x8000, 0xFFFF), Words(0, 0, action)],
            4, data => Longs(((long)type << 30) | (uint)data), actions)))),
        ("ankr", Ankr((1, [(0, 0), (100, 700)]), (2, [(0, 0), (20, 10)]))));

    private static byte[] Positioning() => LayoutFont.Table(true, [new("kern", 0)], [new LookupSpec(2, 0, new Bytes().U16(1, 12, 4, 0, 1, 18).Add(LayoutFont.Coverage(1)).U16(1, 2, -200 & 0xFFFF))]);

    private static byte[] Substitution() => LayoutFont.Table(false, [new("liga", 0)], [new LookupSpec(1, 0, new Bytes().U16(2, 8, 1, 45).Add(LayoutFont.Coverage(1)))]);

    // A morx table that deletes 'D', before a kern or kerx table.
    private static byte[] DeletingD() => AatFont.Simple(AatFont.Subtable(4, AatFont.Noncontextual(6, (4, 0xFFFF))));

    private static byte[] Deleted(string tag, byte[] table) => Build(("morx", DeletingD()), (tag, table));

    // A state machine that pushes and moves an 'A' only after it has seen a deleted glyph.
    private static byte[] AfterDeletedOld()
    {
        byte[] classes = [.. Words(1, 1), 4, 0];
        byte[] rows = [0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 2, 0];
        return Deleted("kern", AatFont.Kern(KernSubtable(1, Join(Words(6, 10, 16, 28, 40), classes, rows, Words(16, 0, 22, 0, 16, 0x8000 | 40), Words(-99)))));
    }

    // Pushes a deleted glyph itself and gives it a value.
    private static byte[] OnDeleted()
    {
        byte[] classes = [.. Words(1, 1), 4, 0];
        byte[] rows = [0, 0, 1, 0, 0, 0];
        return Deleted("kern", AatFont.Kern(KernSubtable(1, Join(Words(6, 10, 16, 22, 30), classes, rows, Words(16, 0, 16, 0x8000 | 30), Words(-99)))));
    }

    private static byte[] AfterDeleted() => Deleted("kerx", Kerx(AatFont.KerxSubtable(1, State(
        [(1, 4)],
        [[0, 0, 1, 0, 0], [0, 0, 0, 0, 2]],
        [Words(0, 0, 0xFFFF), Words(1, 0, 0xFFFF), Words(0, 0x8000, 0)],
        4, data => Longs(data), Words(-98, 0xFFFF)))));

    // Arabic and Hebrew letters and marks, and the composed letters; a font built without one of those does not compose it.
    private static readonly int[] Characters =
    [
        0x20, 0x05B0, 0x05B4, 0x05B7, 0x05BC, 0x05BD, 0x05C1, 0x05C4, 0x05C5, 0x05D1, 0x05D7, 0x05D9, 0x05DC, 0x05E9, 0x0623, 0x0627, 0x0628,
        0x064E, 0x0650, 0x0651, 0x0654, 0x06E3, 0xFB1D, 0xFB2A, 0xFB2C, 0xFB31, 0xFB49,
    ];

    private static byte[] Marked() => BuildFor(Characters, ("morx", Identity()));

    // With a kerx table (an empty one here) only some points are composed.
    private static byte[] Positioned() => BuildFor(Characters, ("morx", Identity()), ("kerx", Kerx(AatFont.KerxSubtable(0, Pairs()))));

    // Apple's kern table positions no marks, so this font still composes.
    private static byte[] Kerning() => BuildFor(Characters, ("morx", Identity()), ("kern", AatFont.Kern(KernSubtable(0, KernPairs()))));

    private static byte[] Bare() => BuildFor([.. Characters.Where(c => c is not (0x0623 or >= 0xFB1D))], ("morx", Identity()));

    // Three rows and columns of kerning values; row and column 0 are for glyphs that do not kern.
    private static readonly int[] Grid = [0, 0, 0, 0, -100 & 0xFFFF, 0, 0, 0, 50];

    private static readonly byte[] Pairs01 = Pairs((1, 2, -100), (2, 3, 50));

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
        new("kerx1-odd", () => Stacked(0, -31, -50, 0xFFFF), "ABCD"),
        new("kerx1-short", () => Stacked(0, -30, 0xFFFF), "ABCD"),
        new("features-default", () => Selected(), "ABC"),
        new("features-on", () => Selected(), "ABC", Features: "smcp=1 ss01=1"),
        new("features-off", () => Selected(), "ABC", Features: "liga=0"),
        new("features-on-off", () => Selected(), "ABC", Features: "smcp=0 ss01=0 liga=1"),
        new("vertical-only-off", () => Font(Subtable(4, Noncontextual(6, (1, 40)), coverage: Vertical)), "AB"),
        new("marks-shadda", Marked, "\u0628\u064E\u0651", Rtl: true),
        new("marks-hamza", Marked, "\u0627\u064E\u0654", Rtl: true),
        new("marks-hamza-after-shadda", Marked, "\u0627\u0651\u0654", Rtl: true),
        new("marks-hamza-missing", Bare, "\u0627\u0651\u0654", Rtl: true),
        new("marks-modifiers", Marked, "\u0628\u0650\u0654\u06E3", Rtl: true),
        new("marks-no-letter", Marked, "\u0020\u064E\u0651", Rtl: true),
        new("marks-two-letters", Marked, "\u0628\u064E\u0651\u0628\u0650\u0651", Rtl: true),
        new("marks-hebrew-order", Marked, "\u05D7\u05B0\u05BC", Rtl: true),
        new("marks-hebrew-shin", Marked, "\u05E9\u05BC\u05C1", Rtl: true),
        new("marks-hebrew-bet", Marked, "\u05D1\u05B7\u05BC", Rtl: true),
        new("marks-hebrew-positioned-vowel", Positioned, "\u05D9\u05B4", Rtl: true),
        new("marks-hebrew-positioned-dagesh", Positioned, "\u05D1\u05B7\u05BC", Rtl: true),
        new("marks-hebrew-vowel", Marked, "\u05D9\u05B4", Rtl: true),
        new("marks-hebrew-kern", Kerning, "\u05D1\u05BC", Rtl: true),
        new("marks-positioned-hamza", Positioned, "\u0627\u0651\u0654", Rtl: true),
        new("marks-positioned-shadda", Positioned, "\u0628\u064E\u0651", Rtl: true),
        new("marks-hebrew-bare", Bare, "\u05E9\u05B7\u05C1", Rtl: true),
        new("marks-hebrew-meteg", Marked, "\u05DC\u05B7\u05B4\u05BD", Rtl: true),
        new("marks-hebrew-accents-alone", Marked, "\u05D7\u05C4\u05C5", Rtl: true),
        new("marks-hebrew-accents", Marked, "\u05D7\u05C4\u05C5\u05B0", Rtl: true),
        new("deleted-kerx0", () => Deleted("kerx", Kerx(AatFont.KerxSubtable(0, Pairs01))), "ADBDC"),
        new("deleted-kern0", () => Deleted("kern", AatFont.Kern(KernSubtable(0, KernPairs((1, 2, -100), (2, 3, 50))))), "ADBDC"),
        new("deleted-kern1", AfterDeletedOld, "DA"),
        new("deleted-kern1-after", AfterDeletedOld, "AD"),
        new("deleted-kern1-rtl", AfterDeletedOld, "AD", Rtl: true),
        new("deleted-kerx1", AfterDeleted, "DA"),
        new("deleted-kern1-pushed", OnDeleted, "ADB"),
        new("deleted-kerx4", () => Build(("morx", DeletingD()), ("kerx", Kerx(AatFont.KerxSubtable(4, State(
            [(1, 4), (2, 5)],
            [[0, 0, 0, 0, 1, 2], [0, 0, 0, 0, 1, 2]],
            [Words(0, 0, 0xFFFF), Words(0, 0x8000, 0xFFFF), Words(0, 0, 0)],
            4, data => Longs((1L << 30) | (uint)data), Words(1, 1))))), ("ankr", Ankr((1, [(0, 0), (100, 700)]), (2, [(0, 0), (20, 10)])))), "ADBC"),
        new("kerx0", () => Kerned(AatFont.KerxSubtable(0, Pairs01)), "ABCA"),
        new("kerx0-rtl", () => Kerned(AatFont.KerxSubtable(0, Pairs01)), "CBA", Rtl: true),
        new("kerx0-off", () => Kerned(AatFont.KerxSubtable(0, Pairs01)), "ABCA", Features: "kern=0"),
        new("kerx0-cross", () => Kerned(AatFont.KerxSubtable(0, Pairs((1, 2, 100)), 0x40000000)), "ABCA"),
        new("kerx2", () => Kerned(AatFont.KerxSubtable(2, Join(
            Longs(6, 28, 44, 64),
            Pad16(Lookup(8, (1, 6), (2, 12))),
            Pad20(Lookup(8, (2, 2), (3, 4))),
            Words(Grid)))), "ABCA"),
        new("kerx6", () => Kerned(AatFont.KerxSubtable(6, Join(
            Longs(0), Words(3, 3), Longs(32, 48, 64),
            Pad16(Lookup(8, (1, 3), (2, 6))),
            Pad16(Lookup(8, (2, 1), (3, 2))),
            Words(Grid)))), "ABCA"),
        new("kerx1", () => Stacked(0, -30 & 0xFFFE, (-50 & 0xFFFF) | 1), "ABCD"),
        new("kerx1-end", () => Stacked(0, -30 & 0xFFFE, -50 & 0xFFFE, 0xFFFF), "ABCD"),
        new("kerx1-rtl", () => Stacked(0, -30 & 0xFFFE, (-50 & 0xFFFF) | 1), "DCBA", Rtl: true),
        new("kerx1-cross", () => Stacked(0x40000000, 100, 201), "ABCD"),
        new("kerx4-anchors", () => Attached(1, 1, Words(0, 0, 1, 1)), "ABC"),
        new("kerx4-coordinates", () => Attached(2, 1, Words(0, 0, 0, 0, 100, 700, 20, 10)), "ABC"),
        new("kern0", () => OldKern(KernSubtable(0, KernPairs((1, 2, -100), (2, 3, 50)))), "ABCA"),
        new("kern1", () => StackedOld(0, -30 & 0xFFFE, (-50 & 0xFFFF) | 1), "ABCD"),
        new("kern1-cross", () => StackedOld(0x4000, 100, 201), "ABCD"),
        new("kern1-rtl", () => StackedOld(0, -30 & 0xFFFE, (-50 & 0xFFFF) | 1), "DCBA", Rtl: true),
        new("kern1-cross-rtl", () => StackedOld(0x4000, 100, 201), "DCBA", Rtl: true),
        new("kern0-rtl", () => OldKern(KernSubtable(0, KernPairs((1, 2, -100), (2, 3, 50)))), "ACBA", Rtl: true),
        new("kern1-cross-reset", () => StackedOld(0x4000, 101), "ABCDABCD"),
        new("kern1-cross-end", () => StackedOld(0x4000, 100, 201), "ABCDD"),
        new("start-morx", () => Font(Subtable(1, AatFont.Contextual([(1, 4)], [[0, 0, 1, 0, 2], [0, 0, 1, 0, 3], [0, 0, 1, 0, 4]], [(0, 0, -1, -1), (2, 0, -1, -1), (0, 0, -1, 0), (0, 0, -1, 1), (0, 0, -1, 2)], Lookup(6, (1, 40)), Lookup(6, (1, 41)), Lookup(6, (1, 42))))), "A"),
        new("start-kern", () => StartKern(), "A"),
        new("start-kern-rtl", () => StartKern(), "A", Rtl: true),
        new("kern2", () => OldKern(KernSubtable(2, Join(
            Words(6, 16, 24, 32),
            Words(1, 2, 38, 44),
            Words(2, 2, 2, 4),
            Words(Grid)))), "ABCA"),
        new("kern3", () => OldKern(KernSubtable(3, Join(
            Words(Glyphs), [3, 3, 3, 0], Words(0, -100 & 0xFFFF, 50),
            [.. Enumerable.Range(0, Glyphs).Select(g => (byte)(g is 1 or 2 ? g : 0))],
            [.. Enumerable.Range(0, Glyphs).Select(g => (byte)(g is 2 or 3 ? g - 1 : 0))],
            [0, 0, 0, 0, 1, 0, 0, 0, 2]))), "ABCA"),
        new("gpos-under-morx", () => Build(("morx", Identity()), ("GPOS", Positioning())), "ABAB"),
        new("kerx-over-gpos", () => Build(("morx", Identity()), ("kerx", Kerx(AatFont.KerxSubtable(0, Pairs((2, 1, -70))))), ("GPOS", Positioning())), "ABAB"),
        new("morx-over-gsub", () => Build(("morx", Identity()), ("GSUB", Substitution())), "AB"),
    ];

    private static byte[] Pad16(byte[] b) => Join(b, new byte[16 - b.Length]);

    private static byte[] Pad20(byte[] b) => Join(b, new byte[20 - b.Length]);
}
