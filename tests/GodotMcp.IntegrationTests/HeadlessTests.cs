using System.Text.Json.Nodes;
using GodotMcp.IntegrationTests.Fixtures;
using GodotMcp.Server.Session;
using GodotMcp.Server.Tools;
using GodotMcp.TestSupport;
using ModelContextProtocol;

namespace GodotMcp.IntegrationTests;

/// <summary>
/// The headless tools against the real Godot: validate on InputProbe and CsProbe copies, and get_scene_file_tree on scenes
/// the tests write into the copy (never into the tracked fixtures).
/// </summary>
public sealed class HeadlessTests : IAsyncDisposable
{
    private const string BrokenScript = "extends Node\n\n\nfunc _ready() -> void:\n\tif true\n\t\tpass\n";

    // Shaders the tests write into the probe copy: one with a compile error on line 4, an include with an error on its
    // line 2, and a shader that includes it by a relative path.
    private const string BrokenShader = "shader_type spatial;\n\nvoid fragment() {\n\tALBEDO = vec3(1.0, 0.0);\n}\n";
    private const string BrokenShaderInclude = "float helper() {\n\treturn undefined_thing;\n}\n";
    private const string IncludingShader =
        "shader_type canvas_item;\n#include \"inc.gdshaderinc\"\n\nvoid fragment() {\n\tCOLOR = vec4(helper());\n}\n";

    private const string EnemyScene =
        "[gd_scene format=3]\n\n[node name=\"Enemy\" type=\"CharacterBody2D\"]\n\n[node name=\"Sprite\" type=\"Sprite2D\" parent=\".\"]\n";

    private const string LevelScene =
        "[gd_scene load_steps=2 format=3]\n\n[ext_resource type=\"PackedScene\" path=\"res://enemy.tscn\" id=\"1\"]\n\n"
        + "[node name=\"Level\" type=\"Node2D\"]\n\n[node name=\"Boss\" parent=\".\" instance=ExtResource(\"1\")]\n";

    private const string EliteScene =
        "[gd_scene load_steps=2 format=3]\n\n[ext_resource type=\"PackedScene\" path=\"res://enemy.tscn\" id=\"1\"]\n\n"
        + "[node name=\"Elite\" instance=ExtResource(\"1\")]\n\n[node name=\"Shield\" type=\"Node2D\" parent=\".\"]\n";

    private const string MissingClassSource = "namespace CsProbe;\n\n// No class here, so Godot finds none for the script.\n";

    private const string MissingClassScene =
        "[gd_scene load_steps=2 format=3]\n\n[ext_resource type=\"Script\" path=\"res://Ghost.cs\" id=\"1\"]\n\n"
        + "[node name=\"Ghost\" type=\"Node\"]\nscript = ExtResource(\"1\")\n";

    private readonly SessionHarness _harness = new();
    private readonly HeadlessTools _tools;
    private readonly List<IDisposable> _projects = [];

    public HeadlessTests() => _tools = new HeadlessTools(_harness.Sessions);

    public async ValueTask DisposeAsync()
    {
        await _harness.DisposeAsync();
        foreach (IDisposable project in _projects)
        {
            project.Dispose();
        }
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ValidateFindsAParseErrorWithItsLine()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteFile(probe.Directory, "broken.gd", BrokenScript);

        JsonNode result = await ValidateAsync(probe.Directory, ["broken.gd", "res://main.gd"], cancellation);

        Assert.False(result["valid"]!.GetValue<bool>());
        Assert.Equal(2, result["checked"]!.GetValue<int>());
        JsonNode broken = Assert.Single(result["results"]!.AsArray())!;
        Assert.Equal("res://broken.gd", broken["path"]!.GetValue<string>());
        JsonNode error = broken["errors"]![0]!;
        Assert.StartsWith("Parse Error:", error["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal("res://broken.gd", error["file"]!.GetValue<string>());
        Assert.Equal(5, error["line"]!.GetValue<int>());
        Assert.Null(result["csharp"]);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ValidateGroupsAnErrorUnderTheFileItNames()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteFile(probe.Directory, "b.gd", BrokenScript);
        WriteFile(
            probe.Directory,
            "a.tscn",
            "[gd_scene load_steps=2 format=3]\n\n[ext_resource type=\"Script\" path=\"res://b.gd\" id=\"1\"]\n\n"
                + "[node name=\"A\" type=\"Node\"]\nscript = ExtResource(\"1\")\n"
        );

        JsonNode result = await ValidateAsync(probe.Directory, ["a.tscn"], cancellation);

        Assert.False(result["valid"]!.GetValue<bool>());
        // The scene also reports its script failing, under res://a.tscn; the parse error itself is under the script.
        JsonNode grouped = Assert.Single(result["results"]!.AsArray(), group => group!["path"]!.GetValue<string>() == "res://b.gd")!;
        Assert.StartsWith("Parse Error:", grouped["errors"]![0]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(5, grouped["errors"]![0]!["line"]!.GetValue<int>());
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ValidateFindsAShaderCompileErrorWithItsLine()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteFile(probe.Directory, "bad.gdshader", BrokenShader);

        JsonNode result = await ValidateAsync(probe.Directory, ["bad.gdshader"], cancellation);

        Assert.False(result["valid"]!.GetValue<bool>());
        JsonNode bad = Assert.Single(result["results"]!.AsArray())!;
        Assert.Equal("res://bad.gdshader", bad["path"]!.GetValue<string>());
        JsonNode error = Assert.Single(bad["errors"]!.AsArray())!;
        Assert.StartsWith("Invalid arguments for the built-in function", error["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal("res://bad.gdshader", error["file"]!.GetValue<string>());
        Assert.Equal(4, error["line"]!.GetValue<int>());
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ValidateChecksAShaderIncludeThroughTheShaderThatIncludesIt()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteFile(probe.Directory, "inc.gdshaderinc", BrokenShaderInclude);
        WriteFile(probe.Directory, "uses_inc.gdshader", IncludingShader);

        JsonNode result = await ValidateAsync(probe.Directory, ["inc.gdshaderinc"], cancellation);

        Assert.False(result["valid"]!.GetValue<bool>());
        Assert.Null(result["notes"]);
        JsonNode include = Assert.Single(result["results"]!.AsArray())!;
        Assert.Equal("res://inc.gdshaderinc", include["path"]!.GetValue<string>());
        JsonNode error = Assert.Single(include["errors"]!.AsArray())!;
        Assert.StartsWith("Unknown identifier in expression", error["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal("res://inc.gdshaderinc", error["file"]!.GetValue<string>());
        Assert.Equal(2, error["line"]!.GetValue<int>());
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ValidateSweepsVersionedFilesWhenNoTargetsAreGiven()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteFile(probe.Directory, "uncommitted.gd", BrokenScript);
        int versioned = Git.Run(probe.Directory, "ls-files")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Count(path => path.EndsWith(".gd", StringComparison.Ordinal) || path.EndsWith(".tscn", StringComparison.Ordinal));

        JsonNode result = JsonNode.Parse(await _tools.ValidateAsync(probe.Directory, null, null, cancellation))!;

        Assert.True(versioned > 5);
        Assert.Equal(versioned, result["checked"]!.GetValue<int>());
        Assert.Empty(result["results"]!.AsArray());
        Assert.True(result["valid"]!.GetValue<bool>());
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ValidateReportsACSharpBuildErrorAndStillChecksGdscript()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.Unbuilt());
        string source = File.ReadAllText(csProbe.SourcePath("CsProbeNode.cs"));
        csProbe.WriteSource("CsProbeNode.cs", source.Replace("\"hidden\";", "\"hidden\"", StringComparison.Ordinal));
        WriteFile(csProbe.Directory, "broken.gd", BrokenScript);

        JsonNode result = await ValidateAsync(csProbe.Directory, ["broken.gd"], cancellation);

        Assert.False(result["valid"]!.GetValue<bool>());
        Assert.Equal("failed", result["csharp"]!["build"]!.GetValue<string>());
        string errors = result["csharp"]!["errors"]!.ToJsonString();
        Assert.Contains("CsProbeNode.cs:10: CS1002", errors, StringComparison.Ordinal);
        Assert.Equal("failed", result["prep"]!["build"]!.GetValue<string>());
        Assert.Equal("res://broken.gd", Assert.Single(result["results"]!.AsArray())!["path"]!.GetValue<string>());
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ValidateLeavesOutWhatTheMissingAssemblyCauses()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.Unbuilt());
        string source = File.ReadAllText(csProbe.SourcePath("CsProbeNode.cs"));
        csProbe.WriteSource("CsProbeNode.cs", source.Replace("\"hidden\";", "\"hidden\"", StringComparison.Ordinal));

        JsonNode result = await ValidateAsync(csProbe.Directory, ["main.tscn"], cancellation);

        // The failed build is the cause of the lines Godot logs about its missing assembly, so validation counts them instead
        // of listing them; the compiler errors themselves stay.
        Assert.False(result["valid"]!.GetValue<bool>(), result.ToJsonString());
        Assert.Equal("failed", result["csharp"]!["build"]!.GetValue<string>());
        Assert.True(result["csharp"]!["symptomsDropped"]?.GetValue<int>() > 0, result.ToJsonString());
        Assert.Contains("CsProbeNode.cs:10: CS1002", result["csharp"]!["errors"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("associated class could not be found", result.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ValidateGroupsAMissingCSharpClassUnderItsScript()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.Unbuilt());
        csProbe.WriteSource("Ghost.cs", "namespace CsProbe;\n\n// No class here, so Godot finds none for the script.\n");
        WriteFile(
            csProbe.Directory,
            "ghost.tscn",
            "[gd_scene load_steps=2 format=3]\n\n[ext_resource type=\"Script\" path=\"res://Ghost.cs\" id=\"1\"]\n\n"
                + "[node name=\"Ghost\" type=\"Node\"]\nscript = ExtResource(\"1\")\n"
        );

        JsonNode result = await ValidateAsync(csProbe.Directory, ["ghost.tscn"], cancellation);

        Assert.False(result["valid"]!.GetValue<bool>(), result.ToJsonString());
        Assert.Equal("built", result["csharp"]!["build"]!.GetValue<string>());
        JsonNode ghost = Assert.Single(result["results"]!.AsArray())!;
        Assert.Equal("res://Ghost.cs", ghost["path"]!.GetValue<string>());
        Assert.Contains("associated class could not be found", ghost["errors"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ValidateReportsAMissingCSharpClassInAnInstancedScene()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.Unbuilt());
        csProbe.WriteSource("Ghost.cs", MissingClassSource);
        WriteFile(csProbe.Directory, "GhostInner.tscn", MissingClassScene);
        WriteFile(csProbe.Directory, "GhostOuter.tscn", InstancingScene("GhostOuter"));

        JsonNode result = await ValidateAsync(csProbe.Directory, ["GhostOuter.tscn"], cancellation);

        Assert.False(result["valid"]!.GetValue<bool>(), result.ToJsonString());
        Assert.Equal("built", result["csharp"]!["build"]!.GetValue<string>());
        JsonNode ghost = Assert.Single(Groups(result, "res://Ghost.cs"))!;
        Assert.Contains("associated class could not be found", ghost["errors"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ValidateChecksASharedCSharpScriptOnce()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.Unbuilt());
        csProbe.WriteSource("Ghost.cs", MissingClassSource);
        WriteFile(csProbe.Directory, "GhostInner.tscn", MissingClassScene);
        WriteFile(csProbe.Directory, "GhostOne.tscn", InstancingScene("GhostOne"));
        WriteFile(csProbe.Directory, "GhostTwo.tscn", InstancingScene("GhostTwo"));

        JsonNode result = await ValidateAsync(csProbe.Directory, ["GhostOne.tscn", "GhostTwo.tscn"], cancellation);

        Assert.False(result["valid"]!.GetValue<bool>(), result.ToJsonString());
        JsonNode ghost = Assert.Single(Groups(result, "res://Ghost.cs"))!;
        Assert.Single(ghost["errors"]!.AsArray());
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ACSharpTargetReportsItsWarningsAndTheScenesThatAttachIt()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.Unbuilt());
        string source = File.ReadAllText(csProbe.SourcePath("CsProbeNode.cs"));
        string warned = "internal string Secret()\n    {\n        int unused = 0;\n        return \"hidden\";\n    }";
        csProbe.WriteSource("CsProbeNode.cs", source.Replace("internal string Secret() => \"hidden\";", warned, StringComparison.Ordinal));

        JsonNode result = await ValidateAsync(csProbe.Directory, ["res://CsProbeNode.cs"], cancellation);
        JsonNode again = await ValidateAsync(csProbe.Directory, ["CsProbeNode.cs"], cancellation);

        Assert.True(result["valid"]!.GetValue<bool>(), result.ToJsonString());
        Assert.Equal(2, result["checked"]!.GetValue<int>());
        Assert.Equal("built", result["csharp"]!["build"]!.GetValue<string>());
        Assert.Empty(result["csharp"]!["otherErrors"]!.AsArray());
        JsonNode file = Assert.Single(result["csharp"]!["files"]!.AsArray())!;
        Assert.Equal("res://CsProbeNode.cs", file["path"]!.GetValue<string>());
        Assert.Empty(file["errors"]!.AsArray());
        JsonNode warning = Assert.Single(file["warnings"]!.AsArray(), entry => entry!["code"]!.GetValue<string>() == "CS0219")!;
        Assert.Equal("warning", warning["severity"]!.GetValue<string>());
        Assert.Equal(12, warning["line"]!.GetValue<int>());
        Assert.Equal(13, warning["column"]!.GetValue<int>());
        Assert.Equal("this build", file["from"]!.GetValue<string>());
        Assert.Equal(["res://main.tscn"], file["scenes"]!.AsArray().Select(scene => scene!.GetValue<string>()));

        Assert.True(again["valid"]!.GetValue<bool>(), again.ToJsonString());
        Assert.Equal("up-to-date", again["prep"]!["build"]!.GetValue<string>());
        JsonNode saved = Assert.Single(again["csharp"]!["files"]!.AsArray())!;
        Assert.StartsWith("last build at ", saved["from"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Single(saved["warnings"]!.AsArray(), entry => entry!["code"]!.GetValue<string>() == "CS0219");
        // Each evaluation's log of the Compile items is deleted once read.
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(csProbe.Directory, ".godot", "godot-mcp"), "compile-items*.log"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ABrokenCSharpTargetReportsItsErrorUnderItsFile()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.Unbuilt());
        string source = File.ReadAllText(csProbe.SourcePath("CsProbeNode.cs"));
        csProbe.WriteSource("CsProbeNode.cs", source.Replace("\"hidden\";", "\"hidden\"", StringComparison.Ordinal));

        JsonNode result = await ValidateAsync(csProbe.Directory, ["CsProbeNode.cs"], cancellation);

        Assert.False(result["valid"]!.GetValue<bool>());
        Assert.Equal("failed", result["csharp"]!["build"]!.GetValue<string>());
        JsonNode file = Assert.Single(result["csharp"]!["files"]!.AsArray())!;
        JsonNode error = Assert.Single(file["errors"]!.AsArray(), entry => entry!["code"]!.GetValue<string>() == "CS1002")!;
        Assert.Equal(10, error["line"]!.GetValue<int>());
        Assert.Equal("error", error["severity"]!.GetValue<string>());
        Assert.Equal("this build", file["from"]!.GetValue<string>());
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ACSharpTargetInAProjectWithoutACsprojIsRefused()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteFile(probe.Directory, "Stray.cs", "internal static class Stray { }\n");

        McpException refused = await Assert.ThrowsAsync<McpException>(() => ValidateAsync(probe.Directory, ["Stray.cs"], cancellation));

        Assert.StartsWith("res://Stray.cs is a C# script, but ", refused.Message, StringComparison.Ordinal);
        Assert.EndsWith(" has no .csproj, so nothing compiles it.", refused.Message, StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AProjectAskingForAnotherGodotIsNotValidated()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteFile(probe.Directory, ProjectProfile.FileName, """{ "godot": "3.0" }""");

        McpException refused = await Assert.ThrowsAsync<McpException>(() => ValidateAsync(probe.Directory, ["res://main.gd"], cancellation));

        Assert.StartsWith(
            $"{Path.Combine(ProjectPaths.Normalise(probe.Directory), ProjectProfile.FileName)} asks for Godot 3.0 (\"godot\"), "
                + "and the server's Godot (",
            refused.Message,
            StringComparison.Ordinal
        );
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ACSharpFileOutsideTheCompileItemsIsRefused()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.Unbuilt());
        string csproj = File.ReadAllText(csProbe.SourcePath("CsProbe.csproj"));
        string excluding = csproj.Replace(
            "</Project>",
            "  <ItemGroup>\n    <Compile Remove=\"Excluded.cs\" />\n  </ItemGroup>\n</Project>",
            StringComparison.Ordinal
        );
        csProbe.WriteSource("CsProbe.csproj", excluding);
        csProbe.WriteSource("Excluded.cs", "namespace CsProbe;\n\ninternal static class Excluded { }\n");

        McpException refused = await Assert.ThrowsAsync<McpException>(() => ValidateAsync(csProbe.Directory, ["Excluded.cs"], cancellation));

        Assert.Equal("res://Excluded.cs is not compiled by CsProbe.csproj: it is outside its Compile items.", refused.Message);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task HeadlessToolsRunBesideALiveSession()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        LaunchResult launched = await _harness.Sessions.LaunchAsync(
            new LaunchRequest(probe.Directory, null, [], [], true, false, Prepare: true),
            null,
            cancellation
        );
        WriteScenes(probe.Directory);

        JsonNode tree = await TreeAsync(probe.Directory, "level.tscn", null, cancellation);
        JsonNode saved = JsonNode.Parse(await _tools.SaveSceneAsync(probe.Directory, "level.tscn", "level_copy.tscn", null, cancellation))!;
        RuntimeTools runtime = new(_harness.Sessions, TestCSharp.Unused());
        JsonNode live = JsonNode.Parse(await runtime.GetSceneTreeAsync(null, null, null, null, launched.Session, cancellationToken: cancellation))!;

        Assert.Equal("Level", tree["nodes"]![0]!["name"]!.GetValue<string>());
        Assert.Equal("res://level_copy.tscn", saved["savedTo"]!.GetValue<string>());
        Assert.True(File.Exists(Path.Combine(probe.Directory, "level_copy.tscn")));
        Assert.NotEmpty(live["nodes"]!.AsArray());
        Assert.True(OverrideFile.IsOurs(probe.OverrideFile));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AHeadlessRunRebuildsCSharpBesideALiveCSharpGame()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(new CsProbeProject());
        await _harness.Sessions.LaunchAsync(new LaunchRequest(csProbe.Directory, null, [], [], true, false, Prepare: true), null, cancellation);
        string source = File.ReadAllText(csProbe.SourcePath("CsProbeNode.cs"));
        csProbe.WriteSource("CsProbeNode.cs", source + "\n// Edited while the game runs.\n");

        JsonNode result = await ValidateAsync(csProbe.Directory, ["CsProbeNode.cs"], cancellation);

        Assert.Equal("built", result["prep"]!["build"]!.GetValue<string>());
        Assert.True(result["valid"]!.GetValue<bool>(), result.ToJsonString());
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AHeadlessWriteThatBuiltCarriesItsPrep()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.Unbuilt());

        JsonNode added = JsonNode.Parse(
            await _tools.AddNodeAsync(csProbe.Directory, "main.tscn", "Node2D", "Probe", cancellationToken: cancellation)
        )!;
        // The write's own Godot run leaves the project's import due, so one call settles it before the quiet one.
        await TreeAsync(csProbe.Directory, "main.tscn", null, cancellation);
        JsonNode quiet = await TreeAsync(csProbe.Directory, "main.tscn", null, cancellation);

        Assert.Equal("built", added["prep"]!["build"]!.GetValue<string>());
        Assert.True(added["prep"]!["buildMs"]!.GetValue<long>() > 0, added.ToJsonString());
        Assert.False(quiet.AsObject().ContainsKey("prep"), quiet.ToJsonString());
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ANewClassNameIsKnownAfterTheImport()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        string cache = PrepScan.ClassCachePath(probe.Directory);
        WriteFile(probe.Directory, "probe_helper.gd", "class_name ProbeHelper\nextends RefCounted\n\n\nstatic func answer() -> int:\n\treturn 42\n");
        WriteFile(probe.Directory, "helper_user.gd", "extends Node\n\n\nfunc _ready() -> void:\n\tprint(ProbeHelper.answer())\n");

        JsonNode first = await ValidateAsync(probe.Directory, ["helper_user.gd"], cancellation);
        JsonNode second = await ValidateAsync(probe.Directory, ["helper_user.gd"], cancellation);
        // A second class_name script newer than the cache: both older than now, so the import's rewrite is newer still.
        File.SetLastWriteTimeUtc(cache, DateTime.UtcNow.AddSeconds(-20));
        WriteFile(probe.Directory, "probe_helper2.gd", "class_name ProbeHelper2\nextends RefCounted\n");
        File.SetLastWriteTimeUtc(Path.Combine(probe.Directory, "probe_helper2.gd"), DateTime.UtcNow.AddSeconds(-10));
        JsonNode third = await ValidateAsync(probe.Directory, ["helper_user.gd"], cancellation);
        JsonNode fourth = await ValidateAsync(probe.Directory, ["helper_user.gd"], cancellation);

        Assert.Equal("done", first["prep"]!["import"]!.GetValue<string>());
        Assert.True(first["valid"]!.GetValue<bool>(), first.ToJsonString());
        Assert.Equal("not-needed", second["prep"]!["import"]!.GetValue<string>());
        Assert.True(second["valid"]!.GetValue<bool>(), second.ToJsonString());
        Assert.Equal("done", third["prep"]!["import"]!.GetValue<string>());
        Assert.Contains("ProbeHelper2", File.ReadAllText(cache), StringComparison.Ordinal);
        Assert.Equal("not-needed", fourth["prep"]!["import"]!.GetValue<string>());
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AnAutoloadIsFreedBeforeItsReady()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteFile(
            probe.Directory,
            "auto_marker.gd",
            "extends Node\n\n\nfunc _init() -> void:\n\tFileAccess.open(\"res://init.marker\", FileAccess.WRITE).store_string(\"init\")\n\n\n"
                + "func _ready() -> void:\n\tFileAccess.open(\"res://ready.marker\", FileAccess.WRITE).store_string(\"ready\")\n"
        );
        File.AppendAllText(probe.ProjectFile, "\n[autoload]\n\nProbeAuto=\"*res://auto_marker.gd\"\n");

        JsonNode result = await ValidateAsync(probe.Directory, ["main.gd"], cancellation);

        Assert.True(result["valid"]!.GetValue<bool>(), result.ToJsonString());
        Assert.True(File.Exists(Path.Combine(probe.Directory, "init.marker")));
        Assert.False(File.Exists(Path.Combine(probe.Directory, "ready.marker")));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AnAutoloadErrorBeforeTheFirstFileIsReported()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteFile(probe.Directory, "auto_broken.gd", "extends Node\n\n\nfunc _init() -> void:\n\tvar missing: Node = null\n\tmissing.get_name()\n");
        File.AppendAllText(probe.ProjectFile, "\n[autoload]\n\nProbeBroken=\"*res://auto_broken.gd\"\n");

        JsonNode result = await ValidateAsync(probe.Directory, ["main.gd"], cancellation);

        Assert.False(result["valid"]!.GetValue<bool>(), result.ToJsonString());
        JsonNode reported = Assert.Single(result["results"]!.AsArray())!;
        Assert.Equal("res://auto_broken.gd", reported["path"]!.GetValue<string>());
        Assert.Equal(6, reported["errors"]![0]!["line"]!.GetValue<int>());
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AHeadlessRunLeavesNoRequestOrResultFiles()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        OverrideFile.Write(
            probe.Directory,
            new OverrideRequest(
                Installation.FindBridgeScript(),
                ShutOutRealGamepads: false,
                Quiet: true,
                Unfocused: false,
                KeepsPlayerStart: false,
                ProjectSettings: ""
            )
        );
        OverrideOwner dead = new(Environment.ProcessId, OverrideOwner.Current.StartTicks - 1);
        string[] lines = File.ReadAllText(probe.OverrideFile).Split('\n');
        lines[1] = $"{OverrideFile.OwnersPrefix}{dead}";
        File.WriteAllText(probe.OverrideFile, string.Join('\n', lines));

        await ValidateAsync(probe.Directory, ["main.gd"], cancellation);
        await TreeAsync(probe.Directory, "main.tscn", null, cancellation);

        string folder = Path.Combine(ProjectPrep.LogFolder(probe.Directory), "headless");
        // A GDScript project's warm host never creates the folder; a cold run empties the one it wrote its files in.
        Assert.Empty(Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories) : []);
        Assert.True(File.Exists(HeadlessHost.LogPathOf(probe.Directory, Environment.ProcessId)));
        Assert.False(File.Exists(probe.OverrideFile));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task GetSceneFileTreeListsNodesWithoutRunningScripts()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteFile(
            probe.Directory,
            "tree_probe.gd",
            "extends Node2D\n\n\nfunc _init() -> void:\n\tFileAccess.open(\"res://init.marker\", FileAccess.WRITE).store_string(\"init\")\n"
        );
        WriteFile(
            probe.Directory,
            "tree_probe.tscn",
            "[gd_scene load_steps=2 format=3]\n\n[ext_resource type=\"Script\" path=\"res://tree_probe.gd\" id=\"1\"]\n\n"
                + "[node name=\"TreeProbe\" type=\"Node2D\"]\nscript = ExtResource(\"1\")\n\n"
                + "[node name=\"Label\" type=\"Label\" parent=\".\" groups=[\"texts\"]]\n\n[node name=\"Timer\" type=\"Timer\" parent=\".\"]\n"
        );

        JsonNode result = await TreeAsync(probe.Directory, "res://tree_probe.tscn", null, cancellation);

        AssertNodes(
            [
                """{"path":".","name":"TreeProbe","type":"Node2D","script":"res://tree_probe.gd","childCount":2}""",
                """{"path":"Label","name":"Label","type":"Label","groups":["texts"],"childCount":0}""",
                """{"path":"Timer","name":"Timer","type":"Timer","childCount":0}""",
            ],
            result
        );
        Assert.Equal(3, result["total"]!.GetValue<int>());
        Assert.False(File.Exists(Path.Combine(probe.Directory, "init.marker")));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task GetSceneFileTreeExpandsAnInstancedScene()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        JsonNode result = await TreeAsync(probe.Directory, "level.tscn", null, cancellation);

        AssertNodes(
            [
                """{"path":".","name":"Level","type":"Node2D","childCount":1}""",
                """{"path":"Boss","name":"Boss","type":"CharacterBody2D","instance":"res://enemy.tscn","childCount":1}""",
                """{"path":"Boss/Sprite","name":"Sprite","type":"Sprite2D","childCount":0}""",
            ],
            result
        );
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task GetSceneFileTreeMergesAnInheritedScene()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        JsonNode result = await TreeAsync(probe.Directory, "elite.tscn", null, cancellation);

        AssertNodes(
            [
                """{"path":".","name":"Elite","type":"CharacterBody2D","instance":"res://enemy.tscn","childCount":2}""",
                """{"path":"Sprite","name":"Sprite","type":"Sprite2D","childCount":0}""",
                """{"path":"Shield","name":"Shield","type":"Node2D","childCount":0}""",
            ],
            result
        );
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task GetSceneFileTreeStartsAtRoot()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        JsonNode result = await TreeAsync(probe.Directory, "level.tscn", "Boss", cancellation);
        McpException unknown = await Assert.ThrowsAsync<McpException>(() => TreeAsync(probe.Directory, "level.tscn", "Nope", cancellation));

        Assert.Equal(["Boss", "Boss/Sprite"], Paths(result));
        Assert.Equal(
            "get_scene_file_tree failed: res://level.tscn has no node Nope: its root has no child 'Nope' "
                + "(children: Boss); get_scene_file_tree without root lists its nodes.",
            unknown.Message
        );
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task GetSceneFileTreeQuotesTheErrorsGodotLoggedForABrokenScene()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteFile(probe.Directory, "broken.tscn", "[gd_scene format=3]\n\n[node name=\"Broken\" type=\"Node2D\"]\n\nposition = )\n");

        McpException refused = await Assert.ThrowsAsync<McpException>(() => TreeAsync(probe.Directory, "broken.tscn", null, cancellation));

        Assert.StartsWith(
            "get_scene_file_tree failed: res://broken.tscn did not load as a scene; engineErrors say why\nGodot logged:\n",
            refused.Message,
            StringComparison.Ordinal
        );
        Assert.Contains("Parse Error", refused.Message, StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task GetSceneFileTreePages()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        string labels = string.Concat(Enumerable.Range(1, 5).Select(index => $"\n[node name=\"Label{index}\" type=\"Label\" parent=\".\"]\n"));
        WriteFile(probe.Directory, "many.tscn", "[gd_scene format=3]\n\n[node name=\"Many\" type=\"Control\"]\n" + labels);

        JsonNode first = await TreeAsync(probe.Directory, new SceneFileTreeOptions(Limit: 2, Prepare: "never"), cancellation);
        JsonNode last = await TreeAsync(probe.Directory, new SceneFileTreeOptions(Offset: 4, Limit: 2), cancellation);
        JsonNode shallow = await TreeAsync(probe.Directory, new SceneFileTreeOptions(MaxDepth: 0), cancellation);

        Assert.Equal(["."], Paths(shallow));
        Assert.Equal([".", "Label1"], Paths(first));
        Assert.Equal(6, first["total"]!.GetValue<int>());
        Assert.Equal(2, first["next"]!.GetValue<int>());
        Assert.Equal(["Label4", "Label5"], Paths(last));
        Assert.Null(last["next"]);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task GetSceneFileTreeReadsAnImportedGltf()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteFile(
            probe.Directory,
            "model.gltf",
            """{"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],"nodes":[{"name":"Body","children":[1]},{"name":"Wheel"}]}"""
        );

        JsonNode result = await TreeAsync(probe.Directory, "model.gltf", null, cancellation);

        AssertNodes(
            [
                """{"path":".","name":"model","type":"Node3D","childCount":1}""",
                """{"path":"Body","name":"Body","type":"Node3D","childCount":1}""",
                """{"path":"Body/Wheel","name":"Wheel","type":"Node3D","childCount":0}""",
            ],
            result
        );
        Assert.True(File.Exists(Path.Combine(probe.Directory, "model.gltf.import")));
        Assert.Contains("res://model.gltf.import", result["prep"]!["filesWritten"]!.AsArray().Select(entry => entry!.GetValue<string>()));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task DescribeClassReadsAnEngineClassHeadless()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());

        JsonNode own = JsonNode.Parse(await _tools.DescribeClassAsync(probe.Directory, "Button", null, null, cancellation))!;
        JsonNode all = JsonNode.Parse(
            await _tools.DescribeClassAsync(probe.Directory, "Button", new DescribeOptions(Inherited: true), null, cancellation)
        )!;

        Assert.Equal("Button", own["className"]!.GetValue<string>());
        Assert.Equal("BaseButton", own["inherits"]!.GetValue<string>());
        Assert.False(own["isScript"]!.GetValue<bool>());
        // Every object's keys come sorted, as the bridge's reply for the same class has them.
        string[] keys = [.. own.AsObject().Select(entry => entry.Key)];
        Assert.Equal(keys.Order(StringComparer.Ordinal), keys);
        Assert.Equal("""{"default":false,"name":"flat","type":"bool"}""", Named(own, "properties", "flat").ToJsonString());
        Assert.Equal("""{"default":"","name":"text","type":"String"}""", Named(own, "properties", "text").ToJsonString());
        // pressed and toggled are BaseButton's, so only the inherited list has them.
        Assert.DoesNotContain(own["signals"]!.AsArray(), signal => signal!["name"]!.GetValue<string>() == "pressed");
        Assert.Equal("""{"args":[],"name":"pressed"}""", Named(all, "signals", "pressed").ToJsonString());
        Assert.Equal("""{"args":[{"name":"toggled_on","type":"bool"}],"name":"toggled"}""", Named(all, "signals", "toggled").ToJsonString());
        Assert.Equal(string.Empty, Git.Status(probe.Directory));
    }

    /// <summary>The entry of describe_class's list under <paramref name="list"/> whose name is <paramref name="name"/>.</summary>
    private static JsonNode Named(JsonNode described, string list, string name) =>
        described[list]!.AsArray().Single(entry => entry!["name"]!.GetValue<string>() == name)!;

    /// <summary>The page's nodes, each equal as JSON to its expected text, in order and keys in order.</summary>
    private static void AssertNodes(string[] expected, JsonNode page)
    {
        JsonArray nodes = page["nodes"]!.AsArray();
        Assert.Equal(expected.Length, nodes.Count);
        foreach ((string text, JsonNode? node) in expected.Zip(nodes))
        {
            Assert.Equal(JsonNode.Parse(text)!.ToJsonString(), node!.ToJsonString());
        }
    }

    private static IEnumerable<string> Paths(JsonNode page) => page["nodes"]!.AsArray().Select(node => node!["path"]!.GetValue<string>());

    /// <summary>An empty results entry for each group the validate result lists at path (one, or none).</summary>
    private static IEnumerable<JsonNode> Groups(JsonNode result, string path) =>
        result["results"]!.AsArray().Where(group => group!["path"]!.GetValue<string>() == path)!;

    /// <summary>A scene that instances the missing-class scene, so the script is one dependency further away.</summary>
    private static string InstancingScene(string name) =>
        "[gd_scene load_steps=2 format=3]\n\n[ext_resource type=\"PackedScene\" path=\"res://GhostInner.tscn\" id=\"1\"]\n\n"
        + $"[node name=\"{name}\" type=\"Node2D\"]\n\n[node name=\"Inner\" parent=\".\" instance=ExtResource(\"1\")]\n";

    private static void WriteFile(string directory, string name, string content) => File.WriteAllText(Path.Combine(directory, name), content);

    private static void WriteScenes(string directory)
    {
        WriteFile(directory, "enemy.tscn", EnemyScene);
        WriteFile(directory, "level.tscn", LevelScene);
        WriteFile(directory, "elite.tscn", EliteScene);
    }

    private async Task<JsonNode> ValidateAsync(string projectDir, string[] targets, CancellationToken cancellation) =>
        JsonNode.Parse(await _tools.ValidateAsync(projectDir, targets, null, cancellation))!;

    private async Task<JsonNode> TreeAsync(string projectDir, string scenePath, string? root, CancellationToken cancellation) =>
        JsonNode.Parse(await _tools.GetSceneFileTreeAsync(projectDir, scenePath, root, null, cancellation))!;

    private async Task<JsonNode> TreeAsync(string projectDir, SceneFileTreeOptions options, CancellationToken cancellation) =>
        JsonNode.Parse(await _tools.GetSceneFileTreeAsync(projectDir, "many.tscn", null, options, cancellation))!;

    private T Track<T>(T project)
        where T : IDisposable
    {
        _projects.Add(project);
        return project;
    }
}
