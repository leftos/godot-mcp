using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;

namespace GodotMcp.Server.Session;

/// <summary>
/// A stop's kill of a game: the game's own process and its console wrapper, each with everything it started, then one wait for
/// both on a fresh deadline of load-adjusted time, so a killed game slow to go on a busy machine is waited for, and one still
/// running when the deadline ends is reported rather than passed over.
/// </summary>
internal static class RunKill
{
    /// <summary>The kill wait's budget of load-adjusted time; its backstop is <see cref="LoadClock.BackstopFactor"/> times it in wall time.</summary>
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Kills <paramref name="game"/> and <paramref name="wrapper"/>, each that is given and still runs, with their trees, then waits
    /// for both together on one deadline of <see cref="Budget"/> started on <paramref name="clock"/> after the kills. A kill that
    /// fails is logged; a process disposed under the wait counts as gone. Never throws for a process already gone.
    /// </summary>
    /// <returns>
    /// The warning when either is still running as the deadline ends: the game's sentence when the game is (alone when both are),
    /// else the console wrapper's; null when both are gone.
    /// </returns>
    public static async Task<string?> KillAndWaitAsync(Process? wrapper, Process? game, LoadClock clock, ILogger logger, string projectDir)
    {
        Kill(game, logger, projectDir);
        Kill(wrapper, logger, projectDir);
        using LoadDeadline deadline = clock.Start(Budget);
        Task<bool> gameGone = GoneAsync(game, deadline);
        Task<bool> wrapperGone = GoneAsync(wrapper, deadline);
        await Task.WhenAll(gameGone, wrapperGone);
        if (await gameGone && await wrapperGone)
        {
            return null;
        }

        Log.StillRunningAfterKill(logger, projectDir, Budget.TotalSeconds);
        string after = GraceSpent.Of(deadline).TextFor("kill wait");
        return await gameGone
            ? $"The killed console wrapper (pid {PidOf(wrapper!)}) was still running after {after}."
            : $"The killed game (pid {PidOf(game!)}) was still running after {after}; its project folder stays in use until it is gone.";
    }

    /// <summary>
    /// Kills each of <paramref name="games"/> that still runs, with its tree, then waits for all of them, and for each of
    /// <paramref name="awaited"/>, which are never killed, together on one deadline of <see cref="Budget"/> started on
    /// <paramref name="clock"/> after the kills, as <see cref="KillAndWaitAsync"/> does. Each game is killed while its held
    /// handle keeps its pid from being handed on, and waited for through a registered wait on that handle; a game held with no
    /// process object is not killed, only waited for through its handle; each awaited process is waited for through a registered
    /// wait on its own held handle. The caller keeps every handle open through the wait.
    /// </summary>
    /// <returns>
    /// The pids of the games still running as the deadline ends, and the warning that names them; the pids of
    /// <paramref name="awaited"/> still running (<see cref="KilledGamesWait.AwaitedStillRunning"/>), which the warning leaves to
    /// the caller; and the time the wait took when anything still runs. Empty lists and no warning when all are gone.
    /// </returns>
    public static async Task<KilledGamesWait> KillAndWaitAllAsync(
        IReadOnlyList<HeldProcess> games,
        IReadOnlyList<HeldProcess> awaited,
        LoadClock clock,
        ILogger logger,
        string projectDir
    )
    {
        foreach (HeldProcess game in games)
        {
            if (game.Process is null)
            {
                Log.GameNotKilledAgain(logger, game.Id, projectDir);
            }

            Kill(game.Process, logger, projectDir);
        }

        using LoadDeadline deadline = clock.Start(Budget);
        // Through the held handles, never a wait by pid: the process waited for is the one whose creation time was checked.
        Task<IReadOnlyList<int>> gamesWait = ProcessExit.WaitUntilGoneAsync([.. games.Select(game => (game.Id, game.Handle))], deadline);
        Task<IReadOnlyList<int>> awaitedWait = ProcessExit.WaitUntilGoneAsync([.. awaited.Select(process => (process.Id, process.Handle))], deadline);
        // Both are awaited to their end, a fault of either included, so no registered wait outlives this method or its handles.
        await Task.WhenAll(gamesWait, awaitedWait);
        int[] stillRunning = [.. await gamesWait];
        IReadOnlyList<int> awaitedStillRunning = await awaitedWait;
        if (stillRunning.Length == 0 && awaitedStillRunning.Count == 0)
        {
            return new KilledGamesWait([], Warning: null);
        }

        Log.StillRunningAfterKill(logger, projectDir, Budget.TotalSeconds);
        string after = GraceSpent.Of(deadline).TextFor("kill wait");
        return new KilledGamesWait(stillRunning, DescribeKilledStillRunning(stillRunning, after))
        {
            After = after,
            AwaitedStillRunning = awaitedStillRunning,
        };
    }

    /// <summary>
    /// Opens a game whose creation time is unknown, from its pid and <paramref name="window"/>, the span it must have started in:
    /// the process with <paramref name="pid"/>, its handle opened and kept on it, when it was created inside the window and is
    /// not gone. The caller disposes the game returned.
    /// </summary>
    /// <returns>
    /// The game; <see cref="UnprovenOpen.Gone"/> when no process has the pid, the one that has it was created outside the window
    /// (another process took the pid), or it is gone; unopenable when a process has the pid but the process list cannot be read,
    /// its creation time cannot be read, there is no window to check it against, or its handle cannot be opened.
    /// </returns>
    /// <param name="listed">
    /// The process list lookup: <see cref="FromProcessList"/> unless given, as a unit test gives one to stand in for a process
    /// list that cannot be read.
    /// </param>
    public static UnprovenOpen OpenIfStartedWithin(int pid, StartWindow? window, ILogger logger, Func<int, Process?>? listed = null)
    {
        (Process? opened, bool unreadable) = Listed(pid, logger, listed);
        try
        {
            if (unreadable)
            {
                return new UnprovenOpen(null, Unopenable: true);
            }

            if (opened is null)
            {
                return UnprovenOpen.Gone;
            }

            UnprovenOpen found = Identify(opened, window, logger);
            if (found.Game is not null)
            {
                opened = null;
            }

            return found;
        }
        finally
        {
            opened?.Dispose();
        }
    }

    /// <summary>
    /// Opens a process a stopped session's quit game left when it still runs: the process with <paramref name="pid"/>, its handle
    /// opened with <see cref="HeldProcess.WaitRights"/> and kept on it first, whose creation time read through that handle is
    /// <paramref name="started"/>, and that is not gone; so the wait is on the very process whose creation time was checked,
    /// never on one later given the pid. A leftover is only waited for, never killed, so no process object is looked up for it.
    /// The caller disposes the held process returned.
    /// </summary>
    /// <returns>
    /// The held process; null when no process has the pid, its creation time differs or cannot be read, or it is gone.
    /// </returns>
    /// <exception cref="UnauthorizedAccessException">A process has the pid but refuses the open: it is not gone.</exception>
    public static HeldProcess? OpenLeftoverIfStillRunning(int pid, DateTime started) =>
        HeldProcess.Open(pid, started, HeldProcess.WaitRights, _ => null);

    /// <summary>
    /// What <see cref="OpenIfStartedWithin"/> finds <paramref name="process"/>, the one holding the game's pid, to be. Its handle
    /// is opened and kept first and its creation time read through it, so the process killed is the one checked: inside the
    /// window it is the game unless gone. Without a held handle it is never the game: unopenable unless created outside the
    /// window. The caller disposes it unless it is the game returned.
    /// </summary>
    private static UnprovenOpen Identify(Process process, StartWindow? window, ILogger logger)
    {
        if (!Hold(process, logger))
        {
            return new UnprovenOpen(null, Unopenable: StartedWithin(process, window, logger) != false);
        }

        return StartedWithin(process, window, logger) switch
        {
            true => process.WaitForExit(0) ? UnprovenOpen.Gone : new UnprovenOpen(process, Unopenable: false),
            false => UnprovenOpen.Gone,
            null => new UnprovenOpen(null, Unopenable: true),
        };
    }

    /// <summary>
    /// Whether <paramref name="process"/> was created inside <paramref name="window"/>; null, logged at Debug when unreadable,
    /// when there is no window or its creation time cannot be read.
    /// </summary>
    private static bool? StartedWithin(Process process, StartWindow? window, ILogger logger)
    {
        if (window is not { } span)
        {
            return null;
        }

        try
        {
            DateTime started = process.StartTime.ToUniversalTime();
            return started >= span.FromUtc && started <= span.ToUtc;
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            Log.StoppedProcessUnreadable(logger, e, process.Id);
            return null;
        }
    }

    /// <summary>
    /// Opens <paramref name="process"/>'s handle with full access and keeps it on the object, so every later read, kill and wait
    /// is of this process; false, logged at Debug, when it cannot be opened (the process has exited, is being torn down, or is
    /// not the server's to open).
    /// </summary>
    private static bool Hold(Process process, ILogger logger)
    {
        try
        {
            _ = process.Handle;
            return true;
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            Log.StoppedProcessHandleFailed(logger, e, process.Id);
            return false;
        }
    }

    /// <summary>
    /// The process with <paramref name="pid"/>, as <see cref="FromProcessList"/> finds it, and whether the process list could
    /// not be read, logged at Debug: no process listed with unreadable false means none has the pid.
    /// </summary>
    private static (Process? Process, bool Unreadable) Listed(int pid, ILogger logger, Func<int, Process?>? listed)
    {
        try
        {
            return ((listed ?? FromProcessList)(pid), false);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            Log.StoppedProcessUnlisted(logger, e, pid);
            return (null, true);
        }
    }

    /// <summary>The warning naming the killed games still running after a wait of <paramref name="after"/>; null when none is.</summary>
    private static string? DescribeKilledStillRunning(int[] stillRunning, string after)
    {
        string pids = string.Join(", ", stillRunning.Select(pid => pid.ToString(CultureInfo.InvariantCulture)));
        return stillRunning.Length switch
        {
            0 => null,
            1 => $"The killed game (pid {pids}) was still running after {after}; its project folder stays in use until it is gone.",
            _ => $"The killed games (pids {pids}) were still running after {after}; their project folder stays in use until they are gone.",
        };
    }

    /// <summary>
    /// Kills <paramref name="killed"/> with its tree, as <see cref="KillAndWaitAsync"/> kills a console wrapper, then, when
    /// <see cref="Leftovers.Kill"/> is set, each of <paramref name="leftovers"/> still running with its tree; then waits for all of
    /// them, killed or not, together on one deadline of <see cref="Budget"/> started on <paramref name="clock"/> after the kills.
    /// The wrapper goes first, so its exit code stays the one its own kill leaves. The leftovers are waited for through registered
    /// waits on their handles, which the caller keeps open through the wait; a <paramref name="killed"/> already gone is not killed,
    /// and one disposed under the wait counts as gone.
    /// </summary>
    /// <returns>
    /// The pids of <paramref name="leftovers"/> still running as the deadline ends, and the time the wait took as a warning words it
    /// (<see cref="KilledGamesWait.After"/>); no warning, since the caller words its own.
    /// </returns>
    public static async Task<KilledGamesWait> KillAndWaitWithAsync(
        Process killed,
        Leftovers leftovers,
        LoadClock clock,
        ILogger logger,
        string projectDir
    )
    {
        Kill(killed, logger, projectDir);
        if (leftovers.Kill)
        {
            foreach (Process leftover in leftovers.Processes)
            {
                Kill(leftover, logger, projectDir);
            }
        }

        using LoadDeadline deadline = clock.Start(Budget);
        Task<bool> killedGone = GoneAsync(killed, deadline);
        Task<IReadOnlyList<int>> awaitedWait = WaitForAwaitedAsync(leftovers.Processes, deadline);
        // Both are awaited to their end, a fault of either included, so no registered wait outlives this method or its handles.
        await Task.WhenAll(killedGone, awaitedWait);
        IReadOnlyList<int> stillRunning = await awaitedWait;
        if (await killedGone && stillRunning.Count == 0)
        {
            return new KilledGamesWait([], Warning: null);
        }

        Log.StillRunningAfterKill(logger, projectDir, Budget.TotalSeconds);
        return new KilledGamesWait(stillRunning, Warning: null) { After = GraceSpent.Of(deadline).TextFor("kill wait") };
    }

    /// <summary>
    /// Waits for each of <paramref name="awaited"/> through a registered wait on its handle until it is gone or
    /// <paramref name="deadline"/> expires. Built as a task of its own so a throw while the handles are gathered, such as from a
    /// process never started, faults this wait rather than ending the caller's before the killed process's wait.
    /// </summary>
    /// <returns>The pids of the processes still not gone when the deadline expired; empty when all are gone.</returns>
    // A registered wait per handle, so no pool thread is held per process past the deadline, or past the handles' disposal.
    private static async Task<IReadOnlyList<int>> WaitForAwaitedAsync(IReadOnlyList<Process> awaited, LoadDeadline deadline) =>
        await ProcessExit.WaitUntilGoneAsync([.. awaited.Select(process => (process.Id, process.SafeHandle))], deadline);

    /// <summary>
    /// Opens the game a stopped session recorded when it still runs, as <see cref="HeldProcess.Open"/> opens it with the rights a
    /// stop needs to kill and wait for it (<see cref="HeldProcess.GameRights"/>): the process with <paramref name="pid"/>, its
    /// handle held from before its creation time is read through it, whose creation time is <paramref name="started"/> and that
    /// is not gone. The caller disposes the process returned, after the last kill and wait through it.
    /// </summary>
    /// <returns>
    /// The held process; null when no process has the pid, its creation time differs (another process took the pid) or cannot be
    /// read, or it is gone. A process list that misses the pid or cannot be read leaves it held, with no
    /// <see cref="HeldProcess.Process"/>: its handle still proves it present and waits for it.
    /// </returns>
    /// <exception cref="UnauthorizedAccessException">A process has the pid but refuses the open: it is not gone.</exception>
    public static HeldProcess? OpenIfStillRunning(int pid, DateTime started) =>
        HeldProcess.Open(pid, started, HeldProcess.GameRights, FromProcessList);

    /// <summary>
    /// The image name of the process with <paramref name="pid"/>, as the process list gives it, without opening the process; null
    /// when none has the pid or the list cannot be read.
    /// </summary>
    internal static string? ListedName(int pid)
    {
        try
        {
            using Process? listed = FromProcessList(pid);
            return listed?.ProcessName;
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether the process holding a stopped game's pid is shown to be another program: true only when both the game's recorded
    /// image name and the holder's are known and differ (compared ignoring case, as Windows names images); false, so the holder
    /// may be the game, when either is unknown or they match.
    /// </summary>
    internal static bool HeldByAnotherImage(string? recorded, string? holding) =>
        recorded is not null && holding is not null && !string.Equals(recorded, holding, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The process with <paramref name="pid"/> from the list of processes Windows still holds; null when none has it. Not
    /// <see cref="Process.GetProcessById(int)"/>, which turns down a killed process whose exit code is set while Windows has not
    /// yet let it go: the very game a stop's kill wait outlived.
    /// </summary>
    internal static Process? FromProcessList(int pid)
    {
        Process? found = null;
        foreach (Process process in Process.GetProcesses())
        {
            if (found is null && process.Id == pid)
            {
                found = process;
            }
            else
            {
                process.Dispose();
            }
        }

        return found;
    }

    /// <summary>Kills a process that still runs, with its tree; one not given, already exited or let go of is left alone.</summary>
    private static void Kill(Process? process, ILogger logger, string projectDir)
    {
        if (process is null || !IsRunning(process))
        {
            return;
        }

        try
        {
            process.Kill(entireProcessTree: true);
        }
        // Process.Kill with its tree throws AggregateException when part of the tree cannot be killed.
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or AggregateException)
        {
            Log.KillFailed(logger, e, projectDir);
        }
    }

    private static bool IsRunning(Process process)
    {
        try
        {
            return !process.HasExited;
        }
        catch (InvalidOperationException)
        {
            // Never started, or disposed as the run let go of it (ObjectDisposedException is one).
            return false;
        }
    }

    /// <summary>Whether a killed process is gone before the deadline ends; one not given, or let go of meanwhile, is.</summary>
    private static async Task<bool> GoneAsync(Process? process, LoadDeadline deadline)
    {
        if (process is null)
        {
            return true;
        }

        try
        {
            return await ProcessExit.WaitUntilGoneAsync(process, deadline);
        }
        catch (InvalidOperationException)
        {
            // Never started, or disposed while the wait ran (ObjectDisposedException is one): the run has let go of it.
            return true;
        }
    }

    private static string PidOf(Process process)
    {
        try
        {
            return process.Id.ToString(CultureInfo.InvariantCulture);
        }
        catch (InvalidOperationException)
        {
            return "unknown";
        }
    }
}

/// <summary>
/// The processes a quit game left, each opened and its creation time checked, for a wait beside a killed console wrapper's; and
/// whether they are killed first (<paramref name="Kill"/>) or only waited for.
/// </summary>
internal sealed record Leftovers(IReadOnlyList<Process> Processes, bool Kill);

/// <summary>What a wait for killed games ended with: the pids still running at its deadline, and the warning naming them.</summary>
internal sealed record KilledGamesWait(IReadOnlyList<int> StillRunning, string? Warning)
{
    /// <summary>
    /// The time the wait took as its warning words it (<see cref="GraceSpent.TextFor"/> of "kill wait"), for a caller that words
    /// its own; null when all were gone.
    /// </summary>
    public string? After { get; init; }

    /// <summary>
    /// The pids of the processes the wait only awaited, never killed, still running at its deadline; empty when all are gone.
    /// </summary>
    public IReadOnlyList<int> AwaitedStillRunning { get; init; } = [];
}

/// <summary>A span of creation times, in UTC, both ends included, that a process must have started in to be the one meant.</summary>
internal readonly record struct StartWindow(DateTime FromUtc, DateTime ToUtc);

/// <summary>
/// What an open of a game whose creation time is unknown found: the game, opened and still running; or nothing, with
/// <paramref name="Unopenable"/> true when a process holds the pid but cannot be told apart or opened, false when the game is
/// gone (no process holds the pid, or one created outside the game's start window does).
/// </summary>
internal readonly record struct UnprovenOpen(Process? Game, bool Unopenable)
{
    /// <summary>The game is gone: nothing to kill, wait for or report.</summary>
    public static UnprovenOpen Gone => new(null, false);
}
