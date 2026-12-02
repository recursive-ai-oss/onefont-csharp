using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using OneFont;

// Writes fonts built and subset by OneFont, in raw, WOFF and WOFF2 form, plus cases.json: for each text a page will show, the outlines OneFont
// itself reads back for it, positioned in pixels. check.py loads the fonts in a browser and compares what is drawn with these outlines.
//
// usage: WebFontCheck <testdata/fonts directory> <output directory>
if (args.Length != 2)
{
    Console.Error.WriteLine("usage: WebFontCheck <font directory> <output directory>");
    return 2;
}

string fontDir = args[0];
string outDir = args[1];
Directory.CreateDirectory(outDir);
const double Size = 64;

var fonts = new Dictionary<string, (byte[] Bytes, string Ext)>();
var references = new Dictionary<string, (byte[] Bytes, string Ext)>();
var cases = new List<Case>();

// 1. A built font: boxes and curves, a ligature, a supplementary code point, vertical metrics.
{
    var fb = new FontBuilder(1000) { FamilyName = "Built", Ascent = 880, Descent = -120 };
    int a = fb.AddGlyph(Box(50, 0, 450, 700), 500);
    int b = fb.AddGlyph(Blob(), 700);
    int space = fb.AddGlyph(null, 250);
    int f = fb.AddGlyph(Box(20, 0, 220, 700), 300);
    int i = fb.AddGlyph(Box(20, 0, 120, 600), 250);
    int lig = fb.AddGlyph(Box(30, 0, 1030, 400), 1100);
    int face = fb.AddGlyph(Blob(), 900);
    fb.Map('a', a);
    fb.Map('b', b);
    fb.Map(' ', space);
    fb.Map('f', f);
    fb.Map('i', i);
    fb.Map(0x1F600, face);
    fb.MapSequence(['f', 'f', 'i'], lig);
    fb.SetVerticalMetrics(a, 1000, 880);
    fb.SetVerticalMetrics(b, 900, 880);
    fonts["built"] = (fb.Build(), "otf");
    cases.Add(new Case("built-ab", "built", "ab ab", "", true));
    cases.Add(new Case("built-ligature", "built", "ffi", "", true));
    cases.Add(new Case("built-ligature-off", "built", "ffi", "font-variant-ligatures:none", true));
    cases.Add(new Case("built-ligature-spaced", "built", "ffi", "letter-spacing:40px;font-variant-ligatures:none", false) { Components = 1 });
    cases.Add(new Case("built-two-f", "built", "ff", "", true));
    cases.Add(new Case("built-supplementary", "built", "\U0001F600a", "", true));
    cases.Add(new Case("built-vertical", "built", "ab", "writing-mode:vertical-rl;text-orientation:upright", false) { VerticalHeight = (1000 + 900) / 1000.0 * Size });
}

// 2. A TrueType subset with its own character map, a sequence and a composite glyph (the accented e).
{
    FontFace src = FontFace.Load(File.ReadAllBytes(Path.Combine(fontDir, "NotoSans-Subset-Regular.ttf")));
    var s = new FontSubsetter(src);
    foreach (char c in "Hello, World é")
    {
        s.Map(c, src.GetGlyphIndex(c));
    }

    s.Map('Q', src.GetGlyphIndex('x'));
    s.MapSequence(['W', 'r'], src.GetGlyphIndex('A'));
    fonts["subset-tt"] = (s.Build(), "ttf");
    references["subset-tt"] = (File.ReadAllBytes(Path.Combine(fontDir, "NotoSans-Subset-Regular.ttf")), "ttf");

    // Each case with a reference is also drawn in the source font (showing RefText); the two must look the same, hinting and all.
    cases.Add(new Case("subset-tt-text", "subset-tt", "Hello, World é", "", true) { RefText = "Hello, World é" });
    cases.Add(new Case("subset-tt-remap", "subset-tt", "Q", "", true) { RefText = "x" });
    cases.Add(new Case("subset-tt-sequence", "subset-tt", "Wr", "", true) { RefText = "A" });
    cases.Add(new Case("subset-tt-sequence-spaced", "subset-tt", "Wro", "letter-spacing:30px;font-variant-ligatures:none", false) { Components = 2 });
}

// 3. An OpenType-CFF subset.
{
    FontFace src = FontFace.Load(File.ReadAllBytes(Path.Combine(fontDir, "NotoSansCJK-Subset.otf")));
    var s = new FontSubsetter(src);
    var text = new StringBuilder();
    for (int cp = 0x3000; cp < 0xA000 && text.Length < 6; cp++)
    {
        int g = src.GetGlyphIndex(cp);
        if (g != 0 && !src.GetOutline(g).IsEmpty)
        {
            s.Map(cp, g);
            text.Append(char.ConvertFromUtf32(cp));
        }
    }

    fonts["subset-cff"] = (s.Build(), "otf");
    references["subset-cff"] = (File.ReadAllBytes(Path.Combine(fontDir, "NotoSansCJK-Subset.otf")), "otf");
    cases.Add(new Case("subset-cff-text", "subset-cff", text.ToString(), "", true) { RefText = text.ToString() });
}

foreach ((string name, (byte[] bytes, string ext)) in fonts)
{
    File.WriteAllBytes(Path.Combine(outDir, name + "." + ext), bytes);
    File.WriteAllBytes(Path.Combine(outDir, name + ".woff"), WebFont.ToWoff(bytes));
    File.WriteAllBytes(Path.Combine(outDir, name + ".woff2"), WebFont.ToWoff2(bytes));
}

foreach ((string name, (byte[] bytes, string ext)) in references)
{
    File.WriteAllBytes(Path.Combine(outDir, "ref-" + name + "." + ext), bytes);
}

using (var fs = File.Create(Path.Combine(outDir, "cases.json")))
using (var w = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true }))
{
    w.WriteStartObject();
    w.WriteNumber("size", Size);
    w.WriteStartObject("fonts");
    foreach ((string name, (byte[] _, string ext)) in fonts)
    {
        w.WriteString(name, ext);
    }

    w.WriteEndObject();
    w.WriteStartObject("references");
    foreach ((string name, (byte[] _, string ext)) in references)
    {
        w.WriteString(name, ext);
    }

    w.WriteEndObject();
    w.WriteStartArray("cases");
    foreach (Case c in cases)
    {
        FontFace face = FontFace.Load(fonts[c.Font].Bytes);
        w.WriteStartObject();
        w.WriteString("id", c.Id);
        w.WriteString("font", c.Font);
        w.WriteString("text", c.Text);
        w.WriteString("css", c.Css);
        w.WriteBoolean("pixels", c.Pixels);
        if (c.RefText is not null)
        {
            w.WriteString("refText", c.RefText);
        }

        if (c.Components is int n)
        {
            w.WriteNumber("components", n);
        }

        if (c.VerticalHeight is double vh)
        {
            w.WriteNumber("verticalHeight", vh);
        }

        w.WriteStartArray("polygons");
        if (c.Pixels)
        {
            double x = 0;
            double scale = Size / face.UnitsPerEm;
            foreach (ShapedCluster cl in TextShaping.ShapeRun(c.Text, face))
            {
                foreach (ShapedGlyph g in cl.Glyphs)
                {
                    var flat = new Flattener(x + (g.XOffset * scale), -g.YOffset * scale, scale);
                    face.GetOutline(g.GlyphId).Write(flat);
                    foreach (List<(double X, double Y)> poly in flat.Polygons)
                    {
                        w.WriteStartArray();
                        foreach ((double px, double py) in poly)
                        {
                            w.WriteStartArray();
                            w.WriteNumberValue(Math.Round(px, 3));
                            w.WriteNumberValue(Math.Round(py, 3));
                            w.WriteEndArray();
                        }

                        w.WriteEndArray();
                    }

                    x += g.XAdvance * scale;
                }
            }

            w.WriteEndArray();
            w.WriteNumber("width", Math.Round(x, 3));
        }
        else
        {
            w.WriteEndArray();
        }

        w.WriteEndObject();
    }

    w.WriteEndArray();
    w.WriteEndObject();
}

Console.WriteLine($"wrote {fonts.Count} fonts and {cases.Count} cases to {outDir}");
return 0;

static GlyphOutline Box(float x0, float y0, float x1, float y1)
{
    var b = new GlyphOutlineBuilder();
    b.MoveTo(x0, y0);
    b.LineTo(x1, y0);
    b.LineTo(x1, y1);
    b.LineTo(x0, y1);
    b.Close();
    return b.ToOutline();
}

static GlyphOutline Blob()
{
    var b = new GlyphOutlineBuilder();
    b.MoveTo(100, 0);
    b.CubicTo(250, 0, 600, 300, 600, 400);
    b.QuadTo(600, 700, 100, 700);
    b.Close();
    b.MoveTo(200, 100);
    b.LineTo(300, 100);
    b.LineTo(300, 200);
    b.Close();
    return b.ToOutline();
}

internal sealed record Case(string Id, string Font, string Text, string Css, bool Pixels)
{
    public int? Components { get; init; }

    public string? RefText { get; init; }

    public double? VerticalHeight { get; init; }
}

internal sealed class Flattener(double ox, double oy, double scale) : IOutlineSink
{
    private List<(double X, double Y)>? _cur;
    private double _x, _y;

    public List<List<(double X, double Y)>> Polygons { get; } = [];

    private (double, double) P(float x, float y) => (ox + (x * scale), oy - (y * scale));

    public void MoveTo(float x, float y)
    {
        Close();
        (double px, double py) = P(x, y);
        _cur = [(px, py)];
        _x = x;
        _y = y;
    }

    public void LineTo(float x, float y)
    {
        _cur?.Add(P(x, y));
        _x = x;
        _y = y;
    }

    public void QuadTo(float cx, float cy, float x, float y)
    {
        for (int i = 1; i <= 16; i++)
        {
            double t = i / 16.0, u = 1 - t;
            _cur?.Add(P((float)((u * u * _x) + (2 * u * t * cx) + (t * t * x)), (float)((u * u * _y) + (2 * u * t * cy) + (t * t * y))));
        }

        _x = x;
        _y = y;
    }

    public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y)
    {
        for (int i = 1; i <= 16; i++)
        {
            double t = i / 16.0, u = 1 - t;
            _cur?.Add(P((float)((u * u * u * _x) + (3 * u * u * t * c1x) + (3 * u * t * t * c2x) + (t * t * t * x)), (float)((u * u * u * _y) + (3 * u * u * t * c1y) + (3 * u * t * t * c2y) + (t * t * t * y))));
        }

        _x = x;
        _y = y;
    }

    public void Close()
    {
        if (_cur is { Count: > 1 })
        {
            Polygons.Add(_cur);
        }

        _cur = null;
    }
}
