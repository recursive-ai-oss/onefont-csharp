using System.Collections.Concurrent;
using OneFont.Fonts;

namespace OneFont.Shaping;

/// <summary>
/// The feature settings of one request, resolved: the tags the user turned on (with a value) or off, later entries replacing earlier
/// ones. Anything not listed keeps the script shaper's default. Immutable, with value equality so plans can be cached by it.
/// </summary>
internal sealed class FeatureSet : IEquatable<FeatureSet>
{
    public static readonly FeatureSet Empty = new([]);

    private readonly (uint Tag, int Value)[] _items; // sorted by tag, one entry per tag
    private readonly int _hash;

    private FeatureSet((uint Tag, int Value)[] items)
    {
        _items = items;
        var h = new HashCode();
        foreach ((uint t, int v) in items)
        {
            h.Add(t);
            h.Add(v);
        }

        _hash = h.ToHashCode();
    }

    /// <summary>Builds a set from settings in order; a repeated tag takes its last value.</summary>
    public static FeatureSet Create(IEnumerable<(uint Tag, int Value)> settings)
    {
        // Few settings: keep them sorted by tag in a list, the last value of a tag winning.
        var items = new List<(uint Tag, int Value)>();
        foreach ((uint tag, int value) in settings)
        {
            int at = 0;
            while (at < items.Count && items[at].Tag < tag)
            {
                at++;
            }

            if (at < items.Count && items[at].Tag == tag)
            {
                items[at] = (tag, value);
            }
            else
            {
                items.Insert(at, (tag, value));
            }
        }

        return items.Count == 0 ? Empty : new FeatureSet(items.ToArray());
    }

    public int Count => _items.Length;

    public (uint Tag, int Value) this[int index] => _items[index];

    public bool TryGet(uint tag, out int value)
    {
        foreach ((uint t, int v) in _items)
        {
            if (t == tag)
            {
                value = v;
                return true;
            }
        }

        value = 0;
        return false;
    }

    public bool Equals(FeatureSet? other) => other is not null && _items.AsSpan().SequenceEqual(other._items);

    public override bool Equals(object? obj) => obj is FeatureSet f && Equals(f);

    public override int GetHashCode() => _hash;
}

/// <summary>
/// A script-specific shaping strategy. The generic shaper covers the simple scripts (Latin, Greek, Cyrillic and everything else
/// without contextual joining or reordering). An Arabic, Indic or Universal Shaping Engine shaper overrides the feature stages and
/// the buffer hooks instead of changing the engine.
/// </summary>
internal abstract class ScriptShaper
{
    /// <summary>The GSUB features applied in order, one list per stage; a stage finishes before the next begins. Enabled features outside every list run in the last stage.</summary>
    public abstract uint[][] GsubStages { get; }

    /// <summary>
    /// True for shapers whose lookups must see zero width joiners and non-joiners as glyphs that never match through (Indic, Universal
    /// Shaping Engine): the joiners are taken out of the run once substitution is done.
    /// </summary>
    public virtual bool KeepsJoiners => false;

    /// <summary>Whether the lookups of a feature pass over joiners, as if the text had none, in a shaper that otherwise keeps them.</summary>
    public virtual bool LooksThroughJoiners(uint tag) => false;

    /// <summary>
    /// True when a glyph the font's GDEF classes as a mark loses its advance after positioning. The generic and Arabic shapers do;
    /// the syllable shapers (Indic, Universal Shaping Engine) and Thai keep what the font and their own features give a mark.
    /// </summary>
    public virtual bool ZeroesGdefMarks => false;

    /// <summary>Whether the feature is on unless the user says otherwise.</summary>
    public abstract bool DefaultOn(uint tag);

    /// <summary>Whether the feature is on unless the user says otherwise, for text set in the given direction. Right-to-left runs also turn on rtlm.</summary>
    public virtual bool DefaultOn(uint tag, bool rtl) => DefaultOn(tag) || (rtl && tag == Tag.Rtlm);

    /// <summary>
    /// The glyph mask bits a feature is restricted to, or zero when it applies to every glyph. A feature with a mask only runs on
    /// glyphs whose <see cref="GlyphInfo.Mask"/> shares a bit with it.
    /// </summary>
    public virtual uint FeatureMask(uint tag) => 0;

    /// <summary>Called on the glyph run before any lookup runs (reordering, mask setup). The generic shaper does nothing.</summary>
    public virtual void PrepareRun(GlyphBuffer buffer)
    {
    }

    /// <summary>
    /// Builds the glyph run for the characters when the shaper needs to decompose, insert or regroup them before the font's
    /// character map is consulted (split vowel signs, dotted circles, syllables). Returns null to use the plain one-glyph-per-character run.
    /// </summary>
    public virtual GlyphBuffer? BuildRun(FontData face, ReadOnlySpan<int> codePoints, ReadOnlySpan<int> clusters) => null;

    /// <summary>True for shapers that reorder glyphs between stages and so need the <see cref="ShapeContext"/> hooks (<see cref="Prepare"/>, <see cref="AfterStage"/>).</summary>
    public virtual bool Reorders => false;

    /// <summary>Whether the lookups of a GSUB stage match only inside one syllable.</summary>
    public virtual bool StaysInSyllable(int stage) => false;

    /// <summary>Called on the glyph run before any lookup runs, with the plan in hand; the default forwards to <see cref="PrepareRun(GlyphBuffer)"/>.</summary>
    public virtual void Prepare(ShapeContext context) => PrepareRun(context.Buffer);

    /// <summary>Called after the GSUB stage with the given index has run (also when the font has no lookups for it), so reordering can happen between stages.</summary>
    public virtual void AfterStage(int stage, ShapeContext context)
    {
    }

    /// <summary>The OpenType script tags to try, best first.</summary>
    public virtual uint[] ScriptTags(uint script) => [script, Tag.Dflt, Tag.DfltLower, Tag.Latn];
}

/// <summary>What a script shaper needs to see while it works on a run: the font, the plan and the glyphs.</summary>
internal sealed class ShapeContext
{
    public ShapeContext(FontData face, OtFace layout, ShapePlan plan, GlyphBuffer buffer)
    {
        Face = face;
        Layout = layout;
        Plan = plan;
        Buffer = buffer;
    }

    public FontData Face { get; private set; }

    public OtFace Layout { get; private set; }

    public ShapePlan Plan { get; private set; }

    public GlyphBuffer Buffer { get; private set; }

    /// <summary>Points the context at a new run so one object serves every run of a thread.</summary>
    public void Reset(FontData face, OtFace layout, ShapePlan plan, GlyphBuffer buffer)
    {
        Face = face;
        Layout = layout;
        Plan = plan;
        Buffer = buffer;
    }
}

internal static class Tag
{
    public static readonly uint Latn = Be.Tag("latn");
    public static readonly uint Grek = Be.Tag("grek");
    public static readonly uint Cyrl = Be.Tag("cyrl");
    public static readonly uint Dflt = Be.Tag("DFLT");
    public static readonly uint DfltLower = Be.Tag("dflt");
    public static readonly uint Kern = Be.Tag("kern");
    public static readonly uint Mark = Be.Tag("mark");
    public static readonly uint Mkmk = Be.Tag("mkmk");
    public static readonly uint Curs = Be.Tag("curs");
    public static readonly uint Ccmp = Be.Tag("ccmp");
    public static readonly uint Locl = Be.Tag("locl");
    public static readonly uint Rlig = Be.Tag("rlig");
    public static readonly uint Liga = Be.Tag("liga");
    public static readonly uint Clig = Be.Tag("clig");
    public static readonly uint Calt = Be.Tag("calt");
    public static readonly uint Rclt = Be.Tag("rclt");
    public static readonly uint Rtlm = Be.Tag("rtlm");
    public static readonly uint Arab = Be.Tag("arab");
    public static readonly uint Hebr = Be.Tag("hebr");
    public static readonly uint Syrc = Be.Tag("syrc");
    public static readonly uint Nko = Be.Tag("nko ");
    public static readonly uint Dist = Be.Tag("dist");
    public static readonly uint Vert = Be.Tag("vert");
    public static readonly uint Vrt2 = Be.Tag("vrt2");
    public static readonly uint Vkrn = Be.Tag("vkrn");
}

/// <summary>Horizontal left-to-right text in the simple scripts: ccmp and locl first, then the other default substitutions, then positioning.</summary>
internal sealed class GenericShaper : ScriptShaper
{
    public override bool ZeroesGdefMarks => true;

    public static readonly GenericShaper Instance = new();

    private static readonly uint[][] Stages =
    [
        [Tag.Ccmp, Tag.Locl, Tag.Rtlm],
        [Tag.Rlig, Tag.Liga, Tag.Clig, Tag.Calt, Tag.Rclt],
    ];

    public override uint[][] GsubStages => Stages;

    public override bool DefaultOn(uint tag) =>
        tag == Tag.Ccmp || tag == Tag.Locl || tag == Tag.Rlig || tag == Tag.Liga || tag == Tag.Clig || tag == Tag.Calt
        || tag == Tag.Rclt || tag == Tag.Kern || tag == Tag.Mark || tag == Tag.Mkmk || tag == Tag.Curs || tag == Tag.Dist;
}

/// <summary>The lookups a request runs, in order: GSUB lookups per stage and the GPOS lookups.</summary>
internal sealed class ShapePlan
{
    // What the plan was built for, so a cache can tell whether a request wants it.
    public uint Script { get; private init; }

    public uint Language { get; private init; }

    public FeatureSet Features { get; private init; } = FeatureSet.Empty;

    public ScriptShaper? Shaper { get; private init; }

    public bool Rtl { get; private init; }

    public bool Vertical { get; private init; }

    public PlannedLookup[][] Gsub { get; private init; } = [];

    public PlannedLookup[] Gpos { get; private init; } = [];

    /// <summary>Answers a syllable shaper's "would this feature change these glyphs" questions, remembered per plan.</summary>
    public ConcurrentDictionary<long, (bool Changed, long Work)> Probes { get; } = new();

    /// <summary>Whether a GPOS lookup came from the kern feature, so the legacy kern table must stay out of the way.</summary>
    public bool HasGposKern { get; private init; }

    /// <summary>Whether an enabled GPOS <c>mark</c> feature places marks on their letters; without one, Hebrew letters take their points.</summary>
    public bool HasGposMark { get; private init; }

    /// <summary>Whether the font has rtlm lookups for this script, in which case mirrored characters are left to them.</summary>
    public bool HasRtlm { get; private init; }

    public static ShapePlan Build(OtFace face, ScriptShaper shaper, uint script, uint language, FeatureSet features, bool rtl = false, bool vertical = false)
    {
        uint[] scripts = shaper.ScriptTags(script);
        uint[][] stages = shaper.GsubStages;
        PlannedLookup[][] gsub = [];
        bool rtlm = false;
        if (face.Gsub is { } gs)
        {
            var perStage = new SortedDictionary<int, (int, uint, bool)>[stages.Length];
            for (int i = 0; i < perStage.Length; i++)
            {
                perStage[i] = [];
            }

            Collect(gs, scripts, language, shaper, features, rtl, vertical, stages, perStage, out _, out _, out rtlm);
            gsub = [.. perStage.Select(Flatten)];
        }

        PlannedLookup[] gpos = [];
        bool kern = false;
        bool mark = false;
        if (face.Gpos is { } gp)
        {
            var one = new SortedDictionary<int, (int, uint, bool)>[1] { [] };
            Collect(gp, scripts, language, shaper, features, rtl, vertical, [], one, out kern, out mark, out _);
            gpos = Flatten(one[0]);
        }

        return new ShapePlan { Script = script, Language = language, Features = features, Shaper = shaper, Rtl = rtl, Vertical = vertical, Gsub = gsub, Gpos = gpos, HasGposKern = kern, HasGposMark = mark, HasRtlm = rtlm };
    }

    private const uint TagRvrn = 0x7276726E;

    // Which features a vertical run has on unless the user says otherwise. The vertical forms (vert) are on; vrt2 (which may pre-rotate
    // glyphs a caller rotates itself) and vkrn are left to the caller, as in the black-box reference; the features that exist for horizontal text are off: horizontal kerning and cursive attachment never apply down a column,
    // and in the simple scripts neither do the ligature and contextual features of horizontal text (liga, clig, calt, rclt, dist). The
    // complex-script shapers keep the rest of their own lists, whose joining and reordering features do not depend on the direction.
    private static int VerticalDefault(ScriptShaper shaper, uint tag, bool rtl)
    {
        if (tag == Tag.Vert)
        {
            return 1;
        }

        if (tag == Tag.Kern || tag == Tag.Curs || tag == Tag.Dist)
        {
            return 0;
        }

        if (shaper is GenericShaper && (tag == Tag.Liga || tag == Tag.Clig || tag == Tag.Calt || tag == Tag.Rclt))
        {
            return 0;
        }

        return shaper.DefaultOn(tag, rtl) ? 1 : 0;
    }

    /// <summary>The most lookups one plan runs per table; those with the highest indices beyond it are not applied.</summary>
    public const int MaxLookups = 8192;

    // Feature tables can be shared by any number of feature records, so what a plan reads of them is summed.
    private const int MaxFeatureLookupReads = 1 << 18;

    private static PlannedLookup[] Flatten(SortedDictionary<int, (int Value, uint Mask, bool Through)> d) => [.. d.Take(MaxLookups).Select(kv => new PlannedLookup(kv.Key, kv.Value.Value, kv.Value.Mask, kv.Value.Through))];

    // Walks the feature list of the selected language system and files each enabled feature's lookups under its stage.
    private static void Collect(LayoutTable table, uint[] scripts, uint language, ScriptShaper shaper, FeatureSet user, bool rtl, bool vertical, uint[][] stages, SortedDictionary<int, (int Value, uint Mask, bool Through)>[] into, out bool kern, out bool mark, out bool rtlm)
    {
        kern = false;
        mark = false;
        rtlm = false;
        try
        {
            List<int>? indices = table.FeatureIndices(scripts, language, out int required);
            if (indices is null)
            {
                return;
            }

            var seen = new HashSet<int>();
            var found = new SortedDictionary<int, int>();
            int reads = MaxFeatureLookupReads;
            foreach (int fi in indices)
            {
                if (reads <= 0)
                {
                    break;
                }

                // A language system may list one feature any number of times.
                if (!seen.Add(fi))
                {
                    continue;
                }

                uint tag = table.FeatureTag(fi);
                int value;
                if (fi == required)
                {
                    value = 1;
                }
                else if (user.TryGet(tag, out int v))
                {
                    value = v;
                }
                else if (tag == TagRvrn && table.HasFeatureSubstitutions)
                {
                    // Required variation alternates: in a variable font, FeatureVariations swap this feature's lookups, and it always runs.
                    value = 1;
                }
                else
                {
                    value = vertical ? VerticalDefault(shaper, tag, rtl) : (shaper.DefaultOn(tag, rtl) ? 1 : 0);
                }

                if (value <= 0)
                {
                    continue;
                }

                int stage = tag == TagRvrn && table.HasFeatureSubstitutions ? 0 : into.Length - 1;
                for (int s = 0; s < stages.Length && stage == into.Length - 1; s++)
                {
                    if (Array.IndexOf(stages[s], tag) >= 0)
                    {
                        stage = s;
                        break;
                    }
                }

                found.Clear();
                table.AddFeatureLookups(fi, value, found, ref reads);
                uint mask = shaper.FeatureMask(tag);
                bool through = shaper.LooksThroughJoiners(tag);
                foreach (KeyValuePair<int, int> kv in found)
                {
                    // A lookup two features ask for applies to the glyphs of either; one without a mask applies to all.
                    into[stage][kv.Key] = into[stage].TryGetValue(kv.Key, out (int Value, uint Mask, bool Through) old)
                        ? (Math.Max(old.Value, kv.Value), old.Mask == 0 || mask == 0 ? 0 : old.Mask | mask, old.Through && through)
                        : (kv.Value, mask, through);
                }

                kern |= tag == Tag.Kern;
                mark |= tag == Tag.Mark;
                rtlm |= tag == Tag.Rtlm && found.Count > 0;
            }
        }
        catch (FontFormatException)
        {
            // A script or feature list that cannot be read enables nothing.
        }
    }
}

/// <summary>The layout data of one face: GDEF, GSUB, GPOS and the shape plans built from them. Thread-safe.</summary>
internal sealed class OtFace
{
    private const int MaxPlans = 128;

    private readonly ConcurrentDictionary<(uint, uint, FeatureSet, ScriptShaper, bool, bool), ShapePlan> _plans = new();

    // The plan the last call used: runs shaped one after another nearly always ask for the same plan, and comparing the plan's own
    // key is much cheaper than hashing a new one. Plans carry their key, so switching plans never allocates.
    private ShapePlan? _last;

    public OtFace(Dictionary<uint, ReadOnlyMemory<byte>> tables, int numGlyphs, float[]? coordinates = null)
    {
        NumGlyphs = numGlyphs;
        float[] coords = coordinates ?? [];
        if (tables.TryGetValue(Be.Tag("GDEF"), out ReadOnlyMemory<byte> gdef))
        {
            Gdef = Gdef.Create(gdef, coords);
        }

        if (tables.TryGetValue(Be.Tag("GSUB"), out ReadOnlyMemory<byte> gsub))
        {
            Gsub = LayoutTable.Create(gsub, isGpos: false, coords);
        }

        if (tables.TryGetValue(Be.Tag("GPOS"), out ReadOnlyMemory<byte> gpos))
        {
            Gpos = LayoutTable.Create(gpos, isGpos: true, coords);
        }
    }

    public int NumGlyphs { get; }

    public Gdef? Gdef { get; }

    public LayoutTable? Gsub { get; }

    public LayoutTable? Gpos { get; }

    public ShapePlan GetPlan(ScriptShaper shaper, uint script, uint language, FeatureSet features, bool rtl = false, bool vertical = false)
    {
        ShapePlan? last = Volatile.Read(ref _last);
        if (last is not null && last.Script == script && last.Language == language && last.Shaper == shaper && last.Rtl == rtl
            && last.Vertical == vertical && (ReferenceEquals(last.Features, features) || last.Features.Equals(features)))
        {
            return last;
        }

        var key = (script, language, features, shaper, rtl, vertical);
        if (_plans.TryGetValue(key, out ShapePlan? plan))
        {
            Volatile.Write(ref _last, plan);
            return plan;
        }

        plan = ShapePlan.Build(this, shaper, script, language, features, rtl, vertical);
        if (_plans.Count >= MaxPlans)
        {
            _plans.Clear();
        }

        _plans[key] = plan;
        Volatile.Write(ref _last, plan);
        return plan;
    }
}
