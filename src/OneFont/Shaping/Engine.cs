using System.Runtime.CompilerServices;
using OneFont.Fonts;

namespace OneFont.Shaping;

/// <summary>
/// Applies GSUB or GPOS lookups to a glyph run. Lookup processing follows the OpenType specification: lookups run in the order the
/// plan lists them; each walks the run left to right (type 8 right to left), skipping glyphs its flags exclude, and tries its
/// subtables in order until one applies. Contexts run nested lookups at the positions they matched.
/// </summary>
/// <remarks>
/// Fonts are untrusted. Every read goes through the bounds-checked <see cref="Be"/> helpers, a subtable that cannot be read is
/// skipped for that glyph, nesting is limited to <see cref="MaxDepth"/>, and the work done per run (<see cref="Exhausted"/>) and
/// the size the run may grow to are bounded, so a hostile table cannot hang or exhaust memory; it only stops being applied.
/// </remarks>
internal sealed partial class Engine
{
    /// <summary>How deep contexts may nest lookups inside lookups.</summary>
    public const int MaxDepth = 6;

    // Subtable attempts are the unit of work. A subtable that fails to read costs a lot more than one that does not, so it is
    // charged more: a table made only of broken subtables runs out of budget quickly.
    private const int BrokenSubtableCost = 2048;

    private LayoutTable _table;
    private Gdef? _gdef;
    private GlyphBuffer _buf;
    private int _numGlyphs;
    private bool _gpos;
    private long _maxOps;
    private long _ceiling;
    private int _maxGlyphs;
    private readonly int[][] _match = new int[MaxDepth + 2][];
    private bool _rtl;
    private uint _mask;
    private int _flags;

    // The lookup's flags, and above them what else makes a match look past the next glyph: zero means it is the next one.
    private int _walk;
    private const int WalkSyllable = 1 << 16, WalkJoiners = 1 << 17;
    private int _markSet;
    private int _value;
    private int _depth;
    private long _ops;

    // Work other than subtable attempts (long rule sets, ligature entries, ignored glyphs, moved records) has a budget of its own of
    // the same size, so that counting it does not move the point where the attempts run out.
    private long _extra;

    // The part of _ops charged for lookups passed over without being tried: it counts for the run but not for the call.
    private long _free;

    // Subtables whose filter ruled the glyph out: eight of them count as one for the call.
    private long _missed;
    private long _workStop;
    private long _extraStop;

    // Glyphs walked over, against ShapeBudget.MaxVisits.
    private long _visits;
    private long _visitStop;

    // Asking a mark filtering set or the mark attachment classes about a glyph is a search in the font, far dearer than walking
    // past it, and it happens for glyphs the lookup then skips, which no work counts.
    private const int MarkFilterVisits = 4;
    private ushort _ligCounter;
    private ShapeBudget? _budget;
    private long _moved;

    // The last base searched for, so a long stack of marks is not walked once per mark (positioning only: glyphs never move there).
    private int _baseFrom;
    private int _baseFound;
    private int _baseFlags;
    private int _baseSet;

    public Engine(LayoutTable table, Gdef? gdef, GlyphBuffer buffer, int numGlyphs, int textLength, bool rtl = false, ShapeBudget? budget = null)
    {
        Reset(table, gdef, buffer, numGlyphs, textLength, rtl, budget);
    }

    /// <summary>Points the engine at a new run, as the constructor does; the match arrays it grew are kept.</summary>
    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(_table), nameof(_buf))]
    public void Reset(LayoutTable table, Gdef? gdef, GlyphBuffer buffer, int numGlyphs, int textLength, bool rtl = false, ShapeBudget? budget = null)
    {
        _budget = budget;
        _moved = buffer.Moved;
        _baseFrom = -1;
        _rtl = rtl;
        _mask = 0;
        _flags = 0;
        _walk = 0;
        _markSet = 0;
        _value = 0;
        _depth = 0;
        _ops = 0;
        _extra = 0;
        _free = 0;
        _missed = 0;
        _visits = 0;
        _visitStop = long.MaxValue;
        _ligCounter = 0;
        Exhausted = false;
        KeepJoiners = false;
        WithinSyllable = false;
        _seeThrough = false;
        _table = table;
        _gdef = gdef;
        _buf = buffer;
        _numGlyphs = numGlyphs;
        _gpos = table.IsGpos;
        _ceiling = ShapeBudget.RunCeiling(Math.Max(textLength, buffer.Count));
        _maxOps = Math.Min(65536L + (1024L * Math.Max(textLength, buffer.Count)), _ceiling);
        _maxGlyphs = (int)Math.Min((8L * Math.Max(textLength, 1)) + 256, 1 << 24);
    }

    /// <summary>When set, zero width joiners and non-joiners are never skipped, whatever the lookup flags say, so they block a match.</summary>
    public bool KeepJoiners { get; set; }

    /// <summary>When set, a match (backtrack, input and lookahead) does not reach into another syllable.</summary>
    public bool WithinSyllable { get; set; }

    private bool _seeThrough;

    /// <summary>True once the run used up its work budget; the lookups after that point were not applied.</summary>
    public bool Exhausted { get; private set; }

    /// <summary>The attempts made since the last reset, as the call counts them.</summary>
    public long Work => _ops - _free + (_missed >> 3);

    private void Charge(long work)
    {
        _extra += work;
        if (_extra > _maxOps)
        {
            Exhausted = true;
        }
    }

    // Edits far from the previous one move many glyph records; 64 moved records are one unit of work.
    // What the call's other runs left. Skipped and passed-over glyphs can overshoot it by one lookup over the run at most.
    private void CheckCall()
    {
        if (Work > _workStop || _extra > _extraStop || _visits > _visitStop)
        {
            Exhausted = true;
        }
    }

    private void AfterAttempt()
    {
        CheckCall();
        long moved = _buf.Moved - _moved;
        if (moved >= 64)
        {
            _moved += moved;
            Charge(moved >> 6);
        }
    }

    /// <summary>Runs the planned lookups in order.</summary>
    public void Run(PlannedLookup[] lookups)
    {
        // Positioning looks through a joiner: it is there for substitution, and takes no room. Most runs have none, and pay nothing.
        _seeThrough = _gpos && (uint)_buf.CodePointBits >= 0x34F && HasJoiner();
        bool runSeesThrough = _seeThrough;
        int around = (WithinSyllable ? WalkSyllable : 0) | (_seeThrough ? WalkJoiners : 0);
        bool keep = KeepJoiners;

        // A table with very many lookups costs that much at every glyph, so its count widens the run's budget (up to 2,048 a glyph).
        _maxOps = Math.Min(_maxOps + ((long)Math.Min(lookups.Length, 2048) * _buf.Count), _ceiling);
        long startVisits = _visits;
        _visitStop = startVisits + (_budget?.MaxVisits ?? ShapeBudget.MinVisits);
        long start = Work;
        long startExtra = _extra;
        _workStop = _extraStop = long.MaxValue;
        if (_budget is { } call)
        {
            // What the call's other runs spent is not there to spend again.
            long work = call.MaxWork - (_gpos ? call.GposWork : call.GsubWork);
            long extra = call.MaxExtra - (_gpos ? call.GposExtra : call.GsubExtra);
            _workStop = start + work;
            _extraStop = startExtra + extra;
            _visitStop -= _gpos ? call.GposVisits : call.GsubVisits;
            Exhausted |= work <= 0 || extra <= 0;
        }

        foreach (PlannedLookup pl in lookups)
        {
            _visits += _buf.Count + 8;
            CheckCall();

            if (Exhausted)
            {
                break;
            }

            Lookup? lk = _table.GetLookup(pl.Index);
            if (lk is null || lk.Count == 0)
            {
                continue;
            }

            _value = pl.Value;
            _mask = pl.Mask;
            _flags = lk.Flags;
            _walk = _flags | around;
            _seeThrough = runSeesThrough;
            KeepJoiners = keep;
            if (pl.ThroughJoiners && HasJoiner())
            {
                (_seeThrough, KeepJoiners, _walk) = (true, false, _walk | WalkJoiners);
            }

            _markSet = lk.MarkSet;
            _depth = 0;
            try
            {
                RunLookup(lk);
            }
            catch (FontFormatException)
            {
                // Unreadable class data or the like: the rest of this lookup is skipped.
                _ops += BrokenSubtableCost;
            }
        }

        if (_budget is { } spent)
        {
            if (_gpos)
            {
                spent.GposWork += Work - start;
                spent.GposExtra += _extra - startExtra;
                spent.GposVisits += _visits - startVisits;
            }
            else
            {
                spent.GsubWork += Work - start;
                spent.GsubExtra += _extra - startExtra;
                spent.GsubVisits += _visits - startVisits;
            }
        }

        KeepJoiners = keep;
    }

    private void RunLookup(Lookup lk)
    {
        bool reverse = !_gpos && lk.Count > 0 && lk.Types[0] == 8;
        bool filtered = lk.FirstGlyphs is not null;
        if (reverse)
        {
            for (int i = _buf.Count - 1; i >= 0 && !Exhausted; i--)
            {
                if (i < _buf.Count && !Skip(i) && !Masked(i) && !PassOver(lk, filtered, i))
                {
                    TrySubtables(lk, i, out _);
                    AfterAttempt();
                }
            }

            return;
        }

        for (int i = 0; i < _buf.Count && !Exhausted;)
        {
            // Most glyphs cannot start most lookups, so a stretch of them is stepped over in one loop.
            if (filtered && !lk.MayStartAt(_buf[i].Glyph))
            {
                i = PassOverStretch(lk, i);
                continue;
            }

            if (Skip(i) || Masked(i))
            {
                i++;
                continue;
            }

            // A rule moves on past what it matched; only a deletion leaves the position where it was, and that shrinks the run.
            i = TrySubtables(lk, i, out int next) ? next : i + 1;
            AfterAttempt();
        }
    }

    // True when no subtable of the lookup can start a match at the glyph, so trying them would only fail. The attempts are still
    // charged to the work budget, so a run reaches the limit at the same glyph as it would by trying them.
    private bool PassOver(Lookup lk, bool filtered, int i)
    {
        if (!filtered || lk.MayStartAt(_buf[i].Glyph))
        {
            return false;
        }

        _ops += lk.Count;
        _free += Math.Max(lk.Count - 1, 0);
        if (_ops > _maxOps)
        {
            Exhausted = true;
        }

        return true;
    }

    // PassOver for the glyphs from i up to the next one a subtable could start at, charged together. The run ends at the same glyph
    // as it would when charged one glyph at a time. Returns where the stretch ended, which may also be where the buffer's storage splits.
    private int PassOverStretch(Lookup lk, int i)
    {
        ReadOnlySpan<GlyphInfo> glyphs = _buf.ContiguousFrom(i);
        bool everyGlyphCounts = (_walk & ~WalkSyllable) == 0 && _mask == 0;
        // A damaged subtable can leave the sum past the limit without ending the run: the next glyph that counts ends it, as when
        // charged one at a time.
        long room = Math.Max(0, _maxOps - _ops) / lk.Count;
        long passed = 0;
        int k = 0;
        while (k < glyphs.Length && passed <= room && !lk.MayStartAt(glyphs[k].Glyph))
        {
            // An ignored or masked glyph is stepped over free of charge.
            if (everyGlyphCounts || (!Skip(i + k) && !Masked(i + k)))
            {
                passed++;
            }

            k++;
        }

        _ops += passed * lk.Count;
        _free += passed * (lk.Count - 1);
        if (_ops > _maxOps)
        {
            Exhausted = true;
        }

        return i + k;
    }

    // A planned lookup with a mask only starts at glyphs that carry one of its bits; contexts and nested lookups are not masked.
    private bool Masked(int i) => _mask != 0 && (_buf[i].Mask & _mask) == 0;

    private bool TrySubtables(Lookup lk, int i, out int next)
    {
        next = i + 1;
        ulong[]? filters = lk.Filters;
        ulong low = 0, high = 0;
        if (filters is not null)
        {
            int glyph = _buf[i].Glyph;
            low = 1UL << (glyph & 63);
            high = 1UL << ((glyph >> 6) & 63);
        }

        for (int s = 0; s < lk.Count; s++)
        {
            // Subtables whose filter rules the glyph out are stepped over in one go, counting for the run as if each had been tried.
            if (filters is not null && ((filters[2 * s] & low) == 0 || (filters[(2 * s) + 1] & high) == 0))
            {
                int candidate = lk.NextSubtable(s + 1, low, high);
                _ops += candidate - s;
                _free += candidate - s;
                _missed += candidate - s;
                if (_ops > _maxOps)
                {
                    Exhausted = true;
                    return false;
                }

                s = candidate;
                if (s == lk.Count)
                {
                    break;
                }
            }

            byte type = lk.Types[s];

            // Skipped subtables count as work too: a lookup with tens of thousands of subtables the engine cannot use would
            // otherwise cost that many steps at every glyph for free.
            if (++_ops > _maxOps)
            {
                Exhausted = true;
                return false;
            }

            if (type == 0 || (!_gpos && type == 8 && _depth > 0))
            {
                continue;
            }

            try
            {
                if (ApplySubtable(type, lk.Offsets[s], i, out next))
                {
                    return true;
                }
            }
            catch (FontFormatException)
            {
                _ops += BrokenSubtableCost;
            }
        }

        return false;
    }

    private bool ApplySubtable(int type, int sub, int i, out int next)
    {
        next = i + 1;
        if (_gpos)
        {
            return type switch
            {
                1 => SinglePos(sub, i),
                2 => PairPos(sub, i, out next),
                3 => CursivePos(sub, i),
                4 => MarkToBase(sub, i),
                5 => MarkToLigature(sub, i),
                6 => MarkToMark(sub, i),
                7 => Context(sub, i, chained: false, out next),
                8 => Context(sub, i, chained: true, out next),
                _ => false,
            };
        }

        return type switch
        {
            1 => SingleSubst(sub, i),
            2 => MultipleSubst(sub, i, out next),
            3 => AlternateSubst(sub, i),
            4 => LigatureSubst(sub, i),
            5 => Context(sub, i, chained: false, out next),
            6 => Context(sub, i, chained: true, out next),
            8 => ReverseChainSubst(sub, i),
            _ => false,
        };
    }

    // ---- Glyph skipping (lookup flags, OpenType "LookupFlag") ----

    // Most lookups ignore nothing and most runs hold no joiner: the test for that is inlined.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool Skip(int i) => (_walk & ~WalkSyllable) != 0 && SkipIgnored(i);

    private bool SkipIgnored(int i)
    {
        int f = _flags;
        ref GlyphInfo g = ref _buf[i];
        if (_seeThrough && IsJoiner(g.CodePoint))
        {
            return true;
        }

        if (f == 0)
        {
            return false;
        }

        if (KeepJoiners && g.CodePoint is 0x200C or 0x200D)
        {
            return false;
        }

        switch (g.Class)
        {
            case Gdef.ClassBase:
                return (f & 0x2) != 0;
            case Gdef.ClassLigature:
                return (f & 0x4) != 0;
            case Gdef.ClassMark:
                if ((f & 0x8) != 0)
                {
                    return true;
                }

                if ((f & 0x10) != 0 && _gdef is not null)
                {
                    // A mark filtering set takes precedence over the mark attachment type. Without a GDEF table there are no
                    // sets, so the flag names nothing and the attachment type, if the lookup has one, decides.
                    _visits += MarkFilterVisits;
                    return !_gdef.InMarkSet(_markSet, g.Glyph);
                }

                if ((f & 0xFF00) != 0)
                {
                    // With no GDEF table no mark belongs to an attachment class, so every mark is skipped.
                    _visits += MarkFilterVisits;
                    return _gdef is null || _gdef.MarkAttachClass(g.Glyph) != (f >> 8);
                }

                return false;
            default:
                return false;
        }
    }

    // A lookup without flags ignores nothing, so the neighbor is the next glyph: kept small so that it is inlined.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int NextUnskipped(int i) => _walk == 0 ? i + 1 : NextPastIgnored(i);

    private int NextPastIgnored(int i)
    {
        int j = i + 1;
        while (j < _buf.Count && Skip(j))
        {
            j++;
        }

        // Stepping over a few ignored glyphs is free; a long stretch is work, four steps to a unit.
        if (j - i > 4)
        {
            Charge((j - i - 1) >> 2);
        }

        return WithinSyllable && j < _buf.Count && _buf[j].Syllable != _buf[i].Syllable ? _buf.Count : j;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int PrevUnskipped(int i) => _walk == 0 ? i - 1 : PrevPastIgnored(i);

    private int PrevPastIgnored(int i)
    {
        int j = i - 1;
        while (j >= 0 && Skip(j))
        {
            j--;
        }

        if (i - j > 4)
        {
            Charge((i - j - 1) >> 2);
        }

        return WithinSyllable && j >= 0 && _buf[j].Syllable != _buf[i].Syllable ? -1 : j;
    }

    // Attachment (GPOS lookup types 4 to 6). A mark belongs to the letter before it, so the ignore flags of a lookup do not lead
    // the search for what it attaches to past a letter: fonts set IgnoreBaseGlyphs or IgnoreLigatures on mark lookups to say what
    // may stand in a matched sequence, and a mark must not land on the letter or mark of an earlier one. The search passes only
    // marks that the mark filtering set or attachment type leaves out, and default ignorable characters the flags would skip.
    private bool SkipBeforeMark(int i)
    {
        ref GlyphInfo g = ref _buf[i];

        // A mark still reaches its letter past a non-joiner or a grapheme joiner; a zero width joiner keeps them apart.
        if (g.CodePoint is 0x200C or 0x34F)
        {
            return true;
        }

        if (g.CodePoint == 0x200D && _seeThrough && g.Class != Gdef.ClassMark)
        {
            return false;
        }

        if (g.Class != Gdef.ClassMark)
        {
            return IsDefaultIgnorable(g.CodePoint) && Skip(i);
        }

        if ((_flags & 0x10) != 0 && _gdef is not null)
        {
            _visits += MarkFilterVisits;
            return !_gdef.InMarkSet(_markSet, g.Glyph);
        }

        if ((_flags & 0xFF00) != 0)
        {
            _visits += MarkFilterVisits;
            return _gdef is null || _gdef.MarkAttachClass(g.Glyph) != (_flags >> 8);
        }

        return false;
    }

    private bool HasJoiner()
    {
        for (int i = 0; i < _buf.Count;)
        {
            ReadOnlySpan<GlyphInfo> glyphs = _buf.ContiguousFrom(i);
            foreach (ref readonly GlyphInfo g in glyphs)
            {
                if (IsJoiner(g.CodePoint))
                {
                    return true;
                }
            }

            i += glyphs.Length;
        }

        return false;
    }

    // U+034F, U+200C or U+200D. Letters of the scripts below U+034F are settled by the first comparison.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsJoiner(int cp) => cp >= 0x34F && (cp == 0x34F || (uint)(cp - 0x200C) <= 1);

    // Unicode's Default_Ignorable_Code_Point (DerivedCoreProperties.txt).
    internal static bool IsDefaultIgnorable(int cp) =>
        cp is 0xAD or 0x34F or 0x61C or 0x115F or 0x1160 or 0x17B4 or 0x17B5 or (>= 0x180B and <= 0x180F)
            or (>= 0x200B and <= 0x200F) or (>= 0x202A and <= 0x202E) or (>= 0x2060 and <= 0x206F) or 0x3164 or (>= 0xFE00 and <= 0xFE0F)
            or 0xFEFF or 0xFFA0 or (>= 0xFFF0 and <= 0xFFF8) or (>= 0x1BCA0 and <= 0x1BCA3) or (>= 0x1D173 and <= 0x1D17A)
            or (>= 0xE0000 and <= 0xE0FFF);

    // The mark that mark-to-mark attaches glyph i to, or -1 when a letter comes first: the second glyph of the lookup is a mark.
    private int PrecedingMark(int i)
    {
        int j = i - 1;
        if (_flags != 0 || _seeThrough)
        {
            while (j >= 0 && SkipBeforeMark(j))
            {
                j--;
            }

            if (i - j > 4)
            {
                Charge((i - j - 1) >> 2);
            }
        }

        return j >= 0 && _buf[j].Class == Gdef.ClassMark ? j : -1;
    }

    // The closest glyph before i that is not a mark, or -1.
    private int PrecedingBase(int i)
    {
        bool known = _baseFrom >= 0 && _baseFrom <= i && _baseFlags == _flags && _baseSet == _markSet;
        int floor = known ? _baseFrom : 0;
        int j = i - 1;
        while (j >= floor && (_buf[j].Class == Gdef.ClassMark || SkipBeforeMark(j)))
        {
            j--;
        }

        Charge((i - j - 1) >> 2);
        if (known && j < floor)
        {
            j = _baseFound;
        }

        (_baseFrom, _baseFound, _baseFlags, _baseSet) = (i, j, _flags, _markSet);
        return j;
    }

    private byte ClassFor(int glyph, byte fallback) =>
        _gdef is { HasGlyphClasses: true } gdef ? (byte)Math.Min(gdef.GlyphClass(glyph), 255) : fallback;

    private int[] MatchArray(int needed)
    {
        int[]? slot = _match[_depth];
        if (slot is null || slot.Length < needed)
        {
            slot = new int[Math.Max(needed, 8)];
            _match[_depth] = slot;
        }

        return slot;
    }

    // ---- Contexts and chained contexts (GSUB 5/6, GPOS 7/8) ----

    // How one element of a rule is compared with a glyph.
    private const int ByGlyph = 0;
    private const int ByClass = 1;
    private const int ByCoverage = 2;

    private bool Context(int sub, int i, bool chained, out int next)
    {
        next = i + 1;
        ReadOnlySpan<byte> d = _table.Data.Span;
        int format = Be.U16(d, sub);
        int glyph = _buf[i].Glyph;
        if (format == 1 || format == 2)
        {
            int ci = OtCommon.CoverageIndex(d, OtCommon.Offset16(d, sub, sub + 2), glyph);
            if (ci < 0)
            {
                return false;
            }

            int btCd = 0, inCd = 0, laCd = 0, setsField, setIndex, kind;
            if (format == 1)
            {
                kind = ByGlyph;
                setIndex = ci;
                setsField = sub + 4;
            }
            else
            {
                kind = ByClass;
                if (chained)
                {
                    btCd = OtCommon.Offset16(d, sub, sub + 4);
                    inCd = OtCommon.Offset16(d, sub, sub + 6);
                    laCd = OtCommon.Offset16(d, sub, sub + 8);
                    setsField = sub + 10;
                }
                else
                {
                    inCd = OtCommon.Offset16(d, sub, sub + 4);
                    setsField = sub + 6;
                }

                setIndex = _table.ClassOf(inCd, glyph);
            }

            if (setIndex >= Be.U16(d, setsField))
            {
                return false;
            }

            int set = OtCommon.Offset16(d, sub, setsField + 2 + (2 * setIndex));
            if (set == 0)
            {
                return false;
            }

            int ruleCount = Be.U16(d, set);
            for (int r = 0; r < ruleCount; r++)
            {
                // Most rule sets are short; past 64 rules each one tried is work.
                if (r >= 64)
                {
                    Charge(1);
                }

                int rule = OtCommon.Offset16(d, set, set + 2 + (2 * r));
                if (rule != 0 && TryRule(d, sub, rule, chained, kind, btCd, inCd, laCd, i, out next))
                {
                    return true;
                }

                if (Exhausted)
                {
                    return false;
                }
            }

            return false;
        }

        if (format == 3)
        {
            int btArr = 0, btCount = 0, laArr = 0, laCount = 0, inCount, inArr, p, substCount, rec;
            if (chained)
            {
                btCount = Be.U16(d, sub + 2);
                btArr = sub + 4;
                p = btArr + (2 * btCount);
                inCount = Be.U16(d, p);
                inArr = p + 2;
                p = inArr + (2 * inCount);
                laCount = Be.U16(d, p);
                laArr = p + 2;
                p = laArr + (2 * laCount);
                substCount = Be.U16(d, p);
                rec = p + 2;
            }
            else
            {
                inCount = Be.U16(d, sub + 2);
                substCount = Be.U16(d, sub + 4);
                inArr = sub + 6;
                rec = inArr + (2 * inCount);
            }

            if (inCount == 0 || !MatchAt(d, ByCoverage, inArr, 0, 0, sub, glyph))
            {
                return false;
            }

            return MatchAndRun(d, sub, ByCoverage, btArr, btCount, 0, inArr, inCount, 0, laArr, laCount, 0, rec, substCount, i, out next);
        }

        return false;
    }

    // A rule of a format 1 or 2 context: input elements after the first, optional backtrack and lookahead, then the lookup records.
    private bool TryRule(ReadOnlySpan<byte> d, int sub, int rule, bool chained, int kind, int btCd, int inCd, int laCd, int i, out int next)
    {
        next = i + 1;
        int p = rule;
        int btCount = 0, btArr = 0, laCount = 0, laArr = 0, inCount, inArr, substCount, rec;
        if (chained)
        {
            btCount = Be.U16(d, p);
            btArr = p + 2;
            p = btArr + (2 * btCount);
            inCount = Be.U16(d, p);
            if (inCount == 0)
            {
                return false;
            }

            inArr = p + 2;
            p = inArr + (2 * (inCount - 1));
            laCount = Be.U16(d, p);
            laArr = p + 2;
            p = laArr + (2 * laCount);
            substCount = Be.U16(d, p);
            rec = p + 2;
        }
        else
        {
            inCount = Be.U16(d, p);
            substCount = Be.U16(d, p + 2);
            if (inCount == 0)
            {
                return false;
            }

            inArr = p + 4;
            rec = inArr + (2 * (inCount - 1));
        }

        // Element k (k >= 1) of the input sits at inArr + 2 * (k - 1): shift the base so MatchAt can index it by k.
        return MatchAndRun(d, sub, kind, btArr, btCount, btCd, inArr - 2, inCount, inCd, laArr, laCount, laCd, rec, substCount, i, out next);
    }

    private static bool MatchAt(ReadOnlySpan<byte> d, int kind, int arr, int k, int classDef, int sub, int glyph)
    {
        int v = Be.U16(d, arr + (2 * k));
        switch (kind)
        {
            case ByGlyph:
                return glyph == v;
            case ByClass:
                return OtCommon.ClassOf(d, classDef, glyph) == v;
            default:
                return v != 0 && OtCommon.CoverageIndex(d, sub + v, glyph) >= 0;
        }
    }

    private bool MatchAndRun(
        ReadOnlySpan<byte> d, int sub, int kind, int btArr, int btCount, int btCd, int inArr, int inCount, int inCd,
        int laArr, int laCount, int laCd, int rec, int substCount, int i, out int next)
    {
        next = i + 1;
        if (inCount > _buf.Count || (long)rec + (4L * substCount) > d.Length)
        {
            return false;
        }

        int[] mp = MatchArray(inCount);
        mp[0] = i;
        int pos = i;
        for (int k = 1; k < inCount; k++)
        {
            pos = NextUnskipped(pos);
            if (pos >= _buf.Count || !MatchAt(d, kind, inArr, k, inCd, sub, _buf[pos].Glyph))
            {
                Charge(k >> 2);
                return false;
            }

            mp[k] = pos;
        }

        int last = pos;
        pos = i;
        for (int k = 0; k < btCount; k++)
        {
            pos = PrevUnskipped(pos);
            if (pos < 0 || !MatchAt(d, kind, btArr, k, btCd, sub, _buf[pos].Glyph))
            {
                Charge((inCount + k) >> 2);
                return false;
            }
        }

        pos = last;
        for (int k = 0; k < laCount; k++)
        {
            pos = NextUnskipped(pos);
            if (pos >= _buf.Count || !MatchAt(d, kind, laArr, k, laCd, sub, _buf[pos].Glyph))
            {
                Charge((inCount + btCount + k) >> 2);
                return false;
            }
        }

        Charge((inCount + btCount + laCount) >> 2);

        // The records apply in order, each to the run as the earlier ones left it (OpenType, SequenceLookupRecord: the index is a
        // position in the input sequence). While no nested lookup has changed the length of the run, the positions found while
        // matching are still right. Once one has inserted or deleted glyphs, the index counts again from the start of the match
        // through the glyphs the run has now, so a record never lands on a glyph that has moved.
        int totalDelta = 0;
        bool lengthChanged = false;
        for (int r = 0; r < substCount; r++)
        {
            // A rule with thousands of records that change nothing still costs the reading of them.
            if (r >= 64)
            {
                Charge(1);
                if (Exhausted)
                {
                    break;
                }
            }

            int seq = Be.U16(d, rec + (4 * r));
            int li = Be.U16(d, rec + (4 * r) + 2);
            if (seq >= inCount)
            {
                continue;
            }

            int at = i;
            if (!lengthChanged)
            {
                at = mp[seq];
            }
            else
            {
                for (int k = 0; k < seq && at < _buf.Count; k++)
                {
                    // Each step is work: a rule with thousands of records and a long sequence must not walk it for free.
                    if (++_ops > _maxOps)
                    {
                        Exhausted = true;
                        break;
                    }

                    at = NextUnskipped(at);
                }
            }

            if (Exhausted)
            {
                break;
            }

            if (at >= _buf.Count)
            {
                continue;
            }

            int before = _buf.Count;
            ApplyNested(li, at);
            AfterAttempt();
            int delta = _buf.Count - before;
            totalDelta += delta;
            lengthChanged |= delta != 0;
            if (Exhausted)
            {
                break;
            }
        }

        next = Math.Max(last + totalDelta + 1, i + 1);
        return true;
    }

    private void ApplyNested(int lookupIndex, int at)
    {
        if (_depth >= MaxDepth || at >= _buf.Count)
        {
            return;
        }

        Lookup? lk = _table.GetLookup(lookupIndex);
        if (lk is null)
        {
            return;
        }

        int savedFlags = _flags, savedSet = _markSet;
        _depth++;
        _flags = lk.Flags;
        _walk = (_walk & ~0xFFFF) | _flags;
        _markSet = lk.MarkSet;
        try
        {
            TrySubtables(lk, at, out _);
        }
        finally
        {
            _depth--;
            _flags = savedFlags;
            _walk = (_walk & ~0xFFFF) | savedFlags;
            _markSet = savedSet;
        }
    }
}
