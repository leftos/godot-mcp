using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using ModelContextProtocol;

namespace GodotMcp.Server.Tools;

/// <summary>
/// Reads a PNG of any colour type, bit depth and interlace method the PNG specification (third edition) gives into 8-bit RGB
/// or RGBA pixels. Gamma and colour-profile chunks are ignored.
/// </summary>
internal sealed class PngDecoder
{
    private const byte GreyscaleType = 0;
    private const byte RgbType = 2;
    private const byte PaletteType = 3;
    private const byte GreyscaleAlphaType = 4;
    private const byte RgbaType = 6;
    private const uint MaxEdge = 16384;
    private const ulong MaxPixels = 16384 * 16384;
    private const int MaxPaletteBytes = 256 * 3;
    private const int InflateBlock = 81920;

    private static readonly Pass[] Whole = [new(0, 0, 1, 1)];

    /// <summary>Adam7's seven passes, in the order their rows are stored.</summary>
    private static readonly Pass[] Adam7 =
    [
        new(0, 0, 8, 8),
        new(4, 0, 8, 8),
        new(0, 4, 4, 8),
        new(2, 0, 4, 4),
        new(0, 2, 2, 4),
        new(1, 0, 2, 2),
        new(0, 1, 1, 2),
    ];

    private readonly string _path;
    private readonly Header _header;
    private readonly byte[] _palette;

    /// <summary>The alpha of the first palette entries, for a palette image.</summary>
    private readonly byte[] _paletteAlpha;

    /// <summary>The samples of the one transparent colour, at the image's own depth, for a greyscale or RGB image.</summary>
    private readonly ushort[]? _transparentColour;
    private readonly int _channels;
    private readonly byte[] _pixels;

    private PngDecoder(string path, Header header, Chunks chunks)
    {
        _path = path;
        _header = header;
        _palette = chunks.Palette ?? [];
        _paletteAlpha = chunks.Transparency ?? [];
        _transparentColour = header.ColourType == PaletteType ? null : Samples(chunks.Transparency, header.BitDepth);
        _channels = header.StoresAlpha || chunks.Transparency is not null ? 4 : 3;
        _pixels = new byte[header.Width * header.Height * _channels];
    }

    /// <summary>Reads a PNG's bytes.</summary>
    /// <param name="png">The file's bytes.</param>
    /// <param name="path">The file, for the refusal.</param>
    /// <exception cref="McpException">The bytes are not a PNG, or are damaged, or the image is too large.</exception>
    internal static PngImage Decode(byte[] png, string path)
    {
        if (!png.AsSpan().StartsWith(PngImage.Signature))
        {
            throw Refuse(path, "not a PNG (its first bytes are not the PNG signature)");
        }

        Chunks chunks = ReadChunks(png, path);
        Header header = ReadHeader(chunks.Header!, path);
        if ((DescribePalette(header, chunks) ?? DescribeTransparency(header, chunks)) is { } damage)
        {
            throw Refuse(path, $"a damaged PNG: {damage}");
        }

        byte[] raw = Inflate(chunks.Data.ToArray(), (int)header.InflatedLength, path);
        PngDecoder decoder = new(path, header, chunks);
        decoder.ReadPasses(raw);
        return new PngImage(header.Width, header.Height, decoder._channels == 4, decoder._pixels);
    }

    private static McpException Refuse(string path, string what) => new($"crop_screenshot reads PNGs of up to {MaxEdge} px a side; {path} is {what}");

    /// <summary>The chunks this decoder reads, each chunk's CRC checked, up to IEND.</summary>
    private static Chunks ReadChunks(byte[] png, string path)
    {
        Chunks chunks = new();
        int offset = PngImage.Signature.Length;
        while (true)
        {
            (string type, ReadOnlyMemory<byte> body) = ReadChunk(png, ref offset, path);
            if (chunks.Header is null && type != "IHDR")
            {
                throw Refuse(path, $"a PNG whose first chunk is {type}, not IHDR");
            }

            if (type == "IEND")
            {
                return chunks;
            }

            Keep(chunks, type, body, path);
        }
    }

    private static void Keep(Chunks chunks, string type, ReadOnlyMemory<byte> body, string path)
    {
        switch (type)
        {
            case "IHDR" when chunks.Header is not null:
                throw Refuse(path, "a PNG with two IHDR chunks");
            case "IHDR":
                chunks.Header = body.ToArray();
                break;
            case "PLTE":
                chunks.Palette = body.ToArray();
                break;
            case "tRNS":
                chunks.Transparency = body.ToArray();
                break;
            case "IDAT":
                chunks.Data.Write(body.Span);
                break;
        }
    }

    /// <summary>The chunk at <paramref name="offset"/>, its CRC checked, moving the offset past it.</summary>
    private static (string Type, ReadOnlyMemory<byte> Body) ReadChunk(byte[] png, ref int offset, string path)
    {
        if (png.Length - offset < 12)
        {
            throw Refuse(path, "a PNG cut short before its IEND chunk");
        }

        uint length = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset));
        if (length > png.Length - offset - 12)
        {
            throw Refuse(path, "a PNG cut short inside a chunk");
        }

        ReadOnlySpan<byte> typed = png.AsSpan(offset + 4, 4 + (int)length);
        string type = System.Text.Encoding.ASCII.GetString(typed[..4]);
        uint stored = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset + 8 + (int)length));
        if (PngImage.Crc(typed) != stored)
        {
            throw Refuse(path, $"a damaged PNG: its {type} chunk fails its CRC");
        }

        ReadOnlyMemory<byte> body = png.AsMemory(offset + 8, (int)length);
        offset += 12 + (int)length;
        return (type, body);
    }

    /// <summary>The size and format IHDR gives, refusing one no PNG has and one too large, before any pixel is read.</summary>
    private static Header ReadHeader(byte[] header, string path)
    {
        if (header.Length != PngImage.HeaderLength)
        {
            throw Refuse(path, $"a PNG whose IHDR chunk holds {header.Length} bytes, not {PngImage.HeaderLength}");
        }

        uint width = BinaryPrimitives.ReadUInt32BigEndian(header);
        uint height = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
        if ((DescribeFormat(header) ?? DescribeSize(width, height)) is { } what)
        {
            throw Refuse(path, what);
        }

        Header read = new((int)width, (int)height, header[8], header[9], header[12] == 1);
        return read.InflatedLength <= Array.MaxLength
            ? read
            : throw Refuse(path, $"a PNG of {width}x{height} at {read.BitDepth} bits, too large to read");
    }

    /// <summary>
    /// What makes a size one Godot never saves (Godot 4.7.2 core/io/image.h: MAX_WIDTH, MAX_HEIGHT and MAX_PIXELS), checked
    /// before the size is multiplied; null for a size it saves.
    /// </summary>
    private static string? DescribeSize(uint width, uint height)
    {
        if (width == 0 || height == 0)
        {
            return $"a PNG of {width}x{height}";
        }

        bool tooLarge = width > MaxEdge || height > MaxEdge || (ulong)width * height > MaxPixels;
        return tooLarge ? $"a PNG of {width}x{height}, larger than Godot's {MaxEdge} px edge" : null;
    }

    /// <summary>What makes a header's format one the PNG specification does not have; null for one it has.</summary>
    private static string? DescribeFormat(byte[] header)
    {
        byte bitDepth = header[8];
        byte colourType = header[9];
        if (!IsFormat(colourType, bitDepth))
        {
            return $"a damaged PNG: colour type {colourType} at {bitDepth} bits a sample";
        }

        if (header[10] != 0 || header[11] != 0)
        {
            return "a PNG of an unknown compression or filter method";
        }

        return header[12] > 1 ? $"a PNG of unknown interlace method {header[12]}" : null;
    }

    private static bool IsFormat(byte colourType, byte bitDepth) =>
        colourType switch
        {
            GreyscaleType => bitDepth is 1 or 2 or 4 or 8 or 16,
            PaletteType => bitDepth is 1 or 2 or 4 or 8,
            RgbType or GreyscaleAlphaType or RgbaType => bitDepth is 8 or 16,
            _ => false,
        };

    private static string? DescribePalette(Header header, Chunks chunks)
    {
        if (chunks.Palette is not { } palette)
        {
            return header.ColourType == PaletteType ? "a palette image without a PLTE chunk" : null;
        }

        return palette.Length % 3 != 0 || palette.Length > MaxPaletteBytes
            ? $"its PLTE chunk holds {palette.Length} bytes, not up to 256 entries of 3"
            : null;
    }

    private static string? DescribeTransparency(Header header, Chunks chunks)
    {
        if (chunks.Transparency is not { } transparency)
        {
            return null;
        }

        if (header.StoresAlpha)
        {
            return $"a tRNS chunk on colour type {header.ColourType}, which stores its own alpha";
        }

        if (header.ColourType == PaletteType)
        {
            int entries = chunks.Palette!.Length / 3;
            return transparency.Length > entries ? $"its tRNS chunk holds {transparency.Length} bytes, not up to {entries}" : null;
        }

        int needed = header.Samples * 2;
        return transparency.Length != needed ? $"its tRNS chunk holds {transparency.Length} bytes, not {needed}" : null;
    }

    /// <summary>The image data inflated, which must hold exactly <paramref name="length"/> bytes.</summary>
    private static byte[] Inflate(byte[] data, int length, string path)
    {
        try
        {
            using ZLibStream zlib = new(new MemoryStream(data), CompressionMode.Decompress);
            using MemoryStream raw = new();
            byte[] block = new byte[InflateBlock];
            int read;
            while (raw.Length <= length && (read = zlib.Read(block)) > 0)
            {
                raw.Write(block, 0, read);
            }

            return raw.Length == length
                ? raw.ToArray()
                : throw Refuse(path, raw.Length > length ? "a damaged PNG: its image data holds more than its size needs" : TooLittle(raw.Length));
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException)
        {
            throw Refuse(path, $"a damaged PNG: its image data cannot be inflated to its size ({e.Message})");
        }
    }

    private static string TooLittle(long inflated) =>
        $"a damaged PNG: its image data cannot be inflated to its size (it holds {inflated.ToString(CultureInfo.InvariantCulture)} bytes)";

    /// <summary>Undoes every row's filter in place in <paramref name="raw"/> and writes the rows' pixels to the image.</summary>
    private void ReadPasses(byte[] raw)
    {
        byte[] none = new byte[_header.RowBytes(_header.Width)];
        ushort[] samples = new ushort[_header.Width * _header.Samples];
        int offset = 0;
        for (int number = 0; number < _header.Passes.Length; number++)
        {
            Pass pass = _header.Passes[number];
            int columns = pass.Columns(_header.Width);
            int rows = columns == 0 ? 0 : pass.Rows(_header.Height);
            int length = _header.RowBytes(columns);
            for (int row = 0; row < rows; row++)
            {
                byte filter = raw[offset];
                if (filter > 4)
                {
                    string where = _header.Interlaced ? $"row {row} of pass {number + 1}" : $"row {row}";
                    throw Refuse(_path, $"a damaged PNG: {where} has filter type {filter}");
                }

                Span<byte> line = raw.AsSpan(offset + 1, length);
                UnfilterRow(filter, line, row == 0 ? none : raw.AsSpan(offset - length, length), _header.FilterDistance);
                Unpack(line, _header.BitDepth, samples.AsSpan(0, columns * _header.Samples));
                WriteRow(samples, pass, row, columns);
                offset += length + 1;
            }
        }
    }

    private static void UnfilterRow(byte filter, Span<byte> row, ReadOnlySpan<byte> above, int bpp)
    {
        for (int i = 0; i < row.Length; i++)
        {
            int a = i >= bpp ? row[i - bpp] : 0;
            int c = i >= bpp ? above[i - bpp] : 0;
            row[i] += filter switch
            {
                1 => (byte)a,
                2 => above[i],
                3 => (byte)((a + above[i]) / 2),
                4 => Paeth(a, above[i], c),
                _ => 0,
            };
        }
    }

    private static byte Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a);
        int pb = Math.Abs(p - b);
        int pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc)
        {
            return (byte)a;
        }

        return (byte)(pb <= pc ? b : c);
    }

    /// <summary>The samples of an unfiltered row, each at its own depth; a byte holds its first sample in its highest bits.</summary>
    private static void Unpack(ReadOnlySpan<byte> line, int bitDepth, Span<ushort> samples)
    {
        int mask = (1 << bitDepth) - 1;
        for (int i = 0; i < samples.Length; i++)
        {
            int bit = i * bitDepth;
            samples[i] = bitDepth switch
            {
                16 => BinaryPrimitives.ReadUInt16BigEndian(line[(i * 2)..]),
                8 => line[i],
                _ => (ushort)((line[bit / 8] >> (8 - bitDepth - (bit % 8))) & mask),
            };
        }
    }

    private void WriteRow(ReadOnlySpan<ushort> samples, Pass pass, int row, int columns)
    {
        int start = ((pass.Y + (row * pass.StepY)) * _header.Width) + pass.X;
        for (int column = 0; column < columns; column++)
        {
            ReadOnlySpan<ushort> own = samples.Slice(column * _header.Samples, _header.Samples);
            Span<byte> pixel = _pixels.AsSpan((start + (column * pass.StepX)) * _channels, _channels);
            if (_header.ColourType == PaletteType)
            {
                WriteEntry(own[0], pixel);
            }
            else
            {
                WriteColour(own, pixel);
            }
        }
    }

    private void WriteEntry(int index, Span<byte> pixel)
    {
        if (index >= _palette.Length / 3)
        {
            throw Refuse(_path, $"a damaged PNG: a pixel names palette entry {index} of {_palette.Length / 3}");
        }

        _palette.AsSpan(index * 3, 3).CopyTo(pixel);
        if (pixel.Length == 4)
        {
            pixel[3] = index < _paletteAlpha.Length ? _paletteAlpha[index] : byte.MaxValue;
        }
    }

    private void WriteColour(ReadOnlySpan<ushort> samples, Span<byte> pixel)
    {
        bool grey = samples.Length < 3;
        pixel[0] = ToByte(samples[0]);
        pixel[1] = grey ? pixel[0] : ToByte(samples[1]);
        pixel[2] = grey ? pixel[0] : ToByte(samples[2]);
        if (_header.StoresAlpha)
        {
            pixel[3] = ToByte(samples[^1]);
        }
        else if (_transparentColour is not null)
        {
            pixel[3] = samples.SequenceEqual(_transparentColour) ? byte.MinValue : byte.MaxValue;
        }
    }

    /// <summary>A sample scaled to 8 bits; a 16-bit one rounds as libpng's png_set_scale_16 does.</summary>
    private byte ToByte(ushort sample) =>
        _header.BitDepth == 16 ? (byte)(((sample * 255) + 32895) >> 16) : (byte)(sample * (255 / ((1 << _header.BitDepth) - 1)));

    /// <summary>The two-byte samples a tRNS chunk holds, of which only the low <paramref name="bitDepth"/> bits count; null without one.</summary>
    private static ushort[]? Samples(byte[]? transparency, int bitDepth)
    {
        int mask = (1 << bitDepth) - 1;
        return transparency is null ? null : [.. transparency.Chunk(2).Select(pair => (ushort)(BinaryPrimitives.ReadUInt16BigEndian(pair) & mask))];
    }

    private sealed class Chunks
    {
        internal byte[]? Header { get; set; }

        internal byte[]? Palette { get; set; }

        internal byte[]? Transparency { get; set; }

        /// <summary>Every IDAT chunk's data, joined.</summary>
        internal MemoryStream Data { get; } = new();
    }

    private sealed record Header(int Width, int Height, int BitDepth, byte ColourType, bool Interlaced)
    {
        internal bool StoresAlpha => ColourType is GreyscaleAlphaType or RgbaType;

        /// <summary>The samples a pixel stores.</summary>
        internal int Samples { get; } =
            ColourType switch
            {
                RgbType => 3,
                GreyscaleAlphaType => 2,
                RgbaType => 4,
                _ => 1,
            };

        /// <summary>How many bytes back a filter finds the byte to its left: a pixel's bytes, at least one.</summary>
        internal int FilterDistance => Math.Max(1, Samples * BitDepth / 8);

        internal Pass[] Passes => Interlaced ? Adam7 : Whole;

        /// <summary>The bytes the inflated image data must hold: in each pass with a pixel, its rows with a filter byte each.</summary>
        internal long InflatedLength =>
            Passes.Where(pass => pass.Columns(Width) > 0).Sum(pass => (RowBytes(pass.Columns(Width)) + 1L) * pass.Rows(Height));

        internal int RowBytes(int columns) => ((columns * Samples * BitDepth) + 7) / 8;
    }

    /// <summary>The pixels one pass holds: its first column and row, and its steps across and down.</summary>
    private sealed record Pass(int X, int Y, int StepX, int StepY)
    {
        internal int Columns(int width) => (width - X + StepX - 1) / StepX;

        internal int Rows(int height) => (height - Y + StepY - 1) / StepY;
    }
}
