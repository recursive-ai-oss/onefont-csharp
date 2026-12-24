using OneFont.Fonts;

namespace OneFont.Building;

/// <summary>Subsets the <c>glyf</c> and <c>loca</c> tables: composite closure, renumbering and rewriting.</summary>
internal static class TrueTypeSubset
{
    private const int ArgsAreWords = 0x0001;
    private const int HaveScale = 0x0008;
    private const int MoreComponents = 0x0020;
    private const int HaveXYScale = 0x0040;
    private const int HaveTwoByTwo = 0x0080;

    /// <summary>Reads the byte range of every glyph; <paramref name="shortLoca"/> says whether <c>loca</c> holds halved 16-bit offsets.</summary>
    public static (int Start, int End) GlyphRange(ReadOnlySpan<byte> loca, ReadOnlySpan<byte> glyf, bool shortLoca, int gid, int numGlyphs)
    {
        if ((uint)gid >= (uint)numGlyphs)
        {
            throw Be.Truncated();
        }

        long a, b;
        if (shortLoca)
        {
            a = 2L * Be.U16(loca, 2 * gid);
            b = 2L * Be.U16(loca, (2 * gid) + 2);
        }
        else
        {
            a = Be.U32(loca, 4 * gid);
            b = Be.U32(loca, (4 * gid) + 4);
        }

        if (b < a || b > glyf.Length)
        {
            if (b > glyf.Length && a <= glyf.Length)
            {
                b = glyf.Length;
            }
            else
            {
                return (0, 0);
            }
        }

        return ((int)a, (int)b);
    }

    /// <summary>Adds the components of composite glyphs, transitively, to <paramref name="keep"/> (a sorted set of glyph ids).</summary>
    public static void Close(SortedSet<int> keep, ReadOnlySpan<byte> loca, ReadOnlySpan<byte> glyf, bool shortLoca, int numGlyphs)
    {
        var queue = new Queue<int>(keep);
        // Glyphs may share their bytes, and each kept one is read here and copied into the result, so the lengths are added up.
        long left = (8L * glyf.Length) + 65536;
        while (queue.Count > 0)
        {
            int g = queue.Dequeue();
            (int s, int e) = GlyphRange(loca, glyf, shortLoca, g, numGlyphs);
            left -= e - s;
            if (left < 0)
            {
                throw new FontFormatException("The kept glyphs repeat too much of the glyf table.");
            }

            ReadOnlySpan<byte> d = glyf[s..e];
            if (d.Length < 10 || Be.I16(d, 0) >= 0)
            {
                continue;
            }

            int pos = 10;
            while (true)
            {
                int flags = Be.U16(d, pos);
                int comp = Be.U16(d, pos + 2);
                if (comp >= numGlyphs)
                {
                    throw new FontFormatException("A composite glyph refers to a glyph that does not exist.");
                }

                if (keep.Add(comp))
                {
                    queue.Enqueue(comp);
                }

                pos += 4 + ComponentTail(flags);
                if ((flags & MoreComponents) == 0)
                {
                    break;
                }
            }
        }
    }

    private static int ComponentTail(int flags)
    {
        int n = (flags & ArgsAreWords) != 0 ? 4 : 2;
        if ((flags & HaveScale) != 0)
        {
            n += 2;
        }
        else if ((flags & HaveXYScale) != 0)
        {
            n += 4;
        }
        else if ((flags & HaveTwoByTwo) != 0)
        {
            n += 8;
        }

        return n;
    }

    /// <summary>Builds the new <c>glyf</c> and <c>loca</c> for the kept glyphs (in <paramref name="order"/>), plus empty glyphs for <paramref name="extraEmpty"/>.</summary>
    public static (byte[] Glyf, byte[] Loca, bool ShortLoca) Rebuild(IReadOnlyList<int> order, int extraEmpty, Dictionary<int, int> newIds, ReadOnlySpan<byte> loca, ReadOnlySpan<byte> glyf, bool shortLoca, int numGlyphs)
    {
        var offsets = new List<int>(order.Count + extraEmpty + 1);
        var data = new ByteWriter(1024);
        foreach (int g in order)
        {
            offsets.Add(data.Length);
            (int s, int e) = GlyphRange(loca, glyf, shortLoca, g, numGlyphs);
            if (e - s >= 10)
            {
                byte[] copy = glyf[s..e].ToArray();
                if (Be.I16(copy, 0) < 0)
                {
                    int pos = 10;
                    while (true)
                    {
                        int flags = Be.U16(copy, pos);
                        int comp = Be.U16(copy, pos + 2);
                        int ni = newIds[comp];
                        copy[pos + 2] = (byte)(ni >> 8);
                        copy[pos + 3] = (byte)ni;
                        pos += 4 + ComponentTail(flags);
                        if ((flags & MoreComponents) == 0)
                        {
                            break;
                        }
                    }
                }

                data.Bytes(copy);
                data.Pad4();
            }
        }

        for (int i = 0; i < extraEmpty; i++)
        {
            offsets.Add(data.Length);
        }

        offsets.Add(data.Length);
        bool shortOut = data.Length <= 0x1FFFE;
        var lw = new ByteWriter(offsets.Count * 4);
        foreach (int o in offsets)
        {
            if (shortOut)
            {
                lw.U16(o / 2);
            }
            else
            {
                lw.U32((uint)o);
            }
        }

        return (data.ToArray(), lw.ToArray(), shortOut);
    }
}
