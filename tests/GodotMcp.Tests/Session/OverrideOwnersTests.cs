using System.Diagnostics;
using GodotMcp.Server.Session;
using GodotMcp.TestSupport;
using Microsoft.Extensions.Time.Testing;

namespace GodotMcp.Tests.Session;

/// <summary>
/// The owners line of the marked override.cfg and the machine-wide list of folders swept at startup. A live foreign owner is
/// a real child process; a dead one is this process's id with a start time it never had.
/// </summary>
public sealed class OverrideOwnersTests : IDisposable
{
    private const string Body = "[autoload]\n\nGodotMcpBridge=\"*D:/tools/bridge.gd\"\n";
    private const string UserOverride = "[application]\nconfig/name=\"Mine\"\n";

    private static readonly OverrideOwner Dead = new(Environment.ProcessId, OverrideOwner.Current.StartTicks - 1);

    private readonly TempDirectory _temp = new();
    private readonly StringWriter _errors = new();
    private Process? _child;

    public void Dispose()
    {
        if (_child is not null)
        {
            _child.Kill(entireProcessTree: true);
            _child.WaitForExit(10_000);
            _child.Dispose();
        }

        _errors.Dispose();
        _temp.Dispose();
    }

    [Fact]
    public void WriteListsThisServerAsTheOwner()
    {
        string project = Project("alpha");

        OverrideFile.Write(project, OverrideFileTests.Run(_temp.Combine("bridge.gd")));

        string[] lines = File.ReadAllLines(OverrideFile.PathIn(project));
        Assert.Equal(OverrideFile.Marker, lines[0]);
        Assert.Equal($"{OverrideFile.OwnersPrefix}{OverrideOwner.Current}", lines[1]);
        Assert.Equal("[autoload]", lines[2]);
    }

    [Fact]
    public void WriteKeepsALiveForeignOwnerAndDropsADeadOne()
    {
        string project = Project("alpha");
        OverrideOwner foreign = StartForeignOwner();
        WriteMarked(project, $"{OverrideFile.OwnersPrefix}{foreign},{Dead}\n{BodyFor(shutOutRealGamepads: false, quiet: false)}");

        OverrideFile.Write(project, OverrideFileTests.Run(_temp.Combine("bridge.gd")));

        Assert.Equal([foreign, OverrideOwner.Current], OverrideFile.LiveOwners(project));
        Assert.Equal($"{OverrideFile.OwnersPrefix}{foreign},{OverrideOwner.Current}", File.ReadAllLines(OverrideFile.PathIn(project))[1]);
    }

    [Fact]
    public void AnOverrideAnotherLiveServerWroteWithTheSameSettingsIsShared()
    {
        string project = Project("alpha");
        OverrideOwner foreign = StartForeignOwner();
        string body = BodyFor(shutOutRealGamepads: true, quiet: true);
        WriteMarked(project, $"{OverrideFile.OwnersPrefix}{foreign}\n{body}");

        OverrideFile.Write(project, OverrideFileTests.Run(_temp.Combine("bridge.gd")) with { ShutOutRealGamepads = true, Quiet = true });

        Assert.Equal([foreign, OverrideOwner.Current], OverrideFile.LiveOwners(project));
        Assert.Equal(
            $"{OverrideFile.Marker}\n{OverrideFile.OwnersPrefix}{foreign},{OverrideOwner.Current}\n{body}",
            File.ReadAllText(OverrideFile.PathIn(project))
        );
    }

    // A body without the [input_devices] section, as an older server wrote it, reads as the real pads left live.
    [Fact]
    public void AnOverrideAnotherLiveServerWroteInAnotherFormatWithTheSameSettingsIsShared()
    {
        string project = Project("alpha");
        OverrideOwner foreign = StartForeignOwner();
        WriteMarked(project, $"{OverrideFile.OwnersPrefix}{foreign}\n[autoload]\n\nGodotMcpBridge=\"*{OurBridge()}\"\n");

        OverrideFile.Write(project, OverrideFileTests.Run(_temp.Combine("bridge.gd")));

        Assert.Equal([foreign, OverrideOwner.Current], OverrideFile.LiveOwners(project));
        string body = BodyFor(shutOutRealGamepads: false, quiet: false);
        Assert.Equal(
            $"{OverrideFile.Marker}\n{OverrideFile.OwnersPrefix}{foreign},{OverrideOwner.Current}\n{body}",
            File.ReadAllText(OverrideFile.PathIn(project))
        );
    }

    [Fact]
    public void AnOverrideAnotherLiveServerWroteWithoutTheWindowedStartIsSharedNotRefused()
    {
        string project = Project("alpha");
        OverrideOwner foreign = StartForeignOwner();
        WriteMarked(
            project,
            $"{OverrideFile.OwnersPrefix}{foreign}\n[autoload]\n\nGodotMcpBridge=\"*{OurBridge()}\"\n\n"
                + $"[input_devices]\n\n{OverrideFile.IgnoreJoypadOnUnfocusedSetting}=false\n"
        );

        OverrideFile.Write(project, OverrideFileTests.Run(_temp.Combine("bridge.gd")));

        Assert.Equal([foreign, OverrideOwner.Current], OverrideFile.LiveOwners(project));
        Assert.Contains("config/project_settings_override=\"\"", File.ReadAllLines(OverrideFile.PathIn(project)));
    }

    [Fact]
    public void AnOverrideAnotherLiveServerWroteWithOtherSettingsRefusesTheWrite()
    {
        string project = Project("alpha");
        OverrideOwner foreign = StartForeignOwner();
        WriteMarked(project, $"{OverrideFile.OwnersPrefix}{foreign}\n{BodyFor(shutOutRealGamepads: true, quiet: false)}");
        string before = File.ReadAllText(OverrideFile.PathIn(project));

        SessionException refused = Assert.Throws<SessionException>(() =>
            OverrideFile.Write(project, OverrideFileTests.Run(_temp.Combine("bridge.gd")) with { Quiet = true })
        );

        Assert.Equal(
            $"{project}'s override.cfg is in use by another godot-mcp server (pid {foreign.ProcessId}) with quiet=false, "
                + "shutOutRealGamepads=true and projectSettings=none; start this session with the same values, or end that server's "
                + "sessions on the folder first.",
            refused.Message
        );
        Assert.Equal(before, File.ReadAllText(OverrideFile.PathIn(project)));
    }

    [Fact]
    public void AnOverrideAnotherLiveServerWroteWithAnotherBridgeRefusesTheWrite()
    {
        string project = Project("alpha");
        OverrideOwner foreign = StartForeignOwner();
        WriteMarked(project, $"{OverrideFile.OwnersPrefix}{foreign}\n{Body}");
        string before = File.ReadAllText(OverrideFile.PathIn(project));

        SessionException refused = Assert.Throws<SessionException>(() =>
            OverrideFile.Write(project, OverrideFileTests.Run(_temp.Combine("bridge.gd")))
        );

        Assert.Equal(
            $"{project}'s override.cfg injects the bridge from D:/tools/bridge.gd for another godot-mcp server (pid {foreign.ProcessId}); "
                + $"this server's is {OurBridge()}: two godot-mcp installs cannot share a folder at once; "
                + "run /mcp in the session on the older version to reconnect it to the installed one.",
            refused.Message
        );
        Assert.Equal(before, File.ReadAllText(OverrideFile.PathIn(project)));
    }

    [Fact]
    public void ReleaseWithALiveForeignOwnerRewritesTheFileWithoutThisServer()
    {
        string project = Project("alpha");
        OverrideOwner foreign = StartForeignOwner();
        WriteMarked(project, $"{OverrideFile.OwnersPrefix}{OverrideOwner.Current},{foreign}\n{Body}");

        Assert.False(OverrideFile.Release(project));

        Assert.Equal($"{OverrideFile.Marker}\n{OverrideFile.OwnersPrefix}{foreign}\n{Body}", File.ReadAllText(OverrideFile.PathIn(project)));
    }

    [Fact]
    public void ReleaseAsTheLastLiveOwnerDeletesTheFile()
    {
        string project = Project("alpha");
        WriteMarked(project, $"{OverrideFile.OwnersPrefix}{OverrideOwner.Current},{Dead}\n{Body}");

        Assert.True(OverrideFile.Release(project));

        Assert.False(File.Exists(OverrideFile.PathIn(project)));
    }

    [Fact]
    public void AMarkedFileWithoutAnOwnersLineIsStale()
    {
        string project = Project("alpha");
        WriteMarked(project, Body);

        Assert.Empty(OverrideFile.LiveOwners(project));
        Assert.True(OverrideFile.Release(project));
        Assert.False(File.Exists(OverrideFile.PathIn(project)));
    }

    [Fact]
    public void SweepRemovesStaleFilesKeepsLiveOnesAndPrunesTheList()
    {
        string stale = Project("stale");
        string ownerless = Project("ownerless");
        string live = Project("live");
        string unmarked = Project("unmarked");
        string empty = Project("empty");
        OverrideOwner foreign = StartForeignOwner();
        WriteMarked(stale, $"{OverrideFile.OwnersPrefix}{Dead}\n{Body}");
        WriteMarked(ownerless, Body);
        WriteMarked(live, $"{OverrideFile.OwnersPrefix}{foreign}\n{Body}");
        File.WriteAllText(OverrideFile.PathIn(unmarked), UserOverride);
        string list = WriteList(stale, ownerless, live, unmarked, empty);

        new OverrideFolders(list, _errors).Sweep();

        Assert.False(File.Exists(OverrideFile.PathIn(stale)));
        Assert.False(File.Exists(OverrideFile.PathIn(ownerless)));
        Assert.True(OverrideFile.IsOurs(OverrideFile.PathIn(live)));
        Assert.Equal(UserOverride, File.ReadAllText(OverrideFile.PathIn(unmarked)));
        Assert.Equal([live], File.ReadAllLines(list));
        Assert.Empty(_errors.ToString());
    }

    [Fact]
    public void SweepWithoutAListDoesNothing()
    {
        string list = _temp.Combine("cache", "override-folders.txt");

        new OverrideFolders(list, _errors).Sweep();

        Assert.False(File.Exists(list));
        Assert.Empty(_errors.ToString());
    }

    [Fact]
    public void SweepDropsAFolderThatIsGone()
    {
        string gone = _temp.Combine("gone");
        string list = WriteList(gone);

        new OverrideFolders(list, _errors).Sweep();

        Assert.Empty(File.ReadAllLines(list));
        Assert.Empty(_errors.ToString());
    }

    [Fact]
    public void RecordWhileListsTheFolderOnceAndRunsTheWrite()
    {
        string project = Project("alpha");
        string list = _temp.Combine("cache", "override-folders.txt");
        OverrideFolders folders = new(list, _errors);
        int writes = 0;

        folders.RecordWhile(project, () => writes++);
        folders.RecordWhile(project + Path.DirectorySeparatorChar, () => writes++);

        Assert.Equal(2, writes);
        Assert.Equal([project], File.ReadAllLines(list));
        Assert.Empty(_errors.ToString());
    }

    // A record prunes the list as a sweep would: a listed folder that no longer exists is dropped, and the new one goes last.
    [Fact]
    public void RecordWhileDropsListedFoldersThatNoLongerExist()
    {
        string gone = _temp.Combine("gone", "InputProbe");
        string kept = Project("kept");
        string alpha = Project("alpha");
        string list = WriteList(gone, kept);

        new OverrideFolders(list, _errors).RecordWhile(alpha, () => { });

        Assert.Equal([kept, alpha], File.ReadAllLines(list));
        Assert.Empty(_errors.ToString());
    }

    // Recording a folder already listed, spelled with a trailing separator and another case on Windows, rewrites nothing.
    [Fact]
    public void RecordWhileKeepsTheListWhenTheFolderIsListedAndAllExist()
    {
        string kept = Project("kept");
        string alpha = Project("alpha");
        string list = WriteList(kept, alpha);
        byte[] before = File.ReadAllBytes(list);
        string spelling = OperatingSystem.IsWindows() ? alpha.ToUpperInvariant() + Path.DirectorySeparatorChar : alpha + Path.DirectorySeparatorChar;

        new OverrideFolders(list, _errors).RecordWhile(spelling, () => { });

        Assert.Equal(before, File.ReadAllBytes(list));
        Assert.Empty(_errors.ToString());
    }

    // The list of a machine where no server ever starts is never pruned by a sweep: a record into it must stay linear in its
    // length, measured in this thread's CPU time so a busy machine slows the test without failing it.
    [Fact]
    public void RecordingIntoALongListTakesLittleCpu()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "thread CPU time is read through kernel32");
        string[] listed = [.. Enumerable.Range(0, 4000).Select(index => Project($"listed-{index}"))];
        string list = WriteList(listed);
        OverrideFolders folders = new(list, _errors);
        string alpha = Project("alpha");

        TimeSpan before = ThreadCpu.Current();
        folders.RecordWhile(alpha, () => { });
        TimeSpan spent = ThreadCpu.Current() - before;

        Assert.True(
            spent < TimeSpan.FromSeconds(1),
            $"recording into a list of {listed.Length} folders took {spent.TotalMilliseconds:0.##} ms of this thread's CPU"
        );
        Assert.Equal([.. listed, alpha], File.ReadAllLines(list));
        Assert.Empty(_errors.ToString());
    }

    [Fact]
    public void SweepRemovesAnArmFileWhoseOwnersAreDeadAndKeepsALiveOne()
    {
        string stale = Project("stale-arm");
        string ownerless = Project("ownerless-arm");
        string live = Project("live-arm");
        OverrideOwner foreign = StartForeignOwner();
        WriteArm(stale, $"[\"{Dead}\"]");
        WriteMarked(stale, $"{OverrideFile.OwnersPrefix}{Dead}\n{Body}");
        WriteArm(ownerless, "[]");
        WriteArm(live, $"[\"{foreign}\"]");
        string list = WriteList(stale, ownerless, live);

        new OverrideFolders(list, _errors).Sweep();

        Assert.False(File.Exists(ArmFile.PathIn(stale)));
        Assert.False(File.Exists(OverrideFile.PathIn(stale)));
        Assert.False(File.Exists(ArmFile.PathIn(ownerless)));
        Assert.Equal([foreign], ArmFile.Read(live)!.Owners);
        Assert.Equal([live], File.ReadAllLines(list));
        Assert.Empty(_errors.ToString());
    }

    // The list's retry budget runs on the load clock: a busy machine stretches it past its 2 s of wall time, and once it has
    // passed in load-adjusted time the work goes ahead without the list and says so.
    [Fact]
    public async Task AHoldPastTheRetryBudgetOnTheLoadClockGoesAheadWithoutTheListAndSaysSo()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        FakeTimeProvider time = new();
        FakeLoadSource machine = new(time, processors: 4);
        using LoadClock clock = new(time, machine);
        string list = _temp.Combine("cache", "override-folders.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(list)!);
        OverrideFolders folders = new(list, _errors) { Clock = clock };
        using FileStream otherServer = new(list, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        using ManualResetEventSlim ran = new();
        // Every processor busy with other work: the clock runs at its 5% floor, so 4 s of wall time is 0.2 s of the budget.
        machine.SetLoad(busyShare: 1, ownCores: 0);

        var holding = Task.Run(() => folders.Hold("the test's work", ran.Set), cancellation);
        // The fresh clock reads the machine first when the hold starts its budget.
        await WaitUntilAsync(() => machine.Reads > 0 || holding.IsCompleted);
        Advance(time, TimeSpan.FromSeconds(4));
        // Past the budget in wall time too, so a budget counted in wall time has given up by now.
        await Task.Delay(TimeSpan.FromSeconds(2.5), cancellation);
        bool waitedUnderLoad = !ran.IsSet;
        machine.SetLoad(busyShare: 0, ownCores: 0);
        Advance(time, TimeSpan.FromSeconds(5));
        await holding.WaitAsync(TimeSpan.FromMinutes(2), cancellation);

        Assert.True(waitedUnderLoad, _errors.ToString());
        Assert.True(ran.IsSet);
        Assert.StartsWith($"godot-mcp: opening {list} for the test's work failed: IOException: ", _errors.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Advances <paramref name="time"/> by <paramref name="span"/> 100 ms at a time, so the clock's timers fire as they fall due.</summary>
    private static void Advance(FakeTimeProvider time, TimeSpan span)
    {
        var step = TimeSpan.FromMilliseconds(100);
        for (TimeSpan passed = TimeSpan.Zero; passed < span; passed += step)
        {
            time.Advance(step);
        }
    }

    /// <summary>Waits for <paramref name="condition"/>, failing after two minutes, a hang guard.</summary>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var waited = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(waited.Elapsed < TimeSpan.FromMinutes(2), "the condition did not hold within 2 minutes");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    private static void WriteArm(string project, string owners)
    {
        string path = ArmFile.PathIn(project);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, $"{{\"quiet\":false,\"shutOutRealGamepads\":false,\"owners\":{owners}}}");
    }

    private string Project(string name)
    {
        string project = _temp.Combine(name);
        Directory.CreateDirectory(project);
        return project;
    }

    /// <summary>The bridge path <see cref="OverrideFile.Write"/> writes for the test's bridge.gd.</summary>
    private string OurBridge() => Path.GetFullPath(_temp.Combine("bridge.gd")).Replace('\\', '/');

    /// <summary>The body <see cref="OverrideFile.Write"/> writes for the test's bridge.gd with these settings.</summary>
    private string BodyFor(bool shutOutRealGamepads, bool quiet)
    {
        string body =
            $"[autoload]\n\nGodotMcpBridge=\"*{OurBridge()}\"\n\n[application]\n\nconfig/project_settings_override=\"\"\n\n[input_devices]\n\n"
            + $"{OverrideFile.IgnoreJoypadOnUnfocusedSetting}={(shutOutRealGamepads ? "true" : "false")}\n\n[display]\n\n";
        string quietWindow =
            $"{OverrideFile.NoFocusSetting}=true\n{OverrideFile.InitialPositionTypeSetting}=0\n"
            + $"{OverrideFile.InitialPositionSetting}={OverrideFile.OffScreenPosition}\n";
        return body + (quiet ? quietWindow : "") + $"{OverrideFile.WindowModeSetting}=0\n";
    }

    private static void WriteMarked(string project, string afterMarker) =>
        File.WriteAllText(OverrideFile.PathIn(project), $"{OverrideFile.Marker}\n{afterMarker}");

    private string WriteList(params string[] folders)
    {
        string list = _temp.Combine("override-folders.txt");
        File.WriteAllText(list, string.Concat(folders.Select(folder => folder + "\n")));
        return list;
    }

    /// <summary>A child process that runs until the test ends, as the owner another live server would be.</summary>
    private OverrideOwner StartForeignOwner()
    {
        _child = Process.Start(
            new ProcessStartInfo("cmd.exe", "/c ping -n 60 127.0.0.1 >nul")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
            }
        )!;
        return new OverrideOwner(_child.Id, _child.StartTime.ToUniversalTime().Ticks);
    }
}
