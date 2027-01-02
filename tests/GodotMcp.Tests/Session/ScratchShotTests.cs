using System.Text.Json.Nodes;
using GodotMcp.Server.Session;
using GodotMcp.Server.Tools;
using GodotMcp.TestSupport;
using ModelContextProtocol;

namespace GodotMcp.Tests.Session;

/// <summary>
/// A scratch run's shots (options.capture), with no Godot: how a scene or step name becomes one safe path part, where a shot
/// is kept, which folder each scene of a run shoots into, how an until's reply names its capture, and what the run warns of.
/// </summary>
public sealed class ScratchShotTests
{
    [Theory]
    [InlineData("..", "__")]
    [InlineData("a/b", "a_b")]
    [InlineData("a\\b", "a_b")]
    [InlineData("x.", "x_")]
    [InlineData("x ", "x_")]
    [InlineData(".hidden", "_hidden")]
    [InlineData("", "step")]
    [InlineData("Ström-run_2", "Ström-run_2")]
    [InlineData("CON", "CON_")]
    [InlineData("com1", "com1_")]
    [InlineData("nul", "nul_")]
    [InlineData("LPT9", "LPT9_")]
    [InlineData("COM0", "COM0")]
    [InlineData("CONSOLE", "CONSOLE")]
    public void ANameBecomesOneSafePathPart(string name, string safe) => Assert.Equal(safe, ScratchRun.FileSafe(name));

    [Fact]
    public void ALongNameIsCutTo64Characters() => Assert.Equal(new string('a', 64), ScratchRun.FileSafe(new string('a', 70)));

    [Fact]
    public void AShotIsKeptUnderTheRunsFolderAsItsIndexThenItsSafeStepName() =>
        Assert.Equal(
            Path.Combine("logs", "scratch-20261101T000000-abcd", "Fight.1", "3-a_b.png"),
            ScratchRun.ShotPath("logs", "20261101T000000-abcd", "Fight.1", 3, "a/b")
        );

    [Fact]
    public void AKeptShotIsLaidOutAsTheRunFolderShotIs()
    {
        string log = Path.Combine(Path.GetTempPath(), "logs");
        const string id = "20261101T000000-abcd";
        string keptRoot = Path.Combine(Path.GetTempPath(), "kept");

        Assert.Equal(
            Path.GetRelativePath(ScratchRun.ShotRoot(log, id), ScratchRun.ShotPath(log, id, "Released", 3, "open the door")),
            Path.GetRelativePath(keptRoot, ScratchRun.KeptShotPath(keptRoot, "Released", 3, "open the door"))
        );
    }

    [Fact]
    public void TwoScenesOfTheSameNameInOtherFoldersEachTakeTheirPlaceInThePlan() =>
        Assert.Equal(["Fight.0", "Fight.1", "Boss"], ScratchRun.ShotFolders(Scenes("res://a/Fight.tscn", "res://b/Fight.tscn", "res://Boss.tscn")));

    [Fact]
    public void ScenesWhoseNamesMakeTheSameFolderCollideAsWell() =>
        Assert.Equal(
            ["Intro", "Boss_Fight.1", "Boss_Fight.2", "fight.3", "Fight.4"],
            ScratchRun.ShotFolders(
                Scenes("res://Intro.tscn", "res://Boss.Fight.tscn", "res://Boss_Fight.tscn", "res://fight.tscn", "res://x/Fight.tscn")
            )
        );

    [Fact]
    public void AUniqueSceneKeepsItsPlainNameAsItsFolder() => Assert.Equal(["Fight"], ScratchRun.ShotFolders(Scenes("res://a/Fight.tscn")));

    [Fact]
    public void AReplayAloneShootsIntoItsOwnFolder()
    {
        Assert.Equal("Fight.alone", ScratchRun.ReplayFolder("Fight"));
        Assert.Equal("Fight.0.alone", ScratchRun.ReplayFolder("Fight.0"));
    }

    [Fact]
    public void ANumberedFolderCannotClashWithASceneNamedLikeIt() =>
        Assert.Equal(
            ["Fight.0", "Fight.1", "Fight_1"],
            ScratchRun.ShotFolders(Scenes("res://a/Fight.tscn", "res://b/Fight.tscn", "res://Fight.1.tscn"))
        );

    [Fact]
    public void ASceneNamedLikeAReplayFolderKeepsItsOwnFolder()
    {
        string[] folders = ScratchRun.ShotFolders(Scenes("res://Fight.tscn", "res://Fight.alone.tscn"));

        Assert.Equal(["Fight", "Fight_alone"], folders);
        Assert.DoesNotContain(ScratchRun.ReplayFolder(folders[0]), folders, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheRunsShotFolderIsCreatedBeforeAnySceneShoots()
    {
        using TempDirectory logs = new();
        RecordingLogger logger = new();

        ScratchRun.CreateShotRoot(logs.Path, "20261101T000000-abcd", logger);

        Assert.True(Directory.Exists(Path.Combine(logs.Path, "scratch-20261101T000000-abcd")));
        Assert.Empty(logger.Warnings);
    }

    [Fact]
    public void AShotFolderThatCannotBeCreatedIsLoggedAndTheRunGoesOn()
    {
        using TempDirectory logs = new();
        File.WriteAllText(Path.Combine(logs.Path, "scratch-20261101T000000-abcd"), "a file where the folder goes");
        RecordingLogger logger = new();

        ScratchRun.CreateShotRoot(logs.Path, "20261101T000000-abcd", logger);

        string warning = Assert.Single(logger.Warnings);
        Assert.Contains(ScratchRun.ShotRoot(logs.Path, "20261101T000000-abcd"), warning, StringComparison.Ordinal);
    }

    [Fact]
    public void TheKeptFolderIsMadeBeforeTheRunsScenes()
    {
        using TempDirectory temp = new();
        string project = CreateCheckout(temp);
        string kept = Path.Combine(project, ".tmp", "shots");
        RecordingLogger logger = new();

        ScratchRun.CreateKeptFolder(project, kept, logger);

        Assert.True(Directory.Exists(kept));
        Assert.Empty(logger.Warnings);
    }

    [Fact]
    public void AKeptFolderThatCannotBeMadeIsLoggedNotThrown()
    {
        using TempDirectory temp = new();
        string project = CreateCheckout(temp);
        string kept = Path.Combine(project, ".tmp", "shots");
        Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
        File.WriteAllText(kept, "a file where the folder goes");
        RecordingLogger logger = new();

        ScratchRun.CreateKeptFolder(project, kept, logger);

        string warning = Assert.Single(logger.Warnings);
        Assert.Contains(kept, warning, StringComparison.Ordinal);
    }

    [Fact]
    public void AKeptShotIsRefusedOnceItsFolderLeadsOutsideTmp()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "junctions are a Windows link");
        using TempDirectory temp = new();
        string project = CreateCheckout(temp);
        var places = OutputPlaces.Find(project, new RecordingLogger());
        string folder = Path.GetDirectoryName(
            ScreenshotTarget.ResolveInTmp(places, ".tmp/shots/shot.png", ScreenshotTarget.Extension, overwrite: true, ScratchTools.ToolName).FullPath
        )!;
        string captureFolder = ScreenshotTarget.CaptureFolder(project);
        Directory.CreateDirectory(captureFolder);
        string capture = Path.Combine(captureFolder, "capture.png");
        File.WriteAllBytes(capture, [1, 2, 3]);
        string inside = Directory.CreateDirectory(Path.Combine(project, "docs")).FullName;
        Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
        Links.MakeJunction(folder, inside);
        string destination = ScratchRun.KeptShotPath(folder, "Fight", 0, "open");

        McpException refused = Assert.Throws<McpException>(() => ScratchRun.SaveKept(capture, destination, places));

        Assert.Equal("run_scratches writes its shots only into the checkout's or the main checkout's .tmp folder", refused.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(inside));
    }

    [Fact]
    public void ARunLogIsCopiedIntoItsScenesFolderOfTheKeptFolder()
    {
        using TempDirectory temp = new();
        string project = CreateCheckout(temp);
        var places = OutputPlaces.Find(project, new RecordingLogger());
        string log = temp.Combine("run-delve.scratch-Fight-20261101T000000-abcd.log");
        File.WriteAllText(log, "the scene's own line");
        string folder = Path.Combine(project, ".tmp", "shots");

        string kept = ScratchRunLogs.Keep(log, folder, "Fight", places);

        Assert.Equal(Path.Combine(folder, "Fight", "run-delve.scratch-Fight-20261101T000000-abcd.log"), kept);
        Assert.Equal("the scene's own line", File.ReadAllText(kept));
    }

    [Fact]
    public void AKeptRunLogIsRefusedOnceItsFolderLeadsOutsideTmp()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "junctions are a Windows link");
        using TempDirectory temp = new();
        string project = CreateCheckout(temp);
        var places = OutputPlaces.Find(project, new RecordingLogger());
        string folder = Path.Combine(project, ".tmp", "shots");
        string log = temp.Combine("run-delve.scratch-Fight-20261101T000000-abcd.log");
        File.WriteAllText(log, "x");
        string inside = Directory.CreateDirectory(Path.Combine(project, "docs")).FullName;
        Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
        Links.MakeJunction(folder, inside);

        McpException refused = Assert.Throws<McpException>(() => ScratchRunLogs.Keep(log, folder, "Fight", places));

        Assert.Equal("run_scratches writes its shots only into the checkout's or the main checkout's .tmp folder", refused.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(inside));
    }

    [Fact]
    public void AMissingRunLogFailsTheCopyWithTheIoError()
    {
        using TempDirectory temp = new();
        string project = CreateCheckout(temp);
        var places = OutputPlaces.Find(project, new RecordingLogger());

        McpException refused = Assert.Throws<McpException>(() =>
            ScratchRunLogs.Keep(temp.Combine("gone.log"), Path.Combine(project, ".tmp", "shots"), "Fight", places)
        );

        FileNotFoundException cause = Assert.IsType<FileNotFoundException>(refused.InnerException);
        Assert.Equal(cause.Message, ScreenshotTarget.ReasonOf(refused));
    }

    [Fact]
    public void AnUntilReplyWithAWarningGivesTheWarningAsWhyThereIsNoShot()
    {
        (string? capture, string? reason) = ScratchRun.UntilShot(JsonNode.Parse("""{"met": true, "warning": "the frame was not drawn"}"""));

        Assert.Null(capture);
        Assert.Equal("the frame was not drawn", reason);
        Assert.Equal("the screenshot at step 2 'hit' failed: the frame was not drawn", ScratchVerdict.ShotFailed(2, "hit", reason!));
    }

    [Fact]
    public void AnUntilReplyWithNeitherAScreenshotNorAWarningSaysSo() =>
        Assert.Equal(((string?)null, "the until's reply carried no screenshot"), ScratchRun.UntilShot(JsonNode.Parse("""{"met": true}""")));

    [Fact]
    public void AnUntilReplyWithAScreenshotGivesItsPath() =>
        Assert.Equal(
            ("C:/game/.godot/godot-mcp/screenshots/a.png", (string?)null),
            ScratchRun.UntilShot(JsonNode.Parse("""{"met": true, "screenshot": {"path": "C:/game/.godot/godot-mcp/screenshots/a.png"}}"""))
        );

    [Fact]
    public void AShotsWindowAndViewportAreReadFromItsReply()
    {
        StepShotSizes sizes = ScratchRun.ShotSizes(
            JsonNode.Parse(
                """{"path":"a.png","width":1366,"height":768,"window":{"width":1366,"height":768},"viewport":{"width":1920,"height":1080}}"""
            ),
            0,
            "hold"
        );

        Assert.Equal(new CaptureSize(1366, 768), sizes.Window);
        Assert.Equal(new CaptureSize(1920, 1080), sizes.Viewport);
        Assert.Null(sizes.Warning);
    }

    [Fact]
    public void ALetterboxedShotWarnsWithItsStep()
    {
        StepShotSizes sizes = ScratchRun.ShotSizes(
            JsonNode.Parse("""{"path":"a.png","width":1365,"height":768,"window":{"width":1366,"height":768}}"""),
            2,
            "hit"
        );

        Assert.Equal("the screenshot at step 2 'hit': " + PreviewTools.DescribeLetterbox(1365, 768, 1366, 768), sizes.Warning);
    }

    [Fact]
    public void AShotWithoutSizesGivesNone()
    {
        StepShotSizes pathOnly = ScratchRun.ShotSizes(JsonNode.Parse("""{"path":"a.png"}"""), 0, "x");
        StepShotSizes none = ScratchRun.ShotSizes(null, 0, "x");

        Assert.Null(pathOnly.Window);
        Assert.Null(pathOnly.Viewport);
        Assert.Null(pathOnly.Warning);
        Assert.Null(none.Window);
        Assert.Null(none.Viewport);
        Assert.Null(none.Warning);
    }

    [Fact]
    public void CapturedStepsTheRunDoesNotPlayAreNamedAscending() =>
        Assert.Equal(
            "options.capture names steps this run did not play: 1 'hit', 3 'close'",
            ScratchRun.CaptureNotPlayed([3, 0, 1], [0, 2], ["open", "hit", "fight", "close"])
        );

    [Fact]
    public void CapturedStepsTheRunPlaysAllGiveNoWarning() => Assert.Null(ScratchRun.CaptureNotPlayed([0, 2], [0, 1, 2], ["open", "hit", "fight"]));

    // The unplayed-shot warning follows options.capture's own steps for the scene: a map that names it warns, a map that leaves it
    // out or names no steps warns of nothing, and the list form covers every scene.
    [Fact]
    public void APerSceneCaptureMapNamingAStepThePartialRunDoesNotPlayWarnsOfIt()
    {
        ScratchCapture capture = new(null)
        {
            StepsByScene = new Dictionary<string, IReadOnlyList<ScratchStepToken>> { ["Fight"] = [new ScratchStepToken("1", IsNumber: true)] },
        };

        Assert.Equal(
            "options.capture names steps this run did not play: 1 'hit'",
            ScratchRun.UnplayedShotsWarning(capture, "Fight", [1], [0, 2], ["open", "hit", "fight"])
        );
    }

    [Fact]
    public void ACaptureForAnotherSceneInTheMapOrNoStepsGivesNoWarning()
    {
        ScratchCapture map = new(null)
        {
            StepsByScene = new Dictionary<string, IReadOnlyList<ScratchStepToken>> { ["Fight"] = [new ScratchStepToken("1", IsNumber: true)] },
        };
        ScratchCapture list = new([new ScratchStepToken("1", IsNumber: true)]);

        Assert.Null(ScratchRun.UnplayedShotsWarning(map, "Other", [1], [0, 2], ["open", "hit", "fight"]));
        Assert.Null(ScratchRun.UnplayedShotsWarning(new ScratchCapture(null), "Fight", [1], [0, 2], ["open", "hit", "fight"]));
        Assert.Equal(
            "options.capture names steps this run did not play: 1 'hit'",
            ScratchRun.UnplayedShotsWarning(list, "Fight", [1], [0, 2], ["open", "hit", "fight"])
        );
    }

    [Fact]
    public void CaptureStepsTakeEachScenesOwnListFromAMap()
    {
        ScratchStepNames names = new(["open", "fight", "close"], new HashSet<int>());
        ScratchCapture capture = new(null)
        {
            StepsByScene = new Dictionary<string, IReadOnlyList<ScratchStepToken>> { ["A"] = [new ScratchStepToken("close", IsNumber: false)] },
        };

        (int[]? steps, string? error) = ScratchRun.CaptureSteps(capture, "A", names);

        Assert.Null(error);
        Assert.Equal([2], steps!);
        Assert.Equal(((int[]?)null, (string?)null), ScratchRun.CaptureSteps(capture, "B", names));
    }

    private static string CreateCheckout(TempDirectory temp)
    {
        string project = temp.Combine("game");
        Directory.CreateDirectory(project);
        Git.Run(project, "init", "--quiet", "--initial-branch=main");
        return project;
    }

    private static ScratchScenePlan[] Scenes(params string[] resPaths) => [.. resPaths.Select(Scene)];

    private static ScratchScenePlan Scene(string resPath) =>
        new(Path.GetFileNameWithoutExtension(resPath), resPath, 1, []) { TimeScale = 1, EngineArgs = [] };
}
