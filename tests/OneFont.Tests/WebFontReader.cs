using System.Buffers.Binary;
using System.IO.Compression;
using OneFont.Building;

namespace OneFont.Tests;

/// <summary>
/// A small web font reader for the tests, written from the WOFF and WOFF 2.0 recommendations. It takes the WOFF2 null transform only (which is
/// what WebFont writes) and checks the container strictly, so a malformed file written by WebFont fails here.
/// </summary>
internal static class WebFontReader
{
    private static readonly string[] Known =
    [
        "cmap", "head", "hhea", "hmtx", "maxp", "name", "OS/2", "post", "cvt ", "fpgm", "glyf", "loca", "prep", "CFF ", "VORG", "EBDT",
        "EBLC", "gasp", "hdmx", "kern", "LTSH", "PCLT", "VDMX", "vhea", "vmtx", "BASE", "GDEF", "GPOS", "GSUB", "EBSC", "JSTF", "MATH",
        "CBDT", "CBLC", "COLR", "CPAL", "SVG ", "sbix", "acnt", "avar", "bdat", "bloc", "bsln", "cvar", "fdsc", "feat", "fmtx", "fvar",
        "gvar", "hsty", "just", "lcar", "mort", "morx", "opbd", "prop", "trak", "Zapf", "Silf", "Glat", "Gloc", "Feat", "Sill",
    ];

    public static byte[] Woff2ToSfnt(byte[] w)
    {
        Assert.Equal(0x774F4632u, BinaryPrimitives.ReadUInt32BigEndian(w));
        uint flavor = BinaryPrimitives.ReadUInt32BigEndian(w.AsSpan(4));
        Assert.Equal((uint)w.Length, BinaryPrimitives.ReadUInt32BigEndian(w.AsSpan(8)));
        int n = BinaryPrimitives.ReadUInt16BigEndian(w.AsSpan(12));
        Assert.Equal(0, BinaryPrimitives.ReadUInt16BigEndian(w.AsSpan(14)));
        uint compressedSize = BinaryPrimitives.ReadUInt32BigEndian(w.AsSpan(20));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32BigEndian(w.AsSpan(28)));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32BigEndian(w.AsSpan(40)));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32BigEndian(w.AsSpan(44)));
        int pos = 48;
        var entries = new List<(uint Tag, int Length)>();
        for (int i = 0; i < n; i++)
        {
            int flags = w[pos++];
            uint tag;
            if ((flags & 63) == 63)
            {
                tag = BinaryPrimitives.ReadUInt32BigEndian(w.AsSpan(pos));
                pos += 4;
            }
            else
            {
                tag = SfntWriter.Tag(Known[flags & 63]);
            }

            uint len = Base128(w, ref pos);
            int version = flags >> 6;
            bool glyfLoca = tag == SfntWriter.Tag("glyf") || tag == SfntWriter.Tag("loca");
            Assert.Equal(glyfLoca ? 3 : 0, version);
            entries.Add((tag, (int)len));
        }

        // The compressed block ends exactly at the (4-byte aligned) end of the file: no metadata, no private data, no extra bytes.
        Assert.Equal(w.Length, (pos + (int)compressedSize + 3) & ~3);
        for (int i = pos + (int)compressedSize; i < w.Length; i++)
        {
            Assert.Equal(0, w[i]);
        }

        byte[] raw = new byte[entries.Sum(e => e.Length)];
        using (var br = new BrotliStream(new MemoryStream(w, pos, (int)compressedSize), CompressionMode.Decompress))
        {
            br.ReadExactly(raw);
            Assert.Equal(-1, br.ReadByte());
        }

        var tables = new SortedDictionary<uint, byte[]>();
        int p = 0;
        foreach ((uint tag, int len) in entries)
        {
            tables.Add(tag, raw.AsSpan(p, len).ToArray());
            p += len;
        }

        return SfntWriter.Build(flavor, tables);
    }

    public static byte[] WoffToSfnt(byte[] w)
    {
        Assert.Equal(0x774F4646u, BinaryPrimitives.ReadUInt32BigEndian(w));
        uint flavor = BinaryPrimitives.ReadUInt32BigEndian(w.AsSpan(4));
        Assert.Equal((uint)w.Length, BinaryPrimitives.ReadUInt32BigEndian(w.AsSpan(8)));
        int n = BinaryPrimitives.ReadUInt16BigEndian(w.AsSpan(12));
        var tables = new SortedDictionary<uint, byte[]>();
        for (int i = 0; i < n; i++)
        {
            int e = 44 + (20 * i);
            uint tag = BinaryPrimitives.ReadUInt32BigEndian(w.AsSpan(e));
            int off = (int)BinaryPrimitives.ReadUInt32BigEndian(w.AsSpan(e + 4));
            int comp = (int)BinaryPrimitives.ReadUInt32BigEndian(w.AsSpan(e + 8));
            int orig = (int)BinaryPrimitives.ReadUInt32BigEndian(w.AsSpan(e + 12));
            uint sum = BinaryPrimitives.ReadUInt32BigEndian(w.AsSpan(e + 16));
            Assert.Equal(0, off & 3);
            byte[] data;
            if (comp == orig)
            {
                data = w.AsSpan(off, orig).ToArray();
            }
            else
            {
                data = new byte[orig];
                using var z = new ZLibStream(new MemoryStream(w, off, comp), CompressionMode.Decompress);
                z.ReadExactly(data);
            }

            Assert.Equal(sum, SfntWriter.Checksum(data));
            tables.Add(tag, data);
        }

        return SfntWriter.Build(flavor, tables);
    }

    private static uint Base128(byte[] d, ref int pos)
    {
        uint acc = 0;
        for (int i = 0; i < 5; i++)
        {
            byte b = d[pos++];
            Assert.False(i == 0 && b == 0x80);
            acc = (acc << 7) | (uint)(b & 0x7F);
            if ((b & 0x80) == 0)
            {
                return acc;
            }
        }

        throw new InvalidDataException("UIntBase128 too long");
    }
}
