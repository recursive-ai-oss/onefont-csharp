using System.Collections.ObjectModel;
using OneFont.Fonts;

namespace OneFont;

/// <summary>
/// One face of a font file: TrueType (<c>glyf</c>) or OpenType with CFF or CFF2 outlines. A face gives metrics, the character map, advances and
/// outlines, and is what <see cref="TextShaping"/> shapes with. Faces are immutable and safe to use from several threads.
/// </summary>
/// <remarks>
/// A face reads the font's tables lazily from the byte array it was loaded from, so the array must not change while the face is in use.
/// Malformed data raises <see cref="FontFormatException"/> when it is read; layout tables (GSUB, GPOS, GDEF, <c>kern</c>) with an unusable
/// header are ignored and the font then shapes with plain advances. WOFF and WOFF2 fonts are not supported.
/// <para>
/// A variable font (TrueType or CFF2) loads at its default instance, exactly as before. <see cref="WithVariations(ReadOnlySpan{FontVariation})"/> and
/// <see cref="WithNamedInstance(int)"/> return another face over the same bytes whose outlines, advances, metrics and shaping come from the
/// chosen instance. Damaged variation tables are ignored (the font then behaves as if it were not variable) or, where they are read per
/// glyph, leave that glyph's values at the default.
/// </para>
/// </remarks>
public sealed class FontFace
{
    private readonly FontData _data;
    private FontMetrics? _metrics;

    private FontFace(FontData data)
    {
        _data = data;
    }

    internal FontData Data => _data;

    private ReadOnlyCollection<FontAxis>? _axes;
    private ReadOnlyCollection<FontNamedInstance>? _instances;

    /// <summary>Gets whether the font has variation axes (a usable <c>fvar</c> table). Both <c>glyf</c> and CFF2 outlines vary; see <see cref="WithVariations(ReadOnlySpan{FontVariation})"/>.</summary>
    public bool IsVariable => _data.Space is not null;

    /// <summary>Gets the variation axes, in the font's order; empty for a font that is not variable.</summary>
    public IReadOnlyList<FontAxis> Axes => _axes ??= BuildAxes();

    /// <summary>Gets the named instances the font declares; empty for a font that is not variable.</summary>
    public IReadOnlyList<FontNamedInstance> NamedInstances => _instances ??= BuildInstances();

    /// <summary>Gets the user-space value of every axis for this face (the defaults when no variations were set); empty for a font that is not variable.</summary>
    public IReadOnlyList<FontVariation> Variations
    {
        get
        {
            if (_data.Space is not { } space || _data.UserValues is not { } user)
            {
                return [];
            }

            var list = new FontVariation[user.Length];
            for (int i = 0; i < list.Length; i++)
            {
                list[i] = new FontVariation(TagString(space.Axes[i].Tag), user[i]);
            }

            return list;
        }
    }

    /// <summary>
    /// Gets the normalized coordinates of this face, one per axis, in -1 to 1 as OpenType defines them: the user value mapped around the
    /// axis's default, then through <c>avar</c>, rounded to the 2.14 grid the variation tables use. Empty at the default instance.
    /// This is the low-level view; most callers use <see cref="WithVariations(ReadOnlySpan{FontVariation})"/>.
    /// </summary>
    /// <returns>A copy of the coordinates.</returns>
    public float[] GetNormalizedCoordinates() => (float[])_data.Coordinates.Clone();

    /// <summary>
    /// Returns the face at the given axis values. Every axis starts at its default (earlier calls are not accumulated), then each value is
    /// set, so the result depends only on the arguments. Values are clamped to the axis's range, a later value for a tag wins, tags the
    /// font has no axis for and values that are not finite numbers are ignored. The result shares the font bytes and has its own caches.
    /// </summary>
    /// <param name="variations">The values to set.</param>
    /// <returns>The instance; this face itself when the font is not variable or the values give the default instance.</returns>
    /// <remarks>
    /// Outlines of <c>glyf</c> fonts (<c>gvar</c>), advances and bearings (<c>HVAR</c>, else the glyph phantom points), vertical metrics (<c>VVAR</c>), font-wide metrics
    /// (<c>MVAR</c>), GPOS value and anchor deltas (GDEF variation store) and GSUB/GPOS <c>FeatureVariations</c> all follow the instance.
    /// CFF2 outlines (<c>blend</c> and <c>vsindex</c>) vary too. Not applied: <c>avar</c> version 2 mappings, <c>cvar</c> and hinting, the <c>gvar</c> phantom points that move vertical metrics in a font without <c>VVAR</c>,
    /// variation indices in GDEF ligature carets, <c>STAT</c>, and <c>FeatureVariations</c> conditions other than axis ranges; see docs/shaping.md.
    /// </remarks>
    public FontFace WithVariations(params ReadOnlySpan<FontVariation> variations)
    {
        if (_data.Space is not { } space)
        {
            return this;
        }

        float[] user = new float[space.Axes.Length];
        for (int i = 0; i < user.Length; i++)
        {
            user[i] = space.Axes[i].Default;
        }

        foreach (FontVariation v in variations)
        {
            if (v.Tag is null || v.Tag.Length != 4 || !float.IsFinite(v.Value))
            {
                continue;
            }

            int axis = space.IndexOf(ParseTag(v.Tag));
            if (axis >= 0)
            {
                user[axis] = Math.Clamp(v.Value, space.Axes[axis].Minimum, space.Axes[axis].Maximum);
            }
        }

        return Derive(user);
    }

    /// <summary>Returns the face at the given axis values; see <see cref="WithVariations(ReadOnlySpan{FontVariation})"/>. Takes a dictionary of tag to value directly.</summary>
    /// <param name="variations">Axis tag and user-space value pairs.</param>
    /// <returns>The instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="variations"/> is <see langword="null"/>.</exception>
    public FontFace WithVariations(IEnumerable<KeyValuePair<string, float>> variations)
    {
        ArgumentNullException.ThrowIfNull(variations);
        var list = new List<FontVariation>();
        foreach (KeyValuePair<string, float> kv in variations)
        {
            list.Add(new FontVariation(kv.Key, kv.Value));
        }

        return WithVariations(list.ToArray());
    }

    /// <summary>Returns the face at one of the font's named instances.</summary>
    /// <param name="index">The index into <see cref="NamedInstances"/>.</param>
    /// <returns>The instance; this face itself when the instance is the default one.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is not an index of <see cref="NamedInstances"/>.</exception>
    public FontFace WithNamedInstance(int index)
    {
        InstanceRecord[] records = _data.Space?.Instances ?? [];
        if ((uint)index >= (uint)records.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(index), "The font has no named instance with this index.");
        }

        VariationSpace space = _data.Space!;
        float[] user = (float[])records[index].Coordinates.Clone();
        for (int i = 0; i < user.Length; i++)
        {
            user[i] = Math.Clamp(user[i], space.Axes[i].Minimum, space.Axes[i].Maximum);
        }

        return Derive(user);
    }

    /// <summary>Returns the face at the named instance with this name (compared ignoring case; the first match wins).</summary>
    /// <param name="name">The instance name, such as <c>Bold</c>.</param>
    /// <returns>The instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The font has no named instance with this name.</exception>
    public FontFace WithNamedInstance(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        IReadOnlyList<FontNamedInstance> all = NamedInstances;
        for (int i = 0; i < all.Count; i++)
        {
            if (string.Equals(all[i].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return WithNamedInstance(i);
            }
        }

        throw new ArgumentException("The font has no named instance with this name.", nameof(name));
    }

    private FontFace Derive(float[] user)
    {
        FontData next = _data.WithUserValues(user);
        return ReferenceEquals(next, _data) ? this : new FontFace(next);
    }

    private ReadOnlyCollection<FontAxis> BuildAxes()
    {
        if (_data.Space is not { } space)
        {
            return new ReadOnlyCollection<FontAxis>([]);
        }

        var list = new List<FontAxis>(space.Axes.Length);
        foreach (AxisRecord a in space.Axes)
        {
            list.Add(new FontAxis(TagString(a.Tag), a.Name, a.Minimum, a.Default, a.Maximum, a.IsHidden));
        }

        return list.AsReadOnly();
    }

    private ReadOnlyCollection<FontNamedInstance> BuildInstances()
    {
        if (_data.Space is not { } space)
        {
            return new ReadOnlyCollection<FontNamedInstance>([]);
        }

        var list = new List<FontNamedInstance>(space.Instances.Length);
        for (int i = 0; i < space.Instances.Length; i++)
        {
            InstanceRecord r = space.Instances[i];
            var coords = new FontVariation[r.Coordinates.Length];
            for (int a = 0; a < coords.Length; a++)
            {
                coords[a] = new FontVariation(TagString(space.Axes[a].Tag), r.Coordinates[a]);
            }

            list.Add(new FontNamedInstance(r.Name ?? FormattableString.Invariant($"Instance {i}"), r.PostScriptName, FontNamedInstance.Wrap(coords)));
        }

        return list.AsReadOnly();
    }

    private static string TagString(uint tag) => string.Create(4, tag, static (span, t) =>
    {
        span[0] = (char)(t >> 24);
        span[1] = (char)((t >> 16) & 0xFF);
        span[2] = (char)((t >> 8) & 0xFF);
        span[3] = (char)(t & 0xFF);
    });

    /// <summary>Gets how many faces a font file holds: 1 for a plain TrueType or OpenType file, the collection's count for a TrueType Collection.</summary>
    /// <param name="fontData">The bytes of a <c>.ttf</c>, <c>.otf</c> or <c>.ttc</c> file.</param>
    /// <returns>The number of faces, at most 256.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="fontData"/> is <see langword="null"/>.</exception>
    /// <exception cref="FontFormatException">The data is too short to be a font or the collection header is invalid.</exception>
    public static int GetFaceCount(byte[] fontData) => FontFile.CountFaces(fontData);

    /// <summary>Loads one face of a font file.</summary>
    /// <param name="fontData">The bytes of a <c>.ttf</c>, <c>.otf</c> or <c>.ttc</c> file. The face keeps a reference to the array.</param>
    /// <param name="faceIndex">The face to load; 0 for a file with one face.</param>
    /// <returns>The face.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="fontData"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="faceIndex"/> is not below <see cref="GetFaceCount"/>.</exception>
    /// <exception cref="FontFormatException">The file is malformed, truncated, has no Unicode character map, or uses a feature this library does not read.</exception>
    public static FontFace Load(byte[] fontData, int faceIndex = 0) => new(FontFile.ParseFace(fontData, faceIndex));

    /// <summary>Gets the font family name (the typographic family when the font has one, else the legacy family; <c>Unknown</c> when it has no name).</summary>
    public string FamilyName => _data.FamilyName;

    /// <summary>Gets the subfamily (style) name such as <c>Bold Italic</c>.</summary>
    public string SubfamilyName => _data.SubfamilyName;

    /// <summary>Gets the full font name, or <see langword="null"/> when the font has none.</summary>
    public string? FullName => _data.FullName;

    /// <summary>Gets the PostScript name, or <see langword="null"/> when the font has none.</summary>
    public string? PostScriptName => _data.PostScriptName;

    /// <summary>Gets whether the face is bold (OS/2 <c>fsSelection</c>, <c>head.macStyle</c> or a weight class of 600 or more).</summary>
    public bool IsBold => _data.IsBold;

    /// <summary>Gets whether the face is italic or oblique.</summary>
    public bool IsItalic => _data.IsItalic;

    /// <summary>Gets the weight class (OS/2 <c>usWeightClass</c>, 100 to 900; 400 or 700 when the font has no OS/2 table).</summary>
    public int Weight => _data.WeightClass;

    /// <summary>Gets whether the outlines are CFF (cubic) rather than TrueType (quadratic).</summary>
    public bool IsCff => _data.IsCff;

    /// <summary>Gets whether the font has outlines (a <c>glyf</c> or <c>CFF </c>/<c>CFF2</c> table). A font with only bitmap (<c>CBDT</c>, <c>sbix</c>) or SVG glyphs loads with this false: every glyph's outline is empty and its ink bounds are empty, while the character map, advances, metrics, names and GSUB/GPOS shaping work as in any other font.</summary>
    public bool HasOutlines => _data.HasOutlines;

    /// <summary>Gets the design units per em (16 to 16384); every metric, advance and outline coordinate is in these units.</summary>
    public int UnitsPerEm => _data.UnitsPerEm;

    /// <summary>Gets the number of glyphs the face declares.</summary>
    public int GlyphCount => _data.NumGlyphs;

    /// <summary>Gets the face's line, underline, strikeout and height metrics.</summary>
    public FontMetrics Metrics => _metrics ??= new FontMetrics(_data);

    /// <summary>Gets how far the font recommends raising superscript text above the baseline (OS/2 <c>ySuperscriptYOffset</c>), in font units; 0 without an OS/2 table.</summary>
    public int SuperscriptYOffset => _data.SuperscriptYOffset;

    /// <summary>Gets how far the font recommends lowering subscript text below the baseline (OS/2 <c>ySubscriptYOffset</c>), as a positive number in font units; 0 without an OS/2 table.</summary>
    public int SubscriptYOffset => _data.SubscriptYOffset;

    /// <summary>Gets the glyph id for a character (Unicode <c>cmap</c>); 0, the missing-glyph box, when the font lacks it.</summary>
    /// <param name="codePoint">The Unicode scalar value.</param>
    /// <returns>The glyph id.</returns>
    public int GetGlyphIndex(int codePoint) => _data.GetGlyphIndex(codePoint);

    /// <summary>Gets whether the font has a glyph for a character.</summary>
    /// <param name="codePoint">The Unicode scalar value.</param>
    /// <returns><see langword="true"/> when <see cref="GetGlyphIndex"/> is not 0.</returns>
    public bool HasGlyph(int codePoint) => _data.GetGlyphIndex(codePoint) != 0;

    /// <summary>Gets a glyph's horizontal advance in font units (<c>hmtx</c>); a glyph id out of range gives the last glyph's advance.</summary>
    /// <remarks>At a variable font's instance the delta is added. A font that asks for more variation work than the face allows (docs/shaping.md) gives the default advance for the glyphs not yet worked out.</remarks>
    /// <param name="glyphId">The glyph id.</param>
    /// <returns>The advance.</returns>
    public int GetAdvance(int glyphId) => _data.GetAdvance(glyphId);

    /// <summary>
    /// Gets whether the font has vertical metrics: usable <c>vhea</c> and <c>vmtx</c> tables. Without them <see cref="GetVerticalAdvance"/>,
    /// <see cref="GetVerticalOriginX"/> and <see cref="GetVerticalOriginY"/> give the fallback a browser uses (see their remarks).
    /// </summary>
    public bool HasVerticalMetrics => _data.HasVerticalMetrics;

    /// <summary>
    /// Gets how far a glyph advances the pen down a vertical column, in font units, as a positive number: its <c>vmtx</c> advance height
    /// (with the <c>VVAR</c> deltas at a variable font's instance). A glyph id out of range gives the last long metric's advance.
    /// </summary>
    /// <remarks>
    /// A font without vertical metrics (<see cref="HasVerticalMetrics"/> is <see langword="false"/>) gives the same value for every glyph:
    /// the line's ascent plus descent (<see cref="FontMetrics.Ascender"/> minus <see cref="FontMetrics.Descender"/>), or the units per em when
    /// that is not positive.
    /// </remarks>
    /// <param name="glyphId">The glyph id.</param>
    /// <returns>The advance height.</returns>
    public int GetVerticalAdvance(int glyphId) => _data.GetVerticalAdvance(glyphId);

    /// <summary>
    /// Gets the x of a glyph's vertical origin, in font units to the right of the glyph's own origin: half its horizontal advance, which
    /// centers the glyph in the column. Draw the glyph with its origin this far left of the column's center line.
    /// </summary>
    /// <param name="glyphId">The glyph id.</param>
    /// <returns>The distance, rounded down.</returns>
    public int GetVerticalOriginX(int glyphId) => _data.GetVerticalOriginX(glyphId);

    /// <summary>
    /// Gets the y of a glyph's vertical origin, in font units above the glyph's own origin: the distance from the baseline up to the top of
    /// the glyph's cell in the column. It is the <c>VORG</c> entry (or default) when the font has that table, else the top side bearing
    /// from <c>vmtx</c> plus the glyph's highest point (OpenType, <c>vmtx</c>; 0 for a glyph without outline), with the <c>VVAR</c> deltas
    /// at a variable font's instance.
    /// </summary>
    /// <remarks>A font without vertical metrics gives the line's ascent (<see cref="FontMetrics.Ascender"/>) for every glyph.</remarks>
    /// <param name="glyphId">The glyph id.</param>
    /// <returns>The distance; positive when the cell's top is above the baseline.</returns>
    public int GetVerticalOriginY(int glyphId) => _data.GetVerticalOriginY(glyphId);

    /// <summary>Gets a glyph's left side bearing in font units (<c>hmtx</c>).</summary>
    /// <param name="glyphId">The glyph id.</param>
    /// <returns>The bearing.</returns>
    public int GetLeftSideBearing(int glyphId) => _data.GetLeftSideBearing(glyphId);

    /// <summary>Gets a glyph's unhinted outline in font units, y up. Outlines are cached and shared; an out-of-range id or a glyph without ink gives an empty outline.</summary>
    /// <param name="glyphId">The glyph id.</param>
    /// <returns>The outline.</returns>
    /// <exception cref="FontFormatException">The glyph data is malformed or exceeds the outline limits.</exception>
    public GlyphOutline GetOutline(int glyphId) => _data.GetOutline(glyphId);

    /// <summary>
    /// Gets a glyph's tight ink bounds at this face's variation instance: the exact extents of its curves (not of their control points),
    /// in font units, y up. For TrueType (simple and composite), CFF and CFF2 glyphs; equal to <see cref="GlyphOutline.TightBox"/> of
    /// <see cref="GetOutline"/> (within single-precision rounding). The glyph's outline is loaded through the same cache as
    /// <see cref="GetOutline"/>, so a warmed-up call allocates nothing.
    /// </summary>
    /// <param name="glyphId">The glyph id.</param>
    /// <returns>The bounds; <see cref="GlyphBounds.IsEmpty"/> for a blank glyph, a glyph without an outline (including bitmap-only glyphs), a damaged glyph or an id out of range.</returns>
    public GlyphBounds GetGlyphBounds(int glyphId) => GlyphInk.Bounds(_data.GetOutlineOrEmpty(glyphId));

    /// <summary>
    /// Finds where a glyph's ink lies inside a horizontal band, for example to interrupt an underline around descenders. Gives the sorted, merged
    /// x-intervals <c>[x0, x1, x2, x3, ...]</c> (font units, left to right) of the filled ink (the font's nonzero-winding fill, counters excluded)
    /// that has <paramref name="bottom"/> &lt; y &lt; <paramref name="top"/>; ink that only touches the band's edge is not counted, and zero-width
    /// slivers are dropped. Curves are evaluated exactly (no flattening), so the intervals are within 0.01 font unit of the true ink for
    /// coordinates up to 10,000 (the rest is single-precision rounding of the result). Works at this face's variation instance, for
    /// TrueType, CFF and CFF2 glyphs; a warmed-up call allocates nothing (scratch comes from the shared array pool).
    /// </summary>
    /// <param name="glyphId">The glyph id.</param>
    /// <param name="bottom">The band's lower edge in font units, y up.</param>
    /// <param name="top">The band's upper edge in font units.</param>
    /// <param name="xRanges">Receives as many whole pairs as fit.</param>
    /// <returns>The number of floats the full result needs (twice the number of intervals), even when <paramref name="xRanges"/> is too short; 0 for no ink in the band, <paramref name="bottom"/> not below <paramref name="top"/>, NaN, a blank or damaged glyph or an id out of range.</returns>
    public int GetGlyphIntercepts(int glyphId, float bottom, float top, Span<float> xRanges) => GlyphInk.Intercepts(_data.GetOutlineOrEmpty(glyphId), bottom, top, xRanges);

    /// <summary>Allocating form of <see cref="GetGlyphIntercepts(int, float, float, Span{float})"/>.</summary>
    /// <param name="glyphId">The glyph id.</param>
    /// <param name="bottom">The band's lower edge in font units, y up.</param>
    /// <param name="top">The band's upper edge in font units.</param>
    /// <returns>The intervals <c>[x0, x1, x2, x3, ...]</c>; empty when there is no ink in the band.</returns>
    public float[] GetGlyphIntercepts(int glyphId, float bottom, float top)
    {
        int needed = GetGlyphIntercepts(glyphId, bottom, top, Span<float>.Empty);
        if (needed == 0)
        {
            return [];
        }

        float[] result = new float[needed];
        GetGlyphIntercepts(glyphId, bottom, top, result);
        return result;
    }

    /// <summary>Gets the pair adjustment the font gives two adjacent glyphs (GPOS pair positioning for the Latin script, else the legacy <c>kern</c> table), in font units.</summary>
    /// <param name="leftGlyph">The left glyph id.</param>
    /// <param name="rightGlyph">The right glyph id.</param>
    /// <returns>The adjustment to the left glyph's advance; negative tightens.</returns>
    public int GetKerning(int leftGlyph, int rightGlyph) => _data.GetKerning(leftGlyph, rightGlyph);

    /// <summary>
    /// Gets the raw bytes of one of the font's tables, as stored in the file (for example <c>COLR</c>, <c>CPAL</c>, <c>vhea</c>, <c>vmtx</c>,
    /// <c>VORG</c> or the hinting tables <c>fpgm</c>, <c>prep</c> and <c>cvt </c>). The bytes are not interpreted or validated.
    /// </summary>
    /// <param name="tag">The four-character table tag, such as <c>"vhea"</c>; a tag shorter than four characters is padded with spaces, so <c>"cvt"</c> is <c>"cvt "</c>.</param>
    /// <returns>A view of the table inside the array the face was loaded from, valid as long as that array is unchanged; empty when the font has no such table (see <see cref="HasTable"/>).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tag"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tag"/> is longer than four characters or has a character above U+00FF.</exception>
    public ReadOnlyMemory<byte> GetTable(string tag) => _data.TryGetTable(ParseTag(tag), out ReadOnlyMemory<byte> t) ? t : default;

    /// <summary>
    /// Gets the coordinate of a baseline from the horizontal axis of the font's OpenType <c>BASE</c> table (for example the
    /// ideographic-em-box or the hanging baseline of a script). The table is read on the first call and kept; later calls allocate nothing.
    /// </summary>
    /// <param name="baselineTag">The four-character baseline tag, such as <c>"romn"</c>, <c>"ideo"</c>, <c>"hang"</c>, <c>"math"</c>, <c>"icfb"</c>, <c>"icft"</c> or <c>"idtp"</c>; a tag shorter than four characters is padded with spaces.</param>
    /// <param name="scriptTag">The OpenType script tag, such as <c>"latn"</c> or <c>"DFLT"</c>. When the font has no record for the script, the <c>DFLT</c> record is used.</param>
    /// <param name="units">When the method returns <see langword="true"/>, the coordinate in font design units, y up, relative to the glyph origin (negative below it); otherwise 0. The coordinate of a variable font is the one stored for the default instance. The reference point and device data of the extended coordinate formats are ignored.</param>
    /// <returns><see langword="true"/> when the font has a <c>BASE</c> table with a horizontal axis, a record for the script (or <c>DFLT</c>) with base values, and the baseline tag. <see langword="false"/> otherwise, including when the table is malformed or truncated; it never throws for font data.</returns>
    /// <exception cref="ArgumentNullException">A tag is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A tag is empty, longer than four characters or has a character above U+00FF.</exception>
    public bool TryGetBaseline(string baselineTag, string scriptTag, out int units) => _data.TryGetBaseline(ParseTag(baselineTag), ParseTag(scriptTag), out units);

    /// <summary>Gets whether the font has a table with the given tag (see <see cref="GetTable"/>), even an empty one.</summary>
    /// <param name="tag">The four-character table tag.</param>
    /// <returns><see langword="true"/> when the font directory lists the table.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tag"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tag"/> is longer than four characters or has a character above U+00FF.</exception>
    public bool HasTable(string tag) => _data.TryGetTable(ParseTag(tag), out _);

    private static uint ParseTag(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        if (tag.Length == 0 || tag.Length > 4)
        {
            throw new ArgumentException("A table tag has one to four characters.", nameof(tag));
        }

        uint v = 0;
        for (int i = 0; i < 4; i++)
        {
            int c = i < tag.Length ? tag[i] : ' ';
            if (c > 0xFF)
            {
                throw new ArgumentException("A table tag has Latin-1 characters only.", nameof(tag));
            }

            v = (v << 8) | (uint)c;
        }

        return v;
    }
}
