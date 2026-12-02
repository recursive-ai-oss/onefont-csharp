using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OneFont.Fuzz;

/// <summary>
/// Hostile fonts through the subsetter and the web font writers.
///
/// Input layout: byte 0 holds flags (bit 0: keep the character map) and a pick among the committed fonts (high four bits); byte 1 the number
/// of glyph picks (taken modulo 33), each two bytes (a glyph number, reduced modulo the glyph count; the low bit of the next byte maps a
/// code point to it, bit 1 starts a two-code-point sequence); then optionally the font. Only <see cref="FontFormatException"/> and
/// <see cref="NotSupportedException"/> may escape a library call, and whatever the subsetter writes must load again with the glyphs it kept.
/// </summary>
internal static class SubsetTarget
{
    private static readonly Lazy<(string Name, byte[] Data)[]> Fonts = new(() =>
    {
        string dir = Environment.GetEnvironmentVariable("ONEFONT_FUZZ_FONTS") ?? Path.Combine(AppContext.BaseDirectory, "fonts");
        return [.. Directory.EnumerateFiles(dir).Where(f => f.EndsWith(".ttf", StringComparison.Ordinal) || f.EndsWith(".otf", StringComparison.Ordinal)).OrderBy(f => f, StringComparer.Ordinal).Select(f => (Path.GetFileName(f), File.ReadAllBytes(f)))];
    });

    public static void Run(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
        {
            return;
        }

        int flags = data[0];
        int picks = data[1] % 33;
        int at = 2;
        var list = new List<(int Glyph, int Kind)>();
        for (int i = 0; i < picks && at + 3 <= data.Length; i++, at += 3)
        {
            list.Add(((data[at] << 8) | data[at + 1], data[at + 2]));
        }

        byte[] bytes = at < data.Length ? data[at..].ToArray() : Fonts.Value[(flags >> 4) % Fonts.Value.Length].Data;
        FontFace face;
        try
        {
            face = FontFace.Load(bytes);
        }
        catch (FontFormatException)
        {
            return;
        }

        if (face.GlyphCount == 0)
        {
            return;
        }

        var s = new FontSubsetter(face) { KeepCharacterMap = (flags & 1) != 0 };
        var kept = new List<int>();
        int cp = 0x41;
        foreach ((int g, int kind) in list)
        {
            int glyph = g % face.GlyphCount;
            kept.Add(glyph);
            if ((kind & 2) != 0)
            {
                s.MapSequence([cp, cp + 1], Math.Max(1, glyph));
                cp += 2;
            }
            else if ((kind & 1) != 0)
            {
                s.Map(cp++, glyph);
            }
            else
            {
                s.AddGlyph(glyph);
            }
        }

        byte[] result;
        try
        {
            result = s.Build();
        }
        catch (FontFormatException)
        {
            return;
        }
        catch (NotSupportedException)
        {
            return;
        }

        FontFace sub = FontFace.Load(result);
        foreach (int g in kept)
        {
            int id = s.GetSubsetGlyphId(g);
            if (id < 0 || id >= sub.GlyphCount)
            {
                throw new InvalidOperationException("A kept glyph has no place in the subset.");
            }
        }

        _ = WebFont.ToWoff(result);
    }

    public static int WriteSeeds(string outDir, string fontDir)
    {
        Directory.CreateDirectory(outDir);
        Environment.SetEnvironmentVariable("ONEFONT_FUZZ_FONTS", fontDir);
        (string Name, byte[] Data)[] fonts = Fonts.Value;
        int n = 0;
        for (int f = 0; f < fonts.Length; f++)
        {
            byte[] head = [(byte)((f << 4) | (f % 2)), 6, 0, 3, 1, 0, 9, 1, 0, 20, 2, 0, 21, 0, 0, 40, 1, 0, 41, 3];
            File.WriteAllBytes(Path.Combine(outDir, $"seed-pick-{f:D2}"), head);
            n++;
            if (fonts[f].Data.Length < 120_000)
            {
                File.WriteAllBytes(Path.Combine(outDir, $"seed-font-{f:D2}"), [.. head, .. fonts[f].Data]);
                n++;
            }
        }

        Console.WriteLine($"{n} seeds");
        return 0;
    }
}
