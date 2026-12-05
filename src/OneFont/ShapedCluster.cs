namespace OneFont;

/// <summary>One glyph of a shaped cluster. Advances and offsets are in font design units (see <see cref="FontFace.UnitsPerEm"/>).</summary>
/// <param name="GlyphId">The glyph id in the face that shaped the run. A damaged font can substitute to an id it has no glyph for; <see cref="FontFace.GetOutline"/> and <see cref="FontFace.GetAdvance"/> accept any id.</param>
/// <param name="XAdvance">The horizontal advance, including pair kerning and other GPOS adjustments.</param>
/// <param name="XOffset">How far the glyph is drawn right of the pen position (marks, cursive attachment).</param>
/// <param name="YOffset">How far the glyph is drawn above the baseline.</param>
public readonly record struct ShapedGlyph(int GlyphId, int XAdvance, int XOffset, int YOffset)
{
    /// <summary>Creates a glyph with a vertical advance.</summary>
    /// <param name="glyphId">The glyph id.</param>
    /// <param name="xAdvance">The horizontal advance.</param>
    /// <param name="xOffset">The x offset.</param>
    /// <param name="yOffset">The y offset.</param>
    /// <param name="yAdvance">The vertical advance; see <see cref="YAdvance"/>.</param>
    public ShapedGlyph(int glyphId, int xAdvance, int xOffset, int yOffset, int yAdvance)
        : this(glyphId, xAdvance, xOffset, yOffset)
    {
        YAdvance = yAdvance;
    }

    /// <summary>
    /// Gets how far the pen moves along y after the glyph, in font units, y up: 0 in a horizontal run, and in a vertical run (see
    /// <see cref="ShapingOptions.Vertical"/>) minus the glyph's advance height, so it is negative when the pen moves down the column. It includes
    /// <c>vkrn</c> and other positioning adjustments. In a vertical run <see cref="XAdvance"/> is 0.
    /// </summary>
    public int YAdvance { get; init; }
}

/// <summary>
/// One shaped cluster of a run: the glyphs that stand for one or more characters and cannot be positioned apart (a letter with its
/// combining marks, a ligature, a syllable). A caller that lays text out by itself places each cluster separately; the clusters of a run
/// come in logical order and cover the text without gaps.
/// </summary>
public sealed class ShapedCluster
{
    // The glyphs of all clusters of one call share an array; this cluster's are a slice of it.
    private readonly ShapedGlyph[] _glyphs;
    private readonly int _first;
    private readonly int _count;

    internal ShapedCluster(int start, int length, int faceIndex, int advance, int yAdvance, bool missing, ShapedGlyph[] glyphs, int first, int count)
    {
        YAdvance = yAdvance;
        Start = start;
        Length = length;
        FaceIndex = faceIndex;
        Advance = advance;
        HasMissingGlyph = missing;
        _glyphs = glyphs;
        _first = first;
        _count = count;
    }

    /// <summary>Gets the offset of the cluster's first character in the shaped text, in UTF-16 code units.</summary>
    public int Start { get; }

    /// <summary>Gets how many UTF-16 code units of the text the cluster covers (at least 1).</summary>
    public int Length { get; }

    /// <summary>Gets the index in the <see cref="FontFallbackChain"/> of the face the cluster was shaped with; always 0 for a run shaped with one face.</summary>
    public int FaceIndex { get; }

    /// <summary>
    /// Gets the horizontal distance from the cluster's pen position to the next one, in font units: the sum of the glyphs' advances. It
    /// includes pair kerning with the cluster that follows in logical order. 0 in a vertical run (see <see cref="YAdvance"/>).
    /// </summary>
    public int Advance { get; }

    /// <summary>
    /// Gets the vertical distance from the cluster's pen position to the next one, in font units, y up: the sum of the glyphs'
    /// <see cref="ShapedGlyph.YAdvance"/>. 0 for a horizontal run; in a vertical run it is negative (the pen moves down the column), and
    /// <see cref="Advance"/> is 0.
    /// </summary>
    public int YAdvance { get; }

    /// <summary>Gets whether any glyph of the cluster is the face's missing-glyph box because the face lacks the character.</summary>
    public bool HasMissingGlyph { get; }

    /// <summary>
    /// Gets the cluster's glyphs in drawing order. Each glyph's offsets are relative to the pen position after the glyphs before it. The
    /// span is empty only when the shaper dropped every character of the run (a lone zero width joiner next to an Indic letter), in
    /// which case the run is one cluster with no glyphs and an advance of 0.
    /// </summary>
    public ReadOnlySpan<ShapedGlyph> Glyphs => new(_glyphs, _first, _count);
}
