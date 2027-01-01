using System.Diagnostics;
using GodotMcp.TestSupport;

namespace GodotMcp.Tests.TestSupport;

public sealed class HandStartedProcessTests : IDisposable
{
    // A hang guard a passing run never reaches: every program here exits at once or is killed by its test.
    private const int HangGuardMs = 300_000;
    private readonly List<Process> _started = [];
    private readonly List<string> _log = [];

    public void Dispose()
    {
        foreach (Process process in _started)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            process.Dispose();
        }
    }

    [Fact(Timeout = HangGuardMs)]
    public async Task ABootCrashIsStartedAgainOnce()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "cmd.exe is Windows'.");
        using HandStartedProcess watched = Start("cmd.exe", "/c", "exit", "-1066598273");

        InvalidOperationException gone = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            watched.Gone.WaitAsync(TestContext.Current.CancellationToken)
        );

        Assert.Equal(2, _started.Count);
        Assert.Contains("exited with 0xC06D007F", gone.Message, StringComparison.Ordinal);
        Assert.Contains($"pid {_started[1].Id}", gone.Message, StringComparison.Ordinal);
        Assert.Contains($"pid {_started[0].Id}", Assert.Single(_log), StringComparison.Ordinal);
    }

    [Fact(Timeout = HangGuardMs)]
    public async Task AnyOtherExitIsGoneAtOnce()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "cmd.exe is Windows'.");
        using HandStartedProcess watched = Start("cmd.exe", "/c", "exit", "3");

        InvalidOperationException gone = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            watched.OrGoneAsync(watched.Bannered).WaitAsync(TestContext.Current.CancellationToken)
        );

        Assert.Single(_started);
        Assert.EndsWith("exited with 0x3", gone.Message, StringComparison.Ordinal);
        Assert.Empty(_log);
    }

    [Fact(Timeout = HangGuardMs)]
    public async Task ADisposedWatcherIgnoresTheKill()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "ping.exe's -n is Windows'.");
        HandStartedProcess watched = Start("ping.exe", "-n", "600", "127.0.0.1");
        Process program = Assert.Single(_started);
        // Subscribed after the watcher, so the watcher has handled the exit by the time this runs.
        TaskCompletionSource exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        program.Exited += (_, _) => exited.SetResult();

        watched.Dispose();
        program.Kill(entireProcessTree: true);
        await exited.Task.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Single(_started);
        Assert.False(watched.Gone.IsCompleted);
    }

    private HandStartedProcess Start(string program, params string[] arguments)
    {
        ProcessStartInfo startInfo = new(program, arguments)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        return HandStartedProcess.Start(startInfo, _started.Add, _log.Add);
    }
}
