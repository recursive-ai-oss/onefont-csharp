using System.Buffers;

namespace OneFont;

/// <summary>
/// Tight bounds and band intercepts of an outline, computed straight from its segments. Curves are handled analytically: each one is
/// cut where its y (and x) derivative vanishes, so the pieces are monotone and the extents, the band clipping and the scanline
/// crossings are exact to double precision (a bisection of at most 60 steps on a monotone piece). Nothing here allocates once the
/// array pool is warm, nothing recurses, and the work is O(n log n) in the number of segments.
/// </summary>
internal static class GlyphInk
{
    private const int Line = 1;
    private const int Quad = 2;
    private const int Cubic = 3;
    private const double MaxCoordinate = 1e8;

    /// <summary>The exact extents of the outline's curves; <c>default</c> when it has no segments.</summary>
    public static GlyphBounds Bounds(GlyphOutline outline)
    {
        if (outline.Verbs.Length == 0)
        {
            return default;
        }

        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        bool any = false;
        Span<double> roots = stackalloc double[2];
        var cur = new Cursor(outline);
        while (cur.Next(out Seg s))
        {
            any = true;
            Include(s.X0, s.Y0);
            Include(s.X3, s.Y3);
            if (s.Kind == Line)
            {
                continue;
            }

            int n = Extrema(s.Kind, s.X0, s.X1, s.X2, s.X3, roots);
            for (int i = 0; i < n; i++)
            {
                Include(At(s.Kind, s.X0, s.X1, s.X2, s.X3, roots[i]), At(s.Kind, s.Y0, s.Y1, s.Y2, s.Y3, roots[i]));
            }

            n = Extrema(s.Kind, s.Y0, s.Y1, s.Y2, s.Y3, roots);
            for (int i = 0; i < n; i++)
            {
                Include(At(s.Kind, s.X0, s.X1, s.X2, s.X3, roots[i]), At(s.Kind, s.Y0, s.Y1, s.Y2, s.Y3, roots[i]));
            }
        }

        return any ? new GlyphBounds((float)minX, (float)minY, (float)maxX, (float)maxY) : default;

        void Include(double x, double y)
        {
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y);
            maxY = Math.Max(maxY, y);
        }
    }

    /// <summary>
    /// The x-intervals where the filled outline (nonzero winding) lies inside the open band: the projection onto x of the ink with
    /// <paramref name="bottomValue"/> &lt; y &lt; <paramref name="topValue"/>, closed. Returns the number of floats the whole answer needs.
    /// </summary>
    public static int Intercepts(GlyphOutline outline, float bottomValue, float topValue, Span<float> destination)
    {
        if (!(bottomValue < topValue) || outline.Verbs.Length == 0)
        {
            return 0;
        }

        double bottom = Math.Max(bottomValue, -MaxCoordinate);
        double top = Math.Min(topValue, MaxCoordinate);
        if (!(bottom < top))
        {
            return 0;
        }

        // Why boundary pieces suffice: the projection of the ink inside the band is reached, for every x, by the highest ink point on
        // that vertical line, which lies on an edge inside the band or on the band's top line. So the answer is the union of the x-extents
        // of the edges clipped to the band and of the filled spans of the scanlines just under the top and just over the bottom.
        var lo = new PoolList();
        var hi = new PoolList();
        var bottomX = new PoolList();
        var bottomDir = new PoolList();
        var topX = new PoolList();
        var topDir = new PoolList();
        try
        {
            Span<double> ts = stackalloc double[4];
            Span<double> roots = stackalloc double[2];
            var cur = new Cursor(outline);
            while (cur.Next(out Seg s))
            {
                // Pieces on which y is monotone.
                int k = Extrema(s.Kind, s.Y0, s.Y1, s.Y2, s.Y3, roots);
                int n = 0;
                ts[n++] = 0;
                if (k == 2 && roots[0] > roots[1])
                {
                    (roots[0], roots[1]) = (roots[1], roots[0]);
                }

                for (int i = 0; i < k; i++)
                {
                    ts[n++] = roots[i];
                }

                ts[n++] = 1;
                for (int i = 0; i + 1 < n; i++)
                {
                    Piece(in s, ts[i], ts[i + 1], bottom, top, ref lo, ref hi, ref bottomX, ref bottomDir, ref topX, ref topDir);
                }
            }

            Spans(ref bottomX, ref bottomDir, ref lo, ref hi);
            Spans(ref topX, ref topDir, ref lo, ref hi);

            HeapSort(lo.Items, hi.Items, lo.Count);
            int m = 0;
            double[] l = lo.Items, h = hi.Items;
            for (int i = 0; i < lo.Count; i++)
            {
                if (m > 0 && l[i] <= h[m - 1])
                {
                    h[m - 1] = Math.Max(h[m - 1], h[i]);
                }
                else
                {
                    l[m] = l[i];
                    h[m] = h[i];
                    m++;
                }
            }

            // A span of no width holds no ink.
            int pairs = 0;
            for (int i = 0; i < m; i++)
            {
                if (h[i] > l[i])
                {
                    if (((pairs + 1) * 2) <= destination.Length)
                    {
                        destination[pairs * 2] = (float)l[i];
                        destination[(pairs * 2) + 1] = (float)h[i];
                    }

                    pairs++;
                }
            }

            return pairs * 2;
        }
        finally
        {
            lo.Dispose();
            hi.Dispose();
            bottomX.Dispose();
            bottomDir.Dispose();
            topX.Dispose();
            topDir.Dispose();
        }
    }

    // One piece of a segment, monotone in y between parameters ta and tb.
    private static void Piece(in Seg s, double ta, double tb, double bottom, double top, ref PoolList lo, ref PoolList hi, ref PoolList bottomX, ref PoolList bottomDir, ref PoolList topX, ref PoolList topDir)
    {
        double ya = At(s.Kind, s.Y0, s.Y1, s.Y2, s.Y3, ta);
        double yb = At(s.Kind, s.Y0, s.Y1, s.Y2, s.Y3, tb);
        if (ya == yb)
        {
            // A flat piece only counts strictly inside the band; one on the band's edge touches it without entering.
            if (ya > bottom && ya < top)
            {
                XExtent(in s, ta, tb, ref lo, ref hi);
            }

            return;
        }

        bool rising = ya < yb;
        double yLow = Math.Min(ya, yb), yHigh = Math.Max(ya, yb);
        if (yHigh > bottom && yLow < top)
        {
            double t0, t1;
            if (rising)
            {
                t0 = ya >= bottom ? ta : SolveT(in s, bottom, ta, tb, true);
                t1 = yb <= top ? tb : SolveT(in s, top, ta, tb, true);
            }
            else
            {
                t0 = ya <= top ? ta : SolveT(in s, top, ta, tb, false);
                t1 = yb >= bottom ? tb : SolveT(in s, bottom, ta, tb, false);
            }

            XExtent(in s, Math.Min(t0, t1), Math.Max(t0, t1), ref lo, ref hi);
        }

        // Scanline just over the bottom: pieces with yLow <= bottom < yHigh. Just under the top: yLow < top <= yHigh.
        if (yLow <= bottom && bottom < yHigh)
        {
            bottomX.Add(At(s.Kind, s.X0, s.X1, s.X2, s.X3, CrossT(in s, bottom, ta, tb, ya, yb, rising)));
            bottomDir.Add(rising ? 1 : -1);
        }

        if (yLow < top && top <= yHigh)
        {
            topX.Add(At(s.Kind, s.X0, s.X1, s.X2, s.X3, CrossT(in s, top, ta, tb, ya, yb, rising)));
            topDir.Add(rising ? 1 : -1);
        }
    }

    private static double CrossT(in Seg s, double y, double ta, double tb, double ya, double yb, bool rising)
    {
        if (y == ya)
        {
            return ta;
        }

        return y == yb ? tb : SolveT(in s, y, ta, tb, rising);
    }

    // The x-extent of the curve between two parameters, extrema included.
    private static void XExtent(in Seg s, double t0, double t1, ref PoolList lo, ref PoolList hi)
    {
        double x0 = At(s.Kind, s.X0, s.X1, s.X2, s.X3, t0);
        double x1 = At(s.Kind, s.X0, s.X1, s.X2, s.X3, t1);
        double min = Math.Min(x0, x1), max = Math.Max(x0, x1);
        if (s.Kind != Line)
        {
            Span<double> roots = stackalloc double[2];
            int n = Extrema(s.Kind, s.X0, s.X1, s.X2, s.X3, roots);
            for (int i = 0; i < n; i++)
            {
                if (roots[i] > t0 && roots[i] < t1)
                {
                    double x = At(s.Kind, s.X0, s.X1, s.X2, s.X3, roots[i]);
                    min = Math.Min(min, x);
                    max = Math.Max(max, x);
                }
            }
        }

        lo.Add(min);
        hi.Add(max);
    }

    // The parameter in [ta, tb] where the monotone y reaches the value.
    private static double SolveT(in Seg s, double y, double ta, double tb, bool rising)
    {
        if (s.Kind == Line)
        {
            double t = (y - s.Y0) / (s.Y3 - s.Y0);
            return Math.Clamp(t, ta, tb);
        }

        double a = ta, b = tb;
        for (int i = 0; i < 60; i++)
        {
            double mid = (a + b) * 0.5;
            double ym = At(s.Kind, s.Y0, s.Y1, s.Y2, s.Y3, mid);
            if (rising ? ym < y : ym > y)
            {
                a = mid;
            }
            else
            {
                b = mid;
            }
        }

        return (a + b) * 0.5;
    }

    // Nonzero winding along a scanline: sorted crossings, a span from the one that leaves zero to the one that returns to it.
    private static void Spans(ref PoolList xs, ref PoolList dirs, ref PoolList lo, ref PoolList hi)
    {
        HeapSort(xs.Items, dirs.Items, xs.Count);
        int w = 0;
        double start = 0;
        for (int i = 0; i < xs.Count; i++)
        {
            int before = w;
            w += dirs.Items[i] > 0 ? 1 : -1;
            if (before == 0)
            {
                start = xs.Items[i];
            }
            else if (w == 0)
            {
                lo.Add(start);
                hi.Add(xs.Items[i]);
            }
        }
    }

    // Value of a Bezier coordinate; t = 0 and t = 1 give the end points exactly.
    private static double At(int kind, double p0, double p1, double p2, double p3, double t)
    {
        double u = 1 - t;
        return kind switch
        {
            Line => (p0 * u) + (p3 * t),
            Quad => (u * u * p0) + (2 * u * t * p1) + (t * t * p3),
            _ => (u * u * u * p0) + (3 * u * u * t * p1) + (3 * u * t * t * p2) + (t * t * t * p3),
        };
    }

    // Parameters strictly inside (0, 1) where the coordinate's derivative vanishes.
    private static int Extrema(int kind, double p0, double p1, double p2, double p3, Span<double> roots)
    {
        int n = 0;
        if (kind == Quad)
        {
            double d = p0 - (2 * p1) + p3;
            if (d != 0)
            {
                Push(roots, ref n, (p0 - p1) / d);
            }

            return n;
        }

        if (kind == Cubic)
        {
            // B'(t) / 3 = e0 (1-t)^2 + 2 e1 (1-t) t + e2 t^2 with e the first differences.
            double e0 = p1 - p0, e1 = p2 - p1, e2 = p3 - p2;
            double qa = e0 - (2 * e1) + e2, qb = 2 * (e1 - e0), qc = e0;
            if (Math.Abs(qa) <= 1e-12 * (Math.Abs(e0) + Math.Abs(e1) + Math.Abs(e2)))
            {
                if (qb != 0)
                {
                    Push(roots, ref n, -qc / qb);
                }
            }
            else
            {
                double disc = (qb * qb) - (4 * qa * qc);
                if (disc >= 0)
                {
                    double sq = Math.Sqrt(disc);
                    Push(roots, ref n, (-qb + sq) / (2 * qa));
                    if (disc > 0)
                    {
                        Push(roots, ref n, (-qb - sq) / (2 * qa));
                    }
                }
            }
        }

        return n;
    }

    private static void Push(Span<double> roots, ref int n, double t)
    {
        if (t > 0 && t < 1)
        {
            roots[n++] = t;
        }
    }

    // Heap sort of keys with their companion values: no recursion, no allocation, and the same order everywhere.
    private static void HeapSort(double[] keys, double[] items, int count)
    {
        for (int i = (count / 2) - 1; i >= 0; i--)
        {
            Sift(keys, items, i, count);
        }

        for (int end = count - 1; end > 0; end--)
        {
            (keys[0], keys[end]) = (keys[end], keys[0]);
            (items[0], items[end]) = (items[end], items[0]);
            Sift(keys, items, 0, end);
        }
    }

    private static void Sift(double[] keys, double[] items, int root, int count)
    {
        while (true)
        {
            int child = (2 * root) + 1;
            if (child >= count)
            {
                return;
            }

            if (child + 1 < count && keys[child + 1] > keys[child])
            {
                child++;
            }

            if (keys[root] >= keys[child])
            {
                return;
            }

            (keys[root], keys[child]) = (keys[child], keys[root]);
            (items[root], items[child]) = (items[child], items[root]);
            root = child;
        }
    }

    /// <summary>A growable list of doubles on pooled arrays.</summary>
    private struct PoolList : IDisposable
    {
        public double[] Items;
        public int Count;

        public void Add(double value)
        {
            if (Items is null || Count == Items.Length)
            {
                double[] bigger = ArrayPool<double>.Shared.Rent(Math.Max(64, Count * 2));
                if (Items is not null)
                {
                    Array.Copy(Items, bigger, Count);
                    ArrayPool<double>.Shared.Return(Items);
                }

                Items = bigger;
            }

            Items[Count++] = value;
        }

        public void Dispose()
        {
            if (Items is not null)
            {
                ArrayPool<double>.Shared.Return(Items);
                Items = null!;
            }
        }
    }

    /// <summary>One line, quadratic or cubic segment; a quadratic keeps its control point in (X1, Y1) and a line uses only its ends.</summary>
    private struct Seg
    {
        public int Kind;
        public double X0, Y0, X1, Y1, X2, Y2, X3, Y3;
    }

    /// <summary>Walks an outline's segments, closing each figure with the straight segment the fill rule implies.</summary>
    private struct Cursor
    {
        private readonly byte[] _verbs;
        private readonly float[] _coords;
        private int _v;
        private int _c;
        private bool _open;
        private double _x, _y, _sx, _sy;

        public Cursor(GlyphOutline o)
        {
            _verbs = o.Verbs;
            _coords = o.Coords;
        }

        public bool Next(out Seg s)
        {
            s = default;
            while (true)
            {
                if (_v >= _verbs.Length)
                {
                    return CloseFigure(ref s);
                }

                byte verb = _verbs[_v];
                int need = verb switch
                {
                    GlyphOutline.Move or GlyphOutline.Line => 2,
                    GlyphOutline.Quad => 4,
                    GlyphOutline.Cubic => 6,
                    _ => 0,
                };
                if (_c + need > _coords.Length)
                {
                    _v = _verbs.Length;
                    continue;
                }

                if (verb == GlyphOutline.Move)
                {
                    // The figure ends here; emit its closing edge first and read the move on the next call.
                    if (_open && CloseFigure(ref s))
                    {
                        return true;
                    }

                    Take();
                    continue;
                }

                if (verb == GlyphOutline.Close)
                {
                    _v++;
                    if (_open && CloseFigure(ref s))
                    {
                        return true;
                    }

                    continue;
                }

                if (!_open)
                {
                    _sx = _x;
                    _sy = _y;
                    _open = true;
                }

                s.X0 = _x;
                s.Y0 = _y;
                float[] c = _coords;
                switch (verb)
                {
                    case GlyphOutline.Line:
                        s.Kind = Line;
                        s.X3 = c[_c];
                        s.Y3 = c[_c + 1];
                        break;
                    case GlyphOutline.Quad:
                        s.Kind = Quad;
                        s.X1 = c[_c];
                        s.Y1 = c[_c + 1];
                        s.X3 = c[_c + 2];
                        s.Y3 = c[_c + 3];
                        break;
                    default:
                        s.Kind = Cubic;
                        s.X1 = c[_c];
                        s.Y1 = c[_c + 1];
                        s.X2 = c[_c + 2];
                        s.Y2 = c[_c + 3];
                        s.X3 = c[_c + 4];
                        s.Y3 = c[_c + 5];
                        break;
                }

                _c += need;
                _v++;
                _x = s.X3;
                _y = s.Y3;
                return true;
            }
        }

        private void Take()
        {
            _x = _sx = _coords[_c];
            _y = _sy = _coords[_c + 1];
            _c += 2;
            _v++;
            _open = false;
        }

        private bool CloseFigure(ref Seg s)
        {
            if (!_open)
            {
                return false;
            }

            _open = false;
            if (_x == _sx && _y == _sy)
            {
                return false;
            }

            s.Kind = Line;
            s.X0 = _x;
            s.Y0 = _y;
            s.X3 = _sx;
            s.Y3 = _sy;
            _x = _sx;
            _y = _sy;
            return true;
        }
    }
}
