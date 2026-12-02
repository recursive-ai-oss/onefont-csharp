using OneFont.Building;

namespace OneFont;

/// <summary>
/// Builds an OpenType font with CFF outlines from glyph outlines, advances and a caller-supplied mapping from text to glyphs. It is meant
/// for fonts that carry the glyphs of another document format (a PDF's fonts on a web page, for example): the glyph shapes, the advances and
/// the text each glyph stands for all come from the caller, and the result is a font a browser, <see cref="FontFace.Load"/> or any other
/// OpenType reader opens.
/// </summary>
/// <remarks>
/// <para>
/// Outlines are stored as Type 2 charstrings. Cubic segments are stored exactly (to 1/65536 font unit); quadratic segments are raised to
/// cubics, which is also exact. Coordinates must lie within ±16383 font units. The font is CID-keyed with CIDs equal to glyph ids, has no
/// hinting and no glyph names, and its tables are written in a fixed order with fixed header dates, so the same calls give the same bytes.
/// </para>
/// <para>
/// <b>Text to glyphs.</b> <see cref="Map"/> gives a code point one glyph (the <c>cmap</c>, covering the whole Unicode range).
/// <see cref="MapSequence"/> gives a run of code points one glyph through a GSUB ligature lookup registered under the features
/// <c>ccmp</c> (glyph composition, applied by every shaping engine before any other step) and <c>rlig</c> (required ligatures). Unlike
/// <c>liga</c> and <c>clig</c>, neither can be switched off by <c>font-variant-ligatures: none</c>, and CSS <c>letter-spacing</c> does not
/// suppress them (it only suppresses optional ligatures), so text copied from a page that uses the font keeps its original clusters.
/// The lookup is registered for the default script, which every script falls back to. Every code point in a sequence needs a glyph in the
/// <c>cmap</c> for the browser to reach the lookup; a component left unmapped when <see cref="Build"/> runs is mapped to a shared empty glyph with no advance.
/// </para>
/// <para>Advances are exactly the integers given. Choose <c>unitsPerEm</c> large enough for the precision needed (a PDF's 1000-unit widths fit 1000).</para>
/// </remarks>
public sealed class FontBuilder
{
    private const int MaxGlyphs = 65535;
    private const int MaxSequenceLength = 255;
    private const uint FixedDate = 3_660_681_600;

    private readonly List<GlyphEntry> _glyphs = [new GlyphEntry(GlyphOutline.Empty, 0)];
    private readonly SortedDictionary<int, int> _cmap = [];
    private readonly Dictionary<string, (int[] Cps, int Glyph)> _sequences = new(StringComparer.Ordinal);
    private readonly int _unitsPerEm;
    private int? _ascent;
    private int? _descent;
    private int _lineGap;

    /// <summary>Starts a font with an empty <c>.notdef</c> glyph (glyph 0) whose advance is half an em.</summary>
    /// <param name="unitsPerEm">Design units per em, 16 to 16384. Outline coordinates and advances are in these units.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="unitsPerEm"/> is outside 16 to 16384.</exception>
    public FontBuilder(int unitsPerEm)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(unitsPerEm, 16);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(unitsPerEm, 16384);
        _unitsPerEm = unitsPerEm;
        _glyphs[0] = new GlyphEntry(GlyphOutline.Empty, unitsPerEm / 2);
    }

    /// <summary>Gets the design units per em.</summary>
    public int UnitsPerEm => _unitsPerEm;

    /// <summary>Gets or sets the family name (name id 1). Default <c>"Font"</c>.</summary>
    public string FamilyName { get; set; } = "Font";

    /// <summary>Gets or sets the style name (name id 2), such as <c>"Regular"</c> or <c>"Bold Italic"</c>. Default <c>"Regular"</c>.</summary>
    public string StyleName { get; set; } = "Regular";

    /// <summary>Gets or sets the weight class, 1 to 1000 (400 regular, 700 bold). Default 400.</summary>
    public int Weight { get; set; } = 400;

    /// <summary>Gets or sets whether the font is italic. Default <see langword="false"/>.</summary>
    public bool IsItalic { get; set; }

    /// <summary>Gets or sets the distance from the baseline to the top of a line, in font units (positive). Default 80% of the em.</summary>
    public int Ascent
    {
        get => _ascent ?? (_unitsPerEm * 4 / 5);
        set => _ascent = value;
    }

    /// <summary>Gets or sets the distance from the baseline to the bottom of a line, in font units, as a negative number (or zero). Default −20% of the em.</summary>
    public int Descent
    {
        get => _descent ?? -(_unitsPerEm / 5);
        set => _descent = value;
    }

    /// <summary>Gets or sets the extra spacing between lines, in font units. Default 0.</summary>
    public int LineGap
    {
        get => _lineGap;
        set => _lineGap = value;
    }

    /// <summary>Gets the number of glyphs so far, including <c>.notdef</c>.</summary>
    public int GlyphCount => _glyphs.Count;

    /// <summary>Replaces glyph 0, <c>.notdef</c>, which a browser shows for a character the font does not map.</summary>
    /// <param name="outline">The shape, or <see langword="null"/> for an empty one.</param>
    /// <param name="advance">The advance width in font units, 0 to 65535.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="advance"/> is out of range.</exception>
    public void SetNotdef(GlyphOutline? outline, int advance)
    {
        CheckAdvance(advance);
        CheckOutline(outline);
        _glyphs[0] = new GlyphEntry(outline ?? GlyphOutline.Empty, advance);
    }

    /// <summary>Adds a glyph.</summary>
    /// <param name="outline">The shape in font units with y up (cubic and quadratic segments, any number of figures), or <see langword="null"/> for a blank glyph such as a space.</param>
    /// <param name="advance">The advance width in font units, 0 to 65535.</param>
    /// <returns>The glyph id, counting up from 1.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="advance"/> is out of range.</exception>
    /// <exception cref="ArgumentException">The outline has a coordinate outside ±16383 font units.</exception>
    /// <exception cref="InvalidOperationException">The font already has 65535 glyphs.</exception>
    public int AddGlyph(GlyphOutline? outline, int advance)
    {
        CheckAdvance(advance);
        CheckOutline(outline);
        if (_glyphs.Count >= MaxGlyphs)
        {
            throw new InvalidOperationException("An OpenType font holds at most 65535 glyphs.");
        }

        _glyphs.Add(new GlyphEntry(outline ?? GlyphOutline.Empty, advance));
        return _glyphs.Count - 1;
    }

    /// <summary>Maps a code point to a glyph. A later call for the same code point replaces the earlier one.</summary>
    /// <param name="codePoint">A Unicode scalar value, U+0000 to U+10FFFF without surrogates and without U+FFFF.</param>
    /// <param name="glyph">A glyph id returned by <see cref="AddGlyph"/>; 0 removes the mapping.</param>
    /// <exception cref="ArgumentOutOfRangeException">The code point or glyph id is out of range.</exception>
    public void Map(int codePoint, int glyph)
    {
        CheckCodePoint(codePoint);
        CheckGlyph(glyph);
        if (glyph == 0)
        {
            _cmap.Remove(codePoint);
        }
        else
        {
            _cmap[codePoint] = glyph;
        }
    }

    /// <summary>
    /// Makes a run of two or more code points display as one glyph, through a ligature lookup the browser applies by default and cannot be
    /// told to skip (see the remarks of the class). A later call for the same sequence replaces the earlier one.
    /// </summary>
    /// <param name="codePoints">The code points, at least 2 and at most 255, each valid for <see cref="Map"/>.</param>
    /// <param name="glyph">The glyph shown for the whole run, a glyph id returned by <see cref="AddGlyph"/> (not 0).</param>
    /// <exception cref="ArgumentException">The sequence is shorter than 2 or longer than 255.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A code point or the glyph id is out of range.</exception>
    public void MapSequence(ReadOnlySpan<int> codePoints, int glyph)
    {
        if (codePoints.Length < 2 || codePoints.Length > MaxSequenceLength)
        {
            throw new ArgumentException("A sequence has 2 to 255 code points; use Map for a single code point.", nameof(codePoints));
        }

        foreach (int cp in codePoints)
        {
            CheckCodePoint(cp);
        }

        CheckGlyph(glyph);
        if (glyph == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(glyph), "A sequence needs a real glyph.");
        }

        int[] cps = codePoints.ToArray();
        _sequences[string.Join(',', cps)] = (cps, glyph);
    }

    /// <summary>
    /// Gives a glyph vertical metrics for vertical writing (<c>vhea</c>, <c>vmtx</c> and <c>VORG</c>). Once any glyph has them, every glyph
    /// gets a vertical advance; those not set use the em box (advance <c>Ascent − Descent</c>, origin at the ascent).
    /// </summary>
    /// <param name="glyph">The glyph id.</param>
    /// <param name="advanceHeight">The vertical advance in font units, 0 to 65535.</param>
    /// <param name="originY">The y coordinate of the vertical origin, in font units above the baseline: the point that sits on the vertical pen position.</param>
    /// <exception cref="ArgumentOutOfRangeException">An argument is out of range.</exception>
    public void SetVerticalMetrics(int glyph, int advanceHeight, int originY)
    {
        CheckGlyph(glyph);
        CheckAdvance(advanceHeight);
        ArgumentOutOfRangeException.ThrowIfLessThan(originY, short.MinValue);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(originY, short.MaxValue);
        _glyphs[glyph] = _glyphs[glyph] with { Vertical = (advanceHeight, originY) };
    }

    /// <summary>Builds the font file (an OpenType font with CFF outlines, sfnt version <c>OTTO</c>).</summary>
    /// <returns>The font bytes; the same builder state gives the same bytes.</returns>
    /// <exception cref="InvalidOperationException">A table does not fit its format (for example thousands of ligature sequences starting with one glyph).</exception>
    public byte[] Build()
    {
        int ascent = Ascent, descent = Descent;
        CheckRange(ascent, nameof(Ascent));
        CheckRange(descent, nameof(Descent));
        CheckRange(_lineGap, nameof(LineGap));

        // Components of sequences that nothing maps yet get a shared empty glyph, so a browser finds a glyph to feed the ligature lookup.
        var cmap = new SortedDictionary<int, int>(_cmap);
        int blank = -1;
        var glyphs = new List<GlyphEntry>(_glyphs);
        foreach ((int[] cps, int _) in _sequences.Values)
        {
            foreach (int cp in cps)
            {
                if (!cmap.ContainsKey(cp))
                {
                    if (blank < 0)
                    {
                        if (glyphs.Count >= MaxGlyphs)
                        {
                            throw new InvalidOperationException("An OpenType font holds at most 65535 glyphs.");
                        }

                        glyphs.Add(new GlyphEntry(GlyphOutline.Empty, 0));
                        blank = glyphs.Count - 1;
                    }

                    cmap[cp] = blank;
                }
            }
        }

        int n = glyphs.Count;

        // Glyph boxes and metrics.
        var lsb = new int[n];
        int xMin = int.MaxValue, yMin = int.MaxValue, xMax = int.MinValue, yMax = int.MinValue;
        var boxes = new (int X0, int Y0, int X1, int Y1)[n];
        bool anyInk = false;
        long advanceSum = 0;
        int advanceMax = 0, minLsb = int.MaxValue, minRsb = int.MaxValue, maxExtent = int.MinValue;
        for (int i = 0; i < n; i++)
        {
            GlyphOutline o = glyphs[i].Outline;
            int adv = glyphs[i].Advance;
            advanceSum += adv;
            advanceMax = Math.Max(advanceMax, adv);
            if (o.IsEmpty)
            {
                continue;
            }

            (float fx0, float fy0, float fx1, float fy1) = o.TightBox();
            int x0 = (int)Math.Floor(fx0), y0 = (int)Math.Floor(fy0), x1 = (int)Math.Ceiling(fx1), y1 = (int)Math.Ceiling(fy1);
            if (x0 < short.MinValue || y0 < short.MinValue || x1 > short.MaxValue || y1 > short.MaxValue)
            {
                throw new ArgumentException("A glyph lies outside the range a font can store.");
            }

            boxes[i] = (x0, y0, x1, y1);
            lsb[i] = x0;
            anyInk = true;
            xMin = Math.Min(xMin, x0);
            yMin = Math.Min(yMin, y0);
            xMax = Math.Max(xMax, x1);
            yMax = Math.Max(yMax, y1);
            minLsb = Math.Min(minLsb, x0);
            minRsb = Math.Min(minRsb, adv - x1);
            maxExtent = Math.Max(maxExtent, x1);
        }

        if (!anyInk)
        {
            xMin = yMin = xMax = yMax = 0;
            minLsb = minRsb = maxExtent = 0;
        }

        // Outlines.
        int defaultWidth = ModeAdvance(glyphs);
        var charStrings = new List<byte[]>(n);
        for (int i = 0; i < n; i++)
        {
            charStrings.Add(CffWriter.CharString(glyphs[i].Outline, glyphs[i].Advance, defaultWidth, defaultWidth));
        }

        string psName = TableWriters.PostScriptName(FamilyName + "-" + StyleName);
        var tables = new SortedDictionary<uint, byte[]>
        {
            [SfntWriter.Tag("CFF ")] = CffWriter.BuildCidKeyed(psName, charStrings, xMin, yMin, xMax, yMax, defaultWidth, defaultWidth),
            [SfntWriter.Tag("cmap")] = TableWriters.Cmap(cmap),
        };

        // head
        var head = new ByteWriter(54);
        head.U32(0x00010000);
        head.U32(0x00010000);
        head.U32(0);
        head.U32(0x5F0F3CF5);
        head.U16(1);
        head.U16(_unitsPerEm);
        head.U32(0);
        head.U32(FixedDate);
        head.U32(0);
        head.U32(FixedDate); // created and modified: a fixed date (2020-01-01), so output is reproducible
        head.I16(xMin);
        head.I16(yMin);
        head.I16(xMax);
        head.I16(yMax);
        int macStyle = (Weight >= 600 ? 1 : 0) | (IsItalic ? 2 : 0);
        head.U16(macStyle);
        head.U16(8);
        head.I16(2);
        head.I16(0);
        head.I16(0);
        tables[SfntWriter.Tag("head")] = head.ToArray();

        // hhea and hmtx
        var hhea = new ByteWriter(36);
        hhea.U32(0x00010000);
        hhea.I16(ascent);
        hhea.I16(descent);
        hhea.I16(_lineGap);
        hhea.U16(advanceMax);
        hhea.I16(minLsb);
        hhea.I16(minRsb);
        hhea.I16(maxExtent);
        hhea.I16(1);
        hhea.I16(0);
        hhea.I16(0);
        hhea.Zeros(8);
        hhea.I16(0);
        hhea.U16(n);
        tables[SfntWriter.Tag("hhea")] = hhea.ToArray();

        var hmtx = new ByteWriter(4 * n);
        for (int i = 0; i < n; i++)
        {
            hmtx.U16(glyphs[i].Advance);
            hmtx.I16(lsb[i]);
        }

        tables[SfntWriter.Tag("hmtx")] = hmtx.ToArray();

        var maxp = new ByteWriter(6);
        maxp.U32(0x00005000);
        maxp.U16(n);
        tables[SfntWriter.Tag("maxp")] = maxp.ToArray();

        // OS/2 version 4
        int maxContext = 1;
        foreach ((int[] cps, int _) in _sequences.Values)
        {
            maxContext = Math.Max(maxContext, cps.Length);
        }

        int first = cmap.Count > 0 ? Math.Min(cmap.Keys.First(), 0xFFFF) : 0;
        int last = 0;
        foreach (int cp in cmap.Keys)
        {
            if (cp <= 0xFFFF)
            {
                last = cp;
            }
            else
            {
                last = 0xFFFF;
                break;
            }
        }

        int fsSelection = 0x80 | (IsItalic ? 1 : 0) | (Weight >= 600 ? 0x20 : 0);
        if (!IsItalic && Weight < 600)
        {
            fsSelection |= 0x40;
        }

        var os2 = new ByteWriter(96);
        os2.U16(4);
        os2.I16((int)(advanceSum / n));
        os2.U16(Math.Clamp(Weight, 1, 1000));
        os2.U16(5);
        os2.U16(0);
        int sub = _unitsPerEm * 65 / 100;
        os2.I16(sub);
        os2.I16(sub);
        os2.I16(0);
        os2.I16(_unitsPerEm * 14 / 100);
        os2.I16(sub);
        os2.I16(sub);
        os2.I16(0);
        os2.I16(_unitsPerEm * 48 / 100);
        os2.I16(_unitsPerEm * 5 / 100);
        os2.I16(_unitsPerEm * 26 / 100);
        os2.I16(0);
        os2.Zeros(10);
        os2.Zeros(16);
        os2.Tag("    ");
        os2.U16(fsSelection);
        os2.U16(first);
        os2.U16(last);
        os2.I16(ascent);
        os2.I16(descent);
        os2.I16(_lineGap);
        os2.U16(Math.Max(ascent, Math.Max(yMax, 0)));
        os2.U16(Math.Max(-descent, Math.Max(-yMin, 0)));
        os2.U32(1);
        os2.U32(0);
        os2.I16(0);
        os2.I16(0);
        os2.U16(0);
        os2.U16(0x20);
        os2.U16(maxContext);
        tables[SfntWriter.Tag("OS/2")] = os2.ToArray();

        var names = new SortedDictionary<int, string>
        {
            [1] = FamilyName,
            [2] = StyleName,
            [3] = FamilyName + ";" + StyleName,
            [4] = FamilyName + " " + StyleName,
            [5] = "Version 1.000",
            [6] = psName,
        };
        tables[SfntWriter.Tag("name")] = TableWriters.Name(names);
        tables[SfntWriter.Tag("post")] = TableWriters.Post(-(_unitsPerEm / 10), _unitsPerEm / 20, false);

        if (_sequences.Count > 0)
        {
            var seqs = new List<(int[] Components, int Ligature)>(_sequences.Count);
            foreach (string key in _sequences.Keys.Order(StringComparer.Ordinal))
            {
                (int[] cps, int glyph) = _sequences[key];
                var comps = new int[cps.Length];
                for (int i = 0; i < cps.Length; i++)
                {
                    comps[i] = cmap[cps[i]];
                }

                seqs.Add((comps, glyph));
            }

            tables[SfntWriter.Tag("GSUB")] = TableWriters.Gsub(seqs);
        }

        bool anyVertical = false;
        foreach (GlyphEntry g in glyphs)
        {
            anyVertical |= g.Vertical is not null;
        }

        if (anyVertical)
        {
            AddVertical(tables, glyphs, boxes, ascent, descent);
        }

        return SfntWriter.Build(SfntWriter.CffVersion, tables);
    }

    private void AddVertical(SortedDictionary<uint, byte[]> tables, List<GlyphEntry> glyphs, (int X0, int Y0, int X1, int Y1)[] boxes, int ascent, int descent)
    {
        int n = glyphs.Count;
        var vmtx = new ByteWriter(4 * n);
        var vorg = new List<(int Glyph, int Origin)>();
        int advMax = 0, minTsb = int.MaxValue, minBsb = int.MaxValue, maxExtent = int.MinValue;
        for (int i = 0; i < n; i++)
        {
            (int adv, int originY) = glyphs[i].Vertical ?? (ascent - descent, ascent);
            if (adv > 0xFFFF || adv < 0)
            {
                throw new InvalidOperationException("The default vertical advance does not fit 16 bits.");
            }

            bool ink = !glyphs[i].Outline.IsEmpty;
            int tsb = ink ? originY - boxes[i].Y1 : 0;
            if (tsb < short.MinValue || tsb > short.MaxValue)
            {
                throw new ArgumentException("A vertical origin lies too far from its glyph.");
            }

            vmtx.U16(adv);
            vmtx.I16(tsb);
            advMax = Math.Max(advMax, adv);
            if (ink)
            {
                minTsb = Math.Min(minTsb, tsb);
                minBsb = Math.Min(minBsb, adv - (originY - boxes[i].Y0));
                maxExtent = Math.Max(maxExtent, originY - boxes[i].Y0);
            }

            if (originY != ascent)
            {
                vorg.Add((i, originY));
            }
        }

        if (minTsb == int.MaxValue)
        {
            minTsb = minBsb = maxExtent = 0;
        }

        var vhea = new ByteWriter(36);
        vhea.U32(0x00011000);
        vhea.I16(_unitsPerEm / 2);
        vhea.I16(-(_unitsPerEm / 2));
        vhea.I16(0);
        vhea.U16(advMax);
        vhea.I16(minTsb);
        vhea.I16(Math.Clamp(minBsb, short.MinValue, short.MaxValue));
        vhea.I16(Math.Clamp(maxExtent, short.MinValue, short.MaxValue));
        vhea.I16(0);
        vhea.I16(1);
        vhea.I16(0);
        vhea.Zeros(8);
        vhea.I16(0);
        vhea.U16(n);
        tables[SfntWriter.Tag("vhea")] = vhea.ToArray();
        tables[SfntWriter.Tag("vmtx")] = vmtx.ToArray();

        var vo = new ByteWriter(8 + (4 * vorg.Count));
        vo.U16(1);
        vo.U16(0);
        vo.I16(ascent);
        vo.U16(vorg.Count);
        foreach ((int g, int o) in vorg)
        {
            vo.U16(g);
            vo.I16(o);
        }

        tables[SfntWriter.Tag("VORG")] = vo.ToArray();
    }

    private static int ModeAdvance(List<GlyphEntry> glyphs)
    {
        var counts = new Dictionary<int, int>();
        int best = glyphs[0].Advance, bestCount = 0;
        foreach (GlyphEntry g in glyphs)
        {
            counts.TryGetValue(g.Advance, out int c);
            counts[g.Advance] = ++c;
            if (c > bestCount || (c == bestCount && g.Advance < best))
            {
                best = g.Advance;
                bestCount = c;
            }
        }

        return best;
    }

    private void CheckGlyph(int glyph)
    {
        if ((uint)glyph >= (uint)_glyphs.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(glyph), "No such glyph.");
        }
    }

    private static void CheckAdvance(int advance)
    {
        if ((uint)advance > 0xFFFF)
        {
            throw new ArgumentOutOfRangeException(nameof(advance), "An advance is 0 to 65535 font units.");
        }
    }

    private static void CheckOutline(GlyphOutline? outline)
    {
        if (outline is null)
        {
            return;
        }

        foreach (float c in outline.Coords)
        {
            if (!(Math.Abs(c) <= CffWriter.MaxCoordinate))
            {
                throw new ArgumentException("A glyph coordinate lies outside +-16383 font units.", nameof(outline));
            }
        }
    }

    private static void CheckRange(int v, string name)
    {
        if (v < short.MinValue || v > short.MaxValue)
        {
            throw new InvalidOperationException(name + " does not fit 16 bits.");
        }
    }

    private static void CheckCodePoint(int cp)
    {
        if (cp < 0 || cp > 0x10FFFF || (cp >= 0xD800 && cp <= 0xDFFF) || cp == 0xFFFF)
        {
            throw new ArgumentOutOfRangeException(nameof(cp), "Not a mappable Unicode scalar value.");
        }
    }

    private readonly record struct GlyphEntry(GlyphOutline Outline, int Advance)
    {
        public (int AdvanceHeight, int OriginY)? Vertical { get; init; }
    }
}
