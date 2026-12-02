namespace OneFont.Building;

/// <summary>
/// Writes OpenType-CFF outlines (Adobe TN #5176 and #5177): Type 2 charstrings from glyph outlines and a CID-keyed CFF table around them.
/// Points are kept at 1/65536 font unit, the precision of Type 2 fixed-point numbers, so cubic input is stored exactly for any
/// practical input; quadratic segments are elevated to cubics, which is also exact.
/// </summary>
internal static class CffWriter
{
    /// <summary>Largest coordinate magnitude accepted, so that every delta fits the 16.16 fixed-point number.</summary>
    public const double MaxCoordinate = 16383.0;

    public static long Quantize(double v)
    {
        if (!(Math.Abs(v) <= MaxCoordinate))
        {
            throw new ArgumentException("A glyph coordinate lies outside +-16383 font units or is not a number.");
        }

        return (long)Math.Round(v * 65536.0, MidpointRounding.ToEven);
    }

    /// <summary>Encodes one glyph. A width equal to <paramref name="defaultWidth"/> is left out, as the CFF format allows.</summary>
    public static byte[] CharString(GlyphOutline outline, int advance, int defaultWidth, int nominalWidth)
    {
        var w = new ByteWriter(64);
        bool widthPending = advance != defaultWidth;
        long widthArg = (long)(advance - nominalWidth) << 16;
        long curX = 0, curY = 0, startX = 0, startY = 0;
        bool open = false;
        var args = new List<long>(48);
        byte pendingOp = 0;

        void Flush()
        {
            if (args.Count == 0)
            {
                return;
            }

            foreach (long a in args)
            {
                Number(w, a);
            }

            w.U8(pendingOp);
            args.Clear();
        }

        void Begin(byte op, int needed)
        {
            if (pendingOp != op || args.Count + needed > 48)
            {
                Flush();
                pendingOp = op;
            }
        }

        void MoveTo(long x, long y)
        {
            Flush();
            if (widthPending)
            {
                Number(w, widthArg);
                widthPending = false;
            }

            Number(w, x - curX);
            Number(w, y - curY);
            w.U8(21);
            curX = x;
            curY = y;
            startX = x;
            startY = y;
            open = true;
        }

        float[] c = outline.Coords;
        int p = 0;
        foreach (byte verb in outline.Verbs)
        {
            switch (verb)
            {
                case GlyphOutline.Move:
                    MoveTo(Quantize(c[p]), Quantize(c[p + 1]));
                    p += 2;
                    break;
                case GlyphOutline.Line:
                {
                    if (!open)
                    {
                        MoveTo(startX, startY);
                    }

                    long x = Quantize(c[p]), y = Quantize(c[p + 1]);
                    p += 2;
                    Begin(5, 2);
                    args.Add(x - curX);
                    args.Add(y - curY);
                    curX = x;
                    curY = y;
                    break;
                }

                case GlyphOutline.Quad:
                {
                    if (!open)
                    {
                        MoveTo(startX, startY);
                    }

                    // Exact degree elevation: c1 = p0 + 2/3 (q - p0), c2 = p + 2/3 (q - p), computed before rounding.
                    double p0x = curX / 65536.0, p0y = curY / 65536.0;
                    double qx = c[p], qy = c[p + 1];
                    double ex = c[p + 2], ey = c[p + 3];
                    p += 4;
                    long ex1 = Quantize(ex), ey1 = Quantize(ey);
                    long c1x = Quantize(p0x + ((2.0 / 3.0) * (qx - p0x))), c1y = Quantize(p0y + ((2.0 / 3.0) * (qy - p0y)));
                    long c2x = Quantize(ex + ((2.0 / 3.0) * (qx - ex))), c2y = Quantize(ey + ((2.0 / 3.0) * (qy - ey)));
                    Begin(8, 6);
                    args.Add(c1x - curX);
                    args.Add(c1y - curY);
                    args.Add(c2x - c1x);
                    args.Add(c2y - c1y);
                    args.Add(ex1 - c2x);
                    args.Add(ey1 - c2y);
                    curX = ex1;
                    curY = ey1;
                    break;
                }

                case GlyphOutline.Cubic:
                {
                    if (!open)
                    {
                        MoveTo(startX, startY);
                    }

                    long c1x = Quantize(c[p]), c1y = Quantize(c[p + 1]);
                    long c2x = Quantize(c[p + 2]), c2y = Quantize(c[p + 3]);
                    long ex = Quantize(c[p + 4]), ey = Quantize(c[p + 5]);
                    p += 6;
                    Begin(8, 6);
                    args.Add(c1x - curX);
                    args.Add(c1y - curY);
                    args.Add(c2x - c1x);
                    args.Add(c2y - c1y);
                    args.Add(ex - c2x);
                    args.Add(ey - c2y);
                    curX = ex;
                    curY = ey;
                    break;
                }

                default:
                    // Figures close implicitly in a charstring; a segment after this one starts again at the figure's first point.
                    Flush();
                    open = false;
                    break;
            }
        }

        Flush();
        if (widthPending)
        {
            Number(w, widthArg);
        }

        w.U8(14);
        return w.ToArray();
    }

    /// <summary>Writes a Type 2 operand: a small integer, or 16.16 fixed point (operator 255) when it has a fraction.</summary>
    private static void Number(ByteWriter w, long fixedValue)
    {
        if ((fixedValue & 0xFFFF) == 0)
        {
            long v = fixedValue >> 16;
            if (v >= -107 && v <= 107)
            {
                w.U8((int)v + 139);
                return;
            }

            if (v >= 108 && v <= 1131)
            {
                v -= 108;
                w.U8((int)(v >> 8) + 247);
                w.U8((int)(v & 0xFF));
                return;
            }

            if (v >= -1131 && v <= -108)
            {
                v = -v - 108;
                w.U8((int)(v >> 8) + 251);
                w.U8((int)(v & 0xFF));
                return;
            }

            if (v >= short.MinValue && v <= short.MaxValue)
            {
                w.U8(28);
                w.I16((int)v);
                return;
            }
        }

        if (fixedValue < int.MinValue || fixedValue > int.MaxValue)
        {
            throw new ArgumentException("A glyph coordinate step is too large to store.");
        }

        w.U8(255);
        w.I32((int)fixedValue);
    }

    /// <summary>Writes a DICT integer operand in the shortest form.</summary>
    public static void DictInt(ByteWriter w, int v)
    {
        if (v >= -107 && v <= 107)
        {
            w.U8(v + 139);
        }
        else if (v >= 108 && v <= 1131)
        {
            v -= 108;
            w.U8((v >> 8) + 247);
            w.U8(v & 0xFF);
        }
        else if (v >= -1131 && v <= -108)
        {
            v = -v - 108;
            w.U8((v >> 8) + 251);
            w.U8(v & 0xFF);
        }
        else if (v >= short.MinValue && v <= short.MaxValue)
        {
            w.U8(28);
            w.I16(v);
        }
        else
        {
            DictOffset(w, v);
        }
    }

    /// <summary>Writes a DICT integer in the fixed five-byte form, so offsets do not change the size of what holds them.</summary>
    public static void DictOffset(ByteWriter w, int v)
    {
        w.U8(29);
        w.I32(v);
    }

    /// <summary>Writes a CFF INDEX: count, offset size, offsets, data.</summary>
    public static byte[] Index(IReadOnlyList<byte[]> items)
    {
        var w = new ByteWriter(64);
        w.U16(items.Count);
        if (items.Count == 0)
        {
            return w.ToArray();
        }

        long total = 1;
        foreach (byte[] it in items)
        {
            total += it.Length;
        }

        if (total > uint.MaxValue)
        {
            throw new InvalidOperationException("The CFF data is too large.");
        }

        int offSize = total <= 0xFF ? 1 : total <= 0xFFFF ? 2 : total <= 0xFFFFFF ? 3 : 4;
        w.U8(offSize);
        long off = 1;
        WriteOffset(w, off, offSize);
        foreach (byte[] it in items)
        {
            off += it.Length;
            WriteOffset(w, off, offSize);
        }

        foreach (byte[] it in items)
        {
            w.Bytes(it);
        }

        return w.ToArray();
    }

    private static void WriteOffset(ByteWriter w, long v, int size)
    {
        for (int i = size - 1; i >= 0; i--)
        {
            w.U8((int)((v >> (8 * i)) & 0xFF));
        }
    }

    /// <summary>Builds a CID-keyed CFF table whose CIDs equal the glyph ids, with a single private dictionary.</summary>
    public static byte[] BuildCidKeyed(string fontName, IReadOnlyList<byte[]> charStrings, int xMin, int yMin, int xMax, int yMax, int defaultWidth, int nominalWidth)
    {
        int n = charStrings.Count;
        byte[] nameIndex = Index([System.Text.Encoding.ASCII.GetBytes(fontName)]);
        byte[] stringIndex = Index([System.Text.Encoding.ASCII.GetBytes("Adobe"), System.Text.Encoding.ASCII.GetBytes("Identity")]);
        byte[] gsubrs = Index([]);
        byte[] charStringIndex = Index(charStrings);

        var priv = new ByteWriter(16);
        DictInt(priv, defaultWidth);
        priv.U8(20);
        DictInt(priv, nominalWidth);
        priv.U8(21);
        byte[] privateDict = priv.ToArray();

        // charset format 2: one range covering CIDs 1..n-1 in glyph order (CID = glyph id).
        var cs = new ByteWriter(8);
        cs.U8(2);
        if (n > 1)
        {
            cs.U16(1);
            cs.U16(n - 2);
        }

        byte[] charset = cs.ToArray();

        // FDSelect format 3: a single range, every glyph in font dictionary 0.
        var fs = new ByteWriter(8);
        fs.U8(3);
        fs.U16(1);
        fs.U16(0);
        fs.U8(0);
        fs.U16(n);
        byte[] fdSelect = fs.ToArray();

        byte[] TopDict(int charsetOff, int fdSelectOff, int charStringsOff, int fdArrayOff)
        {
            var t = new ByteWriter(64);
            DictInt(t, 391);
            DictInt(t, 392);
            DictInt(t, 0);
            t.U8(12);
            t.U8(30); // ROS: Adobe-Identity-0
            DictInt(t, xMin);
            DictInt(t, yMin);
            DictInt(t, xMax);
            DictInt(t, yMax);
            t.U8(5);
            DictInt(t, n);
            t.U8(12);
            t.U8(34); // CIDCount
            DictOffset(t, charsetOff);
            t.U8(15);
            DictOffset(t, fdSelectOff);
            t.U8(12);
            t.U8(37);
            DictOffset(t, charStringsOff);
            t.U8(17);
            DictOffset(t, fdArrayOff);
            t.U8(12);
            t.U8(36);
            return t.ToArray();
        }

        byte[] FontDict(int privateOff)
        {
            var t = new ByteWriter(16);
            DictOffset(t, privateDict.Length);
            DictOffset(t, privateOff);
            t.U8(18);
            return t.ToArray();
        }

        const int headerSize = 4;
        int topLength = Index([TopDict(0, 0, 0, 0)]).Length;
        int charsetOffset = headerSize + nameIndex.Length + topLength + stringIndex.Length + gsubrs.Length;
        int fdSelectOffset = charsetOffset + charset.Length;
        int charStringsOffset = fdSelectOffset + fdSelect.Length;
        int fdArrayOffset = charStringsOffset + charStringIndex.Length;
        int fdArrayLength = Index([FontDict(0)]).Length;
        int privateOffset = fdArrayOffset + fdArrayLength;

        var o = new ByteWriter(privateOffset + privateDict.Length);
        o.U8(1);
        o.U8(0);
        o.U8(headerSize);
        o.U8(4);
        o.Bytes(nameIndex);
        o.Bytes(Index([TopDict(charsetOffset, fdSelectOffset, charStringsOffset, fdArrayOffset)]));
        o.Bytes(stringIndex);
        o.Bytes(gsubrs);
        o.Bytes(charset);
        o.Bytes(fdSelect);
        o.Bytes(charStringIndex);
        o.Bytes(Index([FontDict(privateOffset)]));
        o.Bytes(privateDict);
        return o.ToArray();
    }
}
