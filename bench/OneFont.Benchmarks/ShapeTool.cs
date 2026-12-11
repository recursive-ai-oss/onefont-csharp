using System.Diagnostics;
using System.Globalization;

namespace OneFont.Benchmarks;

/// <summary>
/// Two plain command-line modes next to the BenchmarkDotNet rows: <c>digest</c> writes one line per (font, options) with a hash of every
/// shaped result over a text corpus, so two builds can be compared with <c>diff</c>; <c>distinct</c> times shaping many different short
/// strings, each shaped once, which is what laying out a long list does.
/// </summary>
internal static class ShapeTool
{
    public static int Run(string[] args)
    {
        string mode = args[0];
        string testdata = args.Length > 1 ? args[1] : "tests/testdata";
        string? extraFont = args.Length > 2 ? args[2] : null;
        if (mode == "digest")
        {
            foreach (string line in DigestTool.Lines(testdata, extraFont))
            {
                Console.WriteLine(line);
            }

            return 0;
        }

        return Distinct(testdata, extraFont);
    }

    private static int Distinct(string testdata, string? extraFont)
    {
        const int Count = 20000;
        var latin = new List<(string, FontFace)>();
        foreach ((string name, FontFace face) in DigestTool.Faces(testdata, extraFont))
        {
            if (name is "NotoSans-Subset-Regular.ttf" || name == (extraFont is null ? "" : Path.GetFileName(extraFont)))
            {
                latin.Add((name, face));
            }
        }

        var items = new string[Count];
        for (int i = 0; i < Count; i++)
        {
            items[i] = "Item number " + i.ToString(CultureInfo.InvariantCulture);
        }

        // A mixed-script paragraph set: Latin, Arabic and Devanagari lines, each shaped with its own face.
        var paragraphs = new List<(string Text, FontFace Face, bool Rtl)>();
        for (int i = 0; i < 200; i++)
        {
            paragraphs.Add((Data.Paragraph(["the", "quick", "brown", "fox", "office", "AVATAR", "typography", i.ToString(CultureInfo.InvariantCulture)], 40 + (i % 20)), Data.Latin, false));
            paragraphs.Add((Data.Paragraph(["\u0628\u0633\u0645", "\u0627\u0644\u0644\u0647", "\u0643\u062A\u0627\u0628", "\u0645\u062F\u0631\u0633\u0629"], 40 + (i % 20)), Data.Arabic, true));
            paragraphs.Add((Data.Paragraph(["\u0915\u093F\u0924\u093E\u092C", "\u0915\u094D\u0937\u0924\u094D\u0930", "\u0930\u094D\u0915", "\u0938\u0902\u0938\u094D\u0915\u0943\u0924"], 40 + (i % 20)), Data.Devanagari, false));
        }

        var run = new ShapedRun();
        Console.WriteLine($"cpu={Environment.ProcessorCount} load={File.ReadAllText("/proc/loadavg").Trim()}");
        foreach ((string name, FontFace face) in latin)
        {
            for (int rep = 0; rep < 5; rep++)
            {
                long a0 = GC.GetAllocatedBytesForCurrentThread();
                var sw = Stopwatch.StartNew();
                long glyphs = 0;
                foreach (string s in items)
                {
                    TextShaping.ShapeRun(s, face, run);
                    glyphs += run.GlyphCount;
                }

                sw.Stop();
                long a1 = GC.GetAllocatedBytesForCurrentThread();
                Console.WriteLine($"distinct20000 {name} rep{rep}: {sw.Elapsed.TotalMilliseconds:0.0} ms ({sw.Elapsed.TotalMilliseconds * 1000 / Count:0.00} us/string) alloc/call={(a1 - a0) / Count} B glyphs={glyphs}");
            }

            long b0 = GC.GetAllocatedBytesForCurrentThread();
            foreach (string s in items.AsSpan(0, 2000))
            {
                TextShaping.ShapeRun(s, face);
            }

            Console.WriteLine($"list-API alloc/call={(GC.GetAllocatedBytesForCurrentThread() - b0) / 2000} B");
        }

        for (int rep = 0; rep < 5; rep++)
        {
            long a0 = GC.GetAllocatedBytesForCurrentThread();
            var sw = Stopwatch.StartNew();
            foreach ((string text, FontFace face, bool rtl) in paragraphs)
            {
                TextShaping.ShapeRun(text, face, run, rtl);
            }

            sw.Stop();
            Console.WriteLine($"mixed600 rep{rep}: {sw.Elapsed.TotalMilliseconds:0.0} ms alloc/call={(GC.GetAllocatedBytesForCurrentThread() - a0) / paragraphs.Count} B");
        }

        return 0;
    }
}
