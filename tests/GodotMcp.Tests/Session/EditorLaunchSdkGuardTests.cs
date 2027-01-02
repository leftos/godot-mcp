using System.Collections.Concurrent;
using System.Diagnostics;
using GodotMcp.Server.Session;
using GodotMcp.Server.Tools;
using GodotMcp.Server.Wire;
using GodotMcp.Tests.Wire;
using GodotMcp.TestSupport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GodotMcp.Tests.Session;

/// <summary>
/// run_editor refuses to open a project whose Godot.NET.Sdk is another major.minor than the server's Godot, with prepare on
/// or off, before any prep or process; a plain game launch of the same project is not judged by that guard and starts. Every
/// launch, a restart's included, is refused on a Godot older than the project asks for.
/// </summary>
[Collection(LaunchRefusesNoGlTests.GodotPathCollection)]
public sealed class EditorLaunchSdkGuardTests : IAsyncDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string? _configuredGodot = Environment.GetEnvironmentVariable(Installation.GodotPathVariable);
    private readonly string _godot = typeof(EditorLaunchSdkGuardTests).Assembly.Location;
    private readonly BridgeListener _listener = new(NullLogger<BridgeListener>.Instance);
    private readonly RecordingLogger<GodotSession> _log = new();
    private readonly SessionRegistry _sessions;
    private readonly ConcurrentQueue<FakeRun> _launched = new();
    private int _processesStarted;

    public EditorLaunchSdkGuardTests()
    {
        Environment.SetEnvironmentVariable(Installation.GodotPathVariable, _godot);
        _sessions = NewRegistry(_ => "4.8.stable.mono.official", _log);
    }

    public async ValueTask DisposeAsync()
    {
        Environment.SetEnvironmentVariable(Installation.GodotPathVariable, _configuredGodot);
        foreach (FakeRun run in _launched)
        {
            await run.EndAsync();
        }

        DateTime guard = DateTime.UtcNow + RegistryHarness.HangGuard;
        while (_sessions.List(includeStopped: true).Any(session => session.Live))
        {
            Assert.True(DateTime.UtcNow < guard, "a stopped run's exit was not taken within its hang guard");
            await Task.Delay(20);
        }

        foreach (FakeRun run in _launched)
        {
            run.Dispose();
        }

        _sessions.Dispose();
        _listener.Dispose();
        _temp.Dispose();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OpeningTheEditorOnAProjectOfAnotherMajorMinorIsRefusedBeforeAnyPrepOrProcess(bool prepare)
    {
        string game = Project();
        LaunchRequest request = new(game, null, [], [], Quiet: false, ShutOutRealGamepads: false, Prepare: prepare);

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() =>
            _sessions.LaunchEditorAsync(request, "editor", TestContext.Current.CancellationToken)
        );

        string csproj = Path.Combine(game, "Game.csproj");
        Assert.Equal(
            $"{csproj} is on Godot.NET.Sdk 4.7.2, and the server's Godot ({_godot}) is 4.8: opening the editor would rewrite the "
                + "project file for 4.8, so Godot was not started. Point GODOT_PATH at a Godot 4.7 console executable, or change "
                + "the project's version on purpose by opening it once in the Godot 4.8 editor.",
            refused.Message
        );
        Assert.Equal(0, _processesStarted);
    }

    [Fact]
    public async Task APlainGameLaunchOfTheSameProjectIsNotJudgedAndStarts()
    {
        string game = Project();
        LaunchRequest request = new(game, null, [], [], Quiet: false, ShutOutRealGamepads: false, Prepare: false);

        Task<LaunchResult> launch = _sessions.LaunchAsync(request, "game", TestContext.Current.CancellationToken);
        FakeRun run = await StartedAsync(launch);
        using FakeBridge bridge = await FakeBridge.DialAsync(_listener.Port, run.Token, game, TestContext.Current.CancellationToken);
        LaunchResult started = await launch.WaitAsync(RegistryHarness.HangGuard, TestContext.Current.CancellationToken);

        Assert.Equal(game, started.ProjectPath);
        Assert.Equal(1, _processesStarted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AGameLaunchOnAnOlderGodotThanTheProjectWasSavedByIsRefusedBeforeAnyProcess(bool prepare)
    {
        string game = Project(features: "4.9");
        LaunchRequest request = new(game, null, [], [], Quiet: false, ShutOutRealGamepads: false, Prepare: prepare);

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() =>
            _sessions
                .LaunchAsync(request, "game", TestContext.Current.CancellationToken)
                .WaitAsync(RegistryHarness.HangGuard, TestContext.Current.CancellationToken)
        );

        Assert.Equal(FloorRefusal(game), refused.Message);
        Assert.Equal(0, _processesStarted);
    }

    [Fact]
    public async Task ARestartOnAnOlderGodotIsRefusedWithItsOldGameStillRunning()
    {
        string game = Project();
        LaunchRequest request = new(game, null, [], [], Quiet: false, ShutOutRealGamepads: false, Prepare: false);
        Task<LaunchResult> launch = _sessions.LaunchAsync(request, "game", TestContext.Current.CancellationToken);
        FakeRun run = await StartedAsync(launch);
        using FakeBridge bridge = await FakeBridge.DialAsync(_listener.Port, run.Token, game, TestContext.Current.CancellationToken);
        await launch.WaitAsync(RegistryHarness.HangGuard, TestContext.Current.CancellationToken);
        Project(features: "4.9");

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() =>
            _sessions
                .RestartAsync("game", prepare: false, TestContext.Current.CancellationToken)
                .WaitAsync(RegistryHarness.HangGuard, TestContext.Current.CancellationToken)
        );

        Assert.Equal(FloorRefusal(game), refused.Message);
        Assert.False(run.Process.HasExited, "the refused restart stopped the old game");
        Assert.True(Assert.Single(_sessions.List(includeStopped: false)).Live);
        Assert.Equal(1, _processesStarted);
    }

    [Theory]
    [InlineData("4.7.2", "is on Godot.NET.Sdk 4.7.2")]
    [InlineData("4.8.0", "was last saved by Godot 4.9")]
    public async Task AnEditorLaunchIsJudgedByTheSdkGuardFirstAndThenByTheProjectsVersion(string sdk, string reason)
    {
        string game = Project(features: "4.9", sdk);
        LaunchRequest request = new(game, null, [], [], Quiet: false, ShutOutRealGamepads: false, Prepare: false);

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() =>
            _sessions
                .LaunchEditorAsync(request, "editor", TestContext.Current.CancellationToken)
                .WaitAsync(RegistryHarness.HangGuard, TestContext.Current.CancellationToken)
        );

        Assert.Contains(reason, refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, _processesStarted);
    }

    [Fact]
    public async Task APreviewOfAProjectAskingForAnotherGodotIsRefusedBeforeItsBuild()
    {
        string game = Project();
        string profile = Path.Combine(game, ProjectProfile.FileName);
        File.WriteAllText(profile, """{ "godot": "3.0" }""");
        LaunchRequest request = new(game, "res://main.tscn", [], [], Quiet: true, ShutOutRealGamepads: false, Prepare: true) { Preview = true };

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() =>
            _sessions.PreviewAsync(request, (_, _, _) => Task.FromResult(0), TestContext.Current.CancellationToken)
        );

        Assert.False(File.Exists(Path.Combine(ProjectPrep.LogFolder(game), "build.log")), "the preview built before it was refused");
        Assert.StartsWith($"{profile} asks for Godot 3.0 (\"godot\"), and the server's Godot (", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, _processesStarted);
    }

    [Fact]
    public async Task AGameLaunchWhoseDueImportWouldRewriteTheProjectIsRefusedBeforeAnyProcess()
    {
        string game = DueImportGame();
        LaunchRequest request = new(game, null, [], [], Quiet: false, ShutOutRealGamepads: false, Prepare: true);

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() =>
            _sessions.LaunchAsync(request, "game", TestContext.Current.CancellationToken)
        );

        Assert.Contains("is 4.8: an import would rewrite the project file for 4.8", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, _processesStarted);
    }

    [Fact]
    public async Task AnEditorLaunchWithADueImportAndUnreadableVersionLogsTheWarningOnce()
    {
        string game = DueImportGame();
        RecordingLogger<GodotSession> log = new();
        using SessionRegistry sessions = NewRegistry(_ => null, log);
        LaunchRequest request = new(game, null, [], [], Quiet: false, ShutOutRealGamepads: false, Prepare: true);

        _ = await Assert.ThrowsAnyAsync<SessionException>(() => sessions.LaunchEditorAsync(request, "editor", TestContext.Current.CancellationToken));

        Assert.Single(
            log.Warnings,
            warning => warning == $"Could not read the Godot version of {_godot}, so the project's Godot.NET.Sdk version was not checked against it."
        );
    }

    private SessionRegistry NewRegistry(Func<string, string?> versionOf, ILogger<GodotSession> logger) =>
        new(_listener, logger)
        {
            GodotVersionOf = versionOf,
            RunProcessFactory = Launch,
            OverrideFolders = new OverrideFolders(_temp.Combine("override-folders.txt"), TextWriter.Null),
            Dormant = new DormantGames(_ => new ProcessStart(Exists: true, StartTime: null), TextWriter.Null),
        };

    private FakeRun Launch(ProcessStartInfo startInfo, bool _)
    {
        Interlocked.Increment(ref _processesStarted);
        FakeRun run = new(startInfo);
        _launched.Enqueue(run);
        return run;
    }

    private async Task<FakeRun> StartedAsync(Task<LaunchResult> launch)
    {
        await RegistryHarness.WaitUntilAsync(() => !_launched.IsEmpty, launch);
        return _launched.First();
    }

    private string FloorRefusal(string game) =>
        $"{Path.Combine(game, "project.godot")} was last saved by Godot 4.9 (config/features), and the server's Godot ({_godot}) is 4.8, "
        + "which is older, so Godot was not started. Point GODOT_PATH at a Godot 4.9 console executable, or name the version to run on "
        + "as \"godot\": \"4.8\" in godot-mcp.json.";

    /// <summary>Writes the project, last saved by the Godot <paramref name="features"/> names, or by none when it is null.</summary>
    private string Project(string? features = null, string sdk = "4.7.2")
    {
        string game = _temp.Combine("game");
        Directory.CreateDirectory(game);
        string saved = features is null ? string.Empty : $"config/features=PackedStringArray(\"{features}\")\n";
        File.WriteAllText(Path.Combine(game, "project.godot"), $"config_version=5\n\n[application]\n\nconfig/name=\"Game\"\n{saved}");
        File.WriteAllText(Path.Combine(game, "Game.csproj"), $"<Project Sdk=\"Godot.NET.Sdk/{sdk}\" />");
        return game;
    }

    /// <summary>The project with an import due and its assembly recorded current, so the prep's build is up to date.</summary>
    private string DueImportGame()
    {
        string game = Project();
        File.WriteAllText(Path.Combine(game, "main.gd"), "extends Node\n");
        File.WriteAllText(Path.Combine(game, "main.gd.uid"), "uid://bq3lfv6wdnbx8\n");
        ProjectPrepFixtures.WriteFile(PrepScan.AssemblyPath(game, "Game"), "dll", ProjectPrepFixtures.Built);
        ProjectPrepFixtures.RecordBuild(game);
        return game;
    }

    /// <summary>A stand-in game process that runs until killed, so the launch has a pid and an exit.</summary>
    private sealed class FakeRun : IRunProcess, IDisposable
    {
        private Action? _ended;
        private int _endedOnce;

        public FakeRun(ProcessStartInfo startInfo)
        {
            StartInfo = startInfo;
            Process = RegistryHarness.StartStandInGame();
            Process.EnableRaisingEvents = true;
            Process.Exited += (_, _) => EndOutput();
        }

        public ProcessStartInfo StartInfo { get; }

        public Process Process { get; }

        /// <summary>The token the run's bridge must prove itself with.</summary>
        public string Token => StartInfo.Environment[GodotCommandLine.TokenVariable]!;

        public void Start() { }

        public void BeginRead(Action<string> stdout, Action<string> stderr, Action ended) => _ended = ended;

        public void CancelRead() { }

        /// <summary>Kills the child, waits for it to be gone and lets the run's output end.</summary>
        public async Task EndAsync()
        {
            if (!Process.HasExited)
            {
                Process.Kill(entireProcessTree: true);
            }

            await Process.WaitForExitAsync().WaitAsync(RegistryHarness.HangGuard);
            EndOutput();
        }

        public void Dispose() => Process.Dispose();

        private void EndOutput()
        {
            if (_ended is { } ended && Interlocked.Increment(ref _endedOnce) == 1)
            {
                ended();
            }
        }
    }
}
