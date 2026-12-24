using OneFont.Fonts;

namespace OneFont.Building;

/// <summary>
/// Rewrites a CFF table (version 1) for a subset of its glyphs (Adobe TN #5176). Charstrings are copied as they are, subroutines are kept
/// whole, and the charset, FDSelect, font and private dictionaries are rebuilt for the new glyph numbers. The String INDEX is kept (a name-keyed
/// font only gains one name when an empty glyph is added). A glyph composed with the deprecated <c>endchar</c> accent form (seac) is copied
/// like any other, so its accent is not followed, as in <see cref="FontFace.GetOutline"/>.
/// </summary>
internal static class CffSubset
{
    private const int MaxGlyphs = 65535;
    private const int OpCharset = 15;
    private const int OpEncoding = 16;
    private const int OpCharStrings = 17;
    private const int OpPrivate = 18;
    private const int OpSubrs = 19;
    private const int OpFdArray = 0x0C24;
    private const int OpFdSelect = 0x0C25;
    private const int OpRos = 0x0C1E;

    private readonly record struct Index(int Start, int Count, int OffSize, int OffStart, int DataStart, int End)
    {
        public static Index Read(ReadOnlySpan<byte> d, int pos)
        {
            int count = Be.U16(d, pos);
            if (count == 0)
            {
                return new Index(pos, 0, 0, pos + 2, pos + 2, pos + 2);
            }

            int offSize = Be.U8(d, pos + 2);
            if (offSize < 1 || offSize > 4)
            {
                throw new FontFormatException("A CFF INDEX has an invalid offset size.");
            }

            int offStart = pos + 3;
            long dataStart = (long)offStart + ((count + 1L) * offSize) - 1;
            if (dataStart > d.Length)
            {
                throw Be.Truncated();
            }

            long end = dataStart + Be.UN(d, offStart + (count * offSize), offSize);
            if (end > d.Length || end < dataStart)
            {
                throw Be.Truncated();
            }

            return new Index(pos, count, offSize, offStart, (int)dataStart, (int)end);
        }

        public ReadOnlySpan<byte> Get(ReadOnlySpan<byte> d, int i)
        {
            uint a = Be.UN(d, OffStart + (i * OffSize), OffSize);
            uint b = Be.UN(d, OffStart + ((i + 1) * OffSize), OffSize);
            if (b < a || a < 1 || DataStart + (long)b > End)
            {
                throw Be.Truncated();
            }

            return d.Slice(DataStart + (int)a, (int)(b - a));
        }
    }

    private readonly record struct Entry(int Op, int Start, int Length, int OperandsEnd);

    private static List<Entry> ParseDict(ReadOnlySpan<byte> d)
    {
        var list = new List<Entry>();
        int pos = 0;
        int operandStart = 0;
        while (pos < d.Length)
        {
            int b = d[pos];
            if (b <= 21)
            {
                int op = b;
                int opLen = 1;
                if (b == 12)
                {
                    op = 0x0C00 | Be.U8(d, pos + 1);
                    opLen = 2;
                }

                list.Add(new Entry(op, operandStart, pos + opLen - operandStart, pos));
                pos += opLen;
                operandStart = pos;
                if (list.Count > 512)
                {
                    throw new FontFormatException("A CFF dictionary has too many entries.");
                }
            }
            else if (b == 28)
            {
                pos += 3;
            }
            else if (b == 29)
            {
                pos += 5;
            }
            else if (b == 30)
            {
                pos++;
                while (true)
                {
                    int nb = Be.U8(d, pos++);
                    if ((nb & 0x0F) == 0x0F || (nb >> 4) == 0x0F)
                    {
                        break;
                    }
                }
            }
            else if (b >= 32 && b <= 246)
            {
                pos++;
            }
            else if (b >= 247 && b <= 254)
            {
                pos += 2;
            }
            else
            {
                throw new FontFormatException("A CFF dictionary has an invalid operand.");
            }
        }

        if (pos > d.Length)
        {
            throw Be.Truncated();
        }

        return list;
    }

    private static int[] Ints(ReadOnlySpan<byte> d, Entry e)
    {
        var r = new List<int>(2);
        int pos = e.Start;
        while (pos < e.OperandsEnd)
        {
            int b = d[pos];
            if (b == 28)
            {
                r.Add(Be.I16(d, pos + 1));
                pos += 3;
            }
            else if (b == 29)
            {
                r.Add(Be.I32(d, pos + 1));
                pos += 5;
            }
            else if (b >= 32 && b <= 246)
            {
                r.Add(b - 139);
                pos++;
            }
            else if (b >= 247 && b <= 250)
            {
                r.Add(((b - 247) * 256) + Be.U8(d, pos + 1) + 108);
                pos += 2;
            }
            else if (b >= 251 && b <= 254)
            {
                r.Add(-((b - 251) * 256) - Be.U8(d, pos + 1) - 108);
                pos += 2;
            }
            else
            {
                // A real number where an offset or size is expected is invalid.
                throw new FontFormatException("A CFF dictionary holds a real number where an integer is required.");
            }
        }

        return [.. r];
    }

    private static Entry? Find(List<Entry> dict, int op)
    {
        foreach (Entry e in dict)
        {
            if (e.Op == op)
            {
                return e;
            }
        }

        return null;
    }

    private static void WriteOp(ByteWriter w, int op)
    {
        if (op > 0xFF)
        {
            w.U8(12);
        }

        w.U8(op & 0xFF);
    }

    private static void CopyEntry(ByteWriter w, ReadOnlySpan<byte> d, Entry e) => w.Bytes(d.Slice(e.Start, e.Length));

    /// <summary>Subsets the table. <paramref name="order"/> lists the kept glyph ids in new-number order; one empty glyph follows when <paramref name="addEmpty"/>.</summary>
    public static byte[] Rebuild(ReadOnlySpan<byte> cff, IReadOnlyList<int> order, bool addEmpty)
    {
        if (cff.Length < 4 || cff[0] != 1)
        {
            throw new FontFormatException("Only CFF version 1 can be subset.");
        }

        int hdrSize = cff[2];
        Index nameIdx = Index.Read(cff, hdrSize);
        Index topIdx = Index.Read(cff, nameIdx.End);
        Index strIdx = Index.Read(cff, topIdx.End);
        Index gsubrIdx = Index.Read(cff, strIdx.End);
        if (topIdx.Count < 1)
        {
            throw new FontFormatException("The CFF font has no top dictionary.");
        }

        byte[] topBytes = topIdx.Get(cff, 0).ToArray();
        List<Entry> top = ParseDict(topBytes);
        Entry csEntry = Find(top, OpCharStrings) ?? throw new FontFormatException("The CFF font has no CharStrings.");
        int csOff = Ints(topBytes, csEntry) is { Length: 1 } cs ? cs[0] : throw new FontFormatException("The CFF CharStrings operator is invalid.");
        if (csOff <= 0 || csOff >= cff.Length)
        {
            throw Be.Truncated();
        }

        Index charStrings = Index.Read(cff, csOff);
        int total = charStrings.Count;
        if (total > MaxGlyphs)
        {
            throw new FontFormatException("The CFF font has too many glyphs.");
        }

        bool isCid = Find(top, OpRos) is not null;

        // Charset: the SID (or CID) of every glyph.
        int[] ids = ReadCharset(cff, top, topBytes, total, isCid);

        // FDSelect and font dictionaries (CID-keyed), or the one private dictionary (name-keyed).
        var fdOfGlyph = new int[total];
        var fontDicts = new List<byte[]>();
        List<List<Entry>> fdEntries = [];
        int fdCount;
        if (isCid)
        {
            Entry fdaE = Find(top, OpFdArray) ?? throw new FontFormatException("A CID-keyed CFF font has no FDArray.");
            Entry fdsE = Find(top, OpFdSelect) ?? throw new FontFormatException("A CID-keyed CFF font has no FDSelect.");
            Index fdArr = Index.Read(cff, SingleInt(topBytes, fdaE));
            fdCount = fdArr.Count;
            if (fdCount == 0 || fdCount > 256)
            {
                throw new FontFormatException("The CFF font dictionary array is invalid.");
            }

            for (int i = 0; i < fdCount; i++)
            {
                fontDicts.Add(fdArr.Get(cff, i).ToArray());
                fdEntries.Add(ParseDict(fontDicts[i]));
            }

            ReadFdSelect(cff, SingleInt(topBytes, fdsE), total, fdCount, fdOfGlyph);
        }
        else
        {
            fdCount = 1;
        }

        // New glyph tables.
        int m = order.Count + (addEmpty ? 1 : 0);
        var newCharStrings = new List<byte[]>(m);
        // Charstrings, private dictionaries and local subroutines may share bytes; each use is copied, so the lengths are added up.
        long left = (8L * cff.Length) + 65536;
        foreach (int g in order)
        {
            ReadOnlySpan<byte> code = charStrings.Get(cff, g);
            Spend(ref left, code.Length);
            newCharStrings.Add(code.ToArray());
        }

        var newIds = new List<int>(m);
        var newFd = new List<int>(m);
        foreach (int g in order)
        {
            newIds.Add(ids[g]);
            newFd.Add(fdOfGlyph[g]);
        }

        byte[] newStrings = cff[strIdx.Start..strIdx.End].ToArray();

        if (addEmpty)
        {
            newCharStrings.Add([14]);
            newFd.Add(0);
            if (isCid)
            {
                int max = 0;
                foreach (int id in newIds)
                {
                    max = Math.Max(max, id);
                }

                if (max + 1 > MaxGlyphs)
                {
                    throw new FontFormatException("The CFF font has no free CID for an empty glyph.");
                }

                newIds.Add(max + 1);
            }
            else
            {
                // A name for the empty glyph: one new string, so no two glyphs share a name.
                var strings = new List<byte[]>(strIdx.Count + 1);
                for (int i = 0; i < strIdx.Count; i++)
                {
                    strings.Add(strIdx.Get(cff, i).ToArray());
                }

                strings.Add(System.Text.Encoding.ASCII.GetBytes("blank.zero"));
                newStrings = CffWriter.Index(strings);
                newIds.Add(391 + strIdx.Count);
            }
        }

        // charset, format 0 (glyph 0 is implicit).
        var cw = new ByteWriter((2 * m) + 4);
        cw.U8(0);
        for (int i = 1; i < m; i++)
        {
            cw.U16(newIds[i]);
        }

        byte[] charset = cw.ToArray();

        byte[] fdSelect = [];
        if (isCid)
        {
            var fw = new ByteWriter(16);
            fw.U8(3);
            int rangesAt = fw.Length;
            fw.U16(0);
            int ranges = 0;
            int prev = -1;
            for (int i = 0; i < m; i++)
            {
                if (newFd[i] != prev)
                {
                    fw.U16(i);
                    fw.U8(newFd[i]);
                    prev = newFd[i];
                    ranges++;
                }
            }

            fw.U16(m);
            fw.PutU16At(rangesAt, ranges);
            fdSelect = fw.ToArray();
        }

        byte[] charStringIndex = CffWriter.Index(newCharStrings);

        // Private dictionaries, each followed by its local subroutines.
        var privates = new List<byte[]>();
        var privateSizes = new List<int>();
        var privateEntries = new List<(ReadOnlyMemory<byte> Dict, Entry? PrivateEntry)>();
        if (isCid)
        {
            for (int i = 0; i < fdCount; i++)
            {
                Entry? pe = Find(fdEntries[i], OpPrivate);
                privateEntries.Add((fontDicts[i], pe));
            }
        }
        else
        {
            privateEntries.Add((topBytes.ToArray(), Find(top, OpPrivate)));
        }

        foreach ((ReadOnlyMemory<byte> dictMem, Entry? pe) in privateEntries)
        {
            if (pe is not { } p)
            {
                privates.Add([]);
                privateSizes.Add(0);
                continue;
            }

            int[] sizeOff = Ints(dictMem.Span, p);
            if (sizeOff.Length != 2 || sizeOff[0] < 0 || sizeOff[1] < 0 || (long)sizeOff[0] + sizeOff[1] > cff.Length)
            {
                throw Be.Truncated();
            }

            Spend(ref left, sizeOff[0]);
            ReadOnlySpan<byte> pd = cff.Slice(sizeOff[1], sizeOff[0]);
            List<Entry> pdEntries = ParseDict(pd);
            Entry? subrs = Find(pdEntries, OpSubrs);
            byte[]? subrIndex = null;
            if (subrs is { } se)
            {
                int rel = SingleInt(pd, se);
                long at = (long)sizeOff[1] + rel;
                if (rel < 0 || at >= cff.Length)
                {
                    throw Be.Truncated();
                }

                Index si = Index.Read(cff, (int)at);
                Spend(ref left, si.End - si.Start);
                subrIndex = cff[si.Start..si.End].ToArray();
            }

            var pw = new ByteWriter(pd.Length + 16);
            foreach (Entry e in pdEntries)
            {
                if (e.Op != OpSubrs)
                {
                    CopyEntry(pw, pd, e);
                }
            }

            if (subrIndex is not null)
            {
                // The subroutines follow the dictionary directly; the offset is relative to its start and written in the fixed form.
                CffWriter.DictOffset(pw, pw.Length + 6);
                pw.U8(OpSubrs);
                pw.Bytes(subrIndex);
            }

            byte[] pbytes = pw.ToArray();
            privates.Add(pbytes);
            privateSizes.Add(subrIndex is null ? pbytes.Length : pbytes.Length - subrIndex.Length);
        }

        // Layout with fixed-size offsets, so the sizes do not depend on their values.
        byte[] nameBytes = cff[nameIdx.Start..nameIdx.End].ToArray();
        byte[] gsubrBytes = cff[gsubrIdx.Start..gsubrIdx.End].ToArray();

        byte[] BuildTop(int charsetOff, int fdSelectOff, int charStringsOff, int fdArrayOff, int privateOff)
        {
            var t = new ByteWriter(topBytes.Length + 32);
            foreach (Entry e in top)
            {
                if (e.Op is OpCharset or OpEncoding or OpCharStrings or OpFdArray or OpFdSelect or OpPrivate)
                {
                    continue;
                }

                CopyEntry(t, topBytes, e);
            }

            CffWriter.DictOffset(t, charsetOff);
            t.U8(OpCharset);
            CffWriter.DictOffset(t, charStringsOff);
            t.U8(OpCharStrings);
            if (isCid)
            {
                CffWriter.DictOffset(t, fdSelectOff);
                WriteOp(t, OpFdSelect);
                CffWriter.DictOffset(t, fdArrayOff);
                WriteOp(t, OpFdArray);
            }
            else if (privateSizes[0] > 0)
            {
                CffWriter.DictOffset(t, privateSizes[0]);
                CffWriter.DictOffset(t, privateOff);
                t.U8(OpPrivate);
            }

            return t.ToArray();
        }

        byte[] BuildFdArray(int firstPrivateOff)
        {
            var items = new List<byte[]>();
            int off = firstPrivateOff;
            for (int i = 0; i < fdCount; i++)
            {
                var fw = new ByteWriter(32);
                foreach (Entry e in fdEntries[i])
                {
                    if (e.Op != OpPrivate)
                    {
                        CopyEntry(fw, fontDicts[i], e);
                    }
                }

                if (privateSizes[i] > 0)
                {
                    CffWriter.DictOffset(fw, privateSizes[i]);
                    CffWriter.DictOffset(fw, off);
                    fw.U8(OpPrivate);
                }

                items.Add(fw.ToArray());
                off += privates[i].Length;
            }

            return CffWriter.Index(items);
        }

        int topLength = CffWriter.Index([BuildTop(0, 0, 0, 0, 0)]).Length;
        int charsetOffset = 4 + nameBytes.Length + topLength + newStrings.Length + gsubrBytes.Length;
        int fdSelectOffset = charsetOffset + charset.Length;
        int charStringsOffset = fdSelectOffset + fdSelect.Length;
        int fdArrayOffset = charStringsOffset + charStringIndex.Length;
        int fdArrayLength = isCid ? BuildFdArray(0).Length : 0;
        int privateOffset = fdArrayOffset + fdArrayLength;

        var o = new ByteWriter(privateOffset + 256);
        o.U8(1);
        o.U8(0);
        o.U8(4);
        o.U8(4);
        o.Bytes(nameBytes);
        o.Bytes(CffWriter.Index([BuildTop(charsetOffset, fdSelectOffset, charStringsOffset, fdArrayOffset, privateOffset)]));
        o.Bytes(newStrings);
        o.Bytes(gsubrBytes);
        o.Bytes(charset);
        o.Bytes(fdSelect);
        o.Bytes(charStringIndex);
        if (isCid)
        {
            o.Bytes(BuildFdArray(privateOffset));
        }

        foreach (byte[] p in privates)
        {
            o.Bytes(p);
        }

        return o.ToArray();
    }

    private static void Spend(ref long left, int bytes)
    {
        left -= bytes;
        if (left < 0)
        {
            throw new FontFormatException("The kept glyphs repeat too much of the CFF table.");
        }
    }

    private static int SingleInt(ReadOnlySpan<byte> d, Entry e)
    {
        int[] v = Ints(d, e);
        if (v.Length != 1 || v[0] < 0)
        {
            throw new FontFormatException("A CFF dictionary offset is invalid.");
        }

        return v[0];
    }

    private static int[] ReadCharset(ReadOnlySpan<byte> cff, List<Entry> top, ReadOnlySpan<byte> topBytes, int count, bool isCid)
    {
        var ids = new int[count];
        Entry? ce = Find(top, OpCharset);
        int off = ce is { } e ? SingleInt(topBytes, e) : 0;
        if (off <= 2)
        {
            if (off != 0 || isCid)
            {
                throw new NotSupportedException("The font uses a predefined CFF charset that this subsetter does not read.");
            }

            // ISOAdobe: SID = glyph id for the first 229 glyphs.
            for (int i = 0; i < count; i++)
            {
                ids[i] = i;
            }

            return ids;
        }

        int fmt = Be.U8(cff, off);
        int pos = off + 1;
        int g = 1;
        if (fmt == 0)
        {
            for (; g < count; g++)
            {
                ids[g] = Be.U16(cff, pos);
                pos += 2;
            }
        }
        else if (fmt == 1 || fmt == 2)
        {
            while (g < count)
            {
                int first = Be.U16(cff, pos);
                int left = fmt == 1 ? Be.U8(cff, pos + 2) : Be.U16(cff, pos + 2);
                pos += fmt == 1 ? 3 : 4;
                for (int k = 0; k <= left && g < count; k++, g++)
                {
                    ids[g] = first + k;
                }
            }
        }
        else
        {
            throw new FontFormatException("The CFF charset format is invalid.");
        }

        return ids;
    }

    internal static void ReadFdSelect(ReadOnlySpan<byte> cff, int off, int count, int fdCount, int[] result)
    {
        int fmt = Be.U8(cff, off);
        if (fmt == 0)
        {
            for (int g = 0; g < count; g++)
            {
                result[g] = Be.U8(cff, off + 1 + g);
            }
        }
        else if (fmt == 3)
        {
            int n = Be.U16(cff, off + 1);
            int done = 0; // ranges ascend; one that goes back would fill the same glyphs again
            for (int r = 0; r < n; r++)
            {
                int first = Be.U16(cff, off + 3 + (3 * r));
                int fd = Be.U8(cff, off + 5 + (3 * r));
                int next = Be.U16(cff, off + 6 + (3 * r));
                int g = Math.Max(first, done);
                for (; g < next && g < count; g++)
                {
                    result[g] = fd;
                }

                done = g;
            }
        }
        else
        {
            throw new FontFormatException("The CFF FDSelect format is invalid.");
        }

        for (int g = 0; g < count; g++)
        {
            if (result[g] >= fdCount)
            {
                result[g] = 0;
            }
        }
    }
}
