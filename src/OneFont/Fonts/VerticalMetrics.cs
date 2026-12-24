namespace OneFont.Fonts;

/// <summary>
/// The vertical metrics of one face instance: <c>vhea</c> and <c>vmtx</c> (advance heights, top side bearings), the vertical origins of
/// <c>VORG</c> and, for a variable font at a non-default instance, the deltas of <c>VVAR</c>. A font whose <c>vhea</c> or <c>vmtx</c> is
/// missing or too short for what it declares has no vertical metrics (the caller then uses the fallbacks); a damaged <c>VORG</c> or
/// <c>VVAR</c> is ignored on its own.
/// </summary>
internal sealed class VerticalMetrics
{
    private readonly ReadOnlyMemory<byte> _vmtx;
    private readonly int _numLongMetrics;
    private readonly ReadOnlyMemory<byte> _vorg;
    private readonly int _vorgCount; // -1 when there is no usable VORG
    private readonly int _defaultOrigin;
    private readonly float[] _coords;
    private readonly GlyphBudget _work;
    private readonly ItemVariationStore? _store;
    private readonly DeltaSetIndexMap? _advanceMap;
    private readonly DeltaSetIndexMap? _tsbMap;
    private readonly DeltaSetIndexMap? _originMap;
    private readonly bool _implicitAdvanceMap;

    // Per-glyph results for a varied instance, so the deltas are summed once (int.MinValue marks "not computed yet").
    private readonly int[]? _advanceCache;
    private readonly int[]? _tsbCache;
    private readonly int[]? _originCache;

    private VerticalMetrics(ReadOnlyMemory<byte> vmtx, int numLongMetrics, int numGlyphs, ReadOnlyMemory<byte> vorg, int vorgCount, int defaultOrigin,
        float[] coords, ItemVariationStore? store, DeltaSetIndexMap? advanceMap, DeltaSetIndexMap? tsbMap, DeltaSetIndexMap? originMap, GlyphBudget work)
    {
        _work = work;
        _vmtx = vmtx;
        _numLongMetrics = numLongMetrics;
        _vorg = vorg;
        _vorgCount = vorgCount;
        _defaultOrigin = defaultOrigin;
        _coords = coords;
        _store = store;
        _advanceMap = advanceMap;
        _tsbMap = tsbMap;
        _originMap = originMap;
        _implicitAdvanceMap = store is not null && advanceMap is null;
        if (store is not null)
        {
            int n = Math.Max(numGlyphs, 1);
            _advanceCache = new int[n];
            _tsbCache = new int[n];
            _originCache = new int[n];
            Array.Fill(_advanceCache, int.MinValue);
            Array.Fill(_tsbCache, int.MinValue);
            Array.Fill(_originCache, int.MinValue);
        }
    }

    /// <summary>Whether a <c>VORG</c> table gives the vertical origins.</summary>
    public bool HasOrigins => _vorgCount >= 0;

    /// <summary>Reads the tables of a face; null when <c>vhea</c> or <c>vmtx</c> is missing or too short for what it declares.</summary>
    /// <param name="tables">The font's tables by tag.</param>
    /// <param name="numGlyphs">The glyph count from <c>maxp</c>.</param>
    /// <param name="coordinates">The normalized variation coordinates of the instance (empty for the default instance).</param>
    /// <param name="work">The budget the <c>VVAR</c> deltas are charged to.</param>
    public static VerticalMetrics? TryCreate(Dictionary<uint, ReadOnlyMemory<byte>> tables, int numGlyphs, float[] coordinates, GlyphBudget work)
    {
        if (!tables.TryGetValue(Be.Tag("vhea"), out ReadOnlyMemory<byte> vhea) || !tables.TryGetValue(Be.Tag("vmtx"), out ReadOnlyMemory<byte> vmtx))
        {
            return null;
        }

        // vhea is 36 bytes; numOfLongVerMetrics is its last field.
        if (vhea.Length < 36)
        {
            return null;
        }

        int n = Be.U16(vhea.Span, 34);
        if (n == 0 || 4L * n > vmtx.Length)
        {
            return null;
        }

        ReadOnlyMemory<byte> vorg = default;
        int count = -1;
        int def = 0;
        if (tables.TryGetValue(Be.Tag("VORG"), out ReadOnlyMemory<byte> v) && v.Length >= 8 && Be.U16(v.Span, 0) == 1)
        {
            int c = Be.U16(v.Span, 6);
            if (8L + (4L * c) <= v.Length)
            {
                vorg = v;
                count = c;
                def = Be.I16(v.Span, 4);
            }
        }

        ItemVariationStore? store = null;
        DeltaSetIndexMap? advanceMap = null, tsbMap = null, originMap = null;
        if (coordinates.Length > 0 && tables.TryGetValue(Be.Tag("VVAR"), out ReadOnlyMemory<byte> vv) && vv.Length >= 24 && Be.U16(vv.Span, 0) == 1)
        {
            // VVAR 1.0: version, variation store offset, then offsets to the advance height, top side bearing, bottom side bearing and
            // vertical origin index maps (0 = none; for the advance height an absent map means glyph id -> inner index in set 0).
            ReadOnlySpan<byte> d = vv.Span;
            store = ItemVariationStore.Create(vv, Be.U32(d, 4));
            if (store is not null)
            {
                advanceMap = MapAt(vv, Be.U32(d, 8));
                tsbMap = MapAt(vv, Be.U32(d, 12));
                originMap = MapAt(vv, Be.U32(d, 20));
            }
        }

        return new VerticalMetrics(vmtx, n, numGlyphs, vorg, count, def, coordinates, store, advanceMap, tsbMap, originMap, work);
    }

    private static DeltaSetIndexMap? MapAt(ReadOnlyMemory<byte> data, uint offset) => offset == 0 ? null : DeltaSetIndexMap.Create(data, offset);

    /// <summary>The advance height of a glyph in font units; a glyph id past the long metrics shares the last one, and one out of range is clamped.</summary>
    public int GetAdvance(int glyph)
    {
        int i = Math.Min(Math.Max(glyph, 0), _numLongMetrics - 1);
        int baseAdvance = Be.U16(_vmtx.Span, 4 * i);
        if (_advanceCache is null || (uint)glyph >= (uint)_advanceCache.Length)
        {
            return baseAdvance;
        }

        int cached = _advanceCache[glyph];
        if (cached == int.MinValue)
        {
            if (!_work.HasRoom)
            {
                return baseAdvance;
            }

            cached = baseAdvance + DeltaOf(_advanceMap, glyph, _implicitAdvanceMap);
            _advanceCache[glyph] = cached;
        }

        return cached;
    }

    /// <summary>The top side bearing of a glyph in font units; 0 when the table is too short to hold it.</summary>
    public int GetTopSideBearing(int glyph)
    {
        int tsb = BaseTopSideBearing(glyph);
        if (_tsbCache is null || (uint)glyph >= (uint)_tsbCache.Length)
        {
            return tsb;
        }

        int cached = _tsbCache[glyph];
        if (cached == int.MinValue)
        {
            if (!_work.HasRoom)
            {
                return tsb;
            }

            cached = tsb + DeltaOf(_tsbMap, glyph, false);
            _tsbCache[glyph] = cached;
        }

        return cached;
    }

    /// <summary>
    /// The vertical origin of a glyph from <c>VORG</c> (its entry or the default), with the <c>VVAR</c> delta of the instance; false when
    /// the font has no <c>VORG</c>, in which case the origin is the top side bearing plus the glyph's top (OpenType, <c>vmtx</c>).
    /// </summary>
    public bool TryGetOriginY(int glyph, out int y)
    {
        if (_vorgCount < 0)
        {
            y = 0;
            return false;
        }

        int origin = VorgEntry(glyph);
        if (_originCache is not null && (uint)glyph < (uint)_originCache.Length)
        {
            int cached = _originCache[glyph];
            if (cached == int.MinValue && _work.HasRoom)
            {
                cached = origin + DeltaOf(_originMap, glyph, false);
                _originCache[glyph] = cached;
            }

            if (cached != int.MinValue)
            {
                origin = cached;
            }
        }

        y = origin;
        return true;
    }

    private int VorgEntry(int glyph)
    {
        ReadOnlySpan<byte> v = _vorg.Span;
        int lo = 0;
        int hi = _vorgCount - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            int id = Be.U16(v, 8 + (4 * mid));
            if (id == glyph)
            {
                return Be.I16(v, 8 + (4 * mid) + 2);
            }

            if (id < glyph)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return _defaultOrigin;
    }

    private int BaseTopSideBearing(int glyph)
    {
        ReadOnlySpan<byte> m = _vmtx.Span;
        if (glyph < _numLongMetrics)
        {
            return Be.I16(m, (4 * Math.Max(glyph, 0)) + 2);
        }

        // Past the long metrics the table continues with one int16 per glyph.
        long o = (4L * _numLongMetrics) + (2L * (glyph - _numLongMetrics));
        return o + 2 <= m.Length ? Be.I16(m, (int)o) : 0;
    }

    // The rounded VVAR delta of a glyph through one of the table's index maps. Without a map the delta is 0, except for the advance
    // height, whose absent map means (outer 0, inner glyph id).
    private int DeltaOf(DeltaSetIndexMap? map, int glyph, bool implicitMap)
    {
        if (_store is null || (map is null && !implicitMap))
        {
            return 0;
        }

        int outer = 0, inner = glyph;
        map?.Get(glyph, out outer, out inner);
        return ItemVariationStore.RoundHalfUp(_store.Delta(outer, inner, _coords, _work));
    }
}
