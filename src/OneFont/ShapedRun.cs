namespace OneFont;

/// <summary>
/// Where one shaped cluster sits in a <see cref="ShapedRun"/>: the characters it covers, the face that shaped it, its total advance and
/// the range of glyphs that draw it. It is the value-type form of <see cref="ShapedCluster"/>.
/// </summary>
public readonly struct ShapedClusterRange
{
    internal ShapedClusterRange(int start, int length, int faceIndex, int advance, int yAdvance, bool missing, int firstGlyph, int glyphCount)
    {
        YAdvance = yAdvance;
        Start = start;
        Length = length;
        FaceIndex = faceIndex;
        Advance = advance;
        HasMissingGlyph = missing;
        GlyphStart = firstGlyph;
        GlyphCount = glyphCount;
    }

    /// <summary>Gets the offset of the cluster's first character in the shaped text, in UTF-16 code units.</summary>
    public int Start { get; }

    /// <summary>Gets how many UTF-16 code units of the text the cluster covers (at least 1).</summary>
    public int Length { get; }

    /// <summary>Gets the index in the <see cref="FontFallbackChain"/> of the face the cluster was shaped with; always 0 for a run shaped with one face.</summary>
    public int FaceIndex { get; }

    /// <summary>Gets the horizontal distance from the cluster's pen position to the next one, in font units, including pair kerning with the cluster that follows in logical order.</summary>
    public int Advance { get; }

    /// <summary>Gets the vertical distance from the cluster's pen position to the next one, in font units, y up: 0 for a horizontal run, negative (down the column) for a vertical one, where <see cref="Advance"/> is 0. See <see cref="ShapedCluster.YAdvance"/>.</summary>
    public int YAdvance { get; }

    /// <summary>Gets whether any glyph of the cluster is the face's missing-glyph box because the face lacks the character.</summary>
    public bool HasMissingGlyph { get; }

    /// <summary>Gets the index in <see cref="ShapedRun.Glyphs"/> of the cluster's first glyph.</summary>
    public int GlyphStart { get; }

    /// <summary>Gets how many glyphs the cluster has; 0 only when the shaper dropped every character of the run (the run is then this one cluster).</summary>
    public int GlyphCount { get; }

    internal ShapedClusterRange WithSpan(int start, int length, int firstGlyph) =>
        new(start, length, FaceIndex, Advance, YAdvance, HasMissingGlyph, firstGlyph, GlyphCount);
}

/// <summary>
/// The result of shaping a run, kept in two flat arrays so a caller that shapes many runs allocates nothing per run: the glyphs of all
/// clusters in logical order and one <see cref="ShapedClusterRange"/> per cluster. Create one, pass it to
/// <see cref="TextShaping.ShapeRun(ReadOnlySpan{char}, FontFace, ShapedRun, bool, ShapingOptions?)"/> again and again, and read the spans
/// before the next call. The arrays grow as needed and are kept.
/// </summary>
/// <remarks>
/// The values are exactly those the <see cref="ShapedCluster"/> list of the same call has: cluster <c>i</c> has the same start, length,
/// face, advance and glyphs. A <see cref="ShapedRun"/> is not thread-safe; use one per thread.
/// </remarks>
public sealed class ShapedRun
{
    private ShapedGlyph[] _glyphs = [];
    private ShapedGlyphOrigin[] _origins = [];
    private ShapedClusterRange[] _clusters = [];
    private int _glyphCount;
    private int _clusterCount;

    /// <summary>Gets the glyphs of all clusters, cluster after cluster in logical order, each cluster's glyphs in drawing order.</summary>
    public ReadOnlySpan<ShapedGlyph> Glyphs => new(_glyphs, 0, _glyphCount);

    /// <summary>
    /// Gets, for each glyph of <see cref="Glyphs"/> (same index), the first character it stands for and where the shaper had put it before the
    /// clusters were put in logical order. It has <see cref="GlyphCount"/> entries.
    /// </summary>
    public ReadOnlySpan<ShapedGlyphOrigin> Origins => new(_origins, 0, _glyphCount);

    /// <summary>Gets the clusters in logical order; they start at the run's first character and follow each other to its end without gaps.</summary>
    public ReadOnlySpan<ShapedClusterRange> Clusters => new(_clusters, 0, _clusterCount);

    /// <summary>Gets the number of glyphs.</summary>
    public int GlyphCount => _glyphCount;

    /// <summary>Gets the number of clusters.</summary>
    public int ClusterCount => _clusterCount;

    /// <summary>Gets the glyphs of one cluster of this run.</summary>
    /// <param name="cluster">A cluster from <see cref="Clusters"/>.</param>
    /// <returns>The cluster's glyphs; empty for a cluster that is not from this run's current contents.</returns>
    public ReadOnlySpan<ShapedGlyph> GlyphsOf(in ShapedClusterRange cluster) =>
        cluster.GlyphStart >= 0 && cluster.GlyphCount >= 0 && cluster.GlyphStart <= _glyphCount && cluster.GlyphCount <= _glyphCount - cluster.GlyphStart
            ? new ReadOnlySpan<ShapedGlyph>(_glyphs, cluster.GlyphStart, cluster.GlyphCount)
            : default;

    /// <summary>Empties the run, keeping its arrays.</summary>
    public void Clear()
    {
        _glyphCount = 0;
        _clusterCount = 0;
    }

    // Arrays above this size are dropped by Trim so one huge run does not pin memory for the life of a reused object.
    internal const int RetainedGlyphs = 1 << 16;

    internal ShapedGlyph[] GlyphArray => _glyphs;

    internal ShapedGlyphOrigin[] OriginArray => _origins;

    internal ShapedClusterRange[] ClusterArray => _clusters;

    internal void SetCounts(int glyphs, int clusters)
    {
        _glyphCount = glyphs;
        _clusterCount = clusters;
    }

    internal void EnsureGlyphs(int total)
    {
        if (total > _glyphs.Length)
        {
            int size = Math.Max(total, Math.Min(Math.Max(_glyphs.Length * 2, 16), int.MaxValue / 2));
            Array.Resize(ref _glyphs, size);
            Array.Resize(ref _origins, size);
        }
    }

    internal void EnsureClusters(int total)
    {
        if (total > _clusters.Length)
        {
            Array.Resize(ref _clusters, Math.Max(total, Math.Min(Math.Max(_clusters.Length * 2, 16), int.MaxValue / 2)));
        }
    }

    internal void Trim()
    {
        if (_glyphs.Length > RetainedGlyphs)
        {
            _glyphs = [];
            _origins = [];
        }

        if (_clusters.Length > RetainedGlyphs)
        {
            _clusters = [];
        }
    }
}

/// <summary>
/// Where one glyph of a <see cref="ShapedRun"/> came from: its first character and its position in the order the shaper produced. Indic and
/// similar shapers move glyphs, and the run then lists clusters in logical order; <see cref="ShaperIndex"/> keeps the shaper's own order.
/// </summary>
/// <param name="CodePoint">The first code point the glyph stands for (a lone surrogate counts as U+FFFD). A letter that the shaper composed with its marks reports the composed code point. A glyph the shaper made from nothing, such as a dotted circle, takes the code point of the character it was inserted for.</param>
/// <param name="Cluster">The offset in the shaped text, in UTF-16 code units, of the grapheme cluster the glyph belongs to in the shaper's output (the caller's text offset for the code point entry points).</param>
/// <param name="ShaperIndex">The glyph's index among the glyphs of the whole run in the order the shaper gave them, which differs from its index in <see cref="ShapedRun.Glyphs"/> only for glyphs of a run that was reordered.</param>
public readonly record struct ShapedGlyphOrigin(int CodePoint, int Cluster, int ShaperIndex);
