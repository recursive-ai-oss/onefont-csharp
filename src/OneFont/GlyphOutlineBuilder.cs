namespace OneFont;

/// <summary>
/// Builds a <see cref="GlyphOutline"/> from path segments, in font design units with y pointing up. It is an <see cref="IOutlineSink"/>,
/// so an existing outline or any other source of paths can be replayed into it.
/// </summary>
/// <remarks>
/// A segment that follows <see cref="Close"/> without a new <see cref="MoveTo"/> starts at the first point of the figure that was
/// closed, as in PDF paths. A segment with no figure open at all starts a figure at the origin. Coordinates must be finite.
/// </remarks>
public sealed class GlyphOutlineBuilder : IOutlineSink
{
    private readonly List<byte> _verbs = [];
    private readonly List<float> _coords = [];
    private float _startX, _startY;
    private bool _open;
    private bool _afterClose;

    /// <summary>Gets the number of segments added so far, including moves and closes.</summary>
    public int SegmentCount => _verbs.Count;

    /// <inheritdoc/>
    public void MoveTo(float x, float y)
    {
        Check(x, y);
        _verbs.Add(GlyphOutline.Move);
        _coords.Add(x);
        _coords.Add(y);
        _startX = x;
        _startY = y;
        _open = true;
        _afterClose = false;
    }

    /// <inheritdoc/>
    public void LineTo(float x, float y)
    {
        Check(x, y);
        Begin();
        _verbs.Add(GlyphOutline.Line);
        _coords.Add(x);
        _coords.Add(y);
    }

    /// <inheritdoc/>
    public void QuadTo(float cx, float cy, float x, float y)
    {
        Check(cx, cy);
        Check(x, y);
        Begin();
        _verbs.Add(GlyphOutline.Quad);
        _coords.Add(cx);
        _coords.Add(cy);
        _coords.Add(x);
        _coords.Add(y);
    }

    /// <inheritdoc/>
    public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y)
    {
        Check(c1x, c1y);
        Check(c2x, c2y);
        Check(x, y);
        Begin();
        _verbs.Add(GlyphOutline.Cubic);
        _coords.Add(c1x);
        _coords.Add(c1y);
        _coords.Add(c2x);
        _coords.Add(c2y);
        _coords.Add(x);
        _coords.Add(y);
    }

    /// <inheritdoc/>
    public void Close()
    {
        if (!_open)
        {
            return;
        }

        _verbs.Add(GlyphOutline.Close);
        _open = false;
        _afterClose = true;
    }

    /// <summary>Removes everything added so far, so the builder can be reused.</summary>
    public void Clear()
    {
        _verbs.Clear();
        _coords.Clear();
        _open = false;
        _afterClose = false;
    }

    /// <summary>Creates an outline from the segments added so far. The builder keeps its contents and can go on.</summary>
    /// <returns>The outline; empty when nothing was drawn.</returns>
    public GlyphOutline ToOutline() => _verbs.Count == 0 ? GlyphOutline.Empty : new GlyphOutline([.. _verbs], [.. _coords]);

    private void Begin()
    {
        if (_open)
        {
            return;
        }

        // A segment with no current figure: continue from the start of the closed one, or from the origin.
        MoveTo(_afterClose ? _startX : 0, _afterClose ? _startY : 0);
    }

    private static void Check(float x, float y)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y))
        {
            throw new ArgumentOutOfRangeException(nameof(x), "Outline coordinates must be finite.");
        }
    }
}
