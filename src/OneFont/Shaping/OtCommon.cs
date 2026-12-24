using OneFont.Fonts;

namespace OneFont.Shaping;

/// <summary>
/// Coverage tables and class definitions shared by GDEF, GSUB and GPOS (OpenType "Common Table Formats"). Offsets are absolute
/// positions in the table; 0 stands for a null offset. Every read is bounds-checked, so a hostile table can only throw
/// <see cref="FontFormatException"/>.
/// </summary>
internal static class OtCommon
{
    /// <summary>The position of <paramref name="glyph"/> in the coverage table at <paramref name="cov"/>, or -1.</summary>
    public static int CoverageIndex(ReadOnlySpan<byte> d, int cov, int glyph)
    {
        if (cov == 0 || glyph < 0)
        {
            return -1;
        }

        int fmt = Be.U16(d, cov);
        int n = Be.U16(d, cov + 2);
        if (fmt == 1)
        {
            if (cov + 4L + (2L * n) > d.Length)
            {
                throw Be.Truncated();
            }

            int lo = 0, hi = n - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                int g = Be.U16(d, cov + 4 + (2 * mid));
                if (g == glyph)
                {
                    return mid;
                }

                if (g < glyph)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            return -1;
        }

        if (fmt == 2)
        {
            if (cov + 4L + (6L * n) > d.Length)
            {
                throw Be.Truncated();
            }

            int lo = 0, hi = n - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                int p = cov + 4 + (6 * mid);
                int s = Be.U16(d, p);
                int e = Be.U16(d, p + 2);
                if (glyph < s)
                {
                    hi = mid - 1;
                }
                else if (glyph > e)
                {
                    lo = mid + 1;
                }
                else
                {
                    return Be.U16(d, p + 4) + (glyph - s);
                }
            }
        }

        return -1;
    }

    /// <summary>
    /// Sets the bit of every glyph the coverage table at <paramref name="cov"/> lists, in a 65536-bit set. Truncated tables throw like
    /// <see cref="CoverageIndex"/>. Returns false when the table has more glyphs than <paramref name="budget"/> allows (which it uses up).
    /// </summary>
    public static bool AddCoverage(ReadOnlySpan<byte> d, int cov, ulong[] bits, ref long budget, ref ulong low, ref ulong high)
    {
        int fmt = Be.U16(d, cov);
        int n = Be.U16(d, cov + 2);
        if (fmt == 1)
        {
            if (cov + 4L + (2L * n) > d.Length)
            {
                throw Be.Truncated();
            }

            budget -= n;
            for (int i = 0; i < n && budget >= 0; i++)
            {
                int g = Be.U16(d, cov + 4 + (2 * i));
                bits[g >> 6] |= 1UL << (g & 63);
                low |= 1UL << (g & 63);
                high |= 1UL << ((g >> 6) & 63);
            }

            return budget >= 0;
        }

        if (fmt == 2)
        {
            if (cov + 4L + (6L * n) > d.Length)
            {
                throw Be.Truncated();
            }

            budget -= n;
            for (int i = 0; i < n && budget >= 0; i++)
            {
                int p = cov + 4 + (6 * i);
                int s = Be.U16(d, p);
                int e = Be.U16(d, p + 2);
                if (e < s)
                {
                    continue;
                }

                budget -= (e - s) + 1;
                if (budget < 0)
                {
                    return false;
                }

                for (int g = s; g <= e; g++)
                {
                    bits[g >> 6] |= 1UL << (g & 63);
                    low |= 1UL << (g & 63);
                    high |= 1UL << ((g >> 6) & 63);
                }
            }

            return budget >= 0;
        }

        return true;
    }

    /// <summary>The class of <paramref name="glyph"/> in the class definition at <paramref name="cd"/>; 0 when absent or null.</summary>
    public static int ClassOf(ReadOnlySpan<byte> d, int cd, int glyph)
    {
        if (cd == 0)
        {
            return 0;
        }

        int fmt = Be.U16(d, cd);
        if (fmt == 1)
        {
            int start = Be.U16(d, cd + 2);
            int n = Be.U16(d, cd + 4);
            int i = glyph - start;
            return i >= 0 && i < n ? Be.U16(d, cd + 6 + (2 * i)) : 0;
        }

        if (fmt == 2)
        {
            int n = Be.U16(d, cd + 2);
            if (cd + 4L + (6L * n) > d.Length)
            {
                throw Be.Truncated();
            }

            int lo = 0, hi = n - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                int p = cd + 4 + (6 * mid);
                int s = Be.U16(d, p);
                int e = Be.U16(d, p + 2);
                if (glyph < s)
                {
                    hi = mid - 1;
                }
                else if (glyph > e)
                {
                    lo = mid + 1;
                }
                else
                {
                    return Be.U16(d, p + 4);
                }
            }
        }

        return 0;
    }

    /// <summary>An absolute offset from a base and a 16-bit relative offset stored at <paramref name="field"/>; 0 when the stored offset is null.</summary>
    public static int Offset16(ReadOnlySpan<byte> d, int baseOffset, int field)
    {
        int rel = Be.U16(d, field);
        return rel == 0 ? 0 : baseOffset + rel;
    }
}

/// <summary>
/// The Glyph Definition table: glyph classes (base, ligature, mark, component), mark attachment classes and mark glyph sets, which
/// lookup flags use to skip glyphs. A table whose header is unusable is treated as absent.
/// </summary>
internal sealed class Gdef
{
    public const int ClassBase = 1;
    public const int ClassLigature = 2;
    public const int ClassMark = 3;
    public const int ClassComponent = 4;

    private readonly ReadOnlyMemory<byte> _data;
    private readonly int _classDef;
    private readonly int _markAttachClassDef;
    private readonly int[] _markSets;
    private bool _classBroken;
    private bool _attachBroken;

    private Gdef(ReadOnlyMemory<byte> data, int classDef, int markAttach, int[] markSets, ItemVariationStore? variations, float[] coordinates)
    {
        Variations = variations;
        Coordinates = coordinates;
        _data = data;
        _classDef = classDef;
        _markAttachClassDef = markAttach;
        _markSets = markSets;
    }

    /// <summary>Whether the table defines glyph classes at all. When it does not, the shaper derives them from the characters.</summary>
    public bool HasGlyphClasses => _classDef != 0;

    /// <summary>The ItemVariationStore (GDEF 1.3) that the variation indices of GPOS value records and anchors point into; null when there is none or the face is at its default instance.</summary>
    public ItemVariationStore? Variations { get; }

    /// <summary>The normalized coordinates of the instance the layout runs at.</summary>
    public float[] Coordinates { get; }

    public static Gdef? Create(ReadOnlyMemory<byte> data, float[]? coordinates = null)
    {
        try
        {
            ReadOnlySpan<byte> d = data.Span;
            if (d.Length < 12 || Be.U16(d, 0) != 1)
            {
                return null;
            }

            int minor = Be.U16(d, 2);
            int classDef = OtCommon.Offset16(d, 0, 4);
            int markAttach = OtCommon.Offset16(d, 0, 10);
            int[] sets = [];
            if (minor >= 2 && d.Length >= 14)
            {
                int ms = OtCommon.Offset16(d, 0, 12);
                if (ms != 0 && Be.U16(d, ms) == 1)
                {
                    int n = Be.U16(d, ms + 2);
                    if (ms + 4L + (4L * n) > d.Length)
                    {
                        throw Be.Truncated();
                    }

                    sets = new int[n];
                    for (int i = 0; i < n; i++)
                    {
                        long off = ms + (long)Be.U32(d, ms + 4 + (4 * i));
                        sets[i] = off < d.Length ? (int)off : 0;
                    }
                }
            }

            ItemVariationStore? store = null;
            if (coordinates is { Length: > 0 } && minor >= 3 && d.Length >= 18)
            {
                store = ItemVariationStore.Create(data, Be.U32(d, 14));
            }

            return new Gdef(data, classDef, markAttach, sets, store, coordinates ?? []);
        }
        catch (FontFormatException)
        {
            return null;
        }
    }

    /// <summary>The GDEF class of a glyph, 0 when it has none or the class data is damaged.</summary>
    public int GlyphClass(int glyph)
    {
        if (_classBroken)
        {
            return 0;
        }

        // Classes are remembered per glyph (stored plus one; zero means not looked up yet). A racing thread writes the same value.
        if ((uint)glyph < 1U << 16)
        {
            byte[] cache = _classCache ??= new byte[1 << 16];
            int cached = cache[glyph];
            if (cached == 0)
            {
                int read = Read(ref _classBroken, _classDef, glyph);
                if (read < 254 && !_classBroken)
                {
                    cache[glyph] = (byte)(read + 1);
                }

                return read;
            }

            return cached - 1;
        }

        return Read(ref _classBroken, _classDef, glyph);
    }

    private byte[]? _classCache;

    // Answers of the two searches lookup flags make for every mark, a slot per low bits of glyph and set. A slot holds the key
    // it answers for, so a racing writer only ever leaves a whole, right answer.
    private const int Slots = 1 << 12;
    private long[]? _markSetCache;
    private long[]? _attachCache;

    public int MarkAttachClass(int glyph)
    {
        long[] cache = _attachCache ??= new long[Slots];
        long key = (long)(glyph + 1) << 16;
        long held = Volatile.Read(ref cache[glyph & (Slots - 1)]);
        if ((held & ~0xFFFFL) == key)
        {
            return (int)(held & 0xFFFF);
        }

        int read = Read(ref _attachBroken, _markAttachClassDef, glyph);
        Volatile.Write(ref cache[glyph & (Slots - 1)], key | (uint)(read & 0xFFFF));
        return read;
    }

    public bool InMarkSet(int set, int glyph)
    {
        if ((uint)set >= (uint)_markSets.Length)
        {
            return false;
        }

        long[] cache = _markSetCache ??= new long[Slots];
        int slot = (glyph ^ (set << 6)) & (Slots - 1);
        long key = ((((long)set << 32) | (uint)glyph) + 1) << 1;
        long held = Volatile.Read(ref cache[slot]);
        if ((held & ~1L) == key)
        {
            return (held & 1) != 0;
        }

        bool found;
        try
        {
            found = OtCommon.CoverageIndex(_data.Span, _markSets[set], glyph) >= 0;
        }
        catch (FontFormatException)
        {
            found = false;
        }

        Volatile.Write(ref cache[slot], key | (found ? 1L : 0L));
        return found;
    }

    // Damaged class data reads as "no class" from the first failure on, without paying for an exception per glyph.
    private int Read(ref bool broken, int classDef, int glyph)
    {
        if (broken)
        {
            return 0;
        }

        try
        {
            return OtCommon.ClassOf(_data.Span, classDef, glyph);
        }
        catch (FontFormatException)
        {
            broken = true;
            return 0;
        }
    }
}
