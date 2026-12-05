using System.Diagnostics;
using Xunit;

namespace OneFont.Tests;

public class PhraseTests
{
    private static string[] Phrases(string text, string? language = "ja")
    {
        int[] b = TextSegmentation.GetPhraseBoundaries(text, language);
        var parts = new string[b.Length - 1];
        for (int i = 0; i < parts.Length; i++)
        {
            parts[i] = text[b[i]..b[i + 1]];
        }

        return parts;
    }

    public static TheoryData<string, string> Gold => new()
    {
        { "私は学生です。", "私は|学生です。" },
        { "今日は天気がいいですね。", "今日は|天気が|いいですね。" },
        { "彼女は新しい本を読んでいる。", "彼女は|新しい|本を|読んでいる。" },
        { "駅の近くに大きな図書館があります。", "駅の|近くに|大きな|図書館が|あります。" },
    };

    // Phrases written down by hand from the usual reading of a bunsetsu: a content word with the particles and auxiliaries after it.
    [Theory]
    [MemberData(nameof(Gold))]
    public void JapaneseSentencesSplitIntoPhrases(string text, string expected)
    {
        Assert.Equal(expected, string.Join('|', Phrases(text)));
    }

    [Theory]
    [InlineData("ja")]
    [InlineData("ja-JP")]
    [InlineData("JA_jp")]
    [InlineData("ja-Hira")]
    public void JapaneseTagsAreRecognised(string tag)
    {
        Assert.Equal(Phrases("今日は天気がいいですね。", "ja"), Phrases("今日は天気がいいですね。", tag));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("en")]
    [InlineData("jav")]
    [InlineData("zh")]
    [InlineData("j")]
    public void OtherLanguagesGetWordBoundaries(string? tag)
    {
        string text = "今日は天気がいいですね。 Hello, world 3.14";
        Assert.Equal(TextSegmentation.GetWordBoundaries(text), TextSegmentation.GetPhraseBoundaries(text, tag));
    }

    [Fact]
    public void LatinAndDigitsInsideJapaneseStayWholeAndParticlesAttach()
    {
        Assert.Equal("2024年12月5日に|発売された|iPhoneを|買いました。", string.Join('|', Phrases("2024年12月5日に発売されたiPhoneを買いました。")));
        string[] parts = Phrases("AIは私たちの生活を変える。");
        Assert.Equal("AIは", parts[0]);
    }

    [Fact]
    public void WhiteSpaceAndLatinTextKeepTheirWordBoundaries()
    {
        int[] b = TextSegmentation.GetPhraseBoundaries("日本語 text 日本語", "ja");
        foreach (int expected in new[] { 0, 3, 4, 8, 9, 12 })
        {
            Assert.Contains(expected, b);
        }

        string latin = "Hello, world 3.14 can't";
        Assert.Equal(TextSegmentation.GetWordBoundaries(latin), TextSegmentation.GetPhraseBoundaries(latin, "ja"));
    }

    [Fact]
    public void BoundariesAreAlwaysUax29WordBoundaries()
    {
        var rng = new Random(7);
        string alphabet = "あいうえおかきくけこ日本語東京私はをがにでのと。、「」ー々アイウエカタカナ0123abcXYZ 　𠮷\u3099\uD800\uDC00\u0301";
        for (int round = 0; round < 300; round++)
        {
            var sb = new System.Text.StringBuilder();
            int n = rng.Next(0, 60);
            for (int i = 0; i < n; i++)
            {
                sb.Append(alphabet[rng.Next(alphabet.Length)]);
            }

            string text = sb.ToString();
            var words = new HashSet<int>(TextSegmentation.GetWordBoundaries(text));
            int[] phrases = TextSegmentation.GetPhraseBoundaries(text, "ja");
            Assert.Equal(0, phrases[0]);
            Assert.Equal(text.Length, phrases[^1]);
            for (int i = 0; i < phrases.Length; i++)
            {
                Assert.Contains(phrases[i], words);
                if (i > 0)
                {
                    Assert.True(phrases[i] > phrases[i - 1]);
                }
            }
        }
    }

    [Fact]
    public void HostileTextGivesValidBoundaries()
    {
        Assert.Equal([0], TextSegmentation.GetPhraseBoundaries("", "ja"));
        foreach (string text in new[] { "\uD800", "\uDC00日本", "日\uD800本\uDC00語", "\0\0日\0", "𠮷野家で𠮷野家を", new string('\u3099', 50), "ー", "。" })
        {
            int[] b = TextSegmentation.GetPhraseBoundaries(text, "ja");
            Assert.Equal(0, b[0]);
            Assert.Equal(text.Length, b[^1]);
            foreach (int i in b)
            {
                Assert.True(i == text.Length || !char.IsLowSurrogate(text[i]) || i == 0 || !char.IsHighSurrogate(text[i - 1]));
            }
        }

        Assert.Throws<ArgumentException>(() => TextSegmentation.FillPhraseStarts("日本語", "ja", new byte[3]));
        byte[] big = new byte[10];
        Array.Fill(big, (byte)9);
        TextSegmentation.FillPhraseStarts("日本語", "ja", big);
        Assert.Equal(9, big[4]);
        Assert.Equal(1, big[3]);
    }

    [Fact]
    public void FillAgreesWithTheBoundaryList()
    {
        foreach (string text in File.ReadAllLines(DataPath("samples.txt")))
        {
            byte[] starts = new byte[text.Length + 1];
            TextSegmentation.FillPhraseStarts(text, "ja", starts);
            var fromFill = new List<int>();
            for (int i = 0; i < starts.Length; i++)
            {
                if (starts[i] != 0)
                {
                    fromFill.Add(i);
                }
            }

            Assert.Equal(TextSegmentation.GetPhraseBoundaries(text, "ja"), fromFill);
        }
    }

    // parity.tsv holds, for each sample line, the offsets the model decides and the ones it keeps, as computed by the reference
    // implementation of the model in tools/phrases/train.py.
    [Fact]
    public void ModelDecisionsMatchTheTrainingToolsReference()
    {
        int checkedCount = 0;
        foreach (string line in File.ReadAllLines(DataPath("parity.tsv")))
        {
            string[] f = line.Split('\t');
            int[] decided = f[1].Length == 0 ? [] : [.. f[1].Split(',').Select(int.Parse)];
            var kept = new HashSet<int>(f[2].Length == 0 ? [] : f[2].Split(',').Select(int.Parse));
            byte[] starts = new byte[f[0].Length + 1];
            TextSegmentation.FillPhraseStarts(f[0], "ja", starts);
            foreach (int i in decided)
            {
                Assert.True((starts[i] != 0) == kept.Contains(i), $"{f[0]} at {i}");
                checkedCount++;
            }
        }

        Assert.True(checkedCount > 500);
    }

    [Fact]
    public void SegmentingAHundredThousandCharactersIsLinear()
    {
        string unit = string.Concat(File.ReadAllLines(DataPath("samples.txt")));
        string Make(int n) => string.Concat(Enumerable.Repeat(unit, n / unit.Length + 1))[..n];
        string small = Make(200_000);
        string large = Make(800_000);
        byte[] a = new byte[small.Length + 1];
        byte[] b = new byte[large.Length + 1];
        TextSegmentation.FillPhraseStarts(small, "ja", a);
        double best(string t, byte[] buf)
        {
            double least = double.MaxValue;
            for (int i = 0; i < 3; i++)
            {
                var sw = Stopwatch.StartNew();
                TextSegmentation.FillPhraseStarts(t, "ja", buf);
                least = Math.Min(least, sw.Elapsed.TotalMilliseconds);
            }

            return least;
        }

        double ts = best(small, a);
        double tl = best(large, b);
        Assert.True(tl < 5000, $"800k characters took {tl:F0} ms");
        // Four times the text should take about four times as long; a quadratic step would make it sixteen.
        Assert.True(tl < ts * 8 + 20, $"200k: {ts:F1} ms, 800k: {tl:F1} ms");

        // The same for one run with no space or punctuation to restart on.
        string kanji = new string('漢', 600_000);
        byte[] c = new byte[kanji.Length + 1];
        var sw2 = Stopwatch.StartNew();
        TextSegmentation.FillPhraseStarts(kanji, "ja", c);
        Assert.True(sw2.Elapsed.TotalSeconds < 5);
    }

    [Fact]
    public void FillingPhraseStartsAllocatesNothing()
    {
        string text = string.Concat(File.ReadAllLines(DataPath("samples.txt")));
        byte[] starts = new byte[text.Length + 1];
        for (int i = 0; i < 20; i++)
        {
            TextSegmentation.FillPhraseStarts(text, "ja", starts);
        }

        long allocated = long.MaxValue;
        for (int attempt = 0; attempt < 3 && allocated != 0; attempt++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 20; i++)
            {
                TextSegmentation.FillPhraseStarts(text, "ja", starts);
            }

            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.Equal(0, allocated);
    }

    private static int[] AllowedAt(string text, LineBreakOptions? options)
    {
        byte[] o = new byte[text.Length + 1];
        TextSegmentation.FillLineBreakOpportunities(text, o, options);
        return [.. Enumerable.Range(0, o.Length).Where(i => o[i] == 1)];
    }

    private static readonly LineBreakOptions JaPhrases = new() { Phrases = true, Language = "ja" };

    [Fact]
    public void LineBreaksKeepOnlyPhraseStartsInJapaneseRuns()
    {
        // CSS Text 4 word-break: auto-phrase: a line may end between phrases only.
        Assert.Equal([3, 10], AllowedAt("東京へ行きましょう。", JaPhrases));
        Assert.True(AllowedAt("東京へ行きましょう。", null).Length > 3);
        string text = "今日は天気がいいですね。";
        Assert.Equal([3, 6, 12], AllowedAt(text, JaPhrases));
        var asArray = TextSegmentation.GetLineBreakOpportunities(text, JaPhrases);
        Assert.Equal(LineBreakOpportunity.Allowed, asArray[3]);
        Assert.Equal(LineBreakOpportunity.None, asArray[1]);
        Assert.Throws<ArgumentException>(() => TextSegmentation.FillLineBreakOpportunities(text, new byte[3], JaPhrases));
    }

    [Fact]
    public void ExplicitBreakControlsAndGluesSurviveAutoPhrase()
    {
        // Non-breaking space, word joiner and ZWJ keep the characters together; a zero width space or a hard break stays a break.
        foreach (string glued in new[] { "東京\u00A0へ\u00A0行きましょう。", "東京\u2060へ\u2060行きましょう。", "東京\u200Dへ\u200D行きましょう。" })
        {
            Assert.Equal([glued.Length], AllowedAt(glued, JaPhrases));
        }

        string soft = "ま\u200Bし\u200Bょ\u200Bう\u200B。";
        Assert.Equal(AllowedAt(soft, null), AllowedAt(soft, JaPhrases));
        string hard = "今日は\n天気が\r\nいい";
        byte[] plain = new byte[hard.Length + 1];
        byte[] phrased = new byte[hard.Length + 1];
        TextSegmentation.FillLineBreakOpportunities(hard, plain);
        TextSegmentation.FillLineBreakOpportunities(hard, phrased, JaPhrases);
        for (int i = 0; i < plain.Length; i++)
        {
            if (plain[i] == 2)
            {
                Assert.Equal(2, phrased[i]);
            }
        }
    }

    [Fact]
    public void PhrasesChangeNothingWithoutAJapaneseLanguageOrJapaneseText()
    {
        string[] texts = [.. File.ReadAllLines(DataPath("samples.txt")), "Hello, world foo-bar 3.14 can't", "กรุงเทพคือสวยงาม text", "한국어 텍스트 입니다"];
        foreach (string text in texts)
        {
            foreach (string? lang in new string?[] { null, "en", "zh", "th" })
            {
                Assert.Equal(AllowedAt(text, null), AllowedAt(text, new LineBreakOptions { Phrases = true, Language = lang }));
            }

            Assert.Equal(AllowedAt(text, null), AllowedAt(text, new LineBreakOptions { Language = "ja" }));
        }

        foreach (string text in new[] { "Hello, world foo-bar 3.14 can't", "กรุงเทพคือสวยงาม text", "한국어 텍스트 입니다" })
        {
            Assert.Equal(AllowedAt(text, null), AllowedAt(text, JaPhrases));
        }
    }

    [Fact]
    public void PhraseLineBreaksAreTheUax14OnesThatAreNotRemovedInsideJapanese()
    {
        foreach (string text in File.ReadAllLines(DataPath("samples.txt")))
        {
            var plain = new HashSet<int>(AllowedAt(text, null));
            int[] kept = AllowedAt(text, JaPhrases);
            Assert.All(kept, i => Assert.Contains(i, plain));
            var starts = new HashSet<int>(TextSegmentation.GetPhraseBoundaries(text, "ja"));
            foreach (int i in plain.Where(i => i < text.Length))
            {
                Assert.Equal(starts.Contains(i), kept.Contains(i));
            }
        }
    }

    [Fact]
    public void DictionaryAndPhrasesCombine()
    {
        string text = "東京へ行きましょう。 กรุงเทพคือสวยงาม";
        var both = new LineBreakOptions { Phrases = true, Dictionary = true, Language = "ja" };
        int thai = text.IndexOf('ก');
        int[] allowed = AllowedAt(text, both);
        Assert.Contains(3, allowed);
        Assert.DoesNotContain(5, allowed);
        Assert.Contains(thai, allowed);
        Assert.Contains(thai + 7, allowed);
        Assert.Contains(thai + 10, allowed);
        Assert.Equal(AllowedAt(text, new LineBreakOptions { Dictionary = true }).Where(i => i >= thai), allowed.Where(i => i >= thai));
    }

    [Fact]
    public void OtherLanguagesGetDictionaryWordsFromThePhraseApi()
    {
        // Thai has no phrase model: the result is the dictionary words (CSS Text 4: auto-phrase falls back to the language's word breaking).
        Assert.Equal([0, 7, 10, 16], TextSegmentation.GetPhraseBoundaries("กรุงเทพคือสวยงาม", "th"));
        Assert.Equal(TextSegmentation.GetWordBoundaries("กรุงเทพคือสวยงาม", "th"), TextSegmentation.GetPhraseBoundaries("กรุงเทพคือสวยงาม", "th"));
    }

    [Fact]
    public void FillingLineBreaksWithPhrasesAllocatesNothing()
    {
        string text = string.Concat(File.ReadAllLines(DataPath("samples.txt")));
        byte[] buffer = new byte[text.Length + 1];
        foreach (LineBreakOptions options in new[] { JaPhrases, new LineBreakOptions { Phrases = true, Dictionary = true, Language = "ja-JP" } })
        {
            for (int i = 0; i < 20; i++)
            {
                TextSegmentation.FillLineBreakOpportunities(text, buffer, options);
            }

            long allocated = long.MaxValue;
            for (int attempt = 0; attempt < 3 && allocated != 0; attempt++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 20; i++)
                {
                    TextSegmentation.FillLineBreakOpportunities(text, buffer, options);
                }

                allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
            }

            Assert.Equal(0, allocated);
        }
    }

    private static string DataPath(string file) => Path.Combine(AppContext.BaseDirectory, "testdata", "phrases", file);
}
