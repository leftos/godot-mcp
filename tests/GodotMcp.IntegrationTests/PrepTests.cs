using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GodotMcp.IntegrationTests.Fixtures;
using GodotMcp.Server.Session;
using GodotMcp.Server.Tools;
using GodotMcp.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;

namespace GodotMcp.IntegrationTests;

/// <summary>
/// run_project's prep against the real dotnet and Godot: an unbuilt CsProbe copy built before its run, a broken source
/// refusing the launch, prepare "never", and a Godot import run when imported files are missing.
/// </summary>
public sealed partial class PrepTests : IAsyncDisposable
{
    // A hang guard: it also covers the class's reset, which can relaunch the game, and each call's own allowances.
    private const int BuildTestTimeoutMs = TestTimeouts.OwnLaunchMs;

    // A 1 x 1 PNG, so an import has something to import.
    private const string OnePixelPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

    // Another valid 1 x 1 PNG, a red pixel, whose bytes differ from OnePixelPng's.
    private const string RedPixelPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    // A prep wrapper taking {log}, then "--", then the command: it notes the command's program, runs the command with its
    // output in {log}, prints the verdict a gate prints to its own output once the command ends, and exits with its code.
    private const string RunningWrapper =
        "$log = $args[0]\n"
        + "$command = @($args | Select-Object -Skip 1)\n"
        + "if ($command.Count -gt 0 -and $command[0] -eq '--') { $command = @($command | Select-Object -Skip 1) }\n"
        + "Add-Content -LiteralPath (Join-Path $PSScriptRoot 'prep-wrapper-ran.txt') -Value ([IO.Path]::GetFileName($command[0]))\n"
        + "& $command[0] @($command | Select-Object -Skip 1) *> $log\n"
        + "Write-Output 'gate: passed in 1 s (load-adjusted 1 s, ceiling 300 s)'\n"
        + "exit $LASTEXITCODE\n";

    // RunningWrapper taking {ceiling} first, which it notes in a file of its own.
    private const string CeilingWrapper =
        "$ceiling = $args[0]\n"
        + "$args = @($args | Select-Object -Skip 1)\n"
        + "Add-Content -LiteralPath (Join-Path $PSScriptRoot 'prep-wrapper-ceiling.txt') -Value $ceiling\n"
        + RunningWrapper;

    // A prep wrapper that fails the first Godot command the way a gate does when its marker scan finds an error in the log of a
    // command that exited 0: it appends an ERROR line to {log}, prints the gate's marker verdict line and its FAILED line, and
    // exits 1. A later Godot command, and any other command, passes.
    private const string MarkerFailingWrapper =
        "$log = $args[0]\n"
        + "$command = @($args | Select-Object -Skip 1)\n"
        + "if ($command.Count -gt 0 -and $command[0] -eq '--') { $command = @($command | Select-Object -Skip 1) }\n"
        + "$name = [IO.Path]::GetFileName($command[0])\n"
        + "$marker = Join-Path $PSScriptRoot 'prep-wrapper-ran.txt'\n"
        + "Add-Content -LiteralPath $marker -Value $name\n"
        + "& $command[0] @($command | Select-Object -Skip 1) *> $log\n"
        + "$godotRuns = @(Get-Content -LiteralPath $marker | Where-Object { $_.ToLowerInvariant().Contains('godot') })\n"
        + "if ($name.ToLowerInvariant().Contains('godot') -and $godotRuns.Count -eq 1 -and $LASTEXITCODE -eq 0) {\n"
        + "  Add-Content -LiteralPath $log -Value \"ERROR: Cannot open file 'res://.godot/imported/cold.fontdata'.\"\n"
        + "  [Console]::Error.WriteLine(\"gate: command exited 0 but its log reports a failure -> $log\")\n"
        + "  Write-Output \"gate: FAILED (status 1). Full output: $log\"\n"
        + "  exit 1\n"
        + "}\n"
        + "Write-Output 'gate: passed in 1 s (load-adjusted 1 s, ceiling 300 s)'\n"
        + "exit $LASTEXITCODE\n";

    // A prep wrapper that runs the command and exits 1 when it was Godot, without the gate's marker-scan line.
    private const string GodotFailingWrapper =
        "$log = $args[0]\n"
        + "$command = @($args | Select-Object -Skip 1)\n"
        + "if ($command.Count -gt 0 -and $command[0] -eq '--') { $command = @($command | Select-Object -Skip 1) }\n"
        + "& $command[0] @($command | Select-Object -Skip 1) *> $log\n"
        + "if ([IO.Path]::GetFileName($command[0]).ToLowerInvariant().Contains('godot')) { exit 1 }\n"
        + "exit $LASTEXITCODE\n";

    // A prep wrapper like RunningWrapper whose log prefixes every line of the command's output with a timestamp and "out", as
    // a gate's does. It reads the raw argv, since pwsh -File splits a -name:value argument at the colon.
    private const string PrefixingWrapper =
        "$raw = [Environment]::GetCommandLineArgs()\n"
        + "$start = [Array]::IndexOf($raw, '-File') + 2\n"
        + "$own = @($raw | Select-Object -Skip $start)\n"
        + "$log = $own[0]\n"
        + "$command = @($own | Select-Object -Skip 1)\n"
        + "if ($command.Count -gt 0 -and $command[0] -eq '--') { $command = @($command | Select-Object -Skip 1) }\n"
        + "& $command[0] @($command | Select-Object -Skip 1) *>&1 | ForEach-Object { \"2026-01-01T00:00:00 out $_\" }"
        + " | Set-Content -LiteralPath $log\n"
        + "exit $LASTEXITCODE\n";

    // A prep wrapper that runs nothing and says it stopped the command.
    private const string StoppingWrapper = "exit 124\n";

    // A prep wrapper that writes a .uid file the way an import would, runs nothing and says it stopped the command.
    private const string UidWritingStoppingWrapper =
        "Set-Content -LiteralPath (Join-Path $PSScriptRoot 'stopped.gd.uid') -Value 'uid://bstopped'\nexit 124\n";
    private readonly SessionHarness _harness = new();
    private readonly RuntimeTools _tools;
    private readonly List<IDisposable> _projects = [];

    public PrepTests() => _tools = new RuntimeTools(_harness.Sessions, TestCSharp.Unused());

    public async ValueTask DisposeAsync()
    {
        await _harness.DisposeAsync();
        foreach (IDisposable project in _projects)
        {
            project.Dispose();
        }
    }

    [Fact(Timeout = BuildTestTimeoutMs)]
    public async Task AnUnbuiltCopyIsBuiltThenUpToDate()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.Unbuilt());

        LaunchResult first = await LaunchAsync(csProbe.Directory, prepare: true, cancellation);
        JsonNode called = await CallAsync("CsProbe", "PlayStep", "4");
        await _harness.Sessions.StopAsync(null, cancellation);
        LaunchResult second = await LaunchAsync(csProbe.Directory, prepare: true, cancellation);
        await _harness.Sessions.StopAsync(null, cancellation);

        Assert.Equal("built", first.Prep.Build);
        Assert.True(first.Prep.BuildMs > 0);
        Assert.Equal("not-needed", first.Prep.Import);
        Assert.StartsWith(Path.Combine(csProbe.Directory, ".godot", "godot-mcp"), first.Prep.BuildLog, StringComparison.Ordinal);
        Assert.EndsWith("build.log", first.Prep.BuildLog, StringComparison.Ordinal);
        Assert.True(File.Exists(first.Prep.BuildLog), $"{first.Prep.BuildLog} does not exist");
        Assert.Equal(5, called["value"]!.GetValue<int>());
        Assert.Equal("up-to-date", second.Prep.Build);
        Assert.Null(second.Prep.BuildMs);
        Assert.Null(second.Prep.BuildLog);
        Assert.Equal(string.Empty, Git.Status(csProbe.Directory));
    }

    [Fact(Timeout = BuildTestTimeoutMs)]
    public async Task AnAssemblyBuiltWithoutThePrepsRecordIsAdoptedUpToDate()
    {
        // The game repo's own build (Godot's --build-solutions) writes the same Debug assembly and intermediate, but no record.
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.Unbuilt());

        LaunchResult first = await LaunchAsync(csProbe.Directory, prepare: true, cancellation);
        await _harness.Sessions.StopAsync(null, cancellation);
        string assembly = PrepScan.AssemblyPath(csProbe.Directory, "CsProbe");
        DateTime builtAt = File.GetLastWriteTimeUtc(assembly);
        File.Delete(PrepScan.StampPath(csProbe.Directory));
        LaunchResult second = await LaunchAsync(csProbe.Directory, prepare: true, cancellation);
        await _harness.Sessions.StopAsync(null, cancellation);

        Assert.Equal("built", first.Prep.Build);
        Assert.Equal(builtAt, File.GetLastWriteTimeUtc(assembly));
        Assert.Equal("up-to-date", second.Prep.Build);
        Assert.Null(second.Prep.BuildMs);
        Assert.Null(second.Prep.BuildLog);
        Assert.True(File.Exists(PrepScan.StampPath(csProbe.Directory)), "the adopted assembly was not recorded");
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task NeverLaunchesAnUnbuiltCopyAsItIs()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.Unbuilt());

        LaunchResult launched = await LaunchAsync(csProbe.Directory, prepare: false, cancellation);

        Assert.Equal("skipped", launched.Prep.Build);
        Assert.Equal("skipped", launched.Prep.Import);
        Assert.Equal(
            "The C# build was skipped (prepare: never), and there is no assembly at .godot/mono/temp/bin/Debug/CsProbe.dll, "
                + "so the project's C# scripts will not load.",
            launched.Prep.Note
        );
        Assert.False(File.Exists(PrepScan.AssemblyPath(csProbe.Directory, "CsProbe")));
        await Assert.ThrowsAsync<McpException>(() => CallAsync("CsProbe", "PlayStep", "4"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task APreviewWithPrepareNeverNotesAMissingAssembly()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.Unbuilt());
        LaunchRequest preview = new(csProbe.Directory, "res://main.tscn", [], [], Quiet: true, ShutOutRealGamepads: false, Prepare: false);

        PrepResult prep = await _harness.Sessions.PreviewAsync(preview, (session, result, ct) => Task.FromResult(result), cancellation);

        Assert.Equal("skipped", prep.Build);
        Assert.Equal("skipped", prep.Import);
        Assert.Equal(
            "The C# build was skipped (prepare: never), and there is no assembly at .godot/mono/temp/bin/Debug/CsProbe.dll, "
                + "so the project's C# scripts will not load.",
            prep.Note
        );
    }

    [Fact(Timeout = BuildTestTimeoutMs)]
    public async Task ABrokenSourceRefusesTheLaunchWithTheCompilerError()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.Unbuilt());
        string source = File.ReadAllText(csProbe.SourcePath("CsProbeNode.cs"));
        csProbe.WriteSource("CsProbeNode.cs", source.Replace("\"hidden\";", "\"hidden\"", StringComparison.Ordinal));

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() => LaunchAsync(csProbe.Directory, prepare: true, cancellation));

        Assert.StartsWith("The Debug C# build of ", refused.Message, StringComparison.Ordinal);
        Assert.Contains("CsProbeNode.cs:10: CS1002", refused.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(csProbe.Directory, ".godot", "godot-mcp", "build.log"), refused.Message, StringComparison.Ordinal);
        Assert.Empty(_harness.Sessions.List(includeStopped: true));
        Assert.False(File.Exists(Path.Combine(csProbe.Directory, "override.cfg")));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AProjectAskingForAnotherGodotIsNotLaunched()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        File.WriteAllText(Path.Combine(probe.Directory, ProjectProfile.FileName), """{ "godot": "3.0" }""");

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() => LaunchAsync(probe.Directory, prepare: false, cancellation));

        Assert.StartsWith(
            $"{Path.Combine(ProjectPaths.Normalise(probe.Directory), ProjectProfile.FileName)} asks for Godot 3.0 (\"godot\"), "
                + "and the server's Godot (",
            refused.Message,
            StringComparison.Ordinal
        );
        Assert.Empty(_harness.Sessions.List(includeStopped: true));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AnInputProbeRunNeedsNoImport()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());

        LaunchResult launched = await LaunchAsync(probe.Directory, prepare: true, cancellation);

        Assert.Equal("no-csproj", launched.Prep.Build);
        Assert.Equal("not-needed", launched.Prep.Import);
        Assert.Equal(string.Empty, Git.Status(probe.Directory));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task MissingImportedFilesAreImported()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        string target = await ImportIconThenDeleteGodotFolderAsync(probe.Directory, cancellation);

        LaunchResult launched = await LaunchAsync(probe.Directory, prepare: true, cancellation);

        Assert.Equal("done", launched.Prep.Import);
        Assert.True(launched.Prep.ImportMs > 0);
        Assert.EndsWith("import.log", launched.Prep.ImportLog, StringComparison.Ordinal);
        Assert.True(File.Exists(launched.Prep.ImportLog), $"{launched.Prep.ImportLog} does not exist");
        Assert.True(File.Exists(target), $"{target} was not imported");
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ASourceWithNoImportFileIsImported()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        string source = Path.Combine(probe.Directory, "fresh.png");
        File.WriteAllBytes(source, Convert.FromBase64String(OnePixelPng));

        LaunchResult launched = await LaunchAsync(probe.Directory, prepare: true, cancellation);

        Assert.Equal("done", launched.Prep.Import);
        Assert.Contains("imported because res://fresh.png had no .import file", launched.Prep.Note, StringComparison.Ordinal);
        Assert.True(File.Exists(source + ".import"), "the import wrote no fresh.png.import");
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ABlendIsNotImportedWhenBlenderImportIsDisabled()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        File.AppendAllText(Path.Combine(probe.Directory, "project.godot"), "\n[filesystem]\n\nimport/blender/enabled=false\n");
        File.WriteAllText(Path.Combine(probe.Directory, "block.blend"), "not a real blend file");

        LaunchResult launched = await LaunchAsync(probe.Directory, prepare: true, cancellation);

        Assert.Equal("not-needed", launched.Prep.Import);
        Assert.DoesNotContain("block.blend", launched.Prep.Note ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AnAssetChangedSinceItsImportIsImportedAgain()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        await ImportIconAsync(probe.Directory, cancellation);
        string changed = Path.Combine(probe.Directory, "icon.png");
        File.WriteAllBytes(changed, Convert.FromBase64String(RedPixelPng));
        File.SetLastWriteTimeUtc(changed, DateTime.UtcNow.AddSeconds(5));

        LaunchResult launched = await LaunchAsync(probe.Directory, prepare: true, cancellation);

        Assert.Equal("done", launched.Prep.Import);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ASidecarTheImportCreatedIsRecorded()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        string target = await ImportIconThenDeleteGodotFolderAsync(probe.Directory, cancellation);
        File.Copy(Path.Combine(probe.Directory, "icon.png"), Path.Combine(probe.Directory, "copied.png"));

        LaunchResult launched = await LaunchAsync(probe.Directory, prepare: true, cancellation);

        Assert.Equal("done", launched.Prep.Import);
        Assert.True(File.Exists(target), $"{target} was not imported");
        Assert.True(
            ImportFingerprints.Read(probe.Directory, NullLogger.Instance).ContainsKey("copied.png.import"),
            File.ReadAllText(ImportFingerprints.PathIn(probe.Directory))
        );
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AScriptTheImportGaveAUidIsListed()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        await ImportIconThenDeleteGodotFolderAsync(probe.Directory, cancellation);
        File.WriteAllText(Path.Combine(probe.Directory, "fresh.gd"), "extends Node\n");

        LaunchResult launched = await LaunchAsync(probe.Directory, prepare: true, cancellation);

        Assert.Equal("done", launched.Prep.Import);
        IReadOnlyList<string> written = launched.Prep.FilesWritten ?? [];
        Assert.True(
            written.Contains("res://fresh.gd.uid", StringComparer.Ordinal),
            $"fresh.gd.uid is not in prep.filesWritten: {string.Join(", ", written)}"
        );
        Assert.True(File.Exists(Path.Combine(probe.Directory, "fresh.gd.uid")), "the import wrote no fresh.gd.uid");

        await _harness.Sessions.StopAsync(null, cancellation);
        LaunchResult again = await LaunchAsync(probe.Directory, prepare: true, cancellation);

        Assert.Equal("not-needed", again.Prep.Import);
        Assert.Null(again.Prep.FilesWritten);
        Assert.Null(again.Prep.FilesRemoved);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ChangedImportSettingsAreImportedAgain()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        await ImportIconAsync(probe.Directory, cancellation);
        Assert.Equal("not-needed", (await LaunchAsync(probe.Directory, prepare: true, cancellation)).Prep.Import);
        await _harness.Sessions.StopAsync(null, cancellation);

        string sidecar = Path.Combine(probe.Directory, "icon.png.import");
        string settings = File.ReadAllText(sidecar);
        string changed = settings.Replace("compress/mode=0", "compress/mode=1", StringComparison.Ordinal);
        Assert.NotEqual(settings, changed);
        File.WriteAllText(sidecar, changed);

        Assert.Equal("done", (await LaunchAsync(probe.Directory, prepare: true, cancellation)).Prep.Import);
        await _harness.Sessions.StopAsync(null, cancellation);

        Assert.Equal("not-needed", (await LaunchAsync(probe.Directory, prepare: true, cancellation)).Prep.Import);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AnImportWhileAnotherSessionIsLiveIsRefused()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        await ImportIconThenDeleteGodotFolderAsync(probe.Directory, cancellation);
        await _harness.Sessions.LaunchAsync(Request(probe.Directory, prepare: false), "first", cancellation);

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() =>
            _harness.Sessions.LaunchAsync(Request(probe.Directory, prepare: true), "second", cancellation)
        );

        Assert.Equal(
            $"the project at {ProjectPaths.Normalise(probe.Directory)} needs a Godot import, but session(s) first are running on it; "
                + "stop them first, or pass options.prepare: \"never\" to launch without importing.",
            refused.Message
        );
        Assert.Equal(["first"], _harness.Sessions.List(includeStopped: true).Select(session => session.Name));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task TwoLaunchesAtOnceOnAFolderNeedingAnImportImportOnce()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        string target = await ImportIconThenDeleteGodotFolderAsync(probe.Directory, cancellation);

        // Both are reserved, and so starting, before either prep runs: the second waits on the folder's lock, not refused.
        Task<LaunchResult> first = _harness.Sessions.LaunchAsync(Request(probe.Directory, prepare: true), "first", cancellation);
        Task<LaunchResult> second = _harness.Sessions.LaunchAsync(Request(probe.Directory, prepare: true), "second", cancellation);
        LaunchResult[] launched = await Task.WhenAll(first, second);

        Assert.Equal(["done", "not-needed"], launched.Select(result => result.Prep.Import).Order(StringComparer.Ordinal));
        Assert.True(File.Exists(target));
    }

    [Fact(Timeout = BuildTestTimeoutMs)]
    public async Task APrepWrapperRunsTheBuildAndTheImport()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.Unbuilt());
        await ImportIconThenDeleteGodotFolderAsync(csProbe.Directory, cancellation);
        string marker = WritePrepWrapper(csProbe.Directory, RunningWrapper);
        string logFolder = Path.Combine(csProbe.Directory, ".godot", "godot-mcp");

        LaunchResult launched = await LaunchAsync(csProbe.Directory, prepare: true, cancellation);
        await _harness.Sessions.StopAsync(null, cancellation);

        string[] ran = File.ReadAllLines(marker);
        Assert.Equal("built", launched.Prep.Build);
        Assert.Equal("done", launched.Prep.Import);
        Assert.Contains(ran, line => line.StartsWith("dotnet", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(ran, line => line.Contains("godot", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(Path.Combine(logFolder, "build.log"), launched.Prep.BuildLog);
        Assert.Contains("CsProbe.dll", File.ReadAllText(launched.Prep.BuildLog!), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(logFolder, "build.wrapper.log")), "build.wrapper.log does not exist");
        Assert.True(File.Exists(Path.Combine(logFolder, "import.wrapper.log")), "import.wrapper.log does not exist");
        Assert.Contains("ran through prepWrapper (pwsh)", launched.Prep.Note, StringComparison.Ordinal);
        Assert.Equal("gate: passed in 1 s (load-adjusted 1 s, ceiling 300 s)", launched.Prep.BuildGate);
        Assert.Equal("gate: passed in 1 s (load-adjusted 1 s, ceiling 300 s)", launched.Prep.ImportGate);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task APrepWrapperExiting124StopsTheBuild()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.Unbuilt());
        string marker = WritePrepWrapper(csProbe.Directory, StoppingWrapper);
        string logFolder = Path.Combine(csProbe.Directory, ".godot", "godot-mcp");

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() => LaunchAsync(csProbe.Directory, prepare: true, cancellation));

        Assert.Equal(
            $"the prep wrapper stopped the build (exit 124); its log: {Path.Combine(logFolder, "build.log")}; "
                + $"the wrapper's output: {Path.Combine(logFolder, "build.wrapper.log")}",
            refused.Message
        );
        Assert.Equal("stopped", SavedBuild.Load(csProbe.Directory)?.State);
        Assert.False(File.Exists(marker), "the stopping wrapper ran its command");
        Assert.Empty(_harness.Sessions.List(includeStopped: true));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AStoppedImportNamesTheFilesItWrote()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        await ImportIconThenDeleteGodotFolderAsync(probe.Directory, cancellation);
        WritePrepWrapper(probe.Directory, UidWritingStoppingWrapper);

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() => LaunchAsync(probe.Directory, prepare: true, cancellation));

        Assert.StartsWith("the prep wrapper stopped the import", refused.Message, StringComparison.Ordinal);
        Assert.EndsWith(" Before it stopped, the import wrote res://stopped.gd.uid.", refused.Message, StringComparison.Ordinal);
        Assert.Empty(_harness.Sessions.List(includeStopped: true));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AGateMarkerVerdictOnAColdFirstImportRunsTheSecondPass()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        await ImportIconThenDeleteGodotFolderAsync(probe.Directory, cancellation);
        string marker = WritePrepWrapper(probe.Directory, MarkerFailingWrapper);
        string logFolder = Path.Combine(probe.Directory, ".godot", "godot-mcp");

        LaunchResult launched = await LaunchAsync(probe.Directory, prepare: true, cancellation);
        await _harness.Sessions.StopAsync(null, cancellation);

        Assert.Equal("done", launched.Prep.Import);
        Assert.Contains("The import ran twice, because its first pass logged errors", launched.Prep.Note, StringComparison.Ordinal);
        Assert.Equal(2, File.ReadAllLines(marker).Count(line => line.Contains("godot", StringComparison.OrdinalIgnoreCase)));
        Assert.True(File.Exists(Path.Combine(logFolder, "import.2.log")), "import.2.log does not exist");
        Assert.Equal("gate: passed in 1 s (load-adjusted 1 s, ceiling 300 s)", launched.Prep.ImportGate);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AWrapperExiting1WithoutTheGatesLineRefusesTheImport()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        await ImportIconThenDeleteGodotFolderAsync(probe.Directory, cancellation);
        WritePrepWrapper(probe.Directory, GodotFailingWrapper);

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() => LaunchAsync(probe.Directory, prepare: true, cancellation));

        Assert.StartsWith("The Godot import of ", refused.Message, StringComparison.Ordinal);
        Assert.Contains(" exited 1, so the game was not started.", refused.Message, StringComparison.Ordinal);
        Assert.Empty(_harness.Sessions.List(includeStopped: true));
    }

    [Fact(Timeout = BuildTestTimeoutMs)]
    public async Task TheCompileItemsListingRunsThroughThePrepWrapper()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.Unbuilt());
        string marker = WritePrepWrapper(csProbe.Directory, CeilingWrapper, "{ceiling}", "{log}");
        string logFolder = Path.Combine(csProbe.Directory, ".godot", "godot-mcp");

        IReadOnlyList<string> items = await ProjectPrep.CompileItemsAsync(
            csProbe.Directory,
            Path.Combine(csProbe.Directory, "CsProbe.csproj"),
            NullLogger.Instance,
            cancellation
        );

        Assert.Contains(csProbe.SourcePath("CsProbeNode.cs"), items, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("dotnet.exe", Assert.Single(File.ReadAllLines(marker)), ignoreCase: true);
        // A gate refuses a command it does not know that asks for more than 120 s.
        Assert.Equal("120", Assert.Single(File.ReadAllLines(Path.Combine(csProbe.Directory, "prep-wrapper-ceiling.txt"))));
        // The listing's .log, .json and .wrapper.log all go once it succeeds.
        Assert.Empty(Directory.GetFiles(logFolder, "compile-items-*"));
    }

    [Fact(Timeout = BuildTestTimeoutMs)]
    public async Task AStoppedCompileItemsListingSaysTheWrapperStoppedIt()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.Unbuilt());
        string marker = WritePrepWrapper(csProbe.Directory, StoppingWrapper);
        string logFolder = Path.Combine(csProbe.Directory, ".godot", "godot-mcp");
        string csproj = Path.Combine(csProbe.Directory, "CsProbe.csproj");

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() =>
            ProjectPrep.CompileItemsAsync(csProbe.Directory, csproj, NullLogger.Instance, cancellation)
        );

        string wrapperLog = Assert.Single(Directory.GetFiles(logFolder, "compile-items-*.wrapper.log"));
        string log = wrapperLog[..^".wrapper.log".Length] + ".log";
        Assert.Equal(
            $"the prep wrapper stopped the Compile items listing of {csproj} (exit 124); its log: {log}; the wrapper's output: {wrapperLog}",
            refused.Message
        );
        Assert.False(File.Exists(marker), "the stopping wrapper ran its command");
    }

    [Fact(Timeout = BuildTestTimeoutMs)]
    public async Task APrefixingPrepWrappersBuildDiagnosticsNameTheirOwnFile()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.Unbuilt());
        csProbe.WriteSource("ProbeWarn.cs", "public static class ProbeWarn { public static void M() { int unused; } }\n");
        WritePrepWrapper(csProbe.Directory, PrefixingWrapper);

        LaunchResult launched = await LaunchAsync(csProbe.Directory, prepare: true, cancellation);
        await _harness.Sessions.StopAsync(null, cancellation);

        Assert.Equal("built", launched.Prep.Build);
        BuildDiagnostic warning = Assert.Single(SavedBuild.Load(csProbe.Directory)!.Diagnostics, d => d.Code == "CS0168");
        Assert.Equal(csProbe.SourcePath("ProbeWarn.cs"), warning.File, ignoreCase: true);
        Assert.Equal(1, warning.Line);
    }

    [Fact(Timeout = BuildTestTimeoutMs)]
    public async Task AStoppedBuildLeavesNoEarlierBuildsDiagnostics()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.Unbuilt());
        const string warn = "public static class ProbeWarn { public static void M() { int unused; } }\n";
        csProbe.WriteSource("ProbeWarn.cs", warn);
        WritePrepWrapper(csProbe.Directory, RunningWrapper);

        LaunchResult launched = await LaunchAsync(csProbe.Directory, prepare: true, cancellation);
        await _harness.Sessions.StopAsync(null, cancellation);

        Assert.Equal("built", launched.Prep.Build);
        Assert.Contains(SavedBuild.Load(csProbe.Directory)!.Diagnostics, diagnostic => diagnostic.Code == "CS0168");

        WritePrepWrapper(csProbe.Directory, StoppingWrapper);
        csProbe.WriteSource("ProbeWarn.cs", warn + "\n");
        await Assert.ThrowsAsync<SessionException>(() => LaunchAsync(csProbe.Directory, prepare: true, cancellation));

        string log = Path.Combine(csProbe.Directory, ".godot", "godot-mcp", "build.log");
        Assert.Empty(SavedBuild.Load(csProbe.Directory)!.Diagnostics);
        Assert.False(File.Exists(Path.Combine(csProbe.Directory, ".godot", "godot-mcp", "build.diagnostics.log")));
        Assert.False(
            File.Exists(log) && File.ReadAllText(log).Contains("CS0168", StringComparison.Ordinal),
            "build.log still holds the earlier build's warning"
        );
    }

    /// <summary>
    /// Writes <paramref name="script"/> as the copy's prep wrapper, run by pwsh from the project folder, and commits it with its
    /// godot-mcp.json; returns the file the running wrapper notes each command in.
    /// </summary>
    private static string WritePrepWrapper(string project, string script) => WritePrepWrapper(project, script, "{log}");

    /// <summary><see cref="WritePrepWrapper(string, string)"/> with the tokens the wrapper takes before "--".</summary>
    private static string WritePrepWrapper(string project, string script, params string[] tokens)
    {
        string arguments = string.Join(", ", tokens.Select(token => $"\"{token}\""));
        File.WriteAllText(Path.Combine(project, "prep-wrapper.ps1"), script);
        File.WriteAllText(
            Path.Combine(project, ProjectProfile.FileName),
            $$"""{ "prepWrapper": ["pwsh", "-NoProfile", "-File", "prep-wrapper.ps1", {{arguments}}, "--"] }""" + "\n"
        );
        Git.CommitAll(project);
        return Path.Combine(project, "prep-wrapper-ran.txt");
    }

    /// <summary>Adds a PNG and imports it with Godot the way the editor would; returns the file the import wrote.</summary>
    internal static async Task<string> ImportIconAsync(string project, CancellationToken cancellation)
    {
        File.WriteAllBytes(Path.Combine(project, "icon.png"), Convert.FromBase64String(OnePixelPng));
        string log = Path.Combine(Path.GetTempPath(), "godot-mcp-tests", $"import-{Guid.NewGuid():N}.log");
        ToolProcessRequest import = new(
            Installation.FindGodot(),
            ["--headless", "--path", project, "--import"],
            project,
            log,
            TimeSpan.FromSeconds(60)
        );
        ToolProcessResult imported = await ToolProcess.RunAsync(import, NullLogger.Instance, cancellation);
        File.Delete(log);
        Assert.Equal(0, imported.ExitCode);
        string sidecar = File.ReadAllText(Path.Combine(project, "icon.png.import"));
        Match dest = DestFile().Match(sidecar);
        Assert.True(dest.Success, $"no dest_files in icon.png.import:\n{sidecar}");
        string target = Path.Combine(project, dest.Groups[1].Value);
        Assert.True(File.Exists(target));
        return target;
    }

    /// <summary>Adds a PNG, imports it with Godot the way the editor would, then deletes .godot/; returns the import's target.</summary>
    internal static async Task<string> ImportIconThenDeleteGodotFolderAsync(string project, CancellationToken cancellation)
    {
        string target = await ImportIconAsync(project, cancellation);
        Directory.Delete(Path.Combine(project, ".godot"), recursive: true);
        return target;
    }

    private T Track<T>(T project)
        where T : IDisposable
    {
        _projects.Add(project);
        return project;
    }

    private static LaunchRequest Request(string directory, bool prepare) => new(directory, null, [], [], true, false, prepare);

    private Task<LaunchResult> LaunchAsync(string directory, bool prepare, CancellationToken cancellation) =>
        _harness.Sessions.LaunchAsync(Request(directory, prepare), null, cancellation);

    private async Task<JsonNode> CallAsync(string node, string method, params string[] argsJson)
    {
        JsonElement[] args = [.. argsJson.Select(arg => JsonSerializer.Deserialize<JsonElement>(arg))];
        string json = await _tools.CallMethodAsync(node, method, args, cancellationToken: TestContext.Current.CancellationToken);
        return JsonNode.Parse(json)!;
    }

    [GeneratedRegex("dest_files=\\[\"res://([^\"]+)\"")]
    private static partial Regex DestFile();
}
