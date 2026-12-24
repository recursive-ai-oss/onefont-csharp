using OneFont.Fonts;

namespace OneFont.Shaping;

/// <summary>
/// The substitution step of a face with a <c>morx</c> table (Apple TrueType Reference Manual, "The 'morx' Table"): each chain's
/// subtables that the requested features turn on run in order over the glyphs. Every transition of a state machine and every glyph a
/// subtable moves is paid from the run's and the call's budget, and the machines stop where it is used up.
/// </summary>
internal ref struct AatSubstitution
{
    public const int Deleted = 0xFFFF;
    private const int DontAdvance = 0x4000;

    // The glyphs a ligature subtable remembers, and the glyphs one ligature is made of; older ones are forgotten.
    private const int StackSize = 64;

    private readonly GlyphBuffer _buffer;
    private readonly int _numGlyphs;
    private readonly ShapeBudget _budget;
    private readonly int _maxGlyphs;
    private readonly long _start;
    private long _left;

    // Whether the current subtable walks against the logical order, and against the order of layout: then the array the machine
    // runs over is the layout turned round, and "before", "after" and the order within a range are those of the layout.
    private bool _reversed;
    private bool _turned;

    // The current subtable: its bytes and, for a state table, the header fields.
    private ReadOnlySpan<byte> _body;
    private long _classCount;
    private long _classes;
    private long _states;
    private long _entries;

    private AatSubstitution(GlyphBuffer buffer, int numGlyphs, ShapeBudget budget, int textLength)
    {
        _buffer = buffer;
        _numGlyphs = numGlyphs;
        _budget = budget;
        int length = Math.Max(textLength, buffer.Count);
        _maxGlyphs = (int)Math.Min((8L * length) + 256, int.MaxValue / 2);
        _start = _left = budget.AatRunLimit(buffer.Count, budget.AatSubstitutionWork);
    }

    /// <summary>Runs the table over <paramref name="buffer"/>, which holds the run in logical order and is left in logical order.</summary>
    public static void Apply(MorxTable morx, AatTables tables, GlyphBuffer buffer, int numGlyphs, FeatureSet features, bool rtl, bool vertical, ShapeBudget budget, int textLength, bool keepDeleted)
    {
        var run = new AatSubstitution(buffer, numGlyphs, budget, textLength);
        Span<uint> requested = features.Count <= 32 ? stackalloc uint[(2 * 32) + 1] : new uint[(2 * features.Count) + 1];
        requested = requested[..AatFeatures.Request(tables, features, vertical, requested)];
        ReadOnlySpan<byte> table = morx.Data.Span;
        bool reversed = false;
        foreach (MorxChain chain in morx.Chains)
        {
            uint flags = chain.DefaultFlags;

            // The feature entries in order: a requested setting turns its bits off and on; later entries take precedence.
            if (!run.Spend(1 + (chain.FeatureCount >> 2)))
            {
                break;
            }

            for (int i = 0; i < chain.FeatureCount; i++)
            {
                ReadOnlySpan<byte> e = table.Slice(chain.Features + (12 * i), 12);
                if (requested.Contains(Be.U32(e, 0)))
                {
                    flags = (flags & Be.U32(e, 8)) | Be.U32(e, 4);
                }
            }

            foreach (MorxSubtable sub in chain.Subtables)
            {
                if (!run.Spend(1))
                {
                    break;
                }

                // Coverage: 0x80000000 vertical only, 0x20000000 both directions.
                if ((sub.Flags & flags) == 0 || ((sub.Coverage & 0x20000000) == 0 && (sub.Coverage & 0x80000000) != 0 != vertical))
                {
                    continue;
                }

                // Bit 0x10000000 asks for logical order, otherwise the order is that of layout (the reverse of the text in a
                // right-to-left run); bit 0x40000000 turns the chosen order round.
                bool backwards = (sub.Coverage & 0x40000000) != 0 ^ (rtl && (sub.Coverage & 0x10000000) == 0);
                // A subtable of an unknown type changes nothing, and a noncontextual one does the same in either order: neither is
                // worth turning the run round for.
                if (sub.Type is not (0 or 1 or 2 or 4 or 5))
                {
                    continue;
                }

                if (backwards != reversed && sub.Type != 4)
                {
                    if (!run.Spend(buffer.Count >> 1))
                    {
                        break;
                    }

                    Reverse(buffer);
                    reversed = backwards;
                }

                run._reversed = reversed;
                run._turned = reversed != rtl;

                run.Subtable(table.Slice(sub.Start, sub.Length), sub.Type);
            }
        }

        if (reversed)
        {
            Reverse(buffer);
        }

        // Numbers past the last glyph that no later subtable replaced go: they draw nothing and take no room. Deleted glyphs go too,
        // unless a kerx or kern table follows: its state machines see them (class 2), as CoreText's do.
        buffer.RemoveGlyphsFrom(numGlyphs, keepDeleted ? Deleted : -1);
        budget.AatSubstitutionWork += run._start - run._left;
    }

    private static void Reverse(GlyphBuffer buffer) => buffer.Info.AsSpan(0, buffer.Count).Reverse();

    private bool Spend(long units)
    {
        if (units > _left)
        {
            _left = 0;
            return false;
        }

        _left -= units;
        return true;
    }

    private void Subtable(ReadOnlySpan<byte> body, int type)
    {
        _body = body;
        if (type == 4)
        {
            Noncontextual();
            return;
        }

        int header = type switch { 0 => 16, 1 or 5 => 20, 2 => 28, _ => int.MaxValue };
        if (body.Length < header)
        {
            return;
        }

        _classCount = Be.U32(body, 0);
        _classes = Be.U32(body, 4);
        _states = Be.U32(body, 8);
        _entries = Be.U32(body, 12);
        if (_classCount is < 4 or > 0x10000 || _classes >= body.Length || _states >= body.Length || _entries >= body.Length)
        {
            return;
        }

        switch (type)
        {
            case 0:
                Rearrangement();
                break;
            case 1:
                Contextual();
                break;
            case 2:
                Ligature();
                break;
            default:
                Insertion();
                break;
        }
    }

    // One transition: the class of the glyph at i (end of text past the last one) picks the entry of the current state.
    private bool Next(int state, int i, int entrySize, out ReadOnlySpan<byte> entry)
    {
        entry = default;
        if (!Spend(1))
        {
            return false;
        }

        int cls = 0; // end of text
        if (i < _buffer.Count)
        {
            int glyph = _buffer[i].Glyph;
            if (glyph == Deleted)
            {
                cls = 2;
            }
            else
            {
                cls = AatLookup.TryGet(_body[(int)_classes..], glyph, _numGlyphs, 2, out uint value) && value < _classCount ? (int)value : 1;
            }
        }

        long at = _states + (((state * _classCount) + cls) * 2);
        if (at > _body.Length - 2)
        {
            return false;
        }

        at = _entries + ((long)Be.U16(_body, (int)at) * entrySize);
        if (at > _body.Length - entrySize)
        {
            return false;
        }

        entry = _body.Slice((int)at, entrySize);
        return true;
    }

    private void Rearrangement()
    {
        int state = 0;
        int first = 0;
        int last = -1;
        for (int i = 0; ;)
        {
            if (!Next(state, i, 4, out ReadOnlySpan<byte> entry))
            {
                return;
            }

            int flags = Be.U16(entry, 2);
            bool end = i >= _buffer.Count;
            if ((flags & 0x8000) != 0)
            {
                first = i;
            }

            if ((flags & 0x2000) != 0)
            {
                last = Math.Min(i, _buffer.Count - 1);
            }

            if ((flags & 0xF) != 0 && !Rearrange(first, last, flags & 0xF))
            {
                return;
            }

            if (end)
            {
                return;
            }

            state = Be.U16(entry, 0);
            if ((flags & DontAdvance) == 0)
            {
                i++;
            }
        }
    }

    // What each verb does to the range: how many glyphs of its start go to its end and of its end to its start (2 and 3 mean two
    // glyphs, 3 swapped). Verb 1 is Ax => xA, verb 15 ABxCD => DCxBA.
    private static ReadOnlySpan<byte> FromStart => [0, 1, 0, 1, 2, 3, 0, 0, 1, 1, 2, 3, 2, 3, 2, 3];

    private static ReadOnlySpan<byte> FromEnd => [0, 0, 1, 1, 0, 0, 2, 3, 2, 3, 1, 1, 2, 2, 3, 3];

    private bool Rearrange(int first, int last, int verb)
    {
        int l = Math.Min((int)FromStart[verb], 2);
        int r = Math.Min((int)FromEnd[verb], 2);
        int length = last - first + 1;
        if (first >= last || length < l + r)
        {
            return true;
        }

        if (!Spend(length))
        {
            return false;
        }

        Merge(first, last);
        Span<GlyphInfo> range = _buffer.Info.AsSpan(first, length);
        Span<GlyphInfo> head = [default, default];
        Span<GlyphInfo> tail = [default, default];
        if (_turned)
        {
            range.Reverse();
        }

        range[..l].CopyTo(head);
        range[^r..].CopyTo(tail);
        if (FromStart[verb] == 3)
        {
            head.Reverse();
        }

        if (FromEnd[verb] == 3)
        {
            tail.Reverse();
        }

        range[l..^r].CopyTo(range[r..]);
        tail[..r].CopyTo(range);
        head[..l].CopyTo(range[^l..]);
        if (_turned)
        {
            range.Reverse();
        }

        return true;
    }

    // Gives the glyphs from a to b, and any that share a cluster with the ends, the smallest cluster among them: glyphs that were
    // joined or moved past each other can no longer be told apart by character.
    private void Merge(int a, int b)
    {
        int count = _buffer.Count;
        int low = int.MaxValue;
        for (int i = a; i <= b; i++)
        {
            low = Math.Min(low, _buffer[i].Cluster);
        }

        int left = _buffer[a].Cluster;
        int right = _buffer[b].Cluster;
        while (a > 0 && _buffer[a - 1].Cluster == left)
        {
            a--;
        }

        while (b + 1 < count && _buffer[b + 1].Cluster == right)
        {
            b++;
        }

        // Paid after the fact: the next transition finds the budget used up.
        _left -= Math.Min(_left, (b - a) >> 2);
        for (int i = a; i <= b; i++)
        {
            _buffer[i].Cluster = low;
        }
    }

    private void Contextual()
    {
        long tables = Be.U32(_body, 16);
        int state = 0;
        int mark = -1;
        for (int i = 0; ;)
        {
            if (!Next(state, i, 8, out ReadOnlySpan<byte> entry))
            {
                return;
            }

            int flags = Be.U16(entry, 2);
            bool end = i >= _buffer.Count;
            if (mark >= 0)
            {
                Substitute(tables, Be.U16(entry, 4), mark);
            }

            // At the end of the text there is no current glyph.
            if (end)
            {
                return;
            }

            Substitute(tables, Be.U16(entry, 6), i);
            if ((flags & 0x8000) != 0)
            {
                mark = i;
            }

            state = Be.U16(entry, 0);
            if ((flags & DontAdvance) == 0)
            {
                i++;
            }
        }
    }

    // Puts the glyph at i through lookup table `index` of a contextual subtable.
    private void Substitute(long tables, int index, int i)
    {
        long at = tables + (4L * index);
        if (index == 0xFFFF || at > _body.Length - 4)
        {
            return;
        }

        long lookup = tables + Be.U32(_body, (int)at);
        if (lookup < _body.Length)
        {
            Replace(_body[(int)lookup..], i);
        }
    }

    // A value of 0 means no substitution; 0xFFFF deletes the glyph. A value past the font's last glyph is kept: fonts use such
    // numbers to mark a glyph for a later subtable. A 4-byte value (lookup format 10) above 0xFFFF is no glyph number.
    private void Replace(ReadOnlySpan<byte> lookup, int i)
    {
        ref GlyphInfo info = ref _buffer[i];
        if (info.Glyph != Deleted && AatLookup.TryGet(lookup, info.Glyph, _numGlyphs, 2, out uint value)
            && value is > 0 and <= Deleted)
        {
            info.Glyph = (int)value;
        }
    }

    private void Noncontextual()
    {
        for (int i = 0; i < _buffer.Count; i++)
        {
            if (!Spend(1))
            {
                return;
            }

            Replace(_body, i);
        }
    }

    private void Ligature()
    {
        long actions = Be.U32(_body, 16);
        long components = Be.U32(_body, 20);
        long ligatures = Be.U32(_body, 24);
        Span<int> stack = stackalloc int[StackSize]; // a ring of positions
        Span<int> parts = stackalloc int[StackSize];
        int top = 0;
        int depth = 0;
        int state = 0;
        for (int i = 0; ;)
        {
            if (!Next(state, i, 6, out ReadOnlySpan<byte> entry))
            {
                return;
            }

            int flags = Be.U16(entry, 2);
            bool end = i >= _buffer.Count;

            // setComponent: a glyph already on top (seen again after dontAdvance) is not pushed twice.
            if ((flags & 0x8000) != 0 && !end && (depth == 0 || stack[(top + StackSize - 1) % StackSize] != i))
            {
                stack[top] = i;
                top = (top + 1) % StackSize;
                depth = Math.Min(depth + 1, StackSize);
            }

            if ((flags & 0x2000) != 0 && depth > 0)
            {
                long action = actions + (4L * Be.U16(entry, 4));
                long sum = 0;
                int pending = 0; // popped glyphs not yet part of a stored ligature
                int stored = -1; // the ligature that goes back on the stack
                while (depth > 0 && action <= _body.Length - 4)
                {
                    if (!Spend(1))
                    {
                        return;
                    }

                    top = (top + StackSize - 1) % StackSize;
                    depth--;
                    int at = stack[top];
                    uint value = Be.U32(_body, (int)action);
                    action += 4;

                    // The low 30 bits, sign-extended, added to the glyph id index the component table.
                    long component = components + (2L * (_buffer[at].Glyph + ((int)(value << 2) >> 2)));
                    if (component < 0 || component > _body.Length - 2)
                    {
                        break;
                    }

                    sum += Be.U16(_body, (int)component);
                    if (pending < StackSize)
                    {
                        parts[pending++] = at;
                    }

                    // store, or last (which implies storage).
                    if ((value & 0xC0000000) != 0)
                    {
                        long ligature = ligatures + (2 * sum);
                        if (ligature > _body.Length - 2)
                        {
                            break;
                        }

                        Form(parts[..pending], Be.U16(_body, (int)ligature));
                        stored = at;
                        pending = 0;
                    }

                    if ((value & 0x80000000) != 0)
                    {
                        break;
                    }
                }

                // The ligature takes its components' place on the stack.
                if (stored >= 0)
                {
                    stack[top] = stored;
                    top = (top + 1) % StackSize;
                    depth = Math.Min(depth + 1, StackSize);
                }
            }

            if (end)
            {
                return;
            }

            state = Be.U16(entry, 0);
            if ((flags & DontAdvance) == 0)
            {
                i++;
            }
        }
    }

    // Stores a ligature at the last popped glyph (the first of them in processing order) and deletes the others popped since the
    // last store. The ligature stands for the first of their characters; glyphs between the components keep their own.
    private void Form(scoped ReadOnlySpan<int> parts, int ligature)
    {
        int at = parts[^1];
        int end = at;
        int cluster = int.MaxValue;
        foreach (int p in parts)
        {
            end = Math.Max(end, p);
            cluster = Math.Min(cluster, _buffer[p].Cluster);
        }

        if (!Spend(end - at))
        {
            return;
        }

        // Against the logical order the ligature lands after glyphs of later characters, which then have to share its cluster.
        if (_reversed)
        {
            Merge(at, end);
        }

        foreach (int p in parts)
        {
            _buffer[p].Glyph = Deleted;
        }

        _buffer[at].Glyph = ligature;
        _buffer[at].Cluster = Math.Min(_buffer[at].Cluster, cluster);
    }

    private void Insertion()
    {
        long list = Be.U32(_body, 16);
        int state = 0;
        int mark = -1;
        for (int i = 0; ;)
        {
            if (!Next(state, i, 8, out ReadOnlySpan<byte> entry))
            {
                return;
            }

            int flags = Be.U16(entry, 2);
            bool end = i >= _buffer.Count;

            // markedInsertBefore is 0x0400; the count is the low five bits.
            if (mark >= 0 && mark < _buffer.Count)
            {
                int at = (flags & 0x0400) != 0 != _turned ? mark : mark + 1;
                int added = Insert(list, Be.U16(entry, 6), flags & 0x1F, at, mark);
                if (at <= i)
                {
                    i += added;
                }

                if (at <= mark)
                {
                    mark += added;
                }
            }

            // currentInsertBefore is 0x0800; the count is the five bits above the marked count.
            int inserted = 0;
            int current = Math.Min(i, _buffer.Count - 1);
            int newMark = current;
            if (current >= 0 && !end)
            {
                int at = (flags & 0x0800) != 0 != _turned ? current : current + 1;
                inserted = Insert(list, Be.U16(entry, 4), (flags >> 5) & 0x1F, at, current);
                if (at <= current)
                {
                    newMark += inserted;
                }

                if (at <= mark)
                {
                    mark += inserted;
                }
            }

            if ((flags & 0x8000) != 0)
            {
                mark = newMark;
            }

            if (end)
            {
                return;
            }

            state = Be.U16(entry, 0);
            if ((flags & DontAdvance) == 0)
            {
                // The inserted glyphs are not looked at.
                i += inserted + 1;
            }
        }
    }

    // Inserts `count` glyphs of the insertion list from `index` before position `at`, as parts of the glyph at `source`. Returns how
    // many went in: none past the run's growth limit or the budget.
    private int Insert(long list, int index, int count, int at, int source)
    {
        long from = list + (2L * index);
        if (index == 0xFFFF || count == 0 || from > _body.Length - (2 * count)
            || _buffer.Count + count > _maxGlyphs || _budget.Added + count > _budget.MaxAdded)
        {
            return 0;
        }

        GlyphInfo info = _buffer[source];
        long moved = _buffer.Moved;
        if (!Spend(count))
        {
            return 0;
        }

        _buffer.Insert(at, count);
        // The records moved to open the gap are paid for in full: a machine can make the edits jump from end to end of the run.
        _left -= Math.Min(_left, _buffer.Moved - moved);
        _budget.Added += count;
        for (int k = 0; k < count; k++)
        {
            int glyph = Be.U16(_body, (int)from + (2 * (_turned ? count - 1 - k : k)));
            info.Glyph = glyph;
            _buffer[at + k] = info;
        }

        return count;
    }
}
