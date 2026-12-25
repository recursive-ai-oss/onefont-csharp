using System.Buffers;
using OneFont.Fonts;

namespace OneFont.Shaping;

// GPOS lookup types 1-6 (types 7 and 8 are the shared contexts; 9 is resolved when lookups are read).
internal sealed partial class Engine
{
    // A value record's size: two bytes per set bit among the eight format flags.
    private static int ValueSize(int format) => 2 * int.PopCount(format & 0xFF);

    // Adds a value record to a glyph's placement. Device tables (flags 0x10 to 0x80) that depend on the pixel size are skipped, since text
    // here is unhinted; a variation index inside one (deltaFormat 0x8000) adds the instance's delta (OpenType 1.9, "GPOS", "Device and
    // VariationIndex tables"). Device offsets count from the start of the table that holds the record, <paramref name="parent"/>: the subtable, or the pair set in pair positioning format 1.
    private void ApplyValue(ReadOnlySpan<byte> d, int parent, int p, int format, int i)
    {
        if ((format & 0xFF) == 0)
        {
            return;
        }

        ref GlyphPos pos = ref _buf.Pos[i];
        if ((format & 1) != 0)
        {
            pos.XOffset += Be.I16(d, p);
            p += 2;
        }

        if ((format & 2) != 0)
        {
            pos.YOffset += Be.I16(d, p);
            p += 2;
        }

        if ((format & 4) != 0)
        {
            pos.XAdvance += Be.I16(d, p);
            p += 2;
        }

        if ((format & 8) != 0)
        {
            pos.YAdvance += Be.I16(d, p);
            p += 2;
        }

        if (_gdef?.Variations is null || (format & 0xF0) == 0)
        {
            return;
        }

        for (int bit = 0x10, field = 0; bit <= 0x80; bit <<= 1, field++)
        {
            if ((format & bit) == 0)
            {
                continue;
            }

            int off = Be.U16(d, p);
            p += 2;
            if (off == 0 || !TryVariationDelta(d, parent + off, out float exact))
            {
                continue;
            }

            int delta = ItemVariationStore.RoundHalfUp(exact);

            switch (field)
            {
                case 0:
                    pos.XOffset += delta;
                    break;
                case 1:
                    pos.YOffset += delta;
                    break;
                case 2:
                    pos.XAdvance += delta;
                    break;
                default:
                    pos.YAdvance += delta;
                    break;
            }
        }
    }

    // The row limit of an engine that runs outside a shaping call.
    private GlyphBudget? _ownRows;

    // A Device table whose deltaFormat is 0x8000 is a VariationIndex: outer and inner index into the GDEF variation store.
    private bool TryVariationDelta(ReadOnlySpan<byte> d, int device, out float delta)
    {
        delta = 0;
        if (device > d.Length - 6 || Be.U16(d, device + 4) != 0x8000 || _gdef?.Variations is not { } store)
        {
            return false;
        }

        int outer = Be.U16(d, device);

        // Sixteen regions of a delta are one unit of work.
        Charge(store.Cost(outer) >> 4);
        delta = store.Delta(outer, Be.U16(d, device + 2), _gdef.Coordinates, rows: _budget?.Rows ?? (_ownRows ??= new()));
        return true;
    }

    private void ReadAnchor(ReadOnlySpan<byte> d, int anchor, out int x, out int y)
    {
        ReadAnchorExact(d, anchor, out float fx, out float fy);
        x = ItemVariationStore.RoundHalfUp(fx);
        y = ItemVariationStore.RoundHalfUp(fy);
    }

    // The anchor with its variation deltas added but not yet rounded; attachments round the difference of two anchors once.
    private void ReadAnchorExact(ReadOnlySpan<byte> d, int anchor, out float x, out float y)
    {
        // Formats 1 to 3 all start with the design-unit coordinates; format 2's contour point is not used. Format 3's device tables add
        // variation deltas when they are variation indices.
        int format = Be.U16(d, anchor);
        if (format < 1 || format > 3)
        {
            throw new FontFormatException("Unknown anchor format.");
        }

        x = Be.I16(d, anchor + 2);
        y = Be.I16(d, anchor + 4);
        if (format == 3 && _gdef?.Variations is not null)
        {
            int xd = Be.U16(d, anchor + 6);
            int yd = Be.U16(d, anchor + 8);
            if (xd != 0 && TryVariationDelta(d, anchor + xd, out float dx))
            {
                x += dx;
            }

            if (yd != 0 && TryVariationDelta(d, anchor + yd, out float dy))
            {
                y += dy;
            }
        }
    }

    // Type 1
    private bool SinglePos(int sub, int i)
    {
        ReadOnlySpan<byte> d = _table.Data.Span;
        int format = Be.U16(d, sub);
        int ci = OtCommon.CoverageIndex(d, OtCommon.Offset16(d, sub, sub + 2), _buf[i].Glyph);
        if (ci < 0)
        {
            return false;
        }

        int vf = Be.U16(d, sub + 4);
        if (format == 1)
        {
            ApplyValue(d, sub, sub + 6, vf, i);
            return true;
        }

        if (format == 2)
        {
            int size = ValueSize(vf);
            if (ci >= Be.U16(d, sub + 6))
            {
                return false;
            }

            ApplyValue(d, sub, sub + 8 + (size * ci), vf, i);
            return true;
        }

        return false;
    }

    // Type 2: the first glyph's value record goes to it, the second's to the next glyph that is not skipped. When the second
    // record is empty that glyph is free to start the next pair; otherwise it has been consumed.
    private bool PairPos(int sub, int i, out int next)
    {
        next = i + 1;
        ReadOnlySpan<byte> d = _table.Data.Span;
        int format = Be.U16(d, sub);
        int ci = OtCommon.CoverageIndex(d, OtCommon.Offset16(d, sub, sub + 2), _buf[i].Glyph);
        if (ci < 0)
        {
            return false;
        }

        int j = NextUnskipped(i);
        if (j >= _buf.Count)
        {
            return false;
        }

        int second = _buf[j].Glyph;
        int vf1 = Be.U16(d, sub + 4);
        int vf2 = Be.U16(d, sub + 6);
        int s1 = ValueSize(vf1);
        int s2 = ValueSize(vf2);
        int rec;
        int parent = sub;
        if (format == 1)
        {
            if (ci >= Be.U16(d, sub + 8))
            {
                return false;
            }

            int set = OtCommon.Offset16(d, sub, sub + 10 + (2 * ci));
            if (set == 0)
            {
                return false;
            }

            int n = Be.U16(d, set);
            int size = 2 + s1 + s2;
            if (set + 2L + ((long)size * n) > d.Length)
            {
                throw Be.Truncated();
            }

            parent = set;
            rec = -1;
            int lo = 0, hi = n - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                int p = set + 2 + (size * mid);
                int g = Be.U16(d, p);
                if (g == second)
                {
                    rec = p + 2;
                    break;
                }

                if (g < second)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            if (rec < 0)
            {
                return false;
            }
        }
        else if (format == 2)
        {
            int cd1 = OtCommon.Offset16(d, sub, sub + 8);
            int cd2 = OtCommon.Offset16(d, sub, sub + 10);
            int n1 = Be.U16(d, sub + 12);
            int n2 = Be.U16(d, sub + 14);
            int c1 = _table.ClassOf(cd1, _buf[i].Glyph);
            int c2 = _table.ClassOf(cd2, second);
            if (c1 >= n1 || c2 >= n2)
            {
                return false;
            }

            rec = sub + 16 + (((c1 * n2) + c2) * (s1 + s2));
        }
        else
        {
            return false;
        }

        ApplyValue(d, parent, rec, vf1, i);
        ApplyValue(d, parent, rec + s1, vf2, j);
        next = vf2 != 0 ? j + 1 : j;
        return true;
    }

    // Type 3: join glyphs along a baseline. The exit anchor of one glyph meets the entry anchor of the next. Left to right only.
    private bool CursivePos(int sub, int i)
    {
        ReadOnlySpan<byte> d = _table.Data.Span;
        if (Be.U16(d, sub) != 1)
        {
            return false;
        }

        int cov = OtCommon.Offset16(d, sub, sub + 2);
        int count = Be.U16(d, sub + 4);
        int ci = OtCommon.CoverageIndex(d, cov, _buf[i].Glyph);
        if (ci < 0 || ci >= count)
        {
            return false;
        }

        int entry = OtCommon.Offset16(d, sub, sub + 6 + (4 * ci));
        if (entry == 0)
        {
            return false;
        }

        int j = PrevUnskipped(i);
        if (j < 0)
        {
            return false;
        }

        int cj = OtCommon.CoverageIndex(d, cov, _buf[j].Glyph);
        if (cj < 0 || cj >= count)
        {
            return false;
        }

        int exit = OtCommon.Offset16(d, sub, sub + 6 + (4 * cj) + 2);
        if (exit == 0)
        {
            return false;
        }

        ReadAnchor(d, entry, out int entryX, out int entryY);
        ReadAnchor(d, exit, out int exitX, out int exitY);
        ref GlyphPos prev = ref _buf.Pos[j];
        ref GlyphPos cur = ref _buf.Pos[i];

        // The pen moves to the exit anchor of the first glyph; the second glyph is shifted back by its entry anchor, and its own
        // advance shrinks by the same amount so what follows it is not displaced.
        if (_rtl)
        {
            // Right to left: in display order the second glyph comes first, so the pen reaches the first glyph's origin after the
            // second glyph's advance, which is the second glyph's entry anchor. The first glyph, drawn from the pen, is moved left by
            // its exit anchor and its advance shortened by it, so the two anchors meet. A glyph in the middle of a chain is the second
            // glyph of one pair and the first of the next, so it ends with its entry anchor less its exit anchor as its advance and
            // an offset of minus its exit anchor. Booking the shift on the first glyph or on the second puts the anchors in the same
            // place on screen; the first glyph is what the black-box reference does, and what makes the numbers comparable.
            cur.XAdvance = entryX;
            prev.XAdvance -= exitX;
            prev.XOffset -= exitX;
        }
        else
        {
            prev.XAdvance = exitX + prev.XOffset;
            cur.XAdvance -= entryX + cur.XOffset;
            cur.XOffset -= entryX;
        }

        if ((_flags & 0x1) != 0)
        {
            // RightToLeft lookup flag (GPOS LookupType 3): the last glyph of the chain stays on the baseline and each earlier glyph
            // is moved to meet the one after it, instead of the first glyph staying put and the later ones moving.
            prev.AttachTo = i;
            prev.AttachY = entryY - exitY;
            prev.AttachX = 0;
            prev.Cursive = true;
            return true;
        }

        cur.AttachTo = j;
        cur.AttachY = exitY - entryY;
        cur.AttachX = 0;
        cur.Cursive = true;
        return true;
    }

    // Type 4
    private bool MarkToBase(int sub, int i)
    {
        ReadOnlySpan<byte> d = _table.Data.Span;
        if (Be.U16(d, sub) != 1)
        {
            return false;
        }

        int mi = OtCommon.CoverageIndex(d, OtCommon.Offset16(d, sub, sub + 2), _buf[i].Glyph);
        if (mi < 0)
        {
            return false;
        }

        // The base is the closest preceding glyph that is not a mark, whatever the lookup ignores.
        int j = PrecedingBase(i);

        if (j < 0)
        {
            return false;
        }

        int bi = OtCommon.CoverageIndex(d, OtCommon.Offset16(d, sub, sub + 4), _buf[j].Glyph);
        if (bi < 0)
        {
            return false;
        }

        int classCount = Be.U16(d, sub + 6);
        int markArray = OtCommon.Offset16(d, sub, sub + 8);
        int baseArray = OtCommon.Offset16(d, sub, sub + 10);
        if (!MarkAnchor(d, markArray, mi, classCount, out float mx, out float my, out int mclass))
        {
            return false;
        }

        if (bi >= Be.U16(d, baseArray))
        {
            return false;
        }

        int anchor = OtCommon.Offset16(d, baseArray, baseArray + 2 + (2 * ((bi * classCount) + mclass)));
        if (anchor == 0)
        {
            return false;
        }

        ReadAnchorExact(d, anchor, out float bx, out float by);
        Attach(i, j, ItemVariationStore.RoundHalfUp(bx - mx), ItemVariationStore.RoundHalfUp(by - my));
        return true;
    }

    private bool MarkAnchor(ReadOnlySpan<byte> d, int markArray, int mi, int classCount, out float x, out float y, out int mclass)
    {
        x = y = mclass = 0;
        if (markArray == 0 || mi >= Be.U16(d, markArray))
        {
            return false;
        }

        int rec = markArray + 2 + (4 * mi);
        mclass = Be.U16(d, rec);
        if (mclass >= classCount)
        {
            return false;
        }

        int anchor = OtCommon.Offset16(d, markArray, rec + 2);
        if (anchor == 0)
        {
            return false;
        }

        ReadAnchorExact(d, anchor, out x, out y);
        return true;
    }

    // Type 5: a mark on one component of a ligature. A mark that was between the ligature's components belongs to the component it
    // followed; any other mark goes on the last component.
    private bool MarkToLigature(int sub, int i)
    {
        ReadOnlySpan<byte> d = _table.Data.Span;
        if (Be.U16(d, sub) != 1)
        {
            return false;
        }

        int mi = OtCommon.CoverageIndex(d, OtCommon.Offset16(d, sub, sub + 2), _buf[i].Glyph);
        if (mi < 0)
        {
            return false;
        }

        int j = PrecedingBase(i);

        if (j < 0)
        {
            return false;
        }

        int li = OtCommon.CoverageIndex(d, OtCommon.Offset16(d, sub, sub + 4), _buf[j].Glyph);
        if (li < 0)
        {
            return false;
        }

        int classCount = Be.U16(d, sub + 6);
        int markArray = OtCommon.Offset16(d, sub, sub + 8);
        int ligArray = OtCommon.Offset16(d, sub, sub + 10);
        if (!MarkAnchor(d, markArray, mi, classCount, out float mx, out float my, out int mclass))
        {
            return false;
        }

        if (ligArray == 0 || li >= Be.U16(d, ligArray))
        {
            return false;
        }

        int attach = OtCommon.Offset16(d, ligArray, ligArray + 2 + (2 * li));
        if (attach == 0)
        {
            return false;
        }

        int comps = Be.U16(d, attach);
        if (comps == 0)
        {
            return false;
        }

        GlyphInfo mark = _buf[i];
        GlyphInfo lig = _buf[j];
        int comp = mark.LigId != 0 && mark.LigId == lig.LigId && mark.LigComp > 0 ? Math.Min(mark.LigComp, comps) - 1 : comps - 1;
        int anchor = OtCommon.Offset16(d, attach, attach + 2 + (2 * ((comp * classCount) + mclass)));
        if (anchor == 0)
        {
            return false;
        }

        ReadAnchorExact(d, anchor, out float bx, out float by);
        Attach(i, j, ItemVariationStore.RoundHalfUp(bx - mx), ItemVariationStore.RoundHalfUp(by - my));
        return true;
    }

    // Type 6: a mark on the mark just before it (for stacked accents).
    private bool MarkToMark(int sub, int i)
    {
        ReadOnlySpan<byte> d = _table.Data.Span;
        if (Be.U16(d, sub) != 1)
        {
            return false;
        }

        int mi = OtCommon.CoverageIndex(d, OtCommon.Offset16(d, sub, sub + 2), _buf[i].Glyph);
        if (mi < 0)
        {
            return false;
        }

        int j = PrecedingMark(i);
        if (j < 0)
        {
            return false;
        }

        // Both marks must belong to the same ligature component (or to none).
        GlyphInfo a = _buf[i];
        GlyphInfo b = _buf[j];
        if (a.LigId == b.LigId)
        {
            if (a.LigId != 0 && a.LigComp != b.LigComp)
            {
                return false;
            }
        }
        else if ((a.LigId != 0 && a.LigComp != 0) || (b.LigId != 0 && b.LigComp != 0))
        {
            return false;
        }

        int bi = OtCommon.CoverageIndex(d, OtCommon.Offset16(d, sub, sub + 4), b.Glyph);
        if (bi < 0)
        {
            return false;
        }

        int classCount = Be.U16(d, sub + 6);
        int markArray = OtCommon.Offset16(d, sub, sub + 8);
        int baseArray = OtCommon.Offset16(d, sub, sub + 10);
        if (!MarkAnchor(d, markArray, mi, classCount, out float mx, out float my, out int mclass))
        {
            return false;
        }

        if (baseArray == 0 || bi >= Be.U16(d, baseArray))
        {
            return false;
        }

        int anchor = OtCommon.Offset16(d, baseArray, baseArray + 2 + (2 * ((bi * classCount) + mclass)));
        if (anchor == 0)
        {
            return false;
        }

        ReadAnchorExact(d, anchor, out float bx, out float by);
        Attach(i, j, ItemVariationStore.RoundHalfUp(bx - mx), ItemVariationStore.RoundHalfUp(by - my));
        return true;
    }

    private void Attach(int mark, int target, int dx, int dy)
    {
        ref GlyphPos p = ref _buf.Pos[mark];

        // The anchors say where the mark goes: a placement an earlier lookup gave it no longer counts, one a later lookup gives does.
        p.XOffset = 0;
        p.YOffset = 0;
        p.AttachTo = target;
        p.AttachX = dx;
        p.AttachY = dy;
        p.Cursive = false;
    }

    /// <summary>Whether glyph <paramref name="i"/> is a mark (not cursive) attached to an earlier glyph, whose position <see cref="ResolveAttachments"/> derives from that glyph's.</summary>
    public static bool IsAttachedToEarlier(GlyphBuffer buffer, int i)
    {
        ref GlyphPos p = ref buffer.Pos[i];
        return !p.Cursive && p.AttachTo >= 0 && p.AttachTo < i;
    }

    /// <summary>
    /// Turns attachments into offsets once all positioning lookups have run. Glyphs are visited left to right, so a mark on a mark
    /// finds its base already placed. A mark sits at its base's offset plus the anchor difference, minus the pen travel between the two
    /// (the mark is drawn from the pen position it would have had, not from the base's).
    /// </summary>
    /// <remarks>
    /// It also fills <see cref="GlyphPos.RtlShift"/>, the change to each attached glyph's offset when a right-to-left run is laid out
    /// in display order, glyphs reversed, with each outline drawn from the left edge of its advance box. A mark then comes before its
    /// base instead of after it, so it moves by the pen travel between the two plus its own advance, and by the shift of its target
    /// (a mark on a mark). Glyphs that are not attached do not move: positions given as an advance change stay an advance change.
    /// </remarks>
    public static void ResolveAttachments(GlyphBuffer buffer, bool vertical = false)
    {
        GlyphPos[] pos = buffer.Pos;
        long[]? prefix = null;
        try
        {
            // A cursive chain set by the RightToLeft flag hangs on the glyph after it, so its baseline glyph is the last one and
            // the offsets are settled from the end.
            for (int i = buffer.Count - 1; i >= 0; i--)
            {
                int t = pos[i].AttachTo;
                if (pos[i].Cursive && t > i && t < buffer.Count)
                {
                    pos[i].YOffset += pos[t].YOffset + pos[i].AttachY;
                }
            }

            for (int i = 0; i < buffer.Count; i++)
            {
                int t = pos[i].AttachTo;
                if (t < 0 || t >= buffer.Count || t == i)
                {
                    continue;
                }

                if (pos[i].Cursive)
                {
                    if (t < i)
                    {
                        pos[i].YOffset += pos[t].YOffset + pos[i].AttachY;
                    }

                    continue;
                }

                if (t > i)
                {
                    continue;
                }

                if (prefix is null)
                {
                    prefix = ArrayPool<long>.Shared.Rent(buffer.Count + 1);
                    prefix[0] = 0;
                    for (int k = 0; k < buffer.Count; k++)
                    {
                        prefix[k + 1] = prefix[k] + (vertical ? pos[k].YAdvance : pos[k].XAdvance);
                    }
                }

                long travel = prefix[i] - prefix[t];
                if (vertical)
                {
                    // Down a column the pen travels along y (YAdvance counts downward here): the mark's own pen is lower than the
                    // base's by that distance, so its offset rises by it; along x the two pens coincide.
                    pos[i].XOffset = (int)Math.Clamp((long)pos[t].XOffset + pos[i].AttachX + pos[i].XOffset, int.MinValue / 2, int.MaxValue / 2);
                    pos[i].YOffset = (int)Math.Clamp(pos[i].YOffset + (long)pos[t].YOffset + pos[i].AttachY + travel, int.MinValue / 2, int.MaxValue / 2);
                    continue;
                }

                pos[i].XOffset = (int)Math.Clamp(pos[t].XOffset + pos[i].AttachX - travel + pos[i].XOffset, int.MinValue / 2, int.MaxValue / 2);
                pos[i].YOffset += pos[t].YOffset + pos[i].AttachY;
                pos[i].RtlShift = (int)Math.Clamp(travel + pos[i].XAdvance + pos[t].RtlShift, int.MinValue / 2, int.MaxValue / 2);
            }
        }
        finally
        {
            if (prefix is not null)
            {
                ArrayPool<long>.Shared.Return(prefix);
            }
        }
    }
}
