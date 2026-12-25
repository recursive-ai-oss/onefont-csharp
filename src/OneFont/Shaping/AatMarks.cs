using System.Globalization;
using OneFont.Fonts;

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
    private const int MaxMarks = MarkOrder.MaxMarks;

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

    // Only the marks of the Hebrew to N'Ko blocks and Arabic's extensions are moved here, whatever else follows a letter.
    private static int CombiningClass(int cp) => cp is (>= 0x0590 and <= 0x08FF) or 0xFB1E ? MarkOrder.CombiningClass(cp) : 0;

    private static bool IsHebrewOrArabicLetter(int cp) =>
        cp is (>= 0x0590 and <= 0x06FF) or (>= 0x0750 and <= 0x077F) or (>= 0x0870 and <= 0x08FF) or (>= 0xFB1D and <= 0xFDFF) or (>= 0xFE70 and <= 0xFEFF)
        && CharUnicodeInfo.GetUnicodeCategory(cp) <= UnicodeCategory.OtherLetter;

    private static bool Hebrew(FontData face, ref GlyphInfo letter, ref Span<GlyphInfo> marks)
    {
        bool points = false;
        foreach (GlyphInfo m in marks)
        {
            points |= MarkOrder.HebrewPlace(m.CodePoint) != 0;
        }

        // A row of accents alone stays as typed.
        bool changed = points && MarkOrder.Hebrew(marks, qamatsQatan: false);

        // A font that can position marks (GPOS or kerx) keeps them apart: CoreText composes only for a font that cannot.
        bool positions = face.Layout.Gpos is not null || face.Aat?.Kerx is not null;
        while (!positions && marks.Length > 0 && MarkOrder.Replace(face, ref letter, MarkOrder.HebrewForm(letter.CodePoint, marks[0].CodePoint)))
        {
            marks = marks[1..];
            changed = true;
        }

        return changed;
    }

    private static bool Arabic(FontData face, ref GlyphInfo letter, ref Span<GlyphInfo> marks)
    {
        // Canonical order, then canonical composition (UAX #15) of a hamza or madda: the first one that no mark of its own class stands
        // before. When the font lacks the composed letter, CoreText leaves the marks as typed.
        Span<GlyphInfo> typed = stackalloc GlyphInfo[MaxMarks];
        marks.CopyTo(typed);
        bool changed = MarkOrder.Sort(marks, hebrew: false);
        for (int k = 0; k < marks.Length; k++)
        {
            int form = ArabicForm(letter.CodePoint, marks[k].CodePoint);
            if (form == 0 || (k > 0 && CombiningClass(marks[k - 1].CodePoint) == CombiningClass(marks[k].CodePoint)))
            {
                continue;
            }

            if (!MarkOrder.Replace(face, ref letter, form))
            {
                typed[..marks.Length].CopyTo(marks);
                return false;
            }

            marks[(k + 1)..].CopyTo(marks[k..]);
            marks = marks[..^1];
            changed = true;
            break;
        }

        return ShaddaAndModifiersFirst(marks) | changed;
    }

    /// <summary>UAX #53 on marks in canonical order: shadda first; then the modifier combining marks that begin the run of class 220, and of class 230, ahead of it.</summary>
    public static bool ShaddaAndModifiersFirst(Span<GlyphInfo> marks)
    {
        bool changed = false;
        int shadda = 0;
        for (int k = 0; k < marks.Length; k++)
        {
            if (CombiningClass(marks[k].CodePoint) == 33)
            {
                changed |= MarkOrder.Move(marks, k, shadda++);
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
                changed |= MarkOrder.Move(marks, k++, front++);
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
}
