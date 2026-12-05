using OneFont.Unicode;

namespace OneFont;

public static partial class TextSegmentation
{
    /// <summary>
    /// Finds the phrase boundaries of a text: the units CSS Text Level 4 <c>word-break: auto-phrase</c> keeps on one line, which for Japanese
    /// are a content word together with the particles and auxiliaries attached to it (bunsetsu-like units).
    /// <para>
    /// For a Japanese language tag (<c>ja</c>, <c>ja-JP</c>, <c>ja_JP</c>, any case) the boundaries inside Japanese runs (kana, ideographs, the
    /// prolonged sound mark and East Asian punctuation) come from a trained model; everywhere else they are UAX #29 word boundaries.
    /// For any other language, or none, the result is that of <see cref="GetWordBoundaries(ReadOnlySpan{char}, string?)"/> (UAX #29, with dictionary
    /// words in Thai, Lao, Khmer and Burmese runs).
    /// The method is deterministic and its time is linear in the text. How the model is built and how well it agrees with a browser's phrase
    /// segmentation is in <c>docs/segmentation.md</c>.
    /// </para>
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="language">A BCP 47 language tag, or <see langword="null"/>.</param>
    /// <returns>The UTF-16 index where each phrase starts, ascending, followed by <c>text.Length</c>. Empty text gives <c>[0]</c>. Positions inside a surrogate pair are never boundaries.</returns>
    public static int[] GetPhraseBoundaries(ReadOnlySpan<char> text, string? language)
    {
        byte[] flags = new byte[text.Length + 1];
        FillPhraseStarts(text, language, flags);
        int count = 0;
        for (int i = 0; i < text.Length; i++)
        {
            count += flags[i];
        }

        int[] result = new int[count + 1];
        int k = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (flags[i] != 0)
            {
                result[k++] = i;
            }
        }

        result[k] = text.Length;
        return result;
    }

    /// <summary>Marks where phrases start (see <see cref="GetPhraseBoundaries(ReadOnlySpan{char}, string?)"/>), as plain bytes, one per UTF-16 offset, without allocating.</summary>
    /// <param name="text">The text.</param>
    /// <param name="language">A BCP 47 language tag, or <see langword="null"/>.</param>
    /// <param name="starts">Receives <c>text.Length + 1</c> entries: 1 at an offset where a phrase starts (and always at <c>text.Length</c>), 0 inside a phrase; it holds at least that many. Further entries are not touched.</param>
    /// <exception cref="ArgumentException"><paramref name="starts"/> is shorter than <c>text.Length + 1</c>.</exception>
    public static void FillPhraseStarts(ReadOnlySpan<char> text, string? language, Span<byte> starts)
    {
        if (starts.Length < text.Length + 1)
        {
            throw new ArgumentException("The starts buffer is shorter than the text plus one.", nameof(starts));
        }

        if (IsJapanese(language))
        {
            PhraseBreaker.Fill(text, starts);
        }
        else
        {
            FillWordStarts(text, language, starts);
        }
    }

    /// <summary>True when the primary language subtag of <paramref name="language"/> is <c>ja</c> (ordinal, ASCII case-insensitive).</summary>
    internal static bool IsJapanese(string? language)
    {
        if (language is null || language.Length < 2 || (language[0] | 0x20) != 'j' || (language[1] | 0x20) != 'a')
        {
            return false;
        }

        return language.Length == 2 || language[2] is '-' or '_';
    }
}
