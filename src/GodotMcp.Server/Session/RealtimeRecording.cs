using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using GodotMcp.Capture;
using GodotMcp.Server.Tools;
using Microsoft.Extensions.Logging;

namespace GodotMcp.Server.Session;

/// <summary>
/// What record_mark start returns for a real-time recording: the .mp4 it will finish as, the frame size, rate, whether the clip
/// has the game's sound as an audio track, the encoder, and where the clip is moved once it is finished.
/// </summary>
internal sealed record RealtimeStarted(string Path, int Width, int Height, int Fps, bool Audio, string Encoder, string? Warning)
{
    [JsonPropertyOrder(-2)]
    public string Mark { get; } = Recording.StartMark;

    [JsonPropertyOrder(-1)]
    public string Mode { get; } = RealtimeRecording.Mode;

    /// <summary>The full path the finished clip is moved to; null without one, when it stays at <see cref="Path"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Destination { get; init; }
}

/// <summary>
/// A finished real-time clip: its file, its length from the first frame to the capture's end, its frames, and whether it has
/// an audio track.
/// </summary>
internal sealed record RealtimeClip(string Path, double Seconds, long Frames, double AverageFps, int Width, int Height, bool Audio);

/// <summary>What record_mark stop returns for a real-time recording.</summary>
internal sealed record RealtimeStopped(RealtimeClip Clip, string? Warning)
{
    [JsonPropertyOrder(-2)]
    public string Mark { get; } = Recording.StopMark;

    [JsonPropertyOrder(-1)]
    public string Mode { get; } = RealtimeRecording.Mode;
}

/// <summary>How a real-time recording ended: its clip, or why there is none.</summary>
internal sealed record RealtimeOutcome(RealtimeStopped? Stopped, string? Error);

/// <summary>
/// What a real-time recording captures with: ffmpeg, the capture helper, the window and its client area's crop, and the
/// start's warning.
/// </summary>
internal sealed record RealtimeTarget(string Ffmpeg, string Helper, long Hwnd, PixelRect Crop, string? Warning);

/// <summary>A real-time recording's start: the session, its project folder, the target, the rate, the cap and when it was asked for.</summary>
internal sealed record RealtimeStart(string Session, string ProjectDir, RealtimeTarget Target, int Fps, int MaxSeconds, DateTimeOffset RequestedAt)
{
    /// <summary>The whole seconds from the session's game's launch or attach to this start, as the session's end reports them.</summary>
    public required int StartedSeconds { get; init; }

    /// <summary>The game process whose sound is recorded as the clip's audio track; null for no track.</summary>
    public required int? AudioPid { get; init; }

    /// <summary>Why a track that was asked for is not recorded, which the start and the clip warn of; null otherwise.</summary>
    public required string? AudioWarning { get; init; }

    /// <summary>Where the finished clip is moved, checked at the start against places found then; null, it stays in recordings/.</summary>
    public required OutputTarget? Destination { get; init; }

    /// <summary>Whether the move may replace a file at <see cref="Destination"/>.</summary>
    public required bool Overwrite { get; init; }
}

/// <summary>
/// A real-time recording's files under <c>&lt;project&gt;/.godot/godot-mcp/recordings/</c>, all named from one stem,
/// <c>&lt;UTC yyyyMMdd-HHmmss-fff&gt;-&lt;session&gt;-realtime</c>: the Matroska file it records into and the .mp4 it is remuxed
/// to, the deadline file the helper reads beside them, the helper's and ffmpeg's logs (<c>-capture.log</c>,
/// <c>-ffmpeg.log</c>), and this start's encoder probe log (<c>-probe-&lt;guid&gt;.log</c>).
/// </summary>
internal sealed record RealtimePaths(string Mkv, string Mp4, string Deadline, string CaptureLog, string FfmpegLog, string ProbeLog)
{
    public string Folder => System.IO.Path.GetDirectoryName(Mkv)!;

    /// <summary>The deadline file's temporary, which a rewrite of it moves over it.</summary>
    public string DeadlineTemporary => Deadline + ".tmp";

    /// <summary>The files a start that does not go ahead deletes: the deadline file, its temporary and the .mkv; the logs stay.</summary>
    public IEnumerable<string> StartFiles => [Deadline, DeadlineTemporary, Mkv];

    public static RealtimePaths For(string projectDir, string session, DateTimeOffset utcNow)
    {
        string folder = System.IO.Path.Combine(projectDir, ".godot", "godot-mcp", "recordings");
        string stem = System.IO.Path.Combine(
            folder,
            $"{utcNow.UtcDateTime.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)}-{session}-realtime"
        );
        return new RealtimePaths(
            stem + ".mkv",
            stem + ".mp4",
            stem + ".deadline",
            stem + "-capture.log",
            stem + "-ffmpeg.log",
            $"{stem}-probe-{Guid.NewGuid():N}.log"
        );
    }
}

/// <summary>
/// A real-time recording of a game's window: the capture helper's stream copied into ffmpeg, which encodes it into a Matroska
/// file, each frame at the time the helper captured it, until the deadline file the helper reads passes, the window closes or resizes, or
/// the game quits. One task owns the end however it comes: ffmpeg finalises the file, it is remuxed to an .mp4 and the
/// outcome kept, so a stop only moves the deadline to now and waits for it, and no process outlives the recording.
/// </summary>
internal sealed partial class RealtimeRecording
{
    public const string Mode = "realtime";

    /// <summary>
    /// How long a start waits for the first frame, in load-adjusted time, which a busy machine stretches up to
    /// <see cref="LoadClock.BackstopFactor"/> times as long in wall time; the helper's first deadline is a wall-clock instant set
    /// past that backstop, plus the cap, so a starved helper never ends on its own deadline while the start still waits.
    /// </summary>
    public static readonly TimeSpan FirstFrameAllowance = TimeSpan.FromSeconds(10);

    /// <summary>The helper's exit status when the window changed size: the clip ends there and is kept.</summary>
    private const int ResizeExit = 3;

    /// <summary>The helper's exit status when process-loopback audio could not start, which its probe with audio reports.</summary>
    private const int AudioActivationExit = 4;

    /// <summary>
    /// The helper's exit status when the game's audio did not reach ffmpeg in full: nothing opened the audio pipe, or the audio
    /// capture failed during the recording.
    /// </summary>
    private const int AudioUnreadExit = 5;

    /// <summary>The share of the asked rate below which the clip is warned to repeat frames.</summary>
    private const double LowRateShare = 0.9;

    /// <summary>
    /// The log lines a failure quotes: what went wrong and the lines the helper ends every run with after it, which are its
    /// audio's count or its clip's length, its frame count and that its reader fell behind.
    /// </summary>
    private const int LastLineCount = 4;

    /// <summary>The Win32 error a file operation fails with when another handle's sharing mode refuses it.</summary>
    private const int SharingViolation = 32;

    /// <summary>How long a deadline move refused because the file is held is tried again before it fails.</summary>
    private static readonly TimeSpan DeadlineMoveRetryWindow = TimeSpan.FromSeconds(2);

    /// <summary>The pause before a held deadline move is tried again.</summary>
    private static readonly TimeSpan DeadlineMoveRetryPause = TimeSpan.FromMilliseconds(50);

    /// <summary>How long a session's end waits for the helper to exit once the capture is ended, in load-adjusted time, before it kills it.</summary>
    private static readonly TimeSpan HelperExitCeiling = TimeSpan.FromSeconds(10);

    /// <summary>How long past their deadline the helper and ffmpeg may run before their ceiling kills them.</summary>
    private static readonly TimeSpan FinishMargin = TimeSpan.FromSeconds(60);

    /// <summary>How long the helper's probe of the window, which gives the frame size, may take.</summary>
    private static readonly TimeSpan HelperProbeCeiling = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan MinimumRemuxCeiling = TimeSpan.FromSeconds(60);

    private readonly RealtimeEnvironment _environment;
    private readonly RealtimeStart _start;
    private readonly RealtimePipeline _pipeline;

    // Why the clip has no audio track though one was asked for, which leads its warnings; null otherwise.
    private readonly string? _audioNote;
    private readonly Lock _lock = new();
    private bool _helperGone;

    // Whether the server killed the helper itself, when the deadline could not be moved, so its exit is no failure; under _lock.
    private bool _helperKilled;
    private string? _endNote;

    // Whether a caller has taken the logging of the finish's fault; under _lock.
    private bool _faultLogTaken;

    // Whether the server's exit ended the recording, so its delivery moves the clip by rename only; under _lock.
    private bool _markedForExit;

    private RealtimeRecording(StartContext context, RealtimePipeline pipeline, RealtimeStarted started)
    {
        _environment = context.Environment;
        _start = context.Start;
        _audioNote = context.AudioNote;
        _pipeline = pipeline;
        Paths = context.Paths;
        Started = started;
        Finished = FinishAsync();
    }

    public RealtimePaths Paths { get; }

    /// <summary>What the start returned.</summary>
    public RealtimeStarted Started { get; }

    /// <summary>When the start was asked for.</summary>
    public DateTimeOffset StartedAt => _start.RequestedAt;

    /// <summary>The whole seconds from the session's game's launch or attach to the start, fixed when it started.</summary>
    public int StartedSeconds => _start.StartedSeconds;

    /// <summary>Whether the capture, the encode or the remux is still going on.</summary>
    public bool IsRunning => !Finished.IsCompleted;

    /// <summary>
    /// The recording's end, however it came. A failure the recording does not expect faults it, and the session's end reports
    /// that as the outcome's error.
    /// </summary>
    public Task<RealtimeOutcome> Finished { get; }

    /// <summary>
    /// The capture's target for the game window <paramref name="hwnd"/>: ffmpeg and the helper found, the window read (so a
    /// window that has closed is refused as gone), top-level and not minimized, its client area's crop, and a warning when the
    /// client area lies partly off the desktop.
    /// </summary>
    /// <exception cref="SessionException">ffmpeg or the helper is missing, or the window is gone, unreadable, embedded or minimized.</exception>
    public static RealtimeTarget Locate(RealtimeEnvironment environment, string session, long hwnd)
    {
        string ffmpeg = FindFfmpeg(environment.FindFfmpeg());
        string helper =
            environment.FindCaptureHelper()
            ?? throw new SessionException(
                "A real-time recording needs Windows 10 2004 (build 19041) or later and capture/godot-mcp-capture.exe beside the server "
                    + $"({environment.ExpectedCaptureHelper}); reinstall godot-mcp."
            );
        WindowReading reading = environment.ReadWindow(hwnd);
        if (!environment.IsTopLevel(hwnd))
        {
            throw new SessionException(
                $"The game's window in session '{session}' is embedded in another window, so a real-time recording cannot capture it "
                    + "alone; run the game in its own window."
            );
        }

        PixelRect crop = WindowRect.Crop(reading);
        PixelRect client = new(reading.ClientOrigin.X, reading.ClientOrigin.Y, reading.ClientSize.Width, reading.ClientSize.Height);
        return new RealtimeTarget(ffmpeg, helper, hwnd, crop, WindowRect.DescribeOffDesktop(client, reading.Desktop));
    }

    /// <summary>
    /// Starts the recording and returns once ffmpeg has opened its encoder on the first frame: the helper's probe gives the
    /// frame size and, for a start with audio, activates process-loopback audio, whose failure leaves the clip with video
    /// only and a warning; the encoder is chosen, then the deadline file is written, ffmpeg and the helper started and the encoder's
    /// opening waited for. An encoder that fails at its start is marked unusable and followed by the next usable one in
    /// <see cref="RealtimeEncode.Preference"/> order. A start that does not go ahead, refused, failed or cancelled, deletes the
    /// deadline file and the .mkv and keeps its logs.
    /// </summary>
    /// <exception cref="SessionException">
    /// The recordings folder cannot be made, the probe refused the window, ffmpeg cannot be run or no encoder works, or the
    /// encoder did not open.
    /// </exception>
    /// <exception cref="OperationCanceledException">The start was cancelled; nothing is left running.</exception>
    public static async Task<RealtimeRecording> StartAsync(RealtimeEnvironment environment, RealtimeStart start, CancellationToken cancellationToken)
    {
        var paths = RealtimePaths.For(start.ProjectDir, start.Session, environment.Time.GetUtcNow());
        CreateFolder(paths.Folder);
        try
        {
            return await StartInFolderAsync(environment, start, paths, cancellationToken);
        }
        catch (SessionException e)
        {
            string? left = DeleteFiles(paths.StartFiles);
            throw left is null ? e : new SessionException($"{e.Message} {left}", e);
        }
        catch
        {
            // A cancelled start answers no one, so a file it cannot delete goes unreported, as the cancel's own exception goes on.
            DeleteFiles(paths.StartFiles);
            throw;
        }
    }

    /// <summary>
    /// Marks the recording as ended by the server's exit: a delivery that has not begun moves the clip by rename only, and a
    /// destination on another volume keeps the clip in recordings/ with a warning, since the exit leaves no time to copy it.
    /// </summary>
    public void MarkExit()
    {
        lock (_lock)
        {
            _markedForExit = true;
        }
    }

    /// <summary>Ends the capture now, if it still runs, and waits for the clip.</summary>
    /// <exception cref="SessionException">The capture, the encode or the remux failed; the message names the files kept.</exception>
    /// <exception cref="OperationCanceledException">The wait was cancelled; the recording still finishes on its own.</exception>
    public async Task<RealtimeStopped> StopAsync(CancellationToken cancellationToken)
    {
        await EndCaptureAsync();
        RealtimeOutcome outcome = await Finished.WaitAsync(cancellationToken);
        return outcome.Stopped ?? throw new SessionException(outcome.Error ?? "The real-time recording ended without a clip.");
    }

    /// <summary>
    /// Moves the deadline to now, so the helper ends within its next read of it, unless it has already ended. A deadline that
    /// cannot be written kills the helper instead, which the clip's warning says; the clip is still finished and remuxed.
    /// </summary>
    public async Task EndCaptureAsync()
    {
        lock (_lock)
        {
            if (_helperGone || _helperKilled)
            {
                return;
            }

            try
            {
                WriteDeadline(_environment.Logger, Paths.Deadline, _environment.Time.GetUtcNow());
                return;
            }
            catch (SessionException e)
            {
                _helperKilled = true;
                _endNote = $"{e.Message} The capture helper was killed instead, so the clip ends there.";
            }
        }

        await _pipeline.KillHelperAsync();
    }

    /// <summary>
    /// Ends the capture, as <see cref="EndCaptureAsync"/> does, and gives the helper 10 s of load-adjusted time to exit. One that
    /// has not exited by then is killed, which the clip's warning says, and the clip is finished from what was written.
    /// </summary>
    public async Task EndCaptureWithinCeilingAsync()
    {
        await EndCaptureAsync();
        using (LoadDeadline ceiling = _environment.Clock.Start(HelperExitCeiling))
        {
            var expired = Task.Delay(Timeout.InfiniteTimeSpan, ceiling.Token);
            await Task.WhenAny(_pipeline.HelperExit, expired);
        }

        lock (_lock)
        {
            if (_helperGone || _helperKilled || _pipeline.HelperExit.IsCompleted)
            {
                return;
            }

            _helperKilled = true;
            _endNote =
                FormattableString.Invariant(
                    $"the capture helper did not exit within {HelperExitCeiling.TotalSeconds:0} s of the recording's end and was killed; "
                ) + "the clip may end earlier or later than the recording did";
        }

        await _pipeline.KillHelperAsync();
    }

    /// <summary>Takes the logging of the finish's fault, so it is logged once however many callers see it.</summary>
    /// <returns>Whether this call took it: true for the first call only.</returns>
    public bool TakeFaultLog()
    {
        lock (_lock)
        {
            bool first = !_faultLogTaken;
            _faultLogTaken = true;
            return first;
        }
    }

    /// <summary>The last lines of a log, joined by " | ", for a message; what went wrong when it cannot be read.</summary>
    internal static string LastLines(string logPath)
    {
        try
        {
            string[] lines = ReadLog(logPath).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return lines.Length == 0 ? "(it wrote nothing)" : string.Join(" | ", lines[^Math.Min(LastLineCount, lines.Length)..]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"(its log could not be read: {e.Message})";
        }
    }

    /// <summary>A log's whole text, read while its writer may still hold it open.</summary>
    /// <exception cref="IOException">The log is missing or cannot be read.</exception>
    private static string ReadLog(string logPath)
    {
        using FileStream stream = new(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// Writes the deadline beside its file and moves it over, so the helper never reads half a line; a temporary that cannot
    /// be moved is deleted.
    /// </summary>
    /// <exception cref="SessionException">The file could not be written.</exception>
    private static void WriteDeadline(ILogger logger, string path, DateTimeOffset end)
    {
        string temporary = path + ".tmp";
        try
        {
            File.WriteAllText(temporary, end.UtcDateTime.ToString("o", CultureInfo.InvariantCulture) + "\n");
            MoveDeadline(logger, temporary, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            string written = $"The real-time recording's deadline file {path} could not be written: {e.Message}";
            throw new SessionException(Join(" ", [written, DeleteFiles([temporary])])!, e);
        }
    }

    /// <summary>
    /// Moves the deadline's temporary over its file. The helper opens the file to read it many times a second, and Windows
    /// refuses to replace a file while any handle holds it, even one shared for delete, so a move that meets a read is refused.
    /// That refusal, or a scanner holding either file, is tried again, logged each time, every
    /// <see cref="DeadlineMoveRetryPause"/> for up to <see cref="DeadlineMoveRetryWindow"/>; any other error, or a hold that
    /// outlasts the window, is thrown.
    /// </summary>
    private static void MoveDeadline(ILogger logger, string temporary, string path)
    {
        int retries = (int)(DeadlineMoveRetryWindow / DeadlineMoveRetryPause);
        for (int retry = 1; ; retry++)
        {
            try
            {
                File.Move(temporary, path, overwrite: true);
                return;
            }
            // The one known transient: a reader holding the file at the move. Nothing else is tried again.
            catch (Exception e) when (retry <= retries && IsHeldFile(e))
            {
                DeadlineMoveRetried(logger, e, path, retry, retries);
                Thread.Sleep(DeadlineMoveRetryPause);
            }
        }
    }

    /// <summary>Whether a file operation failed because another handle held the file: access denied, or a sharing violation.</summary>
    private static bool IsHeldFile(Exception e) => e is UnauthorizedAccessException || (e is IOException && (e.HResult & 0xFFFF) == SharingViolation);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "The deadline file {Path} was held at its move, as by the capture helper reading it; trying again ({Retry} of {Retries})."
    )]
    private static partial void DeadlineMoveRetried(ILogger logger, Exception exception, string path, int retry, int retries);

    /// <summary>Creates the recordings folder.</summary>
    /// <exception cref="SessionException">It could not be created.</exception>
    private static void CreateFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new SessionException(
                $"The real-time recordings folder {folder} could not be created: {e.Message} Check that the project folder is writable.",
                e
            );
        }
    }

    /// <summary>
    /// The start in its recordings folder: the helper's probe gives the frame size, which must be the crop's, the encoder is
    /// chosen, then the encode and the capture are started.
    /// </summary>
    private static async Task<RealtimeRecording> StartInFolderAsync(
        RealtimeEnvironment environment,
        RealtimeStart start,
        RealtimePaths paths,
        CancellationToken cancellationToken
    )
    {
        RealtimeTarget target = start.Target;
        (int width, int height, string? audioFailure) = await ProbeSizeAsync(
            environment,
            target,
            paths.CaptureLog,
            start.AudioPid,
            cancellationToken
        );
        (int cropWidth, int cropHeight) = WindowRect.OutputSize(target.Crop);
        if ((width, height) != (cropWidth, cropHeight))
        {
            throw new SessionException(
                FormattableString.Invariant(
                    $"The capture helper measured the game's window at {width}x{height}, but its client area read {cropWidth}x{cropHeight}; "
                ) + "the window may have changed size as the recording started. record_mark start again."
            );
        }

        string chosen = await RunEncoderProbesAsync(
            target.Ffmpeg,
            paths.ProbeLog,
            () => environment.Encoders.ChooseAsync(target.Ffmpeg, paths.ProbeLog, target.Crop, environment.Run, cancellationToken)
        );
        int? audioPid = audioFailure is null ? start.AudioPid : null;
        string? audioNote = audioFailure is null ? start.AudioWarning : RealtimeAudio.ActivationFailed(audioFailure);
        StartContext probed = new(environment, start, paths, audioPid, audioNote);
        (RealtimePipeline pipeline, string encoder, StartContext context) = await StartWithFallbackAsync(probed, chosen, cancellationToken);
        RealtimeStarted started = new(
            paths.Mp4,
            width,
            height,
            start.Fps,
            context.AudioPid is not null,
            encoder,
            Join("; ", [context.AudioNote, target.Warning])
        )
        {
            Destination = start.Destination?.FullPath,
        };
        return new RealtimeRecording(context, pipeline, started);
    }

    /// <summary>Runs encoder probes, an ffmpeg that cannot be run or a probe log that cannot be opened named as the start's refusal.</summary>
    /// <exception cref="SessionException">ffmpeg could not be run, or no encoder works.</exception>
    private static async Task<T> RunEncoderProbesAsync<T>(string ffmpeg, string logPath, Func<Task<T>> probes)
    {
        try
        {
            return await probes();
        }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException)
        {
            throw new SessionException(
                $"ffmpeg at {ffmpeg} could not be run to test its encoders (log {logPath}): {e.Message} Point FFMPEG_PATH at a working "
                    + "ffmpeg.exe, or install it with winget install Gyan.FFmpeg.",
                e
            );
        }
    }

    private static string FindFfmpeg(FfmpegLookup lookup)
    {
        if (lookup.Path is { } path)
        {
            return path;
        }

        throw new SessionException(
            lookup.ConfiguredButMissing is { } missing
                ? $"A real-time recording needs ffmpeg, and {Installation.FfmpegPathVariable} is '{missing}', which does not exist: point it at "
                    + "ffmpeg.exe, or install ffmpeg with winget install Gyan.FFmpeg."
                : "A real-time recording needs ffmpeg: set FFMPEG_PATH to ffmpeg.exe, or install it with winget install Gyan.FFmpeg."
        );
    }

    /// <summary>
    /// The frame size the helper writes for the target's crop, from its probe, which refuses a window it cannot capture. With
    /// <paramref name="audioPid"/> the probe activates process-loopback audio too; when that cannot start, the window is probed
    /// again without it, appending to the same log, and the helper's line about the audio is returned.
    /// </summary>
    /// <returns>The frame size, and the helper's last line when audio was asked for and could not start; null otherwise.</returns>
    /// <exception cref="SessionException">The probe refused the window or said no size; the message ends with its last line.</exception>
    private static async Task<(int Width, int Height, string? AudioFailure)> ProbeSizeAsync(
        RealtimeEnvironment environment,
        RealtimeTarget target,
        string logPath,
        int? audioPid,
        CancellationToken cancellationToken
    )
    {
        (ToolProcessResult result, string output) = await RunProbeAsync(environment, target, logPath, audioPid, append: false, cancellationToken);
        string? audioFailure = null;
        if (audioPid is not null && result is { WasKilled: false, ExitCode: AudioActivationExit })
        {
            audioFailure = LastLine(logPath);
            (result, output) = await RunProbeAsync(environment, target, logPath, audioPid: null, append: true, cancellationToken);
        }

        if (result is { WasKilled: false, ExitCode: 0 } && TryParseSize(output, out (int Width, int Height) size))
        {
            return (size.Width, size.Height, audioFailure);
        }

        string said = result.WasKilled ? $"its probe did not finish {result.KillPhrase}" : LastLine(logPath);
        throw new SessionException($"The capture helper cannot record the game's window: {said} (see {logPath}).");
    }

    /// <summary>
    /// One run of the helper's probe, with process-loopback audio when <paramref name="audioPid"/> is given.
    /// </summary>
    /// <param name="append">Whether to append to the start's capture log, as the probe again after an audio failure does.</param>
    private static async Task<(ToolProcessResult Result, string Output)> RunProbeAsync(
        RealtimeEnvironment environment,
        RealtimeTarget target,
        string logPath,
        int? audioPid,
        bool append,
        CancellationToken cancellationToken
    )
    {
        string[] audio = audioPid is int pid ? ["--audio-pid", pid.ToString(CultureInfo.InvariantCulture)] : [];
        ToolProcessRequest request = new(
            target.Helper,
            [.. WindowArguments(target), .. audio, "--probe"],
            Path.GetDirectoryName(logPath)!,
            logPath,
            HelperProbeCeiling
        )
        {
            PipeStandardOutput = true,
            FlushEachLine = true,
            AppendToLog = append,
            Clock = environment.Clock,
        };
        using IRealtimeProcess probe = RealtimePipeline.StartProcess(environment, request, "The capture helper");
        Task<ToolProcessResult> exited = probe.WaitAsync(cancellationToken);
        string output;
        using (StreamReader reader = new(probe.StandardOutput, Encoding.UTF8))
        {
            // Read to the end whatever happens: a cancel kills the probe, which ends its output, and the wait then throws.
            output = await reader.ReadToEndAsync(CancellationToken.None);
        }

        return (await exited, output);
    }

    /// <summary>The last line of a log, for a message; what went wrong when it cannot be read.</summary>
    private static string LastLine(string logPath) => LastLines(logPath).Split(" | ")[^1];

    private static bool TryParseSize(string output, out (int Width, int Height) size)
    {
        string[] sides = output.Trim().Split('x');
        size = default;
        if (
            sides.Length != 2
            || !int.TryParse(sides[0], NumberStyles.None, CultureInfo.InvariantCulture, out int width)
            || !int.TryParse(sides[1], NumberStyles.None, CultureInfo.InvariantCulture, out int height)
        )
        {
            return false;
        }

        size = (width, height);
        return width > 0 && height > 0;
    }

    /// <summary>
    /// Tries the chosen encoder, then each later one in preference order that probes usable, until one gets past its start;
    /// each that fails at its start is marked unusable in the server's probe cache, so later starts skip it for
    /// <see cref="EncoderProbeCache.StartFailureCooldown"/> and then probe it again.
    /// </summary>
    /// <returns>The running pipeline, its encoder, and the context it started in, which has no audio once the audio failed.</returns>
    /// <exception cref="SessionException">
    /// The helper failed, no frame came, ffmpeg could not be run, or every encoder failed at its start.
    /// </exception>
    private static async Task<(RealtimePipeline Pipeline, string Encoder, StartContext Context)> StartWithFallbackAsync(
        StartContext probed,
        string chosen,
        CancellationToken cancellationToken
    )
    {
        StartContext context = probed;
        RealtimeTarget target = context.Start.Target;
        EncoderProbeCache encoders = context.Environment.Encoders;
        string probeLog = context.Paths.ProbeLog;
        List<string> failed = [];
        foreach (string encoder in RealtimeEncode.Preference(target.Crop).SkipWhile(candidate => candidate != chosen))
        {
            bool usable =
                failed.Count == 0
                || await RunEncoderProbesAsync(
                    target.Ffmpeg,
                    probeLog,
                    () => encoders.IsUsableAsync(target.Ffmpeg, probeLog, encoder, context.Environment.Run, cancellationToken)
                );
            if (!usable)
            {
                continue;
            }

            (RealtimePipeline? pipeline, context) = await TryStartAsync(context, encoder, append: failed.Count > 0, cancellationToken);
            if (pipeline is not null)
            {
                return (pipeline, encoder, context);
            }

            encoders.MarkUnusable(target.Ffmpeg, encoder, context.Paths.FfmpegLog);
            failed.Add(encoder);
        }

        throw new SessionException(
            $"ffmpeg ended before the first frame with every encoder it could run ({string.Join(", ", failed)}), so the recording did "
                + $"not start: {LastLines(context.Paths.FfmpegLog)}. See {context.Paths.FfmpegLog}."
        );
    }

    /// <summary>
    /// One start with <paramref name="encoder"/>, made once more without audio when the helper's process-loopback audio could
    /// not start though its probe's did: the recording then goes on with video only, the helper's line in its warning.
    /// </summary>
    /// <returns>
    /// The running pipeline, null when the encoder failed at its start, both processes gone; and the context it ran in, which
    /// has no audio after the second try.
    /// </returns>
    /// <exception cref="SessionException">The helper ended or no frame came; both processes are gone.</exception>
    private static async Task<(RealtimePipeline? Pipeline, StartContext Context)> TryStartAsync(
        StartContext context,
        string encoder,
        bool append,
        CancellationToken cancellationToken
    )
    {
        (RealtimePipeline? pipeline, string? audioFailure) = await TryStartOnceAsync(context, encoder, append, cancellationToken);
        if (audioFailure is null)
        {
            return (pipeline, context);
        }

        StartContext withoutAudio = context with { AudioPid = null, AudioNote = RealtimeAudio.ActivationFailed(audioFailure) };
        return ((await TryStartOnceAsync(withoutAudio, encoder, append: true, cancellationToken)).Pipeline, withoutAudio);
    }

    /// <summary>
    /// One try of a start: the deadline at now plus the first-frame allowance's wall backstop plus the cap, ffmpeg, then the
    /// helper; once ffmpeg has opened its encoder on the first frame, the deadline moves to the first bytes' time plus the cap.
    /// ffmpeg ending, or refusing frames, before that is the encoder failing at its start.
    /// </summary>
    /// <returns>
    /// The running pipeline, null when the encoder failed at its start or the audio could not start, both processes gone; and,
    /// when the helper's process-loopback audio could not start, its last line.
    /// </returns>
    /// <exception cref="SessionException">The helper ended or no frame came; both processes are gone.</exception>
    private static async Task<(RealtimePipeline? Pipeline, string? AudioFailure)> TryStartOnceAsync(
        StartContext context,
        string encoder,
        bool append,
        CancellationToken cancellationToken
    )
    {
        var cap = TimeSpan.FromSeconds(context.Start.MaxSeconds);
        WriteDeadline(
            context.Environment.Logger,
            context.Paths.Deadline,
            context.Environment.Time.GetUtcNow() + FirstFrameAllowance * LoadClock.BackstopFactor + cap
        );
        string? audioPipe = context.AudioPid is null ? null : RealtimeAudio.NewPipeName();
        RealtimePipeline pipeline = await RealtimePipeline.StartAsync(
            context.Environment,
            EncodeRequest(context, encoder, append, audioPipe),
            CaptureRequest(context, audioPipe)
        );
        try
        {
            FirstFrameEnd end = await WaitForEncoderAsync(context.Environment.Clock, pipeline, cancellationToken);
            if (end == FirstFrameEnd.Opened)
            {
                WriteDeadline(context.Environment.Logger, context.Paths.Deadline, pipeline.Pump.FirstBytesUtc + cap);
                return (pipeline, null);
            }

            (ToolProcessResult helper, _) = await pipeline.AbandonAsync();
            if (end == FirstFrameEnd.EncoderFailed)
            {
                return (null, null);
            }

            return AudioActivationFailure(context, end, helper) is { } audioFailure
                ? (null, audioFailure)
                : throw new SessionException(DescribeNoStart(end, helper, context.Paths, framesCame: pipeline.Pump.Bytes > 0));
        }
        catch (Exception e) when (e is OperationCanceledException or SessionException)
        {
            await pipeline.AbandonAsync();
            throw;
        }
    }

    /// <summary>
    /// The helper's last line when it ended before its first frame because its process-loopback audio could not start, as when
    /// the game exited after the probe; null when the start had no audio or ended otherwise.
    /// </summary>
    private static string? AudioActivationFailure(StartContext context, FirstFrameEnd end, ToolProcessResult helper) =>
        end == FirstFrameEnd.HelperEnded && context.AudioPid is not null && helper is { WasKilled: false, ExitCode: AudioActivationExit }
            ? LastLine(context.Paths.CaptureLog)
            : null;

    /// <summary>Waits for ffmpeg to open its encoder, the end of either process, or the allowance, whichever comes first.</summary>
    /// <exception cref="OperationCanceledException">The start was cancelled.</exception>
    private static async Task<FirstFrameEnd> WaitForEncoderAsync(LoadClock clock, RealtimePipeline pipeline, CancellationToken cancellationToken)
    {
        using LoadDeadline allowance = clock.Start(FirstFrameAllowance, cancellationToken);
        var expired = Task.Delay(Timeout.InfiniteTimeSpan, allowance.Token);
        await Task.WhenAny(pipeline.EncoderOpened, pipeline.FfmpegExit, pipeline.HelperExit, pipeline.Copy, expired);
        cancellationToken.ThrowIfCancellationRequested();
        return pipeline.Classify();
    }

    /// <summary>Why a start did not go ahead: the helper ended first, or nothing opened the encoder within the allowance.</summary>
    /// <param name="framesCame">Whether frames went into ffmpeg, so its encoder, not the helper, kept the start waiting.</param>
    private static string DescribeNoStart(FirstFrameEnd end, ToolProcessResult helper, RealtimePaths paths, bool framesCame)
    {
        if (end == FirstFrameEnd.HelperEnded)
        {
            string ended = framesCame ? "after its first frame, before ffmpeg opened its encoder" : "before its first frame";
            return $"The capture helper {Describe(helper)} {ended}, so the recording did not start: "
                + $"{LastLines(paths.CaptureLog)}. See {paths.CaptureLog}.";
        }

        string waited =
            $"within {FirstFrameAllowance.TotalSeconds:0} s of load-adjusted time, so the recording did not start; the helper and "
            + "ffmpeg were stopped.";
        string said =
            $"The helper said: {LastLines(paths.CaptureLog)}; ffmpeg said: {LastLines(paths.FfmpegLog)}. See {paths.CaptureLog} and "
            + $"{paths.FfmpegLog}.";
        return framesCame ? $"ffmpeg did not open its encoder {waited} {said}" : $"The capture helper sent no frame {waited} {said}";
    }

    private static string Describe(ToolProcessResult result) =>
        result.WasKilled ? $"did not finish {result.KillPhrase}" : FormattableString.Invariant($"exited with code {result.ExitCode}");

    /// <summary>
    /// ffmpeg's encode, its progress reports on stdout for the start to see the encoder open, its errors to its log; with
    /// <paramref name="audioPipe"/>, the audio read from that pipe too.
    /// </summary>
    private static ToolProcessRequest EncodeRequest(StartContext context, string encoder, bool append, string? audioPipe) =>
        new(
            context.Start.Target.Ffmpeg,
            [
                .. RealtimePipeline.ProgressArguments,
                .. RealtimeEncode.EncodeArguments(encoder, context.Paths.Mkv, audioPipe is null ? null : RealtimeAudio.PipePath(audioPipe)),
            ],
            context.Paths.Folder,
            context.Paths.FfmpegLog,
            RunCeiling(context.Start)
        )
        {
            KeepStandardInput = true,
            PipeStandardOutput = true,
            AppendToLog = append,
            FlushEachLine = true,
            Clock = context.Environment.Clock,
        };

    /// <summary>
    /// The helper's capture until the deadline file says stop; with <paramref name="audioPipe"/>, the game's audio onto that
    /// pipe too.
    /// </summary>
    private static ToolProcessRequest CaptureRequest(StartContext context, string? audioPipe) =>
        new(
            context.Start.Target.Helper,
            [
                .. WindowArguments(context.Start.Target),
                "--fps",
                context.Start.Fps.ToString(CultureInfo.InvariantCulture),
                "--until-file",
                context.Paths.Deadline,
                .. AudioArguments(context.AudioPid, audioPipe),
            ],
            context.Paths.Folder,
            context.Paths.CaptureLog,
            RunCeiling(context.Start)
        )
        {
            PipeStandardOutput = true,
            AppendToLog = true,
            FlushEachLine = true,
            Clock = context.Environment.Clock,
        };

    private static string[] WindowArguments(RealtimeTarget target) =>
        [
            "--hwnd",
            target.Hwnd.ToString(CultureInfo.InvariantCulture),
            "--crop",
            FormattableString.Invariant($"{target.Crop.X},{target.Crop.Y},{target.Crop.Width},{target.Crop.Height}"),
        ];

    private static string[] AudioArguments(int? audioPid, string? audioPipe) =>
        audioPid is int pid && audioPipe is not null ? ["--audio-pid", pid.ToString(CultureInfo.InvariantCulture), "--audio-pipe", audioPipe] : [];

    /// <summary>How long the helper and ffmpeg may run: the first-frame allowance, the cap and a margin to finish in.</summary>
    private static TimeSpan RunCeiling(RealtimeStart start) => FirstFrameAllowance + TimeSpan.FromSeconds(start.MaxSeconds) + FinishMargin;

    /// <summary>How long the remux may take: 60 s, or 1 s per 10 s of clip when longer.</summary>
    private static TimeSpan RemuxCeiling(TimeSpan clip) => clip / 10 > MinimumRemuxCeiling ? clip / 10 : MinimumRemuxCeiling;

    /// <summary>Deletes each file that exists; null when all are gone, else what could not be deleted.</summary>
    private static string? DeleteFiles(IEnumerable<string> files)
    {
        List<string> left = [];
        foreach (string file in files)
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                left.Add($"{file} could not be deleted: {e.Message}");
            }
        }

        return left.Count == 0 ? null : string.Join(" ", left);
    }

    /// <summary>The end, however it came: both processes waited for and let go of, then the clip judged and remuxed.</summary>
    private async Task<RealtimeOutcome> FinishAsync()
    {
        (ToolProcessResult helper, ToolProcessResult ffmpeg) = await _pipeline.FinishAsync();
        TimeSpan length = HelperLength(helper) ?? _environment.Time.GetElapsedTime(_pipeline.Pump.FirstBytesTimestamp, await _pipeline.HelperEndedAt);
        string? deadlineLeft;
        lock (_lock)
        {
            _helperGone = true;
            deadlineLeft = DeleteFiles([Paths.Deadline]);
        }

        if (Failure(helper, ffmpeg) is { } failure)
        {
            return new RealtimeOutcome(null, Join(" ", [failure, _endNote, deadlineLeft]));
        }

        return await RemuxAsync(helper, length, deadlineLeft);
    }

    /// <summary>
    /// The clip's length by the helper's clock, which stamped its frames; null for the server to measure it when the helper was
    /// killed, since an earlier try of this start may have left its own line in the log, or when the log has none to read.
    /// </summary>
    private TimeSpan? HelperLength(ToolProcessResult helper)
    {
        if (helper is not { WasKilled: false, ExitCode: 0 or ResizeExit })
        {
            return null;
        }

        try
        {
            return CaptureLength(ReadLog(Paths.CaptureLog));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The clip's warning says that the log could not be read.
            return null;
        }
    }

    /// <summary>
    /// Why the capture or the encode failed, ffmpeg first since a helper whose reader died follows it; null when neither did.
    /// A helper the server killed itself, since its deadline could not be moved, ended as asked.
    /// </summary>
    private string? Failure(ToolProcessResult helper, ToolProcessResult ffmpeg)
    {
        if (ffmpeg.WasKilled || ffmpeg.ExitCode != 0)
        {
            return $"ffmpeg {Describe(ffmpeg)} while it encoded the recording: {LastLines(Paths.FfmpegLog)}. The file is kept as ffmpeg left "
                + $"it at {Paths.Mkv}; see {Paths.FfmpegLog}.";
        }

        bool killedOnPurpose;
        lock (_lock)
        {
            killedOnPurpose = _helperKilled;
        }

        if (!killedOnPurpose && helper is { WasKilled: false, ExitCode: AudioUnreadExit })
        {
            return $"The capture helper {Describe(helper)} during the recording: the game's audio did not reach ffmpeg in full: "
                + $"{LastLines(Paths.CaptureLog)}. The frames recorded are kept in {Paths.Mkv}; see {Paths.CaptureLog} and {Paths.FfmpegLog}.";
        }

        if (!killedOnPurpose && (helper.WasKilled || helper.ExitCode is not (0 or ResizeExit)))
        {
            return $"The capture helper {Describe(helper)} during the recording: {LastLines(Paths.CaptureLog)}. The frames recorded before it "
                + $"are kept in {Paths.Mkv}; see {Paths.CaptureLog}.";
        }

        return null;
    }

    /// <summary>
    /// Remuxes the finished .mkv to the .mp4 and deletes the .mkv, then moves the .mp4 to the start's destination, if any; a
    /// failed remux keeps the .mkv, and a failed move keeps the .mp4 with a warning.
    /// </summary>
    private async Task<RealtimeOutcome> RemuxAsync(ToolProcessResult helper, TimeSpan length, string? deadlineLeft)
    {
        ToolProcessRequest request = new(
            _start.Target.Ffmpeg,
            RealtimeEncode.RemuxArguments(Paths.Mkv, Paths.Mp4, Started.Encoder == RealtimeEncode.HevcNvenc),
            Paths.Folder,
            Paths.FfmpegLog,
            RemuxCeiling(length)
        )
        {
            AppendToLog = true,
            Clock = _environment.Clock,
        };
        string? failed = await RunRemuxAsync(request);
        if (failed is not null)
        {
            return new RealtimeOutcome(null, Join(" ", [failed, DeleteFiles([Paths.Mp4]), _endNote, deadlineLeft]));
        }

        string? mkvLeft = DeleteFiles([Paths.Mkv]);
        (string clipPath, _, string? undelivered) = _start.Destination is { } destination ? Deliver(destination) : (Paths.Mp4, null, null);
        RealtimeClip clip = Clip(length, clipPath);
        return new RealtimeOutcome(new RealtimeStopped(clip, Warnings(helper, clip, [_endNote, deadlineLeft, mkvLeft, undelivered])), null);
    }

    /// <summary>
    /// Moves the .mp4 to <paramref name="destination"/> through the environment's rename; once the server's exit has marked the
    /// recording, by rename only, so a destination on another volume keeps the clip with a warning.
    /// </summary>
    private (string Path, string? FinalPath, string? Warning) Deliver(OutputTarget destination)
    {
        bool allowCopy;
        lock (_lock)
        {
            allowCopy = !_markedForExit;
        }

        return ClipDelivery.Deliver(
            Paths.Mp4,
            destination,
            _start.Overwrite,
            ReadOnlyDictionary<string, int>.Empty,
            (source, to, overwrite) => OutputDestination.MoveReplacing(source, to, overwrite, allowCopy, _environment.Rename)
        );
    }

    /// <returns>Why the remux did not make the .mp4; null when it did.</returns>
    private async Task<string?> RunRemuxAsync(ToolProcessRequest request)
    {
        try
        {
            ToolProcessResult result = await _environment.Run(request, CancellationToken.None);
            return result is { WasKilled: false, ExitCode: 0 }
                ? null
                : $"The remux of {Paths.Mkv} to {Paths.Mp4} {Describe(result)}; the .mkv is kept. See {Paths.FfmpegLog}.";
        }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException)
        {
            return $"ffmpeg could not be run from {request.FileName} for the remux of {Paths.Mkv}: {e.Message}; the .mkv is kept.";
        }
    }

    private RealtimeClip Clip(TimeSpan length, string path)
    {
        long frames = FrameStream.FramesIn(_pipeline.Pump.Bytes, Started.Width, Started.Height);
        double seconds = length.TotalSeconds;
        double averageFps = seconds > 0 ? frames / seconds : 0;
        return new RealtimeClip(path, Math.Round(seconds, 3), frames, Math.Round(averageFps, 1), Started.Width, Started.Height, Started.Audio);
    }

    private string? Warnings(ToolProcessResult helper, RealtimeClip clip, IEnumerable<string?> notes)
    {
        List<string?> warnings = [_audioNote];
        if (helper.ExitCode == ResizeExit)
        {
            warnings.Add(FormattableString.Invariant($"the window changed size at {clip.Seconds:0.0} s; the clip ends there"));
        }

        warnings.Add(MinimizedNote());

        if (clip.AverageFps < LowRateShare * _start.Fps)
        {
            warnings.Add(
                FormattableString.Invariant(
                    $"the capture got {clip.AverageFps:0.0} fps of {_start.Fps}: the machine was busy, so the clip repeats frames"
                )
            );
        }

        return Join("; ", [.. warnings, .. notes]);
    }

    /// <summary>The minimized warning from the helper's log, which is complete once it has exited; what went wrong when it cannot be read.</summary>
    private string? MinimizedNote()
    {
        try
        {
            return MinimizedWarning(ReadLog(Paths.CaptureLog));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"the capture log {Paths.CaptureLog} could not be read, so a span the game's window spent minimized would not be warned of: "
                + e.Message;
        }
    }

    /// <summary>
    /// The warning for the spans the capture helper says the game's window spent minimized, its numbers copied from the helper's
    /// lines as printed; null when the log holds none.
    /// </summary>
    internal static string? MinimizedWarning(string captureLog)
    {
        string[] spans = [.. MinimizedLine().Matches(captureLog).Select(match => $"from {match.Groups[1].Value} s to {match.Groups[2].Value} s")];
        if (spans.Length == 0)
        {
            return null;
        }

        string over = spans.Length == 1 ? "the minimize over that span" : "each minimize over those spans";
        string from = spans.Length == 1 ? spans[0] : $"{string.Join(", ", spans[..^1])} and {spans[^1]}";
        return $"the game's window was minimized {from} of the clip, so the clip holds the last frame drawn before {over}; keep the window "
            + "restored while it records";
    }

    [GeneratedRegex(@"^godot-mcp-capture: minimized from (\d+\.\d) s to (\d+\.\d) s of the clip\r?$", RegexOptions.Multiline)]
    private static partial Regex MinimizedLine();

    /// <summary>The clip's length as the capture helper's last line about it says; null when the log holds none.</summary>
    internal static TimeSpan? CaptureLength(string captureLog) =>
        LengthLine().Matches(captureLog) is [.., { } last]
            ? TimeSpan.FromSeconds(double.Parse(last.Groups[1].Value, CultureInfo.InvariantCulture))
            : null;

    [GeneratedRegex(@"^godot-mcp-capture: the clip lasts (\d+\.\d{3}) s\r?$", RegexOptions.Multiline)]
    private static partial Regex LengthLine();

    private static string? Join(string separator, IEnumerable<string?> parts)
    {
        string[] present = [.. parts.OfType<string>()];
        return present.Length == 0 ? null : string.Join(separator, present);
    }

    /// <summary>
    /// One start's environment, request and files, the game process whose sound it records (null for no
    /// track, as when its audio could not start) and why a track asked for is not recorded.
    /// </summary>
    private sealed record StartContext(RealtimeEnvironment Environment, RealtimeStart Start, RealtimePaths Paths, int? AudioPid, string? AudioNote);
}
