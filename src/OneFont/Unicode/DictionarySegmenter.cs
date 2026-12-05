using System.Buffers;
using System.IO.Compression;

namespace OneFont.Unicode;

/// <summary>
/// Dictionary word breaking for Thai, Lao, Khmer and Burmese, the scripts written without spaces between words (Line_Break class SA).
/// UAX #14 rule LB1 leaves such text to the implementation and UAX #29 section 4 allows tailoring word boundaries with a dictionary.
/// <para>
/// A run of letters of one script is cut by a dynamic program over the run: the cut that leaves the fewest characters outside
/// dictionary words wins, then the one with the fewest words (so the longer words), then, among equals, the one whose first word is
/// longest. Text that no word covers stays together as one piece. Cuts are only made where a character may start a word: never before
/// a combining or dependent character, nor after a prefixed vowel or a stacking sign. Each position tries every dictionary word that
/// starts there, at most 255 characters long, so the time is linear in the run.
/// </para>
/// </summary>
internal static class DictionarySegmenter
{
    internal const int None = 0;
    internal const int Thai = 1;
    internal const int Lao = 2;
    internal const int Khmer = 3;
    internal const int Burmese = 4;

    /// <summary>Gets the script of an SA-class character of Thai, Lao, Khmer or Burmese, or <see cref="None"/> (UAX #14 Line_Break SA, Unicode 17.0.0).</summary>
    internal static int ScriptOf(char c)
    {
        if (c < '\u0E01')
        {
            return None;
        }

        if (c <= '\u0E4E')
        {
            return c <= '\u0E3A' || c >= '\u0E40' ? Thai : None;
        }

        if (c <= '\u0EDF')
        {
            return c is (>= '\u0E81' and <= '\u0E82') or '\u0E84' or (>= '\u0E86' and <= '\u0E8A') or (>= '\u0E8C' and <= '\u0EA3') or '\u0EA5'
                or (>= '\u0EA7' and <= '\u0EBD') or (>= '\u0EC0' and <= '\u0EC4') or '\u0EC6' or (>= '\u0EC8' and <= '\u0ECE') or (>= '\u0EDC' and <= '\u0EDF')
                ? Lao : None;
        }

        if (c is >= '\u1000' and <= '\u109F')
        {
            return c <= '\u103F' || c is >= '\u1050' and <= '\u108F' || c >= '\u109A' ? Burmese : None;
        }

        if (c is >= '\u1780' and <= '\u17DD')
        {
            return c <= '\u17D3' || c is '\u17D7' or '\u17DC' or '\u17DD' ? Khmer : None;
        }

        return c is (>= '\uA9E0' and <= '\uA9EF') or (>= '\uAA60' and <= '\uAA7F') ? Burmese : None;
    }

    /// <summary>
    /// Finds the end of the run of one script's SA characters that starts at <paramref name="start"/>.
    /// </summary>
    internal static int RunEnd(ReadOnlySpan<char> text, int start, int script)
    {
        int i = start + 1;
        while (i < text.Length && ScriptOf(text[i]) == script)
        {
            i++;
        }

        return i;
    }

    // ---- word lists

    private sealed class WordList
    {
        internal readonly byte[] Chars;
        internal readonly int[] Starts;
        internal readonly int Base;

        internal WordList(byte[] chars, int[] starts, int @base)
        {
            Chars = chars;
            Starts = starts;
            Base = @base;
        }

        internal int Count => Starts.Length - 1;
    }

    private static WordList? thai, lao, khmer, burmese;

    private static WordList ListFor(int script) => script switch
    {
        Thai => LazyInitializer.EnsureInitialized(ref thai, static () => Load("thai", 0x0E00))!,
        Lao => LazyInitializer.EnsureInitialized(ref lao, static () => Load("lao", 0x0E80))!,
        Khmer => LazyInitializer.EnsureInitialized(ref khmer, static () => Load("khmer", 0x1780))!,
        _ => LazyInitializer.EnsureInitialized(ref burmese, static () => Load("burmese", 0x1000))!,
    };

    /// <summary>Reads one embedded table: a deflate stream of a word count and front-coded sorted words (tools/gen_dictionary_tables.py).</summary>
    private static WordList Load(string name, int @base)
    {
        using Stream? raw = typeof(DictionarySegmenter).Assembly.GetManifestResourceStream("OneFont.Dictionaries." + name + ".bin");
        if (raw is null)
        {
            throw new InvalidOperationException("The embedded word list " + name + " is missing.");
        }

        using var inflate = new DeflateStream(raw, CompressionMode.Decompress);
        using var buffer = new MemoryStream();
        inflate.CopyTo(buffer);
        byte[] data = buffer.ToArray();

        int count = BitConverter.ToInt32(data, 0);
        int total = 0;
        int p = 4;
        for (int w = 0; w < count; w++)
        {
            total += data[p] + data[p + 1];
            p += 2 + data[p + 1];
        }

        var chars = new byte[total];
        var starts = new int[count + 1];
        int at = 0;
        int prevStart = 0;
        p = 4;
        for (int w = 0; w < count; w++)
        {
            int shared = data[p];
            int tail = data[p + 1];
            starts[w] = at;
            Buffer.BlockCopy(chars, prevStart, chars, at, shared);
            Buffer.BlockCopy(data, p + 2, chars, at + shared, tail);
            prevStart = at;
            at += shared + tail;
            p += 2 + tail;
        }

        starts[count] = at;
        return new WordList(chars, starts, @base);
    }


    /// <summary>
    /// Finds the ends of the dictionary words that start at <paramref name="at"/> in <paramref name="run"/>, shortest first. The words are
    /// sorted, so the words that share the characters read so far form one range that narrows with each further character.
    /// </summary>
    private static int Matches(WordList list, ReadOnlySpan<char> run, int at, Span<int> ends)
    {
        int found = 0;
        int lo = 0;
        int hi = list.Count;
        byte[] chars = list.Chars;
        int[] starts = list.Starts;
        for (int k = 0; lo < hi; k++)
        {
            // The words of the range share k characters; if the first has exactly k it is the word read so far (it sorts first).
            if (k > 0 && starts[lo + 1] - starts[lo] == k)
            {
                ends[found++] = at + k;
                lo++;
                if (lo >= hi)
                {
                    break;
                }
            }

            if (at + k >= run.Length)
            {
                break;
            }

            int label = run[at + k] - list.Base;
            if ((uint)label > 255)
            {
                break;
            }

            // Narrow to the words whose character k is the label (every word left in the range is longer than k).
            int a = lo;
            int b = hi;
            while (a < b)
            {
                int m = (a + b) >>> 1;
                if (chars[starts[m] + k] < label)
                {
                    a = m + 1;
                }
                else
                {
                    b = m;
                }
            }

            int c = a;
            int d = hi;
            while (c < d)
            {
                int m = (c + d) >>> 1;
                if (chars[starts[m] + k] <= label)
                {
                    c = m + 1;
                }
                else
                {
                    d = m;
                }
            }

            lo = a;
            hi = c;
        }

        return found;
    }

    /// <summary>Gets whether a word may start (and the one before it end) between <c>run[i - 1]</c> and <c>run[i]</c>.</summary>
    private static bool AllowBreakBefore(ReadOnlySpan<char> run, int i, int script)
    {
        char cur = run[i];
        char prev = run[i - 1];

        // Combining and dependent characters belong to what comes before them (UAX #29 rules GB9 and GB9a).
        var g = (GraphemeClass)(UnicodeProps.GraphemeValue(cur) & 15);
        if (g is GraphemeClass.Extend or GraphemeClass.SpacingMark)
        {
            return false;
        }

        switch (script)
        {
            case Thai:
                // Following vowels and the repetition mark are letters (Lo, Lm) that never start a word; a prefixed vowel never ends one.
                return cur is not ('\u0E30' or '\u0E32' or '\u0E45' or '\u0E46') && prev is not (>= '\u0E40' and <= '\u0E44');
            case Lao:
                return cur is not ('\u0EB0' or '\u0EB2' or '\u0EB3' or '\u0EBD' or '\u0EC6') && prev is not (>= '\u0EC0' and <= '\u0EC4');
            case Khmer:
                // A coeng stacks the next consonant under the one before it; U+17D7 repeats the word before it.
                return prev != '\u17D2' && cur != '\u17D7';
            default:
                // A virama stacks the next consonant; a consonant before an asat is the final of its syllable (the asat of a
                // kinzi, U+1004 U+103A U+1039, is followed by a virama and the consonant does start a word).
                if (prev == '\u1039')
                {
                    return false;
                }

                return !(i + 1 < run.Length && run[i + 1] == '\u103A' && !(i + 2 < run.Length && run[i + 2] == '\u1039'));
        }
    }

    /// <summary>
    /// Cuts a run of one script into words and marks where each word after the first starts: <c>marks[k]</c> becomes 1 for a cut before
    /// <c>run[k]</c> unless it is already non-zero. The run holds only characters of <paramref name="script"/>.
    /// </summary>
    internal static void Segment(ReadOnlySpan<char> run, int script, Span<byte> marks)
    {
        int n = run.Length;
        if (n < 2)
        {
            return;
        }

        WordList list = ListFor(script);
        long[] cost = ArrayPool<long>.Shared.Rent(n + 1);
        int[] next = ArrayPool<int>.Shared.Rent(n + 1);
        try
        {
            Span<int> ends = stackalloc int[256];
            const long NotAStart = long.MaxValue;

            // cost[i] is the best cost of cutting run[i..]: uncovered characters in the high half, words in the low half.
            // next[i] is where the first piece ends, stored as its complement when the piece is uncovered text.
            cost[n] = 0;
            for (int i = n - 1; i >= 0; i--)
            {
                if (i > 0 && !AllowBreakBefore(run, i, script))
                {
                    cost[i] = NotAStart;
                    continue;
                }

                int j = i + 1;
                while (j < n && !AllowBreakBefore(run, j, script))
                {
                    j++;
                }

                long best = cost[j] + ((long)(j - i) << 32);
                int choice = ~j;
                int found = Matches(list, run, i, ends);
                for (int m = 0; m < found; m++)
                {
                    int e = ends[m];
                    if (e < n && cost[e] == NotAStart)
                    {
                        continue;
                    }

                    // The longest word wins a tie.
                    long c = cost[e];
                    if (c <= best)
                    {
                        best = c;
                        choice = e;
                    }
                }

                cost[i] = best;
                next[i] = choice;
            }

            // Uncovered text between two words is one piece: no cut inside it.
            bool previousUncovered = false;
            for (int i = 0; i < n;)
            {
                int v = next[i];
                bool uncovered = v < 0;
                if (i > 0 && !(uncovered && previousUncovered) && marks[i] == 0)
                {
                    marks[i] = 1;
                }

                previousUncovered = uncovered;
                i = uncovered ? ~v : v;
            }
        }
        finally
        {
            ArrayPool<long>.Shared.Return(cost);
            ArrayPool<int>.Shared.Return(next);
        }
    }

    /// <summary>Adds an allowed line break at every word boundary inside the SA runs of a text, where the rules left none (UAX #14 LB1).</summary>
    internal static void AddLineBreaks(ReadOnlySpan<char> text, Span<byte> opportunities)
    {
        for (int i = 0; i < text.Length;)
        {
            int script = ScriptOf(text[i]);
            if (script == None)
            {
                i++;
                continue;
            }

            int end = RunEnd(text, i, script);
            Segment(text[i..end], script, opportunities[i..end]);
            i = end;
        }
    }

    /// <summary>
    /// Gets the end of the SA run at <paramref name="start"/> including the combining and format characters of other scripts that
    /// follow it (UAX #29 rule WB4 keeps them with the character before).
    /// </summary>
    private static int WordRunEnd(ReadOnlySpan<char> text, int start, int script, out int letterEnd)
    {
        letterEnd = RunEnd(text, start, script);
        int e = letterEnd;
        while (e < text.Length && ScriptOf(text[e]) == None && !char.IsSurrogate(text[e])
            && (WordBreakClass)(UnicodeProps.WordValue(text[e]) & UnicodeProps.WordClassMask) is WordBreakClass.Extend or WordBreakClass.Format or WordBreakClass.ZWJ)
        {
            e++;
        }

        return e;
    }

    /// <summary>Marks the word starts of the SA run at <paramref name="start"/> and returns the index after it.</summary>
    internal static int MarkWords(ReadOnlySpan<char> text, int start, int script, Span<byte> starts)
    {
        int end = WordRunEnd(text, start, script, out int letterEnd);
        starts[start] = 1;
        Segment(text[start..letterEnd], script, starts[start..letterEnd]);
        return end;
    }

    /// <summary>Finds where the word segment at <paramref name="start"/> ends, for the SA run that begins there.</summary>
    internal static int NextWord(ReadOnlySpan<char> text, int start, int script)
    {
        int end = WordRunEnd(text, start, script, out int letterEnd);
        int length = letterEnd - start;
        if (length < 2)
        {
            return end;
        }

        byte[] marks = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            Span<byte> m = marks.AsSpan(0, length);
            m.Clear();
            Segment(text.Slice(start, length), script, m);
            int first = m[1..].IndexOf((byte)1);
            return first < 0 ? end : start + 1 + first;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(marks);
        }
    }
}
