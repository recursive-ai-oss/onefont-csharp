using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OneFont.Fuzz;

/// <summary>
/// Hostile variable fonts: <c>fvar</c>, <c>avar</c>, <c>gvar</c>, <c>HVAR</c>, <c>MVAR</c>, the GDEF variation store, FeatureVariations and
/// CFF2 read at arbitrary axis values.
///
/// Input layout: byte 0 holds the number of axis settings (low four bits, taken modulo 7) and a pick among the committed variable fonts
/// (high four bits); each setting is three bytes (a tag pick, then a signed 16-bit value in sixteenths); then optionally the font.
/// Only <see cref="FontFormatException"/> may escape a library call; a non-finite outline or coordinate is a finding.
/// </summary>
internal static class VariationTarget
{
    private static readonly string[] Tags = ["wght", "wdth", "opsz", "ital", "slnt", "GRAD", "XXXX"];

    private static readonly Lazy<(string Name, byte[] Data)[]> Fonts = new(() =>
    {
        string dir = Path.Combine(Environment.GetEnvironmentVariable("ONEFONT_FUZZ_FONTS") ?? Path.Combine(AppContext.BaseDirectory, "fonts"), "variable");
        return [.. Directory.EnumerateFiles(dir).Where(f => !f.EndsWith(".txt", StringComparison.Ordinal)).OrderBy(f => f, StringComparer.Ordinal).Select(f => (Path.GetFileName(f), File.ReadAllBytes(f)))];
    });

    public static void Run(ReadOnlySpan<byte> data)
    {
        if (data.Length < 1)
        {
            return;
        }

        int count = (data[0] & 0x0F) % 7;
        int pick = data[0] >> 4;
        int at = 1;
        var settings = new List<FontVariation>();
        for (int i = 0; i < count && at + 3 <= data.Length; i++, at += 3)
        {
            short v = (short)((data[at + 1] << 8) | data[at + 2]);
            settings.Add(new FontVariation(Tags[data[at] % Tags.Length], v / 16f));
        }

        byte[] bytes = at < data.Length ? data[at..].ToArray() : Fonts.Value[pick % Fonts.Value.Length].Data;
        FontFace face;
        try
        {
            face = FontFace.Load(bytes);
        }
        catch (FontFormatException)
        {
            return;
        }

        _ = face.Axes;
        _ = face.NamedInstances;
        var faces = new List<FontFace> { face, face.WithVariations(settings.ToArray()) };
        if (face.NamedInstances.Count > 0)
        {
            faces.Add(face.WithNamedInstance(pick % face.NamedInstances.Count));
        }

        foreach (FontFace f in faces)
        {
            foreach (float c in f.GetNormalizedCoordinates())
            {
                if (!float.IsFinite(c) || c < -1 || c > 1)
                {
                    throw new InvalidOperationException("A normalized coordinate is outside -1 to 1.");
                }
            }

            int glyphs = Math.Min(f.GlyphCount, 300);
            for (int g = 0; g < glyphs; g++)
            {
                f.GetAdvance(g);
                f.GetLeftSideBearing(g);
                f.GetVerticalAdvance(g);
                f.GetVerticalOriginX(g);
                f.GetVerticalOriginY(g);
                try
                {
                    f.GetOutline(g).Write(new FiniteSink());
                    ShapeTarget.CheckInk(f, g);
                }
                catch (FontFormatException)
                {
                }
            }

            _ = f.Metrics.LineHeight;
            try
            {
                TextShaping.ShapeRun("AVAWay Toy fi 0123 \u00c0\u00c9", f);
                TextShaping.ShapeRun("AV \u65e5\u672c\u8a9e\u3042\u3002", f, false, new ShapingOptions { Vertical = true });
            }
            catch (FontFormatException)
            {
            }
        }
    }

    public static int WriteSeeds(string outDir, string fontDir)
    {
        Directory.CreateDirectory(outDir);
        Environment.SetEnvironmentVariable("ONEFONT_FUZZ_FONTS", fontDir);
        int n = 0;
        (string Name, byte[] Data)[] fonts = Fonts.Value;
        for (int f = 0; f < fonts.Length; f++)
        {
            foreach (short w in new short[] { 700 * 16, 100 * 16, 20 * 16 })
            {
                byte[] input = [(byte)((f << 4) | 2), 0, (byte)(w >> 8), (byte)w, 2, 0x04, 0x00];
                File.WriteAllBytes(Path.Combine(outDir, $"seed-{f}-{w}"), input);
                n++;
            }

            if (fonts[f].Data.Length < 100_000)
            {
                File.WriteAllBytes(Path.Combine(outDir, $"seed-font-{f}"), [.. new byte[] { 2, 0, 0x2B, 0xC0, 1, 0x04, 0x00 }, .. fonts[f].Data]);
                n++;
            }
        }

        Console.WriteLine($"{n} seeds");
        return 0;
    }

    private sealed class FiniteSink : IOutlineSink
    {
        private static void Check(float a, float b)
        {
            if (!float.IsFinite(a) || !float.IsFinite(b))
            {
                throw new InvalidOperationException("An outline coordinate is not finite.");
            }
        }

        public void MoveTo(float x, float y) => Check(x, y);

        public void LineTo(float x, float y) => Check(x, y);

        public void QuadTo(float cx, float cy, float x, float y)
        {
            Check(cx, cy);
            Check(x, y);
        }

        public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y)
        {
            Check(c1x, c1y);
            Check(c2x, c2y);
            Check(x, y);
        }

        public void Close()
        {
        }
    }
}
