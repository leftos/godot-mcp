using System.Diagnostics;
using Windows.Graphics;
using Windows.Graphics.Capture;

namespace GodotMcp.Capture;

/// <summary>
/// Records one window, by handle, through Windows.Graphics.Capture and writes a crop of its frames to stdout at a
/// constant rate, as a Matroska file of BGRA frames that each carry their capture time (<see cref="FrameStream"/>), for ffmpeg
/// to read with -f matroska; with --audio-pid, also the audio a process tree renders, as
/// raw s16le into a named pipe. A run lasts until the instant a file holds, which may be rewritten while it runs, or until
/// the window closes. Everything the helper says goes to stderr; each kind of end has its exit code (<see cref="CaptureExit"/>).
/// </summary>
internal static class Program
{
    private const string Name = "godot-mcp-capture";
    private const int ProcessLoopbackMinimumBuild = 20348;

    /// <summary>Below this share of the requested rate, the run says the reader fell behind.</summary>
    private const double KeptUpShare = 0.95;
    private static readonly TimeSpan FirstFrameWait = TimeSpan.FromSeconds(5);

    private static async Task<int> Main(string[] args)
    {
        var options = CaptureArgs.Parse(args, out string? usageError);
        // One deadline for the whole run, so the video and the audio end at the same instant. A probe records nothing.
        Deadline? deadline = options is null || options.Probe ? null : Deadline.FromFile(options.UntilFile!, out usageError);
        if (options is null || (deadline is null && !options.Probe))
        {
            await SayAsync(usageError!).ConfigureAwait(false);
            await Console.Error.WriteLineAsync(CaptureArgs.Usage).ConfigureAwait(false);
            return CaptureExit.Usage;
        }
        try
        {
            return await CaptureWindowAsync(options, deadline).ConfigureAwait(false);
        }
        catch (CaptureStartException failure)
        {
            string detail = failure.InnerException?.Message ?? failure.Message;
            await SayAsync(CaptureExit.CaptureStartLine(failure.Message, failure.HResult, detail)).ConfigureAwait(false);
            return CaptureExit.CaptureStart;
        }
    }

    private static Task SayAsync(string line) => Console.Error.WriteLineAsync($"{Name}: {line}");

    /// <summary><paramref name="deadline"/> is null only for a probe.</summary>
    private static async Task<int> CaptureWindowAsync(CaptureArgs options, Deadline? deadline)
    {
        string? refusal = RefuseWindow(options.Hwnd);
        using WindowCapture? capture = refusal is null ? WindowCapture.Create(options.Hwnd, options.Crop, out refusal) : null;
        if (capture is null)
        {
            await SayAsync(refusal!).ConfigureAwait(false);
            return CaptureExit.Usage;
        }

        // The audio pipe is created here, before the first video byte: ffmpeg opens its second input only after the first
        // has delivered data, so the pipe exists by the time it is opened. A probe with --audio-pid activates the audio
        // too, so an activation failure is refused before ffmpeg starts.
        using AudioTrack? audio = options.AudioPid is null
            ? null
            : await OpenAudioAsync(options.AudioPid.Value, options.AudioPipe).ConfigureAwait(false);
        if (options.AudioPid is not null && audio is null)
        {
            return CaptureExit.AudioActivation;
        }
        if (options.Probe)
        {
            SizeInt32 item = capture.ItemSize;
            await SayAsync(FormattableString.Invariant($"item {item.Width}x{item.Height}, crop {capture.CropRect}")).ConfigureAwait(false);
            Console.Out.WriteLine(Crop.ProbeLine(capture.CropRect));
            return CaptureExit.Done;
        }
        return await RecordAsync(capture, options.Fps, deadline!, audio).ConfigureAwait(false);
    }

    private static string? RefuseWindow(nint hwnd)
    {
        if (!WindowFinder.IsWindow(hwnd))
        {
            return FormattableString.Invariant($"--hwnd {hwnd} names no window.");
        }
        if (WindowFinder.IsMinimized(hwnd))
        {
            return "the window is minimized; a minimized window has no surface to capture. Restore it and rerun.";
        }
        return GraphicsCaptureSession.IsSupported() ? null : "Windows.Graphics.Capture is not supported on this machine.";
    }

    /// <summary>Returns the activated track, or null after one line on stderr when process loopback cannot start.</summary>
    private static async Task<AudioTrack?> OpenAudioAsync(int processId, string? pipeName)
    {
        string? refusal = RefuseAudio(processId);
        if (refusal is not null)
        {
            await SayAsync(refusal).ConfigureAwait(false);
            return null;
        }
        try
        {
            return AudioTrack.Open(processId, pipeName);
        }
        catch (AudioPipeException failure)
        {
            await SayAsync(failure.Message).ConfigureAwait(false);
            return null;
        }
        catch (AudioActivationException failure)
        {
            await SayAsync($"process-loopback audio for process {processId} could not start: {failure.Message}.").ConfigureAwait(false);
            return null;
        }
    }

    /// <summary>
    /// Process loopback activates for any process id, a missing one included, and then records silence; a missing process
    /// is refused here instead, since a silent track for a mistyped id is not what was asked for.
    /// </summary>
    private static string? RefuseAudio(int processId)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, ProcessLoopbackMinimumBuild))
        {
            return $"process-loopback audio needs Windows build {ProcessLoopbackMinimumBuild} or later.";
        }
        try
        {
            using var process = Process.GetProcessById(processId);
            return null;
        }
        catch (ArgumentException)
        {
            return $"no process has id {processId}, so there is no audio to record.";
        }
    }

    private static async Task<int> RecordAsync(WindowCapture capture, int fps, Deadline deadline, AudioTrack? audio)
    {
        SizeInt32 item = capture.ItemSize;
        string output = Crop.ProbeLine(capture.CropRect);
        await SayAsync(FormattableString.Invariant($"{capture.CropRect} of the {item.Width}x{item.Height} window as {output} at {fps} fps"))
            .ConfigureAwait(false);
        await SayAsync($"recording {deadline.Describe()}").ConfigureAwait(false);
        byte[] frame = new byte[capture.FrameBytes];
        capture.Start();
        // Before the first frame no audio runs, so a failure here ends the run at once.
        if (await AwaitFirstFrameAsync(capture, frame).ConfigureAwait(false) is int ended)
        {
            return ended;
        }

        // The first frame is the run's start for both tracks; ffmpeg lines them up by sample count and frame time from there.
        RunClock clock = new();
        Task<bool> audioRecording = audio?.RecordAsync(deadline) ?? Task.FromResult(true);
        VideoRun run;
        bool audioRead;
        try
        {
            run = await WriteFramesAsync(new VideoSource(capture, frame, deadline, fps, clock)).ConfigureAwait(false);
        }
        finally
        {
            // Whatever ended the video ends the audio with it, and the audio thread is done before its objects are disposed.
            deadline.EndNow();
            audioRead = await audioRecording.ConfigureAwait(false);
        }
        await SayAsync(FormattableString.Invariant($"the clip lasts {run.Length.TotalSeconds:0.000} s")).ConfigureAwait(false);
        if (run.Line is not null)
        {
            await SayAsync(run.Line).ConfigureAwait(false);
        }
        await ReportFrameRateAsync(run.Written, run.Elapsed, fps).ConfigureAwait(false);
        return CaptureExit.For(run.End, audioRead);
    }

    /// <summary>
    /// Null once the first frame is in <paramref name="frame"/>, else the run's exit code after its line: a window that
    /// closed first ends the run cleanly with nothing written; a resize, a lost device or no frame in time is a failure.
    /// No audio runs yet, so nothing waits on these.
    /// </summary>
    private static async Task<int?> AwaitFirstFrameAsync(WindowCapture capture, byte[] frame)
    {
        try
        {
            if (await WaitForFirstFrameAsync(capture, frame).ConfigureAwait(false))
            {
                return null;
            }
        }
        catch (WindowResizedException resized)
        {
            await SayAsync($"{resized.Message}; the output size is fixed for a run, so it stopped.").ConfigureAwait(false);
            return CaptureExit.Resized;
        }
        catch (DeviceLostException lost)
        {
            await SayAsync(CaptureExit.DeviceLostLine(lost.HResult, 0)).ConfigureAwait(false);
            return CaptureExit.DeviceLost;
        }
        if (capture.IsClosed)
        {
            await SayAsync("the window closed before its first frame, so nothing was written.").ConfigureAwait(false);
            await ReportFrameRateAsync(0, TimeSpan.Zero, 0).ConfigureAwait(false);
            return CaptureExit.Done;
        }
        await SayAsync(FormattableString.Invariant($"no frame arrived in {FirstFrameWait.TotalSeconds} s; the window is not being composed."))
            .ConfigureAwait(false);
        return CaptureExit.Usage;
    }

    /// <summary>
    /// Writes the video from its first frame to the closing one, and always closes stdout before the caller waits for the
    /// audio: the EOF is what makes ffmpeg flush the frames its encoder still holds (h264_nvenc keeps a few) and end the video
    /// stream, so ffmpeg is never left waiting on a video input that has stopped sending while the audio drains. A reader gone
    /// ends the video with its own end and line. A minimized span still open when the video ends gets its line here,
    /// ending with the clip.
    /// </summary>
    private static async Task<VideoRun> WriteFramesAsync(VideoSource video)
    {
        MinimizedSpans minimized = new();
        FrameWriter writer = new(video.Capture.CropRect, video.Fps);
        VideoRun run;
        try
        {
            await using Stream stdout = StandardOutput.Open();
            (CaptureEnd end, string? line) = await CopyFramesAsync(video, writer, stdout, minimized).ConfigureAwait(false);
            TimeSpan elapsed = video.Clock.Elapsed;
            TimeSpan length = await CloseClipAsync(video, writer, stdout, end, elapsed).ConfigureAwait(false);
            run = new VideoRun(end, writer.Written, elapsed, length, line);
        }
        catch (IOException)
        {
            TimeSpan elapsed = video.Clock.Elapsed;
            run = new VideoRun(CaptureEnd.ReaderGone, writer.Written, elapsed, elapsed, CaptureExit.ReaderGoneLine(writer.Written));
        }
        finally
        {
            StandardOutput.Close();
        }
        await SaySpanAsync(minimized.Finish(run.Length)).ConfigureAwait(false);
        return run;
    }

    /// <summary>
    /// Writes the first frame, already in the source's buffer, at once: it is the video's time zero and the audio clock started
    /// with it, and ffmpeg opens the audio only once it has the video. Then writes a frame on every timer tick, stamped once
    /// its pixels are copied, until the deadline passes or the window closes; a resize or a lost device ends the video with its
    /// own end and line. Each span the window spent minimized, over which the clip holds the last frame drawn before it, gets a
    /// line when it ends.
    /// </summary>
    private static async Task<(CaptureEnd End, string? Line)> CopyFramesAsync(
        VideoSource video,
        FrameWriter writer,
        Stream stdout,
        MinimizedSpans minimized
    )
    {
        WindowCapture capture = video.Capture;
        try
        {
            using PeriodicTimer timer = new(TimeSpan.FromSeconds(1.0 / video.Fps));
            await writer.WriteAsync(stdout, video.Frame, TimeSpan.Zero).ConfigureAwait(false);
            LoopEnd ended = LoopEnd.None;
            while (await timer.WaitForNextTickAsync().ConfigureAwait(false))
            {
                ended = FrameStream.EndOf(video.Deadline.HasPassed(), capture.IsClosed);
                if (ended != LoopEnd.None)
                {
                    break;
                }
                capture.TryCopyLatestFrame(video.Frame);
                await writer.WriteAsync(stdout, video.Frame, video.Clock.Elapsed).ConfigureAwait(false);
                await SaySpanAsync(minimized.Tick(capture.IsMinimized, video.Clock.Elapsed)).ConfigureAwait(false);
            }
            return ended == LoopEnd.WindowClosed
                ? (CaptureEnd.WindowClosed, "the window closed, so the capture ended; the frames written are kept.")
                : (CaptureEnd.Finished, null);
        }
        catch (WindowResizedException resized)
        {
            return (CaptureEnd.Resized, $"{resized.Message}; the output size is fixed for a run, so it stopped.");
        }
        catch (DeviceLostException lost)
        {
            return (CaptureEnd.DeviceLost, CaptureExit.DeviceLostLine(lost.HResult, writer.Written));
        }
    }

    /// <summary>
    /// Writes the last frame once more so that the clip lasts to the run's end, however long ago that frame was written: a
    /// reader busy over the end holds a write back until it is past. A lost device may have left half a frame in the buffer,
    /// so its clip ends with the last frame written.
    /// </summary>
    /// <returns>The clip's length.</returns>
    private static async Task<TimeSpan> CloseClipAsync(VideoSource video, FrameWriter writer, Stream stdout, CaptureEnd reason, TimeSpan elapsed)
    {
        if (reason == CaptureEnd.DeviceLost)
        {
            return elapsed;
        }
        bool byDeadline = reason == CaptureEnd.Finished;
        TimeSpan end = byDeadline ? FrameStream.DeadlineLength(video.Clock.FirstFrameUtc, video.Deadline.EndUtc, elapsed) : elapsed;
        if (FrameStream.ClosingStamp(writer.LastStamp, end, video.Fps) is { } closing)
        {
            await writer.WriteAsync(stdout, video.Frame, closing).ConfigureAwait(false);
        }
        return byDeadline ? FrameStream.PlayedLength(writer.LastStamp, end, video.Fps) : end;
    }

    private static Task SaySpanAsync(MinimizedSpan? span) => span is { } ended ? SayAsync(ended.Line) : Task.CompletedTask;

    /// <summary>
    /// A write blocks while the reader is busy, and the timer skips the ticks it missed, so a slow reader means fewer frames
    /// rather than a late end; each frame carries its capture time, so the file still plays in real time.
    /// </summary>
    private static async Task ReportFrameRateAsync(int written, TimeSpan elapsed, int fps)
    {
        double seconds = elapsed.TotalSeconds;
        double rate = seconds > 0 ? written / seconds : 0;
        await SayAsync(FormattableString.Invariant($"{written} frames in {seconds:F1} s ({rate:F1} fps of {fps})")).ConfigureAwait(false);
        if (seconds > 0 && rate < KeptUpShare * fps)
        {
            await SayAsync(
                    "the reader fell behind the frame rate; the recording still plays in real time because each frame carries its capture time."
                )
                .ConfigureAwait(false);
        }
    }

    /// <summary>The pool delivers on its own cadence; the run starts on the first delivered frame, not on a blank one.</summary>
    private static async Task<bool> WaitForFirstFrameAsync(WindowCapture capture, byte[] frame)
    {
        DateTime deadline = DateTime.UtcNow + FirstFrameWait;
        while (DateTime.UtcNow < deadline && !capture.IsClosed)
        {
            if (capture.TryCopyLatestFrame(frame))
            {
                return true;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(5)).ConfigureAwait(false);
        }
        return false;
    }

    /// <summary>
    /// How a run's video ended: the end, the frames written, the time they took, the clip's length, and the line that says why,
    /// if any.
    /// </summary>
    private sealed record VideoRun(CaptureEnd End, int Written, TimeSpan Elapsed, TimeSpan Length, string? Line);

    /// <summary>What a run's video is made from: the window, the buffer that holds its first frame, its end, its rate and its clock.</summary>
    private sealed record VideoSource(WindowCapture Capture, byte[] Frame, Deadline Deadline, int Fps, RunClock Clock);

    /// <summary>The run's one clock, which stamps every frame and the clip's end; made with the first frame in hand, it starts there.</summary>
    private sealed class RunClock
    {
        private readonly Stopwatch _sinceFirstFrame = Stopwatch.StartNew();

        public DateTime FirstFrameUtc { get; } = DateTime.UtcNow;

        public TimeSpan Elapsed => _sinceFirstFrame.Elapsed;
    }

    /// <summary>
    /// Writes frames as <see cref="FrameStream"/> lays them out, and keeps their count and the last one's stamp. The header goes
    /// out in one write with the first frame, since the server takes the first bytes for the first frame.
    /// </summary>
    private sealed class FrameWriter(PixelRect crop, int fps)
    {
        private long? _last;

        public int Written { get; private set; }

        public TimeSpan LastStamp => TimeSpan.FromMilliseconds(_last ?? 0);

        public async Task WriteAsync(Stream stdout, byte[] frame, TimeSpan at)
        {
            long stamp = FrameStream.NextStamp(_last, at);
            byte[] prefix = FrameStream.RecordPrefix(stamp, frame.Length);
            if (_last is null)
            {
                byte[] header = FrameStream.Header(Crop.OutputWidth(crop), Crop.OutputHeight(crop), fps);
                await stdout.WriteAsync((byte[])[.. header, .. prefix, .. frame]).ConfigureAwait(false);
            }
            else
            {
                await stdout.WriteAsync(prefix).ConfigureAwait(false);
                await stdout.WriteAsync(frame).ConfigureAwait(false);
            }
            _last = stamp;
            Written++;
        }
    }
}
