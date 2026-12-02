using System.Text;

namespace OneFont.Building;

/// <summary>Writers for the tables shared by built and subset fonts: <c>cmap</c>, <c>GSUB</c> ligatures, <c>name</c>, <c>post</c> and the vertical tables.</summary>
internal static class TableWriters
{
    /// <summary>Largest GSUB subtable body written with 16-bit offsets; longer ligature lists are split over several subtables.</summary>
    private const int MaxSubtableBytes = 60_000;

    public const string DefaultLigatureTag1 = "ccmp";
    public const string DefaultLigatureTag2 = "rlig";

    /// <summary>Writes a cmap with a (3,1) format 4 subtable and, when any code point lies above U+FFFF, a (3,10) format 12 one.</summary>
    public static byte[] Cmap(SortedDictionary<int, int> map)
    {
        var bmp = new List<(int Cp, int Gid)>();
        bool hasSupplementary = false;
        foreach (KeyValuePair<int, int> kv in map)
        {
            if (kv.Key <= 0xFFFE)
            {
                bmp.Add((kv.Key, kv.Value));
            }
            else
            {
                hasSupplementary = true;
            }
        }

        byte[]? f4 = Format4(bmp);
        if (f4 is null)
        {
            // So many separate BMP ranges that format 4's 16-bit length overflows: a format 12 subtable, listed for both Unicode encodings.
            byte[] only12 = Format12(map);
            var o = new ByteWriter(only12.Length + 24);
            o.U16(0);
            o.U16(2);
            o.U16(0);
            o.U16(4);
            o.U32(20);
            o.U16(3);
            o.U16(10);
            o.U32(20);
            o.Bytes(only12);
            return o.ToArray();
        }

        byte[]? f12 = hasSupplementary ? Format12(map) : null;
        var w = new ByteWriter(f4.Length + (f12?.Length ?? 0) + 32);
        w.U16(0);
        w.U16(f12 is null ? 1 : 2);
        int off = 4 + (8 * (f12 is null ? 1 : 2));
        w.U16(3);
        w.U16(1);
        w.U32((uint)off);
        if (f12 is not null)
        {
            w.U16(3);
            w.U16(10);
            w.U32((uint)(off + f4.Length));
        }

        w.Bytes(f4);
        if (f12 is not null)
        {
            w.Bytes(f12);
        }

        return w.ToArray();
    }

    private static byte[]? Format4(List<(int Cp, int Gid)> pairs)
    {
        var starts = new List<int>();
        var ends = new List<int>();
        var deltas = new List<int>();
        var arrays = new List<int[]?>();
        int n = pairs.Count;
        int i = 0;
        while (i < n)
        {
            int j = i;
            while (j + 1 < n && pairs[j + 1].Cp == pairs[j].Cp + 1)
            {
                j++;
            }

            // [i..j] are consecutive code points. Split it into runs whose glyph ids move with the code point (a delta segment) and
            // merge short runs into one array segment, which costs two bytes a code point instead of eight a segment.
            var runs = new List<(int From, int To)>();
            int k = i;
            while (k <= j)
            {
                int m = k;
                while (m + 1 <= j && pairs[m + 1].Gid - pairs[m + 1].Cp == pairs[k].Gid - pairs[k].Cp)
                {
                    m++;
                }

                runs.Add((k, m));
                k = m + 1;
            }

            int r = 0;
            while (r < runs.Count)
            {
                (int from, int to) = runs[r];
                if (to - from + 1 >= 4 || runs.Count == 1)
                {
                    starts.Add(pairs[from].Cp);
                    ends.Add(pairs[to].Cp);
                    deltas.Add((pairs[from].Gid - pairs[from].Cp) & 0xFFFF);
                    arrays.Add(null);
                    r++;
                    continue;
                }

                int last = to;
                int r2 = r + 1;
                while (r2 < runs.Count && runs[r2].To - runs[r2].From + 1 < 4)
                {
                    last = runs[r2].To;
                    r2++;
                }

                var ids = new int[last - from + 1];
                for (int q = 0; q < ids.Length; q++)
                {
                    ids[q] = pairs[from + q].Gid;
                }

                starts.Add(pairs[from].Cp);
                ends.Add(pairs[last].Cp);
                deltas.Add(0);
                arrays.Add(ids);
                r = r2;
            }

            i = j + 1;
        }

        starts.Add(0xFFFF);
        ends.Add(0xFFFF);
        deltas.Add(1);
        arrays.Add(null);

        int segCount = starts.Count;
        int arrayLength = 0;
        foreach (int[]? a in arrays)
        {
            arrayLength += a?.Length ?? 0;
        }

        int length = 16 + (8 * segCount) + (2 * arrayLength);
        if (length > 0xFFFF)
        {
            return null;
        }

        var w = new ByteWriter(length);
        w.U16(4);
        w.U16(length);
        w.U16(0);
        w.U16(segCount * 2);
        int entrySelector = 0;
        while ((1 << (entrySelector + 1)) <= segCount)
        {
            entrySelector++;
        }

        int searchRange = 2 * (1 << entrySelector);
        w.U16(searchRange);
        w.U16(entrySelector);
        w.U16((segCount * 2) - searchRange);
        foreach (int e in ends)
        {
            w.U16(e);
        }

        w.U16(0);
        foreach (int s in starts)
        {
            w.U16(s);
        }

        foreach (int d in deltas)
        {
            w.U16(d);
        }

        int arrayPos = 0;
        for (int s = 0; s < segCount; s++)
        {
            if (arrays[s] is { } a)
            {
                // Offset from this idRangeOffset entry to the segment's first glyph id.
                w.U16((2 * (segCount - s)) + (2 * arrayPos));
                arrayPos += a.Length;
            }
            else
            {
                w.U16(0);
            }
        }

        foreach (int[]? a in arrays)
        {
            if (a is not null)
            {
                foreach (int g in a)
                {
                    w.U16(g);
                }
            }
        }

        return w.ToArray();
    }

    private static byte[] Format12(SortedDictionary<int, int> map)
    {
        var groups = new List<(int Start, int End, int Gid)>();
        foreach (KeyValuePair<int, int> kv in map)
        {
            if (groups.Count > 0)
            {
                (int s, int e, int g) = groups[^1];
                if (kv.Key == e + 1 && kv.Value == g + (e - s) + 1)
                {
                    groups[^1] = (s, kv.Key, g);
                    continue;
                }
            }

            groups.Add((kv.Key, kv.Key, kv.Value));
        }

        var w = new ByteWriter(16 + (12 * groups.Count));
        w.U16(12);
        w.U16(0);
        w.U32((uint)(16 + (12 * groups.Count)));
        w.U32(0);
        w.U32((uint)groups.Count);
        foreach ((int s, int e, int g) in groups)
        {
            w.U32((uint)s);
            w.U32((uint)e);
            w.U32((uint)g);
        }

        return w.ToArray();
    }

    /// <summary>
    /// Writes a GSUB table whose single lookup is a ligature substitution (type 4) registered under both <c>ccmp</c> and <c>rlig</c> for the
    /// default script. Longer sequences are tried before shorter ones that start the same way.
    /// </summary>
    public static byte[] Gsub(List<(int[] Components, int Ligature)> sequences)
    {
        // Group by first glyph; inside a group longest first, then by components for a stable order.
        var byFirst = new SortedDictionary<int, List<(int[] Components, int Ligature)>>();
        foreach ((int[] comps, int lig) in sequences)
        {
            if (!byFirst.TryGetValue(comps[0], out List<(int[] Components, int Ligature)>? list))
            {
                list = [];
                byFirst.Add(comps[0], list);
            }

            list.Add((comps, lig));
        }

        foreach (List<(int[] Components, int Ligature)> list in byFirst.Values)
        {
            list.Sort((a, b) =>
            {
                int c = b.Components.Length.CompareTo(a.Components.Length);
                if (c != 0)
                {
                    return c;
                }

                for (int i = 0; i < a.Components.Length; i++)
                {
                    c = a.Components[i].CompareTo(b.Components[i]);
                    if (c != 0)
                    {
                        return c;
                    }
                }

                return 0;
            });
        }

        // Split the first glyphs over subtables so every one stays inside 16-bit offsets.
        var subtables = new List<byte[]>();
        var chunk = new List<KeyValuePair<int, List<(int[] Components, int Ligature)>>>();
        int chunkBytes = 8;
        foreach (KeyValuePair<int, List<(int[] Components, int Ligature)>> kv in byFirst)
        {
            int size = 2 + 2 + 2;
            foreach ((int[] comps, int _) in kv.Value)
            {
                size += 2 + 4 + (2 * (comps.Length - 1));
            }

            size += 6; // set offset, coverage entry, slack
            if (chunk.Count > 0 && chunkBytes + size > MaxSubtableBytes)
            {
                subtables.Add(LigatureSubtable(chunk));
                chunk.Clear();
                chunkBytes = 8;
            }

            if (size > MaxSubtableBytes)
            {
                throw new InvalidOperationException("Too many ligature sequences start with the same glyph.");
            }

            chunk.Add(kv);
            chunkBytes += size;
        }

        if (chunk.Count > 0)
        {
            subtables.Add(LigatureSubtable(chunk));
        }

        bool extension = subtables.Count > 1;
        var lookup = new ByteWriter(64);
        lookup.U16(extension ? 7 : 4);
        lookup.U16(0);
        lookup.U16(subtables.Count);
        int headerLength = 6 + (2 * subtables.Count);
        if (extension)
        {
            // Extension lookups (type 7) reach their subtables with 32-bit offsets, so many subtables can sit behind one lookup.
            int extLength = 8 * subtables.Count;
            int pos = headerLength + extLength;
            for (int i = 0; i < subtables.Count; i++)
            {
                lookup.U16(headerLength + (8 * i));
            }

            int running = pos;
            for (int i = 0; i < subtables.Count; i++)
            {
                lookup.U16(1);
                lookup.U16(4);
                lookup.U32((uint)(running - (headerLength + (8 * i))));
                running += subtables[i].Length;
            }

            foreach (byte[] s in subtables)
            {
                lookup.Bytes(s);
            }
        }
        else
        {
            lookup.U16(headerLength);
            lookup.Bytes(subtables[0]);
        }

        byte[] lookupBytes = lookup.ToArray();

        // ScriptList: DFLT with a default language system listing both features.
        var script = new ByteWriter(32);
        script.U16(1);
        script.Tag("DFLT");
        script.U16(8);
        script.U16(4); // default language system at +4 in the script table
        script.U16(0);
        script.U16(0);
        script.U16(0xFFFF);
        script.U16(2);
        script.U16(0);
        script.U16(1);

        var features = new ByteWriter(48);
        features.U16(2);
        features.Tag(DefaultLigatureTag1);
        features.U16(14);
        features.Tag(DefaultLigatureTag2);
        features.U16(20);
        for (int i = 0; i < 2; i++)
        {
            features.U16(0);
            features.U16(1);
            features.U16(0);
        }

        byte[] scriptList = script.ToArray();
        byte[] featureList = features.ToArray();
        int scriptOff = 10;
        int featureOff = scriptOff + scriptList.Length;
        int lookupOff = featureOff + featureList.Length;
        var gsub = new ByteWriter(lookupOff + 4 + lookupBytes.Length);
        gsub.U16(1);
        gsub.U16(0);
        gsub.U16(scriptOff);
        gsub.U16(featureOff);
        gsub.U16(lookupOff);
        gsub.Bytes(scriptList);
        gsub.Bytes(featureList);
        gsub.U16(1);
        gsub.U16(4);
        gsub.Bytes(lookupBytes);
        if (lookupOff + 4 > 0xFFFF)
        {
            throw new InvalidOperationException("The GSUB table is too large.");
        }

        return gsub.ToArray();
    }

    private static byte[] LigatureSubtable(List<KeyValuePair<int, List<(int[] Components, int Ligature)>>> sets)
    {
        int coverageLength = 4 + (2 * sets.Count);
        int headerLength = 6 + (2 * sets.Count);
        int coverageOffset = headerLength;
        int pos = headerLength + coverageLength;
        var setBytes = new List<byte[]>();
        foreach (KeyValuePair<int, List<(int[] Components, int Ligature)>> kv in sets)
        {
            var ligs = new List<byte[]>();
            foreach ((int[] comps, int lig) in kv.Value)
            {
                var l = new ByteWriter(8);
                l.U16(lig);
                l.U16(comps.Length);
                for (int i = 1; i < comps.Length; i++)
                {
                    l.U16(comps[i]);
                }

                ligs.Add(l.ToArray());
            }

            var s = new ByteWriter(64);
            s.U16(ligs.Count);
            int off = 2 + (2 * ligs.Count);
            foreach (byte[] l in ligs)
            {
                s.U16(off);
                off += l.Length;
            }

            foreach (byte[] l in ligs)
            {
                s.Bytes(l);
            }

            setBytes.Add(s.ToArray());
        }

        var w = new ByteWriter(pos + 64);
        w.U16(1);
        w.U16(coverageOffset);
        w.U16(sets.Count);
        foreach (byte[] s in setBytes)
        {
            w.U16(pos);
            pos += s.Length;
        }

        w.U16(1);
        w.U16(sets.Count);
        foreach (KeyValuePair<int, List<(int[] Components, int Ligature)>> kv in sets)
        {
            w.U16(kv.Key);
        }

        foreach (byte[] s in setBytes)
        {
            w.Bytes(s);
        }

        if (w.Length > 0xFFFF)
        {
            throw new InvalidOperationException("A GSUB subtable is too large.");
        }

        return w.ToArray();
    }

    /// <summary>Writes a <c>name</c> table (format 0) with Windows Unicode records for the given name ids.</summary>
    public static byte[] Name(SortedDictionary<int, string> names)
    {
        var strings = new List<byte[]>();
        foreach (string s in names.Values)
        {
            strings.Add(Encoding.BigEndianUnicode.GetBytes(s));
        }

        int storage = 6 + (12 * names.Count);
        var w = new ByteWriter(storage + 64);
        w.U16(0);
        w.U16(names.Count);
        w.U16(storage);
        int off = 0;
        int i = 0;
        foreach (int id in names.Keys)
        {
            w.U16(3);
            w.U16(1);
            w.U16(0x409);
            w.U16(id);
            w.U16(strings[i].Length);
            w.U16(off);
            off += strings[i].Length;
            i++;
        }

        foreach (byte[] s in strings)
        {
            w.Bytes(s);
        }

        return w.ToArray();
    }

    /// <summary>A <c>post</c> table of format 3 (no glyph names).</summary>
    public static byte[] Post(int underlinePosition, int underlineThickness, bool fixedPitch)
    {
        var w = new ByteWriter(32);
        w.U32(0x00030000);
        w.U32(0);
        w.I16(underlinePosition);
        w.I16(underlineThickness);
        w.U32(fixedPitch ? 1u : 0u);
        w.Zeros(16);
        return w.ToArray();
    }

    /// <summary>Makes a PostScript name: printable ASCII without spaces or delimiters, at most 63 characters.</summary>
    public static string PostScriptName(string name)
    {
        var sb = new StringBuilder();
        foreach (char c in name)
        {
            if (c > 0x20 && c < 0x7F && "[](){}<>/%".IndexOf(c, StringComparison.Ordinal) < 0)
            {
                sb.Append(c);
            }

            if (sb.Length == 63)
            {
                break;
            }
        }

        return sb.Length == 0 ? "Font" : sb.ToString();
    }
}
