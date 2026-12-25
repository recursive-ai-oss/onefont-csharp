using System.Globalization;
using OneFont.Fonts;
using OneFont.Unicode;

namespace OneFont.Shaping;

/// <summary>One glyph of a shaped run. Advances and offsets are in font units; the advance already includes pair adjustments.</summary>
internal struct ShapedRunGlyph
{
    public int GlyphId;

    /// <summary>The UTF-16 index of the first character the glyph stands for.</summary>
    public int Cluster;

    /// <summary>The first code point the glyph stands for.</summary>
    public int CodePoint;

    public int XAdvance;
    public int XOffset;
    public int YOffset;

    /// <summary>The change of the pen position along y; 0 in a horizontal run, negative (down) in a vertical one.</summary>
    public int YAdvance;
}

/// <summary>
/// The OpenType shaping step: code points in, positioned glyphs out. A run is split by script, each part is mapped through the
/// character map, substituted with GSUB, positioned with GPOS (or the legacy <c>kern</c> table when GPOS has no kerning), and its
/// attachments are resolved into offsets.
/// </summary>
internal static class TextShaper
{
    /// <summary>Shapes <paramref name="codePoints"/> (with the UTF-16 index of each) and appends the glyphs to <paramref name="output"/>.</summary>
    /// <remarks>
    /// The code points are in logical order. With <paramref name="rtl"/> the run is right to left: mirrored characters are replaced
    /// by their mirror image (unless the font's rtlm lookups do it), and each glyph's offset is given for display order, which the
    /// caller produces by reversing the glyphs (see <see cref="GlyphPos.RtlShift"/>).
    /// </remarks>
    public static void Shape(FontData face, ReadOnlySpan<int> codePoints, ReadOnlySpan<int> clusters, uint language, FeatureSet features, List<ShapedRunGlyph> output, bool rtl = false, bool vertical = false)
    {
        uint script = 0;
        Shape(face, codePoints, clusters, language, features, output, rtl, ref script, 0, vertical);
    }

    /// <summary>
    /// Shapes like the overload without a script, with <paramref name="script"/> as the script of the text before the run: characters
    /// that have none of their own (spaces, digits, punctuation) take it, and it is updated to the script this run ends in. A caller that
    /// splits a paragraph into runs by direction passes the same variable along so a run of digits after Arabic is shaped as Arabic.
    /// A non-zero <paramref name="forcedScript"/> shapes the whole run as that script instead of working it out from the characters.
    /// </summary>
    public static void Shape(FontData face, ReadOnlySpan<int> codePoints, ReadOnlySpan<int> clusters, uint language, FeatureSet features, List<ShapedRunGlyph> output, bool rtl, ref uint script, uint forcedScript = 0, bool vertical = false)
    {
        int n = codePoints.Length;
        int start = 0;
        while (start < n)
        {
            // A run is a stretch of one script; characters of no script (spaces, digits, punctuation) join the run they sit in.
            int end = start;
            uint runScript = 0;
            if (forcedScript != 0)
            {
                // The caller named the script: the whole run is shaped as that script, whatever the characters are.
                end = n;
                runScript = forcedScript;
            }

            while (end < n)
            {
                uint s = Scripts.Of(codePoints[end]);
                if (s > Scripts.Inherited)
                {
                    if (runScript == 0)
                    {
                        runScript = s;
                    }
                    else if (s != runScript)
                    {
                        break;
                    }
                }

                end++;
            }

            if (runScript == Scripts.Other)
            {
                // A script with no shaper of its own is shaped by the default rules, but the font's language systems hang off its script
                // table, so the East Asian scripts need their own tags (Chinese locl lives under hani).
                runScript = Scripts.EastAsianTag(codePoints.Slice(start, end - start));
            }

            if (runScript == 0)
            {
                runScript = script != 0 ? script : Tag.Latn;
            }

            script = runScript;
            ScriptShaper shaper = ShaperFor(runScript);

            // A morx table takes the text as typed: no script shaper splits or reorders it first (AatMarks has the one exception).
            GlyphBuffer? buffer = face.Aat is null ? shaper.BuildRun(face, codePoints.Slice(start, end - start), clusters.Slice(start, end - start)) : null;
            if (buffer is null)
            {
                buffer = GlyphBuffer.Rent(end - start);
                OtFace layout = face.Layout;
                bool classes = layout.Gdef is { HasGlyphClasses: true };
                bool spells = face.Aat is null && (shaper == GenericShaper.Instance || shaper == ArabicShaper.Instance);
                int bits = 0;
                for (int k = start; k < end; k++)
                {
                    int cp = codePoints[k];
                    bits |= cp;
                    int glyph = face.GetGlyphIndex(cp);
                    if (glyph == 0 && spells && MarkOrder.AddSpelled(face, buffer, cp, clusters[k]))
                    {
                        continue;
                    }

                    byte cls = classes ? (byte)layout.Gdef!.GlyphClass(glyph) : (Scripts.IsMark(cp) ? (byte)Gdef.ClassMark : (byte)Gdef.ClassBase);
                    buffer.Add(new GlyphInfo { Glyph = glyph, Cluster = clusters[k], CodePoint = cp, Class = cls });
                }

                // A character spelled with its parts brings marks of its own: then nothing is known.
                if (buffer.Count == end - start)
                {
                    buffer.CodePointBits = bits;
                }

                if (face.Aat is not null)
                {
                    AatMarks.Apply(face, buffer);
                }
            }

            try
            {
                ShapeBuffer(face, buffer, shaper, runScript, language, features, end - start, output, rtl, vertical);
            }
            finally
            {
                GlyphBuffer.Return(buffer);
            }

            start = end;
        }
    }

    /// <summary>Shapes a run of glyph ids directly, as if each had a plain base-letter character. Used to exercise the tables without a character map.</summary>
    public static void ShapeGlyphs(FontData face, ReadOnlySpan<int> glyphs, uint language, FeatureSet features, List<ShapedRunGlyph> output)
    {
        GlyphBuffer buffer = new(glyphs.Length);
        OtFace layout = face.Layout;
        for (int k = 0; k < glyphs.Length; k++)
        {
            byte cls = layout.Gdef is { HasGlyphClasses: true } g ? (byte)g.GlyphClass(glyphs[k]) : (byte)Gdef.ClassBase;
            buffer.Add(new GlyphInfo { Glyph = glyphs[k], Cluster = k, CodePoint = 0x41, Class = cls });
        }

        ShapeScratch.Current.Budget.Begin(glyphs.Length);
        ShapeBuffer(face, buffer, GenericShaper.Instance, Tag.Latn, language, features, glyphs.Length, output, false, false);
    }

    // How many glyphs a syllable shaper handles at a time.
    private const int ChunkGlyphs = 2048;

    private static ScriptShaper ShaperFor(uint script)
    {
        if (script == Tag.Arab || script == Tag.Syrc || script == Tag.Nko)
        {
            return ArabicShaper.Instance;
        }

        ShapedScript shaped = Scripts.ShapedOf(script);
        if (shaped == ShapedScript.None)
        {
            return GenericShaper.Instance;
        }

        if (shaped == ShapedScript.Thai)
        {
            return ThaiShaper.Thai;
        }

        if (shaped == ShapedScript.Lao)
        {
            return ThaiShaper.Lao;
        }

        ScriptShaper? complex = IndicShaper.For(shaped);
        complex ??= UseShaper.For(shaped);
        return complex ?? GenericShaper.Instance;
    }

    private static void ShapeBuffer(FontData face, GlyphBuffer buffer, ScriptShaper shaper, uint script, uint language, FeatureSet features, int textLength, List<ShapedRunGlyph> output, bool rtl, bool vertical)
    {
        AatTables? aat = face.Aat;
        bool reorders = shaper.Reorders && aat is null;
        if (reorders && buffer.Count > 2 * ChunkGlyphs)
        {
            // A syllable shaper never looks across syllables, so a long run is shaped in pieces cut at syllable boundaries; this keeps the
            // cost of every lookup pass (and of the insertions and removals a substitution makes) proportional to the piece, not the run.
            for (int start = 0; start < buffer.Count;)
            {
                int end = Math.Min(start + ChunkGlyphs, buffer.Count);
                end = end < buffer.Count ? SyllableSupport.SyllableEnd(buffer, end - 1) : end; // at most one syllable (48 glyphs) longer
                GlyphBuffer part = GlyphBuffer.Rent(end - start + 8);
                try
                {
                    for (int i = start; i < end; i++)
                    {
                        part.Add(buffer[i]);
                    }

                    ShapeBuffer(face, part, shaper, script, language, features, part.Count, output, rtl, vertical);
                }
                finally
                {
                    GlyphBuffer.Return(part);
                }

                start = end;
            }

            return;
        }

        OtFace layout = face.Layout;
        ShapePlan plan = layout.GetPlan(shaper, script, language, features, rtl, vertical);
        if (rtl && (aat is not null || !plan.HasRtlm))
        {
            // Characters with a mirror image show it in right-to-left text (UAX #9 L4); a font that has the mirror glyph is
            // asked for it directly. A font with its own rtlm lookups does this through them instead.
            for (int i = 0; i < buffer.Count; i++)
            {
                int mirror = UnicodeBidi.Mirror(buffer[i].CodePoint);
                if (mirror != buffer[i].CodePoint)
                {
                    int g = face.GetGlyphIndex(mirror);
                    if (g != 0)
                    {
                        buffer[i].Glyph = g;
                    }
                }
            }
        }

        // The shapers that keep the text's order take letters and marks in the form fonts expect them; the others have their own rules.
        if (aat is null && (uint)buffer.CodePointBits >= 0x300 && (shaper == GenericShaper.Instance || shaper == ArabicShaper.Instance))
        {
            MarkOrder.Apply(face, buffer, hebrewForms: script == Tag.Hebr && !plan.HasGposMark);
        }

        ShapeScratch scratch = ShapeScratch.Current;
        ShapeContext? context = null;
        if (reorders)
        {
            context = scratch.Context;
            if (context is null)
            {
                context = scratch.Context = new ShapeContext(face, layout, plan, buffer);
            }
            else
            {
                context.Reset(face, layout, plan, buffer);
            }

            shaper.Prepare(context);
        }
        else
        {
            shaper.PrepareRun(buffer);
        }

        // A face with a morx table is shaped through it even when it also has GSUB, as macOS does.
        // kerx takes the place of GPOS. Apple's kern table applies when GPOS does not kern.
        KerxTable? kerx = aat?.Kerx;
        bool positioned = kerx is null && layout.Gpos is not null && plan.Gpos.Length > 0;
        KerxTable? aatKern = kerx ?? (positioned && plan.HasGposKern ? null : aat?.Kern);
        if (aat is not null)
        {
            bool keepDeleted = aatKern is not null && !positioned;
            AatSubstitution.Apply(aat.Morx, aat, buffer, face.NumGlyphs, features, rtl, vertical, scratch.Budget, textLength, keepDeleted);
            SetClasses(face, buffer);
        }

        Engine? engine = aat is null && layout.Gsub is { } gsub ? scratch.GetEngine(false, gsub, layout.Gdef, buffer, face.NumGlyphs, textLength, rtl) : null;
        if (engine is not null)
        {
            engine.KeepJoiners = shaper.KeepsJoiners;
        }

        int stages = shaper.GsubStages.Length;
        for (int st = 0; st < stages; st++)
        {
            if (engine is not null && st < plan.Gsub.Length && plan.Gsub[st].Length > 0)
            {
                engine.WithinSyllable = shaper.StaysInSyllable(st);
                engine.Run(plan.Gsub[st]);
            }

            if (context is not null)
            {
                shaper.AfterStage(st, context);
            }
        }

        if (shaper.KeepsJoiners && aat is null)
        {
            for (int i = buffer.Count - 1; i >= 0; i--)
            {
                if (buffer[i].CodePoint is 0x200C or 0x200D && IsOwnGlyph(face, in buffer[i]))
                {
                    buffer.RemoveAt(i);
                }
            }
        }

        int count = buffer.Count;
        buffer.AllocatePositions();
        for (int i = 0; i < count; i++)
        {
            if (aat is not null && buffer[i].Glyph == AatSubstitution.Deleted)
            {
                continue;
            }

            // A joiner takes no room, so a mark placed past it does not count its width.
            ref GlyphInfo info = ref buffer[i];
            buffer.Pos[i].XAdvance = Engine.IsJoiner(info.CodePoint) && IsOwnGlyph(face, in info) ? 0 : face.GetAdvance(info.Glyph);
            if (vertical)
            {
                // The pen moves down the column by the glyph's advance height (positive here, negated on output); vkrn and other
                // GPOS value records add their YAdvance to it (OpenType GPOS ValueRecord: advance height adjustment for vertical layout).
                buffer.Pos[i].YAdvance = face.GetVerticalAdvance(info.Glyph);
            }

            if (info.Glyph == 0)
            {
                ShowByStandIn(face, buffer, i, vertical);
            }
        }

        if (positioned && layout.Gpos is { } gpos)
        {
            scratch.GetEngine(true, gpos, layout.Gdef, buffer, face.NumGlyphs, textLength, rtl).Run(plan.Gpos);
        }

        // On a morx face that GPOS does not position, marks keep the advances the font gives them.
        if (shaper.ZeroesGdefMarks && (aat is null || positioned))
        {
            // A glyph classed as a mark takes no room of its own, whatever its hmtx advance says: marks are placed by anchors, and a
            // font that wants a spacing glyph classes it as a base (Microsoft's USE document makes the same point). The class comes
            // from the font's GDEF table; a font without glyph classes gets them from the Unicode general category (Mn, Mc, Me), so
            // a nonspacing mark such as U+0670 is zero-width there too. Done after the lookups so a mark's attachment offset is
            // computed from the zeroed advance.
            for (int i = 0; i < count; i++)
            {
                if (buffer[i].Class == Gdef.ClassMark)
                {
                    buffer.Pos[i].XAdvance = 0;
                    buffer.Pos[i].YAdvance = 0;
                }
            }
        }

        // A font with no GPOS table says nothing about where its marks go: they are placed by the glyphs' boxes.
        bool placedByBox = aat is null && layout.Gpos is null && !vertical && face.HasOutlines && (uint)buffer.CodePointBits >= 0x300
            && (shaper == GenericShaper.Instance || shaper == ArabicShaper.Instance)
            && FallbackMarks.Place(face, buffer, rtl);

        if (vertical)
        {
            // Each glyph is drawn from the vertical origin of its cell, which sits at the pen: its own origin lies left of and below that
            // point by the vertical origin (x: half the horizontal advance, y: from VORG, vmtx or the ascent). A mark attached to a base
            // takes its place from the base's position instead, so only the other glyphs get the shift.
            for (int i = 0; i < count; i++)
            {
                if (!Engine.IsAttachedToEarlier(buffer, i))
                {
                    buffer.Pos[i].XOffset -= face.GetVerticalOriginX(buffer[i].Glyph);
                    buffer.Pos[i].YOffset -= face.GetVerticalOriginY(buffer[i].Glyph);
                }
            }
        }

        if (positioned || placedByBox)
        {
            Engine.ResolveAttachments(buffer, vertical);
        }

        bool kerning = !features.TryGet(Tag.Kern, out int kern) || kern != 0;
        if (aatKern is not null)
        {
            AatPositioning.Apply(aat!, aatKern, buffer, face.NumGlyphs, rtl, vertical, kerning, scratch.Budget);
        }
        else if (!vertical && !plan.HasGposKern && face.HasLegacyKerning && kerning)
        {
            // The legacy kern table is horizontal pair kerning: a vertical run never uses it.
            for (int i = 0; i + 1 < count; i++)
            {
                if (buffer[i].Glyph != 0)
                {
                    buffer.Pos[i].XAdvance += face.GetLegacyKerning(buffer[i].Glyph, buffer[i + 1].Glyph);
                }
            }
        }

        for (int i = 0; i < count; i++)
        {
            ref GlyphInfo info = ref buffer[i];
            ref GlyphPos pos = ref buffer.Pos[i];
            if (aat is not null && info.Glyph == AatSubstitution.Deleted)
            {
                continue;
            }

            if (info.CodePoint is 0x200D or 0x200C && IsOwnGlyph(face, in info))
            {
                // A zero width joiner or non-joiner only shapes its neighbors (Unicode 5.21, default ignorable code points); it is not drawn. A glyph a substitution made (a ligature
                // of a joiner and the character after it, as emoji fonts build ZWJ sequences) is a real glyph and stays.
                continue;
            }

            output.Add(new ShapedRunGlyph
            {
                GlyphId = info.Glyph,
                Cluster = info.Cluster,
                CodePoint = info.CodePoint,
                XAdvance = vertical ? 0 : pos.XAdvance,
                XOffset = rtl && !vertical ? pos.XOffset + pos.RtlShift : pos.XOffset,
                YOffset = pos.YOffset,
                YAdvance = vertical ? -pos.YAdvance : 0,
            });
        }
    }

    // Before GPOS, so that the font's positioning sees the glyph that is drawn.
    private static void ShowByStandIn(FontData face, GlyphBuffer buffer, int i, bool vertical)
    {
        ref GlyphInfo info = ref buffer[i];
        int glyph = StandIn.Glyph(face, info.CodePoint);
        if (glyph == 0)
        {
            return;
        }

        info.Glyph = glyph;
        info.Class = face.Layout.Gdef is { HasGlyphClasses: true } gdef ? (byte)gdef.GlyphClass(glyph) : (byte)Gdef.ClassBase;
        int advance = StandIn.Advance(face, info.CodePoint, glyph, vertical);
        if (vertical)
        {
            buffer.Pos[i].YAdvance = advance;
        }
        else
        {
            buffer.Pos[i].XAdvance = advance;
        }
    }

    // The GDEF class of every glyph, or one from its character when the font has none.
    private static void SetClasses(FontData face, GlyphBuffer buffer)
    {
        Gdef? gdef = face.Layout.Gdef is { HasGlyphClasses: true } g ? g : null;
        for (int i = 0; i < buffer.Count; i++)
        {
            ref GlyphInfo info = ref buffer[i];
            info.Class = gdef is not null ? (byte)gdef.GlyphClass(info.Glyph) : (Scripts.IsMark(info.CodePoint) ? (byte)Gdef.ClassMark : (byte)Gdef.ClassBase);
        }
    }

    /// <summary>True when the glyph is the character's own unsubstituted cmap glyph, or .notdef: the only glyphs hidden for a default-ignorable character.</summary>
    private static bool IsOwnGlyph(FontData face, in GlyphInfo info) => info.Glyph == 0 || info.Glyph == face.GetGlyphIndex(info.CodePoint);

    private static readonly FeatureSet KernOnly = FeatureSet.Create([(Tag.Mark, 0), (Tag.Mkmk, 0), (Tag.Curs, 0)]);

    /// <summary>The kerning between two glyphs for Latin text: the change to the first glyph's advance, in font units.</summary>
    public static int PairKerning(FontData face, int left, int right)
    {
        OtFace layout = face.Layout;
        var buffer = new GlyphBuffer(2);
        buffer.Add(new GlyphInfo { Glyph = left, Class = Gdef.ClassBase });
        buffer.Add(new GlyphInfo { Glyph = right, Class = Gdef.ClassBase });
        buffer.AllocatePositions();
        buffer.Pos[0].XAdvance = face.GetAdvance(left);
        buffer.Pos[1].XAdvance = face.GetAdvance(right);
        ShapePlan plan = layout.GetPlan(GenericShaper.Instance, Tag.Latn, 0, KernOnly);
        if (layout.Gpos is { } gpos && plan.HasGposKern)
        {
            new Engine(gpos, layout.Gdef, buffer, face.NumGlyphs, 2).Run(plan.Gpos);
            return buffer.Pos[0].XAdvance - face.GetAdvance(left);
        }

        return face.HasLegacyKerning ? face.GetLegacyKerning(left, right) : 0;
    }
}

/// <summary>Which of the simple scripts a character belongs to, from the Unicode block it sits in.</summary>
internal static class Scripts
{
    /// <summary>Spaces, digits, punctuation and symbols: they take the script of their surroundings.</summary>
    public const uint Common = 0;

    /// <summary>Combining marks: they take the script of the base they follow.</summary>
    public const uint Inherited = 1;

    /// <summary>A script without a shaper of its own; shaped with the default script's rules.</summary>
    public const uint Other = 2;

    // OpenType (version 1) script tags in the order of ShapedScript.
    private static readonly uint[] ShapedTags =
    [
        0, .. new[]
        {
            "deva", "beng", "guru", "gujr", "orya", "taml", "telu", "knda", "mlym", "khmr", "mymr", "sinh", "tibt", "bali", "java", "sund",
            "batk", "brah", "bugi", "cakm", "cham", "kthi", "lepc", "limb", "rjng", "saur", "sylo", "tglg", "tagb", "hano", "buhd", "tale",
            "lana", "talu", "mtei", "phag", "tavt", "thai", "lao ",
        }.Select(Fonts.Be.Tag),
    ];

    /// <summary>The shaped script behind an OpenType script tag returned by <see cref="Of"/>, or <see cref="ShapedScript.None"/>.</summary>
    public static ShapedScript ShapedOf(uint tag)
    {
        for (int i = 1; i < ShapedTags.Length; i++)
        {
            if (ShapedTags[i] == tag)
            {
                return (ShapedScript)i;
            }
        }

        return ShapedScript.None;
    }

    /// <summary>The OpenType (version 1) script tag of a shaped script.</summary>
    public static uint TagOf(ShapedScript script) => ShapedTags[(int)script];

    public static uint Of(int cp)
    {
        if (cp < 0x80)
        {
            return (uint)((cp | 0x20) - 'a') < 26u ? Tag.Latn : Common;
        }

        if (cp is (>= 0x300 and <= 0x36F) or (>= 0x1AB0 and <= 0x1AFF) or (>= 0x1DC0 and <= 0x1DFF) or (>= 0x20D0 and <= 0x20FF) or (>= 0xFE20 and <= 0xFE2F))
        {
            return Inherited;
        }

        if (cp is 0xAA or 0xBA or (>= 0xC0 and <= 0x2AF and not 0xD7 and not 0xF7) or (>= 0x1D00 and <= 0x1D25) or (>= 0x1E00 and <= 0x1EFF)
            or (>= 0x2C60 and <= 0x2C7F) or (>= 0xA722 and <= 0xA7FF) or (>= 0xAB30 and <= 0xAB5A) or (>= 0xFB00 and <= 0xFB06)
            or (>= 0xFF21 and <= 0xFF3A) or (>= 0xFF41 and <= 0xFF5A))
        {
            return Tag.Latn;
        }

        if (cp is (>= 0x590 and <= 0x5FF) or (>= 0xFB1D and <= 0xFB4F))
        {
            return Tag.Hebr;
        }

        if (cp is (>= 0x600 and <= 0x6FF) or (>= 0x750 and <= 0x77F) or (>= 0x870 and <= 0x8FF) or (>= 0xFB50 and <= 0xFDFF)
            or (>= 0xFE70 and <= 0xFEFF) or (>= 0x10EC0 and <= 0x10EFF) or (>= 0x1EE00 and <= 0x1EEFF))
        {
            return Tag.Arab;
        }

        if (cp is (>= 0x700 and <= 0x74F) or (>= 0x860 and <= 0x86F))
        {
            return Tag.Syrc;
        }

        if (cp is >= 0x7C0 and <= 0x7FF)
        {
            return Tag.Nko;
        }

        if (cp is (>= 0x370 and <= 0x3FF and not 0x37E and not 0x385 and not 0x387) or (>= 0x1F00 and <= 0x1FFF) or 0x2126)
        {
            return Tag.Grek;
        }

        if (cp is (>= 0x400 and <= 0x52F) or (>= 0x1C80 and <= 0x1C8F) or (>= 0x2DE0 and <= 0x2DFF) or (>= 0xA640 and <= 0xA69F))
        {
            return Tag.Cyrl;
        }

        if (cp >= 0x900 && cp < 0x20000)
        {
            ShapedScript shaped = IndicProps.ScriptOf(cp);
            if (shaped != ShapedScript.None)
            {
                return ShapedTags[(int)shaped];
            }
        }

        // Latin-1 and Latin Extended letters were handled above; what is left below Greek is punctuation and symbols.
        return cp >= 0x370 && IsLetter(cp) ? Other : Common;
    }

    private static readonly uint Hani = Fonts.Be.Tag("hani");
    private static readonly uint Kana = Fonts.Be.Tag("kana");
    private static readonly uint Hang = Fonts.Be.Tag("hang");

    /// <summary>
    /// The OpenType script tag for a run of <see cref="Other"/> characters: <c>hani</c>, <c>kana</c> or <c>hang</c> by the first ideograph,
    /// kana or Hangul letter in it (the whole run is shaped as one script), otherwise <see cref="Other"/> unchanged.
    /// </summary>
    public static uint EastAsianTag(ReadOnlySpan<int> run)
    {
        foreach (int cp in run)
        {
            if (cp is (>= 0x4E00 and <= 0x9FFF) or (>= 0x3400 and <= 0x4DBF) or (>= 0xF900 and <= 0xFAFF) or (>= 0x2E80 and <= 0x2FDF)
                or (>= 0x20000 and <= 0x3FFFF) or 0x3005 or 0x3007)
            {
                return Hani;
            }

            if (cp is (>= 0x3041 and <= 0x30FF and not 0x30FB and not 0x30FC) or (>= 0x31F0 and <= 0x31FF) or (>= 0xFF66 and <= 0xFF9D)
                or (>= 0x1B000 and <= 0x1B16F))
            {
                return Kana;
            }

            if (cp is (>= 0x1100 and <= 0x11FF) or (>= 0x3130 and <= 0x318F) or (>= 0xAC00 and <= 0xD7AF) or (>= 0xA960 and <= 0xA97F)
                or (>= 0xD7B0 and <= 0xD7FF) or (>= 0xFFA0 and <= 0xFFDC))
            {
                return Hang;
            }
        }

        return Other;
    }

    private static bool IsLetter(int cp)
    {
        UnicodeCategory c = CharUnicodeInfo.GetUnicodeCategory(cp);
        return c <= UnicodeCategory.OtherLetter || c == UnicodeCategory.LetterNumber;
    }

    /// <summary>Whether the character is a combining mark (Mn, Mc, Me).</summary>
    public static bool IsMark(int cp)
    {
        if (cp < 0x300)
        {
            return false;
        }

        UnicodeCategory c = CharUnicodeInfo.GetUnicodeCategory(cp);
        return c is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
    }
}
