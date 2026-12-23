using GodotMcp.Server.Session;
using GodotMcp.TestSupport;
using Microsoft.Extensions.Time.Testing;

namespace GodotMcp.Tests.Session;

/// <summary>The cap on a wait of the server's exit: load-adjusted time, bounded in wall time, and wall time alone without a clock.</summary>
public sealed class ShutdownLimitTests : IDisposable
{
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Cap = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan WallCap = TimeSpan.FromSeconds(10);
    private readonly FakeTimeProvider _time = new();
    private readonly FakeLoadSource _machine;
    private readonly LoadClock _clock;

    public ShutdownLimitTests()
    {
        _machine = new FakeLoadSource(_time, processors: 4);
        _clock = new LoadClock(_time, _machine);
    }

    public void Dispose() => _clock.Dispose();

    [Fact]
    public async Task OnAnIdleMachineItEndsAtItsCap()
    {
        using ShutdownLimit limit = new(_clock, Cap, WallCap);

        Run(TimeSpan.FromSeconds(4.9));
        Assert.False(limit.Ended.IsCompleted, $"the limit ended after {limit.Spent}");
        Run(TimeSpan.FromSeconds(0.2));

        await limit.Ended.WaitAsync(RegistryHarness.HangGuard, TestContext.Current.CancellationToken);
        Assert.Equal("5 s of load-adjusted time (wall 5 s)", limit.Spent);
    }

    [Fact]
    public async Task OnABusyMachineItEndsAtItsWallCap()
    {
        _machine.SetLoad(busyShare: 0.75, ownCores: 0);
        using ShutdownLimit limit = new(_clock, Cap, WallCap);

        Run(TimeSpan.FromSeconds(9.9));
        Assert.False(limit.Ended.IsCompleted, $"the limit ended after {limit.Spent}");
        Run(TimeSpan.FromSeconds(0.2));

        await limit.Ended.WaitAsync(RegistryHarness.HangGuard, TestContext.Current.CancellationToken);
        Assert.EndsWith("(wall 10 s)", limit.Spent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithItsClockDisposedItCountsWallTime()
    {
        _clock.Dispose();

        using ShutdownLimit limit = new(_clock, Cap, WallCap);
        Assert.Equal("5 s", limit.Spent);

        using ShutdownLimit small = new(_clock, TimeSpan.FromMilliseconds(50), WallCap);
        await small.Ended.WaitAsync(RegistryHarness.HangGuard, TestContext.Current.CancellationToken);
    }

    /// <summary>Advances the clock by <paramref name="span"/>, a whole number of steps.</summary>
    private void Run(TimeSpan span)
    {
        for (TimeSpan passed = TimeSpan.Zero; passed < span; passed += Step)
        {
            _time.Advance(Step);
        }
    }
}
