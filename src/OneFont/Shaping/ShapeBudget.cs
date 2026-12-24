namespace OneFont.Shaping;

/// <summary>
/// What one shaping call may spend in total. A call splits its text into runs (by script, face and syllable chunk) and each run has
/// budgets of its own; these sums stop a text of very many runs from multiplying them. GSUB and GPOS are counted apart. They grow
/// with the text, so that long text in a font that works hard for each character shapes as its pieces would.
/// </summary>
internal sealed class ShapeBudget
{
    /// <summary>The least a long run or a call may spend of each kind of work; past it the sums grow with the text.</summary>
    public const long MinWork = 1L << 26;

    // Per character. The heaviest ordinary text measured needs, for one run, about 30 subtable attempts and 32 of other work.
    private const long RunPerCharacter = 128;

    // For a whole call, whose text may be many runs.
    private const long WorkPerCharacter = 256;
    private const long ExtraPerCharacter = 128;
    private const long VisitsPerCharacter = 384;

    // Every subtable of an AAT table walks the whole run: Apple's Thai font has 138, about 141 of work per character.
    private const long AatPerCharacter = 288;

    /// <summary>The least a call may walk over, in glyphs (a lookup passing over a run costs its length).</summary>
    public const long MinVisits = 1L << 28;

    // The most glyphs one call may add to a short or middling text; very short ones are held by the eight-per-character limit.
    private const int MaxAddedFloor = 1 << 20;

    /// <summary>The most one run of <paramref name="length"/> characters spends of each kind of work.</summary>
    public static long RunCeiling(int length) => Math.Max(MinWork, RunPerCharacter * length);

    public long GsubWork;
    public long GposWork;
    public long GsubExtra;
    public long GposExtra;
    public long GsubVisits;
    public long GposVisits;
    public long Added;

    /// <summary>Transitions and glyphs moved by <c>morx</c>, and by <c>kerx</c> or Apple's <c>kern</c>, counted apart.</summary>
    public long AatSubstitutionWork;
    public long AatPositioningWork;

    /// <summary>What one run of <paramref name="glyphs"/> glyphs may spend of an AAT table after <paramref name="spent"/> in the call.</summary>
    public long AatRunLimit(int glyphs, long spent) => Math.Max(0, Math.Min(65536 + (1024L * glyphs), MaxAat - spent));

    /// <summary>The variation regions this call summed for rows over many regions.</summary>
    public readonly Fonts.GlyphBudget Rows = new();
    public long MaxWork = MinWork;
    public long MaxExtra = MinWork;
    public long MaxVisits = MinVisits;
    public long MaxAat = MinWork;
    public long MaxAdded = MaxAddedFloor;

    /// <summary>Starts a call over <paramref name="textLength"/> characters.</summary>
    public void Begin(int textLength)
    {
        Rows.Reset();
        GsubWork = GposWork = GsubExtra = GposExtra = GsubVisits = GposVisits = Added = 0;
        AatSubstitutionWork = AatPositioningWork = 0;
        long n = Math.Max(textLength, 1);
        MaxWork = Math.Max(MinWork, WorkPerCharacter * n);
        MaxExtra = Math.Max(MinWork, ExtraPerCharacter * n);
        MaxVisits = Math.Max(MinVisits, VisitsPerCharacter * n);
        MaxAat = Math.Max(MinWork, AatPerCharacter * n);
        MaxAdded = Math.Min((7 * n) + 256, Math.Max(MaxAddedFloor, 2 * n));
    }
}
