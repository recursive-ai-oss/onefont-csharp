using System.Globalization;
using System.Security.Cryptography;

namespace OneFont.Benchmarks;

/// <summary>
/// One line per (font, options) with a hash of every shaped result over a text corpus, through both overloads of <c>ShapeRun</c>.
/// Two builds of the library shaped the same if their lines are equal. Shared by the benchmark tool and the tests.
/// </summary>
internal static class DigestTool
{
    internal static List<(string Name, FontFace Face)> Faces(string testdata, string? extraFont)
    {
        var list = new List<(string, FontFace)>();
        foreach (string dir in new[] { "fonts", "fonts/variable", "synthetic", "fuzz", "nastaliq" })
        {
            string d = Path.Combine(testdata, dir);
            if (!Directory.Exists(d))
            {
                continue;
            }

            foreach (string f in Directory.GetFiles(d).Order(StringComparer.Ordinal))
            {
                if (f.EndsWith(".ttf", StringComparison.Ordinal) || f.EndsWith(".otf", StringComparison.Ordinal) || f.EndsWith(".ttc", StringComparison.Ordinal))
                {
                    try
                    {
                        FontFace face = FontFace.Load(File.ReadAllBytes(f));
                        string name = Path.GetFileName(f);
                        list.Add((name, face));
                        if (face.Axes.Count > 0)
                        {
                            FontAxis a = face.Axes[0];
                            list.Add((name + "@" + a.Tag + "=max", face.WithVariations(new FontVariation(a.Tag, a.Maximum))));
                        }
                    }
                    catch (FontFormatException)
                    {
                    }
                }
            }
        }

        if (extraFont is not null)
        {
            list.Add((Path.GetFileName(extraFont), FontFace.Load(File.ReadAllBytes(extraFont))));
        }

        return list;
    }

    private static List<string> Corpus(string testdata)
    {
        var texts = new List<string>
        {
            "", " ", "a", "Item number 1", "Item number 19999", "Hello, world", "AVATAR To Ty Wa", "office affine waffle fi fl ffi ffl", "1,234.56 \u00D7 7 \u2014 x", "Caf\u00E9 na\u00EFve \u0130stanbul",
            "e\u0301 a\u0308\u0323 \u0041\u030A", "\u0627\u0644\u0633\u0644\u0627\u0645 \u0639\u0644\u064A\u0643\u0645", "\u0628\u0633\u0645 \u0627\u0644\u0644\u0647 \u0627\u0644\u0631\u062D\u0645\u0646", "abc \u05E9\u05DC\u05D5\u05DD def",
            "\u0915\u093F\u0924\u093E\u092C \u0915\u094D\u0937\u0924\u094D\u0930 \u0930\u094D\u0915", "\u0E2A\u0E27\u0E31\u0E2A\u0E14\u0E35\u0E04\u0E23\u0e31\u0e1a", "\u65E5\u672C\u8A9E\u306E\u30C6\u30AD\u30B9\u30C8 \u4E2D\u6587\u6C49\u5B57 \uD55C\uAD6D\uC5B4",
            "\uD83D\uDC68\u200D\uD83D\uDC69\u200D\uD83D\uDC67 \uD83D\uDE00 \u2764\uFE0F", "a\u200Db\u200Cc", "lone \uD800 surrogate", "\u0000\u0001\t\n", "\u0627\u0644\u0633\u0644\u0627\u0645 \u0639\u0644\u06CC\u06A9\u0645 \u06A9\u062A\u0627\u0628 \u067E\u0627\u06A9\u0633\u062A\u0627\u0646", "Latin \u0416\u0438\u0432\u043E\u0442 \u0395\u03BB\u03BB\u03B7\u03BD\u03B9\u03BA\u03AC",
        };
        for (int i = 0; i < 40; i++)
        {
            texts.Add($"Row {i * 37} of {i * 101 % 977} \u2013 {(char)('A' + (i % 26))}{(char)('a' + ((i * 7) % 26))}{(char)('a' + ((i * 3) % 26))} {i * 13.5:0.00}");
        }

        string complex = Path.Combine(testdata, "complex");
        if (Directory.Exists(complex))
        {
            foreach (string f in Directory.GetFiles(complex, "*.txt").Order(StringComparer.Ordinal))
            {
                foreach (string line in File.ReadAllLines(f))
                {
                    if (line.Length > 0 && line[0] != '#')
                    {
                        texts.Add(System.Text.RegularExpressions.Regex.Replace(line, @"\\u([0-9A-Fa-f]{4})", m => ((char)int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString()));
                    }
                }
            }
        }

        return texts;
    }

    public static List<string> Lines(string testdata, string? extraFont)
    {
        var lines = new List<string>();
        List<string> texts = Corpus(testdata);
        var variants = new (string Name, bool Rtl, Func<ShapingOptions?> Options)[]
        {
            ("default", false, () => null),
            ("rtl", true, () => null),
            ("tr", false, () => new ShapingOptions { Language = "tr" }),
            ("noliga", false, () => { var o = new ShapingOptions(); o.Features.Add(FontFeature.Off("liga")); o.Features.Add(FontFeature.On("smcp")); return o; }),
            ("nokern", false, () => new ShapingOptions { Kerning = KerningMode.None }),
            ("vertical", false, () => new ShapingOptions { Vertical = true }),
        };
        var run = new ShapedRun();
        foreach ((string name, FontFace face) in Faces(testdata, extraFont))
        {
            foreach ((string vname, bool rtl, Func<ShapingOptions?> make) in variants)
            {
                ShapingOptions? options = make();
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var bytes = new List<byte>();
                int failures = 0;
                foreach (string t in texts)
                {
                    bytes.Clear();
                    try
                    {
                        IReadOnlyList<ShapedCluster> list = TextShaping.ShapeRun(t, face, rtl, options);
                        TextShaping.ShapeRun(t, face, run, rtl, options);
                        Add(bytes, t.Length);
                        Add(bytes, list.Count);
                        foreach (ShapedCluster c in list)
                        {
                            Add(bytes, c.Start);
                            Add(bytes, c.Length);
                            Add(bytes, c.FaceIndex);
                            Add(bytes, c.Advance);
                            Add(bytes, c.YAdvance);
                            Add(bytes, c.HasMissingGlyph ? 1 : 0);
                            foreach (ShapedGlyph g in c.Glyphs)
                            {
                                Add(bytes, g.GlyphId);
                                Add(bytes, g.XAdvance);
                                Add(bytes, g.XOffset);
                                Add(bytes, g.YOffset);
                                Add(bytes, g.YAdvance);
                            }
                        }

                        Add(bytes, run.ClusterCount);
                        Add(bytes, run.GlyphCount);
                        foreach (ShapedGlyphOrigin o in run.Origins)
                        {
                            Add(bytes, o.CodePoint);
                            Add(bytes, o.Cluster);
                            Add(bytes, o.ShaperIndex);
                        }

                        foreach (ShapedGlyph g in run.Glyphs)
                        {
                            Add(bytes, g.GlyphId);
                            Add(bytes, g.XAdvance);
                            Add(bytes, g.XOffset);
                            Add(bytes, g.YOffset);
                        }
                    }
                    catch (FontFormatException)
                    {
                        failures++;
                        bytes.Clear();
                        Add(bytes, -1);
                    }

                    sha.AppendData(bytes.ToArray());
                }

                lines.Add($"{name} {vname} {Convert.ToHexString(sha.GetHashAndReset())[..16]} texts={texts.Count} failures={failures}");
            }
        }

        return lines;
    }

    private static void Add(List<byte> bytes, int v) => bytes.AddRange(BitConverter.GetBytes(v));
}
