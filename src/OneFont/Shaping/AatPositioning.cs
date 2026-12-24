using System.Buffers;
using OneFont.Fonts;

namespace OneFont.Shaping;

/// <summary>
/// The positioning step of a face shaped through <c>morx</c>: the subtables of its <c>kerx</c> table, or of Apple's version 1.0
/// <c>kern</c> table, in order (Apple TrueType Reference Manual, "The 'kerx' Table" and "The 'kern' Table"). The glyphs are taken in
/// layout order, which in a right-to-left run is the reverse of the text. Every pair looked up and every transition of a state
/// machine is paid from the run's and the call's budget.
/// </summary>
internal ref struct AatPositioning
{
    private const int CrossReset = -0x8000;

    private readonly AatTables _tables;
    private readonly KerxTable _table;
    private readonly GlyphBuffer _buffer;
    private readonly int _count;
    private readonly int _numGlyphs;
    private readonly bool _rtl;
    private readonly bool _vertical;
    private readonly bool _kerning;
    private readonly long _start;
    private long _left;

    // Cross-stream shifts by buffer position, and where the shift returns to the baseline; rented when a subtable first needs them.
    private int[]? _cross;
    private bool[]? _reset;
    private bool _attached;

    private AatPositioning(AatTables tables, KerxTable table, GlyphBuffer buffer, int numGlyphs, bool rtl, bool vertical, bool kerning, ShapeBudget budget)
    {
        _tables = tables;
        _table = table;
        _buffer = buffer;
        _count = buffer.Count;
        _numGlyphs = numGlyphs;
        _rtl = rtl && !vertical;
        _vertical = vertical;
        _kerning = kerning;
        _start = _left = budget.AatRunLimit(buffer.Count, budget.AatPositioningWork);
    }

    /// <summary>Applies <paramref name="table"/> to the positions of <paramref name="buffer"/>, which holds advances already.</summary>
    /// <remarks><c>kerning</c>: False leaves kerning values out; attachments and cross-stream shifts are placement and stay.</remarks>
    public static void Apply(AatTables tables, KerxTable table, GlyphBuffer buffer, int numGlyphs, bool rtl, bool vertical, bool kerning, ShapeBudget budget)
    {
        var run = new AatPositioning(tables, table, buffer, numGlyphs, rtl, vertical, kerning, budget);
        try
        {
            foreach (KerxSubtable sub in table.Subtables)
            {
                // Also one for the other direction is paid for: every run of a text walks the whole list.
                if (!run.Spend(1))
                {
                    break;
                }

                if (sub.Vertical == vertical)
                {
                    run.Subtable(sub);
                }
            }

            run.Finish();
        }
        finally
        {
            budget.AatPositioningWork += run._start - run._left;
            if (run._cross is not null)
            {
                ArrayPool<int>.Shared.Return(run._cross);
                ArrayPool<bool>.Shared.Return(run._reset!);
            }
        }
    }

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

    // The buffer position of the glyph at place k of the layout.
    private readonly int At(int k) => _rtl ? _count - 1 - k : k;

    private void Subtable(in KerxSubtable sub)
    {
        ReadOnlySpan<byte> data = _table.Data.Span.Slice(sub.Start, sub.Length);
        ReadOnlySpan<byte> body = data[(sub.Body - sub.Start)..];
        switch (sub.Format)
        {
            case 1:
                Contextual(sub, body);
                break;
            case 4 when _table.Extended:
                Attachment(sub, body);
                break;
            case 0 or 2 or 3 or 6 when _kerning || sub.CrossStream:
                Pairs(sub, data, body);
                break;
        }
    }

    private void Pairs(in KerxSubtable sub, ReadOnlySpan<byte> data, ReadOnlySpan<byte> body)
    {
        // A deleted glyph is passed over: the glyphs on either side of it are a pair.
        for (int k = 0, previous = -1; k < _count; k++)
        {
            if (!Spend(1))
            {
                return;
            }

            int right = _buffer[At(k)].Glyph;
            if (right == AatSubstitution.Deleted)
            {
                continue;
            }

            int first = previous;
            previous = k;
            if (first < 0)
            {
                continue;
            }

            int left = _buffer[At(first)].Glyph;

            int value = sub.Format switch
            {
                0 => Ordered(body, left, right),
                2 => _table.Extended ? ExtendedClasses(data, body, left, right) : Classes(data, body, left, right),
                3 => _table.Extended ? 0 : Indices(body, left, right),
                _ => _table.Extended ? Grid(data, body, left, right) : 0,
            };
            if (value == 0)
            {
                continue;
            }

            if (sub.CrossStream)
            {
                Shift(At(k), value);
            }
            else
            {
                Advance(At(first), value);
            }
        }
    }

    private void Advance(int i, int value)
    {
        if (_vertical)
        {
            // A negative value moves glyphs together; YAdvance here counts down the column.
            _buffer.Pos[i].YAdvance += value;
        }
        else
        {
            _buffer.Pos[i].XAdvance += value;
        }
    }

    private void Shift(int i, int value)
    {
        if (_cross is null)
        {
            _cross = ArrayPool<int>.Shared.Rent(_count);
            _reset = ArrayPool<bool>.Shared.Rent(_count);
            _cross.AsSpan(0, _count).Clear();
            _reset.AsSpan(0, _count).Clear();
        }

        if (value == CrossReset)
        {
            _reset![i] = true;
        }
        else
        {
            _cross[i] = (int)Math.Clamp((long)_cross[i] + value, int.MinValue / 2, int.MaxValue / 2);
        }
    }

    // Format 0: pairs sorted by (left, right), six bytes each.
    private readonly int Ordered(ReadOnlySpan<byte> body, int left, int right)
    {
        int header = _table.Extended ? 16 : 8;
        if (body.Length < header)
        {
            return 0;
        }

        long count = _table.Extended ? Be.U32(body, 0) : Be.U16(body, 0);
        uint key = ((uint)left << 16) | (uint)right;
        long lo = 0;
        long hi = Math.Min(count, (body.Length - header) / 6) - 1;
        while (lo <= hi)
        {
            long mid = (lo + hi) >> 1;
            int at = header + (int)(mid * 6);
            uint pair = Be.U32(body, at);
            if (pair < key)
            {
                lo = mid + 1;
            }
            else if (pair > key)
            {
                hi = mid - 1;
            }
            else
            {
                return Be.I16(body, at + 4);
            }
        }

        return 0;
    }

    private static int Value(ReadOnlySpan<byte> d, long at) => at >= 0 && at <= d.Length - 2 ? Be.I16(d, (int)at) : 0;

    // kern format 2: each class table gives a byte offset; together they address the value from the start of the subtable.
    private static int Classes(ReadOnlySpan<byte> data, ReadOnlySpan<byte> body, int left, int right)
    {
        if (body.Length < 8)
        {
            return 0;
        }

        int array = Be.U16(body, 6);
        long at = (long)ClassOffset(data, Be.U16(body, 2), left, array) + ClassOffset(data, Be.U16(body, 4), right, 0);
        return at >= array ? Value(data, at) : 0;
    }

    private static int ClassOffset(ReadOnlySpan<byte> data, int table, int glyph, int missing)
    {
        if (table > data.Length - 4)
        {
            return missing;
        }

        int index = glyph - Be.U16(data, table);
        long at = table + 4 + (2L * index);
        return index >= 0 && index < Be.U16(data, table + 2) && at <= data.Length - 2 ? Be.U16(data, (int)at) : missing;
    }

    // kern format 3: a class per glyph on each side indexes a table of indices into the values.
    private static int Indices(ReadOnlySpan<byte> body, int left, int right)
    {
        if (body.Length < 6)
        {
            return 0;
        }

        int glyphs = Be.U16(body, 0);
        int values = body[2];
        int lefts = body[3];
        int rights = body[4];
        int leftClasses = 6 + (2 * values);
        long index = leftClasses + (2L * glyphs);
        if (left >= glyphs || right >= glyphs || index + ((long)lefts * rights) > body.Length)
        {
            return 0;
        }

        int l = body[leftClasses + left];
        int r = body[leftClasses + glyphs + right];
        if (l >= lefts || r >= rights)
        {
            return 0;
        }

        int v = body[(int)index + (l * rights) + r];
        return v < values ? Be.I16(body, 6 + (2 * v)) : 0;
    }

    // kerx format 2: lookup tables give each side's byte offset into the array.
    private readonly int ExtendedClasses(ReadOnlySpan<byte> data, ReadOnlySpan<byte> body, int left, int right)
    {
        if (body.Length < 16)
        {
            return 0;
        }

        uint leftTable = Be.U32(body, 4);
        uint rightTable = Be.U32(body, 8);
        long array = Be.U32(body, 12);
        if (leftTable >= data.Length || rightTable >= data.Length)
        {
            return 0;
        }

        bool l = AatLookup.TryGet(data[(int)leftTable..], left, _numGlyphs, 2, out uint row);
        bool r = AatLookup.TryGet(data[(int)rightTable..], right, _numGlyphs, 2, out uint column);
        return l || r ? Value(data, array + row + column) : 0;
    }

    // kerx format 6: lookup tables give a row (already multiplied by the column count) and a column.
    private readonly int Grid(ReadOnlySpan<byte> data, ReadOnlySpan<byte> body, int left, int right)
    {
        if (body.Length < 20)
        {
            return 0;
        }

        bool wide = (Be.U32(body, 0) & 1) != 0;
        int size = wide ? 4 : 2;
        uint rows = Be.U32(body, 8);
        uint columns = Be.U32(body, 12);
        long array = Be.U32(body, 16);
        if (rows >= data.Length || columns >= data.Length)
        {
            return 0;
        }

        AatLookup.TryGet(data[(int)rows..], left, _numGlyphs, size, out uint row);
        AatLookup.TryGet(data[(int)columns..], right, _numGlyphs, size, out uint column);
        long at = array + (((long)row + column) * size);
        if (at < 0 || at > data.Length - size)
        {
            return 0;
        }

        return wide ? Math.Clamp(Be.I32(data, (int)at), short.MinValue, short.MaxValue) : Be.I16(data, (int)at);
    }

    // Format 1: a state table pushes glyphs on a stack; an action gives each popped glyph a value, the last one marked odd.
    private void Contextual(in KerxSubtable sub, ReadOnlySpan<byte> body)
    {
        bool extended = _table.Extended;
        if (body.Length < (extended ? 20 : 10))
        {
            return;
        }

        long values = extended ? Be.U32(body, 16) : Be.U16(body, 8);
        Span<int> stack = stackalloc int[8];
        int depth = 0;
        var machine = new Machine(body, extended, extended ? 6 : 4);
        for (int p = 0; machine.Valid;)
        {
            int i = p < _count ? At(sub.Backwards ? _count - 1 - p : p) : -1;
            if (!Spend(1) || !machine.TryGet(i < 0 ? -1 : _buffer[i].Glyph, _numGlyphs, out ReadOnlySpan<byte> entry))
            {
                return;
            }

            int flags = Be.U16(entry, 2);
            if (extended && (flags & 0x2000) != 0)
            {
                depth = 0;
            }

            if ((flags & 0x8000) != 0 && i >= 0)
            {
                if (depth == stack.Length)
                {
                    stack[1..].CopyTo(stack);
                    depth--;
                }

                stack[depth++] = i;
            }

            long at = -1;
            if (extended)
            {
                int index = Be.U16(entry, 4);
                if (index != 0xFFFF)
                {
                    at = values + (2L * index);
                }
            }
            else if ((flags & 0x3FFF) != 0)
            {
                at = flags & 0x3FFF;
            }

            while (at >= 0 && at <= body.Length - 2 && depth > 0)
            {
                if (!Spend(1))
                {
                    return;
                }

                int value = Be.I16(body, (int)at);
                at += 2;

                // kern marks the last value of a list by making it odd; kerx values are whole, and 0xFFFF ends the list.
                if (extended && value == -1)
                {
                    break;
                }

                int glyph = stack[--depth];
                int amount = extended ? value : value & ~1;
                if (sub.CrossStream)
                {
                    Shift(glyph, amount);
                }
                else if (_kerning && amount != 0)
                {
                    // The popped glyph and all after it move.
                    Advance(glyph, amount);
                    if (_vertical)
                    {
                        _buffer.Pos[glyph].YOffset -= amount;
                    }
                    else
                    {
                        _buffer.Pos[glyph].XOffset += amount;
                    }
                }

                if (!extended && (value & 1) != 0)
                {
                    break;
                }
            }

            if (p >= _count)
            {
                return;
            }

            machine.State = Be.U16(entry, 0);
            if ((flags & 0x4000) == 0)
            {
                p++;
            }
        }
    }

    // Format 4: a state table marks a glyph and attaches a later one to it, by anchor points of 'ankr' or by coordinates.
    private void Attachment(in KerxSubtable sub, ReadOnlySpan<byte> body)
    {
        if (body.Length < 20)
        {
            return;
        }

        uint header = Be.U32(body, 16);
        int type = (int)(header >> 30);
        long actions = header & 0x00FFFFFF;
        var machine = new Machine(body, true, 6);
        int mark = -1;
        for (int p = 0; machine.Valid;)
        {
            int i = p < _count ? At(sub.Backwards ? _count - 1 - p : p) : -1;
            if (!Spend(1) || !machine.TryGet(i < 0 ? -1 : _buffer[i].Glyph, _numGlyphs, out ReadOnlySpan<byte> entry))
            {
                return;
            }

            int flags = Be.U16(entry, 2);
            int index = Be.U16(entry, 4);
            if (index != 0xFFFF && mark >= 0 && i >= 0 && i != mark)
            {
                Attach(body, type, actions, index, mark, i);
            }

            if ((flags & 0x8000) != 0 && i >= 0)
            {
                mark = i;
            }

            if (p >= _count)
            {
                return;
            }

            machine.State = Be.U16(entry, 0);
            if ((flags & 0x4000) == 0)
            {
                p++;
            }
        }
    }

    // Action type 1 names anchor points of the two glyphs, type 2 gives their coordinates; type 0 (outline points) is not applied.
    private void Attach(ReadOnlySpan<byte> body, int type, long actions, int index, int mark, int current)
    {
        int size = type == 2 ? 8 : 4;
        long at = actions + ((long)index * size);
        if (type is not (1 or 2) || at > body.Length - size)
        {
            return;
        }

        ReadOnlySpan<byte> a = body.Slice((int)at, size);
        int x;
        int y;
        if (type == 1)
        {
            if (!_tables.TryGetAnchor(_buffer[mark].Glyph, Be.U16(a, 0), _numGlyphs, out int markX, out int markY)
                || !_tables.TryGetAnchor(_buffer[current].Glyph, Be.U16(a, 2), _numGlyphs, out int currentX, out int currentY))
            {
                return;
            }

            x = markX - currentX;
            y = markY - currentY;
        }
        else
        {
            x = Be.I16(a, 0) - Be.I16(a, 4);
            y = Be.I16(a, 2) - Be.I16(a, 6);
        }

        ref GlyphPos pos = ref _buffer.Pos[current];
        pos.AttachTo = mark;
        pos.AttachX = x;
        pos.AttachY = y;
        _attached = true;
    }

    // Turns attachments into offsets and adds the cross-stream shifts, walking the glyphs in layout order.
    private void Finish()
    {
        GlyphPos[] pos = _buffer.Pos;

        // Attachments are placed in horizontal runs only.
        if (_attached && !_vertical)
        {
            long[] origin = ArrayPool<long>.Shared.Rent(_count);
            long x = 0;
            for (int k = 0; k < _count; k++)
            {
                int i = At(k);
                origin[i] = x;
                x += pos[i].XAdvance;
            }

            for (int k = 0; k < _count; k++)
            {
                ref GlyphPos p = ref pos[At(k)];
                int t = p.AttachTo;
                if (t >= 0)
                {
                    p.XOffset = (int)Math.Clamp(pos[t].XOffset + (long)p.AttachX - (origin[At(k)] - origin[t]), int.MinValue / 2, int.MaxValue / 2);
                    p.YOffset = (int)Math.Clamp(pos[t].YOffset + (long)p.AttachY, int.MinValue / 2, int.MaxValue / 2);
                }
            }

            ArrayPool<long>.Shared.Return(origin);
        }

        for (int i = 0; i < _count; i++)
        {
            pos[i].AttachTo = -1;
        }

        if (_cross is null)
        {
            return;
        }

        long shift = 0;
        for (int k = 0; k < _count; k++)
        {
            int i = At(k);
            if (_reset![i])
            {
                shift = 0;
            }

            shift = Math.Clamp(shift + _cross[i], int.MinValue / 2, int.MaxValue / 2);
            if (_vertical)
            {
                pos[i].XOffset += (int)shift;
            }
            else
            {
                pos[i].YOffset += (int)shift;
            }
        }
    }

    // A state table of either form: 32-bit offsets and 16-bit entry indices (kerx), or 16-bit offsets, byte classes and states
    // named by their byte offset (kern).
    private ref struct Machine
    {
        private readonly ReadOnlySpan<byte> _d;
        private readonly bool _extended;
        private readonly int _entrySize;
        private readonly long _classCount;
        private readonly long _classes;
        private readonly long _states;
        private readonly long _entries;

        public Machine(ReadOnlySpan<byte> d, bool extended, int entrySize)
        {
            _d = d;
            _extended = extended;
            _entrySize = entrySize;
            _classCount = extended ? Be.U32(d, 0) : Be.U16(d, 0);
            _classes = extended ? Be.U32(d, 4) : Be.U16(d, 2);
            _states = extended ? Be.U32(d, 8) : Be.U16(d, 4);
            _entries = extended ? Be.U32(d, 12) : Be.U16(d, 6);
            Valid = _classCount is >= 4 and <= 0x10000 && _classes < d.Length && _states < d.Length && _entries < d.Length;
            State = extended ? 0 : (int)_states;
        }

        public bool Valid { get; }

        public int State { get; set; }

        // glyph is -1 at the end of the text.
        public readonly bool TryGet(int glyph, int numGlyphs, out ReadOnlySpan<byte> entry)
        {
            entry = default;
            int cls = 0;
            if (glyph == AatSubstitution.Deleted)
            {
                cls = 2;
            }
            else if (glyph >= 0)
            {
                cls = 1;
                if (_extended)
                {
                    if (AatLookup.TryGet(_d[(int)_classes..], glyph, numGlyphs, 2, out uint value) && value < _classCount)
                    {
                        cls = (int)value;
                    }
                }
                else if (_classes <= _d.Length - 4)
                {
                    int index = glyph - Be.U16(_d, (int)_classes);
                    long at = _classes + 4 + index;
                    if (index >= 0 && index < Be.U16(_d, (int)_classes + 2) && at < _d.Length && _d[(int)at] < _classCount)
                    {
                        cls = _d[(int)at];
                    }
                }
            }

            long index2 = _extended ? _states + (((State * _classCount) + cls) * 2) : State + (long)cls;
            if (index2 > _d.Length - (_extended ? 2 : 1))
            {
                return false;
            }

            long e = _entries + ((long)(_extended ? Be.U16(_d, (int)index2) : _d[(int)index2]) * _entrySize);
            if (e > _d.Length - _entrySize)
            {
                return false;
            }

            entry = _d.Slice((int)e, _entrySize);
            return true;
        }
    }
}
