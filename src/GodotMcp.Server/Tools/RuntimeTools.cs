using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using GodotMcp.Server.CSharp;
using GodotMcp.Server.Session;
using GodotMcp.Server.Wire;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace GodotMcp.Server.Tools;

/// <summary>
/// The running game through its bridge: screenshots, the Control tree, scripts run inside it and the session's errors here,
/// input in RuntimeTools.Input.cs. Every call's result carries the errors the game raised while the call ran: the bridge
/// sends them ahead of its reply, so they are in the session's feed once the reply is.
/// </summary>
[McpServerToolType]
internal sealed partial class RuntimeTools(SessionRegistry sessions, CSharpBridge csharp)
{
    internal const int MaxErrorsLimit = ErrorFeed.Capacity;
    internal const int MaxPageSize = 500;
    internal const int MaxValueLength = 20000;
    internal const string SaveScreenshotToolName = "save_screenshot";
    internal const string TakeScreenshotToolName = "take_screenshot";
    internal const string WaitForToolName = "wait_for";
    internal const string TmpPathDescription =
        "A PNG to copy the capture to, ending in .png: relative (a path whose first folder is .tmp resolves against the "
        + "project's git checkout, any other against the project folder), res:// or absolute, in the checkout's .tmp folder or "
        + "the main checkout's .tmp folder only, checked as save_screenshot checks its path (a res:// path stays in the project, "
        + "so it fits only a project inside a .tmp folder; missing folders are created; never through a link that leads out of "
        + "a .tmp folder).";
    private const string StillTmpPathDescription =
        "A file to copy the still to, ending in .png or .webp (the ending picks the format): relative (a path whose first folder "
        + "is .tmp resolves against the project's git checkout, any other against the project folder), res:// or absolute, in the "
        + "checkout's .tmp folder or the main checkout's .tmp folder only, checked as save_screenshot checks its path (a res:// "
        + "path stays in the project, so it fits only a project inside a .tmp folder; missing folders are created; never through "
        + "a link that leads out of a .tmp folder).";
    internal const string QualityDescription =
        "For a path ending in .webp: the quality of a lossy WebP, 0 to 100 (80 is a common choice); left out, the WebP is "
        + "lossless. Refused with any other path.";
    internal const string ResponseModeDescription =
        "path_only: the path and size only; preview: also the image, scaled down to previewMaxWidth when wider "
        + "(the scaled copy is saved beside the full one); full: also the full-resolution image.";
    internal const string PreviewMaxWidthDescription = "The widest the preview image may be, in pixels; 480 by default.";

    /// <summary>How the bridge's answer to a run_script it stopped at its timeout begins.</summary>
    private const string ScriptStoppedAnswer = "stopped: ";

    /// <summary>How the bridge's answer to a call_method it stopped awaiting at its timeout begins.</summary>
    private const string CallForgottenAnswer = "no longer awaited: ";
    private const double MaxScreenshotScale = 4;
    private const string RecordingScaleRefusal = "scale is refused while the run records: the resize would be in the clip";
    private static readonly TimeSpan ScreenshotTimeout = TimeSpan.FromSeconds(10);

    // The game encodes the PNG, the WebP and the preview one after another on its main thread: seconds each for a large capture, and a
    // scale above 1 makes the capture large.
    private static readonly TimeSpan LongScreenshotTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan UiElementsTimeout = TimeSpan.FromSeconds(10);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    [McpServerTool(Name = "take_screenshot", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description(
        "Captures the running game's next drawn frame and saves it as a PNG under the project's .godot/godot-mcp/screenshots/ "
            + "(which git ignores). Returns the file's absolute path and size, plus an image unless responseMode is path_only: by "
            + "default a preview at most 480 px wide, saved beside the full-size PNG, whose path is always returned. The result "
            + "adds window and viewport, the game window's and the root viewport's size as {width, height}, and a warning when "
            + "the capture is not the window's size (letterbox bars under stretch aspect keep; never for a crop or a scale above "
            + "1), since coordinates read off the capture are then the capture's. A game "
            + "that animates draws a different frame each time, so for a before/after pair pause it with frame_control first, "
            + "take both shots, then resume it. path also copies the still to a file in the checkout's or the main checkout's .tmp "
            + "folder, a PNG or a WebP as its ending, .png or .webp, says (options.quality makes the WebP lossy), checked as "
            + "save_screenshot checks its path; the result's path is then that file and capturePath the PNG under "
            + ".godot/godot-mcp/screenshots/, beside which any preview stays. The preview and images are PNG."
    )]
    public async Task<IEnumerable<ContentBlock>> TakeScreenshotAsync(
        [Description(ResponseModeDescription)] string responseMode = "preview",
        [Description(
            "A rectangle to keep, in viewport coordinates (the ones get_ui_elements and hover report and the input tools take), "
                + "mapped to the screenshot's pixels: in a window stretched to twice the project's size the PNG is twice the "
                + "rectangle's size. Any part outside the viewport is dropped."
        )]
            ScreenshotCrop? crop = null,
        [Description(PreviewMaxWidthDescription)] int previewMaxWidth = 480,
        [Description(
            "1 to 4, 1 by default: above 1, the game's window grows to that many times its size for this one capture, so the "
                + "PNG has that many times the pixels of the same frame and a crop selects the same rectangle at that scale. The "
                + "window visibly resizes for a moment and the game gets two size_changed events, one as it grows and one as it "
                + "is restored. Refused unless the project's stretch mode is canvas_items, the window is windowed (not "
                + "maximized or fullscreen) and the run does not record. The result then adds scale, the scale reached, and a "
                + "warning when the screen let the window grow less than asked."
        )]
            double scale = 1,
        [Description(StillTmpPathDescription)] string? path = null,
        [Description(
            "{overwrite, quality}: overwrite replaces an existing file at path (without it, saving over an existing file is "
                + "refused); quality, 0 to 100, writes a .webp path's WebP lossy."
        )]
            TakeScreenshotOptions? options = null,
        [Description(ProjectTools.SessionDescription)] string? session = null,
        CancellationToken cancellationToken = default
    )
    {
        ScreenshotMode mode = ParseMode(responseMode);
        JsonObject parameters = AddScale(BuildScreenshotParameters(mode, crop, previewMaxWidth), scale);
        GodotSession target = Find(session);
        if (scale > 1 && IsRecordingRealtime(target))
        {
            throw new McpException(RecordingScaleRefusal);
        }

        AddWebp(parameters, path, options?.Quality);
        bool overwrite = options?.Overwrite is true;
        string extension = path is null ? ScreenshotTarget.Extension : ScreenshotTarget.StillExtension(path);
        OutputTarget? destination = TmpDestination(path, extension, overwrite, TakeScreenshotToolName, session);
        return await ScreenshotAsync(
            target,
            TakeScreenshotToolName,
            new ScreenshotRequest(mode, parameters),
            TakeScreenshotFields(scale, StillCopy(destination, overwrite)),
            cancellationToken
        );
    }

    /// <summary>
    /// take_screenshot's copy of the still to <paramref name="destination"/>, the PNG capture or the WebP the bridge's reply
    /// names; null without a destination.
    /// </summary>
    private static Action<JsonObject, JsonNode?>? StillCopy(OutputTarget? destination, bool overwrite) =>
        TmpCopy(destination, overwrite, TakeScreenshotToolName) is { } copy
            ? (files, reply) => copy(files, StillSource(files, reply, destination!.Requested))
            : null;

    /// <summary>
    /// The file to copy to <paramref name="requested"/>: for a .webp ending the WebP the bridge's reply names, else the
    /// capture <paramref name="files"/>' path names.
    /// </summary>
    /// <exception cref="McpException">A .webp is asked for and the reply names none.</exception>
    internal static string StillSource(JsonObject files, JsonNode? reply, string requested)
    {
        if (ScreenshotTarget.StillExtension(requested) != ScreenshotTarget.WebpExtension)
        {
            return files["path"]!.GetValue<string>();
        }

        string webp =
            (reply is JsonObject result ? HandshakeExpectation.ReadString(result, "webpPath") : null)
            ?? throw new McpException(
                $"The bridge's screenshot reply names no WebP file: {reply?.ToJsonString() ?? "null"}. "
                    + "Restart the game so it loads this server's bridge."
            );
        return Path.GetFullPath(webp);
    }

    /// <summary>
    /// parameters with the bridge's webp request added for a path ending in .webp, lossy at <paramref name="quality"/> when
    /// given; checked before anything is captured.
    /// </summary>
    /// <exception cref="McpException">
    /// The quality is not 0 to 100, or is given without a .webp path, or the path ends in neither .png nor .webp.
    /// </exception>
    internal static JsonObject AddWebp(JsonObject parameters, string? path, int? quality)
    {
        if (quality is < 0 or > 100)
        {
            throw new McpException($"options.quality must be 0 to 100; got {quality}.");
        }

        if (path is not null && ScreenshotTarget.StillExtension(path) == ScreenshotTarget.WebpExtension)
        {
            parameters["webp"] = quality is { } value ? new JsonObject { ["quality"] = value } : [];
            return parameters;
        }

        return quality is null ? parameters : throw new McpException("options.quality applies to a path ending in .webp only");
    }

    /// <summary>
    /// take_screenshot's additions to its result: a scaled capture's scale fields, then the copy to path; null for neither.
    /// </summary>
    internal static Action<JsonObject, JsonNode?>? TakeScreenshotFields(double scale, Action<JsonObject, JsonNode?>? copy)
    {
        if (scale <= 1)
        {
            return copy;
        }

        return (text, reply) =>
        {
            CopyScaleFields(text, reply);
            copy?.Invoke(text, reply);
        };
    }

    /// <summary>parameters with take_screenshot's scale added when it is above 1, the bridge's default.</summary>
    /// <exception cref="McpException">The scale is not 1 to 4.</exception>
    internal static JsonObject AddScale(JsonObject parameters, double scale)
    {
        if (!(scale >= 1 && scale <= MaxScreenshotScale))
        {
            throw new McpException($"scale must be 1 to 4; got {scale.ToString(CultureInfo.InvariantCulture)}.");
        }

        if (scale > 1)
        {
            parameters["scale"] = scale;
        }

        return parameters;
    }

    /// <summary>Whether the session's real-time recording is running, which a scaled capture's resize would show in.</summary>
    private static bool IsRecordingRealtime(GodotSession target) =>
        target.RecordingState is { Mode: RealtimeRecording.Mode, Clips: null, Error: null };

    /// <summary>A scaled capture's scale reached and its warning, copied from the bridge's reply into the result.</summary>
    private static void CopyScaleFields(JsonObject text, JsonNode? reply)
    {
        foreach (string field in (string[])["scale", "warning"])
        {
            if (reply?[field] is { } value)
            {
                text[field] = value.DeepClone();
            }
        }
    }

    [McpServerTool(Name = SaveScreenshotToolName, ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description(
        "Captures the running game's next drawn frame as take_screenshot does and writes it straight to path in one call, a PNG "
            + "or a WebP as the path's ending, .png or .webp, says (options.quality makes the WebP lossy); "
            + "take_screenshot writes only under .godot/ and, given a path, into a .tmp folder. path is relative (a path whose first folder "
            + "is .tmp resolves against the project's git checkout, any other against the project folder), res:// or absolute and "
            + "must end in .png or .webp. It may lie in the project; in the git checkout holding it, as a whole tree when the checkout "
            + "tracks the project's project.godot, else only in its .tmp folder; or in the main checkout's .tmp folder when that "
            + "checkout is a git worktree. Never inside a .git folder or under a .godot folder outside a .tmp; a res:// path stays "
            + "in the project; links on the way are followed and their targets held to the same places. Missing folders are "
            + "created, and an existing file is refused unless options.overwrite is true; the path is checked before the shot is "
            + "taken and again before the write. Returns take_screenshot's result (window, viewport and any letterbox warning "
            + "included) with path the named file and capturePath the "
            + "PNG under .godot/godot-mcp/screenshots/, beside which any preview stays, plus a PNG image unless "
            + "options.responseMode is path_only."
    )]
    public async Task<IEnumerable<ContentBlock>> SaveScreenshotAsync(
        [Description(
            "The .png or .webp file to write, the ending picking the format: relative (a path whose first folder is .tmp resolves "
                + "against the project's git checkout, any other against the project folder), res:// or absolute; in the project, its "
                + "git checkout (the whole tree when the checkout tracks the project, else its .tmp folder) or the main checkout's "
                + ".tmp folder; never in .git or under a .godot outside a .tmp."
        )]
            string path,
        [Description("A rectangle to keep, in viewport coordinates, as take_screenshot takes it.")] ScreenshotCrop? crop = null,
        [Description(
            "{overwrite, responseMode, previewMaxWidth, quality}: responseMode and previewMaxWidth as take_screenshot takes them; "
                + "quality, 0 to 100, writes a .webp path's WebP lossy."
        )]
            SaveScreenshotOptions? options = null,
        [Description(ProjectTools.SessionDescription)] string? session = null,
        CancellationToken cancellationToken = default
    )
    {
        SaveScreenshotOptions settings = options ?? new SaveScreenshotOptions();
        ScreenshotMode mode = ParseMode(settings.ResponseMode);
        JsonObject parameters = AddWebp(BuildScreenshotParameters(mode, crop, settings.PreviewMaxWidth), path, settings.Quality);
        GodotSession target = Find(session);
        string extension = ScreenshotTarget.StillExtension(path);
        OutputTarget destination = ScreenshotTarget.Resolve(target.ProjectDir, path, extension, settings.Overwrite, target.Logger);
        return await ScreenshotAsync(
            target,
            SaveScreenshotToolName,
            new ScreenshotRequest(mode, parameters),
            (text, reply) =>
                CopyCapture(
                    text,
                    destination.FullPath,
                    StillSource(text, reply, destination.Requested),
                    still => ScreenshotTarget.Save(still, destination, settings.Overwrite)
                ),
            cancellationToken
        );
    }

    /// <summary>
    /// How long a screenshot with <paramref name="parameters"/> waits for the bridge: longer when it asks for a WebP or a scale above 1.
    /// </summary>
    internal static TimeSpan ScreenshotTimeoutFor(JsonObject parameters) =>
        parameters.ContainsKey("webp") || ScaleOf(parameters) > 1 ? LongScreenshotTimeout : ScreenshotTimeout;

    /// <summary>take_screenshot's bridge call for <paramref name="tool"/>, shaped by <see cref="CaptureAsync"/>.</summary>
    private static Task<IEnumerable<ContentBlock>> ScreenshotAsync(
        GodotSession target,
        string tool,
        ScreenshotRequest request,
        Action<JsonObject, JsonNode?>? addFields,
        CancellationToken cancellationToken
    )
    {
        BridgeCall call = new(tool, "screenshot", request.Parameters, ScreenshotTimeoutFor(request.Parameters));
        return CaptureAsync(target, call, request.Mode, addFields, cancellationToken);
    }

    /// <summary>
    /// Copies <paramref name="source"/> with <paramref name="save"/>; <paramref name="destination"/> becomes the path, and
    /// capturePath keeps the capture <paramref name="files"/>' path named.
    /// </summary>
    internal static void CopyCapture(JsonObject files, string destination, string source, Action<string> save)
    {
        string capture = files["path"]!.GetValue<string>();
        save(source);
        files["path"] = destination;
        files["capturePath"] = capture;
    }

    /// <summary>
    /// The .tmp file <paramref name="path"/> names for <paramref name="tool"/> in the session's project, checked before
    /// anything is captured; null without a path.
    /// </summary>
    /// <exception cref="McpException">
    /// No session, or the path is refused as
    /// <see cref="ScreenshotTarget.ResolveInTmp"/> refuses it.
    /// </exception>
    private OutputTarget? TmpDestination(string? path, string extension, bool overwrite, string tool, string? session)
    {
        if (path is null)
        {
            return null;
        }

        GodotSession target = Find(session);
        return ScreenshotTarget.ResolveInTmp(OutputPlaces.Find(target.ProjectDir, target.Logger), path, extension, overwrite, tool);
    }

    /// <summary>The copy of a capture to <paramref name="destination"/>, held to the .tmp folders again at the write; null without one.</summary>
    private static Action<JsonObject, string>? TmpCopy(OutputTarget? destination, bool overwrite, string tool) =>
        destination is null
            ? null
            : (files, source) =>
                CopyCapture(files, destination.FullPath, source, still => ScreenshotTarget.SaveInTmp(still, destination, overwrite, tool));

    /// <summary>
    /// <see cref="TmpCopy"/> for a call whose result stands without the copy: a copy that fails leaves path naming the
    /// capture and adds a warning, rather than failing a call whose wait already met.
    /// </summary>
    internal static Action<JsonObject>? KeptCopy(OutputTarget? destination, bool overwrite, string tool)
    {
        if (TmpCopy(destination, overwrite, tool) is not { } copy)
        {
            return null;
        }

        return files =>
        {
            string capture = files["path"]!.GetValue<string>();
            try
            {
                copy(files, capture);
            }
            catch (McpException e)
            {
                files["warning"] =
                    $"the still could not be copied to {destination!.Requested}: {ScreenshotTarget.ReasonOf(e)}; it is kept at {capture}";
            }
        };
    }

    /// <summary>
    /// Sends a screenshot-shaped bridge call and shapes its reply as take_screenshot does: a text block with the saved files'
    /// paths and sizes, what <paramref name="addFields"/> adds or changes from the reply, and the errors the game raised
    /// meanwhile, then the image <paramref name="mode"/> asks for.
    /// </summary>
    /// <exception cref="McpException">The call failed, or the reply names no file, or the image cannot be read.</exception>
    internal static async Task<IEnumerable<ContentBlock>> CaptureAsync(
        GodotSession target,
        BridgeCall call,
        ScreenshotMode mode,
        Action<JsonObject, JsonNode?>? addFields,
        CancellationToken cancellationToken
    )
    {
        BridgeResult result = await CallWithErrorsAsync(target, call, cancellationToken);
        ScreenshotFiles files = ReadScreenshotFiles(result.Reply);
        JsonObject text = JsonSerializer.SerializeToNode(files, Json)!.AsObject();
        addFields?.Invoke(text, result.Reply);
        AddWarning(text, LetterboxWarning(files, IsCropped(call.Parameters), ScaleOf(call.Parameters)));
        List<ContentBlock> blocks = [new TextContentBlock { Text = ErrorReport.AddTo(text, result.Errors).ToJsonString() }];
        string? imagePath = mode switch
        {
            ScreenshotMode.Preview => files.PreviewPath ?? files.Path,
            ScreenshotMode.Full => files.Path,
            _ => null,
        };
        if (imagePath is not null)
        {
            blocks.Add(ImageContentBlock.FromBytes(await ReadImageAsync(imagePath, cancellationToken), "image/png"));
        }

        return blocks;
    }

    [McpServerTool(Name = "get_ui_elements", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description(
        "Lists the running game's Controls, depth first: path, name, class, rect ({x, y, width, height} in root-viewport "
            + "coordinates, carried out of SubViewports and embedded windows like the input tools' aim, its centre where a "
            + "click on it lands), visible, and where they apply text, the text shown, which a text target matches (a "
            + "Button's, Label's or LinkButton's translated text, a LineEdit's text or its placeholder while empty, a "
            + "RichTextLabel's without BBCode), disabled "
            + "(buttons) and tooltip. Returns one page, {elements, total, offset}, plus next, the offset of the following page, "
            + "while more remain."
    )]
    public async Task<string> GetUiElementsAsync(
        [Description("Skip every Control that is not visible in the tree, and everything under it.")] bool visibleOnly = true,
        [Description("Only Controls of this engine class or a subclass of it, e.g. BaseButton.")] string? filter = null,
        [Description("How many Controls of the list to skip: 0, or the next of the previous page.")] int offset = 0,
        [Description("How many Controls to return, 1 to 500.")] int limit = 100,
        [Description(ProjectTools.SessionDescription)] string? session = null,
        CancellationToken cancellationToken = default
    )
    {
        CheckPage(offset, limit);
        JsonObject parameters = new() { ["visibleOnly"] = visibleOnly, ["classFilter"] = filter ?? string.Empty };
        BridgeCall call = new("get_ui_elements", "ui_elements", parameters, UiElementsTimeout);
        BridgeResult result = await CallWithErrorsAsync(Find(session), call, cancellationToken);
        return ErrorReport.AddTo(PageElements(result.Reply, offset, limit), result.Errors).ToJsonString();
    }

    /// <exception cref="McpException">The offset is negative, or the limit is outside 1 to <see cref="MaxPageSize"/>.</exception>
    internal static void CheckPage(int offset, int limit)
    {
        if (offset < 0)
        {
            throw new McpException($"offset must be 0 or more; got {offset}.");
        }

        if (limit is < 1 or > MaxPageSize)
        {
            throw new McpException($"limit must be 1 to {MaxPageSize}; got {limit}.");
        }
    }

    /// <summary>
    /// The bridge's element list cut to <paramref name="limit"/> elements from <paramref name="offset"/>:
    /// <c>{elements, total, offset}</c>, plus <c>next</c> while elements remain after the page.
    /// </summary>
    internal static JsonObject PageElements(JsonNode? reply, int offset, int limit) => PageList(reply, "elements", offset, limit);

    /// <summary>
    /// The bridge's list under <paramref name="key"/> cut to <paramref name="limit"/> items from <paramref name="offset"/>:
    /// <c>{key, total, offset}</c>, plus <c>next</c> while items remain after the page.
    /// </summary>
    internal static JsonObject PageList(JsonNode? reply, string key, int offset, int limit)
    {
        JsonArray all = reply?[key] as JsonArray ?? [];
        JsonArray page = [.. all.Skip(offset).Take(limit).Select(element => element?.DeepClone())];
        JsonObject result = new()
        {
            [key] = page,
            ["total"] = all.Count,
            ["offset"] = offset,
        };
        if (offset + page.Count < all.Count)
        {
            result["next"] = offset + page.Count;
        }

        return result;
    }

    [McpServerTool(Name = "run_script", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description(
        "Runs GDScript inside the running game. The script must `extends RefCounted` and define "
            + "`func execute(scene_tree: SceneTree) -> Variant`, which may await. Returns {value}, execute's value as JSON: "
            + "Vector2/3 as {x, y[, z]}, Color as {r, g, b, a}, Rect2 as {x, y, width, height}, a Node as its path, another "
            + "Object as {class, string}, Dictionaries and Arrays recursively. A value whose JSON is longer than 20000 characters "
            + "comes back as {valuePreview, valueLength}: its first 20000 characters and its length. Errors raised while it ran "
            + "come back in errors, each with its file, line and stack. The call fails, with those errors, on a compile error, "
            + "or when execute returns null and an error is located in the script itself (its file, or its most recent frame, is "
            + "gdscript://…): a runtime error ends execute with null. A null value with errors located elsewhere (a game "
            + "script execute called, another thread) still succeeds. Past timeoutMs the script is stopped and the call fails: "
            + "execute's coroutine never resumes, and Engine.time_scale and SceneTree.paused go back to their values at the "
            + "call's start; a coroutine it awaited on another object, such as a node's own method, keeps running. In a C# "
            + "project, read C# members with cs_get, cs_call or run_csharp: GDScript cannot reach a member Godot does not marshal."
    )]
    public async Task<string> RunScriptAsync(
        [Description("The GDScript source.")] string script,
        [Description("How long to wait for execute to return, in milliseconds, load-adjusted; past it the script is stopped.")] int timeoutMs = 30000,
        [Description(ProjectTools.SessionDescription)] string? session = null,
        CancellationToken cancellationToken = default
    )
    {
        if (string.IsNullOrWhiteSpace(script))
        {
            throw new McpException(
                "script is empty. Pass GDScript that extends RefCounted and defines func execute(scene_tree: SceneTree) -> Variant."
            );
        }

        if (timeoutMs < 1)
        {
            throw new McpException($"timeoutMs must be at least 1; got {timeoutMs}.");
        }

        GodotSession target = Find(session);
        using IDisposable lane = EnterCallLane(target, "run_script");
        long mark = target.Errors.Mark();
        JsonNode? reply = await RunScriptOnBridgeAsync(target, script, TimeSpan.FromMilliseconds(timeoutMs), mark, cancellationToken);
        IReadOnlyList<ErrorEntry> errors = target.Errors.ErrorsSince(mark);
        JsonNode? value = reply?["value"];
        if (value is null && errors.Any(error => error.IsInSourceScript))
        {
            // GDScript has no exceptions: a runtime error ends execute with null, and the error itself arrives through the feed.
            // An error located elsewhere (a game script execute called, another thread) does not say execute failed.
            bool isCSharpProject = PrepScan.FindCsproj(target.ProjectDir).Kind != CsprojKind.None;
            string? hint = ErrorReport.CSharpHint(errors, isCSharpProject);
            string suffix = hint is null ? string.Empty : $"\n{hint}";
            throw new McpException(
                $"run_script failed: execute returned null and Godot reported errors while it ran:\n{ErrorReport.Summarise(errors)}{suffix}"
            );
        }

        return ErrorReport.AddTo(ShapeScriptValue(value), errors).ToJsonString();
    }

    /// <summary>
    /// <c>{value}</c>, or <c>{valuePreview, valueLength}</c> when the value's JSON is longer than <see cref="MaxValueLength"/>
    /// characters: its first <see cref="MaxValueLength"/> characters and its whole length.
    /// </summary>
    internal static JsonObject ShapeScriptValue(JsonNode? value) =>
        ValuePreview(value, MaxValueLength) ?? new JsonObject { ["value"] = value?.DeepClone() };

    /// <summary>
    /// <c>{valuePreview, valueLength}</c> when the value's JSON is longer than <paramref name="maxLength"/> characters: its first
    /// <paramref name="maxLength"/> characters and its whole length; null when it fits.
    /// </summary>
    internal static JsonObject? ValuePreview(JsonNode? value, int maxLength)
    {
        string json = value?.ToJsonString() ?? "null";
        return json.Length <= maxLength ? null : new JsonObject { ["valuePreview"] = json[..maxLength], ["valueLength"] = json.Length };
    }

    [McpServerTool(Name = "get_errors", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description(
        "The errors and warnings a session's game has logged (engine errors, script errors, push_error, push_warning), "
            + "oldest first: {errors: [{seq, type, message, file, line, function, stack}], next, dropped}. seq numbers them "
            + "from 1 for the session. Pass since = the next of the previous call to read only what came after it; 0 reads "
            + "from the oldest kept. The server keeps the last 500; dropped counts those lost. Other tools' results already "
            + "carry the errors (not warnings) raised while they ran."
    )]
    public string GetErrors(
        [Description("Return entries with a seq greater than this: 0, or the next of an earlier call.")] long since = 0,
        [Description("How many entries to return at most, 1 to 500.")] int limit = 50,
        [Description(ProjectTools.SessionDescription)] string? session = null
    )
    {
        if (since < 0)
        {
            throw new McpException($"since must be 0 or more; got {since}.");
        }

        if (limit is < 1 or > MaxErrorsLimit)
        {
            throw new McpException($"limit must be 1 to {MaxErrorsLimit}; got {limit}.");
        }

        ErrorFeed feed = Find(session).Errors;
        IReadOnlyList<ErrorEntry> entries = feed.Since(since, limit);
        JsonObject result = new()
        {
            ["errors"] = new JsonArray([.. entries.Select(entry => ErrorReport.Describe(entry, withType: true))]),
            ["next"] = entries.Count > 0 ? entries[^1].Seq : since,
            ["dropped"] = feed.Dropped,
        };
        return result.ToJsonString();
    }

    private static async Task<JsonNode?> RunScriptOnBridgeAsync(
        GodotSession target,
        string script,
        TimeSpan timeout,
        long mark,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await CallStoppableAsync(target, "run_script", new JsonObject { ["source"] = script }, timeout, cancellationToken);
        }
        catch (McpException e) when (e.InnerException is InvalidOperationException refused)
        {
            IReadOnlyList<ErrorEntry> errors = target.Errors.ErrorsSince(mark);
            string detail =
                errors.Count == 0
                    ? "\nGodot reported no error for it; check get_errors and get_debug_output."
                    : $"\nGodot reported:\n{ErrorReport.Summarise(errors)}";
            throw new McpException(e.Message + detail, refused);
        }
    }

    /// <summary>Sends one request and collects the errors the game raised from just before it until its reply.</summary>
    internal static async Task<BridgeResult> CallWithErrorsAsync(GodotSession target, BridgeCall call, CancellationToken cancellationToken)
    {
        long mark = target.Errors.Mark();
        JsonNode? reply = await CallBridgeAsync(target, call, cancellationToken);
        return new BridgeResult(reply, target.Errors.ErrorsSince(mark));
    }

    /// <summary>The session a tool addresses, resolved once its own arguments have been checked.</summary>
    /// <param name="session">The session's name; null for the only live one.</param>
    /// <param name="allowProcess">Whether a process session may answer; only the output wait admits one.</param>
    private GodotSession Find(string? session, bool allowProcess = false)
    {
        try
        {
            return sessions.Resolve(session, allowProcess);
        }
        catch (SessionException e)
        {
            throw new McpException(e.Message, e);
        }
    }

    /// <summary>
    /// Sends a run_script or call_method (the bridge command is the tool's name), which the bridge stops, or stops awaiting, once
    /// <paramref name="timeout"/> passes in load-adjusted time: the timeout is the request's release, and the server waits
    /// <see cref="WaitReplyAllowance"/> more for the bridge's answer to the cancel. That answer fails the tool as
    /// <see cref="StoppedMessage"/> says; a game that answers nothing, not even the cancel, is described as any other timeout,
    /// by <paramref name="timeout"/>.
    /// </summary>
    internal static async Task<JsonNode?> CallStoppableAsync(
        GodotSession target,
        string tool,
        JsonObject parameters,
        TimeSpan timeout,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await SendMappedAsync(
                target,
                tool,
                timeout,
                () => target.SendAsync(tool, parameters, timeout + WaitReplyAllowance, cancellationToken, timeout),
                cancellationToken
            );
        }
        catch (McpException e)
            when (e.InnerException is InvalidOperationException refused && StoppedMessage(tool, timeout, refused.Message) is { } stopped)
        {
            // The inner exception is the mapped one, not the bridge's refusal, so run_script's catch for refusals lets it pass.
            throw new McpException(stopped, e);
        }
    }

    /// <summary>
    /// The error of a run_script or call_method the bridge stopped at its timeout: <c>run_script timed out after &lt;n&gt; s and was
    /// </c> (<c>call_method timed out after &lt;n&gt; s; it was </c>) and the bridge's answer, then the tool's hint; null when
    /// <paramref name="refusal"/>, the bridge's refusal as <see cref="BridgeConnection"/> words it, is not a stop.
    /// </summary>
    internal static string? StoppedMessage(string tool, TimeSpan timeout, string refusal)
    {
        string refusedPrefix = $"The bridge refused '{tool}': ";
        if (!refusal.StartsWith(refusedPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        string answer = refusal[refusedPrefix.Length..].TrimEnd('.');
        string seconds = LoadDeadline.Seconds(timeout);
        return tool switch
        {
            "run_script" when answer.StartsWith(ScriptStoppedAnswer, StringComparison.Ordinal) =>
                $"run_script timed out after {seconds} s and was {answer}; a script that needs longer can raise timeoutMs.",
            "call_method" when answer.StartsWith(CallForgottenAnswer, StringComparison.Ordinal) =>
                $"call_method timed out after {seconds} s; it was {answer}; a method that needs longer can raise options.timeoutMs.",
            _ => null,
        };
    }

    private static async Task<JsonNode?> CallBridgeAsync(GodotSession target, BridgeCall call, CancellationToken cancellationToken)
    {
        (string tool, string command, JsonObject parameters, TimeSpan timeout, TimeSpan? release) = call;
        return await SendMappedAsync(
            target,
            tool,
            timeout,
            () =>
                target.SendCappedAsync(
                    command,
                    parameters,
                    timeout,
                    release is { } after ? new Release(after, call.WallCap) : null,
                    cancellationToken
                ),
            cancellationToken
        );
    }

    /// <summary>
    /// Awaits one send and maps what it throws the way every runtime tool reports it: a session error as itself, a timeout as
    /// the hang probe's report with the tool's hint, a refusal or a helper error as <c>&lt;tool&gt; failed: …</c>, and a broken
    /// connection as a crash notice. The helper's own sends go through here too, so a C# tool fails like a bridge tool.
    /// </summary>
    private static async Task<T> SendMappedAsync<T>(
        GodotSession target,
        string tool,
        TimeSpan timeout,
        Func<Task<T>> send,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await send();
        }
        catch (SessionException e)
        {
            throw new McpException(e.Message, e);
        }
        catch (TimeoutException e)
        {
            throw await DescribeTimeoutAsync(target, tool, timeout, e, cancellationToken);
        }
        catch (InvalidOperationException e)
        {
            throw new McpException($"{tool} failed: {e.Message}", e);
        }
        catch (IOException e)
        {
            throw new McpException(
                $"The connection to the game ended during {tool}: {e.Message} Check get_debug_output; the game may have crashed.",
                e
            );
        }
    }

    /// <summary>Probes a game whose reply timed out, logs what the probe found, and says whether its main thread is running or stuck.</summary>
    private static async Task<McpException> DescribeTimeoutAsync(
        GodotSession target,
        string tool,
        TimeSpan timeout,
        TimeoutException timedOut,
        CancellationToken cancellationToken
    )
    {
        HangReport report = await HangProbe.RunAsync(target, cancellationToken);
        LoadDeadline? deadline = (timedOut as LoadTimeoutException)?.Deadline;
        string load =
            $"{LoadDeadline.Seconds(deadline?.Wall ?? timeout)} s of wall time, the machine free "
            + $"{LoadDeadline.Percent(deadline?.MeanFree ?? 1)}% on average";
        Log.RequestTimedOut(target.Logger, tool, target.Name, load, report.Outcome, report.ProcessState);
        string hint = tool switch
        {
            "run_script" => "; a script that needs longer can raise timeoutMs",
            "call_method" => "; a method that needs longer can raise options.timeoutMs",
            CsCallToolName or RunCSharpToolName or CallGameToolToolName =>
                "; a Task that needs longer can raise options.timeoutMs, the first C# call loads the helper into the game, "
                    + "and restart_project clears a stuck one",
            CsMembersToolName or CsGetToolName or CsSetToolName or ListGameToolsToolName =>
                "; the first C# call loads the helper into the game, and restart_project clears a stuck one",
            "frame_control" => "; a step waits for drawn frames, so a minimized window stalls it",
            _ => string.Empty,
        };
        return new McpException(report.Describe(tool, timeout, hint, deadline), timedOut);
    }

    /// <exception cref="McpException">The mode is not path_only, preview or full.</exception>
    internal static ScreenshotMode ParseMode(string responseMode) =>
        responseMode switch
        {
            "path_only" => ScreenshotMode.PathOnly,
            "preview" => ScreenshotMode.Preview,
            "full" => ScreenshotMode.Full,
            _ => throw new McpException($"responseMode '{responseMode}' is not one of path_only, preview, full."),
        };

    /// <summary>The bridge's screenshot parameters: the crop when given, and previewMaxWidth for a preview.</summary>
    /// <exception cref="McpException">The crop is empty, or a preview's previewMaxWidth is under 1.</exception>
    internal static JsonObject BuildScreenshotParameters(ScreenshotMode mode, ScreenshotCrop? crop, int previewMaxWidth)
    {
        JsonObject parameters = [];
        if (crop is not null)
        {
            if (crop.Width < 1 || crop.Height < 1)
            {
                throw new McpException($"A crop needs a width and a height of at least 1 pixel; got {crop.Width}x{crop.Height}.");
            }

            parameters["crop"] = new JsonObject
            {
                ["x"] = crop.X,
                ["y"] = crop.Y,
                ["width"] = crop.Width,
                ["height"] = crop.Height,
            };
        }

        if (mode == ScreenshotMode.Preview)
        {
            parameters["previewMaxWidth"] =
                previewMaxWidth >= 1 ? previewMaxWidth : throw new McpException($"previewMaxWidth must be at least 1; got {previewMaxWidth}.");
        }

        return parameters;
    }

    private static ScreenshotFiles ReadScreenshotFiles(JsonNode? reply)
    {
        string? path =
            (reply is JsonObject result ? HandshakeExpectation.ReadString(result, "path") : null)
            ?? throw new McpException($"The bridge's screenshot reply names no file: {reply?.ToJsonString() ?? "null"}. Check get_debug_output.");
        string? previewPath = HandshakeExpectation.ReadString(reply!.AsObject(), "previewPath");
        return new ScreenshotFiles(
            Path.GetFullPath(path),
            ReadInt(reply["width"]) ?? 0,
            ReadInt(reply["height"]) ?? 0,
            previewPath is null ? null : Path.GetFullPath(previewPath),
            ReadInt(reply["previewWidth"]),
            ReadInt(reply["previewHeight"]),
            ReadSize(reply["window"]),
            ReadSize(reply["viewport"])
        );
    }

    /// <summary>A reply's {width, height}; null when it is not an object with both.</summary>
    internal static CaptureSize? ReadSize(JsonNode? node) =>
        node is JsonObject size && ReadInt(size["width"]) is { } width && ReadInt(size["height"]) is { } height
            ? new CaptureSize(width, height)
            : null;

    /// <summary>Whether a capture's bridge parameters ask for a crop.</summary>
    internal static bool IsCropped(JsonObject parameters) => parameters["crop"] is not null;

    /// <summary>A screenshot call's capture scale, 1 when its parameters name none (the bridge's default).</summary>
    private static double ScaleOf(JsonObject parameters) => parameters["scale"] is JsonValue value && value.TryGetValue(out double scale) ? scale : 1;

    /// <summary>
    /// capture with <paramref name="warning"/> added to its warning, after any warning it already has, joined by "; ";
    /// unchanged when there is none to add.
    /// </summary>
    internal static void AddWarning(JsonObject capture, string? warning)
    {
        if (warning is null)
        {
            return;
        }

        capture["warning"] = capture["warning"] is JsonValue earlier && earlier.TryGetValue(out string? text) ? $"{text}; {warning}" : warning;
    }

    /// <summary>
    /// A capture's letterbox warning, <see cref="PreviewTools.DescribeLetterbox"/> of its size and its window's; null when the reply
    /// names no window, or when the capture was <paramref name="cropped"/> or taken at a <paramref name="scale"/> above 1, which
    /// is not the window's size by design.
    /// </summary>
    internal static string? LetterboxWarning(ScreenshotFiles capture, bool cropped, double scale) =>
        capture.Window is not { } window || cropped || scale > 1
            ? null
            : PreviewTools.DescribeLetterbox(capture.Width, capture.Height, window.Width, window.Height);

    private static async Task<byte[]> ReadImageAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            return await File.ReadAllBytesAsync(path, cancellationToken);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new McpException($"The screenshot was saved, but reading {path} failed: {e.Message}", e);
        }
    }

    // GDScript's JSON reads and writes every number it parsed as a float, so an integer may arrive as 640.0.
    internal static int? ReadInt(JsonNode? node) => node is JsonValue value && value.TryGetValue(out double number) ? (int)number : null;

    /// <summary>
    /// One request to the bridge: the tool it serves (for messages), the bridge command, its parameters, its reply timeout and,
    /// for a request the bridge can end early, its release (both load-adjusted, as <see cref="BridgeConnection.SendAsync"/>
    /// takes them), and with a release, its <see cref="WallCap"/>, the wall time that cancels it first, as
    /// <see cref="BridgeConnection.SendCappedAsync"/> takes it.
    /// </summary>
    internal sealed record BridgeCall(string Tool, string Command, JsonObject Parameters, TimeSpan Timeout, TimeSpan? Release = null)
    {
        /// <summary>The wall time after which the request is cancelled whatever its release; null for none.</summary>
        public TimeSpan? WallCap { get; init; }
    }

    /// <summary>A bridge reply's result and the errors the game raised while it was on its way.</summary>
    internal sealed record BridgeResult(JsonNode? Reply, IReadOnlyList<ErrorEntry> Errors);
}
