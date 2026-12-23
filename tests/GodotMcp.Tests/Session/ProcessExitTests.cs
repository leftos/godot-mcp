using System.Diagnostics;
using GodotMcp.Server.Session;
using GodotMcp.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace GodotMcp.Tests.Session;

/// <summary>
/// The stop's grace counts load-adjusted time: a game slow to exit on a busy machine is waited for, on an idle one it is not. So
/// does the wait for a released game's exit code, which keeps the game the run's until it ends.
/// </summary>
public sealed class ProcessExitTests : IDisposable
{
    /// <summary>The exit code <see cref="Process.Kill()"/> leaves on Windows.</summary>
    private const int KilledExitCode = -1;

    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(3);
    private readonly FakeTimeProvider _time = new();
    private readonly FakeLoadSource _machine;
    private readonly LoadClock _clock;

    public ProcessExitTests()
    {
        _machine = new FakeLoadSource(_time, processors: 4);
        _clock = new LoadClock(_time, _machine);
    }

    public void Dispose() => _clock.Dispose();

    [Fact]
    public async Task AGameThatExitsAfterTheGraceInWallTimeButWithinItInLoadAdjustedTimeQuitsCleanly()
    {
        // Three of four processors busy with other work leave a quarter of the machine: 4 s of wall time is 1.75 s adjusted.
        _machine.SetLoad(busyShare: 0.75, ownCores: 0);
        TaskCompletionSource<bool> gone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using LoadDeadline deadline = _clock.Start(Grace, TestContext.Current.CancellationToken);
        Task<bool> waited = ProcessExit.GoneWithinAsync(gone.Task, deadline);

        Run(TimeSpan.FromSeconds(4));
        Assert.False(waited.IsCompleted, $"the wait ended after {deadline.Wall} of wall time, {deadline.Adjusted} adjusted");
        gone.SetResult(true);

        Assert.True(await waited);
        Assert.False(deadline.Expired);
    }

    [Fact]
    public async Task OnAnIdleMachineTheGraceEndsAtItsWallTime()
    {
        TaskCompletionSource<bool> gone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using LoadDeadline deadline = _clock.Start(Grace, TestContext.Current.CancellationToken);
        Task<bool> waited = ProcessExit.GoneWithinAsync(gone.Task, deadline);

        Run(TimeSpan.FromSeconds(3.1));

        Assert.False(await waited);
        Assert.Equal(DeadlineReason.Ceiling, deadline.Reason);
    }

    [Fact]
    public async Task TheWaitOnARealProcessOutlastsTheGraceInWallTimeWhileTheClockHasNotRunItOut()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The child is cmd.exe running ping -n, Windows' syntax.");
        using LoadDeadline deadline = _clock.Start(Grace, TestContext.Current.CancellationToken);
        using Process child = Process.Start(
            new ProcessStartInfo("cmd.exe", "/c ping -n 5 127.0.0.1 >nul") { UseShellExecute = false, CreateNoWindow = true }
        )!;

        // ping -n 5 takes about 4 s of wall time, past the 3 s grace; the stopped clock has not run the grace out.
        Assert.True(await ProcessExit.WaitUntilGoneAsync(child, deadline));
        Assert.False(deadline.Expired);
    }

    [Fact]
    public async Task TheExitCodeReadOutlastsItsWaitInWallTimeWhileTheClockHasNotRunItOut()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exit is held through the Win32 debug API.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await using ReleasedGame rig = await ReleasedGame.StartAsync();

        Task<int?> release = rig.Run.ReleaseGameAsync(_clock);
        // Past the read's 1 s in wall time; the stopped clock has not run it out.
        await Task.Delay(TimeSpan.FromSeconds(1.5), cancellation);
        rig.Hold.Release();

        Assert.Equal(KilledExitCode, await release.WaitAsync(RegistryHarness.HangGuard, cancellation));
    }

    [Fact]
    public async Task TheGameStaysTheRunsWhileItsExitCodeIsAwaited()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exit is held through the Win32 debug API.");
        await using ReleasedGame rig = await ReleasedGame.StartAsync();

        Task<int?> release = rig.Run.ReleaseGameAsync(_clock);
        Assert.NotNull(rig.Run.Game);
        rig.Hold.Release();

        await release.WaitAsync(RegistryHarness.HangGuard, TestContext.Current.CancellationToken);
        Assert.Null(rig.Run.Game);
    }

    [Fact]
    public async Task AGameGoneWithinTheReadsSecondOfTheClocksTimeGivesItsCode()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exit is held through the Win32 debug API.");
        await using ReleasedGame rig = await ReleasedGame.StartAsync();

        Task<int?> release = rig.Run.ReleaseGameAsync(_clock);
        Run(TimeSpan.FromSeconds(0.9));
        rig.Hold.Release();

        Assert.Equal(KilledExitCode, await release.WaitAsync(RegistryHarness.HangGuard, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TheExitCodeReadGivesUpWhenTheClockRunsOut()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exit is held through the Win32 debug API.");
        await using ReleasedGame rig = await ReleasedGame.StartAsync();

        Task<int?> release = rig.Run.ReleaseGameAsync(_clock);
        Run(TimeSpan.FromSeconds(1.1));

        Assert.Null(await release.WaitAsync(RegistryHarness.HangGuard, TestContext.Current.CancellationToken));
        Assert.False(rig.Game.WaitForExit(0));
        Assert.Null(rig.Run.Game);
    }

    [Fact]
    public async Task TheExitCodeIsReadWithTheClockAlreadyDisposed()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exit is held through the Win32 debug API.");
        await using ReleasedGame rig = await ReleasedGame.StartAsync();
        rig.Hold.Release();
        // Gone before the read, so the wall-time wait has nothing to outlast.
        Assert.True(await ProcessExit.WaitUntilGoneAsync(rig.Game, RegistryHarness.HangGuard), "the killed game was not gone");
        _clock.Dispose();

        int? code = await rig.Run.ReleaseGameAsync(_clock).WaitAsync(RegistryHarness.HangGuard, TestContext.Current.CancellationToken);

        Assert.Equal(KilledExitCode, code);
    }

    private void Run(TimeSpan span)
    {
        for (TimeSpan passed = TimeSpan.Zero; passed < span; passed += Step)
        {
            _time.Advance(Step);
        }
    }

    /// <summary>A run holding a killed stand-in game whose exit the test's own debugger holds, so it is not gone until released.</summary>
    private sealed class ReleasedGame(TempDirectory temp, Process game, ExitHold hold, GodotRun run) : IAsyncDisposable
    {
        public Process Game { get; } = game;

        public ExitHold Hold { get; } = hold;

        public GodotRun Run { get; } = run;

        public static async Task<ReleasedGame> StartAsync()
        {
            Process game = RegistryHarness.StartStandInGame();
            ExitHold hold;
            try
            {
                hold = await ExitHold.AttachAsync(game, RegistryHarness.HangGuard);
            }
            catch
            {
                RegistryHarness.EndStandInGame(game);
                throw;
            }

            TempDirectory temp = new();
            GodotRun run = new(temp.Path, new Process(), null);
            run.KeepGameHandle(game.Id, NullLogger.Instance);
            game.Kill(entireProcessTree: true);
            return new ReleasedGame(temp, game, hold, run);
        }

        public async ValueTask DisposeAsync()
        {
            Hold.Dispose();
            await Run.DisposeAsync();
            RegistryHarness.EndStandInGame(Game);
            temp.Dispose();
        }
    }
}
