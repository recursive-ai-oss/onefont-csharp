using OneFont.Fonts;
using OneFont.Unicode;

namespace OneFont.Shaping;

/// <summary>
/// The order and form fonts expect a letter and its marks in, where they differ from what was typed. Marks go in canonical order (UAX
/// #15), a letter and a mark compose into one character the font has, Arabic marks follow UAX #53, and Hebrew points go in the order
/// the Hebrew fonts look them up (the shin and sin dots, dagesh, rafe and holam ahead of the vowels). Only the marks between two
/// characters of combining class 0 are looked at, and no more than <see cref="MaxMarks"/> of them, so the work is in proportion to
/// the text.
/// </summary>
internal static class MarkOrder
{
    // UAX #15 "Stream-Safe Text Format" allows 30 combining marks in a row; a longer row stays as typed.
    public const int MaxMarks = 32;

    // A letter's own decomposition adds at most this many marks in front of the typed ones (Unicode's longest gives three).
    private const int FromLetter = 4;

    /// <summary>
    /// Orders and composes the marks of a run that GSUB will see. With <paramref name="hebrewForms"/> (a Hebrew run that no
    /// <c>mark</c> feature positions) a letter also takes each point that nothing blocks into a presentation form the font has.
    /// </summary>
    public static void Apply(FontData face, GlyphBuffer buffer, bool hebrewForms)
    {
        // Most runs have no mark at all: find the first before paying for the working space below. U+0300 is the first combining
        // mark, so Latin text is settled by the comparison alone.
        ReadOnlySpan<GlyphInfo> glyphs = buffer.Info.AsSpan(0, buffer.Count);
        for (int i = 0; i < glyphs.Length; i++)
        {
            int cp = glyphs[i].CodePoint;
            if (cp >= 0x300 && CombiningClass(cp) != 0)
            {
                ApplyFrom(face, buffer, i, hebrewForms);
                return;
            }
        }
    }

    private static void ApplyFrom(FontData face, GlyphBuffer buffer, int from, bool hebrewForms)
    {
        Span<GlyphInfo> marks = stackalloc GlyphInfo[FromLetter + MaxMarks];
        for (int i = from; i < buffer.Count; i++)
        {
            if (CombiningClass(buffer[i].CodePoint) == 0)
            {
                continue;
            }

            int n = 1;
            while (i + n < buffer.Count && CombiningClass(buffer[i + n].CodePoint) != 0)
            {
                n++;
            }

            if (n > MaxMarks)
            {
                i += n - 1;
                continue;
            }

            bool starter = i > 0;
            GlyphInfo letter = starter ? buffer[i - 1] : default;

            // A letter typed composed is taken apart, so that its own mark and the typed ones are ordered and composed together.
            int own = starter ? Decompose(face, ref letter, marks[..FromLetter]) : 0;
            Span<GlyphInfo> run = marks[(FromLetter - own)..(FromLetter + n)];
            for (int k = 0; k < n; k++)
            {
                marks[FromLetter + k] = buffer[i + k];
            }

            bool hebrew = false;
            bool arabic = false;
            foreach (GlyphInfo m in run)
            {
                hebrew |= m.CodePoint is (>= 0x0591 and <= 0x05C7) or 0xFB1E;
                arabic |= m.CodePoint is (>= 0x0600 and <= 0x06FF) or (>= 0x0750 and <= 0x077F) or (>= 0x0870 and <= 0x08FF);
            }

            bool changed = hebrew ? Hebrew(run, qamatsQatan: true) : Sort(run, hebrew: false);
            int count = run.Length;
            if (starter)
            {
                count = Compose(face, ref letter, run, hebrew, hebrewForms);
            }

            // A presentation form stays apart: its points are looked up one by one, as when they are typed after the plain letter.
            if (count > n && !(starter && IsHebrewForm(buffer[i - 1].CodePoint)))
            {
                // The letter did not go back together: keep it as typed.
                letter = buffer[i - 1];
                run = marks.Slice(FromLetter, n);
                for (int k = 0; k < n; k++)
                {
                    run[k] = buffer[i + k];
                }

                changed = hebrew ? Hebrew(run, qamatsQatan: true) : Sort(run, hebrew: false);
                count = n;
            }
            else
            {
                changed |= count != n || (starter && letter.CodePoint != buffer[i - 1].CodePoint);
                run = run[..count];
            }

            if (arabic)
            {
                changed |= AatMarks.ShaddaAndModifiersFirst(run);
            }

            if (changed)
            {
                // What moved or merged shares the letter's cluster, so clusters still never run backwards.
                int cluster = starter ? letter.Cluster : int.MaxValue;
                for (int k = 0; k < n; k++)
                {
                    cluster = Math.Min(cluster, buffer[i + k].Cluster);
                }

                if (starter)
                {
                    letter.Cluster = cluster;
                    buffer[i - 1] = letter;
                }

                if (count > n)
                {
                    buffer.Insert(i + n, count - n);
                }

                for (int k = 0; k < count; k++)
                {
                    run[k].Cluster = cluster;
                    buffer[i + k] = run[k];
                }

                for (int k = count; k < n; k++)
                {
                    buffer.RemoveAt(i + count);
                }
            }

            i += count - 1;
        }
    }

    // Canonical composition's blocking rule (UAX #15, D115), on the order given: a mark joins the letter unless a mark that stays
    // before it has the same or a later place. Returns how many marks stay, moved to the front of the span.
    private static int Compose(FontData face, ref GlyphInfo letter, Span<GlyphInfo> marks, bool hebrew, bool hebrewForms)
    {
        int kept = 0;
        int last = int.MinValue;
        for (int k = 0; k < marks.Length; k++)
        {
            int key = Key(marks[k].CodePoint, hebrew);
            if (last < key)
            {
                int composed = Composite(letter.CodePoint, marks[k].CodePoint);
                if (composed == 0 && hebrewForms)
                {
                    composed = HebrewForm(letter.CodePoint, marks[k].CodePoint);
                }

                if (Replace(face, ref letter, composed))
                {
                    SetClass(face, ref letter);
                    continue;
                }
            }

            marks[kept++] = marks[k];
            last = key;
        }

        return kept;
    }

    // Replaces a composed letter by its base letter and writes its marks to the end of the span, if the font has all of them.
    private static int Decompose(FontData face, ref GlyphInfo letter, Span<GlyphInfo> marks)
    {
        int count = 0;
        GlyphInfo part = letter;
        while (count < marks.Length && TryDecomposeLetter(part.CodePoint, out int first, out int second))
        {
            GlyphInfo mark = part;
            if (!Replace(face, ref mark, second) || !Replace(face, ref part, first))
            {
                return 0;
            }

            SetClass(face, ref mark);
            marks[marks.Length - ++count] = mark;
        }

        if (count > 0)
        {
            SetClass(face, ref part);
            letter = part;
        }

        return count;
    }

    // A composed letter, or a Hebrew presentation form: Unicode never composes those, but their points order with the typed ones.
    private static bool TryDecomposeLetter(int cp, out int letter, out int mark) =>
        TryDecompose(cp, out letter, out mark) || (IsHebrewForm(cp) && TryDecomposeOneWay(cp, out letter, out mark) && mark != 0);

    private static bool IsHebrewForm(int cp) => cp is >= 0xFB1D and <= 0xFB4E;

    private static bool TryDecomposeOneWay(int composed, out int first, out int second)
    {
        int i = composed < 0x340 ? -1 : NormalizationData.Other.BinarySearch(composed);
        first = i >= 0 ? NormalizationData.OtherFirst[i] : 0;
        second = i >= 0 ? NormalizationData.OtherSecond[i] : 0;
        return i >= 0;
    }

    // Unicode's longest canonical decomposition has four characters.
    private const int MaxSpelled = 4;

    /// <summary>
    /// Writes a character the font lacks as the parts of its canonical decomposition (UAX #15) the font has, taken apart no further
    /// than it has to be. Returns the number of parts, or 0 when the font cannot show it that way.
    /// </summary>
    public static int Spell(FontData face, int cp, Span<int> parts)
    {
        // Most of what a font lacks is in blocks where nothing decomposes: ideographs, variation selectors, emoji.
        if (cp is (>= 0x3100 and < 0xF900) or (> 0xFB4E and < 0x10000) or (>= 0x1D200 and < 0x2F800) or >= 0x2FA20)
        {
            return 0;
        }

        Span<int> tail = stackalloc int[MaxSpelled];
        for (int t = 0; t < MaxSpelled - 1 && (TryDecompose(cp, out int first, out int second) || TryDecomposeOneWay(cp, out first, out second));)
        {
            if (second != 0)
            {
                if (face.GetGlyphIndex(second) == 0)
                {
                    return 0;
                }

                tail[t++] = second;
            }

            if (face.GetGlyphIndex(first) != 0)
            {
                parts[0] = first;
                for (int k = 0; k < t; k++)
                {
                    parts[1 + k] = tail[t - 1 - k];
                }

                return 1 + t;
            }

            cp = first;
        }

        return 0;
    }

    public static bool CanSpell(FontData face, int cp) => Spell(face, cp, stackalloc int[MaxSpelled]) > 0;

    /// <summary>Adds the parts of a character the font lacks to the buffer, all in its cluster. Returns false, adding nothing, when it has none.</summary>
    public static bool AddSpelled(FontData face, GlyphBuffer buffer, int cp, int cluster)
    {
        Span<int> parts = stackalloc int[MaxSpelled];
        int n = Spell(face, cp, parts);
        for (int k = 0; k < n; k++)
        {
            var info = new GlyphInfo { Glyph = face.GetGlyphIndex(parts[k]), Cluster = cluster, CodePoint = parts[k] };
            SetClass(face, ref info);
            buffer.Add(info);
        }

        return n > 0;
    }

    private static void SetClass(FontData face, ref GlyphInfo info) =>
        info.Class = face.Layout.Gdef is { HasGlyphClasses: true } gdef ? (byte)gdef.GlyphClass(info.Glyph)
            : Scripts.IsMark(info.CodePoint) ? (byte)Gdef.ClassMark : (byte)Gdef.ClassBase;

    // The classes of U+0000 to U+30FF, where the scripts with marks mostly are, one byte each: every glyph of a run is asked.
    private const int DirectLimit = 0x3100;

    private static readonly byte[] DirectClasses = BuildDirectClasses();

    private static byte[] BuildDirectClasses()
    {
        var classes = new byte[DirectLimit];
        ReadOnlySpan<int> first = NormalizationData.ClassFirst;
        for (int i = 0; i < first.Length && first[i] < DirectLimit; i++)
        {
            classes.AsSpan(first[i], Math.Min(NormalizationData.ClassLast[i], DirectLimit - 1) - first[i] + 1).Fill((byte)NormalizationData.ClassValue[i]);
        }

        return classes;
    }

    public static int CombiningClass(int cp) => (uint)cp < DirectLimit ? DirectClasses[cp] : SearchClass(cp);

    private static int SearchClass(int cp)
    {
        // Ideographs, Hangul syllables, variation selectors and the emoji planes have no combining marks.
        if (cp is (>= 0x3400 and <= 0x9FFF) or (>= 0xAC00 and <= 0xD7AF) or (>= 0xFE00 and <= 0xFE0F) or >= 0x1F000)
        {
            return 0;
        }

        int i = NormalizationData.ClassFirst.BinarySearch(cp);
        i = i >= 0 ? i : ~i - 1;
        return i >= 0 && cp <= NormalizationData.ClassLast[i] ? NormalizationData.ClassValue[i] : 0;
    }

    // What the composition tables say of U+0000 to U+30FF, so that the many letters and marks they say nothing of (Hebrew points, most
    // Arabic vowel signs) are settled without a search.
    private const byte HasParts = 1, StartsPair = 2, EndsPair = 4;

    private static readonly byte[] PairRoles = BuildPairRoles();

    private static byte[] BuildPairRoles()
    {
        var roles = new byte[DirectLimit];
        void Mark(ReadOnlySpan<int> characters, byte role)
        {
            foreach (int cp in characters)
            {
                if (cp < DirectLimit)
                {
                    roles[cp] |= role;
                }
            }
        }

        Mark(NormalizationData.Composite, HasParts);
        Mark(NormalizationData.PairFirst, StartsPair);
        Mark(NormalizationData.PairSecond, EndsPair);
        return roles;
    }

    private static bool Lacks(int cp, byte role) => (uint)cp < DirectLimit && (PairRoles[cp] & role) == 0;

    private static int Composite(int letter, int mark)
    {
        if (Lacks(mark, EndsPair) || Lacks(letter, StartsPair))
        {
            return 0;
        }

        ReadOnlySpan<int> first = NormalizationData.PairFirst;
        ReadOnlySpan<int> second = NormalizationData.PairSecond;
        int lo = 0;
        int hi = first.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            int order = first[mid] != letter ? first[mid].CompareTo(letter) : second[mid].CompareTo(mark);
            if (order == 0)
            {
                return NormalizationData.PairComposed[mid];
            }

            if (order < 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return 0;
    }

    private static bool TryDecompose(int composed, out int letter, out int mark)
    {
        int i = Lacks(composed, HasParts) ? -1 : NormalizationData.Composite.BinarySearch(composed);
        letter = i >= 0 ? NormalizationData.CompositeFirst[i] : 0;
        mark = i >= 0 ? NormalizationData.CompositeSecond[i] : 0;
        return i >= 0;
    }

    // The place of a point among the marks of one letter; 0 for an accent or other mark, which follows the points.
    public static int HebrewPlace(int cp) => cp switch
    {
        0x05C1 => 1, // shin dot
        0x05C2 => 2, // sin dot
        0x05BC => 3, // dagesh
        0x05BF => 4, // rafe
        0x05B9 or 0x05BA => 5, // holam
        0x05B1 => 6,
        0x05B2 => 7,
        0x05B3 => 8, // the hataf vowels
        0x05B5 => 9,
        0x05B6 => 10,
        0x05B7 => 11,
        0x05B8 or 0x05C7 => 12,
        0x05B0 => 13, // sheva
        0x05B4 => 14, // hiriq
        0x05BB => 15, // qubuts
        0x05BD => 16, // meteg
        _ => 0,
    };

    /// <summary>Puts the points in their places, then the other marks by combining class. Returns whether anything moved.</summary>
    public static bool Hebrew(Span<GlyphInfo> marks, bool qamatsQatan)
    {
        bool changed = Sort(marks, hebrew: true);

        // After patah or qamats, a meteg or an accent below goes before a sheva or hiriq.
        for (int k = 0; k + 2 < marks.Length; k++)
        {
            if ((marks[k].CodePoint is 0x05B7 or 0x05B8 || (qamatsQatan && marks[k].CodePoint == 0x05C7)) && marks[k + 1].CodePoint is 0x05B0 or 0x05B4
                && (marks[k + 2].CodePoint == 0x05BD || CombiningClass(marks[k + 2].CodePoint) == 220))
            {
                (marks[k + 1], marks[k + 2]) = (marks[k + 2], marks[k + 1]);
                changed = true;
            }
        }

        return changed;
    }

    public static bool Replace(FontData face, ref GlyphInfo letter, int composed)
    {
        int glyph = composed == 0 ? 0 : face.GetGlyphIndex(composed);
        if (glyph == 0)
        {
            return false;
        }

        letter.Glyph = glyph;
        letter.CodePoint = composed;
        return true;
    }

    // The presentation forms of the Alphabetic Presentation Forms block, by their canonical decompositions (UnicodeData.txt);
    // Unicode excludes them from composition, so only shapers compose them.
    public static int HebrewForm(int letter, int point) => (letter, point) switch
    {
        (0x05D9, 0x05B4) => 0xFB1D,
        (0x05F2, 0x05B7) => 0xFB1F,
        (0x05E9, 0x05C1) => 0xFB2A,
        (0x05E9, 0x05C2) => 0xFB2B,
        (0xFB49, 0x05C1) or (0xFB2A, 0x05BC) => 0xFB2C,
        (0xFB49, 0x05C2) or (0xFB2B, 0x05BC) => 0xFB2D,
        (0x05D0, 0x05B7) => 0xFB2E,
        (0x05D0, 0x05B8) => 0xFB2F,
        (0x05D5, 0x05B9) => 0xFB4B,
        (0x05D1, 0x05BF) => 0xFB4C,
        (0x05DB, 0x05BF) => 0xFB4D,
        (0x05E4, 0x05BF) => 0xFB4E,

        // A letter with dagesh; het, final mem, final nun, ayin and final tsadi have no such form.
        ( >= 0x05D0 and <= 0x05EA, 0x05BC) when letter is not (0x05D7 or 0x05DD or 0x05DF or 0x05E2 or 0x05E5) => 0xFB30 + letter - 0x05D0,
        _ => 0,
    };

    public static bool Move(Span<GlyphInfo> marks, int from, int to)
    {
        if (from == to)
        {
            return false;
        }

        GlyphInfo moved = marks[from];
        marks[to..from].CopyTo(marks[(to + 1)..]);
        marks[to] = moved;
        return true;
    }

    // A stable insertion sort of at most MaxMarks marks: by combining class, or for Hebrew by the points' places with the other marks
    // after them by class.
    public static bool Sort(Span<GlyphInfo> marks, bool hebrew)
    {
        bool changed = false;
        for (int k = 1; k < marks.Length; k++)
        {
            int to = k;
            while (to > 0 && Key(marks[to - 1].CodePoint, hebrew) > Key(marks[k].CodePoint, hebrew))
            {
                to--;
            }

            changed |= Move(marks, k, to);
        }

        return changed;
    }

    public static int Key(int cp, bool hebrew) => hebrew && HebrewPlace(cp) is int place and > 0 ? place - 256 : CombiningClass(cp);
}
