using OneFont.Fonts;

namespace OneFont.Shaping;

// GSUB lookup types 1-4 and 8 (types 5 and 6 are the shared contexts; 7 is resolved when lookups are read).
internal sealed partial class Engine
{
    // Type 1: replace one glyph with another, by a fixed delta (format 1) or from a table (format 2).
    private bool SingleSubst(int sub, int i)
    {
        ReadOnlySpan<byte> d = _table.Data.Span;
        int format = Be.U16(d, sub);
        int glyph = _buf[i].Glyph;
        int ci = OtCommon.CoverageIndex(d, OtCommon.Offset16(d, sub, sub + 2), glyph);
        if (ci < 0)
        {
            return false;
        }

        int replacement;
        if (format == 1)
        {
            replacement = (glyph + Be.I16(d, sub + 4)) & 0xFFFF;
        }
        else if (format == 2)
        {
            if (ci >= Be.U16(d, sub + 4))
            {
                return false;
            }

            replacement = Be.U16(d, sub + 6 + (2 * ci));
        }
        else
        {
            return false;
        }

        if (replacement >= _numGlyphs)
        {
            return false;
        }

        SetGlyph(i, replacement);
        return true;
    }

    private void SetGlyph(int i, int glyph)
    {
        ref GlyphInfo g = ref _buf[i];
        g.Glyph = glyph;
        g.Class = ClassFor(glyph, g.Class);
    }

    // Type 2: one glyph becomes a sequence. All the new glyphs belong to the original character.
    private bool MultipleSubst(int sub, int i, out int next)
    {
        next = i + 1;
        ReadOnlySpan<byte> d = _table.Data.Span;
        if (Be.U16(d, sub) != 1)
        {
            return false;
        }

        int ci = OtCommon.CoverageIndex(d, OtCommon.Offset16(d, sub, sub + 2), _buf[i].Glyph);
        if (ci < 0 || ci >= Be.U16(d, sub + 4))
        {
            return false;
        }

        int seq = OtCommon.Offset16(d, sub, sub + 6 + (2 * ci));
        if (seq == 0)
        {
            return false;
        }

        int n = Be.U16(d, seq);
        if (seq + 2L + (2L * n) > d.Length)
        {
            throw Be.Truncated();
        }

        // The growth limit comes first, so a sequence too long to insert is not read at every glyph.
        if (n > 1 && (_buf.Count + n - 1 > _maxGlyphs || (_budget is { } b && b.Added + n - 1 > b.MaxAdded)))
        {
            return false;
        }

        Charge(n >> 2);

        for (int k = 0; k < n; k++)
        {
            if (Be.U16(d, seq + 2 + (2 * k)) >= _numGlyphs)
            {
                return false;
            }
        }

        if (n == 0)
        {
            // Deleting the glyph is what an empty sequence is for (a font may use it to drop a placeholder).
            _buf.RemoveAt(i);
            next = i;
            return true;
        }

        GlyphInfo orig = _buf[i];
        if (n > 1)
        {
            _buf.Insert(i + 1, n - 1);
            if (_budget is { } call)
            {
                call.Added += n - 1;
            }
        }

        for (int k = 0; k < n; k++)
        {
            int g = Be.U16(d, seq + 2 + (2 * k));
            GlyphInfo info = orig;
            info.Glyph = g;
            info.Class = ClassFor(g, orig.Class);
            _buf[i + k] = info;
        }

        next = i + n;
        return true;
    }

    // Type 3: pick one of several alternates; the feature's value (1-based) says which. Off the end of the list nothing changes.
    private bool AlternateSubst(int sub, int i)
    {
        ReadOnlySpan<byte> d = _table.Data.Span;
        if (Be.U16(d, sub) != 1)
        {
            return false;
        }

        int ci = OtCommon.CoverageIndex(d, OtCommon.Offset16(d, sub, sub + 2), _buf[i].Glyph);
        if (ci < 0 || ci >= Be.U16(d, sub + 4))
        {
            return false;
        }

        int set = OtCommon.Offset16(d, sub, sub + 6 + (2 * ci));
        if (set == 0)
        {
            return false;
        }

        int n = Be.U16(d, set);
        if (_value < 1 || _value > n)
        {
            return false;
        }

        int g = Be.U16(d, set + 2 + (2 * (_value - 1)));
        if (g >= _numGlyphs)
        {
            return false;
        }

        SetGlyph(i, g);
        return true;
    }

    // Type 4: a run of glyphs (not necessarily adjacent: ignored glyphs between them are stepped over) becomes one ligature glyph.
    private bool LigatureSubst(int sub, int i)
    {
        ReadOnlySpan<byte> d = _table.Data.Span;
        if (Be.U16(d, sub) != 1)
        {
            return false;
        }

        int ci = OtCommon.CoverageIndex(d, OtCommon.Offset16(d, sub, sub + 2), _buf[i].Glyph);
        if (ci < 0 || ci >= Be.U16(d, sub + 4))
        {
            return false;
        }

        int set = OtCommon.Offset16(d, sub, sub + 6 + (2 * ci));
        if (set == 0)
        {
            return false;
        }

        int count = Be.U16(d, set);

        // Entries tried and components compared; four of them are one unit of work, so ordinary sets cost next to nothing.
        long tried = 0;

        // The glyph after this one, found when first needed. Most entries of a set end there, so they are turned away without
        // looking for it again; a variation selector there is looked past below.
        int second = -1, secondGlyph = -1;
        bool selectorNext = false;
        for (int k = 0; k < count; k++)
        {
            // _extra is read afresh: matching an entry may step over long stretches of ignored glyphs, which add to it.
            if (_extra + (++tried >> 2) > _maxOps)
            {
                break;
            }

            int lig = OtCommon.Offset16(d, set, set + 2 + (2 * k));
            if (lig == 0)
            {
                continue;
            }

            int ligGlyph = Be.U16(d, lig);
            int comps = Be.U16(d, lig + 2);
            if (comps == 0 || comps > _buf.Count || ligGlyph >= _numGlyphs)
            {
                continue;
            }

            if (comps > 1)
            {
                if (second < 0)
                {
                    second = NextUnskipped(i);
                    if (second < _buf.Count)
                    {
                        secondGlyph = _buf[second].Glyph;
                        selectorNext = IsVariationSelector(_buf[second].CodePoint);
                    }
                }

                if (second >= _buf.Count || (!selectorNext && Be.U16(d, lig + 4) != secondGlyph))
                {
                    tried++;
                    continue;
                }
            }

            int[] mp = MatchArray(comps);
            mp[0] = i;
            int pos = i;
            bool ok = true;
            bool selectors = false;
            for (int c = 1; c < comps; c++)
            {
                tried++;
                pos = c == 1 ? second : NextUnskipped(pos);
                if (pos >= _buf.Count)
                {
                    ok = false;
                    break;
                }

                int component = Be.U16(d, lig + 4 + (2 * (c - 1)));
                ref GlyphInfo found = ref _buf[pos];
                if (found.Glyph != component)
                {
                    // Nearly always the end of this entry; only a variation selector is looked past.
                    if (!IsVariationSelector(found.CodePoint) || (pos = PastSelectors(pos, component, ref tried)) < 0)
                    {
                        ok = false;
                        break;
                    }

                    selectors = true;
                }

                mp[c] = pos;
            }

            if (!ok)
            {
                continue;
            }

            Charge(tried >> 2);
            if (selectors)
            {
                RemoveSelectors(comps, mp);
            }

            Ligate(ligGlyph, comps, mp);
            return true;
        }

        Charge(tried >> 2);
        return false;
    }

    private static bool IsVariationSelector(int codePoint) => (uint)(codePoint - 0xFE00) <= 0xF || (uint)(codePoint - 0xE0100) <= 0xEF;

    // A variation selector the ligature does not list does not keep its neighbors apart (Unicode 5.21, default ignorable code
    // points): emoji fonts spell keycap and other sequences without U+FE0F. Returns where the component is, past the selectors
    // from pos on, or -1.
    private int PastSelectors(int pos, int component, ref long tried)
    {
        while (pos < _buf.Count && _buf[pos].Glyph != component && IsVariationSelector(_buf[pos].CodePoint))
        {
            tried++;
            pos = NextUnskipped(pos);
        }

        return pos < _buf.Count && _buf[pos].Glyph == component ? pos : -1;
    }

    // Takes out the variation selectors a ligature stepped over, which it has absorbed, and moves the component positions with them.
    private void RemoveSelectors(int comps, int[] mp)
    {
        // Walking back from the last component, c is the first component after j.
        int c = comps - 1;
        for (int j = mp[comps - 1] - 1; j > mp[0]; j--)
        {
            if (j == mp[c - 1])
            {
                c--;
            }
            else if (IsVariationSelector(_buf[j].CodePoint) && !Skip(j))
            {
                _buf.RemoveAt(j);
                for (int k = c; k < comps; k++)
                {
                    mp[k]--;
                }
            }
        }
    }

    private void Ligate(int ligGlyph, int comps, int[] mp)
    {
        int first = mp[0];
        bool allMarks = true;
        int letters = 0;
        for (int c = 0; c < comps; c++)
        {
            allMarks &= _buf[mp[c]].Class == Gdef.ClassMark;
            letters += _buf[mp[c]].Class == Gdef.ClassMark || MarkOrder.CombiningClass(_buf[mp[c]].CodePoint) != 0 ? 0 : 1;
        }

        if (comps > 1)
        {
            // Marks that sat between the components stay, after the ligature, and remember which component they followed so
            // mark-to-ligature positioning can put them on the right part of it.
            _ligCounter++;
            if (_ligCounter == 0)
            {
                _ligCounter = 1;
            }

            ushort id = _ligCounter;
            int passed = 1; // components met so far
            for (int j = first + 1; j < mp[comps - 1]; j++)
            {
                if (j == mp[passed])
                {
                    passed++;
                    continue;
                }

                _buf[j].LigId = id;
                _buf[j].LigComp = (byte)Math.Min(passed, 255);
            }

            _buf[first].LigId = id;
            _buf[first].LigComp = 0;
            _buf[first].LigComps = (byte)Math.Min(letters, 255);
        }

        byte flags = 0;
        for (int c = 0; c < comps; c++)
        {
            flags |= _buf[mp[c]].Flags;
        }

        ref GlyphInfo g = ref _buf[first];
        g.Flags = flags;
        g.Glyph = ligGlyph;
        g.Class = ClassFor(ligGlyph, allMarks ? (byte)Gdef.ClassMark : (byte)Gdef.ClassLigature);
        for (int c = comps - 1; c >= 1; c--)
        {
            _buf.RemoveAt(mp[c]);
        }
    }

    // Type 8: contextual single substitution that is applied from the end of the run backwards, so each decision sees the
    // original glyphs after it and the already-substituted glyphs before it.
    private bool ReverseChainSubst(int sub, int i)
    {
        ReadOnlySpan<byte> d = _table.Data.Span;
        if (Be.U16(d, sub) != 1)
        {
            return false;
        }

        int glyph = _buf[i].Glyph;
        int ci = OtCommon.CoverageIndex(d, OtCommon.Offset16(d, sub, sub + 2), glyph);
        if (ci < 0)
        {
            return false;
        }

        int btCount = Be.U16(d, sub + 4);
        int btArr = sub + 6;
        int p = btArr + (2 * btCount);
        int laCount = Be.U16(d, p);
        int laArr = p + 2;
        p = laArr + (2 * laCount);
        int substCount = Be.U16(d, p);
        if (ci >= substCount)
        {
            return false;
        }

        int replacement = Be.U16(d, p + 2 + (2 * ci));
        if (replacement >= _numGlyphs)
        {
            return false;
        }

        Charge((btCount + laCount) >> 2);
        int pos = i;
        for (int k = 0; k < btCount; k++)
        {
            pos = PrevUnskipped(pos);
            if (pos < 0 || !MatchAt(d, ByCoverage, btArr, k, 0, sub, _buf[pos].Glyph))
            {
                return false;
            }
        }

        pos = i;
        for (int k = 0; k < laCount; k++)
        {
            pos = NextUnskipped(pos);
            if (pos >= _buf.Count || !MatchAt(d, ByCoverage, laArr, k, 0, sub, _buf[pos].Glyph))
            {
                return false;
            }
        }

        SetGlyph(i, replacement);
        return true;
    }
}
