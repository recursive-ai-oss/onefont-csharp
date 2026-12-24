using System.Buffers.Binary;
using System.IO.Compression;
using OneFont.Building;
using OneFont.Fonts;

namespace OneFont;

/// <summary>
/// Packs an sfnt font (TrueType or OpenType) into the web font containers: WOFF 2.0 (W3C Recommendation, Brotli) and WOFF 1.0
/// (W3C Recommendation, zlib). Output is deterministic for a given input and runtime. Only fonts are written; reading a web font back is not part of this class.
/// </summary>
public static class WebFont
{
    private const uint Wof2 = 0x774F4632;
    private const uint Wof1 = 0x774F4646;
    private const int MaxTables = 255;

    private static readonly string[] KnownTags =
    [
        "cmap", "head", "hhea", "hmtx", "maxp", "name", "OS/2", "post", "cvt ", "fpgm", "glyf", "loca", "prep", "CFF ", "VORG", "EBDT",
        "EBLC", "gasp", "hdmx", "kern", "LTSH", "PCLT", "VDMX", "vhea", "vmtx", "BASE", "GDEF", "GPOS", "GSUB", "EBSC", "JSTF", "MATH",
        "CBDT", "CBLC", "COLR", "CPAL", "SVG ", "sbix", "acnt", "avar", "bdat", "bloc", "bsln", "cvar", "fdsc", "feat", "fmtx", "fvar",
        "gvar", "hsty", "just", "lcar", "mort", "morx", "opbd", "prop", "trak", "Zapf", "Silf", "Glat", "Gloc", "Feat", "Sill",
    ];

    /// <summary>
    /// Wraps a font as WOFF 2.0. Tables are stored with the format's null transform (the original bytes) in one Brotli stream, in the sfnt
    /// directory's order, the <c>DSIG</c> table is dropped and bit 11 of the <c>head</c> flags is set, as the format requires of encoders.
    /// </summary>
    /// <param name="sfnt">A single font, not a collection.</param>
    /// <returns>The WOFF2 file.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="sfnt"/> is <see langword="null"/>.</exception>
    /// <exception cref="FontFormatException">The data is not a well-formed sfnt directory, or is a collection.</exception>
    public static byte[] ToWoff2(byte[] sfnt)
    {
        (uint flavor, List<(uint Tag, byte[] Data)> tables) = ReadTables(sfnt);
        tables.RemoveAll(t => t.Tag == SfntWriter.Tag("DSIG"));
        uint headTag = SfntWriter.Tag("head");
        for (int i = 0; i < tables.Count; i++)
        {
            if (tables[i].Tag == headTag && tables[i].Data.Length >= 18)
            {
                byte[] h = (byte[])tables[i].Data.Clone();
                int flags = BinaryPrimitives.ReadUInt16BigEndian(h.AsSpan(16, 2)) | 0x0800;
                BinaryPrimitives.WriteUInt16BigEndian(h.AsSpan(16, 2), (ushort)flags);
                tables[i] = (headTag, h);
            }
        }

        var dir = new ByteWriter(16 * tables.Count);
        var payload = new ByteWriter(1024);
        long sfntSize = 12 + (16L * tables.Count);
        foreach ((uint tag, byte[] data) in tables)
        {
            int known = Array.IndexOf(KnownTags, TagText(tag));
            bool isGlyfOrLoca = tag == SfntWriter.Tag("glyf") || tag == SfntWriter.Tag("loca");

            // glyf and loca use transform version 3 for the null transform; every other table uses version 0.
            int flagByte = (known >= 0 ? known : 63) | (isGlyfOrLoca ? 3 << 6 : 0);
            dir.U8(flagByte);
            if (known < 0)
            {
                dir.U32(tag);
            }

            Base128(dir, (uint)data.Length);
            payload.Bytes(data);
            sfntSize += (data.Length + 3L) & ~3L;
        }

        byte[] compressed = BrotliCompress(payload.ToArray());
        int dirBytes = dir.Length;

        // The file ends on a 4-byte boundary, counted from the start of the file (the compressed block follows a directory of any size).
        long length = (48L + dirBytes + compressed.Length + 3) & ~3L;
        if (length > int.MaxValue)
        {
            throw new InvalidOperationException("The font is too large.");
        }

        var o = new ByteWriter((int)length);
        o.U32(Wof2);
        o.U32(flavor);
        o.U32((uint)length);
        o.U16(tables.Count);
        o.U16(0);
        o.U32((uint)sfntSize);
        o.U32((uint)compressed.Length);
        o.U16(1);
        o.U16(0);
        o.Zeros(20); // no metadata, no private data
        o.Bytes(dir.ToArray());
        o.Bytes(compressed);
        o.Pad4();
        return o.ToArray();
    }

    /// <summary>
    /// Wraps a font as WOFF 1.0: each table zlib-compressed on its own (stored raw when that is not smaller), the table directory of the sfnt kept.
    /// </summary>
    /// <param name="sfnt">A single font, not a collection.</param>
    /// <returns>The WOFF file.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="sfnt"/> is <see langword="null"/>.</exception>
    /// <exception cref="FontFormatException">The data is not a well-formed sfnt directory, or is a collection.</exception>
    public static byte[] ToWoff(byte[] sfnt)
    {
        (uint flavor, List<(uint Tag, byte[] Data)> tables) = ReadTables(sfnt);
        long sfntSize = 12 + (16L * tables.Count);
        var blocks = new List<byte[]>(tables.Count);
        foreach ((uint _, byte[] data) in tables)
        {
            byte[] z = ZlibCompress(data);
            blocks.Add(z.Length < data.Length ? z : data);
            sfntSize += (data.Length + 3L) & ~3L;
        }

        int offset = 44 + (20 * tables.Count);
        var dir = new ByteWriter(20 * tables.Count);
        var body = new ByteWriter(1024);
        for (int i = 0; i < tables.Count; i++)
        {
            dir.U32(tables[i].Tag);
            dir.U32((uint)(offset + body.Length));
            dir.U32((uint)blocks[i].Length);
            dir.U32((uint)tables[i].Data.Length);
            dir.U32(SfntWriter.Checksum(tables[i].Data));
            body.Bytes(blocks[i]);
            body.Pad4();
        }

        long length = offset + (long)body.Length;
        var o = new ByteWriter((int)length);
        o.U32(Wof1);
        o.U32(flavor);
        o.U32((uint)length);
        o.U16(tables.Count);
        o.U16(0);
        o.U32((uint)sfntSize);
        o.U16(1);
        o.U16(0);
        o.Zeros(20);
        o.Bytes(dir.ToArray());
        o.Bytes(body.ToArray());
        return o.ToArray();
    }

    private static (uint Flavor, List<(uint Tag, byte[] Data)> Tables) ReadTables(byte[] sfnt)
    {
        ArgumentNullException.ThrowIfNull(sfnt);
        if (sfnt.Length < 12)
        {
            throw new FontFormatException("The data is too short to be a font.");
        }

        uint flavor = Be.U32(sfnt, 0);
        if (flavor == 0x74746366)
        {
            throw new FontFormatException("A font collection cannot be packed; pass a single font.");
        }

        int n = Be.U16(sfnt, 4);
        if (n == 0 || n > MaxTables || 12L + (16L * n) > sfnt.Length)
        {
            throw new FontFormatException("The font's table directory is invalid.");
        }

        var tables = new List<(uint Tag, byte[] Data)>(n);
        uint prev = 0;
        long total = 0;
        for (int i = 0; i < n; i++)
        {
            int e = 12 + (16 * i);
            uint tag = Be.U32(sfnt, e);
            uint off = Be.U32(sfnt, e + 8);
            uint len = Be.U32(sfnt, e + 12);
            if (i > 0 && tag <= prev)
            {
                throw new FontFormatException("The font's table directory is not in ascending tag order.");
            }

            if (off > sfnt.Length || len > sfnt.Length - off)
            {
                throw new FontFormatException("A table lies outside the font data.");
            }

            // Tables may share bytes, and each is copied and compressed on its own.
            total += len;
            if (total > (2L * sfnt.Length) + 65536)
            {
                throw new FontFormatException("The font's tables overlap too much.");
            }

            prev = tag;
            tables.Add((tag, sfnt.AsSpan((int)off, (int)len).ToArray()));
        }

        return (flavor, tables);
    }

    private static string TagText(uint tag) => string.Create(4, tag, static (s, t) =>
    {
        s[0] = (char)(t >> 24);
        s[1] = (char)((t >> 16) & 0xFF);
        s[2] = (char)((t >> 8) & 0xFF);
        s[3] = (char)(t & 0xFF);
    });

    private static void Base128(ByteWriter w, uint v)
    {
        Span<byte> buf = stackalloc byte[5];
        int n = 0;
        do
        {
            buf[n++] = (byte)(v & 0x7F);
            v >>= 7;
        }
        while (v != 0);

        for (int i = n - 1; i >= 0; i--)
        {
            w.U8(buf[i] | (i > 0 ? 0x80 : 0));
        }
    }

    private static byte[] BrotliCompress(byte[] data)
    {
        // Quality 11 and the 4 MiB window (lgwin 22) give the smallest output; the encoder is deterministic for a given runtime.
        byte[] buffer = new byte[BrotliEncoder.GetMaxCompressedLength(data.Length)];
        if (!BrotliEncoder.TryCompress(data, buffer, out int written, 11, 22))
        {
            throw new InvalidOperationException("Brotli compression failed.");
        }

        return buffer.AsSpan(0, written).ToArray();
    }

    private static byte[] ZlibCompress(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            z.Write(data, 0, data.Length);
        }

        return ms.ToArray();
    }
}
