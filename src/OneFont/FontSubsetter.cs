using OneFont.Building;
using OneFont.Fonts;

namespace OneFont;

/// <summary>
/// Cuts an existing TrueType or OpenType-CFF font down to the glyphs a document uses, and gives it the character map the caller wants.
/// The input is treated as untrusted: every table read is bounds-checked, work is limited by the font's own size, and a malformed font
/// raises <see cref="FontFormatException"/> (never another exception type).
/// </summary>
/// <remarks>
/// <para>
/// Glyph outlines, hinting programs (<c>cvt </c>, <c>fpgm</c>, <c>prep</c>) and advances are copied unchanged; glyphs are renumbered in
/// their original order, so glyph 0 stays <c>.notdef</c>. The result has the tables <c>head</c>, <c>hhea</c>, <c>maxp</c>, <c>hmtx</c>, <c>OS/2</c>,
/// <c>name</c>, <c>post</c> (names dropped), <c>cmap</c> (replaced), <c>glyf</c>/<c>loca</c> or <c>CFF </c>, <c>gasp</c>, the vertical tables when
/// the font has them and a <c>GSUB</c> ligature table when <see cref="MapSequence"/> was used. Everything else (original <c>GSUB</c>, <c>GPOS</c>, <c>GDEF</c>,
/// <c>kern</c>, color and variation tables, ...) is dropped, because it refers to glyphs by number or is not needed to draw the
/// kept glyphs at their given advances. Variable fonts are subset at their default instance; CFF2 fonts are not supported.
/// </para>
/// <para>
/// Composite TrueType glyphs pull in their components. A CFF glyph that uses the deprecated accent form of <c>endchar</c> (seac) is copied as it
/// is and its accent is not followed (the font reader treats it the same way).
/// </para>
/// <para>
/// The font's embedding permissions (<c>OS/2</c> <c>fsType</c>) are kept in the result; honouring them is the caller's job.
/// </para>
/// </remarks>
public sealed class FontSubsetter
{
    private const int MaxGlyphs = 65535;
    private readonly FontFace _face;
    private readonly SortedSet<int> _glyphs = [0];
    private readonly SortedDictionary<int, int> _map = [];
    private readonly Dictionary<string, (int[] Cps, int Glyph)> _sequences = new(StringComparer.Ordinal);
    private Dictionary<int, int>? _newIds;

    /// <summary>Starts a subset of a font.</summary>
    /// <param name="face">The font to cut down. It is only read.</param>
    /// <exception cref="ArgumentNullException"><paramref name="face"/> is <see langword="null"/>.</exception>
    public FontSubsetter(FontFace face)
    {
        ArgumentNullException.ThrowIfNull(face);
        _face = face;
    }

    /// <summary>
    /// Gets or sets whether the result also keeps the font's own character map entries for the glyphs that are kept. Default
    /// <see langword="false"/>: the result maps only what <see cref="Map"/> and <see cref="MapSequence"/> were given. Explicit mappings win over kept ones.
    /// </summary>
    public bool KeepCharacterMap { get; set; }

    /// <summary>Keeps a glyph, without mapping any text to it.</summary>
    /// <param name="glyph">A glyph id of the original font.</param>
    /// <exception cref="ArgumentOutOfRangeException">The glyph does not exist in the font.</exception>
    public void AddGlyph(int glyph)
    {
        CheckGlyph(glyph);
        _glyphs.Add(glyph);
    }

    /// <summary>Keeps a glyph and maps a code point to it in the result. A later call for the same code point replaces the earlier one.</summary>
    /// <param name="codePoint">A Unicode scalar value, U+0000 to U+10FFFF without surrogates and without U+FFFF.</param>
    /// <param name="glyph">A glyph id of the original font; 0 removes the mapping.</param>
    /// <exception cref="ArgumentOutOfRangeException">The code point is not mappable or the glyph does not exist.</exception>
    public void Map(int codePoint, int glyph)
    {
        CheckCodePoint(codePoint);
        CheckGlyph(glyph);
        if (glyph == 0)
        {
            _map.Remove(codePoint);
            return;
        }

        _glyphs.Add(glyph);
        _map[codePoint] = glyph;
    }

    /// <summary>Keeps a glyph and makes a run of code points display as that one glyph, as <see cref="FontBuilder.MapSequence"/> does.</summary>
    /// <param name="codePoints">2 to 255 code points.</param>
    /// <param name="glyph">A glyph id of the original font, not 0.</param>
    /// <exception cref="ArgumentException">The sequence has fewer than 2 or more than 255 code points.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A code point is not mappable or the glyph does not exist.</exception>
    public void MapSequence(ReadOnlySpan<int> codePoints, int glyph)
    {
        if (codePoints.Length < 2 || codePoints.Length > 255)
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

        _glyphs.Add(glyph);
        int[] cps = codePoints.ToArray();
        _sequences[string.Join(',', cps)] = (cps, glyph);
    }

    /// <summary>Gets the glyph id a kept glyph has in the result. Valid after <see cref="Build"/>.</summary>
    /// <param name="originalGlyph">A glyph id of the original font.</param>
    /// <returns>The new glyph id, or −1 when the glyph was not kept (or <see cref="Build"/> has not run).</returns>
    public int GetSubsetGlyphId(int originalGlyph) => _newIds is not null && _newIds.TryGetValue(originalGlyph, out int id) ? id : -1;

    /// <summary>Builds the subset font file (sfnt version of the source font).</summary>
    /// <returns>The font bytes. Deterministic: the same input and calls give the same bytes.</returns>
    /// <exception cref="FontFormatException">The font is malformed.</exception>
    /// <exception cref="NotSupportedException">The font is CFF2, has no outlines this class reads, or uses a predefined CFF charset other than ISOAdobe.</exception>
    public byte[] Build()
    {
        bool isTrueType = _face.HasTable("glyf") && _face.HasTable("loca");
        bool isCff = _face.HasTable("CFF ");
        if (!isTrueType && !isCff)
        {
            throw new NotSupportedException(_face.HasTable("CFF2") ? "CFF2 fonts cannot be subset." : "The font has no TrueType or CFF outlines.");
        }

        int numGlyphs = _face.GlyphCount;
        var keep = new SortedSet<int>(_glyphs);
        ReadOnlySpan<byte> glyf = _face.GetTable("glyf").Span;
        ReadOnlySpan<byte> loca = _face.GetTable("loca").Span;
        ReadOnlySpan<byte> head = _face.GetTable("head").Span;
        bool shortLoca = isTrueType && Be.I16(head, 50) == 0;
        if (isTrueType)
        {
            int locaEntries = shortLoca ? (loca.Length / 2) - 1 : (loca.Length / 4) - 1;
            if (locaEntries < numGlyphs)
            {
                throw new FontFormatException("The loca table is shorter than the glyph count.");
            }

            TrueTypeSubset.Close(keep, loca, glyf, shortLoca, numGlyphs);
        }

        // The mapping the result gets.
        var cmap = new SortedDictionary<int, int>(_map);
        if (KeepCharacterMap)
        {
            for (int cp = 0; cp <= 0x10FFFF; cp++)
            {
                if (cp is >= 0xD800 and <= 0xDFFF or 0xFFFF || cmap.ContainsKey(cp))
                {
                    continue;
                }

                int g = _face.GetGlyphIndex(cp);
                if (g != 0 && keep.Contains(g))
                {
                    cmap[cp] = g;
                }
            }
        }

        bool needBlank = false;
        foreach ((int[] cps, int _) in _sequences.Values)
        {
            foreach (int cp in cps)
            {
                needBlank |= !cmap.ContainsKey(cp);
            }
        }

        var order = new List<int>(keep);
        if (order.Count + (needBlank ? 1 : 0) > MaxGlyphs)
        {
            throw new InvalidOperationException("The subset would hold more than 65535 glyphs.");
        }

        var newIds = new Dictionary<int, int>(order.Count);
        for (int i = 0; i < order.Count; i++)
        {
            newIds[order[i]] = i;
        }

        int blankId = needBlank ? order.Count : -1;
        int m = order.Count + (needBlank ? 1 : 0);

        // The new character map, in new glyph ids.
        var newCmap = new SortedDictionary<int, int>();
        foreach (KeyValuePair<int, int> kv in cmap)
        {
            newCmap[kv.Key] = newIds[kv.Value];
        }

        foreach ((int[] cps, int _) in _sequences.Values)
        {
            foreach (int cp in cps)
            {
                if (!newCmap.ContainsKey(cp))
                {
                    newCmap[cp] = blankId;
                }
            }
        }

        var tables = new SortedDictionary<uint, byte[]>();
        void Copy(string tag)
        {
            if (_face.HasTable(tag))
            {
                tables[SfntWriter.Tag(tag)] = _face.GetTable(tag).ToArray();
            }
        }

        foreach (string tag in new[] { "name", "cvt ", "fpgm", "prep", "gasp" })
        {
            Copy(tag);
        }

        byte[] headNew = head.ToArray();
        byte[] maxp = _face.GetTable("maxp").ToArray();
        byte[] hhea = _face.GetTable("hhea").ToArray();
        if (headNew.Length < 54 || maxp.Length < 6 || hhea.Length < 36)
        {
            throw Be.Truncated();
        }

        maxp[4] = (byte)(m >> 8);
        maxp[5] = (byte)m;
        hhea[34] = (byte)(m >> 8);
        hhea[35] = (byte)m;

        if (isTrueType)
        {
            (byte[] g, byte[] l, bool shortOut) = TrueTypeSubset.Rebuild(order, needBlank ? 1 : 0, newIds, loca, glyf, shortLoca, numGlyphs);
            tables[SfntWriter.Tag("glyf")] = g;
            tables[SfntWriter.Tag("loca")] = l;
            headNew[50] = 0;
            headNew[51] = (byte)(shortOut ? 0 : 1);
        }
        else
        {
            tables[SfntWriter.Tag("CFF ")] = CffSubset.Rebuild(_face.GetTable("CFF ").Span, order, needBlank);
        }

        tables[SfntWriter.Tag("head")] = headNew;
        tables[SfntWriter.Tag("maxp")] = maxp;
        tables[SfntWriter.Tag("hhea")] = hhea;

        var hmtx = new ByteWriter(4 * m);
        foreach (int g in order)
        {
            hmtx.U16(Math.Clamp(_face.GetAdvance(g), 0, 0xFFFF));
            hmtx.I16(Math.Clamp(_face.GetLeftSideBearing(g), short.MinValue, short.MaxValue));
        }

        if (needBlank)
        {
            hmtx.U16(0);
            hmtx.I16(0);
        }

        tables[SfntWriter.Tag("hmtx")] = hmtx.ToArray();

        // post: format 3 keeps the header values and drops the glyph names.
        byte[] post = _face.GetTable("post").ToArray();
        if (post.Length >= 32)
        {
            post = post[..32];
            post[0] = 0;
            post[1] = 3;
            post[2] = 0;
            post[3] = 0;
        }
        else
        {
            post = TableWriters.Post(-(_face.UnitsPerEm / 10), _face.UnitsPerEm / 20, false);
        }

        tables[SfntWriter.Tag("post")] = post;

        if (_face.HasTable("OS/2"))
        {
            byte[] os2 = _face.GetTable("OS/2").ToArray();
            if (os2.Length >= 68)
            {
                int first = 0xFFFF, last = 0;
                foreach (int cp in newCmap.Keys)
                {
                    int c = Math.Min(cp, 0xFFFF);
                    first = Math.Min(first, c);
                    last = Math.Max(last, c);
                }

                if (newCmap.Count == 0)
                {
                    first = 0;
                }

                os2[64] = (byte)(first >> 8);
                os2[65] = (byte)first;
                os2[66] = (byte)(last >> 8);
                os2[67] = (byte)last;
            }

            tables[SfntWriter.Tag("OS/2")] = os2;
        }

        tables[SfntWriter.Tag("cmap")] = TableWriters.Cmap(newCmap);

        if (_sequences.Count > 0)
        {
            var seqs = new List<(int[] Components, int Ligature)>(_sequences.Count);
            foreach (string key in _sequences.Keys.Order(StringComparer.Ordinal))
            {
                (int[] cps, int glyph) = _sequences[key];
                var comps = new int[cps.Length];
                for (int i = 0; i < cps.Length; i++)
                {
                    comps[i] = newCmap[cps[i]];
                }

                seqs.Add((comps, newIds[glyph]));
            }

            tables[SfntWriter.Tag("GSUB")] = TableWriters.Gsub(seqs);
        }

        CopyVertical(tables, order, needBlank);
        _newIds = newIds;
        return SfntWriter.Build(isCff ? SfntWriter.CffVersion : SfntWriter.TrueTypeVersion, tables);
    }

    private void CopyVertical(SortedDictionary<uint, byte[]> tables, List<int> order, bool needBlank)
    {
        if (!_face.HasTable("vhea") || !_face.HasTable("vmtx"))
        {
            return;
        }

        ReadOnlySpan<byte> vhea = _face.GetTable("vhea").Span;
        ReadOnlySpan<byte> vmtx = _face.GetTable("vmtx").Span;
        if (vhea.Length < 36)
        {
            throw Be.Truncated();
        }

        int numLong = Be.U16(vhea, 34);
        if (numLong == 0 || (long)numLong * 4 > vmtx.Length)
        {
            throw Be.Truncated();
        }

        var w = new ByteWriter(4 * (order.Count + 1));
        foreach (int g in order)
        {
            int adv, tsb;
            if (g < numLong)
            {
                adv = Be.U16(vmtx, 4 * g);
                tsb = Be.I16(vmtx, (4 * g) + 2);
            }
            else
            {
                adv = Be.U16(vmtx, 4 * (numLong - 1));
                int at = (4 * numLong) + (2 * (g - numLong));
                tsb = at + 2 <= vmtx.Length ? Be.I16(vmtx, at) : 0;
            }

            w.U16(adv);
            w.I16(tsb);
        }

        if (needBlank)
        {
            w.U16(0);
            w.I16(0);
        }

        byte[] vheaNew = vhea.ToArray();
        int total = order.Count + (needBlank ? 1 : 0);
        vheaNew[34] = (byte)(total >> 8);
        vheaNew[35] = (byte)total;
        tables[SfntWriter.Tag("vhea")] = vheaNew;
        tables[SfntWriter.Tag("vmtx")] = w.ToArray();

        if (_face.HasTable("VORG"))
        {
            ReadOnlySpan<byte> vorg = _face.GetTable("VORG").Span;
            int defaultOrigin = Be.I16(vorg, 4);
            int count = Be.U16(vorg, 6);
            var origins = new Dictionary<int, int>();
            for (int i = 0; i < count; i++)
            {
                origins[Be.U16(vorg, 8 + (4 * i))] = Be.I16(vorg, 10 + (4 * i));
            }

            var entries = new List<(int Glyph, int Origin)>();
            for (int i = 0; i < order.Count; i++)
            {
                if (origins.TryGetValue(order[i], out int o) && o != defaultOrigin)
                {
                    entries.Add((i, o));
                }
            }

            var vo = new ByteWriter(8 + (4 * entries.Count));
            vo.U16(1);
            vo.U16(0);
            vo.I16(defaultOrigin);
            vo.U16(entries.Count);
            foreach ((int g, int o) in entries)
            {
                vo.U16(g);
                vo.I16(o);
            }

            tables[SfntWriter.Tag("VORG")] = vo.ToArray();
        }
    }

    private void CheckGlyph(int glyph)
    {
        if ((uint)glyph >= (uint)_face.GlyphCount)
        {
            throw new ArgumentOutOfRangeException(nameof(glyph), "The font has no such glyph.");
        }
    }

    private static void CheckCodePoint(int cp)
    {
        if (cp < 0 || cp > 0x10FFFF || (cp >= 0xD800 && cp <= 0xDFFF) || cp == 0xFFFF)
        {
            throw new ArgumentOutOfRangeException(nameof(cp), "Not a mappable Unicode scalar value.");
        }
    }
}
