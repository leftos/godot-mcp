using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;
using GodotMcp.IntegrationTests.Fixtures;
using GodotMcp.Server.Session;
using GodotMcp.Server.Tools;
using GodotMcp.TestSupport;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace GodotMcp.IntegrationTests;

/// <summary>
/// take_screenshot, get_ui_elements and run_script against the InputProbe running in the real Godot: one shared run, reset
/// before each test, except for the test that stops its game.
/// </summary>
public sealed class RuntimeReadTests(SharedProbeSession shared) : IAsyncLifetime, IClassFixture<SharedProbeSession>
{
    // A hang guard: it also covers the class's reset, which can relaunch the game, and each call's own allowances.
    private const int TestTimeoutMs = TestTimeouts.OwnLaunchMs;
    private const int ScriptTimeoutMs = 10_000;

    // The machine's real pads take devices 0-3 (see DEVELOPMENT's footguns), so the injected pad keeps clear of them.
    private const int PadDevice = 7;

    // Adds MotionRecorder under the root: its _input keeps [position.x, position.y, relative.x, relative.y] of every mouse
    // motion carrying the bridge's injected mark (0x6D6370), in seen. The reset frees it with the other root children.
    private const string MotionRecorderScript =
        "var script := GDScript.new()\n\t"
        + "script.source_code = \"extends Node\\n\\nvar seen: Array = []\\n\\n\\nfunc _input(event: InputEvent) -> void:\\n\\t"
        + "if event is InputEventMouseMotion and event.device == 0x6D6370:\\n\\t\\t"
        + "seen.append([event.position.x, event.position.y, event.relative.x, event.relative.y])\\n\"\n\t"
        + "script.reload()\n\t"
        + "var recorder := Node.new()\n\t"
        + "recorder.name = \"MotionRecorder\"\n\t"
        + "recorder.set_script(script)\n\t"
        + "scene_tree.root.add_child(recorder)\n\t"
        + "return true";

    // Opens a PopupPanel of solid magenta at (100, 60) from the root window, 90 x 50 window pixels; returns whether it is
    // embedded and visible.
    private const string MagentaPopupAtWindowOffsetScript =
        "var root := scene_tree.root\n\t"
        + "var style := StyleBoxFlat.new()\n\t"
        + "style.bg_color = Color(1, 0, 1)\n\t"
        + "var popup := PopupPanel.new()\n\t"
        + "popup.add_theme_stylebox_override(\"panel\", style)\n\t"
        + "root.add_child(popup)\n\t"
        + "popup.popup(Rect2i(root.position + Vector2i(100, 60), Vector2i(90, 50)))\n\t"
        + "return {\"embedded\": popup.is_embedded(), \"visible\": popup.visible}";

    // Where the root window and the popup are on the screen, and their sizes, for a failure message.
    private const string WindowPlacesScript =
        "var root := scene_tree.root\n\t"
        + "var popup: Window = root.get_child(root.get_child_count() - 1)\n\t"
        + "return {\"root\": [root.position, root.size], \"popup\": [popup.position, popup.size], "
        + "\"screen\": str(root.get_screen_transform()), \"windowList\": DisplayServer.get_window_list()}";

    // main.tscn's RedSquare: a ColorRect of Color(1, 0, 0) at (400, 40), 120 x 80.
    private static readonly ScreenshotCrop RedSquare = new(400, 40, 120, 80);
    private readonly SharedProbeSession _shared = shared;
    private readonly RuntimeTools _tools = new(shared.Sessions, TestCSharp.Unused());

    public async ValueTask InitializeAsync() => await _shared.ResetAsync(TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task FullScreenshotIsTheViewportSizeShowsTheRedSquareAndStaysOutOfGit()
    {
        // The test stops its game to check the tree after the run, so it has a run of its own.
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        using ProbeProject probe = new();
        await using SessionHarness harness = new();
        RuntimeTools tools = new(harness.Sessions, TestCSharp.Unused());
        await harness.Sessions.LaunchAsync(new LaunchRequest(probe.Directory, null, [], [], true, false, Prepare: true), null, cancellation);

        List<ContentBlock> blocks = [.. await tools.TakeScreenshotAsync("full", null, 960, cancellationToken: cancellation)];
        JsonNode reply = JsonNode.Parse(Text(blocks))!;
        string path = reply["path"]!.GetValue<string>();
        byte[] png = Image(blocks);
        JsonNode viewport = (await RunForResultAsync(tools, "return scene_tree.root.get_visible_rect().size", cancellation))["value"]!;
        JsonNode pixel = (
            await RunForResultAsync(
                tools,
                $"var c := Image.load_from_file(\"{path.Replace('\\', '/')}\").get_pixel(460, 80)\n\treturn [c.r8, c.g8, c.b8]",
                cancellation
            )
        )["value"]!;
        await harness.Sessions.StopAsync(null, cancellation);

        Assert.Equal((viewport["x"]!.GetValue<double>(), viewport["y"]!.GetValue<double>()), PngSize(png));
        Assert.Equal(PngSize(png), (reply["width"]!.GetValue<double>(), reply["height"]!.GetValue<double>()));
        Assert.Equal(File.ReadAllBytes(path), png);
        Assert.Equal([255, 0, 0], pixel.AsArray().Select(channel => channel!.GetValue<int>()));
        Assert.Equal(Path.Combine(probe.Directory, ".godot", "godot-mcp", "screenshots"), Path.GetDirectoryName(path));
        Assert.Equal(string.Empty, Git.Status(probe.Directory));
    }

    [Theory(Timeout = TestTimeouts.OwnLaunchMs)]
    // At the fixture's 640 x 360 base a frame pixel is a viewport unit.
    [InlineData("canvas_items", 640, 360, "100,60,90,50")]
    // canvas_items renders the root at the window's resolution less the letterbox bars, so the screenshot is in window
    // pixels: the popup keeps its size and its offset less the bar, (600 - 562) / 2 = 19 at 1000 x 600 (4.7.2 window.cpp
    // L1372-1412).
    [InlineData("canvas_items", 1280, 720, "100,60,90,50")]
    [InlineData("canvas_items", 1000, 600, "100,41,90,50")]
    // viewport renders the root at its 640 x 360 base and scales it to the window (window.cpp L1414-1423), so the popup
    // shrinks with it: 100 / 1.5625, (60 - 19) / (562 / 360), 90 / 1.5625, 50 / (562 / 360), rounded.
    [InlineData("viewport", 1000, 600, "64,26,58,32")]
    public async Task TakeScreenshotPlacesANonEmbeddedPopupWhereTheWindowShowsIt(string mode, int width, int height, string expected)
    {
        // A quiet run's window sits at (0, 0) on the hidden desktop, so the popup opens where it was asked, at its offset from it.
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        using ProbeProject probe = new();
        string settings = File.ReadAllText(probe.ProjectFile)
            .Replace(
                "[display]",
                $"[display]\nwindow/subwindows/embed_subwindows=false\nwindow/size/window_width_override={width}\n"
                    + $"window/size/window_height_override={height}",
                StringComparison.Ordinal
            )
            .Replace("window/stretch/mode=\"canvas_items\"", $"window/stretch/mode=\"{mode}\"", StringComparison.Ordinal);
        File.WriteAllText(probe.ProjectFile, settings);
        await using SessionHarness harness = new();
        RuntimeTools tools = new(harness.Sessions, TestCSharp.Unused());
        await harness.Sessions.LaunchAsync(new LaunchRequest(probe.Directory, null, [], [], true, false, Prepare: true), null, cancellation);

        JsonNode popup = (await RunForResultAsync(tools, MagentaPopupAtWindowOffsetScript, cancellation))["value"]!;
        List<ContentBlock> blocks = [.. await tools.TakeScreenshotAsync("full", null, 960, cancellationToken: cancellation)];
        string path = JsonNode.Parse(Text(blocks))!["path"]!.GetValue<string>();
        JsonNode found = (await RunForResultAsync(tools, MagentaBoundsScript(path), cancellation))["value"]!;
        JsonNode windows = (await RunForResultAsync(tools, WindowPlacesScript, cancellation))["value"]!;
        await harness.Sessions.StopAsync(null, cancellation);

        Assert.Equal((false, true), (popup["embedded"]!.GetValue<bool>(), popup["visible"]!.GetValue<bool>()));
        Assert.True(found["found"]!.GetValue<bool>(), $"no magenta pixel in the screenshot; the windows: {windows.ToJsonString()}");
        int Read(string key) => (int)found[key]!.GetValue<double>();
        string landed = $"{Read("x")},{Read("y")},{Read("width")},{Read("height")}";
        Assert.True(expected == landed, $"the popup landed at {landed}, expected at {expected}; the windows: {windows.ToJsonString()}");
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task SaveScreenshotWritesTheCaptureToTheNamedFileAndKeepsThePreviewUnderDotGodot()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string folder = Path.Combine(_shared.ProbeDirectory, "docs-shots");
        string named = Path.Combine(folder, "showcase", "probe.png");
        // A preview narrower than the crop, so one is made and must stay beside the capture.
        SaveScreenshotOptions options = new(PreviewMaxWidth: 40);
        try
        {
            List<ContentBlock> blocks =
            [
                .. await _tools.SaveScreenshotAsync("docs-shots/showcase/probe.png", RedSquare, options, cancellationToken: cancellation),
            ];
            JsonNode reply = JsonNode.Parse(Text(blocks))!;
            string capture = reply["capturePath"]!.GetValue<string>();
            string screenshots = Path.Combine(_shared.ProbeDirectory, ".godot", "godot-mcp", "screenshots");

            Assert.Equal(named, reply["path"]!.GetValue<string>());
            Assert.True(File.Exists(named), $"no file at {named}: {reply.ToJsonString()}");
            Assert.Equal(File.ReadAllBytes(capture), File.ReadAllBytes(named));
            Assert.Equal(screenshots, Path.GetDirectoryName(capture));
            Assert.Equal(screenshots, Path.GetDirectoryName(reply["previewPath"]!.GetValue<string>()));
            Assert.Equal(["probe.png"], Directory.EnumerateFiles(Path.GetDirectoryName(named)!).Select(Path.GetFileName));

            // A refused path is refused before the shot, so it leaves no capture behind.
            int captures = Directory.EnumerateFiles(screenshots).Count();
            McpException refused = await Assert.ThrowsAsync<McpException>(() =>
                _tools.SaveScreenshotAsync(".godot/probe.png", RedSquare, options, cancellationToken: cancellation)
            );
            Assert.StartsWith("path .godot/probe.png is under .godot/", refused.Message, StringComparison.Ordinal);
            Assert.Equal(captures, Directory.EnumerateFiles(screenshots).Count());
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task SaveScreenshotWritesAWebpLossyAtAQualityAndLosslessWithoutOne()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string folder = Path.Combine(_shared.ProbeDirectory, "docs-shots");
        string named = Path.Combine(folder, "x.webp");
        try
        {
            List<ContentBlock> blocks =
            [
                .. await _tools.SaveScreenshotAsync("docs-shots/x.webp", RedSquare, new(Quality: 80), cancellationToken: cancellation),
            ];
            JsonNode reply = JsonNode.Parse(Text(blocks))!;
            string capture = reply["capturePath"]!.GetValue<string>();

            Assert.Equal(named, reply["path"]!.GetValue<string>());
            Assert.EndsWith(".png", capture, StringComparison.Ordinal);
            Assert.True(File.Exists(capture), $"no capture at {capture}: {reply.ToJsonString()}");
            byte[] lossy = File.ReadAllBytes(named);
            Assert.Equal("RIFF"u8.ToArray(), lossy[..4]);
            Assert.Equal("WEBP"u8.ToArray(), lossy[8..12]);

            await _tools.SaveScreenshotAsync("docs-shots/x.webp", RedSquare, new(Overwrite: true), cancellationToken: cancellation);

            Assert.Equal("VP8L"u8.ToArray(), File.ReadAllBytes(named)[12..16]);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task TakeScreenshotCopiesTheCaptureToATmpPathAndKeepsItUnderDotGodot()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string tmp = Path.Combine(_shared.ProbeDirectory, ".tmp");
        string named = Path.Combine(tmp, "gmcp-349", "take.png");
        try
        {
            List<ContentBlock> blocks =
            [
                .. await _tools.TakeScreenshotAsync("path_only", RedSquare, path: ".tmp/gmcp-349/take.png", cancellationToken: cancellation),
            ];
            JsonNode reply = JsonNode.Parse(Text(blocks))!;
            string capture = reply["capturePath"]!.GetValue<string>();

            Assert.Equal(named, reply["path"]!.GetValue<string>());
            Assert.Equal(File.ReadAllBytes(capture), File.ReadAllBytes(named));
            Assert.Equal(Path.Combine(_shared.ProbeDirectory, ".godot", "godot-mcp", "screenshots"), Path.GetDirectoryName(capture));

            McpException refused = await Assert.ThrowsAsync<McpException>(() =>
                _tools.TakeScreenshotAsync("path_only", path: "docs-shots/take.png", cancellationToken: cancellation)
            );
            Assert.Equal(
                "path on take_screenshot writes only into the checkout's or the main checkout's .tmp folder; use save_screenshot to "
                    + "write a still elsewhere in the project",
                refused.Message
            );
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AResetUndoesPauseTimeScaleHeldInputAndSceneChanges()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await _tools.FrameControlAsync("pause", cancellationToken: cancellation);
        await _tools.FrameControlAsync("time_scale", scale: 0.5, cancellationToken: cancellation);
        await _tools.KeyAsync("A", "press", cancellationToken: cancellation);
        await _tools.MouseButtonAsync(new InputTarget(X: 600, Y: 330), "left", "press", cancellationToken: cancellation);
        await _tools.GamepadButtonAsync("A", "press", PadDevice, cancellationToken: cancellation);
        await _tools.GamepadAxisAsync("LEFT_X", 0.8, PadDevice, cancellationToken: cancellation);
        await RunAsync(
            "scene_tree.root.add_child(Node.new())\n\tscene_tree.root.get_node(\"Main/ProbeLabel\").text = \"changed\"\n\t"
                + "push_error(\"raised before the reset\")\n\treturn true",
            cancellation
        );
        JsonNode before = await GameStateAsync(cancellation);

        await _shared.ResetAsync(cancellation);
        JsonNode after = await GameStateAsync(cancellation);
        JsonNode errors = JsonNode.Parse(_tools.GetErrors(_shared.ErrorCursor))!;

        Assert.Equal((true, 0.5, true, 1, true), StateFlags(before));
        Assert.True(before["axis"]!.GetValue<double>() > 0.7, before.ToJsonString());
        Assert.Equal((3, "changed"), (before["children"]!.GetValue<int>(), before["label"]!.GetValue<string>()));
        Assert.Equal((false, 1.0, false, 0, false), StateFlags(after));
        Assert.Equal(0.0, after["axis"]!.GetValue<double>());
        Assert.Equal((2, "Probe ready"), (after["children"]!.GetValue<int>(), after["label"]!.GetValue<string>()));
        Assert.Empty(errors["errors"]!.AsArray());
    }

    [Fact(Timeout = TestTimeouts.OwnLaunchMs)]
    public async Task AResetRelaunchesAStoppedGame()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await RunAsync("push_error(\"raised before the stop\")\n\treturn true", cancellation);
        await _shared.Sessions.StopAsync(null, cancellation);
        bool liveAfterStop = _shared.Sessions.List(includeStopped: true).Any(session => session.Live);

        await _shared.ResetAsync(cancellation);
        JsonNode scene = await RunAsync("return scene_tree.current_scene.scene_file_path", cancellation);
        JsonNode errors = JsonNode.Parse(_tools.GetErrors(_shared.ErrorCursor))!;

        Assert.False(liveAfterStop);
        Assert.Contains(_shared.Sessions.List(includeStopped: true), session => session.Live);
        Assert.Equal("res://main.tscn", scene.GetValue<string>());
        Assert.Empty(errors["errors"]!.AsArray());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ARawMouseMotionAfterAResetStartsFromTheOrigin()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await _tools.SimulateInputAsync([RawMotion(300, 200)], cancellationToken: cancellation);

        await _shared.ResetAsync(cancellation);
        await RunAsync(MotionRecorderScript, cancellation);
        await _tools.SimulateInputAsync([RawMotion(200, 120)], cancellationToken: cancellation);
        JsonNode seen = await RunAsync("return scene_tree.root.get_node(\"MotionRecorder\").seen", cancellation);

        double[] motion = [.. Assert.Single(seen.AsArray())!.AsArray().Select(value => value!.GetValue<double>())];
        Assert.Equal((200.0, 120.0), (motion[0], motion[1]));
        Assert.Equal((motion[0], motion[1]), (motion[2], motion[3]));
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task CroppedScreenshotIsTheCropsSize()
    {
        List<ContentBlock> blocks =
        [
            .. await _tools.TakeScreenshotAsync("full", RedSquare, 960, cancellationToken: TestContext.Current.CancellationToken),
        ];

        Assert.Equal((120.0, 80.0), PngSize(Image(blocks)));
        Assert.Null(JsonNode.Parse(Text(blocks))!["warning"]);
    }

    [Theory(Timeout = TestTimeouts.OwnLaunchMs)]
    // canvas_items at twice the fixture's 640 x 360 base: a viewport unit is two frame pixels.
    [InlineData(1280, 720)]
    // 1280 x 900 letterboxes the same 2x content between 90 px bars, which the frame leaves out.
    [InlineData(1280, 900)]
    public async Task ACropAt2xIsTwiceTheCropsSize(int width, int height)
    {
        // The crop is in viewport coordinates, so it keeps the red square at the frame's scale.
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        using ProbeProject probe = new();
        await using SessionHarness harness = new();
        RuntimeTools tools = new(harness.Sessions, TestCSharp.Unused());
        string[] engineArgs = ["--resolution", $"{width}x{height}"];
        await harness.Sessions.LaunchAsync(new LaunchRequest(probe.Directory, null, engineArgs, [], true, false, Prepare: true), null, cancellation);

        List<ContentBlock> blocks = [.. await tools.TakeScreenshotAsync("full", RedSquare, 960, cancellationToken: cancellation)];
        string path = JsonNode.Parse(Text(blocks))!["path"]!.GetValue<string>();
        JsonNode corners = (await RunForResultAsync(tools, CornerColoursScript(path), cancellation))["value"]!;
        await harness.Sessions.StopAsync(null, cancellation);

        Assert.Equal((240.0, 160.0), PngSize(Image(blocks)));
        Assert.All(corners.AsArray(), corner => Assert.Equal([255, 0, 0], corner!.AsArray().Select(channel => channel!.GetValue<int>())));
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AScale2CaptureIsTwiceThePlainOneAndTheNextPlainOneIsBackToItsSize()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        JsonNode plain = await ScaledReplyAsync(null, 1, cancellation);
        JsonNode scaled = await ScaledReplyAsync(null, 2, cancellation);
        JsonNode after = await ScaledReplyAsync(null, 1, cancellation);

        // A screen too small for twice the window clamps it: the capture is then at the size the window reached, and says so.
        if (scaled["warning"] is { } warning)
        {
            Assert.StartsWith("the window could only grow to ", warning.GetValue<string>(), StringComparison.Ordinal);
            Assert.True(Size(scaled).Width > Size(plain).Width, $"the scaled capture is no bigger: {scaled.ToJsonString()}");
        }
        else
        {
            Assert.Equal((Size(plain).Width * 2, Size(plain).Height * 2), Size(scaled));
            Assert.Equal(2.0, scaled["scale"]!.GetValue<double>());
        }

        Assert.Equal(Size(plain), Size(after));
        Assert.Null(plain["scale"]);
        Assert.Equal(plain["window"]?.ToJsonString(), scaled["window"]?.ToJsonString());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ACropAtScale2KeepsTheSameRegionAtTwiceItsSize()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        JsonNode scaled = await ScaledReplyAsync(RedSquare, 2, cancellation);
        string path = scaled["path"]!.GetValue<string>();
        JsonNode corners = await RunAsync(CornerColoursScript(path), cancellation);

        Assert.Null(scaled["warning"]);
        Assert.Equal((240.0, 160.0), Size(scaled));
        Assert.All(corners.AsArray(), corner => Assert.Equal([255, 0, 0], corner!.AsArray().Select(channel => channel!.GetValue<int>())));
    }

    [Theory(Timeout = TestTimeouts.OwnLaunchMs)]
    [InlineData("viewport")]
    [InlineData("disabled")]
    public async Task AScaledCaptureIsRefusedUnderAnyStretchModeButCanvasItems(string mode)
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        using ProbeProject probe = new();
        string settings = File.ReadAllText(probe.ProjectFile)
            .Replace("window/stretch/mode=\"canvas_items\"", $"window/stretch/mode=\"{mode}\"", StringComparison.Ordinal);
        File.WriteAllText(probe.ProjectFile, settings);
        await using SessionHarness harness = new();
        RuntimeTools tools = new(harness.Sessions, TestCSharp.Unused());
        await harness.Sessions.LaunchAsync(new LaunchRequest(probe.Directory, null, [], [], true, false, Prepare: true), null, cancellation);

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            tools.TakeScreenshotAsync("path_only", scale: 2, cancellationToken: cancellation)
        );
        await harness.Sessions.StopAsync(null, cancellation);

        Assert.Contains(
            $"scale needs the project's stretch mode canvas_items (it is {mode}): any other mode re-lays out the game or adds no "
                + "detail; relaunch with --resolution instead",
            refused.Message,
            StringComparison.Ordinal
        );
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task PreviewIsNoWiderThanPreviewMaxWidth()
    {
        List<ContentBlock> blocks =
        [
            .. await _tools.TakeScreenshotAsync("preview", null, 320, cancellationToken: TestContext.Current.CancellationToken),
        ];
        JsonNode reply = JsonNode.Parse(Text(blocks))!;

        Assert.True(PngSize(Image(blocks)).Width <= 320);
        Assert.True(reply["width"]!.GetValue<int>() > 320);
        Assert.True(File.Exists(reply["previewPath"]!.GetValue<string>()));
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task DefaultPreviewIsAtMost480PixelsWide()
    {
        List<ContentBlock> blocks = [.. await _tools.TakeScreenshotAsync(cancellationToken: TestContext.Current.CancellationToken)];
        JsonNode reply = JsonNode.Parse(Text(blocks))!;

        Assert.True(PngSize(Image(blocks)).Width <= 480);
        Assert.True(reply["width"]!.GetValue<int>() > 480);
        Assert.True(File.Exists(reply["path"]!.GetValue<string>()));
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task PathOnlyScreenshotReturnsNoImage()
    {
        List<ContentBlock> blocks =
        [
            .. await _tools.TakeScreenshotAsync("path_only", null, 960, cancellationToken: TestContext.Current.CancellationToken),
        ];

        Assert.IsType<TextContentBlock>(Assert.Single(blocks));
        Assert.True(File.Exists(JsonNode.Parse(Text(blocks))!["path"]!.GetValue<string>()));
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task UiElementsListTheLabelWithItsTextAndViewportRect()
    {
        string json = await _tools.GetUiElementsAsync(true, "Label", cancellationToken: TestContext.Current.CancellationToken);

        JsonArray elements = JsonNode.Parse(json)!["elements"]!.AsArray();
        Assert.All(elements, element => Assert.Equal("Label", element!["class"]!.GetValue<string>()));
        JsonNode label = Assert.Single(elements, element => element!["name"]!.GetValue<string>() == "ProbeLabel")!;
        Assert.Equal("ProbeLabel", label["name"]!.GetValue<string>());
        Assert.Equal("Label", label["class"]!.GetValue<string>());
        Assert.Equal("Probe ready", label["text"]!.GetValue<string>());
        Assert.Equal("/root/Main/ProbeLabel", label["path"]!.GetValue<string>());
        Assert.Equal(20.0, label["rect"]!["x"]!.GetValue<double>());
        Assert.Equal(20.0, label["rect"]!["y"]!.GetValue<double>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task RunScriptReturnsTheRootsChildCount()
    {
        JsonNode count = await RunAsync("return scene_tree.root.get_child_count()", TestContext.Current.CancellationToken);

        // The root holds the bridge autoload and the main scene.
        Assert.Equal(2, count.GetValue<int>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task RunScriptReportsAParseErrorWithGodotsMessage()
    {
        McpException failed = await Assert.ThrowsAsync<McpException>(() => RunAsync("return 1 +", TestContext.Current.CancellationToken));

        Assert.Contains("did not compile", failed.Message, StringComparison.Ordinal);
        Assert.Contains("Parse Error", failed.Message, StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task RunScriptReportsARuntimeErrorWithItsLocation()
    {
        McpException failed = await Assert.ThrowsAsync<McpException>(() =>
            RunAsync("var nothing: Variant = null\n\treturn nothing.foo", TestContext.Current.CancellationToken)
        );

        Assert.Contains("execute returned null and Godot reported errors", failed.Message, StringComparison.Ordinal);
        Assert.Contains("foo", failed.Message, StringComparison.Ordinal);
        // The body's second line, `return nothing.foo`, is line 6 of the script RunAsync wraps it in.
        Assert.True(failed.Message.Contains(":6 in execute", StringComparison.Ordinal), failed.Message);
        // InputProbe is a GDScript project: an invalid access there says nothing of the C# tools.
        Assert.DoesNotContain("cs_get", failed.Message, StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task RunScriptReturnsItsValueAndThePushedErrors()
    {
        JsonNode result = await RunForResultAsync("push_error(\"probe pushed an error\")\n\treturn 7", TestContext.Current.CancellationToken);

        Assert.Equal(7, result["value"]!.GetValue<int>());
        JsonNode error = Assert.Single(result["errors"]!.AsArray())!;
        Assert.Equal("probe pushed an error", error["message"]!.GetValue<string>());
        Assert.Equal(5, error["line"]!.GetValue<int>());
        Assert.Equal("execute", error["function"]!.GetValue<string>());
        Assert.DoesNotContain("variant_utility", error["file"]?.GetValue<string>() ?? string.Empty, StringComparison.Ordinal);
        Assert.EndsWith(":5 in execute", error["stack"]![0]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AnEngineErrorRaisedByAScriptIsLocatedAtTheScript()
    {
        JsonNode result = await RunForResultAsync("scene_tree.root.get_node(\"Missing\")\n\treturn 1", TestContext.Current.CancellationToken);

        JsonNode error = result["errors"]![0]!;
        Assert.StartsWith("gdscript://", error["file"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(5, error["line"]!.GetValue<int>());
        Assert.Contains(".cpp", error["engine"]?.GetValue<string>() ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ANullValueWithAnUnrelatedErrorStillSucceeds()
    {
        JsonNode result = await RunForResultAsync(
            "scene_tree.root.get_node(\"Main\").probe_push_error()\n\treturn null",
            TestContext.Current.CancellationToken
        );

        Assert.True(result.AsObject().ContainsKey("value"));
        Assert.Null(result["value"]);
        JsonNode error = Assert.Single(result["errors"]!.AsArray())!;
        Assert.Equal("probe fixture error", error["message"]!.GetValue<string>());
        Assert.Equal("res://main.gd", error["file"]!.GetValue<string>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AnErrorOnAWorkerThreadReachesTheFeed()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        await RunAsync(
            "var id := WorkerThreadPool.add_task(func() -> void: push_error(\"from a thread\"))\n\t"
                + "WorkerThreadPool.wait_for_task_completion(id)\n\treturn 1",
            cancellation
        );

        // A worker's error may land after the bridge flushed for the reply, so it is looked for in the feed.
        Assert.True(
            await Poll.UntilAsync(
                () => _tools.GetErrors(_shared.ErrorCursor).Contains("from a thread", StringComparison.Ordinal),
                TimeSpan.FromSeconds(1),
                cancellation
            ),
            _tools.GetErrors(_shared.ErrorCursor)
        );
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task GetErrorsReturnsErrorsAndWarningsFromACursor()
    {
        await RunAsync("push_warning(\"probe warning\")\n\tpush_error(\"probe error\")\n\treturn true", TestContext.Current.CancellationToken);
        JsonNode all = JsonNode.Parse(_tools.GetErrors(_shared.ErrorCursor))!;
        long next = all["next"]!.GetValue<long>();
        JsonNode later = JsonNode.Parse(_tools.GetErrors(next))!;

        JsonNode[] entries = [.. all["errors"]!.AsArray().Select(entry => entry!)];
        Assert.True(entries.Length >= 2, all.ToJsonString());
        Assert.Equal(("warning", "probe warning"), (entries[^2]["type"]!.GetValue<string>(), entries[^2]["message"]!.GetValue<string>()));
        Assert.Equal(("error", "probe error"), (entries[^1]["type"]!.GetValue<string>(), entries[^1]["message"]!.GetValue<string>()));
        Assert.Equal(entries[^1]["seq"]!.GetValue<long>(), next);
        Assert.Equal(entries[^2]["seq"]!.GetValue<long>() + 1, next);
        Assert.Empty(later["errors"]!.AsArray());
        Assert.Equal(next, later["next"]!.GetValue<long>());
        Assert.Equal(0, all["dropped"]!.GetValue<long>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task RunScriptTimeoutStopsTheScript()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        string counting =
            "extends RefCounted\n\n\nfunc execute(scene_tree: SceneTree) -> Variant:\n\tEngine.time_scale = 2.0\n\t"
            + "scene_tree.root.set_meta(\"stop_probe\", 0)\n\twhile true:\n\t\tawait scene_tree.process_frame\n\t\t"
            + "scene_tree.root.set_meta(\"stop_probe\", scene_tree.root.get_meta(\"stop_probe\") + 1)\n\treturn null\n";

        McpException stopped = await Assert.ThrowsAsync<McpException>(() => _tools.RunScriptAsync(counting, 1000, cancellationToken: cancellation));
        JsonNode after = await RunAsync(
            "var first: int = scene_tree.root.get_meta(\"stop_probe\")\n\tfor frame in 5:\n\t\tawait scene_tree.process_frame\n\t"
                + "var last: int = scene_tree.root.get_meta(\"stop_probe\")\n\tscene_tree.root.remove_meta(\"stop_probe\")\n\t"
                + "return [first, last, Engine.time_scale]",
            cancellation
        );

        Assert.StartsWith(
            "run_script timed out after 1 s and was stopped: its coroutine will not resume; restored Engine.time_scale to 1",
            stopped.Message,
            StringComparison.Ordinal
        );
        Assert.EndsWith("; a script that needs longer can raise timeoutMs.", stopped.Message, StringComparison.Ordinal);
        Assert.True(after[0]!.GetValue<int>() > 0, after.ToJsonString());
        Assert.Equal(after[0]!.GetValue<int>(), after[1]!.GetValue<int>());
        Assert.Equal(1.0, after[2]!.GetValue<double>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task CallMethodTimeoutSaysTheMethodKeepsRunning()
    {
        // Adds Holder under the root: its hold() speeds time up and then waits an hour. The reset frees it with the other
        // root children.
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await RunAsync(
            "var script := GDScript.new()\n\t"
                + "script.source_code = \"extends Node\\n\\n\\nfunc hold() -> bool:\\n\\tEngine.time_scale = 2.0\\n\\t"
                + "await get_tree().create_timer(3600.0).timeout\\n\\treturn true\\n\"\n\t"
                + "script.reload()\n\tvar holder := Node.new()\n\tholder.name = \"Holder\"\n\tholder.set_script(script)\n\t"
                + "scene_tree.root.add_child(holder)\n\treturn true",
            cancellation
        );

        McpException forgotten = await Assert.ThrowsAsync<McpException>(() =>
            _tools.CallMethodAsync("/root/Holder", "hold", options: new CallOptions(1000), cancellationToken: cancellation)
        );
        JsonNode timeScale = await RunAsync("return Engine.time_scale", cancellation);

        Assert.StartsWith(
            "call_method timed out after 1 s; it was no longer awaited: the method keeps running on its node; restored Engine.time_scale to 1",
            forgotten.Message,
            StringComparison.Ordinal
        );
        Assert.EndsWith(
            "; restart_project stops it; a method that needs longer can raise options.timeoutMs.",
            forgotten.Message,
            StringComparison.Ordinal
        );
        Assert.Equal(1.0, timeScale.GetValue<double>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ASecondCallOnASessionIsRefusedWhileTheFirstRuns()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await RunAsync(GateNodeScript, cancellation);
        GodotSession session = _shared.Sessions.Resolve(null);

        Task<string> held = _tools.CallMethodAsync("/root/Gate655", "hold", options: new CallOptions(60000), cancellationToken: cancellation);
        await WaitForLaneAsync(session, cancellation);

        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.CallMethodAsync("/root/Gate655", "get_name", cancellationToken: cancellation)
        );
        Assert.StartsWith($"session '{session.Name}' is running call_method /root/Gate655.hold() for ", refused.Message, StringComparison.Ordinal);
        Assert.EndsWith(" s; send this call after it returns, or chain both as steps of one batch_drive.", refused.Message, StringComparison.Ordinal);

        // A plain wait runs no game code through a call, so it is not refused while the lane is held.
        string met = await _tools.WaitForAsync(new WaitCondition(Frames: 1), null, (MethodCall?)null, null, cancellation);
        Assert.True(JsonNode.Parse(met)!["met"]!.GetValue<bool>(), met);

        await ReleaseGateAsync(cancellation);
        Assert.True(JsonNode.Parse(await held)!["value"]!.GetValue<bool>());
        string after = await _tools.CallMethodAsync("/root/Gate655", "get_name", cancellationToken: cancellation);
        Assert.Equal("Gate655", JsonNode.Parse(after)!["value"]!.GetValue<string>());
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task AWaitForWithACallHoldsTheLane()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await RunAsync(GateNodeScript, cancellation);
        GodotSession session = _shared.Sessions.Resolve(null);

        Task<IEnumerable<ContentBlock>> waiting = _tools.WaitForAsync(
            new WaitCondition(Expression: "root.get_node(\"Gate655\").released"),
            60000,
            new WaitOptions(Call: new MethodCall(Node: "/root/Gate655", Method: "get_name")),
            cancellationToken: cancellation
        );
        await WaitForLaneAsync(session, cancellation);

        Assert.Equal("wait_for with call /root/Gate655.get_name()", session.CallLane.Holder);
        McpException refused = await Assert.ThrowsAsync<McpException>(() =>
            _tools.CallMethodAsync("/root/Gate655", "get_name", cancellationToken: cancellation)
        );
        Assert.StartsWith(
            $"session '{session.Name}' is running wait_for with call /root/Gate655.get_name() for ",
            refused.Message,
            StringComparison.Ordinal
        );

        await ReleaseGateAsync(cancellation);
        await waiting;
        string after = await _tools.CallMethodAsync("/root/Gate655", "get_name", cancellationToken: cancellation);
        Assert.Equal("Gate655", JsonNode.Parse(after)!["value"]!.GetValue<string>());
    }

    // Adds Gate655 under the root: hold() awaits a frame until released is set, and get_name is a plain call. The reset frees it
    // with the other root children.
    private const string GateNodeScript =
        "var script := GDScript.new()\n\t"
        + "script.source_code = \"extends Node\\n\\nvar released := false\\n\\n\\nfunc hold() -> bool:\\n\\twhile not released:\\n\\t\\t"
        + "await get_tree().process_frame\\n\\treturn true\\n\"\n\t"
        + "script.reload()\n\t"
        + "var gate := Node.new()\n\t"
        + "gate.name = \"Gate655\"\n\t"
        + "gate.set_script(script)\n\t"
        + "scene_tree.root.add_child(gate)\n\t"
        + "return true";

    // Waits until a call holds the session's lane; the test's timeout is the hang guard.
    private static async Task WaitForLaneAsync(GodotSession session, CancellationToken cancellation)
    {
        while (session.CallLane.Holder is null)
        {
            await Task.Delay(20, cancellation);
        }
    }

    private Task<string> ReleaseGateAsync(CancellationToken cancellation) =>
        _tools.SetPropertyAsync("/root/Gate655", "released", JsonSerializer.SerializeToElement(true), cancellationToken: cancellation);

    private async Task<JsonNode> RunAsync(string body, CancellationToken cancellation) =>
        (await RunForResultAsync(_tools, body, cancellation))["value"]!;

    private Task<JsonNode> RunForResultAsync(string body, CancellationToken cancellation) => RunForResultAsync(_tools, body, cancellation);

    private static async Task<JsonNode> RunForResultAsync(RuntimeTools tools, string body, CancellationToken cancellation)
    {
        string script = $"extends RefCounted\n\n\nfunc execute(scene_tree: SceneTree) -> Variant:\n\t{body}\n";
        string json = await tools.RunScriptAsync(script, ScriptTimeoutMs, cancellationToken: cancellation);
        return JsonNode.Parse(json)!;
    }

    // What the reset test sets and the reset undoes; the pad is PadDevice.
    private Task<JsonNode> GameStateAsync(CancellationToken cancellation) =>
        RunAsync(
            "var root := scene_tree.root\n\treturn {\"paused\": scene_tree.paused, \"timeScale\": Engine.time_scale, "
                + "\"key\": Input.is_key_pressed(KEY_A), \"mouse\": Input.get_mouse_button_mask(), "
                + $"\"pad\": Input.is_joy_button_pressed({PadDevice}, JOY_BUTTON_A), \"axis\": Input.get_joy_axis({PadDevice}, JOY_AXIS_LEFT_X), "
                + "\"children\": root.get_child_count(), \"label\": root.get_node(\"Main/ProbeLabel\").text}",
            cancellation
        );

    private static (bool Paused, double TimeScale, bool Key, int Mouse, bool Pad) StateFlags(JsonNode state) =>
        (
            state["paused"]!.GetValue<bool>(),
            state["timeScale"]!.GetValue<double>(),
            state["key"]!.GetValue<bool>(),
            state["mouse"]!.GetValue<int>(),
            state["pad"]!.GetValue<bool>()
        );

    private static JsonObject RawMotion(double x, double y) =>
        new()
        {
            ["type"] = "mouse_motion",
            ["x"] = x,
            ["y"] = y,
        };

    // The bounds of the pure magenta pixels in the PNG at path: {found, width, height}.
    // The colour of each corner pixel of the PNG at path, as [r8, g8, b8]: top-left, top-right, bottom-left, bottom-right.
    private static string CornerColoursScript(string path) =>
        $"var image := Image.load_from_file(\"{path.Replace('\\', '/')}\")\n\t"
        + "var last := Vector2i(image.get_width() - 1, image.get_height() - 1)\n\t"
        + "var found := []\n\t"
        + "for corner: Vector2i in [Vector2i.ZERO, Vector2i(last.x, 0), Vector2i(0, last.y), last]:\n\t\t"
        + "var c := image.get_pixel(corner.x, corner.y)\n\t\t"
        + "found.append([c.r8, c.g8, c.b8])\n\t"
        + "return found";

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ACropOfARealScreenshotReturnsItsPixels()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        JsonNode shot = JsonNode.Parse(Text(await _tools.TakeScreenshotAsync("path_only", null, cancellationToken: cancellation)))!;
        string capture = shot["path"]!.GetValue<string>();

        List<ContentBlock> blocks = [.. ScreenshotCropTool.CropScreenshot(_shared.ProbeDirectory, capture, new CropRect(0, 0, 8, 8), 2)];
        JsonNode crop = JsonNode.Parse(Text(blocks))!;
        string written = crop["path"]!.GetValue<string>();

        Assert.Equal((16.0, 16.0), Size(crop));
        Assert.Equal((16.0, 16.0), PngSize(Image(blocks)));
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(capture)!, Path.GetFileName(written))), written);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ACropWithAPathWritesItThereWithTheReturnedPixels()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        JsonNode shot = JsonNode.Parse(Text(await _tools.TakeScreenshotAsync("path_only", null, cancellationToken: cancellation)))!;
        string capture = shot["path"]!.GetValue<string>();
        string folder = Path.Combine(_shared.ProbeDirectory, ".tmp", $"crop-{Guid.NewGuid():N}");
        string named = Path.Combine(folder, "crop.png");
        try
        {
            List<ContentBlock> blocks =
            [
                .. ScreenshotCropTool.CropScreenshot(
                    _shared.ProbeDirectory,
                    capture,
                    new CropRect(0, 0, 8, 8),
                    2,
                    new CropOptions(Path: $".tmp/{Path.GetFileName(folder)}/crop.png")
                ),
            ];
            JsonNode crop = JsonNode.Parse(Text(blocks))!;
            byte[] png = Image(blocks);

            Assert.Equal(named, crop["path"]!.GetValue<string>());
            Assert.Equal(png, File.ReadAllBytes(named));
            Assert.Equal((16.0, 16.0), PngSize(png));
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    private static string MagentaBoundsScript(string path) =>
        $"var image := Image.load_from_file(\"{path.Replace('\\', '/')}\")\n\t"
        + "var low := Vector2i(image.get_width(), image.get_height())\n\t"
        + "var high := Vector2i(-1, -1)\n\t"
        + "for y in image.get_height():\n\t\t"
        + "for x in image.get_width():\n\t\t\t"
        + "var c := image.get_pixel(x, y)\n\t\t\t"
        + "if c.r8 == 255 and c.g8 == 0 and c.b8 == 255:\n\t\t\t\t"
        + "low = low.min(Vector2i(x, y))\n\t\t\t\t"
        + "high = high.max(Vector2i(x, y))\n\t"
        + "return {\"found\": high.x >= 0, \"x\": low.x, \"y\": low.y, \"width\": high.x - low.x + 1, \"height\": high.y - low.y + 1}";

    private async Task<JsonNode> ScaledReplyAsync(ScreenshotCrop? crop, double scale, CancellationToken cancellation) =>
        JsonNode.Parse(Text(await _tools.TakeScreenshotAsync("path_only", crop, scale: scale, cancellationToken: cancellation)))!;

    private static (double Width, double Height) Size(JsonNode reply) => (reply["width"]!.GetValue<double>(), reply["height"]!.GetValue<double>());

    private static string Text(IEnumerable<ContentBlock> blocks) => string.Concat(blocks.OfType<TextContentBlock>().Select(block => block.Text));

    private static byte[] Image(IEnumerable<ContentBlock> blocks)
    {
        ImageContentBlock image = Assert.Single(blocks.OfType<ImageContentBlock>());
        Assert.Equal("image/png", image.MimeType);
        return image.DecodedData.ToArray();
    }

    // A PNG's IHDR chunk follows the 8-byte signature and the chunk's length and type: width, then height, big-endian.
    private static (double Width, double Height) PngSize(byte[] png) =>
        (BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));
}
