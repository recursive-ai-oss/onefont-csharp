using System.Collections.ObjectModel;

namespace OneFont;

/// <summary>
/// A value for one variation axis of a variable font, in the axis's own (user-space) units: 700 for the <c>wght</c> axis, 75 for <c>wdth</c>,
/// the point size for <c>opsz</c>. Pass them to <see cref="FontFace.WithVariations(ReadOnlySpan{FontVariation})"/>.
/// </summary>
/// <remarks>
/// The factory methods give the registered axes the numbers CSS uses, so a renderer maps its properties one to one:
/// <c>font-weight</c> to <see cref="Weight"/>, <c>font-stretch</c> (as a percentage) to <see cref="Width"/>, <c>font-style: italic</c> to
/// <see cref="Italic"/>, <c>font-style: oblique &lt;angle&gt;</c> to <see cref="Slant"/>, <c>font-optical-sizing: auto</c> to
/// <see cref="OpticalSize"/> with the font size in CSS pixels, and each pair of <c>font-variation-settings</c> to the constructor.
/// </remarks>
/// <param name="Tag">The four-character axis tag, such as <c>"wght"</c>. Tags are case-sensitive; a tag the font has no axis for is ignored when applied.</param>
/// <param name="Value">The user-space value. It is clamped to the axis's range when applied; a value that is not a finite number is ignored.</param>
public readonly record struct FontVariation(string Tag, float Value)
{
    /// <summary>The weight axis (<c>wght</c>): 400 regular, 700 bold, as in CSS <c>font-weight</c>.</summary>
    /// <param name="weight">The weight, 1 to 1000.</param>
    /// <returns>The variation.</returns>
    public static FontVariation Weight(float weight) => new("wght", weight);

    /// <summary>The width axis (<c>wdth</c>): 100 normal, as the percentage in CSS <c>font-stretch</c>.</summary>
    /// <param name="percent">The width as a percentage of normal.</param>
    /// <returns>The variation.</returns>
    public static FontVariation Width(float percent) => new("wdth", percent);

    /// <summary>The italic axis (<c>ital</c>): 0 upright, 1 italic.</summary>
    /// <param name="italic">0 to 1.</param>
    /// <returns>The variation.</returns>
    public static FontVariation Italic(float italic = 1) => new("ital", italic);

    /// <summary>The slant axis (<c>slnt</c>), from an oblique angle as CSS writes it: a positive CSS angle leans the text right, which the axis stores as a negative number.</summary>
    /// <param name="obliqueAngleDegrees">The CSS oblique angle in degrees.</param>
    /// <returns>The variation.</returns>
    public static FontVariation Slant(float obliqueAngleDegrees) => new("slnt", -obliqueAngleDegrees);

    /// <summary>The optical size axis (<c>opsz</c>). With CSS <c>font-optical-sizing: auto</c> the value is the font size in CSS pixels.</summary>
    /// <param name="size">The size, in the units the font's axis uses (points or CSS pixels; CSS says pixels).</param>
    /// <returns>The variation.</returns>
    public static FontVariation OpticalSize(float size) => new("opsz", size);
}

/// <summary>One variation axis of a variable font (<c>fvar</c>).</summary>
public sealed class FontAxis
{
    internal FontAxis(string tag, string? name, float minimum, float defaultValue, float maximum, bool isHidden)
    {
        Tag = tag;
        Name = name;
        Minimum = minimum;
        Default = defaultValue;
        Maximum = maximum;
        IsHidden = isHidden;
    }

    /// <summary>Gets the four-character axis tag.</summary>
    public string Tag { get; }

    /// <summary>Gets the axis's name from the <c>name</c> table, or <see langword="null"/> when the font gives none.</summary>
    public string? Name { get; }

    /// <summary>Gets the smallest user-space value.</summary>
    public float Minimum { get; }

    /// <summary>Gets the user-space value of the default instance.</summary>
    public float Default { get; }

    /// <summary>Gets the largest user-space value.</summary>
    public float Maximum { get; }

    /// <summary>Gets whether the font asks user interfaces not to offer the axis.</summary>
    public bool IsHidden { get; }
}

/// <summary>A named instance of a variable font: a name such as <c>Bold</c> with one value per axis.</summary>
public sealed class FontNamedInstance
{
    internal FontNamedInstance(string name, string? postScriptName, IReadOnlyList<FontVariation> coordinates)
    {
        Name = name;
        PostScriptName = postScriptName;
        Coordinates = coordinates;
    }

    /// <summary>Gets the instance's name (its subfamily name), or <c>Instance N</c> when the font names none.</summary>
    public string Name { get; }

    /// <summary>Gets the instance's PostScript name, or <see langword="null"/> when the font gives none.</summary>
    public string? PostScriptName { get; }

    /// <summary>Gets one value for every axis of the font, in axis order.</summary>
    public IReadOnlyList<FontVariation> Coordinates { get; }

    internal static ReadOnlyCollection<FontVariation> Wrap(FontVariation[] values) => new(values);
}
