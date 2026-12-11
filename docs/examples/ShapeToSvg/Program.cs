using System;
using System.IO;
using System.Globalization;
using System.Numerics;
using System.Text;
using OneFont;

// Shapes two lines with OneFont and writes the glyph outlines as an SVG: Devanagari, where conjuncts and vowel signs reorder and
// join, and Arabic, right to left and connected. No drawing library is involved: the outlines come out of the font file as paths.
// usage: ShapeToSvg <NotoSansDevanagari.ttf> <NotoSansArabic.ttf> <out.svg>

const float Size = 64;

(string Text, string Font, bool Rtl)[] lines =
[
    ("क्षि  ज्ञ  र्कि  द्य  श्रीमान्", args[0], false),
    ("\u0627\u0644\u0633\u0644\u0627\u0645 \u0639\u0644\u064A\u0643\u0645", args[1], true),
];

var svg = new StringBuilder();
float y = 0;
foreach ((string text, string fontPath, bool rtl) in lines)
{
    FontFace face = FontFace.Load(File.ReadAllBytes(fontPath));
    float scale = Size / face.UnitsPerEm;
    y += face.Metrics.LineHeight * scale;

    ShapedCluster[] clusters = [.. TextShaping.ShapeRun(text, face, rightToLeft: rtl)];
    if (rtl)
    {
        // A right-to-left run is shaped in logical order; reverse it to get the display order.
        Array.Reverse(clusters);
    }

    float pen = 8;
    var path = new PathSink();
    foreach (ShapedCluster cluster in clusters)
    {
        ShapedGlyph[] glyphs = [.. cluster.Glyphs];
        if (rtl)
        {
            Array.Reverse(glyphs);
        }

        foreach (ShapedGlyph g in glyphs)
        {
            // Font units, y up -> pixels, y down, at the glyph's pen position.
            var m = Matrix3x2.CreateScale(scale, -scale) * Matrix3x2.CreateTranslation(pen + (g.XOffset * scale), y - (g.YOffset * scale));
            face.GetOutline(g.GlyphId).Write(path, m);
            pen += g.XAdvance * scale;
        }
    }

    svg.Append(CultureInfo.InvariantCulture, $"<path d=\"{path}\"/>\n");
    y -= face.Metrics.Descender * scale;
}

string doc = string.Create(CultureInfo.InvariantCulture,
    $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"640\" height=\"{y + 8:0}\" viewBox=\"0 0 640 {y + 8:0}\">\n<rect width=\"100%\" height=\"100%\" fill=\"#fff\"/>\n<g fill=\"#111\">\n{svg}</g>\n</svg>\n");
File.WriteAllText(args[2], doc);

sealed class PathSink : IOutlineSink
{
    private readonly StringBuilder _d = new();

    public void MoveTo(float x, float y) => _d.Append(CultureInfo.InvariantCulture, $"M{x:0.##} {y:0.##}");

    public void LineTo(float x, float y) => _d.Append(CultureInfo.InvariantCulture, $"L{x:0.##} {y:0.##}");

    public void QuadTo(float cx, float cy, float x, float y) => _d.Append(CultureInfo.InvariantCulture, $"Q{cx:0.##} {cy:0.##} {x:0.##} {y:0.##}");

    public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y) =>
        _d.Append(CultureInfo.InvariantCulture, $"C{c1x:0.##} {c1y:0.##} {c2x:0.##} {c2y:0.##} {x:0.##} {y:0.##}");

    public void Close() => _d.Append('Z');

    public override string ToString() => _d.ToString();
}
