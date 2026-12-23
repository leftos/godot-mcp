using System.Buffers.Binary;
using System.Text;

namespace GodotMcp.Capture;

/// <summary>What ends a run's loop of frames, as a tick finds it.</summary>
internal enum LoopEnd
{
    /// <summary>Nothing: the run goes on.</summary>
    None,

    /// <summary>The deadline passed.</summary>
    Deadline,

    /// <summary>The window closed.</summary>
    WindowClosed,
}

/// <summary>
/// The stream the capture helper writes its frames to stdout in: a Matroska file of one uncompressed BGRA video track and no
/// known end, each frame in a cluster of its own that carries the frame's time. ffmpeg reads the times from the stream, so
/// when it reads a frame never changes when the frame is shown. Every integer has a fixed width, so the header's length and
/// each record's overhead are the same for every frame size and the frames can be counted from the bytes alone.
/// </summary>
internal static class FrameStream
{
    /// <summary>The bytes a frame's record adds to the frame itself.</summary>
    public const int RecordOverhead = ClusterHead + TimestampElement + BlockHead + BlockFields;

    private const int BytesPerPixel = 4;

    /// <summary>A Cluster's id and its 8-byte size.</summary>
    private const int ClusterHead = 12;

    /// <summary>A Timestamp's id, its 1-byte size and its 8-byte value.</summary>
    private const int TimestampElement = 10;

    /// <summary>A SimpleBlock's id and its 8-byte size.</summary>
    private const int BlockHead = 9;

    /// <summary>A SimpleBlock's track number, its 2-byte time relative to its cluster and its flags.</summary>
    private const int BlockFields = 4;

    /// <summary>The marker of a size written in 8 bytes, over the size's own 7.</summary>
    private const ulong EightByteSize = 0x01UL << 56;

    /// <summary>The longest content a 1-byte size can give; a size of all ones means an unknown one.</summary>
    private const int LongestShortContent = 126;

    /// <summary>The bytes before the first frame's record.</summary>
    public static int HeaderLength { get; } = Header(2, 2, 1).Length;

    /// <summary>What comes before the first frame's record: the file's type, its millisecond time scale and the one video track.</summary>
    public static byte[] Header(int width, int height, int fps)
    {
        byte[] type = Element(
            [0x1A, 0x45, 0xDF, 0xA3],
            [
                .. Element([0x42, 0x86], [1]), // EBMLVersion
                .. Element([0x42, 0xF7], [1]), // EBMLReadVersion
                .. Element([0x42, 0xF2], [4]), // EBMLMaxIDLength
                .. Element([0x42, 0xF3], [8]), // EBMLMaxSizeLength
                .. Element([0x42, 0x82], "matroska"u8), // DocType
                .. Element([0x42, 0x87], [4]), // DocTypeVersion
                .. Element([0x42, 0x85], [2]), // DocTypeReadVersion
            ]
        );
        byte[] segment = [0x18, 0x53, 0x80, 0x67, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];
        byte[] info = Element([0x15, 0x49, 0xA9, 0x66], Element([0x2A, 0xD7, 0xB1], [0x0F, 0x42, 0x40])); // TimestampScale, 1 000 000 ns
        byte[] tracks = Element([0x16, 0x54, 0xAE, 0x6B], Element([0xAE], Track(width, height, fps)));
        return [.. type, .. segment, .. info, .. tracks];
    }

    /// <summary>What comes before a frame's bytes: its cluster, stamped <paramref name="stampMs"/>, and its block's head.</summary>
    public static byte[] RecordPrefix(long stampMs, int frameBytes)
    {
        byte[] prefix = new byte[RecordOverhead];
        Span<byte> cluster = prefix;
        BinaryPrimitives.WriteUInt32BigEndian(cluster, 0x1F43B675);
        BinaryPrimitives.WriteUInt64BigEndian(cluster[4..], EightByteSize | (ulong)(TimestampElement + BlockHead + BlockFields + (long)frameBytes));
        Span<byte> timestamp = cluster[ClusterHead..];
        timestamp[0] = 0xE7;
        timestamp[1] = 0x88;
        BinaryPrimitives.WriteInt64BigEndian(timestamp[2..], stampMs);
        Span<byte> block = timestamp[TimestampElement..];
        block[0] = 0xA3;
        BinaryPrimitives.WriteUInt64BigEndian(block[1..], EightByteSize | (ulong)(BlockFields + (long)frameBytes));
        // Track 1, no time past the cluster's own, a keyframe.
        block[BlockHead] = 0x81;
        block[BlockHead + 3] = 0x80;
        return prefix;
    }

    /// <summary>The whole frames in the stream's first <paramref name="bytes"/> bytes; one cut short is not counted.</summary>
    public static long FramesIn(long bytes, int width, int height) =>
        Math.Max(0, bytes - HeaderLength) / (RecordOverhead + (long)width * height * BytesPerPixel);

    /// <summary>
    /// The stamp, in milliseconds, of a frame captured <paramref name="at"/> into the run: at least 1 ms after the
    /// <paramref name="last"/> one, null before the first, since a reader takes two frames with one time as one.
    /// </summary>
    public static long NextStamp(long? last, TimeSpan at)
    {
        long stamp = (long)at.TotalMilliseconds;
        return last is { } previous ? Math.Max(previous + 1, stamp) : stamp;
    }

    /// <summary>
    /// When the last frame is shown once more so that the clip lasts to <paramref name="end"/>: one frame before it, or null
    /// when the frame stamped <paramref name="last"/> already lasts that long.
    /// </summary>
    public static TimeSpan? ClosingStamp(TimeSpan last, TimeSpan end, int fps)
    {
        TimeSpan closing = end - TimeSpan.FromSeconds(1.0 / fps);
        return closing > last ? closing : null;
    }

    /// <summary>
    /// What ends the run at a tick that finds the deadline passed, the window closed, or both. The deadline wins over a close
    /// seen with it: the close has no time of its own, and a write that a busy reader held over the deadline lets one that came
    /// long after it be seen at the same tick.
    /// </summary>
    public static LoopEnd EndOf(bool deadlinePassed, bool windowClosed)
    {
        if (deadlinePassed)
        {
            return LoopEnd.Deadline;
        }

        return windowClosed ? LoopEnd.WindowClosed : LoopEnd.None;
    }

    /// <summary>
    /// How long a run ended by its deadline lasts: from its first frame to the deadline, but never past the time it ran, nor
    /// below zero for a deadline moved to before the first frame.
    /// </summary>
    public static TimeSpan DeadlineLength(DateTime firstUtc, DateTime endUtc, TimeSpan elapsed)
    {
        TimeSpan length = endUtc - firstUtc;
        if (length > elapsed)
        {
            return elapsed;
        }

        return length > TimeSpan.Zero ? length : TimeSpan.Zero;
    }

    /// <summary>
    /// How long a clip ended by its deadline plays: to <paramref name="end"/>, or to the end of the frame stamped
    /// <paramref name="last"/> when that is later, since a stop's deadline is read after frames past it have been written.
    /// </summary>
    public static TimeSpan PlayedLength(TimeSpan last, TimeSpan end, int fps)
    {
        TimeSpan lastEnds = last + TimeSpan.FromSeconds(1.0 / fps);
        return lastEnds > end ? lastEnds : end;
    }

    private static byte[] Track(int width, int height, int fps) =>
        [
            .. Element([0xD7], [1]), // TrackNumber
            .. Element([0x73, 0xC5], [1]), // TrackUID
            .. Element([0x83], [1]), // TrackType, video
            .. Element([0x23, 0xE3, 0x83], BigEndian((uint)(1_000_000_000 / fps))), // DefaultDuration, in ns
            .. Element([0x86], Encoding.ASCII.GetBytes("V_MS/VFW/FOURCC")), // CodecID
            .. Element([0xE0], [.. Element([0xB0], BigEndian((uint)width)), .. Element([0xBA], BigEndian((uint)height))]), // Video
            .. Element([0x63, 0xA2], BitmapInfoHeader(width, height)), // CodecPrivate
        ];

    /// <summary>The BITMAPINFOHEADER of an uncompressed 32-bit frame, its height negative since the rows run from the top down.</summary>
    private static byte[] BitmapInfoHeader(int width, int height)
    {
        byte[] header = new byte[40];
        Span<byte> fields = header;
        BinaryPrimitives.WriteInt32LittleEndian(fields, header.Length);
        BinaryPrimitives.WriteInt32LittleEndian(fields[4..], width);
        BinaryPrimitives.WriteInt32LittleEndian(fields[8..], -height);
        BinaryPrimitives.WriteInt16LittleEndian(fields[12..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(fields[14..], BytesPerPixel * 8);
        BinaryPrimitives.WriteInt32LittleEndian(fields[20..], width * height * BytesPerPixel);
        return header;
    }

    private static byte[] BigEndian(uint value)
    {
        byte[] bytes = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    /// <summary>An element with a 1-byte size.</summary>
    private static byte[] Element(ReadOnlySpan<byte> id, ReadOnlySpan<byte> content)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(content.Length, LongestShortContent);
        return [.. id, (byte)(0x80 | content.Length), .. content];
    }
}
