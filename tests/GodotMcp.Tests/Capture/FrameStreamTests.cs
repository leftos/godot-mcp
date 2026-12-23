using System.Buffers.Binary;
using GodotMcp.Capture;

namespace GodotMcp.Tests.Capture;

/// <summary>The bytes of the capture helper's stream, the count of its frames, and the times its frames and its end carry.</summary>
public sealed class FrameStreamTests
{
    private const int Width = 66;
    private const int Height = 64;
    private const int FrameBytes = Width * Height * 4;

    [Fact]
    public void TheHeaderIsAMatroskaSegmentOfUnknownSizeWithOneTopDownBgraTrack()
    {
        const string FileType = "1A45DFA3A3" + "42868101" + "42F78101" + "42F28104" + "42F38108" + "4282886D6174726F736B61" + "42878104" + "42858102";
        const string Segment = "1853806701FFFFFFFFFFFFFF";
        const string Info = "1549A96687" + "2AD7B1830F4240";
        const string Track =
            "D78101" + "73C58101" + "838101" + "23E3838401FCA055" + "868F565F4D532F5646572F464F55524343" + "E08CB08400000042BA8400000040";
        // Size 40, 66 wide, -64 high, 1 plane, 32 bits, no compression, 16896 bytes of image, the rest 0.
        const string Bitmap = "28000000" + "42000000" + "C0FFFFFF" + "0100" + "2000" + "00000000" + "00420000";
        string expected = FileType + Segment + Info + "1654AE6BDE" + "AEDC" + Track + "63A2A8" + Bitmap + new string('0', 32);

        Assert.Equal(expected, Convert.ToHexString(FrameStream.Header(Width, Height, 30)));
    }

    [Theory]
    [InlineData(2, 2, 1)]
    [InlineData(1280, 720, 60)]
    [InlineData(7680, 4320, 240)]
    public void TheHeadersLengthIsTheSameForEverySizeAndRate(int width, int height, int fps) =>
        Assert.Equal(FrameStream.HeaderLength, FrameStream.Header(width, height, fps).Length);

    [Fact]
    public void AnOddCropIsWrittenAtItsEvenSize()
    {
        PixelRect crop = new(1, 31, 641, 359);

        byte[] header = FrameStream.Header(Crop.OutputWidth(crop), Crop.OutputHeight(crop), 60);

        Assert.Contains("B08400000282" + "BA8400000168", Convert.ToHexString(header), StringComparison.Ordinal);
    }

    [Fact]
    public void ARecordIsAClusterWithItsStampAndOneKeyframeBlock()
    {
        byte[] prefix = FrameStream.RecordPrefix(1500, FrameBytes);

        // The cluster's size is the 23 bytes after it plus the 16896 of the frame, the block's the 4 before the frame plus them.
        Assert.Equal(
            "1F43B675" + "0100000000004217" + "E788" + "00000000000005DC" + "A3" + "0100000000004204" + "81" + "0000" + "80",
            Convert.ToHexString(prefix)
        );
        Assert.Equal(FrameStream.RecordOverhead, prefix.Length);
    }

    [Fact]
    public void AStampPastAnHourIsKeptWhole() =>
        Assert.Equal(5_000_000_000, BinaryPrimitives.ReadInt64BigEndian(FrameStream.RecordPrefix(5_000_000_000, FrameBytes).AsSpan(14)));

    [Fact]
    public void OnlyWholeRecordsAreCounted()
    {
        const long Record = FrameStream.RecordOverhead + FrameBytes;
        long header = FrameStream.Header(Width, Height, 30).Length;

        Assert.Equal(0, FrameStream.FramesIn(0, Width, Height));
        Assert.Equal(0, FrameStream.FramesIn(header - 1, Width, Height));
        Assert.Equal(0, FrameStream.FramesIn(header + Record - 1, Width, Height));
        Assert.Equal(1, FrameStream.FramesIn(header + Record, Width, Height));
        Assert.Equal(1000, FrameStream.FramesIn(header + 1001 * Record - 1, Width, Height));
    }

    [Fact]
    public void StampsAlwaysIncrease()
    {
        Assert.Equal(0, FrameStream.NextStamp(null, TimeSpan.Zero));
        Assert.Equal(1, FrameStream.NextStamp(0, TimeSpan.FromMilliseconds(0.4)));
        Assert.Equal(8, FrameStream.NextStamp(7, TimeSpan.FromMilliseconds(3)));
        Assert.Equal(33, FrameStream.NextStamp(7, TimeSpan.FromMilliseconds(33.9)));
    }

    [Fact]
    public void TheClosingFrameEndsAtTheClipsEnd()
    {
        TimeSpan? closing = FrameStream.ClosingStamp(TimeSpan.FromSeconds(0.3), TimeSpan.FromSeconds(2.8), 30);

        Assert.Equal(2.8 - 1.0 / 30, Assert.NotNull(closing).TotalSeconds, 0.0001);
    }

    [Fact]
    public void ALastFrameWithinOneFrameOfTheEndNeedsNoClosingFrame()
    {
        Assert.Null(FrameStream.ClosingStamp(TimeSpan.FromSeconds(2.78), TimeSpan.FromSeconds(2.8), 30));
        Assert.Null(FrameStream.ClosingStamp(TimeSpan.FromSeconds(2.9), TimeSpan.FromSeconds(2.8), 30));
    }

    [Fact]
    public void AClipOfOneFrameIsClosedByTheSameRule()
    {
        TimeSpan? closing = FrameStream.ClosingStamp(TimeSpan.Zero, TimeSpan.FromSeconds(1), 10);

        Assert.Equal(0.9, Assert.NotNull(closing).TotalSeconds, 0.0001);
        Assert.Null(FrameStream.ClosingStamp(TimeSpan.Zero, TimeSpan.FromSeconds(0.1), 10));
    }

    [Fact]
    public void ARunGoesOnWhileItsDeadlineIsAheadAndItsWindowOpen() =>
        Assert.Equal(LoopEnd.None, FrameStream.EndOf(deadlinePassed: false, windowClosed: false));

    [Fact]
    public void APassedDeadlineEndsARunWhoseWindowIsOpen() =>
        Assert.Equal(LoopEnd.Deadline, FrameStream.EndOf(deadlinePassed: true, windowClosed: false));

    [Fact]
    public void AClosedWindowEndsARunBeforeItsDeadline() =>
        Assert.Equal(LoopEnd.WindowClosed, FrameStream.EndOf(deadlinePassed: false, windowClosed: true));

    [Fact]
    public void ADeadlinePassedWinsOverAWindowClosedByTheSameTick() =>
        Assert.Equal(LoopEnd.Deadline, FrameStream.EndOf(deadlinePassed: true, windowClosed: true));

    [Fact]
    public void ADeadlineEndLastsFromTheFirstFrameToTheDeadline()
    {
        DateTime first = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var ran = TimeSpan.FromSeconds(5);

        Assert.Equal(TimeSpan.FromSeconds(2.8), FrameStream.DeadlineLength(first, first + TimeSpan.FromSeconds(2.8), ran));
        Assert.Equal(ran, FrameStream.DeadlineLength(first, first + TimeSpan.FromSeconds(5.1), ran));
        Assert.Equal(TimeSpan.Zero, FrameStream.DeadlineLength(first, first - TimeSpan.FromSeconds(1), ran));
    }

    [Fact]
    public void ALastFrameStampedPastTheDeadlineMakesTheClipLastToThatFramesEnd() =>
        Assert.Equal(3.1, FrameStream.PlayedLength(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(2.8), 10).TotalSeconds, 0.0001);

    [Fact]
    public void AClosingFrameMakesTheClipLastToTheDeadline()
    {
        var end = TimeSpan.FromSeconds(2.8);
        TimeSpan closing = Assert.NotNull(FrameStream.ClosingStamp(TimeSpan.FromSeconds(0.3), end, 30));

        Assert.Equal(end, FrameStream.PlayedLength(closing, end, 30));
    }
}
