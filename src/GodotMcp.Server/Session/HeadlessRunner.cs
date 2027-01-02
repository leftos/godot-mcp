using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GodotMcp.Server.Tools;
using Microsoft.Extensions.Logging;

namespace GodotMcp.Server.Session;

/// <summary>How a headless request prepares the project folder before its operation.</summary>
internal enum HeadlessPrep
{
    /// <summary>The prep runs: a stale C# build is built and missing or outdated imports are run.</summary>
    Run,

    /// <summary>The caller asked prepare "never"; the result notes a missing or stale Debug assembly.</summary>
    Never,

    /// <summary>The operation takes no prep, and its result says nothing about one.</summary>
    Off,
}

/// <summary>
/// One headless operation: the normalised project folder, the operation's name and parameters, how it prepares the folder
/// (<see cref="HeadlessPrep"/>), and how long the Godot run may take before it is stopped.
/// </summary>
internal sealed record HeadlessRequest(string ProjectDir, string Operation, JsonObject Parameters, HeadlessPrep Prep, TimeSpan Ceiling)
{
    /// <summary>
    /// The full paths of files the operation loads, which the prep imports first when they need it (<see cref="PrepContext.ImportAssets"/>).
    /// </summary>
    public IReadOnlyList<string> ImportAssets { get; init; } = [];

    /// <summary>What a refused import suggests besides stopping the sessions (<see cref="PrepContext.ImportSkipHint"/>); none by default.</summary>
    public string ImportSkipHint { get; init; } = string.Empty;

    /// <summary>
    /// Whether the operation writes the folder: a write is refused while an editor session is open on it, since the editor's own
    /// copy of a scene and the file would race; a read runs beside the editor.
    /// </summary>
    public bool Writes { get; init; }

    /// <summary>
    /// Whether the result carries the last saved C# build (<see cref="HeadlessResult.LastBuild"/>), which the prep then makes
    /// when none is saved yet (<see cref="PrepContext.BuildWhenUnsaved"/>): validate's .cs targets.
    /// </summary>
    public bool ReportsBuild { get; init; }
}

/// <summary>
/// What a headless operation returned, every error and warning Godot logged while it ran (<c>{type, message, file, line}</c>),
/// the prep, and the compiler errors of a C# build that failed.
/// </summary>
internal sealed record HeadlessResult(JsonNode? Result, JsonArray EngineErrors, PrepResult Prep, CompilerErrorList? BuildErrors)
{
    /// <summary>The last saved C# build, read after the prep when the request asked for it (<see cref="HeadlessRequest.ReportsBuild"/>).</summary>
    public SavedBuild? LastBuild { get; init; }
}

/// <summary>
/// Runs a headless operation on a project folder, under the folder's prep lock through the prep and the run: on the folder's
/// warm host (<c>headless/host.gd</c>, <see cref="HeadlessHosts"/>) for a GDScript-only project, and for a C# project in a
/// <c>godot --headless --script headless/operations.gd</c> of its own, the request and the result crossing as JSON files
/// under <c>.godot/godot-mcp/headless/</c>. A <c>--script</c> run reads <c>override.cfg</c> (4.7.2 <c>main.cpp</c> L2107),
/// so beside a live session on the folder it loads the bridge, which <see cref="GodotCommandLine.OffVariable"/> keeps off;
/// a marked file no live server owns, a killed server's, is removed first. The operation's parameters reach the script
/// with the prep's C# build state added as <c>build</c>, the configuration it builds as <c>buildConfiguration</c>, and a
/// failed build's quoted compiler errors (<see cref="CompilerErrorList.Quote"/>) as <c>buildErrors</c>.
/// </summary>
internal static class HeadlessRunner
{
    private const int LogTailLines = 20;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <exception cref="SessionException">
    /// Godot or the script was not found, the project asks for another Godot, the prep failed, the run passed its ceiling or wrote
    /// no result, an editor session is open on the folder a write names, or the operation refused.
    /// </exception>
    public static async Task<HeadlessResult> RunAsync(SessionRegistry registry, HeadlessRequest request, CancellationToken cancellationToken)
    {
        string projectDir = request.ProjectDir;
        SemaphoreSlim folderLock = registry.PrepLock(projectDir);
        await folderLock.WaitAsync(cancellationToken);
        try
        {
            RefuseEditorWrite(registry, request);
            ClearFolder(registry, projectDir);
            string godot = Installation.FindGodot();
            EngineRequirement.Require(projectDir, godot, registry.GodotVersionOf, registry.Logger);
            string script = Installation.FindHeadlessScript();
            PrepContext context = new(
                projectDir,
                registry.Logger,
                () => registry.RunningSessionNames(projectDir, except: null),
                () => registry.HeadlessHosts.StopFolder(projectDir, "import")
            )
            {
                ImportAssets = request.ImportAssets,
                ImportSkipHint = request.ImportSkipHint,
                BuildWhenUnsaved = request.ReportsBuild,
                RetryBootCrashOnce = registry.RetryBootCrashOnce,
                GodotVersionOf = registry.GodotVersionOf,
            };
            PrepOutcome prep = request.Prep switch
            {
                HeadlessPrep.Run => await ProjectPrep.RunReportingBuildAsync(context, cancellationToken),
                HeadlessPrep.Never => new PrepOutcome(PrepResult.SkippedFor(projectDir, registry.Logger), null),
                HeadlessPrep.Off => new PrepOutcome(PrepResult.Skipped, null),
                _ => throw new ArgumentOutOfRangeException(nameof(request), request.Prep, "Unknown headless prep."),
            };
            JsonObject reply = await RunGodotAsync(
                new GodotCall(godot, script, request, registry, prep.Result.Build, prep.BuildErrors),
                cancellationToken
            );
            JsonArray engineErrors = reply["engineErrors"]?.DeepClone() as JsonArray ?? [];
            return new HeadlessResult(reply["result"]?.DeepClone(), engineErrors, prep.Result, prep.BuildErrors)
            {
                LastBuild = request.ReportsBuild ? SavedBuild.Load(projectDir) : null,
            };
        }
        finally
        {
            folderLock.Release();
        }
    }

    /// <summary>
    /// Refuses a write whose folder an editor session holds open, under the folder's prep lock and before anything of the request
    /// runs: the editor's copy of a scene and the file would race. A read runs beside the editor.
    /// </summary>
    /// <exception cref="SessionException">The request writes and an editor session is open on its folder.</exception>
    private static void RefuseEditorWrite(SessionRegistry registry, HeadlessRequest request)
    {
        IReadOnlyList<string> editors = request.Writes ? registry.EditorSessionNames(request.ProjectDir) : [];
        if (editors.Count > 0)
        {
            throw new SessionException(EditorWriteRefusal(editors, request.ProjectDir));
        }
    }

    /// <summary>What refuses a headless write on a folder an editor session holds open, naming every session holding it.</summary>
    private static string EditorWriteRefusal(IReadOnlyList<string> editors, string projectDir)
    {
        string noun = editors.Count == 1 ? "session" : "sessions";
        string verb = editors.Count == 1 ? "is" : "are";
        string named = string.Join(", ", editors.Select(name => $"'{name}'"));
        return $"the editor {noun} {named} {verb} open on {projectDir}, so headless writes there are refused: they would race the "
            + "editor's own copy of the scene. Make the change in the editor and save it with editor {action: save}, or stop the "
            + $"editor {noun} with stop_project first; reads stay allowed.";
    }

    /// <summary>
    /// Removes the marked override.cfg when no live server owns it: a killed server's leftover. A file a live server owns
    /// stays, this server's own included, for a live session or an arm on the folder; the call never takes this server off
    /// its owners.
    /// </summary>
    internal static void ClearFolder(SessionRegistry registry, string projectDir) => registry.OverrideFolders.RemoveStaleOverride(projectDir);

    /// <summary>
    /// Runs the request on the folder's warm host (<see cref="HeadlessHosts"/>), or, for a C# project, in a Godot of its own
    /// that reads the request file and writes the result file.
    /// </summary>
    private static async Task<JsonObject> RunGodotAsync(GodotCall call, CancellationToken cancellationToken)
    {
        JsonObject parameters = call.Request.Parameters.DeepClone().AsObject();
        parameters["build"] = call.Build;
        parameters["buildConfiguration"] = ProjectPrep.Configuration;
        if (call.BuildErrors is not null)
        {
            parameters["buildErrors"] = call.BuildErrors.Quote();
        }

        HeadlessHosts hosts = call.Registry.HeadlessHosts;
        string what = What(call.Request);
        HeadlessHost? host = await hosts.AcquireAsync(call.Request.ProjectDir, what, cancellationToken);
        if (host is null)
        {
            return await RunColdAsync(call, parameters, cancellationToken);
        }

        JsonObject reply = await hosts.RunAsync(
            host,
            new HostRequest(what, call.Request.Operation, parameters, call.Request.Ceiling),
            cancellationToken
        );
        return Answered(call, reply);
    }

    private static string What(HeadlessRequest request) => $"The headless {request.Operation} run on {request.ProjectDir}";

    private static async Task<JsonObject> RunColdAsync(GodotCall call, JsonObject parameters, CancellationToken cancellationToken)
    {
        string projectDir = call.Request.ProjectDir;
        string folder = Path.Combine(ProjectPrep.LogFolder(projectDir), "headless");
        Directory.CreateDirectory(folder);
        string id = Guid.NewGuid().ToString("N");
        string requestPath = Path.Combine(folder, id + ".request.json");
        string resultPath = Path.Combine(folder, id + ".result.json");
        string log = Path.Combine(ProjectPrep.LogFolder(projectDir), "headless.log");
        try
        {
            JsonObject body = new()
            {
                ["op"] = call.Request.Operation,
                ["params"] = parameters,
                ["result"] = ForGodot(resultPath),
            };
            await File.WriteAllTextAsync(requestPath, body.ToJsonString(), Utf8NoBom, cancellationToken);
            string[] arguments = ["--headless", "--path", projectDir, "--script", ForGodot(call.Script), "--", ForGodot(requestPath)];
            ToolProcessRequest process = new(call.Godot, arguments, projectDir, log, call.Request.Ceiling)
            {
                SetVariables = new Dictionary<string, string> { [GodotCommandLine.OffVariable] = "1" },
            };
            ToolProcessResult ran = await StartAsync(process, call, cancellationToken);
            if (call.Registry.RetryBootCrashOnce && NothingRan(ran, resultPath, log))
            {
                // The crash precedes Main::setup, so the script never read the request; the run again is the operation's only one.
                cancellationToken.ThrowIfCancellationRequested();
                GodotSession.LogBootCrashRetried(call.Registry.Logger, $"the cold headless {call.Request.Operation} run on {projectDir}");
                ran = await StartAsync(process, call, cancellationToken);
            }

            return ReadResult(call, ran, resultPath, log);
        }
        finally
        {
            DeleteLogged(requestPath, call.Registry.Logger);
            DeleteLogged(resultPath, call.Registry.Logger);
        }
    }

    /// <summary>
    /// Whether a cold run crashed at boot before the operation began: it exited with <see cref="GodotSession.BootCrashExitCode"/>,
    /// wrote no result, and left its log empty, since Godot prints its header inside Main::setup.
    /// </summary>
    private static bool NothingRan(ToolProcessResult ran, string resultPath, string log) =>
        GodotSession.CrashedAtBoot(ran) && !File.Exists(resultPath) && (!File.Exists(log) || new FileInfo(log).Length == 0);

    /// <summary>Deletes a request or result file; a failure is logged, so it never replaces the run's own outcome.</summary>
    private static void DeleteLogged(string path, ILogger logger)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.HeadlessFileDeleteFailed(logger, e, path);
        }
    }

    /// <exception cref="SessionException">Godot could not be started.</exception>
    private static async Task<ToolProcessResult> StartAsync(ToolProcessRequest process, GodotCall call, CancellationToken cancellationToken)
    {
        try
        {
            return await ToolProcess.RunAsync(process, call.Registry.Logger, cancellationToken);
        }
        catch (Win32Exception e)
        {
            throw new SessionException($"Godot could not be started from {call.Godot}: {e.Message}.", e);
        }
    }

    /// <exception cref="SessionException">The run passed its ceiling, wrote no result or an unreadable one, or the operation refused.</exception>
    private static JsonObject ReadResult(GodotCall call, ToolProcessResult ran, string resultPath, string log)
    {
        string what = What(call.Request);
        if (ran.WasKilled)
        {
            throw new SessionException($"{what} did not finish {ran.KillPhrase}, so it was stopped with its whole process tree. Its log: {log}");
        }

        if (!File.Exists(resultPath))
        {
            string tail = string.Join('\n', File.ReadLines(log).TakeLast(LogTailLines));
            throw new SessionException($"{what} wrote no result (Godot exited {ran.ExitCode}). The last lines of its log, {log}:\n{tail}");
        }

        return Answered(call, ParseResult(File.ReadAllText(resultPath), what));
    }

    /// <exception cref="SessionException">The operation refused: the reply's <c>ok</c> is not true.</exception>
    private static JsonObject Answered(GodotCall call, JsonObject reply) =>
        reply["ok"]?.GetValueKind() == JsonValueKind.True
            ? reply
            : throw new SessionException(FailureMessage(call.Request.Operation, reply, buildFailed: call.Build == "failed"));

    /// <summary>
    /// The message of an operation that refused: its error, then under "Godot logged:" one line for each error (not warning)
    /// Godot logged while it ran, <c>message (file:line)</c>, at most <see cref="ErrorReport.MaxPerResult"/> of them with each
    /// message cut to <see cref="ErrorReport.MaxMessageLength"/> characters, and "(n more)" for the rest. When the prep's C#
    /// build failed, the errors a missing project assembly causes (<see cref="MissingAssembly.IsSymptom"/>) are left out and
    /// counted on a line of their own, since the refusal reports the build.
    /// </summary>
    internal static string FailureMessage(string operation, JsonObject reply, bool buildFailed)
    {
        string error = reply["error"]?.GetValueKind() == JsonValueKind.String ? reply["error"]!.GetValue<string>() : "it gave no reason";
        StringBuilder text = new($"{operation} failed: {error}");
        JsonArray logged = reply["engineErrors"] as JsonArray ?? [];
        List<JsonObject> errors = [.. logged.OfType<JsonObject>().Where(entry => Text(entry, "type") == "error")];
        int leftOut = buildFailed ? errors.RemoveAll(MissingAssembly.IsSymptom) : 0;
        AppendLogged(text, errors);
        if (leftOut > 0)
        {
            string lines = leftOut == 1 ? "1 line" : leftOut.ToString(CultureInfo.InvariantCulture) + " lines";
            text.Append(CultureInfo.InvariantCulture, $"\n(and {lines} a missing C# assembly causes, left out: the build failed)");
        }

        return text.ToString();
    }

    /// <summary>The "Godot logged:" section of <see cref="FailureMessage"/>, when there are errors to quote.</summary>
    private static void AppendLogged(StringBuilder text, List<JsonObject> errors)
    {
        if (errors.Count == 0)
        {
            return;
        }

        text.Append("\nGodot logged:");
        foreach (JsonObject entry in errors.Take(ErrorReport.MaxPerResult))
        {
            string cut = OutputBuffer.Cut(Text(entry, "message"), ErrorReport.MaxMessageLength);
            text.Append('\n').Append(cut).Append(" (").Append(Text(entry, "file")).Append(':').Append(Line(entry)).Append(')');
        }

        if (errors.Count > ErrorReport.MaxPerResult)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n({errors.Count - ErrorReport.MaxPerResult} more)");
        }
    }

    private static string Text(JsonObject entry, string name) =>
        entry[name]?.GetValueKind() == JsonValueKind.String ? entry[name]!.GetValue<string>() : string.Empty;

    /// <summary>The entry's line as an integer; GDScript may write it as a float.</summary>
    private static string Line(JsonObject entry)
    {
        JsonNode? value = entry["line"];
        bool isNumber = value?.GetValueKind() == JsonValueKind.Number;
        return isNumber && double.TryParse(value!.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double line)
            ? line.ToString("0", CultureInfo.InvariantCulture)
            : "0";
    }

    /// <exception cref="SessionException">The text is not a JSON object.</exception>
    private static JsonObject ParseResult(string text, string what)
    {
        try
        {
            return JsonNode.Parse(text) as JsonObject ?? throw new SessionException($"{what} wrote a result that is not a JSON object: {text}");
        }
        catch (JsonException e)
        {
            throw new SessionException($"{what} wrote a result that is not JSON: {e.Message}", e);
        }
    }

    private static string ForGodot(string path) => Path.GetFullPath(path).Replace('\\', '/');

    /// <summary>
    /// The Godot executable, the operations script, the request, the registry whose logger the run uses, the prep's C# build
    /// state (<see cref="PrepResult.Build"/>), and a failed build's compiler errors.
    /// </summary>
    private sealed record GodotCall(
        string Godot,
        string Script,
        HeadlessRequest Request,
        SessionRegistry Registry,
        string Build,
        CompilerErrorList? BuildErrors
    );
}
