using OneFont.Shaping;

namespace OneFont.Tests;

internal static class RunText
{
    /// <summary>The glyphs of a run as <c>gid=cluster@dx,dy+advance</c> joined by <c>|</c>, in the order shaping gives them.</summary>
    public static string Of(string text, FontFace face, ShapingOptions? options = null)
    {
        var run = new ShapedRun();
        TextShaping.ShapeRun(text, face, run, false, options);
        var parts = new List<string>();
        foreach (ShapedClusterRange c in run.Clusters)
        {
            foreach (ShapedGlyph g in run.GlyphsOf(c))
            {
                parts.Add($"{g.GlyphId}={c.Start}@{g.XOffset},{g.YOffset}+{g.XAdvance}");
            }
        }

        return string.Join("|", parts);
    }

    public static string Gids(string text, FontFace face, ShapingOptions? options = null)
    {
        var run = new ShapedRun();
        TextShaping.ShapeRun(text, face, run, false, options);
        var ids = new List<int>();
        foreach (ShapedClusterRange c in run.Clusters)
        {
            foreach (ShapedGlyph g in run.GlyphsOf(c))
            {
                ids.Add(g.GlyphId);
            }
        }

        return string.Join(" ", ids);
    }
}

/// <summary>Chinese language tags select the OpenType Chinese language systems (ZHS, ZHT, ZHH, ZHP) of the font's ideograph script.</summary>
public class ChineseLanguageTests
{
    private const string Text = "日本語一二三";

    private static readonly FontFace Cjk = TestFonts.NotoCjk;

    [Theory]
    [InlineData("zh")]
    [InlineData("zh-CN")]
    [InlineData("zh-SG")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    [InlineData("zh-TW")]
    [InlineData("zh-HK")]
    [InlineData("zh-Hant-HK")]
    [InlineData("zh_TW")]
    [InlineData("ZH-tw")]
    [InlineData("ZHS")]
    public void TheChineseVariantsOfTheNumeralsAreUsed(string language)
    {
        // The font's Chinese locl replaces the second and third ideograph shapes of 一二三 (glyphs 551 and 553 become 552 and 554).
        Assert.Equal("550 552 554 547 549 548", RunText.Gids(Text, Cjk, new ShapingOptions { Language = language }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("en")]
    [InlineData("ja")]
    [InlineData("ko")]
    public void OtherLanguagesKeepTheDefaultShapes(string? language)
    {
        Assert.Equal("550 551 553 547 549 548", RunText.Gids(Text, Cjk, new ShapingOptions { Language = language }));
    }

    [Fact]
    public void KanaAndIdeographsInOneRunStillShapeWithTheFontsGlyphs()
    {
        // Ideographs and kana are separate scripts to the font but one run to the shaper: nothing is lost or replaced by .notdef.
        string[] ids = RunText.Gids("日本語ひらがな", Cjk).Split(' ');
        Assert.Equal(7, ids.Length);
        Assert.DoesNotContain("0", ids);
    }
}

/// <summary>An option that forces the script of a run.</summary>
public class ShapingScriptOptionTests
{
    private static readonly uint Arab = 0x61726162; // 'arab'
    private static readonly uint Latn = 0x6C61746E; // 'latn'

    [Fact]
    public void ForcingAnotherScriptChangesWhatTheCharactersAreShapedAs()
    {
        FontFace arabic = TestFonts.Public("NotoSansArabic-Subset-Regular.ttf");
        string text = "\u0628\u0628";

        string joined = RunText.Gids(text, arabic);
        string forcedLatin = RunText.Gids(text, arabic, new ShapingOptions { Script = Latn });

        // Under the Arabic script the letters join (initial and final forms); shaped as Latin they stay in their nominal form.
        Assert.NotEqual(joined, forcedLatin);
        Assert.Equal(joined, RunText.Gids(text, arabic, new ShapingOptions { Script = Arab }));
    }

    [Fact]
    public void ForcedScriptGivesTheSameAsTheCarriedScriptOfTheCodePointApi()
    {
        FontFace arabic = TestFonts.Public("NotoSansArabic-Subset-Regular.ttf");
        int[] cps = [0x31, 0x32, 0x33];
        int[] clusters = [0, 1, 2];

        var carried = new List<CodePointGlyph>();
        uint script = Arab;
        TextShaping.ShapeCodePoints(arabic, cps, clusters, carried, false, null, ref script);

        var forced = new List<CodePointGlyph>();
        uint none = 0;
        TextShaping.ShapeCodePoints(arabic, cps, clusters, forced, false, new ShapingOptions { Script = Arab }, ref none);

        Assert.Equal(carried.Select(g => (g.GlyphId, g.XAdvance)), forced.Select(g => (g.GlyphId, g.XAdvance)));
        Assert.Equal(Arab, none); // the script the run ended in is reported as usual
        Assert.Equal("675 1054 1037", string.Join(" ", forced.Select(g => g.GlyphId)));
    }

    [Fact]
    public void DigitsTakeTheForcedScriptInARunAndAFallbackChain()
    {
        FontFace arabic = TestFonts.Public("NotoSansArabic-Subset-Regular.ttf");
        var options = new ShapingOptions { Script = Arab };
        string viaFace = RunText.Gids("123", arabic, options);
        var chain = new FontFallbackChain([arabic]);
        var run = new ShapedRun();
        chain.ShapeRun("123", run, false, options);
        var ids = new List<int>();
        foreach (ShapedClusterRange c in run.Clusters)
        {
            foreach (ShapedGlyph g in run.GlyphsOf(c))
            {
                ids.Add(g.GlyphId);
            }
        }

        Assert.Equal("675 1054 1037", viaFace);
        Assert.Equal(viaFace, string.Join(" ", ids));
    }

    [Fact]
    public void ForcedIdeographScriptStillSelectsTheLanguageSystem()
    {
        FontFace cjk = TestFonts.NotoCjk;
        uint hani = 0x68616E69;

        Assert.Equal("550 552 554 547 549 548", RunText.Gids("日本語一二三", cjk, new ShapingOptions { Language = "zh", Script = hani }));
        Assert.Equal("550 551 553 547 549 548", RunText.Gids("日本語一二三", cjk, new ShapingOptions { Script = hani }));
    }
}

/// <summary>Myanmar cluster order and well-formedness, from Microsoft's Myanmar script document (Noto Sans Myanmar subset).</summary>
public class MyanmarClusterTests
{
    private static readonly FontFace Font = TestFonts.Public("NotoSansMyanmar-Subset-Regular.ttf");

    private const int E = 370, Ka = 2, RaMedial = 196, Kinzi = 187, DottedCircle = 386, YaMedial = 380;

    private static string Shape(string text) => RunText.Of(text, Font);

    [Fact]
    public void KinziGoesDirectlyAfterTheBase()
    {
        // nga + asat + virama + ka: base first, then the kinzi mark drawn above it.
        Assert.Equal($"{Ka}=0@0,0+1124|{Kinzi}=0@-1,0+0", Shape("\u1004\u103A\u1039\u1000"));
    }

    [Fact]
    public void KinziWithAMedialAndWithAVowelStaysNextToTheBase()
    {
        // The medial ya stays behind the base; an above-base vowel after the kinzi forms the font's combined kinzi + vowel glyph.
        Assert.Equal($"3=0@0,0+676|{Kinzi}=0@-18,0+0|{YaMedial}=0@0,0+257", Shape("\u1004\u103A\u1039\u1001\u103B"));
        Assert.Equal($"{Ka}=0@0,0+1124|184=0@7,0+0", Shape("\u1004\u103A\u1039\u1000\u102D"));
    }

    [Fact]
    public void KinziInFrontOfALaterSyllableOfTheWordStaysWithItsOwnBase()
    {
        Assert.Equal($"35=0@0,0+1068|4=1@0,0+668|{Kinzi}=1@-4,0+0", Shape("\u1021\u1004\u103A\u1039\u1002"));
    }

    [Fact]
    public void KinziWithoutAConsonantGetsADottedCircle()
    {
        Assert.Equal($"{DottedCircle}=0@0,0+594|{Kinzi}=0@35,-42+0", Shape("\u1004\u103A\u1039"));
    }

    [Fact]
    public void MedialRaGoesJustBeforeTheBaseBehindThePreBaseVowel()
    {
        // ka + medial ra + e: the vowel comes first, then the medial ra, then ka.
        Assert.Equal($"{E}=0@0,0+618|{RaMedial}=0@0,0+229|{Ka}=0@0,0+1124", Shape("\u1000\u103C\u1031"));
        Assert.Equal($"{E}=0@0,0+618|{RaMedial}=0@0,0+229|{Ka}=0@0,0+1124|366=0@0,0+455", Shape("\u1000\u103C\u1031\u102C"));
        Assert.Equal($"{RaMedial}=0@0,0+229|{Ka}=0@0,0+1124", Shape("\u1000\u103C"));
    }

    [Fact]
    public void MedialAfterAVowelSignStartsABrokenClusterWithADottedCircle()
    {
        // ka + e + medial ya: a medial may not follow a vowel sign in one cluster.
        Assert.Equal($"{E}=0@0,0+618|{Ka}=0@0,0+1124|{DottedCircle}=0@0,0+594|{YaMedial}=0@0,0+257", Shape("\u1000\u1031\u103B"));

        // In the right order it is one well-formed cluster, with no circle.
        Assert.Equal($"{E}=0@0,0+618|{Ka}=0@0,0+1124|{YaMedial}=0@0,0+257", Shape("\u1000\u103B\u1031"));
    }

    [Fact]
    public void AJoinerEndsTheClusterSoAVowelAfterItIsBroken()
    {
        // ka + ZWNJ + e: the e is not moved across the non-joiner to the front of ka, and gets a dotted circle of its own. (The joiner
        // itself is never part of the glyphs, as for every script.)
        Assert.Equal($"{Ka}=0@0,0+1124|{E}=0@0,0+618|{DottedCircle}=0@0,0+594", Shape("\u1000\u200C\u1031"));
        Assert.Equal($"{Ka}=0@0,0+1124|{E}=0@0,0+618|{DottedCircle}=0@0,0+594", Shape("\u1000\u200D\u1031"));

        // Without the joiner the e moves in front of ka.
        Assert.Equal($"{E}=0@0,0+618|{Ka}=0@0,0+1124", Shape("\u1000\u1031"));
    }

    [Fact]
    public void LoneSignsKeepTheirDottedCircle()
    {
        Assert.Equal($"{E}=0@0,0+618|{DottedCircle}=0@0,0+594", Shape("\u1031"));
        Assert.Equal($"{DottedCircle}=0@0,0+594|{YaMedial}=0@0,0+257", Shape("\u103B"));
    }
}
