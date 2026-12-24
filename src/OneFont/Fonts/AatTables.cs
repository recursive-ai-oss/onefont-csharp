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

/// <summary>The AAT tables of a face that is shaped through <c>morx</c>.</summary>
internal sealed class AatTables
{
    private readonly ReadOnlyMemory<byte> _feat;

    private AatTables(MorxTable morx, ReadOnlyMemory<byte> feat)
    {
        Morx = morx;
        _feat = feat;
    }

    public MorxTable Morx { get; }

    public static AatTables? Create(IReadOnlyDictionary<uint, ReadOnlyMemory<byte>> tables)
    {
        if (!tables.TryGetValue(Be.Tag("morx"), out ReadOnlyMemory<byte> m) || MorxTable.Create(m) is not { } morx)
        {
            return null;
        }

        tables.TryGetValue(Be.Tag("feat"), out ReadOnlyMemory<byte> feat);
        return new AatTables(morx, feat);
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
