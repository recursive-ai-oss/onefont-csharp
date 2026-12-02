using System.Buffers.Binary;

namespace OneFont.Building;

/// <summary>A growable big-endian byte buffer for writing font tables.</summary>
internal sealed class ByteWriter
{
    private byte[] _buf;

    public ByteWriter(int capacity = 256)
    {
        _buf = new byte[Math.Max(16, capacity)];
    }

    public int Length { get; private set; }

    private void Ensure(int extra)
    {
        long need = (long)Length + extra;
        if (need > Array.MaxLength)
        {
            throw new InvalidOperationException("The font table is too large.");
        }

        if (need > _buf.Length)
        {
            Array.Resize(ref _buf, (int)Math.Min(Array.MaxLength, Math.Max(need, (long)_buf.Length * 2)));
        }
    }

    public void U8(int v)
    {
        Ensure(1);
        _buf[Length++] = (byte)v;
    }

    public void U16(int v)
    {
        Ensure(2);
        BinaryPrimitives.WriteUInt16BigEndian(_buf.AsSpan(Length), (ushort)v);
        Length += 2;
    }

    public void I16(int v)
    {
        Ensure(2);
        BinaryPrimitives.WriteInt16BigEndian(_buf.AsSpan(Length), (short)v);
        Length += 2;
    }

    public void U32(uint v)
    {
        Ensure(4);
        BinaryPrimitives.WriteUInt32BigEndian(_buf.AsSpan(Length), v);
        Length += 4;
    }

    public void I32(int v) => U32((uint)v);

    public void Tag(string tag)
    {
        for (int i = 0; i < 4; i++)
        {
            U8(i < tag.Length ? tag[i] : ' ');
        }
    }

    public void Bytes(ReadOnlySpan<byte> b)
    {
        Ensure(b.Length);
        b.CopyTo(_buf.AsSpan(Length));
        Length += b.Length;
    }

    public void Zeros(int n)
    {
        Ensure(n);
        Array.Clear(_buf, Length, n);
        Length += n;
    }

    public void Pad4()
    {
        int pad = (4 - (Length & 3)) & 3;
        Zeros(pad);
    }

    public void PutU16At(int position, int v) => BinaryPrimitives.WriteUInt16BigEndian(_buf.AsSpan(position), (ushort)v);

    public void PutU32At(int position, uint v) => BinaryPrimitives.WriteUInt32BigEndian(_buf.AsSpan(position), v);

    public byte[] ToArray() => _buf.AsSpan(0, Length).ToArray();
}
