namespace OneFont;

/// <summary>
/// The Vertical_Orientation property of a character (Unicode Standard Annex #50): how it is set in vertical text. A caller that
/// sets mixed text in a vertical column splits the run into upright and sideways pieces with it (CSS <c>text-orientation: mixed</c>).
/// </summary>
public enum VerticalOrientation
{
    /// <summary>R: rotated 90 degrees clockwise compared to the code charts. The default for every code point the data does not list as another value (Latin, Greek, Cyrillic, Arabic, most punctuation).</summary>
    Rotated = 0,

    /// <summary>U: upright, in the same orientation as in the code charts (ideographs, kana, Hangul, most CJK symbols).</summary>
    Upright = 1,

    /// <summary>Tr: transformed typographically, with a fallback to rotated: use the font's vertical form (GSUB <c>vert</c>) if it has one, else rotate.</summary>
    TransformedRotated = 2,

    /// <summary>Tu: transformed typographically, with a fallback to upright: use the font's vertical form (GSUB <c>vert</c>) if it has one, else stand upright.</summary>
    TransformedUpright = 3,
}
