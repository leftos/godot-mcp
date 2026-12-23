using GodotMcp.Server.Session;
using GodotMcp.TestSupport;
using Microsoft.Extensions.Logging;

namespace GodotMcp.Tests.Session;

/// <summary>
/// The rule that refuses a launch whose Godot would rewrite a C# project's .csproj to the editor's Godot.NET.Sdk version:
/// which project file Godot opens, the version the server can read, the project's version from its Sdk attribute or global.json,
/// and the whole message of each refusal.
/// </summary>
public sealed class SdkUpgradeGuardTests : IDisposable
{
    private const string Godot = @"C:\Godot\Godot_console.exe";
    private const string Server48 = "4.8.stable.mono.official";
    private const string ProjectGodot = "config_version=5\n\n[application]\n\nconfig/name=\"Game\"\n";
    private const string Global48 = "{ \"msbuild-sdks\": { \"Godot.NET.Sdk\": \"4.8.0\" } }";

    private readonly TempDirectory _temp = new();
    private readonly RecordingLogger _log = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData("4.7.2", "4.7")]
    [InlineData("4.9.0", "4.9")]
    public void AServer48RefusesOlderAndNewerProjectsWithTheWholeMessage(string projectVersion, string projectMajorMinor)
    {
        string game = CreateGame(SdkProject($"Godot.NET.Sdk/{projectVersion}"));
        string csproj = Path.Combine(game, "Game.csproj");

        string? refusal = SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log);

        Assert.Equal(Mismatch(csproj, projectVersion, projectMajorMinor, "4.8"), refusal);
    }

    [Theory]
    [InlineData("Godot.NET.Sdk/4.8.0")]
    [InlineData("Godot.NET.Sdk/4.8.1")]
    [InlineData("godot.net.sdk/4.8.0")]
    public void ASameMajorMinorGoesAheadHoweverTheSdkIsWritten(string sdk)
    {
        string game = CreateGame(SdkProject(sdk));

        Assert.Null(SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log));
    }

    [Theory]
    [InlineData("4.8.0", "4.8")]
    [InlineData("4.6.3", "4.6")]
    public void AServer472RefusesProjectsOnAnotherMajorMinor(string projectVersion, string projectMajorMinor)
    {
        string game = CreateGame(SdkProject($"Godot.NET.Sdk/{projectVersion}"));
        string csproj = Path.Combine(game, "Game.csproj");

        string? refusal = SdkUpgradeGuard.Refusal(game, Godot, "4.7.2.stable.mono.official", "an import", _log);

        Assert.Equal(Mismatch(csproj, projectVersion, projectMajorMinor, "4.7"), refusal);
    }

    [Fact]
    public void AServer472GoesAheadForASameMajorMinorProject()
    {
        string game = CreateGame(SdkProject("Godot.NET.Sdk/4.7.0"));

        Assert.Null(SdkUpgradeGuard.Refusal(game, Godot, "4.7.2.stable.mono.official", "an import", _log));
    }

    [Fact]
    public void ATwoDigitMinorIsNotTheOneDigitMinor()
    {
        string game = CreateGame(SdkProject("Godot.NET.Sdk/4.1.0"));
        string csproj = Path.Combine(game, "Game.csproj");

        string? refusal = SdkUpgradeGuard.Refusal(game, Godot, "4.10.stable.mono.official", "an import", _log);

        Assert.Equal(Mismatch(csproj, "4.1.0", "4.1", "4.10"), refusal);
    }

    [Fact]
    public void AProjectWithoutACsprojGoesAhead()
    {
        string game = CreateProject(ProjectGodot);

        Assert.Null(SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log));
    }

    [Fact]
    public void AnUnparsableCsprojGoesAheadAndLogsAtDebug()
    {
        string game = CreateGame("<Project Sdk=\"Godot.NET.Sdk/4.7.2\"");
        string csproj = Path.Combine(game, "Game.csproj");

        Assert.Null(SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log));
        Assert.Contains(
            _log.Entries,
            entry => entry.Level == LogLevel.Debug && entry.Text == $"Could not read {csproj}, so its Godot.NET.Sdk version was not checked."
        );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("1.0.0+abc")]
    [InlineData("4.8.stable.official")]
    public void AnUnreadableOrNonMonoServerVersionGoesAhead(string? productVersion)
    {
        string game = CreateGame(SdkProject("Godot.NET.Sdk/4.7.2"));

        Assert.Null(SdkUpgradeGuard.Refusal(game, Godot, productVersion, "an import", _log));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ABareSdkTakesTheVersionFromTheNearestGlobalJson(bool besideProject)
    {
        string game = CreateGame(SdkProject("Godot.NET.Sdk"));
        string global = GlobalJsonPath(game, besideProject);
        File.WriteAllText(global, "{\n  // the SDK the project builds with\n  \"msbuild-sdks\": {\n    \"Godot.NET.Sdk\": \"4.7.2\",\n  },\n}\n");
        string csproj = Path.Combine(game, "Game.csproj");

        string? refusal = SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log);

        Assert.Equal(Mismatch(csproj, "4.7.2", "4.7", "4.8"), refusal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ABareSdkAtTheServersMajorMinorGoesAhead(bool besideProject)
    {
        string game = CreateGame(SdkProject("Godot.NET.Sdk"));
        File.WriteAllText(GlobalJsonPath(game, besideProject), "{ \"msbuild-sdks\": { \"godot.net.sdk\": \"4.8.0\" } }");

        Assert.Null(SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("{ \"msbuild-sdks\": [] }")]
    [InlineData("{ \"msbuild-sdks\": { \"Godot.NET.Sdk\": 4.7 } }")]
    [InlineData("not json")]
    [InlineData("{ \"\\ud800\": 1, \"msbuild-sdks\": { \"Godot.NET.Sdk\": \"4.7.2\" } }")]
    public void AMalformedGlobalJsonGivesNoVersion(string text)
    {
        string game = CreateGame(SdkProject("Godot.NET.Sdk"));
        File.WriteAllText(GlobalJsonPath(game, besideProject: true), text);
        string csproj = Path.Combine(game, "Game.csproj");

        string? refusal = SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log);

        Assert.Equal(MissingVersion(csproj, "4.8"), refusal);
    }

    [Fact]
    public void ADuplicateRootMsbuildSdksTakesTheLast()
    {
        string game = CreateGame(SdkProject("Godot.NET.Sdk"));
        File.WriteAllText(
            GlobalJsonPath(game, besideProject: true),
            "{ \"msbuild-sdks\": { \"Godot.NET.Sdk\": \"4.7.2\" }, \"msbuild-sdks\": { \"Godot.NET.Sdk\": \"4.8.0\" } }"
        );

        Assert.Null(SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log));
    }

    [Fact]
    public void ADuplicateSdkEntryInsideMsbuildSdksTakesTheLast()
    {
        string game = CreateGame(SdkProject("Godot.NET.Sdk"));
        File.WriteAllText(
            GlobalJsonPath(game, besideProject: true),
            "{ \"msbuild-sdks\": { \"Godot.NET.Sdk\": \"4.8.0\", \"Godot.NET.Sdk\": \"4.7.2\" } }"
        );
        string csproj = Path.Combine(game, "Game.csproj");

        string? refusal = SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log);

        Assert.Equal(Mismatch(csproj, "4.7.2", "4.7", "4.8"), refusal);
    }

    [Fact]
    public void ABareSdkWithNoGlobalJsonIsRefusedAsHavingNoVersion()
    {
        string game = CreateGame(SdkProject("Godot.NET.Sdk"));
        string csproj = Path.Combine(game, "Game.csproj");

        string? refusal = SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log);

        Assert.Equal(MissingVersion(csproj, "4.8"), refusal);
    }

    [Fact]
    public void ABareSdkStopsAtANearestGlobalJsonWithoutTheEntry()
    {
        string game = CreateGame(SdkProject("Godot.NET.Sdk"));
        File.WriteAllText(Path.Combine(game, "global.json"), "{ \"msbuild-sdks\": { \"Other.Sdk\": \"4.8.0\" } }");
        File.WriteAllText(_temp.Combine("repo", "global.json"), Global48);
        string csproj = Path.Combine(game, "Game.csproj");

        string? refusal = SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log);

        Assert.Equal(MissingVersion(csproj, "4.8"), refusal);
    }

    [Theory]
    [InlineData("<Project />")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\" />")]
    public void AProjectWithNoGodotSdkVersionIsRefusedWithTheSecondMessage(string csprojContent)
    {
        string game = CreateGame(csprojContent);
        string csproj = Path.Combine(game, "Game.csproj");

        string? refusal = SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log);

        Assert.Equal(MissingVersion(csproj, "4.8"), refusal);
    }

    [Fact]
    public void TheAssemblyNameChoosesTheFileAndASecondCsprojIsIgnored()
    {
        string game = CreateProject(
            "config_version=5\n\n[application]\n\nconfig/name=\"Different\"\n\n[dotnet]\n\nproject/assembly_name=\"Game\"\n",
            ("Game.csproj", SdkProject("Godot.NET.Sdk/4.7.2")),
            ("Other.csproj", SdkProject("Godot.NET.Sdk/4.8.0"))
        );
        string csproj = Path.Combine(game, "Game.csproj");

        string? refusal = SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log);

        Assert.Equal(Mismatch(csproj, "4.7.2", "4.7", "4.8"), refusal);
    }

    [Theory]
    [InlineData("GodotSharp")]
    [InlineData("GodotSharpEditor")]
    [InlineData("Godot.SourceGenerators")]
    public void AReservedConfigNameGetsATrailingUnderscore(string name)
    {
        string game = CreateProject(
            $"config_version=5\n\n[application]\n\nconfig/name=\"{name}\"\n",
            ($"{name}_.csproj", SdkProject("Godot.NET.Sdk/4.7.2"))
        );
        string csproj = Path.Combine(game, $"{name}_.csproj");

        string? refusal = SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log);

        Assert.Equal(Mismatch(csproj, "4.7.2", "4.7", "4.8"), refusal);
    }

    [Fact]
    public void AProjectWithNoNameOpensUnnamedProject()
    {
        string game = CreateProject("config_version=5\n", ("UnnamedProject.csproj", SdkProject("Godot.NET.Sdk/4.7.2")));
        string csproj = Path.Combine(game, "UnnamedProject.csproj");

        string? refusal = SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log);

        Assert.Equal(Mismatch(csproj, "4.7.2", "4.7", "4.8"), refusal);
    }

    [Fact]
    public void AnSdkAttributeWithAnEmptyVersionTakesTheGlobalJsonVersion()
    {
        string game = CreateGame(SdkProject("Godot.NET.Sdk/"));
        File.WriteAllText(GlobalJsonPath(game, besideProject: true), "{ \"msbuild-sdks\": { \"Godot.NET.Sdk\": \"4.7.2\" } }");
        string csproj = Path.Combine(game, "Game.csproj");

        string? refusal = SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log);

        Assert.Equal(Mismatch(csproj, "4.7.2", "4.7", "4.8"), refusal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-version")]
    public void AnUnreadableServerVersionLogsOneWarningNamingGodot(string? productVersion)
    {
        string game = CreateGame(SdkProject("Godot.NET.Sdk/4.7.2"));

        string? refusal = SdkUpgradeGuard.Check(game, Godot, _ => productVersion, _log, "an import");

        Assert.Null(refusal);
        Assert.Equal(
            [$"Could not read the Godot version of {Godot}, so the project's Godot.NET.Sdk version was not checked against it."],
            _log.Warnings
        );
    }

    [Theory]
    [InlineData("4.8.stable.official")]
    [InlineData("1.0.0+abc")]
    public void AReadableNonMonoServerVersionLogsNothing(string productVersion)
    {
        string game = CreateGame(SdkProject("Godot.NET.Sdk/4.7.2"));

        string? refusal = SdkUpgradeGuard.Check(game, Godot, _ => productVersion, _log, "an import");

        Assert.Null(refusal);
        Assert.Empty(_log.Warnings);
    }

    [Fact]
    public void TheSanitizedConfigNameChoosesTheFileWhenNoAssemblyNameIsSet()
    {
        string game = CreateProject(
            "config_version=5\n\n[application]\n\nconfig/name=\"My: Game\"\n",
            ("My- Game.csproj", SdkProject("Godot.NET.Sdk/4.7.2"))
        );
        string csproj = Path.Combine(game, "My- Game.csproj");

        string? refusal = SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log);

        Assert.Equal(Mismatch(csproj, "4.7.2", "4.7", "4.8"), refusal);
    }

    [Fact]
    public void EscapesInTheConfigNameAreUndoneBeforeTheFileIsChosen()
    {
        string game = CreateProject(
            "config_version=5\n\n[application]\n\nconfig/name=\"My \\\"Big\\\" Game\"\n",
            ("My -Big- Game.csproj", SdkProject("Godot.NET.Sdk/4.7.2"))
        );
        string csproj = Path.Combine(game, "My -Big- Game.csproj");

        string? refusal = SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log);

        Assert.Equal(Mismatch(csproj, "4.7.2", "4.7", "4.8"), refusal);
    }

    [Fact]
    public void AnEscapedBackslashInTheConfigNameBecomesOneDash()
    {
        string game = CreateProject(
            "config_version=5\n\n[application]\n\nconfig/name=\"My\\\\Game\"\n",
            ("My-Game.csproj", SdkProject("Godot.NET.Sdk/4.7.2"))
        );
        string csproj = Path.Combine(game, "My-Game.csproj");

        string? refusal = SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log);

        Assert.Equal(Mismatch(csproj, "4.7.2", "4.7", "4.8"), refusal);
    }

    [Fact]
    public void ACommentAfterTheConfigNameValueIsIgnored()
    {
        string game = CreateProject(
            "config_version=5\n\n[application]\n\nconfig/name=\"Game\" ; note\n",
            ("Game.csproj", SdkProject("Godot.NET.Sdk/4.7.2"))
        );
        string csproj = Path.Combine(game, "Game.csproj");

        string? refusal = SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log);

        Assert.Equal(Mismatch(csproj, "4.7.2", "4.7", "4.8"), refusal);
    }

    [Fact]
    public void AnEscapeInTheAssemblyNameIsUndoneBeforeTheFileIsChosen()
    {
        string game = CreateProject(
            "config_version=5\n\n[application]\n\nconfig/name=\"Different\"\n\n[dotnet]\n\nproject/assembly_name=\"\\u0047ame\"\n",
            ("Game.csproj", SdkProject("Godot.NET.Sdk/4.7.2")),
            ("Different.csproj", SdkProject("Godot.NET.Sdk/4.8.0"))
        );
        string csproj = Path.Combine(game, "Game.csproj");

        string? refusal = SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log);

        Assert.Equal(Mismatch(csproj, "4.7.2", "4.7", "4.8"), refusal);
    }

    [Fact]
    public void ACsprojNotNamedAsGodotOpensIsNotJudged()
    {
        string game = CreateProject(ProjectGodot, ("Other.csproj", SdkProject("Godot.NET.Sdk/4.7.2")));

        Assert.Null(SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log));
    }

    [Fact]
    public void AHeldOpenCsprojGoesAheadAndLogsThatItWasNotChecked()
    {
        string game = CreateGame(SdkProject("Godot.NET.Sdk/4.7.2"));
        string csproj = Path.Combine(game, "Game.csproj");
        string? refusal;
        using (new FileStream(csproj, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            refusal = SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log);
        }

        Assert.Null(refusal);
        Assert.Equal([$"Could not read {csproj}, so its Godot.NET.Sdk version was not checked."], _log.Warnings);
    }

    [Fact]
    public void AGlobalJsonThatIsNotJsonGoesAheadAndLogsThatItGivesNoVersion()
    {
        string game = CreateGame(SdkProject("Godot.NET.Sdk"));
        string global = GlobalJsonPath(game, besideProject: true);
        File.WriteAllText(global, "not json");
        string csproj = Path.Combine(game, "Game.csproj");

        string? refusal = SdkUpgradeGuard.Refusal(game, Godot, Server48, "an import", _log);

        Assert.Equal(MissingVersion(csproj, "4.8"), refusal);
        Assert.Equal([$"Could not read {global}, so it gives no Godot.NET.Sdk version."], _log.Warnings);
    }

    private static string SdkProject(string sdk) => $"<Project Sdk=\"{sdk}\" />";

    private static string Mismatch(string csproj, string projectVersion, string projectMajorMinor, string server) =>
        $"{csproj} is on Godot.NET.Sdk {projectVersion}, and the server's Godot ({Godot}) is {server}: an import would rewrite the "
        + $"project file for {server}, so Godot was not started. Point GODOT_PATH at a Godot {projectMajorMinor} console "
        + $"executable, or change the project's version on purpose by opening it once in the Godot {server} editor.";

    private static string MissingVersion(string csproj, string server) =>
        $"{csproj} states no Godot.NET.Sdk version, and the server's Godot ({Godot}) is {server}: an import would rewrite the "
        + $"project file for {server}, so Godot was not started. Set the project's Sdk to Godot.NET.Sdk/{server}.0, or let "
        + $"Godot rewrite it on purpose by opening it once in the Godot {server} editor.";

    private static string GlobalJsonPath(string game, bool besideProject) =>
        besideProject ? Path.Combine(game, "global.json") : Path.Combine(Directory.GetParent(game)!.FullName, "global.json");

    private string CreateGame(string csprojContent) => CreateProject(ProjectGodot, ("Game.csproj", csprojContent));

    private string CreateProject(string projectGodot, params (string Name, string Content)[] files)
    {
        string game = _temp.Combine("repo", "game");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(game, "project.godot"), projectGodot);
        foreach ((string name, string content) in files)
        {
            File.WriteAllText(Path.Combine(game, name), content);
        }

        return game;
    }
}
