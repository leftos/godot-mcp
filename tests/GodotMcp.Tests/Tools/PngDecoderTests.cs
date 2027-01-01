using GodotMcp.Server.Tools;
using static GodotMcp.Tests.Tools.PngImageTests;

namespace GodotMcp.Tests.Tools;

/// <summary>PngDecoder: every colour type, bit depth, filter and interlace method, and the two kinds of tRNS chunk.</summary>
public sealed class PngDecoderTests
{
    private static readonly (int Width, int Height)[] Sizes = [(1, 1), (5, 3), (9, 9)];

    /// <summary>The PNG specification's Adam7 passes: the first column and row of each, and its steps across and down.</summary>
    private static readonly (int X, int Y, int StepX, int StepY)[] Adam7 =
    [
        (0, 0, 8, 8),
        (4, 0, 8, 8),
        (0, 4, 4, 8),
        (2, 0, 4, 4),
        (0, 2, 2, 4),
        (1, 0, 2, 2),
        (0, 1, 1, 2),
    ];

    /// <summary>Every pair of colour type and bit depth a PNG may have, interlaced and not.</summary>
    public static TheoryData<byte, byte, bool> Formats()
    {
        TheoryData<byte, byte, bool> formats = [];
        (byte ColourType, byte[] BitDepths)[] types = [(0, [1, 2, 4, 8, 16]), (2, [8, 16]), (3, [1, 2, 4, 8]), (4, [8, 16]), (6, [8, 16])];
        foreach ((byte colourType, byte[] bitDepths) in types)
        {
            foreach (byte bitDepth in bitDepths)
            {
                formats.Add(colourType, bitDepth, false);
                formats.Add(colourType, bitDepth, true);
            }
        }

        return formats;
    }

    [Theory]
    [InlineData("1")]
    [InlineData("L")]
    [InlineData("LA")]
    [InlineData("P")]
    [InlineData("P with transparency")]
    [InlineData("I;16")]
    [InlineData("RGB with a transparent colour")]
    public void APngPillowWroteDecodesToThePixelsItWasGiven(string mode)
    {
        PillowImage image = Pillow[mode];
        byte[] expected = Convert.FromHexString(image.Pixels);

        var read = PngImage.Decode(Convert.FromBase64String(image.Png), "pillow.png");

        Assert.Equal((5, 3, expected.Length == 5 * 3 * 4), (read.Width, read.Height, read.HasAlpha));
        Assert.Equal(expected, read.Pixels);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void EveryFormatDecodesWithEveryFilter(byte colourType, byte bitDepth, bool interlaced)
    {
        Assert.All(
            Sizes,
            size =>
            {
                Format format = new(colourType, bitDepth, interlaced);

                var read = PngImage.Decode(Encode(format, size.Width, size.Height), "format.png");

                Assert.Equal((size.Width, size.Height, colourType is 4 or 6), (read.Width, read.Height, read.HasAlpha));
                Assert.Equal(Expected(format, size.Width, size.Height), read.Pixels);
            }
        );
    }

    [Fact]
    public void AGreyscaleTransparentValueIsComparedAtItsOwnDepth()
    {
        byte[] raw = [0, 0x80, 0x00, 0x80, 0x01];

        var read = PngImage.Decode(Png(Header(2, 1, 16, 0, 0), raw, ("tRNS", [0x80, 0x01])), "key.png");

        Assert.True(read.HasAlpha);
        Assert.Equal([128, 128, 128, 255, 128, 128, 128, 0], read.Pixels);
    }

    [Fact]
    public void AnRgbTransparentColourMatchesOnlyWhenAllThreeSamplesDo()
    {
        byte[] raw = [0, 0x80, 0x00, 0, 0, 0xFF, 0xFF, 0x80, 0x00, 0, 1, 0xFF, 0xFF];

        var read = PngImage.Decode(Png(Header(2, 1, 16, 2, 0), raw, ("tRNS", [0x80, 0x00, 0, 1, 0xFF, 0xFF])), "key.png");

        Assert.Equal([128, 0, 255, 255, 128, 0, 255, 0], read.Pixels);
    }

    [Fact]
    public void AGreyscaleTransparentValueBelowAByteMakesItsPixelsTransparent()
    {
        var read = PngImage.Decode(Png(Header(4, 1, 2, 0, 0), [0, 0b00_01_10_11], ("tRNS", [0, 2])), "key.png");

        Assert.Equal([0, 0, 0, 255, 85, 85, 85, 255, 170, 170, 170, 0, 255, 255, 255, 255], read.Pixels);
    }

    [Fact]
    public void AnRgbTransparentColourUsesOnlyTheBitsOfItsDepth()
    {
        byte[] raw = [0, 255, 255, 255, 255, 255, 254];

        var read = PngImage.Decode(Png(Header(2, 1, 8, 2, 0), raw, ("tRNS", [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF])), "key.png");

        Assert.Equal([255, 255, 255, 0, 255, 255, 254, 255], read.Pixels);
    }

    [Fact]
    public void AGreyscaleTransparentValueUsesOnlyTheBitsOfItsDepth()
    {
        var read = PngImage.Decode(Png(Header(3, 1, 4, 0, 0), [0, 0xF0, 0xE0], ("tRNS", [0xFF, 0xFF])), "key.png");

        Assert.Equal([255, 255, 255, 0, 0, 0, 0, 255, 238, 238, 238, 255], read.Pixels);
    }

    /// <summary>The image of <see cref="Sample"/>'s values, each row filtered with the next filter type.</summary>
    private static byte[] Encode(Format format, int width, int height)
    {
        byte[] raw = format.Interlaced
            ? [.. Adam7.SelectMany((pass, number) => Pass(format, Steps(pass.X, width, pass.StepX), Steps(pass.Y, height, pass.StepY), number))]
            : Pass(format, Steps(0, width, 1), Steps(0, height, 1), 0);
        byte[] header = Header(width, height, format.BitDepth, format.ColourType, (byte)(format.Interlaced ? 1 : 0));
        return format.ColourType == 3 ? Png(header, raw, ("PLTE", Palette(format.BitDepth))) : Png(header, raw);
    }

    private static int[] Steps(int start, int end, int step) => [.. Enumerable.Range(0, end).Where(at => at >= start && (at - start) % step == 0)];

    /// <summary>The filtered rows of the pixels at <paramref name="columns"/> and <paramref name="rows"/>; none for a pass with no column.</summary>
    private static byte[] Pass(Format format, int[] columns, int[] rows, int firstFilter)
    {
        if (columns.Length == 0)
        {
            return [];
        }

        int bpp = Math.Max(1, format.Channels * format.BitDepth / 8);
        byte[][] lines = [.. rows.Select(y => Pack([.. columns.SelectMany(x => Samples(format, x, y))], format.BitDepth))];
        return [.. lines.SelectMany((line, row) => Filter(firstFilter + row, line, row == 0 ? new byte[line.Length] : lines[row - 1], bpp))];
    }

    private static IEnumerable<int> Samples(Format format, int x, int y) =>
        Enumerable.Range(0, format.Channels).Select(channel => Sample(format, x, y, channel));

    /// <summary>The samples as bytes, each in <paramref name="bitDepth"/> bits from the highest down, the last byte filled with zeros.</summary>
    private static byte[] Pack(int[] samples, int bitDepth)
    {
        string bits = string.Concat(samples.Select(sample => Convert.ToString(sample, 2).PadLeft(bitDepth, '0')));
        return [.. bits.Chunk(8).Select(chunk => Convert.ToByte(new string(chunk).PadRight(8, '0'), 2))];
    }

    private static int Sample(Format format, int x, int y, int channel) =>
        ((x * 12007) + (y * 30011) + (channel * 7919) + 257) % (1 << format.BitDepth);

    private static byte[] Palette(int bitDepth) => [.. Enumerable.Range(0, 1 << bitDepth).SelectMany(Entry)];

    private static byte[] Entry(int index) => [(byte)index, (byte)(255 - index), (byte)(index * 7)];

    private static byte[] Expected(Format format, int width, int height) =>
        [.. Enumerable.Range(0, width * height).SelectMany(i => ExpectedPixel(format, i % width, i / width))];

    private static byte[] ExpectedPixel(Format format, int x, int y)
    {
        byte[] samples = [.. Samples(format, x, y).Select(sample => EightBits(sample, format.BitDepth))];
        return format.ColourType switch
        {
            0 => [samples[0], samples[0], samples[0]],
            3 => Entry(Sample(format, x, y, 0)),
            4 => [samples[0], samples[0], samples[0], samples[1]],
            _ => samples,
        };
    }

    private static byte EightBits(int sample, int bitDepth) => (byte)Math.Round(sample * 255.0 / ((1 << bitDepth) - 1));

    private sealed record Format(byte ColourType, byte BitDepth, bool Interlaced)
    {
        internal int Channels =>
            ColourType switch
            {
                2 => 3,
                4 => 2,
                6 => 4,
                _ => 1,
            };
    }

    /// <summary>A 5x3 PNG as base64, and in hex the RGB or RGBA pixels it was made from.</summary>
    private sealed record PillowImage(string Png, string Pixels);

    /// <summary>Files Pillow 13.0.0 wrote, by Pillow's name for the image mode.</summary>
    private static readonly Dictionary<string, PillowImage> Pillow = new()
    {
        ["1"] = new(
            "iVBORw0KGgoAAAANSUhEUgAAAAUAAAADAQAAAABzTfhVAAAADklEQVR4nGMIYFjBEAAAA94BSXfAiOEAAAAASUVORK5CYII=",
            "000000FFFFFF000000FFFFFF000000FFFFFF000000FFFFFF000000FFFFFF000000FFFFFF000000FFFFFF000000"
        ),
        ["L"] = new(
            "iVBORw0KGgoAAAANSUhEUgAAAAUAAAADCAAAAAB+XZokAAAAGElEQVR4nGPkVlVVVWU8AiJZdt7bqaoKACBqBJix4ylPAAAAAElFTkSuQmCC",
            "0B0B0B3030305555557A7A7A9F9F9FC4C4C4E9E9E90E0E0E3333335858587D7D7DA2A2A2C7C7C7ECECEC111111"
        ),
        ["LA"] = new(
            "iVBORw0KGgoAAAANSUhEUgAAAAUAAAADCAQAAADxPw1zAAAAI0lEQVR4nGPkZlWNhkCWncdVo1WV7h2/B2LeO74zWlVJ9TgArfgMqwAEAmUAAA" + "AASUVORK5CYII=",
            "0B0B0B0530303060555555BB7A7A7A169F9F9F71C4C4C4CCE9E9E9270E0E0E82333333DD585858387D7D7D93A2A2A2EEC7C7C749ECECEC" + "A4111111FF"
        ),
        ["P"] = new(
            "iVBORw0KGgoAAAANSUhEUgAAAAUAAAADBAMAAACpGNjLAAAAD1BMVEXICh4U3CgHCPr//wBaW1zNb3JrAAAAFElEQVR4nGNkFuRhEuQRYOER5A"
                + "cAAtMAgV4j7dwAAAAASUVORK5CYII=",
            "C80A1EFFFF0014DC285A5B5C0708FA14DC285A5B5C0708FAC80A1EFFFF000708FAC80A1EFFFF0014DC285A5B5C"
        ),
        ["P with transparency"] = new(
            "iVBORw0KGgoAAAANSUhEUgAAAAUAAAADBAMAAACpGNjLAAAAD1BMVEXICh4U3CgHCPr//wBaW1zNb3JrAAAAA3RSTlMAgCj0QPRvAAAAFElEQV"
                + "R4nGNkFuRhEuQRYOER5AcAAtMAgV4j7dwAAAAASUVORK5CYII=",
            "C80A1E00FFFF00FF14DC28805A5B5CFF0708FA2814DC28805A5B5CFF0708FA28C80A1E00FFFF00FF0708FA28C80A1E00FFFF00FF14DC28" + "805A5B5CFF"
        ),
        ["I;16"] = new(
            "iVBORw0KGgoAAAANSUhEUgAAAAUAAAADEAAAAAAuzUZnAAAAJ0lEQVR4nGNgaBThUO+3FvOby5ikItwu0g7CDIePX/d7dfVfjOBjAJqHDD2rG+" + "zyAAAAAElFTkSuQmCC",
            "0101011414142727273B3B3B4E4E4E6262627575758989899C9C9CB0B0B0C3C3C3D6D6D6EAEAEAFDFDFD121212"
        ),
        ["RGB with a transparent colour"] = new(
            "iVBORw0KGgoAAAANSUhEUgAAAAUAAAADCAIAAADUVFKvAAAABnRSTlMABwAIAPqP/ZE7AAAAIUlEQVR4nGM4wSX3/z+DyB2NqOgYdo5fCBZEgg"
                + "HOgkgAALenEmFOtCECAAAAAElFTkSuQmCC",
            "C80A1EFFFFFF00FF14DC28FF5A5B5CFF0708FA0014DC28FF5A5B5CFF0708FA00C80A1EFFFFFF00FF0708FA00C80A1EFFFFFF00FF14DC28" + "FF5A5B5CFF"
        ),
    };
}
