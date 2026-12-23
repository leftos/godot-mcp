using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using GodotMcp.IntegrationTests.Fixtures;

namespace GodotMcp.IntegrationTests;

public sealed partial class RealtimeRecordingTests
{
    /// <summary>How long ffmpeg is held suspended before the stop: far past the few frames its pipes hold, so the helper's write blocks.</summary>
    private static readonly TimeSpan EncoderStall = TimeSpan.FromSeconds(2.5);

    /// <summary>How long ffmpeg stays suspended after the stop is called, so the stop meets a helper still blocked in its write.</summary>
    private static readonly TimeSpan StallPastTheStop = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// An encoder that stalls over the stop still makes a clip that lasts to the stop. ffmpeg is suspended after start answers
    /// and until after stop is called, so the helper's last frame before the stop is one it wrote as the stall began, and only
    /// the closing frame it writes at the resume carries the clip on to the stop. The first frame was captured before start
    /// answered, so the clip lasts at least from start's answer to stop's call, two moments the test itself observed; and the
    /// length the stop reports is the file's own.
    /// </summary>
    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AnEncoderStalledOverTheStopKeepsTheClipToTheStop()
    {
        await LaunchAsync(quiet: false, TestContext.Current.CancellationToken);
        var wall = Stopwatch.StartNew();
        await MarkAsync("start");
        TimeSpan started = wall.Elapsed;
        using Process encoder = EncodeProcess();
        Task<JsonNode> stop;
        TimeSpan stopping;
        using (EncoderSuspension.Of(encoder))
        {
            await Task.Delay(EncoderStall, Token);
            stopping = wall.Elapsed;
            stop = MarkAsync("stop");
            await Task.Delay(StallPastTheStop, Token);
        }

        JsonNode stopped = await stop;
        string path = ClipPath(stopped);

        double between = (stopping - started).TotalSeconds;
        (double seconds, _, _) = await ProbeClipAsync(path);
        double lastFrameEnd = await LastFrameEndAsync(path);
        Assert.True(
            seconds >= between - LengthTolerance && lastFrameEnd >= between - LengthTolerance,
            FormattableString.Invariant($"the clip lasts {seconds:F3} s and its last frame ends at {lastFrameEnd:F3} s; start answered and ")
                + FormattableString.Invariant($"stop was called {between:F3} s apart, so both must be at least {between - LengthTolerance:F3} s")
        );
        double said = stopped["clip"]!["seconds"]!.GetValue<double>();
        Assert.True(
            Math.Abs(said - lastFrameEnd) <= LengthTolerance,
            FormattableString.Invariant($"stop said the clip lasts {said:F3} s, but its last frame ends at {lastFrameEnd:F3} s")
        );
    }

    /// <summary>The recording's encode: the one ffmpeg this process started that is still running once start has answered.</summary>
    private static Process EncodeProcess()
    {
        int self = Environment.ProcessId;
        CaptureWindows.ProcessRow row = Assert.Single(
            CaptureWindows.Processes(),
            process => process.ParentId == self && string.Equals(process.Image, "ffmpeg.exe", StringComparison.OrdinalIgnoreCase)
        );
        return Process.GetProcessById(row.Id);
    }

    /// <summary>When the clip's last video frame ends, its presentation time plus its duration, as ffprobe reads its packets.</summary>
    private static async Task<double> LastFrameEndAsync(string clip)
    {
        (byte[] output, string errors, int exitCode) = await RunAsync(
            FfprobePath(),
            ["-v", "error", "-select_streams", "v:0", "-show_packets", "-show_entries", "packet=pts_time,duration_time", "-of", "csv=p=0", clip]
        );
        Assert.True(exitCode == 0, $"ffprobe failed on {clip}: {errors}");
        return System
            .Text.Encoding.UTF8.GetString(output)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split(','))
            .Max(fields => double.Parse(fields[0], CultureInfo.InvariantCulture) + double.Parse(fields[1], CultureInfo.InvariantCulture));
    }

    /// <summary>A process held suspended (NtSuspendProcess) until disposed, then resumed once through the same handle.</summary>
    private sealed class EncoderSuspension : IDisposable
    {
        private readonly Process _process;
        private bool _resumed;

        private EncoderSuspension(Process process) => _process = process;

        public static EncoderSuspension Of(Process process)
        {
            int status = NativeMethods.NtSuspendProcess(process.Handle);
            Assert.True(status == 0, FormattableString.Invariant($"NtSuspendProcess of ffmpeg {process.Id} failed: NTSTATUS 0x{status:X8}"));
            return new EncoderSuspension(process);
        }

        public void Dispose()
        {
            if (_resumed)
            {
                return;
            }

            _resumed = true;
            int status = NativeMethods.NtResumeProcess(_process.Handle);
            Assert.True(status == 0, FormattableString.Invariant($"NtResumeProcess of ffmpeg {_process.Id} failed: NTSTATUS 0x{status:X8}"));
        }
    }

    private static partial class NativeMethods
    {
        [LibraryImport("ntdll.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static partial int NtSuspendProcess(nint process);

        [LibraryImport("ntdll.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static partial int NtResumeProcess(nint process);
    }
}
