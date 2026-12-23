using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using GodotMcp.Server.Wire;
using Microsoft.Extensions.Logging;

namespace GodotMcp.Server.Session;

/// <summary>
/// The server's sessions by name (case-insensitive): runs and attaches share one name space, a live name is refused and a
/// name whose session has ended is replaced. Several sessions may share a project folder; they share its one marked
/// override.cfg, which is removed when the last live session on the folder ends and no other server's live session uses it.
/// </summary>
internal sealed partial class SessionRegistry(BridgeListener listener, ILogger<GodotSession> logger) : IDisposable
{
    /// <summary>What a launch or an attach says about a session name it refuses.</summary>
    public const string NameRule = "a session name is 1 to 64 characters of letters, digits, '.', '_' and '-'";

    /// <summary>How long a preview may take in all: its prep, its launch and its capture.</summary>
    public static readonly TimeSpan PreviewLimit = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long the server's exit waits for its games to quit before killing the rest, in load-adjusted time; it cuts a
    /// recording run's 30 s grace short.
    /// </summary>
    internal static readonly TimeSpan ShutdownCap = TimeSpan.FromSeconds(10);

    /// <summary>The wall time <see cref="ShutdownCap"/> may stretch to on a loaded machine.</summary>
    internal static readonly TimeSpan ShutdownWallCap = TimeSpan.FromSeconds(20);

    /// <summary>How often the server's exit looks again whether the launches and restarts in flight have settled.</summary>
    private static readonly TimeSpan StartSettlePoll = TimeSpan.FromMilliseconds(50);

    private readonly Lock _lock = new();

    // Every Shutdown pass's stop of the games so far, under _lock; a later pass waits for it as well as its own.
    private Task _gamesStopped = Task.CompletedTask;

    // The sessions a Shutdown pass has taken, under _lock; a later pass stops only the others, so no game is asked twice.
    private readonly HashSet<GodotSession> _shutDown = [];

    // Whether a Shutdown pass has begun, under _lock; from then on no run starts (RefuseStartAtShutdown).
    private bool _shuttingDown;

    /// <summary>What a launch, restart, preview or scratch run fails with once the server's exit has begun.</summary>
    internal const string ShuttingDown = "The godot-mcp server is shutting down; no game can start now.";

    // The number of the last preview session named, under _lock; each preview's name carries the next.
    private int _previews;
    private readonly Dictionary<string, GodotSession> _sessions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The scene each scratch session name was last taken for (its folder and res:// path), and the session that took it.</summary>
    private readonly Dictionary<string, (string Owner, GodotSession Session)> _scratchScenes = new(StringComparer.OrdinalIgnoreCase);
    private readonly LoadClock? _launchClock;
    private HeadlessHosts? _headlessHosts;

    // One per folder a prep has run on, kept for the server's lifetime. Never disposed: a prep still in flight at shutdown
    // releases its lock after the registry is gone, and a SemaphoreSlim whose wait handle is never asked for holds no handle.
    private readonly Dictionary<string, SemaphoreSlim> _prepLocks = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal
    );

    // The folders this server has armed, by normalised path, under _lock.
    private readonly Dictionary<string, ArmSettings> _armed = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal
    );

    // The folders whose release of override.cfg failed, by normalised path, under _lock: this server's owner entry may still be
    // on their file. stop_project on the folder, once no session or arm of this server holds it, and the shutdown release them
    // again; a later successful release, override write, arm or disarm on the folder drops it.
    private readonly HashSet<string> _unreleased = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    // The folders whose release of armed.json failed in a disarm, by normalised path, under _lock: this server's entry may still
    // be on their file. stop_project on the folder, while no session or arm of this server holds it, and the shutdown release
    // them again; a successful release, a successful re-arm or a later disarm on the folder drops it.
    private readonly HashSet<string> _armUnreleased = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    internal BridgeListener Listener => listener;

    /// <summary>The clock every ceiling the sessions enforce runs on: the listener's.</summary>
    internal LoadClock Clock => Listener.Clock;

    /// <summary>
    /// The clock a launch's handshake and an attach's wait for its game run on: <see cref="Clock"/> unless set. A harness that
    /// keeps <see cref="Clock"/> on wall time, so short ceilings keep their text, sets it to a load-adjusted clock, so a game
    /// slow to start on a busy machine is waited for. A stop's wait for a killed game runs on it too, and so does
    /// preview_scene's whole limit, since that limit encloses a launch.
    /// </summary>
    internal LoadClock LaunchClock
    {
        get => _launchClock ?? Clock;
        init => _launchClock = value;
    }

    /// <summary>
    /// The load-adjusted time a launch's handshake and a warm headless host's hello are waited for: the server's own
    /// <see cref="GodotSession.HandshakeTimeout"/> unless set, as the itest harness sets it to a hang guard in minutes, since
    /// the gate starts the games at BelowNormal and a load on every core stops them before they dial.
    /// </summary>
    internal TimeSpan HandshakeTimeout { get; init; } = GodotSession.HandshakeTimeout;

    /// <summary>
    /// The least a warm headless host's request is given before its ceiling kills it: the request's own ceiling unless set, as
    /// the itest harness sets it to a hang guard in minutes, since the gate starts Godot at BelowNormal and the harness's
    /// listener clock is wall time.
    /// </summary>
    internal TimeSpan HeadlessCeilingFloor { get; init; } = TimeSpan.Zero;

    /// <summary>
    /// The least each bound a scratch scene's walk holds its game to is given: its call timeouts, its marker waits, its pace
    /// waits' release and the ceiling its paces give, each its own value unless set, as the itest harness sets it to a hang
    /// guard in minutes, since the gate starts Godot at BelowNormal and the harness's listener clock is wall time. A ceiling
    /// the call or the profile gives is the caller's and is never floored. An until's hang guard is
    /// <see cref="ScratchUntilGuard"/> and is never floored, though the server's release of an until wait is.
    /// </summary>
    internal TimeSpan ScratchBoundFloor { get; init; } = TimeSpan.Zero;

    /// <summary>
    /// The hang guard of a scratch step's until, in load-adjusted time: the wait ends when its condition holds, and only a
    /// condition that never holds reaches the guard. <see cref="ScratchRun.UntilHangGuard"/> unless set; it is its own value, never
    /// floored by <see cref="ScratchBoundFloor"/>, and a ceiling the walk derives counts an until step at it.
    /// </summary>
    internal TimeSpan ScratchUntilGuard { get; init; } = ScratchRun.UntilHangGuard;

    /// <summary>
    /// Whether a Godot that exited with <see cref="GodotSession.BootCrashExitCode"/> before it was sent anything is started
    /// once more: a launch before its bridge connected, a warm headless host before its hello, a cold headless run and the
    /// prep's import. On unless set off, as a test sets it: Godot's Windows start-up can crash with 0xC06D007F in the race
    /// between its GetProcAddress import hook and dinput8's delay-load, before the project or any script is loaded, so a start
    /// again repeats nothing. Any other exit, and a second crash, fail as before.
    /// </summary>
    internal bool RetryBootCrashOnce { get; init; } = true;

    /// <summary>The server's own <see cref="ExitGrace"/>: 3 s of load-adjusted time.</summary>
    internal static readonly TimeSpan DefaultExitGrace = TimeSpan.FromSeconds(3);

    /// <summary>The server's own <see cref="TeardownGrace"/>: 7 s of load-adjusted time.</summary>
    internal static readonly TimeSpan DefaultTeardownGrace = TimeSpan.FromSeconds(7);

    /// <summary>
    /// The load-adjusted time a stop gives a game to quit before it is killed: <see cref="DefaultExitGrace"/> unless set, as the
    /// itest harness sets it to a hang guard in minutes, since the gate starts the games at BelowNormal and the harness's
    /// listener clock is wall time. A recording run gets the longer of it and the recording's own grace.
    /// </summary>
    internal TimeSpan ExitGrace { get; init; } = DefaultExitGrace;

    /// <summary>
    /// How much longer a stop waits, past <see cref="ExitGrace"/>, for a game that acknowledged the quit and closed its bridge:
    /// it has freed its scene tree and is in the engine's own teardown, which was measured to take up to about 3 s on an idle
    /// machine. <see cref="DefaultTeardownGrace"/> unless set, as the itest harness sets it to a hang guard in minutes.
    /// </summary>
    internal TimeSpan TeardownGrace { get; init; } = DefaultTeardownGrace;

    /// <summary>
    /// The load-adjusted time a stop's ping gives the game to answer before it is judged stuck and killed at once:
    /// <see cref="HangProbe.PingTimeout"/> unless set, as the itest harness sets it to a hang guard in minutes, since the gate
    /// starts the games at BelowNormal and the harness's listener clock is wall time.
    /// </summary>
    internal TimeSpan SilenceWait { get; init; } = HangProbe.PingTimeout;

    /// <summary>
    /// Opens the game a stopped session recorded, from its pid and creation time, when it still runs: <see cref="RunKill.OpenIfStillRunning"/>
    /// unless set, as a unit test sets it to stand in for the process boundary.
    /// </summary>
    /// <remarks>It throws <see cref="UnauthorizedAccessException"/> when a process has the pid but refuses the open.</remarks>
    internal Func<int, DateTime, HeldProcess?> OpenStoppedGame { get; set; } = RunKill.OpenIfStillRunning;

    /// <summary>
    /// The image name of the process holding a pid, read from the process list without opening it: <see cref="RunKill.ListedName"/>
    /// unless set, as a unit test sets it to stand in for another process holding the pid.
    /// </summary>
    internal Func<int, string?> NameOfListedProcess { get; set; } = RunKill.ListedName;

    /// <summary>
    /// Opens a process a stopped session's quit game left running, from its pid and creation time, when it still runs:
    /// <see cref="RunKill.OpenLeftoverIfStillRunning"/> unless set, as a unit test sets it to stand in for the process boundary.
    /// </summary>
    /// <remarks>It throws <see cref="UnauthorizedAccessException"/> when a process has the pid but refuses the open.</remarks>
    internal Func<int, DateTime, HeldProcess?> OpenStoppedLeftover { get; set; } = RunKill.OpenLeftoverIfStillRunning;

    /// <summary>
    /// Opens the child processes a quit game left, from the game's process and its listing: <see cref="LeftBehind.Open"/> unless
    /// set, as a unit test sets it to stand in for the process boundary.
    /// </summary>
    internal Func<Process, LeftBehind.ChildListing, ILogger, LeftBehind.OpenedChildren> OpenLeftChildren { get; set; } = LeftBehind.Open;

    /// <summary>
    /// Opens the game a stopped session could not open when its run started, from its pid and the span it must have started in:
    /// <see cref="RunKill.OpenIfStartedWithin"/> unless set, as a unit test sets it to stand in for the process boundary.
    /// </summary>
    internal Func<int, StartWindow?, UnprovenOpen> OpenUnprovenGame { get; set; } = (pid, window) => RunKill.OpenIfStartedWithin(pid, window, logger);

    /// <summary>
    /// Releases the folder's override.cfg when an arm failed after writing it: <see cref="OverrideFile.Release"/> unless set, as a
    /// unit test sets it to make that release fail. No other release uses it.
    /// </summary>
    internal Func<string, bool> ReleaseOverride { get; set; } = OverrideFile.Release;

    /// <summary>
    /// How a run's process is created, from the start info the launch built and whether the run is quiet:
    /// <see cref="GodotSession"/>'s own creation, suspended on the hidden desktop for a quiet run on Windows, unless set, as a
    /// test sets a fake process whose output it feeds, so a launch is tested without Godot.
    /// </summary>
    internal Func<ProcessStartInfo, bool, IRunProcess>? RunProcessFactory { get; init; }

    /// <summary>
    /// The product version text of the Godot executable at a path, which the SDK upgrade guard reads before a launch that
    /// could rewrite a project file: <see cref="SdkUpgradeGuard.ReadProductVersion"/> unless set, as a test sets it to stand in
    /// for a Godot build. Each prep the registry or its sessions build gets it.
    /// </summary>
    internal Func<string, string?> GodotVersionOf { get; init; } = SdkUpgradeGuard.ReadProductVersion;

    internal ILogger Logger => logger;

    /// <summary>
    /// Whether a session that is not quiet still has its window created unfocused and shown minimized, in place
    /// (<see cref="OverrideFile"/>'s unfocused file), so it neither takes the foreground nor covers the user's windows: off
    /// unless set, as the capture tests set it, whose windows Windows.Graphics.Capture must see on the user's desktop. The
    /// window stays minimized until its caller restores it: the capture harness (SessionHarness) restores it without
    /// activating it and then pushes it to the bottom of the z-order, behind the user's windows.
    /// </summary>
    internal bool LaunchesUnfocused { get; init; }

    /// <summary>
    /// What the sessions' real-time recordings find, read and start, and their encoder probes, cached for the registry's life:
    /// <see cref="RealtimeEnvironment.System"/> unless set, as a test sets fakes.
    /// </summary>
    internal RealtimeEnvironment Realtime { get; set; } = RealtimeEnvironment.System(logger);

    /// <summary>Starts a warm headless host's process: <see cref="GodotHostProcess.Launch"/> unless set, as a test sets a fake one.</summary>
    internal Func<HostLaunch, IHostProcess> HostLauncher { get; init; } = launch => GodotHostProcess.Launch(launch, logger);

    /// <summary>
    /// The server's process id, which names its warm hosts' logs (<see cref="HeadlessHost.LogPathOf"/>): this process's unless
    /// set, as a test sets one per registry to stand in for two servers.
    /// </summary>
    internal int ServerProcessId { get; init; } = Environment.ProcessId;

    /// <summary>The warm headless hosts, one per GDScript-only project folder a headless tool has run on.</summary>
    internal HeadlessHosts HeadlessHosts => LazyInitializer.EnsureInitialized(ref _headlessHosts, () => new HeadlessHosts(this));

    /// <summary>
    /// The machine-wide list every folder is recorded in before its override.cfg is written: <see cref="OverrideFolders.Default"/>
    /// unless set, as a test sets it to a list of its own.
    /// </summary>
    internal OverrideFolders OverrideFolders { get; init; } = OverrideFolders.Default;

    /// <summary>The dormant games on armed folders: <see cref="DormantGames.Default"/> unless set, as a test sets a fake process boundary.</summary>
    internal DormantGames Dormant { get; init; } = DormantGames.Default;

    /// <summary>The background scratch runs, which <see cref="Shutdown"/> interrupts before the games stop.</summary>
    internal ScratchRuns ScratchRuns { get; } = new();

    /// <summary>The sessions' input captures, by session name, kept past the session they came from.</summary>
    internal CaptureStore Captures { get; } = new();

    /// <summary>
    /// Whether a debugger is attached to a game's process, by its id: <see cref="DebuggerPresence.IsAttached"/> logging to the
    /// registry's logger, or a test's fake.
    /// </summary>
    internal Func<int, bool> IsDebuggerAttached { get; set; } = processId => DebuggerPresence.IsAttached(processId, logger);

    /// <summary>How a stop describes a game's process state before killing it; a test replaces it.</summary>
    internal Func<int, Task<string>> DescribeGameProcess { get; set; } =
        processId => HangProbe.DescribeProcessAsync(processId, null, CancellationToken.None);

    /// <summary>
    /// Launches a run under <paramref name="session"/>, or when it is null under the project folder's name, numbered when a live
    /// session on another folder holds it (<see cref="DefaultName"/>).
    /// </summary>
    /// <exception cref="SessionException">The name is invalid or live, the project is missing, or the launch failed.</exception>
    public async Task<LaunchResult> LaunchAsync(LaunchRequest request, string? session, CancellationToken cancellationToken)
    {
        string projectDir = NormaliseProjectDir(request.ProjectPath);
        SessionSpec spec = new(NameFor(session, projectDir), projectDir, SessionKind.Run, request.ShutOutRealGamepads, request.Quiet)
        {
            Mute = request.Mute,
            ProjectSettings = request.ProjectSettings,
        };
        GodotSession created = await ReserveAsync(
            spec,
            defaultName: session is null,
            completeUnderLock: static ready => ready,
            heldByScratchRun: false
        );
        return await created.LaunchAsync(request with { ProjectPath = projectDir }, cancellationToken);
    }

    /// <summary>
    /// Opens the Godot editor on the request's project under <paramref name="session"/>, named as <see cref="LaunchAsync"/> names a
    /// run, with the editor host adding the bridge inside it. The session writes no override.cfg and neither binds nor is bound
    /// by the folder's quiet and pad settings.
    /// </summary>
    /// <exception cref="SessionException">The editor host is missing, the name is invalid or live, or the launch failed.</exception>
    public async Task<LaunchResult> LaunchEditorAsync(LaunchRequest request, string? session, CancellationToken cancellationToken)
    {
        string projectDir = NormaliseProjectDir(request.ProjectPath);
        string host = Installation.FindEditorHostScript();
        SessionSpec spec = new(NameFor(session, projectDir), projectDir, SessionKind.Editor, ShutOutRealGamepads: false, request.Quiet);
        GodotSession created = await ReserveAsync(
            spec,
            defaultName: session is null,
            completeUnderLock: static ready => ready,
            heldByScratchRun: false
        );
        string? before = EditorStatus(projectDir);
        LaunchResult launched = await created.LaunchAsync(request with { ProjectPath = projectDir, EditorHost = host }, cancellationToken);
        string? changed = EditorOpenChanges.Describe(before, EditorStatus(projectDir));
        return launched with { Warning = GodotSession.JoinWarnings(launched.Warning, changed) };
    }

    /// <summary>
    /// The project folder's git status, every untracked file listed and only the paths under it; null when git cannot answer
    /// for the folder, which leaves the editor launch silent about what its open changed.
    /// </summary>
    private string? EditorStatus(string projectDir) => GitRunner.Run(projectDir, logger, "status", "--porcelain", "--untracked-files=all", "--", ".");

    /// <summary>What refuses restart_project on an editor session.</summary>
    internal const string EditorRestartRefusal =
        "restart_project does not restart an editor session; stop it with stop_project and start it again with run_editor.";

    /// <summary>
    /// Attaches under the request's session, or when it is null under the project folder's name, numbered as a launch's
    /// is (<see cref="DefaultName"/>). A quiet attach writes the quiet override and tells the bridge to park its window, and
    /// shares the folder rules of a quiet run. The game is a dormant one on the folder when one is chosen
    /// (<see cref="ChooseDormantGame"/>, under the registry's lock, so two joins at once never choose one game), else one
    /// launched after the call.
    /// </summary>
    /// <exception cref="SessionException">
    /// The name is invalid or live, the project is missing, the dormant game asked for is not there, several could be meant or
    /// another join already waits for it, or no game connected in time.
    /// </exception>
    public async Task<AttachResult> AttachAsync(AttachRequest request, CancellationToken cancellationToken)
    {
        string projectDir = NormaliseProjectDir(request.ProjectPath);
        string bridgeScript = Installation.FindBridgeScript();
        ArmSettings settings = AttachSettings(projectDir, request);
        SessionSpec spec = new(NameFor(request.Session, projectDir), projectDir, SessionKind.Attach, settings.ShutOutRealGamepads, settings.Quiet)
        {
            Mute = settings.Mute,
        };
        GodotSession created = await ReserveAsync(
            spec,
            defaultName: request.Session is null,
            completeUnderLock: attach => attach with { JoinPid = ChooseDormantGame(projectDir, request.Pid) },
            heldByScratchRun: false
        );
        return await created.AttachAsync(bridgeScript, request.Wait, cancellationToken);
    }

    /// <summary>
    /// Arms the folder: writes its override.cfg (recorded in <see cref="OverrideFolders"/>, unless live sessions on it already
    /// have it) and its armed.json under the folder's prep lock, so every game started on it until <see cref="Disarm"/> or the
    /// server's exit carries a dormant bridge. Arming a folder again with the same settings changes nothing.
    /// </summary>
    /// <exception cref="SessionException">
    /// The project is missing or has its own override.cfg, the folder is armed with other settings, its live sessions run
    /// with other settings, or another live server's override.cfg or armed.json on it holds another bridge or other settings.
    /// </exception>
    public async Task<ArmState> ArmAsync(string projectPath, ArmSettings settings, CancellationToken cancellationToken)
    {
        string projectDir = NormaliseProjectDir(projectPath);
        string bridgeScript = Installation.FindBridgeScript();
        SemaphoreSlim folderLock = PrepLock(projectDir);
        await folderLock.WaitAsync(cancellationToken);
        try
        {
            if (!IsArmedAlready(projectDir, settings))
            {
                ArmFolder(projectDir, bridgeScript, settings);
            }
        }
        finally
        {
            folderLock.Release();
        }

        return DescribeArm(projectDir, settings);
    }

    /// <summary>
    /// Disarms a folder this server armed: takes this server off its armed.json's owners, then releases its override.cfg unless
    /// a live session of this server uses the folder. Attached sessions stay attached. A release that fails leaves the folder
    /// owed one, which stop_project on the folder and the shutdown retry.
    /// </summary>
    /// <exception cref="SessionException">The project is missing, or this server has not armed the folder.</exception>
    public DisarmResult Disarm(string projectPath)
    {
        string projectDir = NormaliseProjectDir(projectPath);
        return OverrideFolders.Hold(
            $"disarming {projectDir}",
            () =>
            {
                lock (_lock)
                {
                    if (!_armed.Remove(projectDir))
                    {
                        throw new SessionException($"{projectDir} is not armed; arm_project arms it.");
                    }

                    // Under the same lock as the hold test, so no session can register on the folder in between.
                    try
                    {
                        ArmFile.Release(projectDir);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        _armUnreleased.Add(projectDir);
                        if (!HasLiveSessionOn(projectDir, except: null))
                        {
                            _unreleased.Add(projectDir);
                        }

                        throw;
                    }

                    bool removed;
                    try
                    {
                        removed = !HasLiveSessionOn(projectDir, except: null) && OverrideFile.Release(projectDir);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        _unreleased.Add(projectDir);
                        throw;
                    }

                    _armUnreleased.Remove(projectDir);
                    _unreleased.Remove(projectDir);
                    return new DisarmResult(projectDir, removed);
                }
            }
        );
    }

    /// <summary>The folders this server has armed, ordered by path, each with its settings and its dormant games.</summary>
    public IReadOnlyList<ArmState> ListArmed()
    {
        KeyValuePair<string, ArmSettings>[] armed;
        lock (_lock)
        {
            armed = [.. _armed.OrderBy(folder => folder.Key, StringComparer.OrdinalIgnoreCase)];
        }

        return [.. armed.Select(folder => DescribeArm(folder.Key, folder.Value))];
    }

    /// <summary>The warm headless hosts, ordered by folder; empty, without making the pool, when no headless tool has run.</summary>
    public IReadOnlyList<HeadlessHostInfo> ListHeadlessHosts() => Volatile.Read(ref _headlessHosts)?.List() ?? [];

    /// <summary>
    /// Runs <paramref name="capture"/> on a preview: the project started on the request's scene under a session of its own
    /// (<see cref="PreviewName"/>), which is stopped and forgotten however the call ends. The session takes the settings of
    /// the live sessions on the folder, whose override.cfg it shares, so it is never refused for differing from them; its run
    /// is started as the request says. The prep, the launch and the capture share <see cref="PreviewLimit"/>, which runs on
    /// <see cref="LaunchClock"/> since it encloses a launch.
    /// </summary>
    /// <exception cref="SessionException">
    /// The project is missing, the prep failed or passed the limit, the launch failed, or the whole call passed the limit.
    /// </exception>
    public async Task<T> PreviewAsync<T>(
        LaunchRequest request,
        Func<GodotSession, PrepResult, CancellationToken, Task<T>> capture,
        CancellationToken cancellationToken
    )
    {
        string projectDir = NormaliseProjectDir(request.ProjectPath);
        using LoadDeadline limit = LaunchClock.Start(PreviewLimit, cancellationToken);
        GodotSession session = ReservePreview(projectDir);
        try
        {
            PrepResult prep = request.Prepare
                ? await PrepareForPreviewAsync(session, limit, cancellationToken)
                : await SkippedPrepAsync(projectDir, limit.Token);
            await session.LaunchAsync(request with { ProjectPath = projectDir, Prepare = false }, limit.Token);
            return await capture(session, prep, limit.Token);
        }
        catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SessionException(
                $"preview_scene did not show {request.Scene} within {PreviewLimit.TotalSeconds:0} s (prep, launch and capture together)"
                    + $"{BackstopClauseOf(limit)}, so its game was stopped. run_project on the scene shows what holds it up.",
                e
            );
        }
        finally
        {
            await EndPreviewAsync(session);
        }
    }

    /// <summary>
    /// Stops the named or only session, then the warm headless host on its folder if it is idle; a host running a request is
    /// left running, without waiting for it. A process session is stopped as stop_project reports it, and holds no folder
    /// bookkeeping, so no host is stopped for it.
    /// </summary>
    /// <returns>The session's <see cref="StopResult"/>; a process session's <see cref="ProcessStopResult"/>.</returns>
    /// <param name="session">The session's name; null for the only one.</param>
    /// <param name="discard">Whether an editor session's unsaved scenes are lost rather than refusing the stop.</param>
    /// <param name="cancellationToken">Cancels the wait for the session's gate.</param>
    /// <exception cref="SessionException">
    /// No session answers to the name, it never reached a game, or it is an editor with unsaved scenes and no discard.
    /// </exception>
    public async Task<object> StopAnyAsync(string? session, bool discard, CancellationToken cancellationToken)
    {
        GodotSession target =
            TryResolve(session)
            ?? throw new SessionException("No Godot session has been started, so there is nothing to stop. Start one with run_project.");
        if (target.Kind == SessionKind.Process)
        {
            return await target.StopAsync(discard: false, cancellationToken);
        }

        StopResult stopped = await StopSessionAsync(target, discard, cancellationToken);
        bool hostStopped = Volatile.Read(ref _headlessHosts) is { } hosts && await hosts.StopIfIdleAsync(target.ProjectDir, "stop_project");
        return stopped with { HeadlessHostStopped = hostStopped, Folder = FolderHolders.After(target.ProjectDir) };
    }

    /// <summary>
    /// <see cref="StopAnyAsync"/> as the run-shaped stop internal callers (the harness, a scratch run) take it: a process
    /// session's stop is reported in a <see cref="StopResult"/>, with no override to remove and no game exit code.
    /// </summary>
    /// <exception cref="SessionException">No session answers to the name, or it never reached a game.</exception>
    public Task<StopResult> StopAsync(string? session, CancellationToken cancellationToken) => StopAsync(session, discard: false, cancellationToken);

    /// <inheritdoc cref="StopAsync(string?, CancellationToken)"/>
    /// <param name="session">The session's name; null for the only one.</param>
    /// <param name="discard">Whether an editor session's unsaved scenes are lost rather than refusing the stop.</param>
    /// <param name="cancellationToken">Cancels the wait for the session's gate.</param>
    public async Task<StopResult> StopAsync(string? session, bool discard, CancellationToken cancellationToken)
    {
        object stopped = await StopAnyAsync(session, discard, cancellationToken);
        return stopped as StopResult ?? ProcessAsStop((ProcessStopResult)stopped);
    }

    private static StopResult ProcessAsStop(ProcessStopResult stopped) =>
        new(stopped.Session, stopped.ProjectPath, stopped.ExitCode, stopped.Killed, OverrideRemoved: false)
        {
            AlreadyExited = stopped.AlreadyExited,
            GameExitCode = null,
            Warning = stopped.Warning,
        };

    /// <summary>
    /// stop_project on a folder: stops the session running there (the one <paramref name="session"/> names, else the only
    /// live one on the folder) and the folder's warm headless host, waiting for a request running on it under the folder's
    /// prep lock, so the folder can be renamed or deleted.
    /// </summary>
    /// <returns>
    /// The session's <see cref="StopResult"/>, or a <see cref="HostStopResult"/> when no session ran there: the host stopped and
    /// the leftover files removed.
    /// </returns>
    /// <exception cref="SessionException">
    /// The folder holds no project, the named session runs another folder, several live sessions run there, the session never
    /// reached a game, or no session runs there and neither a host was stopped nor a leftover file removed.
    /// </exception>
    public Task<object> StopFolderAsync(string projectPath, string? session, CancellationToken cancellationToken) =>
        StopFolderAsync(projectPath, session, discard: false, cancellationToken);

    /// <inheritdoc cref="StopFolderAsync(string, string?, CancellationToken)"/>
    /// <param name="projectPath">The project folder to free.</param>
    /// <param name="session">The session to stop there; null for the only live one.</param>
    /// <param name="discard">Whether an editor session's unsaved scenes are lost rather than refusing the stop.</param>
    /// <param name="cancellationToken">Cancels the waits.</param>
    public async Task<object> StopFolderAsync(string projectPath, string? session, bool discard, CancellationToken cancellationToken)
    {
        string projectDir = NormaliseProjectDir(projectPath);
        GodotSession? target = FindSessionIn(projectDir, session);
        if (target is not null)
        {
            StopResult stopped = await StopSessionAsync(target, discard, cancellationToken);
            bool hostStopped = await StopHeadlessHostAsync(projectDir, cancellationToken);
            return stopped with { HeadlessHostStopped = hostStopped, Folder = FolderHolders.After(projectDir) };
        }

        return await StopIdleFolderAsync(projectDir, cancellationToken);
    }

    /// <summary>
    /// Stops a run, editor or attached session; one already stopped when the call began has its game waited for once more, as a
    /// stop killed it and it may still be running, and so does a run or editor the stop found already exited
    /// (<see cref="WaitForStoppedGamesAsync"/>).
    /// </summary>
    private async Task<StopResult> StopSessionAsync(GodotSession target, bool discard, CancellationToken cancellationToken)
    {
        bool alreadyStopped = !target.IsLive;
        var stopped = (StopResult)await target.StopAsync(discard, cancellationToken);
        bool reWait = alreadyStopped || (stopped.AlreadyExited && (target.Kind is SessionKind.Run or SessionKind.Editor));
        if (!reWait || await WaitForStoppedGamesAsync([target], target.ProjectDir) is not { } waited)
        {
            return stopped;
        }

        return stopped with
        {
            GameStillRunning = StillRunningOrNull(waited),
            Warning = GodotSession.JoinWarnings(stopped.Warning, waited.Warning),
        };
    }

    /// <summary>
    /// Waits once more for what a stop of <paramref name="stopped"/> left running. A game a stop killed that outlived its kill
    /// wait, the process it recorded with its creation time (<see cref="OpenStoppedGame"/>), or, for a game the run could not
    /// open, the process with its pid created between the launch and its hello (<see cref="OpenUnprovenGame"/>), is killed
    /// again. A process a quit game left that outlived the stop's kill wait, by its pid and creation time
    /// (<see cref="OpenStoppedLeftover"/>), is never killed. All are waited for on one kill wait
    /// (<see cref="RunKill.KillAndWaitAllAsync"/>); a game that still cannot be opened, and a leftover that refuses the open
    /// and is not shown to have lost its pid, are reported, not waited for. The handles opened are released whatever the wait
    /// ends with.
    /// </summary>
    /// <returns>
    /// What the wait ended with: the pids still running (killed games, then games that could not be opened, then leftovers,
    /// then refused leftovers) and the warning naming them; null when nothing of theirs was found still running or could not be
    /// opened, so there was nothing to wait for or report.
    /// </returns>
    private async Task<KilledGamesWait?> WaitForStoppedGamesAsync(IEnumerable<GodotSession> stopped, string projectDir)
    {
        StoppedProcesses found = new();
        try
        {
            foreach (GodotSession session in stopped)
            {
                Collect(session, found);
            }

            if (found.Killed.Count == 0 && found.Awaited.Count == 0)
            {
                return found.Unopenable.Count == 0 && found.RefusedLeftovers.Count == 0
                    ? null
                    : Compose(found, new KilledGamesWait([], Warning: null));
            }

            KilledGamesWait waited = await RunKill.KillAndWaitAllAsync(
                found.Killed,
                [.. found.Awaited.Select(leftover => leftover.Process)],
                LaunchClock,
                logger,
                projectDir
            );
            return Compose(found, waited);
        }
        finally
        {
            found.Dispose();
        }
    }

    /// <summary>
    /// Adds to <paramref name="found"/> what a stop of <paramref name="session"/> left running: its killed game, opened by its
    /// creation time or else by its start window, or its pid when a process holds it that cannot be opened; and each process its
    /// quit game left, handed to <see cref="AddLeftover"/>. One gone is left out.
    /// </summary>
    private void Collect(GodotSession session, StoppedProcesses found)
    {
        if (session.GameProcessId is int pid)
        {
            if (session.GameStartTime is DateTime started)
            {
                AddStoppedGame(session, pid, started, found);
            }
            else
            {
                UnprovenOpen game = OpenUnprovenGame(pid, session.GameStartWindow);
                found.AddKilled(game.Game is { } opened ? HeldProcess.Holding(opened) : null);
                if (game.Unopenable)
                {
                    found.Unopenable.Add(pid);
                }
            }
        }

        foreach (LeftBehind.Remembered leftover in session.LeftStillRunning)
        {
            AddLeftover(leftover, found);
        }
    }

    /// <summary>
    /// Adds to <paramref name="found"/> the killed game with <paramref name="pid"/> and creation time <paramref name="started"/>
    /// when it still runs (<see cref="OpenStoppedGame"/>). When a process holds the pid and refuses the open, the image name the
    /// process list gives it (<see cref="NameOfListedProcess"/>) decides: another than <paramref name="session"/> recorded for
    /// its game shows the pid is not the game's, which is left out as gone; the same, or either unknown, adds the pid as a game
    /// that could not be opened, so one that may be the game is named, never counted gone.
    /// </summary>
    private void AddStoppedGame(GodotSession session, int pid, DateTime started, StoppedProcesses found)
    {
        try
        {
            found.AddKilled(OpenStoppedGame(pid, started));
        }
        catch (UnauthorizedAccessException e)
        {
            if (RunKill.HeldByAnotherImage(session.GameImageName, NameOfListedProcess(pid)))
            {
                Log.StoppedGamePidTaken(logger, e, pid);
                return;
            }

            Log.StoppedGameOpenRefused(logger, e, pid);
            found.Unopenable.Add(pid);
        }
    }

    /// <summary>
    /// Adds to <paramref name="found"/> the process a quit game left with <paramref name="leftover"/>'s pid and creation time
    /// when it still runs (<see cref="OpenStoppedLeftover"/>); one without a creation time is never opened, since nothing could
    /// prove the process, and is judged by the image name the process list gives its pid alone. When an open is refused, the
    /// image name the process list gives its pid (<see cref="NameOfListedProcess"/>) decides: a name known to be another
    /// program's shows the pid was taken, which is left out as gone; the leftover's own image, or no name known, adds it as a
    /// leftover the stop could not wait for, so one that may still run is named, never counted gone.
    /// </summary>
    private void AddLeftover(LeftBehind.Remembered leftover, StoppedProcesses found)
    {
        if (leftover.StartTime is not { } started)
        {
            AddUntimedLeftover(leftover, found);
            return;
        }

        AddTimedLeftover(leftover, started, found);
    }

    /// <summary>
    /// Adds to <paramref name="found"/> the leftover with <paramref name="started"/> as its creation time when it still runs, or
    /// as one whose open was refused when the process list does not show its pid taken by another image.
    /// </summary>
    private void AddTimedLeftover(LeftBehind.Remembered leftover, DateTime started, StoppedProcesses found)
    {
        try
        {
            if (OpenStoppedLeftover(leftover.Id, started) is { } process)
            {
                found.Awaited.Add((process, $"{leftover.Name} (pid {leftover.Id})"));
            }
        }
        catch (UnauthorizedAccessException e)
        {
            if (NameOfListedProcess(leftover.Id) is { } name && !LeftBehind.IsImage(name, leftover.Name))
            {
                Log.StoppedLeftoverPidTaken(logger, e, leftover.Id);
                return;
            }

            Log.StoppedLeftoverOpenRefused(logger, e, leftover.Id);
            found.RefusedLeftovers.Add((leftover.Id, $"{leftover.Name} (pid {leftover.Id})"));
        }
    }

    /// <summary>
    /// Adds to <paramref name="found"/> the leftover without a creation time as one the stop could not wait for when the process
    /// list gives its pid its own image; any other name, or none, counts it as gone, since nothing can prove the process.
    /// </summary>
    private void AddUntimedLeftover(LeftBehind.Remembered leftover, StoppedProcesses found)
    {
        if (NameOfListedProcess(leftover.Id) is { } name && LeftBehind.IsImage(name, leftover.Name))
        {
            found.RefusedLeftovers.Add((leftover.Id, $"{leftover.Name} (pid {leftover.Id})"));
        }
    }

    /// <summary>
    /// The one result of a re-stop's wait: the killed games still running, then the games that could not be opened, then the
    /// leftovers still running, then the leftovers whose open was refused, and the sentences naming each kind in that order;
    /// <paramref name="waited"/> is empty when only games that could not be opened and refused leftovers were found.
    /// </summary>
    internal static KilledGamesWait Compose(StoppedProcesses found, KilledGamesWait waited)
    {
        IReadOnlyList<int> leftoversStill = waited.AwaitedStillRunning;
        string? leftovers = LeftBehind.DescribeStillRunning(
            [.. found.Awaited.Where(leftover => leftoversStill.Contains(leftover.Process.Id)).Select(leftover => leftover.Described)],
            waited.After
        );
        string? refused = LeftBehind.DescribeUnopened([.. found.RefusedLeftovers.Select(leftover => leftover.Described)]);
        string? warning = GodotSession.JoinWarnings(waited.Warning, DescribeUnopenable(found.Unopenable), leftovers, refused);
        return new KilledGamesWait(
            [.. waited.StillRunning, .. found.Unopenable, .. leftoversStill, .. found.RefusedLeftovers.Select(leftover => leftover.Id)],
            warning
        )
        {
            After = waited.After,
        };
    }

    /// <summary>The sentence naming the stopped games that still could not be opened to wait for; null when there are none.</summary>
    private static string? DescribeUnopenable(List<int> pids)
    {
        string joined = string.Join(", ", pids.Select(pid => pid.ToString(CultureInfo.InvariantCulture)));
        return pids.Count switch
        {
            0 => null,
            1 => $"The game's process (pid {joined}) could not be opened, so the stop could not wait for it; "
                + "it may still be running and holding the project folder.",
            _ => $"The games' processes (pids {joined}) could not be opened, so the stop could not wait for them; "
                + "they may still be running and holding the project folder.",
        };
    }

    /// <summary>
    /// What a re-stop found left running by stopped sessions: the killed games to kill and wait for again, the leftovers to wait
    /// for only, each with its name as the warning writes it, the pids of games that could not be opened, and the leftovers
    /// whose open was refused, each with its pid and its name as the warning writes it. Disposing it releases every handle
    /// opened.
    /// </summary>
    internal sealed class StoppedProcesses : IDisposable
    {
        /// <summary>The killed games, each with the handle that proved it held until it is disposed here, after the wait.</summary>
        public List<HeldProcess> Killed { get; } = [];

        /// <summary>The leftovers to wait for, each held through the handle its creation time was checked on.</summary>
        public List<(HeldProcess Process, string Described)> Awaited { get; } = [];

        public List<int> Unopenable { get; } = [];

        /// <summary>The leftovers whose open was refused and which are not shown to have lost their pid.</summary>
        public List<(int Id, string Described)> RefusedLeftovers { get; } = [];

        public void AddKilled(HeldProcess? game)
        {
            if (game is not null)
            {
                Killed.Add(game);
            }
        }

        public void Dispose()
        {
            foreach (HeldProcess game in Killed)
            {
                game.Dispose();
            }

            foreach ((HeldProcess process, _) in Awaited)
            {
                process.Dispose();
            }
        }
    }

    /// <summary>The stopped run and editor sessions on the folder, whose games or editors a stop may have killed.</summary>
    private GodotSession[] StoppedRunsIn(string projectDir)
    {
        lock (_lock)
        {
            return
            [
                .. Ordered()
                    .Where(session =>
                        session.Kind is SessionKind.Run or SessionKind.Editor
                        && !session.IsLive
                        && ProjectPaths.AreSame(session.ProjectDir, projectDir)
                    ),
            ];
        }
    }

    private static IReadOnlyList<int>? StillRunningOrNull(KilledGamesWait waited) => waited.StillRunning.Count == 0 ? null : waited.StillRunning;

    /// <summary>
    /// stop_project on a folder no session runs: first waits once more for what a stop of a stopped session there left running,
    /// a killed game or a process its quit game left (<see cref="WaitForStoppedGamesAsync"/>), then, under the folder's prep
    /// lock, stops its warm headless host if one runs, releases this server's own override.cfg again when an earlier release
    /// failed, and clears a dead server's leftover override.cfg and armed.json (<see cref="ClearIdleFolder"/>).
    /// </summary>
    /// <exception cref="SessionException">Nothing was waited for, stopped or removed; names why a file was left in place.</exception>
    private async Task<HostStopResult> StopIdleFolderAsync(string projectDir, CancellationToken cancellationToken)
    {
        KilledGamesWait? waited = await WaitForStoppedGamesAsync(StoppedRunsIn(projectDir), projectDir);
        SemaphoreSlim folderLock = PrepLock(projectDir);
        await folderLock.WaitAsync(cancellationToken);
        bool hostStopped;
        LeftoverClear cleared;
        bool released;
        try
        {
            hostStopped = Volatile.Read(ref _headlessHosts) is { } hosts && hosts.StopFolder(projectDir, "stop_project");
            (cleared, released) = ClearIdleFolder(projectDir);
        }
        finally
        {
            folderLock.Release();
        }

        if (cleared.Failure is { } failure)
        {
            throw new SessionException(DescribeFailedClear(projectDir, hostStopped, cleared), failure.Error);
        }

        return IdleStopResult(projectDir, hostStopped, cleared, waited, released);
    }

    /// <summary>
    /// Clears a folder no session runs in for stop_project: this server's own release of its override.cfg or armed.json, when an
    /// earlier one failed and no session or arm of this server holds the folder (<see cref="RetryRelease"/>), else a dead
    /// server's leftovers (<see cref="OverrideFolders.ClearStale"/>). A retry's outcome, released or failed, is the clear's whole
    /// outcome: the strict clear would find nothing of this server's left, and a busy owners list it waited past would only
    /// refuse. The caller holds the folder's prep lock.
    /// </summary>
    /// <returns>The clear, and whether a retry released without failing.</returns>
    private (LeftoverClear Cleared, bool Released) ClearIdleFolder(string projectDir) =>
        RetryRelease(projectDir) is { } retried ? (retried, retried.Failure is null) : (OverrideFolders.ClearStale(projectDir), false);

    /// <summary>
    /// Releases again the override.cfg or armed.json a failed release left owed (<see cref="ReleaseFolder"/>, <see cref="Disarm"/>),
    /// unless a live session or the arm of this server holds the folder, under the list's hold as that release runs.
    /// </summary>
    /// <returns>
    /// Null when the folder was owed no release, is held, or the files were already gone; else their removal, this server's
    /// entry taken off a file a live owner keeps (<see cref="EntryTakenOff"/>), or the retry's failure, which keeps the folder owed.
    /// </returns>
    private LeftoverClear? RetryRelease(string projectDir)
    {
        string folder = ProjectPaths.Normalise(projectDir);
        lock (_lock)
        {
            if (!_unreleased.Contains(folder) && !_armUnreleased.Contains(folder))
            {
                return null;
            }
        }

        return OverrideFolders.Hold(
            $"releasing {projectDir}",
            () =>
            {
                lock (_lock)
                {
                    if ((!_unreleased.Contains(folder) && !_armUnreleased.Contains(folder)) || IsFolderHeld(projectDir, except: null))
                    {
                        return null;
                    }

                    return RetryReleases(projectDir, folder);
                }
            }
        );
    }

    /// <summary>
    /// Releases the two files a folder may owe, under the list's hold and the registry's lock: its armed.json first, then its
    /// override.cfg; a failed release is the retry's result and keeps that file owed.
    /// </summary>
    private LeftoverClear? RetryReleases(string projectDir, string folder)
    {
        ArmRetry? armed;
        try
        {
            armed = RetryArmRelease(projectDir, folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.CleanupFailed(logger, e, ArmFile.FileName, projectDir);
            return new LeftoverClear(OverrideRemoved: false, ArmedRemoved: false, [], new LeftoverFailure(ArmFile.FileName, e));
        }

        bool armedRemoved = armed?.Removed ?? false;
        string[] armLeft = armed?.Left ?? [];
        if (_unreleased.Contains(folder))
        {
            return RetryOverrideRelease(projectDir, folder, armedRemoved, armLeft);
        }

        return armed is { } released ? new LeftoverClear(OverrideRemoved: false, ArmedRemoved: released.Removed, released.Left, Failure: null) : null;
    }

    /// <summary>
    /// Releases the folder's armed.json when a disarm's failed release of it left it owed, dropping it from those owed once the
    /// release returns: null when the file is gone, else what the release removed or left behind.
    /// </summary>
    private ArmRetry? RetryArmRelease(string projectDir, string folder)
    {
        if (!_armUnreleased.Contains(folder))
        {
            return null;
        }

        bool removed = ArmFile.Release(projectDir);
        _armUnreleased.Remove(folder);
        if (removed)
        {
            return new ArmRetry(Removed: true, []);
        }

        return File.Exists(ArmFile.PathIn(projectDir)) ? new ArmRetry(Removed: false, [ArmTakenOffClause(projectDir)]) : null;
    }

    /// <summary>
    /// The clause naming what keeps a folder's armed.json this server was taken off; a listing that cannot be read says so rather
    /// than failing a stop that already took this server off the file.
    /// </summary>
    private string ArmTakenOffClause(string projectDir)
    {
        int[] pids;
        try
        {
            pids = [.. ArmFile.LiveOwners(projectDir).Where(owner => owner != OverrideOwner.Current).Select(owner => owner.ProcessId)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.CleanupFailed(logger, e, ArmFile.FileName, projectDir);
            return $"this server's owner entry was taken off {ArmFile.FileName}, whose remaining owners could not be read ({e.Message})";
        }

        return pids.Length == 0
            ? $"this server's owner entry was taken off {ArmFile.FileName}"
            : $"this server's owner entry was taken off {ArmFile.FileName}, which stays for {OwnersPhrase(pids)}";
    }

    /// <summary>Releases the folder's override.cfg, dropping it from those owed once it returns; a throw keeps it owed and is the result.</summary>
    private LeftoverClear? RetryOverrideRelease(string projectDir, string folder, bool armedRemoved, string[] armLeft)
    {
        bool removed;
        try
        {
            removed = OverrideFile.Release(projectDir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.OverrideRemovalFailed(logger, e, projectDir);
            return new LeftoverClear(OverrideRemoved: false, ArmedRemoved: armedRemoved, armLeft, new LeftoverFailure(OverrideFile.FileName, e));
        }

        _unreleased.Remove(folder);
        return removed
            ? new LeftoverClear(OverrideRemoved: true, ArmedRemoved: armedRemoved, armLeft, Failure: null)
            : EntryTakenOff(projectDir, armedRemoved, armLeft);
    }

    /// <summary>
    /// A retry's outcome when its release kept the file: this server's entry taken off, the file left to the live owners it still
    /// names, as the clause the stop's warning says; null when the file is gone or names none and nothing else was removed or left
    /// behind. A listing that cannot be read is a clause of the successful result, not a failed stop.
    /// </summary>
    private LeftoverClear? EntryTakenOff(string projectDir, bool armedRemoved, string[] armLeft)
    {
        int[] pids;
        try
        {
            pids = [.. OverrideFile.LiveOwners(projectDir).Where(owner => owner != OverrideOwner.Current).Select(owner => owner.ProcessId)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.CleanupFailed(logger, e, OverrideFile.FileName, projectDir);
            return new LeftoverClear(
                OverrideRemoved: false,
                ArmedRemoved: armedRemoved,
                [
                    .. armLeft,
                    $"this server's owner entry was taken off {OverrideFile.FileName}, whose remaining owners could not be read ({e.Message})",
                ],
                Failure: null
            );
        }

        if (pids.Length == 0)
        {
            return armedRemoved || armLeft.Length > 0
                ? new LeftoverClear(OverrideRemoved: false, ArmedRemoved: armedRemoved, armLeft, Failure: null)
                : null;
        }

        string takenOff = $"this server's owner entry was taken off {OverrideFile.FileName}, which stays for {OwnersPhrase(pids)}";
        return new LeftoverClear(OverrideRemoved: false, ArmedRemoved: armedRemoved, [.. armLeft, takenOff], Failure: null);
    }

    /// <summary>The phrase a taken-off clause names a file's live other owners with.</summary>
    private static string OwnersPhrase(int[] pids) =>
        pids.Length == 1 ? $"the live owner it names (pid {pids[0]})" : $"the live owners it names (pids {string.Join(", ", pids)})";

    /// <summary>
    /// What a retry's release of the folder's armed.json did: whether it removed the file, and the clause saying what keeps a file
    /// a live peer still names. <see cref="RetryArmRelease"/>'s null means the file is gone.
    /// </summary>
    private readonly record struct ArmRetry(bool Removed, string[] Left);

    private static bool RemovedAny(LeftoverClear cleared) => cleared.OverrideRemoved || cleared.ArmedRemoved;

    /// <summary>
    /// What an idle folder stop that cleared without failing reports: what it waited for, stopped and removed, and why each file
    /// left stayed.
    /// </summary>
    /// <param name="released">
    /// Whether a retry released without failing, taking this server off whichever file it owed, which the stop reports even when
    /// that file stays.
    /// </param>
    /// <exception cref="SessionException">Nothing was waited for, stopped, released or removed; names why a file was left in place.</exception>
    private static HostStopResult IdleStopResult(string projectDir, bool hostStopped, LeftoverClear cleared, KilledGamesWait? waited, bool released)
    {
        string? left = cleared.Left.Count > 0 ? string.Join("; ", cleared.Left) : null;
        if (waited is null && !hostStopped && !released && !RemovedAny(cleared))
        {
            string refusal = $"No Godot session or warm headless host runs in {projectDir}.";
            throw new SessionException(left is null ? refusal : $"{refusal} {AsSentence(left)}");
        }

        return new HostStopResult(projectDir, hostStopped)
        {
            OverrideRemoved = cleared.OverrideRemoved,
            ArmedRemoved = cleared.ArmedRemoved,
            Warning = IdleStopWarning(waited, left),
            GameStillRunning = waited is null ? null : StillRunningOrNull(waited),
            Folder = FolderHolders.After(projectDir),
        };
    }

    /// <summary>
    /// An idle folder stop's warning: the clauses of the files left in place as they are, or after the sentence naming the
    /// killed games still running, as a sentence of their own.
    /// </summary>
    private static string? IdleStopWarning(KilledGamesWait? waited, string? left)
    {
        if (waited?.Warning is not { } games)
        {
            return left;
        }

        return left is null ? games : $"{games} {AsSentence(left)}";
    }

    /// <summary>Clauses joined with "; " made a sentence: capitalised, with a full stop.</summary>
    private static string AsSentence(string clauses) => $"{Capitalised(clauses)}.";

    /// <summary>
    /// A failed clear's refusal: what the stop had already done in the folder, then which removal failed and why, then why
    /// each file the clear left stayed.
    /// </summary>
    private static string DescribeFailedClear(string projectDir, bool hostStopped, LeftoverClear cleared)
    {
        LeftoverFailure failure = cleared.Failure!;
        List<string> done = [];
        if (hostStopped)
        {
            done.Add("stopped the warm headless host");
        }

        if (cleared.OverrideRemoved)
        {
            done.Add($"removed {OverrideFile.FileName}");
        }

        if (cleared.ArmedRemoved)
        {
            done.Add($"removed {ArmFile.FileName}");
        }

        string failed = $"clearing {failure.File}";
        string text =
            done.Count == 0
                ? $"{Capitalised(failed)} in {projectDir} failed: {failure.Error.Message}"
                : $"{Capitalised(string.Join(" and ", done))} in {projectDir}, then {failed} failed: {failure.Error.Message}";
        return cleared.Left.Count == 0 ? text : $"{text.TrimEnd('.')}. {Capitalised(string.Join("; ", cleared.Left))}.";
    }

    private static string Capitalised(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>
    /// Restarts the named or only session with the request it was launched with: a run's last launch, or a process session's
    /// stored process command. The session is marked starting under the registry's lock, so its name is never free during
    /// the restart, after the folder's live sessions are checked again: one may have started on it with another setting since
    /// the session's game exited.
    /// </summary>
    /// <returns>A <see cref="RestartResult"/> for a run, a <see cref="ProcessRestartResult"/> for a process session.</returns>
    /// <exception cref="SessionException">
    /// No session answers, the session is attached, still starting or never launched, a process session never started, the
    /// folder's live sessions rule it out, the prep failed, or the new game did not start.
    /// </exception>
    public async Task<object> RestartAsync(string? session, bool prepare, CancellationToken cancellationToken)
    {
        GodotSession target;
        lock (_lock)
        {
            target = FindSession(session) ?? throw new SessionException(GodotSession.NoneRunning);
            CheckCanRestart(target);
            RefuseStartAtShutdown();
            target.BeginRestart();
        }

        if (target.Kind == SessionKind.Process)
        {
            return await target.RestartProcessAsync(cancellationToken);
        }

        return await target.RestartAsync(prepare, cancellationToken);
    }

    /// <exception cref="SessionException">No session answers to the name, or the session is not an attached one.</exception>
    public Task<DetachResult> DetachAsync(string? session, CancellationToken cancellationToken)
    {
        GodotSession target =
            TryResolve(session) ?? throw new SessionException("No session is attached, so there is nothing to detach. attach_project starts one.");
        return target.DetachAsync(cancellationToken);
    }

    /// <summary>The named or only session's output; empty while there is no session at all.</summary>
    /// <exception cref="SessionException">No session answers to the name, or the session is attached.</exception>
    public DebugOutput GetDebugOutput(string? session, int limit, long? before) =>
        TryResolve(session)?.GetDebugOutput(limit, before) ?? new DebugOutput();

    /// <summary>The session a tool addresses: the named one, else the only live one, else the only one there is.</summary>
    /// <param name="session">The session's name; null for the only live one.</param>
    /// <param name="allowProcess">
    /// Whether a process session may answer. A runtime tool does not: only the output wait reads one, and it admits it through
    /// this parameter; every other caller keeps the refusal.
    /// </param>
    /// <exception cref="SessionException">
    /// No session answers to the name, there is none at all, several could be meant, or a process session answered to a caller
    /// that does not admit one.
    /// </exception>
    public GodotSession Resolve(string? session, bool allowProcess = false)
    {
        GodotSession target = TryResolve(session) ?? throw new SessionException(GodotSession.NoneRunning);
        if (!allowProcess && target.Kind == SessionKind.Process)
        {
            throw new SessionException(GodotSession.ProcessRefusal(target.Name, target.ProcessProgram ?? "a process"));
        }

        return target;
    }

    /// <summary>The live sessions, ordered by name; with <paramref name="includeStopped"/>, the stopped ones too.</summary>
    public IReadOnlyList<SessionInfo> List(bool includeStopped)
    {
        lock (_lock)
        {
            return [.. Ordered().Where(session => includeStopped || session.IsLive).Select(Describe)];
        }
    }

    /// <summary>The names of the live sessions, ordinal-sorted, for the busy state the MCP front reads.</summary>
    internal IReadOnlyList<string> LiveSessionNames()
    {
        lock (_lock)
        {
            return [.. Ordered().Where(session => session.IsLive).Select(session => session.Name).OrderBy(name => name, StringComparer.Ordinal)];
        }
    }

    /// <summary>
    /// The cleanup for the server's own exit: every launch and restart in flight waited for, then every session's own shutdown
    /// at once (<see cref="GodotSession.ShutdownAsync"/>: the games it launched asked to quit, sharing one grace), every game
    /// still running at <see cref="ShutdownCap"/> of load-adjusted time, bounded by <see cref="ShutdownWallCap"/> of wall time
    /// (both shared with the wait for the starts), killed, then every warm headless host stopped and waited for, every armed
    /// folder disarmed, then this server's release of the override file of every folder a session used, was armed or is owed an
    /// earlier failed release, since none of them outlives the server. It runs from the host's stop, the process's exit and
    /// <see cref="Dispose"/>: the first call stops the games, and a later one waits for that and stops only the sessions no
    /// earlier pass has covered. Once it has begun, no run starts (<see cref="RefuseStartAtShutdown"/>). Every background
    /// scratch run is interrupted first, waited for only until <see cref="ShutdownCap"/> of wall time from the pass's start, and
    /// finished as interrupted if it has not ended by then.
    /// </summary>
    public void Shutdown()
    {
        long started = Stopwatch.GetTimestamp();
        Task[] scratchRuns = ScratchRuns.Interrupt();
        GodotSession[] sessions;
        string[] armed;
        string[] unreleased;
        string[] armUnreleased;
        Task gamesStopped;
        lock (_lock)
        {
            _shuttingDown = true;
            sessions = [.. _sessions.Values];
            armed = [.. _armed.Keys];
            unreleased = [.. _unreleased];
            armUnreleased = [.. _armUnreleased];
            _armed.Clear();
            GodotSession[] uncovered = [.. sessions.Where(_shutDown.Add)];

            // Marked here, before any task runs, so no finish already under way can begin a copy the exit would cut short.
            foreach (GodotSession session in uncovered)
            {
                session.MarkRealtimeExit();
            }

            Task earlier = _gamesStopped;
            gamesStopped = _gamesStopped =
                uncovered.Length == 0 ? earlier : Task.WhenAll(earlier, Task.Run(() => StopGamesAtShutdownAsync(uncovered)));
        }

        try
        {
            gamesStopped.Wait();
        }
        finally
        {
            try
            {
                ScratchRuns.AwaitInterrupted(scratchRuns, ShutdownCap - Stopwatch.GetElapsedTime(started));
                Volatile.Read(ref _headlessHosts)?.Shutdown();
            }
            finally
            {
                OverrideFolders.Hold("the shutdown cleanup", () => ReleaseAtShutdown(sessions, armed, unreleased, armUnreleased));
            }
        }
    }

    /// <summary>
    /// Fails a run about to start once <see cref="Shutdown"/> has begun. Its check and the shutdown's flag share the registry's
    /// lock, so a start either is refused or passed the check first and is in flight, which a later pass takes.
    /// </summary>
    /// <exception cref="SessionException">The server's exit has begun.</exception>
    internal void RefuseStartAtShutdown()
    {
        lock (_lock)
        {
            if (_shuttingDown)
            {
                throw new SessionException(ShuttingDown);
            }
        }
    }

    /// <summary>
    /// Whether <see cref="Shutdown"/> has begun, read under the registry's lock as <see cref="RefuseStartAtShutdown"/> reads it:
    /// a process session's ready wait ends its program and refuses its start once it has.
    /// </summary>
    internal bool ShutdownBegun
    {
        get
        {
            lock (_lock)
            {
                return _shuttingDown;
            }
        }
    }

    /// <summary>
    /// Ends every session's real-time recording at once, each already marked for the exit by <see cref="Shutdown"/>, then waits
    /// for every launch or restart in flight to settle, then stops every session's game at once and waits for them and for
    /// the recordings' clips, all sharing <see cref="ShutdownCap"/> of load-adjusted time, bounded by
    /// <see cref="ShutdownWallCap"/> of wall time; then kills every game still running of the sessions it took. A session still
    /// starting at the cap is handed back to a later pass and its game, once it has one, killed.
    /// </summary>
    private async Task StopGamesAtShutdownAsync(GodotSession[] sessions)
    {
        using ShutdownLimit cap = new(Clock);
        var recordings = Task.WhenAll(sessions.Select(session => Task.Run(() => FinishRecordingAtShutdownAsync(session))));
        await WaitForStartsAsync(sessions, cap.Ended);
        Task<bool>[] stops = [.. sessions.Select(session => Task.Run(() => ShutdownSessionAsync(session)))];
        Task<bool[]> all = Task.WhenAll(stops);
        var settled = Task.WhenAll(all, recordings);
        if (await Task.WhenAny(settled, cap.Ended) != settled)
        {
            // Logging may already be torn down while the process exits, so this goes straight to stderr.
            await Console.Error.WriteLineAsync(
                all.IsCompleted
                    ? $"godot-mcp: the real-time recordings had not all finished {cap.Spent} into the shutdown; "
                        + "an .mkv or a deadline file may be left in a project's .godot/godot-mcp/recordings. "
                        + "A clip not yet moved to its destination stays in .godot/godot-mcp/recordings/."
                    : $"godot-mcp: the games had not all quit {cap.Spent} into the shutdown; killing the rest."
            );
        }

        // A session handed back that is no longer starting never launched, so it has no game to kill.
        await Task.WhenAll(sessions.Where((session, index) => !IsHandedBack(stops[index]) || session.IsStarting).Select(KillSessionAtShutdownAsync));
    }

    /// <summary>
    /// The cap <see cref="StopGamesAtShutdownAsync"/> shares among its games and recordings: <see cref="ShutdownCap"/> of
    /// load-adjusted time on the registry's clock, bounded by <see cref="ShutdownWallCap"/> of wall time; the plain
    /// <see cref="ShutdownCap"/> of wall time when that clock is already disposed (a late pass after <see cref="Dispose"/>).
    /// </summary>
    private sealed class ShutdownLimit : IDisposable
    {
        private readonly LoadDeadline? _deadline;
        private readonly CancellationTokenRegistration _registered;

        public ShutdownLimit(LoadClock clock)
        {
            try
            {
                _deadline = clock.Start(ShutdownCap, ShutdownWallCap, CancellationToken.None);
            }
            catch (ObjectDisposedException)
            {
                _deadline = null;
            }

            if (_deadline is { } deadline)
            {
                var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _registered = deadline.Token.Register(static state => ((TaskCompletionSource)state!).TrySetResult(), ended);
                Ended = ended.Task;
            }
            else
            {
                Ended = Task.Delay(ShutdownCap);
            }
        }

        /// <summary>Completes when the cap has ended, never faults: a wait takes it as a signal alone.</summary>
        public Task Ended { get; }

        /// <summary>"10 s of load-adjusted time (wall 20 s)", or the one figure of the wall-time fallback, for the stderr lines.</summary>
        public string Spent =>
            _deadline is { } deadline
                ? $"{LoadDeadline.Seconds(deadline.Adjusted)} s of load-adjusted time (wall {LoadDeadline.Seconds(deadline.Wall)} s)"
                : $"{LoadDeadline.Seconds(ShutdownCap)} s";

        public void Dispose()
        {
            _registered.Dispose();
            _deadline?.Dispose();
        }
    }

    /// <summary>Whether a session's stop at shutdown returned and handed the session back to a later pass.</summary>
    private static bool IsHandedBack(Task<bool> stop) => stop.IsCompletedSuccessfully && !stop.Result;

    /// <summary>
    /// Waits until no launch or restart of <paramref name="sessions"/> (a run's, an editor's or a process session's) is in flight,
    /// or <paramref name="cap"/> has passed. No start begins once the shutdown has, one still in its prep is refused when it
    /// ends, and a process session's ready wait ends its program and refuses its start, so they settle quickly.
    /// </summary>
    private static async Task WaitForStartsAsync(GodotSession[] sessions, Task cap)
    {
        while (
            !cap.IsCompleted
            && sessions.Any(session => session.Kind is SessionKind.Run or SessionKind.Editor or SessionKind.Process && session.IsStarting)
        )
        {
            await Task.Delay(StartSettlePoll);
        }
    }

    /// <summary>
    /// One session's <see cref="GodotSession.FinishRealtimeAsync"/>, its real-time recording ended and its clip finished, its
    /// outcome's warnings and its error written to stderr, a line each, and a failure reported there too so the others go on.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "At the server's exit one recording's failed end, whatever it is, must not stop the others or the games' stops."
    )]
    private static async Task FinishRecordingAtShutdownAsync(GodotSession session)
    {
        try
        {
            RealtimeOutcome? outcome = await session.FinishRealtimeAsync();
            foreach (string warning in new[] { outcome?.Stopped?.Warning, outcome?.Error }.OfType<string>())
            {
                await Console.Error.WriteLineAsync($"godot-mcp: {warning}");
            }
        }
        catch (Exception e)
        {
            await Console.Error.WriteLineAsync($"godot-mcp: ending the real-time recording of {session.ProjectDir} at shutdown failed: {e.Message}");
        }
    }

    /// <summary>One session's <see cref="GodotSession.KillAtShutdownAsync"/>, a failure reported to stderr so the other kills go on.</summary>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "At the server's exit one session's failed kill, whatever it is, must not stop the others or the file release."
    )]
    private static async Task KillSessionAtShutdownAsync(GodotSession session)
    {
        try
        {
            await session.KillAtShutdownAsync();
        }
        catch (Exception e)
        {
            await Console.Error.WriteLineAsync($"godot-mcp: killing the game of {session.ProjectDir} at shutdown failed: {e.Message}");
        }
    }

    /// <summary>
    /// One session's <see cref="GodotSession.ShutdownAsync"/>, a failure reported to stderr so the others go on; a run still
    /// starting is taken off the covered set, so a later pass takes it.
    /// </summary>
    /// <returns>Whether this pass took the session; false when it handed it back. A failed stop counts as taken, so its game is killed.</returns>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "At the server's exit one session's failure, whatever it is, must not stop the others or the file release."
    )]
    private async Task<bool> ShutdownSessionAsync(GodotSession session)
    {
        try
        {
            if (await session.ShutdownAsync())
            {
                return true;
            }

            lock (_lock)
            {
                _shutDown.Remove(session);
            }

            return false;
        }
        catch (Exception e)
        {
            await Console.Error.WriteLineAsync($"godot-mcp: stopping the game of {session.ProjectDir} at shutdown failed: {e.Message}");
            return true;
        }
    }

    /// <summary>
    /// Takes this server off the armed.json of every armed folder and of its <paramref name="armUnreleased"/> ones, whose earlier
    /// release of it failed, then off the override.cfg of every folder it used, its <paramref name="unreleased"/> ones included.
    /// </summary>
    private static void ReleaseAtShutdown(GodotSession[] sessions, string[] armed, string[] unreleased, string[] armUnreleased)
    {
        foreach (string projectDir in armed.Concat(armUnreleased).Distinct(ProjectPaths.FolderComparer))
        {
            AtShutdown(projectDir, () => ArmFile.Release(projectDir));
        }

        IEnumerable<string> used = sessions.Select(session => session.ProjectDir).Concat(armed).Concat(unreleased);
        foreach (string projectDir in used.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            AtShutdown(projectDir, () => OverrideFile.Release(projectDir));
        }
    }

    /// <summary>
    /// Shuts down (<see cref="Shutdown"/>), then disposes and drops every session not still starting. One still starting past
    /// the shutdown's cap keeps its gate, which its start still releases, and stays for the process exit's pass to take.
    /// </summary>
    public void Dispose()
    {
        Shutdown();
        lock (_lock)
        {
            foreach (GodotSession session in _sessions.Values.Where(session => !session.IsStarting).ToArray())
            {
                session.Dispose();
                _sessions.Remove(session.Name);
            }
        }
    }

    /// <summary>
    /// The name a session gets: <paramref name="session"/> when given, else the project folder's name with every
    /// character outside <see cref="NameRule"/>'s set replaced by '_' and the result cut to 64 characters.
    /// </summary>
    /// <exception cref="SessionException">The given name breaks <see cref="NameRule"/>; a given name is never changed.</exception>
    internal static string NameFor(string? session, string projectPath)
    {
        CheckName(session);
        if (session is not null)
        {
            return session;
        }

        string projectDir = ProjectPaths.Normalise(projectPath);
        string folder = Path.GetFileName(projectDir);
        return SanitiseFolderName(folder.Length > 0 ? folder : projectDir);
    }

    /// <summary>
    /// The name of a folder's <paramref name="number"/>th preview session: <c>&lt;folder name&gt;.preview-&lt;n&gt;</c>, with
    /// the folder part cut so the whole name fits <see cref="NameRule"/> and the suffix stays whole.
    /// </summary>
    internal static string PreviewName(string folderName, int number) =>
        WithSuffix(folderName, string.Create(CultureInfo.InvariantCulture, $".preview-{number}"));

    /// <summary>
    /// The name of the session a scratch scene plays in: <c>&lt;prefix&gt;.scratch-&lt;scene&gt;</c>, the scene's characters
    /// outside <see cref="NameRule"/>'s set replaced by '_', the prefix part cut so the whole name fits and the scene part cut
    /// only when it alone would not. The prefix is the project folder's name, or the run's <c>options.session</c>.
    /// </summary>
    internal static string ScratchName(string prefix, string scene)
    {
        string suffix = ".scratch-" + SanitiseFolderName(scene);
        return WithSuffix(prefix, suffix.Length > 64 ? suffix[..64] : suffix);
    }

    /// <summary>
    /// Whether a scratch scene may take a name: no session holds it, or a stopped session of the same scene (folder and res://
    /// path, <paramref name="holderScene"/>) does, which it replaces. <paramref name="holderLive"/> is null when no session
    /// holds the name.
    /// </summary>
    internal static bool MayTakeScratchName(bool? holderLive, string? holderScene, string scene) =>
        holderLive is null || (holderLive == false && string.Equals(holderScene, scene, StringComparison.Ordinal));

    /// <summary>
    /// Registers a pending session for a scratch scene under <see cref="ScratchName"/> of the run's prefix, or, when a live
    /// session or another scene's session holds that, under the first of its <see cref="NumberedName"/>s from 2 that the scene
    /// may take (<see cref="MayTakeScratchName"/>): two runs of one scene, two worktrees with one folder name, and scene names
    /// that clean to the same text or share their first 55 characters each get a session of their own. It is a scratch session
    /// (<see cref="SessionSpec.Scratch"/>): quiet, the real pads live and unmuted whatever the folder's other sessions and arm
    /// run with, and never refused for differing from them.
    /// </summary>
    internal async Task<GodotSession> ReserveScratchAsync(string projectDir, string scene, string resPath, string prefix, bool held)
    {
        string owner = ProjectPaths.Normalise(projectDir) + "|" + resPath;
        string baseName = ScratchName(prefix, scene);
        SessionSpec spec = new(baseName, projectDir, SessionKind.Run, ShutOutRealGamepads: false, Quiet: true) { Scratch = true, Mute = false };
        GodotSession created = await ReserveAsync(
            spec,
            defaultName: false,
            completeUnderLock: ready => ready with { Name = FreeScratchName(baseName, owner) },
            heldByScratchRun: held
        );
        lock (_lock)
        {
            _scratchScenes[created.Name] = (owner, created);
        }

        return created;
    }

    /// <summary>
    /// The scratch name the scene takes: the base name, else its first numbered name it may take. A name's scene counts only
    /// while the session that took it for that scene still holds it, so a session started under it since is never replaced.
    /// The caller holds the lock.
    /// </summary>
    private string FreeScratchName(string baseName, string owner)
    {
        string name = baseName;
        for (int number = 2; ; number++)
        {
            GodotSession? holder = _sessions.GetValueOrDefault(name);
            string? holderScene =
                _scratchScenes.TryGetValue(name, out (string Owner, GodotSession Session) taken) && ReferenceEquals(taken.Session, holder)
                    ? taken.Owner
                    : null;
            if (MayTakeScratchName(holder?.IsLive, holderScene, owner))
            {
                return name;
            }

            name = NumberedName(baseName, number);
        }
    }

    /// <summary>
    /// A run_scratches prep, once for its scenes, under the folder's prep lock as a launch's is; the scenes then launch with
    /// prepare off.
    /// </summary>
    /// <exception cref="SessionException">The prep failed: a red build, or an import refused while a game runs on the folder.</exception>
    internal async Task<PrepResult> PrepareFolderAsync(string projectDir, CancellationToken cancellationToken)
    {
        SemaphoreSlim folderLock = PrepLock(projectDir);
        await folderLock.WaitAsync(cancellationToken);
        try
        {
            PrepContext context = new(
                projectDir,
                logger,
                () => RunningSessionNames(projectDir, except: null),
                () => HeadlessHosts.StopFolder(projectDir, "import")
            )
            {
                RetryBootCrashOnce = RetryBootCrashOnce,
                GodotVersionOf = GodotVersionOf,
            };
            return await ProjectPrep.RunAsync(context, cancellationToken);
        }
        finally
        {
            folderLock.Release();
        }
    }

    /// <summary>
    /// A prepare never prep, under the folder's prep lock as a launch's is, so the note never reads an assembly a build on the
    /// folder is writing.
    /// </summary>
    internal async Task<PrepResult> SkippedPrepAsync(string projectDir, CancellationToken cancellationToken)
    {
        SemaphoreSlim folderLock = PrepLock(projectDir);
        await folderLock.WaitAsync(cancellationToken);
        try
        {
            return PrepResult.SkippedFor(projectDir, logger);
        }
        finally
        {
            folderLock.Release();
        }
    }

    /// <summary>
    /// A folder's <paramref name="number"/>th default name, <c>&lt;folder name&gt;-&lt;n&gt;</c>, with the folder part cut so
    /// the whole name fits <see cref="NameRule"/> and the suffix stays whole.
    /// </summary>
    internal static string NumberedName(string folderName, int number) =>
        WithSuffix(folderName, string.Create(CultureInfo.InvariantCulture, $"-{number}"));

    private static string WithSuffix(string folderName, string suffix)
    {
        int keep = Math.Max(0, 64 - suffix.Length);
        return folderName.Length > keep ? folderName[..keep] + suffix : folderName + suffix;
    }

    /// <summary>A process's key fitted to <see cref="NameRule"/> as a folder name is: excluded characters become '_', cut to 64.</summary>
    internal static string FitName(string name) => SanitiseFolderName(name);

    /// <summary>
    /// Makes a folder-derived name fit <see cref="NameRule"/>: every character it excludes becomes '_', and the first 64
    /// characters are kept.
    /// </summary>
    private static string SanitiseFolderName(string folderName)
    {
        int length = Math.Min(folderName.Length, 64);
        Span<char> sanitised = stackalloc char[64];
        for (int index = 0; index < length; index++)
        {
            char character = folderName[index];
            sanitised[index] = char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-' ? character : '_';
        }

        return new string(sanitised[..length]);
    }

    /// <summary>
    /// Registers a pending preview session on the folder under the next preview name no session holds. It takes the pad and
    /// quiet settings of a live session on the folder (quiet and no shut-out when there is none), so the folder's rule that
    /// its sessions agree on them, which their one override.cfg needs, holds without refusing the preview.
    /// </summary>
    internal GodotSession ReservePreview(string projectDir)
    {
        lock (_lock)
        {
            string folderName = NameFor(null, projectDir);
            string name;
            do
            {
                _previews++;
                name = PreviewName(folderName, _previews);
            } while (_sessions.ContainsKey(name));

            ArmSettings settings = FolderSettingsForPreview(projectDir);
            SessionSpec spec = new(name, projectDir, SessionKind.Run, settings.ShutOutRealGamepads, settings.Quiet)
            {
                ProjectSettings = ProjectSettingsForPreview(projectDir),
            };
            GodotSession created = new(spec, this);
            _sessions[name] = created;
            return created;
        }
    }

    /// <summary>
    /// Writes the marked override.cfg for a starting session, with this server among its owners, unless the folder is held
    /// and already has it, or the file already lists this server with the session's settings; the folder is recorded in
    /// <see cref="OverrideFolders"/> first. A scratch session's folder is held by any other live session or the arm, so it
    /// never rewrites their file; any other session's is held by the arm or another live session that is not a scratch one,
    /// so beside scratch sessions alone it writes its own settings.
    /// </summary>
    /// <exception cref="SessionException">
    /// The project has its own override.cfg, or another live server's marked one injects another bridge or holds other settings.
    /// </exception>
    internal void WriteOverride(GodotSession session, string bridgeScript)
    {
        WriteOverrideUnlessHeld(
            session.ProjectDir,
            bridgeScript,
            new ArmSettings(session.Quiet, session.ShutOutRealGamepads, session.Mute),
            session.ProjectSettings,
            () => IsWriteHeldByOther(session)
        );

        // The file's entry for this server is now the session's, so no failed release is owed on the folder any more.
        ForgetUnreleased(session.ProjectDir);
    }

    /// <summary>
    /// Takes this server off the owners of the session's override.cfg unless the folder is held: another of its live sessions
    /// uses it, or it is armed. The file is deleted once no live server owns it. Returns whether it deleted the file. A release
    /// that fails leaves the folder owed one, which stop_project on the folder and the shutdown retry.
    /// </summary>
    /// <remarks>An editor session wrote no override.cfg, so it releases nothing and leaves the folder's file to the sessions that use it.</remarks>
    internal bool ReleaseFolder(GodotSession session)
    {
        if (session.Kind == SessionKind.Editor)
        {
            return false;
        }

        string folder = ProjectPaths.Normalise(session.ProjectDir);
        return OverrideFolders.Hold(
            $"releasing {session.ProjectDir}",
            () =>
            {
                lock (_lock)
                {
                    if (IsReleaseHeldByOther(session))
                    {
                        return false;
                    }

                    bool removed;
                    try
                    {
                        removed = OverrideFile.Release(session.ProjectDir);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        // Under the same lock as the hold test, so no session can register on the folder in between.
                        _unreleased.Add(folder);
                        throw;
                    }

                    _unreleased.Remove(folder);
                    return removed;
                }
            }
        );
    }

    /// <summary>
    /// Test seam: marks the folder owed a release, as <see cref="ReleaseFolder"/> does when its release fails, so a test can enter
    /// a state only a race reaches, such as a live session of this server on a folder still owed one. No product code calls it.
    /// </summary>
    internal void MarkReleaseOwedForTest(string projectDir)
    {
        lock (_lock)
        {
            _unreleased.Add(ProjectPaths.Normalise(projectDir));
        }
    }

    /// <summary>Drops the folder from those owed a release, once this server's entry on its override.cfg is rightful or gone.</summary>
    private void ForgetUnreleased(string projectDir)
    {
        lock (_lock)
        {
            _unreleased.Remove(ProjectPaths.Normalise(projectDir));
        }
    }

    /// <summary>Drops the folder from those owed a release of armed.json, once its file names this server rightfully or not at all.</summary>
    private void ForgetArmUnreleased(string projectDir)
    {
        lock (_lock)
        {
            _armUnreleased.Remove(ProjectPaths.Normalise(projectDir));
        }
    }

    /// <summary>The lock that lets one prep at a time build or import in a project folder.</summary>
    internal SemaphoreSlim PrepLock(string projectDir)
    {
        string folder = ProjectPaths.Normalise(projectDir);
        lock (_lock)
        {
            if (!_prepLocks.TryGetValue(folder, out SemaphoreSlim? folderLock))
            {
                folderLock = new SemaphoreSlim(1, 1);
                _prepLocks[folder] = folderLock;
            }

            return folderLock;
        }
    }

    /// <summary>
    /// The names of the sessions whose game runs on the folder (a started run, or an attached game still connected),
    /// ordered, leaving out <paramref name="except"/>. A session still starting is not counted: it waits on the folder's
    /// prep lock, so it starts its game only after a prep holding the lock has finished.
    /// </summary>
    internal IReadOnlyList<string> RunningSessionNames(string projectDir, GodotSession? except)
    {
        lock (_lock)
        {
            return
            [
                .. Ordered()
                    .Where(other =>
                        !ReferenceEquals(other, except)
                        && other.Kind != SessionKind.Process
                        && other.HasGame
                        && ProjectPaths.AreSame(other.ProjectDir, projectDir)
                    )
                    .Select(other => other.Name),
            ];
        }
    }

    /// <summary>
    /// The names of the live sessions on the folder (running, attached, or still launching or waiting to attach), ordered:
    /// every one of them has or will have the bridge's override.cfg in the folder.
    /// </summary>
    internal IReadOnlyList<string> LiveSessionNames(string projectDir)
    {
        lock (_lock)
        {
            return
            [
                .. Ordered()
                    .Where(other => other.IsLive && other.Kind != SessionKind.Process && ProjectPaths.AreSame(other.ProjectDir, projectDir))
                    .Select(other => other.Name),
            ];
        }
    }

    /// <summary>
    /// The names of the live editor sessions on the folder, ordered: a still-starting editor counts. A headless write is refused
    /// while one is open, since the editor's own copy of a scene and the file would race.
    /// </summary>
    internal IReadOnlyList<string> EditorSessionNames(string projectDir)
    {
        lock (_lock)
        {
            return
            [
                .. Ordered()
                    .Where(other => other.Kind == SessionKind.Editor && other.IsLive && ProjectPaths.AreSame(other.ProjectDir, projectDir))
                    .Select(other => other.Name),
            ];
        }
    }

    /// <summary>Drops the session from the registry, if it still holds its name.</summary>
    internal void Forget(GodotSession session)
    {
        lock (_lock)
        {
            if (_sessions.TryGetValue(session.Name, out GodotSession? held) && ReferenceEquals(held, session))
            {
                _sessions.Remove(session.Name);
            }
        }
    }

    private GodotSession? TryResolve(string? session)
    {
        lock (_lock)
        {
            return FindSession(session);
        }
    }

    /// <summary>
    /// The session stop_project stops on the folder: the named one, which must run there, else the only live one there;
    /// null when none is live there.
    /// </summary>
    /// <exception cref="SessionException">No session answers to the name, it runs another folder, or several live ones run there.</exception>
    private GodotSession? FindSessionIn(string projectDir, string? session)
    {
        lock (_lock)
        {
            if (session is not null)
            {
                GodotSession named = FindSession(session)!;
                if (named.Kind == SessionKind.Process)
                {
                    throw new SessionException($"session '{named.Name}' is a process; stop it by name with stop_project, without projectPath.");
                }

                return ProjectPaths.AreSame(named.ProjectDir, projectDir)
                    ? named
                    : throw new SessionException($"session '{named.Name}' runs {named.ProjectDir}, not projectPath {projectDir}; pass one of them.");
            }

            GodotSession[] live = LiveSessionsIn(projectDir);
            return live.Length <= 1
                ? live.FirstOrDefault()
                : throw new SessionException(
                    $"Several sessions run in {projectDir}: {string.Join(", ", live.Select(other => other.Name))}; pass session to choose one."
                );
        }
    }

    /// <summary>
    /// The live sessions on the folder stop_project with the folder stops, ordered by name: neither process nor scratch ones.
    /// The caller holds the lock.
    /// </summary>
    private GodotSession[] LiveSessionsIn(string projectDir) =>
        [
            .. Ordered()
                .Where(other =>
                    other.IsLive
                    && other.Kind != SessionKind.Process
                    && !ScratchRuns.Holds(other)
                    && ProjectPaths.AreSame(other.ProjectDir, projectDir)
                ),
        ];

    /// <summary>
    /// Who holds the folder's override.cfg and armed.json (<see cref="FolderHolders.Inspect"/>), with this server's live sessions
    /// there and whether it armed it. Takes neither the owners list's hold nor the folder's prep lock: a snapshot.
    /// </summary>
    /// <exception cref="SessionException">The path is empty or holds no project.godot.</exception>
    public FolderHoldersView Holders(string projectPath)
    {
        string projectDir = NormaliseProjectDir(projectPath);
        string[] sessions;
        bool armed;
        bool owed;
        bool armOwed;
        lock (_lock)
        {
            sessions = [.. LiveSessionsIn(projectDir).Select(session => session.Name)];
            armed = _armed.ContainsKey(projectDir);
            // As stop_project's retry judges them (RetryRelease): owed a failed release, and held by no session or arm of this server.
            bool held = IsFolderHeld(projectDir, except: null);
            owed = _unreleased.Contains(projectDir) && !held;
            armOwed = _armUnreleased.Contains(projectDir) && !held;
        }

        return FolderHolders.Inspect(projectDir, sessions, armed, OwnerProbe.Machine, new OwedReleases(owed, armOwed));
    }

    /// <summary>
    /// Stops the folder's warm headless host under the folder's prep lock, so it waits for a request running there; false,
    /// without making the pool, when the folder has none.
    /// </summary>
    private async Task<bool> StopHeadlessHostAsync(string projectDir, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _headlessHosts) is not { } hosts)
        {
            return false;
        }

        SemaphoreSlim folderLock = PrepLock(projectDir);
        await folderLock.WaitAsync(cancellationToken);
        try
        {
            return hosts.StopFolder(projectDir, "stop_project");
        }
        finally
        {
            folderLock.Release();
        }
    }

    /// <summary>
    /// The named session, else the only live one, else the only one there is, an unnamed call never answered by a session a
    /// live background scratch run holds; the caller holds the lock.
    /// </summary>
    private GodotSession? FindSession(string? session)
    {
        if (session is not null)
        {
            return _sessions.GetValueOrDefault(session)
                ?? throw new SessionException($"No session named '{session}'. Live sessions: {DescribeLive()}.{DescribeStopped()}");
        }

        GodotSession[] free = [.. _sessions.Values.Where(candidate => !ScratchRuns.Holds(candidate))];
        GodotSession[] live = [.. free.Where(candidate => candidate.IsLive)];
        if (live.Length == 1)
        {
            return live[0];
        }

        return live.Length == 0 && free.Length <= 1
            ? free.FirstOrDefault()
            : throw new SessionException(
                $"Several sessions exist (live: {DescribeLive()}); pass session to choose one. "
                    + "Pass the session run_project or attach_project returned on every call: "
                    + $"another agent's game can start at any time.{DescribeStopped()}"
            );
    }

    /// <summary>
    /// Reserves a process session: <paramref name="name"/> as given, or, with <paramref name="defaultName"/>, fitted to the
    /// name rule as a folder name is and numbered when a live session on another folder holds it. A live session of that name
    /// on the same folder refuses the start as run_project's does.
    /// </summary>
    /// <exception cref="SessionException">The name is invalid, a live session holds it, or the server is shutting down.</exception>
    internal async Task<GodotSession> ReserveProcessAsync(string name, string projectDir, bool defaultName)
    {
        string chosen = defaultName ? FitName(name) : name;
        CheckName(chosen);
        RefuseStartAtShutdown();
        SessionSpec spec = new(chosen, projectDir, SessionKind.Process, ShutOutRealGamepads: false, Quiet: false);
        return await ReserveAsync(spec, defaultName, completeUnderLock: chosen => chosen, heldByScratchRun: false);
    }

    /// <summary>
    /// Registers a new pending session under the spec's name, or under <see cref="DefaultName"/> when
    /// <paramref name="defaultName"/> says the spec's name is the folder's, then lets go of the ended session it replaces.
    /// </summary>
    /// <param name="spec">The session to reserve.</param>
    /// <param name="defaultName">Whether the spec's name is the folder's, to be numbered when another folder's session holds it.</param>
    /// <param name="completeUnderLock">
    /// Completes the spec under the registry's lock, before the checks, as an attach chooses its dormant game there.
    /// </param>
    /// <exception cref="SessionException">
    /// The name is live, <paramref name="completeUnderLock"/> refused, or the folder's live sessions rule the new one out.
    /// </exception>
    /// <param name="heldByScratchRun">
    /// Whether a background scratch run takes the session: it is marked held (<see cref="ScratchRuns.Hold"/>) before the lock
    /// is let go, so no unnamed call resolves to it even while it is pending.
    /// </param>
    private async Task<GodotSession> ReserveAsync(
        SessionSpec spec,
        bool defaultName,
        Func<SessionSpec, SessionSpec> completeUnderLock,
        bool heldByScratchRun
    )
    {
        GodotSession created;
        GodotSession? replaced;
        lock (_lock)
        {
            spec = completeUnderLock(spec);
            if (defaultName)
            {
                spec = spec with { Name = DefaultName(spec.Name, spec.ProjectDir) };
            }

            replaced = _sessions.GetValueOrDefault(spec.Name);
            CheckCanStart(spec, replaced);
            created = new GodotSession(spec, this);
            if (heldByScratchRun)
            {
                // A lock-free write, so the registry's lock never takes ScratchRuns' own.
                ScratchRuns.Hold(created);
            }

            _sessions[spec.Name] = created;
        }

        if (replaced is not null)
        {
            try
            {
                await RetireAsync(replaced);
            }
            catch
            {
                ScratchRuns.Release(created);
                Forget(created);
                created.Dispose();
                throw;
            }
        }

        return created;
    }

    /// <summary>
    /// The name a session started without one gets: the folder's name, unless a live session on another folder holds it (two
    /// worktrees of one repo share the leaf), then the first <see cref="NumberedName"/> from 2 that no live session holds. A
    /// live holder on the same folder keeps the folder's name, so the start is refused as before. The caller holds the lock.
    /// </summary>
    private string DefaultName(string folderName, string projectDir)
    {
        if (_sessions.GetValueOrDefault(folderName) is not { IsLive: true } holder || ProjectPaths.AreSame(holder.ProjectDir, projectDir))
        {
            return folderName;
        }

        for (int number = 2; ; number++)
        {
            string candidate = NumberedName(folderName, number);
            if (_sessions.GetValueOrDefault(candidate) is not { IsLive: true })
            {
                return candidate;
            }
        }
    }

    /// <summary>Refuses a session whose setting differs from the live ones' on its folder: they share one override.cfg.</summary>
    private static void CheckSameSetting(SessionSpec spec, GodotSession[] onFolder, string option, Func<GodotSession, bool> setting, bool wanted)
    {
        if (onFolder.FirstOrDefault(other => setting(other) != wanted) is { } differing)
        {
            string value = setting(differing) ? "true" : "false";
            throw new SessionException(
                $"Sessions on {spec.ProjectDir} run with {option}={value}; start this one with the same value, or stop them first."
            );
        }
    }

    private void CheckCanStart(SessionSpec spec, GodotSession? holder)
    {
        if (holder is { IsLive: true })
        {
            throw new SessionException(
                $"A session named '{holder.Name}' is live on {holder.ProjectDir}; stop_project or detach_project it, or pass another session name."
            );
        }

        if (spec.Kind is SessionKind.Process or SessionKind.Editor)
        {
            // A process or editor session shares no override.cfg with the folder's games, so their settings do not bind it.
            return;
        }

        GodotSession[] onFolder = CheckFolder(spec, except: null);
        if (spec.Kind == SessionKind.Attach && onFolder.FirstOrDefault(other => other.IsWaitingForGame && other.JoinPid == spec.JoinPid) is { } rival)
        {
            throw new SessionException(DescribeWaitingRival(spec, rival));
        }
    }

    /// <summary>
    /// Why an attach cannot wait beside <paramref name="rival"/>, which waits for the same game: a join of the same dormant game,
    /// or a second attach waiting for a launch, since the attach file is one per folder.
    /// </summary>
    private static string DescribeWaitingRival(SessionSpec spec, GodotSession rival) =>
        spec.JoinPid is int pid
            ? $"A join of the game (pid {pid}) on {spec.ProjectDir} is already waiting in session '{rival.Name}'; wait for it or let it time "
                + "out first."
            : $"Another attach on {spec.ProjectDir} is still waiting for its game; wait for it or let it time out first.";

    /// <summary>
    /// Refuses a session still starting, a process session that never started, an attached session, one that never launched,
    /// and one the folder's live sessions rule out.
    /// </summary>
    /// <exception cref="SessionException">The session cannot be restarted; an editor session never can.</exception>
    internal void CheckCanRestart(GodotSession target)
    {
        if (target.Kind == SessionKind.Editor)
        {
            throw new SessionException(EditorRestartRefusal);
        }

        if (target.IsStarting)
        {
            throw new SessionException($"session '{target.Name}' is still starting or restarting; wait for its call to return, or stop_project it.");
        }

        if (target.Kind == SessionKind.Process)
        {
            if (!target.HasProcessLaunch)
            {
                throw new SessionException(GodotSession.NothingToRestart);
            }

            return;
        }

        if (target.Kind == SessionKind.Attach)
        {
            throw new SessionException(
                $"session '{target.Name}' is attached, not started by run_project, so it cannot be restarted; detach_project, then start "
                    + "the game again yourself."
            );
        }

        if (target.LastLaunch is null)
        {
            throw new SessionException(GodotSession.NoneRunning);
        }

        SessionSpec spec = new(target.Name, target.ProjectDir, target.Kind, target.ShutOutRealGamepads, target.Quiet)
        {
            Scratch = target.Scratch,
            Mute = target.Mute,
            ProjectSettings = target.ProjectSettings,
        };
        CheckFolder(spec, except: target);
    }

    /// <summary>
    /// The live sessions on the spec's folder but <paramref name="except"/> and the scratch ones, once they are checked to
    /// share its settings; none for a scratch spec, which neither binds nor is bound by them or the arm.
    /// </summary>
    private GodotSession[] CheckFolder(SessionSpec spec, GodotSession? except)
    {
        if (spec.Scratch)
        {
            return [];
        }

        GodotSession[] onFolder =
        [
            .. _sessions.Values.Where(other => !ReferenceEquals(other, except) && BindsFolderSettings(other, spec.ProjectDir)),
        ];
        CheckSameSetting(spec, onFolder, "shutOutRealGamepads", session => session.ShutOutRealGamepads, spec.ShutOutRealGamepads);
        CheckSameSetting(spec, onFolder, "quiet", session => session.Quiet, spec.Quiet);
        CheckSameProjectSettings(spec, onFolder);
        if (_armed.TryGetValue(spec.ProjectDir, out ArmSettings? arm))
        {
            CheckArmSetting(spec.ProjectDir, "shutOutRealGamepads", arm.ShutOutRealGamepads, spec.ShutOutRealGamepads);
            CheckArmSetting(spec.ProjectDir, "quiet", arm.Quiet, spec.Quiet);
            CheckArmProjectSettings(spec);
        }

        return onFolder;
    }

    /// <summary>
    /// Refuses a session whose project settings differ from the live ones' on its folder: they share one override.cfg, and an
    /// attach takes none to agree with them.
    /// </summary>
    private static void CheckSameProjectSettings(SessionSpec spec, GodotSession[] onFolder)
    {
        if (onFolder.FirstOrDefault(other => other.ProjectSettings != spec.ProjectSettings) is not { } differing)
        {
            return;
        }

        string summary = ProjectSettingsText.Summary(differing.ProjectSettings);
        throw spec.Kind == SessionKind.Attach
            ? new SessionException(
                $"Sessions on {spec.ProjectDir} run with projectSettings={summary}; attach_project takes no projectSettings, so stop them first."
            )
            : new SessionException(
                $"Sessions on {spec.ProjectDir} run with projectSettings={summary}; start this one with the same value, or stop them first."
            );
    }

    /// <summary>Refuses a session that sets project settings on an armed folder: the arm's override.cfg carries none.</summary>
    private static void CheckArmProjectSettings(SessionSpec spec)
    {
        if (spec.ProjectSettings.Length > 0)
        {
            throw new SessionException(
                $"{spec.ProjectDir} is armed, and arm_project takes no projectSettings; disarm_project first to run with "
                    + $"projectSettings={ProjectSettingsText.Summary(spec.ProjectSettings)}."
            );
        }
    }

    /// <summary>Refuses a session whose setting differs from the folder's arm: the arm's override.cfg is the one it would share.</summary>
    private static void CheckArmSetting(string projectDir, string option, bool armed, bool wanted)
    {
        if (armed != wanted)
        {
            throw new SessionException(
                $"{projectDir} is armed with {option}={(armed ? "true" : "false")}; start this session with the same value, or "
                    + "disarm_project first."
            );
        }
    }

    /// <summary>
    /// Whether the folder is already armed with <paramref name="wanted"/>, once it is checked that it is not armed with other
    /// settings and that its live sessions run with the same ones.
    /// </summary>
    /// <exception cref="SessionException">The folder is armed with other settings, or its live sessions run with other ones.</exception>
    private bool IsArmedAlready(string projectDir, ArmSettings wanted)
    {
        lock (_lock)
        {
            if (_armed.TryGetValue(projectDir, out ArmSettings? armed))
            {
                return armed == wanted
                    ? true
                    : throw new SessionException(
                        $"{projectDir} is already armed with quiet={Flag(armed.Quiet)}, shutOutRealGamepads={Flag(armed.ShutOutRealGamepads)} "
                            + $"and mute={Flag(armed.Mute)}; disarm_project first to arm it with other settings."
                    );
            }

            GodotSession[] onFolder = [.. _sessions.Values.Where(other => BindsFolderSettings(other, projectDir))];
            CheckSessionsForArm(projectDir, onFolder, "shutOutRealGamepads", session => session.ShutOutRealGamepads, wanted.ShutOutRealGamepads);
            CheckSessionsForArm(projectDir, onFolder, "quiet", session => session.Quiet, wanted.Quiet);
            CheckSessionsArmProjectSettings(projectDir, onFolder);

            // Recorded with the check, under one lock, so a session reserved while the files are written meets the arm's settings.
            _armed[projectDir] = wanted;
            return false;
        }
    }

    /// <summary>
    /// An attach's pad, quiet and mute settings: each the request's when given, else the value of this server's arm on the
    /// folder, else false.
    /// </summary>
    private ArmSettings AttachSettings(string projectDir, AttachRequest request)
    {
        ArmSettings arm;
        lock (_lock)
        {
            arm = _armed.GetValueOrDefault(projectDir) ?? new ArmSettings(Quiet: false, ShutOutRealGamepads: false, Mute: false);
        }

        return new ArmSettings(
            Quiet: request.Quiet ?? arm.Quiet,
            ShutOutRealGamepads: request.ShutOutRealGamepads ?? arm.ShutOutRealGamepads,
            Mute: request.Mute ?? arm.Mute
        );
    }

    /// <summary>Refuses an arm whose setting differs from the live sessions' on its folder: they share one override.cfg.</summary>
    private static void CheckSessionsForArm(string projectDir, GodotSession[] onFolder, string option, Func<GodotSession, bool> setting, bool wanted)
    {
        if (onFolder.FirstOrDefault(other => setting(other) != wanted) is { } differing)
        {
            throw new SessionException(
                $"Sessions on {projectDir} run with {option}={Flag(setting(differing))}; arm it with the same value, or stop them first."
            );
        }
    }

    /// <summary>Refuses an arm beside a live session that runs with project settings: the arm's override.cfg carries none.</summary>
    private static void CheckSessionsArmProjectSettings(string projectDir, GodotSession[] onFolder)
    {
        if (onFolder.FirstOrDefault(other => other.ProjectSettings.Length > 0) is { } differing)
        {
            throw new SessionException(
                $"Sessions on {projectDir} run with projectSettings={ProjectSettingsText.Summary(differing.ProjectSettings)}; "
                    + "arm_project takes no projectSettings, so stop them first."
            );
        }
    }

    private static string Flag(bool value) => value ? "true" : "false";

    /// <summary>
    /// Writes the folder's override.cfg (unless live sessions on it already have it), hides it from git and writes its
    /// armed.json, then records the arm; a failure after the override was written releases it again.
    /// </summary>
    private void ArmFolder(string projectDir, string bridgeScript, ArmSettings settings)
    {
        try
        {
            WriteOverrideUnlessHeld(
                projectDir,
                bridgeScript,
                settings,
                projectSettings: "",
                () => HasLiveNonScratchSessionOn(projectDir, except: null)
            );
            GitExclude.Ensure(projectDir, OverrideFile.FileName, logger);
            OverrideFolders.Hold($"arming {projectDir}", () => ArmFile.Write(projectDir, settings));
            ForgetUnreleased(projectDir);
            ForgetArmUnreleased(projectDir);
        }
        catch
        {
            lock (_lock)
            {
                _armed.Remove(projectDir);
            }

            ReleaseAfterFailedArm(projectDir);
            throw;
        }
    }

    /// <summary>
    /// Releases the override.cfg an arm wrote before it failed, leaving the folder owed that release when the release itself
    /// fails and logging it, so the arm's own error reaches the caller.
    /// </summary>
    private void ReleaseAfterFailedArm(string projectDir)
    {
        try
        {
            OverrideFolders.Hold(
                $"releasing {projectDir}",
                () =>
                {
                    lock (_lock)
                    {
                        if (!HasLiveSessionOn(projectDir, except: null))
                        {
                            ReleaseOverride(projectDir);
                        }
                    }
                }
            );
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            lock (_lock)
            {
                _unreleased.Add(ProjectPaths.Normalise(projectDir));
            }

            Log.CleanupFailed(logger, e, OverrideFile.FileName, projectDir);
        }
    }

    private ArmState DescribeArm(string projectDir, ArmSettings settings) =>
        new(projectDir, settings.Quiet, settings.ShutOutRealGamepads, settings.Mute, Dormant.List(projectDir));

    /// <summary>
    /// The dormant game an attach joins: <paramref name="pid"/> when given, which must be one of the folder's; else the only
    /// one; else none, and the attach waits for a game launched after it.
    /// </summary>
    /// <exception cref="SessionException">The given pid is not a dormant game on the folder, or several wait and none was given.</exception>
    private int? ChooseDormantGame(string projectDir, int? pid)
    {
        IReadOnlyList<DormantGame> dormant = Dormant.List(projectDir);
        if (pid is int wanted)
        {
            return dormant.Any(game => game.Pid == wanted) ? wanted : throw new SessionException(DescribeNotDormant(projectDir, wanted, dormant));
        }

        return dormant.Count switch
        {
            0 => null,
            1 => dormant[0].Pid,
            _ => throw new SessionException(
                $"{dormant.Count} dormant games wait on {projectDir}: {DescribeDormant(dormant)}. Pass options.pid to choose one."
            ),
        };
    }

    private static string DescribeNotDormant(string projectDir, int pid, IReadOnlyList<DormantGame> dormant)
    {
        string waiting =
            dormant.Count == 0 ? $"No dormant game waits on {projectDir}." : $"The dormant games on {projectDir} are: {DescribeDormant(dormant)}.";
        return $"No dormant game with pid {pid} waits on {projectDir}. {waiting} A game started before arm_project, or on a folder that is "
            + "not armed, has no bridge to join: relaunch it while the folder is armed.";
    }

    /// <summary>"pid N, started &lt;UTC ISO time&gt;" for each game, separated by "; ".</summary>
    private static string DescribeDormant(IEnumerable<DormantGame> dormant) =>
        string.Join(
            "; ",
            dormant.Select(game =>
                string.Create(CultureInfo.InvariantCulture, $"pid {game.Pid}, started {game.StartedAt.UtcDateTime:yyyy-MM-ddTHH:mm:ss.fffZ}")
            )
        );

    /// <summary>
    /// The pad and quiet settings a preview takes: those of a live session on the folder that is not a scratch one, else the
    /// folder's arm, else quiet with the real pads live.
    /// </summary>
    private ArmSettings FolderSettingsForPreview(string projectDir)
    {
        GodotSession? onFolder = _sessions.Values.FirstOrDefault(other => BindsFolderSettings(other, projectDir));
        if (onFolder is not null)
        {
            return new ArmSettings(onFolder.Quiet, onFolder.ShutOutRealGamepads, onFolder.Mute);
        }

        return _armed.GetValueOrDefault(projectDir) ?? new ArmSettings(Quiet: true, ShutOutRealGamepads: false, Mute: false);
    }

    /// <summary>The project settings a preview takes: those of the first live session on the folder that binds its settings, else none.</summary>
    private string ProjectSettingsForPreview(string projectDir) =>
        _sessions.Values.FirstOrDefault(other => BindsFolderSettings(other, projectDir))?.ProjectSettings ?? "";

    /// <summary>
    /// Writes the marked override.cfg with this server among its owners, unless <paramref name="held"/> says this server
    /// already holds the folder and the file is there, or the file already lists this server with these settings; the folder
    /// is recorded in <see cref="OverrideFolders"/> first. <paramref name="projectSettings"/> follows the bridge's lines, and is
    /// empty for a write that is not a run's, as an arm's is.
    /// </summary>
    /// <exception cref="SessionException">
    /// The project has its own override.cfg, or another live server's marked one injects another bridge or holds other settings.
    /// </exception>
    private void WriteOverrideUnlessHeld(string projectDir, string bridgeScript, ArmSettings settings, string projectSettings, Func<bool> held) =>
        OverrideFolders.RecordWhile(
            projectDir,
            () =>
            {
                lock (_lock)
                {
                    string? text = OverrideFile.ReadText(projectDir);
                    if (
                        text is not null
                        && OverrideFile.IsMarked(text)
                        && (
                            held()
                            || OverrideFile.SetsForThisServer(
                                text,
                                bridgeScript,
                                settings.ShutOutRealGamepads,
                                settings.Quiet,
                                LaunchesUnfocused,
                                projectSettings
                            )
                        )
                    )
                    {
                        return;
                    }

                    OverrideFile.Write(projectDir, bridgeScript, settings.ShutOutRealGamepads, settings.Quiet, LaunchesUnfocused, projectSettings);
                }
            }
        );

    /// <summary>
    /// A preview's prep under the folder's prep lock, as a launch's is. Passing <paramref name="limit"/> stops it, with its
    /// whole process tree, and refuses the preview with where the logs are and how to prepare the project beforehand.
    /// </summary>
    /// <exception cref="SessionException">The prep failed, or it passed the preview's limit.</exception>
    private async Task<PrepResult> PrepareForPreviewAsync(GodotSession session, LoadDeadline limit, CancellationToken caller)
    {
        string projectDir = session.ProjectDir;
        SemaphoreSlim folderLock = PrepLock(projectDir);
        try
        {
            await folderLock.WaitAsync(limit.Token);
            try
            {
                PrepContext context = new(
                    projectDir,
                    logger,
                    () => RunningSessionNames(projectDir, session),
                    () => HeadlessHosts.StopFolder(projectDir, "import")
                )
                {
                    RetryBootCrashOnce = RetryBootCrashOnce,
                    GodotVersionOf = GodotVersionOf,
                };
                return await ProjectPrep.RunAsync(context, limit.Token);
            }
            finally
            {
                folderLock.Release();
            }
        }
        catch (OperationCanceledException e) when (!caller.IsCancellationRequested)
        {
            throw new SessionException(
                $"The prep of {projectDir} (its C# build or Godot import) did not finish within preview_scene's "
                    + $"{PreviewLimit.TotalSeconds:0} s{BackstopClauseOf(limit)}, so it was stopped with its whole process tree and the "
                    + "scene was not shown. "
                    + $"Its logs are in {ProjectPrep.LogFolder(projectDir)}. Run run_project or validate first to build and import, "
                    + "or pass prepare: never.",
                e
            );
        }
    }

    /// <summary>The backstop clause of a preview's limit when its backstop ended it; empty when its ceiling did.</summary>
    private static string BackstopClauseOf(LoadDeadline limit) => limit.Reason == DeadlineReason.Backstop ? limit.BackstopClause() : string.Empty;

    /// <summary>Stops a preview's game if it runs, then forgets the session and lets go of it as a replaced session is.</summary>
    private async Task EndPreviewAsync(GodotSession session)
    {
        if (session.HasGame)
        {
            try
            {
                await session.StopAsync(CancellationToken.None);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.OverrideRemovalFailed(logger, e, session.ProjectDir);
            }
        }

        Forget(session);
        await RetireAsync(session);
    }

    private async Task RetireAsync(GodotSession replaced)
    {
        await replaced.RetireAsync();
        try
        {
            ReleaseFolder(replaced);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.OverrideRemovalFailed(logger, e, replaced.ProjectDir);
        }

        replaced.Dispose();
    }

    /// <summary>
    /// The release test: whether the session's folder is held by something else of this server, so its override.cfg must stay:
    /// another live session, scratch ones included, or its arm. The caller holds the lock.
    /// </summary>
    private bool IsReleaseHeldByOther(GodotSession session) => IsFolderHeld(session.ProjectDir, session);

    /// <summary>
    /// Whether a live session but <paramref name="except"/>, scratch ones included, or this server's arm holds the folder, so its
    /// override.cfg must stay. The caller holds the lock.
    /// </summary>
    private bool IsFolderHeld(string projectDir, GodotSession? except) => HasLiveSessionOn(projectDir, except) || _armed.ContainsKey(projectDir);

    /// <summary>
    /// The write test: whether the session's folder is held by something else of this server whose override.cfg it must not
    /// rewrite. A scratch session's is held as for a release; any other's by its arm or another live session that is not a
    /// scratch one. The caller holds the lock.
    /// </summary>
    private bool IsWriteHeldByOther(GodotSession session) =>
        session.Scratch
            ? IsReleaseHeldByOther(session)
            : HasLiveNonScratchSessionOn(session.ProjectDir, session) || _armed.ContainsKey(session.ProjectDir);

    /// <summary>Whether a live session but <paramref name="except"/>, scratch ones included, uses the folder. The caller holds the lock.</summary>
    private bool HasLiveSessionOn(string projectDir, GodotSession? except) => _sessions.Values.Any(session => IsLiveOn(session, projectDir, except));

    /// <summary>Whether a live session but <paramref name="except"/> that is not a scratch one uses the folder. The caller holds the lock.</summary>
    private bool HasLiveNonScratchSessionOn(string projectDir, GodotSession? except) =>
        _sessions.Values.Any(session => !ReferenceEquals(session, except) && BindsFolderSettings(session, projectDir));

    /// <summary>
    /// Whether the session binds, and is bound by, the folder's quiet and pad settings, which its one override.cfg carries: a live
    /// session on the folder that is neither a process session nor a scratch one.
    /// </summary>
    private static bool BindsFolderSettings(GodotSession session, string projectDir) =>
        !session.Scratch && IsLiveOn(session, projectDir, except: null);

    private static bool IsLiveOn(GodotSession session, string projectDir, GodotSession? except) =>
        !ReferenceEquals(session, except)
        && session.Kind is not (SessionKind.Process or SessionKind.Editor)
        && session.IsLive
        && ProjectPaths.AreSame(session.ProjectDir, projectDir);

    /// <summary>
    /// The process session <paramref name="session"/> names, else the only live one; null for any other session, an unknown
    /// name or several live ones. batch_drive uses it to refuse a tool step on a process before the tool runs.
    /// </summary>
    internal GodotSession? ProcessSession(string? session)
    {
        lock (_lock)
        {
            if (session is not null)
            {
                return _sessions.GetValueOrDefault(session) is { Kind: SessionKind.Process } named ? named : null;
            }

            GodotSession[] live = [.. _sessions.Values.Where(candidate => candidate.IsLive && !ScratchRuns.Holds(candidate))];
            return live is [{ Kind: SessionKind.Process } only] ? only : null;
        }
    }

    private IEnumerable<GodotSession> Ordered() => _sessions.Values.OrderBy(session => session.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>The live sessions' names, ordered and comma-separated, or "none".</summary>
    private string DescribeLive()
    {
        string[] names = [.. Ordered().Where(session => session.IsLive).Select(session => session.Name)];
        return names.Length == 0 ? "none" : string.Join(", ", names);
    }

    /// <summary>" N stopped (…)", counting the stopped sessions and saying how to list them; empty when none is stopped.</summary>
    private string DescribeStopped()
    {
        int stopped = _sessions.Values.Count(session => !session.IsLive);
        return stopped == 0 ? string.Empty : $" {stopped} stopped (list_sessions with includeStopped: true lists them).";
    }

    private static SessionInfo Describe(GodotSession session) =>
        new(session.Name, session.ProjectDir, KindName(session.Kind), session.IsLive, session.ProcessId, session.GameProcessId)
        {
            Recording = session.RecordingState,
            GameStartTime = session.GameStartTime,
        };

    /// <summary>The kind as list_sessions names it.</summary>
    internal static string KindName(SessionKind kind) =>
        kind switch
        {
            SessionKind.Run => "run",
            SessionKind.Attach => "attach",
            SessionKind.Process => "process",
            SessionKind.Editor => "editor",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown session kind."),
        };

    private static void CheckName(string? session)
    {
        if (session is not null && !ValidName().IsMatch(session))
        {
            throw new SessionException($"session '{session}' is not a valid name: {NameRule}.");
        }
    }

    /// <exception cref="SessionException">The path is empty or holds no project.godot.</exception>
    internal static string NormaliseProjectDir(string projectPath)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
        {
            throw new SessionException("projectPath is empty. Pass the folder that holds the project's project.godot.");
        }

        string projectDir = ProjectPaths.Normalise(projectPath);
        return File.Exists(Path.Combine(projectDir, "project.godot"))
            ? projectDir
            : throw new SessionException($"{projectDir} holds no project.godot. Pass the folder that holds the project's project.godot.");
    }

    private static void AtShutdown(string projectDir, Func<bool> release)
    {
        try
        {
            release();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Logging may already be torn down while the process exits, so this goes straight to stderr.
            Console.Error.WriteLine($"godot-mcp: cleanup of {projectDir} at shutdown failed: {e.Message}");
        }
    }

    [GeneratedRegex(@"\A[A-Za-z0-9._-]{1,64}\z")]
    private static partial Regex ValidName();
}

/// <summary>
/// One entry of list_sessions: <see cref="ProcessId"/> is the process the server started (the Godot_console.exe wrapper on
/// Windows; null for an attach), <see cref="GameProcessId"/> the game's own, from its bridge's hello (null until then);
/// <see cref="Recording"/> is set for a session whose latest run records with Movie Maker, and for one with a real-time
/// recording running, or finished and not yet returned by a stop (<see cref="GodotSession.RecordingState"/>).
/// </summary>
internal sealed record SessionInfo(string Name, string ProjectPath, string Kind, bool Live, int? ProcessId, int? GameProcessId)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RecordingResult? Recording { get; init; }

    /// <summary>The game's creation time (<see cref="GodotSession.GameStartTime"/>); not part of list_sessions.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? GameStartTime { get; init; }
}

/// <summary>
/// What attach_project asks for: the project, the new session's name (the folder's when null), how long to wait for the game,
/// its pad and quiet settings (the arm's when null on a folder this server armed, else false), and the dormant game to join
/// (the only one when null, if any).
/// </summary>
internal sealed record AttachRequest(string ProjectPath, string? Session, TimeSpan Wait, bool? ShutOutRealGamepads, bool? Quiet, int? Pid)
{
    /// <summary>
    /// Whether the bridge mutes the game's Master bus: the arm's when null on a folder this server armed, else false. Unlike
    /// quiet it may differ from the arm's and from the folder's other sessions: it is the game's alone.
    /// </summary>
    public bool? Mute { get; init; }
}
