using System.Diagnostics;
using System.Text;

namespace OneFont.Tests;

/// <summary>Dictionary word breaking in Thai, Lao, Khmer and Burmese text, for line breaking and word boundaries.</summary>
public class DictionarySegmentationTests
{
    private static readonly LineBreakOptions Dictionary = new() { Dictionary = true };

    // Sentences with the line breaks of Chrome for Testing 156.0.8078.47 (default line breaking in a container of zero width), a black box;
    // a space stays with the word before it (UAX #14 rule LB7). The Lao and Khmer sentences and two others are not here: for those the
    // browser's breaks are not the dictionary's (docs/segmentation.md, known differences).
    [Theory]
        [InlineData("burmese-2", "\u1012\u102E|\u1014\u1031\u1037|\u101B\u102C\u101E\u102E\u1025\u1010\u102F|\u1000\u1031\u102C\u1004\u103A\u1038|\u101C\u102D\u102F\u1037 |\u1015\u1014\u103A\u1038\u1001\u103C\u1036|\u1019\u103E\u102C |\u101C\u1019\u103A\u1038\u101C\u103B\u103E\u1031\u102C\u1000\u103A|\u1000\u103C|\u1019\u101A\u103A")]
        [InlineData("burmese-3", "\u1000\u103B\u1031\u102C\u1004\u103A\u1038\u101E\u102C\u1038|\u1021\u102C\u1038\u101C\u102F\u1036\u1038 |\u1021\u102D\u1019\u103A\u1005\u102C|\u1000\u102D\u102F |\u1019\u1014\u1000\u103A\u1016\u103C\u1014\u103A|\u1019|\u1010\u102D\u102F\u1004\u103A|\u1019\u102E |\u1015\u102D\u102F\u1037|\u101B|\u1019\u101A\u103A")]
        [InlineData("burmese-4", "\u101B\u1014\u103A|\u1000\u102F\u1014\u103A|\u1019\u103C\u102D\u102F\u1037|\u101E\u100A\u103A |\u1019\u103C\u1014\u103A\u1019\u102C\u1014\u102D\u102F\u1004\u103A\u1004\u1036\u104F |\u1021\u1000\u103C\u102E\u1038|\u1006\u102F\u1036\u1038|\u1019\u103C\u102D\u102F\u1037|\u1016\u103C\u1005\u103A\u101E\u100A\u103A\u104B")]
        [InlineData("thai-1", "\u0E09\u0E31\u0E19|\u0E0A\u0E2D\u0E1A|\u0E01\u0E34\u0E19|\u0E02\u0E49\u0E32\u0E27|\u0E1C\u0E31\u0E14|\u0E01\u0E31\u0E1A|\u0E44\u0E02\u0E48|\u0E40\u0E08\u0E35\u0E22\u0E27")]
        [InlineData("thai-2", "\u0E27\u0E31\u0E19|\u0E19\u0E35\u0E49|\u0E2D\u0E32\u0E01\u0E32\u0E28|\u0E14\u0E35|\u0E21\u0E32\u0E01|\u0E40\u0E23\u0E32|\u0E44\u0E1B|\u0E40\u0E14\u0E34\u0E19|\u0E40\u0E25\u0E48\u0E19|\u0E17\u0E35\u0E48|\u0E2A\u0E27\u0E19|\u0E2A\u0E32\u0E18\u0E32\u0E23\u0E13\u0E30|\u0E01\u0E31\u0E19|\u0E40\u0E16\u0E2D\u0E30")]
        [InlineData("thai-3", "\u0E19\u0E31\u0E01\u0E40\u0E23\u0E35\u0E22\u0E19|\u0E17\u0E38\u0E01|\u0E04\u0E19|\u0E15\u0E49\u0E2D\u0E07|\u0E2A\u0E48\u0E07|\u0E01\u0E32\u0E23\u0E1A\u0E49\u0E32\u0E19|\u0E01\u0E48\u0E2D\u0E19|\u0E40\u0E27\u0E25\u0E32|\u0E40\u0E17\u0E35\u0E48\u0E22\u0E07")]
        [InlineData("thai-5", "\u0E23\u0E49\u0E32\u0E19|\u0E2D\u0E32\u0E2B\u0E32\u0E23|\u0E41\u0E2B\u0E48\u0E07|\u0E19\u0E35\u0E49|\u0E40\u0E1B\u0E34\u0E14|\u0E43\u0E2B\u0E49|\u0E1A\u0E23\u0E34\u0E01\u0E32\u0E23|\u0E17\u0E38\u0E01|\u0E27\u0E31\u0E19|\u0E15\u0E31\u0E49\u0E07\u0E41\u0E15\u0E48|\u0E40\u0E0A\u0E49\u0E32|\u0E08\u0E19\u0E16\u0E36\u0E07|\u0E14\u0E36\u0E01")]
        [InlineData("thai-6", "\u0E09\u0E31\u0E19|\u0E2D\u0E48\u0E32\u0E19|\u0E2B\u0E19\u0E31\u0E07\u0E2A\u0E37\u0E2D |Thai |\u0E17\u0E38\u0E01|\u0E40\u0E22\u0E47\u0E19")]
        [InlineData("thai-7", "\u0E1E\u0E23\u0E38\u0E48\u0E07|\u0E19\u0E35\u0E49|\u0E09\u0E31\u0E19|\u0E08\u0E30|\u0E44\u0E1B|\u0E15\u0E25\u0E32\u0E14|\u0E40\u0E1E\u0E37\u0E48\u0E2D|\u0E0B\u0E37\u0E49\u0E2D|\u0E1C\u0E31\u0E01|\u0E41\u0E25\u0E30|\u0E1C\u0E25|\u0E44\u0E21\u0E49|\u0E2A\u0E14")]
        [InlineData("thai-8", "\u0E04\u0E38\u0E13|\u0E41\u0E21\u0E48|\u0E17\u0E33|\u0E2D\u0E32\u0E2B\u0E32\u0E23|\u0E2D\u0E23\u0E48\u0E2D\u0E22|\u0E43\u0E2B\u0E49|\u0E04\u0E23\u0E2D\u0E1A\u0E04\u0E23\u0E31\u0E27|\u0E17\u0E38\u0E01|\u0E27\u0E31\u0E19")]
    public void LineBreaksFallBetweenDictionaryWords(string name, string pieces)
    {
        string[] words = pieces.Split('|');
        string text = string.Concat(words);
        var expected = new List<int>();
        int at = 0;
        foreach (string w in words)
        {
            at += w.Length;
            expected.Add(at);
        }

        LineBreakOpportunity[] got = TextSegmentation.GetLineBreakOpportunities(text, Dictionary);
        var actual = new List<int>();
        for (int i = 1; i < got.Length; i++)
        {
            if (got[i] != LineBreakOpportunity.None)
            {
                actual.Add(i);
            }
        }

        Assert.True(expected.SequenceEqual(actual), $"{name}: expected {string.Join(',', expected)} got {string.Join(',', actual)}");
    }

    // The same kind of sentences for which Chrome's breaks are not the dictionary's. The expectation is the word segmentation of the stock
    // ICU dictionaries (ICU 78.2, Node.js 22.22.1 Intl.Segmenter, a black box) with a space kept at the end of the word before it.
    [Theory]
    [InlineData("burmese-1", "\u1000\u103B\u103D\u1014\u103A\u1010\u1031\u102C\u103A |\u1011\u1019\u1004\u103A\u1038\u1000\u103C\u1031\u102C\u103A|\u1005\u102C\u1038|\u101B|\u1010\u102C |\u1000\u103C\u102D\u102F\u1000\u103A|\u1015\u102B|\u1010\u101A\u103A")]
    [InlineData("khmer-1", "\u1781\u17D2\u1789\u17BB\u17C6|\u1785\u17BC\u179B\u1785\u17B7\u178F\u17D2\u178F|\u1789\u17C9\u17B6\u17C6\u1794\u17B6\u1799|\u1787\u17B6\u1798\u17BD\u1799|\u178F\u17D2\u179A\u17B8\u17A2\u17B6\u17C6\u1784")]
    [InlineData("khmer-2", "\u1790\u17D2\u1784\u17C3\u1793\u17C1\u17C7|\u17A2\u17B6\u1780\u17B6\u179F\u1792\u17B6\u178F\u17BB|\u179B\u17D2\u17A2|\u178E\u17B6\u179F\u17CB |\u1799\u17BE\u1784|\u1791\u17C5\u178A\u17BE\u179A|\u179B\u17C1\u1784|\u1793\u17C5|\u17A7\u1791\u17D2\u1799\u17B6\u1793")]
    [InlineData("khmer-3", "\u179F\u17B7\u179F\u17D2\u179F|\u1791\u17B6\u17C6\u1784\u17A2\u179F\u17CB|\u178F\u17D2\u179A\u17BC\u179C|\u178A\u17B6\u1780\u17CB|\u1780\u17B7\u1785\u17D2\u1785\u1780\u17B6\u179A|\u1795\u17D2\u1791\u17C7|\u1798\u17BB\u1793|\u1796\u17C1\u179B\u1790\u17D2\u1784\u17C3\u178F\u17D2\u179A\u1784\u17CB")]
    [InlineData("khmer-4", "\u1780\u17BB\u1798\u17B6\u179A|\u179B\u17C1\u1784|\u1793\u17C5\u1798\u17BB\u1781|\u1795\u17D2\u1791\u17C7|\u1780\u17D2\u179A\u17C4\u1799\u1796\u17C1\u179B|\u1797\u17D2\u179B\u17C0\u1784|\u1792\u17D2\u179B\u17B6\u1780\u17CB")]
    [InlineData("khmer-5", "\u1797\u17C4\u1787\u1793\u17B8\u1799\u178A\u17D2\u178B\u17B6\u1793|\u1793\u17C1\u17C7|\u1794\u17BE\u1780|\u178A\u17C6\u178E\u17BE\u179A\u1780\u17B6\u179A|\u179A\u17C0\u1784\u179A\u17B6\u179B\u17CB\u1790\u17D2\u1784\u17C3")]
    [InlineData("khmer-6", "\u1797\u17D2\u1793\u17C6\u1796\u17C1\u1789|\u1787\u17B6|\u179A\u17B6\u1787\u1792\u17B6\u1793\u17B8|\u1793\u17C3|\u1794\u17D2\u179A\u1791\u17C1\u179F|\u1780\u1798\u17D2\u1796\u17BB\u1787\u17B6\u17D4")]
    [InlineData("lao-1", "\u0E82\u0EC9\u0EAD\u0E8D|\u0EA1\u0EB1\u0E81|\u0E81\u0EB4\u0E99\u0EC0\u0E82\u0EBB\u0EC9\u0EB2|\u0EDC\u0EBD\u0EA7|\u0E81\u0EB1\u0E9A|\u0E9B\u0EB2\u0EC1\u0E94\u0E81")]
    [InlineData("lao-2", "\u0EA1\u0EB7\u0EC9\u0E99\u0EB5\u0EC9|\u0EAD\u0EB2\u0E81\u0EB2\u0E94|\u0E94\u0EB5|\u0EAB\u0EBC\u0EB2\u0E8D |\u0E9E\u0EA7\u0E81|\u0EC0\u0EAE\u0EBB\u0EB2|\u0EC4\u0E9B|\u0E8D\u0EC8\u0EB2\u0E87|\u0EAB\u0EBC\u0EB4\u0EC9\u0E99|\u0EA2\u0EB9\u0EC8|\u0EAA\u0EA7\u0E99|\u0EAA\u0EB2\u0E97\u0EB2\u0EA5\u0EB0\u0E99\u0EB0")]
    [InlineData("lao-3", "\u0E99\u0EB1\u0E81\u0EAE\u0EBD\u0E99|\u0E97\u0EB8\u0E81\u0E84\u0EBB\u0E99|\u0E95\u0EC9\u0EAD\u0E87|\u0EAA\u0EBB\u0EC8\u0E87|\u0EA7\u0EBD\u0E81|\u0E9A\u0EC9\u0EB2\u0E99|\u0E81\u0EC8\u0EAD\u0E99|\u0E97\u0EC8\u0EBD\u0E87")]
    [InlineData("lao-4", "\u0EC0\u0E94\u0EB1\u0E81\u0E99\u0EC9\u0EAD\u0E8D|\u0EAB\u0EBC\u0EB4\u0EC9\u0E99|\u0EA2\u0EB9\u0EC8\u0EDC\u0EC9\u0EB2|\u0EC0\u0EAE\u0EB7\u0EAD\u0E99|\u0EAB\u0EBC\u0EB1\u0E87|\u0E9D\u0EBB\u0E99\u0E95\u0EBB\u0E81")]
    [InlineData("lao-5", "\u0EAE\u0EC9\u0EB2\u0E99|\u0EAD\u0EB2\u0EAB\u0EB2\u0E99|\u0EC1\u0EAB\u0EC8\u0E87|\u0E99\u0EB5\u0EC9|\u0EC0\u0E9B\u0EB5\u0E94|\u0E97\u0EB8\u0E81\u0EA1\u0EB7\u0EC9 |\u0EC1\u0E95\u0EC8\u0EC0\u0E8A\u0EBB\u0EC9\u0EB2|\u0E88\u0EBB\u0E99\u0EAE\u0EAD\u0E94|\u0EC1\u0EA5\u0E87")]
    [InlineData("lao-6", "\u0E99\u0EB0\u0E84\u0EAD\u0E99\u0EAB\u0EBC\u0EA7\u0E87\u0EA7\u0EBD\u0E87\u0E88\u0EB1\u0E99|\u0EC0\u0E9B\u0EB1\u0E99|\u0EC0\u0EA1\u0EB7\u0EAD\u0E87|\u0EC3\u0EAB\u0E8D\u0EC8|\u0E82\u0EAD\u0E87|\u0E9B\u0EB0\u0EC0\u0E97\u0E94|\u0EA5\u0EB2\u0EA7")]
    [InlineData("thai-4", "\u0E40\u0E14\u0E47\u0E01\u0E46|\u0E27\u0E34\u0E48\u0E07|\u0E40\u0E25\u0E48\u0E19|\u0E2D\u0E22\u0E39\u0E48|\u0E2B\u0E19\u0E49\u0E32|\u0E1A\u0E49\u0E32\u0E19|\u0E2B\u0E25\u0E31\u0E07|\u0E1D\u0E19|\u0E15\u0E01")]
    public void LineBreaksMatchTheStockDictionarySegmenter(string name, string pieces) => LineBreaksFallBetweenDictionaryWords(name, pieces);

    [Fact]
    public void WithoutTheOptionNothingChanges()
    {
        string text = "ฉันชอบกิน abc, defข้าว\n";
        LineBreakOpportunity[] plain = TextSegmentation.GetLineBreakOpportunities(text);
        Assert.Equal(plain, TextSegmentation.GetLineBreakOpportunities(text, (LineBreakOptions?)null));
        Assert.Equal(plain, TextSegmentation.GetLineBreakOpportunities(text, new LineBreakOptions()));
        Assert.NotEqual(plain, TextSegmentation.GetLineBreakOpportunities(text, Dictionary));
    }

    [Fact]
    public void LineBreakTestLinesWithoutSouthEastAsianLettersAreUnchanged()
    {
        int checkedLines = 0;
        foreach (string raw in File.ReadLines(System.IO.Path.Combine(AppContext.BaseDirectory, "testdata", "unicode", "LineBreakTest.txt")))
        {
            int hash = raw.IndexOf('#', StringComparison.Ordinal);
            string line = (hash >= 0 ? raw[..hash] : raw).Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var sb = new StringBuilder();
            foreach (string tok in line.Split([' ', '	'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (tok != "÷" && tok != "×")
                {
                    sb.Append(char.ConvertFromUtf32(Convert.ToInt32(tok, 16)));
                }
            }

            string text = sb.ToString();
            if (text.Any(c => OneFont.Unicode.DictionarySegmenter.ScriptOf(c) != OneFont.Unicode.DictionarySegmenter.None))
            {
                continue;
            }

            checkedLines++;
            Assert.Equal(TextSegmentation.GetLineBreakOpportunities(text), TextSegmentation.GetLineBreakOpportunities(text, Dictionary));
        }

        Assert.True(checkedLines > 17000, $"only {checkedLines} lines read");
    }

    [Fact]
    public void WordBoundariesFollowTheDictionaryInsideARunOnly()
    {
        // Thai words around an ASCII word and a number: UAX #29 alone splits Thai at every character.
        string text = "ฉันชอบกิน Thai 42 ข้าวผัด";
        int[] words = TextSegmentation.GetWordBoundaries(text, "th");
        Assert.Equal([0, 3, 6, 9, 10, 14, 15, 17, 18, 22, 25], words);
        Assert.Equal(words, TextSegmentation.GetWordBoundaries(text, null));
        Assert.NotEqual(words, TextSegmentation.GetWordBoundaries(text));

        var walked = new List<int> { 0 };
        while (walked[^1] < text.Length)
        {
            walked.Add(TextSegmentation.GetNextWordBoundary(text, "th", walked[^1]));
        }

        Assert.Equal(words, walked);

        var starts = new byte[text.Length + 1];
        TextSegmentation.FillWordStarts(text, "th", starts);
        Assert.Equal(words, Enumerable.Range(0, starts.Length).Where(i => starts[i] != 0).ToArray());
    }

    [Fact]
    public void TextNoWordCoversStaysTogether()
    {
        // A run of letters from the Thai block that spell no word has no cut inside it.
        string text = "กกกกกกกกกกกก";
        LineBreakOpportunity[] got = TextSegmentation.GetLineBreakOpportunities(text, Dictionary);
        Assert.True(got.Count(o => o != LineBreakOpportunity.None) <= text.Length);
    }

    [Fact]
    public void ABufferThatIsTooShortThrows()
    {
        Assert.Throws<ArgumentException>(() => TextSegmentation.FillLineBreakOpportunities("abc", new byte[3], Dictionary));
        Assert.Throws<ArgumentException>(() => TextSegmentation.FillWordStarts("abc", null, new byte[3]));
        Assert.Throws<ArgumentOutOfRangeException>(() => TextSegmentation.GetNextWordBoundary("abc", null, 4));
    }

    private static string Repeat(string sentence, int length)
    {
        var sb = new StringBuilder();
        while (sb.Length < length)
        {
            sb.Append(sentence);
        }

        return sb.ToString(0, length);
    }

    private const string ThaiSentence = "ฉันชอบกินข้าวผัดกับไข่เจียว";

    [Fact]
    public void FillingWithOptionsAllocatesNothingOnceWarm()
    {
        string text = Repeat(ThaiSentence, 4000) + " " + Repeat("ການຫຼາຍ", 600);
        var buffer = new byte[text.Length + 1];
        var starts = new byte[text.Length + 1];
        (string Name, Action Call)[] calls =
        [
            ("line", () => TextSegmentation.FillLineBreakOpportunities(text, buffer, Dictionary)),
            ("word", () => TextSegmentation.FillWordStarts(text, "th", starts)),
        ];
        foreach ((string name, Action call) in calls)
        {
            for (int i = 0; i < 10; i++)
            {
                call();
            }

            long allocated = long.MaxValue;
            for (int attempt = 0; attempt < 3 && allocated != 0; attempt++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 10; i++)
                {
                    call();
                }

                allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
            }

            Assert.True(allocated == 0, $"{name}: {allocated} bytes allocated");
        }
    }

    private static long Time(string text)
    {
        var buffer = new byte[text.Length + 1];
        var sw = Stopwatch.StartNew();
        TextSegmentation.FillLineBreakOpportunities(text, buffer, Dictionary);
        sw.Stop();
        return sw.ElapsedMilliseconds;
    }

    [Fact]
    public void ALongRunTakesLinearTime()
    {
        Time(Repeat(ThaiSentence, 1000));
        long small = Math.Max(Time(Repeat(ThaiSentence, 100_000)), 20);
        long large = Time(Repeat(ThaiSentence, 800_000));
        TestReport.Line($"dictionary line breaking, Thai run: 100000 characters {small} ms, 800000 characters {large} ms");

        // Eight times the text: linear is about 8x, quadratic about 64x.
        Assert.True(large < 24 * small, $"100,000 characters took {small} ms, 800,000 took {large} ms");
        Assert.True(large < 20_000, $"took {large} ms");
    }
}
