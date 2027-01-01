using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using GodotMcp.Server.Session;
using GodotMcp.Server.Wire;
using GodotMcp.Tests.Wire;
using GodotMcp.TestSupport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace GodotMcp.Tests.Session;

/// <summary>
/// stop_project on a folder whose stopped session's game a stop killed and that outlived the kill wait: the call waits for that
/// game once more, killing it again, and reports it when it outlives this wait too. Each run's process is a fake over a stand-in
/// child, its game another stand-in whose exit the test's own debugger holds, so the game is not gone exactly as long as the
/// test wants. The clocks are fake and advance only where a test says so, the machine's load with them. A run whose process
/// ends on its own has its exit handled, the folder released, before the session says so. The tail of a stop: the console
/// wrapper of a game that quit is waited for on the load-adjusted clock, the processes the game left running are ended, whether or
/// not the wrapper went with it, waited for on the kill wait and named when they outlast it, and a run whose game had no handle
/// says so.
/// </summary>
[Collection(LaunchRefusesNoGlTests.GodotPathCollection)]
public sealed partial class StopKilledGameTests : IAsyncDisposable
{
    private const string StillUsesTheFolder = "; its project folder stays in use until it is gone.";
    private const string OwnersList = "override-folders.txt";
    private const string StartRefused = "The test refused the start.";

    /// <summary>The exit code of the wrapper stand-in that exits by itself (<see cref="StartWrapperThatExitsOnInput"/>).</summary>
    private const int WrapperOwnExitCode = 7;

    /// <summary>The exit code <see cref="Process.Kill()"/> leaves on Windows.</summary>
    private const int KilledExitCode = -1;

    /// <summary>A pid no process has: Windows hands out multiples of four far below it, so the run gets no handle on its game.</summary>
    private const int NoProcessId = int.MaxValue & ~3;

    private readonly TempDirectory _temp = new();
    private readonly FakeTimeProvider _time = new();
    private readonly FakeLoadSource _machine;
    private readonly LoadClock _clock;
    private readonly BridgeListener _listener;
    private SessionRegistry _sessions;
    private readonly ConcurrentQueue<FakeRunProcess> _launched = new();
    private readonly List<ExitHold> _holds = [];
    private readonly List<Process> _games = [];
    private readonly string? _configuredGodot;
    private Process? _nextWrapper;

    /// <summary>Whether <see cref="Launch"/> fails every start from now on, with <see cref="StartRefused"/>.</summary>
    private volatile bool _refuseStarts;

    public StopKilledGameTests()
    {
        // Idle until a test sets a load.
        _machine = new FakeLoadSource(_time, processors: 4);
        _clock = new LoadClock(_time, _machine);
        _listener = new BridgeListener(NullLogger<BridgeListener>.Instance) { Clock = _clock };
        _sessions = NewSessions();
        // The launch only has to find a file: the factory replaces the process it would start.
        _configuredGodot = Environment.GetEnvironmentVariable(Installation.GodotPathVariable);
        Environment.SetEnvironmentVariable(Installation.GodotPathVariable, typeof(StopKilledGameTests).Assembly.Location);
    }

    /// <summary>
    /// The registry the tests drive, as the server builds it over this rig's fake clocks, with <paramref name="exitGrace"/> for
    /// the load-adjusted time a stop gives a game to quit: the server's own 3 s unless a test needs the shutdown's cap to end a
    /// wait first.
    /// </summary>
    private SessionRegistry NewSessions(TimeSpan? exitGrace = null) =>
        new(_listener, NullLogger<GodotSession>.Instance)
        {
            LaunchClock = _clock,
            OverrideFolders = new OverrideFolders(_temp.Combine(OwnersList), TextWriter.Null) { Clock = _clock },
            Dormant = new DormantGames(_ => new ProcessStart(Exists: true, StartTime: null), TextWriter.Null),
            RunProcessFactory = Launch,
            ExitGrace = exitGrace ?? SessionRegistry.DefaultExitGrace,
        };

    public async ValueTask DisposeAsync()
    {
        Environment.SetEnvironmentVariable(Installation.GodotPathVariable, _configuredGodot);
        foreach (ExitHold hold in _holds)
        {
            hold.Dispose();
        }

        foreach (FakeRunProcess run in _launched)
        {
            await run.EndAsync(CancellationToken.None);
        }

        // Before the sessions' own shutdown, which waits on the stopped clock for what a game that quit by itself left running.
        foreach (Process game in _games)
        {
            RegistryHarness.EndStandInGame(game);
        }

        _sessions.Dispose();
        _listener.Dispose();
        _clock.Dispose();
        foreach (FakeRunProcess run in _launched)
        {
            run.Dispose();
        }

        _temp.Dispose();
    }

    [Fact]
    public async Task ASecondStopWaitsForAKilledGameStillRunning()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exit is held through the Win32 debug API.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        (Process game, ExitHold hold) = await StopWithTheGameHeldAsync(project);
        // The hold ends once the call has found the game still running, so only a wait for it sees it gone.
        _sessions.OpenStoppedGame = (pid, started) => ReleasedOnceOpened(pid, started, hold);

        object stopped = await _sessions.StopFolderAsync(project, null, cancellation).WaitAsync(RegistryHarness.HangGuard, cancellation);

        HostStopResult result = Assert.IsType<HostStopResult>(stopped);
        Assert.Null(result.GameStillRunning);
        Assert.Null(result.Warning);
        Assert.True(game.WaitForExit(0), "the call returned before the killed game was gone");
    }

    [Fact]
    public async Task AKillAtShutdownOutlastsItsWaitInWallTimeWhileTheClockHasNotRunItOut()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exit is held through the Win32 debug API.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        (Process game, ExitHold hold, FakeBridge bridge) = await LaunchWithTheGameHeldAsync(Project("game"));
        using FakeBridge _ = bridge;

        Task kill = _sessions.Resolve("server").KillAtShutdownAsync();
        // Past the kill's 5 s in wall time; the stopped clock has not run them out.
        Task first = await Task.WhenAny(kill, Task.Delay(TimeSpan.FromSeconds(6), cancellation));
        Assert.NotSame(kill, first);
        hold.Release();

        await kill.WaitAsync(RegistryHarness.HangGuard, cancellation);
        Assert.True(game.WaitForExit(0), "the kill returned before the game was gone");
    }

    [Fact]
    public async Task AKillAtShutdownEndsAtItsLimitWithTheGameStillRunning()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exit is held through the Win32 debug API.");
        string project = Project("game");
        (Process game, _, FakeBridge bridge) = await LaunchWithTheGameHeldAsync(project);
        using FakeBridge held = bridge;
        // At a quarter of the machine free, the 5 s of load-adjusted time would take 20 s of wall time: the wall cap ends them.
        await MakeMachineBusyAsync();

        TextWriter stderr = Console.Error;
        using ErrorLines errors = new();
        Console.SetError(errors);
        try
        {
            Task kill = _sessions.Resolve("server").KillAtShutdownAsync();
            await RegistryHarness.AdvanceUntilDoneAsync(_time, kill, TestContext.Current.CancellationToken);
            await kill;
        }
        finally
        {
            Console.SetError(stderr);
        }

        Assert.False(game.WaitForExit(0));
        // Tests running in parallel write to the same stderr, so only the line naming this test's own folder counts.
        string line = Assert.Single(errors.Lines, line => line.Contains(project, StringComparison.Ordinal));
        Assert.EndsWith("(wall 10 s) after its kill at shutdown.", line, StringComparison.Ordinal);
    }

    // The exit kills the game while a stop's release waits for its exit code: the code Windows then gives is the kill's.
    [Fact]
    public async Task AGameTheServersExitKillsDuringItsExitCodeWaitGivesNoCode()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exit is held through the Win32 debug API.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        (_, ExitHold hold, FakeBridge bridge) = await LaunchWithTheGameHeldAsync(Project("game"));
        using FakeBridge held = bridge;
        GodotSession session = _sessions.Resolve("server");

        Task<int?> release = session.CurrentRun!.ReleaseGameAsync(_clock);
        Task kill = session.KillAtShutdownAsync();
        hold.Release();

        await kill.WaitAsync(RegistryHarness.HangGuard, cancellation);
        Assert.Null(await release.WaitAsync(RegistryHarness.HangGuard, cancellation));
    }

    // The game has quit by itself and only its console wrapper is left for the exit to kill: the game's code is still its own.
    [Fact]
    public async Task AWrapperKilledAloneAtTheServersExitKeepsTheGamesOwnCode()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        // The stand-in that ends by itself with a code of its own plays the game here.
        Process game = await StartWrapperThatExitsOnInputAsync();
        _games.Add(game);
        using FakeBridge bridge = await LaunchAsync(Project("game"), game.Id);
        GodotSession session = _sessions.Resolve("server");
        GodotRun run = session.CurrentRun!;
        await game.StandardInput.WriteLineAsync("exit".AsMemory(), cancellation);
        Assert.True(await ProcessExit.WaitUntilGoneAsync(game, RegistryHarness.HangGuard), "the quitting game was not gone");
        Assert.True(run.IsRunning, "the wrapper ended before the exit's kill");

        await session.KillAtShutdownAsync().WaitAsync(RegistryHarness.HangGuard, cancellation);

        Assert.False(run.IsRunning, "the exit left the wrapper running");
        Assert.Equal(WrapperOwnExitCode, await run.ReleaseGameAsync(_clock).WaitAsync(RegistryHarness.HangGuard, cancellation));
    }

    [Fact]
    public async Task ASecondStopReportsAGameThatOutlivesItsWaitToo()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exit is held through the Win32 debug API.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        (Process game, ExitHold hold) = await StopWithTheGameHeldAsync(project);

        Task<object> stop = _sessions.StopFolderAsync(project, null, cancellation);
        await RegistryHarness.AdvanceUntilDoneAsync(_time, stop, cancellation);
        HostStopResult result = Assert.IsType<HostStopResult>(await stop);
        bool goneWhenTheStopReturned = game.WaitForExit(0);
        hold.Release();

        Assert.False(goneWhenTheStopReturned);
        Assert.Equal([game.Id], result.GameStillRunning);
        Assert.StartsWith(
            $"The killed game (pid {game.Id}) was still running after 5 s of load-adjusted time (wall ",
            result.Warning,
            StringComparison.Ordinal
        );
        Assert.EndsWith(StillUsesTheFolder, result.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStoppedGamesPidReusedByAnotherProcessCountsAsGone()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exit is held through the Win32 debug API.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        _ = await StopWithTheGameHeldAsync(project);
        Process bystander = StartGame();
        // The pid now names the bystander, a process with another creation time.
        _sessions.OpenStoppedGame = (_, started) => RunKill.OpenIfStillRunning(bystander.Id, started);

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() => _sessions.StopFolderAsync(project, null, cancellation));

        Assert.Equal($"No Godot session or warm headless host runs in {project}.", refused.Message);
        Assert.False(bystander.WaitForExit(0), "the bystander that took the pid was killed");
    }

    // The pid refuses the open, and the process holding it has another image name than the game had: the pid is not the game's.
    [Fact]
    public async Task AStoppedGamesPidRefusedByAProcessOfAnotherNameCountsAsGone()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exit is held through the Win32 debug API.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        _ = await StopWithTheGameHeldAsync(project);
        _sessions.OpenStoppedGame = (_, _) => throw new UnauthorizedAccessException("refused");
        _sessions.NameOfListedProcess = _ => "svchost";

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() =>
            _sessions.StopFolderAsync(project, null, cancellation).WaitAsync(RegistryHarness.HangGuard, cancellation)
        );

        Assert.Equal($"No Godot session or warm headless host runs in {project}.", refused.Message);
    }

    // The pid refuses the open, and the process holding it, read from the process list, has the game's image name: it may be the
    // game, so it is named as one that could not be opened, never counted gone.
    [Fact]
    public async Task AStoppedGamesPidRefusedByAProcessOfTheGamesNameIsReportedUnopenable()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exit is held through the Win32 debug API.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        (Process game, _) = await StopWithTheGameHeldAsync(project);
        _sessions.OpenStoppedGame = (_, _) => throw new UnauthorizedAccessException("refused");

        object stopped = await _sessions.StopFolderAsync(project, null, cancellation).WaitAsync(RegistryHarness.HangGuard, cancellation);

        HostStopResult result = Assert.IsType<HostStopResult>(stopped);
        Assert.Equal([game.Id], result.GameStillRunning);
        Assert.Equal(
            $"The game's process (pid {game.Id}) could not be opened, so the stop could not wait for it; "
                + "it may still be running and holding the project folder.",
            result.Warning
        );
    }

    [Fact]
    public async Task ASecondStopWithNothingLeftRefusesAsBefore()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exit is held through the Win32 debug API.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        (Process game, ExitHold hold) = await StopWithTheGameHeldAsync(project);
        _sessions.OpenStoppedGame = (pid, started) => ReleasedOnceOpened(pid, started, hold);
        _ = Assert.IsType<HostStopResult>(
            await _sessions.StopFolderAsync(project, null, cancellation).WaitAsync(RegistryHarness.HangGuard, cancellation)
        );
        Assert.True(game.WaitForExit(0), "the second call returned before the killed game was gone");

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() => _sessions.StopFolderAsync(project, null, cancellation));

        Assert.Equal($"No Godot session or warm headless host runs in {project}.", refused.Message);
    }

    [Fact]
    public async Task ASecondStopWaitsForALeftoverStillRunning()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        QuitGame left = await StopWithAChildLeftRunningAsync(project);
        int opened = 0;
        // The child's held exit goes on once the call has found a leftover still running, so only a
        // wait for it sees it gone.
        _sessions.OpenStoppedLeftover = (pid, started) =>
        {
            HeldProcess? leftover = RunKill.OpenLeftoverIfStillRunning(pid, started);
            if (leftover is not null && Interlocked.Increment(ref opened) == 1)
            {
                left.Hold.Release();
            }

            return leftover;
        };

        object stopped = await _sessions.StopFolderAsync(project, null, cancellation).WaitAsync(RegistryHarness.HangGuard, cancellation);

        HostStopResult result = Assert.IsType<HostStopResult>(stopped);
        Assert.Null(result.GameStillRunning);
        Assert.Null(result.Warning);
        Assert.True(left.Child.WaitForExit(0), "the call returned before the leftover was gone");
    }

    [Fact]
    public async Task ASecondStopReportsALeftoverThatOutlivesItsWait()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        QuitGame left = await StopWithAChildLeftRunningAsync(project);

        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await RegistryHarness.AdvanceUntilDoneAsync(_time, stop, cancellation);
        StopResult result = await stop;

        Assert.False(left.Child.WaitForExit(0), "the leftover was gone before the second stop's wait ended");
        Assert.Contains(left.Child.Id, result.GameStillRunning ?? []);
        Assert.StartsWith(
            $"The game left {left.Described} running, and it was still running after 5 s of load-adjusted time (wall ",
            result.Warning,
            StringComparison.Ordinal
        );
        Assert.EndsWith(StillUsesTheFolder, result.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStoppedLeftoversPidReusedByAnotherProcessCountsAsGone()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        QuitGame left = await StopWithAChildLeftRunningAsync(project);
        left.Hold.Release();
        Assert.True(await ProcessExit.WaitUntilGoneAsync(left.Child, RegistryHarness.HangGuard), "the leftover was not gone");
        Process bystander = StartGame();
        // The pid now names the bystander, a process with another creation time.
        _sessions.OpenStoppedLeftover = (_, started) => RunKill.OpenLeftoverIfStillRunning(bystander.Id, started);

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() =>
            _sessions.StopFolderAsync(project, null, cancellation).WaitAsync(RegistryHarness.HangGuard, cancellation)
        );

        Assert.Equal($"No Godot session or warm headless host runs in {project}.", refused.Message);
        Assert.False(bystander.WaitForExit(0), "the bystander that took the pid was killed");
    }

    // The leftover refuses the open and the process list names it with its own image: it may still run, so it is reported among
    // the leftovers the stop could not wait for, never counted gone.
    [Fact]
    public async Task ALeftoverThatRefusesTheOpenIsReportedNeverGone()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        QuitGame left = await StopWithAChildLeftRunningAsync(project);
        _sessions.OpenStoppedLeftover = (_, _) => throw new UnauthorizedAccessException("refused");

        object stopped = await _sessions.StopFolderAsync(project, null, cancellation).WaitAsync(RegistryHarness.HangGuard, cancellation);

        HostStopResult result = Assert.IsType<HostStopResult>(stopped);
        Assert.Contains(left.Child.Id, result.GameStillRunning ?? []);
        Assert.Equal(LeftBehind.DescribeUnopened([left.Described]), result.Warning);
        Assert.False(left.Child.WaitForExit(0), "the refused leftover was gone before the call returned");
    }

    // The leftover refuses the open and the process list gives its pid no name: nothing shows the pid was taken, so it is
    // reported among the leftovers the stop could not wait for.
    [Fact]
    public async Task ARefusedLeftoverWithNoListedNameIsReported()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        QuitGame left = await StopWithAChildLeftRunningAsync(project);
        _sessions.OpenStoppedLeftover = (_, _) => throw new UnauthorizedAccessException("refused");
        _sessions.NameOfListedProcess = _ => null;

        object stopped = await _sessions.StopFolderAsync(project, null, cancellation).WaitAsync(RegistryHarness.HangGuard, cancellation);

        HostStopResult result = Assert.IsType<HostStopResult>(stopped);
        Assert.Contains(left.Child.Id, result.GameStillRunning ?? []);
        Assert.Equal(LeftBehind.DescribeUnopened([left.Described]), result.Warning);
        Assert.False(left.Child.WaitForExit(0), "the refused leftover was gone before the call returned");
    }

    // The leftover refuses the open, and the process list names the holder with another program's image: the pid was taken, so
    // it counts as gone and the folder stop refuses as it does with nothing left.
    [Fact]
    public async Task ARefusedLeftoverWhosePidAnotherProgramHoldsCountsAsGone()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        QuitGame left = await StopWithAChildLeftRunningAsync(project);
        _sessions.OpenStoppedLeftover = (_, _) => throw new UnauthorizedAccessException("refused");
        _sessions.NameOfListedProcess = _ => "svchost";

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() =>
            _sessions.StopFolderAsync(project, null, cancellation).WaitAsync(RegistryHarness.HangGuard, cancellation)
        );

        Assert.Equal($"No Godot session or warm headless host runs in {project}.", refused.Message);
        Assert.False(left.Child.WaitForExit(0), "the leftover was really gone, so the name decided nothing");
    }

    [Fact]
    public async Task ASecondStopKillsAnUnopenedGameStartedInsideItsWindow()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        Task<LaunchResult> launch = _sessions.LaunchAsync(Request(project), "server", cancellation);
        await RegistryHarness.WaitUntilAsync(() => !_launched.IsEmpty, launch);
        FakeRunProcess run = _launched.First();
        // The game starts after its console wrapper and before its hello, inside the span the stop accepts it in.
        Process game = StartGame();
        using FakeBridge bridge = await FakeBridge.DialAsync(
            _listener.Port,
            run.Token,
            project,
            new FakeHello { ProcessId = NoProcessId },
            cancellation
        );
        _ = await launch.WaitAsync(RegistryHarness.HangGuard, cancellation);
        await StopTheSilentGameAsync(game);
        _sessions.OpenUnprovenGame = (_, window) => RunKill.OpenIfStartedWithin(game.Id, window, NullLogger.Instance);

        object stopped = await _sessions.StopFolderAsync(project, null, cancellation).WaitAsync(RegistryHarness.HangGuard, cancellation);

        HostStopResult result = Assert.IsType<HostStopResult>(stopped);
        Assert.Null(result.GameStillRunning);
        Assert.Null(result.Warning);
        Assert.True(game.WaitForExit(0), "the call returned before the unopened game was gone");
    }

    [Fact]
    public async Task AnUnopenedGameStartedOutsideItsWindowCountsAsGone()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        // Started before the launch, so before the console wrapper: not the run's game.
        Process game = StartGame();
        using FakeBridge bridge = await LaunchAsync(project, NoProcessId);
        await StopTheSilentGameAsync(game);
        _sessions.OpenUnprovenGame = (_, window) => RunKill.OpenIfStartedWithin(game.Id, window, NullLogger.Instance);

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() =>
            _sessions.StopFolderAsync(project, null, cancellation).WaitAsync(RegistryHarness.HangGuard, cancellation)
        );

        Assert.Equal($"No Godot session or warm headless host runs in {project}.", refused.Message);
        Assert.False(game.WaitForExit(0), "the process outside the game's window was killed");
    }

    [Fact]
    public async Task AnUnopenedGameThatStillCannotBeOpenedIsReportedNotWaitedFor()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        using FakeBridge bridge = await LaunchAsync(project, NoProcessId);
        await StopTheSilentGameAsync(game: null);
        _sessions.OpenUnprovenGame = (_, _) => new UnprovenOpen(null, Unopenable: true);

        object stopped = await _sessions.StopFolderAsync(project, null, cancellation).WaitAsync(RegistryHarness.HangGuard, cancellation);

        HostStopResult result = Assert.IsType<HostStopResult>(stopped);
        Assert.Equal([NoProcessId], result.GameStillRunning);
        Assert.Equal(
            $"The game's process (pid {NoProcessId}) could not be opened, so the stop could not wait for it; "
                + "it may still be running and holding the project folder.",
            result.Warning
        );
    }

    // One re-stop that found a killed game still running, a game it could not open, a leftover still running and a refused
    // leftover lists their pids in that order, and words its warning with one sentence per kind in the same order.
    [Fact]
    public void AReStopListsKilledGamesThenUnopenedThenLeftovers()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in is cmd.exe running ping -n, Windows' syntax.");
        const int killedPid = 4244;
        const int refusedPid = 4245;
        const string after = "5 s of load-adjusted time";
        // Held by the test, and ended with it, so the found processes are not disposed here.
        Process leftover = StartGame();
        using HeldProcess? held = RunKill.OpenLeftoverIfStillRunning(leftover.Id, leftover.StartTime);
        Assert.NotNull(held);
        SessionRegistry.StoppedProcesses found = new();
        found.Awaited.Add((held, $"ping.exe (pid {leftover.Id})"));
        found.Unopenable.Add(NoProcessId);
        found.RefusedLeftovers.Add((refusedPid, $"conhost.exe (pid {refusedPid})"));
        string killedWarning =
            $"The killed game (pid {killedPid}) was still running after {after}; its project folder stays in use until it is gone.";
        KilledGamesWait waited = new([killedPid], killedWarning) { After = after, AwaitedStillRunning = [leftover.Id] };

        KilledGamesWait composed = SessionRegistry.Compose(found, waited);

        Assert.Equal([killedPid, NoProcessId, leftover.Id, refusedPid], composed.StillRunning);
        Assert.Equal(
            $"{killedWarning} "
                + $"The game's process (pid {NoProcessId}) could not be opened, so the stop could not wait for it; "
                + "it may still be running and holding the project folder. "
                + $"The game left ping.exe (pid {leftover.Id}) running, and it was still running after {after}; "
                + "its project folder stays in use until it is gone. "
                + $"The game left conhost.exe (pid {refusedPid}) running, which the stop could not open to wait for; "
                + "it may keep its project folder in use.",
            composed.Warning
        );
    }

    // The run's process ends on its own, as a game that quits does. ExitHandled completes only after the exit's handler has
    // released the folder, so the override is already gone when the completion's continuation looks.
    [Fact]
    public async Task ARunsExitIsHandledOnlyOnceItsFolderIsReleased()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        Task<LaunchResult> launch = _sessions.LaunchAsync(Request(project), "server", cancellation);
        await RegistryHarness.WaitUntilAsync(() => !_launched.IsEmpty, launch);
        FakeRunProcess run = _launched.First();
        using FakeBridge bridge = await FakeBridge.DialAsync(_listener.Port, run.Token, project, new FakeHello(), cancellation);
        _ = await launch.WaitAsync(RegistryHarness.HangGuard, cancellation);
        string overrideFile = OverrideFile.PathIn(project);
        Assert.True(File.Exists(overrideFile));
        Task<bool> overrideLeftWhenHandled = _sessions
            .Resolve("server")
            .ExitHandled.ContinueWith(
                _ => File.Exists(overrideFile),
                cancellation,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default
            );

        run.Process.Kill(entireProcessTree: true);

        Assert.False(await overrideLeftWhenHandled.WaitAsync(RegistryHarness.HangGuard, cancellation));
    }

    // The run's process ends on its own while the test holds the owners list, which the exit's release must take. A handler of
    // the Exited event subscribed after the session's runs while the event is still being raised: the session's handler only
    // queued its work, so the override is still there and the exit not yet handled. Once the list is let go, the release runs.
    [Fact]
    public async Task ARunsExitHandlerNeverRunsInsideTheExitedEvent()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        Task<LaunchResult> launch = _sessions.LaunchAsync(Request(project), "server", cancellation);
        await RegistryHarness.WaitUntilAsync(() => !_launched.IsEmpty, launch);
        FakeRunProcess run = _launched.First();
        using FakeBridge bridge = await FakeBridge.DialAsync(_listener.Port, run.Token, project, new FakeHello(), cancellation);
        _ = await launch.WaitAsync(RegistryHarness.HangGuard, cancellation);
        string overrideFile = OverrideFile.PathIn(project);
        GodotSession session = _sessions.Resolve("server");
        var seen = new TaskCompletionSource<(bool OverrideLeft, bool Handled)>(TaskCreationOptions.RunContinuationsAsynchronously);
        run.AfterExitHandlers = () => seen.TrySetResult((File.Exists(overrideFile), session.ExitHandled.IsCompleted));

        (bool OverrideLeft, bool Handled) inTheEvent;
        using (HoldOwnersList())
        {
            run.Process.Kill(entireProcessTree: true);
            inTheEvent = await seen.Task.WaitAsync(RegistryHarness.HangGuard, cancellation);
        }

        Assert.True(inTheEvent.OverrideLeft, "the exit's release ran inside the Exited event");
        Assert.False(inTheEvent.Handled, "the exit was handled inside the Exited event");
        await session.ExitHandled.WaitAsync(RegistryHarness.HangGuard, cancellation);
        Assert.False(File.Exists(overrideFile));
    }

    // A queued exit handler can run after a replace by name has retired its session and before the session is disposed. Here it
    // takes the gate once the session is retired, the test holds it at the owners list (after it has ended the session's capture)
    // until the session is disposed, and the handler still ends without a fault and completes ExitHandled.
    [Fact]
    public async Task ALateExitHandlerAfterRetirementCompletesAndDoesNotThrow()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        Task<LaunchResult> launch = _sessions.LaunchAsync(Request(project), "server", cancellation);
        await RegistryHarness.WaitUntilAsync(() => !_launched.IsEmpty, launch);
        FakeRunProcess run = _launched.First();
        using FakeBridge bridge = await FakeBridge.DialAsync(_listener.Port, run.Token, project, new FakeHello(), cancellation);
        _ = await launch.WaitAsync(RegistryHarness.HangGuard, cancellation);
        GodotSession session = _sessions.Resolve("server");
        GodotRun current = session.CurrentRun!;
        // The retirement disposes the run's process, so the child is ended through a handle of the test's own.
        _games.Add(Process.GetProcessById(run.Process.Id));
        Assert.True(_launched.TryDequeue(out _));
        Assert.True(_sessions.Captures.Begin("server"));
        await session.RetireAsync().WaitAsync(RegistryHarness.HangGuard, cancellation);

        Task handler;
        using (HoldOwnersList())
        {
            handler = Task.Run(() => session.OnRunExitedAsync(current), cancellation);
            // The handler ends the capture under the gate, then waits for the list to release the folder.
            await RegistryHarness.WaitUntilAsync(() => !_sessions.Captures.IsRunning("server"), handler);
            session.Dispose();
        }

        await handler.WaitAsync(RegistryHarness.HangGuard, cancellation);
        Assert.True(session.ExitHandled.IsCompletedSuccessfully);
    }

    // The test holds override.cfg open without delete sharing, as a peer reading it does, so the stop's release fails after the
    // game was killed: the stop still succeeds, says so in its warning, and deletes the run's scratch user data.
    [Fact]
    public async Task AStopWhoseOverrideDeleteIsRefusedSucceedsWithAWarning()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        LaunchRequest request = Request(project) with { ScratchUserData = new ScratchUserDataRequest(null) };
        Task<LaunchResult> launch = _sessions.LaunchAsync(request, "server", cancellation);
        await RegistryHarness.WaitUntilAsync(() => !_launched.IsEmpty, launch);
        FakeRunProcess run = _launched.First();
        using FakeBridge bridge = await FakeBridge.DialAsync(_listener.Port, run.Token, project, new FakeHello(), cancellation);
        _ = await launch.WaitAsync(RegistryHarness.HangGuard, cancellation);
        string userData = ScratchUserData.RootFor("server");
        Assert.True(Directory.Exists(userData));

        StopResult stopped;
        using (StopFolderReleaseFailureTests.HoldOverrideOpen(project))
        {
            // The bridge never answers the stop's ping, so the game counts as silent and its wrapper, a real process, is killed:
            // the fake time stands still once the kill is seen, so the kill wait cannot run out on the wrapper's teardown.
            Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
            await AdvanceUntilAsync(() => run.Process.HasExited, stop);
            stopped = await stop.WaitAsync(RegistryHarness.HangGuard, cancellation);
        }

        Assert.False(stopped.OverrideRemoved);
        Assert.Contains(StopFolderReleaseFailureTests.CouldNotBeRemoved(project), stopped.Warning, StringComparison.Ordinal);
        Assert.False(_sessions.Resolve("server").IsLive);
        Assert.False(Directory.Exists(userData));
    }

    // The game quits; its console wrapper is still ending on a machine so busy that two seconds of wall time are half a second
    // of load-adjusted time, and then exits by itself: it is waited for, not killed, and its own exit code is the stop's.
    [Fact]
    public async Task AWrapperStillTearingDownAfterACleanQuitIsWaitedForOnTheLoadClock()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        Process wrapper = await StartWrapperThatExitsOnInputAsync();
        _nextWrapper = wrapper;
        Process game = StartGame();
        using FakeBridge bridge = await LaunchAsync(project, game.Id);
        await MakeMachineBusyAsync();

        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await QuitAsync(bridge, game, withItsChildren: true);
        var sinceQuit = Stopwatch.StartNew();
        await AdvanceAsync(TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(100));
        // A lower bound only, which load only lengthens: a wait counted in wall time, a second of it, has run out by now. The
        // stopwatch starts when the test sees the game gone, such a wait when the stop's continuation does, a little later on a
        // busy machine, so the bound is three times the second rather than just past it.
        while (sinceQuit.Elapsed < TimeSpan.FromSeconds(3))
        {
            await Task.Delay(20, cancellation);
        }

        bool endedBeforeTheWrapper = stop.IsCompleted;
        if (!wrapper.HasExited)
        {
            await wrapper.StandardInput.WriteLineAsync("exit".AsMemory(), cancellation);
        }

        StopResult result = await stop.WaitAsync(RegistryHarness.HangGuard, cancellation);

        Assert.False(endedBeforeTheWrapper, "the stop ended before the wrapper exited");
        Assert.False(result.Killed);
        Assert.Equal(WrapperOwnExitCode, result.ExitCode);
        Assert.Null(result.LeftRunning);
        Assert.Null(result.Warning);
    }

    // The game quits and its console wrapper runs on past the load-adjusted second: the wrapper is killed, as before.
    [Fact]
    public async Task AWrapperThatOutlastsTheLoadAdjustedSecondIsEnded()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        Process game = StartGame();
        using FakeBridge bridge = await LaunchAsync(project, game.Id);
        FakeRunProcess run = _launched.First();
        await MakeMachineBusyAsync();

        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await QuitAsync(bridge, game, withItsChildren: true);
        await AdvanceUntilAsync(() => run.Process.HasExited, stop);
        StopResult result = await stop.WaitAsync(RegistryHarness.HangGuard, cancellation);

        Assert.False(result.Killed);
        Assert.Equal(KilledExitCode, result.ExitCode);
        Assert.True(run.Process.WaitForExit(0), "the stop returned before the killed wrapper was gone");
    }

    // The server's exit waits for its games on the load clock: on a machine at a quarter speed the cap's 10 s are 40 s of wall
    // time, so a game that acknowledged the quit and runs on is not killed at the 10 s wall mark; the cap's 20 s wall time ends the
    // wait and kills it. A cap counted in wall time, or one left on the system clock, kills the game at 10 s of wall time.
    [Fact]
    public async Task AtShutdownTheCapCountsLoadAdjustedTimeNotWallTime()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        // The games' own grace must not be what ends this wait: a minute of load-adjusted time is 240 s of wall time here.
        _sessions.Dispose();
        _sessions = NewSessions(TimeSpan.FromMinutes(1));
        Process game = StartGame();
        using FakeBridge bridge = await LaunchAsync(project, game.Id);
        await MakeMachineBusyAsync();

        var shutdown = Task.Run(_sessions.Shutdown, cancellation);
        // A game that acknowledges the quit and stays running: only the shutdown's cap can end the wait.
        await AnswerAsync(bridge, "ping", new JsonObject { ["pong"] = true });
        await AnswerAsync(bridge, "shutdown", []);

        await AdvanceAsync(TimeSpan.FromSeconds(14), TimeSpan.FromMilliseconds(100));
        Assert.False(game.HasExited, "the game was killed at 10 s of wall time, so the cap did not count load-adjusted time");

        // The cap's own clock decides: its 20 s of wall time end it and the kill follows, while the games' grace has 220 s to go.
        await AdvanceUntilWithinAsync(() => game.HasExited, TimeSpan.FromSeconds(40));
        await RegistryHarness.AdvanceUntilDoneAsync(_time, shutdown, cancellation);

        Assert.True(game.HasExited, "the game was not killed by the cap's wall time");
    }

    // A game that never answers the stop's ping is judged stuck once the silence wait's 2 s of load-adjusted time have passed on
    // the registry's clock, and killed at once, before the 10 s backstop. A wait counted in wall time runs out after 2 s of
    // real time, before the fake clock, stepped slower than real time, has reached 2 s.
    [Fact]
    public async Task AStopKillsAGameSilentForTheSilenceWaitOfLoadAdjustedTime()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        Process game = StartGame();
        using FakeBridge bridge = await LaunchAsync(project, game.Id);

        // The bridge never answers the stop's ping.
        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        _ = await NextRequestAsync(bridge, "ping");
        DateTimeOffset pinged = _time.GetUtcNow();
        // The fake clock runs slower than real time here, so a wall-time ping fires before 2 s of the clock's time and a
        // load-adjusted one at 2 s; the kill then has about 8 s of the clock's time before the backstop's bound.
        while (!stop.IsCompleted)
        {
            _time.Advance(TimeSpan.FromMilliseconds(10));
            await Task.Delay(5, cancellation);
        }

        StopResult result = await stop;
        TimeSpan passed = _time.GetUtcNow() - pinged;

        Assert.True(result.Killed);
        Assert.Equal(GameKillReason.Silent, result.KillReason);
        Assert.True(passed >= TimeSpan.FromSeconds(2), $"the game was killed after {passed.TotalSeconds} s of the clock's time");
        Assert.True(passed < TimeSpan.FromSeconds(10), $"the game was killed after {passed.TotalSeconds} s of the clock's time");
    }

    // On a machine at a quarter speed, 6 s of wall time are 1.5 s of load-adjusted time, under the silence wait's 2 s and its
    // 10 s backstop: a game starved of CPU that answers the ping late is asked to quit, not judged stuck and killed.
    [Fact]
    public async Task AStopWaitsOutAStarvedGamesPingOnTheLoadClock()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        Process game = StartGame();
        using FakeBridge bridge = await LaunchAsync(project, game.Id);
        FakeRunProcess run = _launched.First();
        await MakeMachineBusyAsync();

        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        JsonObject ping = await NextRequestAsync(bridge, "ping");
        await AdvanceAsync(TimeSpan.FromSeconds(6), TimeSpan.FromMilliseconds(100));
        Assert.False(game.HasExited, "the starved game was killed before the silence wait's load-adjusted time had passed");

        await bridge.ReplyAsync(ping, new JsonObject { ["pong"] = true }, cancellation);
        await AnswerAsync(bridge, "shutdown", []);
        game.Kill(entireProcessTree: true);
        Assert.True(await ProcessExit.WaitUntilGoneAsync(game, RegistryHarness.HangGuard), "the quitting game was not gone");
        await AdvanceUntilAsync(() => run.Process.HasExited, stop);
        StopResult result = await stop.WaitAsync(RegistryHarness.HangGuard, cancellation);

        Assert.False(result.Killed);
        Assert.Null(result.KillReason);
    }

    // The game quits and leaves a child running whose exit is held, so it outlives its kill: the stop ends the wrapper and the
    // child, waits the kill wait for the child, and names it in its warning, with the folder it still holds.
    [Fact]
    public async Task AQuitGameWhoseChildStaysPastTheKillWaitIsNamedInTheWarning()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        QuitGame left = await StartGameWithHeldChildAsync();
        using FakeBridge bridge = await LaunchAsync(project, left.Game.Id);

        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await QuitAsync(bridge, left.Game, withItsChildren: false);
        await AdvanceUntilOnlyTheHeldChildStaysAsync(left, stop);
        await RegistryHarness.AdvanceUntilDoneAsync(_time, stop, cancellation);
        StopResult result = await stop;

        Assert.False(left.Child.WaitForExit(0), "the game's child was gone before the kill wait ended");
        Assert.False(result.Killed);
        Assert.Contains(left.Described, result.LeftRunning ?? []);
        Assert.StartsWith(
            $"The game left {left.Described} running, and it was still running after 5 s of load-adjusted time (wall ",
            result.Warning,
            StringComparison.Ordinal
        );
        Assert.EndsWith(StillUsesTheFolder, result.Warning, StringComparison.Ordinal);
    }

    // The console wrapper runs on past its second and is killed; the fake one has no job to end the child, as a wrapper whose job
    // the child broke away from has not: the stop ends the child itself.
    [Fact]
    public async Task AChildTheWrappersJobDoesNotEndIsKilled()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        (Process game, Process child, string described) = await StartGameWithRunningChildAsync();
        using FakeBridge bridge = await LaunchAsync(Project("game"), game.Id);
        FakeRunProcess run = _launched.First();

        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await QuitAsync(bridge, game, withItsChildren: false);
        await AdvanceUntilAsync(() => child.HasExited, stop);
        StopResult result = await stop.WaitAsync(RegistryHarness.HangGuard, cancellation);

        Assert.True(child.WaitForExit(0), "the stop returned before the game's child was gone");
        Assert.Equal(KilledExitCode, run.Process.ExitCode);
        Assert.False(result.Killed);
        Assert.Contains(described, result.LeftRunning ?? []);
        Assert.Null(result.Warning);
    }

    // The console wrapper goes with its game while a child of the game runs on: the stop ends the child and lists it.
    [Fact]
    public async Task AQuitGameWhoseWrapperWentWithItHasItsChildEndedAndListed()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Process wrapper = _nextWrapper = await StartWrapperThatExitsOnInputAsync();
        (Process game, Process child, string described) = await StartGameWithRunningChildAsync();
        using FakeBridge bridge = await LaunchAsync(Project("game"), game.Id);

        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await QuitAsync(bridge, game, withItsChildren: false);
        await EndWrapperByItsInputAsync(wrapper);
        await AdvanceUntilAsync(() => child.HasExited, stop);
        StopResult result = await stop.WaitAsync(RegistryHarness.HangGuard, cancellation);

        Assert.True(child.WaitForExit(0), "the stop returned before the game's child was gone");
        Assert.False(result.Killed);
        Assert.Equal(WrapperOwnExitCode, result.ExitCode);
        Assert.Contains(described, result.LeftRunning ?? []);
        Assert.Null(result.Warning);
    }

    // The wrapper has gone with the game, and Windows refuses the open of its child: nothing shows the child gone, so the stop
    // still lists it once the grace is over, and names it as one it could not wait for.
    [Fact]
    public async Task ARefusedChildStaysListedOnceTheWrapperHasGone()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Process wrapper = _nextWrapper = await StartWrapperThatExitsOnInputAsync();
        (Process game, Process child, string described) = await StartGameWithRunningChildAsync();
        using FakeBridge bridge = await LaunchAsync(Project("game"), game.Id);
        DateTime created = child.StartTime;
        _sessions.OpenLeftChildren = (gameProcess, listing, logger) => OpenRefusingThePing(gameProcess, listing, logger, created);
        GodotSession session = _sessions.Resolve("server");

        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await QuitAsync(bridge, game, withItsChildren: false);
        await EndWrapperByItsInputAsync(wrapper);
        // The clock stands still until the stop has seen the wrapper go, so the wrapper's second cannot run out first.
        await RegistryHarness.WaitUntilAsync(() => session.LeftStillRunning.Count > 0, stop).WaitAsync(RegistryHarness.HangGuard, cancellation);
        await RegistryHarness.AdvanceUntilDoneAsync(_time, stop, cancellation);
        StopResult result = await stop;

        Assert.False(child.HasExited, "the stop ended a child it could not open");
        Assert.Equal([described], result.LeftRunning);
        Assert.Equal(LeftBehind.DescribeUnopened([described]), result.Warning);
    }

    // The wrapper has gone with the game, and the child ends by itself once the stop has opened it, the fake clock standing still:
    // it went within its second, so it is neither listed nor warned about.
    [Fact]
    public async Task AChildThatGoesWithinTheGraceIsNotListed()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Process wrapper = _nextWrapper = await StartWrapperThatExitsOnInputAsync();
        (Process game, Process child, _) = await StartGameWithRunningChildAsync();
        using FakeBridge bridge = await LaunchAsync(Project("game"), game.Id);
        bool openedTheChild = false;
        _sessions.OpenLeftChildren = (gameProcess, listing, logger) =>
        {
            LeftBehind.OpenedChildren opened = LeftBehind.Open(gameProcess, listing, logger);
            openedTheChild |= opened.Processes.Any(process => process.Id == child.Id);
            // The game's console host goes with the last process attached to it.
            child.Kill();
            return opened;
        };

        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await QuitAsync(bridge, game, withItsChildren: false);
        await EndWrapperByItsInputAsync(wrapper);
        StopResult result = await stop.WaitAsync(RegistryHarness.HangGuard, cancellation);

        Assert.True(openedTheChild, "the stop never waited for the child");
        Assert.Null(result.LeftRunning);
        Assert.Null(result.Warning);
        Assert.Empty(_sessions.Resolve("server").LeftStillRunning);
    }

    // The game and its wrapper went before the stop, whose kill the child outlives as its exit is held: the stop waits for it once
    // and warns once.
    [Fact]
    public async Task AStopOfAGameThatHadAlreadyQuitEndsItsChildOnceAndSaysSoOnce()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Process wrapper = _nextWrapper = await StartWrapperThatExitsOnInputAsync();
        QuitGame left = await StartGameWithHeldChildAsync();
        using FakeBridge bridge = await LaunchAsync(Project("game"), left.Game.Id);
        await QuitByItselfAsync(left.Game, wrapper);

        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await AdvanceUntilOnlyTheHeldChildStaysAsync(left, stop);
        await RegistryHarness.AdvanceUntilDoneAsync(_time, stop, cancellation);
        StopResult result = await stop;

        Assert.True(result.AlreadyExited);
        Assert.False(result.Killed);
        Assert.Null(result.KillReason);
        Assert.Null(result.QuitMs);
        Assert.Contains(left.Described, result.LeftRunning ?? []);
        Assert.Equal(2, (result.Warning ?? "").Split("The game left ").Length);
    }

    // restart_project ends the child of a replaced game that had already quit, and reports it as the replaced game's.
    [Fact]
    public async Task ARestartOfAGameThatHadAlreadyQuitReportsItsChild()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        Process wrapper = _nextWrapper = await StartWrapperThatExitsOnInputAsync();
        (Process game, Process child, string described) = await StartGameWithRunningChildAsync();
        using FakeBridge first = await LaunchAsync(project, game.Id);
        await QuitByItselfAsync(game, wrapper);

        Task<object> restart = _sessions.RestartAsync("server", prepare: false, cancellation);
        // The fake time stands still once the child's kill is seen, until the new run is launched and its bridge has dialled in.
        await AdvanceUntilAsync(() => child.HasExited || _launched.Count >= 2, restart);
        await RegistryHarness.WaitUntilAsync(() => _launched.Count >= 2, restart);
        FakeRunProcess next = _launched.Last();
        using FakeBridge second = await FakeBridge.DialAsync(_listener.Port, next.Token, project, new FakeHello(), cancellation);
        RestartResult result = Assert.IsType<RestartResult>(await restart.WaitAsync(RegistryHarness.HangGuard, cancellation));
        // The restart disposed the replaced run's process, so the harness has nothing left to end of it.
        Assert.True(_launched.TryDequeue(out _));

        Assert.True(result.PreviousAlreadyExited);
        Assert.Contains(described, result.PreviousLeftRunning ?? []);
        Assert.True(child.WaitForExit(0), "the restart returned before the replaced game's child was gone");
    }

    // A restart stops the game and its child outlives the kill, then the new game does not start, so the replaced run stays the
    // session's and its exit is handled after the restart: a listing that finds nothing leaves the survivor remembered.
    [Fact]
    public async Task AFailedRestartKeepsTheSurvivorsTheStopRecorded()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        QuitGame left = await StartGameWithHeldChildAsync();
        using FakeBridge bridge = await LaunchAsync(Project("game"), left.Game.Id);
        GodotSession session = _sessions.Resolve("server");
        int opens = 0;
        // The restart's stop opens what the game left; the exit's handler, after it, finds nothing.
        _sessions.OpenLeftChildren = (gameProcess, listing, logger) =>
            Interlocked.Increment(ref opens) == 1 ? LeftBehind.Open(gameProcess, listing, logger) : new LeftBehind.OpenedChildren([], []);
        _refuseStarts = true;

        Task<object> restart = _sessions.RestartAsync("server", prepare: false, cancellation);
        await QuitAsync(bridge, left.Game, withItsChildren: false);
        await AdvanceUntilOnlyTheHeldChildStaysAsync(left, restart);
        await RegistryHarness.AdvanceUntilDoneAsync(_time, restart, cancellation);
        SessionException refused = await Assert.ThrowsAsync<SessionException>(() => restart);
        await session.ExitHandled.WaitAsync(RegistryHarness.HangGuard, cancellation);

        Assert.Equal(StartRefused, refused.Message);
        Assert.NotNull(session.CurrentRun!.Game);
        Assert.Equal([left.Child.Id], session.LeftStillRunning.Select(leftover => leftover.Id));
    }

    // The server's exit ends the child of a run whose game had already quit.
    [Fact]
    public async Task AtTheServersExitAnExitedGamesChildIsEnded()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Process wrapper = _nextWrapper = await StartWrapperThatExitsOnInputAsync();
        (Process game, Process child, _) = await StartGameWithRunningChildAsync();
        using FakeBridge bridge = await LaunchAsync(Project("game"), game.Id);
        await QuitByItselfAsync(game, wrapper);

        Task<bool> shutdown = _sessions.Resolve("server").ShutdownAsync();
        await AdvanceUntilAsync(() => child.HasExited, shutdown);

        Assert.True(await shutdown.WaitAsync(RegistryHarness.HangGuard, cancellation));
        Assert.True(child.WaitForExit(0), "the exit went on before the game's child was gone");
    }

    // A stop on the folder alone finds no live session once the game and its wrapper have gone: it waits for the child the exit's
    // handler remembered, names it and leaves it running.
    [Fact]
    public async Task AFolderStopAfterTheGameQuitWaitsForItsChildAndDoesNotKillIt()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        Process wrapper = _nextWrapper = await StartWrapperThatExitsOnInputAsync();
        (Process game, Process child, string described) = await StartGameWithRunningChildAsync();
        using FakeBridge bridge = await LaunchAsync(project, game.Id);
        await QuitByItselfAsync(game, wrapper);

        Task<object> stop = _sessions.StopFolderAsync(project, null, cancellation);
        await RegistryHarness.AdvanceUntilDoneAsync(_time, stop, cancellation);
        HostStopResult result = Assert.IsType<HostStopResult>(await stop);

        Assert.False(child.HasExited, "the folder stop ended the game's child");
        Assert.Contains(child.Id, result.GameStillRunning ?? []);
        Assert.Contains(described, result.Warning, StringComparison.Ordinal);
    }

    // The wrapper has gone with the game, and the first stop still gives the child its second, the fake clock standing still: a
    // folder stop finds no live session, and waits for the child the first stop has already remembered.
    [Fact]
    public async Task AFolderStopDuringTheGraceFindsTheLeftover()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        Process wrapper = _nextWrapper = await StartWrapperThatExitsOnInputAsync();
        (Process game, Process child, _) = await StartGameWithRunningChildAsync();
        using FakeBridge bridge = await LaunchAsync(project, game.Id);
        GodotSession session = _sessions.Resolve("server");
        bool foundTheChild = false;
        // The child ends once the folder stop has found it still running, so only a wait for it sees it gone.
        _sessions.OpenStoppedLeftover = (pid, started) =>
        {
            HeldProcess? leftover = RunKill.OpenLeftoverIfStillRunning(pid, started);
            if (leftover is not null && pid == child.Id)
            {
                foundTheChild = true;
                child.Kill();
            }

            return leftover;
        };

        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await QuitAsync(bridge, game, withItsChildren: false);
        await EndWrapperByItsInputAsync(wrapper);
        // The exit's handler waits for the gate the stop holds, so what is remembered here is the stop's.
        await RegistryHarness.WaitUntilAsync(() => session.LeftStillRunning.Count > 0, stop).WaitAsync(RegistryHarness.HangGuard, cancellation);
        object stopped = await _sessions.StopFolderAsync(project, null, cancellation).WaitAsync(RegistryHarness.HangGuard, cancellation);

        Assert.True(foundTheChild, "the folder stop did not find the child");
        Assert.True(child.WaitForExit(0), "the folder stop returned before the leftover was gone");
        HostStopResult result = Assert.IsType<HostStopResult>(stopped);
        Assert.Null(result.GameStillRunning);
        // The first stop may still hold the folder, which the folder stop then says; it has nothing to say of the child.
        Assert.DoesNotContain("The game left ", result.Warning ?? "", StringComparison.Ordinal);
        StopResult first = await stop.WaitAsync(RegistryHarness.HangGuard, cancellation);
        Assert.Null(first.LeftRunning);
    }

    // What an editor left can be the user's own program: the stop waits for it and names it, and leaves it running.
    [Fact]
    public async Task AnEditorsLeftoverIsWaitedForNotKilled()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Process wrapper = _nextWrapper = await StartWrapperThatExitsOnInputAsync();
        (Process editor, Process child, string described) = await StartGameWithRunningChildAsync();
        using FakeBridge bridge = await LaunchEditorAsync(Project("game"), editor.Id);

        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await AnswerAsync(bridge, "editor_unsaved", new JsonObject { ["scenes"] = new JsonArray() });
        await QuitAsync(bridge, editor, withItsChildren: false);
        await EndWrapperByItsInputAsync(wrapper);
        await RegistryHarness.AdvanceUntilDoneAsync(_time, stop, cancellation);
        StopResult result = await stop;

        Assert.False(child.HasExited, "the stop ended the editor's child");
        Assert.False(result.Killed);
        Assert.Contains(described, result.LeftRunning ?? []);
        Assert.Contains(described, result.Warning, StringComparison.Ordinal);
    }

    // The server's exit ends with its editor: what the editor left is not waited for, the fake clock standing still, and runs on.
    [Fact]
    public async Task AnEditorsLeftoverDoesNotHoldTheServersExit()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Process wrapper = _nextWrapper = await StartWrapperThatExitsOnInputAsync();
        (Process editor, Process child, _) = await StartGameWithRunningChildAsync();
        using FakeBridge bridge = await LaunchEditorAsync(Project("game"), editor.Id);

        Task<bool> shutdown = _sessions.Resolve("server").ShutdownAsync();
        await QuitAsync(bridge, editor, withItsChildren: false);
        await EndWrapperByItsInputAsync(wrapper);

        Assert.True(await shutdown.WaitAsync(RegistryHarness.HangGuard, cancellation));
        Assert.False(child.HasExited, "the exit ended the editor's child");
    }

    // The game quits and leaves a child running that goes within the kill wait, its held exit let go once the stop has
    // killed it: the stop returns only once it is gone, and lists it in leftRunning without a warning.
    [Fact]
    public async Task AQuitGameWhoseChildGoesWithinTheKillWaitIsWaitedForAndNotWarned()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        QuitGame left = await StartGameWithHeldChildAsync();
        using FakeBridge bridge = await LaunchAsync(project, left.Game.Id);

        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await QuitAsync(bridge, left.Game, withItsChildren: false);
        await AdvanceUntilOnlyTheHeldChildStaysAsync(left, stop);
        // The child goes now, with the fake time standing still.
        left.Hold.Release();
        StopResult result = await stop.WaitAsync(RegistryHarness.HangGuard, cancellation);

        Assert.True(left.Child.WaitForExit(0), "the stop returned before the game's child was gone");
        Assert.False(result.Killed);
        Assert.Contains(left.Described, result.LeftRunning ?? []);
        Assert.Null(result.Warning);
    }

    // A folder stop that comes while the first stop waits for the quit game's child, the wrapper already killed so the session
    // is no longer live, finds that child as a leftover and waits for it, rather than reporting the folder free.
    [Fact]
    public async Task AFolderStopDuringTheFirstStopsLeftoverWaitWaitsForTheLeftover()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        QuitGame left = await StartGameWithHeldChildAsync();
        using FakeBridge bridge = await LaunchAsync(project, left.Game.Id);

        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await QuitAsync(bridge, left.Game, withItsChildren: false);
        await AdvanceUntilOnlyTheHeldChildStaysAsync(left, stop);
        Task<object> folder = _sessions.StopFolderAsync(project, null, cancellation);
        // The child goes now, with the fake time standing still, so neither wait can run out before it is gone.
        left.Hold.Release();
        object stopped = await folder.WaitAsync(RegistryHarness.HangGuard, cancellation);

        Assert.True(left.Child.WaitForExit(0), "the folder stop returned before the leftover was gone");
        HostStopResult result = Assert.IsType<HostStopResult>(stopped);
        Assert.Null(result.GameStillRunning);
        _ = await stop.WaitAsync(RegistryHarness.HangGuard, cancellation);
    }

    // A second stop that arrives while the first still holds the session's gate, the wrapper not yet exited, waits for the
    // leftover once its own stop ends, rather than reporting the folder free.
    [Fact]
    public async Task AStopArrivingWhileTheFirstHoldsTheGateWaitsForTheLeftover()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        QuitGame left = await StartGameWithHeldChildAsync();
        using FakeBridge bridge = await LaunchAsync(project, left.Game.Id);

        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await QuitAsync(bridge, left.Game, withItsChildren: false);
        // The wrapper still runs, so the session is live and the first stop still holds its gate.
        Task<StopResult> second = _sessions.StopAsync("server", cancellation);
        await AdvanceUntilOnlyTheHeldChildStaysAsync(left, stop);
        await RegistryHarness.AdvanceUntilDoneAsync(_time, stop, cancellation);
        StopResult first = await stop.WaitAsync(RegistryHarness.HangGuard, cancellation);
        await RegistryHarness.AdvanceUntilDoneAsync(_time, second, cancellation);
        StopResult result = await second.WaitAsync(RegistryHarness.HangGuard, cancellation);

        Assert.False(first.Killed);
        Assert.False(left.Child.WaitForExit(0), "the leftover was gone before the second stop's wait ended");
        Assert.True(result.AlreadyExited, "the second stop did not find the run already exited");
        Assert.Contains(left.Child.Id, result.GameStillRunning ?? []);
    }

    // An attach whose bridge connection closed while its game still ran is already stopped when the stop begins: the stop kills
    // and waits for the game it recorded at the attach, and the game is gone when the call returns.
    [Fact]
    public async Task AStopOfAnAttachWhoseBridgeClosedKillsAndWaitsForItsGame()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        Process game = StartGame();
        FakeBridge bridge = await AttachAsync(project, new FakeHello { ProcessId = game.Id });
        bridge.Dispose();
        await RegistryHarness.WaitUntilAsync(() => !_sessions.Resolve("server").IsLive);
        Assert.False(game.HasExited, "the stand-in game ended before the stop");

        Task<object> stop = _sessions.StopFolderAsync(project, "server", cancellation);
        // Once the kill is seen the fake time stands still, so the kill wait cannot run out while Windows ends the game.
        await AdvanceUntilAsync(() => game.HasExited, stop);
        StopResult result = Assert.IsType<StopResult>(await stop.WaitAsync(RegistryHarness.HangGuard, cancellation));

        Assert.True(result.AlreadyExited);
        Assert.Null(result.GameStillRunning);
        Assert.True(game.WaitForExit(0), "the call returned before the attached game was gone");
    }

    // A stop of an attach that was live when the stop began ends it once, with no second wait for its game.
    [Fact]
    public async Task AStopOfALiveAttachedSessionIsNotReWaited()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        Process game = StartGame();
        using FakeBridge bridge = await AttachAsync(project, new FakeHello { ProcessId = game.Id });
        int reopened = 0;
        _sessions.OpenStoppedGame = (pid, started) =>
        {
            Interlocked.Increment(ref reopened);
            return RunKill.OpenIfStillRunning(pid, started);
        };

        // The bridge never answers the stop's ping, so the silent game counts as stuck and is killed at once.
        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        // Once the kill is seen the fake time stands still, so the kill wait cannot run out while Windows ends the game.
        await AdvanceUntilAsync(() => game.HasExited, stop);
        StopResult result = await stop.WaitAsync(RegistryHarness.HangGuard, cancellation);

        Assert.True(result.Killed);
        Assert.Equal(GameKillReason.Silent, result.KillReason);
        Assert.Null(result.GameStillRunning);
        Assert.Null(result.Warning);
        Assert.Equal(0, reopened);
        Assert.True(game.WaitForExit(0), "the stop returned before the attached game was gone");
    }

    // A child the first stop could not open is remembered with the creation time its wait-rights probe read; a later stop that
    // cannot open it again names it, never counts it gone.
    [Fact]
    public async Task ARefusedChildIsNamedByALaterStop()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        (_, Process child, string described) = await StopWithRefusedChildAsync(project);
        _sessions.OpenStoppedLeftover = (_, _) => throw new UnauthorizedAccessException("refused");

        object stopped = await _sessions.StopFolderAsync(project, null, cancellation).WaitAsync(RegistryHarness.HangGuard, cancellation);

        HostStopResult result = Assert.IsType<HostStopResult>(stopped);
        Assert.Contains(child.Id, result.GameStillRunning ?? []);
        Assert.Equal(LeftBehind.DescribeUnopened([described]), result.Warning);
        Assert.False(child.HasExited, "the remembered refused child was ended");
    }

    // The remembered child is opened by a later stop; the child ends during the wait, so it is gone when the wait ends and not
    // reported.
    [Fact]
    public async Task ARefusedChildIsWaitedForByALaterStopThatCanOpenIt()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        (_, Process child, _) = await StopWithRefusedChildAsync(project);
        int opened = 0;
        _sessions.OpenStoppedLeftover = (pid, started) =>
        {
            HeldProcess? leftover = RunKill.OpenLeftoverIfStillRunning(pid, started);
            if (leftover is not null && Interlocked.Increment(ref opened) == 1)
            {
                child.Kill();
            }

            return leftover;
        };

        object stopped = await _sessions.StopFolderAsync(project, null, cancellation).WaitAsync(RegistryHarness.HangGuard, cancellation);

        HostStopResult result = Assert.IsType<HostStopResult>(stopped);
        Assert.Equal(1, opened);
        Assert.Null(result.GameStillRunning);
        Assert.Null(result.Warning);
        Assert.True(child.WaitForExit(0), "the call returned before the child was gone");
    }

    // A remembered child with no creation time is never opened; a later stop names it only while the process list gives its pid
    // its image, and counts it gone when the list gives no name or another program's.
    [Fact]
    public async Task ARefusedChildWithNoCreationTimeIsNamedOnlyWhileItsNameIsListed()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe and ping.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        (_, Process child, string described) = await StopWithRefusedChildAsync(project, withCreationTime: false);
        _sessions.OpenStoppedLeftover = (_, _) => throw new InvalidOperationException("a leftover without a creation time was opened");
        _sessions.NameOfListedProcess = _ => "ping";

        object stopped = await _sessions.StopFolderAsync(project, null, cancellation).WaitAsync(RegistryHarness.HangGuard, cancellation);

        HostStopResult named = Assert.IsType<HostStopResult>(stopped);
        Assert.Contains(child.Id, named.GameStillRunning ?? []);
        Assert.Equal(LeftBehind.DescribeUnopened([described]), named.Warning);
        Assert.False(child.HasExited, "the refused child was ended");

        _sessions.NameOfListedProcess = _ => null;
        SessionException noName = await Assert.ThrowsAsync<SessionException>(() =>
            _sessions.StopFolderAsync(project, null, cancellation).WaitAsync(RegistryHarness.HangGuard, cancellation)
        );
        Assert.Equal($"No Godot session or warm headless host runs in {project}.", noName.Message);

        _sessions.NameOfListedProcess = _ => "svchost";
        SessionException otherName = await Assert.ThrowsAsync<SessionException>(() =>
            _sessions.StopFolderAsync(project, null, cancellation).WaitAsync(RegistryHarness.HangGuard, cancellation)
        );
        Assert.Equal($"No Godot session or warm headless host runs in {project}.", otherName.Message);
    }

    [Fact]
    public void ALeftoverStillRunningAndOneUnopenedAreNamedInThatOrder()
    {
        LeftBehind.ListedProcess stillRunning = new(1, 10, "a.exe");
        LeftBehind.ListedProcess unopened = new(2, 10, "b.exe");
        KilledGamesWait waited = new([1], Warning: null) { After = "5 s of load-adjusted time" };

        string? warning = GodotSession.DescribeLeftBehind([stillRunning, unopened], waited, [unopened]);

        Assert.Equal(
            "The game left a.exe (pid 1) running, and it was still running after 5 s of load-adjusted time; "
                + "its project folder stays in use until it is gone. "
                + "The game left b.exe (pid 2) running, which the stop could not open to wait for; it may keep its project folder in use.",
            warning
        );
    }

    // The game's hello names a pid the server cannot open, so the run holds no handle on the game: the silent game's stop kills
    // the wrapper alone and says the game itself was not waited for.
    [Fact]
    public async Task AStopOfARunWithNoGameHandleNamesTheUnwaitedGame()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        using FakeBridge bridge = await LaunchAsync(project, NoProcessId);
        FakeRunProcess run = _launched.First();
        Assert.Null(_sessions.Resolve("server").CurrentRun!.Game);

        // The bridge never answers the stop's ping, so the game counts as silent and is killed at once.
        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await AdvanceUntilAsync(() => run.Process.HasExited, stop);
        StopResult result = await stop.WaitAsync(RegistryHarness.HangGuard, cancellation);

        Assert.True(result.Killed);
        Assert.Equal(NoHandleWarning(NoProcessId), result.Warning);
    }

    // With no handle on the game, the stop watches the console wrapper, which exits by itself only once the game has quit and
    // left nothing running: the game is gone, so there is nothing to warn of.
    [Fact]
    public async Task ACleanQuitOfARunWithNoGameHandleAddsNoNoHandleWarning()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in processes are cmd.exe.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        Process wrapper = await StartWrapperThatExitsOnInputAsync();
        _nextWrapper = wrapper;
        using FakeBridge bridge = await LaunchAsync(project, NoProcessId);

        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await AnswerAsync(bridge, "ping", new JsonObject { ["pong"] = true });
        await AnswerAsync(bridge, "shutdown", []);
        await wrapper.StandardInput.WriteLineAsync("exit".AsMemory(), cancellation);
        StopResult result = await stop.WaitAsync(RegistryHarness.HangGuard, cancellation);

        Assert.False(result.Killed);
        Assert.Equal(WrapperOwnExitCode, result.ExitCode);
        Assert.Null(result.Warning);
    }

    [Fact]
    public async Task AStopOfARunWithAGameHandleAddsNoNoHandleWarning()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        Process game = StartGame();
        using FakeBridge bridge = await LaunchAsync(project, game.Id);
        FakeRunProcess run = _launched.First();
        Assert.NotNull(_sessions.Resolve("server").CurrentRun!.Game);

        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await AdvanceUntilAsync(() => run.Process.HasExited && game.HasExited, stop);
        StopResult result = await stop.WaitAsync(RegistryHarness.HangGuard, cancellation);

        Assert.True(result.Killed);
        Assert.Null(result.Warning);
    }

    // restart_project ends the replaced run the way stop_project does, so its warning names the game it could not wait for.
    [Fact]
    public async Task ARestartWithNoGameHandleWarnsForTheReplacedGame()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string project = Project("game");
        using FakeBridge first = await LaunchAsync(project, NoProcessId);
        FakeRunProcess replaced = _launched.First();

        Task<object> restart = _sessions.RestartAsync("server", prepare: false, cancellation);
        // The replaced game is silent, so the fake time runs until it is killed; then it stands still until the new run is launched.
        await AdvanceUntilAsync(() => replaced.Process.HasExited, restart);
        await RegistryHarness.WaitUntilAsync(() => _launched.Count >= 2, restart);

        FakeRunProcess next = _launched.Last();
        using FakeBridge second = await FakeBridge.DialAsync(_listener.Port, next.Token, project, new FakeHello(), cancellation);
        RestartResult result = Assert.IsType<RestartResult>(await restart.WaitAsync(RegistryHarness.HangGuard, cancellation));
        // The restart killed the replaced run and disposed its process, so the harness has nothing left to end of it.
        Assert.True(_launched.TryDequeue(out _));

        Assert.Equal(NoHandleWarning(NoProcessId), result.Warning);
    }

    private static string NoHandleWarning(int pid) =>
        $"The game's process (pid {pid}) could not be opened when the run started, so the stop could not wait for it; "
        + "it may still be running and holding the project folder.";

    /// <summary>
    /// A stand-in game, cmd.exe, with a ping as its child, returned once the ping has printed its first line, so it is running and
    /// not merely listed; the child is returned with its handle and as leftRunning names it. Both end with the test.
    /// </summary>
    private async Task<(Process Game, Process Child, string Described)> StartGameWithRunningChildAsync()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Process game = Process.Start(
            new ProcessStartInfo("cmd.exe", "/d /c ping -n 600 127.0.0.1")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
            }
        )!;
        _games.Add(game);
        string? line;
        do
        {
            line = await game.StandardOutput.ReadLineAsync(cancellation).AsTask().WaitAsync(RegistryHarness.HangGuard, cancellation);
        } while (line is { Length: 0 });

        Assert.NotNull(line);
        // The ping writes into the pipe this process holds; the rest is read so it never blocks on a full one.
        _ = game.StandardOutput.BaseStream.CopyToAsync(Stream.Null, cancellation);
        LeftBehind.ListedProcess listed = Assert.Single(
            LeftBehind.FindProcesses(game, NullLogger.Instance),
            process => process.Name.Equals("PING.EXE", StringComparison.OrdinalIgnoreCase)
        );
        var child = Process.GetProcessById(listed.Id);
        // Reading Handle keeps the handle on the object, so every later kill and wait of the child is of this process, not its pid.
        _ = child.Handle;
        _games.Add(child);
        return (game, child, LeftBehind.Describe(listed));
    }

    /// <summary>
    /// A stand-in game with a ping as its child, as <see cref="StartGameWithRunningChildAsync"/> starts it, the ping's exit held,
    /// so a killed ping stays not gone until the test lets it go; the hold ends with the test.
    /// </summary>
    private async Task<QuitGame> StartGameWithHeldChildAsync()
    {
        (Process game, Process child, string described) = await StartGameWithRunningChildAsync();
        List<Process> others = [];
        foreach (LeftBehind.ListedProcess listed in LeftBehind.FindProcesses(game, NullLogger.Instance).Where(process => process.Id != child.Id))
        {
            var other = Process.GetProcessById(listed.Id);
            _ = other.Handle;
            _games.Add(other);
            others.Add(other);
        }

        ExitHold hold = await ExitHold.AttachAsync(child, RegistryHarness.HangGuard);
        _holds.Add(hold);
        return new QuitGame(game, child, described, hold, others);
    }

    /// <summary>
    /// Advances the fake time until <paramref name="stop"/> has killed the held child of <paramref name="left"/>, then lets it stand
    /// still until the run's wrapper and the game's other children are really gone: a kill wait run out after this ends with the
    /// held child alone still running.
    /// </summary>
    private async Task AdvanceUntilOnlyTheHeldChildStaysAsync(QuitGame left, Task stop)
    {
        // The kill sets the exit code at once, while the hold keeps the child from being gone.
        await AdvanceUntilAsync(() => left.Child.HasExited, stop);
        Assert.True(await ProcessExit.WaitUntilGoneAsync(_launched.First().Process, RegistryHarness.HangGuard), "the wrapper was not gone");
        foreach (Process other in left.Others)
        {
            Assert.True(await ProcessExit.WaitUntilGoneAsync(other, RegistryHarness.HangGuard), $"the game's child {other.Id} was not gone");
        }
    }

    /// <summary>
    /// Ends <paramref name="game"/> alone, as one that quits or crashes by itself, then its console wrapper by its input, and waits
    /// for both to be gone and for the run's exit to be handled.
    /// </summary>
    private async Task QuitByItselfAsync(Process game, Process wrapper)
    {
        game.Kill();
        Assert.True(await ProcessExit.WaitUntilGoneAsync(game, RegistryHarness.HangGuard), "the quitting game was not gone");
        await EndWrapperByItsInputAsync(wrapper);
        await _sessions.Resolve("server").ExitHandled.WaitAsync(RegistryHarness.HangGuard, TestContext.Current.CancellationToken);
    }

    /// <summary>Lets a wrapper stand-in of <see cref="StartWrapperThatExitsOnInputAsync"/> exit by itself, and waits for it to be gone.</summary>
    private static async Task EndWrapperByItsInputAsync(Process wrapper)
    {
        await wrapper.StandardInput.WriteLineAsync("exit".AsMemory(), TestContext.Current.CancellationToken);
        Assert.True(await ProcessExit.WaitUntilGoneAsync(wrapper, RegistryHarness.HangGuard), "the wrapper was not gone");
    }

    /// <summary>
    /// Advances the fake time 100 ms at a time, pausing 5 ms of real time after each, until <paramref name="seen"/> holds, such as a
    /// kill seen through the killed process's own handle; then the fake time stands still, so no fake deadline runs out while a
    /// real process is torn down. Fails when <paramref name="running"/> ends first, or at the hang guard.
    /// </summary>
    private async Task AdvanceUntilAsync(Func<bool> seen, Task running)
    {
        DateTime guard = DateTime.UtcNow + RegistryHarness.HangGuard;
        while (!seen())
        {
            if (running.IsCompleted)
            {
                await running;
                // Read again: what the test waits for may have come just before the call ended.
                Assert.True(seen(), "the call ended before what the test waited for was seen");
                return;
            }

            Assert.True(DateTime.UtcNow < guard, $"what the test waited for was not seen within its {RegistryHarness.HangGuard} hang guard");
            _time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>
    /// Advances the fake clock 100 ms at a time, pausing 5 ms of real time after each, until <paramref name="seen"/> holds, and
    /// fails as hung once <paramref name="within"/> of the clock's own time has passed: a wait on the load clock ends on that
    /// clock, so the bound is the clock's time, never the machine's.
    /// </summary>
    private async Task AdvanceUntilWithinAsync(Func<bool> seen, TimeSpan within)
    {
        DateTimeOffset deadline = _time.GetUtcNow() + within;
        while (!seen())
        {
            Assert.True(_time.GetUtcNow() < deadline, $"what the test waited for was not seen within {within.TotalSeconds:0} s of the clock's time");
            _time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>A stand-in console wrapper that exits by itself, with <see cref="WrapperOwnExitCode"/>, once a line reaches its input.</summary>
    private static async Task<Process> StartWrapperThatExitsOnInputAsync()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Process wrapper = Process.Start(
            new ProcessStartInfo("cmd.exe", $"/d /c echo ready& set /p line=& exit {WrapperOwnExitCode}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
            }
        )!;
        try
        {
            Assert.Equal(
                "ready",
                await wrapper.StandardOutput.ReadLineAsync(cancellation).AsTask().WaitAsync(RegistryHarness.HangGuard, cancellation)
            );
            return wrapper;
        }
        catch
        {
            RegistryHarness.EndStandInGame(wrapper);
            throw;
        }
    }

    /// <summary>
    /// Launches a run named server whose bridge's hello carries <paramref name="gameProcessId"/>; returns the bridge, which the
    /// caller disposes.
    /// </summary>
    private async Task<FakeBridge> LaunchAsync(string project, int? gameProcessId)
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Task<LaunchResult> launch = _sessions.LaunchAsync(Request(project), "server", cancellation);
        await RegistryHarness.WaitUntilAsync(() => !_launched.IsEmpty, launch);
        FakeRunProcess run = _launched.First();
        FakeBridge bridge = await FakeBridge.DialAsync(_listener.Port, run.Token, project, new FakeHello { ProcessId = gameProcessId }, cancellation);
        try
        {
            _ = await launch.WaitAsync(RegistryHarness.HangGuard, cancellation);
            return bridge;
        }
        catch
        {
            bridge.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Launches an editor session named server whose bridge's hello says it runs in the editor and carries
    /// <paramref name="editorProcessId"/>; returns the bridge, which the caller disposes.
    /// </summary>
    private async Task<FakeBridge> LaunchEditorAsync(string project, int editorProcessId)
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Task<LaunchResult> launch = _sessions.LaunchEditorAsync(Request(project), "server", cancellation);
        await RegistryHarness.WaitUntilAsync(() => !_launched.IsEmpty, launch);
        TcpClient client = new();
        await client.ConnectAsync(IPAddress.Loopback, _listener.Port, cancellation);
        JsonObject hello = new()
        {
            ["type"] = "hello",
            ["token"] = _launched.First().Token,
            ["projectPath"] = project,
            ["kind"] = "editor",
            ["pid"] = editorProcessId,
        };
        await client.GetStream().WriteAsync(FrameCodec.EncodeJson(hello), cancellation);
        FakeBridge bridge = new(client);
        try
        {
            _ = await launch.WaitAsync(RegistryHarness.HangGuard, cancellation);
            return bridge;
        }
        catch
        {
            bridge.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Attaches the session "server" to a fake game whose hello carries <paramref name="hello"/>'s pid and window handle, the
    /// game dialling in with the attach file's token; returns the bridge, which the caller disposes.
    /// </summary>
    private async Task<FakeBridge> AttachAsync(string project, FakeHello hello)
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string attachFile = AttachFile.PathIn(project);
        Task<AttachResult> attach = _sessions.AttachAsync(
            new AttachRequest(project, "server", RegistryHarness.LongWait, false, false, null),
            cancellation
        );
        await RegistryHarness.WaitUntilAsync(() => File.Exists(attachFile), attach);
        string token = JsonNode.Parse(File.ReadAllText(attachFile))!["token"]!.GetValue<string>();
        FakeBridge bridge = await FakeBridge.DialAsync(_listener.Port, token, project, hello, cancellation);
        try
        {
            _ = await attach.WaitAsync(RegistryHarness.HangGuard, cancellation);
            return bridge;
        }
        catch
        {
            bridge.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Sets three of the four processors busy with other work, and lets the clock publish it, so a second of wall time is a
    /// quarter of a second of load-adjusted time from now on.
    /// </summary>
    private async Task MakeMachineBusyAsync()
    {
        // A deadline starts the clock's sampling, if nothing has yet.
        _clock.Start(TimeSpan.Zero).Dispose();
        _machine.SetLoad(busyShare: 0.75, ownCores: 0);
        await AdvanceAsync(TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(100));
    }

    /// <summary>
    /// Advances the fake time by <paramref name="total"/>, a <paramref name="step"/> at a time, pausing 5 ms of real time after each.
    /// </summary>
    private async Task AdvanceAsync(TimeSpan total, TimeSpan step)
    {
        for (TimeSpan passed = TimeSpan.Zero; passed < total; passed += step)
        {
            _time.Advance(step);
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>
    /// Answers the stop's ping and its shutdown as a game that quits does, then ends the game, with what it started or alone,
    /// and waits for it to be gone.
    /// </summary>
    private static async Task QuitAsync(FakeBridge bridge, Process game, bool withItsChildren)
    {
        await AnswerAsync(bridge, "ping", new JsonObject { ["pong"] = true });
        await AnswerAsync(bridge, "shutdown", []);
        game.Kill(entireProcessTree: withItsChildren);
        Assert.True(await ProcessExit.WaitUntilGoneAsync(game, RegistryHarness.HangGuard), "the quitting game was not gone");
    }

    /// <summary>Answers the next request for <paramref name="command"/> with <paramref name="result"/>, leaving those before it unanswered.</summary>
    private static async Task AnswerAsync(FakeBridge bridge, string command, JsonObject result)
    {
        JsonObject request = await NextRequestAsync(bridge, command);
        await bridge.ReplyAsync(request, result, TestContext.Current.CancellationToken);
    }

    /// <summary>Reads the next request for <paramref name="command"/>, leaving it and those before it unanswered.</summary>
    private static async Task<JsonObject> NextRequestAsync(FakeBridge bridge, string command)
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        while (true)
        {
            JsonObject request = await bridge.ReadRequestAsync(cancellation).WaitAsync(RegistryHarness.HangGuard, cancellation);
            if (request["command"]?.GetValue<string>() == command)
            {
                return request;
            }
        }
    }

    /// <summary>The product's own open of a stopped game, which lets the game's held exit go on once the game is opened.</summary>
    private static HeldProcess? ReleasedOnceOpened(int pid, DateTime started, ExitHold hold)
    {
        HeldProcess? opened = RunKill.OpenIfStillRunning(pid, started);
        hold.Release();
        return opened;
    }

    /// <summary>
    /// Launches a run named server whose game is a stand-in with its exit held; returns the game, its hold, which ends with the
    /// test, and the bridge, which the caller disposes.
    /// </summary>
    private async Task<(Process Game, ExitHold Hold, FakeBridge Bridge)> LaunchWithTheGameHeldAsync(string project)
    {
        Process game = StartGame();
        ExitHold hold = await ExitHold.AttachAsync(game, RegistryHarness.HangGuard);
        _holds.Add(hold);
        return (game, hold, await LaunchAsync(project, game.Id));
    }

    /// <summary>
    /// Launches a run named server whose game is a stand-in with its exit held, then stops it: the silent game is killed and is
    /// still running when the stop's kill wait ends, as the stop's warning says.
    /// </summary>
    private async Task<(Process Game, ExitHold Hold)> StopWithTheGameHeldAsync(string project)
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        (Process game, ExitHold hold, FakeBridge bridge) = await LaunchWithTheGameHeldAsync(project);
        using FakeBridge _ = bridge;

        // The bridge never answers the stop's ping, so the game counts as silent and is killed at once.
        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await RegistryHarness.AdvanceUntilDoneAsync(_time, stop, cancellation);
        StopResult stopped = await stop;

        Assert.True(stopped.Killed);
        Assert.EndsWith(StillUsesTheFolder, stopped.Warning, StringComparison.Ordinal);
        Assert.False(game.WaitForExit(0));
        return (game, hold);
    }

    /// <summary>
    /// Launches a run named server whose game quits leaving a ping child the first stop's open is refused for, with
    /// <paramref name="withCreationTime"/> true (the creation time its wait-rights probe read) or null, then stops it. Returns the
    /// game, the child and the child as leftRunning names it.
    /// </summary>
    private async Task<(Process Game, Process Child, string Described)> StopWithRefusedChildAsync(string project, bool withCreationTime = true)
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        (Process game, Process child, string described) = await StartGameWithRunningChildAsync();
        using FakeBridge bridge = await LaunchAsync(project, game.Id);
        FakeRunProcess run = _launched.First();
        DateTime? created = withCreationTime ? child.StartTime : null;
        List<LeftBehind.ListedProcess>? unopened = null;
        _sessions.OpenLeftChildren = (gameProcess, listing, logger) =>
        {
            LeftBehind.OpenedChildren opened = OpenRefusingThePing(gameProcess, listing, logger, created);
            unopened = [.. opened.Unopened];
            return opened;
        };

        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await QuitAsync(bridge, game, withItsChildren: false);
        await AdvanceUntilAsync(() => run.Process.HasExited, stop);
        Assert.True(await ProcessExit.WaitUntilGoneAsync(run.Process, RegistryHarness.HangGuard), "the killed wrapper was not gone");
        await RegistryHarness.AdvanceUntilDoneAsync(_time, stop, cancellation);
        StopResult stopped = await stop.WaitAsync(RegistryHarness.HangGuard, cancellation);

        LeftBehind.ListedProcess ping = Assert.Single(unopened ?? []);
        Assert.Equal(child.Id, ping.Id);
        Assert.Equal(created, ping.Created);
        Assert.False(child.HasExited, "the first stop killed the refused child");
        Assert.Contains(described, stopped.LeftRunning ?? []);
        return (game, child, described);
    }

    /// <summary>
    /// Opens the children of <paramref name="listing"/> as Windows does when it refuses the ping, whose wait-rights probe read
    /// <paramref name="created"/>; every other child counts as gone.
    /// </summary>
    private static LeftBehind.OpenedChildren OpenRefusingThePing(Process game, LeftBehind.ChildListing listing, ILogger logger, DateTime? created) =>
        LeftBehind.Open(
            game,
            listing,
            logger,
            (entry, _, _) =>
                entry.Name.Equals("PING.EXE", StringComparison.OrdinalIgnoreCase)
                    ? new LeftBehind.ChildOpen(null, Refused: true, Created: created)
                    : new LeftBehind.ChildOpen(null, Refused: false)
        );

    /// <summary>
    /// Launches a run named server whose game quits leaving a child whose exit is held, then stops it, as
    /// <see cref="AQuitGameWhoseChildStaysPastTheKillWaitIsNamedInTheWarning"/> does: the killed child is still not gone when the
    /// stop's kill wait ends, as the stop's warning says.
    /// </summary>
    private async Task<QuitGame> StopWithAChildLeftRunningAsync(string project)
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        QuitGame left = await StartGameWithHeldChildAsync();
        using FakeBridge bridge = await LaunchAsync(project, left.Game.Id);

        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await QuitAsync(bridge, left.Game, withItsChildren: false);
        await AdvanceUntilOnlyTheHeldChildStaysAsync(left, stop);
        await RegistryHarness.AdvanceUntilDoneAsync(_time, stop, cancellation);
        StopResult stopped = await stop;

        Assert.False(left.Child.WaitForExit(0), "the game's child was gone before the stop's kill wait ended");
        Assert.StartsWith("The game left ", stopped.Warning, StringComparison.Ordinal);
        return left;
    }

    /// <summary>
    /// Stops the run named server, whose game is silent and has no handle: the stop kills the wrapper alone, and
    /// <paramref name="game"/>, the stand-in no run started, keeps running.
    /// </summary>
    private async Task StopTheSilentGameAsync(Process? game)
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        FakeRunProcess run = _launched.First();
        // The bridge never answers the stop's ping, so the game counts as silent and is killed at once.
        Task<StopResult> stop = _sessions.StopAsync("server", cancellation);
        await AdvanceUntilAsync(() => run.Process.HasExited, stop);
        StopResult stopped = await stop.WaitAsync(RegistryHarness.HangGuard, cancellation);

        Assert.True(stopped.Killed);
        Assert.False(game?.WaitForExit(0) ?? false, "the first stop ended the stand-in game");
    }

    private Process StartGame()
    {
        Process game = RegistryHarness.StartStandInGame();
        _games.Add(game);
        return game;
    }

    /// <summary>
    /// The run's process factory: a fake over a real child process, the one a test set as the next wrapper or else a stand-in,
    /// its start info kept for the bridge's token; it throws while the test refuses starts.
    /// </summary>
    private FakeRunProcess Launch(ProcessStartInfo startInfo, bool _)
    {
        if (_refuseStarts)
        {
            throw new SessionException(StartRefused);
        }

        var run = new FakeRunProcess(startInfo, Interlocked.Exchange(ref _nextWrapper, null) ?? RegistryHarness.StartStandInGame());
        _launched.Enqueue(run);
        return run;
    }

    /// <summary>The owners list opened alone, as another server's release holds it: the session's own release waits until it is closed.</summary>
    private FileStream HoldOwnersList() => new(_temp.Combine(OwnersList), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    private string Project(string folder)
    {
        string projectDir = _temp.Combine(folder);
        Directory.CreateDirectory(projectDir);
        File.WriteAllText(Path.Combine(projectDir, "project.godot"), "config_version=5\n");
        return ProjectPaths.Normalise(projectDir);
    }

    private static LaunchRequest Request(string project) => new(project, null, [], [], Quiet: false, ShutOutRealGamepads: false, Prepare: false);

    /// <summary>
    /// A stand-in game that quits and leaves children: the ping whose exit <paramref name="Hold"/> holds, as leftRunning names it
    /// in <paramref name="Described"/>, and the others, its console host, which nothing holds.
    /// </summary>
    private sealed record QuitGame(Process Game, Process Child, string Described, ExitHold Hold, IReadOnlyList<Process> Others);

    /// <summary>
    /// The lines written to it, readable while other threads still write: a parallel test may hold it as its stderr for a moment
    /// after the test that set it has put the real one back.
    /// </summary>
    private sealed class ErrorLines : TextWriter
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public IEnumerable<string> Lines => _lines;

        public override Encoding Encoding => Encoding.UTF8;

        public override void WriteLine(string? value) => _lines.Enqueue(value ?? "");
    }

    /// <summary>
    /// A fake run process: a real started child process standing in for the console wrapper, so the run has a pid and an exit;
    /// its output is never fed, and ends when the child exits.
    /// </summary>
    private sealed class FakeRunProcess : IRunProcess, IDisposable
    {
        private Action? _ended;
        private int _endedOnce;

        public FakeRunProcess(ProcessStartInfo startInfo, Process process)
        {
            StartInfo = startInfo;
            Process = process;
            Process.EnableRaisingEvents = true;
            // As a killed run's streams end and call the handler's `ended`, which closes its output file.
            Process.Exited += (_, _) => EndOutput();
        }

        public ProcessStartInfo StartInfo { get; }

        public Process Process { get; }

        /// <summary>The token the run's bridge must prove itself with.</summary>
        public string Token => StartInfo.Environment[GodotCommandLine.TokenVariable]!;

        /// <summary>Called from a handler of the exit subscribed at the start, so after the run's own, while the event is raised.</summary>
        public Action? AfterExitHandlers { get; set; }

        public void Start() =>
            // The child is already running; the run only needs its pid and its exit.
            Process.Exited += (_, _) => AfterExitHandlers?.Invoke();

        public void BeginRead(Action<string> stdout, Action<string> stderr, Action ended) => _ended = ended;

        public void CancelRead()
        {
            // No line is ever fed, so there is nothing to stop passing on.
        }

        /// <summary>Kills the child, waits for it to be gone on the hang guard alone, and lets the run's output end.</summary>
        public async Task EndAsync(CancellationToken cancellationToken)
        {
            if (!Process.HasExited)
            {
                Process.Kill(entireProcessTree: true);
            }

            await Process.WaitForExitAsync(cancellationToken).WaitAsync(RegistryHarness.HangGuard, cancellationToken);
            EndOutput();
        }

        public void Dispose() => Process.Dispose();

        private void EndOutput()
        {
            if (Interlocked.Increment(ref _endedOnce) == 1)
            {
                _ended?.Invoke();
            }
        }
    }
}
