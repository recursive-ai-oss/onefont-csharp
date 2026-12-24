using System.Buffers.Binary;

namespace OneFont.Tests;

/// <summary>
/// Builds small TrueType fonts with AAT tables. Unless a test names other characters, 'A' to 'Z' map to glyphs 1 to 26 and
/// glyphs 27 to 59 have none. Every glyph g
/// advances 500 + 10 g units, so a position says which glyphs came before it.
/// </summary>
internal static class AatFont
{
    public const int Glyphs = 60;

    public static byte[] Words(params int[] values)
    {
        byte[] b = new byte[2 * values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(2 * i), (ushort)values[i]);
        }

        return b;
    }

    public static byte[] Longs(params long[] values)
    {
        byte[] b = new byte[4 * values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(4 * i), (uint)values[i]);
        }

        return b;
    }

    public static byte[] Join(params byte[][] parts)
    {
        var all = new List<byte>();
        foreach (byte[] p in parts)
        {
            all.AddRange(p);
        }

        return [.. all];
    }

    private static byte[] Pad(byte[] b) => (b.Length & 3) == 0 ? b : Join(b, new byte[4 - (b.Length & 3)]);

    /// <summary>A lookup table of the given format with 2-byte values for the listed glyphs, which must be in ascending order.</summary>
    public static byte[] Lookup(int format, params (int Glyph, int Value)[] map)
    {
        int n = map.Length;
        switch (format)
        {
            case 0:
                {
                    int[] values = new int[Glyphs];
                    foreach ((int g, int v) in map)
                    {
                        values[g] = v;
                    }

                    return Join(Words(0), Words(values));
                }

            case 2:
                return Join(Words(2, 6, n, 0, 0, 0), Words([.. map.SelectMany(m => new[] { m.Glyph, m.Glyph, m.Value })]), Words(0xFFFF, 0xFFFF, 0));
            case 4:
                {
                    int data = 12 + (6 * (n + 1));
                    return Join(Words(4, 6, n, 0, 0, 0), Words([.. map.SelectMany((m, i) => new[] { m.Glyph, m.Glyph, data + (2 * i) })]), Words(0xFFFF, 0xFFFF, 0), Words([.. map.Select(m => m.Value)]));
                }

            case 6:
                return Join(Words(6, 4, n, 0, 0, 0), Words([.. map.SelectMany(m => new[] { m.Glyph, m.Value })]), Words(0xFFFF, 0));
            default:
                {
                    int first = map[0].Glyph;
                    int[] values = new int[map[^1].Glyph - first + 1];
                    foreach ((int g, int v) in map)
                    {
                        values[g - first] = v;
                    }

                    return format == 8 ? Join(Words(8, first, values.Length), Words(values)) : Join(Words(10, 2, first, values.Length), Words(values));
                }
        }
    }

    /// <summary>
    /// An extended state table: the class of each listed glyph (4 and up), one row of entry indices per state, and the entries.
    /// <paramref name="extra"/> is the subtable's own header fields, given the offset where its data begins, followed by that data.
    /// </summary>
    public static byte[] State((int Glyph, int Class)[] classes, int[][] states, byte[][] entries, int extraHeader = 0, Func<int, byte[]>? header = null, byte[]? data = null)
    {
        byte[] classTable = Pad(Lookup(6, classes));
        byte[] stateArray = Pad(Words([.. states.SelectMany(r => r)]));
        byte[] entryTable = Pad(Join(entries));
        int classOff = 16 + extraHeader;
        int stateOff = classOff + classTable.Length;
        int entryOff = stateOff + stateArray.Length;
        int dataOff = entryOff + entryTable.Length;
        return Join(Longs(states[0].Length, classOff, stateOff, entryOff), header?.Invoke(dataOff) ?? [], classTable, stateArray, entryTable, data ?? []);
    }

    public static byte[] Noncontextual(int format, params (int, int)[] map) => Lookup(format, map);

    public static byte[] Rearrangement((int, int)[] classes, int[][] states, params (int State, int Flags)[] entries) =>
        State(classes, states, [.. entries.Select(e => Words(e.State, e.Flags))]);

    /// <summary>Contextual substitution: entries name the lookups for the marked and current glyph (-1 none).</summary>
    public static byte[] Contextual((int, int)[] classes, int[][] states, (int State, int Flags, int Mark, int Current)[] entries, params byte[][] lookups)
    {
        int at = 4 * lookups.Length;
        var offsets = new List<long>();
        foreach (byte[] l in lookups)
        {
            offsets.Add(at);
            at += Pad(l).Length;
        }

        return State(classes, states, [.. entries.Select(e => Words(e.State, e.Flags, e.Mark, e.Current))], 4, data => Longs(data), Join(Longs([.. offsets]), Join([.. lookups.Select(Pad)])));
    }

    /// <summary>Ligature substitution: the component of a glyph is at glyph + offset in <paramref name="components"/>.</summary>
    public static byte[] Ligature((int, int)[] classes, int[][] states, (int State, int Flags, int Action)[] entries, long[] actions, int[] components, int[] ligatures)
    {
        byte[] a = Longs(actions);
        byte[] c = Pad(Words(components));
        return State(classes, states, [.. entries.Select(e => Words(e.State, e.Flags, e.Action))], 12, data => Longs(data, data + a.Length, data + a.Length + c.Length), Join(a, c, Words(ligatures)));
    }

    public static byte[] Insertion((int, int)[] classes, int[][] states, (int State, int Flags, int Current, int Marked)[] entries, params int[] glyphs) =>
        State(classes, states, [.. entries.Select(e => Words(e.State, e.Flags, e.Current, e.Marked))], 4, data => Longs(data), Words(glyphs));

    public static byte[] Subtable(int type, byte[] body, uint flags = 1, uint coverage = 0)
    {
        body = Pad(body);
        return Join(Longs(12 + body.Length, coverage | (uint)type, flags), body);
    }

    public static byte[] Chain(uint defaults, (int Type, int Selector, uint Enable, uint Disable)[] features, params byte[][] subtables)
    {
        byte[] f = Join([.. features.Select(x => Join(Words(x.Type, x.Selector), Longs(x.Enable, x.Disable)))]);
        byte[] s = Join(subtables);
        return Join(Longs(defaults, 16 + f.Length + s.Length, features.Length, subtables.Length), f, s);
    }

    public static byte[] Morx(params byte[][] chains) => Join(Words(2, 0), Longs(chains.Length), Join(chains));

    /// <summary>A morx table of one chain whose subtables are all on.</summary>
    public static byte[] Simple(params byte[][] subtables) => Morx(Chain(1, [], subtables));

    /// <summary>A <c>feat</c> table: feature types in ascending order, each with its settings; the first setting is the default.</summary>
    public static byte[] Feat(params (int Type, bool Exclusive, int[] Settings)[] features)
    {
        int at = 12 + (12 * features.Length);
        var records = new List<byte>();
        var settings = new List<byte>();
        foreach ((int type, bool exclusive, int[] values) in features)
        {
            records.AddRange(Join(Words(type, values.Length), Longs(at + settings.Count), Words(exclusive ? 0x8000 : 0, 256)));
            foreach (int v in values)
            {
                settings.AddRange(Words(v, 256));
            }
        }

        return Join(Longs(0x00010000), Words(features.Length, 0), Longs(0), [.. records], [.. settings]);
    }

    public static byte[] KerxSubtable(int format, byte[] body, uint coverage = 0)
    {
        body = Pad(body);
        return Join(Longs(12 + body.Length, coverage | (uint)format, 0), body);
    }

    public static byte[] Kerx(params byte[][] subtables) => Join(Words(2, 0), Longs(subtables.Length), Join(subtables));

    public static byte[] Pairs(params (int Left, int Right, int Value)[] pairs) =>
        Join(Longs(pairs.Length, 0, 0, 0), Join([.. pairs.Select(p => Words(p.Left, p.Right, p.Value))]), Words(0xFFFF, 0xFFFF, 0));

    public static byte[] Kern(params byte[][] subtables) => Join(Longs(0x00010000, subtables.Length), Join(subtables));

    public static byte[] KernSubtable(int format, byte[] body, int coverage = 0)
    {
        body = Pad(body);
        return Join(Longs(8 + body.Length), Words(coverage | format, 0), body);
    }

    public static byte[] KernPairs(params (int Left, int Right, int Value)[] pairs) =>
        Join(Words(pairs.Length, 0, 0, 0), Join([.. pairs.Select(p => Words(p.Left, p.Right, p.Value))]), Words(0xFFFF, 0xFFFF, 0));

    /// <summary>An <c>ankr</c> table with the anchor points of the listed glyphs, in ascending order.</summary>
    public static byte[] Ankr(params (int Glyph, (int X, int Y)[] Points)[] glyphs)
    {
        var data = new List<byte>();
        var map = new List<(int, int)>();
        foreach ((int glyph, (int X, int Y)[] points) in glyphs)
        {
            map.Add((glyph, data.Count));
            data.AddRange(Longs(points.Length));
            foreach ((int x, int y) in points)
            {
                data.AddRange(Words(x, y));
            }
        }

        byte[] lookup = Pad(Lookup(6, [.. map]));
        return Join(Words(0, 0), Longs(12, 12 + lookup.Length), lookup, [.. data]);
    }

    public static byte[] Build(params (string Tag, byte[] Data)[] extra) => BuildFor([.. Enumerable.Range('A', 26)], extra);

    // A character that is a combining mark gets a glyph with no advance, as fonts give their marks.
    private static bool IsMark(int[] characters, int glyph) =>
        glyph >= 1 && glyph <= characters.Length && char.GetUnicodeCategory((char)characters[glyph - 1]) == System.Globalization.UnicodeCategory.NonSpacingMark;

    /// <summary>Like <see cref="Build"/>, with <paramref name="characters"/>, in ascending order, as glyphs 1 and up.</summary>
    public static byte[] BuildFor(int[] characters, params (string Tag, byte[] Data)[] extra)
    {
        byte[] head = new byte[54];
        Longs(0x00010000, 0x00010000, 0, 0x5F0F3CF5).CopyTo(head, 0);
        Words(0, 1000).CopyTo(head, 16);
        Words(0, 0, 500, 800).CopyTo(head, 36);
        Words(8, 2, 1).CopyTo(head, 46);
        byte[] hhea = new byte[36];
        Longs(0x00010000).CopyTo(hhea, 0);
        Words(800, -200).CopyTo(hhea, 4);
        Words(1).CopyTo(hhea, 18);
        Words(Glyphs).CopyTo(hhea, 34);
        byte[] maxp = new byte[32];
        Longs(0x00010000).CopyTo(maxp, 0);
        Words(Glyphs, 4, 1, 0, 0, 2).CopyTo(maxp, 4);
        byte[] hmtx = Join([.. Enumerable.Range(0, Glyphs).Select(g => Words(IsMark(characters, g) ? 0 : 500 + (10 * g), 0))]);

        // cmap format 4: a segment for each character, and the closing one.
        int segments = characters.Length + 1;
        byte[] subtable = Join(
            Words(4, 16 + (8 * segments), 0, 2 * segments, 0, 0, 0),
            Words([.. characters, 0xFFFF]), Words(0),
            Words([.. characters, 0xFFFF]),
            Words([.. characters.Select((c, i) => i + 1 - c), 1]),
            Words(new int[segments]));
        byte[] cmap = Join(Words(0, 1, 3, 1), Longs(12), subtable);

        // Every glyph is a small square.
        byte[] square = Pad(Join(Words(1, 0, 0, 100, 100, 3, 0), [1, 1, 1, 1], Words(0, 100, 0, -100, 0, 0, 100, 0)));
        byte[] glyf = Join([.. Enumerable.Range(0, Glyphs).Select(_ => square)]);
        byte[] loca = Longs([.. Enumerable.Range(0, Glyphs + 1).Select(g => (long)g * square.Length)]);
        byte[] post = Join(Longs(0x00030000), new byte[28]);

        string[] strings = ["AAT test", "Regular", "AAT test Regular", "AATTest-Regular"];
        int[] ids = [1, 2, 4, 6];
        var records = new List<byte>();
        var text = new List<byte>();
        for (int i = 0; i < ids.Length; i++)
        {
            byte[] s = System.Text.Encoding.BigEndianUnicode.GetBytes(strings[i]);
            records.AddRange(Words(3, 1, 0x409, ids[i], s.Length, text.Count));
            text.AddRange(s);
        }

        byte[] name = Join(Words(0, ids.Length, 6 + records.Count), [.. records], [.. text]);

        var tables = new List<(string Tag, byte[] Data)>
        {
            ("head", head), ("hhea", hhea), ("maxp", maxp), ("hmtx", hmtx), ("cmap", cmap), ("glyf", glyf), ("loca", loca), ("name", name), ("post", post),
        };
        tables.AddRange(extra);
        tables.Sort((a, b) => string.CompareOrdinal(a.Tag, b.Tag));
        var directory = new List<byte>();
        var body = new List<byte>();
        int start = 12 + (16 * tables.Count);
        foreach ((string tag, byte[] data) in tables)
        {
            directory.AddRange(System.Text.Encoding.ASCII.GetBytes(tag));
            directory.AddRange(Longs(0, start + body.Count, data.Length));
            body.AddRange(Pad(data));
        }

        return Join(Longs(0x00010000), Words(tables.Count, 0, 0, 0), [.. directory], [.. body]);
    }
}
