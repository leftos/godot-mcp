using System.Text.Json.Nodes;
using GodotMcp.Server.Session;
using GodotMcp.Server.Tools;
using GodotMcp.Server.Wire;
using GodotMcp.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;

namespace GodotMcp.Tests.Session;

/// <summary>
/// The prep checks that read no repository: which csproj and assembly a project has, the compile-items log, the compiler
/// errors a failed build reports, and the prepare option.
/// </summary>
[Collection(LaunchRefusesNoGlTests.GodotPathCollection)]
public sealed class ProjectPrepChecksTests : IDisposable
{
    private const string GlobalLoaderSource = "[GlobalClass, Tool]\npublic partial class Loader : ResourceFormatLoader { }\n";
    private const string GlobalLoaderCache = "list=[{\n\"class\": &\"Loader\"\n}]\n";

    private const string TextValue48 =
        "Object(InputEventKey,\n\"resource_name\": \"first\n[node name=\\\"Fake\\\"]\n"
        + "window/size/viewport_width=1\nlast\",\n\"script\": null\n)";

    private readonly TempDirectory _temp = new();
    private readonly string? _configuredGodot = Environment.GetEnvironmentVariable(Installation.GodotPathVariable);
    private readonly string _godot = typeof(ProjectPrepChecksTests).Assembly.Location;

    public ProjectPrepChecksTests() => Environment.SetEnvironmentVariable(Installation.GodotPathVariable, _godot);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(Installation.GodotPathVariable, _configuredGodot);
        _temp.Dispose();
    }

    /// <summary>A GDScript game with a .uid file and no UID cache, so an import is due.</summary>
    private string ImportDueGame()
    {
        string game = ProjectPrepFixtures.CreateGame(_temp, null);
        File.WriteAllText(Path.Combine(game, "main.gd"), "extends Node\n");
        File.WriteAllText(Path.Combine(game, "main.gd.uid"), "uid://bq3lfv6wdnbx8\n");
        return game;
    }

    /// <summary>A C# game whose Debug assembly is recorded current, so the prep's build is up to date.</summary>
    private string CSharpGame(bool importDue)
    {
        string game = ProjectPrepFixtures.CreateGame(_temp, null, "Game.csproj");
        if (importDue)
        {
            File.WriteAllText(Path.Combine(game, "main.gd"), "extends Node\n");
            File.WriteAllText(Path.Combine(game, "main.gd.uid"), "uid://bq3lfv6wdnbx8\n");
        }

        ProjectPrepFixtures.WriteFile(PrepScan.AssemblyPath(game, "Game"), "dll", ProjectPrepFixtures.Built);
        ProjectPrepFixtures.RecordBuild(game);
        return game;
    }

    /// <summary>A game building Solo, with its assembly written <paramref name="built"/> and one source declaring Loader.</summary>
    private string GlobalClassGame(DateTime built, string source = GlobalLoaderSource)
    {
        string game = ProjectPrepFixtures.CreateGame(_temp, null, "Solo.csproj");
        string assembly = PrepScan.AssemblyPath(game, "Solo");
        ProjectPrepFixtures.WriteFile(assembly, "dll", built);
        File.WriteAllText(Path.Combine(game, "Loader.cs"), source);
        return game;
    }

    private static void WriteClassCache(string game, string text, DateTime written) =>
        ProjectPrepFixtures.WriteFile(PrepScan.ClassCachePath(game), text, written);

    private static bool IsStale(string game, params string[] extraInputs) =>
        PrepScan.IsFormatClassStale(game, new ProjectFiles([Path.Combine(game, "Loader.cs"), .. extraInputs], [], [], [], [], []));

    private const string KilledClause = "within 300 s of load-adjusted time (wall 482.1 s, machine free 62% on average)";

    [Fact]
    public void AStepKilledWhileItsWrapperWaitedQuotesTheWait()
    {
        ToolProcessResult killed = new(-1, TimeSpan.FromSeconds(482), KillReason.Ceiling, KilledClause)
        {
            LastWait = "gate: still waiting for a heavy slot (480 s; 1 busy)",
        };

        string message = ProjectPrep.KilledStepMessage("The Godot import of X:\\g", killed, "the game was not started", "X:\\g\\import.log");

        Assert.Equal(
            $"The Godot import of X:\\g did not finish {KilledClause}, so it was stopped with its whole process tree and the game was "
                + "not started. It was still waiting for a slot: \"gate: still waiting for a heavy slot (480 s; 1 busy)\". "
                + "Its log: X:\\g\\import.log",
            message
        );
    }

    [Fact]
    public void AStepKilledWithNoWaitSaysWhatItSaidBefore()
    {
        ToolProcessResult killed = new(-1, TimeSpan.FromSeconds(482), KillReason.Ceiling, KilledClause);

        string message = ProjectPrep.KilledStepMessage("The C# build of X:\\g\\G.csproj", killed, "the game was not started", "X:\\b.log");

        Assert.Equal(
            $"The C# build of X:\\g\\G.csproj did not finish {KilledClause}, so it was stopped with its whole process tree and "
                + "the game was not started. Its log: X:\\b.log",
            message
        );
    }

    [Fact]
    public void AGlobalClassWithNoClassCacheIsStale() => Assert.True(IsStale(GlobalClassGame(ProjectPrepFixtures.Built)));

    [Fact]
    public void AGlobalClassMissingFromAnOlderCacheIsStale()
    {
        string game = GlobalClassGame(ProjectPrepFixtures.Later);
        WriteClassCache(game, "list=[]\n", ProjectPrepFixtures.Old);

        Assert.True(IsStale(game));
    }

    [Fact]
    public void AGlobalClassInAnOlderCacheIsNotStale()
    {
        string game = GlobalClassGame(ProjectPrepFixtures.Later);
        WriteClassCache(game, GlobalLoaderCache, ProjectPrepFixtures.Old);

        Assert.False(IsStale(game));
    }

    [Fact]
    public void ACacheNewerThanTheAssemblyIsNotAskedAgain()
    {
        string game = GlobalClassGame(ProjectPrepFixtures.Old);
        WriteClassCache(game, "list=[]\n", ProjectPrepFixtures.Later);

        Assert.False(IsStale(game));
    }

    [Fact]
    public void AMissingAssemblyMakesNoImportDue()
    {
        string game = GlobalClassGame(ProjectPrepFixtures.Built);
        File.Delete(PrepScan.AssemblyPath(game, "Solo"));

        Assert.False(IsStale(game));
    }

    [Fact]
    public void NoCsprojMakesNoImportDue()
    {
        string game = GlobalClassGame(ProjectPrepFixtures.Built);
        File.Delete(Path.Combine(game, "Solo.csproj"));

        Assert.False(IsStale(game));
    }

    [Fact]
    public void SeveralCsprojsMakeNoImportDue()
    {
        string game = GlobalClassGame(ProjectPrepFixtures.Built);
        File.WriteAllText(Path.Combine(game, "Other.csproj"), string.Empty);

        Assert.False(IsStale(game));
    }

    [Fact]
    public void NoGlobalClassInAnySourceIsNotStale()
    {
        string game = GlobalClassGame(ProjectPrepFixtures.Later, "public partial class Plain : Node { }\n");
        WriteClassCache(game, "list=[]\n", ProjectPrepFixtures.Old);

        Assert.False(IsStale(game));
    }

    [Fact]
    public void NoGlobalClassAndNoCacheIsNotStale() =>
        Assert.False(IsStale(GlobalClassGame(ProjectPrepFixtures.Built, "public partial class Plain : Node { }\n")));

    [Fact]
    public void AGlobalClassOnlyInASiblingFolderIsNotStale()
    {
        string game = GlobalClassGame(ProjectPrepFixtures.Later, "public partial class Plain : Node { }\n");
        WriteClassCache(game, "list=[]\n", ProjectPrepFixtures.Old);
        string sibling = _temp.Combine("sibling", "Outside.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(sibling)!);
        File.WriteAllText(sibling, GlobalLoaderSource);

        Assert.False(IsStale(game, sibling));
    }

    [Fact]
    public void AnImportThatRegistersAGlobalClassRunsTwice()
    {
        string game = GlobalClassGame(ProjectPrepFixtures.Later);
        ProjectFiles files = new([Path.Combine(game, "Loader.cs")], [], [], [], [], []);
        WriteClassCache(game, "list=[]\n", ProjectPrepFixtures.Old);
        IReadOnlySet<string> before = PrepScan.CachedFormatClasses(game, files);
        WriteClassCache(game, GlobalLoaderCache, ProjectPrepFixtures.Latest);
        IReadOnlySet<string> after = PrepScan.CachedFormatClasses(game, files);

        Assert.Empty(before);
        Assert.Equal(["Loader"], after);
        Assert.True(ProjectPrep.RegisteredNewClasses(before, after));
    }

    [Fact]
    public void AnImportThatRegistersNoNewGlobalClassRunsOnce()
    {
        HashSet<string> loader = new(["Loader"], StringComparer.Ordinal);

        Assert.False(ProjectPrep.RegisteredNewClasses(loader, loader));
        Assert.False(ProjectPrep.RegisteredNewClasses(new HashSet<string>(), new HashSet<string>()));
    }

    [Fact]
    public void AGlobalClassThatIsNoLoaderOrSaverMakesNoImportDue() =>
        Assert.False(IsStale(GlobalClassGame(ProjectPrepFixtures.Built, "[GlobalClass]\npublic partial class Loader : Resource { }\n")));

    [Theory]
    [InlineData("[GlobalClass]\npublic partial class XscnLoader : ResourceFormatLoader { }", "XscnLoader")]
    [InlineData("[Tool, GlobalClass]\n[Icon(\"x\")]\npublic sealed partial class Saver : ResourceFormatSaver { }", "Saver")]
    public void TheMatcherFindsALoaderOrSaverNamedAfterItsFile(string source, string stem) =>
        Assert.Equal([stem], PrepScan.FormatClassesIn(source, stem));

    [Theory]
    [InlineData("[GlobalClass]\npublic partial class Found : Resource { }", "Found")]
    [InlineData("[GlobalClassName]\npublic partial class Found : ResourceFormatLoader { }", "Found")]
    [InlineData("// [GlobalClass]\npublic partial class Found : ResourceFormatLoader { }", "Found")]
    [InlineData("[GlobalClass]\npublic partial class Found : MyBase { }", "Found")]
    [InlineData("[GlobalClass]\npublic partial class Found : ResourceFormatLoader { }", "Other")]
    [InlineData("[GlobalClass]\npublic partial class Found : Resource { }\npublic partial class Later : ResourceFormatLoader { }", "Found")]
    [InlineData("[GlobalClass]\npublic partial class Found : Resource { }\npublic partial class Later : ResourceFormatLoader { }", "Later")]
    public void TheMatcherSkipsAnythingElse(string source, string stem) => Assert.Empty(PrepScan.FormatClassesIn(source, stem));

    [Fact]
    public void FindsTheCsprojNamedByAssemblyName()
    {
        string game = ProjectPrepFixtures.CreateGame(_temp, "Named", "Named.csproj", "Other.csproj");

        CsprojLookup lookup = PrepScan.FindCsproj(game);

        Assert.Equal(CsprojKind.Found, lookup.Kind);
        Assert.Equal(Path.Combine(game, "Named.csproj"), lookup.ProjectFile);
        Assert.Equal("Named", lookup.AssemblyName);
    }

    [Fact]
    public void ATagLikeLineInsideAStringHidesNoAssemblyName()
    {
        string game = ProjectPrepFixtures.CreateGame(_temp, null, "Named.csproj", "Other.csproj");
        File.AppendAllText(Path.Combine(game, "project.godot"), $"\n[dotnet]\n\nprobe/obj={TextValue48}\nproject/assembly_name=\"Named\"\n");

        Assert.Equal("Named", PrepScan.FindCsproj(game).AssemblyName);
    }

    [Fact]
    public void FallsBackToTheOnlyCsprojBesideProjectGodot()
    {
        string game = ProjectPrepFixtures.CreateGame(_temp, null, "Solo.csproj");

        CsprojLookup lookup = PrepScan.FindCsproj(game);

        Assert.Equal(CsprojKind.Found, lookup.Kind);
        Assert.Equal(Path.Combine(game, "Solo.csproj"), lookup.ProjectFile);
        Assert.Equal("Solo", lookup.AssemblyName);
    }

    [Fact]
    public void ReportsNoCsproj()
    {
        string game = ProjectPrepFixtures.CreateGame(_temp, null);

        CsprojLookup lookup = PrepScan.FindCsproj(game);

        Assert.Equal(CsprojKind.None, lookup.Kind);
        Assert.Null(lookup.ProjectFile);
    }

    [Fact]
    public void SkipsSeveralCsprojWithANoteNamingThem()
    {
        string game = ProjectPrepFixtures.CreateGame(_temp, null, "A.csproj", "B.csproj");

        CsprojLookup lookup = PrepScan.FindCsproj(game);

        Assert.Equal(CsprojKind.Several, lookup.Kind);
        Assert.Null(lookup.ProjectFile);
        Assert.Contains("A.csproj", lookup.Note, StringComparison.Ordinal);
        Assert.Contains("B.csproj", lookup.Note, StringComparison.Ordinal);
        Assert.Contains("assembly_name", lookup.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void TheAssemblyIsUnderGodotsMonoTempFolder()
    {
        string game = ProjectPrepFixtures.CreateGame(_temp, null, "Solo.csproj");

        Assert.Equal(Path.Combine(game, ".godot", "mono", "temp", "bin", ProjectPrep.Configuration, "Solo.dll"), PrepScan.AssemblyPath(game, "Solo"));
    }

    [Fact]
    public void CompilerErrorsAreDeduplicatedAcrossMsBuildsSummary()
    {
        const string file = @"D:\t\CsProbe\CsProbeNode.cs";
        const string project = @" [D:\t\CsProbe\CsProbe.csproj]";
        string log = string.Join(
            '\n',
            "  Determining projects to restore...",
            "  All projects are up-to-date for restore.",
            $"{file}(9,31): error CS1002: ; expected{project}",
            $"{file}(11,5): error CS0103: The name 'oops' does not exist in the current context{project}",
            $"{file}(4,1): warning CS8019: Unnecessary using directive.{project}",
            string.Empty,
            "Build FAILED.",
            string.Empty,
            $"{file}(4,1): warning CS8019: Unnecessary using directive.{project}",
            $"{file}(9,31): error CS1002: ; expected{project}",
            $"{file}(11,5): error CS0103: The name 'oops' does not exist in the current context{project}",
            "    1 Warning(s)",
            "    2 Error(s)"
        );

        CompilerErrorList errors = CompilerErrors.Parse(log);

        Assert.Equal([$"{file}:9: CS1002 ; expected", $"{file}:11: CS0103 The name 'oops' does not exist in the current context"], errors.Errors);
        Assert.Equal(2, errors.Total);
    }

    [Fact]
    public void CompilerErrorsAreCappedAtTwenty()
    {
        string log = string.Join('\n', Enumerable.Range(1, 25).Select(line => $@"C:\p\A.cs({line},1): error CS1002: ; expected [C:\p\A.csproj]"));

        CompilerErrorList errors = CompilerErrors.Parse(log);

        Assert.Equal(20, errors.Errors.Count);
        Assert.Equal(25, errors.Total);
        Assert.Equal(@"C:\p\A.cs:20: CS1002 ; expected", errors.Errors[^1]);
    }

    [Fact]
    public void AQuoteListsTheErrorsThenHowManyWereLeftOut()
    {
        string log = string.Join('\n', Enumerable.Range(1, 25).Select(line => $@"C:\p\A.cs({line},1): error CS1002: ; expected [C:\p\A.csproj]"));

        string[] quoted = CompilerErrors.Parse(log).Quote().Split('\n');

        Assert.Equal(21, quoted.Length);
        Assert.Equal(@"C:\p\A.cs:1: CS1002 ; expected", quoted[0]);
        Assert.Equal(@"C:\p\A.cs:20: CS1002 ; expected", quoted[19]);
        Assert.Equal("(and 5 more)", quoted[20]);
    }

    [Fact]
    public void AQuoteOfAllTheErrorsOrOfNoneHasNoOmittedLine()
    {
        const string log = @"C:\p\A.cs(3,1): error CS1002: ; expected [C:\p\A.csproj]";

        Assert.Equal(@"C:\p\A.cs:3: CS1002 ; expected", CompilerErrors.Parse(log).Quote());
        Assert.Equal("No compiler errors were found in its output.", CompilerErrors.Parse("Build FAILED.").Quote());
    }

    [Fact]
    public void BuildDiagnosticsAreErrorsAndWarningsWithTheirPositionsDeduplicated()
    {
        const string file = @"D:\t\CsProbe\CsProbeNode.cs";
        const string project = @" [D:\t\CsProbe\CsProbe.csproj]";
        string log = string.Join(
            '\n',
            $"{file}(9,31): error CS1002: ; expected{project}",
            $"{file}(12,13): warning CS0219: The variable 'unused' is assigned but its value is never used{project}",
            $"CSC : warning CS2008: No source files specified.{project}",
            "error MSB1009: Project file does not exist.",
            "Build FAILED.",
            $"{file}(12,13): warning CS0219: The variable 'unused' is assigned but its value is never used{project}",
            $"{file}(9,31): error CS1002: ; expected{project}",
            $"{file}(9,40): error CS1002: ; expected{project}"
        );

        IReadOnlyList<BuildDiagnostic> diagnostics = CompilerErrors.ParseDiagnostics(log);

        Assert.Equal(
            [
                new BuildDiagnostic(file, 9, 31, "CS1002", "; expected", "error"),
                new BuildDiagnostic(file, 12, 13, "CS0219", "The variable 'unused' is assigned but its value is never used", "warning"),
                new BuildDiagnostic("CSC", null, null, "CS2008", "No source files specified.", "warning"),
                new BuildDiagnostic(null, null, null, "MSB1009", "Project file does not exist.", "error"),
                new BuildDiagnostic(file, 9, 40, "CS1002", "; expected", "error"),
            ],
            diagnostics
        );
        // The flat error list names no column, so the two CS1002s on line 9 read as one.
        Assert.Equal([$"{file}:9: CS1002 ; expected", "MSB1009 Project file does not exist."], CompilerErrors.Errors(diagnostics).Errors);
    }

    [Fact]
    public void BuildDiagnosticsReadTheFileLoggerWhenItWroteTheBuildsDiagnostics()
    {
        const string file = @"D:\t\CsProbe\ProbeWarn.cs";
        const string project = @" [D:\t\CsProbe\CsProbe.csproj]";
        string fileLogger = $"{file}(1,62): warning CS0168: The variable 'unused' is declared but never used{project}";
        const string buildLog = "2026-01-01T00:00:00 out Build succeeded.";

        IReadOnlyList<BuildDiagnostic> diagnostics = ProjectPrep.BuildDiagnostics(fileLogger, buildLog, failed: false);

        Assert.Equal([new BuildDiagnostic(file, 1, 62, "CS0168", "The variable 'unused' is declared but never used", "warning")], diagnostics);
    }

    [Fact]
    public void BuildDiagnosticsFallBackToTheBuildLogWhenTheFileLoggerWroteNothing()
    {
        const string buildLog = "MSBUILD : error MSB1009: Project file does not exist.";

        IReadOnlyList<BuildDiagnostic> diagnostics = ProjectPrep.BuildDiagnostics(null, buildLog, failed: true);

        BuildDiagnostic error = Assert.Single(diagnostics);
        Assert.Equal("MSB1009", error.Code);
        Assert.Equal(BuildDiagnostic.Error, error.Severity);
    }

    [Fact]
    public void AFailedBuildWhoseFileLoggerHoldsNoErrorReadsTheBuildLog()
    {
        const string file = @"D:\t\CsProbe\CsProbeNode.cs";
        const string project = @" [D:\t\CsProbe\CsProbe.csproj]";
        string fileLogger = $"{file}(12,13): warning CS0219: The variable 'unused' is assigned but its value is never used{project}";
        const string buildLog = "MSBUILD : error MSB1009: Project file does not exist.";

        IReadOnlyList<BuildDiagnostic> diagnostics = ProjectPrep.BuildDiagnostics(fileLogger, buildLog, failed: true);

        BuildDiagnostic error = Assert.Single(diagnostics);
        Assert.Equal("MSB1009", error.Code);
        Assert.Equal(BuildDiagnostic.Error, error.Severity);
    }

    [Fact]
    public void EachCompileItemsEvaluationLogsToAFileOfItsOwn()
    {
        string game = ProjectPrepFixtures.CreateGame(_temp, null, "Solo.csproj");

        string first = ProjectPrep.CompileItemsLog(game);
        string second = ProjectPrep.CompileItemsLog(game);

        Assert.NotEqual(first, second);
        foreach (string log in new[] { first, second })
        {
            Assert.Equal(ProjectPrep.LogFolder(game), Path.GetDirectoryName(log));
            Assert.Matches("^compile-items-[0-9a-f]{32}\\.log$", Path.GetFileName(log));
        }
    }

    [Fact]
    public async Task AnAssemblyNameWithoutItsCsprojBuildsNothingAndSaysWhy()
    {
        string game = ProjectPrepFixtures.CreateGame(_temp, "Missing", "Other.csproj");

        PrepResult result = await ProjectPrep.RunAsync(
            new PrepContext(game, NullLogger.Instance, () => [], () => { }) { RetryBootCrashOnce = false },
            TestContext.Current.CancellationToken
        );

        Assert.Equal("no-csproj", result.Build);
        Assert.Null(result.BuildMs);
        Assert.Equal("not-needed", result.Import);
        Assert.Contains("assembly_name is \"Missing\"", result.Note, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(game, "Missing.csproj"), result.Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheImportHookRunsOnceNoSessionRefusesTheImportAndBeforeItStarts()
    {
        string game = ImportDueGame();
        List<string> calls = [];
        PrepContext context = new(
            game,
            NullLogger.Instance,
            () =>
            {
                calls.Add("sessions");
                return [];
            },
            () =>
            {
                calls.Add("hook");
                // Thrown so the import after it never runs: the prep ends with this, not with a Godot run.
                throw new InvalidOperationException("the hook ran");
            }
        )
        {
            RetryBootCrashOnce = false,
        };

        InvalidOperationException stopped = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ProjectPrep.RunAsync(context, TestContext.Current.CancellationToken)
        );

        Assert.Equal("the hook ran", stopped.Message);
        Assert.Equal(["sessions", "hook"], calls);
    }

    [Fact]
    public async Task TheImportHookDoesNotRunWhenRunningSessionsRefuseTheImport()
    {
        string game = ImportDueGame();
        bool hooked = false;
        PrepContext context = new(game, NullLogger.Instance, () => ["game"], () => hooked = true) { RetryBootCrashOnce = false };

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() =>
            ProjectPrep.RunAsync(context, TestContext.Current.CancellationToken)
        );

        Assert.Contains("session(s) game are running on it", refused.Message, StringComparison.Ordinal);
        Assert.False(hooked);
    }

    [Fact]
    public async Task TheRefusalWhileSessionsRunNamesASourceWithNoImportFile()
    {
        string game = ProjectPrepFixtures.CreateGame(_temp, null);
        File.WriteAllText(Path.Combine(game, "block.glb"), "glb");
        PrepContext context = new(game, NullLogger.Instance, () => ["game"], () => { }) { RetryBootCrashOnce = false };

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() =>
            ProjectPrep.RunAsync(context, TestContext.Current.CancellationToken)
        );

        Assert.Equal(
            $"the project at {game} needs a Godot import (res://block.glb has no .import file), but session(s) game are running on it; "
                + "stop them first, or pass options.prepare: \"never\" to launch without importing.",
            refused.Message
        );
    }

    [Fact]
    public async Task AnImportThatWouldRewriteTheProjectIsRefusedBeforeTheSessionsAndTheHook()
    {
        string game = CSharpGame(importDue: true);
        List<string> calls = [];
        PrepContext context = new(
            game,
            NullLogger.Instance,
            () =>
            {
                calls.Add("sessions");
                return [];
            },
            () =>
            {
                calls.Add("hook");
                throw new InvalidOperationException("the hook ran");
            }
        )
        {
            RetryBootCrashOnce = false,
            GodotVersionOf = _ => "4.8.stable.mono.official",
        };

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() =>
            ProjectPrep.RunAsync(context, TestContext.Current.CancellationToken)
        );

        string csproj = Path.Combine(game, "Game.csproj");
        Assert.Equal(
            $"{csproj} is on Godot.NET.Sdk 4.7.2, and the server's Godot ({_godot}) is 4.8: an import would rewrite the project "
                + "file for 4.8, so Godot was not started. Point GODOT_PATH at a Godot 4.7 console executable, or change the "
                + "project's version on purpose by opening it once in the Godot 4.8 editor.",
            refused.Message
        );
        Assert.Empty(calls);
    }

    [Fact]
    public async Task AProjectWithNothingToImportIsNotRefusedByTheGuard()
    {
        string game = CSharpGame(importDue: false);
        bool readVersion = false;
        PrepContext context = new(game, NullLogger.Instance, () => [], () => { })
        {
            RetryBootCrashOnce = false,
            GodotVersionOf = _ =>
            {
                readVersion = true;
                return "4.8.stable.mono.official";
            },
        };

        PrepResult result = await ProjectPrep.RunAsync(context, TestContext.Current.CancellationToken);

        Assert.Equal("not-needed", result.Import);
        Assert.False(readVersion, "the guard read Godot's version for a project with nothing to import");
    }

    [Fact]
    public async Task ADueImportUnderTheSameMajorMinorStillAsksForTheSessions()
    {
        string game = CSharpGame(importDue: true);
        List<string> calls = [];
        PrepContext context = new(
            game,
            NullLogger.Instance,
            () =>
            {
                calls.Add("sessions");
                return ["game"];
            },
            () => calls.Add("hook")
        )
        {
            RetryBootCrashOnce = false,
            GodotVersionOf = _ => "4.7.2.stable.mono.official",
        };

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() =>
            ProjectPrep.RunAsync(context, TestContext.Current.CancellationToken)
        );

        Assert.Contains("session(s) game are running on it", refused.Message, StringComparison.Ordinal);
        Assert.Equal(["sessions"], calls);
    }

    [Fact]
    public async Task ARegistrysVersionSeamReachesAHeadlessPrepsGuard()
    {
        string game = CSharpGame(importDue: true);
        using BridgeListener listener = new(NullLogger<BridgeListener>.Instance);
        using SessionRegistry registry = SeamRegistry(listener);
        HeadlessRequest request = new(game, "validate", new JsonObject { ["targets"] = new JsonArray() }, HeadlessPrep.Run, TimeSpan.FromMinutes(1));

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() =>
            HeadlessRunner.RunAsync(registry, request, TestContext.Current.CancellationToken)
        );

        Assert.Equal(SdkRefusal(game), refused.Message);
    }

    [Fact]
    public async Task ARegistrysVersionSeamReachesAScratchPrepsGuard()
    {
        string game = CSharpGame(importDue: true);
        using BridgeListener listener = new(NullLogger<BridgeListener>.Instance);
        using SessionRegistry registry = SeamRegistry(listener);

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() =>
            registry.PrepareFolderAsync(game, TestContext.Current.CancellationToken)
        );

        Assert.Equal(SdkRefusal(game), refused.Message);
    }

    [Fact]
    public async Task ADueImportOnAnOlderGodotThanTheProjectWasSavedByIsRefused()
    {
        string game = ImportDueGame();
        string projectFile = Path.Combine(game, "project.godot");
        File.AppendAllText(projectFile, "config/features=PackedStringArray(\"4.9\", \"Forward Plus\")\n");
        using BridgeListener listener = new(NullLogger<BridgeListener>.Instance);
        using SessionRegistry registry = SeamRegistry(listener);

        SessionException refused = await Assert.ThrowsAsync<SessionException>(() =>
            registry.PrepareFolderAsync(game, TestContext.Current.CancellationToken)
        );

        Assert.StartsWith($"{projectFile} was last saved by Godot 4.9 (config/features)", refused.Message, StringComparison.Ordinal);
    }

    private SessionRegistry SeamRegistry(BridgeListener listener) =>
        new(listener, NullLogger<GodotSession>.Instance)
        {
            GodotVersionOf = _ => "4.8.stable.mono.official",
            OverrideFolders = new OverrideFolders(_temp.Combine("override-folders.txt"), TextWriter.Null),
            Dormant = new DormantGames(_ => new ProcessStart(Exists: true, StartTime: null), TextWriter.Null),
        };

    private string SdkRefusal(string game)
    {
        string csproj = Path.Combine(game, "Game.csproj");
        return $"{csproj} is on Godot.NET.Sdk 4.7.2, and the server's Godot ({_godot}) is 4.8: an import would rewrite the project file "
            + "for 4.8, so Godot was not started. Point GODOT_PATH at a Godot 4.7 console executable, or change the project's "
            + "version on purpose by opening it once in the Godot 4.8 editor.";
    }

    [Fact]
    public void ErrorsWithoutAFileAreReportedByTheirCode()
    {
        string log = "error MSB1009: Project file does not exist.\nerror NETSDK1045: The current .NET SDK does not support targeting .NET 11.0.";

        CompilerErrorList errors = CompilerErrors.Parse(log);

        Assert.Equal(
            ["MSB1009 Project file does not exist.", "NETSDK1045 The current .NET SDK does not support targeting .NET 11.0."],
            errors.Errors
        );
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("auto", true)]
    [InlineData("never", false)]
    public void PrepareTakesAutoOrNever(string? prepare, bool expected) => Assert.Equal(expected, new RunOptions(Prepare: prepare).ShouldPrepare());

    [Theory]
    [InlineData("Never")]
    [InlineData("always")]
    [InlineData("")]
    public void PrepareRefusesAnythingElse(string prepare)
    {
        McpException refused = Assert.Throws<McpException>(() => new RunOptions(Prepare: prepare).ShouldPrepare());

        Assert.Equal($"prepare takes \"auto\" or \"never\"; got \"{prepare}\".", refused.Message);
    }
}
