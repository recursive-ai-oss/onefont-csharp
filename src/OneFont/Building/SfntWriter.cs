using System.Buffers.Binary;

namespace OneFont.Building;

/// <summary>Assembles tables into an sfnt file: sorted directory, 4-byte aligned tables, table checksums and the head checksum adjustment.</summary>
internal static class SfntWriter
{
    public const uint TrueTypeVersion = 0x00010000;
    public const uint CffVersion = 0x4F54544F;

    public static uint Tag(string s)
    {
        uint v = 0;
        for (int i = 0; i < 4; i++)
        {
            v = (v << 8) | (i < s.Length ? s[i] : (uint)' ');
        }

        return v;
    }

    public static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        int i = 0;
        for (; i + 4 <= data.Length; i += 4)
        {
            sum += BinaryPrimitives.ReadUInt32BigEndian(data.Slice(i, 4));
        }

        if (i < data.Length)
        {
            Span<byte> last = stackalloc byte[4];
            data[i..].CopyTo(last);
            sum += BinaryPrimitives.ReadUInt32BigEndian(last);
        }

        return sum;
    }

    /// <summary>Builds the file. Table arrays are owned by the caller; the <c>head</c> array is modified (checksum adjustment).</summary>
    public static byte[] Build(uint version, SortedDictionary<uint, byte[]> tables)
    {
        int n = tables.Count;
        int dirEnd = 12 + (16 * n);
        long total = dirEnd;
        foreach (byte[] t in tables.Values)
        {
            total += (t.Length + 3L) & ~3L;
        }

        if (total > int.MaxValue)
        {
            throw new InvalidOperationException("The font is too large.");
        }

        uint headTag = Tag("head");
        if (tables.TryGetValue(headTag, out byte[]? head) && head.Length >= 12)
        {
            BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(8, 4), 0);
        }

        var w = new ByteWriter((int)total);
        w.U32(version);
        int entrySelector = 0;
        while ((1 << (entrySelector + 1)) <= n)
        {
            entrySelector++;
        }

        int searchRange = (1 << entrySelector) * 16;
        w.U16(n);
        w.U16(searchRange);
        w.U16(entrySelector);
        w.U16((n * 16) - searchRange);
        int offset = dirEnd;
        foreach (KeyValuePair<uint, byte[]> t in tables)
        {
            w.U32(t.Key);
            w.U32(Checksum(t.Value));
            w.U32((uint)offset);
            w.U32((uint)t.Value.Length);
            offset += (t.Value.Length + 3) & ~3;
        }

        foreach (byte[] t in tables.Values)
        {
            w.Bytes(t);
            w.Pad4();
        }

        byte[] file = w.ToArray();
        if (head is not null && head.Length >= 12)
        {
            uint adj = 0xB1B0AFBA - Checksum(file);
            int headOffset = 0;
            int off = dirEnd;
            foreach (KeyValuePair<uint, byte[]> t in tables)
            {
                if (t.Key == headTag)
                {
                    headOffset = off;
                    break;
                }

                off += (t.Value.Length + 3) & ~3;
            }

            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(headOffset + 8, 4), adj);
            BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(8, 4), adj);
        }

        return file;
    }
}
