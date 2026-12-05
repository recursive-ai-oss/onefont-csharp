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
}
