using System.Diagnostics;
using System.Text.Json.Nodes;
using GodotMcp.IntegrationTests.Fixtures;
using GodotMcp.Server.Session;
using GodotMcp.Server.Tools;
using GodotMcp.TestSupport;
using ModelContextProtocol;

namespace GodotMcp.IntegrationTests;

/// <summary>
/// The input tools against the InputProbe running in the real Godot: one shared run, reset before each test, except for
/// the letterboxed tests, whose window size is set at launch, so each launches its own.
/// </summary>
public sealed class InputTests(SharedProbeSession shared) : IAsyncLifetime, IClassFixture<SharedProbeSession>
{
    // A hang guard: it also covers the class's reset, which can relaunch the game, and each call's own allowances.
    private const int TestTimeoutMs = TestTimeouts.OwnLaunchMs;
    private const int ScriptTimeoutMs = 10_000;
    private const string GameTooltipPath = "/root/GameTooltip";

    // The probe's base size is 640 x 360 with stretch canvas_items / keep: a 1000 x 900 window scales it by 1.5625 and
    // adds bars above and below.
    private static readonly string[] Letterboxed = ["--resolution", "1000x900"];
    private static readonly InputTarget DragSource = new("DragSource");
    private static readonly InputTarget DropTarget = new("DropTarget");

    // Inside ScrollBox, a ScrollContainer spanning (570, 110) to (630, 290) around a 200 x 600 ScrollContent (filter Pass),
    // clear of its scroll bars. A wheel notch moves it an eighth of its page, and a scroll's pan notch of factor 1 twice that,
    // since Input dispatches every gesture event twice (scene/gui/scroll_container.cpp L190-226, L311-320 and
    // core/input/input.cpp L995-1003, L1045-1049 in 4.7.2).
    private static readonly InputTarget ScrollPoint = new(null, 590, 190);

    // The engine's own pointer: the root viewport's, and a Node2D's global one, which applies the canvas transform.
    private const string ReadEnginePointer =
        "var probe := Node2D.new()\n\t"
        + "scene_tree.root.add_child(probe)\n\t"
        + "var at := {\"viewport\": scene_tree.root.get_mouse_position(), \"global\": probe.get_global_mouse_position()}\n\t"
        + "probe.free()\n\t"
        + "return at";

    // ScrollBox's vertical and horizontal scroll bars' values.
    private const string ReadScroll =
        "var box: ScrollContainer = scene_tree.root.get_node(\"Main/ScrollBox\")\n\t"
        + "return [box.get_v_scroll_bar().value, box.get_h_scroll_bar().value]";

    // A real mouse moving over the window, as Godot sees one: a plain motion (device DEVICE_ID_MOUSE, no button_mask) at
    // (600, 20), away from both the source and the target, every frame for 1.4 s, so one lands between the drag's last
    // motion and its release.
    private const string StrayMotionsScript =
        "var far := scene_tree.root.get_screen_transform() * Vector2(600, 20)\n\t"
        + "var until := Time.get_ticks_msec() + 1400\n\t"
        + "var sent := 0\n\t"
        + "while Time.get_ticks_msec() < until:\n\t\t"
        + "var motion := InputEventMouseMotion.new()\n\t\t"
        + "motion.position = far\n\t\t"
        + "motion.global_position = far\n\t\t"
        + "Input.parse_input_event(motion)\n\t\t"
        + "Input.flush_buffered_events()\n\t\t"
        + "sent += 1\n\t\t"
        + "await scene_tree.process_frame\n\t"
        + "return sent";

    // Counts the emulated touch events that reach SmallButton's gui_input, and turns on touch emulation from the mouse.
    private const string CountTouchesScript =
        "var button = scene_tree.root.get_node(\"Main/SmallButton\")\n\t"
        + "button.set_meta(\"touches\", 0)\n\t"
        + "button.gui_input.connect(func(event: InputEvent) -> void:\n\t\t"
        + "if event is InputEventScreenTouch:\n\t\t\t"
        + "button.set_meta(\"touches\", int(button.get_meta(\"touches\")) + 1))\n\t"
        + "Input.emulate_touch_from_mouse = true\n\t"
        + "return true";

    // A real left click on SmallButton (viewport (306, 276)), as Godot sees one: device DEVICE_ID_MOUSE, a press and a
    // release a frame apart, sent a few frames after the script starts. Returns the touches SmallButton saw.
    private const string RealClickScript =
        "var button = scene_tree.root.get_node(\"Main/SmallButton\")\n\t"
        + "var at := scene_tree.root.get_screen_transform() * Vector2(306, 276)\n\t"
        + "for frame in 5:\n\t\t"
        + "await scene_tree.process_frame\n\t"
        + "for pressed: bool in [true, false]:\n\t\t"
        + "var click := InputEventMouseButton.new()\n\t\t"
        + "click.button_index = MOUSE_BUTTON_LEFT\n\t\t"
        + "click.pressed = pressed\n\t\t"
        + "click.button_mask = MOUSE_BUTTON_MASK_LEFT if pressed else 0\n\t\t"
        + "click.position = at\n\t\t"
        + "click.global_position = at\n\t\t"
        + "Input.parse_input_event(click)\n\t\t"
        + "Input.flush_buffered_events()\n\t\t"
        + "await scene_tree.process_frame\n\t"
        + "return [button.get_meta(\"touches\"), button.press_count]";

    // Opens a PopupPanel, an embedded Window, over the Menu, holding a Button named PopupButton; returns the button's centre
    // in viewport coordinates.
    private const string PopupScript =
        "var popup := PopupPanel.new()\n\t"
        + "var button := Button.new()\n\t"
        + "button.name = \"PopupButton\"\n\t"
        + "button.text = \"In the popup\"\n\t"
        + "popup.add_child(button)\n\t"
        + "scene_tree.root.add_child(popup)\n\t"
        + "popup.popup(Rect2i(200, 100, 160, 80))\n\t"
        + "for frame in 3:\n\t\t"
        + "await scene_tree.process_frame\n\t"
        + "return Vector2(popup.position) + button.get_global_rect().get_center()";

    // Opens a PopupMenu holding one item, "Alpha" with the tooltip "Alpha tip", and returns item 0's centre in viewport
    // coordinates: with one item the menu sizes itself to it, the panel's margins around the items control, whose first
    // band is one v_separation plus one item height tall, so the window's centre lies inside that band.
    private const string PopupMenuScript =
        "var menu := PopupMenu.new()\n\t"
        + "menu.add_item(\"Alpha\")\n\t"
        + "menu.set_item_tooltip(0, \"Alpha tip\")\n\t"
        + "scene_tree.root.add_child(menu)\n\t"
        + "menu.popup(Rect2i(200, 100, 160, 0))\n\t"
        + "for frame in 3:\n\t\t"
        + "await scene_tree.process_frame\n\t"
        + "return Vector2(menu.position) + Vector2(menu.size) / 2.0";

    // Adds a drawn MenuBar to the root, holding one PopupMenu whose node name is its title, with that title's tooltip
    // set, and returns the first title's centre in viewport coordinates: titles sit at the bar's top-left, left to right,
    // so the first spans the bar's minimum-size rect, while the bar itself is stretched across the window.
    // prefer_global_menu is off, or on a platform with a global menu the bar would hand its titles to the OS and draw
    // nothing to hover.
    private const string MenuBarScript =
        "var bar := MenuBar.new()\n\t"
        + "bar.name = \"TooltipMenuBar\"\n\t"
        + "bar.prefer_global_menu = false\n\t"
        + "scene_tree.root.add_child(bar)\n\t"
        + "var menu := PopupMenu.new()\n\t"
        + "menu.name = \"File\"\n\t"
        + "bar.add_child(menu)\n\t"
        + "await scene_tree.process_frame\n\t"
        + "bar.set_menu_tooltip(0, \"File tip\")\n\t"
        + "for frame in 3:\n\t\t"
        + "await scene_tree.process_frame\n\t"
        + "return bar.get_global_transform_with_canvas() * (bar.get_minimum_size() / 2.0)";

    // Whether probe_jump is held, and how many presses of it PadProbe's _input has counted.
    private const string ReadJump = "return [Input.is_action_pressed(\"probe_jump\"), scene_tree.root.get_node(\"Main/PadProbe\").jump_count]";

    // The rect {x, y, width, height} of the first tooltip panel (the theme type variation Viewport gives it) seen visible within
    // 2 s, or null when none shows.
    private const string AwaitTooltipScript =
        "var until := Time.get_ticks_msec() + 2000\n\t"
        + "while Time.get_ticks_msec() < until:\n\t\t"
        + "for window in scene_tree.root.get_embedded_subwindows():\n\t\t\t"
        + "if window.visible and window.theme_type_variation == &\"TooltipPanel\":\n\t\t\t\t"
        + "return {\"x\": window.position.x, \"y\": window.position.y, \"width\": window.size.x, \"height\": window.size.y}\n\t\t"
        + "await scene_tree.process_frame\n\t"
        + "return null";

    // The rect of the first tooltip panel seen visible before a SceneTreeTimer of gui/timers/tooltip_delay_sec plus 1 s runs
    // out, or null when none shows. The timer runs on the tooltip timer's own clamped clock, so a loaded machine still sees it.
    private const string AwaitTooltipThroughTheDelay =
        "var delay := float(ProjectSettings.get_setting(\"gui/timers/tooltip_delay_sec\", 0.5))\n\t"
        + "var timer := scene_tree.create_timer(delay + 1.0, true, false, true)\n\t"
        + "while timer.time_left > 0.0:\n\t\t"
        + "for window in scene_tree.root.get_embedded_subwindows():\n\t\t\t"
        + "if window.visible and window.theme_type_variation == &\"TooltipPanel\":\n\t\t\t\t"
        + "return {\"x\": window.position.x, \"y\": window.position.y, \"width\": window.size.x, \"height\": window.size.y}\n\t\t"
        + "await scene_tree.process_frame\n\t"
        + "return null";

    // Whether a tooltip panel is visible now.
    private const string TooltipShownNow =
        "for window in scene_tree.root.get_embedded_subwindows():\n\t\t"
        + "if window.visible and window.theme_type_variation == &\"TooltipPanel\":\n\t\t\t"
        + "return true\n\t"
        + "return false";

    // Whether a tooltip panel ever shows from now until a SceneTreeTimer of gui/timers/tooltip_delay_sec plus 200 ms runs
    // out, and for 5 frames after it. The timer runs on the tooltip timer's own clock, which clamps under load.
    private const string TooltipShowsThroughTheDelay =
        "var delay := float(ProjectSettings.get_setting(\"gui/timers/tooltip_delay_sec\", 0.5))\n\t"
        + "var timer := scene_tree.create_timer(delay + 0.2, true, false, true)\n\t"
        + "while timer.time_left > 0.0:\n\t\t"
        + "for window in scene_tree.root.get_embedded_subwindows():\n\t\t\t"
        + "if window.visible and window.theme_type_variation == &\"TooltipPanel\":\n\t\t\t\t"
        + "return true\n\t\t"
        + "await scene_tree.process_frame\n\t"
        + "var frames_after := 0\n\t"
        + "while frames_after < 5:\n\t\t"
        + "await scene_tree.process_frame\n\t\t"
        + "for window in scene_tree.root.get_embedded_subwindows():\n\t\t\t"
        + "if window.visible and window.theme_type_variation == &\"TooltipPanel\":\n\t\t\t\t"
        + "return true\n\t\t"
        + "frames_after += 1\n\t"
        + "return false";

    // Whether one tooltip panel, the first seen visible now, stays the same visible instance on every frame until a
    // SceneTreeTimer of gui/timers/tooltip_delay_sec plus 200 ms runs out: a cancelled tooltip that a re-pick re-arms
    // later is a new instance, so a cancel fails here. The timer runs on the tooltip timer's own clock, which clamps.
    private const string TooltipStaysShownThroughTheDelay =
        "var panel: Window = null\n\t"
        + "for window in scene_tree.root.get_embedded_subwindows():\n\t\t"
        + "if window.visible and window.theme_type_variation == &\"TooltipPanel\":\n\t\t\t"
        + "panel = window\n\t"
        + "if panel == null:\n\t\t"
        + "return false\n\t"
        + "var delay := float(ProjectSettings.get_setting(\"gui/timers/tooltip_delay_sec\", 0.5))\n\t"
        + "var timer := scene_tree.create_timer(delay + 0.2, true, false, true)\n\t"
        + "while timer.time_left > 0.0:\n\t\t"
        + "if not is_instance_valid(panel) or not panel.visible or panel.is_queued_for_deletion():\n\t\t\t"
        + "return false\n\t\t"
        + "await scene_tree.process_frame\n\t"
        + "return true";

    // Whether a tooltip panel is visible on the fifth process frame from now.
    private const string TooltipShownInFiveFrames =
        "var shown := false\n\t"
        + "for _frame in 5:\n\t\t"
        + "await scene_tree.process_frame\n\t\t"
        + "shown = false\n\t\t"
        + "for window in scene_tree.root.get_embedded_subwindows():\n\t\t\t"
        + "if window.visible and window.theme_type_variation == &\"TooltipPanel\":\n\t\t\t\t"
        + "shown = true\n\t"
        + "return shown";

    // A root node EscapeEater whose _input marks an Escape press handled, as a game that binds Escape to a dialog does.
    private const string AddEscapeEater =
        "var script := GDScript.new()\n\t"
        + "script.source_code = \"extends Node\\n\\n\\n"
        + "func _input(event: InputEvent) -> void:\\n\\t"
        + "if event.is_action_pressed(\\\"ui_cancel\\\"):\\n\\t\\t"
        + "get_viewport().set_input_as_handled()\\n\"\n\t"
        + "script.reload()\n\t"
        + "var eater := Node.new()\n\t"
        + "eater.name = \"EscapeEater\"\n\t"
        + "eater.set_script(script)\n\t"
        + "scene_tree.root.add_child(eater)\n\t"
        + "return true";

    private const string FreeEscapeEater = "scene_tree.root.get_node(\"EscapeEater\").free()\n\treturn true";

    // A Control over ProbeButton's rect, (20, 70) to (140, 110), with tooltip_text "Cover tip", added without a re-pick.
    private const string AddTooltipCoverBody =
        "var cover := Control.new()\n\t"
        + "cover.name = \"TooltipCover\"\n\t"
        + "cover.position = Vector2(20, 70)\n\t"
        + "cover.size = Vector2(120, 40)\n\t"
        + "cover.mouse_filter = Control.MOUSE_FILTER_STOP\n\t"
        + "cover.tooltip_text = \"Cover tip\"\n\t"
        + "scene_tree.root.add_child(cover)\n\t";

    private const string AddTooltipCover = AddTooltipCoverBody + "return true";

    // ProbeButton freed and the same cover added over its rect in one script, with no re-pick between.
    private const string FreeProbeButtonAndAddCover =
        "scene_tree.root.get_node(\"Main/ProbeButton\").free()\n\t" + AddTooltipCoverBody + "return true";

    // ProbeButton put back as main.tscn has it, (20, 70) to (140, 110), so the shared run's other tests still find it.
    private const string RestoreProbeButton =
        "var button := Button.new()\n\t"
        + "button.name = \"ProbeButton\"\n\t"
        + "button.position = Vector2(20, 70)\n\t"
        + "button.size = Vector2(120, 40)\n\t"
        + "button.tooltip_text = \"Does nothing yet\"\n\t"
        + "button.text = \"Press\"\n\t"
        + "scene_tree.root.get_node(\"Main\").add_child(button)\n\t"
        + "return true";

    private const string FreeTooltipCover = "scene_tree.root.get_node(\"TooltipCover\").free()\n\treturn true";

    // A Control HugHost spanning (240, 280) to (360, 320), whose tooltip is 20 lines of 60 characters: the default tooltip
    // panel is then wider than 340 and taller than 300 px, so at (300, 300) in the probe's 640 x 360 viewport neither side
    // fits, both axes hug the border, and the panel covers the pointer.
    private const string AddHugHost =
        "var host := Control.new()\n\t"
        + "host.name = \"HugHost\"\n\t"
        + "host.position = Vector2(240, 280)\n\t"
        + "host.size = Vector2(120, 40)\n\t"
        + "var lines := PackedStringArray()\n\t"
        + "for _line in 20:\n\t\t"
        + "lines.append(\"x\".repeat(60))\n\t"
        + "host.tooltip_text = \"\\n\".join(lines)\n\t"
        + "scene_tree.root.add_child(host)\n\t"
        + "return true";

    private const string FreeHugHost = "scene_tree.root.get_node(\"HugHost\").free()\n\treturn true";

    // A game's own hover re-pick (delve's modal calls it once a panel shows or hides), then the hovered Control's name
    // two frames later, "" over none.
    private const string RepickThenReadHovered =
        "scene_tree.root.update_mouse_cursor_state()\n\t"
        + "await scene_tree.process_frame\n\t"
        + "await scene_tree.process_frame\n\t"
        + "var hovered: Control = scene_tree.root.gui_get_hovered_control()\n\t"
        + "return \"\" if hovered == null else str(hovered.name)";

    // The hovered Control's name two frames from now, "" over none.
    private const string ReadHoveredInTwoFrames =
        "await scene_tree.process_frame\n\t"
        + "await scene_tree.process_frame\n\t"
        + "var hovered: Control = scene_tree.root.gui_get_hovered_control()\n\t"
        + "return \"\" if hovered == null else str(hovered.name)";

    // A root node Repicker that re-picks the hover from its _process every frame, as a game that calls
    // update_mouse_cursor_state each frame does, and counts SmallButton's mouse_entered signals in its "entered" meta.
    private const string AddEveryFrameRepicker =
        "var script := GDScript.new()\n\t"
        + "script.source_code = \"extends Node\\n\\nvar button: Control\\n\\n\\n"
        + "func _ready() -> void:\\n\\tbutton = get_tree().root.get_node(\\\"Main/SmallButton\\\")\\n"
        + "\\tbutton.set_meta(\\\"entered\\\", 0)\\n\\tbutton.mouse_entered.connect(_on_entered)\\n\\n\\n"
        + "func _on_entered() -> void:\\n\\tbutton.set_meta(\\\"entered\\\", int(button.get_meta(\\\"entered\\\")) + 1)\\n\\n\\n"
        + "func _process(_delta: float) -> void:\\n\\tget_tree().root.update_mouse_cursor_state()\\n\"\n\t"
        + "script.reload()\n\t"
        + "var repicker := Node.new()\n\t"
        + "repicker.name = \"Repicker\"\n\t"
        + "repicker.set_script(script)\n\t"
        + "scene_tree.root.add_child(repicker)\n\t"
        + "return true";

    // The hovered Control's name ("" over none) and SmallButton's mouse_entered count, five frames from now.
    private const string ReadHoveredAndEnteredInFiveFrames =
        "for _frame in 5:\n\t\t"
        + "await scene_tree.process_frame\n\t"
        + "var hovered: Control = scene_tree.root.gui_get_hovered_control()\n\t"
        + "var entered: int = scene_tree.root.get_node(\"Main/SmallButton\").get_meta(\"entered\", -1)\n\t"
        + "return [\"\" if hovered == null else str(hovered.name), entered]";

    // A full-screen Control Cover that stops the mouse, added under the root without asking for a re-pick, then the hovered
    // Control's name five frames later, "" over none.
    private const string CoverThenReadHovered =
        "var cover := Control.new()\n\t"
        + "cover.name = \"Cover\"\n\t"
        + "cover.mouse_filter = Control.MOUSE_FILTER_STOP\n\t"
        + "scene_tree.root.add_child(cover)\n\t"
        + "cover.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)\n\t"
        + "for _frame in 5:\n\t\t"
        + "await scene_tree.process_frame\n\t"
        + "var hovered: Control = scene_tree.root.gui_get_hovered_control()\n\t"
        + "return \"\" if hovered == null else str(hovered.name)";

    private const string RemoveCover = "scene_tree.root.get_node(\"Cover\").free()\n\treturn true";

    private const string ReadSmallButtonPresses = "return scene_tree.root.get_node(\"Main/SmallButton\").press_count";

    // Two scene-like owners under the root, UniqueA and UniqueB, each holding a Label Shared saved with a unique name; UniqueA
    // also holds a Button Solo saved with one, over an empty spot of the probe from (160, 300) to (260, 340), that counts its
    // presses in its "presses" meta.
    private const string UniqueOwnersScript =
        "for owner_name in [\"UniqueA\", \"UniqueB\"]:\n\t\t"
        + "var scene := Node.new()\n\t\t"
        + "scene.name = owner_name\n\t\t"
        + "scene_tree.root.add_child(scene)\n\t\t"
        + "var shared := Label.new()\n\t\t"
        + "shared.name = \"Shared\"\n\t\t"
        + "scene.add_child(shared)\n\t\t"
        + "shared.owner = scene\n\t\t"
        + "shared.unique_name_in_owner = true\n\t"
        + "var first: Node = scene_tree.root.get_node(\"UniqueA\")\n\t"
        + "var solo := Button.new()\n\t"
        + "solo.name = \"Solo\"\n\t"
        + "solo.text = \"Solo\"\n\t"
        + "first.add_child(solo)\n\t"
        + "solo.owner = first\n\t"
        + "solo.unique_name_in_owner = true\n\t"
        + "solo.position = Vector2(160, 300)\n\t"
        + "solo.size = Vector2(100, 40)\n\t"
        + "solo.pressed.connect(func() -> void: solo.set_meta(\"presses\", int(solo.get_meta(\"presses\", 0)) + 1))\n\t"
        + "await scene_tree.process_frame\n\t"
        + "return true";
    private readonly SharedProbeSession _shared = shared;
    private readonly RuntimeTools _tools = new(shared.Sessions, TestCSharp.Unused());

    public async ValueTask InitializeAsync() => await _shared.ResetAsync(TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact(Timeout = TestTimeoutMs)]
    public async Task DragFromSourceToTargetDrops()
    {
        await _tools.DragAsync(DragSource, DropTarget, 300, "left", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(("dropped:DragSource", 1), await ReadDropAsync(_tools));
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task DragShorterThanTheThresholdDoesNotDrop()
    {
        // DragSource's centre is (90, 190); 5 px is under the default 10 px drag threshold.
        await _tools.DragAsync(new(null, 90, 190), new(null, 95, 190), 300, "left", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(("drop here", 0), await ReadDropAsync(_tools));
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task DragDropsInALetterboxedWindow()
    {
        using ProbeProject probe = new();
        await using SessionHarness harness = new();
        RuntimeTools tools = await LaunchLetterboxedAsync(probe, harness);

        await tools.DragAsync(DragSource, DropTarget, 300, "left", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(("dropped:DragSource", 1), await ReadDropAsync(tools));
        await StopAndCheckCleanAsync(harness, probe);
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task ClickHitsTheSmallButtonInALetterboxedWindowByElementAndByPoint()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        using ProbeProject probe = new();
        await using SessionHarness harness = new();
        RuntimeTools tools = await LaunchLetterboxedAsync(probe, harness);

        await tools.ClickAsync(new InputTarget("SmallButton"), "left", false, cancellationToken: cancellation);
        int afterElement = (await RunAsync(tools, ReadSmallButtonPresses)).GetValue<int>();
        JsonNode rect = await FindRectAsync(tools, "Button", "SmallButton");
        double x = rect["x"]!.GetValue<double>() + (rect["width"]!.GetValue<double>() / 2);
        double y = rect["y"]!.GetValue<double>() + (rect["height"]!.GetValue<double>() / 2);
        await tools.ClickAsync(new InputTarget(null, x, y), "left", false, cancellationToken: cancellation);
        int afterPoint = (await RunAsync(tools, ReadSmallButtonPresses)).GetValue<int>();

        Assert.Equal((1, 2), (afterElement, afterPoint));
        await StopAndCheckCleanAsync(harness, probe);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ClickFindsAUniqueNameInEverySceneAndRefusesOneSeveralHold()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await RunAsync(UniqueOwnersScript);

        await _tools.ClickAsync(new InputTarget("%Solo"), "left", false, cancellationToken: cancellation);
        int presses = (await RunAsync("return scene_tree.root.get_node(\"UniqueA/Solo\").get_meta(\"presses\", 0)")).GetValue<int>();
        McpException shared = await Assert.ThrowsAsync<McpException>(() =>
            _tools.ClickAsync(new InputTarget("%Shared"), "left", false, cancellationToken: cancellation)
        );

        Assert.Equal(1, presses);
        Assert.Contains(
            "'%Shared' is a unique name in 2 scenes: /root/UniqueA, /root/UniqueB; put its owner's path first, as in /root/UniqueA/%Shared.",
            shared.Message,
            StringComparison.Ordinal
        );
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task TypeTextKeepsCaseAndSymbols()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        await _tools.ClickAsync(new InputTarget("TextInput"), "left", false, cancellationToken: cancellation);
        await _tools.TypeTextAsync("Hello World!", cancellationToken: cancellation);

        Assert.Equal("Hello World!", (await RunAsync("return scene_tree.root.get_node(\"Main/TextInput\").text")).GetValue<string>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task KeyPressHoldsShiftUntilRelease()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        await _tools.KeyAsync("Shift", "press", null, cancellationToken: cancellation);
        bool held = (await RunAsync("return Input.is_key_pressed(KEY_SHIFT)")).GetValue<bool>();
        await _tools.KeyAsync("Shift", "release", null, cancellationToken: cancellation);
        bool released = (await RunAsync("return Input.is_key_pressed(KEY_SHIFT)")).GetValue<bool>();

        Assert.Equal((true, false), (held, released));
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task RawMotionsBetweenAHeldAndAReleasedButtonDrop()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        // From DragSource's centre (90, 190) toward DropTarget's (480, 190), with no explicit button_mask.
        await _tools.MouseButtonAsync(DragSource, "left", "press", cancellationToken: cancellation);
        await _tools.SimulateInputAsync([Motion(200, 190), Motion(340, 190), Motion(470, 190)], cancellationToken: cancellation);
        await _tools.MouseButtonAsync(DropTarget, "left", "release", cancellationToken: cancellation);

        Assert.Equal(("dropped:DragSource", 1), await ReadDropAsync(_tools));
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task DragDropsWhileTheRealMouseMovesElsewhere()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        Task<string> drag = _tools.DragAsync(DragSource, DropTarget, 1000, "left", cancellationToken: cancellation);
        int strayMotions = (await RunAsync(StrayMotionsScript)).GetValue<int>();
        await drag;

        Assert.True(strayMotions > 10, $"only {strayMotions} stray motions were sent");
        Assert.Equal(("dropped:DragSource", 1), await ReadDropAsync(_tools));
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ARealClickDuringADragDoesNotReachTheGuiThroughItsTouchTwin()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await RunAsync(CountTouchesScript);

        Task<string> drag = _tools.DragAsync(DragSource, DropTarget, 1000, "left", cancellationToken: cancellation);
        JsonNode during = await RunAsync(RealClickScript);
        await drag;
        JsonNode after = await RunAsync(RealClickScript);
        await _tools.ClickAsync(new InputTarget("SmallButton"), "left", false, cancellationToken: cancellation);
        int touches = (await RunAsync("return scene_tree.root.get_node(\"Main/SmallButton\").get_meta(\"touches\")")).GetValue<int>();

        // During the drag neither the touch twins nor the mouse click reach SmallButton; after it, both twins do, and an
        // injected click's twins pass while its own gesture plays.
        Assert.Equal((0, 0), (during[0]!.GetValue<int>(), during[1]!.GetValue<int>()));
        Assert.Equal((2, 4), (after[0]!.GetValue<int>(), touches));
        Assert.Equal(("dropped:DragSource", 1), await ReadDropAsync(_tools));
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ClickReportsTheScriptErrorItsHandlerRaised()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await RunAsync("scene_tree.root.get_node(\"Main/SmallButton\").fail_on_press = true\n\treturn true");

        string clicked = await _tools.ClickAsync(new InputTarget("SmallButton"), "left", false, cancellationToken: cancellation);
        int pressCount = (await RunAsync(ReadSmallButtonPresses)).GetValue<int>();

        Assert.Equal(1, pressCount);
        JsonNode error = JsonNode.Parse(clicked)!["errors"]![0]!;
        Assert.Equal("res://small_button.gd", error["file"]!.GetValue<string>());
        // small_button.gd line 17: missing.call("free") on a null Object.
        Assert.Equal(17, error["line"]!.GetValue<int>());
        Assert.NotEmpty(error["stack"]!.AsArray());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ClickReportsTheControlItPressedAndReleasedOn()
    {
        JsonNode clicked = JsonNode.Parse(
            await _tools.ClickAsync(new InputTarget("SmallButton"), "left", false, cancellationToken: TestContext.Current.CancellationToken)
        )!;

        AssertHit(clicked, "pressedOn", "SmallButton", "Button");
        AssertHit(clicked, "releasedOn", "SmallButton", "Button");
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ClickOnNothingReportsNull()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        // (600, 20) is over no Control but Main, which fills the viewport and stops the mouse; with Main ignoring the mouse
        // nothing is under the point.
        InputTarget nowhere = new(null, 600, 20);

        JsonNode overMain = JsonNode.Parse(await _tools.ClickAsync(nowhere, "left", false, cancellationToken: cancellation))!;
        await RunAsync("scene_tree.root.get_node(\"Main\").mouse_filter = Control.MOUSE_FILTER_IGNORE\n\treturn true");
        JsonNode overNothing = JsonNode.Parse(await _tools.ClickAsync(nowhere, "left", false, cancellationToken: cancellation))!;

        AssertHit(overMain, "pressedOn", "Main", "Control");
        AssertHit(overMain, "releasedOn", "Main", "Control");
        AssertNoHit(overNothing, "pressedOn");
        AssertNoHit(overNothing, "releasedOn");
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task DragReportsTheGuiDragAndTheDrop()
    {
        JsonNode dragged = JsonNode.Parse(
            await _tools.DragAsync(DragSource, DropTarget, 300, "left", cancellationToken: TestContext.Current.CancellationToken)
        )!;

        AssertHit(dragged, "pressedOn", "DragSource", "ColorRect");
        AssertHit(dragged, "releasedOn", "DropTarget", "ColorRect");
        Assert.True(dragged["guiDragStarted"]!.GetValue<bool>(), dragged.ToJsonString());
        Assert.True(dragged["dropAccepted"]!.GetValue<bool>(), dragged.ToJsonString());
        Assert.False(dragged.AsObject().ContainsKey("released"), dragged.ToJsonString());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ADragWithReleaseFalseLeavesTheButtonHeld()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        JsonNode held = JsonNode.Parse(await _tools.DragAsync(DragSource, DropTarget, 300, "left", false, cancellationToken: cancellation))!;
        try
        {
            Assert.Equal(1, held["heldButtonMask"]!.GetValue<int>());
            Assert.False(held["released"]!.GetValue<bool>(), held.ToJsonString());
            Assert.True(held["guiDragStarted"]!.GetValue<bool>(), held.ToJsonString());
            Assert.False(held.AsObject().ContainsKey("releasedOn"), held.ToJsonString());
            Assert.False(held.AsObject().ContainsKey("dropAccepted"), held.ToJsonString());

            // The button never went up, so the probe's GUI still holds the drag.
            bool dragging = (await RunAsync("return scene_tree.root.gui_is_dragging()")).GetValue<bool>();
            Assert.True(dragging, "the drag ended before the button was released");
        }
        finally
        {
            await _tools.MouseButtonAsync(DropTarget, "left", "release", cancellationToken: cancellation);
        }
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AHeldDragIsDroppedByMouseButtonRelease()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await _tools.DragAsync(DragSource, DropTarget, 300, "left", false, cancellationToken: cancellation);
        try
        {
            // A click's press would drop the held payload where it lands, so it is refused while the button is held.
            McpException refused = await Assert.ThrowsAsync<McpException>(() =>
                _tools.ClickAsync(DropTarget, "left", false, cancellationToken: cancellation)
            );
            const string Expected =
                "the left button is held (a drag with release: false, or a mouse_button press); release it with mouse_button "
                + "action release first.";
            // The bridge's refusal arrives wrapped ("click failed: The bridge refused 'input': ...").
            Assert.Contains(Expected, refused.Message, StringComparison.Ordinal);
        }
        finally
        {
            // The drag stopped over DropTarget, so the release lands on it and drops what is dragged.
            await _tools.MouseButtonAsync(DropTarget, "left", "release", cancellationToken: cancellation);
        }

        Assert.Equal(("dropped:DragSource", 1), await ReadDropAsync(_tools));
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AGameRepickKeepsTheHoverOnTheInjectedPointer()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        JsonNode moved = JsonNode.Parse(
            await _tools.MouseButtonAsync(new InputTarget("SmallButton"), "left", "move", cancellationToken: cancellation)
        )!;
        AssertHit(moved, "hoveredOn", "SmallButton", "Button");

        // Window.update_mouse_cursor_state re-picks at Viewport.get_mouse_position, the OS cursor (4.7.2 window.cpp
        // L935-950, viewport.cpp L1483-1500), which a quiet run on the hidden desktop cannot read.
        string hovered = (await RunAsync(RepickThenReadHovered)).GetValue<string>();

        Assert.Equal("SmallButton", hovered);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AGameRepickEveryFrameKeepsTheHover()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        // An empty spot of the probe first, so the move onto SmallButton below enters it.
        await _tools.MouseButtonAsync(new InputTarget(null, 200, 320), "left", "move", cancellationToken: cancellation);
        await RunAsync(AddEveryFrameRepicker);

        await _tools.MouseButtonAsync(new InputTarget("SmallButton"), "left", "move", cancellationToken: cancellation);
        JsonNode after = await RunAsync(ReadHoveredAndEnteredInFiveFrames);

        Assert.Equal("SmallButton", after[0]!.GetValue<string>());
        // Not exactly one: the game's re-pick runs push_input, whose _update_mouse_over exits SmallButton at once inside
        // the game's _process (4.7.2 viewport.cpp L3521-3524, _drop_mouse_over L3446-3481), before the bridge's re-pick
        // enters it again at frame_pre_draw, so a game that re-picks every frame costs one exit and one enter per frame.
        Assert.True(after[1]!.GetValue<int>() >= 1, after.ToJsonString());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task TheEveryFrameRepickMovesTheHoverOntoACoverNobodyRepickedFor()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await _tools.MouseButtonAsync(new InputTarget("SmallButton"), "left", "move", cancellationToken: cancellation);

        string hovered;
        try
        {
            hovered = (await RunAsync(CoverThenReadHovered)).GetValue<string>();
        }
        finally
        {
            await RunAsync(RemoveCover);
        }

        Assert.Equal("Cover", hovered);
    }

    // With repickHover false only a re-pick moves the hover: a cover added without one leaves it on SmallButton, and the
    // game's own re-pick, at the OS cursor (host-dependent on the hidden desktop), takes it off.
    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task WithoutTheEveryFrameRepickOnlyTheGamesRepickMovesTheHover()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        using ProbeProject probe = new();
        await using SessionHarness harness = new();
        RuntimeTools tools = await LaunchWithoutRepickAsync(probe, harness);
        await tools.MouseButtonAsync(new InputTarget("SmallButton"), "left", "move", cancellationToken: cancellation);

        string covered = (await RunAsync(tools, CoverThenReadHovered)).GetValue<string>();
        string repicked = (await RunAsync(tools, RepickThenReadHovered)).GetValue<string>();

        Assert.Equal("SmallButton", covered);
        Assert.NotEqual("SmallButton", repicked);
        await StopAndCheckCleanAsync(harness, probe);
    }

    // The engine's re-pick at the end of a drop picks at the OS cursor (4.7.2 viewport.cpp L2459); with repickHover false
    // the bridge still re-picks once at the injected pointer after it, as on the default run.
    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task WithoutTheEveryFrameRepickADropLeavesTheHoverOnTheDropTarget()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        using ProbeProject probe = new();
        await using SessionHarness harness = new();
        RuntimeTools tools = await LaunchWithoutRepickAsync(probe, harness);

        JsonNode dragged = JsonNode.Parse(await tools.DragAsync(DragSource, DropTarget, 300, "left", cancellationToken: cancellation))!;
        Assert.True(dragged["dropAccepted"]!.GetValue<bool>(), dragged.ToJsonString());
        string hovered = (await RunAsync(tools, ReadHoveredInTwoFrames)).GetValue<string>();

        Assert.Equal("DropTarget", hovered);
        await StopAndCheckCleanAsync(harness, probe);
    }

    // A headless display server has no FEATURE_MOUSE, so the root viewport's pointer is Input's, which every injected
    // mouse event sets (4.7.2 viewport.cpp Viewport::get_mouse_position, input.cpp L836-871). A quiet windowed run on
    // Windows reads GetCursorPos off the input desktop, which fails, so it has no such contract.
    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task TheEnginePointerFollowsClickHoverAndDragInAHeadlessRun()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        using ProbeProject probe = new();
        await using SessionHarness harness = new();
        RuntimeTools tools = await LaunchHeadlessAsync(probe, harness);

        JsonNode clicked = JsonNode.Parse(await tools.ClickAsync(new InputTarget(null, 100, 120), "left", false, cancellationToken: cancellation))!;
        JsonNode atClick = await RunAsync(tools, ReadEnginePointer);
        JsonNode hovered = JsonNode.Parse(await tools.HoverAsync(new InputTarget(null, 300, 200), cancellationToken: cancellation))!;
        JsonNode atHover = await RunAsync(tools, ReadEnginePointer);
        JsonNode dragged = JsonNode.Parse(await tools.DragAsync(DragSource, DropTarget, 300, "left", cancellationToken: cancellation))!;
        JsonNode atDrag = await RunAsync(tools, ReadEnginePointer);

        AssertEnginePointerFollows(clicked, atClick, "click");
        AssertEnginePointerFollows(hovered, atHover, "hover");
        AssertEnginePointerFollows(dragged, atDrag, "drag");
        await StopAndCheckCleanAsync(harness, probe);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ADropLeavesTheHoverOnTheDropTarget()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        JsonNode dragged = JsonNode.Parse(await _tools.DragAsync(DragSource, DropTarget, 300, "left", cancellationToken: cancellation))!;
        Assert.True(dragged["dropAccepted"]!.GetValue<bool>(), dragged.ToJsonString());

        // The end of a drag and drop re-picks the hover at the OS cursor (4.7.2 viewport.cpp L2459), as a game's re-pick does.
        string hovered = (await RunAsync(ReadHoveredInTwoFrames)).GetValue<string>();

        Assert.Equal("DropTarget", hovered);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AShortDragStartsNoGuiDrag()
    {
        // DragSource's centre is (90, 190); 5 px is under the default 10 px drag threshold.
        JsonNode dragged = JsonNode.Parse(
            await _tools.DragAsync(new(null, 90, 190), new(null, 95, 190), 300, "left", cancellationToken: TestContext.Current.CancellationToken)
        )!;

        Assert.False(dragged["guiDragStarted"]!.GetValue<bool>(), dragged.ToJsonString());
        Assert.False(dragged["dropAccepted"]!.GetValue<bool>(), dragged.ToJsonString());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ClickReportsAControlInsideAPopup()
    {
        JsonNode centre = await RunAsync(PopupScript);

        JsonNode clicked = JsonNode.Parse(
            await _tools.ClickAsync(
                new InputTarget(null, centre["x"]!.GetValue<double>(), centre["y"]!.GetValue<double>()),
                "left",
                false,
                cancellationToken: TestContext.Current.CancellationToken
            )
        )!;

        AssertHit(clicked, "pressedOn", "PopupButton", "Button");
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task MouseButtonReportsWhatItPressed()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        InputTarget smallButton = new("SmallButton");

        JsonNode pressed = JsonNode.Parse(await _tools.MouseButtonAsync(smallButton, "left", "press", cancellationToken: cancellation))!;
        JsonNode released = JsonNode.Parse(await _tools.MouseButtonAsync(smallButton, "left", "release", cancellationToken: cancellation))!;

        AssertHit(pressed, "pressedOn", "SmallButton", "Button");
        Assert.False(pressed.AsObject().ContainsKey("releasedOn"), pressed.ToJsonString());
        AssertHit(released, "releasedOn", "SmallButton", "Button");
        Assert.False(released.AsObject().ContainsKey("pressedOn"), released.ToJsonString());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task MouseButtonMoveHoversWithoutPressing()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        int before = await PressCountAsync();

        JsonNode moved = JsonNode.Parse(
            await _tools.MouseButtonAsync(new InputTarget("SmallButton"), "left", "move", cancellationToken: cancellation)
        )!;

        AssertHit(moved, "hoveredOn", "SmallButton", "Button");
        Assert.Equal(0, moved["heldButtonMask"]!.GetValue<int>());
        Assert.False(moved.AsObject().ContainsKey("pressedOn"), moved.ToJsonString());
        Assert.False(moved.AsObject().ContainsKey("releasedOn"), moved.ToJsonString());
        Assert.Equal(before, await PressCountAsync());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ScrollMovesAScrollContainerDownThenUp()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        JsonNode down = JsonNode.Parse(await _tools.ScrollAsync(ScrollPoint, "down", 3, cancellationToken: cancellation))!;
        (double Vertical, double Horizontal) afterDown = await ReadScrollAsync();
        await _tools.ScrollAsync(ScrollPoint, "up", 1, cancellationToken: cancellation);
        (double Vertical, double Horizontal) afterUp = await ReadScrollAsync();

        AssertHit(down, "scrolledOn", "ScrollContent", "ColorRect");
        Assert.Equal(0, down["heldButtonMask"]!.GetValue<int>());
        Assert.True(afterDown.Vertical > 0, $"three notches down left ScrollBox at {afterDown}");
        Assert.True(afterUp.Vertical > 0 && afterUp.Vertical < afterDown.Vertical, $"one notch up went from {afterDown} to {afterUp}");
        Assert.Equal(0, afterUp.Horizontal);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ScrollViaPanMovesAScrollContainer()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        await _tools.ScrollAsync(ScrollPoint, "right", 2, new ScrollOptions(Via: "pan"), cancellationToken: cancellation);
        JsonNode scroll = await RunAsync(
            "var box: ScrollContainer = scene_tree.root.get_node(\"Main/ScrollBox\")\n\t"
                + "var across: HScrollBar = box.get_h_scroll_bar()\n\t"
                + "return [box.get_v_scroll_bar().value, across.value, across.page]"
        );

        // Two notches, each delivered twice, since Input dispatches every gesture event twice (core/input/input.cpp L995-1003,
        // L1045-1049 in 4.7.2, L1078-1086, L1128-1132 in 4.8); each delivery moves an eighth of the page.
        double expected = 2 * 2 * scroll[2]!.GetValue<double>() / 8;
        Assert.InRange(scroll[1]!.GetValue<double>(), expected - 1, expected + 1);
        Assert.Equal(0, scroll[0]!.GetValue<double>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ScrollViaPanMovesAnItemListInASubViewport()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await RunAsync(
            "var box := SubViewportContainer.new()\n\tbox.name = \"PanPort\"\n\tbox.position = Vector2(300, 20)\n\t"
                + "box.size = Vector2(200, 160)\n\tbox.stretch = true\n\tscene_tree.root.add_child(box)\n\t"
                + "var port := SubViewport.new()\n\tport.name = \"Port\"\n\tbox.add_child(port)\n\t"
                + "var list := ItemList.new()\n\tlist.name = \"Rows\"\n\tlist.size = Vector2(200, 160)\n\t"
                + "for index in 200:\n\t\tlist.add_item(\"Row %d\" % index)\n\tport.add_child(list)\n\t"
                + "await scene_tree.process_frame\n\tawait scene_tree.process_frame\n\treturn true"
        );

        await _tools.ScrollAsync(new InputTarget(null, 350, 80), "down", 1, new ScrollOptions(Via: "pan"), cancellationToken: cancellation);
        JsonNode bar = await RunAsync(
            "var bar: VScrollBar = scene_tree.root.get_node(\"PanPort/Port/Rows\").get_v_scroll_bar()\n\treturn [bar.value, bar.page]"
        );

        // One notch, delivered twice: an eighth of the list's page each.
        double expected = 2 * bar[1]!.GetValue<double>() / 8;
        Assert.True(expected > 0, bar.ToJsonString());
        Assert.InRange(bar[0]!.GetValue<double>(), expected - 0.01, expected + 0.01);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ScrollViaPanMovesAListThatComesUnderThePointByItsOwnPage()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        // A 160 px high ScrollContainer over a 110 px spacer and a 400 px list. Its first two notches move it 40 px each, which
        // brings the list under the point 40 px down; the list accepts no pan, so both then move, the list staying there.
        await RunAsync(
            "var outer := ScrollContainer.new()\n\touter.name = \"PanOuter\"\n\touter.position = Vector2(300, 20)\n\t"
                + "outer.size = Vector2(200, 160)\n\tvar column := VBoxContainer.new()\n\t"
                + "column.add_theme_constant_override(\"separation\", 0)\n\touter.add_child(column)\n\t"
                + "var spacer := ColorRect.new()\n\tspacer.custom_minimum_size = Vector2(150, 110)\n\tcolumn.add_child(spacer)\n\t"
                + "var list := ItemList.new()\n\tlist.name = \"Rows\"\n\tlist.custom_minimum_size = Vector2(150, 400)\n\t"
                + "for index in 200:\n\t\tlist.add_item(\"Row %d\" % index)\n\tcolumn.add_child(list)\n\t"
                + "scene_tree.root.add_child(outer)\n\tscene_tree.set_meta(\"pan_list\", list)\n\t"
                + "await scene_tree.process_frame\n\tawait scene_tree.process_frame\n\treturn true"
        );

        await _tools.ScrollAsync(new InputTarget(null, 370, 60), "down", 5, new ScrollOptions(Via: "pan"), cancellationToken: cancellation);
        JsonNode bar = await RunAsync(
            "var bar: VScrollBar = scene_tree.get_meta(\"pan_list\").get_v_scroll_bar()\n\t"
                + "scene_tree.remove_meta(\"pan_list\")\n\treturn [bar.value, bar.page]"
        );

        // The last three notches, delivered twice each: six steps of an eighth of the list's own page.
        double steps = bar[0]!.GetValue<double>() / (bar[1]!.GetValue<double>() / 8);
        Assert.InRange(steps, 5.99, 6.01);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ScrollLeavesTheHeldButtonsAsTheyWere()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await _tools.MouseButtonAsync(ScrollPoint, "right", "press", cancellationToken: cancellation);

        JsonNode scrolled = JsonNode.Parse(await _tools.ScrollAsync(ScrollPoint, "down", 2, cancellationToken: cancellation))!;
        JsonNode released = JsonNode.Parse(await _tools.MouseButtonAsync(ScrollPoint, "right", "release", cancellationToken: cancellation))!;

        Assert.Equal(2, scrolled["heldButtonMask"]!.GetValue<int>());
        Assert.Equal(0, released["heldButtonMask"]!.GetValue<int>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task SimulateInputWheelAndPanEventsScroll()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        JsonObject wheel = new()
        {
            ["type"] = "mouse_button",
            ["x"] = 590,
            ["y"] = 190,
            ["button"] = "wheel_down",
        };
        JsonObject pan = new()
        {
            ["type"] = "pan_gesture",
            ["x"] = 590,
            ["y"] = 190,
            ["delta_x"] = 2,
        };

        JsonNode wheeled = JsonNode.Parse(await _tools.SimulateInputAsync([wheel], cancellationToken: cancellation))!;
        (double Vertical, double Horizontal) afterWheel = await ReadScrollAsync();
        await _tools.SimulateInputAsync([pan], cancellationToken: cancellation);
        (double Vertical, double Horizontal) afterPan = await ReadScrollAsync();

        Assert.Equal(0, wheeled["heldButtonMask"]!.GetValue<int>());
        Assert.True(afterWheel.Vertical > 0 && afterWheel.Horizontal == 0, $"a wheel_down event left ScrollBox at {afterWheel}");
        Assert.True(afterPan.Horizontal > 0, $"a pan of delta_x 2 left ScrollBox at {afterPan}");
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverShowsTheTooltip()
    {
        // ProbeButton spans (20, 70) to (140, 110) and has tooltip_text "Does nothing yet".
        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(new InputTarget(null, 80, 90), cancellationToken: TestContext.Current.CancellationToken)
        )!;
        bool shownAfter = (await RunAsync(TooltipShownNow)).GetValue<bool>();

        AssertHit(hovered, "hoveredOn", "ProbeButton", "Button");
        Assert.False(hovered.AsObject().ContainsKey("warning"), hovered.ToJsonString());
        Assert.True(hovered["tooltip"] is JsonObject, hovered.ToJsonString());
        JsonNode tooltip = hovered["tooltip"]!;
        Assert.Equal("Does nothing yet", tooltip["text"]!.GetValue<string>());
        (double x, double y) = (tooltip["x"]!.GetValue<double>(), tooltip["y"]!.GetValue<double>());
        (double width, double height) = (tooltip["width"]!.GetValue<double>(), tooltip["height"]!.GetValue<double>());
        JsonNode pointer = hovered["pointer"]!;
        Assert.True(x >= pointer["x"]!.GetValue<double>() && y >= pointer["y"]!.GetValue<double>(), hovered.ToJsonString());
        // The probe's viewport is 640 x 360.
        Assert.True(width > 0 && height > 0 && x + width <= 640 && y + height <= 360, hovered.ToJsonString());
        AssertHit(tooltip, "owner", "ProbeButton", "Button");
        Assert.True(shownAfter, "the TooltipPanel popup is not visible after the hover");
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverReportsAnAncestorsTooltip()
    {
        await AddChipAsync("HBoxContainer", "Row", "PASS");

        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(new InputTarget("Chip"), cancellationToken: TestContext.Current.CancellationToken)
        )!;
        bool shownAfter = (await RunAsync(TooltipShownNow)).GetValue<bool>();

        AssertHit(hovered, "hoveredOn", "Chip/Row", "HBoxContainer");
        Assert.False(hovered.AsObject().ContainsKey("warning"), hovered.ToJsonString());
        Assert.True(hovered["tooltip"] is JsonObject, hovered.ToJsonString());
        JsonNode tooltip = hovered["tooltip"]!;
        Assert.Equal("Reshuffle", tooltip["text"]!.GetValue<string>());
        AssertHit(tooltip, "owner", "Chip", "PanelContainer");
        Assert.True(shownAfter, "the TooltipPanel popup is not visible after the hover");
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverReportsAGameDrawnTooltip()
    {
        await AddGameTooltipAsync("""{"text": "Bribe", "x": 10, "y": 20, "width": 80, "height": 24, "locked": true}""");

        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(new InputTarget("SmallButton"), cancellationToken: TestContext.Current.CancellationToken)
        )!;

        AssertHit(hovered, "hoveredOn", "SmallButton", "Button");
        Assert.False(hovered.AsObject().ContainsKey("warning"), hovered.ToJsonString());
        Assert.True(hovered["tooltip"] is JsonObject, hovered.ToJsonString());
        JsonNode tooltip = hovered["tooltip"]!;
        Assert.Equal("Bribe", tooltip["text"]!.GetValue<string>());
        Assert.Equal(
            (10.0, 20.0, 80.0, 24.0),
            (
                tooltip["x"]!.GetValue<double>(),
                tooltip["y"]!.GetValue<double>(),
                tooltip["width"]!.GetValue<double>(),
                tooltip["height"]!.GetValue<double>()
            )
        );
        AssertGameTooltipOwner(tooltip);
        Assert.True(tooltip["state"]!["locked"]!.GetValue<bool>(), hovered.ToJsonString());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverWaitsForAPendingGameTooltip()
    {
        await AddGameTooltipAsync("""{"text": "Later"}""", pendingReads: 3);

        // The cap, so a slow machine cannot run the four reads out of time.
        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(
                new InputTarget("SmallButton"),
                new HoverOptions(TimeoutMs: 10_000),
                cancellationToken: TestContext.Current.CancellationToken
            )
        )!;

        Assert.False(hovered.AsObject().ContainsKey("warning"), hovered.ToJsonString());
        Assert.Equal("Later", hovered["tooltip"]?["text"]?.GetValue<string>());
        // Read once right after the hover settled, then once a frame: three pending reads, then the showing one.
        Assert.Equal(4, await GameTooltipReadsAsync());
        long[] frames =
        [
            .. (await RunAsync($"return scene_tree.root.get_node(\"{GameTooltipPath}\").frames")).AsArray().Select(frame => frame!.GetValue<long>()),
        ];
        Assert.True(frames.Zip(frames.Skip(1)).All(pair => pair.First < pair.Second), string.Join(", ", frames));
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverSurvivesTheHoveredControlFreedWhileAGameTooltipIsPending()
    {
        // A plain Control at an empty spot of the probe; the fixture frees it on its second read, then answers null.
        await RunAsync(
            "var plain := Control.new()\n\t"
                + "plain.name = \"Plain\"\n\t"
                + "scene_tree.root.get_node(\"Main\").add_child(plain)\n\t"
                + "plain.position = Vector2(160, 300)\n\t"
                + "plain.size = Vector2(100, 40)\n\t"
                + "await scene_tree.process_frame\n\t"
                + "return true"
        );
        await AddGameTooltipAsync("null", pendingReads: 2);
        await RunAsync(
            $"var node: Node = scene_tree.root.get_node(\"{GameTooltipPath}\")\n\t"
                + "node.set(\"free_on_read\", 2)\n\tnode.set(\"free_path\", \"/root/Main/Plain\")\n\treturn true"
        );

        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(new InputTarget("Plain"), cancellationToken: TestContext.Current.CancellationToken)
        )!;

        AssertHit(hovered, "hoveredOn", "Plain", "Control");
        AssertNoHit(hovered, "tooltip");
        Assert.False(hovered.AsObject().ContainsKey("errors"), hovered.ToJsonString());
        Assert.False(hovered.AsObject().ContainsKey("warning"), hovered.ToJsonString());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverSurvivesAGameTooltipNodeThatTriesToFreeItselfInItsStateRead()
    {
        await AddGameTooltipAsync("""{"text": "Gone"}""");
        await RunAsync(
            $"var node: Node = scene_tree.root.get_node(\"{GameTooltipPath}\")\n\t"
                + "node.set(\"free_on_read\", 1)\n\tnode.set(\"free_path\", \"/root/GameTooltip\")\n\treturn true"
        );

        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(new InputTarget("SmallButton"), cancellationToken: TestContext.Current.CancellationToken)
        )!;

        // The state read runs through Object.call, which locks the node: the free is refused and the read warns.
        Assert.Equal(
            $"{GameTooltipPath} is in the mcp_tooltip group but its tooltip cannot be read: _mcp_state raised: "
                + "Object is locked and can't be freed.",
            hovered["warning"]?.GetValue<string>()
        );
        Assert.True(
            (await RunAsync($"return is_instance_valid(scene_tree.root.get_node_or_null(\"{GameTooltipPath}\"))")).GetValue<bool>(),
            hovered.ToJsonString()
        );
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverWarnsAGameTooltipNodeWithNoStateMethod()
    {
        await RunAsync(
            "var bare := Node.new()\n\tbare.name = \"Bare\"\n\tbare.add_to_group(\"mcp_tooltip\")\n\tscene_tree.root.add_child(bare)\n\treturn true"
        );

        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(new InputTarget("SmallButton"), cancellationToken: TestContext.Current.CancellationToken)
        )!;

        AssertNoHit(hovered, "tooltip");
        Assert.Equal(
            "/root/Bare is in the mcp_tooltip group but its tooltip cannot be read: it has no _mcp_state method",
            hovered["warning"]?.GetValue<string>()
        );
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverReportsTheFirstGameTooltipInTreeOrder()
    {
        await AddGameTooltipAsync("""{"text": "Second"}""", name: "SecondTooltip");
        await AddGameTooltipAsync("""{"text": "First"}""", name: "GameTooltip");
        await RunAsync(
            "var root: Node = scene_tree.root\n\t"
                + "var second: Node = root.get_node(\"SecondTooltip\")\n\t"
                + "root.move_child(root.get_node(\"GameTooltip\"), second.get_index())\n\treturn true"
        );

        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(new InputTarget("SmallButton"), cancellationToken: TestContext.Current.CancellationToken)
        )!;

        Assert.Equal("First", hovered["tooltip"]?["text"]?.GetValue<string>());
        AssertGameTooltipOwner(hovered["tooltip"]!);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverNamesTheFirstPendingGameTooltip()
    {
        await AddGameTooltipAsync("""{"pending": true}""", name: "SecondTooltip");
        await AddGameTooltipAsync("""{"pending": true}""", name: "GameTooltip");
        await RunAsync(
            "var root: Node = scene_tree.root\n\t"
                + "var second: Node = root.get_node(\"SecondTooltip\")\n\t"
                + "root.move_child(root.get_node(\"GameTooltip\"), second.get_index())\n\treturn true"
        );

        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(
                new InputTarget("SmallButton"),
                new HoverOptions(TimeoutMs: 300),
                cancellationToken: TestContext.Current.CancellationToken
            )
        )!;

        AssertNoHit(hovered, "tooltip");
        Assert.Equal($"the game tooltip of {GameTooltipPath} was still pending after 300 ms", hovered["warning"]?.GetValue<string>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverWarnsAGameTooltipStillPending()
    {
        await AddGameTooltipAsync("""{"pending": true}""");

        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(
                new InputTarget("SmallButton"),
                new HoverOptions(TimeoutMs: 300),
                cancellationToken: TestContext.Current.CancellationToken
            )
        )!;

        AssertNoHit(hovered, "tooltip");
        Assert.Equal($"the game tooltip of {GameTooltipPath} was still pending after 300 ms", hovered["warning"]?.GetValue<string>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverWaitsAGameTooltipsDueTimeWhenNoTimeoutIsGiven()
    {
        await AddGameTooltipAsync("""{"pending": true, "dueMs": 9500}""");

        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(new InputTarget("SmallButton"), new HoverOptions(), cancellationToken: TestContext.Current.CancellationToken)
        )!;

        AssertNoHit(hovered, "tooltip");
        Assert.Equal($"the game tooltip of {GameTooltipPath} was still pending after 10000 ms", hovered["warning"]?.GetValue<string>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverKeepsAGivenTimeoutOverAGameTooltipsDueTime()
    {
        await AddGameTooltipAsync("""{"pending": true, "dueMs": 9500}""");

        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(
                new InputTarget("SmallButton"),
                new HoverOptions(TimeoutMs: 300),
                cancellationToken: TestContext.Current.CancellationToken
            )
        )!;

        AssertNoHit(hovered, "tooltip");
        Assert.Equal($"the game tooltip of {GameTooltipPath} was still pending after 300 ms", hovered["warning"]?.GetValue<string>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverWarnsAGameTooltipWithABadDueTime()
    {
        await AddGameTooltipAsync("""{"pending": true, "dueMs": -5}""");

        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(
                new InputTarget("SmallButton"),
                new HoverOptions(TimeoutMs: 300),
                cancellationToken: TestContext.Current.CancellationToken
            )
        )!;

        AssertNoHit(hovered, "tooltip");
        Assert.Equal(
            $"{GameTooltipPath} is in the mcp_tooltip group but its pending state's dueMs is not a number of milliseconds from 0 up",
            hovered["warning"]?.GetValue<string>()
        );
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverWaitsForAGameTooltipThatShowsAfterTheDefaultLimit()
    {
        await AddGameTooltipAsync("""{"text": "late"}""");
        await RunAsync($"scene_tree.root.get_node(\"{GameTooltipPath}\").set(\"show_after_ms\", 2500)\n\treturn true");

        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(new InputTarget("SmallButton"), new HoverOptions(), cancellationToken: TestContext.Current.CancellationToken)
        )!;

        Assert.Equal("late", hovered["tooltip"]?["text"]?.GetValue<string>());
        Assert.False(hovered.AsObject().ContainsKey("warning"), hovered.ToJsonString());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverPrefersGodotsTooltipOverTheGames()
    {
        await AddGameTooltipAsync("""{"text": "Game"}""");

        // ProbeButton spans (20, 70) to (140, 110) and has tooltip_text "Does nothing yet".
        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(new InputTarget(null, 80, 90), cancellationToken: TestContext.Current.CancellationToken)
        )!;

        Assert.True(hovered["tooltip"] is JsonObject, hovered.ToJsonString());
        JsonObject tooltip = hovered["tooltip"]!.AsObject();
        Assert.Equal("Does nothing yet", tooltip["text"]!.GetValue<string>());
        Assert.False(tooltip.ContainsKey("state"), hovered.ToJsonString());
        Assert.Equal(0, await GameTooltipReadsAsync());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverWarnsAMalformedGameTooltip()
    {
        await AddGameTooltipAsync("""{"label": "x"}""");

        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(new InputTarget("SmallButton"), cancellationToken: TestContext.Current.CancellationToken)
        )!;

        AssertNoHit(hovered, "tooltip");
        Assert.Equal(
            $"{GameTooltipPath} is in the mcp_tooltip group but its state is not a tooltip: it has neither text nor pending: true",
            hovered["warning"]?.GetValue<string>()
        );
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverAnswersAtOnceWithNoGameTooltipDue()
    {
        await AddGameTooltipAsync("null");

        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(new InputTarget("SmallButton"), cancellationToken: TestContext.Current.CancellationToken)
        )!;

        AssertNoHit(hovered, "tooltip");
        Assert.False(hovered.AsObject().ContainsKey("warning"), hovered.ToJsonString());
        // One read, with no wait after it.
        Assert.Equal(1, await GameTooltipReadsAsync());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverReportsAGameTooltipWithoutARect()
    {
        await AddGameTooltipAsync("""{"text": "NoRect"}""");

        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(new InputTarget("SmallButton"), cancellationToken: TestContext.Current.CancellationToken)
        )!;

        Assert.True(hovered["tooltip"] is JsonObject, hovered.ToJsonString());
        JsonObject tooltip = hovered["tooltip"]!.AsObject();
        Assert.Equal("NoRect", tooltip["text"]!.GetValue<string>());
        AssertGameTooltipOwner(tooltip);
        Assert.Equal("NoRect", tooltip["state"]!["text"]!.GetValue<string>());
        Assert.All(["x", "y", "width", "height"], key => Assert.False(tooltip.ContainsKey(key), hovered.ToJsonString()));
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverWithTooltipOffSkipsTheGameTooltip()
    {
        await AddGameTooltipAsync("""{"text": "Skipped"}""");

        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(
                new InputTarget("SmallButton"),
                new HoverOptions(Tooltip: false),
                cancellationToken: TestContext.Current.CancellationToken
            )
        )!;

        AssertNoHit(hovered, "tooltip");
        Assert.Equal(0, await GameTooltipReadsAsync());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverReportsAPopupMenuItemsTooltip()
    {
        JsonNode centre = await RunAsync(PopupMenuScript);

        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(
                new InputTarget(null, centre["x"]!.GetValue<double>(), centre["y"]!.GetValue<double>()),
                cancellationToken: TestContext.Current.CancellationToken
            )
        )!;

        Assert.True(hovered["hoveredOn"] is JsonObject, hovered.ToJsonString());
        Assert.Equal("PopupMenuItems", hovered["hoveredOn"]!["class"]!.GetValue<string>());
        Assert.False(hovered.AsObject().ContainsKey("warning"), hovered.ToJsonString());
        Assert.True(hovered["tooltip"] is JsonObject, hovered.ToJsonString());
        Assert.Equal("Alpha tip", hovered["tooltip"]!["text"]!.GetValue<string>());
        Assert.True(hovered["tooltip"]!["owner"] is JsonObject, hovered.ToJsonString());
        Assert.Equal("PopupMenuItems", hovered["tooltip"]!["owner"]!["class"]!.GetValue<string>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverReportsAMenuBarMenusTooltip()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        JsonNode point = await RunAsync(MenuBarScript);

        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(
                new InputTarget(null, point["x"]!.GetValue<double>(), point["y"]!.GetValue<double>()),
                cancellationToken: cancellation
            )
        )!;

        try
        {
            AssertHit(hovered, "hoveredOn", "TooltipMenuBar", "MenuBar");
            Assert.True(hovered["tooltip"] is JsonObject, hovered.ToJsonString());
            Assert.Equal("File tip", hovered["tooltip"]!["text"]!.GetValue<string>());
            Assert.True(hovered["tooltip"]!["owner"] is JsonObject, hovered.ToJsonString());
            Assert.Equal("MenuBar", hovered["tooltip"]!["owner"]!["class"]!.GetValue<string>());
        }
        finally
        {
            await RunAsync("scene_tree.root.get_node(\"TooltipMenuBar\").queue_free()\n\treturn true");
        }
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverStopsAtAStopFilterChild()
    {
        await AddChipAsync("Control", "Blocker", "STOP");

        var clock = Stopwatch.StartNew();
        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(new InputTarget("Chip"), cancellationToken: TestContext.Current.CancellationToken)
        )!;
        clock.Stop();

        AssertHit(hovered, "hoveredOn", "Chip/Blocker", "Control");
        AssertNoHit(hovered, "tooltip");
        Assert.False(hovered.AsObject().ContainsKey("warning"), hovered.ToJsonString());
        // Under the probe's 0.5 s tooltip delay: a wait would last until a tooltip showed or 1.5 s ran out.
        Assert.True(clock.ElapsedMilliseconds < 450, $"the hover took {clock.ElapsedMilliseconds} ms");
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverWhilePausedWarnsTheTooltipNeverStarts()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await _tools.FrameControlAsync("pause", cancellationToken: cancellation);
        JsonNode hovered;
        try
        {
            hovered = JsonNode.Parse(await _tools.HoverAsync(new InputTarget("ProbeButton"), cancellationToken: cancellation))!;
        }
        finally
        {
            await _tools.FrameControlAsync("resume", cancellationToken: cancellation);
        }

        AssertHit(hovered, "hoveredOn", "ProbeButton", "Button");
        AssertNoHit(hovered, "tooltip");
        Assert.Equal(
            "the game is paused and /root/Main/ProbeButton cannot process, so its tooltip timer never starts; resume, hover, then pause",
            hovered["warning"]!.GetValue<string>()
        );
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverOverAControlWithoutATooltipAnswersAtOnce()
    {
        var clock = Stopwatch.StartNew();
        JsonNode hovered = JsonNode.Parse(
            await _tools.HoverAsync(new InputTarget("SmallButton"), cancellationToken: TestContext.Current.CancellationToken)
        )!;
        clock.Stop();

        AssertHit(hovered, "hoveredOn", "SmallButton", "Button");
        AssertNoHit(hovered, "tooltip");
        Assert.False(hovered.AsObject().ContainsKey("warning"), hovered.ToJsonString());
        // Under the probe's 0.5 s tooltip delay: a wait would last until a tooltip showed or 1.5 s ran out.
        Assert.True(clock.ElapsedMilliseconds < 450, $"the hover took {clock.ElapsedMilliseconds} ms");
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverOffATooltipSpanWarnsWithTheNearestSpan()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await AddRichLabelAsync("3 × 1.5 + [hint=bonus]2[/hint] = 6.");
        JsonNode onSpan = JsonNode.Parse(
            await _tools.HoverAsync(
                new InputTarget("Log", Item: new InputItem(Index: 0)),
                new HoverOptions(Tooltip: false),
                cancellationToken: cancellation
            )
        )!;
        JsonNode rect = onSpan["aimedAt"]!["item"]!["rect"]!;
        double x = rect["x"]!.GetValue<double>() - 3;
        double y = rect["y"]!.GetValue<double>() + rect["height"]!.GetValue<double>() / 2;

        JsonNode hovered = JsonNode.Parse(await _tools.HoverAsync(new InputTarget(null, x, y), cancellationToken: cancellation))!;

        AssertHit(hovered, "hoveredOn", "Log", "RichTextLabel");
        AssertNoHit(hovered, "tooltip");
        string warning = hovered["warning"]!.GetValue<string>();
        Assert.StartsWith("no tooltip at (", warning, StringComparison.Ordinal);
        Assert.Contains("on /root/Log; its nearest tooltip span is index 0 'bonus' at ", warning, StringComparison.Ordinal);
        Assert.EndsWith(", 3 px away; aim at it with item {index: 0}", warning, StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task HoverOnARichTextLabelWithNoSpansStaysSilent()
    {
        await AddRichLabelAsync("3 × 1.5 + [b]2[/b] = 6.");

        JsonNode hovered = JsonNode.Parse(await _tools.HoverAsync(new InputTarget("Log"), cancellationToken: TestContext.Current.CancellationToken))!;

        AssertHit(hovered, "hoveredOn", "Log", "RichTextLabel");
        AssertNoHit(hovered, "tooltip");
        Assert.False(hovered.AsObject().ContainsKey("warning"), hovered.ToJsonString());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task SimulateActionPressesReleasesAndTapsAnInputMapAction()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        await _tools.SimulateActionAsync("probe_jump", new ActionOptions("press"), cancellationToken: cancellation);
        JsonNode pressed = await RunAsync(ReadJump);
        await _tools.SimulateActionAsync("probe_jump", new ActionOptions("release"), cancellationToken: cancellation);
        JsonNode released = await RunAsync(ReadJump);
        await _tools.SimulateActionAsync("probe_jump", cancellationToken: cancellation);
        JsonNode tapped = await RunAsync(ReadJump);

        Assert.Equal("""[true,1]""", pressed.ToJsonString());
        Assert.Equal("""[false,1]""", released.ToJsonString());
        Assert.Equal("""[false,2]""", tapped.ToJsonString());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task SimulateInputTapsAnActionWithPressedLeftOut()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        await _tools.SimulateInputAsync([new JsonObject { ["type"] = "action", ["action"] = "probe_jump" }], cancellationToken: cancellation);
        JsonNode tapped = await RunAsync(ReadJump);

        Assert.Equal("""[false,1]""", tapped.ToJsonString());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task SimulateActionRefusesAnActionMissingFromTheInputMap()
    {
        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.SimulateActionAsync("probe_fly", cancellationToken: TestContext.Current.CancellationToken)
        );

        Assert.Contains("no input action 'probe_fly' in the project's InputMap", refused.Message, StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AClickInsideAShowingTooltipReportsTheControlBeneath()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        // A motion with no button over ProbeButton ((20, 70) to (140, 110), tooltip_text set) shows its tooltip after
        // gui/timers/tooltip_delay_sec (0.5 s by default), at the pointer plus display/mouse_cursor/tooltip_position_offset.
        await _tools.SimulateInputAsync([Motion(80, 90)], cancellationToken: cancellation);
        JsonNode? tooltip = await RunAsync(AwaitTooltipScript);
        Assert.True(tooltip is JsonObject, "no tooltip showed over ProbeButton, so the click proves nothing");
        double x = tooltip!["x"]!.GetValue<double>() + 3;
        double y = tooltip["y"]!.GetValue<double>() + 3;
        Assert.True(x < 140 && y < 110, $"({x}, {y}), inside the tooltip {tooltip.ToJsonString()}, is not over ProbeButton");

        JsonNode clicked = JsonNode.Parse(await _tools.ClickAsync(new InputTarget(null, x, y), "left", false, cancellationToken: cancellation))!;
        JsonNode again = JsonNode.Parse(await _tools.ClickAsync(new InputTarget(null, x, y), "left", false, cancellationToken: cancellation))!;
        bool tooltipAfter = (await RunAsync(TooltipShownNow)).GetValue<bool>();

        AssertHit(clicked, "pressedOn", "ProbeButton", "Button");
        AssertHit(again, "pressedOn", "ProbeButton", "Button");
        AssertHit(again, "releasedOn", "ProbeButton", "Button");
        Assert.False(clicked.AsObject().ContainsKey("errors"), clicked.ToJsonString());
        Assert.False(again.AsObject().ContainsKey("errors"), again.ToJsonString());
        Assert.False(tooltipAfter, "a tooltip showed again after the clicks");
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task EscapeOverAShowingTooltipKeepsItHidden()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        JsonNode hovered = JsonNode.Parse(await _tools.HoverAsync(new InputTarget(null, 80, 90), cancellationToken: cancellation))!;
        Assert.True(hovered["tooltip"] is JsonObject, $"no tooltip showed over ProbeButton: {hovered.ToJsonString()}");

        await _tools.KeyAsync("Escape", "tap", null, cancellationToken: cancellation);
        bool cameBack = (await RunAsync(TooltipShowsThroughTheDelay)).GetValue<bool>();

        Assert.False(cameBack, "the tooltip Escape cancelled came back while the pointer stayed on ProbeButton");

        // More than 5 px within ProbeButton, which spans (20, 70) to (140, 110): a moved pointer re-arms its tooltip.
        JsonNode moved = JsonNode.Parse(await _tools.HoverAsync(new InputTarget(null, 110, 95), cancellationToken: cancellation))!;
        Assert.True(moved["tooltip"] is JsonObject, $"no tooltip showed after the pointer moved: {moved.ToJsonString()}");
        Assert.Equal("Does nothing yet", moved["tooltip"]!["text"]!.GetValue<string>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AClickOnATooltipOwnerKeepsItsTooltipHidden()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        await _tools.ClickAsync(new InputTarget(null, 80, 90), "left", false, cancellationToken: cancellation);
        bool showed = (await RunAsync(TooltipShowsThroughTheDelay)).GetValue<bool>();

        Assert.False(showed, "a tooltip showed over ProbeButton after the click with the pointer still");
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AGameThatHandlesEscapeKeepsTheTooltip()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await RunAsync(AddEscapeEater);

        try
        {
            JsonNode hovered = JsonNode.Parse(await _tools.HoverAsync(new InputTarget(null, 80, 90), cancellationToken: cancellation))!;
            Assert.True(hovered["tooltip"] is JsonObject, $"no tooltip showed over ProbeButton: {hovered.ToJsonString()}");

            await _tools.KeyAsync("Escape", "tap", null, cancellationToken: cancellation);
            bool kept = (await RunAsync(TooltipShownInFiveFrames)).GetValue<bool>();

            Assert.True(kept, "the bridge hid a tooltip the game's _input kept by handling Escape");
        }
        finally
        {
            await RunAsync(FreeEscapeEater);
        }
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AGameThatHandlesEscapeKeepsATooltipStillPending()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await RunAsync(AddEscapeEater);

        try
        {
            await _tools.HoverAsync(new InputTarget(null, 80, 90), new HoverOptions(Tooltip: false), cancellationToken: cancellation);
            await _tools.KeyAsync("Escape", "tap", null, cancellationToken: cancellation);
            JsonNode? tooltip = await RunAsync(AwaitTooltipThroughTheDelay);

            Assert.True(tooltip is JsonObject, "the bridge dropped a tooltip still pending when the game kept the Escape");
        }
        finally
        {
            await RunAsync(FreeEscapeEater);
        }
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AHugTooltipOverThePointerStaysShown()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await RunAsync(AddHugHost);

        try
        {
            JsonNode hovered = JsonNode.Parse(await _tools.HoverAsync(new InputTarget(null, 300, 300), cancellationToken: cancellation))!;
            JsonNode? tooltip = hovered["tooltip"];
            Assert.True(tooltip is JsonObject, $"no tooltip showed over HugHost: {hovered.ToJsonString()}");
            double x = tooltip!["x"]!.GetValue<double>();
            double y = tooltip["y"]!.GetValue<double>();
            double right = x + tooltip["width"]!.GetValue<double>();
            double bottom = y + tooltip["height"]!.GetValue<double>();

            Assert.True(
                x <= 300 && 300 < right && y <= 300 && 300 < bottom,
                $"the tooltip {tooltip.ToJsonString()} does not cover the pointer, so the test proves nothing"
            );
            bool kept = (await RunAsync(TooltipStaysShownThroughTheDelay)).GetValue<bool>();

            Assert.True(kept, "a tooltip hugging the border over the pointer stopped showing its panel within a tooltip delay");
            // The pointer never entered the tooltip window, so the root's own hover is still the Control beneath it.
            string hoveredOn = (await RunAsync(ReadHoveredInTwoFrames)).GetValue<string>();

            Assert.Equal("HugHost", hoveredOn);
        }
        finally
        {
            await RunAsync(FreeHugHost);
        }
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AClickThenACoverWithATooltipShowsTheCoversTooltip()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await _tools.ClickAsync(new InputTarget(null, 80, 90), "left", false, cancellationToken: cancellation);
        await RunAsync(AddTooltipCover);

        try
        {
            JsonNode? coverTooltip = await RunAsync(AwaitTooltipThroughTheDelay);
            Assert.True(coverTooltip is JsonObject, "no tooltip showed for the cover over ProbeButton");
        }
        finally
        {
            await RunAsync(FreeTooltipCover);
        }
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AClickThenAFreedOwnerLeavesTheNextControlsTooltip()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await _tools.ClickAsync(new InputTarget(null, 80, 90), "left", false, cancellationToken: cancellation);
        await RunAsync(FreeProbeButtonAndAddCover);

        try
        {
            JsonNode? coverTooltip = await RunAsync(AwaitTooltipThroughTheDelay);
            Assert.True(coverTooltip is JsonObject, "no tooltip showed for the Control that took the freed owner's place under the pointer");
        }
        finally
        {
            await RunAsync(FreeTooltipCover);
            await RunAsync(RestoreProbeButton);
        }
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AClickLosesItsPressWhenAPadMovesTheFocusBetweenPressAndRelease()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        JsonNode rect = await FindRectAsync(_tools, "Button", "SmallButton");
        double x = rect["x"]!.GetValue<double>() + (rect["width"]!.GetValue<double>() / 2);
        double y = rect["y"]!.GetValue<double>() + (rect["height"]!.GetValue<double>() / 2);
        int before = await PressCountAsync();

        await _tools.SimulateInputAsync(
            [
                new JsonObject
                {
                    ["type"] = "mouse_button",
                    ["x"] = x,
                    ["y"] = y,
                    ["button"] = "left",
                    ["pressed"] = true,
                },
                new JsonObject
                {
                    ["type"] = "joypad_motion",
                    ["axis"] = "left_y",
                    ["value"] = -1,
                    ["device"] = 0,
                },
                new JsonObject
                {
                    ["type"] = "mouse_button",
                    ["x"] = x,
                    ["y"] = y,
                    ["button"] = "left",
                    ["pressed"] = false,
                },
            ],
            cancellationToken: cancellation
        );

        // 4.7.2's base_button.cpp L193-197: FOCUS_EXIT clears press_attempt, so the release emits no pressed.
        Assert.Equal(before, await PressCountAsync());
        Assert.Equal("TextInput", await FocusOwnerNameAsync());
    }

    // hand_probe.tscn's CardSlot is hidden, and the first of HandProbe's unnamed cards lies over its place: a click aimed at
    // the hidden CardFace's centre would press that card.
    [Fact(Timeout = TestTimeoutMs)]
    public async Task ClickingAHiddenElementIsRefused()
    {
        await AddHandAsync();

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.ClickAsync(
                new InputTarget("/root/HandProbe/ViewerMonsters/CardSlot/CardFace"),
                "left",
                false,
                cancellationToken: TestContext.Current.CancellationToken
            )
        );

        Assert.Contains(
            "/root/HandProbe/ViewerMonsters/CardSlot/CardFace is hidden; get_ui_elements lists the visible Controls, get_scene_tree every node.",
            refused.Message,
            StringComparison.Ordinal
        );
        Assert.Equal("[]", (await HandPressesAsync()).ToJsonString());
    }

    // Covered spans (230, 300) to (310, 350); Cover, a later sibling, spans (250, 310) to (290, 340) over its centre.
    [Fact(Timeout = TestTimeoutMs)]
    public async Task ClickingACoveredElementIsRefusedNamingTheCoverAndPressesNothing()
    {
        await AddHandAsync();

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.ClickAsync(new InputTarget("/root/HandProbe/Covered"), "left", false, cancellationToken: TestContext.Current.CancellationToken)
        );

        const string Expected =
            "the centre of /root/HandProbe/Covered (270, 325) lands on /root/HandProbe/Cover, which covers it "
            + "(target rect 230,300,80,50, hit rect 250,310,40,30); click by {x, y} inside the target's visible part, "
            + "or wait until nothing covers it.";
        Assert.True(refused.Message.EndsWith(Expected, StringComparison.Ordinal), refused.Message);
        Assert.Equal("[]", (await HandPressesAsync()).ToJsonString());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ABareNameTwoNodesHaveIsRefusedListingBoth()
    {
        await AddHandAsync();

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.ClickAsync(new InputTarget("Twin"), "left", false, cancellationToken: TestContext.Current.CancellationToken)
        );

        Assert.Contains(
            "'Twin' names 2 nodes: /root/HandProbe/Left/Twin, /root/HandProbe/Right/Twin; pass the full path.",
            refused.Message,
            StringComparison.Ordinal
        );
        Assert.Equal("[]", (await HandPressesAsync()).ToJsonString());
    }

    // Main is the probe's scene root; Missing is not one of its children.
    [Fact(Timeout = TestTimeoutMs)]
    public async Task AnElementNamingNoNodeIsRefusedNamingTheBaseAndItsChildren()
    {
        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.ClickAsync(new InputTarget("Main/Missing"), "left", false, cancellationToken: TestContext.Current.CancellationToken)
        );

        Assert.Contains(
            "No node 'Main/Missing' in the running game: a path is read from /root, and /root/Main has no child 'Missing' ",
            refused.Message,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "get_ui_elements lists the Controls' paths and names, get_scene_tree every node's.",
            refused.Message,
            StringComparison.Ordinal
        );
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AFullPathClickOnAVisibleCardPressesThatCard()
    {
        await AddHandAsync();
        string card = (await RunAsync("return scene_tree.root.get_node(\"HandProbe\").cards[0]")).GetValue<string>();

        JsonNode clicked = JsonNode.Parse(
            await _tools.ClickAsync(new InputTarget(card), "left", false, cancellationToken: TestContext.Current.CancellationToken)
        )!;

        Assert.Equal(card, clicked["pressedOn"]!["path"]!.GetValue<string>());
        Assert.Equal("PanelContainer", clicked["pressedOn"]!["class"]!.GetValue<string>());
        Assert.Equal(new JsonArray(card[(card.LastIndexOf('/') + 1)..]).ToJsonString(), (await HandPressesAsync()).ToJsonString());
    }

    // PlayLabel ignores the mouse and lies over its Button's centre, so the press goes to Play.
    [Fact(Timeout = TestTimeoutMs)]
    public async Task AClickOnALabelThatIgnoresTheMouseLandsOnItsButton()
    {
        await AddHandAsync();

        JsonNode clicked = JsonNode.Parse(
            await _tools.ClickAsync(
                new InputTarget("/root/HandProbe/Play/PlayLabel"),
                "left",
                false,
                cancellationToken: TestContext.Current.CancellationToken
            )
        )!;

        AssertHit(clicked, "pressedOn", "Play", "Button");
        Assert.Equal("""["Play"]""", (await HandPressesAsync()).ToJsonString());
    }

    // LayerCard spans (10, 230) to (70, 290) on Overlay, a CanvasLayer offset by (560, 0): it shows at (570, 230) to
    // (630, 290), and its rect without the layer's offset would put the click on TextInput.
    [Fact(Timeout = TestTimeoutMs)]
    public async Task AFullPathClickOnACardUnderAnOffsetCanvasLayerPressesIt()
    {
        await AddHandAsync();

        JsonNode clicked = JsonNode.Parse(
            await _tools.ClickAsync(
                new InputTarget("/root/HandProbe/Overlay/LayerCard"),
                "left",
                false,
                cancellationToken: TestContext.Current.CancellationToken
            )
        )!;

        Assert.Equal("/root/HandProbe/Overlay/LayerCard", clicked["pressedOn"]!["path"]!.GetValue<string>());
        Assert.Equal("""["LayerCard"]""", (await HandPressesAsync()).ToJsonString());
    }

    // ClippedCard shows at (570, 60) to (630, 100), wholly outside its clipping parent Tray ((570, 20) to (630, 50)), so the
    // GUI never finds it; with Main ignoring the mouse, no Control at all is under its centre.
    [Fact(Timeout = TestTimeoutMs)]
    public async Task ClickingAnElementWithNoControlUnderItsCentreIsRefusedAsLandingOnNothing()
    {
        await AddHandAsync();
        await RunAsync("scene_tree.root.get_node(\"Main\").mouse_filter = Control.MOUSE_FILTER_IGNORE\n\treturn true");

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.ClickAsync(
                new InputTarget("/root/HandProbe/Tray/ClippedCard"),
                "left",
                false,
                cancellationToken: TestContext.Current.CancellationToken
            )
        );

        const string Expected =
            "the centre of /root/HandProbe/Tray/ClippedCard (600, 80) lands on <nothing>, which covers it (target rect 570,60,60,40); "
            + "click by {x, y} inside the target's visible part, or wait until nothing covers it.";
        Assert.True(refused.Message.EndsWith(Expected, StringComparison.Ordinal), refused.Message);
        Assert.Equal("[]", (await HandPressesAsync()).ToJsonString());
    }

    // Only a drag's start is hit-tested: its end, Covered's centre, lies under Cover.
    [Fact(Timeout = TestTimeoutMs)]
    public async Task ADragWhoseEndIsCoveredStillDrags()
    {
        await AddHandAsync();

        JsonNode dragged = JsonNode.Parse(
            await _tools.DragAsync(
                new InputTarget("/root/HandProbe/DragCard"),
                new InputTarget("/root/HandProbe/Covered"),
                300,
                "left",
                cancellationToken: TestContext.Current.CancellationToken
            )
        )!;

        AssertHit(dragged, "pressedOn", "DragCard", "ColorRect");
        AssertHit(dragged, "releasedOn", "Cover", "ColorRect");
        Assert.True(dragged["guiDragStarted"]!.GetValue<bool>(), dragged.ToJsonString());
    }

    // A hit is {path, class}: the Control's path, which ends with its name, and its engine class.
    private static void AssertHit(JsonNode result, string field, string name, string className)
    {
        JsonNode? hit = result[field];
        Assert.True(hit is JsonObject, $"{field} is not a Control in {result.ToJsonString()}");
        Assert.EndsWith($"/{name}", hit!["path"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(className, hit["class"]!.GetValue<string>());
    }

    private static void AssertNoHit(JsonNode result, string field)
    {
        Assert.True(result.AsObject().ContainsKey(field), $"{field} is missing from {result.ToJsonString()}");
        Assert.Null(result[field]);
    }

    // A test that launches its own game stops it and checks the probe folder is clean, as the shared-session tests do.
    private static async Task StopAndCheckCleanAsync(SessionHarness harness, ProbeProject probe)
    {
        await harness.Sessions.StopAsync(null, TestContext.Current.CancellationToken);
        Assert.Equal(string.Empty, Git.Status(probe.Directory));
    }

    // A run of its own with repickHover false: the bridge does not re-pick the hover every frame.
    private static async Task<RuntimeTools> LaunchWithoutRepickAsync(ProbeProject probe, SessionHarness harness)
    {
        await harness.Sessions.LaunchAsync(
            new LaunchRequest(probe.Directory, null, [], [], true, false, Prepare: true) { RepickHover = false },
            null,
            TestContext.Current.CancellationToken
        );
        return new RuntimeTools(harness.Sessions, TestCSharp.Unused());
    }

    // A run of its own with --headless, whose display server has no mouse: the engine's pointer is the injected one.
    private static async Task<RuntimeTools> LaunchHeadlessAsync(ProbeProject probe, SessionHarness harness)
    {
        await harness.Sessions.LaunchAsync(
            new LaunchRequest(probe.Directory, null, ["--headless"], [], true, false, Prepare: true),
            null,
            TestContext.Current.CancellationToken
        );
        return new RuntimeTools(harness.Sessions, TestCSharp.Unused());
    }

    // The engine's viewport and global pointers equal the tool result's pointer within 3 px, as the contract says.
    private static void AssertEnginePointerFollows(JsonNode result, JsonNode engine, string step)
    {
        JsonNode pointer = result["pointer"]!;
        foreach (string read in new[] { "viewport", "global" })
        {
            JsonNode at = engine[read]!;
            bool xFollows = Math.Abs(at["x"]!.GetValue<double>() - pointer["x"]!.GetValue<double>()) <= 3;
            bool yFollows = Math.Abs(at["y"]!.GetValue<double>() - pointer["y"]!.GetValue<double>()) <= 3;
            Assert.True(
                xFollows && yFollows,
                $"the engine's {read} pointer after the {step} is {at.ToJsonString()}, not the tool's {pointer.ToJsonString()}"
            );
        }
    }

    // A run of its own in a 1000 x 900 window, checked letterboxed: without the bars the letterboxed tests would prove
    // nothing about mapping viewport points to the window.
    private static async Task<RuntimeTools> LaunchLetterboxedAsync(ProbeProject probe, SessionHarness harness)
    {
        await harness.Sessions.LaunchAsync(
            new LaunchRequest(probe.Directory, null, Letterboxed, [], true, false, Prepare: true),
            null,
            TestContext.Current.CancellationToken
        );
        RuntimeTools tools = new(harness.Sessions, TestCSharp.Unused());
        JsonNode window = await RunAsync(
            tools,
            "var t := scene_tree.root.get_screen_transform()\n\tvar s := DisplayServer.window_get_size()\n\t"
                + "return {\"width\": s.x, \"height\": s.y, \"origin\": t.origin, \"screen\": str(t)}"
        );
        Assert.Equal((1000, 900), (window["width"]!.GetValue<int>(), window["height"]!.GetValue<int>()));
        Assert.Equal(0.0, window["origin"]!["x"]!.GetValue<double>());
        Assert.True(window["origin"]!["y"]!.GetValue<double>() > 100, window.ToJsonString());
        return tools;
    }

    private static async Task<(string Text, int Count)> ReadDropAsync(RuntimeTools tools)
    {
        JsonNode drop = await RunAsync(
            tools,
            "var target = scene_tree.root.get_node(\"Main/DropTarget\")\n\treturn [target.get_node(\"DropLabel\").text, target.drop_count]"
        );
        return (drop[0]!.GetValue<string>(), drop[1]!.GetValue<int>());
    }

    private static async Task<JsonNode> FindRectAsync(RuntimeTools tools, string classFilter, string name)
    {
        string json = await tools.GetUiElementsAsync(true, classFilter, cancellationToken: TestContext.Current.CancellationToken);
        return Assert.Single(JsonNode.Parse(json)!["elements"]!.AsArray(), element => element!["name"]!.GetValue<string>() == name)!["rect"]!;
    }

    // Adds hand_probe.tscn under the shared run's root as HandProbe, drawn over Main; InitializeAsync has already reset the run.
    private async Task AddHandAsync() =>
        await RunAsync("var hand: Node = load(\"res://hand_probe.tscn\").instantiate()\n\tscene_tree.root.add_child(hand)\n\treturn true");

    // The names of the Controls HandProbe saw a mouse press reach, in order.
    // Adds under Main a PanelContainer Chip (filter Stop, tooltip "Reshuffle") spanning (160, 300) to (260, 340), an empty
    // spot of the probe, filled by one child of the given class, name and mouse filter with no tooltip of its own.
    private async Task AddChipAsync(string childClass, string childName, string childFilter) =>
        await RunAsync(
            "var chip := PanelContainer.new()\n\t"
                + "chip.name = \"Chip\"\n\t"
                + "chip.mouse_filter = Control.MOUSE_FILTER_STOP\n\t"
                + "chip.tooltip_text = \"Reshuffle\"\n\t"
                + $"var child: Control = {childClass}.new()\n\t"
                + $"child.name = \"{childName}\"\n\t"
                + $"child.mouse_filter = Control.MOUSE_FILTER_{childFilter}\n\t"
                + "chip.add_child(child)\n\t"
                + "scene_tree.root.get_node(\"Main\").add_child(chip)\n\t"
                + "chip.position = Vector2(160, 300)\n\t"
                + "chip.size = Vector2(100, 40)\n\t"
                + "await scene_tree.process_frame\n\t"
                + "return true"
        );

    // Adds under the root a RichTextLabel Log showing bbcode at (300, 200), 300 x 40, drawn over Main.
    private async Task AddRichLabelAsync(string bbcode) =>
        await RunAsync(
            "var label := RichTextLabel.new()\n\t"
                + "label.name = \"Log\"\n\t"
                + "label.bbcode_enabled = true\n\t"
                + $"label.text = \"{bbcode}\"\n\t"
                + "label.position = Vector2(300, 200)\n\t"
                + "label.size = Vector2(300, 40)\n\t"
                + "scene_tree.root.add_child(label)\n\t"
                + "await scene_tree.process_frame\n\t"
                + "await scene_tree.process_frame\n\t"
                + "return true"
        );

    // Adds under the root, after its other children, a game_tooltip.gd node of that name in the mcp_tooltip group, its
    // _mcp_state answering {pending: true} for its first pendingReads reads, then the GDScript value state; the class's
    // reset frees it.
    private async Task AddGameTooltipAsync(string state, int pendingReads = 0, string name = "GameTooltip") =>
        await RunAsync(
            "var node: Node = load(\"res://game_tooltip.gd\").new()\n\t"
                + $"node.name = \"{name}\"\n\t"
                + "node.set(\"tooltip_state\", "
                + state
                + ")\n\t"
                + $"node.set(\"pending_reads\", {pendingReads})\n\t"
                + "scene_tree.root.add_child(node)\n\t"
                + "return true"
        );

    // How many times GameTooltip's _mcp_state was read.
    private async Task<int> GameTooltipReadsAsync() =>
        (await RunAsync($"return scene_tree.root.get_node(\"{GameTooltipPath}\").reads")).GetValue<int>();

    private static void AssertGameTooltipOwner(JsonNode tooltip)
    {
        JsonNode owner = tooltip["owner"]!;
        Assert.Equal((GameTooltipPath, "Node"), (owner["path"]!.GetValue<string>(), owner["class"]!.GetValue<string>()));
    }

    private Task<JsonNode> HandPressesAsync() => RunAsync("return scene_tree.root.get_node(\"HandProbe\").presses");

    private async Task<int> PressCountAsync() => (await RunAsync(ReadSmallButtonPresses)).GetValue<int>();

    private async Task<(double Vertical, double Horizontal)> ReadScrollAsync()
    {
        JsonNode scroll = await RunAsync(ReadScroll);
        return (scroll[0]!.GetValue<double>(), scroll[1]!.GetValue<double>());
    }

    private async Task<string> FocusOwnerNameAsync() => (await RunAsync("return str(scene_tree.root.gui_get_focus_owner().name)")).GetValue<string>();

    private Task<JsonNode> RunAsync(string body) => RunAsync(_tools, body);

    private static async Task<JsonNode> RunAsync(RuntimeTools tools, string body)
    {
        string script = $"extends RefCounted\n\n\nfunc execute(scene_tree: SceneTree) -> Variant:\n\t{body}\n";
        string json = await tools.RunScriptAsync(script, ScriptTimeoutMs, cancellationToken: TestContext.Current.CancellationToken);
        return JsonNode.Parse(json)!["value"]!;
    }

    private static JsonObject Motion(double x, double y) =>
        new()
        {
            ["type"] = "mouse_motion",
            ["x"] = x,
            ["y"] = y,
        };
}
