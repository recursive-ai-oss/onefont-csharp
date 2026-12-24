namespace OneFont.Fonts;

/// <summary>
/// A running total of the work done on glyph programs (charstring operators, outline and <c>gvar</c> points, variation regions) by one face
/// or instance. Fonts are untrusted: many glyphs may point at the same expensive data, and a limit per glyph does not add them up.
/// Work that starts while there is room runs to its end (each glyph has its own limit), so the total is passed by at most one glyph.
/// </summary>
internal sealed class GlyphBudget
{
    public const long Default = 1L << 26;

    private long _used;

    public long Used => Volatile.Read(ref _used);

    public bool HasRoom => Volatile.Read(ref _used) < Default;

    public void Charge(long work) => Interlocked.Add(ref _used, work);

    /// <summary>Starts again, for a total that is kept per call.</summary>
    public void Reset() => Volatile.Write(ref _used, 0);
}
