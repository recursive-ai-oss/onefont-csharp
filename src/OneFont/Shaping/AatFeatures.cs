using OneFont.Fonts;

namespace OneFont.Shaping;

/// <summary>
/// Turns OpenType feature settings into the AAT feature type and selector pairs of Apple's Font Feature Registry, the pairs a
/// <c>morx</c> chain's feature table lists.
/// </summary>
internal static class AatFeatures
{
    private const byte Exclusive = 1;

    // A setting turned on asks for (Type, Selector). Turned off, a nonexclusive type asks for the selector after it, and an exclusive
    // type for the font's default selector.
    private static readonly (uint Tag, ushort Type, ushort Selector, byte Kind)[] Map = Build();

    private static (uint, ushort, ushort, byte)[] Build()
    {
        var map = new List<(uint, ushort, ushort, byte)>();
        void Add(string tag, int type, int selector, byte kind = 0) => map.Add((Be.Tag(tag), (ushort)type, (ushort)selector, kind));

        // Ligatures (1).
        Add("rlig", 1, 0);
        Add("liga", 1, 2);
        Add("dlig", 1, 4);
        Add("clig", 1, 18);
        Add("hlig", 1, 20);

        // Vertical substitution (4).
        Add("vert", 4, 0);
        Add("vrt2", 4, 0);

        // Number spacing (6), vertical position (10), fractions (11), typographic extras (14), mathematical extras (15).
        Add("tnum", 6, 0, Exclusive);
        Add("pnum", 6, 1, Exclusive);
        Add("sups", 10, 1, Exclusive);
        Add("subs", 10, 2, Exclusive);
        Add("ordn", 10, 3, Exclusive);
        Add("sinf", 10, 4, Exclusive);
        Add("afrc", 11, 1, Exclusive);
        Add("frac", 11, 2, Exclusive);
        Add("zero", 14, 4);
        Add("mgrk", 15, 10);

        // Character shape (20), number case (21), text spacing (22), ruby (28), italic CJK Roman (32).
        ReadOnlySpan<string> shapes = ["trad", "smpl", "jp78", "jp83", "jp90"];
        for (int i = 0; i < shapes.Length; i++)
        {
            Add(shapes[i], 20, i, Exclusive);
        }

        Add("expt", 20, 10, Exclusive);
        Add("jp04", 20, 11, Exclusive);
        Add("hojo", 20, 12, Exclusive);
        Add("nlck", 20, 13, Exclusive);
        Add("tnam", 20, 14, Exclusive);
        Add("onum", 21, 0, Exclusive);
        Add("lnum", 21, 1, Exclusive);
        ReadOnlySpan<string> widths = ["pwid", "fwid", "hwid", "twid", "qwid", "palt", "halt"];
        for (int i = 0; i < widths.Length; i++)
        {
            Add(widths[i], 22, i, Exclusive);
        }

        Add("ruby", 28, 2);
        Add("ital", 32, 2);

        // Case-sensitive layout (33), stylistic alternatives (35: ss01 is 2, ss02 is 4...), contextual alternates (36).
        Add("case", 33, 0);
        Add("cpsp", 33, 2);
        for (int i = 1; i <= 20; i++)
        {
            Add($"ss{i / 10}{i % 10}", 35, 2 * i);
        }

        Add("calt", 36, 0);
        Add("swsh", 36, 2);
        Add("cswh", 36, 4);

        // Lower case (37) and upper case (38); older fonts have small capitals under the deprecated letter case type (3).
        Add("smcp", 37, 1, Exclusive);
        Add("smcp", 3, 3, Exclusive);
        Add("pcap", 37, 2, Exclusive);
        Add("c2sc", 38, 1, Exclusive);
        Add("c2pc", 38, 2, Exclusive);
        return [.. map];
    }

    /// <summary>
    /// Writes the requested pairs, type in the high half, to <paramref name="requested"/> (room for two per feature and one more) and
    /// returns how many there are. A vertical run asks for vertical forms unless a feature turns them off.
    /// </summary>
    public static int Request(AatTables tables, FeatureSet features, bool vertical, Span<uint> requested)
    {
        int n = 0;
        bool verticalOff = false;
        for (int f = 0; f < features.Count; f++)
        {
            (uint tag, int value) = features[f];
            foreach ((uint t, ushort type, ushort selector, byte kind) in Map)
            {
                if (t != tag || n >= requested.Length - 1)
                {
                    continue;
                }

                int asked = value != 0 ? selector : kind == Exclusive ? tables.DefaultSelector(type) : selector + 1;
                requested[n++] = ((uint)type << 16) | (ushort)asked;
                verticalOff |= type == 4 && value == 0;
            }
        }

        if (vertical && !verticalOff && n < requested.Length)
        {
            requested[n++] = 4u << 16;
        }

        return n;
    }
}
