using System.ComponentModel;
using System.Diagnostics;
using GodotMcp.Server.Session;
using GodotMcp.Server.Wire;
using GodotMcp.TestSupport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GodotMcp.IntegrationTests.Fixtures;

/// <summary>
/// A <see cref="SessionRegistry"/> on its own listener. Disposing it detaches every attached session and stops every live
/// run the way stop_project does (quit, then kill after the grace), then kills and waits for each game's own process, so
/// the probe's folder can be deleted after it.
/// </summary>
internal sealed class SessionHarness : IAsyncDisposable
{
    /// <summary>A guard a passing run never reaches: how long a killed game gets to let go of its project folder.</summary>
    private static readonly TimeSpan HangGuard = TimeSpan.FromMinutes(2);

    // The listener's clock, wall time, unless the harness keeps the production graces, which count on LoadClock.Shared as the
    // server's own do. On wall time the ceiling texts the timing-lane tests assert do not change under another build's load; the
    // unit tests cover the load on fakes. The bounds a starved game must not be held to are named where they are set below: a
    // launch's handshake and an attach's wait run load-adjusted, and the warm host's request floor, a stop's silence wait and
    // its graces are hang guards. The harness disposes this clock and never the shared one, which the whole process uses.
    private readonly LoadClock _wallClock = new(TimeProvider.System, new NoLoadSource());

    // The listener's log goes to stderr, as the server's own does, so a group's log keeps what the listener refused and
    // why: a hello that matched no waiting session among them.
    private readonly ILoggerFactory _logging = LoggerFactory.Create(builder =>
        builder.SetMinimumLevel(LogLevel.Information).AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace)
    );

    // The machine-wide override-folders list is the harness's own, never the shared one a user's servers also use.
    private readonly TempDirectory _temp = new();
    private readonly BridgeListener _listener;
    private readonly CancellationTokenSource _stopRestoring = new();
    private readonly Task _restoring = Task.CompletedTask;

    /// <summary>The hang guard a scratch scene's walk is floored to, and a scratch until's guard unless a test gives one.</summary>
    private static readonly TimeSpan ScratchHangGuard = TimeSpan.FromMinutes(10);

    public SessionHarness()
        : this(launchesUnfocused: false, productionGraces: false) { }

    /// <param name="launchesUnfocused">
    /// Whether its sessions that are not quiet have their windows created unfocused and shown minimized
    /// (<see cref="SessionRegistry.LaunchesUnfocused"/>); the harness then restores each behind the user's windows.
    /// </param>
    /// <param name="productionGraces">
    /// Whether a stop keeps the server's own exit and teardown graces, counted on the server's load-adjusted clock
    /// (<see cref="LoadClock.Shared"/>), for the tests of the grace kill itself; else each is a hang guard in minutes and the
    /// registry's clock is wall time.
    /// </param>
    /// <param name="scratchUntilGuard">
    /// A scratch until's hang guard (<see cref="SessionRegistry.ScratchUntilGuard"/>), for the tests of an until that never
    /// holds; null gives the harness's 10 min one.
    /// </param>
    /// <param name="silenceWait">
    /// The time a stop's ping gives the game to answer, by its session's name (<see cref="SessionRegistry.SilenceWait"/>), on the
    /// harness's registry clock, for the tests of a stuck game's kill; null gives every session a 1 min hang guard, with
    /// <paramref name="productionGraces"/> too.
    /// </param>
    public SessionHarness(
        bool launchesUnfocused,
        bool productionGraces,
        TimeSpan? scratchUntilGuard = null,
        Func<string, TimeSpan>? silenceWait = null
    )
    {
        _listener = new(_logging.CreateLogger<BridgeListener>()) { Clock = productionGraces ? LoadClock.Shared : _wallClock };
        Sessions = new SessionRegistry(_listener, NullLogger<GodotSession>.Instance)
        {
            LaunchClock = LoadClock.Shared,
            // A hang guard in minutes, not a bound a launch must beat: the gate starts the test host, the wrapper and Godot's
            // early boot at BelowNormal, and a Normal-priority load on every core stops them before they dial. Its backstop is
            // 600 s of wall time, under the xUnit hang guard a test that launches a game carries (TestTimeouts.OwnLaunchMs).
            HandshakeTimeout = TimeSpan.FromMinutes(2),
            // A hang guard in minutes, not a bound a starved warm headless host must beat: the gate starts Godot at BelowNormal
            // and the listener's clock is wall time. It is under the xUnit hang guard of a test that starts a host
            // (TestTimeouts.OwnLaunchMs).
            HeadlessCeilingFloor = TimeSpan.FromMinutes(10),
            // A hang guard in minutes, not a bound a starved scratch game must beat: each call, marker wait, pace wait and
            // derived ceiling of a scene's walk runs on the listener's clock, which is wall time here. A test that needs a
            // scene killed at its ceiling gives the scene one (options.ceilings), which is never floored. It is under the xUnit
            // hang guard of a test that plays a scene (TestTimeouts.OwnLaunchMs).
            ScratchBoundFloor = ScratchHangGuard,
            // A hang guard in minutes, not a bound a starved scratch game's until must beat. The floor above floors only the
            // server's release of an until's wait, never the guard, so the bridge's game-time limit stays 5 times the guard in
            // game time. A test of an until that never holds gives a guard of seconds: the bridge then ends the wait in game
            // time while the server's release waits on the floor. It is under the xUnit hang guard of a test that plays a scene
            // (TestTimeouts.OwnLaunchMs).
            ScratchUntilGuard = scratchUntilGuard ?? ScratchHangGuard,
            // One retry of a start whose Godot crashed at boot with 0xC06D007F, in the race between Godot's GetProcAddress import
            // hook and dinput8's delay-load, before it was sent anything (production's default too); any other early exit fails.
            RetryBootCrashOnce = true,
            // Hang guards in minutes, not bounds a starved game must beat to quit cleanly: the gate starts Godot at BelowNormal
            // and the listener's clock is wall time, and a stop's kill turns a run red. They are under the xUnit hang guard a
            // test that launches a game carries (TestTimeouts.OwnLaunchMs).
            ExitGrace = productionGraces ? SessionRegistry.DefaultExitGrace : TimeSpan.FromMinutes(1),
            TeardownGrace = productionGraces ? SessionRegistry.DefaultTeardownGrace : TimeSpan.FromMinutes(1),
            // A hang guard in minutes, not a bound a starved game must beat to answer a stop's ping: a game judged silent is killed.
            // It is under the xUnit hang guard a test that launches a game carries (TestTimeouts.OwnLaunchMs).
            SilenceWait = silenceWait ?? (_ => TimeSpan.FromMinutes(1)),
            LaunchesUnfocused = launchesUnfocused,
            // A test run records its folders in the harness's own list, leaving the user's list untouched.
            OverrideFolders = new OverrideFolders(_temp.Combine("override-folders.txt"), Console.Error),
        };
        if (launchesUnfocused)
        {
            _restoring = Task.Run(() => RestoreBehindAsync(_stopRestoring.Token));
        }
    }

    public SessionRegistry Sessions { get; }

    /// <summary>
    /// Fails at once when the restore loop has failed, with its exception inside: a wait on a launched window calls it on
    /// every poll, so a broken restore fails the test with its cause rather than at the wait's hang guard.
    /// </summary>
    /// <exception cref="InvalidOperationException">The restore loop failed.</exception>
    public void ThrowIfRestoreFailed()
    {
        if (_restoring.Exception?.InnerException is Exception fault)
        {
            throw new InvalidOperationException($"the harness's restore loop failed: {fault.Message}", fault);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stopRestoring.CancelAsync();
        try
        {
            // A restore loop that failed is rethrown here, after the games, the registry and the listener are cleaned up.
            await _restoring;
        }
        finally
        {
            _stopRestoring.Dispose();
            try
            {
                await StopAllAsync();
            }
            finally
            {
                // The list is deleted only once the registry and every game that holds it are done.
                _temp.Dispose();
            }
        }
    }

    /// <summary>
    /// Detaches every attached session, stops every live run, kills and waits for every game, and disposes the registry and listener.
    /// </summary>
    private async Task StopAllAsync()
    {
        // A bare kill does not wait: Windows sets a process's exit code before it closes the process's handles, its current
        // directory among them, so a game's folder stays held a few tens of ms past the exit. Every game's own process is
        // opened before the stop loop and killed and waited for after it; opening the handles first keeps a pid the stop
        // frees from being reused by another process before the kill.
        List<Process> games = OpenGames();
        foreach (SessionInfo session in Sessions.List(includeStopped: true))
        {
            if (session.Kind == "attach")
            {
                await Sessions.DetachAsync(session.Name, CancellationToken.None);
            }
            else if (session.Live)
            {
                // An editor a test left with unsaved scenes would refuse the stop; nothing it holds is kept.
                await Sessions.StopAsync(session.Name, discard: session.Kind == "editor", CancellationToken.None);
            }
        }

        foreach (Process game in games)
        {
            await KillAsync(game);
        }

        Sessions.Dispose();
        _listener.Dispose();
        _logging.Dispose();
        _wallClock.Dispose();
    }

    /// <summary>
    /// Every 20 ms until stopped, finds each live session's game through its run's process and restores its main window
    /// shown minimized behind the user's windows (<see cref="CaptureWindows.RestoreBehind"/>): the unfocused override shows
    /// it minimized, so it never covers the user's windows, and a minimized window can stop drawing. A run is left alone once
    /// its window is restored and its hello names the same game and window.
    /// </summary>
    private async Task RestoreBehindAsync(CancellationToken stop)
    {
        Dictionary<int, RestoreTarget> targets = [];
        while (!stop.IsCancellationRequested)
        {
            foreach (SessionInfo session in Sessions.List(includeStopped: false))
            {
                if (session.ProcessId is int run && TargetOf(run, targets) is { Done: false } target)
                {
                    Restore(session.Name, run, target);
                }
            }

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20), stop);
            }
            catch (OperationCanceledException)
            {
                // The harness is being disposed.
                return;
            }
        }
    }

    /// <summary>What the loop knows of a run, remembered from its first sight; null when the run's process has already exited.</summary>
    private static RestoreTarget? TargetOf(int run, Dictionary<int, RestoreTarget> targets)
    {
        if (targets.TryGetValue(run, out RestoreTarget? known))
        {
            return known;
        }

        if (CaptureWindows.StartTimeOf(run) is not DateTime started)
        {
            return null;
        }

        RestoreTarget target = new(started);
        targets[run] = target;
        return target;
    }

    /// <summary>Finds the run's game, restores its minimized main window, and checks both against the hello once it has arrived.</summary>
    private void Restore(string session, int run, RestoreTarget target)
    {
        target.Game ??= CaptureWindows.GameOf(run, target.LaunchStart);
        if (target.Game is not int game)
        {
            return;
        }

        if (target.Window == nint.Zero)
        {
            foreach (nint window in CaptureWindows.MinimizedMainWindowsOf(game))
            {
                CaptureWindows.RestoreBehind(window);
                // Marked once the restore is posted, and never restored again: no Godot path minimizes the main window again.
                target.Window = window;
            }
        }

        target.Done = HelloAgrees(session, run, game, target.Window);
    }

    /// <summary>
    /// Whether the session's hello has arrived and the run is done with: the hello must name the game found for the run and,
    /// once one is restored, its window. A session still starting is checked once its launch or restart has returned.
    /// </summary>
    /// <exception cref="InvalidOperationException">The hello names another game or window than the ones found for the run.</exception>
    private bool HelloAgrees(string session, int run, int game, nint window)
    {
        GodotSession hello = Sessions.Resolve(session);
        // A restart's new run is the session's before its hello is: until the restart returns, the pid is the old game's.
        if (hello.IsStarting || hello.GameProcessId is not int helloGame)
        {
            return false;
        }

        if (helloGame != game || (window != nint.Zero && hello.WindowHandle != window))
        {
            throw new InvalidOperationException(
                $"the harness took pid {game} (window {window}) for the game of run {run}, but the hello names pid {helloGame} "
                    + $"(window {hello.WindowHandle})"
            );
        }

        return window != nint.Zero;
    }

    /// <summary>Opens a handle on every session's game, live or long stopped, that <see cref="OpenGame"/> still finds running.</summary>
    private List<Process> OpenGames()
    {
        List<Process> games = [];
        foreach (SessionInfo session in Sessions.List(includeStopped: true))
        {
            if (OpenGame(session) is Process game)
            {
                games.Add(game);
            }
        }

        return games;
    }

    /// <summary>
    /// Opens a handle on the session's game only when the process holding its pid is the game: its creation time, read on the
    /// held handle, must equal the one the server read from its own handle at the hello. A stopped session keeps its game's pid
    /// long after the game exits, and Windows may have handed that pid to an unrelated process. Null when the session has no
    /// pid or no recorded creation time, the pid names no process, the open or read fails, or the creation times differ.
    /// </summary>
    internal static Process? OpenGame(SessionInfo session)
    {
        if (session.GameProcessId is not int processId || session.GameStartTime is not DateTime started)
        {
            return null;
        }

        Process? game = null;
        try
        {
            game = Process.GetProcessById(processId);
            // Reading Handle opens the process handle and keeps it on the object, so the handle is held before the stop frees the
            // pid, and the creation time below is read from the process that handle names.
            _ = game.Handle;
            if (game.StartTime == started)
            {
                return game;
            }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // The game exited before its session was disposed, or its process cannot be opened or read.
        }

        game?.Dispose();
        return null;
    }

    /// <summary>
    /// Kills a game with its tree at once, since a stopped or detached game that is still running never exits on its own, then
    /// waits on every process of its tree; one that outlives the hang guard is a leak, not a slow exit, and fails as hung
    /// naming its pid.
    /// </summary>
    private static async Task KillAsync(Process game)
    {
        using (game)
        {
            await ProcessTree.KillAndWaitAsync(game, HangGuard);
        }
    }

    /// <summary>What the restore loop knows of one run: when it started, its game once found, and the main window it restored.</summary>
    private sealed class RestoreTarget(DateTime launchStart)
    {
        public DateTime LaunchStart { get; } = launchStart;

        public int? Game { get; set; }

        public nint Window { get; set; }

        public bool Done { get; set; }
    }
}
