using System.Buffers.Binary;
using System.IO.Compression;
using ModelContextProtocol;

namespace GodotMcp.Server.Tools;

/// <summary>
/// An 8-bit RGB or RGBA image, read from any PNG and written to one that is not interlaced: the pixels row by row from the
/// top-left, three or four bytes each.
/// </summary>
internal sealed class PngImage
{
    internal const int HeaderLength = 13;
    private const byte RgbType = 2;
    private const byte RgbaType = 6;
    internal static readonly byte[] Signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>An image of <paramref name="pixels"/>, row by row, three bytes a pixel, or four with alpha.</summary>
    /// <exception cref="ArgumentException">The pixels do not fill the size exactly.</exception>
    internal PngImage(int width, int height, bool hasAlpha, byte[] pixels)
    {
        Width = width;
        Height = height;
        HasAlpha = hasAlpha;
        Pixels = pixels;
        if ((long)width * height * Channels != pixels.Length)
        {
            throw new ArgumentException(
                $"a {width}x{height} image of {Channels} channels needs {(long)width * height * Channels} bytes, not {pixels.Length}"
            );
        }
    }

    internal int Width { get; }

    internal int Height { get; }

    internal bool HasAlpha { get; }

    /// <summary>The pixels, row by row from the top-left.</summary>
    internal byte[] Pixels { get; }

    internal int Channels => HasAlpha ? 4 : 3;

    /// <summary>Reads a PNG's bytes.</summary>
    /// <param name="png">The file's bytes.</param>
    /// <param name="path">The file, for the refusal.</param>
    /// <exception cref="McpException">The bytes are not a PNG, or are damaged, or the image is too large.</exception>
    internal static PngImage Decode(byte[] png, string path) => PngDecoder.Decode(png, path);

    /// <summary>The image as a PNG of its own colour type: every row unfiltered, the data in one IDAT chunk.</summary>
    internal byte[] Encode()
    {
        int stride = Width * Channels;
        using MemoryStream compressed = new();
        using (ZLibStream zlib = new(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (int y = 0; y < Height; y++)
            {
                zlib.WriteByte(0);
                zlib.Write(Pixels, y * stride, stride);
            }
        }

        byte[] header = new byte[HeaderLength];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)Width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)Height);
        header[8] = 8;
        header[9] = HasAlpha ? RgbaType : RgbType;
        using MemoryStream png = new();
        png.Write(Signature);
        WriteChunk(png, "IHDR"u8, header);
        WriteChunk(png, "IDAT"u8, compressed.ToArray());
        WriteChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    /// <summary>
    /// The <paramref name="width"/> by <paramref name="height"/> pixels from (<paramref name="x"/>, <paramref name="y"/>),
    /// each repeated <paramref name="scale"/> times across and down.
    /// </summary>
    internal PngImage Crop(int x, int y, int width, int height, int scale)
    {
        int stride = Width * Channels;
        int rowLength = width * scale * Channels;
        byte[] pixels = new byte[rowLength * height * scale];
        byte[] row = new byte[rowLength];
        for (int sourceY = 0; sourceY < height; sourceY++)
        {
            int start = ((y + sourceY) * stride) + (x * Channels);
            for (int sourceX = 0; sourceX < width * scale; sourceX++)
            {
                Array.Copy(Pixels, start + (sourceX / scale * Channels), row, sourceX * Channels, Channels);
            }

            for (int copy = 0; copy < scale; copy++)
            {
                row.CopyTo(pixels, ((sourceY * scale) + copy) * rowLength);
            }
        }

        return new PngImage(width * scale, height * scale, HasAlpha, pixels);
    }

    private static void WriteChunk(Stream png, ReadOnlySpan<byte> type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(number, (uint)data.Length);
        png.Write(number);
        byte[] typed = [.. type, .. data];
        png.Write(typed);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc(typed));
        png.Write(number);
    }

    /// <summary>The CRC-32 a PNG chunk carries over its type and data.</summary>
    internal static uint Crc(ReadOnlySpan<byte> bytes)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte value in bytes)
        {
            crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        }

        return ~crc;
    }

    private static uint[] BuildCrcTable()
    {
        uint[] table = new uint[256];
        for (uint n = 0; n < table.Length; n++)
        {
            uint c = n;
            for (int bit = 0; bit < 8; bit++)
            {
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}
