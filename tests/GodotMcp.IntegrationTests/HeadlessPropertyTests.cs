using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GodotMcp.IntegrationTests.Fixtures;
using GodotMcp.Server.Tools;
using GodotMcp.TestSupport;
using ModelContextProtocol;

namespace GodotMcp.IntegrationTests;

/// <summary>
/// The headless property tools against the real Godot: add_node, set_node_properties and get_node_properties on scenes the
/// tests write into InputProbe copies (never into the tracked fixtures), read back as text and with the tools themselves.
/// </summary>
public sealed class HeadlessPropertyTests : IAsyncDisposable
{
    private const string ShadowTrailSource =
        "using Godot;\n\npublic partial class ShadowTrail : Node2D\n{\n    private float scale = 1.0f;\n\n    public float Drawn() => scale;\n}\n";

    private const string EnemyScene =
        "[gd_scene format=3 uid=\"uid://bpenemy0000a\"]\n\n[node name=\"Enemy\" type=\"CharacterBody2D\"]\n\n"
        + "[node name=\"Sprite\" type=\"Sprite2D\" parent=\".\"]\nposition = Vector2(1, 2)\n";

    private const string HolderScript = "extends Node2D\n\n@export var target: Node2D\n";

    private const string LevelScene =
        "[gd_scene load_steps=3 format=3 uid=\"uid://bplevel00000a\"]\n\n"
        + "[ext_resource type=\"PackedScene\" path=\"res://enemy.tscn\" id=\"1\"]\n"
        + "[ext_resource type=\"Script\" path=\"res://holder.gd\" id=\"2\"]\n\n"
        + "[node name=\"Level\" type=\"Node2D\"]\n\n[node name=\"Boss\" parent=\".\" instance=ExtResource(\"1\")]\n\n"
        + "[node name=\"Box\" type=\"Node2D\" parent=\".\"]\n\n[node name=\"Pic\" type=\"Sprite2D\" parent=\".\"]\n\n"
        + "[node name=\"Holder\" type=\"Node2D\" parent=\".\"]\nscript = ExtResource(\"2\")\n";

    private const string EliteScene =
        "[gd_scene load_steps=2 format=3]\n\n[ext_resource type=\"PackedScene\" path=\"res://enemy.tscn\" id=\"1\"]\n\n"
        + "[node name=\"Elite\" instance=ExtResource(\"1\")]\n\n[node name=\"Sprite\" parent=\".\"]\nvisible = false\n\n"
        + "[node name=\"Shield\" type=\"Node2D\" parent=\".\"]\nposition = Vector2(3, 4)\n";

    private const string WiredScene =
        "[gd_scene load_steps=3 format=3]\n\n[ext_resource type=\"Script\" path=\"res://holder.gd\" id=\"1\"]\n"
        + "[ext_resource type=\"Texture2D\" path=\"res://art/grad.tres\" id=\"2\"]\n\n[node name=\"Wired\" type=\"Node2D\"]\n\n"
        + "[node name=\"Box\" type=\"Node2D\" parent=\".\"]\n\n[node name=\"Pic\" type=\"Sprite2D\" parent=\".\"]\n"
        + "texture = ExtResource(\"2\")\n\n[node name=\"Holder\" type=\"Node2D\" parent=\".\" node_paths=PackedStringArray(\"target\")]\n"
        + "script = ExtResource(\"1\")\ntarget = NodePath(\"../Box\")\n";

    private const string GradientTexture = "[gd_resource type=\"GradientTexture2D\" format=3]\n\n[resource]\nwidth = 8\nheight = 8\n";

    private const string UiScene =
        "[gd_scene format=3]\n\n[node name=\"Root\" type=\"Control\"]\nlayout_mode = 3\nanchors_preset = 0\n\n"
        + "[node name=\"Box\" type=\"VBoxContainer\" parent=\".\"]\nlayout_mode = 0\n";

    // screen.tscn: a full-rect Control holding a ColorRect in position mode, which stores no layout_mode (Godot's pack
    // compares a ColorRect's layout_mode with its class default, 3, and would store the 0 it reads).
    private const string ScreenBackdrop =
        "[node name=\"Backdrop\" type=\"ColorRect\" parent=\".\"]\nanchor_right = 1.0\nanchor_bottom = 1.0\nmouse_filter = 2\n";
    private const string ScreenScene =
        "[gd_scene format=3]\n\n[node name=\"Screen\" type=\"Control\"]\nlayout_mode = 3\nanchors_preset = 15\nanchor_right = 1.0\n"
        + "anchor_bottom = 1.0\ngrow_horizontal = 2\ngrow_vertical = 2\n\n"
        + ScreenBackdrop;

    // dome.tscn: a full-rect Control holding a ColorRect in position mode whose anchors the file already stores.
    private const string DomeScene =
        "[gd_scene format=3]\n\n[node name=\"Dome\" type=\"Control\"]\nlayout_mode = 3\nanchors_preset = 15\nanchor_right = 1.0\n"
        + "anchor_bottom = 1.0\ngrow_horizontal = 2\ngrow_vertical = 2\n\n"
        + "[node name=\"Backdrop\" type=\"ColorRect\" parent=\".\"]\nlayout_mode = 0\nanchor_right = 1.0\nanchor_bottom = 1.0\nmouse_filter = 2\n";

    // defaults.tscn: a full-rect Control holding a Label that stores size_flags_vertical = 4 and a Node2D to edit. Godot's
    // pack compares against the class default, and Label's constructor sets v_size_flags to SIZE_SHRINK_CENTER (4.7.2
    // scene/gui/label.cpp L1531), so the line is one a save in place would drop.
    private const string DefaultLabelScene =
        "[gd_scene format=3 uid=\"uid://bqdefault0000a\"]\n\n[node name=\"Screen\" type=\"Control\"]\nlayout_mode = 3\n"
        + "anchors_preset = 15\nanchor_right = 1.0\nanchor_bottom = 1.0\ngrow_horizontal = 2\ngrow_vertical = 2\n\n"
        + "[node name=\"Title\" type=\"Label\" parent=\".\"]\nsize_flags_vertical = 4\n\n"
        + "[node name=\"Marker\" type=\"Node2D\" parent=\".\"]\n";

    // text.tscn: the same Control with a Label storing text = "a", a line set back to the default drops.
    private const string StoredTextScene =
        "[gd_scene format=3 uid=\"uid://bqtext000000a\"]\n\n[node name=\"Screen\" type=\"Control\"]\nlayout_mode = 3\n"
        + "anchors_preset = 15\nanchor_right = 1.0\nanchor_bottom = 1.0\ngrow_horizontal = 2\ngrow_vertical = 2\n\n"
        + "[node name=\"Title\" type=\"Label\" parent=\".\"]\ntext = \"a\"\n";

    // notice.tscn: a full-rect Control root, the sub-scene of the instancing scene below.
    private const string NoticeScene =
        "[gd_scene format=3 uid=\"uid://bqnotice0000a\"]\n\n[node name=\"Notice\" type=\"Control\"]\nlayout_mode = 3\n"
        + "anchors_preset = 15\nanchor_right = 1.0\nanchor_bottom = 1.0\ngrow_horizontal = 2\ngrow_vertical = 2\n";

    // screen.tscn: a full-rect Control instancing notice.tscn, whose Note record stores the same full-rect lines the
    // instanced scene gives it, which Godot's pack leaves out as the instance's values equal the sub-scene's. The record
    // stores no layout_mode: a full-rect Control under a Control parent reads 1 (Anchors) from its anchors, not the 3 it
    // stores, so pack always writes that line here (4.7.2 control.cpp L944-947).
    private const string NoticeInstanceScene =
        "[gd_scene load_steps=2 format=3 uid=\"uid://bqscreen0000a\"]\n\n"
        + "[ext_resource type=\"PackedScene\" path=\"res://notice.tscn\" id=\"1\"]\n\n"
        + "[node name=\"Screen\" type=\"Control\"]\nlayout_mode = 3\nanchors_preset = 15\nanchor_right = 1.0\n"
        + "anchor_bottom = 1.0\ngrow_horizontal = 2\ngrow_vertical = 2\n\n"
        + "[node name=\"Note\" parent=\".\" instance=ExtResource(\"1\")]\nanchors_preset = 15\n"
        + "anchor_right = 1.0\nanchor_bottom = 1.0\n\n"
        + "[node name=\"Marker\" type=\"Node2D\" parent=\".\"]\n";

    // panel.tscn: an ActionPanel-shaped Control with no unique_id on any node, its TabBar nested at Layout/Top/Tabs. The root
    // is not full-rect, so no stored layout_mode changes at the save.
    private const string PanelScene =
        "[gd_scene format=3 uid=\"uid://bqpanel00000a\"]\n\n[node name=\"ActionPanel\" type=\"Control\"]\nlayout_mode = 3\n"
        + "anchors_preset = 0\n\n[node name=\"Layout\" type=\"VBoxContainer\" parent=\".\"]\nlayout_mode = 0\n\n"
        + "[node name=\"Top\" type=\"HBoxContainer\" parent=\"Layout\"]\nlayout_mode = 2\n\n"
        + "[node name=\"Tabs\" type=\"TabBar\" parent=\"Layout/Top\"]\nlayout_mode = 2\n\n"
        + "[node name=\"Bottom\" type=\"HBoxContainer\" parent=\"Layout\"]\nlayout_mode = 2\n";

    // cube.tscn: a MeshInstance3D Cube whose material_override is a blue StandardMaterial3D built into the scene.
    private const string CubeScene =
        "[gd_scene load_steps=2 format=3]\n\n[sub_resource type=\"StandardMaterial3D\" id=\"StandardMaterial3D_blue\"]\n"
        + "albedo_color = Color(0, 0, 1, 1)\n\n[node name=\"Stage\" type=\"Node3D\"]\n\n"
        + "[node name=\"Cube\" type=\"MeshInstance3D\" parent=\".\"]\nmaterial_override = SubResource(\"StandardMaterial3D_blue\")\n";

    private const string BlueMaterial = "[gd_resource type=\"StandardMaterial3D\" format=3]\n\n[resource]\nalbedo_color = Color(0, 0, 1, 1)\n";

    // cube_external.tscn: the same Cube, its material the resource file art/blue.tres.
    private const string ExternalCubeScene =
        "[gd_scene load_steps=2 format=3]\n\n[ext_resource type=\"Material\" path=\"res://art/blue.tres\" id=\"1\"]\n\n"
        + "[node name=\"Stage\" type=\"Node3D\"]\n\n[node name=\"Cube\" type=\"MeshInstance3D\" parent=\".\"]\n"
        + "material_override = ExtResource(\"1\")\n";

    // cube_derived.tscn: a scene inheriting cube.tscn, whose Cube's material the base scene holds.
    private const string DerivedCubeScene =
        "[gd_scene load_steps=2 format=3]\n\n[ext_resource type=\"PackedScene\" path=\"res://cube.tscn\" id=\"1\"]\n\n"
        + "[node name=\"Stage\" instance=ExtResource(\"1\")]\n";

    // cube_shared.tscn: two MeshInstance3D nodes sharing one built-in material.
    private const string SharedCubeScene =
        "[gd_scene format=3]\n\n[sub_resource type=\"StandardMaterial3D\" id=\"StandardMaterial3D_blue\"]\n"
        + "albedo_color = Color(0, 0, 1, 1)\n\n[node name=\"Stage\" type=\"Node3D\"]\n\n"
        + "[node name=\"Cube\" type=\"MeshInstance3D\" parent=\".\"]\nmaterial_override = SubResource(\"StandardMaterial3D_blue\")\n\n"
        + "[node name=\"Twin\" type=\"MeshInstance3D\" parent=\".\"]\nmaterial_override = SubResource(\"StandardMaterial3D_blue\")\n";

    // cube_mesh.tscn: a Cube whose built-in BoxMesh holds the resource file art/blue.tres as its material.
    private const string MeshMaterialScene =
        "[gd_scene format=3]\n\n[ext_resource type=\"Material\" path=\"res://art/blue.tres\" id=\"1\"]\n\n"
        + "[sub_resource type=\"BoxMesh\" id=\"BoxMesh_box\"]\nmaterial = ExtResource(\"1\")\n\n"
        + "[node name=\"Stage\" type=\"Node3D\"]\n\n[node name=\"Cube\" type=\"MeshInstance3D\" parent=\".\"]\n"
        + "mesh = SubResource(\"BoxMesh_box\")\n";

    // spot.tscn: a Node3D root at (1, 2, 3), stored as Godot stores a Node3D's position: in its transform.
    private const string SpotScene =
        "[gd_scene format=3]\n\n[node name=\"Spot\" type=\"Node3D\"]\ntransform = Transform3D(1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 2, 3)\n";

    // table.tscn: a Node3D Table whose script exports a Dictionary.
    private const string TableScript = "extends Node3D\n\n@export var table := {\"a\": 1}\n";
    private const string TableScene =
        "[gd_scene format=3]\n\n[ext_resource type=\"Script\" path=\"res://table.gd\" id=\"1\"]\n\n"
        + "[node name=\"Stage\" type=\"Node3D\"]\n\n[node name=\"Table\" type=\"Node3D\" parent=\".\"]\nscript = ExtResource(\"1\")\n";

    private const string RedJson = """{"r": 1, "g": 0, "b": 0, "a": 1}""";
    private static readonly string[] Rgba = ["r", "g", "b", "a"];

    // ShadowTrail.cs: a Node2D script whose private field scale shadows Node2D.scale.
    private static readonly Dictionary<string, string> ShadowTrailSources = new() { ["ShadowTrail.cs"] = ShadowTrailSource };

    // A read after an edit that wrote .uid files: those alone would make the prep import, which the read does not need.
    private static readonly SceneFileTreeOptions SkipPrep = new(Prepare: "never");

    private readonly SessionHarness _harness = new();
    private readonly HeadlessTools _tools;
    private readonly List<IDisposable> _projects = [];

    public HeadlessPropertyTests() => _tools = new HeadlessTools(_harness.Sessions);

    public async ValueTask DisposeAsync()
    {
        await _harness.DisposeAsync();
        foreach (IDisposable project in _projects)
        {
            project.Dispose();
        }
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeAddsAClassNodeWithProperties()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        AddNodeOptions options = new(
            "Box",
            new() { ["position"] = Json("""{"x": 3, "y": 4}"""), ["modulate"] = Json("""{"r": 1, "g": 0, "b": 0, "a": 0.5}""") }
        );

        string added = await _tools.AddNodeAsync(probe.Directory, "level.tscn", "Sprite2D", "Marker", options, cancellation);

        Assert.Equal("""{"path":"Box/Marker","type":"Sprite2D","index":0,"uidFilesWritten":["res://holder.gd.uid"]}""", added);
        (string header, string[] body) = Section(probe.Directory, "level.tscn", "Marker");
        Assert.Contains("type=\"Sprite2D\" parent=\"Box\"", header, StringComparison.Ordinal);
        Assert.Equal(["modulate = Color(1, 0, 0, 0.5)", "position = Vector2(3, 4)"], body);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeTakesRotationDegreesThatReadBackThroughRadians()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        AddNodeOptions options = new("Box", new() { ["rotation_degrees"] = Json("""{"x": -50, "y": 30, "z": 0}""") });

        JsonNode added = JsonNode.Parse(
            await _tools.AddNodeAsync(probe.Directory, "level.tscn", "DirectionalLight3D", "Sun", options, cancellation)
        )!;
        JsonNode read = await PropertiesAsync(probe.Directory, "level.tscn", [new NodePropertyQuery("Box/Sun", ["rotation_degrees"])], cancellation);

        Assert.Equal("Box/Sun", added["path"]!.GetValue<string>());
        Assert.InRange(read["results"]![0]!["properties"]!["rotation_degrees"]!["x"]!.GetValue<double>(), -50.001, -49.999);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeSetsAnExactTransform3D()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        AddNodeOptions options = new("Box", new() { ["transform"] = Json("\"Transform3D(1, 0, 0, 0, 0, 1, 0, -1, 0, 450, 600, -210)\"") });

        JsonNode added = JsonNode.Parse(await _tools.AddNodeAsync(probe.Directory, "level.tscn", "Camera3D", "Top", options, cancellation))!;
        JsonNode read = await PropertiesAsync(probe.Directory, "level.tscn", [new NodePropertyQuery("Box/Top", ["transform"])], cancellation);
        (string _, string[] body) = Section(probe.Directory, "level.tscn", "Top");

        Assert.Equal("Box/Top", added["path"]!.GetValue<string>());
        Assert.Equal(["transform = Transform3D(1, 0, 0, 0, 0, 1, 0, -1, 0, 450, 600, -210)"], body);
        Assert.Equal("Transform3D(1, 0, 0, 0, 0, 1, 0, -1, 0, 450, 600, -210)", read["results"]![0]!["properties"]!["transform"]!.GetValue<string>());
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeSetsAThemeTypeVariation()
    {
        // Godot 4.7.2 declares Control.theme_type_variation as a String and reads it back as a StringName (control.cpp L5033, L3670).
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        AddNodeOptions options = new("Box", new() { ["theme_type_variation"] = Json("\"PopoverIconRow\"") });

        string added = await _tools.AddNodeAsync(probe.Directory, "level.tscn", "HBoxContainer", "Icons", options, cancellation);

        Assert.Equal("""{"path":"Box/Icons","type":"HBoxContainer","index":0,"uidFilesWritten":["res://holder.gd.uid"]}""", added);
        string[] body = Section(probe.Directory, "level.tscn", "Icons").Body;
        Assert.Contains("theme_type_variation = &\"PopoverIconRow\"", body);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeKeepsPositionLayoutUnderAControl()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        AddNodeOptions options = new(Properties: new() { ["layout_mode"] = Json("0") });

        string added = await _tools.AddNodeAsync(probe.Directory, "ui.tscn", "ColorRect", "Backdrop", options, cancellation);

        Assert.Equal("""{"path":"Backdrop","type":"ColorRect","index":1}""", added);
        Assert.Equal(["layout_mode = 0"], Section(probe.Directory, "ui.tscn", "Backdrop").Body);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeSetsAnchorsLayoutUnderAControl()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        AddNodeOptions options = new(Properties: new() { ["anchors_preset"] = Json("15"), ["layout_mode"] = Json("1") });

        string added = await _tools.AddNodeAsync(probe.Directory, "ui.tscn", "ColorRect", "Backdrop", options, cancellation);

        Assert.Equal("""{"path":"Backdrop","type":"ColorRect","index":1}""", added);
        Assert.Equal(
            ["layout_mode = 1", "anchors_preset = 15", "anchor_right = 1.0", "anchor_bottom = 1.0", "grow_horizontal = 2", "grow_vertical = 2"],
            Section(probe.Directory, "ui.tscn", "Backdrop").Body
        );
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeRefusesUncontrolledLayoutUnderAControl()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        AddNodeOptions options = new(Properties: new() { ["layout_mode"] = Json("3") });

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.AddNodeAsync(probe.Directory, "ui.tscn", "ColorRect", "Backdrop", options, cancellation)
        );

        Assert.Contains("Under a Control, layout_mode takes 0 (Position) or 1 (Anchors).", refused.Message, StringComparison.Ordinal);
        Assert.Equal(UiScene, Read(probe.Directory, "ui.tscn"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeSaysLayoutModeIsFixedWithNoControlParent()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        AddNodeOptions options = new(Properties: new() { ["layout_mode"] = Json("0") });

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.AddNodeAsync(probe.Directory, "level.tscn", "ColorRect", "Backdrop", options, cancellation)
        );

        Assert.Contains("With no Control parent, layout_mode is 3 (Uncontrolled) and cannot be set.", refused.Message, StringComparison.Ordinal);
        Assert.Equal(LevelScene, Read(probe.Directory, "level.tscn"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesSaysLayoutModeIsFixedUnderAContainer()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        await _tools.AddNodeAsync(probe.Directory, "ui.tscn", "ColorRect", "Swatch", new AddNodeOptions("Box"), cancellation);

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.SetNodePropertiesAsync(probe.Directory, "ui.tscn", [new PropertyUpdate("Box/Swatch", "layout_mode", Json("1"))], cancellation)
        );

        Assert.Contains("Under a Container, layout_mode is 2 (Container) and cannot be set.", refused.Message, StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesSaysAnchorsPresetNeedsAnchorsLayout()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        await _tools.AddNodeAsync(
            probe.Directory,
            "ui.tscn",
            "ColorRect",
            "Backdrop",
            new AddNodeOptions(Properties: new() { ["layout_mode"] = Json("0") }),
            cancellation
        );

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.SetNodePropertiesAsync(probe.Directory, "ui.tscn", [new PropertyUpdate("Backdrop", "anchors_preset", Json("15"))], cancellation)
        );

        Assert.Contains(
            "anchors_preset takes only with layout_mode 1 (Anchors); set layout_mode 1 first.",
            refused.Message,
            StringComparison.Ordinal
        );
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeRefusesAnchorsLeftInPositionLayout()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        // Anchors without layout_mode 1 leave a Control in Position mode, saved as layout_mode = 0 beside anchor_right = 1.0:
        // a node the editor cannot make, since its inspector shows anchor_* only in Anchors mode (4.7.2 control.cpp L630-637).
        AddNodeOptions options = new(Properties: new() { ["anchor_right"] = Json("1"), ["anchor_bottom"] = Json("1") });

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.AddNodeAsync(probe.Directory, "ui.tscn", "ColorRect", "Backdrop", options, cancellation)
        );

        Assert.Contains("anchor_right takes only with layout_mode 1 (Anchors)", refused.Message, StringComparison.Ordinal);
        Assert.Contains(
            "a full rect is layout_mode 1, anchors_preset 15, grow_horizontal/grow_vertical 2",
            refused.Message,
            StringComparison.Ordinal
        );
        Assert.Equal(UiScene, Read(probe.Directory, "ui.tscn"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeRefusesAnchorsUnderAContainer()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        // Under a Container, Godot strips the storage of anchor_*, offset_*, grow_* and anchors_preset (4.7.2 control.cpp
        // L568-571): the set reads back and the save writes only layout_mode = 2.
        AddNodeOptions options = new("Box", new() { ["anchor_right"] = Json("1"), ["anchor_bottom"] = Json("1") });

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.AddNodeAsync(probe.Directory, "ui.tscn", "ColorRect", "Fill", options, cancellation)
        );

        Assert.Contains("under a Container, layout_mode is 2 (Container) and Godot saves no anchor_*", refused.Message, StringComparison.Ordinal);
        Assert.Equal(UiScene, Read(probe.Directory, "ui.tscn"));
    }

    [Theory(Timeout = TestTimeouts.OwnLaunchMs)]
    [InlineData("offset_left", "5.5")]
    [InlineData("grow_horizontal", "2")]
    [InlineData("anchors_preset", "15")]
    public async Task SetNodePropertiesRefusesAPlacementUnderAContainer(string property, string value)
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        await _tools.AddNodeAsync(probe.Directory, "ui.tscn", "ColorRect", "Swatch", new AddNodeOptions("Box"), cancellation);
        string before = Read(probe.Directory, "ui.tscn");

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.SetNodePropertiesAsync(probe.Directory, "ui.tscn", [new PropertyUpdate("Box/Swatch", property, Json(value))], cancellation)
        );

        Assert.Contains(
            $"Property '{property}' on 'Box/Swatch' was refused: under a Container, layout_mode is 2 (Container)",
            refused.Message,
            StringComparison.Ordinal
        );
        Assert.Equal(before, Read(probe.Directory, "ui.tscn"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesTakesAnAnchorTheNodeAlreadyHolds()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        File.WriteAllText(Path.Combine(probe.Directory, "dome.tscn"), DomeScene);

        await _tools.SetNodePropertiesAsync(probe.Directory, "dome.tscn", [new PropertyUpdate("Backdrop", "anchor_right", Json("1"))], cancellation);

        Assert.Equal(
            ["layout_mode = 0", "anchor_right = 1.0", "anchor_bottom = 1.0", "mouse_filter = 2"],
            Section(probe.Directory, "dome.tscn", "Backdrop").Body
        );
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesRefusesAnAnchorInPositionLayout()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        await _tools.AddNodeAsync(probe.Directory, "ui.tscn", "ColorRect", "Backdrop", cancellationToken: cancellation);
        string before = Read(probe.Directory, "ui.tscn");

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.SetNodePropertiesAsync(probe.Directory, "ui.tscn", [new PropertyUpdate("Backdrop", "anchor_right", Json("1"))], cancellation)
        );

        Assert.Contains("anchor_right takes only with layout_mode 1 (Anchors)", refused.Message, StringComparison.Ordinal);
        Assert.Equal(before, Read(probe.Directory, "ui.tscn"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeTakesAnchorsAfterLayoutModeAnchors()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        AddNodeOptions options = new(
            Properties: new()
            {
                ["layout_mode"] = Json("1"),
                ["anchor_right"] = Json("1"),
                ["anchor_bottom"] = Json("1"),
            }
        );

        string added = await _tools.AddNodeAsync(probe.Directory, "ui.tscn", "ColorRect", "Backdrop", options, cancellation);

        Assert.Equal("""{"path":"Backdrop","type":"ColorRect","index":1}""", added);
        // The save also records the anchors_preset the direct anchors imply (15), between layout_mode and the anchors.
        string body = string.Join("\n", Section(probe.Directory, "ui.tscn", "Backdrop").Body);
        Assert.Contains("layout_mode = 1", body, StringComparison.Ordinal);
        Assert.Contains("anchor_right = 1.0", body, StringComparison.Ordinal);
        Assert.Contains("anchor_bottom = 1.0", body, StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeTakesAZeroAnchorInPositionLayout()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        AddNodeOptions options = new(Properties: new() { ["anchor_left"] = Json("0") });

        string added = await _tools.AddNodeAsync(probe.Directory, "ui.tscn", "ColorRect", "Backdrop", options, cancellation);

        Assert.Equal("""{"path":"Backdrop","type":"ColorRect","index":1}""", added);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesLeavesAnUntouchedControlAsTheFileHadIt()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        File.WriteAllText(Path.Combine(probe.Directory, "screen.tscn"), ScreenScene);

        await _tools.SetNodePropertiesAsync(
            probe.Directory,
            "screen.tscn",
            [new PropertyUpdate(".", "tooltip_text", Json("\"probe\""))],
            cancellation
        );

        string text = File.ReadAllText(Path.Combine(probe.Directory, "screen.tscn"));
        Assert.Contains("tooltip_text = \"probe\"", text, StringComparison.Ordinal);
        Assert.EndsWith("\n\n" + ScreenBackdrop, text, StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesKeepsADefaultLineAnUntouchedNodeStored()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        File.WriteAllText(Path.Combine(probe.Directory, "defaults.tscn"), DefaultLabelScene);

        await _tools.SetNodePropertiesAsync(
            probe.Directory,
            "defaults.tscn",
            [new PropertyUpdate("Marker", "position", Json("""{"x": 5, "y": 6}"""))],
            cancellation
        );

        string[] original = DefaultLabelScene.Split('\n');
        string[] lines = Read(probe.Directory, "defaults.tscn").Split('\n');
        int marker = Array.IndexOf(original, "[node name=\"Marker\" type=\"Node2D\" parent=\".\"]");
        Assert.Equal([.. original[..(marker + 1)], "position = Vector2(5, 6)", .. original[(marker + 1)..]], lines);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesOnANodeKeepsItsOtherStoredDefaults()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        File.WriteAllText(Path.Combine(probe.Directory, "defaults.tscn"), DefaultLabelScene);

        await _tools.SetNodePropertiesAsync(
            probe.Directory,
            "defaults.tscn",
            [new PropertyUpdate("Title", "texture_filter", Json("1"))],
            cancellation
        );

        string[] original = DefaultLabelScene.Split('\n');
        string[] lines = Read(probe.Directory, "defaults.tscn").Split('\n');
        int title = Array.IndexOf(original, "[node name=\"Title\" type=\"Label\" parent=\".\"]");
        Assert.Equal(original.Length + 1, lines.Length);
        Assert.Equal(["size_flags_vertical = 4", "texture_filter = 1"], lines[(title + 1)..(title + 3)].Order(StringComparer.Ordinal));
        Assert.Equal([.. original[..(title + 1)], lines[title + 1], lines[title + 2], .. original[(title + 2)..]], lines);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesKeepsAnInstanceOverrideEqualToTheInstancedScene()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        File.WriteAllText(Path.Combine(probe.Directory, "notice.tscn"), NoticeScene);
        File.WriteAllText(Path.Combine(probe.Directory, "screen.tscn"), NoticeInstanceScene);

        await _tools.SetNodePropertiesAsync(
            probe.Directory,
            "screen.tscn",
            [new PropertyUpdate("Marker", "position", Json("""{"x": 5, "y": 6}"""))],
            cancellation
        );

        (string header, string[] body) = Section(probe.Directory, "screen.tscn", "Note");
        Assert.Equal("[node name=\"Note\" parent=\".\" instance=ExtResource(\"1\")]", header);
        Assert.Equal(["anchors_preset = 15", "anchor_right = 1.0", "anchor_bottom = 1.0"], body);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesDropsALineSetBackToTheDefault()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        File.WriteAllText(Path.Combine(probe.Directory, "defaults.tscn"), StoredTextScene);

        await _tools.SetNodePropertiesAsync(probe.Directory, "defaults.tscn", [new PropertyUpdate("Title", "text", Json("\"\""))], cancellation);

        Assert.Empty(Section(probe.Directory, "defaults.tscn", "Title").Body);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeInstancesAScene()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        string added = await _tools.AddNodeAsync(probe.Directory, "level.tscn", "enemy.tscn", "Minion", cancellationToken: cancellation);

        Assert.Equal(
            """{"path":"Minion","type":"CharacterBody2D","index":4,"instance":"res://enemy.tscn","uidFilesWritten":["res://holder.gd.uid"]}""",
            added
        );
        string header = Section(probe.Directory, "level.tscn", "Minion").Header;
        Assert.Contains("parent=\".\"", header, StringComparison.Ordinal);
        Assert.Contains("instance=ExtResource(", header, StringComparison.Ordinal);
        Assert.Contains("Minion/Sprite", await PathsAsync(probe.Directory, "level.tscn", SkipPrep, cancellation));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeTakesAGDScriptPath()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        File.WriteAllText(Path.Combine(probe.Directory, "plain.tscn"), "[gd_scene format=3]\n\n[node name=\"Plain\" type=\"Node2D\"]\n");
        File.WriteAllText(Path.Combine(probe.Directory, "plain_node.gd"), "extends Node2D\n");

        string added = await _tools.AddNodeAsync(probe.Directory, "plain.tscn", "plain_node.gd", "Scripted", cancellationToken: cancellation);

        Assert.Equal(
            """{"path":"Scripted","type":"Node2D","index":0,"script":"res://plain_node.gd","uidFilesWritten":["res://plain_node.gd.uid"]}""",
            added
        );
        (string header, string[] body) = Section(probe.Directory, "plain.tscn", "Scripted");
        Assert.Contains("type=\"Node2D\"", header, StringComparison.Ordinal);
        Assert.Contains("script = ExtResource(", string.Join("\n", body), StringComparison.Ordinal);
        // The script had no .uid file: the save wrote it, and the ext_resource line carries its uid.
        string uid = Read(probe.Directory, "plain_node.gd.uid").Trim();
        Assert.Contains(
            $"[ext_resource type=\"Script\" uid=\"{uid}\" path=\"res://plain_node.gd\"",
            Read(probe.Directory, "plain.tscn"),
            StringComparison.Ordinal
        );
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeRefusesACollidingName()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.AddNodeAsync(probe.Directory, "level.tscn", "Node2D", "Box", cancellationToken: cancellation)
        );

        Assert.Equal("add_node failed: The scene root already has a child named Box.", refused.Message);
        Assert.Equal(LevelScene, Read(probe.Directory, "level.tscn"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeAtAPosition()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        AddNodeOptions options = new(Position: new NodePosition(Before: "Box"));

        JsonNode added = JsonNode.Parse(await _tools.AddNodeAsync(probe.Directory, "level.tscn", "Node2D", "Hat", options, cancellation))!;

        Assert.Equal(1, added["index"]!.GetValue<int>());
        string[] names =
        [
            .. Read(probe.Directory, "level.tscn")
                .Split('\n')
                .Where(line => line.StartsWith("[node name=\"", StringComparison.Ordinal))
                .Select(line => line.Split('"')[1]),
        ];
        Assert.Equal(["Level", "Boss", "Hat", "Box", "Pic", "Holder"], names);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeWithABadPositionAddsNothing()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        McpException missing = await Assert.ThrowsAsync<McpException>(() =>
            _tools.AddNodeAsync(probe.Directory, "level.tscn", "Node2D", "Hat", new(Position: new NodePosition(Before: "Nope")), cancellation)
        );
        McpException outOfRange = await Assert.ThrowsAsync<McpException>(() =>
            _tools.AddNodeAsync(probe.Directory, "level.tscn", "Node2D", "Hat", new(Position: new NodePosition(Index: 5)), cancellation)
        );

        Assert.Equal("add_node failed: position.before names no child Nope of the scene root.", missing.Message);
        Assert.Equal(
            "add_node failed: position.index 5 is out of range: the scene root has 5 children once the node is placed, so index takes -5 to 4.",
            outOfRange.Message
        );
        Assert.Equal(LevelScene, Read(probe.Directory, "level.tscn"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeWithABadPropertyAddsNothing()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        AddNodeOptions options = new(Properties: new() { ["position"] = Json("\"nope\""), ["nope"] = Json("1") });

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.AddNodeAsync(probe.Directory, "level.tscn", "Sprite2D", "Marker", options, cancellation)
        );

        Assert.Equal(
            "add_node failed: Property 'position' on 'Marker' is Vector2; \"nope\" does not convert to it. Marker has no property nope.",
            refused.Message
        );
        Assert.Equal(LevelScene, Read(probe.Directory, "level.tscn"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeUnderAnInstanceRootIsSaved()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        string added = await _tools.AddNodeAsync(probe.Directory, "level.tscn", "Node2D", "Hat", new AddNodeOptions("Boss"), cancellation);

        Assert.Equal("""{"path":"Boss/Hat","type":"Node2D","index":1,"uidFilesWritten":["res://holder.gd.uid"]}""", added);
        Assert.Contains("type=\"Node2D\" parent=\"Boss\"", Section(probe.Directory, "level.tscn", "Hat").Header, StringComparison.Ordinal);
        Assert.Contains("Boss/Hat", await PathsAsync(probe.Directory, "level.tscn", SkipPrep, cancellation));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesSetsAndReadsBack()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        JsonNode set = JsonNode.Parse(
            await _tools.SetNodePropertiesAsync(
                probe.Directory,
                "level.tscn",
                [new PropertyUpdate("Box", "position", Json("""{"x": 5, "y": 6}""")), new PropertyUpdate("Box", "visible", Json("false"))],
                cancellation
            )
        )!;

        JsonArray results = set["results"]!.AsArray();
        Assert.Equal(2, results.Count);
        Assert.Equal("Box", results[0]!["nodePath"]!.GetValue<string>());
        Assert.Equal("position", results[0]!["property"]!.GetValue<string>());
        AssertVector(results[0]!["before"]!, 0, 0);
        AssertVector(results[0]!["after"]!, 5, 6);
        Assert.Equal("""{"nodePath":"Box","property":"visible","before":true,"after":false}""", results[1]!.ToJsonString());
        Assert.Equal(["visible = false", "position = Vector2(5, 6)"], Section(probe.Directory, "level.tscn", "Box").Body);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeKeepsTheRestOfTheFile()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        string added = await _tools.AddNodeAsync(probe.Directory, "level.tscn", "Node2D", "Marker", cancellationToken: cancellation);

        Assert.Equal("""{"path":"Marker","type":"Node2D","index":4,"uidFilesWritten":["res://holder.gd.uid"]}""", added);
        string[] original = LevelScene.Split('\n');
        string[] lines = Read(probe.Directory, "level.tscn").Split('\n');
        int marker = original.Length;
        Assert.Equal(marker + 2, lines.Length);
        Assert.StartsWith("[node name=\"Marker\" type=\"Node2D\" parent=\".\" unique_id=", lines[marker], StringComparison.Ordinal);
        Assert.Equal([.. original[..^1], "", lines[marker], ""], lines);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesChangesOnlyThatNode()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        await _tools.SetNodePropertiesAsync(
            probe.Directory,
            "level.tscn",
            [new PropertyUpdate("Box", "position", Json("""{"x": 5, "y": 6}"""))],
            cancellation
        );

        string[] original = LevelScene.Split('\n');
        string[] lines = Read(probe.Directory, "level.tscn").Split('\n');
        int box = Array.IndexOf(original, "[node name=\"Box\" type=\"Node2D\" parent=\".\"]");
        Assert.Equal([.. original[..(box + 1)], "position = Vector2(5, 6)", .. original[(box + 1)..]], lines);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesOnANestedNodeKeepsItsHeaderWithoutAUniqueId()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        File.WriteAllText(Path.Combine(probe.Directory, "panel.tscn"), PanelScene);

        await _tools.SetNodePropertiesAsync(
            probe.Directory,
            "panel.tscn",
            [
                new PropertyUpdate("Layout/Top/Tabs", "custom_minimum_size", Json("""{"x": 0, "y": 32}""")),
                new PropertyUpdate("Layout/Top/Tabs", "clip_tabs", Json("false")),
                new PropertyUpdate("Layout/Top/Tabs", "max_tab_width", Json("120")),
            ],
            cancellation
        );

        string[] original = PanelScene.Split('\n');
        string[] lines = Read(probe.Directory, "panel.tscn").Split('\n');
        int tabs = Array.IndexOf(original, "[node name=\"Tabs\" type=\"TabBar\" parent=\"Layout/Top\"]");
        Assert.Equal(original.Length + 3, lines.Length);
        Assert.Equal(original[..(tabs + 1)], lines[..(tabs + 1)]);
        Assert.Equal(
            ["clip_tabs = false", "custom_minimum_size = Vector2(0, 32)", "layout_mode = 2", "max_tab_width = 120"],
            lines[(tabs + 1)..(tabs + 5)].Order(StringComparer.Ordinal)
        );
        Assert.Equal(original[(tabs + 2)..], lines[(tabs + 5)..]);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesSetsATextureFromAPath()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        JsonNode set = JsonNode.Parse(
            await _tools.SetNodePropertiesAsync(
                probe.Directory,
                "level.tscn",
                [new PropertyUpdate("Pic", "texture", Json("\"res://art/grad.tres\""))],
                cancellation
            )
        )!;

        Assert.Equal(
            """{"nodePath":"Pic","property":"texture","before":null,"after":{"resource":"res://art/grad.tres","class":"GradientTexture2D"}}""",
            set["results"]![0]!.ToJsonString()
        );
        string[] lines = File.ReadAllLines(Path.Combine(probe.Directory, "level.tscn"));
        string ext = Assert.Single(lines, line => line.Contains("path=\"res://art/grad.tres\"", StringComparison.Ordinal));
        Assert.StartsWith("[ext_resource type=\"Texture2D\"", ext, StringComparison.Ordinal);
        Assert.StartsWith("texture = ExtResource(", Assert.Single(Section(probe.Directory, "level.tscn", "Pic").Body), StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesSetsANodeExportByPath()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        JsonNode set = JsonNode.Parse(
            await _tools.SetNodePropertiesAsync(
                probe.Directory,
                "level.tscn",
                [new PropertyUpdate("Holder", "target", Json("\"Box\""))],
                cancellation
            )
        )!;

        Assert.Equal("""{"nodePath":"Holder","property":"target","before":null,"after":"Box"}""", set["results"]![0]!.ToJsonString());
        (string header, string[] body) = Section(probe.Directory, "level.tscn", "Holder");
        Assert.Contains("node_paths=PackedStringArray(\"target\")", header, StringComparison.Ordinal);
        Assert.Equal("target = NodePath(\"../Box\")", body[^1]);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesRefusesAnArrayOfNodesSayingWhy()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        File.WriteAllText(Path.Combine(probe.Directory, "squad.gd"), "extends Node2D\n\n@export var targets: Array[Node2D]\n");
        string scene =
            "[gd_scene load_steps=2 format=3]\n\n[ext_resource type=\"Script\" path=\"res://squad.gd\" id=\"1\"]\n\n"
            + "[node name=\"Squad\" type=\"Node2D\"]\nscript = ExtResource(\"1\")\n\n[node name=\"T\" type=\"Node2D\" parent=\".\"]\n";
        File.WriteAllText(Path.Combine(probe.Directory, "squad.tscn"), scene);

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.SetNodePropertiesAsync(probe.Directory, "squad.tscn", [new PropertyUpdate(".", "targets", Json("[\"T\"]"))], cancellation)
        );

        Assert.Equal(
            "set_node_properties failed: Property 'targets' on '.': arrays of Object types (here Array[Node2D]) cannot be set from JSON.",
            refused.Message
        );
        Assert.Equal(scene, Read(probe.Directory, "squad.tscn"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesSetsAnExportedTypedArray()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        File.WriteAllText(Path.Combine(probe.Directory, "tally.gd"), "extends Node2D\n\n@export var counts: Array[int]\n");
        string scene =
            "[gd_scene load_steps=2 format=3]\n\n[ext_resource type=\"Script\" path=\"res://tally.gd\" id=\"1\"]\n\n"
            + "[node name=\"Tally\" type=\"Node2D\"]\nscript = ExtResource(\"1\")\n";
        File.WriteAllText(Path.Combine(probe.Directory, "tally.tscn"), scene);

        JsonNode set = JsonNode.Parse(
            await _tools.SetNodePropertiesAsync(probe.Directory, "tally.tscn", [new PropertyUpdate(".", "counts", Json("[1, 2]"))], cancellation)
        )!;
        // No prep: the set wrote tally.gd.uid, which alone would make it import.
        JsonNode read = JsonNode.Parse(
            await _tools.GetNodePropertiesAsync(
                probe.Directory,
                "tally.tscn",
                [new NodePropertyQuery(".", ["counts"])],
                new HeadlessOptions("never"),
                cancellation
            )
        )!;

        Assert.Equal("[1,2]", set["results"]![0]!["after"]!.ToJsonString());
        Assert.Equal("[1,2]", read["results"]![0]!["properties"]!["counts"]!.ToJsonString());
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesSetsAPackedArrayThatReadsBackAsAnArray()
    {
        // CodeEdit declares line_length_guidelines a PackedInt32Array and reads it back as an Array.
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        File.WriteAllText(Path.Combine(probe.Directory, "editor.tscn"), "[gd_scene format=3]\n\n[node name=\"Editor\" type=\"CodeEdit\"]\n");

        JsonNode set = JsonNode.Parse(
            await _tools.SetNodePropertiesAsync(
                probe.Directory,
                "editor.tscn",
                [new PropertyUpdate(".", "line_length_guidelines", Json("[80, 100]"))],
                cancellation
            )
        )!;
        JsonNode read = await PropertiesAsync(probe.Directory, "editor.tscn", [new NodePropertyQuery(".", ["line_length_guidelines"])], cancellation);

        Assert.Equal("[80,100]", set["results"]![0]!["after"]!.ToJsonString());
        Assert.Equal("[80,100]", read["results"]![0]!["properties"]!["line_length_guidelines"]!.ToJsonString());
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesIsAllOrNothing()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        PropertyUpdate[] updates =
        [
            new("Box", "position", Json("""{"x": 1, "y": 1}""")),
            new("Box", "nope", Json("1")),
            new("Missing", "position", Json("""{"x": 1, "y": 1}""")),
            new("Box", "visible", Json("\"no\"")),
        ];

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.SetNodePropertiesAsync(probe.Directory, "level.tscn", updates, cancellation)
        );

        Assert.Equal(
            "set_node_properties failed: Box has no property nope. res://level.tscn has no node Missing: its root has "
                + "no child 'Missing' (children: Boss, Box, Pic, Holder). "
                + "Property 'visible' on 'Box' is bool; \"no\" does not convert to it.",
            refused.Message
        );
        Assert.Equal(LevelScene, Read(probe.Directory, "level.tscn"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesOverridesAnInheritedNode()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        await _tools.SetNodePropertiesAsync(
            probe.Directory,
            "elite.tscn",
            [new PropertyUpdate("Sprite", "position", Json("""{"x": 7, "y": 8}"""))],
            cancellation
        );

        (string header, string[] body) = Section(probe.Directory, "elite.tscn", "Sprite");
        Assert.Contains("parent=\".\"", header, StringComparison.Ordinal);
        Assert.Equal(["visible = false", "position = Vector2(7, 8)"], body);
        Assert.Equal(EnemyScene, Read(probe.Directory, "enemy.tscn"));
        JsonNode read = await PropertiesAsync(probe.Directory, "elite.tscn", [new NodePropertyQuery("Sprite", ["position"])], cancellation);
        AssertVector(read["results"]![0]!["properties"]!["position"]!, 7, 8);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesRefusesANodeInsideANonEditableInstance()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.SetNodePropertiesAsync(probe.Directory, "level.tscn", [new PropertyUpdate("Boss/Sprite", "visible", Json("false"))], cancellation)
        );

        Assert.Equal(
            "set_node_properties failed: Boss/Sprite is inside the instance of res://enemy.tscn at Boss; its changes would not be saved. "
                + "Edit res://enemy.tscn instead.",
            refused.Message
        );
        Assert.Equal(LevelScene, Read(probe.Directory, "level.tscn"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task GetNodePropertiesReadsNodesAndResourcesAsPaths()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        JsonNode read = await PropertiesAsync(
            probe.Directory,
            "wired.tscn",
            [new NodePropertyQuery("Holder", ["target"]), new NodePropertyQuery("Pic", ["texture"]), new NodePropertyQuery("Holder")],
            cancellation
        );

        JsonArray results = read["results"]!.AsArray();
        Assert.Equal(
            """{"nodePath":"Holder","type":"Node2D","script":"res://holder.gd","properties":{"target":"Box"}}""",
            results[0]!.ToJsonString()
        );
        Assert.Equal(
            """{"nodePath":"Pic","type":"Sprite2D","properties":{"texture":{"resource":"res://art/grad.tres","class":"GradientTexture2D"}}}""",
            results[1]!.ToJsonString()
        );
        JsonObject shown = results[2]!["properties"]!.AsObject();
        Assert.Equal("Box", shown["target"]!.GetValue<string>());
        Assert.True(shown.ContainsKey("position"));
        Assert.True(shown.ContainsKey("visible"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesReachesABuiltInMaterialsColor()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteCubeScenes(probe.Directory);

        JsonNode set = JsonNode.Parse(
            await _tools.SetNodePropertiesAsync(
                probe.Directory,
                "cube.tscn",
                [new PropertyUpdate("Cube", "material_override:albedo_color", Json(RedJson))],
                cancellation
            )
        )!;

        JsonNode result = set["results"]![0]!;
        Assert.Equal("material_override:albedo_color", result["property"]!.GetValue<string>());
        Assert.Equal([0.0, 0.0, 1.0, 1.0], Channels(result["before"]!));
        Assert.Equal([1.0, 0.0, 0.0, 1.0], Channels(result["after"]!));
        string saved = Read(probe.Directory, "cube.tscn");
        Assert.Contains(
            "[sub_resource type=\"StandardMaterial3D\" id=\"StandardMaterial3D_blue\"]\nalbedo_color = Color(1, 0, 0, 1)\n",
            saved,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("Color(0, 0, 1, 1)", saved, StringComparison.Ordinal);
        Assert.Equal(["material_override = SubResource(\"StandardMaterial3D_blue\")"], Section(probe.Directory, "cube.tscn", "Cube").Body);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesRefusesAPathThroughAnExternalMaterial()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteCubeScenes(probe.Directory);

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.SetNodePropertiesAsync(
                probe.Directory,
                "cube_external.tscn",
                [new PropertyUpdate("Cube", "material_override:albedo_color", Json(RedJson))],
                cancellation
            )
        );

        Assert.Equal(
            "set_node_properties failed: Property 'material_override:albedo_color' on 'Cube': material_override is res://art/blue.tres, "
                + "a resource file this scene only references; set material_override to a {type: \"StandardMaterial3D\", ...} value to "
                + "give the node its own, or edit res://art/blue.tres.",
            refused.Message
        );
        Assert.Equal(ExternalCubeScene, Read(probe.Directory, "cube_external.tscn"));
        Assert.Equal(BlueMaterial, Read(probe.Directory, Path.Combine("art", "blue.tres")));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesRefusesAPathThroughABaseScenesMaterial()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteCubeScenes(probe.Directory);

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.SetNodePropertiesAsync(
                probe.Directory,
                "cube_derived.tscn",
                [new PropertyUpdate("Cube", "material_override:albedo_color", Json(RedJson))],
                cancellation
            )
        );

        Assert.Equal(
            "set_node_properties failed: Property 'material_override:albedo_color' on 'Cube': material_override belongs to the base "
                + "scene res://cube.tscn; set material_override whole to override it.",
            refused.Message
        );
        Assert.Equal(DerivedCubeScene, Read(probe.Directory, "cube_derived.tscn"));
        Assert.Equal(CubeScene, Read(probe.Directory, "cube.tscn"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeTakesAComponentPath()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteCubeScenes(probe.Directory);
        AddNodeOptions options = new(Properties: new() { ["position:x"] = Json("2") });

        await _tools.AddNodeAsync(probe.Directory, "cube.tscn", "Node3D", "Marker", options, cancellation);

        JsonNode read = await PropertiesAsync(probe.Directory, "cube.tscn", [new NodePropertyQuery("Marker", ["position"])], cancellation);
        JsonNode position = read["results"]![0]!["properties"]!["position"]!;
        AssertVector(position, 2, 0);
        Assert.Equal(0, position["z"]!.GetValue<double>());
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task GetNodePropertiesReadsASubresourcePath()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteCubeScenes(probe.Directory);

        JsonNode read = await PropertiesAsync(
            probe.Directory,
            "cube.tscn",
            [new NodePropertyQuery("Cube", ["material_override:albedo_color"])],
            cancellation
        );

        Assert.Equal([0.0, 0.0, 1.0, 1.0], Channels(read["results"]![0]!["properties"]!["material_override:albedo_color"]!));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task GetNodePropertiesChangedOnlyKeepsAPathWhoseHeadIsStored()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteCubeScenes(probe.Directory);

        JsonNode read = await PropertiesAsync(
            probe.Directory,
            "cube.tscn",
            [new NodePropertyQuery("Cube", ["material_override:albedo_color"], ChangedOnly: true)],
            cancellation
        );

        Assert.Equal([0.0, 0.0, 1.0, 1.0], Channels(read["results"]![0]!["properties"]!["material_override:albedo_color"]!));
    }

    [Theory(Timeout = TestTimeouts.OwnLaunchMs)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SetNodePropertiesSetsAPathAfterTheUpdateThatReplacesItsHead(bool wholeFirst)
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteCubeScenes(probe.Directory);
        PropertyUpdate whole = new("Cube", "material_override", Json("""{"type": "StandardMaterial3D"}"""));
        PropertyUpdate color = new("Cube", "material_override:albedo_color", Json(RedJson));

        await _tools.SetNodePropertiesAsync(probe.Directory, "cube_external.tscn", wholeFirst ? [whole, color] : [color, whole], cancellation);

        string saved = Read(probe.Directory, "cube_external.tscn");
        Assert.Contains("[sub_resource type=\"StandardMaterial3D\" id=\"", saved, StringComparison.Ordinal);
        Assert.Contains("albedo_color = Color(1, 0, 0, 1)\n", saved, StringComparison.Ordinal);
        Assert.StartsWith(
            "material_override = SubResource(",
            Assert.Single(Section(probe.Directory, "cube_external.tscn", "Cube").Body),
            StringComparison.Ordinal
        );
        Assert.Equal(BlueMaterial, Read(probe.Directory, Path.Combine("art", "blue.tres")));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesRefusalNamesThePathThatHoldsTheFile()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteCubeScenes(probe.Directory);

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.SetNodePropertiesAsync(
                probe.Directory,
                "cube_mesh.tscn",
                [new PropertyUpdate("Cube", "mesh:material:albedo_color", Json(RedJson))],
                cancellation
            )
        );

        Assert.Equal(
            "set_node_properties failed: Property 'mesh:material:albedo_color' on 'Cube': mesh:material is res://art/blue.tres, a "
                + "resource file this scene only references; set mesh:material to a {type: \"StandardMaterial3D\", ...} value to give "
                + "the node its own, or edit res://art/blue.tres.",
            refused.Message
        );
        Assert.Equal(MeshMaterialScene, Read(probe.Directory, "cube_mesh.tscn"));
    }

    [Theory(Timeout = TestTimeouts.OwnLaunchMs)]
    [InlineData("cube.tscn", "Cube", "material_override:nope:x", "Cube has no property material_override:nope.")]
    [InlineData(
        "table.tscn",
        "Table",
        "table:a",
        "Property 'table:a' on 'Table': property paths reach Object properties and one value component; a indexes a Dictionary."
    )]
    [InlineData("cube.tscn", "Cube", "mesh:material", "Property 'mesh:material' on 'Cube': mesh holds no object, so it has no property material.")]
    [InlineData(
        "wired.tscn",
        "Holder",
        "target:position",
        "Property 'target:position' on 'Holder': target holds a node; set the property on that node's own path."
    )]
    [InlineData(
        "cube.tscn",
        "Cube",
        "material_override:resource_path",
        "Property 'material_override:resource_path' on 'Cube': material_override:resource_path names a resource's file path, which a "
            + "scene edit cannot change."
    )]
    public async Task SetNodePropertiesRefusesAPathItCannotSet(string scene, string node, string property, string refusal)
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        WriteCubeScenes(probe.Directory);
        string original = Read(probe.Directory, scene);

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.SetNodePropertiesAsync(probe.Directory, scene, [new PropertyUpdate(node, property, Json("1"))], cancellation)
        );

        Assert.Equal("set_node_properties failed: " + refusal, refused.Message);
        Assert.Equal(original, Read(probe.Directory, scene));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesSavesASharedBuiltInMaterialOnceForBothNodes()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteCubeScenes(probe.Directory);

        await _tools.SetNodePropertiesAsync(
            probe.Directory,
            "cube_shared.tscn",
            [new PropertyUpdate("Cube", "material_override:albedo_color", Json(RedJson))],
            cancellation
        );

        string saved = Read(probe.Directory, "cube_shared.tscn");
        Assert.Single(saved.Split('\n'), line => line.StartsWith("[sub_resource ", StringComparison.Ordinal));
        Assert.Contains(
            "[sub_resource type=\"StandardMaterial3D\" id=\"StandardMaterial3D_blue\"]\nalbedo_color = Color(1, 0, 0, 1)\n",
            saved,
            StringComparison.Ordinal
        );
        string[] reference = ["material_override = SubResource(\"StandardMaterial3D_blue\")"];
        Assert.Equal(reference, Section(probe.Directory, "cube_shared.tscn", "Cube").Body);
        Assert.Equal(reference, Section(probe.Directory, "cube_shared.tscn", "Twin").Body);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesSetsOneComponentAndKeepsTheOthers()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteCubeScenes(probe.Directory);

        JsonNode set = JsonNode.Parse(
            await _tools.SetNodePropertiesAsync(probe.Directory, "spot.tscn", [new PropertyUpdate(".", "position:x", Json("5"))], cancellation)
        )!;

        Assert.Equal(1.0, set["results"]![0]!["before"]!.GetValue<double>());
        Assert.Equal(5.0, set["results"]![0]!["after"]!.GetValue<double>());
        Assert.Equal(["transform = Transform3D(1, 0, 0, 0, 1, 0, 0, 0, 1, 5, 2, 3)"], Section(probe.Directory, "spot.tscn", "Spot").Body);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesSetsAComponentOfASubresourceValue()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteCubeScenes(probe.Directory);

        await _tools.SetNodePropertiesAsync(
            probe.Directory,
            "cube.tscn",
            [new PropertyUpdate("Cube", "material_override:albedo_color:a", Json("0.5"))],
            cancellation
        );

        Assert.Contains("albedo_color = Color(0, 0, 1, 0.5)\n", Read(probe.Directory, "cube.tscn"), StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ABatchStepSetsAPath()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteCubeScenes(probe.Directory);
        JsonObject update = new()
        {
            ["nodePath"] = "Cube",
            ["property"] = "material_override:albedo_color",
            ["value"] = JsonNode.Parse(RedJson),
        };
        SceneBatchStep[] steps = [new("set_node_properties", new JsonObject { ["updates"] = new JsonArray(update) })];

        JsonObject batch = JsonNode.Parse(await _tools.BatchSceneOperationsAsync(probe.Directory, "cube.tscn", steps, cancellation))!.AsObject();

        Assert.True(batch["passed"]!.GetValue<bool>(), batch.ToJsonString());
        Assert.Contains("albedo_color = Color(1, 0, 0, 1)\n", Read(probe.Directory, "cube.tscn"), StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task GetNodePropertiesChangedOnlyReadsTheStoredValues()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        NodePropertyQuery[] queries =
        [
            new("Sprite", ChangedOnly: true),
            new("Shield", ChangedOnly: true),
            new("Sprite", ["visible", "z_index"], true),
        ];

        JsonNode read = await PropertiesAsync(probe.Directory, "elite.tscn", queries, cancellation);

        JsonArray results = read["results"]!.AsArray();
        JsonObject sprite = results[0]!["properties"]!.AsObject();
        Assert.Equal(["position", "visible"], sprite.Select(entry => entry.Key));
        AssertVector(sprite["position"]!, 1, 2);
        Assert.False(sprite["visible"]!.GetValue<bool>());
        JsonObject shield = results[1]!["properties"]!.AsObject();
        Assert.Equal(["position"], shield.Select(entry => entry.Key));
        AssertVector(shield["position"]!, 3, 4);
        Assert.Equal("""{"visible":false}""", results[2]!["properties"]!.ToJsonString());
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task GetNodePropertiesReportsAMissingNodeInItsEntry()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        JsonNode read = await PropertiesAsync(
            probe.Directory,
            "level.tscn",
            [new NodePropertyQuery("Box", ["visible"]), new NodePropertyQuery("Nope"), new NodePropertyQuery("Box", ["nope"])],
            cancellation
        );

        Assert.Equal(
            """[{"nodePath":"Box","type":"Node2D","properties":{"visible":true}},"""
                + """{"nodePath":"Nope","error":"res://level.tscn has no node Nope: its root has no child """
                + """\u0027Nope\u0027 (children: Boss, Box, Pic, Holder)."},"""
                + """{"nodePath":"Box","error":"Box has no property nope."}]""",
            read["results"]!.ToJsonString()
        );
        Assert.Equal(LevelScene, Read(probe.Directory, "level.tscn"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task GetNodePropertiesWordsAMissingUniqueName()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        JsonNode read = await PropertiesAsync(probe.Directory, "level.tscn", [new NodePropertyQuery("%Rows")], cancellation);

        JsonArray results = read["results"]!.AsArray();
        Assert.Equal("%Rows", results[0]!["nodePath"]!.GetValue<string>());
        Assert.Equal(
            "res://level.tscn has no node %Rows: the scene has no node with the unique name '%Rows'.",
            results[0]!["error"]!.GetValue<string>()
        );
        Assert.Equal(LevelScene, Read(probe.Directory, "level.tscn"));
    }

    private const string EditableScene =
        "[gd_scene load_steps=2 format=3]\n\n[ext_resource type=\"PackedScene\" path=\"res://enemy.tscn\" id=\"1\"]\n\n"
        + "[node name=\"Level\" type=\"Node2D\"]\n\n[node name=\"Boss\" parent=\".\" instance=ExtResource(\"1\")]\n\n[editable path=\"Boss\"]\n";

    private const string CrateScene =
        "[gd_scene format=3]\n\n[node name=\"Crate\" type=\"Node2D\"]\nposition = Vector2(4, 4)\n\n"
        + "[node name=\"Lid\" type=\"Node2D\" parent=\".\"]\n";

    private const string MarkerScript = "class_name MarkerNode\nextends Sprite2D\n\n@export var target: Node2D\n";

    private const string GreeterScript = "extends Node2D\n\nvar greeting := \"\"\n\n\nfunc _init() -> void:\n\tgreeting = \"hello\"\n";

    private const string GreeterScene =
        "[gd_scene load_steps=2 format=3]\n\n[ext_resource type=\"Script\" path=\"res://greeter.gd\" id=\"1\"]\n\n"
        + "[node name=\"Greeter\" type=\"Node2D\"]\nscript = ExtResource(\"1\")\n";

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesNullClearsATexture()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        JsonNode set = JsonNode.Parse(
            await _tools.SetNodePropertiesAsync(probe.Directory, "wired.tscn", [new PropertyUpdate("Pic", "texture", Json("null"))], cancellation)
        )!;

        Assert.Null(set["results"]![0]!["after"]);
        Assert.Empty(Section(probe.Directory, "wired.tscn", "Pic").Body);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeRefusesASceneThatInstancesTheTargetThroughAnother()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.AddNodeAsync(probe.Directory, "enemy.tscn", "wrapper.tscn", "Loop", cancellationToken: cancellation)
        );

        Assert.Equal("add_node failed: res://wrapper.tscn is or instances res://enemy.tscn, which cannot contain itself.", refused.Message);
        Assert.Equal(EnemyScene, Read(probe.Directory, "enemy.tscn"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeUnderAnEditableInstanceChildIsSaved()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        string added = await _tools.AddNodeAsync(probe.Directory, "editable.tscn", "Node2D", "Hat", new AddNodeOptions("Boss/Sprite"), cancellation);

        Assert.Equal("""{"path":"Boss/Sprite/Hat","type":"Node2D","index":0}""", added);
        Assert.Contains("parent=\"Boss/Sprite\"", Section(probe.Directory, "editable.tscn", "Hat").Header, StringComparison.Ordinal);
        Assert.Contains("[editable path=\"Boss\"]", Read(probe.Directory, "editable.tscn"), StringComparison.Ordinal);
        Assert.Contains("Boss/Sprite/Hat", await PathsAsync(probe.Directory, "editable.tscn", null, cancellation));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeRefusesNameAndOwnerInProperties()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        McpException named = await Assert.ThrowsAsync<McpException>(() =>
            _tools.AddNodeAsync(
                probe.Directory,
                "level.tscn",
                "Node2D",
                "Marker",
                new AddNodeOptions(Properties: new() { ["name"] = Json("\"Box\"") }),
                cancellation
            )
        );
        McpException owned = await Assert.ThrowsAsync<McpException>(() =>
            _tools.AddNodeAsync(
                probe.Directory,
                "level.tscn",
                "Node2D",
                "Marker",
                new AddNodeOptions(Properties: new() { ["owner"] = Json("\"Box\"") }),
                cancellation
            )
        );

        Assert.Equal("add_node failed: Set the node's name with nodeName, not options.properties.", named.Message);
        Assert.Equal("add_node failed: add_node sets the node's owner itself; leave owner out of options.properties.", owned.Message);
        Assert.Equal(LevelScene, Read(probe.Directory, "level.tscn"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesSetsANodeInsideAnEditableInstance()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        await _tools.SetNodePropertiesAsync(
            probe.Directory,
            "editable.tscn",
            [new PropertyUpdate("Boss/Sprite", "position", Json("""{"x": 9, "y": 9}"""))],
            cancellation
        );

        (string header, string[] body) = Section(probe.Directory, "editable.tscn", "Sprite");
        Assert.Contains("parent=\"Boss\"", header, StringComparison.Ordinal);
        Assert.Equal(["position = Vector2(9, 9)"], body);
        Assert.Contains("[editable path=\"Boss\"]", Read(probe.Directory, "editable.tscn"), StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeRefusesANameWithReservedCharacters()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.AddNodeAsync(probe.Directory, "level.tscn", "Node2D", "Bad:Name", cancellationToken: cancellation)
        );

        Assert.Equal("add_node failed: nodeName Bad:Name holds a character no node name may hold: . : @ / \" %.", refused.Message);
        Assert.Equal(LevelScene, Read(probe.Directory, "level.tscn"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesSetPhaseFailureSavesNothing()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        PropertyUpdate[] updates = [new("Box", "position", Json("""{"x": 1, "y": 1}""")), new("Pic", "hframes", Json("0"))];

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.SetNodePropertiesAsync(probe.Directory, "level.tscn", updates, cancellation)
        );

        string expected =
            "set_node_properties failed: Property 'hframes' on 'Pic' did not take the value: it read 1 after the set.\nGodot logged:\n"
            + "Amount of hframes cannot be smaller than 1. (scene/2d/sprite_2d.cpp:";
        Assert.Matches(new Regex("^" + Regex.Escape(expected) + @"\d+\)$"), refused.Message);
        Assert.Equal(LevelScene, Read(probe.Directory, "level.tscn"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeInstancesASceneWithoutBakingIt()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        await _tools.AddNodeAsync(probe.Directory, "level.tscn", "crate.tscn", "Crate", cancellationToken: cancellation);

        Assert.Empty(Section(probe.Directory, "level.tscn", "Crate").Body);
        Assert.DoesNotContain("parent=\"Crate\"", Read(probe.Directory, "level.tscn"), StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeAddsAScriptClassNode()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        File.WriteAllText(Path.Combine(probe.Directory, "marker_node.gd"), MarkerScript);

        JsonNode added = JsonNode.Parse(
            await _tools.AddNodeAsync(probe.Directory, "level.tscn", "MarkerNode", "Marker", cancellationToken: cancellation)
        )!;
        // The new script makes the prep import, so the result carries the prep after the node's own fields.
        JsonNode prep = added["prep"]!.DeepClone();
        added.AsObject().Remove("prep");

        Assert.Equal("""{"path":"Marker","type":"MarkerNode","index":4}""", added.ToJsonString());
        Assert.Equal("no-csproj", prep["build"]!.GetValue<string>());
        Assert.Equal("done", prep["import"]!.GetValue<string>());
        (string header, string[] body) = Section(probe.Directory, "level.tscn", "Marker");
        Assert.Contains("type=\"Sprite2D\"", header, StringComparison.Ordinal);
        Assert.StartsWith("script = ExtResource(", Assert.Single(body), StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeRefusesUnknownTypesAndAMissingParent()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        McpException unknown = await Assert.ThrowsAsync<McpException>(() =>
            _tools.AddNodeAsync(probe.Directory, "level.tscn", "NoSuchNode", "Marker", cancellationToken: cancellation)
        );
        McpException notANode = await Assert.ThrowsAsync<McpException>(() =>
            _tools.AddNodeAsync(probe.Directory, "level.tscn", "Resource", "Marker", cancellationToken: cancellation)
        );
        McpException noParent = await Assert.ThrowsAsync<McpException>(() =>
            _tools.AddNodeAsync(probe.Directory, "level.tscn", "Node2D", "Marker", new AddNodeOptions("Nope"), cancellation)
        );

        Assert.Equal("add_node failed: nodeType 'NoSuchNode' is not a Node class, a script class_name or a scene.", unknown.Message);
        Assert.Equal("add_node failed: nodeType 'Resource' is not a Node class, a script class_name or a scene.", notANode.Message);
        Assert.Equal(
            "add_node failed: res://level.tscn has no node Nope: its root has no child 'Nope' (children: Boss, Box, Pic, Holder).",
            noParent.Message
        );
        Assert.Equal(LevelScene, Read(probe.Directory, "level.tscn"));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AddNodeSetsANodeExportAndAResourcePath()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);
        File.WriteAllText(Path.Combine(probe.Directory, "marker_node.gd"), MarkerScript);
        AddNodeOptions options = new(Properties: new() { ["target"] = Json("\"Box\""), ["texture"] = Json("\"res://art/grad.tres\"") });

        await _tools.AddNodeAsync(probe.Directory, "level.tscn", "MarkerNode", "Marker", options, cancellation);

        (string header, string[] body) = Section(probe.Directory, "level.tscn", "Marker");
        Assert.Contains("node_paths=PackedStringArray(\"target\")", header, StringComparison.Ordinal);
        Assert.Contains(body, line => line.StartsWith("texture = ExtResource(", StringComparison.Ordinal));
        Assert.Contains("target = NodePath(\"../Box\")", body);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task GetNodePropertiesChangedOnlyReadsANodeInsideAnInstance()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        JsonNode read = await PropertiesAsync(probe.Directory, "level.tscn", [new NodePropertyQuery("Boss/Sprite", ChangedOnly: true)], cancellation);

        JsonObject sprite = read["results"]![0]!["properties"]!.AsObject();
        Assert.Equal(["position"], sprite.Select(entry => entry.Key));
        AssertVector(sprite["position"]!, 1, 2);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task GetNodePropertiesShowsAValueTheScriptInitSet()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProbeProject probe = Track(new ProbeProject());
        WriteScenes(probe.Directory);

        JsonNode read = await PropertiesAsync(probe.Directory, "greeter.tscn", [new NodePropertyQuery(".", ["greeting"])], cancellation);

        Assert.Equal("""{"greeting":"hello"}""", read["results"]![0]!["properties"]!.ToJsonString());
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task GetNodePropertiesReadsTheNativeValueUnderAScriptFieldOfTheSameName()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.BuiltWith(ShadowTrailSources));
        WriteShadowScene(csProbe);

        JsonNode read = await PropertiesAsync(csProbe.Directory, "effects.tscn", [new NodePropertyQuery("Scaled", ["scale"])], cancellation);

        AssertVector(read["results"]![0]!["properties"]!["scale"]!, 2, 2);
        Assert.False(csProbe.PrepHasBuilt, "The op built C#; the copy's prebuilt assembly should have been up to date.");
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task GetNodePropertiesReadsAnInstanceOverrideUnderAScriptFieldOfTheSameName()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.BuiltWith(ShadowTrailSources));
        File.WriteAllText(
            Path.Combine(csProbe.Directory, "trail.tscn"),
            "[gd_scene format=3]\n\n[ext_resource type=\"Script\" path=\"res://ShadowTrail.cs\" id=\"1_shadow\"]\n\n"
                + "[node name=\"Trail\" type=\"Node2D\"]\nscript = ExtResource(\"1_shadow\")\n"
        );
        File.WriteAllText(
            Path.Combine(csProbe.Directory, "host.tscn"),
            "[gd_scene format=3]\n\n[ext_resource type=\"PackedScene\" path=\"res://trail.tscn\" id=\"1_trail\"]\n\n"
                + "[node name=\"Host\" type=\"Node2D\"]\n\n"
                + "[node name=\"Trail\" parent=\".\" instance=ExtResource(\"1_trail\")]\nscale = Vector2(2, 2)\n"
        );

        JsonNode read = await PropertiesAsync(csProbe.Directory, "host.tscn", [new NodePropertyQuery("Trail", ["scale"])], cancellation);

        AssertVector(read["results"]![0]!["properties"]!["scale"]!, 2, 2);
        Assert.False(csProbe.PrepHasBuilt, "The op built C#; the copy's prebuilt assembly should have been up to date.");
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesSetsTheNativeValueUnderAScriptFieldOfTheSameName()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.BuiltWith(ShadowTrailSources));
        WriteShadowScene(csProbe);

        await _tools.SetNodePropertiesAsync(
            csProbe.Directory,
            "effects.tscn",
            [new PropertyUpdate("Scaled", "scale", Json("""{"x": 3, "y": 3}"""))],
            cancellation
        );

        Assert.Equal(["scale = Vector2(3, 3)", "script = ExtResource(\"1_shadow\")"], Section(csProbe.Directory, "effects.tscn", "Scaled").Body);
        Assert.False(csProbe.PrepHasBuilt, "The op built C#; the copy's prebuilt assembly should have been up to date.");
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task SetNodePropertiesSetsAComponentOfAnEngineVectorAScriptFieldHides()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        CsProbeProject csProbe = Track(CsProbeProject.BuiltWith(ShadowTrailSources));
        WriteShadowScene(csProbe);

        await _tools.SetNodePropertiesAsync(csProbe.Directory, "effects.tscn", [new PropertyUpdate("Scaled", "scale:x", Json("3"))], cancellation);

        Assert.Equal(["scale = Vector2(3, 2)", "script = ExtResource(\"1_shadow\")"], Section(csProbe.Directory, "effects.tscn", "Scaled").Body);
        Assert.False(csProbe.PrepHasBuilt, "The op built C#; the copy's prebuilt assembly should have been up to date.");
    }

    private static string InstancingScene(string instanced, string rootName) =>
        "[gd_scene load_steps=2 format=3]\n\n[ext_resource type=\"PackedScene\" path=\""
        + instanced
        + "\" id=\"1\"]\n\n[node name=\""
        + rootName
        + "\" type=\"Node2D\"]\n\n[node name=\"Inner\" parent=\".\" instance=ExtResource(\"1\")]\n";

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static void AssertVector(JsonNode vector, double x, double y)
    {
        Assert.Equal(x, vector["x"]!.GetValue<double>());
        Assert.Equal(y, vector["y"]!.GetValue<double>());
    }

    private static double[] Channels(JsonNode color) => [.. Rgba.Select(channel => color[channel]!.GetValue<double>())];

    private static string Read(string directory, string relative) => File.ReadAllText(Path.Combine(directory, relative));

    /// <summary>
    /// The header line of the node named name in a saved scene, and the property lines under it. An added node's header carries
    /// the unique_id= a 4.7 save draws for it, so a header is checked by the attributes it holds.
    /// </summary>
    private static (string Header, string[] Body) Section(string directory, string scene, string name)
    {
        string[] lines = File.ReadAllLines(Path.Combine(directory, scene));
        int start = Array.FindIndex(lines, line => line.StartsWith($"[node name=\"{name}\" ", StringComparison.Ordinal));
        Assert.True(start >= 0, $"{scene} has no node {name}.");
        return (lines[start], [.. lines.Skip(start + 1).TakeWhile(line => line.Length > 0 && !line.StartsWith('['))]);
    }

    /// <summary>
    /// Writes effects.tscn beside ShadowTrail.cs (<see cref="ShadowTrailSources"/>): its Scaled node has that script and an engine
    /// scale of (2, 2).
    /// </summary>
    private static void WriteShadowScene(CsProbeProject csProbe)
    {
        File.WriteAllText(
            Path.Combine(csProbe.Directory, "effects.tscn"),
            "[gd_scene format=3]\n\n[ext_resource type=\"Script\" path=\"res://ShadowTrail.cs\" id=\"1_shadow\"]\n\n"
                + "[node name=\"Effects\" type=\"Node2D\"]\n\n"
                + "[node name=\"Scaled\" type=\"Node2D\" parent=\".\"]\nscale = Vector2(2, 2)\nscript = ExtResource(\"1_shadow\")\n"
        );
    }

    private static void WriteScenes(string directory)
    {
        Directory.CreateDirectory(Path.Combine(directory, "art"));
        File.WriteAllText(Path.Combine(directory, "art", "grad.tres"), GradientTexture);
        File.WriteAllText(Path.Combine(directory, "holder.gd"), HolderScript);
        File.WriteAllText(Path.Combine(directory, "enemy.tscn"), EnemyScene);
        File.WriteAllText(Path.Combine(directory, "level.tscn"), LevelScene);
        File.WriteAllText(Path.Combine(directory, "elite.tscn"), EliteScene);
        File.WriteAllText(Path.Combine(directory, "wired.tscn"), WiredScene);
        File.WriteAllText(Path.Combine(directory, "editable.tscn"), EditableScene);
        File.WriteAllText(Path.Combine(directory, "wrapper.tscn"), InstancingScene("res://middle.tscn", "Wrapper"));
        File.WriteAllText(Path.Combine(directory, "middle.tscn"), InstancingScene("res://ENEMY.tscn", "Middle"));
        File.WriteAllText(Path.Combine(directory, "crate.tscn"), CrateScene);
        File.WriteAllText(Path.Combine(directory, "greeter.gd"), GreeterScript);
        File.WriteAllText(Path.Combine(directory, "greeter.tscn"), GreeterScene);
        File.WriteAllText(Path.Combine(directory, "ui.tscn"), UiScene);
    }

    private static void WriteCubeScenes(string directory)
    {
        Directory.CreateDirectory(Path.Combine(directory, "art"));
        File.WriteAllText(Path.Combine(directory, "art", "blue.tres"), BlueMaterial);
        File.WriteAllText(Path.Combine(directory, "cube.tscn"), CubeScene);
        File.WriteAllText(Path.Combine(directory, "cube_external.tscn"), ExternalCubeScene);
        File.WriteAllText(Path.Combine(directory, "cube_derived.tscn"), DerivedCubeScene);
        File.WriteAllText(Path.Combine(directory, "cube_shared.tscn"), SharedCubeScene);
        File.WriteAllText(Path.Combine(directory, "cube_mesh.tscn"), MeshMaterialScene);
        File.WriteAllText(Path.Combine(directory, "spot.tscn"), SpotScene);
        File.WriteAllText(Path.Combine(directory, "table.gd"), TableScript);
        File.WriteAllText(Path.Combine(directory, "table.tscn"), TableScene);
    }

    private async Task<JsonNode> PropertiesAsync(string projectDir, string scenePath, NodePropertyQuery[] nodes, CancellationToken cancellation) =>
        JsonNode.Parse(await _tools.GetNodePropertiesAsync(projectDir, scenePath, nodes, null, cancellation))!;

    private async Task<string[]> PathsAsync(string projectDir, string scenePath, SceneFileTreeOptions? options, CancellationToken cancellation)
    {
        JsonNode tree = JsonNode.Parse(await _tools.GetSceneFileTreeAsync(projectDir, scenePath, null, options, cancellation))!;
        return [.. tree["nodes"]!.AsArray().Select(node => node!["path"]!.GetValue<string>())];
    }

    private T Track<T>(T project)
        where T : IDisposable
    {
        _projects.Add(project);
        return project;
    }
}
