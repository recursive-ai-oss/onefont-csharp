namespace OneFont.Shaping;

/// <summary>
/// What one shaping call may spend in total. A call splits its text into runs (by script, face and syllable chunk) and each run has a
/// budget of its own; these sums stop a text of very many runs from multiplying it. GSUB and GPOS are counted apart.
/// </summary>
internal sealed class ShapeBudget
{
    /// <summary>The most work one table does for one call.</summary>
    public const long MaxWork = 1L << 26;

    /// <summary>The most glyphs the lookups of one table walk over for one call (a lookup passing over a run costs its length).</summary>
    public const long MaxVisits = 1L << 28;

    /// <summary>The most glyphs one call may add to a long text; short texts are held by the eight-per-character limit instead.</summary>
    private const int MaxAddedFloor = 1 << 20;

    public long GsubWork;
    public long GposWork;
    public long GsubVisits;
    public long GposVisits;
    public long Added;
    public long MaxAdded = MaxAddedFloor;

    /// <summary>Starts a call over <paramref name="textLength"/> characters.</summary>
    public void Begin(int textLength)
    {
        GsubWork = GposWork = GsubVisits = GposVisits = Added = 0;
        MaxAdded = Math.Min((7L * Math.Max(textLength, 1)) + 256, Math.Max(MaxAddedFloor, textLength));
    }
}
