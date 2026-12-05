namespace OneFont;

/// <summary>Options for <see cref="TextSegmentation"/>'s line breaking beyond the default rules of UAX #14.</summary>
public sealed class LineBreakOptions
{
    /// <summary>
    /// Gets or sets whether to find word boundaries with a dictionary inside runs of Thai, Lao, Khmer and Burmese (Myanmar) letters,
    /// the scripts written without spaces between words, and allow a line break at each (UAX #14 rule LB1 leaves such text,
    /// class SA, to the implementation). The default is <see langword="false"/>: the rules alone, which allow no break inside such a run.
    /// The method and its word lists are described in docs/segmentation.md.
    /// </summary>
    public bool Dictionary { get; set; }

    /// <summary>
    /// Gets or sets whether, in Japanese text, a line may end only between phrases (CSS Text Level 4 <c>word-break: auto-phrase</c>). It acts only when
    /// <see cref="Language"/> is Japanese: inside Japanese runs (kana, ideographs and East Asian punctuation) the opportunities that are not phrase
    /// starts, as <see cref="TextSegmentation.GetPhraseBoundaries(ReadOnlySpan{char}, string?)"/> finds them, are removed; every other opportunity, and
    /// every mandatory break, stays. It combines with <see cref="Dictionary"/>. The default is <see langword="false"/>.
    /// </summary>
    public bool Phrases { get; set; }

    /// <summary>Gets or sets the BCP 47 language tag of the text, which <see cref="Phrases"/> reads (<c>ja</c>, <c>ja-JP</c>...). The default is <see langword="null"/>.</summary>
    public string? Language { get; set; }
}
