using System.Buffers.Binary;

namespace OneFont.Tests;

/// <summary>Reads and edits the table directory of a font file, for tests that need a table renamed, cut or corrupted.</summary>
internal static class SfntTools
{
    public static (uint Version, List<(string Tag, byte[] Data)> Tables) Read(byte[] font)
    {
        int n = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        var tables = new List<(string, byte[])>();
        for (int i = 0; i < n; i++)
        {
            int e = 12 + (16 * i);
            string tag = System.Text.Encoding.Latin1.GetString(font, e, 4);
            int off = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(e + 8));
            int len = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(e + 12));
            tables.Add((tag, font.AsSpan(off, len).ToArray()));
        }

        return (BinaryPrimitives.ReadUInt32BigEndian(font), tables);
    }

    public static byte[] Write(uint version, IReadOnlyList<(string Tag, byte[] Data)> tables)
    {
        var ms = new MemoryStream();
        Span<byte> w = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(w, version);
        ms.Write(w);
        BinaryPrimitives.WriteUInt16BigEndian(w, (ushort)tables.Count);
        ms.Write(w[..2]);
        ms.Write(new byte[6]);
        int offset = 12 + (16 * tables.Count);
        foreach ((string tag, byte[] data) in tables.OrderBy(t => t.Tag, StringComparer.Ordinal))
        {
            ms.Write(System.Text.Encoding.Latin1.GetBytes(tag));
            ms.Write(new byte[4]);
            BinaryPrimitives.WriteUInt32BigEndian(w, (uint)offset);
            ms.Write(w);
            BinaryPrimitives.WriteUInt32BigEndian(w, (uint)data.Length);
            ms.Write(w);
            offset += (data.Length + 3) & ~3;
        }

        foreach ((_, byte[] data) in tables.OrderBy(t => t.Tag, StringComparer.Ordinal))
        {
            ms.Write(data);
            ms.Write(new byte[((data.Length + 3) & ~3) - data.Length]);
        }

        return ms.ToArray();
    }

    private static int Entry(byte[] font, string tag)
    {
        int n = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        for (int i = 0; i < n; i++)
        {
            int e = 12 + (16 * i);
            if (System.Text.Encoding.Latin1.GetString(font, e, 4) == tag)
            {
                return e;
            }
        }

        throw new InvalidOperationException("No table " + tag);
    }

    /// <summary>The same font with a table's tag changed, so readers no longer see it under its name.</summary>
    public static byte[] Rename(byte[] font, string tag, string newTag)
    {
        byte[] copy = (byte[])font.Clone();
        System.Text.Encoding.Latin1.GetBytes(newTag, copy.AsSpan(Entry(font, tag), 4));
        return copy;
    }

    public static bool Has(byte[] font, string tag)
    {
        try
        {
            Entry(font, tag);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public static int Length(byte[] font, string tag) => (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(Entry(font, tag) + 12));

    /// <summary>The same font with a table's directory length cut to <paramref name="length"/> bytes.</summary>
    public static byte[] Truncate(byte[] font, string tag, int length)
    {
        byte[] copy = (byte[])font.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(Entry(font, tag) + 12), (uint)length);
        return copy;
    }

    /// <summary>The same font with one byte of a table replaced.</summary>
    public static byte[] Poke(byte[] font, string tag, int at, byte value)
    {
        byte[] copy = (byte[])font.Clone();
        int off = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(Entry(font, tag) + 8));
        copy[off + at] = value;
        return copy;
    }
}

/// <summary>A hand-built <c>gvar</c> table with one axis, for the tuple rules the real fonts do not isolate.</summary>
internal static class SyntheticGvar
{
    private static byte[] Bytes(params int[] values) => values.Select(v => (byte)v).ToArray();

    private static byte[] U16(params int[] values) => values.SelectMany(v => new[] { (byte)(v >> 8), (byte)v }).ToArray();

    private static byte[] U32(int v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];

    /// <summary>Glyph 0: a shared tuple with shared point numbers, and an intermediate tuple (0.2 / 0.5 / 0.8) with a private point number. Glyph 1 has no data.</summary>
    public static byte[] Build()
    {
        byte[] tuple0 = [.. U16(4, 0)];
        byte[] tuple1 = [.. U16(6, 0x8000 | 0x4000 | 0x2000), .. U16(0x2000, 3277, 13107)];
        byte[] shared = Bytes(0x02, 0x01, 0x00, 0x02);
        byte[] data0 = Bytes(0x01, 10, 30, 0x81);
        byte[] data1 = Bytes(0x01, 0x00, 0x03, 0x80, 0x00, 80);
        byte[] glyph = [.. U16(2 | 0x8000, 18), .. tuple0, .. tuple1, .. shared, .. data0, .. data1];
        return Table(glyph, sharedTuples: 1);
    }

    /// <summary>Glyph 0: four points, one tuple naming points 0 and 3 only.</summary>
    public static byte[] BuildIup()
    {
        byte[] header = [.. U16(1, 0), .. U16(8, 0x8000 | 0x2000), .. U16(0x4000)];
        byte[] data = [.. Bytes(0x02, 0x01, 0x00, 0x03), .. Bytes(0x01, 10, 30, 0x81)];
        byte[] glyph = [.. U16(1, 10), .. header[4..], .. data];
        return Table(glyph, sharedTuples: 0);
    }

    private static byte[] Table(byte[] glyph, int sharedTuples)
    {
        int sharedAt = 26;
        int arrayAt = sharedAt + (2 * sharedTuples);
        return
        [
            .. U16(1, 0, 1, sharedTuples), .. U32(sharedAt), .. U16(2, 0), .. U32(arrayAt),
            .. U16(0, glyph.Length / 2, glyph.Length / 2),
            .. (sharedTuples > 0 ? U16(0x4000) : []),
            .. glyph,
        ];
    }
}

/// <summary>A font with CFF2 outlines and two ItemVariationData, to check that <c>vsindex</c> picks the data <c>blend</c> reads.</summary>
internal static class SyntheticCff2
{
    public static byte[] Build(int? vsindex)
    {
        byte[] charstring =
        [
            .. (vsindex is { } v ? [.. MiniFont.Num(v), 15] : Array.Empty<byte>()),
            .. MiniFont.Num(100), .. MiniFont.Num(50), .. MiniFont.Num(1), 16, // blend: 100 plus 50 times the region scalar
            .. MiniFont.Num(0), 21,                                          // rmoveto
            .. MiniFont.Num(200), .. MiniFont.Num(0), 5,                     // rlineto
        ];

        // Variation store: one axis, region 0 = 0..1 (peak 1), region 1 = -1..0 (peak -1); data 0 uses region 0, data 1 region 1.
        byte[] store =
        [
            0, 1, 0, 0, 0, 16, 0, 2, 0, 0, 0, 32, 0, 0, 0, 40,
            0, 1, 0, 2, 0, 0, 0x40, 0, 0x40, 0, 0xC0, 0, 0xC0, 0, 0, 0,
            0, 0, 0, 0, 0, 1, 0, 0,
            0, 0, 0, 0, 0, 1, 0, 1,
        ];

        // Header (5), top DICT (19), global subroutines (4), CharStrings INDEX, FDArray INDEX, then the store.
        byte[] charStrings = Index32([[], charstring]);
        byte[] fdArray = Index32([[]]);
        int csAt = 5 + 19 + 4;
        int fdAt = csAt + charStrings.Length;
        int vsAt = fdAt + fdArray.Length;
        byte[] top = [29, .. I32(csAt), 17, 29, .. I32(fdAt), 12, 36, 29, .. I32(vsAt), 24];
        byte[] cff2 = [2, 0, 5, 0, (byte)top.Length, .. top, 0, 0, 0, 0, .. charStrings, .. fdArray, 0, (byte)store.Length, .. store];

        (uint version, List<(string Tag, byte[] Data)> tables) = SfntTools.Read(MiniFont.Cff([0x0E]));
        tables.RemoveAll(t => t.Tag == "CFF ");
        tables.Add(("CFF2", cff2));
        tables.Add(("fvar", Fvar()));
        return SfntTools.Write(version, tables);
    }

    private static byte[] I32(int v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];

    private static byte[] Fvar() =>
    [
        0, 1, 0, 0, 0, 16, 0, 0, 0, 1, 0, 20, 0, 0, 0, 0,
        .. "wght"u8.ToArray(), .. I32(100 << 16), .. I32(500 << 16), .. I32(1000 << 16), 0, 0, 1, 0,
    ];

    private static byte[] Index32(byte[][] items)
    {
        var ms = new MemoryStream();
        ms.Write(I32(items.Length));
        ms.WriteByte(4);
        int off = 1;
        ms.Write(I32(off));
        foreach (byte[] item in items)
        {
            off += item.Length;
            ms.Write(I32(off));
        }

        foreach (byte[] item in items)
        {
            ms.Write(item);
        }

        return ms.ToArray();
    }
}
