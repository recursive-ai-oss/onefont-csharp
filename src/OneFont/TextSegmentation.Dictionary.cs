using System.Buffers;
using OneFont.Unicode;

namespace OneFont;

public static partial class TextSegmentation
{
    /// <summary>
    /// Finds the line break opportunities of a text like <see cref="GetLineBreakOpportunities(ReadOnlySpan{char})"/>, with the extras
    /// <paramref name="options"/> asks for.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="options">The options; <see langword="null"/>, or every extra off (or <see cref="LineBreakOptions.Phrases"/> without a Japanese <see cref="LineBreakOptions.Language"/>), gives exactly the result without options.</param>
    /// <returns><c>text.Length + 1</c> entries, laid out as <see cref="GetLineBreakOpportunities(ReadOnlySpan{char})"/> returns them.</returns>
    public static LineBreakOpportunity[] GetLineBreakOpportunities(ReadOnlySpan<char> text, LineBreakOptions? options)
    {
        var result = new LineBreakOpportunity[text.Length + 1];
        GetLineBreakOpportunities(text, result, options);
        return result;
    }

    /// <summary>Finds line break opportunities like <see cref="GetLineBreakOpportunities(ReadOnlySpan{char}, LineBreakOptions?)"/> into a buffer the caller owns.</summary>
    /// <param name="text">The text.</param>
    /// <param name="opportunities">Receives <c>text.Length + 1</c> entries; it holds at least that many.</param>
    /// <param name="options">The options; <see langword="null"/> gives the result without options.</param>
    /// <exception cref="ArgumentException"><paramref name="opportunities"/> is shorter than <c>text.Length + 1</c>.</exception>
    public static void GetLineBreakOpportunities(ReadOnlySpan<char> text, Span<LineBreakOpportunity> opportunities, LineBreakOptions? options)
    {
        if (options is null || !(options.Dictionary || PhrasesOn(options)))
        {
            GetLineBreakOpportunities(text, opportunities);
            return;
        }

        if (opportunities.Length < text.Length + 1)
        {
            throw new ArgumentException("The opportunities buffer is shorter than the text plus one.", nameof(opportunities));
        }

        byte[] raw = ArrayPool<byte>.Shared.Rent(text.Length + 1);
        try
        {
            Span<byte> bytes = raw.AsSpan(0, text.Length + 1);
            LineBreaker.Fill(text, bytes);
            ApplyExtras(text, bytes, options);
            for (int i = 0; i < bytes.Length; i++)
            {
                opportunities[i] = (LineBreakOpportunity)bytes[i];
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(raw);
        }
    }

    /// <summary>Fills line break opportunities like <see cref="FillLineBreakOpportunities(ReadOnlySpan{char}, Span{byte})"/>, with the extras <paramref name="options"/> asks for.</summary>
    /// <param name="text">The text.</param>
    /// <param name="opportunities">Receives <c>text.Length + 1</c> entries, one per UTF-16 offset: 0 none, 1 allowed, 2 mandatory; it holds at least that many. Further entries are not touched.</param>
    /// <param name="options">The options; <see langword="null"/> gives the result without options.</param>
    /// <exception cref="ArgumentException"><paramref name="opportunities"/> is shorter than <c>text.Length + 1</c>.</exception>
    public static void FillLineBreakOpportunities(ReadOnlySpan<char> text, Span<byte> opportunities, LineBreakOptions? options)
    {
        FillLineBreakOpportunities(text, opportunities);
        if (options is not null)
        {
            ApplyExtras(text, opportunities, options);
        }
    }

    private static bool PhrasesOn(LineBreakOptions options) => options.Phrases && IsJapanese(options.Language);

    private static void ApplyExtras(ReadOnlySpan<char> text, Span<byte> opportunities, LineBreakOptions options)
    {
        if (options.Dictionary)
        {
            DictionarySegmenter.AddLineBreaks(text, opportunities);
        }

        if (PhrasesOn(options))
        {
            PhraseBreaker.RestrictLineBreaks(text, opportunities);
        }
    }

    /// <summary>
    /// Finds the word boundaries of a text like <see cref="GetWordBoundaries(ReadOnlySpan{char})"/> (UAX #29 section 4), and inside runs of
    /// Thai, Lao, Khmer and Burmese (Myanmar) letters, which UAX #29 leaves to a dictionary, at the words a word list finds there
    /// (docs/segmentation.md). The script of each run decides, whatever the language.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="language">A BCP 47 language tag, or <see langword="null"/>. Reserved for tailoring: it does not change the result today.</param>
    /// <returns>The UTF-16 index where each segment starts, ascending, followed by <c>text.Length</c>. Empty text gives <c>[0]</c>.</returns>
    public static int[] GetWordBoundaries(ReadOnlySpan<char> text, string? language)
    {
        byte[] starts = ArrayPool<byte>.Shared.Rent(text.Length + 1);
        try
        {
            Span<byte> marks = starts.AsSpan(0, text.Length + 1);
            FillWordStarts(text, language, marks);
            int count = 0;
            foreach (byte b in marks)
            {
                count += b;
            }

            var result = new int[count];
            int at = 0;
            for (int i = 0; i < marks.Length; i++)
            {
                if (marks[i] != 0)
                {
                    result[at++] = i;
                }
            }

            return result;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(starts);
        }
    }

    /// <summary>Marks where word segments start like <see cref="FillWordStarts(ReadOnlySpan{char}, Span{byte})"/>, with dictionary words inside Thai, Lao, Khmer and Burmese runs (docs/segmentation.md).</summary>
    /// <param name="text">The text.</param>
    /// <param name="language">A BCP 47 language tag, or <see langword="null"/>. Reserved for tailoring: it does not change the result today.</param>
    /// <param name="starts">Receives <c>text.Length + 1</c> entries: 1 at an offset where a segment starts (and always at <c>text.Length</c>), 0 inside a segment; it holds at least that many. Further entries are not touched.</param>
    /// <exception cref="ArgumentException"><paramref name="starts"/> is shorter than <c>text.Length + 1</c>.</exception>
    public static void FillWordStarts(ReadOnlySpan<char> text, string? language, Span<byte> starts)
    {
        _ = language;
        if (starts.Length < text.Length + 1)
        {
            throw new ArgumentException("The starts buffer is shorter than the text plus one.", nameof(starts));
        }

        starts[..(text.Length + 1)].Clear();
        int i = 0;
        while (i < text.Length)
        {
            int script = DictionarySegmenter.ScriptOf(text[i]);
            if (script != DictionarySegmenter.None)
            {
                i = DictionarySegmenter.MarkWords(text, i, script, starts);
                continue;
            }

            starts[i] = 1;
            i = WordBreaker.Next(text, i);
        }

        starts[text.Length] = 1;
    }

    /// <summary>
    /// Finds the end of the word segment that starts at an index like <see cref="GetNextWordBoundary(ReadOnlySpan{char}, int)"/>, with
    /// dictionary words inside Thai, Lao, Khmer and Burmese runs. In such a run the cost is proportional to the rest of the run, not the
    /// segment, because the best cut of a run depends on all of it; to walk a long run, use <see cref="FillWordStarts(ReadOnlySpan{char}, string?, Span{byte})"/>.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="language">A BCP 47 language tag, or <see langword="null"/>. Reserved for tailoring: it does not change the result today.</param>
    /// <param name="index">A boundary: 0 or a value this method or <see cref="GetWordBoundaries(ReadOnlySpan{char}, string?)"/> returned earlier. From any other index the text is read as if a segment started there.</param>
    /// <returns>The UTF-16 index just past the segment; <c>text.Length</c> for the last segment and when <paramref name="index"/> equals <c>text.Length</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or greater than <c>text.Length</c>.</exception>
    public static int GetNextWordBoundary(ReadOnlySpan<char> text, string? language, int index)
    {
        _ = language;
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, text.Length);
        if (index < text.Length)
        {
            int script = DictionarySegmenter.ScriptOf(text[index]);
            if (script != DictionarySegmenter.None)
            {
                return DictionarySegmenter.NextWord(text, index, script);
            }
        }

        return WordBreaker.Next(text, index);
    }
}
