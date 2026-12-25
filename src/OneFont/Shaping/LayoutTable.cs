using OneFont.Fonts;

namespace OneFont.Shaping;

/// <summary>One lookup of a GSUB or GPOS table: its flags and the absolute offsets of its subtables (extension subtables resolved).</summary>
internal sealed class Lookup
{
    // Two words per subtable: a bit for each value of the low six bits, and of the next six, of the glyphs it can start at.
    private readonly ulong[]? _digests;

    public Lookup(int flags, int markSet, int[] offsets, byte[] types, ulong[]? firstGlyphs = null, ulong[]? digests = null)
    {
        _digests = digests;
        Flags = flags;
        MarkSet = markSet;
        Offsets = offsets;
        Types = types;
        FirstGlyphs = firstGlyphs;
    }

    /// <summary>
    /// A bit set of every glyph some subtable of this lookup can start a match at (the first glyph's coverage), so a glyph outside it
    /// can be passed over without trying each subtable. Null when the set could not be worked out (a damaged subtable, an enormous
    /// coverage), in which case every glyph is tried.
    /// </summary>
    public ulong[]? FirstGlyphs { get; }

    /// <summary>Whether a subtable could start a match at <paramref name="glyph"/>. Only meaningful when <see cref="FirstGlyphs"/> is not null.</summary>
    public bool MayStartAt(int glyph)
    {
        ulong[] bits = FirstGlyphs!;
        int word = glyph >> 6;
        return (uint)word < (uint)bits.Length && (bits[word] & (1UL << (glyph & 63))) != 0;
    }

    /// <summary>Two words per subtable saying which glyphs it may start at; null when the subtables are not told apart.</summary>
    public ulong[]? Filters => _digests;

    /// <summary>
    /// The first subtable from <paramref name="s"/> on whose filter has both bits, or <see cref="Count"/>; the ones passed over certainly
    /// cannot start at the glyph the bits were made from. Only meaningful when <see cref="Filters"/> is not null.
    /// </summary>
    public int NextSubtable(int s, ulong low, ulong high)
    {
        ulong[] digests = _digests!;
        for (int k = 2 * s; k + 1 < digests.Length; k += 2)
        {
            if ((digests[k] & low) != 0 && (digests[k + 1] & high) != 0)
            {
                return k >> 1;
            }
        }

        return Count;
    }

    public int Flags { get; }

    /// <summary>The mark glyph set index, valid when <see cref="Flags"/> has the UseMarkFilteringSet bit.</summary>
    public int MarkSet { get; }

    public int[] Offsets { get; }

    /// <summary>The lookup type of each subtable (the extension's wrapped type when wrapped); 0 for an unknown type.</summary>
    public byte[] Types { get; }

    public int Count => Offsets.Length;
}

/// <summary>A lookup chosen by the enabled features, with the value the user gave the feature (1 = on; alternates use it as the 1-based choice).</summary>
/// <param name="Index">The lookup index.</param>
/// <param name="Value">The feature value.</param>
/// <param name="Mask">Zero for every glyph, else the glyphs whose <see cref="GlyphInfo.Mask"/> shares a bit with it.</param>
/// <param name="ThroughJoiners">Whether the lookup passes over joiners even in a shaper that keeps them.</param>
internal readonly record struct PlannedLookup(int Index, int Value, uint Mask = 0, bool ThroughJoiners = false);

/// <summary>
/// A GSUB or GPOS table: the script, feature and lookup lists of the OpenType layout common header (OpenType spec, "OpenType Layout
/// Common Table Formats"). Subtables are read in place; this class only walks the three lists.
/// </summary>
internal sealed class LayoutTable
{
    private readonly int _scriptList;
    private readonly int _featureList;
    private readonly int _lookupList;
    private readonly Lookup?[] _lookups;
    private readonly bool[] _parsed;
    private readonly Dictionary<int, int>? _substitutions;

    // The most subtables the lookups of one table may list in all; lookups past it (by index) are treated as absent. Lookups can
    // share their data, so a small table could otherwise ask for billions.
    private const int MaxSubtables = 1 << 18;

    // The lookups that fit under MaxSubtables.
    private readonly int _usableLookups;

    // What working out the lookups' first-glyph sets may still cost, in glyphs listed and words kept; a lookup past it has no set.
    private long _coverageBudget = 1L << 24;

    // Classes already worked out: pair kerning and class contexts search the same class definitions for the same glyphs over and over.
    // A slot holds the key it answers for, so a racing writer only ever leaves a whole, right answer.
    private const int ClassSlots = 1 << 12;
    private long[]? _classes;

    /// <summary>The class of <paramref name="glyph"/> in the class definition at <paramref name="cd"/>, as <see cref="OtCommon.ClassOf"/> reads it.</summary>
    public int ClassOf(int cd, int glyph)
    {
        // Offset 0 is no class definition; it also keeps the empty slot, 0, from matching any key. The key has 16 bits for the glyph.
        if (cd <= 0 || (uint)glyph > 0xFFFF)
        {
            return OtCommon.ClassOf(Data.Span, cd, glyph);
        }

        long[] cache = _classes ??= new long[ClassSlots];
        long key = ((long)cd << 32) | ((long)glyph << 16);
        int slot = (glyph ^ (cd << 5) ^ (cd >> 7)) & (ClassSlots - 1);
        long held = Volatile.Read(ref cache[slot]);
        if ((held & ~0xFFFFL) == key)
        {
            return (int)(held & 0xFFFF);
        }

        int found = OtCommon.ClassOf(Data.Span, cd, glyph);
        Volatile.Write(ref cache[slot], key | (uint)found);
        return found;
    }

    private LayoutTable(ReadOnlyMemory<byte> data, bool isGpos, int scriptList, int featureList, int lookupList, int lookupCount, Dictionary<int, int>? substitutions)
    {
        _substitutions = substitutions;
        Data = data;
        IsGpos = isGpos;
        _scriptList = scriptList;
        _featureList = featureList;
        _lookupList = lookupList;
        LookupCount = lookupCount;
        _lookups = new Lookup?[lookupCount];
        _parsed = new bool[lookupCount];
        _usableLookups = CountUsableLookups(data.Span, lookupList, lookupCount);
    }

    private static int CountUsableLookups(ReadOnlySpan<byte> d, int lookupList, int lookupCount)
    {
        long subtables = 0;
        for (int i = 0; i < lookupCount; i++)
        {
            int lookup = lookupList + Be.U16(d, lookupList + 2 + (2 * i));
            if (lookup <= d.Length - 6)
            {
                subtables += Be.U16(d, lookup + 4);
                if (subtables > MaxSubtables)
                {
                    return i;
                }
            }
        }

        return lookupCount;
    }

    public ReadOnlyMemory<byte> Data { get; }

    /// <summary>Whether a FeatureVariations record applies at the instance this table was read for.</summary>
    public bool HasFeatureSubstitutions => _substitutions is not null;

    public bool IsGpos { get; }

    public int LookupCount { get; }

    /// <summary>Reads the header; a table with an unusable header is ignored (null), as if the font had none.</summary>
    public static LayoutTable? Create(ReadOnlyMemory<byte> data, bool isGpos, float[]? coordinates = null)
    {
        try
        {
            ReadOnlySpan<byte> d = data.Span;
            if (d.Length < 10 || Be.U16(d, 0) != 1)
            {
                return null;
            }

            int scriptList = Be.U16(d, 4);
            int featureList = Be.U16(d, 6);
            int lookupList = Be.U16(d, 8);
            if (scriptList == 0 || featureList == 0 || lookupList == 0)
            {
                return null;
            }

            int lookupCount = Be.U16(d, lookupList);
            if (lookupList + 2L + (2L * lookupCount) > d.Length)
            {
                return null;
            }

            // Touch the other two list headers so a table that is cut off before them is rejected at once.
            _ = Be.U16(d, scriptList);
            _ = Be.U16(d, featureList);
            Dictionary<int, int>? substitutions = null;
            if (coordinates is { Length: > 0 } && Be.U16(d, 2) >= 1 && d.Length >= 14)
            {
                substitutions = FeatureVariationSubstitutions(d, Be.U32(d, 10), coordinates);
            }

            return new LayoutTable(data, isGpos, scriptList, featureList, lookupList, lookupCount, substitutions);
        }
        catch (FontFormatException)
        {
            return null;
        }
    }

    // FeatureVariations (OpenType 1.9, "FeatureVariations table"): the first record whose conditions all hold at these coordinates swaps
    // some feature tables for alternates. A damaged table is ignored.
    private static Dictionary<int, int>? FeatureVariationSubstitutions(ReadOnlySpan<byte> d, uint offset, float[] coords)
    {
        try
        {
            if (offset == 0 || offset > d.Length - 8)
            {
                return null;
            }

            int fv = (int)offset;
            uint count = Be.U32(d, fv + 4);
            if (count > 65535 || fv + 8L + (8L * count) > d.Length)
            {
                return null;
            }

            // Records may share one long condition set: records and conditions read are summed.
            int reads = MaxVariationReads;
            for (int r = 0; r < count; r++)
            {
                if (--reads < 0)
                {
                    return null;
                }

                long conditions = fv + (long)Be.U32(d, fv + 8 + (8 * r));
                if (conditions > d.Length - 2 || !ConditionsHold(d, (int)conditions, coords, ref reads))
                {
                    continue;
                }

                uint subOffset = Be.U32(d, fv + 12 + (8 * r));
                if (subOffset == 0)
                {
                    return null;
                }

                long sub = fv + (long)subOffset;
                if (sub > d.Length - 6)
                {
                    return null;
                }

                int n = Be.U16(d, (int)sub + 4);
                if (sub + 6L + (6L * n) > d.Length)
                {
                    return null;
                }

                var map = new Dictionary<int, int>(n);
                for (int i = 0; i < n; i++)
                {
                    int p = (int)sub + 6 + (6 * i);
                    map.TryAdd(Be.U16(d, p), (int)Math.Min(sub + Be.U32(d, p + 2), int.MaxValue));
                }

                return map;
            }

            return null;
        }
        catch (FontFormatException)
        {
            return null;
        }
    }

    private const int MaxVariationReads = 1 << 16;

    private static bool ConditionsHold(ReadOnlySpan<byte> d, int set, float[] coords, ref int reads)
    {
        int n = Be.U16(d, set);
        if (set + 2L + (4L * n) > d.Length)
        {
            throw Be.Truncated();
        }

        for (int i = 0; i < n; i++)
        {
            if (--reads < 0)
            {
                return false;
            }

            long c = set + (long)Be.U32(d, set + 2 + (4 * i));
            if (c > d.Length - 8 || Be.U16(d, (int)c) != 1)
            {
                // An unknown condition format means the set does not apply.
                return false;
            }

            int axis = Be.U16(d, (int)c + 2);
            float min = Be.I16(d, (int)c + 4) / 16384f;
            float max = Be.I16(d, (int)c + 6) / 16384f;
            float v = axis < coords.Length ? coords[axis] : 0;
            if (v < min || v > max)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Parses (once) the lookup at <paramref name="index"/>; null when the index is out of range or the lookup is malformed.</summary>
    public Lookup? GetLookup(int index)
    {
        if ((uint)index >= (uint)_usableLookups)
        {
            return null;
        }

        if (Volatile.Read(ref _parsed[index]))
        {
            return _lookups[index];
        }

        lock (_lookups)
        {
            if (!_parsed[index])
            {
                try
                {
                    _lookups[index] = ParseLookup(index);
                }
                catch (FontFormatException)
                {
                    // A lookup that cannot be read is skipped.
                }

                Volatile.Write(ref _parsed[index], true);
            }

            return _lookups[index];
        }
    }

    private Lookup ParseLookup(int index)
    {
        ReadOnlySpan<byte> d = Data.Span;
        int lookup = _lookupList + Be.U16(d, _lookupList + 2 + (2 * index));
        int type = Be.U16(d, lookup);
        int flags = Be.U16(d, lookup + 2);
        int count = Be.U16(d, lookup + 4);
        if (lookup + 6L + (2L * count) > d.Length)
        {
            throw Be.Truncated();
        }

        int markSet = (flags & 0x10) != 0 ? Be.U16(d, lookup + 6 + (2 * count)) : 0;
        int extension = IsGpos ? 9 : 7;
        int maxType = IsGpos ? 9 : 8;
        var offsets = new int[count];
        var types = new byte[count];
        for (int s = 0; s < count; s++)
        {
            int sub = lookup + Be.U16(d, lookup + 6 + (2 * s));
            int t = type;
            if (t == extension)
            {
                if (Be.U16(d, sub) != 1)
                {
                    continue;
                }

                t = Be.U16(d, sub + 2);
                long target = sub + (long)Be.U32(d, sub + 4);
                if (target >= d.Length)
                {
                    continue;
                }

                sub = (int)target;
                if (t == extension)
                {
                    continue; // an extension may not wrap another extension
                }
            }

            if (t < 1 || t > maxType)
            {
                continue;
            }

            offsets[s] = sub;
            types[s] = (byte)t;
        }

        // A lookup of one subtable is filtered by its first-glyph set alone.
        ulong[]? digests = count > 1 ? new ulong[2 * count] : null;
        ulong[]? first = BuildFirstGlyphs(d, IsGpos, offsets, types, digests, ref _coverageBudget);
        return new Lookup(flags, markSet, offsets, types, first, first is null ? null : digests);
    }

    // The glyphs a lookup can start at: the union of the coverage of each subtable's first glyph. Any read that fails, or a union
    // that would take too long to build, gives null so the engine goes on trying every glyph, as it would without the set.
    private static ulong[]? BuildFirstGlyphs(ReadOnlySpan<byte> d, bool gpos, int[] offsets, byte[] types, ulong[]? digests, ref long budget)
    {
        if (budget <= 0)
        {
            return null;
        }

        // One scratch set per thread; the lookup keeps a copy no longer than its highest glyph needs.
        ulong[] bits = t_bits ??= new ulong[1024];
        Array.Clear(bits);
        try
        {
            for (int s = 0; s < offsets.Length; s++)
            {
                int type = types[s];
                if (type == 0)
                {
                    continue;
                }

                int sub = offsets[s];
                int cov = 0;
                bool context = gpos ? type is 7 or 8 : type is 5 or 6;
                if (!context)
                {
                    cov = OtCommon.Offset16(d, sub, sub + 2);
                }
                else
                {
                    bool chained = gpos ? type == 8 : type == 6;
                    int format = Be.U16(d, sub);
                    if (format is 1 or 2)
                    {
                        cov = OtCommon.Offset16(d, sub, sub + 2);
                    }
                    else if (format == 3)
                    {
                        int inCount;
                        int inArr;
                        if (chained)
                        {
                            int p = sub + 4 + (2 * Be.U16(d, sub + 2));
                            inCount = Be.U16(d, p);
                            inArr = p + 2;
                        }
                        else
                        {
                            inCount = Be.U16(d, sub + 2);
                            inArr = sub + 6;
                        }

                        if (inCount > 0)
                        {
                            cov = OtCommon.Offset16(d, sub, inArr);
                        }
                    }
                }

                ulong low = ulong.MaxValue, high = ulong.MaxValue;
                if (cov != 0)
                {
                    low = high = 0;
                    if (!OtCommon.AddCoverage(d, cov, bits, ref budget, ref low, ref high))
                    {
                        return null;
                    }
                }

                if (digests is not null)
                {
                    digests[2 * s] = low;
                    digests[(2 * s) + 1] = high;
                }
            }
        }
        catch (FontFormatException)
        {
            return null;
        }

        int words = bits.AsSpan().LastIndexOfAnyExcept(0UL) + 1;
        budget -= words;
        return bits.AsSpan(0, words).ToArray();
    }

    [ThreadStatic]
    private static ulong[]? t_bits;

    /// <summary>
    /// Finds the script table for the first of <paramref name="scripts"/> the font has, then the language system for
    /// <paramref name="language"/> (the script's default when the font has no such language), and returns the feature-list indices
    /// it enables, with the required feature (or -1) in <paramref name="required"/>. Null when no script matches.
    /// </summary>
    public List<int>? FeatureIndices(ReadOnlySpan<uint> scripts, uint language, out int required)
    {
        required = -1;
        ReadOnlySpan<byte> d = Data.Span;
        int script = -1;
        foreach (uint tag in scripts)
        {
            script = FindScript(d, tag);
            if (script >= 0)
            {
                break;
            }
        }

        if (script < 0)
        {
            return null;
        }

        int langSys = -1;
        if (language != 0)
        {
            int n = Be.U16(d, script + 2);
            if (script + 4L + (6L * n) > d.Length)
            {
                throw Be.Truncated();
            }

            for (int i = 0; i < n; i++)
            {
                if (Be.U32(d, script + 4 + (6 * i)) == language)
                {
                    langSys = script + Be.U16(d, script + 8 + (6 * i));
                    break;
                }
            }
        }

        if (langSys < 0)
        {
            int def = Be.U16(d, script);
            if (def == 0)
            {
                return null;
            }

            langSys = script + def;
        }

        var result = new List<int>();
        int req = Be.U16(d, langSys + 2);
        if (req != 0xFFFF)
        {
            required = req;
            result.Add(req);
        }

        int count = Be.U16(d, langSys + 4);
        if (langSys + 6L + (2L * count) > d.Length)
        {
            throw Be.Truncated();
        }

        for (int i = 0; i < count; i++)
        {
            result.Add(Be.U16(d, langSys + 6 + (2 * i)));
        }

        return result;
    }

    private int FindScript(ReadOnlySpan<byte> d, uint tag)
    {
        int n = Be.U16(d, _scriptList);
        if (_scriptList + 2L + (6L * n) > d.Length)
        {
            throw Be.Truncated();
        }

        for (int i = 0; i < n; i++)
        {
            if (Be.U32(d, _scriptList + 2 + (6 * i)) == tag)
            {
                return _scriptList + Be.U16(d, _scriptList + 6 + (6 * i));
            }
        }

        return -1;
    }

    /// <summary>The tag of feature record <paramref name="featureIndex"/>, or 0 when the index is out of range.</summary>
    public uint FeatureTag(int featureIndex)
    {
        ReadOnlySpan<byte> d = Data.Span;
        int n = Be.U16(d, _featureList);
        return featureIndex < n ? Be.U32(d, _featureList + 2 + (6 * featureIndex)) : 0;
    }

    /// <summary>Adds the lookup indices of a feature to <paramref name="into"/>.</summary>
    public void AddFeatureLookups(int featureIndex, int value, SortedDictionary<int, int> into, ref int reads)
    {
        ReadOnlySpan<byte> d = Data.Span;
        int n = Be.U16(d, _featureList);
        if (featureIndex >= n)
        {
            return;
        }

        int feature = _featureList + Be.U16(d, _featureList + 2 + (6 * featureIndex) + 4);
        if (_substitutions is not null && _substitutions.TryGetValue(featureIndex, out int alternate))
        {
            feature = alternate;
        }

        int count = Be.U16(d, feature + 2);
        if (feature + 4L + (2L * count) > d.Length)
        {
            throw Be.Truncated();
        }

        count = Math.Min(count, reads);
        reads -= count;
        for (int i = 0; i < count; i++)
        {
            int li = Be.U16(d, feature + 4 + (2 * i));
            if (li < LookupCount)
            {
                into[li] = into.TryGetValue(li, out int old) ? Math.Max(old, value) : value;
            }
        }
    }
}
