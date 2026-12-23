using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.RegularExpressions;
using GodotMcp.Server.Session;
using GodotMcp.Server.Tools;
using GodotMcp.Tests.Tools;
using GodotMcp.Tests.Wire;
using GodotMcp.TestSupport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol;
using FrameStream = GodotMcp.Capture.FrameStream;

namespace GodotMcp.Tests.Session;

/// <summary>
/// A real-time recording's processes through fakes standing in for the capture helper and ffmpeg: the order things start
/// in, the deadline file the helper reads, the encoder fallback, the end however it comes and the clip's numbers. No window
/// is captured and no ffmpeg runs here.
/// </summary>
public sealed partial class RealtimeRecordingTests : IDisposable
{
    /// <summary>The game process whose sound a start with audio records.</summary>
    private const int GamePid = 77;

    /// <summary>The warning of a start whose audio could not start, quoting the fake helper's line without its prefix and period.</summary>
    private const string ActivationWarning =
        "no audio: process-loopback audio for process 77 could not start: the device is gone, so the clip has no audio track";

    /// <summary>The warning for the helper's line "minimized from 3.2 s to 7.9 s of the clip".</summary>
    private const string OneSpanWarning =
        "the game's window was minimized from 3.2 s to 7.9 s of the clip, so the clip holds the last frame drawn before the minimize "
        + "over that span; keep the window restored while it records";

    /// <summary>The warning for that line and a second, "minimized from 12.0 s to 13.5 s of the clip".</summary>
    private const string TwoSpansWarning =
        "the game's window was minimized from 3.2 s to 7.9 s and from 12.0 s to 13.5 s of the clip, so the clip holds the last frame "
        + "drawn before each minimize over those spans; keep the window restored while it records";

    private static readonly TimeSpan Slack = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The frames the clip holds before the stop; 20, not 2, since the clip's length is rounded to 3 dp and a very short
    /// clip's frames/seconds then drifts past its average fps's 0.2 tolerance.
    /// </summary>
    private const int FramesBeforeStop = 20;

    /// <summary>The helper's line about its clip's length, a length no test runs for.</summary>
    private const string LengthLine = "godot-mcp-capture: the clip lasts 42.000 s";

    private readonly FakeRealtime _fake = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fake.Dispose();

    [Fact]
    public async Task StartRunsFfmpegBeforeTheHelperAndWritesTheDeadlineAheadOfMaxSeconds()
    {
        DateTimeOffset before = DateTimeOffset.UtcNow;
        RealtimeRecording recording = await _fake.StartAsync(maxSeconds: 600);
        DateTimeOffset after = DateTimeOffset.UtcNow;
        await recording.StopAsync(Token);

        List<string> events = [.. _fake.Events];
        Assert.True(
            events.IndexOf("start:ffmpeg:h264_nvenc") < events.IndexOf("start:helper"),
            $"ffmpeg did not start before the helper: {string.Join(", ", events)}"
        );
        DateTimeOffset deadline = _fake.DeadlineAtHelperStart ?? throw new InvalidOperationException("the helper read no deadline");
        TimeSpan ahead = RealtimeRecording.FirstFrameAllowance * LoadClock.BackstopFactor + TimeSpan.FromSeconds(600);
        Assert.InRange(deadline, before + ahead - Slack, after + ahead + Slack);
    }

    [Fact]
    public async Task TheEncoderIsChosenBeforeTheFirstFrameClockStarts()
    {
        _fake.UnusableEncoders.Add("h264_nvenc");

        RealtimeRecording recording = await _fake.StartAsync();
        await recording.StopAsync(Token);

        List<string> events = [.. _fake.Events];
        Assert.Equal("libx264", recording.Started.Encoder);
        int lastProbe = events.FindLastIndex(entry => entry.StartsWith("run:probe:", StringComparison.Ordinal));
        Assert.True(lastProbe >= 0 && lastProbe < events.IndexOf("start:ffmpeg:libx264"), string.Join(", ", events));
        Assert.False(_fake.DeadlineExistedAtProbe, "the deadline file, which starts the first-frame clock, existed during a probe");
    }

    [Fact]
    public async Task AnEncoderThatFailsAtStartFallsBackToTheNext()
    {
        _fake.EncodersFailingAtStart.Add("h264_nvenc");

        RealtimeRecording recording = await _fake.StartAsync();
        RealtimeStopped stopped = await recording.StopAsync(Token);

        Assert.Equal("libx264", recording.Started.Encoder);
        Assert.Equal(
            ["start:ffmpeg:h264_nvenc", "start:ffmpeg:libx264"],
            _fake.Events.Where(entry => entry.StartsWith("start:ffmpeg", StringComparison.Ordinal))
        );
        Assert.True(File.Exists(stopped.Clip.Path));
        Assert.Contains("OpenEncodeSessionEx failed", File.ReadAllText(recording.Paths.FfmpegLog), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheDeadlineMovesToFirstFramePlusMaxSecondsOnTheFirstBytes()
    {
        DateTimeOffset before = DateTimeOffset.UtcNow;
        RealtimeRecording recording = await _fake.StartAsync(maxSeconds: 300);
        DateTimeOffset after = DateTimeOffset.UtcNow;
        DateTimeOffset moved = FakeRealtime.ReadDeadline(recording.Paths.Deadline);
        await recording.StopAsync(Token);

        var cap = TimeSpan.FromSeconds(300);
        Assert.InRange(moved, before + cap, after + cap);
        Assert.True(moved < _fake.DeadlineAtHelperStart, "the deadline did not move earlier on the first bytes");
    }

    /// <summary>
    /// The start's wait for the first frame counts load-adjusted time, which a busy machine stretches up to its backstop in wall
    /// time; the deadline the helper reads is a wall-clock instant, so it must lie past that backstop plus the cap, or a starved
    /// helper ends on its own deadline while the start still waits for the encoder.
    /// </summary>
    [Fact]
    public async Task TheHelpersFirstDeadlineOutlastsTheStartsWaitForTheFirstFrameUnderAnyLoad()
    {
        const int MaxSeconds = 2;
        DateTimeOffset before = DateTimeOffset.UtcNow;
        RealtimeRecording recording = await _fake.StartAsync(maxSeconds: MaxSeconds);
        await recording.StopAsync(Token);

        DateTimeOffset deadline = _fake.DeadlineAtHelperStart ?? throw new InvalidOperationException("the helper read no deadline");
        TimeSpan longestWait = RealtimeRecording.FirstFrameAllowance * LoadClock.BackstopFactor;
        DateTimeOffset earliest = before + longestWait + TimeSpan.FromSeconds(MaxSeconds);
        Assert.True(
            deadline >= earliest,
            FormattableString.Invariant($"the helper's first deadline is {(deadline - before).TotalSeconds:F1} s after the start was asked for; ")
                + FormattableString.Invariant(
                    $"the wait for the first frame may last {longestWait.TotalSeconds:F0} s of wall time, plus the {MaxSeconds} s cap"
                )
        );
    }

    [Fact]
    public async Task StopMovesTheDeadlineToNowAndRemuxes()
    {
        RealtimeRecording recording = await _fake.StartAsync();
        await Task.Delay(100, Token);

        DateTimeOffset before = DateTimeOffset.UtcNow;
        RealtimeStopped stopped = await recording.StopAsync(Token);
        DateTimeOffset after = DateTimeOffset.UtcNow;

        // A helper killed, as one is when its deadline cannot be moved, never reads the deadline it ends on.
        Assert.True(_fake.HelperKilledAt is null, $"the helper was killed rather than ended by its deadline: {stopped.Warning}");
        Assert.InRange(_fake.DeadlineAtHelperEnd ?? DateTimeOffset.MaxValue, before - Slack, after);
        ToolProcessRequest remux = Assert.Single(_fake.Runs, run => run.Arguments.Contains("-movflags"));
        Assert.Equal(RealtimeEncode.RemuxArguments(recording.Paths.Mkv, recording.Paths.Mp4, isHevc: false), remux.Arguments);
        Assert.Equal(recording.Paths.Mp4, stopped.Clip.Path);
        Assert.True(File.Exists(recording.Paths.Mp4), "the .mp4 was not written");
        Assert.False(File.Exists(recording.Paths.Mkv), "the .mkv was not deleted after a good remux");
        Assert.False(File.Exists(recording.Paths.Deadline), "the deadline file was left behind");
        Assert.Equal("stop", stopped.Mark);
        Assert.Equal("realtime", stopped.Mode);
    }

    [Fact]
    public async Task TheClipCountsFramesFromBytes()
    {
        RealtimeRecording recording = await _fake.StartAsync();
        // The clip's frames are the bytes ffmpeg took, so whole frames is the count the clip reports: waited for on the
        // bytes themselves, however busy the machine is; the recording ending first fails the wait at once.
        await RegistryHarness.WaitUntilAsync(() => FramesTaken() >= FramesBeforeStop, recording.Finished);

        RealtimeStopped stopped = await recording.StopAsync(Token);

        Assert.True(stopped.Clip.Frames > 1, $"only {stopped.Clip.Frames} frames");
        Assert.Equal(_fake.HelperFramesWritten, stopped.Clip.Frames);
        Assert.Equal(FramesTaken(), stopped.Clip.Frames);
        Assert.Equal(FakeRealtime.Width, stopped.Clip.Width);
        Assert.Equal(FakeRealtime.Height, stopped.Clip.Height);
        Assert.Equal(Math.Round(stopped.Clip.Frames / stopped.Clip.Seconds, 1), stopped.Clip.AverageFps, 0.2);
    }

    [Fact]
    public async Task TheClipLastsWhatTheHelperSays()
    {
        _fake.HelperLines = [LengthLine];
        RealtimeRecording recording = await _fake.StartAsync();

        RealtimeStopped stopped = await recording.StopAsync(Token);

        Assert.Equal(42, stopped.Clip.Seconds);
        Assert.Equal(Math.Round(stopped.Clip.Frames / 42.0, 1), stopped.Clip.AverageFps);
    }

    [Fact]
    public async Task AResizedClipLastsWhatTheHelperSays()
    {
        string warning = await ResizedWarningWithLinesAsync(LengthLine);

        Assert.Contains("the window changed size at 42.0 s; the clip ends there", warning, StringComparison.Ordinal);
    }

    /// <summary>
    /// A helper the server killed says no length of its own, so a line in the log, as an earlier try of the same start leaves
    /// one, is not the clip's.
    /// </summary>
    [Fact]
    public async Task AKilledHelpersClipLastsWhatTheServerMeasured()
    {
        _fake.HelperLines = [LengthLine];
        RealtimeRecording recording = await _fake.StartAsync();
        RealtimeStopped stopped;
        // Held open for the whole stop, the deadline file cannot be replaced, so the stop kills the helper instead.
        using (new FileStream(recording.Paths.Deadline, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            stopped = await recording.StopAsync(Token);
        }

        Assert.NotNull(_fake.HelperKilledAt);
        Assert.NotEqual(42, stopped.Clip.Seconds);
        Assert.True(stopped.Clip.Seconds > 0, $"the clip lasts {stopped.Clip.Seconds} s");
    }

    [Fact]
    public void TheClipsLengthIsReadFromTheLastLineThatSaysIt()
    {
        string log =
            "godot-mcp-capture: the clip lasts 0.100 s\r\n"
            + "godot-mcp-capture: 3 frames in 0.1 s (30.0 fps of 30)\r\n"
            + "godot-mcp-capture: the clip lasts 12.345 s\r\n";

        Assert.Equal(TimeSpan.FromSeconds(12.345), RealtimeRecording.CaptureLength(log));
        Assert.Null(RealtimeRecording.CaptureLength("godot-mcp-capture: 40 frames in 2.0 s (20.0 fps of 20)\r\n"));
    }

    [Fact]
    public async Task ANaturalEndFinishesTheClipWithoutAStop()
    {
        // At 1 fps the fake's frames, 20 ms apart, never fall below the rate a low-rate warning needs, so no warning may come.
        RealtimeRecording recording = await _fake.StartAsync(fps: 1, maxSeconds: 1);

        RealtimeOutcome outcome = await recording.Finished.WaitAsync(RegistryHarness.HangGuard, Token);

        Assert.Null(outcome.Error);
        Assert.Null(outcome.Stopped?.Warning);
        Assert.True(File.Exists(recording.Paths.Mp4), "the .mp4 was not written at the natural end");
        Assert.False(recording.IsRunning);
        RealtimeStopped stopped = await recording.StopAsync(Token);
        Assert.Equal(outcome.Stopped, stopped);
        // Only the lower bound is the cap's: a busy machine may let the helper read its passed deadline late.
        Assert.True(stopped.Clip.Seconds >= 0.8, $"the clip lasts {stopped.Clip.Seconds} s, short of the 1 s cap");
    }

    [Fact]
    public async Task ANonZeroHelperExitIsAnErrorQuotingItsLastLines()
    {
        _fake.HelperFrameLimit = 3;
        _fake.HelperExit = 5;
        _fake.HelperLines = ["capturing", "the game's audio could not be read: the stream was never opened."];
        // Held at its limit until the start has returned, so its exit cannot come before the start sees the encoder open.
        _fake.HelperEndRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        RealtimeRecording recording = await _fake.StartAsync(audioPid: GamePid);
        _fake.HelperEndRelease.TrySetResult();
        await recording.Finished.WaitAsync(RegistryHarness.HangGuard, Token);

        SessionException failed = await Assert.ThrowsAsync<SessionException>(() => recording.StopAsync(Token));

        Assert.StartsWith(
            "The capture helper exited with code 5 during the recording: the game's audio did not reach ffmpeg in full: ",
            failed.Message,
            StringComparison.Ordinal
        );
        Assert.Contains("the game's audio could not be read: the stream was never opened.", failed.Message, StringComparison.Ordinal);
        Assert.EndsWith(
            $". The frames recorded are kept in {recording.Paths.Mkv}; see {recording.Paths.CaptureLog} and {recording.Paths.FfmpegLog}.",
            failed.Message,
            StringComparison.Ordinal
        );
        Assert.True(File.Exists(recording.Paths.Mkv), "the .mkv was not kept");
    }

    [Fact]
    public async Task AResizeExitIsAWarningAndKeepsTheClip()
    {
        _fake.FrameInterval = TimeSpan.FromMilliseconds(5);
        _fake.HelperFrameLimit = 5;
        _fake.HelperExit = 3;
        // Held at its limit until the start has returned, so its exit cannot come before the start sees the encoder open.
        _fake.HelperEndRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        RealtimeRecording recording = await _fake.StartAsync();
        _fake.HelperEndRelease.TrySetResult();
        await recording.Finished.WaitAsync(RegistryHarness.HangGuard, Token);

        RealtimeStopped stopped = await recording.StopAsync(Token);

        Assert.True(File.Exists(stopped.Clip.Path), "the clip was not kept");
        Assert.Equal(5, stopped.Clip.Frames);
        Assert.Matches(ResizeWarning(), stopped.Warning ?? "");
    }

    [Fact]
    public async Task OneMinimizedSpanIsWarnedAfterTheResize()
    {
        string warning = await ResizedWarningWithLinesAsync("godot-mcp-capture: minimized from 3.2 s to 7.9 s of the clip");

        AssertMinimizedAfterResize(warning, OneSpanWarning);
    }

    [Fact]
    public async Task TwoMinimizedSpansAreOneWarningAfterTheResize()
    {
        string warning = await ResizedWarningWithLinesAsync(
            "godot-mcp-capture: minimized from 3.2 s to 7.9 s of the clip",
            "godot-mcp-capture: minimized from 12.0 s to 13.5 s of the clip"
        );

        AssertMinimizedAfterResize(warning, TwoSpansWarning);
    }

    [Fact]
    public void ACaptureLogWithoutAMinimizedLineHasNoMinimizedWarning()
    {
        string log = "godot-mcp-capture: recording until 12:00\r\ngodot-mcp-capture: 40 frames in 2.0 s (20.0 fps of 20)\r\n";

        Assert.Null(RealtimeRecording.MinimizedWarning(log));
    }

    [Fact]
    public void TheMinimizedLinesOfACaptureLogAreOneWarning()
    {
        string log =
            "godot-mcp-capture: recording until 12:00\r\n"
            + "godot-mcp-capture: minimized from 3.2 s to 7.9 s of the clip\r\n"
            + "godot-mcp-capture: minimized from 12.0 s to 13.5 s of the clip\r\n"
            + "godot-mcp-capture: 300 frames in 15.0 s (20.0 fps of 20)\r\n";

        Assert.Equal(TwoSpansWarning, RealtimeRecording.MinimizedWarning(log));
    }

    [Fact]
    public async Task ALowRateIsWarned()
    {
        _fake.FrameInterval = TimeSpan.FromMilliseconds(100);
        RealtimeRecording recording = await _fake.StartAsync(fps: 60);
        await Task.Delay(600, Token);

        RealtimeStopped stopped = await recording.StopAsync(Token);

        Assert.Matches(LowRateWarning(), stopped.Warning ?? "");
        Assert.True(stopped.Clip.AverageFps < 54, $"{stopped.Clip.AverageFps} fps");
    }

    [Fact]
    public async Task AnFfmpegFailureKeepsTheMkvAndNamesTheLog()
    {
        _fake.FfmpegExit = 1;
        RealtimeRecording recording = await _fake.StartAsync();

        SessionException failed = await Assert.ThrowsAsync<SessionException>(() => recording.StopAsync(Token));

        Assert.StartsWith("ffmpeg exited with code 1 while it encoded the recording: ", failed.Message, StringComparison.Ordinal);
        Assert.Contains("Error writing trailer", failed.Message, StringComparison.Ordinal);
        Assert.Contains(recording.Paths.Mkv, failed.Message, StringComparison.Ordinal);
        Assert.Contains(recording.Paths.FfmpegLog, failed.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(recording.Paths.Mkv), "the .mkv was not kept");
        Assert.DoesNotContain(_fake.Runs, run => run.Arguments.Contains("-movflags"));
    }

    [Fact]
    public async Task ConcurrentProbesUseTheirOwnLogs()
    {
        TaskCompletionSource bothProbing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConcurrentBag<string> probeLogs = [];
        _fake.BeforeProbe = async request =>
        {
            probeLogs.Add(request.LogPath);
            if (probeLogs.Count >= 2)
            {
                bothProbing.TrySetResult();
            }

            await bothProbing.Task.WaitAsync(RegistryHarness.HangGuard, Token);
        };

        RealtimeRecording[] recordings = await Task.WhenAll(
            _fake.StartAsync(session: "first", ffmpeg: @"C:\tools\a\ffmpeg.exe"),
            _fake.StartAsync(session: "second", ffmpeg: @"C:\tools\b\ffmpeg.exe")
        );
        foreach (RealtimeRecording recording in recordings)
        {
            await recording.StopAsync(Token);
        }

        Assert.Equal(2, probeLogs.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.DoesNotContain(probeLogs, log => recordings.Any(recording => recording.Paths.FfmpegLog == log || recording.Paths.CaptureLog == log));
    }

    [Fact]
    public async Task AnEncoderThatFailedAtStartIsNotTriedFirstAgain()
    {
        _fake.EncodersFailingAtStart.Add("h264_nvenc");
        RealtimeRecording first = await _fake.StartAsync(session: "first");
        await first.StopAsync(Token);

        RealtimeRecording second = await _fake.StartAsync(session: "second");
        await second.StopAsync(Token);

        Assert.Equal("libx264", second.Started.Encoder);
        Assert.Single(_fake.Events, entry => entry == "start:ffmpeg:h264_nvenc");
    }

    [Fact]
    public async Task ACancelledStartLeavesNoFiles()
    {
        _fake.HelperSilent = true;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        Task<RealtimeRecording> start = _fake.StartAsync(cancellationToken: cancel.Token);
        await RegistryHarness.WaitUntilAsync(() => _fake.Events.Contains("start:helper"), start);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.Empty(_fake.StartFiles());
    }

    [Fact]
    public async Task AnUnwritableDeadlineAtStopStillFinishesTheClip()
    {
        RealtimeRecording recording = await _fake.StartAsync();
        RealtimeStopped stopped;
        // Held open for the whole stop, the deadline file cannot be replaced by the stop's move however often it is tried.
        using (new FileStream(recording.Paths.Deadline, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            stopped = await recording.StopAsync(Token);
        }

        string warning = stopped.Warning ?? "";
        Assert.True(File.Exists(stopped.Clip.Path), "the clip was not finished");
        Assert.Contains("could not be written", warning, StringComparison.Ordinal);
        Assert.Contains("The capture helper was killed instead, so the clip ends there.", warning, StringComparison.Ordinal);
        Assert.False(File.Exists(recording.Paths.Deadline + ".tmp"), "the deadline's temporary file was left behind");
    }

    [Fact]
    public async Task AStopWhoseDeadlineMoveMeetsAReadOfTheFileTriesAgainAndEndsTheCaptureByTheDeadline()
    {
        RealtimeRecording recording = await _fake.StartAsync();
        // Held as the helper holds the file while it reads it, shared for delete, which Windows still refuses to replace; let go
        // at the first retry the recording logs, so the move's next try finds the file free.
        FileStream read = new(recording.Paths.Deadline, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        _fake.OnLog = _ => read.Dispose();
        RealtimeStopped stopped;
        try
        {
            stopped = await recording.StopAsync(Token);
        }
        finally
        {
            await read.DisposeAsync();
        }

        Assert.DoesNotContain("could not be written", stopped.Warning ?? "", StringComparison.Ordinal);
        Assert.True(_fake.HelperKilledAt is null, $"the helper was killed rather than ended by its deadline: {stopped.Warning}");
        Assert.NotNull(_fake.DeadlineAtHelperEnd);
        Assert.Contains(_fake.LogLines, line => line.Contains(recording.Paths.Deadline, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AKillAfterTheEndDoesNotThrow()
    {
        string deadline = Path.Combine(_fake.ProjectDir, "ended.deadline");
        File.WriteAllText(deadline, DateTimeOffset.UtcNow.AddSeconds(-1).UtcDateTime.ToString("o", CultureInfo.InvariantCulture) + "\n");
        RealtimePipeline pipeline = await RealtimePipeline.StartAsync(
            _fake.Environment,
            _fake.EncodeRequest(Path.Combine(_fake.ProjectDir, "ended.mkv")),
            _fake.CaptureRequest(deadline)
        );
        await pipeline.FinishAsync();

        await pipeline.KillHelperAsync();
    }

    [Fact]
    public async Task AnUnrunnableFfmpegIsRefusedWithTheFix()
    {
        _fake.FfmpegRunFailure = new Win32Exception(193, "%1 is not a valid Win32 application.");

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() => _fake.StartAsync());

        Assert.StartsWith(@"ffmpeg at C:\tools\ffmpeg.exe could not be run to test its encoders (log ", refused.Message, StringComparison.Ordinal);
        Assert.Contains("): %1 is not a valid Win32 application. ", refused.Message, StringComparison.Ordinal);
        Assert.EndsWith(
            "Point FFMPEG_PATH at a working ffmpeg.exe, or install it with winget install Gyan.FFmpeg.",
            refused.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task AnUnwritableRecordingsFolderIsRefusedWithThePath()
    {
        File.WriteAllText(Path.Combine(_fake.ProjectDir, ".godot"), "a file where the folder belongs");

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() => _fake.StartAsync());

        Assert.StartsWith($"The real-time recordings folder {_fake.Recordings} could not be created: ", refused.Message, StringComparison.Ordinal);
        Assert.EndsWith("Check that the project folder is writable.", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheNoEncoderRefusalNamesTheLogItsProbesWrote()
    {
        _fake.UnusableEncoders.UnionWith(["h264_nvenc", "libx264", "h264_mf"]);

        SessionException first = await Assert.ThrowsAsync<SessionException>(() => _fake.StartAsync(session: "first"));
        SessionException second = await Assert.ThrowsAsync<SessionException>(() => _fake.StartAsync(session: "second"));

        string log = LogNamedIn(first.Message);
        Assert.Equal(log, LogNamedIn(second.Message));
        Assert.True(File.Exists(log), $"the refusal names {log}, which was never written");
    }

    [Fact]
    public async Task AStartWithNoFrameWithinTheAllowanceIsRefused()
    {
        FakeTimeProvider clockTime = new();
        using FakeRealtime fake = new(clockTime) { HelperSilent = true };
        Task<RealtimeRecording> start = fake.StartAsync();
        await RegistryHarness.WaitUntilAsync(() => fake.Events.Contains("start:helper"), start);

        // Advanced until the start ends, so a busy machine slow to set the allowance's timer still sees it pass; the wall-time
        // bound is only a hang guard.
        var wall = System.Diagnostics.Stopwatch.StartNew();
        while (!start.IsCompleted && wall.Elapsed < RegistryHarness.HangGuard)
        {
            clockTime.Advance(TimeSpan.FromMilliseconds(500));
            await Task.Delay(10, Token);
        }

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() => start);
        Assert.StartsWith(
            "The capture helper sent no frame within 10 s of load-adjusted time, so the recording did not start; the helper and ffmpeg "
                + "were stopped. ",
            refused.Message,
            StringComparison.Ordinal
        );
        Assert.Empty(fake.StartFiles());
    }

    [Fact]
    public async Task AHelperEndingBeforeItsFirstFrameIsRefusedWithItsLastLines()
    {
        _fake.HelperFrameLimit = 0;
        _fake.HelperExit = 5;
        _fake.HelperLines = ["godot-mcp-capture: the window 4242 closed."];

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() => _fake.StartAsync());

        Assert.StartsWith(
            "The capture helper exited with code 5 before its first frame, so the recording did not start: ",
            refused.Message,
            StringComparison.Ordinal
        );
        Assert.Contains("godot-mcp-capture: the window 4242 closed.", refused.Message, StringComparison.Ordinal);
        Assert.EndsWith("-capture.log.", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A helper that sent its first frame and then ended before ffmpeg opened its encoder, as a starved ffmpeg leaves it, is not
    /// said to have ended before its first frame.
    /// </summary>
    [Fact]
    public async Task AHelperEndingAfterItsFirstFrameBeforeTheEncoderOpenedIsNotSaidToHaveEndedBeforeIt()
    {
        _fake.FfmpegHoldsEncoder = true;
        _fake.HelperFrameLimit = 1;
        _fake.HelperExit = 0;
        _fake.HelperLines = ["godot-mcp-capture: 1 frames in 2.6 s (0.4 fps of 30)"];

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() => _fake.StartAsync());

        Assert.Equal(FakeRealtime.FirstWriteBytes, _fake.FfmpegBytes);
        Assert.DoesNotContain("before its first frame", refused.Message, StringComparison.Ordinal);
        Assert.Contains("after its first frame, before ffmpeg opened its encoder", refused.Message, StringComparison.Ordinal);
        Assert.Contains("godot-mcp-capture: 1 frames in 2.6 s (0.4 fps of 30)", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusedStartDeletesItsDeadlineAndMkvAndKeepsItsLogs()
    {
        _fake.HelperFrameLimit = 0;
        _fake.HelperExit = 5;

        await Assert.ThrowsAsync<SessionException>(() => _fake.StartAsync());

        Assert.Empty(_fake.StartFiles());
        List<string> files = [.. Directory.EnumerateFiles(_fake.Recordings)];
        Assert.Contains(files, file => file.EndsWith("-capture.log", StringComparison.Ordinal));
        Assert.Contains(files, file => file.EndsWith("-ffmpeg.log", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AProbeRefusalEndsWithTheHelpersLastLine()
    {
        _fake.ProbeExit = 2;
        _fake.ProbeLines = ["godot-mcp-capture: probing window 4242", "godot-mcp-capture: window 4242 is cloaked, so it cannot be captured."];

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() => _fake.StartAsync());

        Assert.StartsWith(
            "The capture helper cannot record the game's window: godot-mcp-capture: window 4242 is cloaked, so it cannot be captured. (see ",
            refused.Message,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain(_fake.Events, entry => entry.StartsWith("start:ffmpeg", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WithAudioTheHelperGetsThePidAndAFreshPipeThatFfmpegReads()
    {
        RealtimeRecording first = await _fake.StartAsync(session: "first", audioPid: GamePid);
        RealtimeStopped stopped = await first.StopAsync(Token);
        RealtimeRecording second = await _fake.StartAsync(session: "second", audioPid: GamePid);
        await second.StopAsync(Token);

        List<ToolProcessRequest> captures = [.. _fake.Starts.Where(IsCapture)];
        List<string> pipes = [.. captures.Select(capture => ValueAfter(capture, "--audio-pipe"))];
        Assert.Equal(2, pipes.Count);
        Assert.All(captures, capture => Assert.Equal("77", ValueAfter(capture, "--audio-pid")));
        Assert.All(pipes, pipe => Assert.Matches(PipeName(), pipe));
        Assert.NotEqual(pipes[0], pipes[1]);
        Assert.Equal(
            pipes.Select(pipe => $@"\\.\pipe\{pipe}"),
            _fake.Starts.Where(IsEncode).Select(encode => encode.Arguments[encode.Arguments.ToList().LastIndexOf("-i") + 1])
        );
        Assert.All(_fake.Starts.Where(IsProbe), probe => Assert.Equal("77", ValueAfter(probe, "--audio-pid")));
        Assert.True(first.Started.Audio);
        Assert.True(stopped.Clip.Audio);
        Assert.Null(first.Started.Warning);
    }

    [Fact]
    public async Task WithoutAudioNoProcessGetsAnAudioArgument()
    {
        RealtimeRecording recording = await _fake.StartAsync();
        RealtimeStopped stopped = await recording.StopAsync(Token);

        Assert.All(
            _fake.Starts,
            request => Assert.DoesNotContain(request.Arguments, argument => argument is "--audio-pid" or "--audio-pipe" or "-c:a")
        );
        Assert.False(recording.Started.Audio);
        Assert.False(stopped.Clip.Audio);
    }

    [Theory]
    [InlineData(true, 77)]
    [InlineData(false, null)]
    public async Task ANoTrackStartWarnsInTheStartAndTheClip(bool muted, int? gameProcessId)
    {
        (int? audioPid, string? warning) = RealtimeAudio.Choose("game", requested: true, muted, gameProcessId);
        RealtimeRecording recording = await _fake.StartAsync(audioPid: audioPid, audioWarning: warning);
        RealtimeStopped stopped = await recording.StopAsync(Token);

        Assert.NotNull(warning);
        Assert.Equal(warning, recording.Started.Warning);
        Assert.Contains(warning, (stopped.Warning ?? "").Split("; "));
        Assert.False(recording.Started.Audio);
        Assert.False(stopped.Clip.Audio);
        Assert.DoesNotContain(_fake.Starts, request => request.Arguments.Contains("--audio-pid"));
    }

    [Fact]
    public async Task AnAudioActivationFailureAtTheProbeRecordsVideoOnlyWithTheHelpersLine()
    {
        _fake.AudioActivationFails = true;
        RealtimeRecording recording = await _fake.StartAsync(audioPid: GamePid);
        RealtimeStopped stopped = await recording.StopAsync(Token);

        Assert.Equal(ActivationWarning, recording.Started.Warning);
        Assert.Contains(ActivationWarning, (stopped.Warning ?? "").Split("; "));
        Assert.False(recording.Started.Audio);
        Assert.False(stopped.Clip.Audio);
        Assert.True(File.Exists(stopped.Clip.Path), "the video-only clip was not finished");
        Assert.Equal(["start:probe:audio", "start:probe"], _fake.Events.Where(entry => entry.StartsWith("start:probe", StringComparison.Ordinal)));
        Assert.DoesNotContain(
            _fake.Starts.Where(request => !IsProbe(request)),
            request => request.Arguments.Contains("--audio-pid") || request.Arguments.Contains("-c:a")
        );
    }

    [Fact]
    public async Task AnAudioActivationFailureAtTheCaptureStartsOnceMoreWithVideoOnly()
    {
        _fake.CaptureAudioActivationFails = true;
        RealtimeRecording recording = await _fake.StartAsync(audioPid: GamePid);
        RealtimeStopped stopped = await recording.StopAsync(Token);

        Assert.Equal(ActivationWarning, recording.Started.Warning);
        Assert.Contains(ActivationWarning, (stopped.Warning ?? "").Split("; "));
        Assert.False(recording.Started.Audio);
        Assert.False(stopped.Clip.Audio);
        Assert.Equal("h264_nvenc", recording.Started.Encoder);
        Assert.True(File.Exists(stopped.Clip.Path), "the video-only clip was not finished");
        Assert.Equal(
            ["start:probe", "start:ffmpeg:h264_nvenc", "start:helper:audio", "start:ffmpeg:h264_nvenc", "start:helper"],
            _fake.Events.Where(entry => entry.StartsWith("start:", StringComparison.Ordinal))
        );
        ToolProcessRequest[] started = [.. _fake.Starts.Where(request => !IsProbe(request))];
        Assert.Equal(GamePid.ToString(CultureInfo.InvariantCulture), ValueAfter(started[1], "--audio-pid"));
        Assert.DoesNotContain(started[2].Arguments, argument => argument is "s16le" or "-c:a");
        Assert.Single(started[2].Arguments, argument => argument == "-i");
        Assert.DoesNotContain(started[3].Arguments, argument => argument is "--audio-pid" or "--audio-pipe");
    }

    [Fact]
    public async Task EachEncoderTriedWithAudioReadsThePipeOfTheHelperStartedWithIt()
    {
        _fake.EncodersFailingAtStart.Add("h264_nvenc");

        RealtimeRecording recording = await _fake.StartAsync(audioPid: GamePid);
        await recording.StopAsync(Token);

        ToolProcessRequest[] started = [.. _fake.Starts.Where(request => !IsProbe(request))];
        Assert.Equal([true, false, true, false], started.Select(IsEncode));
        string[] pipes = [ValueAfter(started[1], "--audio-pipe"), ValueAfter(started[3], "--audio-pipe")];
        Assert.NotEqual(pipes[0], pipes[1]);
        Assert.Equal(pipes.Select(pipe => $@"\\.\pipe\{pipe}"), [LastInput(started[0]), LastInput(started[2])]);
        Assert.Equal("libx264", recording.Started.Encoder);
        Assert.True(recording.Started.Audio);
    }

    [Fact]
    public async Task ARealtimeClipIsDeliveredToItsNamedPath()
    {
        RealtimeRecording recording = await _fake.StartAsync(path: "clips/x.mp4");
        RealtimeStopped stopped = await recording.StopAsync(Token);

        string destination = Path.Combine(_fake.ProjectDir, "clips", "x.mp4");
        Assert.Equal(destination, stopped.Clip.Path);
        Assert.True(File.Exists(destination), $"the clip was not delivered to {destination}");
        Assert.False(File.Exists(recording.Paths.Mp4), "the clip was left in recordings/ too");
    }

    [Fact]
    public async Task ARealtimeStartReportsWhereItsClipWillGo()
    {
        RealtimeRecording recording = await _fake.StartAsync(path: "clips/x.mp4");
        await recording.StopAsync(Token);

        Assert.Equal(Path.Combine(_fake.ProjectDir, "clips", "x.mp4"), recording.Started.Destination);
        Assert.Equal(recording.Paths.Mp4, recording.Started.Path);
    }

    [Fact]
    public async Task ARealtimeClipWhoseDestinationAppearedIsKeptWithAWarning()
    {
        string destination = Path.Combine(Directory.CreateDirectory(Path.Combine(_fake.ProjectDir, "clips")).FullName, "x.mp4");
        RealtimeRecording recording = await _fake.StartAsync(path: "clips/x.mp4");
        _fake.BeforeRemux = () =>
        {
            File.WriteAllBytes(destination, [9]);
            return Task.CompletedTask;
        };

        RealtimeStopped stopped = await recording.StopAsync(Token);

        // The reason is the system's own message for a file already there, in the system's language.
        Assert.Matches(
            $"(?:^|; )the clip could not be moved to {Regex.Escape(destination)}: [^;]+; it is kept at {Regex.Escape(recording.Paths.Mp4)}(?:; |$)",
            stopped.Warning ?? ""
        );
        Assert.Equal(recording.Paths.Mp4, stopped.Clip.Path);
        Assert.True(File.Exists(recording.Paths.Mp4), "the kept clip is not in recordings/");
        Assert.Equal([9], File.ReadAllBytes(destination));
    }

    [Fact]
    public async Task ARealtimeClipWhoseDestinationFolderBecameALinkOutsideIsKeptWithAWarning()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "junctions are a Windows link");
        using TempDirectory outside = new();
        string clips = Directory.CreateDirectory(Path.Combine(_fake.ProjectDir, "clips")).FullName;
        RealtimeRecording recording = await _fake.StartAsync(path: "clips/x.mp4");
        _fake.BeforeRemux = () =>
        {
            Directory.Delete(clips);
            Links.MakeJunction(clips, outside.Path);
            return Task.CompletedTask;
        };

        try
        {
            RealtimeStopped stopped = await recording.StopAsync(Token);

            Assert.Contains(
                $"the clip could not be moved to {Path.Combine(clips, "x.mp4")}: path clips/x.mp4 leads through a link to {outside.Path}, "
                    + $"outside the project; save inside the project; it is kept at {recording.Paths.Mp4}",
                stopped.Warning ?? "",
                StringComparison.Ordinal
            );
            Assert.Equal(recording.Paths.Mp4, stopped.Clip.Path);
            Assert.Empty(Directory.GetFileSystemEntries(outside.Path));
        }
        finally
        {
            // The junction goes before the outside folder it leads to is cleaned up.
            Directory.Delete(clips);
        }
    }

    [Fact]
    public async Task AnExitDeliveryToAnotherVolumeKeepsTheClipWithAWarning()
    {
        string clips = Path.Combine(_fake.ProjectDir, "clips");
        string destination = Path.Combine(clips, "x.mp4");
        _fake.Rename = (_, _, _) => false;
        RealtimeRecording recording = await _fake.StartAsync(path: "clips/x.mp4");

        recording.MarkExit();
        await recording.EndCaptureAsync();
        RealtimeOutcome outcome = await recording.Finished.WaitAsync(RegistryHarness.HangGuard, Token);

        RealtimeStopped stopped = Assert.IsType<RealtimeStopped>(outcome.Stopped);
        AssertKeptForTheExit(recording, destination, stopped);
        Assert.False(Directory.Exists(clips), $"the exit's delivery left the folder {clips} it made");
    }

    [Fact]
    public async Task ARecordingMarkedForTheExitBeforeItsRemuxDeliversByRenameOnly()
    {
        string destination = Path.Combine(Directory.CreateDirectory(Path.Combine(_fake.ProjectDir, "clips")).FullName, "x.mp4");
        _fake.Rename = (_, _, _) => false;
        RealtimeRecording recording = await _fake.StartAsync(path: "clips/x.mp4");
        _fake.BeforeRemux = () =>
        {
            recording.MarkExit();
            return Task.CompletedTask;
        };

        RealtimeStopped stopped = await recording.StopAsync(Token);

        AssertKeptForTheExit(recording, destination, stopped);
        Assert.Empty(Directory.GetFileSystemEntries(Path.GetDirectoryName(destination)!));
    }

    [Fact]
    public async Task AStopDeliveryToAnotherVolumeStillCopies()
    {
        string destination = Path.Combine(_fake.ProjectDir, "clips", "x.mp4");
        _fake.Rename = (_, _, _) => false;
        RealtimeRecording recording = await _fake.StartAsync(path: "clips/x.mp4");

        RealtimeStopped stopped = await recording.StopAsync(Token);

        Assert.Equal(destination, stopped.Clip.Path);
        Assert.True(File.Exists(destination), $"the clip was not copied to {destination}");
        Assert.False(File.Exists(recording.Paths.Mp4), "the copied clip's source was left in recordings/");
        Assert.DoesNotContain("could not be moved", stopped.Warning ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARealtimeStartToAPathOutsideTheProjectIsRefusedBeforeAnyProcessStarts()
    {
        await using RegistryHarness harness = new();
        harness.Sessions.Realtime = _fake.Environment;
        RuntimeTools tools = new(harness.Sessions, TestCSharp.Unused());
        string project = harness.Project("game");
        using FakeBridge game = await harness.AttachFakeGameAsync(project, "game", new FakeHello { WindowHandle = FakeRealtime.Hwnd });
        using TempDirectory outside = new();
        string path = Path.Combine(outside.Path, "x.mp4");

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            tools.RecordMarkAsync("start", new RecordMarkOptions(Path: path), cancellationToken: Token)
        );

        Assert.Equal($"path {path} resolves outside the project {project}; save inside the project", refused.Message);
        Assert.Empty(_fake.Starts);
        Assert.Empty(_fake.Runs);
    }

    /// <summary>The clip kept in recordings/ with the exit's refusal to copy it to another volume, nothing left at the destination.</summary>
    private static void AssertKeptForTheExit(RealtimeRecording recording, string destination, RealtimeStopped stopped)
    {
        string clip = recording.Paths.Mp4;
        Assert.Contains(
            $"the clip could not be moved to {destination}: {clip} is on another volume than {destination}; "
                + $"the server's exit leaves no time to copy it; it is kept at {clip}",
            stopped.Warning ?? "",
            StringComparison.Ordinal
        );
        Assert.Equal(clip, stopped.Clip.Path);
        Assert.True(File.Exists(clip), "the kept clip is not in recordings/");
        Assert.False(File.Exists(destination), $"a file was written at {destination}");
    }

    private static string LastInput(ToolProcessRequest encode) => encode.Arguments[encode.Arguments.ToList().LastIndexOf("-i") + 1];

    private static bool IsProbe(ToolProcessRequest request) => request.Arguments.Contains("--probe");

    private static bool IsCapture(ToolProcessRequest request) => request.Arguments.Contains("--until-file");

    private static bool IsEncode(ToolProcessRequest request) => !request.Arguments.Contains("--hwnd");

    private static string ValueAfter(ToolProcessRequest request, string name)
    {
        List<string> arguments = [.. request.Arguments];
        int at = arguments.IndexOf(name);
        return at >= 0 ? arguments[at + 1] : throw new InvalidOperationException($"{name} not in: {string.Join(' ', arguments)}");
    }

    /// <summary>The stop's warning of a recording whose helper said <paramref name="lines"/> and then exited for a resize.</summary>
    private async Task<string> ResizedWarningWithLinesAsync(params string[] lines)
    {
        _fake.FrameInterval = TimeSpan.FromMilliseconds(5);
        _fake.HelperFrameLimit = 5;
        _fake.HelperExit = 3;
        _fake.HelperLines = lines;
        _fake.HelperEndRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        RealtimeRecording recording = await _fake.StartAsync();
        _fake.HelperEndRelease.TrySetResult();
        await recording.Finished.WaitAsync(RegistryHarness.HangGuard, Token);

        RealtimeStopped stopped = await recording.StopAsync(Token);
        return stopped.Warning ?? "";
    }

    /// <summary>The minimized warning follows the resize warning and comes before the low-rate one, when a busy machine adds it.</summary>
    private static void AssertMinimizedAfterResize(string warning, string minimized)
    {
        int at = warning.IndexOf(minimized, StringComparison.Ordinal);
        Assert.True(at >= 0, $"no minimized warning in: {warning}");
        Match resize = ResizeWarning().Match(warning);
        Assert.True(resize.Success && resize.Index < at, $"the minimized warning does not follow the resize warning: {warning}");
        Match lowRate = LowRateWarning().Match(warning);
        Assert.True(!lowRate.Success || lowRate.Index > at, $"the minimized warning does not precede the low-rate warning: {warning}");
    }

    /// <summary>The whole frames in the bytes ffmpeg took.</summary>
    private long FramesTaken() => FrameStream.FramesIn(_fake.FfmpegBytes, FakeRealtime.Width, FakeRealtime.Height);

    private static string LogNamedIn(string message) =>
        SeeLog().Match(message) is { Success: true } match
            ? match.Groups[1].Value
            : throw new InvalidOperationException($"no log named in: {message}");

    [GeneratedRegex(@"; see (.+)\.$")]
    private static partial Regex SeeLog();

    [GeneratedRegex("^godot-mcp-audio-[0-9a-f]{32}$")]
    private static partial Regex PipeName();

    // Each matches its warning as one whole part of the "; "-joined warnings, so another a busy machine adds beside it does
    // not fail the match; the resize warning holds a "; " of its own, so the warnings are not split.
    [GeneratedRegex(@"(?:^|; )the window changed size at \d+\.\d s; the clip ends there(?:; |$)")]
    private static partial Regex ResizeWarning();

    [GeneratedRegex(@"(?:^|; )the capture got \d+\.\d fps of 60: the machine was busy, so the clip repeats frames(?:; |$)")]
    private static partial Regex LowRateWarning();
}

/// <summary>
/// A real-time recording's environment of fakes: a helper that writes blank frames into a pipe until its deadline file says
/// stop (or a frame limit, with an exit status of the test's choosing), an ffmpeg that counts what it is given and makes its
/// output files, probes and a remux that answer as told, and a window that reads as asked.
/// </summary>
internal sealed class FakeRealtime : IDisposable
{
    public const int Width = 64;
    public const int Height = 32;
    public const long Hwnd = 4242;
    public const int FrameBytes = Width * Height * 4;

    /// <summary>The helper's first write: its stream's header and the first frame's record.</summary>
    public static readonly long FirstWriteBytes = FrameStream.HeaderLength + FrameStream.RecordOverhead + FrameBytes;

    public const string ExpectedHelper = @"C:\server\capture\godot-mcp-capture.exe";

    /// <summary>The line a probe whose process-loopback audio cannot start writes last, when <see cref="AudioActivationFails"/>.</summary>
    public const string AudioActivationLine = "godot-mcp-capture: process-loopback audio for process 77 could not start: the device is gone.";

    /// <summary>The helper's exit status when process-loopback audio could not start.</summary>
    private const int AudioActivationExit = 4;

    private static readonly Lock LogLock = new();

    private readonly TempDirectory _temp = new();
    private readonly LoadClock _clock;
    private readonly List<FakeHelper> _helpers = [];
    private readonly Lock _killLock = new();
    private long _helperFrames;
    private long _ffmpegBytes;
    private int _windowReads;

    /// <param name="clockTime">The time the processes' ceilings and the wait for the first frame run on; the system's when null.</param>
    public FakeRealtime(TimeProvider? clockTime = null)
    {
        _clock = new LoadClock(clockTime ?? TimeProvider.System, new NoLoadSource());
        Environment = new RealtimeEnvironment
        {
            FindFfmpeg = () => Ffmpeg,
            FindCaptureHelper = () => Helper,
            ExpectedCaptureHelper = ExpectedHelper,
            IsTopLevel = _ => TopLevel,
            ReadWindow = _ =>
            {
                Interlocked.Increment(ref _windowReads);
                return Reading;
            },
            Time = TimeProvider.System,
            Clock = _clock,
            Start = StartProcess,
            Run = RunAsync,
            Logger = new CallbackLogger(this),
            Rename = (source, destination, overwrite) => Rename(source, destination, overwrite),
        };
    }

    /// <summary>The rename a clip's delivery tries first, false for another volume; the real one unless a test sets it.</summary>
    public Func<string, string, bool, bool> Rename { get; set; } = OutputDestination.Rename;

    public RealtimeEnvironment Environment { get; }

    public string ProjectDir => _temp.Path;

    public string Recordings => Path.Combine(ProjectDir, ".godot", "godot-mcp", "recordings");

    public FfmpegLookup Ffmpeg { get; set; } = new(@"C:\tools\ffmpeg.exe", null);

    public string? Helper { get; set; } = @"C:\server\capture\godot-mcp-capture.exe";

    public bool TopLevel { get; set; } = true;

    /// <summary>A 64x32 client area inside its frame, on the desktop.</summary>
    public WindowReading Reading { get; set; } =
        new(new PixelRect(100, 100, 66, 63), (101, 131), (Width, Height), false, new PixelRect(0, 0, 1920, 1080));

    public int WindowReads => Volatile.Read(ref _windowReads);

    public HashSet<string> UnusableEncoders { get; } = [];

    public HashSet<string> EncodersFailingAtStart { get; } = [];

    public int FfmpegExit { get; set; }

    /// <summary>ffmpeg takes frames but opens no encoder before its stdin closes, as one starved of CPU does.</summary>
    public bool FfmpegHoldsEncoder { get; set; }

    /// <summary>The frames the helper writes before it exits with <see cref="HelperExit"/>; null, it runs to its deadline and exits 0.</summary>
    public int? HelperFrameLimit { get; set; }

    public int HelperExit { get; set; }

    /// <summary>
    /// Awaited by a helper at its <see cref="HelperFrameLimit"/> before it exits, so a test can hold its end until the start has
    /// returned; null, it exits at once.
    /// </summary>
    public TaskCompletionSource? HelperEndRelease { get; set; }

    public string[] HelperLines { get; set; } = ["fake capture"];

    /// <summary>The helper writes no frame, running until its deadline passes or it is killed.</summary>
    public bool HelperSilent { get; set; }

    /// <summary>The helper writes frames past its deadline, as a hung helper does, until it is killed or this is cleared.</summary>
    public bool HelperIgnoresDeadline { get; set; }

    /// <summary>When a helper was first killed, on the time the processes' ceilings run on; null before any was.</summary>
    public DateTimeOffset? HelperKilledAt
    {
        get
        {
            lock (_killLock)
            {
                return field;
            }
        }
        private set;
    }

    /// <summary>Awaited by the remux before it writes the .mp4, so a test can hold a recording at its last step.</summary>
    public Func<Task>? BeforeRemux { get; set; }

    /// <summary>What the remux's run throws, as a failure the recording does not expect does.</summary>
    public Exception? RemuxFailure { get; set; }

    /// <summary>The helper's probe's exit status; any but 0 writes no size and logs <see cref="ProbeLines"/>.</summary>
    public int ProbeExit { get; set; }

    public string[] ProbeLines { get; set; } = ["godot-mcp-capture: the window cannot be captured."];

    /// <summary>A probe given <c>--audio-pid</c> exits 4 with <see cref="AudioActivationLine"/>, as one whose audio cannot start does.</summary>
    public bool AudioActivationFails { get; set; }

    /// <summary>
    /// A capture given <c>--audio-pid</c> exits 4 with <see cref="AudioActivationLine"/> before its first frame, as one does
    /// whose audio stops being able to start after its probe's did.
    /// </summary>
    public bool CaptureAudioActivationFails { get; set; }

    /// <summary>What an encoder probe's run throws, as an ffmpeg that cannot be started does.</summary>
    public Exception? FfmpegRunFailure { get; set; }

    public TimeSpan FrameInterval { get; set; } = TimeSpan.FromMilliseconds(20);

    public Func<ToolProcessRequest, Task>? BeforeProbe { get; set; }

    /// <summary>Called with each line the recording logs, on the thread that logs it, after the line is in <see cref="LogLines"/>.</summary>
    public Action<string>? OnLog { get; set; }

    /// <summary>Every line the recording logged, in order.</summary>
    public ConcurrentQueue<string> LogLines { get; } = new();

    public ConcurrentQueue<string> Events { get; } = new();

    public ConcurrentQueue<ToolProcessRequest> Runs { get; } = new();

    /// <summary>Every process started: the helper's probes and captures and ffmpeg's encodes, in start order.</summary>
    public ConcurrentQueue<ToolProcessRequest> Starts { get; } = new();

    public bool DeadlineExistedAtProbe { get; private set; }

    public DateTimeOffset? DeadlineAtHelperStart { get; set; }

    public DateTimeOffset? DeadlineAtHelperEnd { get; set; }

    public long HelperFramesWritten => Interlocked.Read(ref _helperFrames);

    public long FfmpegBytes => Interlocked.Read(ref _ffmpegBytes);

    public Task<RealtimeRecording> StartAsync(
        int fps = 30,
        int maxSeconds = 600,
        string session = "game",
        string? ffmpeg = null,
        CancellationToken? cancellationToken = null,
        int? audioPid = null,
        string? audioWarning = null,
        string? path = null,
        bool overwrite = false
    ) =>
        RealtimeRecording.StartAsync(
            Environment,
            new RealtimeStart(session, ProjectDir, Target(ffmpeg ?? Ffmpeg.Path!), fps, maxSeconds, DateTimeOffset.UtcNow)
            {
                StartedSeconds = 0,
                AudioPid = audioPid,
                AudioWarning = audioWarning,
                Destination = path is null ? null : Destination(path, overwrite),
                Overwrite = overwrite,
            },
            cancellationToken ?? TestContext.Current.CancellationToken
        );

    /// <summary>The clip destination <paramref name="path"/> names in the project, checked as a start with that path checks it.</summary>
    private OutputTarget Destination(string path, bool overwrite)
    {
        var places = OutputPlaces.Find(ProjectDir, NullLogger.Instance);
        return OutputDestination.Resolve(places, path, ".mp4", overwrite);
    }

    public static RealtimeTarget Target(string ffmpeg) =>
        new(ffmpeg, @"C:\server\capture\godot-mcp-capture.exe", Hwnd, new PixelRect(1, 31, Width, Height), null);

    /// <summary>The files a start that did not go ahead must not leave: the .mkv, the deadline file and its temporary.</summary>
    public IEnumerable<string> StartFiles() =>
        Directory.Exists(Recordings)
            ? Directory
                .EnumerateFiles(Recordings)
                .Where(file =>
                    file.EndsWith(".mkv", StringComparison.Ordinal)
                    || file.EndsWith(".deadline", StringComparison.Ordinal)
                    || file.EndsWith(".deadline.tmp", StringComparison.Ordinal)
                )
            : [];

    /// <summary>An encode of the fake window's frames into <paramref name="mkv"/>, as a recording asks ffmpeg for one.</summary>
    public ToolProcessRequest EncodeRequest(string mkv) =>
        new(
            Ffmpeg.Path!,
            RealtimeEncode.EncodeArguments(RealtimeEncode.Libx264, mkv, audioPipe: null),
            ProjectDir,
            Path.Combine(ProjectDir, "ffmpeg.log"),
            TimeSpan.FromMinutes(1)
        )
        {
            KeepStandardInput = true,
            PipeStandardOutput = true,
        };

    /// <summary>A capture of the fake window until <paramref name="deadline"/> says stop, as a recording asks the helper for one.</summary>
    public ToolProcessRequest CaptureRequest(string deadline) =>
        new(
            Helper!,
            ["--hwnd", "4242", "--crop", "1,31,64,32", "--fps", "30", "--until-file", deadline],
            ProjectDir,
            Path.Combine(ProjectDir, "capture.log"),
            TimeSpan.FromMinutes(1)
        )
        {
            PipeStandardOutput = true,
        };

    public static DateTimeOffset ReadDeadline(string path) =>
        TryReadDeadline(path, out DateTimeOffset deadline) ? deadline : throw new InvalidOperationException($"{path} holds no deadline");

    /// <summary>Reads a deadline file as the helper does: shared with a writer that replaces it by a move.</summary>
    public static bool TryReadDeadline(string path, out DateTimeOffset deadline)
    {
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using StreamReader reader = new(stream);
            return DateTimeOffset.TryParse(reader.ReadToEnd().Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out deadline);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            deadline = default;
            return false;
        }
    }

    public void Dispose()
    {
        foreach (FakeHelper helper in _helpers)
        {
            helper.Dispose();
        }

        _clock.Dispose();
        _temp.Dispose();
    }

    internal void CountHelperFrame() => Interlocked.Increment(ref _helperFrames);

    /// <summary>Notes a helper's kill, at the time the processes' ceilings run on, unless one was noted already.</summary>
    internal void NoteHelperKill()
    {
        lock (_killLock)
        {
            HelperKilledAt ??= _clock.Time.GetUtcNow();
        }
    }

    internal void CountFfmpegBytes(int count) => Interlocked.Add(ref _ffmpegBytes, count);

    internal static void Log(ToolProcessRequest request, IEnumerable<string> lines)
    {
        lock (LogLock)
        {
            File.AppendAllLines(request.LogPath, lines);
        }
    }

    internal static ToolProcessResult Exit(int code) => new(code, TimeSpan.Zero, KillReason.None);

    private IRealtimeProcess StartProcess(ToolProcessRequest request)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(request.LogPath)!);
        if (!request.AppendToLog)
        {
            File.WriteAllText(request.LogPath, "");
        }

        Starts.Enqueue(request);
        if (!request.Arguments.Contains("--hwnd"))
        {
            string encoder = request.Arguments[request.Arguments.ToList().IndexOf("-c:v") + 1];
            Events.Enqueue($"start:ffmpeg:{encoder}");
            return new FakeFfmpeg(this, request, EncodersFailingAtStart.Contains(encoder));
        }

        if (request.Arguments.Contains("--probe"))
        {
            return StartProbe(request);
        }

        if (CaptureAudioActivationFails && request.Arguments.Contains("--audio-pid"))
        {
            Events.Enqueue("start:helper:audio");
            Log(request, [AudioActivationLine]);
            return new FakeProbe("", AudioActivationExit);
        }

        Events.Enqueue("start:helper");
        FakeHelper helper = new(this, request);
        lock (_helpers)
        {
            _helpers.Add(helper);
        }

        return helper;
    }

    /// <summary>The helper's probe: exit 4 when its audio is asked for and fails to start, else the size or the probe's refusal.</summary>
    private FakeProbe StartProbe(ToolProcessRequest request)
    {
        if (request.Arguments.Contains("--audio-pid") && AudioActivationFails)
        {
            Events.Enqueue("start:probe:audio");
            Log(request, [AudioActivationLine]);
            return new FakeProbe("", AudioActivationExit);
        }

        Events.Enqueue("start:probe");
        Log(request, ProbeExit == 0 ? ["item 66x63, crop 1,31,64,32"] : ProbeLines);
        return new FakeProbe(ProbeExit == 0 ? FormattableString.Invariant($"{Width}x{Height}\n") : "", ProbeExit);
    }

    private async Task<ToolProcessResult> RunAsync(ToolProcessRequest request, CancellationToken cancellationToken)
    {
        Runs.Enqueue(request);
        List<string> arguments = [.. request.Arguments];
        if (arguments.Contains("lavfi"))
        {
            string encoder = arguments[arguments.IndexOf("-c:v") + 1];
            Events.Enqueue($"run:probe:{encoder}");
            DeadlineExistedAtProbe |= Directory.EnumerateFiles(request.WorkingDirectory, "*.deadline").Any();
            if (FfmpegRunFailure is { } failure)
            {
                throw failure;
            }

            if (BeforeProbe is { } hook)
            {
                await hook(request);
            }

            bool usable = !UnusableEncoders.Contains(encoder);
            Log(request, [usable ? $"[{encoder}] encoded one frame" : $"[{encoder} @ 0x1] Error while opening encoder"]);
            return Exit(usable ? 0 : 1);
        }

        Events.Enqueue("run:remux");
        if (BeforeRemux is { } hold)
        {
            await hold();
        }

        if (RemuxFailure is { } remuxFailure)
        {
            throw remuxFailure;
        }

        File.Copy(arguments[arguments.IndexOf("-i") + 1], arguments[^1], overwrite: true);
        return Exit(0);
    }

    /// <summary>The recording's log: each line kept in <see cref="LogLines"/>, then handed to <see cref="OnLog"/>.</summary>
    private sealed class CallbackLogger(FakeRealtime owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            string line = formatter(state, exception);
            owner.LogLines.Enqueue(line);
            owner.OnLog?.Invoke(line);
        }
    }

    /// <summary>The helper's probe: its size on stdout and its exit status.</summary>
    private sealed class FakeProbe(string size, int exitCode) : IRealtimeProcess
    {
        public Stream StandardInput => throw new InvalidOperationException("the probe's stdin is closed");

        public Stream StandardOutput { get; } = new MemoryStream(Encoding.UTF8.GetBytes(size));

        public Task<ToolProcessResult> WaitAsync(CancellationToken cancellationToken) => Task.FromResult(Exit(exitCode));

        public Task KillAsync() => Task.CompletedTask;

        public void Dispose() => StandardOutput.Dispose();
    }
}

/// <summary>
/// ffmpeg's stand-in: it makes its output file, as ffmpeg opens it before its encoder, counts the bytes it is given, opens its
/// encoder once a whole first frame is in and says so on its progress output, and exits once its stdin closes. An encoder that
/// fails at its start takes the first frame, then exits 1 with a progress report that ends the run, refusing what follows as
/// a pipe ffmpeg has closed.
/// </summary>
internal sealed class FakeFfmpeg : IRealtimeProcess
{
    private readonly TaskCompletionSource<ToolProcessResult> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly AnonymousPipeServerStream _progressReader = new(PipeDirection.In);
    private readonly AnonymousPipeClientStream _progress;
    private readonly Lock _progressLock = new();
    private bool _progressClosed;

    public FakeFfmpeg(FakeRealtime owner, ToolProcessRequest request, bool failAtStart)
    {
        _progress = new AnonymousPipeClientStream(PipeDirection.Out, _progressReader.ClientSafePipeHandle);
        File.WriteAllText(request.Arguments[^1], "");
        StandardInput = new CountingSink(
            FakeRealtime.FirstWriteBytes,
            () => failAtStart ? FailAtStart(request) : owner.FfmpegHoldsEncoder || OpenEncoder(request),
            owner.CountFfmpegBytes,
            () =>
            {
                FakeRealtime.Log(request, owner.FfmpegExit == 0 ? [] : ["[matroska @ 0x1] Error writing trailer: Invalid argument"]);
                End(owner.FfmpegExit, "progress=end");
            }
        );
    }

    public Stream StandardInput { get; }

    public Stream StandardOutput => _progressReader;

    public Task<ToolProcessResult> WaitAsync(CancellationToken cancellationToken) => _exit.Task;

    public Task KillAsync()
    {
        End(-1);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        CloseProgress();
        _progressReader.Dispose();
    }

    private bool OpenEncoder(ToolProcessRequest request)
    {
        File.WriteAllText(request.Arguments[^1], "matroska");
        Report("frame=0", "progress=continue");
        return true;
    }

    private bool FailAtStart(ToolProcessRequest request)
    {
        FakeRealtime.Log(request, ["[h264_nvenc @ 0x1] OpenEncodeSessionEx failed: incompatible client key (21)"]);
        End(1, "frame=0", "progress=end");
        return false;
    }

    private void End(int exitCode, params string[] lastReport)
    {
        Report(lastReport);
        CloseProgress();
        _exit.TrySetResult(FakeRealtime.Exit(exitCode));
    }

    private void Report(params string[] lines)
    {
        lock (_progressLock)
        {
            if (_progressClosed)
            {
                return;
            }

            byte[] report = Encoding.UTF8.GetBytes(string.Concat(lines.Select(line => line + "\n")));
            try
            {
                _progress.Write(report);
            }
            catch (IOException)
            {
                // The reader let go of the progress pipe: nobody reads the report.
            }
        }
    }

    private void CloseProgress()
    {
        lock (_progressLock)
        {
            _progressClosed = true;
            _progress.Dispose();
        }
    }

    /// <summary>
    /// ffmpeg's stdin: counts what is written, calls the first-frame handler once a whole frame is in, and from then on
    /// refuses what is written as a pipe ffmpeg has closed when the handler says the encoder failed; closing it ends ffmpeg.
    /// </summary>
    private sealed class CountingSink(long firstFrameBytes, Func<bool> firstFrame, Action<int> counted, Action closed) : Stream
    {
        private int _closed;
        private long _total;
        private bool _broken;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (_broken)
            {
                throw new IOException("The pipe is being closed.");
            }

            counted(count);
            long before = _total;
            _total += count;
            if (before < firstFrameBytes && _total >= firstFrameBytes)
            {
                _broken = !firstFrame();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0)
            {
                closed();
            }

            base.Dispose(disposing);
        }
    }
}

/// <summary>
/// The capture helper's stand-in: its stream's header, then blank frames' records into a pipe every frame interval
/// (none when silent) until its deadline file names a time past, or until its frame limit, when it exits with the test's
/// status; a reader that goes away ends it with 8.
/// </summary>
internal sealed class FakeHelper : IRealtimeProcess
{
    private readonly FakeRealtime _owner;
    private readonly ToolProcessRequest _request;
    private readonly AnonymousPipeServerStream _reader = new(PipeDirection.In);
    private readonly AnonymousPipeClientStream _writer;
    private readonly CancellationTokenSource _killed = new();
    private readonly TaskCompletionSource<ToolProcessResult> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string _deadline;
    private readonly DateTimeOffset _startDeadline;

    public FakeHelper(FakeRealtime owner, ToolProcessRequest request)
    {
        _owner = owner;
        _request = request;
        _writer = new AnonymousPipeClientStream(PipeDirection.Out, _reader.ClientSafePipeHandle);
        List<string> arguments = [.. request.Arguments];
        _deadline = arguments[arguments.IndexOf("--until-file") + 1];
        _startDeadline = FakeRealtime.ReadDeadline(_deadline);
        owner.DeadlineAtHelperStart = _startDeadline;
        _ = Task.Run(RunAsync);
    }

    public Stream StandardInput => throw new InvalidOperationException("the helper's stdin is closed");

    public Stream StandardOutput => _reader;

    public Task<ToolProcessResult> WaitAsync(CancellationToken cancellationToken) => _exit.Task;

    public async Task KillAsync()
    {
        _owner.NoteHelperKill();
        await _killed.CancelAsync();
        await _exit.Task;
    }

    public void Dispose()
    {
        _reader.Dispose();
        _killed.Dispose();
    }

    private async Task RunAsync()
    {
        byte[] frame = new byte[FakeRealtime.FrameBytes];
        int code = 0;
        int written = 0;
        // A deadline caught mid-move, or unreadable, keeps the last one read, as the helper's own reading does.
        DateTimeOffset deadline = _startDeadline;
        try
        {
            while (true)
            {
                if (await EndAtLimitAsync(written) is { } limitExit)
                {
                    code = limitExit;
                    break;
                }

                if (FakeRealtime.TryReadDeadline(_deadline, out DateTimeOffset read))
                {
                    deadline = read;
                }

                if (deadline <= DateTimeOffset.UtcNow && !_owner.HelperIgnoresDeadline)
                {
                    _owner.DeadlineAtHelperEnd = deadline;
                    break;
                }

                if (!_owner.HelperSilent)
                {
                    byte[] header = written == 0 ? FrameStream.Header(FakeRealtime.Width, FakeRealtime.Height, 30) : [];
                    await _writer.WriteAsync((byte[])[.. header, .. FrameStream.RecordPrefix(written, frame.Length), .. frame], _killed.Token);
                    written++;
                    _owner.CountHelperFrame();
                }

                await Task.Delay(_owner.FrameInterval, _killed.Token);
            }
        }
        catch (IOException)
        {
            code = 8;
        }
        catch (OperationCanceledException)
        {
            code = -1;
        }

        await _writer.DisposeAsync();
        FakeRealtime.Log(_request, _owner.HelperLines);
        _exit.TrySetResult(FakeRealtime.Exit(code));
    }

    /// <summary>At the frame limit, waits for the test's release, if one is set, and gives the exit status; null below it.</summary>
    private async Task<int?> EndAtLimitAsync(int written)
    {
        if (_owner.HelperFrameLimit is not { } limit || written < limit)
        {
            return null;
        }

        if (_owner.HelperEndRelease is { } release)
        {
            await release.Task.WaitAsync(_killed.Token);
        }

        return _owner.HelperExit;
    }
}
