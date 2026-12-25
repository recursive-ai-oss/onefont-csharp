using OneFont.Fonts;

namespace OneFont.Shaping;

/// <summary>
/// The spaces and the non-breaking hyphen a font has no glyph for, shown with the glyph it has: they differ from the space and the
/// hyphen only in width or in line breaking (Unicode, chapter 6, "Spaces" and "Dashes and Hyphens").
/// </summary>
internal static class StandIn
{
    /// <summary>The glyph that shows a character the font lacks, or 0 when the character has no stand-in or the font lacks that too.</summary>
    public static int Glyph(FontData face, int cp) => cp switch
    {
        0x00A0 or (>= 0x2000 and <= 0x200A) or 0x202F or 0x205F or 0x3000 => face.GetGlyphIndex(0x20),
        0x2011 => face.GetGlyphIndex(0x2010),
        _ => 0,
    };

    /// <summary>
    /// The advance of a character shown by <paramref name="glyph"/>, along the line or down the column. A space with a width of its own
    /// takes it (a fraction of the em, a digit, the period, half a space); the others take the advance of the glyph.
    /// </summary>
    public static int Advance(FontData face, int cp, int glyph, bool vertical)
    {
        int Of(int g) => vertical ? face.GetVerticalAdvance(g) : face.GetAdvance(g);
        int em = face.UnitsPerEm;
        int Part(int n) => (em + (n / 2)) / n;
        switch (cp)
        {
            case 0x2001 or 0x2003 or 0x3000: return em;
            case 0x2000 or 0x2002: return Part(2);
            case 0x2004: return Part(3);
            case 0x2005: return Part(4);
            case 0x2006: return Part(6);
            case 0x2009: return Part(5);
            case 0x200A: return Part(16);
            case 0x205F: return em * 4 / 18;
            case 0x202F: return Of(glyph) / 2;
            case 0x2007:
                for (int digit = '0'; digit <= '9'; digit++)
                {
                    if (face.GetGlyphIndex(digit) is int d and > 0)
                    {
                        return Of(d);
                    }
                }

                return Of(glyph);
            case 0x2008:
                int point = face.GetGlyphIndex('.');
                point = point != 0 ? point : face.GetGlyphIndex(',');
                return Of(point != 0 ? point : glyph);
            default: return Of(glyph);
        }
    }
}
