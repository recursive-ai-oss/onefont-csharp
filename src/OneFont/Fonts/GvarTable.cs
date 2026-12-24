namespace OneFont.Fonts;

/// <summary>
/// <c>gvar</c> (OpenType 1.9, "gvar"): per-glyph point deltas as tuple variations. Computes the deltas a glyph's points and its four
/// phantom points get at a set of normalized coordinates, including shared and private point numbers, intermediate regions, packed
/// deltas and interpolation of untouched points (IUP) for simple glyphs.
/// </summary>
internal sealed class GvarTable
{
    private const int MaxTuples = 4095;

    /// <summary>The most points all the tuples of one outline may process, composite components included.</summary>
    public const long MaxOutlineWork = 4_000_000;

    private readonly ReadOnlyMemory<byte> _data;
    private readonly int _axisCount;
    private readonly int _sharedCount;
    private readonly int _sharedOffset;
    private readonly int _glyphCount;
    private readonly bool _longOffsets;
    private readonly int _arrayOffset;

    private GvarTable(ReadOnlyMemory<byte> data, int axisCount, int sharedCount, int sharedOffset, int glyphCount, bool longOffsets, int arrayOffset)
    {
        _data = data;
        _axisCount = axisCount;
        _sharedCount = sharedCount;
        _sharedOffset = sharedOffset;
        _glyphCount = glyphCount;
        _longOffsets = longOffsets;
        _arrayOffset = arrayOffset;
    }

    /// <summary>Reads the header; null when it is unusable or its axis count differs from <c>fvar</c> (then the font has no glyph variations).</summary>
    public static GvarTable? Create(ReadOnlyMemory<byte> data, int axisCount)
    {
        try
        {
            ReadOnlySpan<byte> d = data.Span;
            if (d.Length < 20 || Be.U16(d, 0) != 1 || Be.U16(d, 4) != axisCount)
            {
                return null;
            }

            int sharedCount = Be.U16(d, 6);
            uint sharedOffset = Be.U32(d, 8);
            int glyphCount = Be.U16(d, 12);
            bool isLong = (Be.U16(d, 14) & 1) != 0;
            uint arrayOffset = Be.U32(d, 16);
            long offsetsEnd = 20L + ((glyphCount + 1L) * (isLong ? 4 : 2));
            if (offsetsEnd > d.Length || arrayOffset > d.Length || sharedOffset + (2L * axisCount * sharedCount) > d.Length)
            {
                return null;
            }

            return new GvarTable(data, axisCount, sharedCount, (int)sharedOffset, glyphCount, isLong, (int)arrayOffset);
        }
        catch (FontFormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Adds the deltas of <paramref name="glyph"/> to <paramref name="dx"/> and <paramref name="dy"/>, which have one slot per point of the
    /// glyph followed by the four phantom points (they must be zero on entry). Returns false when the glyph has no variation data.
    /// </summary>
    /// <param name="glyph">The glyph id.</param>
    /// <param name="coords">The normalized coordinates.</param>
    /// <param name="ox">The original x of the glyph's points (without phantom points); empty for a composite glyph.</param>
    /// <param name="oy">The original y of the glyph's points.</param>
    /// <param name="contourEnds">The last point of each contour, for interpolation; empty for a composite, whose deltas are never interpolated.</param>
    /// <param name="dx">Receives the x deltas.</param>
    /// <param name="dy">Receives the y deltas.</param>
    /// <param name="work">The work done on this outline so far: axes per tuple header read and points per tuple applied.</param>
    public bool GetDeltas(int glyph, ReadOnlySpan<float> coords, ReadOnlySpan<float> ox, ReadOnlySpan<float> oy, ReadOnlySpan<int> contourEnds, float[] dx, float[] dy, ref long work)
    {
        if ((uint)glyph >= (uint)_glyphCount)
        {
            return false;
        }

        ReadOnlySpan<byte> table = _data.Span;
        long start, end;
        if (_longOffsets)
        {
            start = Be.U32(table, 20 + (4 * glyph));
            end = Be.U32(table, 24 + (4 * glyph));
        }
        else
        {
            start = 2L * Be.U16(table, 20 + (2 * glyph));
            end = 2L * Be.U16(table, 22 + (2 * glyph));
        }

        if (end <= start)
        {
            return false;
        }

        ReadOnlySpan<byte> g = Be.Slice(table, _arrayOffset + start, end - start);
        int pointCount = dx.Length;
        int tupleField = Be.U16(g, 0);
        int tupleCount = tupleField & 0xFFF;
        int serialized = Be.U16(g, 2);
        if (tupleCount > MaxTuples)
        {
            throw new FontFormatException("A glyph has too many variation tuples.");
        }

        int sp = serialized;
        int[]? sharedPoints = null;
        bool haveShared = (tupleField & 0x8000) != 0;
        if (haveShared)
        {
            sharedPoints = ReadPoints(g, ref sp, pointCount);
        }

        bool any = false;
        int hp = 4;
        var peak = new float[_axisCount];
        var from = new float[_axisCount];
        var to = new float[_axisCount];
        float[]? tx = null, ty = null, xBuffer = null, yBuffer = null;
        bool[]? touched = null;
        for (int t = 0; t < tupleCount; t++)
        {
            Charge(ref work, _axisCount);
            int dataSize = Be.U16(g, hp);
            int index = Be.U16(g, hp + 2);
            hp += 4;
            if ((index & 0x8000) != 0)
            {
                for (int a = 0; a < _axisCount; a++)
                {
                    peak[a] = Be.I16(g, hp) / 16384f;
                    hp += 2;
                }
            }
            else
            {
                int si = index & 0xFFF;
                bool ok = si < _sharedCount;
                for (int a = 0; a < _axisCount; a++)
                {
                    peak[a] = ok ? Be.I16(table, _sharedOffset + (2 * ((si * _axisCount) + a))) / 16384f : 0;
                }

                if (!ok)
                {
                    // An index outside the shared tuples makes the tuple unusable; its data is skipped.
                    if ((index & 0x4000) != 0)
                    {
                        hp += 4 * _axisCount;
                    }

                    sp += dataSize;
                    continue;
                }
            }

            bool intermediate = (index & 0x4000) != 0;
            if (intermediate)
            {
                for (int a = 0; a < _axisCount; a++)
                {
                    from[a] = Be.I16(g, hp + (2 * a)) / 16384f;
                    to[a] = Be.I16(g, hp + (2 * _axisCount) + (2 * a)) / 16384f;
                }

                hp += 4 * _axisCount;
            }

            int dataStart = sp;
            if ((long)dataStart + dataSize > g.Length)
            {
                throw Be.Truncated();
            }

            sp += dataSize;
            float scalar = TupleScalar(coords, peak, from, to, intermediate);
            if (scalar == 0)
            {
                continue;
            }

            Charge(ref work, pointCount);
            int tp = dataStart;
            int[]? points = sharedPoints;
            if ((index & 0x2000) != 0)
            {
                points = ReadPoints(g, ref tp, pointCount);
            }
            else if (!haveShared)
            {
                // No shared and no private numbers: the tuple covers every point.
                points = null;
            }

            int n = points?.Length ?? pointCount;
            // One pair of buffers for all the tuples: a glyph may have thousands of them over tens of thousands of points.
            Span<float> xs = (xBuffer ??= new float[pointCount]).AsSpan(0, n);
            Span<float> ys = (yBuffer ??= new float[pointCount]).AsSpan(0, n);
            xs.Clear();
            ys.Clear();
            ReadDeltas(g, ref tp, xs);
            ReadDeltas(g, ref tp, ys);
            any = true;

            if (points is null)
            {
                for (int i = 0; i < n; i++)
                {
                    dx[i] += scalar * xs[i];
                    dy[i] += scalar * ys[i];
                }

                continue;
            }

            if (contourEnds.IsEmpty)
            {
                for (int i = 0; i < n; i++)
                {
                    dx[points[i]] += scalar * xs[i];
                    dy[points[i]] += scalar * ys[i];
                }

                continue;
            }

            // Sparse deltas on a simple glyph: points the tuple does not name are interpolated between the ones it does (IUP).
            if (tx is null || ty is null || touched is null)
            {
                tx = new float[pointCount];
                ty = new float[pointCount];
                touched = new bool[pointCount];
            }
            else
            {
                Array.Clear(tx);
                Array.Clear(ty);
                Array.Clear(touched);
            }

            for (int i = 0; i < n; i++)
            {
                tx[points[i]] = xs[i];
                ty[points[i]] = ys[i];
                touched[points[i]] = true;
            }

            Interpolate(contourEnds, ox, oy, tx, ty, touched);
            for (int i = 0; i < pointCount; i++)
            {
                dx[i] += scalar * tx[i];
                dy[i] += scalar * ty[i];
            }
        }

        return any;
    }

    // OpenType 1.9, "Tuple variation store": the scalar of a tuple is the product over axes of how far the coordinate is inside the region.
    private static float TupleScalar(ReadOnlySpan<float> coords, float[] peak, float[] from, float[] to, bool intermediate)
    {
        float scalar = 1;
        for (int a = 0; a < peak.Length; a++)
        {
            float p = peak[a];
            if (p == 0)
            {
                continue;
            }

            float v = a < coords.Length ? coords[a] : 0;
            if (v == p)
            {
                continue;
            }

            float lo, hi;
            if (intermediate)
            {
                lo = from[a];
                hi = to[a];
                if (lo > p || p > hi)
                {
                    continue;
                }
            }
            else
            {
                lo = Math.Min(0, p);
                hi = Math.Max(0, p);
            }

            if (v <= lo || v >= hi)
            {
                return 0;
            }

            scalar *= v < p ? (v - lo) / (p - lo) : (hi - v) / (hi - p);
        }

        return scalar;
    }

    // Packed point numbers: a count, then runs of byte or word deltas from the previous number. A count of 0 means every point (null).
    private static int[]? ReadPoints(ReadOnlySpan<byte> g, ref int p, int pointCount)
    {
        int count = Be.U8(g, p++);
        if (count >= 0x80)
        {
            count = ((count & 0x7F) << 8) | Be.U8(g, p++);
        }

        if (count == 0)
        {
            return null;
        }

        if (count > pointCount)
        {
            throw new FontFormatException("A variation tuple names more points than the glyph has.");
        }

        var points = new int[count];
        int n = 0;
        int last = 0;
        while (n < count)
        {
            int control = Be.U8(g, p++);
            int run = (control & 0x7F) + 1;
            bool words = (control & 0x80) != 0;
            if (n + run > count)
            {
                throw new FontFormatException("A variation point run passes the point count.");
            }

            for (int i = 0; i < run; i++)
            {
                int delta;
                if (words)
                {
                    delta = Be.U16(g, p);
                    p += 2;
                }
                else
                {
                    delta = Be.U8(g, p++);
                }

                last += delta;
                if (last >= pointCount)
                {
                    throw new FontFormatException("A variation point number is out of range.");
                }

                points[n++] = last;
            }
        }

        return points;
    }

    private static void Charge(ref long work, int more)
    {
        work += more;
        if (work > MaxOutlineWork)
        {
            throw new FontFormatException("A glyph has too much variation data.");
        }
    }

    // Packed deltas: runs of zeros, bytes or words.
    private static void ReadDeltas(ReadOnlySpan<byte> g, ref int p, Span<float> into)
    {
        int n = 0;
        while (n < into.Length)
        {
            int control = Be.U8(g, p++);
            int run = (control & 0x3F) + 1;
            if (n + run > into.Length)
            {
                throw new FontFormatException("A variation delta run passes the point count.");
            }

            if ((control & 0x80) != 0)
            {
                n += run;
            }
            else if ((control & 0x40) != 0)
            {
                for (int i = 0; i < run; i++)
                {
                    into[n++] = Be.I16(g, p);
                    p += 2;
                }
            }
            else
            {
                for (int i = 0; i < run; i++)
                {
                    into[n++] = Be.I8(g, p++);
                }
            }
        }
    }

    // Interpolation of untouched points (the TrueType "IUP" rule): per contour, a point between two touched ones takes a delta in proportion
    // to its position between them; outside their range it takes the delta of the nearer one. One touched point moves the whole contour.
    private static void Interpolate(ReadOnlySpan<int> ends, ReadOnlySpan<float> ox, ReadOnlySpan<float> oy, float[] dx, float[] dy, bool[] touched)
    {
        int start = 0;
        foreach (int end in ends)
        {
            if (end >= start && end < ox.Length)
            {
                InterpolateContour(start, end, ox, dx, touched);
                InterpolateContour(start, end, oy, dy, touched);
            }

            start = end + 1;
        }
    }

    private static void InterpolateContour(int start, int end, ReadOnlySpan<float> orig, float[] delta, bool[] touched)
    {
        int first = -1, count = 0;
        for (int i = start; i <= end; i++)
        {
            if (touched[i])
            {
                if (first < 0)
                {
                    first = i;
                }

                count++;
            }
        }

        if (count == 0)
        {
            return;
        }

        if (count == 1)
        {
            for (int i = start; i <= end; i++)
            {
                delta[i] = delta[first];
            }

            return;
        }

        int a = first;
        for (int seen = 0; seen < count; seen++)
        {
            int b = a;
            do
            {
                b = b == end ? start : b + 1;
            }
            while (!touched[b]);

            int i = a == end ? start : a + 1;
            while (i != b)
            {
                delta[i] = Iup(orig[a], orig[b], delta[a], delta[b], orig[i]);
                i = i == end ? start : i + 1;
            }

            a = b;
        }
    }

    private static float Iup(float c1, float c2, float d1, float d2, float c)
    {
        if (c1 == c2)
        {
            return d1 == d2 ? d1 : 0;
        }

        if (c1 > c2)
        {
            (c1, c2) = (c2, c1);
            (d1, d2) = (d2, d1);
        }

        if (c <= c1)
        {
            return d1;
        }

        if (c >= c2)
        {
            return d2;
        }

        return d1 + ((d2 - d1) * ((c - c1) / (c2 - c1)));
    }
}
