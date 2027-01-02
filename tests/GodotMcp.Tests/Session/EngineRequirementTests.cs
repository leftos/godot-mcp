using GodotMcp.Server.Session;
using GodotMcp.Server.Tools;
using GodotMcp.TestSupport;
using ModelContextProtocol;

namespace GodotMcp.Tests.Session;

/// <summary>
/// The Godot version a project asks for, from godot-mcp.json's "godot" (that major.minor exactly) or else project.godot's
/// config/features (that one or newer), judged against the server's Godot: what is refused, with which text, and what goes ahead.
/// </summary>
public sealed class EngineRequirementTests : IDisposable
{
    private const string Godot = @"C:\Godot\Godot_console.exe";
    private const string Server47 = "4.7.2.stable.mono.official";
    private const string Server48 = "4.8.stable.mono.official";
    private const string Features48 = "\"4.8\", \"C#\", \"Forward Plus\"";

    private readonly TempDirectory _temp = new();
    private readonly RecordingLogger _log = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData("4.8", Server48)]
    [InlineData("4.8", "4.8.1.stable.official")]
    [InlineData("4.7", Server47)]
    public void AKeyOfTheServersMajorMinorGoesAheadWhateverThePatch(string asked, string server)
    {
        WriteKey($"\"{asked}\"");

        Assert.Null(Refusal(server));
        Assert.Empty(_log.Entries);
    }

    [Theory]
    [InlineData("4.8", Server47, "4.7")]
    [InlineData("4.7", Server48, "4.8")]
    [InlineData("4.10", "4.1.stable.official", "4.1")]
    public void AKeyOfAnotherMajorMinorIsRefusedInBothDirections(string asked, string server, string serverMajorMinor)
    {
        WriteKey($"\"{asked}\"");

        Assert.Equal(KeyRefusal(asked, serverMajorMinor), Refusal(server));
    }

    [Theory]
    [InlineData(Features48, "4.8")]
    [InlineData("\"4.8.1\", \"Forward Plus\"", "4.8")]
    [InlineData("\"4.9\", \"4.10\"", "4.10")]
    [InlineData("\"4.10\", \"4.9\"", "4.10")]
    public void AServerOlderThanTheHighestFeatureVersionIsRefused(string features, string asked)
    {
        WriteFeatures(features);

        Assert.Equal(FloorRefusal(asked, "4.7"), Refusal(Server47));
    }

    [Theory]
    [InlineData(Server48)]
    [InlineData("4.8.3.stable.mono.official")]
    [InlineData("4.10.stable.mono.official")]
    [InlineData("5.0.stable.mono.official")]
    public void AServerOfTheFeatureVersionOrNewerGoesAhead(string server)
    {
        WriteFeatures(Features48);

        Assert.Null(Refusal(server));
    }

    [Fact]
    public void TheKeyLetsAnOlderServerPastTheFloor()
    {
        WriteFeatures(Features48);
        Assert.Equal(FloorRefusal("4.8", "4.7"), Refusal(Server47));

        WriteKey("\"4.7\"");

        Assert.Null(Refusal(Server47));
    }

    [Fact]
    public void TheKeyRefusesANewerServerTheFloorLetsThrough()
    {
        WriteFeatures("\"4.7\"");
        WriteKey("\"4.7\"");

        Assert.Equal(KeyRefusal("4.7", "4.8"), Refusal(Server48));
    }

    [Theory]
    [InlineData("config/features=PackedStringArray(\"Forward Plus\")")]
    [InlineData("config/features=PackedStringArray(\"4\", \"4.\", \"v4.9\", \"4.9-dev\")")]
    [InlineData("config/name=\"Game\"")]
    [InlineData(null)]
    public void AProjectStatingNoVersionGoesAheadWithoutReadingTheServers(string? setting)
    {
        if (setting is not null)
        {
            WriteProject(setting);
        }

        string? refusal = EngineRequirement.Refusal(
            _temp.Path,
            Godot,
            _ => throw new InvalidOperationException("the server's version was read"),
            _log
        );

        Assert.Null(refusal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("custom build")]
    public void AnUnreadableServerVersionGoesAheadAndLogsAWarning(string? server)
    {
        WriteFeatures(Features48);

        Assert.Null(Refusal(server));
        Assert.Equal(
            [$"Could not read the Godot version of {Godot}, so it was not checked against the Godot 4.8 the project asks for."],
            _log.Warnings
        );
    }

    [Theory]
    [InlineData("\"4\"")]
    [InlineData("\"4.8.0\"")]
    [InlineData("\"four\"")]
    [InlineData("4.8")]
    public void AMalformedKeyRefusesTheFile(string value)
    {
        WriteKey(value);

        SessionException refused = Assert.Throws<SessionException>(() => Refusal(Server48));

        Assert.Equal(
            $"{_temp.Combine(ProjectProfile.FileName)} (top level): \"godot\" is {value}; expected a Godot version as \"major.minor\", such as "
                + "\"4.8\".",
            refused.Message
        );
    }

    [Theory]
    [InlineData("\"sceen\": \"res://main.tscn\"")]
    [InlineData("\"presets\": { \"server\": { \"quiet\": \"yes\" } }")]
    public void AFaultInAnotherKeyDoesNotKeepTheVersionFromBeingJudged(string fault)
    {
        WriteFeatures(Features48);
        WriteProfile($"{{ {fault} }}");
        Assert.Equal(FloorRefusal("4.8", "4.7"), Refusal(Server47));
        Assert.Null(Refusal(Server48));

        WriteProfile($"{{ {fault}, \"godot\": \"4.8\", }} // the version the project runs on");

        Assert.Equal(KeyRefusal("4.8", "4.7"), Refusal(Server47));
        Assert.Null(Refusal(Server48));
    }

    [Theory]
    [InlineData("{ \"godot\": }", "is not valid JSON (line 1, column 12)")]
    [InlineData("[]", "(top level): expected a JSON object ({ ... }), not an array.")]
    [InlineData("{ \"godot\": \"4.8\", \"godot\": \"4.8\" }", "(top level): the key \"godot\" appears twice; keep one.")]
    public void AFileTheKeyCannotBeReadFromIsRefusedAsTheProfileRefusesIt(string json, string problem)
    {
        WriteProfile(json);

        SessionException refused = Assert.Throws<SessionException>(() => Refusal(Server48));

        Assert.StartsWith($"{_temp.Combine(ProjectProfile.FileName)} {problem}", refused.Message, StringComparison.Ordinal);
        Assert.Equal(Assert.Throws<McpException>(() => ProjectProfile.Load(_temp.Path)).Message, refused.Message);
    }

    private string? Refusal(string? server) => EngineRequirement.Refusal(_temp.Path, Godot, _ => server, _log);

    private string KeyRefusal(string asked, string server) =>
        $"{_temp.Combine("godot-mcp.json")} asks for Godot {asked} (\"godot\"), and the server's Godot ({Godot}) is {server}, so Godot was "
        + $"not started. Point GODOT_PATH at a Godot {asked} console executable, or change \"godot\".";

    private string FloorRefusal(string asked, string server) =>
        $"{_temp.Combine("project.godot")} was last saved by Godot {asked} (config/features), and the server's Godot ({Godot}) is {server}, "
        + $"which is older, so Godot was not started. Point GODOT_PATH at a Godot {asked} console executable, or name the version to "
        + $"run on as \"godot\": \"{server}\" in godot-mcp.json.";

    private void WriteKey(string value) => WriteProfile($"{{ \"godot\": {value} }}");

    private void WriteProfile(string json) => File.WriteAllText(_temp.Combine(ProjectProfile.FileName), json);

    private void WriteFeatures(string features) => WriteProject($"config/features=PackedStringArray({features})");

    private void WriteProject(string setting) =>
        File.WriteAllText(_temp.Combine("project.godot"), $"config_version=5\n\n[application]\n\n{setting}\n");
}
