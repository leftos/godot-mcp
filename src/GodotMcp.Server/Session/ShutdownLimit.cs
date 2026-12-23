namespace GodotMcp.Server.Session;

/// <summary>
/// A cap of load-adjusted time on a wait of the server's exit, bounded in wall time so the exit always ends; the plain cap of
/// wall time when the clock is already disposed, as it is on a late pass of the exit.
/// </summary>
internal sealed class ShutdownLimit : IDisposable
{
    private readonly LoadDeadline? _deadline;
    private readonly CancellationTokenRegistration _registered;
    private readonly TimeSpan _cap;

    /// <summary>Starts the cap.</summary>
    /// <param name="clock">The clock the cap runs on.</param>
    /// <param name="cap">The load-adjusted time the cap allows, or its wall time when <paramref name="clock"/> is disposed.</param>
    /// <param name="wallCap">The wall time <paramref name="cap"/> may stretch to on a loaded machine.</param>
    public ShutdownLimit(LoadClock clock, TimeSpan cap, TimeSpan wallCap)
    {
        _cap = cap;
        try
        {
            _deadline = clock.Start(cap, wallCap, CancellationToken.None);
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
            Ended = Task.Delay(cap);
        }
    }

    /// <summary>Completes when the cap has ended, never faults: a wait takes it as a signal alone.</summary>
    public Task Ended { get; }

    /// <summary>"10 s of load-adjusted time (wall 20 s)", or the one figure of the wall-time fallback, for the stderr lines.</summary>
    public string Spent =>
        _deadline is { } deadline
            ? $"{LoadDeadline.Seconds(deadline.Adjusted)} s of load-adjusted time (wall {LoadDeadline.Seconds(deadline.Wall)} s)"
            : $"{LoadDeadline.Seconds(_cap)} s";

    public void Dispose()
    {
        _registered.Dispose();
        _deadline?.Dispose();
    }
}
