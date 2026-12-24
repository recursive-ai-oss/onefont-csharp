using System.Buffers.Binary;
using System.Text;
using OneFont.Building;
using OneFont.Fonts;

namespace OneFont.Tests;

/// <summary>Small fonts that ask for the same work, or the same bytes, very many times.</summary>
public class HostileCostTests
{
    private const long GlyphWorkLimit = 1L << 26;

    [Fact]
    public void GlyphsSharingVariationDataStopAtTheFaceBudget()
    {
        FontFace face = FontFace.Load(SharedVariations(points: 60000, tuples: 60, shared: 80)).WithVariations(new FontVariation("wght", 900));

        // Each of the 60 tuples moves the advance by 1; 3.6 million points a glyph, so about 19 glyphs fit the budget.
        Assert.Equal(560, face.GetAdvance(1));
        for (int g = 3; g < face.GlyphCount; g += 2)
        {
            face.GetAdvance(g);
        }

        Assert.Equal(500, face.GetAdvance(face.GlyphCount - 1));
        Assert.Equal(560, face.GetAdvance(1));
        Assert.InRange(face.Data.ShapingWork, GlyphWorkLimit, GlyphWorkLimit + 8_000_000);
    }

    [Fact]
    public void AnOutlineWithTooMuchVariationDataIsInvalid()
    {
        FontFace face = FontFace.Load(SharedVariations(points: 60000, tuples: 80, shared: 1)).WithVariations(new FontVariation("wght", 900));

        Assert.Throws<FontFormatException>(() => face.GetOutline(1));
        Assert.Equal(500, face.GetAdvance(1));
    }

    [Fact]
    public void CachedOutlinesAreLimitedBySize()
    {
        FontFace face = FontFace.Load(SharedVariations(points: 60000, tuples: 1, shared: 50));
        for (int g = 1; g < face.GlyphCount; g += 2)
        {
            Assert.False(face.GetOutline(g).IsEmpty);
            Assert.InRange(face.Data.CachedSegments, 0, 1 << 21);
        }
    }

    [Fact]
    public void ADamagedGlyphIsRunOnceForAVerticalRun()
    {
        FontFace face = FontFace.Load(RunawayVertical());

        TextShaping.ShapeRun(new string('A', 200), face, false, new ShapingOptions { Vertical = true });

        Assert.InRange(face.Data.ShapingWork, 1, 500_000);
        Assert.Throws<FontFormatException>(() => face.GetOutline(1));
    }

    [Fact]
    public void ARollCostsWhatItMoves()
    {
        var code = new MemoryStream();
        for (int i = 0; i < 90; i++)
        {
            code.Write(MiniFont.Num(1));
        }

        // 10,000 rolls of 90 values: 40,000 operators as written, 900,000 values moved.
        for (int i = 0; i < 10_000; i++)
        {
            code.Write(MiniFont.Num(90));
            code.Write(MiniFont.Num(1));
            code.Write([12, 30]);
        }

        code.WriteByte(14);
        FontFace face = FontFace.Load(MiniFont.Cff(code.ToArray()));

        Assert.Throws<FontFormatException>(() => face.GetOutline(1));
    }

    [Fact]
    public void FontDictionariesSharingBytesAreRefused()
    {
        var reals = new MemoryStream();
        while (reals.Length < 100_000)
        {
            reals.Write([30, 0x12, 0x34, 0x56, 0x78, 0x9F, 139, 7]);
        }

        Assert.Throws<FontFormatException>(() => FontFace.Load(CidFont(reals.ToArray())));
    }

    [Fact]
    public void ManyInstancesShareOneLongName()
    {
        byte[] font = ManyNamedInstances(instances: 4096, records: 4000, length: 60000);
        FontFace.Load(MiniFont.Cff([14]));

        long before = GC.GetAllocatedBytesForCurrentThread();
        FontFace face = FontFace.Load(font);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(4096, face.NamedInstances.Count);
        Assert.InRange(allocated, 0, 8_000_000);
    }

    [Fact]
    public void DifferentNamesOverTheSameBytesStopAtTheDecodingLimit()
    {
        const int records = 200;
        byte[] table = new byte[6 + (12 * records) + 60000];
        U16(records, records).CopyTo(table, 2);
        U16(6 + (12 * records)).CopyTo(table, 4);
        for (int i = 0; i < records; i++)
        {
            // Name id 256 + i, its own offset into the shared bytes.
            U16(3, 1, 0x409, 256 + i, 50000, 2 * i).CopyTo(table, 6 + (12 * i));
        }

        U16(records).CopyTo(table, 2);
        U16(6 + (12 * records)).CopyTo(table, 4);
        var names = new NameReader(table);
        int decoded = Enumerable.Range(256, records).Count(id => names.Get(id) is not null);

        Assert.Equal((int)(((8L * table.Length) + 65536) / 50000), decoded);
        Assert.NotNull(names.Get(256));
    }

    [Fact]
    public void TheRowLimitIsForOneCallNotForTheStore()
    {
        const int regions = 65, items = 3;
        var t = new MemoryStream();
        t.Write(U16(1));
        t.Write(U32(12));
        t.Write(U16(1));
        t.Write(U32(12 + 4 + (6 * regions)));
        t.Write(U16(1, regions));
        for (int i = 0; i < regions; i++)
        {
            t.Write(U16(0, 0x4000, 0x4000));
        }

        t.Write(U16(items, 0, regions));
        for (int i = 0; i < regions; i++)
        {
            t.Write(U16(i));
        }

        t.Write(Enumerable.Repeat((byte)1, items * regions).ToArray());
        byte[] data = [0, 0, .. t.ToArray()];
        ItemVariationStore store = ItemVariationStore.Create(data, 2)!;

        // Two calls, each with room for only one more row: a row nobody has summed yet is still summed in the second.
        var rows = new GlyphBudget();
        for (int call = 0; call < 2; call++)
        {
            rows.Reset();
            rows.Charge(GlyphBudget.Default - 1);
            Assert.Equal(regions, store.Delta(0, call, [1f], rows: rows));
        }

        Assert.Equal(0, store.Delta(0, 2, [1f], rows: rows)); // this call has none left
        rows.Reset();
        Assert.Equal(regions, store.Delta(0, 2, [1f], rows: rows));
    }

    [Fact]
    public void ARowOverManyRegionsIsSummedOnce()
    {
        const int regions = 60000;
        var t = new MemoryStream();
        t.Write(U16(1));
        t.Write(U32(12));                       // region list
        t.Write(U16(1));
        t.Write(U32(12 + 4 + (6 * regions)));   // the one ItemVariationData
        t.Write(U16(1, regions));
        for (int i = 0; i < regions; i++)
        {
            t.Write(U16(0, 0x4000, 0x4000));
        }

        t.Write(U16(1, 0, regions));
        for (int i = 0; i < regions; i++)
        {
            t.Write(U16(i));
        }

        t.Write(Enumerable.Repeat((byte)1, regions).ToArray());
        byte[] data = [0, 0, .. t.ToArray()];
        ItemVariationStore store = ItemVariationStore.Create(data, 2)!;

        var rows = new GlyphBudget();
        for (int i = 0; i < 1000; i++)
        {
            Assert.Equal(regions, store.Delta(0, 0, [1f], rows: rows));
        }

        Assert.Equal(regions, rows.Used);
    }

    [Fact]
    public void WebFontTablesThatOverlapAreRefused()
    {
        const int tables = 20, size = 10_000;
        var f = new MemoryStream();
        f.Write(U32(0x00010000));
        f.Write(U16(tables, 0, 0, 0));
        for (int i = 0; i < tables; i++)
        {
            f.Write(U32(0x41000000 + i, 0, 12 + (16 * tables), size));
        }

        f.Write(new byte[size * 8]);
        byte[] font = f.ToArray();
        Array.Resize(ref font, 12 + (16 * tables) + size);

        Assert.Throws<FontFormatException>(() => WebFont.ToWoff2(font));
        Assert.Throws<FontFormatException>(() => WebFont.ToWoff(font));
    }

    [Fact]
    public void SubsettingGlyphsThatShareOneGlyfEntryIsRefused()
    {
        FontFace face = FontFace.Load(SharedVariations(points: 60000, tuples: 1, shared: 200));
        var subset = new FontSubsetter(face);
        for (int g = 1; g < face.GlyphCount; g += 2)
        {
            subset.AddGlyph(g);
        }

        Assert.Throws<FontFormatException>(() => subset.Build());
    }

    [Fact]
    public void FdSelectRangesThatGoBackDoNotRefillGlyphs()
    {
        // Ranges {0: 1}, {10: 0}, {0: 2}, sentinel 10: the third goes back over glyphs already given.
        byte[] select = [3, 0, 3, 0, 0, 1, 0, 10, 0, 0, 0, 2, 0, 10];
        var result = new int[10];

        CffSubset.ReadFdSelect(select, 0, 10, 3, result);

        Assert.All(result, fd => Assert.Equal(1, fd));
    }

    private static byte[] U16(params int[] values)
    {
        byte[] b = new byte[2 * values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(2 * i), (ushort)values[i]);
        }

        return b;
    }

    private static byte[] U32(params long[] values)
    {
        byte[] b = new byte[4 * values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(4 * i), (uint)values[i]);
        }

        return b;
    }

    private static byte[] Sfnt(uint version, params (string Tag, byte[] Data)[] tables)
    {
        var sorted = tables.OrderBy(t => t.Tag, StringComparer.Ordinal).ToArray();
        var f = new MemoryStream();
        f.Write(U32(version));
        f.Write(U16(sorted.Length, 0, 0, 0));
        int offset = 12 + (16 * sorted.Length);
        foreach ((string tag, byte[] data) in sorted)
        {
            f.Write(Encoding.ASCII.GetBytes(tag));
            f.Write(U32(0, offset, data.Length));
            offset += (data.Length + 3) & ~3;
        }

        foreach ((_, byte[] data) in sorted)
        {
            f.Write(data);
            f.Write(new byte[((data.Length + 3) & ~3) - data.Length]);
        }

        return f.ToArray();
    }

    // head, hhea, maxp, hmtx (every advance 500) and a cmap that maps 'A' to glyph 1, plus the given tables.
    private static byte[] Font(uint version, int glyphs, params (string, byte[])[] more)
    {
        byte[] head = new byte[54];
        head[18] = 3;
        head[19] = 0xE8; // 1000 units per em
        head[51] = 1;    // long loca
        byte[] hhea = new byte[36];
        hhea[35] = 1;
        byte[] cmap = [0, 0, 0, 1, 0, 3, 0, 1, 0, 0, 0, 12, 0, 6, 0, 12, 0, 0, 0, 0x41, 0, 1, 0, 1];
        byte[] hmtx = [1, 0xF4, 0, 0, .. new byte[2 * (glyphs - 1)]];
        return Sfnt(version, [("head", head), ("hhea", hhea), ("maxp", [.. U32(0x5000), .. U16(glyphs)]), ("hmtx", hmtx), ("cmap", cmap), .. more]);
    }

    // Every odd glyph has the same glyf entry (one contour of `points` points) and the same gvar data: `tuples` tuples over all the
    // points, each moving the right phantom point by one unit at the heaviest weight.
    private static byte[] SharedVariations(int points, int tuples, int shared)
    {
        int glyphs = 2 * shared;
        var glyf = new MemoryStream();
        glyf.Write(U16(1, 0, 0, 0, 0, points - 1, 0));
        for (int left = points; left > 0; left -= 256)
        {
            glyf.Write([0x39, (byte)(Math.Min(left, 256) - 1)]);
        }

        var deltas = new MemoryStream();
        deltas.WriteByte(0); // every point
        Zeros(deltas, points + 1);
        deltas.Write([0x02, 1, 0, 0]); // the other three phantom points
        Zeros(deltas, points + 4);
        var data = new MemoryStream();
        data.Write(U16(tuples, 4 + (6 * tuples)));
        for (int i = 0; i < tuples; i++)
        {
            data.Write(U16((int)deltas.Length, 0xA000, 0x4000));
        }

        for (int i = 0; i < tuples; i++)
        {
            data.Write(deltas.ToArray());
        }

        if (data.Length % 2 != 0)
        {
            data.WriteByte(0);
        }

        long[] loca = new long[glyphs + 1], offsets = new long[glyphs + 1];
        for (int i = 2; i <= glyphs; i += 2)
        {
            loca[i] = glyf.Length;
            offsets[i] = data.Length;
        }

        byte[] fvar = [.. U16(1, 0, 16, 2, 1, 20, 0, 8), .. "wght"u8, .. U32(100 << 16, 400 << 16, 900 << 16), .. U16(0, 256)];
        byte[] gvar = [.. U16(1, 0, 1, 0), .. U32(0), .. U16(glyphs, 1), .. U32(20 + (4 * (glyphs + 1))), .. U32(offsets), .. data.ToArray()];
        return Font(0x00010000, glyphs, ("glyf", glyf.ToArray()), ("loca", U32(loca)), ("fvar", fvar), ("gvar", gvar));

        static void Zeros(Stream s, int count)
        {
            for (; count > 0; count -= 64)
            {
                s.WriteByte((byte)(0x80 | (Math.Min(count, 64) - 1)));
            }
        }
    }

    private static byte[] Int(int value, byte op) => [29, .. U32(value), op];

    // Glyph 1 calls subroutines that call each other ten times over, so it runs to the operator limit; vmtx without VORG, so a
    // vertical run needs its outline.
    private static byte[] RunawayVertical()
    {
        var subrs = new byte[7][];
        for (int i = 0; i < 6; i++)
        {
            var s = new MemoryStream();
            for (int k = 0; k < 10; k++)
            {
                s.Write([(byte)(139 + i + 1 - 107), 29]);
            }

            s.WriteByte(11);
            subrs[i] = s.ToArray();
        }

        subrs[6] = [11];
        byte[] header = [1, 0, 4, 1], names = MiniFont.Index(["T"u8.ToArray()]), strings = MiniFont.Index([]), gsubrs = MiniFont.Index(subrs);
        byte[] charStrings = MiniFont.Index([[14], [139 - 107, 29, 14]]);
        int csOffset = header.Length + names.Length + MiniFont.Index([new byte[17]]).Length + strings.Length + gsubrs.Length;
        byte[] top = [.. Int(csOffset, 17), 29, .. U32(0), .. Int(csOffset + charStrings.Length, 18)];
        byte[] cff = [.. header, .. names, .. MiniFont.Index([top]), .. strings, .. gsubrs, .. charStrings];
        byte[] vhea = new byte[36];
        vhea[35] = 1;
        return Font(0x4F54544F, 2, ("CFF ", cff), ("vhea", vhea), ("vmtx", U16(1000, 0, 0)));
    }

    // A CID-keyed font whose 256 font dictionaries each name a slightly different slice of one long private dictionary.
    private static byte[] CidFont(byte[] privateDict)
    {
        byte[] header = [1, 0, 4, 1], names = MiniFont.Index(["T"u8.ToArray()]), strings = MiniFont.Index([]), gsubrs = MiniFont.Index([]);
        byte[] charStrings = MiniFont.Index([[14], [14]]);
        int csOffset = header.Length + names.Length + MiniFont.Index([new byte[20]]).Length + strings.Length + gsubrs.Length;
        int fdOffset = csOffset + charStrings.Length;
        int selectOffset = fdOffset + MiniFont.Index(Enumerable.Range(0, 256).Select(_ => new byte[11]).ToArray()).Length;
        int privateOffset = selectOffset + 3;
        byte[][] dicts = Enumerable.Range(0, 256)
            .Select(i => (byte[])[29, .. U32(privateDict.Length - (8 * i)), .. Int(privateOffset + (8 * i), 18)])
            .ToArray();
        byte[] top = [.. Int(csOffset, 17), 29, .. U32(fdOffset), 12, 36, 29, .. U32(selectOffset), 12, 37];
        byte[] cff = [.. header, .. names, .. MiniFont.Index([top]), .. strings, .. gsubrs, .. charStrings, .. MiniFont.Index(dicts), 0, 0, 0, .. privateDict];
        return Font(0x4F54544F, 2, ("CFF ", cff));
    }

    // A variable font whose instances are all named by the last of many name records, which points at one long string.
    private static byte[] ManyNamedInstances(int instances, int records, int length)
    {
        var name = new MemoryStream();
        name.Write(U16(0, records, 6 + (12 * records)));
        for (int i = 0; i < records; i++)
        {
            name.Write(U16(3, 1, 0x409, i == records - 1 ? 300 : 1000 + i, length, 0));
        }

        name.Write(new byte[length]);
        var list = new MemoryStream();
        for (int i = 0; i < instances; i++)
        {
            list.Write([.. U16(300, 0), .. U32(400 << 16), .. U16(300)]);
        }

        byte[] fvar = [.. U16(1, 0, 16, 2, 1, 20, instances, 10), .. "wght"u8, .. U32(100 << 16, 400 << 16, 900 << 16), .. U16(0, 256), .. list.ToArray()];
        return Font(0x00010000, 2, ("glyf", new byte[2]), ("loca", U32(0, 0, 0)), ("fvar", fvar), ("name", name.ToArray()));
    }
}
