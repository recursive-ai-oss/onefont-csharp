using System.Collections.Concurrent;
using OneFont.Shaping;

namespace OneFont.Fonts;

/// <summary>One parsed face: header tables read eagerly and validated, outlines, cmap and kerning read on demand. Thread-safe.</summary>
internal sealed class FontData
{
    private const int MaxCachedOutlines = 8192;
    private const int MaxCachedSegments = 1 << 21; // path segments across the cached outlines; one outline may have 2^18
    private const int MaxCachedKerningPairs = 1 << 16;

    private readonly Dictionary<uint, ReadOnlyMemory<byte>> _tables;
    private readonly ReadOnlyMemory<byte> _hmtx;
    private readonly int _numHMetrics;
    private readonly CmapTable _cmap;
    private readonly TrueTypeGlyphs? _glyf;
    private readonly CffGlyphs? _cff;
    private readonly KernTable? _kern;
    private readonly ConcurrentDictionary<int, GlyphOutline> _outlines = new();
    private readonly ConcurrentDictionary<uint, int> _kerning = new();
    private readonly ConcurrentDictionary<int, string> _badOutlines = new(); // why a damaged glyph has none, so it is worked out once
    private readonly GlyphBudget _shapingWork = new();
    private readonly GlyphBudget _bearingWork = new(); // side bearings are not shaping: asking for them must not change advances
    private int _cachedSegments;
    private int[]? _outlineTops;
    private readonly NameReader _names;
    private readonly HvarTable? _hvar;
    private readonly VerticalMetrics? _vertical;
    private BaseTable? _base;
    private volatile bool _baseRead; // the BASE table is read on the first baseline query
    private readonly int[]? _advanceCache;
    private readonly int[]? _lsbCache;

    private FontData(Dictionary<uint, ReadOnlyMemory<byte>> tables, NameReader names, VariationSpace? space, float[]? coords, float[]? userValues)
    {
        _tables = tables;
        _names = names;
        Space = space;
        if (space is not null)
        {
            UserValues = userValues ?? DefaultUserValues(space);
            if (coords is not null && Array.Exists(coords, c => c != 0))
            {
                Coordinates = coords;
            }
        }

        ReadOnlySpan<byte> head = Table("head", required: true).Span;
        if (head.Length < 54)
        {
            throw Be.Truncated();
        }

        UnitsPerEm = Be.U16(head, 18);
        if (UnitsPerEm < 16 || UnitsPerEm > 16384)
        {
            throw new FontFormatException("The font's units per em is out of range.");
        }

        XMin = Be.I16(head, 36);
        YMin = Be.I16(head, 38);
        XMax = Be.I16(head, 40);
        YMax = Be.I16(head, 42);
        int macStyle = Be.U16(head, 44);
        int locaFormat = Be.I16(head, 50);

        ReadOnlySpan<byte> hhea = Table("hhea", required: true).Span;
        if (hhea.Length < 36)
        {
            throw Be.Truncated();
        }

        Ascender = Be.I16(hhea, 4);
        Descender = Be.I16(hhea, 6);
        LineGap = Be.I16(hhea, 8);
        _numHMetrics = Be.U16(hhea, 34);

        ReadOnlySpan<byte> maxp = Table("maxp", required: true).Span;
        NumGlyphs = Be.U16(maxp, 4);

        _hmtx = Table("hmtx", required: true);
        _numHMetrics = Math.Min(_numHMetrics, _hmtx.Length / 4);
        if (_numHMetrics == 0)
        {
            throw new FontFormatException("The font has no horizontal metrics.");
        }

        _cmap = CmapTable.Create(Table("cmap", required: true)) ?? throw new FontFormatException("The font has no usable Unicode character map.");

        if (_tables.TryGetValue(Be.Tag("CFF "), out ReadOnlyMemory<byte> cff))
        {
            _cff = new CffGlyphs(cff);
            NumGlyphs = Math.Max(NumGlyphs, 0);
        }
        else if (_tables.TryGetValue(Be.Tag("CFF2"), out ReadOnlyMemory<byte> cff2))
        {
            _cff = new CffGlyphs(cff2, isV2: true, Coordinates);
        }
        else if (_tables.ContainsKey(Be.Tag("glyf")) || _tables.ContainsKey(Be.Tag("loca")))
        {
            GvarTable? gvar = null;
            if (Coordinates.Length > 0 && _tables.TryGetValue(Be.Tag("gvar"), out ReadOnlyMemory<byte> gv))
            {
                gvar = GvarTable.Create(gv, space!.Axes.Length);
            }

            _glyf = new TrueTypeGlyphs(Table("glyf", required: true), Table("loca", required: true), locaFormat != 0, NumGlyphs, gvar, Coordinates);
        }

        // A font with neither glyf nor CFF carries bitmap or SVG glyphs only (OpenType CBDT, sbix and SVG chapters): every outline is empty.

        int fsSelection = 0;
        if (_tables.TryGetValue(Be.Tag("OS/2"), out ReadOnlyMemory<byte> os2m) && os2m.Length >= 78)
        {
            ReadOnlySpan<byte> os2 = os2m.Span;
            int version = Be.U16(os2, 0);
            WeightClass = Be.U16(os2, 4);
            SubscriptXSize = Be.I16(os2, 10);
            SubscriptYSize = Be.I16(os2, 12);
            SubscriptYOffset = Be.I16(os2, 16);
            SuperscriptXSize = Be.I16(os2, 18);
            SuperscriptYSize = Be.I16(os2, 20);
            SuperscriptYOffset = Be.I16(os2, 24);
            StrikeoutSize = Be.I16(os2, 26);
            StrikeoutPosition = Be.I16(os2, 28);
            fsSelection = Be.U16(os2, 62);
            TypoAscender = Be.I16(os2, 68);
            TypoDescender = Be.I16(os2, 70);
            TypoLineGap = Be.I16(os2, 72);
            WinAscent = Be.U16(os2, 74);
            WinDescent = Be.U16(os2, 76);
            HasOs2Metrics = true;

            if (version >= 2 && os2m.Length >= 90)
            {
                XHeight = Be.I16(os2, 86);
                CapHeight = Be.I16(os2, 88);
            }
        }

        if (Coordinates.Length > 0)
        {
            if (_tables.TryGetValue(Be.Tag("HVAR"), out ReadOnlyMemory<byte> hv))
            {
                _hvar = HvarTable.Create(hv);
            }

            _advanceCache = new int[Math.Max(NumGlyphs, 1)];
            _lsbCache = new int[Math.Max(NumGlyphs, 1)];
            Array.Fill(_advanceCache, int.MinValue);
            Array.Fill(_lsbCache, int.MinValue);
            // The weight axis is the weight of this instance (CSS weights are the same 1 to 1000 scale as usWeightClass).
            int wi = space!.IndexOf(Be.Tag("wght"));
            if (wi >= 0)
            {
                WeightClass = Math.Clamp((int)MathF.Round(UserValues![wi]), 1, 1000);
            }
        }

        UseTypoMetrics = (fsSelection & 0x80) != 0;
        IsItalic = (fsSelection & 1) != 0 || (macStyle & 2) != 0;
        IsBold = (fsSelection & 0x20) != 0 || (macStyle & 1) != 0 || WeightClass >= 600;
        if (Coordinates.Length > 0 && space!.IndexOf(Be.Tag("wght")) >= 0)
        {
            IsBold = WeightClass >= 600;
        }
        if (WeightClass == 0)
        {
            WeightClass = IsBold ? 700 : 400;
        }

        if (_tables.TryGetValue(Be.Tag("post"), out ReadOnlyMemory<byte> post) && post.Length >= 12)
        {
            UnderlinePosition = Be.I16(post.Span, 8);
            UnderlineThickness = Be.I16(post.Span, 10);
        }

        string? family = names.Get(NameTable.TypographicFamily) ?? names.Get(NameTable.Family);
        string? sub = names.Get(NameTable.TypographicSubfamily) ?? names.Get(NameTable.Subfamily);
        FullName = names.Get(NameTable.FullName);
        PostScriptName = names.Get(NameTable.PostScriptName);
        FamilyName = family ?? FullName ?? PostScriptName ?? "Unknown";
        SubfamilyName = sub ?? (IsBold ? (IsItalic ? "Bold Italic" : "Bold") : (IsItalic ? "Italic" : "Regular"));

        // GSUB, GPOS and GDEF with an unusable header are ignored: the font then shapes with plain advances.
        Layout = new OtFace(_tables, NumGlyphs, Coordinates);
        Aat = AatTables.Create(_tables);
        if (_tables.TryGetValue(Be.Tag("kern"), out ReadOnlyMemory<byte> kern))
        {
            _kern = KernTable.Create(kern);
        }

        // Vertical metrics (vhea, vmtx, VORG, VVAR); a font without usable vhea and vmtx has none and gets the fallbacks below.
        _vertical = VerticalMetrics.TryCreate(_tables, NumGlyphs, Coordinates, _shapingWork);

        if (Coordinates.Length > 0 && _tables.TryGetValue(Be.Tag("MVAR"), out ReadOnlyMemory<byte> mv) && MvarTable.Create(mv) is { } mvar)
        {
            ApplyMvar(mvar);
        }
    }

    /// <summary>The glyph program work charged so far for advances and vertical metrics.</summary>
    public long ShapingWork => _shapingWork.Used;

    /// <summary>The path segments of the outlines cached now.</summary>
    public int CachedSegments => Volatile.Read(ref _cachedSegments);

    public int UnitsPerEm { get; }

    /// <summary>The axes and instances of a variable font; null for any other font.</summary>
    public VariationSpace? Space { get; }

    /// <summary>The user-space value of every axis (the defaults for an instance nobody set); null when the font is not variable.</summary>
    public float[]? UserValues { get; }

    /// <summary>The normalized coordinates of this instance; empty at the default instance, whose data is read exactly as for a font without variations.</summary>
    public float[] Coordinates { get; } = [];

    public int NumGlyphs { get; }

    public int XMin { get; }

    public int YMin { get; }

    public int XMax { get; }

    public int YMax { get; }

    public int Ascender { get; private set; }

    public int Descender { get; private set; }

    public int LineGap { get; private set; }

    public int TypoAscender { get; private set; }

    public int TypoDescender { get; private set; }

    public int TypoLineGap { get; private set; }

    public int WinAscent { get; private set; }

    public int WinDescent { get; private set; }

    public bool HasOs2Metrics { get; }

    public bool UseTypoMetrics { get; }

    public int WeightClass { get; private set; }

    public bool IsItalic { get; }

    public bool IsBold { get; private set; }

    public int UnderlinePosition { get; private set; }

    public int UnderlineThickness { get; private set; }

    public int StrikeoutPosition { get; private set; }

    // OS/2 subscript and superscript recommendations, in font units (0 when the font has no OS/2 table).
    public int SubscriptXSize { get; private set; }

    public int SubscriptYSize { get; private set; }

    public int SubscriptYOffset { get; private set; }

    public int SuperscriptXSize { get; private set; }

    public int SuperscriptYSize { get; private set; }

    public int SuperscriptYOffset { get; private set; }

    public int StrikeoutSize { get; private set; }

    public int XHeight { get; private set; }

    public int CapHeight { get; private set; }

    public string FamilyName { get; }

    public string SubfamilyName { get; }

    public string? FullName { get; }

    public string? PostScriptName { get; }

    public bool IsCff => _cff is not null;

    public bool HasOutlines => _cff is not null || _glyf is not null;

    /// <summary>GSUB, GPOS and GDEF, with the shape plans built from them.</summary>
    public OtFace Layout { get; }

    /// <summary>The AAT tables, when the face has a readable <c>morx</c> table and so is shaped through it.</summary>
    public AatTables? Aat { get; }

    /// <summary>Whether the font has a legacy <c>kern</c> table. It is used only where GPOS has no kern feature.</summary>
    public bool HasLegacyKerning => _kern is not null;

    /// <summary>The legacy <c>kern</c> table's adjustment for a pair, in font units.</summary>
    public int GetLegacyKerning(int left, int right) => _kern is null ? 0 : _kern.Get(left, right);

    public static FontData Create(Dictionary<uint, ReadOnlyMemory<byte>> tables)
    {
        ReadOnlyMemory<byte> name = tables.TryGetValue(Be.Tag("name"), out ReadOnlyMemory<byte> n) ? n : default;
        var names = new NameReader(name);

        // The face's own names first: the names of axes and instances share the same budget.
        foreach (int id in (ReadOnlySpan<int>)[NameTable.TypographicFamily, NameTable.Family, NameTable.TypographicSubfamily, NameTable.Subfamily, NameTable.FullName, NameTable.PostScriptName])
        {
            names.Get(id);
        }

        return new FontData(tables, names, VariationSpace.Create(tables, names), null, null);
    }

    /// <summary>The same font at other axis values: shares the tables, has its own caches. Returns this when the values give the default instance.</summary>
    public FontData WithUserValues(float[] user)
    {
        var set = new bool[user.Length];
        Array.Fill(set, true);
        float[] coords = Space!.Normalize(user, set);
        if (!Array.Exists(coords, c => c != 0))
        {
            return Coordinates.Length == 0 && Equals(user, UserValues) ? this : new FontData(_tables, _names, Space, null, user);
        }

        return new FontData(_tables, _names, Space, coords, user);
    }

    private static float[] DefaultUserValues(VariationSpace space)
    {
        var v = new float[space.Axes.Length];
        for (int i = 0; i < v.Length; i++)
        {
            v[i] = space.Axes[i].Default;
        }

        return v;
    }

    private static bool Equals(float[] a, float[]? b) => b is not null && a.AsSpan().SequenceEqual(b);

    // MVAR (OpenType 1.9): font-wide metric deltas, in font units.
    private void ApplyMvar(MvarTable m)
    {
        ReadOnlySpan<float> c = Coordinates;
        // hasc, hdsc and hlgp are the horizontal ascender, descender and line gap, tied in the specification to the OS/2
        // typographic values. Fonts keep the same numbers in hhea, and FontMetrics reads either pair (fsSelection bit 7), so the
        // deltas apply to both. MVAR has no separate tags for the typographic values.
        int hasc = m.Delta("hasc", c);
        int hdsc = m.Delta("hdsc", c);
        int hlgp = m.Delta("hlgp", c);
        Ascender += hasc;
        Descender += hdsc;
        LineGap += hlgp;
        TypoAscender += hasc;
        TypoDescender += hdsc;
        TypoLineGap += hlgp;
        WinAscent += m.Delta("hcla", c);
        WinDescent += m.Delta("hcld", c);
        XHeight += m.Delta("xhgt", c);
        CapHeight += m.Delta("cpht", c);
        UnderlinePosition += m.Delta("undo", c);
        UnderlineThickness += m.Delta("unds", c);
        StrikeoutPosition += m.Delta("stro", c);
        StrikeoutSize += m.Delta("strs", c);
        SubscriptXSize += m.Delta("sbxs", c);
        SubscriptYSize += m.Delta("sbys", c);
        SubscriptYOffset += m.Delta("sbyo", c);
        SuperscriptXSize += m.Delta("spxs", c);
        SuperscriptYSize += m.Delta("spys", c);
        SuperscriptYOffset += m.Delta("spyo", c);
    }

    /// <summary>The raw bytes of a table; false when the font has none.</summary>
    public bool TryGetTable(uint tag, out ReadOnlyMemory<byte> table) => _tables.TryGetValue(tag, out table);

    /// <summary>The glyph for a code point; 0 (.notdef) when the font lacks it.</summary>
    public int GetGlyphIndex(int codePoint)
    {
        // Latin-1 is nearly all of what a user interface sets; its glyphs are remembered (stored plus one, so zero means not looked up
        // yet). A racing thread writes the same value, and an int write is atomic.
        if ((uint)codePoint < (uint)LatinCache)
        {
            int[] cache = _latinGlyphs ??= new int[LatinCache];
            int glyph = cache[codePoint] - 1;
            if (glyph < 0)
            {
                glyph = _cmap.Lookup(codePoint);
                cache[codePoint] = glyph + 1;
            }

            return glyph;
        }

        return _cmap.Lookup(codePoint);
    }

    private const int LatinCache = 256;
    private int[]? _latinGlyphs;

    /// <summary>Advance width in font units.</summary>
    public int GetAdvance(int glyph)
    {
        int i = Math.Min(Math.Max(glyph, 0), _numHMetrics - 1);
        int baseAdvance = Be.U16(_hmtx.Span, 4 * i);
        if (_advanceCache is null || (uint)glyph >= (uint)_advanceCache.Length)
        {
            return baseAdvance;
        }

        int cached = _advanceCache[glyph];
        if (cached == int.MinValue)
        {
            if (!_shapingWork.HasRoom)
            {
                return baseAdvance;
            }

            cached = baseAdvance + AdvanceDelta(glyph);
            _advanceCache[glyph] = cached;
        }

        return cached;
    }

    // HVAR when the font has it, else the change of the phantom points in gvar (OpenType 1.9, "HVAR" and "gvar").
    private int AdvanceDelta(int glyph)
    {
        float delta = 0;
        if (_hvar is not null)
        {
            delta = _hvar.AdvanceDelta(glyph, Coordinates, _shapingWork);
        }
        else if (_glyf is not null)
        {
            try
            {
                if (_glyf.TryGetPhantomMetrics(glyph, _shapingWork, out float adv, out _, out _, out _))
                {
                    delta = adv;
                }
            }
            catch (FontFormatException)
            {
                // Damaged variation data leaves the default advance.
            }
        }

        return ItemVariationStore.RoundHalfUp(delta);
    }

    /// <summary>Whether the font has vertical metrics: usable <c>vhea</c> and <c>vmtx</c> tables.</summary>
    public bool HasVerticalMetrics => _vertical is not null;

    /// <summary>Looks up a baseline in the horizontal axis of the <c>BASE</c> table, reading the table on the first call.</summary>
    public bool TryGetBaseline(uint baselineTag, uint scriptTag, out int units)
    {
        if (!_baseRead)
        {
            // Racing readers build the same value, so no lock is needed.
            _base = _tables.TryGetValue(Be.Tag("BASE"), out ReadOnlyMemory<byte> t) ? BaseTable.TryCreate(t) : null;
            _baseRead = true;
        }

        if (_base is null)
        {
            units = 0;
            return false;
        }

        return _base.TryGetBaseline(baselineTag, scriptTag, out units);
    }

    /// <summary>
    /// The ascent and descent the line is measured with: the OS/2 typographic values when the font asks for them (fsSelection bit 7) or
    /// has no usable <c>hhea</c> ones, else <c>hhea</c>. The descent is negative below the baseline.
    /// </summary>
    public int LineAscender => HasOs2Metrics && (UseTypoMetrics || (Ascender == 0 && Descender == 0)) ? TypoAscender : Ascender;

    /// <summary>See <see cref="LineAscender"/>.</summary>
    public int LineDescender => HasOs2Metrics && (UseTypoMetrics || (Ascender == 0 && Descender == 0)) ? TypoDescender : Descender;

    /// <summary>
    /// The advance height of a glyph in a vertical column, in font units: <c>vmtx</c> (with <c>VVAR</c> at a varied instance), or for a
    /// font without vertical metrics the line's ascent plus descent (the same for every glyph; the units per em when that is not positive).
    /// </summary>
    public int GetVerticalAdvance(int glyph)
    {
        if (_vertical is not null)
        {
            return _vertical.GetAdvance(glyph);
        }

        int h = LineAscender - LineDescender;
        return h > 0 ? h : UnitsPerEm;
    }

    /// <summary>The x of the vertical origin, in font units from the glyph's own origin: half the horizontal advance, which centers the glyph in the column.</summary>
    public int GetVerticalOriginX(int glyph) => GetAdvance(glyph) >> 1;

    /// <summary>
    /// The y of the vertical origin, in font units above the glyph's own origin: how far the top of the glyph's cell lies above its
    /// baseline. From <c>VORG</c> when the font has it, else the top side bearing plus the glyph's top (OpenType, <c>vmtx</c>); for a
    /// font without vertical metrics the line's ascent.
    /// </summary>
    public int GetVerticalOriginY(int glyph)
    {
        if (_vertical is null)
        {
            return LineAscender;
        }

        if (_vertical.TryGetOriginY(glyph, out int y))
        {
            return y;
        }

        return _vertical.GetTopSideBearing(glyph) + OutlineTop(glyph);
    }

    // The highest point of a glyph's control box, worked out once per glyph and within the shaping budget: a vertical run asks for
    // it at every occurrence.
    private int OutlineTop(int glyph)
    {
        int[]? tops = _outlineTops;
        if (tops is null)
        {
            tops = new int[65536];
            Array.Fill(tops, int.MinValue);
            tops = Interlocked.CompareExchange(ref _outlineTops, tops, null) ?? tops;
        }

        if ((uint)glyph < (uint)tops.Length && tops[glyph] != int.MinValue)
        {
            return tops[glyph];
        }

        if (!_shapingWork.HasRoom)
        {
            return 0;
        }

        GlyphOutline outline = OutlineOrEmpty(glyph, _shapingWork);
        int top = outline.IsEmpty ? 0 : ItemVariationStore.RoundHalfUp(outline.ControlBox().MaxY);
        if ((uint)glyph < (uint)tops.Length)
        {
            tops[glyph] = top;
        }

        return top;
    }

    private System.Collections.Concurrent.ConcurrentDictionary<int, (int XMin, int YMin, int XMax, int YMax)>? _controlBoxes;

    /// <summary>
    /// A glyph's box in whole font units (all zero for a glyph that draws nothing), for placing marks in a font with no positioning.
    /// A TrueType glyph's is the one its header declares, set at the left side bearing; a CFF or varied glyph's is its control box,
    /// worked out once per glyph and within the shaping budget. False when the font has no outlines, or the budget is spent.
    /// </summary>
    public bool TryGetControlBox(int glyph, out (int XMin, int YMin, int XMax, int YMax) box)
    {
        box = default;
        if (_cff is null && _glyf is null)
        {
            return false;
        }

        if ((uint)glyph >= (uint)NumGlyphs)
        {
            return true;
        }

        if (_cff is null && !Coordinates.AsSpan().ContainsAnyExcept(0))
        {
            if (_glyf!.TryGetHeaderBox(glyph, out box))
            {
                int lsb = BaseLeftSideBearing(glyph);
                box = (lsb, box.YMin, lsb + box.XMax - box.XMin, box.YMax);
            }

            return true;
        }

        var boxes = _controlBoxes ?? Interlocked.CompareExchange(ref _controlBoxes, new(), null) ?? _controlBoxes;
        if (boxes.TryGetValue(glyph, out box))
        {
            return true;
        }

        if (!_shapingWork.HasRoom)
        {
            return false;
        }

        GlyphOutline outline = OutlineOrEmpty(glyph, _shapingWork);
        if (!outline.IsEmpty)
        {
            var b = outline.ControlBox();
            box = (Units(b.MinX), Units(b.MinY), Units(b.MaxX), Units(b.MaxY));
        }

        boxes[glyph] = box;
        return true;

        // Far past any real glyph, and small enough that the sum of a few boxes cannot overflow; mark placement bounds its stacks.
        static int Units(float v) => ItemVariationStore.RoundHalfUp(Math.Clamp(v, -1_000_000f, 1_000_000f));
    }

    /// <summary>Left side bearing in font units.</summary>
    public int GetLeftSideBearing(int glyph)
    {
        int lsb = BaseLeftSideBearing(glyph);
        if (_lsbCache is null || (uint)glyph >= (uint)_lsbCache.Length)
        {
            return lsb;
        }

        int cached = _lsbCache[glyph];
        if (cached == int.MinValue)
        {
            if (!_bearingWork.HasRoom)
            {
                return lsb;
            }

            cached = lsb + LsbDelta(glyph, lsb);
            _lsbCache[glyph] = cached;
        }

        return cached;
    }

    private int LsbDelta(int glyph, int lsb)
    {
        float? d = _hvar?.LsbDelta(glyph, Coordinates, _bearingWork);
        if (d is not null)
        {
            return ItemVariationStore.RoundHalfUp(d.Value);
        }

        if (_glyf is null)
        {
            return 0;
        }

        // No LSB mapping: the left bearing is the glyph's smallest x less the left phantom point, which sits at xMin - lsb.
        try
        {
            if (_glyf.TryGetPhantomMetrics(glyph, _bearingWork, out _, out float origin, out float minX, out int headerXMin))
            {
                return ItemVariationStore.RoundHalfUp(minX - headerXMin - origin);
            }
        }
        catch (FontFormatException)
        {
            // Damaged variation data leaves the default bearing.
        }

        return 0;
    }

    private int BaseLeftSideBearing(int glyph)
    {
        ReadOnlySpan<byte> h = _hmtx.Span;
        if (glyph < _numHMetrics)
        {
            return Be.I16(h, (4 * Math.Max(glyph, 0)) + 2);
        }

        int o = (4 * _numHMetrics) + (2 * (glyph - _numHMetrics));
        return o + 2 <= h.Length ? Be.I16(h, o) : 0;
    }

    /// <summary>The unhinted outline in font units, y up. Cached; shared between callers, so treat as read-only.</summary>
    public GlyphOutline GetOutline(int glyph)
    {
        if (_outlines.TryGetValue(glyph, out GlyphOutline? o))
        {
            return o;
        }

        if (_badOutlines.TryGetValue(glyph, out string? why))
        {
            throw new FontFormatException(why);
        }

        return LoadOutline(glyph, null);
    }

    /// <summary>The cached outline, or the empty outline for an id out of range, a font without outlines (bitmap-only) or a damaged glyph.</summary>
    public GlyphOutline GetOutlineOrEmpty(int glyph) => OutlineOrEmpty(glyph, null);

    private GlyphOutline OutlineOrEmpty(int glyph, GlyphBudget? budget)
    {
        if (glyph < 0 || (_cff is null && _glyf is null))
        {
            return GlyphOutline.Empty;
        }

        if (_outlines.TryGetValue(glyph, out GlyphOutline? o))
        {
            return o;
        }

        if (_badOutlines.ContainsKey(glyph))
        {
            return GlyphOutline.Empty;
        }

        try
        {
            return LoadOutline(glyph, budget);
        }
        catch (FontFormatException)
        {
            return GlyphOutline.Empty;
        }
    }

    private GlyphOutline LoadOutline(int glyph, GlyphBudget? budget)
    {
        GlyphOutline o;
        try
        {
            o = _cff is not null ? _cff.Load(glyph, budget) : _glyf is not null ? _glyf.Load(glyph, budget) : GlyphOutline.Empty;
        }
        catch (FontFormatException e)
        {
            // Running a damaged glyph to its limit is costly; do it once.
            if ((uint)glyph <= 0xFFFF)
            {
                _badOutlines[glyph] = e.Message;
            }

            throw;
        }

        if (_outlines.Count >= MaxCachedOutlines || Volatile.Read(ref _cachedSegments) + o.Verbs.Length > MaxCachedSegments)
        {
            _outlines.Clear();
            Volatile.Write(ref _cachedSegments, 0);
        }

        if (_outlines.TryAdd(glyph, o))
        {
            Interlocked.Add(ref _cachedSegments, o.Verbs.Length);
        }

        return o;
    }

    /// <summary>The pair adjustment GPOS <c>kern</c> (or the legacy <c>kern</c> table) gives for two adjacent glyphs, in font units. Cached.</summary>
    public int GetKerning(int left, int right)
    {
        // Pair lookups walk coverage tables and class definitions; text repeats the same pairs, so remember them.
        uint key = ((uint)left << 16) | (uint)(right & 0xFFFF);
        if (_kerning.TryGetValue(key, out int cached))
        {
            return cached;
        }

        int value = TextShaper.PairKerning(this, left, right);
        if (_kerning.Count >= MaxCachedKerningPairs)
        {
            _kerning.Clear();
        }

        _kerning[key] = value;
        return value;
    }

    private ReadOnlyMemory<byte> Table(string tag, bool required)
    {
        if (_tables.TryGetValue(Be.Tag(tag), out ReadOnlyMemory<byte> t))
        {
            return t;
        }

        if (required)
        {
            throw new FontFormatException($"The font has no '{tag}' table.");
        }

        return default;
    }
}
