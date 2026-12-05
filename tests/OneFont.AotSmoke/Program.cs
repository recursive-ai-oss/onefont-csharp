using System;
using System.Collections.Generic;
using System.IO;

namespace OneFont.AotSmoke;

/// <summary>Shapes an Arabic and a Devanagari run, orders bidi text, finds break opportunities and falls back across faces, under NativeAOT.</summary>
internal static class Program
{
    private static int failures;

    private static int Main()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "fonts");
        FontFace arabic = FontFace.Load(File.ReadAllBytes(Path.Combine(dir, "NotoSansArabic-Subset-Regular.ttf")));
        FontFace deva = FontFace.Load(File.ReadAllBytes(Path.Combine(dir, "NotoSansDevanagari-Subset-Regular.ttf")));
        FontFace latin = FontFace.Load(File.ReadAllBytes(Path.Combine(dir, "NotoSans-Subset-Regular.ttf")));

        // Arabic: three beh letters join into initial, medial and final forms, none of them the isolated glyph.
        IReadOnlyList<ShapedCluster> beh = TextShaping.ShapeRun("\u0628\u0628\u0628", arabic, rightToLeft: true);
        Check("arabic cluster count", beh.Count == 3);
        Check("arabic forms", beh.Count == 3 && beh[0].Glyphs[0].GlyphId != beh[1].Glyphs[0].GlyphId && beh[1].Glyphs[0].GlyphId != beh[2].Glyphs[0].GlyphId && beh[0].Glyphs[0].GlyphId != arabic.GetGlyphIndex(0x628));

        // Devanagari: ka + virama + ssa forms one conjunct cluster; the i matra moves in front of its consonant.
        IReadOnlyList<ShapedCluster> kssa = TextShaping.ShapeRun("\u0915\u094D\u0937", deva);
        Check("devanagari conjunct", kssa.Count == 1 && kssa[0].Length == 3);
        IReadOnlyList<ShapedCluster> ki = TextShaping.ShapeRun("\u0915\u093F", deva);
        Check("devanagari matra order", ki.Count == 1 && ki[0].Glyphs.Length == 2 && ki[0].Glyphs[1].GlyphId == deva.GetGlyphIndex(0x915));

        // Outlines come out through a sink.
        var sink = new CountingSink();
        arabic.GetOutline(beh[0].Glyphs[0].GlyphId).Write(sink);
        Check("outline segments", sink.Segments > 3);

        // Bidi, line breaking, graphemes.
        byte[] levels = TextShaping.GetBidiLevels("ab \u05D0\u05D1 cd", TextDirection.Auto, out int para);
        Check("bidi levels", para == 0 && levels[3] == 1 && levels[0] == 0);
        Check("visual order", ((ReadOnlySpan<int>)TextShaping.GetVisualOrder([0, 1, 1, 0])).SequenceEqual([0, 2, 1, 3]));
        LineBreakOpportunity[] breaks = TextSegmentation.GetLineBreakOpportunities("ab cd");
        Check("line breaks", breaks[3] == LineBreakOpportunity.Allowed && breaks[1] == LineBreakOpportunity.None);
        Check("graphemes", ((ReadOnlySpan<int>)TextSegmentation.GetGraphemeBoundaries("e\u0301a")).SequenceEqual([0, 2, 3]));
        Check("word boundaries", ((ReadOnlySpan<int>)TextSegmentation.GetWordBoundaries("can't go")).SequenceEqual([0, 5, 6, 8]));
        Check("phrase boundaries", ((ReadOnlySpan<int>)TextSegmentation.GetPhraseBoundaries("今日は天気がいいですね。", "ja")).SequenceEqual([0, 3, 6, 12]));
        Check("sentence boundaries", ((ReadOnlySpan<int>)TextSegmentation.GetSentenceBoundaries("Hi. Yo!")).SequenceEqual([0, 4, 7]));
        const string thaiText = "\u0E09\u0E31\u0E19\u0E0A\u0E2D\u0E1A\u0E01\u0E34\u0E19";
        LineBreakOpportunity[] thaiBreaks = TextSegmentation.GetLineBreakOpportunities(thaiText, new LineBreakOptions { Dictionary = true });
        Check("dictionary line breaks", thaiBreaks[3] == LineBreakOpportunity.Allowed && thaiBreaks[6] == LineBreakOpportunity.Allowed && TextSegmentation.GetLineBreakOpportunities(thaiText)[3] == LineBreakOpportunity.None);
        Check("dictionary word boundaries", ((ReadOnlySpan<int>)TextSegmentation.GetWordBoundaries(thaiText, "th")).SequenceEqual([0, 3, 6, 9]));

        // Variable fonts: a TrueType and a CFF2 instance differ from their default, in outlines and advances.
        FontFace vf = FontFace.Load(File.ReadAllBytes(Path.Combine(dir, "NotoSans-Variable-Subset.ttf")));
        FontFace vfBold = vf.WithVariations(FontVariation.Weight(900), FontVariation.Width(80));
        int vA = vf.GetGlyphIndex('A');
        Check("variable axes", vf.IsVariable && vf.Axes.Count == 2 && vf.NamedInstances.Count > 0);
        Check("variable advance", vfBold.GetAdvance(vA) != vf.GetAdvance(vA));
        var vSink = new CountingSink();
        vfBold.GetOutline(vA).Write(vSink);
        Check("variable outline", vSink.Segments > 3);
        Check("variable shaping", TextShaping.ShapeRun("AVA", vfBold).Count == 3);
        FontFace cjk = FontFace.Load(File.ReadAllBytes(Path.Combine(dir, "NotoSansCJK-Variable-Subset.otf")));
        int ideograph = cjk.GetGlyphIndex(0x65E5);
        var s0 = new CountingSink();
        var s1 = new CountingSink();
        cjk.GetOutline(ideograph).Write(s0);
        cjk.WithVariations(FontVariation.Weight(900)).GetOutline(ideograph).Write(s1);
        Check("cff2 outline", s0.Segments > 3 && s1.Segments > 3 && cjk.WithVariations(FontVariation.Weight(900)).GetAdvance(ideograph) >= cjk.GetAdvance(ideograph));

        // Ink bounds and band intercepts, at a variable instance and on a CFF2 glyph.
        GlyphBounds ink = vfBold.GetGlyphBounds(vA);
        float[] cuts = vfBold.GetGlyphIntercepts(vA, 100, 200);
        Span<float> cutSpan = stackalloc float[8];
        Check("glyph bounds", !ink.IsEmpty && ink.MaxY > ink.MinY && cuts.Length >= 2 && cuts.Length % 2 == 0 && vfBold.GetGlyphIntercepts(vA, 100, 200, cutSpan) == cuts.Length);
        Check("cff2 ink", !cjk.WithVariations(FontVariation.Weight(900)).GetGlyphBounds(ideograph).IsEmpty);

        // Vertical text: the CFF2 font has vmtx, VORG and VVAR; a vertical run stacks at the advance height with the origin offsets.
        var vertical = new ShapingOptions { Vertical = true };
        IReadOnlyList<ShapedCluster> column = TextShaping.ShapeRun("\u65E5\u672C", cjk, false, vertical);
        Check("vertical metrics", cjk.HasVerticalMetrics && cjk.GetVerticalAdvance(ideograph) == 1000 && cjk.GetVerticalOriginY(ideograph) > 0);
        Check("vertical run", column.Count == 2 && column[0].Advance == 0 && column[0].YAdvance == -cjk.GetVerticalAdvance(ideograph) && column[0].Glyphs[0].YOffset == -cjk.GetVerticalOriginY(ideograph));
        Check("vertical orientation", UnicodeProperties.GetVerticalOrientation(0x65E5) == VerticalOrientation.Upright && UnicodeProperties.GetVerticalOrientation('A') == VerticalOrientation.Rotated);

        // Fallback: the Devanagari letter comes from the second face.
        var chain = new FontFallbackChain([latin, deva]);
        IReadOnlyList<ShapedCluster> mixed = chain.ShapeRun("a\u0915");
        Check("fallback", mixed.Count == 2 && mixed[0].FaceIndex == 0 && mixed[1].FaceIndex == 1);

        // The reusable result: the same clusters and glyphs in flat arrays, twice through one object.
        var run = new ShapedRun();
        for (int i = 0; i < 2; i++)
        {
            TextShaping.ShapeRun("\u0628\u0628\u0628", arabic, run, rightToLeft: true);
            Check("run arabic", run.ClusterCount == 3 && run.GlyphCount == 3 && run.Glyphs[0].GlyphId == beh[0].Glyphs[0].GlyphId && run.Clusters[2].Start == 2);
            chain.ShapeRun("a\u0915", run);
            Check("run fallback", run.ClusterCount == 2 && run.Clusters[1].FaceIndex == 1 && run.GlyphsOf(run.Clusters[1]).Length == mixed[1].Glyphs.Length);
        }

        var spanLevels = new byte[8];
        TextShaping.GetBidiLevels("ab \u05D0\u05D1 cd", TextDirection.Auto, spanLevels, out _);
        Check("bidi levels into a buffer", spanLevels[3] == 1 && spanLevels[0] == 0);

        // Code point entry points: a carried script, origins, bidi with the removed marker, byte fills, properties, raw tables.
        var glyphs = new List<CodePointGlyph>();
        uint script = 0;
        TextShaping.ShapeCodePoints(arabic, [0x628, 0x628], [0, 1], glyphs, true, null, ref script);
        Check("code point shaping", glyphs.Count == 2 && script != 0 && glyphs[1].Cluster == 1 && glyphs[0].CodePoint == 0x628);
        var cpRun = new CodePointRun();
        uint script2 = 0;
        TextShaping.ShapeCodePoints(arabic, [0x628, 0x628], [0, 1], cpRun, true, null, ref script2);
        Check("code point shaping into a reusable run", cpRun.Count == glyphs.Count && script2 == script && cpRun[1] == glyphs[1]);
        int[] cps = [0x61, 0x202B, 0x5D0, 0x202C];
        var cpLevels = new byte[4];
        int cpPara = TextShaping.ResolveBidiLevels(cps, TextDirection.Auto, cpLevels);
        Check("code point bidi", cpPara == 0 && cpLevels[1] == TextShaping.BidiRemoved && cpLevels[2] == 1);
        TextShaping.ResetTrailingWhitespace(cps, cpLevels, cpPara);
        var fill = new byte[6];
        TextSegmentation.FillLineBreakOpportunities("ab cd", fill);
        Check("byte fills", fill[3] == 1 && fill[1] == 0 && TextSegmentation.IsEastAsianWide(0x65E5));
        Check("properties", UnicodeProperties.GetJoiningKind(0x628) == JoiningKind.Dual && UnicodeProperties.IsSyllableScript(0x915));
        TextShaping.ShapeRun("कि", deva, run);
        Check("origins", run.Origins.Length == run.GlyphCount && run.GlyphCount == 2);
        Check("tables", latin.HasTable("head") && latin.GetTable("head").Length == 54 && !latin.HasTable("COLR"));

        // Building, subsetting and web font packing.
        var builder = new FontBuilder(1000) { FamilyName = "Smoke" };
        var box = new GlyphOutlineBuilder();
        box.MoveTo(0, 0);
        box.LineTo(500, 0);
        box.QuadTo(500, 500, 0, 500);
        box.Close();
        int bg = builder.AddGlyph(box.ToOutline(), 600);
        builder.Map('b', bg);
        builder.MapSequence(['b', 'b'], builder.AddGlyph(box.ToOutline(), 1200));
        byte[] built = builder.Build();
        FontFace builtFace = FontFace.Load(built);
        Check("built font", builtFace.IsCff && builtFace.GetAdvance(builtFace.GetGlyphIndex('b')) == 600 && TextShaping.ShapeRun("bb", builtFace).Count == 1);
        var subsetter = new FontSubsetter(latin);
        subsetter.Map('H', latin.GetGlyphIndex('H'));
        FontFace subFace = FontFace.Load(subsetter.Build());
        Check("subset font", subFace.GlyphCount < latin.GlyphCount && subFace.GetAdvance(subFace.GetGlyphIndex('H')) == latin.GetAdvance(latin.GetGlyphIndex('H')));
        byte[] woff2 = WebFont.ToWoff2(built);
        byte[] woff = WebFont.ToWoff(built);
        Check("web fonts", woff2.Length > 48 && woff2[0] == (byte)'w' && woff2[3] == (byte)'2' && woff[3] == (byte)'F');

        Console.WriteLine(failures == 0 ? "OneFont AOT smoke: ok" : $"OneFont AOT smoke: {failures} failure(s)");
        return failures == 0 ? 0 : 1;
    }

    private static void Check(string what, bool ok)
    {
        if (!ok)
        {
            failures++;
            Console.Error.WriteLine("FAILED: " + what);
        }
    }

    private sealed class CountingSink : IOutlineSink
    {
        public int Segments { get; private set; }

        public void MoveTo(float x, float y) => Segments++;

        public void LineTo(float x, float y) => Segments++;

        public void QuadTo(float cx, float cy, float x, float y) => Segments++;

        public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y) => Segments++;

        public void Close() => Segments++;
    }
}
