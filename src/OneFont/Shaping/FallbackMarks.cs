using OneFont.Fonts;

namespace OneFont.Shaping;

/// <summary>
/// Marks in a font with no GPOS table, placed by their canonical combining class (UAX #44, "Canonical_Combining_Class") from the control
/// boxes of the glyphs: above, below, to a side of or across the letter, each further mark of one class beyond the one before it. The
/// rules and distances were read from the output of a reference shaper.
/// </summary>
internal static class FallbackMarks
{
    // How far above or below the baseline a stack of marks can grow: far past any line of text, and far enough inside int that
    // adding a box to it cannot overflow.
    private const int Reach = 1 << 28;

    /// <summary>Attaches the marks of a run to their letters. Returns whether it attached any.</summary>
    public static bool Place(FontData face, GlyphBuffer buffer, bool rtl)
    {
        bool any = false;
        int letter = -1;
        int kind = -1; // the class and component the extents below belong to
        int component = 0;
        int left = 0, width = 0, top = 0, bottom = 0;
        int gap = face.UnitsPerEm / 16;
        for (int i = 0; i < buffer.Count; i++)
        {
            ref GlyphInfo g = ref buffer[i];
            // A mark is one by its character, whatever class the font gives its glyph.
            int combiningClass = MarkOrder.CombiningClass(g.CodePoint);
            if (g.Class != Gdef.ClassMark && combiningClass == 0)
            {
                // A character that draws nothing (a joiner, a soft hyphen, a variation selector) between a letter and its mark is
                // not a letter of its own. The Hangul fillers and the shorthand format controls count as letters, as in the
                // reference shaper's output.
                int cp = g.CodePoint;
                if (cp is not (0x200C or 0x200D or 0x34F)
                    && (letter < 0 || !Engine.IsDefaultIgnorable(cp) || cp is 0x115F or 0x1160 or 0x3164 or 0xFFA0 or (>= 0x1BCA0 and <= 0x1BCA3)))
                {
                    letter = i;
                    kind = -1;
                }

                continue;
            }

            int place = PlaceOf(combiningClass);
            if (place == 0 || letter < 0 || !face.TryGetControlBox(g.Glyph, out var mark))
            {
                continue;
            }

            ref GlyphInfo l = ref buffer[letter];
            int parts = Math.Max(1, (int)l.LigComps);
            int part = parts == 1 ? 0 : g.LigId != 0 && g.LigId == l.LigId && g.LigComp > 0 ? Math.Min(g.LigComp, parts) - 1 : parts - 1;
            if (place != kind || part != component)
            {
                if (!face.TryGetControlBox(l.Glyph, out var box))
                {
                    continue;
                }

                (kind, component, top, bottom) = (place, part, box.YMax, box.YMin);
                width = buffer.Pos[letter].XAdvance / parts;
                left = (rtl ? parts - 1 - part : part) * width;
            }

            int inked = mark.XMax - mark.XMin;
            int x = place switch
            {
                218 or 228 => left - mark.XMin,
                216 or 222 or 232 => left + width - mark.XMax,
                233 or 234 => left + width - mark.XMin - (inked / 2),
                _ => left + ((width - inked) / 2) - mark.XMin,
            };

            int y = 0;
            if (place is 214 or 216 or 228 or 230 or 232 or 234)
            {
                // A mark drawn higher than it has to be comes down only half the way.
                y = top + (place is 214 or 216 ? 0 : gap) - mark.YMin;
                y = y < 0 ? y >> 1 : y;
                top = Math.Clamp(y + mark.YMax, -Reach, Reach);
            }
            else if (place is 202 or 218 or 220 or 222 or 233)
            {
                // A mark already below where it would go stays there.
                y = Math.Min(0, bottom - (place == 202 ? 0 : gap) - mark.YMax);
                bottom = Math.Clamp(y + mark.YMin, -Reach, Reach);
            }

            ref GlyphPos p = ref buffer.Pos[i];
            // A placed mark takes no room, even one the font classes as a spacing glyph.
            (p.XAdvance, p.XOffset, p.YOffset, p.AttachTo, p.AttachX, p.AttachY, p.Cursive) = (0, 0, 0, letter, x, y, false);
            any = true;
        }

        return any;
    }

    // The place a combining class asks for, as a canonical class that names a position (200 to 240); 1 for a mark that only is centered,
    // and 0 for one that is left where the font draws it. The fixed classes of Hebrew points and Arabic vowel signs name no position of
    // their own, so they are given the one their signs are written in.
    private static int PlaceOf(int combiningClass) => combiningClass switch
    {
        >= 10 and <= 18 or 20 or 22 or 29 or 32 => 220, // Hebrew vowels and meteg; kasratan and kasra
        19 => 228, // holam: above, to the left
        21 => 1, // dagesh: inside the letter
        23 => 214, // rafe: just above
        24 => 232, // shin dot: above, to the right
        25 => 228, // sin dot
        26 or 27 or 28 or 30 or 31 or (>= 33 and <= 36) => 230,
        1 => 1,
        >= 200 => combiningClass,
        _ => 0,
    };
}
