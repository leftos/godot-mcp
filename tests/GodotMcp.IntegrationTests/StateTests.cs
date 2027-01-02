using System.Text.Json;
using System.Text.Json.Nodes;
using GodotMcp.IntegrationTests.Fixtures;
using GodotMcp.Server.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace GodotMcp.IntegrationTests;

/// <summary>
/// get_game_state against the InputProbe: each test marks nodes of its own, built by run_script from a GDScript source and
/// added to the mcp_state group under Main, which the reset frees. One shared run, reset before each test; the batch test
/// dispatches through a real MCP server's tool collection over the shared registry, as BatchTests does.
/// </summary>
public sealed class StateTests : IAsyncLifetime, IClassFixture<SharedProbeSession>
{
    // A hang guard: it also covers the class's reset, which can relaunch the game, and each call's own allowances.
    private const int TestTimeoutMs = TestTimeouts.OwnLaunchMs;
    private const int ScriptTimeoutMs = 10_000;

    private const string StateSource = """
        extends Node


        func _mcp_state() -> Dictionary:
        	return {
        		"hp": 3,
        		"name": "alex",
        		"ratio": 0.5,
        		"pos": Vector2(1, 2),
        		"tags": ["a", "b"],
        		"nested": {"deep": {"deeper": {"deepest": {"x": 1}}}},
        		"ready": true,
        		"none": null,
        	}

        """;

    // A state that reports a script variable set_property can change, nested so its leaf is a dotted path.
    private const string SeatSource = """
        extends Node

        var hp: int = 3


        func _mcp_state() -> Dictionary:
        	return {"seat": {"hp": hp, "name": "alex"}, "tags": ["a", "b"]}

        """;

    // A state whose long text sorts before its number, so the number sits past the default cut.
    private const string LongSource = """
        extends Node

        var hp: int = 3


        func _mcp_state() -> Dictionary:
        	return {"log": "a".repeat(6000), "zhp": hp}

        """;

    private const string PlainSource = "extends Node\n";
    private const string DepthLimit = "<depth limit: Dictionary>";

    private const string RaisingSource = """
        extends Node


        func _mcp_state() -> Dictionary:
        	var parts: Array = []
        	return {"x": parts[3]}

        """;

    // Counts the process frames the node itself runs, which stop while the tree is paused and advance one per stepped frame.
    private const string TickingSource = """
        extends Node

        var ticks: int = 0


        func _process(_delta: float) -> void:
        	ticks += 1


        func _mcp_state() -> Dictionary:
        	return {"ticks": ticks}

        """;

    private const string EmptyHint =
        "No node is in the mcp_state group. A GDScript node joins it and defines _mcp_state() returning a Dictionary; a C# node "
        + "defines _McpState(). Until a game opts in, snapshot_subtree and get_ui_elements read the tree.";

    private readonly SharedProbeSession _shared;
    private readonly ServiceProvider _services;
    private readonly McpServer _server;
    private readonly RuntimeTools _tools;

    public StateTests(SharedProbeSession shared)
    {
        _shared = shared;
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(shared.Sessions);
        services.AddSingleton(TestCSharp.Unused());
        services.AddMcpServer().WithToolsFromAssembly(typeof(RuntimeTools).Assembly);
        _services = services.BuildServiceProvider();
        McpServerOptions options = _services.GetRequiredService<IOptions<McpServerOptions>>().Value;
        _server = McpServer.Create(new StreamServerTransport(Stream.Null, Stream.Null), options, null, _services);
        _tools = new RuntimeTools(shared.Sessions, TestCSharp.Unused());
    }

    public async ValueTask InitializeAsync() => await _shared.ResetAsync(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        await _services.DisposeAsync();
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AReadReturnsEachMarkedNodesStateInTreeOrderInOneFrame()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await MarkAsync(cancellation, ("Main", "Hud", StateSource), ("Main", "Plain", PlainSource));

        JsonObject result = await ReadAsync(cancellation);

        JsonArray nodes = result["nodes"]!.AsArray();
        Assert.Equal(2, nodes.Count);
        Assert.Equal(("/root/Main/Hud", "Node"), (nodes[0]!["path"]!.GetValue<string>(), nodes[0]!["class"]!.GetValue<string>()));
        JsonObject state = nodes[0]!["state"]!.AsObject();
        Assert.Equal((3, "alex", 0.5), (state["hp"]!.GetValue<int>(), state["name"]!.GetValue<string>(), state["ratio"]!.GetValue<double>()));
        Assert.Equal((1.0, 2.0), (state["pos"]!["x"]!.GetValue<double>(), state["pos"]!["y"]!.GetValue<double>()));
        Assert.Equal("""["a","b"]""", state["tags"]!.ToJsonString());
        // The value's fourth level is written, the fifth cut at the default maxDepth of 4.
        Assert.Equal(DepthLimit, state["nested"]!["deep"]!["deeper"]!["deepest"]!.GetValue<string>());
        Assert.True(state["ready"]!.GetValue<bool>(), state.ToJsonString());
        Assert.True(state.ContainsKey("none") && state["none"] is null, state.ToJsonString());
        Assert.Equal(
            ("/root/Main/Plain", "Node", "in the mcp_state group but has no _mcp_state method", false),
            (
                nodes[1]!["path"]!.GetValue<string>(),
                nodes[1]!["class"]!.GetValue<string>(),
                nodes[1]!["error"]!.GetValue<string>(),
                nodes[1]!.AsObject().ContainsKey("state")
            )
        );
        Assert.Equal(2, result["total"]!.GetValue<int>());
        Assert.True(result["frame"]!.GetValue<long>() > 0, result.ToJsonString());
        Assert.False(result.ContainsKey("omitted"), result.ToJsonString());
        Assert.False(result.ContainsKey("hint"), result.ToJsonString());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task KeysKeepOnlyTheNamedValuesAndADottedPath()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await MarkAsync(cancellation, ("Main", "Hud", StateSource));

        JsonObject result = await ReadAsync(cancellation, options: new StateOptions(Keys: ["hp", "tags[1]", "nested.deep", "missing"]));

        JsonObject state = result["nodes"]![0]!["state"]!.AsObject();
        Assert.Equal(["hp", "tags[1]", "nested.deep"], state.Select(key => key.Key));
        Assert.Equal((3, "b"), (state["hp"]!.GetValue<int>(), state["tags[1]"]!.GetValue<string>()));
        Assert.Equal(DepthLimit, state["nested.deep"]!["deeper"]!["deepest"]!.GetValue<string>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task NodeReadsOnlyTheMarkedNodesAtOrUnderIt()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await MarkAsync(cancellation, ("Main", "Hud", StateSource), ("Main", "Board", StateSource), ("Main/Board", "Card", StateSource));

        JsonObject result = await ReadAsync(cancellation, "Board");

        Assert.Equal(["/root/Main/Board", "/root/Main/Board/Card"], Paths(result));
        Assert.Equal(2, result["total"]!.GetValue<int>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task MaxNodesReadsTheFirstAndListsTheRestInOmitted()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await MarkAsync(cancellation, [.. Enumerable.Range(0, 5).Select(index => ("Main", $"N{index}", StateSource))]);

        JsonObject result = await ReadAsync(cancellation, options: new StateOptions(MaxNodes: 2));

        Assert.Equal(["/root/Main/N0", "/root/Main/N1"], Paths(result));
        Assert.Equal(5, result["total"]!.GetValue<int>());
        Assert.Equal("""{"count":3,"paths":["/root/Main/N2","/root/Main/N3","/root/Main/N4"]}""", result["omitted"]!.ToJsonString());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AGameWithNoMarkedNodeGetsTheHint()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        JsonObject result = await ReadAsync(cancellation);

        Assert.Equal([], result["nodes"]!.AsArray());
        Assert.Equal(0, result["total"]!.GetValue<int>());
        Assert.Equal(EmptyHint, result["hint"]!.GetValue<string>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ARaisingMethodGivesItsErrorAndTheReadGoesOn()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await MarkAsync(cancellation, ("Main", "Broken", RaisingSource), ("Main", "Hud", StateSource));

        JsonObject result = await ReadAsync(cancellation);

        string error = result["nodes"]![0]!["error"]!.GetValue<string>();
        Assert.StartsWith("_mcp_state raised: ", error, StringComparison.Ordinal);
        Assert.True(error.Length > "_mcp_state raised: ".Length, error);
        Assert.Equal(3, result["nodes"]![1]!["state"]!["hp"]!.GetValue<int>());
        Assert.NotEmpty(result["errors"]!.AsArray());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AReadInsideFrameControlStepsSeesEachSteppedFrame()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await MarkAsync(cancellation, ("Main", "Ticker", TickingSource));
        await _tools.FrameControlAsync("pause", cancellationToken: cancellation);

        JsonObject before = await ReadAsync(cancellation);
        JsonObject stillPaused = await ReadAsync(cancellation);
        await _tools.FrameControlAsync("step", 3, cancellationToken: cancellation);
        JsonObject after = await ReadAsync(cancellation);

        Assert.Equal(Ticks(before), Ticks(stillPaused));
        Assert.Equal(Ticks(before) + 3, Ticks(after));
        Assert.True(after["frame"]!.GetValue<long>() > before["frame"]!.GetValue<long>(), $"{before} then {after}");
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task BatchDriveRunsTheReadAsAStep()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await MarkAsync(cancellation, ("Main", "Hud", StateSource));
        BatchStep read = new(
            Tool: RuntimeTools.GetGameStateToolName,
            Args: new JsonObject { ["options"] = new JsonObject { ["keys"] = new JsonArray("hp") } }
        );

        JsonObject batch = JsonNode
            .Parse(await _tools.BatchDriveAsync([read, new BatchStep(Assert: "no_errors")], _server, cancellationToken: cancellation))!
            .AsObject();

        Assert.True(batch["passed"]!.GetValue<bool>(), batch.ToJsonString());
        Assert.Equal("""{"hp":3}""", batch["steps"]![0]!["result"]!["nodes"]![0]!["state"]!.ToJsonString());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AKeptReadDiffsWithTheLiveGameByLeaf()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await MarkAsync(cancellation, ("Main", "Hud", SeatSource), ("Main", "Plain", PlainSource));
        string stateId = (await ReadAsync(cancellation, options: new StateOptions(Keep: true)))["stateId"]!.GetValue<string>();

        await SetHpAsync(1, cancellation);
        JsonObject diff = JsonNode.Parse(await _tools.DiffSnapshotsAsync(stateId, cancellationToken: cancellation))!.AsObject();

        Assert.Equal(("/root/Main/Hud", "seat.hp", 3, 1), OnlyChange(diff));
        Assert.Equal((0, 0), (diff["addedCount"]!.GetValue<int>(), diff["removedCount"]!.GetValue<int>()));
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task TwoKeptReadsDiffByTheirIds()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await MarkAsync(cancellation, ("Main", "Hud", SeatSource));
        StateOptions keep = new(Keep: true);
        string first = (await ReadAsync(cancellation, options: keep))["stateId"]!.GetValue<string>();
        await SetHpAsync(5, cancellation);
        string second = (await ReadAsync(cancellation, options: keep))["stateId"]!.GetValue<string>();
        await SetHpAsync(9, cancellation);

        JsonObject diff = JsonNode.Parse(await _tools.DiffSnapshotsAsync(first, second, cancellationToken: cancellation))!.AsObject();

        Assert.NotEqual(first, second);
        Assert.Equal(("/root/Main/Hud", "seat.hp", 3, 5), OnlyChange(diff));
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ANodeLeftOutOfOneKeptReadIsNotCompared()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await MarkAsync(cancellation, ("Main", "Hud", SeatSource), ("Main", "Plain", PlainSource));
        string whole = (await ReadAsync(cancellation, options: new StateOptions(Keep: true)))["stateId"]!.GetValue<string>();
        string cut = (await ReadAsync(cancellation, options: new StateOptions(MaxNodes: 1, Keep: true)))["stateId"]!.GetValue<string>();

        JsonObject diff = JsonNode.Parse(await _tools.DiffSnapshotsAsync(whole, cut, cancellationToken: cancellation))!.AsObject();

        Assert.Equal("""["/root/Main/Plain"]""", diff["notCompared"]?.ToJsonString());
        Assert.Equal(0, diff["removedCount"]!.GetValue<int>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ARemovedNodeIsReportedWhenManyAreLeftOut()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await MarkAsync(cancellation, [.. Enumerable.Range(0, 25).Select(index => ("Main", $"N{index}", StateSource))]);
        JsonObject kept = await ReadAsync(cancellation, options: new StateOptions(MaxNodes: 3, Keep: true));
        string free =
            "extends RefCounted\n\n\nfunc execute(scene_tree: SceneTree) -> Variant:\n"
            + "\tscene_tree.root.get_node(\"Main/N1\").free()\n\treturn true\n";
        JsonNode freed = JsonNode.Parse(await _tools.RunScriptAsync(free, ScriptTimeoutMs, cancellationToken: cancellation))!;
        Assert.True(freed["value"]?.GetValue<bool>() == true, freed.ToJsonString());

        string stateId = kept["stateId"]!.GetValue<string>();
        JsonObject diff = JsonNode.Parse(await _tools.DiffSnapshotsAsync(stateId, cancellationToken: cancellation))!.AsObject();

        Assert.Equal(20, kept["omitted"]!["paths"]!.AsArray().Count);
        Assert.Equal(22, kept["omitted"]!["count"]!.GetValue<int>());
        Assert.Equal("""["/root/Main/N1"]""", diff["removed"]!.ToJsonString());
        Assert.Equal("""["/root/Main/N3"]""", diff["notCompared"]?.ToJsonString());
        Assert.Equal(0, diff["addedCount"]!.GetValue<int>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AKeptReadAgainstASubtreeSnapshotIsRefusedNamingBothKinds()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await MarkAsync(cancellation, ("Main", "Hud", SeatSource));
        string stateId = (await ReadAsync(cancellation, options: new StateOptions(Keep: true)))["stateId"]!.GetValue<string>();
        JsonNode subtree = JsonNode.Parse(await _tools.SnapshotSubtreeAsync("Main", cancellationToken: cancellation))!;
        string snapshotId = subtree["snapshotId"]!.GetValue<string>();

        McpException refusal = await Assert.ThrowsAsync<McpException>(() =>
            _tools.DiffSnapshotsAsync(stateId, snapshotId, cancellationToken: cancellation)
        );

        Assert.Equal(
            $"Snapshot {stateId} is a state read (get_game_state) and {snapshotId} is a subtree snapshot; diff two of the same kind.",
            refusal.Message
        );
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task BatchDriveKeepsTheReadAndReturnsItsStateId()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await MarkAsync(cancellation, ("Main", "Hud", SeatSource));
        BatchStep read = new(Tool: RuntimeTools.GetGameStateToolName, Args: new JsonObject { ["options"] = new JsonObject { ["keep"] = true } });

        JsonObject batch = JsonNode.Parse(await _tools.BatchDriveAsync([read], _server, cancellationToken: cancellation))!.AsObject();

        Assert.True(batch["passed"]!.GetValue<bool>(), batch.ToJsonString());
        string stateId = batch["steps"]![0]!["result"]!["stateId"]!.GetValue<string>();
        JsonObject diff = JsonNode.Parse(await _tools.DiffSnapshotsAsync(stateId, cancellationToken: cancellation))!.AsObject();
        Assert.Equal(0, diff["changedCount"]!.GetValue<int>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task BatchDriveStateAssertionPassesAndFailsWithTheConditionText()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await MarkAsync(cancellation, ("Main", "Hud", SeatSource));
        BatchStep holds = new(Assert: "state", Node: "/root/Main/Hud", EqualsValue: JsonSerializer.SerializeToElement(3), State: "seat.hp");
        BatchStep differs = holds with { EqualsValue = JsonSerializer.SerializeToElement(4) };

        JsonObject passed = JsonNode.Parse(await _tools.BatchDriveAsync([holds], _server, cancellationToken: cancellation))!.AsObject();
        JsonObject failed = JsonNode.Parse(await _tools.BatchDriveAsync([differs], _server, cancellationToken: cancellation))!.AsObject();

        Assert.True(passed["passed"]!.GetValue<bool>(), passed.ToJsonString());
        Assert.Equal(3, passed["steps"]![0]!["result"]!["value"]!.GetValue<int>());
        Assert.False(failed["passed"]!.GetValue<bool>(), failed.ToJsonString());
        string reason = failed["failedAt"]!["reason"]!.GetValue<string>();
        Assert.StartsWith(
            """the state assertion {"node":"/root/Main/Hud","equals":4,"state":"seat.hp"} was not met when checked; wait_for returned """,
            reason,
            StringComparison.Ordinal
        );
        Assert.Contains("\"last\":3", reason, StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ALongerStateIsReadWholeWithALargerMaxStateLength()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await MarkAsync(cancellation, ("Main", "Hud", LongSource));

        JsonObject whole = await ReadAsync(cancellation, options: new StateOptions(MaxStateLength: 40_000));
        JsonObject cut = await ReadAsync(cancellation);

        JsonObject state = whole["nodes"]![0]!["state"]!.AsObject();
        Assert.Equal(3, state["zhp"]!.GetValue<int>());
        Assert.False(state.ContainsKey("valuePreview"), state.ToJsonString());
        JsonObject preview = cut["nodes"]![0]!["state"]!.AsObject();
        Assert.True(preview.ContainsKey("valuePreview") && preview.ContainsKey("valueLength"), preview.ToJsonString());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AKeptReadDiffsWithTheLiveGameAtItsMaxStateLength()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await MarkAsync(cancellation, ("Main", "Hud", LongSource));
        StateOptions keep = new(MaxStateLength: 40_000, Keep: true);
        string stateId = (await ReadAsync(cancellation, options: keep))["stateId"]!.GetValue<string>();

        await SetHpAsync(1, cancellation);
        JsonObject diff = JsonNode.Parse(await _tools.DiffSnapshotsAsync(stateId, cancellationToken: cancellation))!.AsObject();

        Assert.Equal(("/root/Main/Hud", "zhp", 3, 1), OnlyChange(diff));
    }

    /// <summary>Sets the Hud node's hp, which SeatSource's state reports as seat.hp and LongSource's as zhp.</summary>
    private async Task SetHpAsync(int hp, CancellationToken cancellation)
    {
        JsonElement value = JsonSerializer.SerializeToElement(hp);
        JsonNode reply = JsonNode.Parse(await _tools.SetPropertyAsync("/root/Main/Hud", "hp", value, cancellationToken: cancellation))!;
        Assert.False(reply.AsObject().ContainsKey("error"), reply.ToJsonString());
    }

    /// <summary>The diff's one change as (node, property, before, after), its values integers.</summary>
    private static (string Node, string Property, int Before, int After) OnlyChange(JsonObject diff)
    {
        JsonNode change = Assert.Single(diff["changed"]!.AsArray())!;
        return (
            change["node"]!.GetValue<string>(),
            change["property"]!.GetValue<string>(),
            change["before"]!.GetValue<int>(),
            change["after"]!.GetValue<int>()
        );
    }

    private async Task<JsonObject> ReadAsync(CancellationToken cancellation, string? node = null, StateOptions? options = null) =>
        JsonNode.Parse(await _tools.GetGameStateAsync(node, options, cancellationToken: cancellation))!.AsObject();

    /// <summary>Adds each (parent, name, source) node under /root/parent, in order, with its script and in the mcp_state group.</summary>
    private async Task MarkAsync(CancellationToken cancellation, params (string Parent, string Name, string Source)[] nodes)
    {
        string body = string.Concat(nodes.Select(node => $"\tadd(scene_tree, \"{node.Parent}\", \"{node.Name}\", \"{GdString(node.Source)}\")\n"));
        string script =
            "extends RefCounted\n\n\nfunc execute(scene_tree: SceneTree) -> Variant:\n"
            + body
            + "\treturn true\n\n\n"
            + "func add(scene_tree: SceneTree, parent: String, node_name: String, source: String) -> void:\n"
            + "\tvar script := GDScript.new()\n\tscript.source_code = source\n\tscript.reload()\n"
            + "\tvar node := Node.new()\n\tnode.name = node_name\n\tnode.set_script(script)\n"
            + "\tnode.add_to_group(\"mcp_state\")\n\tscene_tree.root.get_node(parent).add_child(node)\n";
        JsonNode reply = JsonNode.Parse(await _tools.RunScriptAsync(script, ScriptTimeoutMs, cancellationToken: cancellation))!;
        Assert.True(reply["value"]?.GetValue<bool>() == true, reply.ToJsonString());
    }

    /// <summary>The text as the inside of a GDScript string literal.</summary>
    private static string GdString(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal);

    private static string[] Paths(JsonObject result) => [.. result["nodes"]!.AsArray().Select(node => node!["path"]!.GetValue<string>())];

    private static int Ticks(JsonObject result) => result["nodes"]![0]!["state"]!["ticks"]!.GetValue<int>();
}
