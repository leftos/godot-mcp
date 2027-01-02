using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using GodotMcp.IntegrationTests.Fixtures;
using GodotMcp.Server.Session;
using GodotMcp.Server.Tools;
using ModelContextProtocol;

namespace GodotMcp.IntegrationTests;

/// <summary>
/// A timed-out request told apart as a stuck main thread or a busy one, and stop_project killing a stuck game at once, against
/// the InputProbe in the real Godot.
/// </summary>
public sealed partial class WatchdogTests : IAsyncDisposable
{
    // A hang guard: it also covers the class's reset, which can relaunch the game, and each call's own allowances.
    private const int TestTimeoutMs = TestTimeouts.OwnLaunchMs;

    // Blocks the main thread for twice the test's own timeout, so however late a busy machine lets a stop decide, the game is
    // still stuck: only a kill ends it.
    private static readonly string BlockMainThread = $"OS.delay_msec({2 * TestTimeoutMs})\n\treturn true";
    private readonly ProbeProject _probe = new();

    // For the tests whose game blocks its main thread for 30 min: the stop must judge it silent at the server's own 2 s.
    private readonly SessionHarness _harness = new(launchesUnfocused: false, productionGraces: false, silenceWait: _ => HangProbe.PingTimeout);

    // For the tests whose game is healthy: the stop's ping waits a hang guard in minutes, so a starved game is never killed as
    // silent.
    private readonly SessionHarness _patient = new(launchesUnfocused: false, productionGraces: false);

    public async ValueTask DisposeAsync()
    {
        await _harness.DisposeAsync();
        await _patient.DisposeAsync();
        _probe.Dispose();
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AStuckMainThreadIsReportedAsStuck()
    {
        LaunchResult launched = await LaunchAsync(_harness, TestContext.Current.CancellationToken);

        McpException timedOut = await Assert.ThrowsAsync<McpException>(() => RunScriptAsync(_harness, BlockMainThread, 2000));

        Assert.StartsWith(
            "'run_script' timed out after 2000 ms and the game did not answer a ping within 2 s: its main thread is stuck.\nProcess ",
            timedOut.Message,
            StringComparison.Ordinal
        );
        Match state = ProcessLine().Match(timedOut.Message);
        Assert.True(state.Success, timedOut.Message);
        int pid = int.Parse(state.Groups["pid"].Value, CultureInfo.InvariantCulture);
        Assert.NotEqual(launched.ProcessId, pid);
        using var wrapper = Process.GetProcessById(launched.ProcessId);
        using var game = Process.GetProcessById(pid);
        Assert.Equal(wrapper.ProcessName.Replace("_console", string.Empty, StringComparison.OrdinalIgnoreCase), game.ProcessName);
        Assert.InRange(long.Parse(state.Groups["cpu"].Value, CultureInfo.InvariantCulture), 0, 250);
        Assert.Equal("Wait", state.Groups["state"].Value);
        Assert.Contains("\nLast stderr lines:\n", timedOut.Message, StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ASlowScriptOnALiveThreadIsStopped()
    {
        await LaunchAsync(_patient, TestContext.Current.CancellationToken);

        McpException timedOut = await Assert.ThrowsAsync<McpException>(() =>
            RunScriptAsync(_patient, "await scene_tree.create_timer(10.0).timeout\n\treturn true", 1000)
        );

        Assert.Equal(
            "run_script timed out after 1 s and was stopped: its coroutine will not resume. A coroutine it "
                + "awaited on another object, such as a node's own method, keeps running; restart_project stops everything; "
                + "a script that needs longer can raise timeoutMs.",
            timedOut.Message
        );
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task StopKillsAStuckGameAtOnce()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await LaunchAsync(_harness, TestContext.Current.CancellationToken);

        // The timed-out call's own probe proves the main thread is inside the delay before stop is asked.
        McpException timedOut = await Assert.ThrowsAsync<McpException>(() => RunScriptAsync(_harness, BlockMainThread, 1000));
        Assert.Contains("its main thread is stuck", timedOut.Message, StringComparison.Ordinal);
        StopResult stopped = await _harness.Sessions.StopAsync(null, cancellation);

        Assert.True(stopped.Killed);
        // The slow path a stuck game's stop rules out is the graceful one: a quit asked, then its grace, before the same kill. Its
        // reason says it was killed when the ping went unanswered, without a quit asked.
        Assert.Equal(GameKillReason.Silent, stopped.KillReason);
        Assert.False(_harness.Sessions.GetDebugOutput(null, 1, null).Running);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task StopReturnsOnlyOnceAKilledGameHasLetGoOfItsFolder()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await LaunchAsync(_harness, cancellation);
        McpException timedOut = await Assert.ThrowsAsync<McpException>(() => RunScriptAsync(_harness, BlockMainThread, 1000));
        Assert.Contains("its main thread is stuck", timedOut.Message, StringComparison.Ordinal);

        StopResult stopped = await _harness.Sessions.StopAsync(null, cancellation);

        // Windows refuses to rename a folder that is a live process's current directory, as it refuses to delete it. The moved
        // folder stays inside the probe's temp folder, which the class's dispose deletes.
        Assert.True(stopped.Killed);
        Assert.Null(stopped.Warning);
        Assert.Null(Record.Exception(() => Directory.Move(_probe.Directory, _probe.Directory + "-moved")));
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task StopOfAHealthyGameStillQuitsGracefully()
    {
        await LaunchAsync(_patient, TestContext.Current.CancellationToken);

        StopResult stopped = await _patient.Sessions.StopAsync(null, TestContext.Current.CancellationToken);

        Assert.False(stopped.Killed);
        Assert.False(_patient.Sessions.GetDebugOutput(null, 1, null).Running);
    }

    [GeneratedRegex(@"\nProcess (?<pid>\d+): (?<cpu>\d+) ms CPU over 1 s, \d+ threads, main thread (?<state>\w+)(/\w+)?\.\n")]
    private static partial Regex ProcessLine();

    private Task<LaunchResult> LaunchAsync(SessionHarness harness, CancellationToken cancellation) =>
        harness.Sessions.LaunchAsync(new LaunchRequest(_probe.Directory, null, [], [], true, false, Prepare: true), null, cancellation);

    private static Task<string> RunScriptAsync(SessionHarness harness, string body, int timeoutMs)
    {
        RuntimeTools tools = new(harness.Sessions, TestCSharp.Unused());
        string script = $"extends RefCounted\n\n\nfunc execute(scene_tree: SceneTree) -> Variant:\n\t{body}\n";
        return tools.RunScriptAsync(script, timeoutMs, cancellationToken: TestContext.Current.CancellationToken);
    }
}
