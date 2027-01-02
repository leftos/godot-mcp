using System.Text.Json.Nodes;
using GodotMcp.Server.Session;
using GodotMcp.Server.Tools;
using ModelContextProtocol;

namespace GodotMcp.Tests.Tools;

/// <summary>diff_snapshots' comparison: added, removed and changed nodes and properties, the numeric tolerance and the caps.</summary>
public sealed class SnapshotDiffTests
{
    [Fact]
    public void ReportsAddedRemovedAndChanged()
    {
        JsonObject before = Nodes("""{".": {"visible": true}, "Gone": {"x": 1}, "Kept": {"text": "a", "count": 2}}""");
        JsonObject after = Nodes("""{".": {"visible": true}, "Kept": {"text": "b", "count": 2}, "New": {"x": 1}}""");

        JsonObject diff = Compare(before, after);

        Assert.Equal(["New"], Strings(diff["added"]));
        Assert.Equal(["Gone"], Strings(diff["removed"]));
        JsonNode change = Assert.Single(diff["changed"]!.AsArray())!;
        Assert.Equal("Kept", change["node"]!.GetValue<string>());
        Assert.Equal("text", change["property"]!.GetValue<string>());
        Assert.Equal("a", change["before"]!.GetValue<string>());
        Assert.Equal("b", change["after"]!.GetValue<string>());
        Assert.Equal(1, diff["addedCount"]!.GetValue<int>());
        Assert.Equal(1, diff["removedCount"]!.GetValue<int>());
        Assert.Equal(1, diff["changedCount"]!.GetValue<int>());
    }

    [Fact]
    public void NumbersWithinTheToleranceAreEqual()
    {
        JsonObject before = Nodes("""{".": {"a": 1.0, "b": 1.0, "c": {"x": 5, "y": 2.0}}}""");
        JsonObject after = Nodes("""{".": {"a": 1.0000001, "b": 1.01, "c": {"x": 5.0, "y": 2.0000004}}}""");

        JsonObject diff = Compare(before, after);

        JsonNode change = Assert.Single(diff["changed"]!.AsArray())!;
        Assert.Equal("b", change["property"]!.GetValue<string>());
        Assert.Equal(1.01, change["after"]!.GetValue<double>());
    }

    [Fact]
    public void ANestedDictionaryChangeIsTheWholeProperty()
    {
        JsonObject before = Nodes("""{".": {"scores": {"alice": 1, "bob": {"level": 2}}}}""");
        JsonObject after = Nodes("""{".": {"scores": {"alice": 1, "bob": {"level": 3}}}}""");

        JsonObject diff = Compare(before, after);

        JsonNode change = Assert.Single(diff["changed"]!.AsArray())!;
        Assert.Equal("scores", change["property"]!.GetValue<string>());
        Assert.Equal(2, change["before"]!["bob"]!["level"]!.GetValue<int>());
        Assert.Equal(3, change["after"]!["bob"]!["level"]!.GetValue<int>());
    }

    [Fact]
    public void ADictionaryWithAnExtraKeyOrAnArrayOfAnotherLengthChanges()
    {
        JsonObject before = Nodes("""{".": {"d": {"a": 1}, "list": [1, 2]}}""");
        JsonObject after = Nodes("""{".": {"d": {"a": 1, "b": 2}, "list": [1, 2, 3]}}""");

        JsonObject diff = Compare(before, after);

        Assert.Equal(["d", "list"], diff["changed"]!.AsArray().Select(change => change!["property"]!.GetValue<string>()));
    }

    [Fact]
    public void AGroupsChangeIsThePropertyGroups()
    {
        JsonObject before = Nodes("""{"Enemy": {"groups": ["enemies"]}}""");
        JsonObject after = Nodes("""{"Enemy": {"groups": ["enemies", "stunned"]}}""");

        JsonObject diff = Compare(before, after);

        JsonNode change = Assert.Single(diff["changed"]!.AsArray())!;
        Assert.Equal("Enemy", change["node"]!.GetValue<string>());
        Assert.Equal("groups", change["property"]!.GetValue<string>());
        Assert.Equal(["enemies", "stunned"], Strings(change["after"]));
    }

    [Fact]
    public void APropertyOnOneSideLeavesTheOtherSideOut()
    {
        JsonObject before = Nodes("""{"N": {"old": null}}""");
        JsonObject after = Nodes("""{"N": {"new": 1}}""");

        JsonArray changed = Compare(before, after)["changed"]!.AsArray();

        Assert.Equal(2, changed.Count);
        Assert.True(changed[0]!.AsObject().ContainsKey("before"));
        Assert.False(changed[0]!.AsObject().ContainsKey("after"));
        Assert.False(changed[1]!.AsObject().ContainsKey("before"));
        Assert.Equal(1, changed[1]!["after"]!.GetValue<int>());
    }

    [Fact]
    public void ListsAreCappedAtTwoHundredWithFullCounts()
    {
        JsonObject before = [];
        JsonObject after = [];
        for (int index = 0; index < 250; index++)
        {
            before[$"Gone{index}"] = new JsonObject();
            after[$"New{index}"] = new JsonObject();
            before[$"Kept{index}"] = new JsonObject { ["x"] = index };
            after[$"Kept{index}"] = new JsonObject { ["x"] = index + 1 };
        }

        JsonObject diff = Compare(before, after);

        Assert.Equal(SnapshotDiff.MaxEntries, diff["added"]!.AsArray().Count);
        Assert.Equal(SnapshotDiff.MaxEntries, diff["removed"]!.AsArray().Count);
        Assert.Equal(SnapshotDiff.MaxEntries, diff["changed"]!.AsArray().Count);
        Assert.Equal(250, diff["addedCount"]!.GetValue<int>());
        Assert.Equal(250, diff["removedCount"]!.GetValue<int>());
        Assert.Equal(250, diff["changedCount"]!.GetValue<int>());
    }

    [Fact]
    public void IdenticalSnapshotsHaveNoDifferences()
    {
        JsonObject nodes = Nodes("""{".": {"s": "x", "n": null, "b": false, "v": {"x": 1.5, "y": 2}}}""");

        JsonObject diff = Compare(nodes, nodes.DeepClone().AsObject());

        Assert.Empty(diff["changed"]!.AsArray());
        Assert.Empty(diff["added"]!.AsArray());
        Assert.Empty(diff["removed"]!.AsArray());
    }

    [Fact]
    public void SnapshotsOfDifferentKindsAreRefusedNamingBoth()
    {
        McpException subtreeFirst = Assert.Throws<McpException>(() =>
            RuntimeTools.CheckSameKind("s1", SnapshotKind.Subtree, "s2", SnapshotKind.State)
        );
        McpException stateFirst = Assert.Throws<McpException>(() => RuntimeTools.CheckSameKind("s3", SnapshotKind.State, "s1", SnapshotKind.Subtree));

        Assert.Equal("Snapshot s1 is a subtree snapshot and s2 is a state read (get_game_state); diff two of the same kind.", subtreeFirst.Message);
        Assert.Equal("Snapshot s3 is a state read (get_game_state) and s1 is a subtree snapshot; diff two of the same kind.", stateFirst.Message);
    }

    [Fact]
    public void SnapshotsOfOneKindAreAccepted()
    {
        Assert.Null(Record.Exception(() => RuntimeTools.CheckSameKind("s1", SnapshotKind.Subtree, "s2", SnapshotKind.Subtree)));
        Assert.Null(Record.Exception(() => RuntimeTools.CheckSameKind("s3", SnapshotKind.State, "s4", SnapshotKind.State)));
    }

    [Fact]
    public void ANodeTheOtherReadNamesAsLeftOutIsNotCompared()
    {
        Snapshot whole = State("""{"A": {"x": 1}, "B": {"x": 1}}""", LeftOut());
        Snapshot cut = State("""{"A": {"x": 1}}""", LeftOut("B"));

        JsonObject gone = SnapshotDiff.Compare(whole, cut);
        JsonObject came = SnapshotDiff.Compare(cut, whole);

        Assert.Equal(["B"], Strings(gone["notCompared"]));
        Assert.Equal(1, gone["notComparedCount"]!.GetValue<int>());
        Assert.Empty(gone["removed"]!.AsArray());
        Assert.Equal(0, gone["removedCount"]!.GetValue<int>());
        Assert.Equal(["B"], Strings(came["notCompared"]));
        Assert.Equal(1, came["notComparedCount"]!.GetValue<int>());
        Assert.Empty(came["added"]!.AsArray());
        Assert.Equal(0, came["addedCount"]!.GetValue<int>());
    }

    [Fact]
    public void ANodeNotAmongManyLeftOutIsRemovedAndOneAmongThemIsNotCompared()
    {
        Snapshot whole = State("""{"Gone": {"x": 1}, "Left24": {"x": 1}}""", LeftOut());
        Snapshot cut = State("{}", LeftOut([.. Enumerable.Range(0, 30).Select(index => $"Left{index}")]));

        JsonObject diff = SnapshotDiff.Compare(whole, cut);

        Assert.Equal(["Gone"], Strings(diff["removed"]));
        Assert.Equal(["Left24"], Strings(diff["notCompared"]));
    }

    [Fact]
    public void ANodeTheOtherReadDidNotLeaveOutIsRemoved()
    {
        Snapshot whole = State("""{"B": {"x": 1}}""", LeftOut());
        Snapshot cut = State("{}", LeftOut("C"));

        JsonObject diff = SnapshotDiff.Compare(whole, cut);

        Assert.Equal(["B"], Strings(diff["removed"]));
        Assert.False(diff.ContainsKey("notCompared"));
    }

    [Fact]
    public void ReadsThatLeftNothingOutHaveNoNotComparedList()
    {
        JsonObject diff = SnapshotDiff.Compare(State("""{"A": {"x": 1}}""", LeftOut()), State("""{"B": {"x": 1}}""", LeftOut()));

        Assert.False(diff.ContainsKey("notCompared"));
        Assert.False(diff.ContainsKey("notComparedCount"));
    }

    private static JsonObject Compare(JsonObject before, JsonObject after) => SnapshotDiff.Compare(Subtree(before), Subtree(after));

    private static Snapshot Subtree(JsonObject nodes) => new(SnapshotKind.Subtree, "/root", 500, nodes);

    private static Snapshot State(string json, IReadOnlySet<string> omitted) => new(SnapshotKind.State, null, 50, Nodes(json)) { Omitted = omitted };

    private static HashSet<string> LeftOut(params string[] paths) => paths.ToHashSet(StringComparer.Ordinal);

    private static JsonObject Nodes(string json) => JsonNode.Parse(json)!.AsObject();

    private static IEnumerable<string> Strings(JsonNode? array) => array!.AsArray().Select(item => item!.GetValue<string>());
}
