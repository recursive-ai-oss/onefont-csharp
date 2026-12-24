using System.Collections.Concurrent;

namespace OneFont.Fonts;

/// <summary>
/// The variation axes of a font (<c>fvar</c>) and the <c>avar</c> segment maps that bend the normalized coordinates (OpenType 1.9, "fvar"
/// and "avar"). Turns user-space axis values into the normalized coordinates every variation table works in.
/// </summary>
internal sealed class VariationSpace
{
    public const int MaxAxes = 64;
    public const int MaxInstances = 4096;

    private readonly (long[] From, long[] To)?[] _avar;

    private VariationSpace(AxisRecord[] axes, InstanceRecord[] instances, (long[] From, long[] To)?[] avar)
    {
        Axes = axes;
        Instances = instances;
        _avar = avar;
    }

    public AxisRecord[] Axes { get; }

    public InstanceRecord[] Instances { get; }

    /// <summary>Reads <c>fvar</c> and <c>avar</c>; null when the font has no usable <c>fvar</c> (a damaged one is ignored, as if the font were not variable).</summary>
    public static VariationSpace? Create(IReadOnlyDictionary<uint, ReadOnlyMemory<byte>> tables, NameReader names)
    {
        if (!tables.TryGetValue(Be.Tag("fvar"), out ReadOnlyMemory<byte> fvar))
        {
            return null;
        }

        try
        {
            ReadOnlySpan<byte> d = fvar.Span;
            if (d.Length < 16 || Be.U16(d, 0) != 1)
            {
                return null;
            }

            int axesOffset = Be.U16(d, 4);
            int axisCount = Be.U16(d, 8);
            int axisSize = Be.U16(d, 10);
            int instanceCount = Be.U16(d, 12);
            int instanceSize = Be.U16(d, 14);
            if (axisCount == 0 || axisCount > MaxAxes || axisSize < 20 || instanceCount > MaxInstances)
            {
                return null;
            }

            if (axesOffset + (long)axisCount * axisSize > d.Length)
            {
                return null;
            }

            var axes = new AxisRecord[axisCount];
            for (int i = 0; i < axisCount; i++)
            {
                int p = axesOffset + (i * axisSize);
                float min = Fixed(d, p + 4);
                float def = Fixed(d, p + 8);
                float max = Fixed(d, p + 12);
                int flags = Be.U16(d, p + 16);
                int nameId = Be.U16(d, p + 18);

                // OpenType requires min <= default <= max; a font that breaks it gets the order restored rather than being rejected.
                def = Math.Clamp(def, Math.Min(min, max), Math.Max(min, max));
                axes[i] = new AxisRecord(Be.U32(d, p), Math.Min(min, max), def, Math.Max(min, max), (flags & 1) != 0, names.Get(nameId));
            }

            int instStart = axesOffset + (axisCount * axisSize);
            int minInstSize = 4 + (4 * axisCount);
            var instances = new List<InstanceRecord>();
            if (instanceSize >= minInstSize && instStart + (long)instanceCount * instanceSize <= d.Length)
            {
                for (int i = 0; i < instanceCount; i++)
                {
                    int p = instStart + (i * instanceSize);
                    int nameId = Be.U16(d, p);
                    var coords = new float[axisCount];
                    for (int a = 0; a < axisCount; a++)
                    {
                        coords[a] = Fixed(d, p + 4 + (4 * a));
                    }

                    string? psName = null;
                    if (instanceSize >= minInstSize + 2)
                    {
                        int psId = Be.U16(d, p + minInstSize);
                        if (psId != 0xFFFF)
                        {
                            psName = names.Get(psId);
                        }
                    }

                    instances.Add(new InstanceRecord(names.Get(nameId), psName, coords));
                }
            }

            var avar = new (long[] From, long[] To)?[axisCount];
            if (tables.TryGetValue(Be.Tag("avar"), out ReadOnlyMemory<byte> avarData))
            {
                ReadAvar(avarData.Span, avar);
            }

            return new VariationSpace(axes, [.. instances], avar);
        }
        catch (FontFormatException)
        {
            return null;
        }
    }

    // avar version 1 segment maps. Version 2 files carry the same segment maps first; its extra mappings are not applied.
    private static void ReadAvar(ReadOnlySpan<byte> d, (long[] From, long[] To)?[] maps)
    {
        try
        {
            if (d.Length < 8 || Be.U16(d, 0) is not (1 or 2))
            {
                return;
            }

            int count = Be.U16(d, 6);
            int p = 8;
            for (int a = 0; a < count; a++)
            {
                int n = Be.U16(d, p);
                p += 2;
                if (p + (4L * n) > d.Length)
                {
                    return;
                }

                var from = new long[n];
                var to = new long[n];
                bool ok = true;
                for (int i = 0; i < n; i++)
                {
                    from[i] = Be.I16(d, p) * 4L;
                    to[i] = Be.I16(d, p + 2) * 4L;
                    if (i > 0 && (from[i] < from[i - 1] || to[i] < to[i - 1]))
                    {
                        ok = false;
                    }

                    p += 4;
                }

                // A map that goes backwards would make the axis non-monotonic; such a map is ignored.
                if (a < maps.Length && ok && n >= 2)
                {
                    maps[a] = (from, to);
                }
            }
        }
        catch (FontFormatException)
        {
            // A truncated avar keeps the maps read so far.
        }
    }

    private static float Fixed(ReadOnlySpan<byte> d, int o) => Be.I32(d, o) / 65536f;

    /// <summary>
    /// Normalized, avar-mapped coordinates (each on the 2.14 grid the tables use) for user-space values; axes whose <paramref name="set"/> entry is
    /// false stay at their default. The steps are OpenType 1.9 ("Variations common table formats", "avar") in 16.16 integer arithmetic with
    /// rounding to nearest, so the same value gives the same coordinate on every platform: clamp, map around the default to -1..1, apply
    /// the segment map, round to 2.14.
    /// </summary>
    public float[] Normalize(ReadOnlySpan<float> user, ReadOnlySpan<bool> set)
    {
        var result = new float[Axes.Length];
        for (int i = 0; i < Axes.Length; i++)
        {
            if (!set[i])
            {
                continue;
            }

            AxisRecord ax = Axes[i];
            long min = ToFixed(ax.Minimum), def = ToFixed(ax.Default), max = ToFixed(ax.Maximum);
            long v = Math.Clamp(ToFixed(user[i]), min, max);
            long n;
            if (v < def)
            {
                n = RoundDiv((v - def) * 65536, def - min);
            }
            else if (v > def)
            {
                n = RoundDiv((v - def) * 65536, max - def);
            }
            else
            {
                n = 0;
            }

            n = Math.Clamp(n, -65536, 65536);
            if (_avar[i] is { } map)
            {
                n = Map(map.From, map.To, n);
            }

            // To the 2.14 grid: 16.16 shifted right by two, rounding half up.
            n = Math.Clamp((n + 2) >> 2, -16384, 16384);
            result[i] = n / 16384f;
        }

        return result;
    }

    private static long ToFixed(double v) => (long)Math.Round(v * 65536.0);

    // Division rounding to nearest (halves up) for a positive divisor.
    private static long RoundDiv(long a, long b) => b <= 0 ? 0 : (long)Math.Floor(((2.0 * a) + b) / (2.0 * b));

    // Piecewise-linear map in 16.16, from and to given in 16.16 as well.
    private static long Map(long[] from, long[] to, long v)
    {
        if (v <= from[0])
        {
            return v - from[0] + to[0];
        }

        for (int i = 1; i < from.Length; i++)
        {
            if (v <= from[i])
            {
                long span = from[i] - from[i - 1];
                if (span <= 0)
                {
                    return to[i];
                }

                return to[i - 1] + RoundDiv((v - from[i - 1]) * (to[i] - to[i - 1]), span);
            }
        }

        return v - from[^1] + to[^1];
    }

    public int IndexOf(uint tag)
    {
        for (int i = 0; i < Axes.Length; i++)
        {
            if (Axes[i].Tag == tag)
            {
                return i;
            }
        }

        return -1;
    }
}

internal sealed record AxisRecord(uint Tag, float Minimum, float Default, float Maximum, bool IsHidden, string? Name);

internal sealed record InstanceRecord(string? Name, string? PostScriptName, float[] Coordinates);

/// <summary>
/// An ItemVariationStore (OpenType 1.9, "OTVar common table formats"): sets of deltas, each a sum over variation regions weighted by how
/// much the instance sits inside the region. Read in place. A damaged store gives a delta of zero.
/// </summary>
internal sealed class ItemVariationStore
{
    private readonly ReadOnlyMemory<byte> _data;
    private readonly int _base;
    private readonly int _regionList;
    private readonly int _axisCount;
    private readonly int _regionCount;
    private readonly int _dataCount;

    // Rows over more regions than this are remembered, and summing them is limited: text can ask for one at every glyph.
    private const int PlainRegions = 64;
    private const int MaxCachedRows = 1 << 16;

    private Cache? _cache;

    private ItemVariationStore(ReadOnlyMemory<byte> data, int baseOffset, int regionList, int axisCount, int regionCount, int dataCount)
    {
        _data = data;
        _base = baseOffset;
        _regionList = regionList;
        _axisCount = axisCount;
        _regionCount = regionCount;
        _dataCount = dataCount;
    }

    public int AxisCount => _axisCount;

    /// <summary>
    /// The regions one delta of data set <paramref name="outer"/> sums (their scalars are worked out once, so the axes do not count); a
    /// row over very many regions is summed once and remembered, and counts as 16. 0 when the index is invalid.
    /// </summary>
    public long Cost(int outer)
    {
        ReadOnlySpan<byte> d = _data.Span;
        if ((uint)outer >= (uint)_dataCount)
        {
            return 0;
        }

        long ivd = _base + (long)Be.U32(d, _base + 8 + (4 * outer));
        if (ivd > d.Length - 6)
        {
            return 0;
        }

        int regions = Be.U16(d, (int)ivd + 4);
        return regions > PlainRegions ? 16 : regions;
    }

    /// <summary>Rounds a variation delta to whole font units, halves up (the rule that matches how the instance's advances are computed elsewhere).</summary>
    public static int RoundHalfUp(float value) => (int)MathF.Floor(value + 0.5f);

    /// <summary>Reads the store header at <paramref name="offset"/>; null when it is missing or unusable.</summary>
    public static ItemVariationStore? Create(ReadOnlyMemory<byte> data, long offset)
    {
        try
        {
            ReadOnlySpan<byte> d = data.Span;
            if (offset <= 0 || offset > d.Length - 8 || Be.U16(d, (int)offset) != 1)
            {
                return null;
            }

            int b = (int)offset;
            long rl = b + (long)Be.U32(d, b + 2);
            int dataCount = Be.U16(d, b + 6);
            if (rl > d.Length - 4 || b + 8L + (4L * dataCount) > d.Length)
            {
                return null;
            }

            int axisCount = Be.U16(d, (int)rl);
            int regionCount = Be.U16(d, (int)rl + 2);
            if (rl + 4 + (6L * axisCount * regionCount) > d.Length)
            {
                return null;
            }

            return new ItemVariationStore(data, b, (int)rl, axisCount, regionCount, dataCount);
        }
        catch (FontFormatException)
        {
            return null;
        }
    }

    // What has been worked out at one set of coordinates (a store belongs to one instance, so there is only one set in practice).
    private sealed class Cache
    {
        public Cache(ReadOnlySpan<float> coords, int regions)
        {
            Coords = coords.ToArray();
            Scalars = new float[regions];
            Array.Fill(Scalars, float.NaN);
        }

        public float[] Coords { get; }

        public float[] Scalars { get; }

        public ConcurrentDictionary<long, float> Rows { get; } = new();
    }

    private Cache CacheFor(ReadOnlySpan<float> coords)
    {
        Cache? c = _cache;
        if (c is null || !coords.SequenceEqual(c.Coords))
        {
            _cache = c = new Cache(coords, _regionCount);
        }

        return c;
    }

    /// <summary>The summed delta for item (<paramref name="outer"/>, <paramref name="inner"/>) at the given normalized coordinates; 0 when the index or the data is invalid.</summary>
    public float Delta(int outer, int inner, ReadOnlySpan<float> coords, GlyphBudget? budget = null, GlyphBudget? rows = null)
    {
        try
        {
            if ((uint)outer >= (uint)_dataCount)
            {
                return 0;
            }

            ReadOnlySpan<byte> d = _data.Span;
            long ivd = _base + (long)Be.U32(d, _base + 8 + (4 * outer));
            if (ivd > d.Length - 6)
            {
                return 0;
            }

            int p = (int)ivd;
            int itemCount = Be.U16(d, p);
            int wordField = Be.U16(d, p + 2);
            int regionIndexCount = Be.U16(d, p + 4);
            bool isLong = (wordField & 0x8000) != 0;
            int wordCount = wordField & 0x7FFF;
            if ((uint)inner >= (uint)itemCount || wordCount > regionIndexCount)
            {
                return 0;
            }

            int small = regionIndexCount - wordCount;
            long rowSize = isLong ? (4L * wordCount) + (2L * small) : (2L * wordCount) + small;
            long row = p + 6 + (2L * regionIndexCount) + (inner * rowSize);
            if (row + rowSize > d.Length || p + 6L + (2L * regionIndexCount) > d.Length)
            {
                return 0;
            }

            budget?.Charge(regionIndexCount + 1);
            Cache cache = CacheFor(coords);
            long key = ((long)p << 16) | (uint)inner;
            if (regionIndexCount > PlainRegions)
            {
                if (cache.Rows.TryGetValue(key, out float known))
                {
                    return known;
                }

                // A row that has to be summed counts against the caller's limit for one call; a per-glyph value has none here, its
                // glyph budget covers it.
                if (rows is not null)
                {
                    if (!rows.HasRoom)
                    {
                        return 0;
                    }

                    rows.Charge(regionIndexCount);
                }
            }

            float sum = 0;
            int q = (int)row;
            for (int r = 0; r < regionIndexCount; r++)
            {
                int delta;
                if (r < wordCount)
                {
                    if (isLong)
                    {
                        delta = Be.I32(d, q);
                        q += 4;
                    }
                    else
                    {
                        delta = Be.I16(d, q);
                        q += 2;
                    }
                }
                else if (isLong)
                {
                    delta = Be.I16(d, q);
                    q += 2;
                }
                else
                {
                    delta = Be.I8(d, q);
                    q++;
                }

                if (delta == 0)
                {
                    continue;
                }

                float s = Scalar(cache, d, Be.U16(d, p + 6 + (2 * r)), coords);
                sum += s * delta;
            }

            // Cache.Count locks the whole dictionary, so it is read only for the rows heavy enough to be kept.
            if (regionIndexCount > PlainRegions && cache.Rows.Count < MaxCachedRows)
            {
                cache.Rows[key] = sum;
            }

            return sum;
        }
        catch (FontFormatException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Fills <paramref name="into"/> with the scalar of each region of ItemVariationData <paramref name="dataIndex"/> and returns how many
    /// there are, or -1 when the index is invalid or the data does not fit.
    /// </summary>
    public int RegionScalars(int dataIndex, ReadOnlySpan<float> coords, float[] into)
    {
        try
        {
            if ((uint)dataIndex >= (uint)_dataCount)
            {
                return -1;
            }

            ReadOnlySpan<byte> d = _data.Span;
            long ivd = _base + (long)Be.U32(d, _base + 8 + (4 * dataIndex));
            if (ivd > d.Length - 6)
            {
                return -1;
            }

            int p = (int)ivd;
            int count = Be.U16(d, p + 4);
            if (count > into.Length || p + 6L + (2L * count) > d.Length)
            {
                return -1;
            }

            Cache cache = CacheFor(coords);
            for (int r = 0; r < count; r++)
            {
                into[r] = Scalar(cache, d, Be.U16(d, p + 6 + (2 * r)), coords);
            }

            return count;
        }
        catch (FontFormatException)
        {
            return -1;
        }
    }

    private float Scalar(Cache cache, ReadOnlySpan<byte> d, int region, ReadOnlySpan<float> coords)
    {
        if (region >= _regionCount)
        {
            return 0;
        }

        float s = cache.Scalars[region];
        if (float.IsNaN(s))
        {
            cache.Scalars[region] = s = RegionScalar(d, region, coords);
        }

        return s;
    }

    private float RegionScalar(ReadOnlySpan<byte> d, int region, ReadOnlySpan<float> coords)
    {
        float scalar = 1;
        int p = _regionList + 4 + (region * _axisCount * 6);
        int n = Math.Min(_axisCount, coords.Length);
        for (int a = 0; a < n; a++, p += 6)
        {
            float start = Be.I16(d, p) / 16384f;
            float peak = Be.I16(d, p + 2) / 16384f;
            float end = Be.I16(d, p + 4) / 16384f;
            if (peak == 0 || start > peak || peak > end || (start < 0 && end > 0))
            {
                continue;
            }

            float v = coords[a];
            if (v == peak)
            {
                continue;
            }

            if (v <= start || v >= end)
            {
                return 0;
            }

            scalar *= v < peak ? (v - start) / (peak - start) : (end - v) / (end - peak);
        }

        return scalar;
    }
}

/// <summary>A DeltaSetIndexMap (OpenType 1.9, "OTVar common table formats"): glyph (or item) number to an (outer, inner) pair.</summary>
internal sealed class DeltaSetIndexMap
{
    private readonly ReadOnlyMemory<byte> _data;
    private readonly int _offset;
    private readonly int _entryFormat;
    private readonly long _count;
    private readonly int _entriesAt;

    private DeltaSetIndexMap(ReadOnlyMemory<byte> data, int offset, int entryFormat, long count, int entriesAt)
    {
        _data = data;
        _offset = offset;
        _entryFormat = entryFormat;
        _count = count;
        _entriesAt = entriesAt;
    }

    public static DeltaSetIndexMap? Create(ReadOnlyMemory<byte> data, long offset)
    {
        try
        {
            ReadOnlySpan<byte> d = data.Span;
            if (offset <= 0 || offset > d.Length - 4)
            {
                return null;
            }

            int p = (int)offset;
            int format = Be.U8(d, p);
            int entryFormat = Be.U8(d, p + 1);
            long count;
            int at;
            if (format == 0)
            {
                count = Be.U16(d, p + 2);
                at = p + 4;
            }
            else if (format == 1)
            {
                count = Be.U32(d, p + 2);
                at = p + 6;
            }
            else
            {
                return null;
            }

            int size = (((entryFormat >> 4) & 3) + 1);
            if (count == 0 || at + (count * size) > d.Length)
            {
                return null;
            }

            return new DeltaSetIndexMap(data, p, entryFormat, count, at);
        }
        catch (FontFormatException)
        {
            return null;
        }
    }

    public void Get(int index, out int outer, out int inner)
    {
        ReadOnlySpan<byte> d = _data.Span;
        int size = ((_entryFormat >> 4) & 3) + 1;
        int bits = (_entryFormat & 0xF) + 1;
        long i = Math.Min(Math.Max(index, 0), _count - 1);
        uint e = Be.UN(d, _entriesAt + (int)(i * size), size);
        outer = (int)(e >> bits);
        inner = (int)(e & ((1u << bits) - 1));
    }
}

/// <summary><c>HVAR</c> (OpenType 1.9): advance and left side bearing deltas from an ItemVariationStore.</summary>
internal sealed class HvarTable
{
    private HvarTable(ItemVariationStore store, DeltaSetIndexMap? advance, DeltaSetIndexMap? lsb)
    {
        Store = store;
        AdvanceMap = advance;
        LsbMap = lsb;
    }

    public ItemVariationStore Store { get; }

    public DeltaSetIndexMap? AdvanceMap { get; }

    public DeltaSetIndexMap? LsbMap { get; }

    public static HvarTable? Create(ReadOnlyMemory<byte> data)
    {
        try
        {
            ReadOnlySpan<byte> d = data.Span;
            if (d.Length < 20 || Be.U16(d, 0) != 1)
            {
                return null;
            }

            ItemVariationStore? store = ItemVariationStore.Create(data, Be.U32(d, 4));
            if (store is null)
            {
                return null;
            }

            return new HvarTable(store, MapAt(data, Be.U32(d, 8)), MapAt(data, Be.U32(d, 12)));
        }
        catch (FontFormatException)
        {
            return null;
        }
    }

    private static DeltaSetIndexMap? MapAt(ReadOnlyMemory<byte> data, uint offset) => offset == 0 ? null : DeltaSetIndexMap.Create(data, offset);

    public float AdvanceDelta(int glyph, ReadOnlySpan<float> coords, GlyphBudget budget)
    {
        int outer = 0, inner = glyph;
        AdvanceMap?.Get(glyph, out outer, out inner);
        return Store.Delta(outer, inner, coords, budget);
    }

    /// <summary>The left side bearing delta, or null when the font has no LSB mapping (the caller then falls back to phantom points).</summary>
    public float? LsbDelta(int glyph, ReadOnlySpan<float> coords, GlyphBudget budget)
    {
        if (LsbMap is null)
        {
            return null;
        }

        LsbMap.Get(glyph, out int outer, out int inner);
        return Store.Delta(outer, inner, coords, budget);
    }
}

/// <summary><c>MVAR</c> (OpenType 1.9): deltas for the font-wide metrics, by four-character value tag.</summary>
internal sealed class MvarTable
{
    private readonly Dictionary<uint, (int Outer, int Inner)> _records;

    private MvarTable(ItemVariationStore store, Dictionary<uint, (int, int)> records)
    {
        Store = store;
        _records = records;
    }

    public ItemVariationStore Store { get; }

    public static MvarTable? Create(ReadOnlyMemory<byte> data)
    {
        try
        {
            ReadOnlySpan<byte> d = data.Span;
            if (d.Length < 12 || Be.U16(d, 0) != 1)
            {
                return null;
            }

            int size = Be.U16(d, 6);
            int count = Be.U16(d, 8);
            int storeOffset = Be.U16(d, 10);
            if (size < 8 || 12L + ((long)size * count) > d.Length)
            {
                return null;
            }

            ItemVariationStore? store = ItemVariationStore.Create(data, storeOffset);
            if (store is null)
            {
                return null;
            }

            var records = new Dictionary<uint, (int, int)>(count);
            for (int i = 0; i < count; i++)
            {
                int p = 12 + (i * size);
                records.TryAdd(Be.U32(d, p), (Be.U16(d, p + 4), Be.U16(d, p + 6)));
            }

            return new MvarTable(store, records);
        }
        catch (FontFormatException)
        {
            return null;
        }
    }

    /// <summary>The delta for a metric tag at the coordinates, rounded to whole font units; 0 when the table has no record for it.</summary>
    public int Delta(string tag, ReadOnlySpan<float> coords)
    {
        if (!_records.TryGetValue(Be.Tag(tag), out (int Outer, int Inner) r))
        {
            return 0;
        }

        return ItemVariationStore.RoundHalfUp(Store.Delta(r.Outer, r.Inner, coords));
    }
}
