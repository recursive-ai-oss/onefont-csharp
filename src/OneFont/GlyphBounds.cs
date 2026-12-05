namespace OneFont;

/// <summary>
/// The tight ink bounds of a glyph: the exact extents of its curves (not of their control points), in font units with y pointing up.
/// A glyph with no ink gives <see cref="IsEmpty"/> <see langword="true"/> and zeros.
/// </summary>
public readonly struct GlyphBounds : IEquatable<GlyphBounds>
{
    private readonly bool _hasInk;

    /// <summary>Creates bounds with ink.</summary>
    /// <param name="minX">The smallest x.</param>
    /// <param name="minY">The smallest y.</param>
    /// <param name="maxX">The largest x.</param>
    /// <param name="maxY">The largest y.</param>
    public GlyphBounds(float minX, float minY, float maxX, float maxY)
    {
        MinX = minX;
        MinY = minY;
        MaxX = maxX;
        MaxY = maxY;
        _hasInk = true;
    }

    /// <summary>Gets the smallest x of the ink, in font units; 0 when <see cref="IsEmpty"/>.</summary>
    public float MinX { get; }

    /// <summary>Gets the smallest y of the ink (the lowest point), in font units; 0 when <see cref="IsEmpty"/>.</summary>
    public float MinY { get; }

    /// <summary>Gets the largest x of the ink, in font units; 0 when <see cref="IsEmpty"/>.</summary>
    public float MaxX { get; }

    /// <summary>Gets the largest y of the ink (the highest point), in font units; 0 when <see cref="IsEmpty"/>.</summary>
    public float MaxY { get; }

    /// <summary>Gets whether the glyph has no ink: a blank glyph, a glyph without an outline (including bitmap-only glyphs) or an id out of range.</summary>
    public bool IsEmpty => !_hasInk;

    /// <inheritdoc/>
    public bool Equals(GlyphBounds other) => _hasInk == other._hasInk && MinX == other.MinX && MinY == other.MinY && MaxX == other.MaxX && MaxY == other.MaxY;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is GlyphBounds b && Equals(b);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(_hasInk, MinX, MinY, MaxX, MaxY);

    /// <summary>Gets whether two bounds are equal.</summary>
    /// <param name="left">The first value.</param>
    /// <param name="right">The second value.</param>
    /// <returns><see langword="true"/> when equal.</returns>
    public static bool operator ==(GlyphBounds left, GlyphBounds right) => left.Equals(right);

    /// <summary>Gets whether two bounds differ.</summary>
    /// <param name="left">The first value.</param>
    /// <param name="right">The second value.</param>
    /// <returns><see langword="true"/> when different.</returns>
    public static bool operator !=(GlyphBounds left, GlyphBounds right) => !left.Equals(right);
}
