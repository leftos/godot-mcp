using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using GodotMcp.Server.Session;
using GodotMcp.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Win32.SafeHandles;

namespace GodotMcp.Tests.Session;

/// <summary>
/// A stop's kill of a game and its console wrapper: both are killed and waited for on one deadline of load-adjusted time, and
/// the warning names the one still running when it ends. The clocks are fake and advance only where a test says so; the waits'
/// own real-time bound is far past what a passing kill takes on a busy machine.
/// </summary>
public sealed class KillAndWaitTests
{
    private const string Project = @"X:\probe";
    private const string StillUsesTheFolder = "; its project folder stays in use until it is gone.";

    [Fact]
    public async Task AKillEndsAGameOutsideItsWrappersTree()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-ins are cmd.exe running ping -n, Windows' syntax.");
        using LoadClock clock = new(new FakeTimeProvider(), new NoLoadSource());
        Process wrapper = RegistryHarness.StartStandInGame();
        Process game = RegistryHarness.StartStandInGame();
        try
        {
            // The two are unrelated, so only a kill of the game itself can end it.
            string? warning = await RunKill.KillAndWaitAsync(wrapper, game, clock, NullLogger.Instance, Project);

            Assert.Null(warning);
            Assert.True(wrapper.WaitForExit(0));
            Assert.True(game.WaitForExit(0));
        }
        finally
        {
            RegistryHarness.EndStandInGame(wrapper);
            RegistryHarness.EndStandInGame(game);
        }
    }

    [Fact]
    public async Task AGameHeldPastTheWaitIsReportedStillRunningWhileItsWrapperIsGone()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exit is held through the Win32 debug API.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        FakeTimeProvider time = new();
        using LoadClock clock = new(time, new NoLoadSource());
        Process wrapper = RegistryHarness.StartStandInGame();
        Process game = RegistryHarness.StartStandInGame();
        try
        {
            using ExitHold hold = await ExitHold.AttachAsync(game, RegistryHarness.HangGuard);
            DateTimeOffset started = time.GetUtcNow();
            Task<string?> kill = RunKill.KillAndWaitAsync(wrapper, game, clock, NullLogger.Instance, Project);
            // A killed wrapper can take seconds to be signalled on a busy machine; the deadline is on the fake clock, so this
            // real-time wait spends none of it.
            Assert.True(await Task.Run(() => wrapper.WaitForExit(RegistryHarness.HangGuard), cancellation));
            await RegistryHarness.AdvanceUntilDoneAsync(time, kill, cancellation);
            string? warning = await kill;
            TimeSpan spent = time.GetUtcNow() - started;
            bool gameGone = game.WaitForExit(0);
            hold.Release();

            Assert.False(gameGone);
            Assert.NotNull(warning);
            Assert.StartsWith(
                $"The killed game (pid {game.Id}) was still running after 5 s of load-adjusted time (wall ",
                warning,
                StringComparison.Ordinal
            );
            Assert.EndsWith(StillUsesTheFolder, warning, StringComparison.Ordinal);
            Assert.DoesNotContain("console wrapper", warning, StringComparison.Ordinal);
            // The wait ended at its budget of fake time, not later.
            Assert.True(spent < TimeSpan.FromSeconds(10), $"the kill waited {spent} of fake time");
        }
        finally
        {
            RegistryHarness.EndStandInGame(wrapper);
            RegistryHarness.EndStandInGame(game);
        }
    }

    // Both held past the wait: the warning names only the game, the one that keeps the folder, and both waits ran on one
    // deadline, so the fake clock never ran a second 5 s wait.
    [Fact]
    public async Task AGameAndWrapperBothHeldPastTheWaitAreReportedAsTheGameAloneAfterOneWait()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exits are held through the Win32 debug API.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        FakeTimeProvider time = new();
        using LoadClock clock = new(time, new NoLoadSource());
        Process wrapper = RegistryHarness.StartStandInGame();
        Process game = RegistryHarness.StartStandInGame();
        try
        {
            using ExitHold wrapperHold = await ExitHold.AttachAsync(wrapper, RegistryHarness.HangGuard);
            using ExitHold gameHold = await ExitHold.AttachAsync(game, RegistryHarness.HangGuard);
            DateTimeOffset started = time.GetUtcNow();
            Task<string?> kill = RunKill.KillAndWaitAsync(wrapper, game, clock, NullLogger.Instance, Project);
            await RegistryHarness.AdvanceUntilDoneAsync(time, kill, cancellation);
            string? warning = await kill;
            TimeSpan spent = time.GetUtcNow() - started;
            bool wrapperGone = wrapper.WaitForExit(0);
            bool gameGone = game.WaitForExit(0);
            wrapperHold.Release();
            gameHold.Release();

            Assert.False(wrapperGone);
            Assert.False(gameGone);
            Assert.NotNull(warning);
            Assert.StartsWith(
                $"The killed game (pid {game.Id}) was still running after 5 s of load-adjusted time (wall ",
                warning,
                StringComparison.Ordinal
            );
            Assert.EndsWith(StillUsesTheFolder, warning, StringComparison.Ordinal);
            Assert.DoesNotContain("console wrapper", warning, StringComparison.Ordinal);
            Assert.True(spent < TimeSpan.FromSeconds(10), $"the kill waited {spent} of fake time");
        }
        finally
        {
            RegistryHarness.EndStandInGame(wrapper);
            RegistryHarness.EndStandInGame(game);
        }
    }

    [Fact]
    public async Task AWrapperHeldPastTheWaitWhileItsGameIsGoneIsReportedAsTheWrapper()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exit is held through the Win32 debug API.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        FakeTimeProvider time = new();
        using LoadClock clock = new(time, new NoLoadSource());
        Process wrapper = RegistryHarness.StartStandInGame();
        Process game = RegistryHarness.StartStandInGame();
        try
        {
            using ExitHold hold = await ExitHold.AttachAsync(wrapper, RegistryHarness.HangGuard);
            Task<string?> kill = RunKill.KillAndWaitAsync(wrapper, game, clock, NullLogger.Instance, Project);
            // The game's signal can take seconds on a busy machine; the deadline is on the fake clock, so this spends none of it.
            Assert.True(await Task.Run(() => game.WaitForExit(RegistryHarness.HangGuard), cancellation));
            await RegistryHarness.AdvanceUntilDoneAsync(time, kill, cancellation);
            string? warning = await kill;
            bool wrapperGone = wrapper.WaitForExit(0);
            hold.Release();

            Assert.False(wrapperGone);
            Assert.NotNull(warning);
            Assert.StartsWith(
                $"The killed console wrapper (pid {wrapper.Id}) was still running after 5 s of load-adjusted time (wall ",
                warning,
                StringComparison.Ordinal
            );
            Assert.EndsWith("% on average).", warning, StringComparison.Ordinal);
            Assert.DoesNotContain("killed game", warning, StringComparison.Ordinal);
        }
        finally
        {
            RegistryHarness.EndStandInGame(wrapper);
            RegistryHarness.EndStandInGame(game);
        }
    }

    [Fact]
    public async Task AKilledGameSlowerThanItsBudgetInWallTimeButNotInLoadAdjustedTimeIsWaitedFor()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exit is held through the Win32 debug API.");
        FakeTimeProvider time = new();
        FakeLoadSource machine = new(time, processors: 4);
        using LoadClock clock = new(time, machine);
        // Three of four processors busy with other work leave a quarter of the machine: 8 s of wall time is under 5 s adjusted.
        machine.SetLoad(busyShare: 0.75, ownCores: 0);
        Process game = RegistryHarness.StartStandInGame();
        try
        {
            using ExitHold hold = await ExitHold.AttachAsync(game, RegistryHarness.HangGuard);
            Task<string?> kill = RunKill.KillAndWaitAsync(wrapper: null, game, clock, NullLogger.Instance, Project);
            await hold.Killed.WaitAsync(RegistryHarness.HangGuard, TestContext.Current.CancellationToken);

            for (TimeSpan passed = TimeSpan.Zero; passed < TimeSpan.FromSeconds(8); passed += TimeSpan.FromMilliseconds(100))
            {
                time.Advance(TimeSpan.FromMilliseconds(100));
            }

            Assert.False(kill.IsCompleted, "the kill wait ended inside its load-adjusted budget");
            hold.Release();

            Assert.Null(await kill.WaitAsync(RegistryHarness.HangGuard, TestContext.Current.CancellationToken));
            Assert.True(game.WaitForExit(0));
        }
        finally
        {
            RegistryHarness.EndStandInGame(game);
        }
    }

    [Fact]
    public async Task AKillOfAProcessAlreadyGoneOrLetGoOfDoesNotThrow()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-ins are cmd.exe running ping -n, Windows' syntax.");
        using LoadClock clock = new(new FakeTimeProvider(), new NoLoadSource());
        Process exited = RegistryHarness.StartStandInGame();
        Process letGoOf = RegistryHarness.StartStandInGame();
        RegistryHarness.EndStandInGame(letGoOf);
        exited.Kill(entireProcessTree: true);
        exited.WaitForExit();
        try
        {
            Assert.Null(await RunKill.KillAndWaitAsync(exited, letGoOf, clock, NullLogger.Instance, Project));
        }
        finally
        {
            exited.Dispose();
        }
    }

    [Fact]
    public void OpenIfStartedWithinTakesAProcessCreatedInsideTheWindow()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in is cmd.exe running ping -n, Windows' syntax.");
        DateTime before = DateTime.UtcNow.AddSeconds(-1);
        Process standIn = RegistryHarness.StartStandInGame();
        DateTime after = DateTime.UtcNow.AddSeconds(1);
        try
        {
            UnprovenOpen opened = RunKill.OpenIfStartedWithin(standIn.Id, new StartWindow(before, after), NullLogger.Instance);
            using Process? game = opened.Game;

            Assert.NotNull(game);
            Assert.Equal(standIn.Id, game.Id);
            Assert.False(opened.Unopenable);
        }
        finally
        {
            RegistryHarness.EndStandInGame(standIn);
        }
    }

    [Fact]
    public void OpenIfStartedWithinCountsAProcessCreatedOutsideTheWindowAsGone()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in is cmd.exe running ping -n, Windows' syntax.");
        DateTime ended = DateTime.UtcNow.AddSeconds(-1);
        Process standIn = RegistryHarness.StartStandInGame();
        try
        {
            UnprovenOpen opened = RunKill.OpenIfStartedWithin(standIn.Id, new StartWindow(ended.AddMinutes(-1), ended), NullLogger.Instance);

            Assert.Equal(UnprovenOpen.Gone, opened);
            Assert.False(standIn.WaitForExit(0), "the process outside the window was ended");
        }
        finally
        {
            RegistryHarness.EndStandInGame(standIn);
        }
    }

    [Fact]
    public void OpenIfStartedWithinCountsAPidNoProcessHoldsAsGone()
    {
        // Windows hands out multiples of four far below it.
        const int noProcessId = int.MaxValue & ~3;
        DateTime now = DateTime.UtcNow;

        UnprovenOpen opened = RunKill.OpenIfStartedWithin(noProcessId, new StartWindow(now.AddMinutes(-1), now), NullLogger.Instance);

        Assert.Equal(UnprovenOpen.Gone, opened);
    }

    [Fact]
    public void OpenIfStillRunningReadsTheCreationTimeThroughTheHandleItHoldsWhileItKills()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in is cmd.exe running ping -n, Windows' syntax.");
        Process standIn = RegistryHarness.StartStandInGame();
        try
        {
            using HeldProcess? held = RunKill.OpenIfStillRunning(standIn.Id, standIn.StartTime);
            // Read again through a process object of its own, apart from the argument the open compared.
            using var byPid = Process.GetProcessById(standIn.Id);
            DateTime readApart = byPid.StartTime;

            Assert.NotNull(held);
            Assert.Equal(standIn.Id, held.Id);
            Assert.Equal(readApart, held.StartTime);
            Assert.NotNull(held.Process);
            held.Process.Kill(entireProcessTree: true);
            Assert.True(standIn.WaitForExit(RegistryHarness.HangGuard), "the kill through the held process did not end the stand-in");
        }
        finally
        {
            RegistryHarness.EndStandInGame(standIn);
        }
    }

    // The pid-reuse analogue: the process holding the pid was created at another time than the one recorded.
    [Fact]
    public void OpenIfStillRunningCountsAProcessWithAnotherCreationTimeAsGone()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in is cmd.exe running ping -n, Windows' syntax.");
        Process standIn = RegistryHarness.StartStandInGame();
        try
        {
            using HeldProcess? held = RunKill.OpenIfStillRunning(standIn.Id, standIn.StartTime.AddSeconds(1));

            Assert.Null(held);
            Assert.False(standIn.WaitForExit(0), "the process with another creation time was ended");
        }
        finally
        {
            RegistryHarness.EndStandInGame(standIn);
        }
    }

    [Theory]
    [InlineData("Godot_v4.7.2-stable_win64", "svchost", true)]
    [InlineData("Godot_v4.7.2-stable_win64", "godot_v4.7.2-stable_WIN64", false)]
    [InlineData(null, "svchost", false)]
    [InlineData("Godot_v4.7.2-stable_win64", null, false)]
    [InlineData(null, null, false)]
    public void APidIsHeldByAnotherImageOnlyWhenBothNamesAreKnownAndDiffer(string? recorded, string? holding, bool another) =>
        Assert.Equal(another, RunKill.HeldByAnotherImage(recorded, holding));

    // A leftover is only waited for, never killed: the handle its open holds asks to wait for it and read its creation time
    // alone, so TerminateProcess through it is refused with access denied and the process still runs.
    [Fact]
    public void OpenLeftoverIfStillRunningHoldsTheProcessWithWaitRightsOnly()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in is cmd.exe running ping -n, Windows' syntax.");
        Process standIn = RegistryHarness.StartStandInGame();
        try
        {
            using HeldProcess? held = RunKill.OpenLeftoverIfStillRunning(standIn.Id, standIn.StartTime);
            Assert.NotNull(held);

            bool terminated = TerminateProcess(held.Handle, 1);
            int error = Marshal.GetLastPInvokeError();

            Assert.False(terminated, "the leftover's handle could end the process");
            Assert.Equal(5, error);
            Assert.False(standIn.WaitForExit(0), "the stand-in was ended through the leftover's handle");
        }
        finally
        {
            RegistryHarness.EndStandInGame(standIn);
        }
    }

    // A leftover the exit is held past its end is held through the very handle its creation time was checked on, with no
    // process object looked up for it, until the process is gone: a wait on it lasts past its exit code to its deadline and
    // reports it still running, and once the hold lets its exit go on, a second wait finds it gone.
    [Fact]
    public async Task OpenLeftoverIfStillRunningHoldsALingeringLeftoverUntilItIsGone()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exit is held through the Win32 debug API.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Process lingering = RegistryHarness.StartStandInGame();
        try
        {
            DateTime started = lingering.StartTime;
            using ExitHold hold = await ExitHold.AttachAsync(lingering, RegistryHarness.HangGuard);
            lingering.Kill();
            await hold.Killed.WaitAsync(RegistryHarness.HangGuard, cancellation);

            using HeldProcess? held = RunKill.OpenLeftoverIfStillRunning(lingering.Id, started);
            Assert.NotNull(held);
            Assert.Equal(lingering.Id, held.Id);
            Assert.Equal(started, held.StartTime);
            Assert.Null(held.Process);
            Assert.False(held.Handle.IsInvalid, "the held handle is invalid");
            Assert.False(held.Handle.IsClosed, "the held handle is closed");

            FakeTimeProvider time = new();
            using LoadClock clock = new(time, new NoLoadSource());
            Task<KilledGamesWait> wait = RunKill.KillAndWaitAllAsync([], [held], clock, NullLogger.Instance, Project);
            await RegistryHarness.AdvanceUntilDoneAsync(time, wait, cancellation);
            KilledGamesWait waited = await wait.WaitAsync(RegistryHarness.HangGuard, cancellation);

            Assert.Equal([lingering.Id], waited.AwaitedStillRunning);
            Assert.Empty(waited.StillRunning);
            Assert.Null(waited.Warning);
            Assert.False(lingering.WaitForExit(0), "the held process was gone while its exit hold held it");

            hold.Release();
            Task<KilledGamesWait> second = RunKill.KillAndWaitAllAsync([], [held], clock, NullLogger.Instance, Project);
            KilledGamesWait again = await second.WaitAsync(RegistryHarness.HangGuard, cancellation);

            Assert.Empty(again.StillRunning);
            Assert.Empty(again.AwaitedStillRunning);
            Assert.Null(again.Warning);
        }
        finally
        {
            RegistryHarness.EndStandInGame(lingering);
        }
    }

    // Killed and waited for, it is gone, though the test's own handle keeps its pid; killed while the test's debugger holds its
    // exit, it lingers with its exit code set, which .NET's own full-access open refuses (it checks the exit code first): the
    // open with the games' rights still holds it, and a wait on the held handle reports it still running.
    [Fact]
    public async Task OpenIfStillRunningCountsAKilledProcessAsGone()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exit is held through the Win32 debug API.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Process ended = RegistryHarness.StartStandInGame();
        Process lingering = RegistryHarness.StartStandInGame();
        try
        {
            DateTime endedStarted = ended.StartTime;
            ended.Kill(entireProcessTree: true);
            Assert.True(ended.WaitForExit(RegistryHarness.HangGuard), "the killed stand-in was not gone");
            using (HeldProcess? gone = RunKill.OpenIfStillRunning(ended.Id, endedStarted))
            {
                Assert.Null(gone);
            }

            DateTime lingeringStarted = lingering.StartTime;
            using ExitHold hold = await ExitHold.AttachAsync(lingering, RegistryHarness.HangGuard);
            lingering.Kill();
            await hold.Killed.WaitAsync(RegistryHarness.HangGuard, cancellation);
            using HeldProcess? held = RunKill.OpenIfStillRunning(lingering.Id, lingeringStarted);
            Assert.NotNull(held);
            FakeTimeProvider time = new();
            using LoadClock clock = new(time, new NoLoadSource());
            using LoadDeadline deadline = clock.Start(RunKill.Budget, cancellation);
            Task<IReadOnlyList<int>> wait = ProcessExit.WaitUntilGoneAsync([(held.Id, held.Handle)], deadline);
            await RegistryHarness.AdvanceUntilDoneAsync(time, wait, cancellation);
            IReadOnlyList<int> stillRunning = await wait;
            hold.Release();

            Assert.Equal([lingering.Id], stillRunning);
        }
        finally
        {
            RegistryHarness.EndStandInGame(ended);
            RegistryHarness.EndStandInGame(lingering);
        }
    }

    // An awaited process is only waited for: held past the wait's deadline on the fake clock, it is reported still running, the
    // warning left to the caller, and it is still running afterwards.
    [Fact]
    public async Task KillAndWaitAllWaitsForAnAwaitedProcessWithoutKillingIt()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in is cmd.exe running ping -n, Windows' syntax.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        FakeTimeProvider time = new();
        using LoadClock clock = new(time, new NoLoadSource());
        Process standIn = RegistryHarness.StartStandInGame();
        try
        {
            using HeldProcess? held = RunKill.OpenLeftoverIfStillRunning(standIn.Id, standIn.StartTime);
            Assert.NotNull(held);
            Task<KilledGamesWait> wait = RunKill.KillAndWaitAllAsync([], [held], clock, NullLogger.Instance, Project);
            await RegistryHarness.AdvanceUntilDoneAsync(time, wait, cancellation);
            KilledGamesWait waited = await wait;

            Assert.Equal([standIn.Id], waited.AwaitedStillRunning);
            Assert.Empty(waited.StillRunning);
            Assert.NotNull(waited.After);
            Assert.Null(waited.Warning);
            Assert.False(standIn.WaitForExit(0), "the awaited process was killed");
        }
        finally
        {
            RegistryHarness.EndStandInGame(standIn);
        }
    }

    // Once the handle has proved the process present, its creation time matching and not signalled, a process list that does
    // not list it leaves the process held, never counted gone.
    [Fact]
    public void AProvenGameMissingFromTheProcessListIsStillHeld()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in is cmd.exe running ping -n, Windows' syntax.");
        Process standIn = RegistryHarness.StartStandInGame();
        try
        {
            using var held = HeldProcess.Open(standIn.Id, standIn.StartTime, HeldProcess.GameRights, _ => null);

            Assert.NotNull(held);
            Assert.Null(held.Process);
            Assert.Equal(standIn.Id, held.Id);
            Assert.Equal(standIn.StartTime, held.StartTime);
        }
        finally
        {
            RegistryHarness.EndStandInGame(standIn);
        }
    }

    // A process list that cannot be read is no proof the process is gone: the handle still proves it present. .NET's own
    // listing throws an InvalidOperationException carrying the Win32Exception; the seam given throws either.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AProvenGameIsHeldWhenTheProcessListCannotBeRead(bool chained)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in is cmd.exe running ping -n, Windows' syntax.");
        Process standIn = RegistryHarness.StartStandInGame();
        try
        {
            using var held = HeldProcess.Open(standIn.Id, standIn.StartTime, HeldProcess.GameRights, _ => throw UnreadableList(chained));

            Assert.NotNull(held);
            Assert.Null(held.Process);
            Assert.Equal(standIn.Id, held.Id);
            Assert.Equal(standIn.StartTime, held.StartTime);
        }
        finally
        {
            RegistryHarness.EndStandInGame(standIn);
        }
    }

    // A game held with no process object is never killed, and is still waited for through its handle: it is reported still
    // running until it is gone.
    [Fact]
    public async Task AProcesslessHeldGameIsWaitedForAndNotKilled()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in is cmd.exe running ping -n, Windows' syntax.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        FakeTimeProvider time = new();
        using LoadClock clock = new(time, new NoLoadSource());
        RecordingLogger logger = new();
        Process standIn = RegistryHarness.StartStandInGame();
        try
        {
            using var held = HeldProcess.Open(standIn.Id, standIn.StartTime, HeldProcess.GameRights, _ => null);
            Assert.NotNull(held);

            Task<KilledGamesWait> wait = RunKill.KillAndWaitAllAsync([held], [], clock, logger, Project);
            await RegistryHarness.AdvanceUntilDoneAsync(time, wait, cancellation);
            KilledGamesWait waited = await wait;
            string notKilled =
                $"Godot (pid {standIn.Id}) for {Project} was not killed again: the process list gave no process for it, "
                + "though its open handle shows it still runs; the stop only waits for it";

            Assert.Equal([standIn.Id], waited.StillRunning);
            Assert.NotNull(waited.Warning);
            Assert.Single(logger.Warnings, warning => warning == notKilled);
            Assert.False(standIn.WaitForExit(0), "the processless game was killed");
        }
        finally
        {
            RegistryHarness.EndStandInGame(standIn);
        }
    }

    // A process list that cannot be read leaves the process holding the pid unaccounted for, never gone: a Win32Exception or
    // .NET's own InvalidOperationException carrying one.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUnreadableProcessListIsUnopenableNotGone(bool chained)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-in is cmd.exe running ping -n, Windows' syntax.");
        DateTime before = DateTime.UtcNow.AddSeconds(-1);
        Process standIn = RegistryHarness.StartStandInGame();
        DateTime after = DateTime.UtcNow.AddSeconds(1);
        try
        {
            UnprovenOpen opened = RunKill.OpenIfStartedWithin(
                standIn.Id,
                new StartWindow(before, after),
                NullLogger.Instance,
                _ => throw UnreadableList(chained)
            );

            Assert.Equal(new UnprovenOpen(null, Unopenable: true), opened);
            Assert.False(standIn.WaitForExit(0), "the process the unreadable list left unaccounted for was ended");
        }
        finally
        {
            RegistryHarness.EndStandInGame(standIn);
        }
    }

    // A wait that faults at once must not end the kill wait before the killed game's handle is done: the killed wait is
    // awaited to its end whichever way the awaited process's wait ends.
    [Fact]
    public async Task KillAndWaitWithDoesNotEndBeforeItsKilledWaitWhenAnAwaitedProcessFaults()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The exit is held through the Win32 debug API.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        FakeTimeProvider time = new();
        using LoadClock clock = new(time, new NoLoadSource());
        Process killed = RegistryHarness.StartStandInGame();
        Process unstarted = new();
        try
        {
            using ExitHold hold = await ExitHold.AttachAsync(killed, RegistryHarness.HangGuard);
            Task<KilledGamesWait> wait = RunKill.KillAndWaitWithAsync(
                killed,
                new Leftovers([unstarted], Kill: false),
                clock,
                NullLogger.Instance,
                Project
            );

            Assert.False(wait.IsCompleted, "the wait ended before the killed game's handle was done");
            await hold.Killed.WaitAsync(RegistryHarness.HangGuard, cancellation);
            hold.Release();

            await Assert.ThrowsAsync<InvalidOperationException>(() => wait.WaitAsync(RegistryHarness.HangGuard, cancellation));
        }
        finally
        {
            unstarted.Dispose();
            RegistryHarness.EndStandInGame(killed);
        }
    }

    // The leftovers of a quit game are ended beside the wrapper only when the caller asks for it, and waited for either way.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task KillAndWaitWithEndsItsLeftoversOnlyWhenAsked(bool kill)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The stand-ins are cmd.exe running ping -n, Windows' syntax.");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        FakeTimeProvider time = new();
        using LoadClock clock = new(time, new NoLoadSource());
        Process killed = RegistryHarness.StartStandInGame();
        Process leftover = RegistryHarness.StartStandInGame();
        try
        {
            Task<KilledGamesWait> wait = RunKill.KillAndWaitWithAsync(killed, new Leftovers([leftover], kill), clock, NullLogger.Instance, Project);
            Assert.True(await ProcessExit.WaitUntilGoneAsync(killed, RegistryHarness.HangGuard), "the killed process was not gone");
            if (!kill)
            {
                // Only a leftover left running needs the clock to run the wait out; the end of a killed one ends it, the clock standing still.
                await RegistryHarness.AdvanceUntilDoneAsync(time, wait, cancellation);
            }

            KilledGamesWait waited = await wait.WaitAsync(RegistryHarness.HangGuard, cancellation);

            Assert.Equal(kill, leftover.WaitForExit(0));
            Assert.Equal(kill ? [] : [leftover.Id], waited.StillRunning);
        }
        finally
        {
            RegistryHarness.EndStandInGame(killed);
            RegistryHarness.EndStandInGame(leftover);
        }
    }

    /// <summary>
    /// How a process listing fails: a <see cref="Win32Exception"/>, or the <see cref="InvalidOperationException"/> carrying one.
    /// </summary>
    private static Exception UnreadableList(bool chained) =>
        chained ? new InvalidOperationException("The process list could not be read.", new Win32Exception()) : new Win32Exception();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);
}
