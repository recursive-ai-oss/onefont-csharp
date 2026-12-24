using System.Buffers.Binary;

namespace OneFont.Fonts;

/// <summary>
/// The AAT lookup table (Apple TrueType Reference Manual, "Lookup Tables"): a value per glyph, in formats 0, 2, 4, 6, 8 and 10. Every
/// read is checked and a glyph the table does not cover, or data that cannot be read, has no value.
/// </summary>
internal static class AatLookup
{
    /// <summary>The value of <paramref name="glyph"/> in the lookup table that starts at the beginning of <paramref name="d"/>.</summary>
    /// <remarks><c>valueSize</c>: The size of one value in bytes, 2 or 4; format 10 states its own.</remarks>
    public static bool TryGet(ReadOnlySpan<byte> d, int glyph, int numGlyphs, int valueSize, out uint value)
    {
        value = 0;
        if (d.Length < 2 || (uint)glyph >= 0xFFFF)
        {
            return false;
        }

        switch (BinaryPrimitives.ReadUInt16BigEndian(d))
        {
            case 0:
                return glyph < numGlyphs && TryRead(d, 2 + ((long)glyph * valueSize), valueSize, out value);

            case 2:
            case 4:
            case 6:
                {
                    // A binary search header (unit size and count first), then units sorted by their last glyph.
                    if (d.Length < 12)
                    {
                        return false;
                    }

                    int format = BinaryPrimitives.ReadUInt16BigEndian(d);
                    int unit = BinaryPrimitives.ReadUInt16BigEndian(d.Slice(2));
                    int count = BinaryPrimitives.ReadUInt16BigEndian(d.Slice(4));
                    int key = format == 6 ? 2 : 4;
                    int need = format == 4 ? 6 : key + valueSize;
                    if (unit < need || 12 + ((long)unit * count) > d.Length)
                    {
                        return false;
                    }

                    int lo = 0;
                    int hi = count - 1;
                    while (lo <= hi)
                    {
                        int mid = (lo + hi) >> 1;
                        int at = 12 + (mid * unit);
                        int last = BinaryPrimitives.ReadUInt16BigEndian(d.Slice(at));
                        int first = format == 6 ? last : BinaryPrimitives.ReadUInt16BigEndian(d.Slice(at + 2));
                        if (glyph > last)
                        {
                            lo = mid + 1;
                        }
                        else if (glyph < first)
                        {
                            hi = mid - 1;
                        }
                        else if (format == 4)
                        {
                            long offset = BinaryPrimitives.ReadUInt16BigEndian(d.Slice(at + 4));
                            return TryRead(d, offset + ((long)(glyph - first) * valueSize), valueSize, out value);
                        }
                        else
                        {
                            return TryRead(d, at + key, valueSize, out value);
                        }
                    }

                    return false;
                }

            case 8:
                {
                    if (d.Length < 6)
                    {
                        return false;
                    }

                    int index = glyph - BinaryPrimitives.ReadUInt16BigEndian(d.Slice(2));
                    return (uint)index < BinaryPrimitives.ReadUInt16BigEndian(d.Slice(4)) && TryRead(d, 6 + ((long)index * 2), 2, out value);
                }

            case 10:
                {
                    if (d.Length < 8)
                    {
                        return false;
                    }

                    int size = BinaryPrimitives.ReadUInt16BigEndian(d.Slice(2));
                    int index = glyph - BinaryPrimitives.ReadUInt16BigEndian(d.Slice(4));
                    return size is 1 or 2 or 4 && (uint)index < BinaryPrimitives.ReadUInt16BigEndian(d.Slice(6))
                        && TryRead(d, 8 + ((long)index * size), size, out value);
                }

            default:
                return false;
        }
    }

    private static bool TryRead(ReadOnlySpan<byte> d, long offset, int size, out uint value)
    {
        value = 0;
        if (offset < 0 || offset > d.Length - size)
        {
            return false;
        }

        ReadOnlySpan<byte> at = d.Slice((int)offset, size);
        value = size switch
        {
            1 => at[0],
            2 => BinaryPrimitives.ReadUInt16BigEndian(at),
            _ => BinaryPrimitives.ReadUInt32BigEndian(at),
        };
        return true;
    }
}

/// <summary>One subtable of a <c>morx</c> chain: the bytes after its header, its coverage word and the feature bits that turn it on.</summary>
internal readonly record struct MorxSubtable(int Start, int Length, uint Coverage, uint Flags)
{
    public int Type => (int)(Coverage & 0xFF);
}

/// <summary>One chain of a <c>morx</c> table: its default feature bits, where its feature entries are, and its subtables.</summary>
internal readonly record struct MorxChain(uint DefaultFlags, int Features, int FeatureCount, MorxSubtable[] Subtables);

/// <summary>The extended glyph metamorphosis table (<c>morx</c> versions 2 and 3).</summary>
internal sealed class MorxTable
{
    // Far more than any font has; a table that lists more is read up to here, so what a run pays per subtable stays bounded.
    private const int MaxSubtables = 4096;
    private const int MaxFeatureEntries = 4096;

    private MorxTable(ReadOnlyMemory<byte> data, MorxChain[] chains)
    {
        Data = data;
        Chains = chains;
    }

    public ReadOnlyMemory<byte> Data { get; }

    public MorxChain[] Chains { get; }

    /// <summary>The table, or null when its header cannot be read or it has no chain with a subtable.</summary>
    public static MorxTable? Create(ReadOnlyMemory<byte> table)
    {
        ReadOnlySpan<byte> d = table.Span;
        if (d.Length < 8 || BinaryPrimitives.ReadUInt16BigEndian(d) is not (2 or 3))
        {
            return null;
        }

        uint count = BinaryPrimitives.ReadUInt32BigEndian(d.Slice(4));
        var chains = new List<MorxChain>();
        var subtables = new List<MorxSubtable>();
        int allSubtables = 0;
        int allFeatures = 0;
        long at = 8;
        for (uint c = 0; c < count && at <= d.Length - 16; c++)
        {
            ReadOnlySpan<byte> h = d.Slice((int)at);
            uint defaults = BinaryPrimitives.ReadUInt32BigEndian(h);
            long length = BinaryPrimitives.ReadUInt32BigEndian(h.Slice(4));
            long features = BinaryPrimitives.ReadUInt32BigEndian(h.Slice(8));
            uint n = BinaryPrimitives.ReadUInt32BigEndian(h.Slice(12));
            long end = Math.Min(at + length, d.Length);
            long sub = at + 16 + (12 * features);
            if (length < 16 || sub > end || features > MaxFeatureEntries - allFeatures)
            {
                break;
            }

            allFeatures += (int)features;
            subtables.Clear();
            for (uint s = 0; s < n && sub <= end - 12 && allSubtables < MaxSubtables; s++, allSubtables++)
            {
                ReadOnlySpan<byte> sh = d.Slice((int)sub);
                long len = BinaryPrimitives.ReadUInt32BigEndian(sh);
                if (len < 12 || len > end - sub)
                {
                    break;
                }

                subtables.Add(new MorxSubtable((int)sub + 12, (int)len - 12, BinaryPrimitives.ReadUInt32BigEndian(sh.Slice(4)), BinaryPrimitives.ReadUInt32BigEndian(sh.Slice(8))));
                sub += len;
            }

            chains.Add(new MorxChain(defaults, (int)at + 16, (int)features, [.. subtables]));
            at += length;
        }

        return chains.Exists(x => x.Subtables.Length > 0) ? new MorxTable(table, [.. chains]) : null;
    }
}

/// <summary>One kerning subtable of a <c>kerx</c> table or of Apple's version 1.0 <c>kern</c> table.</summary>
/// <remarks><c>Start</c>: Where the subtable's header starts in the table; offsets in formats 0, 2, 3 and 6 count from here.
/// <c>Length</c>: The length of the whole subtable.
/// <c>Body</c>: Where the format's own data starts, after the subtable header.</remarks>
internal readonly record struct KerxSubtable(int Start, int Length, int Body, int Format, bool Vertical, bool CrossStream, bool Backwards);

/// <summary>The extended kerning table (<c>kerx</c>) or Apple's version 1.0 <c>kern</c> table, which shares its formats.</summary>
internal sealed class KerxTable
{
    private const int MaxSubtables = 4096;

    private KerxTable(ReadOnlyMemory<byte> data, bool extended, KerxSubtable[] subtables)
    {
        Data = data;
        Extended = extended;
        Subtables = subtables;
    }

    public ReadOnlyMemory<byte> Data { get; }

    /// <summary>True for <c>kerx</c>: 32-bit state tables and offsets.</summary>
    public bool Extended { get; }

    public KerxSubtable[] Subtables { get; }

    public static KerxTable? Create(ReadOnlyMemory<byte> table, bool extended)
    {
        ReadOnlySpan<byte> d = table.Span;
        if (d.Length < 8)
        {
            return null;
        }

        // kerx: a 16-bit version (2 to 4). Apple's kern: the 32-bit version 1.0. The Microsoft kern table (version 0) is not this.
        if (extended ? BinaryPrimitives.ReadUInt16BigEndian(d) is < 2 or > 4 : BinaryPrimitives.ReadUInt32BigEndian(d) != 0x00010000)
        {
            return null;
        }

        uint count = BinaryPrimitives.ReadUInt32BigEndian(d.Slice(4));
        int header = extended ? 12 : 8;
        var list = new List<KerxSubtable>();
        long at = 8;
        for (uint i = 0; i < count && list.Count < MaxSubtables && at <= d.Length - header; i++)
        {
            ReadOnlySpan<byte> h = d.Slice((int)at);
            long length = BinaryPrimitives.ReadUInt32BigEndian(h);
            if (length < header)
            {
                break;
            }

            length = Math.Min(length, d.Length - at);
            uint coverage = extended ? BinaryPrimitives.ReadUInt32BigEndian(h.Slice(4)) : (uint)BinaryPrimitives.ReadUInt16BigEndian(h.Slice(4)) << 16;
            int format = extended ? (int)(coverage & 0xFF) : h[5];

            // Variation kerning (vectors per tuple) is not read.
            bool variation = (coverage & 0x20000000) != 0 || (extended && BinaryPrimitives.ReadUInt32BigEndian(h.Slice(8)) != 0);
            if (!variation)
            {
                list.Add(new KerxSubtable((int)at, (int)length, (int)at + header, format, (coverage & 0x80000000) != 0, (coverage & 0x40000000) != 0, extended && (coverage & 0x10000000) != 0));
            }

            at += length;
        }

        return list.Count > 0 ? new KerxTable(table, extended, [.. list]) : null;
    }
}

/// <summary>The AAT tables of a face that is shaped through <c>morx</c>.</summary>
internal sealed class AatTables
{
    private readonly ReadOnlyMemory<byte> _ankr;
    private readonly ReadOnlyMemory<byte> _feat;

    private AatTables(MorxTable morx, KerxTable? kerx, KerxTable? kern, ReadOnlyMemory<byte> ankr, ReadOnlyMemory<byte> feat)
    {
        Morx = morx;
        Kerx = kerx;
        Kern = kern;
        _ankr = ankr;
        _feat = feat;
    }

    public MorxTable Morx { get; }

    public KerxTable? Kerx { get; }

    /// <summary>Apple's version 1.0 <c>kern</c> table, or null.</summary>
    public KerxTable? Kern { get; }

    public static AatTables? Create(IReadOnlyDictionary<uint, ReadOnlyMemory<byte>> tables)
    {
        if (!tables.TryGetValue(Be.Tag("morx"), out ReadOnlyMemory<byte> m) || MorxTable.Create(m) is not { } morx)
        {
            return null;
        }

        tables.TryGetValue(Be.Tag("kerx"), out ReadOnlyMemory<byte> kerx);
        tables.TryGetValue(Be.Tag("kern"), out ReadOnlyMemory<byte> kern);
        tables.TryGetValue(Be.Tag("ankr"), out ReadOnlyMemory<byte> ankr);
        tables.TryGetValue(Be.Tag("feat"), out ReadOnlyMemory<byte> feat);
        return new AatTables(morx, KerxTable.Create(kerx, true), KerxTable.Create(kern, false), ankr, feat);
    }

    /// <summary>Anchor point <paramref name="index"/> of a glyph from <c>ankr</c>.</summary>
    public bool TryGetAnchor(int glyph, int index, int numGlyphs, out int x, out int y)
    {
        x = y = 0;
        ReadOnlySpan<byte> d = _ankr.Span;
        if (d.Length < 12)
        {
            return false;
        }

        uint lookup = BinaryPrimitives.ReadUInt32BigEndian(d.Slice(4));
        long data = BinaryPrimitives.ReadUInt32BigEndian(d.Slice(8));
        if (lookup >= d.Length || !AatLookup.TryGet(d.Slice((int)lookup), glyph, numGlyphs, 2, out uint offset))
        {
            return false;
        }

        long at = data + offset;
        if (at > d.Length - 4 || (uint)index >= BinaryPrimitives.ReadUInt32BigEndian(d.Slice((int)at)))
        {
            return false;
        }

        at += 4 + ((long)index * 4);
        if (at > d.Length - 4)
        {
            return false;
        }

        x = BinaryPrimitives.ReadInt16BigEndian(d.Slice((int)at));
        y = BinaryPrimitives.ReadInt16BigEndian(d.Slice((int)at + 2));
        return true;
    }

    /// <summary>The selector a feature type has when nothing is asked for, from <c>feat</c>; 0 when the table does not say.</summary>
    public int DefaultSelector(int type)
    {
        ReadOnlySpan<byte> d = _feat.Span;
        if (d.Length < 12)
        {
            return 0;
        }

        // The feature name array is sorted by type: records of 12 bytes after the 12-byte header.
        int lo = 0;
        int hi = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(d.Slice(4)), (d.Length - 12) / 12) - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            ReadOnlySpan<byte> r = d.Slice(12 + (mid * 12), 12);
            int t = BinaryPrimitives.ReadUInt16BigEndian(r);
            if (t < type)
            {
                lo = mid + 1;
            }
            else if (t > type)
            {
                hi = mid - 1;
            }
            else
            {
                int settings = BinaryPrimitives.ReadUInt16BigEndian(r.Slice(2));
                long table = BinaryPrimitives.ReadUInt32BigEndian(r.Slice(4));
                int flags = BinaryPrimitives.ReadUInt16BigEndian(r.Slice(8));

                // Bit 0x4000: the low byte indexes the default setting; otherwise the first setting is the default.
                int index = (flags & 0x4000) != 0 ? flags & 0xFF : 0;
                long at = table + (4L * index);
                return index < settings && at <= d.Length - 4 ? BinaryPrimitives.ReadUInt16BigEndian(d.Slice((int)at)) : 0;
            }
        }

        return 0;
    }
}
