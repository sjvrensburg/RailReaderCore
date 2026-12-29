using System.Buffers.Binary;
using System.IO.Compression;

namespace RailReader.Core.Services;

/// <summary>
/// The little of PNG that image annotations need: 8-bit, non-interlaced, to and from BGRA (straight
/// alpha). This assembly has no imaging library, and PDFium takes and gives pixels, not PNG files.
/// </summary>
internal static class PngCodec
{
    /// <summary>The most pixels either direction accepts, so a crafted file can't ask for gigabytes.</summary>
    internal const long MaxPixels = 64_000_000;

    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    internal static bool IsPng(ReadOnlySpan<byte> data) => data.StartsWith(Signature);

    /// <summary>Encodes BGRA pixels, without the alpha channel when every pixel is opaque.</summary>
    internal static byte[] Encode(ReadOnlySpan<byte> bgra, int width, int height)
    {
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels || bgra.Length < (long)width * height * 4)
            throw new ArgumentException("Not a BGRA image of that size", nameof(bgra));

        bool opaque = true;
        for (int i = 3; i < width * height * 4 && opaque; i += 4) opaque = bgra[i] == 255;
        int bpp = opaque ? 3 : 4;

        using var ms = new MemoryStream();
        ms.Write(Signature);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8;
        header[9] = (byte)(opaque ? 2 : 6);
        header[10] = header[11] = header[12] = 0;
        WriteChunk(ms, "IHDR"u8, header);

        using var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
        {
            var row = new byte[1 + width * bpp];
            row[0] = 1; // Sub: each byte minus the one a pixel to the left
            for (int y = 0; y < height; y++)
            {
                var src = bgra.Slice(y * width * 4, width * 4);
                byte pr = 0, pg = 0, pb = 0, pa = 0;
                for (int x = 0, o = 1; x < width; x++, o += bpp)
                {
                    byte b = src[x * 4], g = src[x * 4 + 1], r = src[x * 4 + 2], a = src[x * 4 + 3];
                    row[o] = (byte)(r - pr);
                    row[o + 1] = (byte)(g - pg);
                    row[o + 2] = (byte)(b - pb);
                    if (!opaque) row[o + 3] = (byte)(a - pa);
                    (pr, pg, pb, pa) = (r, g, b, a);
                }
                z.Write(row);
            }
        }
        WriteChunk(ms, "IDAT"u8, packed.GetBuffer().AsSpan(0, (int)packed.Length));
        WriteChunk(ms, "IEND"u8, []);
        return ms.ToArray();
    }

    /// <summary>Decodes to BGRA, or false for anything but an 8-bit, non-interlaced PNG.</summary>
    internal static bool TryDecode(ReadOnlySpan<byte> png, out byte[] bgra, out int width, out int height)
    {
        (bgra, width, height) = ([], 0, 0);
        if (!IsPng(png)) return false;
        try
        {
            int colourType = -1;
            byte[] palette = [], paletteAlpha = [];
            using var packed = new MemoryStream();
            for (int pos = 8; pos + 12 <= png.Length;)
            {
                int length = BinaryPrimitives.ReadInt32BigEndian(png[pos..]);
                if (length < 0 || length > png.Length - pos - 12) return false;
                var type = png.Slice(pos + 4, 4);
                var body = png.Slice(pos + 8, length);
                pos += 12 + length;
                if (type.SequenceEqual("IHDR"u8))
                {
                    if (length != 13) return false;
                    width = BinaryPrimitives.ReadInt32BigEndian(body);
                    height = BinaryPrimitives.ReadInt32BigEndian(body[4..]);
                    colourType = body[9];
                    if (width <= 0 || height <= 0 || (long)width * height > MaxPixels || body[8] != 8 || body[12] != 0) return false;
                }
                else if (type.SequenceEqual("PLTE"u8)) palette = body.ToArray();
                else if (type.SequenceEqual("tRNS"u8)) paletteAlpha = body.ToArray();
                else if (type.SequenceEqual("IDAT"u8)) packed.Write(body);
                else if (type.SequenceEqual("IEND"u8)) break;
            }

            int bpp = colourType switch { 0 or 3 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 0 };
            // Transparency given as one colour key is rare, and nothing here writes it.
            if (bpp == 0 || (paletteAlpha.Length > 0 && colourType != 3)) return false;

            packed.Position = 0;
            using var z = new ZLibStream(packed, CompressionMode.Decompress);
            int stride = width * bpp;
            byte[] row = new byte[stride], prior = new byte[stride];
            bgra = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                int filter = z.ReadByte();
                z.ReadExactly(row);
                if (!Unfilter(filter, row, prior, bpp)) return false;
                int o = y * width * 4;
                for (int x = 0; x < width; x++, o += 4)
                {
                    int i = x * bpp;
                    byte r, g, b, a = 255;
                    switch (colourType)
                    {
                        case 2 or 6:
                            (r, g, b) = (row[i], row[i + 1], row[i + 2]);
                            if (colourType == 6) a = row[i + 3];
                            break;
                        case 3:
                            int p = row[i] * 3;
                            if (p + 2 >= palette.Length) return false;
                            (r, g, b) = (palette[p], palette[p + 1], palette[p + 2]);
                            if (row[i] < paletteAlpha.Length) a = paletteAlpha[row[i]];
                            break;
                        default:
                            r = g = b = row[i];
                            if (colourType == 4) a = row[i + 1];
                            break;
                    }
                    (bgra[o], bgra[o + 1], bgra[o + 2], bgra[o + 3]) = (b, g, r, a);
                }
                (row, prior) = (prior, row);
            }
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            return false;
        }
    }

    private static bool Unfilter(int filter, byte[] row, byte[] prior, int bpp)
    {
        if (filter is < 0 or > 4) return false;
        for (int i = 0; filter != 0 && i < row.Length; i++)
        {
            int a = i >= bpp ? row[i - bpp] : 0, b = prior[i], c = i >= bpp ? prior[i - bpp] : 0;
            row[i] += (byte)(filter switch { 1 => a, 2 => b, 3 => (a + b) / 2, _ => Paeth(a, b, c) });
        }
        return true;
    }

    private static int Paeth(int a, int b, int c)
    {
        int pa = Math.Abs(b - c), pb = Math.Abs(a - c), pc = Math.Abs(a + b - 2 * c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static void WriteChunk(Stream s, ReadOnlySpan<byte> type, ReadOnlySpan<byte> body)
    {
        Span<byte> n = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(n, body.Length);
        s.Write(n);
        s.Write(type);
        s.Write(body);
        BinaryPrimitives.WriteUInt32BigEndian(n, Crc(body, Crc(type, 0xFFFFFFFF)) ^ 0xFFFFFFFF);
        s.Write(n);
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static uint Crc(ReadOnlySpan<byte> data, uint crc)
    {
        foreach (byte b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }
}
