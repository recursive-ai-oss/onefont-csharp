using System.Globalization;
using OneFont.Fonts;
using OneFont.Unicode;

namespace OneFont.Shaping;

/// <summary>
/// What CoreText does to the marks of Arabic and Hebrew letters before a <c>morx</c> table sees them, as observed with fonts built for
/// the purpose. Arabic: a hamza or madda is composed with its letter (Unicode canonical composition) and the marks are put in the
/// order of UAX #53, shadda and the modifier combining marks ahead of the vowels. Hebrew: points are put in the order Apple's fonts
/// expect and a letter takes its points into a presentation form that the font has. Only the marks of one letter are looked at, and no
/// more than <see cref="MaxMarks"/> of them, so the work is in proportion to the text.
/// </summary>
internal static class AatMarks
{
    // UAX #15 "Stream-Safe Text Format" allows 30 combining marks in a row; a longer row stays as typed.
    private const int MaxMarks = 32;

    public static void Apply(FontData face, GlyphBuffer buffer)
    {
        Span<GlyphInfo> marks = stackalloc GlyphInfo[MaxMarks];
        for (int i = 0; i + 1 < buffer.Count; i++)
        {
            int letter = buffer[i].CodePoint;
            if (!IsHebrewOrArabicLetter(letter) || CombiningClass(buffer[i + 1].CodePoint) == 0)
            {
                continue;
            }

            int n = 0;
            while (n <= MaxMarks && i + 1 + n < buffer.Count && CombiningClass(buffer[i + 1 + n].CodePoint) != 0)
            {
                n++;
            }

            if (n > MaxMarks)
            {
                while (i + 1 < buffer.Count && CombiningClass(buffer[i + 1].CodePoint) != 0)
                {
                    i++;
                }

                continue;
            }

            for (int k = 0; k < n; k++)
            {
                marks[k] = buffer[i + 1 + k];
            }

            Span<GlyphInfo> run = marks[..n];
            GlyphInfo first = buffer[i];
            bool changed = letter is (>= 0x0590 and <= 0x05FF) or (>= 0xFB1D and <= 0xFB4F)
                ? Hebrew(face, ref first, ref run)
                : Arabic(face, ref first, ref run);
            if (changed)
            {
                // What moved or merged shares the letter's cluster, so clusters still never run backwards.
                buffer[i] = first;
                for (int k = 0; k < run.Length; k++)
                {
                    run[k].Cluster = first.Cluster;
                    buffer[i + 1 + k] = run[k];
                }

                for (int k = run.Length; k < n; k++)
                {
                    buffer.RemoveAt(i + 1 + run.Length);
                }
            }

            i += run.Length;
        }
    }

    private static bool IsHebrewOrArabicLetter(int cp) =>
        cp is (>= 0x0590 and <= 0x06FF) or (>= 0x0750 and <= 0x077F) or (>= 0x0870 and <= 0x08FF) or (>= 0xFB1D and <= 0xFDFF) or (>= 0xFE70 and <= 0xFEFF)
        && CharUnicodeInfo.GetUnicodeCategory(cp) <= UnicodeCategory.OtherLetter;

    private static int CombiningClass(int cp)
    {
        uint i = (uint)(cp - MarkClassData.First);
        return i < (uint)MarkClassData.CombiningClass.Length ? MarkClassData.CombiningClass[(int)i] : cp == 0xFB1E ? 26 : 0;
    }

    private static bool Replace(FontData face, ref GlyphInfo letter, int composed)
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

    // The place of a point among the marks of one letter; 0 for an accent or other mark, which follows the points.
    private static int HebrewPlace(int cp) => cp switch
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

    private static bool Hebrew(FontData face, ref GlyphInfo letter, ref Span<GlyphInfo> marks)
    {
        bool points = false;
        foreach (GlyphInfo m in marks)
        {
            points |= HebrewPlace(m.CodePoint) != 0;
        }

        bool changed = false;
        if (points)
        {
            // Points in their places, then the other marks by combining class; a row of accents alone stays as typed.
            changed = Sort(marks, hebrew: true);

            // After patah or qamats, a meteg or an accent below goes before a sheva or hiriq.
            for (int k = 0; k + 2 < marks.Length; k++)
            {
                if (marks[k].CodePoint is 0x05B7 or 0x05B8 && marks[k + 1].CodePoint is 0x05B0 or 0x05B4
                    && (marks[k + 2].CodePoint == 0x05BD || CombiningClass(marks[k + 2].CodePoint) == 220))
                {
                    (marks[k + 1], marks[k + 2]) = (marks[k + 2], marks[k + 1]);
                    changed = true;
                }
            }
        }

        // A font that can position marks (GPOS or kerx) keeps them apart: CoreText composes only for a font that cannot.
        bool positions = face.Layout.Gpos is not null || face.Aat?.Kerx is not null;
        while (!positions && marks.Length > 0 && Replace(face, ref letter, HebrewForm(letter.CodePoint, marks[0].CodePoint)))
        {
            marks = marks[1..];
            changed = true;
        }

        return changed;
    }

    // The presentation forms of the Alphabetic Presentation Forms block, by their canonical decompositions (UnicodeData.txt);
    // Unicode excludes them from composition, CoreText composes them.
    private static int HebrewForm(int letter, int point) => (letter, point) switch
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

    private static bool Arabic(FontData face, ref GlyphInfo letter, ref Span<GlyphInfo> marks)
    {
        // Canonical order, then canonical composition (UAX #15) of a hamza or madda: the first one that no mark of its own class stands
        // before. When the font lacks the composed letter, CoreText leaves the marks as typed.
        Span<GlyphInfo> typed = stackalloc GlyphInfo[MaxMarks];
        marks.CopyTo(typed);
        bool changed = Sort(marks, hebrew: false);
        for (int k = 0; k < marks.Length; k++)
        {
            int form = ArabicForm(letter.CodePoint, marks[k].CodePoint);
            if (form == 0 || (k > 0 && CombiningClass(marks[k - 1].CodePoint) == CombiningClass(marks[k].CodePoint)))
            {
                continue;
            }

            if (!Replace(face, ref letter, form))
            {
                typed[..marks.Length].CopyTo(marks);
                return false;
            }

            marks[(k + 1)..].CopyTo(marks[k..]);
            marks = marks[..^1];
            changed = true;
            break;
        }

        // UAX #53: shadda first; then the modifier combining marks that begin the run of class 220, and of class 230, ahead of it.
        int shadda = 0;
        for (int k = 0; k < marks.Length; k++)
        {
            if (CombiningClass(marks[k].CodePoint) == 33)
            {
                changed |= Move(marks, k, shadda++);
            }
        }

        int front = 0;
        for (int ccc = 220; ccc <= 230; ccc += 10)
        {
            int k = 0;
            while (k < marks.Length && CombiningClass(marks[k].CodePoint) != ccc)
            {
                k++;
            }

            while (k < marks.Length && CombiningClass(marks[k].CodePoint) == ccc && IsModifierMark(marks[k].CodePoint))
            {
                changed |= Move(marks, k++, front++);
            }
        }

        return changed;
    }

    private static int ArabicForm(int letter, int mark) => (letter, mark) switch
    {
        (0x0627, 0x0653) => 0x0622,
        (0x0627, 0x0654) => 0x0623,
        (0x0648, 0x0654) => 0x0624,
        (0x0627, 0x0655) => 0x0625,
        (0x064A, 0x0654) => 0x0626,
        (0x06D5, 0x0654) => 0x06C0,
        (0x06C1, 0x0654) => 0x06C2,
        (0x06D2, 0x0654) => 0x06D3,
        _ => 0,
    };

    // The Modifier Combining Marks of UAX #53.
    private static bool IsModifierMark(int cp) =>
        cp is 0x0654 or 0x0655 or 0x0658 or 0x06DC or 0x06E3 or 0x06E7 or 0x06E8 or 0x08CA or 0x08CB or 0x08CD or 0x08CE or 0x08CF or 0x08D3 or 0x08F3;

    private static bool Move(Span<GlyphInfo> marks, int from, int to)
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
    private static bool Sort(Span<GlyphInfo> marks, bool hebrew)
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

    private static int Key(int cp, bool hebrew) => hebrew && HebrewPlace(cp) is int place and > 0 ? place - 256 : CombiningClass(cp);
}
