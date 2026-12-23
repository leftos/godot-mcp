using System.Globalization;
using System.Text;
using GodotMcp.Capture;
using GodotMcp.Server.Session;
using GodotMcp.TestSupport;

namespace GodotMcp.IntegrationTests;

/// <summary>
/// ffmpeg with a real-time recording's own arguments: the encode keeps the times and pixels of the capture helper's stream, and
/// a clip of seven frames with a gap keeps its length through the stream-copy remux to .mp4.
/// </summary>
public sealed class RealtimeRemuxTests
{
    private const int Side = 64;
    private const int Fps = 30;

    /// <summary>When each frame of the written stream was captured, in ms.</summary>
    private static readonly long[] Stamps = [0, 500, 1000, 1500, 2000];

    /// <summary>
    /// ffmpeg reads the whole stream at once, as one that was stalled reads what waited for it, and each frame still has the
    /// time it was captured at.
    /// </summary>
    [Fact]
    public async Task FramesReadAtOnceKeepTheirCaptureTimes()
    {
        using TempDirectory directory = new();
        string clip = await EncodeStreamAsync(directory);

        (byte[] Output, string Errors, int ExitCode) probe = await RealtimeRecordingTests.RunAsync(
            RealtimeRecordingTests.FfprobePath(),
            ["-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pts_time", "-of", "csv=p=0", clip]
        );
        Assert.True(probe.ExitCode == 0, $"ffprobe failed on {clip}: {probe.Errors}");

        // Packets come in decode order, which B-frames make another than the order the frames are shown in.
        double[] times =
        [
            .. Encoding
                .UTF8.GetString(probe.Output)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => double.Parse(line.TrimEnd(','), CultureInfo.InvariantCulture))
                .Order(),
        ];
        Assert.Equal([0, 0.5, 1, 1.5, 2], times.Select(time => Math.Round(time, 2)));
    }

    [Fact]
    public async Task FramesKeepTheirColoursAndStayUpright()
    {
        using TempDirectory directory = new();
        string clip = await EncodeStreamAsync(directory);

        (byte[] Output, string Errors, int ExitCode) decode = await RealtimeRecordingTests.RunAsync(
            RealtimeRecordingTests.FfmpegPath(),
            ["-v", "error", "-nostdin", "-i", clip, "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "rgb24", "-"]
        );
        Assert.True(decode.ExitCode == 0, $"ffmpeg decoded no frame of {clip}: {decode.Errors}");

        Assert.Equal(Side * Side * 3, decode.Output.Length);
        AssertColour("top", [255, 0, 0], decode.Output.AsSpan(0, 3));
        AssertColour("bottom", [0, 0, 255], decode.Output.AsSpan(decode.Output.Length - 3));
    }

    /// <summary>A seven-frame clip whose last two frames arrive 2.8 s after the fifth is still 3.033 s long after the remux.</summary>
    [Fact]
    public async Task ASevenFrameClipWithAGapKeepsItsLengthThroughTheRemux()
    {
        using TempDirectory directory = new();
        string mkv = directory.Combine("clip.mkv");
        string mp4 = directory.Combine("clip.mp4");
        string ffmpeg = RealtimeRecordingTests.FfmpegPath();

        (byte[] Output, string Errors, int ExitCode) encode = await RealtimeRecordingTests.RunAsync(
            ffmpeg,
            [
                "-hide_banner",
                "-v",
                "error",
                "-nostdin",
                "-f",
                "lavfi",
                "-i",
                "testsrc=size=640x360:rate=30",
                "-vf",
                @"setpts='N/30/TB+if(gte(N\,5)\,2.8/TB\,0)'",
                "-frames:v",
                "7",
                "-c:v",
                RealtimeEncode.Libx264,
                "-preset",
                "ultrafast",
                "-pix_fmt",
                "yuv420p",
                "-fps_mode",
                "vfr",
                "-y",
                mkv,
            ]
        );
        Assert.True(encode.ExitCode == 0, $"the seven-frame encode failed: {encode.Errors}");

        (byte[] Output, string Errors, int ExitCode) remux = await RealtimeRecordingTests.RunAsync(
            ffmpeg,
            RealtimeEncode.RemuxArguments(mkv, mp4, isHevc: false)
        );
        Assert.True(remux.ExitCode == 0, $"the remux failed: {remux.Errors}");

        (byte[] Output, string Errors, int ExitCode) probe = await RealtimeRecordingTests.RunAsync(
            RealtimeRecordingTests.FfprobePath(),
            ["-v", "error", "-select_streams", "v:0", "-show_entries", "stream=duration", "-of", "csv=p=0", mp4]
        );
        Assert.True(probe.ExitCode == 0, $"ffprobe failed on {mp4}: {probe.Errors}");

        double seconds = double.Parse(Encoding.UTF8.GetString(probe.Output).Trim(), CultureInfo.InvariantCulture);
        Assert.True(seconds >= 3.0, FormattableString.Invariant($"the remuxed clip lasts {seconds:F3} s, but its frames span 3.033 s"));
    }

    /// <summary>
    /// Writes the helper's stream of <see cref="Stamps"/>' frames, red over blue, to a file and encodes it with the recording's
    /// arguments, the file in place of stdin.
    /// </summary>
    private static async Task<string> EncodeStreamAsync(TempDirectory directory)
    {
        string stream = directory.Combine("frames.stream");
        string clip = directory.Combine("clip.mkv");
        byte[] frame = RedOverBlue();
        await File.WriteAllBytesAsync(
            stream,
            [
                .. FrameStream.Header(Side, Side, Fps),
                .. Stamps.SelectMany(stamp => (byte[])[.. FrameStream.RecordPrefix(stamp, frame.Length), .. frame]),
            ],
            TestContext.Current.CancellationToken
        );
        List<string> arguments = RealtimeEncode.EncodeArguments(RealtimeEncode.Libx264, clip, audioPipe: null);
        arguments[arguments.IndexOf("-i") + 1] = stream;

        (byte[] Output, string Errors, int ExitCode) encode = await RealtimeRecordingTests.RunAsync(
            RealtimeRecordingTests.FfmpegPath(),
            ["-nostdin", .. arguments]
        );
        Assert.True(encode.ExitCode == 0, $"the encode of the stream failed: {encode.Errors}");
        return clip;
    }

    /// <summary>One BGRA frame, its top half red and its bottom half blue.</summary>
    private static byte[] RedOverBlue()
    {
        byte[] frame = new byte[Side * Side * 4];
        for (int pixel = 0; pixel < Side * Side; pixel++)
        {
            frame[(pixel * 4) + (pixel < Side * Side / 2 ? 2 : 0)] = 255;
            frame[(pixel * 4) + 3] = 255;
        }

        return frame;
    }

    private static void AssertColour(string where, int[] expected, ReadOnlySpan<byte> pixel)
    {
        int[] actual = [pixel[0], pixel[1], pixel[2]];
        Assert.True(
            expected.Zip(actual).All(channel => Math.Abs(channel.First - channel.Second) <= 40),
            $"the frame's {where} pixel is rgb {string.Join(",", actual)}, not {string.Join(",", expected)}"
        );
    }
}
