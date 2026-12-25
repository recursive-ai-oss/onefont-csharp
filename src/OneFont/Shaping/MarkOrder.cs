using OneFont.Fonts;
using OneFont.Unicode;

namespace OneFont.Shaping;

/// <summary>
/// The order fonts expect the marks of a letter in, where it differs from the order text is typed or normalized in. Hebrew: the points
/// go in the order the SBL Hebrew fonts and their successors look them up (the shin and sin dots, dagesh, rafe and holam ahead of the
/// vowels), and in a font that does not position marks a letter takes its points into a presentation form. Only the marks between two
/// characters of combining class 0 are looked at, and no more than <see cref="MaxMarks"/> of them, so the work is in proportion to
/// the text.
/// </summary>
internal static class MarkOrder
{
    // UAX #15 "Stream-Safe Text Format" allows 30 combining marks in a row; a longer row stays as typed.
    public const int MaxMarks = 32;

    /// <summary>
    /// Orders the Hebrew marks of a run that GSUB will see. With <paramref name="compose"/> (the run is not positioned by a
    /// <c>mark</c> feature) a letter also takes each point that nothing blocks into a presentation form the font has.
    /// </summary>
    public static void Apply(FontData face, GlyphBuffer buffer, bool compose)
    {
        Span<GlyphInfo> marks = stackalloc GlyphInfo[MaxMarks];
        for (int i = 0; i < buffer.Count; i++)
        {
            if (CombiningClass(buffer[i].CodePoint) == 0)
            {
                continue;
            }

            int n = 0;
            bool hebrew = false;
            for (; i + n < buffer.Count && CombiningClass(buffer[i + n].CodePoint) is not 0; n++)
            {
                int cp = buffer[i + n].CodePoint;
                hebrew |= cp is (>= 0x0591 and <= 0x05C7) or 0xFB1E;
                if (n < MaxMarks)
                {
                    marks[n] = buffer[i + n];
                }
            }

            if (!hebrew || n > MaxMarks)
            {
                i += n - 1;
                continue;
            }

            Span<GlyphInfo> run = marks[..n];
            bool changed = Hebrew(run, qamatsQatan: true);
            bool starter = i > 0;
            GlyphInfo letter = starter ? buffer[i - 1] : default;
            if (compose && starter)
            {
                // Canonical composition's blocking rule (UAX #15, D115), on the order above: a point joins the letter unless a mark
                // that stays before it has the same or a later place.
                int kept = 0;
                int last = int.MinValue;
                for (int k = 0; k < run.Length; k++)
                {
                    int key = Key(run[k].CodePoint, hebrew: true);
                    if (last < key && Replace(face, ref letter, HebrewForm(letter.CodePoint, run[k].CodePoint)))
                    {
                        changed = true;
                        if (face.Layout.Gdef is { HasGlyphClasses: true } gdef)
                        {
                            letter.Class = (byte)gdef.GlyphClass(letter.Glyph);
                        }

                        continue;
                    }

                    run[kept++] = run[k];
                    last = key;
                }

                run = run[..kept];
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

                for (int k = 0; k < run.Length; k++)
                {
                    run[k].Cluster = cluster;
                    buffer[i + k] = run[k];
                }

                for (int k = run.Length; k < n; k++)
                {
                    buffer.RemoveAt(i + run.Length);
                }
            }

            i += run.Length - 1;
        }
    }

    public static int CombiningClass(int cp)
    {
        uint i = (uint)(cp - MarkClassData.First);
        return i < (uint)MarkClassData.CombiningClass.Length ? MarkClassData.CombiningClass[(int)i] : cp == 0xFB1E ? 26 : 0;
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
