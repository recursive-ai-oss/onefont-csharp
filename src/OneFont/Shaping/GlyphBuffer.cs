using System.Runtime.CompilerServices;
namespace OneFont.Shaping;

/// <summary>One glyph of a run while it is being shaped.</summary>
internal struct GlyphInfo
{
    public int Glyph;

    /// <summary>The UTF-16 index of the first character this glyph stands for.</summary>
    public int Cluster;

    /// <summary>The first code point this glyph stands for.</summary>
    public int CodePoint;

    /// <summary>The GDEF class (1 base, 2 ligature, 3 mark, 4 component), or one derived from the character when the font has none.</summary>
    public byte Class;

    /// <summary>Nonzero for a ligature and for the marks that sat between its components; shared by all of them.</summary>
    public ushort LigId;

    /// <summary>For a mark inside a ligature: the 1-based component it belongs to; 0 otherwise.</summary>
    public byte LigComp;

    /// <summary>For a ligature: how many of its components were not marks (a letter that took in its marks has one); 0 otherwise.</summary>
    public byte LigComps;

    /// <summary>The per-glyph feature bits a script shaper sets (for example the Arabic joining form); a lookup planned with a mask applies only to glyphs sharing a bit.</summary>
    public uint Mask;

    /// <summary>The script shaper's category of the character (Indic and Universal Shaping Engine shapers); kept by every glyph a substitution derives from it.</summary>
    public byte Cat;

    /// <summary>The reordering class of the glyph inside its syllable (Indic and Universal Shaping Engine shapers).</summary>
    public byte Pos;

    /// <summary>Syllable-level flags (<see cref="GlyphFlags"/>); a ligature carries the union of its components' flags.</summary>
    public byte Flags;

    /// <summary>The syllable number the glyph belongs to; syllables are numbered along the run.</summary>
    public int Syllable;

    /// <summary>The glyph id before a feature stage ran, so the stage's effect can be told afterwards.</summary>
    public int Before;
}

/// <summary>Per-glyph flags a syllable shaper keeps on <see cref="GlyphInfo.Flags"/>.</summary>
internal static class GlyphFlags
{
    public const byte Base = 1;
    public const byte Reph = 2;
    public const byte Pref = 4;

    /// <summary>A sign above the base that moves next to the base after the basic forms have run.</summary>
    public const byte Above = 8;
}

/// <summary>The placement of one glyph in font units: how far it advances the pen and where it is drawn relative to the pen.</summary>
internal struct GlyphPos
{
    public int XAdvance;
    public int YAdvance;
    public int XOffset;
    public int YOffset;

    /// <summary>The glyph this one is attached to (a mark's base, a cursive predecessor), or -1.</summary>
    public int AttachTo;

    /// <summary>Anchor difference (target anchor minus own anchor) used to place an attached glyph.</summary>
    public int AttachX;
    public int AttachY;

    /// <summary>True for a cursive link, whose horizontal part is already folded into the advances.</summary>
    public bool Cursive;

    /// <summary>
    /// How far a right-to-left glyph's offset moves when the run is laid out in display order (see <see cref="Engine.ResolveAttachments"/>).
    /// </summary>
    public int RtlShift;
}

/// <summary>The glyph run a shaper works on: glyph records that substitutions edit in place, and parallel positions once positioning starts.</summary>
/// <remarks>
/// Buffers are pooled per thread (<see cref="Rent"/>, <see cref="Return"/>) so shaping does not allocate record arrays per run. A rented
/// buffer is empty; the arrays may hold stale records beyond <see cref="Count"/> and nothing reads them.
/// </remarks>
internal sealed class GlyphBuffer
{
    // Buffers bigger than this are not kept, so one huge run does not pin memory in an idle thread.
    private const int RetainedRecords = 1 << 14;
    private const int PoolSize = 4;

    [ThreadStatic]
    private static GlyphBuffer?[]? t_pool;

    // The records live in one array with a gap: logical index i is at i while i < _gapStart and at i + _gapLen after it. Lookups
    // insert and delete glyphs near the glyph they are working on, so keeping the gap there makes each edit cost the distance the
    // gap moves rather than the length of the run; a pass over a run of n glyphs that edits at every step stays linear.
    private GlyphInfo[] _a;
    private int _count;
    private int _gapStart;
    private int _gapLen;

    public GlyphPos[] Pos = [];

    public GlyphBuffer(int capacity)
    {
        _a = new GlyphInfo[Math.Max(capacity, 4)];
        _gapLen = _a.Length;
    }

    public int Count => _count;

    /// <summary>
    /// The bits of every code point put in, when whoever filled the buffer gathered them: below U+0300 no character can be a mark
    /// or a joiner. Negative (all bits) when not gathered.
    /// </summary>
    public int CodePointBits { get; set; } = -1;

    /// <summary>How many records edits have moved, ever; the engine charges the difference to its work budget.</summary>
    public long Moved { get; private set; }

    /// <summary>The record at a logical index. Cheap while a pass edits near it; code that needs the plain array uses <see cref="Info"/>.</summary>
    public ref GlyphInfo this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _a[index < _gapStart ? index : index + _gapLen];
    }

    /// <summary>The records from <paramref name="index"/> (below <see cref="Count"/>) on that lie together: up to the gap or the end.</summary>
    public ReadOnlySpan<GlyphInfo> ContiguousFrom(int index) =>
        index < _gapStart ? _a.AsSpan(index, Math.Min(_gapStart, _count) - index) : _a.AsSpan(index + _gapLen, _count - index);

    /// <summary>
    /// The records as one contiguous array (the gap moved to the end), valid until the next insert or delete. Entries at
    /// <see cref="Count"/> and beyond are stale and nothing reads them.
    /// </summary>
    public GlyphInfo[] Info
    {
        get
        {
            MoveGap(_count);
            return _a;
        }
    }

    /// <summary>Takes an empty buffer with room for <paramref name="capacity"/> records from the calling thread's pool.</summary>
    public static GlyphBuffer Rent(int capacity)
    {
        GlyphBuffer?[]? pool = t_pool;
        if (pool is not null)
        {
            for (int i = 0; i < pool.Length; i++)
            {
                if (pool[i] is { } b)
                {
                    pool[i] = null;
                    if (b._a.Length < capacity)
                    {
                        b._a = new GlyphInfo[capacity];
                    }

                    b.Clear();
                    return b;
                }
            }
        }

        return new GlyphBuffer(capacity);
    }

    /// <summary>Gives a buffer back to the calling thread's pool; the caller must not use it afterwards.</summary>
    public static void Return(GlyphBuffer buffer)
    {
        if (buffer._a.Length > RetainedRecords)
        {
            return;
        }

        buffer.Clear();
        GlyphBuffer?[] pool = t_pool ??= new GlyphBuffer?[PoolSize];
        for (int i = 0; i < pool.Length; i++)
        {
            if (pool[i] is null)
            {
                pool[i] = buffer;
                return;
            }
        }
    }

    private void Clear()
    {
        CodePointBits = -1;
        _count = 0;
        _gapStart = 0;
        _gapLen = _a.Length;
    }

    public void Add(in GlyphInfo g)
    {
        MoveGap(_count);
        if (_gapLen == 0)
        {
            Grow(1);
        }

        _a[_gapStart++] = g;
        _gapLen--;
        _count++;
    }

    /// <summary>Opens <paramref name="n"/> empty slots at <paramref name="index"/>.</summary>
    public void Insert(int index, int n)
    {
        MoveGap(index);
        if (_gapLen < n)
        {
            Grow(n);
        }

        Array.Clear(_a, _gapStart, n);
        _gapStart += n;
        _gapLen -= n;
        _count += n;
    }

    public void RemoveAt(int index)
    {
        MoveGap(index);
        _gapLen++;
        _count--;
    }

    /// <summary>Removes, in one pass, every record whose glyph is <paramref name="limit"/> or above.</summary>
    public void RemoveGlyphsFrom(int limit, int keep = -1)
    {
        GlyphInfo[] a = Info;
        int kept = 0;
        for (int i = 0; i < _count; i++)
        {
            if (a[i].Glyph < limit || a[i].Glyph == keep)
            {
                a[kept++] = a[i];
            }
        }

        _gapStart = _count = kept;
        _gapLen = a.Length - kept;
    }

    // Moves the gap so it starts at logical index `to`.
    private void MoveGap(int to)
    {
        if (to < _gapStart)
        {
            Array.Copy(_a, to, _a, to + _gapLen, _gapStart - to);
        }
        else if (to > _gapStart)
        {
            Array.Copy(_a, _gapStart + _gapLen, _a, _gapStart, to - _gapStart);
        }

        Moved += Math.Abs(to - _gapStart);
        _gapStart = to;
    }

    // Makes room for at least `extra` more records, keeping the gap where it is.
    private void Grow(int extra)
    {
        int length = (int)Math.Min(Math.Max(2L * _a.Length, (long)_count + extra), Array.MaxLength);

        var grown = new GlyphInfo[length];
        Array.Copy(_a, 0, grown, 0, _gapStart);
        int tail = _count - _gapStart;
        Array.Copy(_a, _gapStart + _gapLen, grown, length - tail, tail);
        _a = grown;
        _gapLen = length - _count;
    }

    /// <summary>Prepares the position records once substitution is finished; every glyph starts unattached and unmoved.</summary>
    public void AllocatePositions()
    {
        if (Pos.Length < _count)
        {
            Pos = new GlyphPos[Math.Max(_count, _a.Length)];
        }

        for (int i = 0; i < _count; i++)
        {
            Pos[i] = new GlyphPos { AttachTo = -1 };
        }
    }
}
