using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using GodotMcp.Server.CSharp;
using GodotMcp.Server.Session;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace GodotMcp.Server.Tools;

/// <summary>
/// run_scratches: plays a project's scratch scenes, each in a headless game session of its own, step by step through the
/// scratch protocol, and reports a verdict a scene. The tool is a type of its own, apart from <see cref="RuntimeTools"/>,
/// because batch_drive plays every RuntimeTools tool on a session, and a scratch run starts its own.
/// </summary>
[McpServerToolType]
internal sealed class ScratchTools(SessionRegistry sessions, CSharpBridge csharp)
{
    internal const string ToolName = "run_scratches";

    internal const string StatusToolName = "scratch_status";

    /// <summary>A step's pace when neither options.pace nor the profile's scratch.pace sets one, in seconds.</summary>
    internal const double DefaultPace = 0.5;

    /// <summary>The smallest options.timeScale: a wait's wall time is its pace divided by the scale.</summary>
    internal const double MinTimeScale = 0.01;

    /// <summary>The fewest characters options.detailChars may keep of a step's status and of each of its lines.</summary>
    internal const int MinDetailChars = 1;

    /// <summary>The most characters options.detailChars may keep of a step's status and of each of its lines.</summary>
    internal const int MaxDetailChars = 20000;

    /// <summary>What only does, for scratch_status' parameter and run_scratches' options.only alike.</summary>
    internal const string OnlyDescription =
        "\"all\" (default) returns the whole result; \"red\" keeps every field of every scene and prunes only its details to its "
        + "red steps (ok false), each with its full readback (status, error, errors, errorsOmitted, lines, cut): a green scene, "
        + "or a red one with no red step (a boot error, a failed exit, a kill), lists no steps, and a green scene also loses its "
        + "stepList, selected and setup, which every other verdict keeps. Applied as the result is read: "
        + "a background run's status file stays whole, so a later read with \"all\" still sees every step, and a running run's "
        + "scenes are returned as they are.";

    /// <summary>What waitSeconds does, for scratch_status' parameter.</summary>
    internal const string WaitDescription =
        "How long to hold the call for the run to finish, in whole seconds of load-adjusted time from 1 to 600: the status is "
        + "returned either way, with waited saying the run was still running when the limit passed. Left out, the call returns at "
        + "once; refused with stop: true.";

    /// <summary>Why a wait on a run read from its status file answers at once: no run of this server is playing it.</summary>
    private const string NotRunningElsewhere =
        "this server is not running the run (live: false), so there is nothing to wait for; a status file left at running by a "
        + "server that exited means the run must be started again";

    private const string ScratchAuto = "--scratch-auto";
    private const string UserArgsSeparator = "--";
    private const string AlternateUserArgsSeparator = "++";

    /// <summary>
    /// The most batches a scene's options.steps map entry may give it: each is one fresh game run in turn and one scene entry in
    /// the result, which stays near 40 KB at 100 green entries since ScratchView shrinks only details and watch, and the whole
    /// result is also written to scratch-result-*.json.
    /// </summary>
    private const int MaxBatches = 100;

    private static readonly string[] RunnerEngineArgs = ["--headless", "--time-scale", ScratchAuto];

    private const string DisplayDriverArg = "--display-driver";
    private const string AudioDriverArg = "--audio-driver";

    /// <summary>Why options.audible is refused without options.windowed: a headless scene's game always runs the Dummy driver.</summary>
    internal const string AudibleNeedsWindowedRefusal =
        "options.audible needs options.windowed: true, since a headless scene's game always runs Godot's Dummy audio driver";

    [McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false, OpenWorld = false, Idempotent = false)]
    [Description(
        "Plays scratch scenes and reports a verdict for each: every scene runs in a fresh game session, headless or, with "
            + "options.windowed, in a hidden, off-screen window "
            + "(<folder>.scratch-<scene>, or '<options.session>.scratch-<scene>'), where options.audible keeps the project's audio "
            + "driver; its root is called through the scratch protocol "
            + "(GetStepCount, GetStepName(i), then per step "
            + "PlayStep(i), a wait of the pace in game time, GetStatus). A root that also has a public GetStepUntil(i) gives each step a "
            + "wait_for condition (an empty dictionary, or null, for a paced step): such a step is played inside one wait_for on it, "
            + "PlayStep(i) as the wait's options.call, until the condition holds; a condition that has not held after 15 s of "
            + "load-adjusted time fails the step: such a step, or one whose condition is refused, is red and stops the scene, even "
            + "with options.keepGoing; the step's details carry until "
            + "{met, gameMs, elapsedMs, frames} in place of gameMs. A scene stops at its first failed step unless "
            + "options.keepGoing; options.steps [3, \"name\", \"2-5\"] (or a lone token, \"2-5\") plays only those steps, by index "
            + "(the first step is 0), name or inclusive range, in the order given, and never runs the others beyond the setup steps its "
            + "profile's scratch.setup declares, which a run given options.steps plays ahead of the selection, so a later step that "
            + "depends on a skipped one is the caller's choice. "
            + "options.steps {\"<Scene>\": [...]} gives each scene it names its own list, a scene it leaves out playing every step, "
            + "and a step the root's optional GetStepHidden(i) marks hidden keeps its index, plays as any other and reads "
            + "\"<i> (hidden) <name>\" in the scene's stepList. "
            + "A step fails "
            + "on an error the game logs (push_error, an engine error, a C# exception) or a stdout or stderr line matching the "
            + "profile's scratch.patterns; after the steps the game is stopped and a non-zero exit or an ObjectDB leak turns the "
            + "scene red. An error logged, or a line matching scratch.patterns printed, between the launch and the first step turns "
            + "the scene red at the boot (failedAt index -1, name \"boot\", with pattern for a line) and plays no step. "
            + "Settings live in godot-mcp.json's scratch section "
            + "{folder, userArgs, engineArgs, pace, ceilings, memoryCeilings, setup, known, patterns, warnings, expect, expectFor, "
            + "parallel, userData}, where warnings \"red\" fails the boot, a step or the exit on a warning the game logs (push_warning, "
            + "an engine warning) as on an error, its failedAt.error, failures[].error, details[].error and errors[].message, and "
            + "exit.error, prefixed \"warning: \", and setup "
            + "{<scene>: [step, ...]} "
            + "names a scene's declared setup steps, which a run given options.steps adds to the selection; an entry may instead be "
            + "{always?: [step, ...], steps?: {\"<step>\": [step, ...]}}: every partial run adds the always list, and a step's own list "
            + "only when options.steps selects that step (a setup step brings no list of its own). A key is resolved only on a partial "
            + "run, so one naming no step of its scene turns that scene red only then. expect [pattern, ...] and "
            + "expectFor {<scene>: [pattern, ...]}, each item a regex string or {pattern, reason} as in patterns, name lines a "
            + "scene's output (launch, steps and exit) must print: a scene with steps that lacks one is red, its exit.missing "
            + "naming each pattern never matched and its reason, a red step keeping its failedAt; a killed, refused or no-steps "
            + "scene and a run given options.steps that plays only part of a scene are not checked. userData, as "
            + "run_project's, gives each scene's game a scratch user:// of its own. Scenes "
            + "start parallel at a time: those listed in scenes in that order, a folder run's largest pace (a scene's or "
            + "one of its steps') divided by the scene's time scale first; with parallel above 1 and more than one scene, a red or "
            + "killed scene (not known, "
            + "not refused before its first "
            + "step) is played once more alone after the others: green alone, its entry is the replay's with alone: true and counts "
            + "green; else the first entry with alone: false and the replay's failure as aloneFailedAt. Returns "
            + "{passed, green, red, known, noSteps, killed, listed?, prep: {build, buildMs?, buildLog?, buildGate?, import, importMs?, "
            + "importLog?, importGate?, note?}, "
            + "scenes: [{scene, verdict, steps: {played, total}, selected?, setup?, batch?, batches?, stepList?, timeScale?, pace, "
            + "paceReason?, exitHold?, seconds, peakPrivateMb?, "
            + "session, log?, failedAt?, failures?, details?, exit: {code, leaked?, lines?, error?, killed?, killReason?, warning?, missing?}, "
            + "known?, warnings?, alone?, "
            + "aloneFailedAt?}], timeScale?}, scenes in the order given; selected lists the indices options.steps selected, setup the "
            + "setup steps the run added to them, both fixed when the steps resolve, so a scene stopped at a step, at the boot or by "
            + "a kill still lists them; log is the scene's own whole-output file, each step's status when not its name written into "
            + "it as \"[godot-mcp] step <i> <name>: <status>\"; peakPrivateMb the most private memory the scene's game was read at, "
            + "in whole MB, absent when it was never read; stepList lists the selected steps on a partial run, every step on a "
            + "whole run that has a hidden step and on an options.listSteps run, whose scenes are verdict listed, counted as listed; "
            + "timeScale is options.timeScale when it is not 1, and a scene's own timeScale (1) shows its game ran at another speed "
            + "than the call's, its scratch.pace entry having \"timeScale\": 1; "
            + "failedAt is the first failed step and failures [{index, name, error}] "
            + "every one; warnings lists, one sentence each, what the run noticed of a scene without failing it: a scratch.pace.steps "
            + "key naming no step of it, which sets no step's pace, unless its entry is \"optional\": true (a key naming two steps, or two "
            + "keys one step, refuses the scene); a red, killed or known-red entry's warnings name the machine's free memory when its "
            + "game launched; "
            + "failedAt.pattern {pattern, reason?} names the scratch.patterns entry a failing line matched; details "
            + "lists every played step of a red or killed scene, or of any scene with options.details, by its status line "
            + "{index, name, ok, gameMs?, until?, status}, or with options.details \"compact\" a green step as one line, \"<index> ok "
            + "<name> <gameMs>ms\" or \"... until met|unmet <ms>ms\", then \" | \" and its status (when not its name) and [scratch] "
            + "notes joined by \" / \", cut at options.detailChars; without details, a failing step carries its error, its first 3 "
            + "errors and 5 "
            + "lines in at most 1500 characters; details: true gives every step's full detail, 20 errors, 20 lines, 4000 "
            + "characters ({error, errors, errorsOmitted?, lines, cut?}); errors [{message, file, line, count?}] are folded with "
            + "a count (errorsOmitted counts the rest), messages cut at 500 characters without details and 2000 with; "
            + "failures[].error is cut at 200 characters without details, 500 with; a step's "
            + "first error entry is always kept; cut names the budget a step's detail ran over and the session whose "
            + "get_debug_output holds the full log; exit.error is an error in the pace "
            + "after the last step, killed a game the stop had to kill; seconds covers both plays of a scene played again. A result "
            + "past 20000 characters is written whole to <project>/.godot/godot-mcp/scratch-result-<UTC yyyyMMdd-HHmmss>-<4 hex>.json "
            + "(the newest 20 kept) and returned with scenes' details left out until it fits, green scenes first, each from the last "
            + "scene, each replaced by detailsOmitted (the steps left out), with full, the file, and cut, why. The "
            + "project is prepared once for the whole run. options.background true returns {runId, statusFile, logFile, scenes} "
            + "at once and plays the run on in the server; read or stop it with scratch_status. While a background run is live on "
            + "the project, every run_scratches on it is refused."
    )]
    public async Task<string> RunScratchesAsync(
        [Description("The folder that holds the project's project.godot.")] string projectPath,
        [Description(
            "The scenes to play, in order: names of scene files (.tscn, .scn or .xscn) in scratch.folder (the file name without its "
                + "extension) or res:// paths; every such scene directly in scratch.folder, by name, when left out."
        )]
            string[]? scenes = null,
        [Description(
            "{pace, timeScale, userArgs, engineArgs, ceilings, memoryCeilings, prepare, details, parallel, session, keepGoing, "
                + "steps, listSteps, background, only, watch, windowed, audible, userData, leaveUp}: pace in seconds for every "
                + "step (else scratch.pace's for the step, else for the scene, else 0.5); an until step's hang guard is 15 s of "
                + "load-adjusted time unless its scratch.pace step entry, else its scene entry, sets a guard (above 15 s, at most "
                + "120 s), which options.pace leaves as it is; timeScale the games' time scale, from 0.01 to "
                + "100 (default 1), each game launched with --time-scale, so a pace of p s takes p / timeScale s of wall time and "
                + "the ceiling derived from the paces scales with it, while a ceiling given by ceilings or scratch.ceilings is fixed "
                + "seconds and does not; the wait after the last step lasting p s of wall time above 1, p being the scene's "
                + "exitHold when its scratch.pace entry sets one, else the last step's pace; a scene whose "
                + "scratch.pace entry has \"timeScale\": 1 kept at normal speed; userArgs "
                + "appended after the profile's; "
                + "engineArgs placed before -- after the profile's scratch.engineArgs; "
                + "ceilings {<scene>: seconds | null | [seconds | null, ...]} the scene's own ceiling of load-adjusted time from its "
                + "first step: a number for every batch of it, null for the derived ceiling that the profile's does not replace, or an "
                + "array with one entry per batch, each a number or null, refused when its length is not the scene's batch count; it "
                + "beats the profile's scratch.ceilings, whose entry is a number for both modes or {headless, windowed}, and is not "
                + "scaled by timeScale; "
                + "memoryCeilings {<scene>: megabytes} stops a scene's game, killed, once its private memory passes that many megabytes "
                + "(at least 64, at most 1048576), checked about once a second while its steps play, beating the profile's "
                + "scratch.memoryCeilings, a scene in neither left unbounded; "
                + "prepare as run_project's; "
                + "details true or \"full\" lists every scene's steps and gives every step its full detail, \"compact\" lists them "
                + "with a green step as one line; parallel the scenes at once, 1 to 4 "
                + "(else scratch.parallel, else 1); "
                + "session a prefix for the scenes' session names, in place of the project folder's; keepGoing true (default false) "
                + "plays a scene's next step after one red on a pushed error or a matching line, but a step whose own call failed "
                + "(the game gone or stuck) still stops the scene; steps [3, \"name\", \"2-5\"] plays only those steps, by index "
                + "(the first step is 0), name or inclusive range, in the order given, and never runs the others, so a later step "
                + "that depends on a skipped one is "
                + "the caller's choice, and a scene it plays only part of is not checked for scratch.expect and scratch.expectFor "
                + "lines; background true returns {runId, statusFile, logFile, scenes} at once and plays the run on "
                + "in the server, read and ended with scratch_status; only \"red\" (default \"all\") lists in each scene's details "
                + "only its red steps, with their full readback, and no step of a green scene, every other scene field kept; it is "
                + "refused with background, whose result scratch_status's only filters; watch {tracks, window?, options?} as the "
                + "watch tool's, armed on each scene's session before its first step, its timeline the scene's watch; windowed "
                + "true plays each scene in a hidden, off-screen window instead of headless, so screenshots, capture_frames and "
                + "watch work on its session (name it in a background run); paces, untils and verdicts are the same. "
                + "userData \"real\", \"scratch\" or {\"seed\": \"<folder>\"} gives each scene's game a user:// of its own "
                + "(else scratch.userData, else the top-level userData, else the real one); leaveUp true leaves the one scene's game "
                + "running after its last played step (one scene in one batch, not with listSteps or watch), its result leftUp: true, "
                + "for the other tools to drive until stop_project."
        )]
            ScratchOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            ScratchOptions given = options ?? new ScratchOptions();
            ScratchPlan plan = Plan(projectPath, scenes, given);
            sessions.RefuseEngine(plan.ProjectDir);
            if (given.Background ?? false)
            {
                return StartBackground(plan);
            }

            sessions.ScratchRuns.RefuseLive(plan.ProjectDir);
            ScratchRunResult result = await ScratchRun.RunAsync(sessions, csharp, plan, observer: null, runId: null, cancellationToken);
            JsonObject built = JsonSerializer.SerializeToNode(result, ToolJson.Options)!.AsObject();
            JsonObject shown = ScratchView.Result(built, RedOnly(given.Only));
            return ScratchView.CappedResult(shown, built, SpillPlace(plan.ProjectDir)).ToJsonString(ToolJson.Options);
        }
        catch (SessionException e)
        {
            throw new McpException(e.Message, e);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new McpException($"A file operation failed: {e.Message}", e);
        }
    }

    [McpServerTool(Name = StatusToolName, ReadOnly = false, Destructive = false, OpenWorld = false, Idempotent = false)]
    [Description(
        "Reads a background scratch run (run_scratches with options.background), or ends it with stop: true. Returns its status "
            + "{runId, state, serverPid, startedAt, updatedAt, scenes: [{scene, state, step?, stepName?, total?, elapsedSeconds?, "
            + "remainingSecondsAtMost?, verdict?, log?, timeScale?}], timeScale?, result?, error?, waited?, live}: state is running, done, "
            + "stopped, interrupted (the server exited) or failed (with error); scenes in play order, each queued, playing "
            + "(its step index, "
            + "name and the scene's step count, remainingSecondsAtMost the wall seconds the paces still to come take at the scene's "
            + "time scale, launch left out) or done (its verdict), or the run's own final word for a scene it ended mid-step; "
            + "timeScale is options.timeScale when it is not 1, and a scene's own timeScale (1) shows its game runs at another "
            + "speed than the run's, its scratch.pace entry having \"timeScale\": 1; "
            + "result, once done, is the object run_scratches returns without background; only: \"red\" keeps every scene's line in "
            + "it and lists in its details only the red steps, with their full readback, the status file left whole; a status "
            + "past 20000 characters leaves scenes' details out of its result as run_scratches does, its full naming the status "
            + "file, which holds the whole result; "
            + "startedAt and updatedAt are UTC ISO 8601. live is true while this server still plays the run. A run of this server is "
            + "read from memory; any other run's status file, <project>/.godot/godot-mcp/scratch-<runId>.json, is returned as it "
            + "is, with live false: one a server killed outright left says running, and its serverPid tells whose it was. "
            + "stop: true ends a live run of this server as a cancelled call ends (its games stopped), writes stopped and the "
            + "completion line, and returns the final status once the run has ended; a run this server finished is returned "
            + "unchanged, and a stop of a run read from its status file (another server's, or one this server no longer keeps) is "
            + "refused. waitSeconds holds the call until the run finishes or that many seconds of load-adjusted time pass (1 to "
            + "600), returning the status either way, with waited saying the run was still running when the limit passed; a run "
            + "read from its status file that says running (live false) is never waited on, and reading the log with a Monitor "
            + "still works."
    )]
    public async Task<string> ScratchStatusAsync(
        [Description("The folder that holds the project's project.godot.")] string projectPath,
        [Description("The run's id, as run_scratches returned it: <UTC yyyyMMddTHHmmss>-<4 hex>, e.g. 20261019T222144-3f2a.")] string runId,
        [Description("true ends the run and returns its final status; default false only reads it.")] bool? stop = null,
        [Description(OnlyDescription)] string? only = null,
        [Description(WaitDescription)] int? waitSeconds = null,
        CancellationToken cancellationToken = default
    )
    {
        if (!ScratchBackgroundRun.IsRunId(runId))
        {
            throw new McpException(
                $"runId '{runId}' is not a scratch run id; one looks like 20261019T222144-3f2a, as run_scratches with options.background "
                    + "returned it."
            );
        }

        bool redOnly = RedOnly(only);
        CheckWaitSeconds(waitSeconds, stop ?? false);
        try
        {
            string projectDir = ProjectDir(projectPath);
            (JsonObject status, string? note) = await StatusAsync(projectDir, runId, stop ?? false, waitSeconds, cancellationToken);
            if (note is not null)
            {
                status["waited"] = note;
            }

            JsonObject shown = ScratchView.Status(status, redOnly);
            return ScratchView.CappedStatus(shown, status, runId, SpillPlace(projectDir)).ToJsonString(ToolJson.Options);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new McpException($"A file operation failed: {e.Message}", e);
        }
        catch (JsonException e)
        {
            throw new McpException($"Scratch run {runId}'s status file is not JSON: {e.Message}", e);
        }
    }

    /// <summary>
    /// Registers a background run of the plan, creates its files and starts its task with no token; returns its id, files and
    /// scenes. A failure after registering removes the entry.
    /// </summary>
    /// <exception cref="SessionException">A background run is live on the project, or the server is shutting down.</exception>
    private string StartBackground(ScratchPlan plan)
    {
        ScratchBackgroundRun run = sessions.ScratchRuns.Register(plan, sessions.ServerProcessId, ScratchRunIo.System);
        try
        {
            run.CreateFiles();
        }
        catch
        {
            sessions.ScratchRuns.Remove(run);
            run.EndTask();
            throw;
        }

        run.Start(() => run.PlayAsync(sessions, csharp, plan));
        return JsonSerializer.Serialize(new ScratchBackgroundStart(run.RunId, run.StatusFile, run.LogFile, run.Scenes), ToolJson.Options);
    }

    /// <summary>
    /// The run's status with live: this server's live run (waited for first when <paramref name="waitSeconds"/> asks, stopped
    /// first when <paramref name="stop"/>), else its finished run, else the status file as it is. The note is what a wait that
    /// did not see the run end leaves, or why a run read from its file is not waited on.
    /// </summary>
    private async Task<(JsonObject Status, string? Note)> StatusAsync(
        string projectDir,
        string runId,
        bool stop,
        int? waitSeconds,
        CancellationToken cancellationToken
    )
    {
        string? note = await WaitNoteAsync(projectDir, runId, waitSeconds, cancellationToken);

        if (sessions.ScratchRuns.Find(projectDir, runId) is { } run)
        {
            (ScratchRunStatus status, bool live) = stop ? await run.StopAsync(cancellationToken) : run.Read();
            return (WithLive(JsonSerializer.SerializeToNode(status, ToolJson.Options)!.AsObject(), live), WaitNoteFor(note, live));
        }

        if (sessions.ScratchRuns.FindFinished(projectDir, runId) is { } finished)
        {
            return (WithLive(JsonSerializer.SerializeToNode(finished, ToolJson.Options)!.AsObject(), live: false), null);
        }

        JsonObject file = WithLive(StatusFile(projectDir, runId, stop), live: false);
        return (file, NotWaited(file, waitSeconds));
    }

    /// <summary>
    /// The note a wait leaves: null when no wait was asked for, the run is not this server's live one, or it ended within the
    /// limit; otherwise what the limit's passing left.
    /// </summary>
    private async Task<string?> WaitNoteAsync(string projectDir, string runId, int? waitSeconds, CancellationToken cancellationToken) =>
        waitSeconds is { } seconds && sessions.ScratchRuns.Find(projectDir, runId) is { IsLive: true } waiting
            ? await WaitForEndAsync(waiting, seconds, cancellationToken)
            : null;

    /// <summary>Why a wait on a run read from its status file answered at once, or null when the file's run is in a final state.</summary>
    private static string? NotWaited(JsonObject file, int? waitSeconds) => waitSeconds is not null && IsRunning(file) ? NotRunningElsewhere : null;

    /// <summary>
    /// The wait note a read keeps: only while the status it returns is still live. A run that ended between the limit's passing
    /// and the read is done, and the call carries nothing to keep waiting for.
    /// </summary>
    internal static string? WaitNoteFor(string? note, bool live) => live ? note : null;

    /// <summary>
    /// Waits for the run's final write, at most <paramref name="seconds"/> of load-adjusted time; the note a call leaves when
    /// the limit passed with the run still live, and null once the run has ended. A cancellation of the call's own token
    /// propagates, as it does from a stop.
    /// </summary>
    private static async Task<string?> WaitForEndAsync(ScratchBackgroundRun run, int seconds, CancellationToken cancellationToken)
    {
        using LoadDeadline deadline = LoadClock.Shared.Start(TimeSpan.FromSeconds(seconds), cancellationToken);
        try
        {
            await run.FinalWritten.WaitAsync(deadline.Token);
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && deadline.Expired)
        {
            return $"the run was still running after waitSeconds {seconds.ToString(CultureInfo.InvariantCulture)} "
                + $"({deadline.CeilingClause()}); call scratch_status again to keep waiting";
        }
    }

    /// <summary>Whether a status read from its file names the running state, which no run of this server is playing.</summary>
    private static bool IsRunning(JsonObject status) =>
        status["state"] is JsonValue state && state.TryGetValue(out string? word) && word == "running";

    /// <summary>Refuses a waitSeconds outside 1 to 600, and one asked for alongside stop: true.</summary>
    /// <exception cref="McpException">waitSeconds is outside its range, or a stop ends the run before there is anything to wait for.</exception>
    internal static void CheckWaitSeconds(int? waitSeconds, bool stop)
    {
        if (waitSeconds is not { } seconds)
        {
            return;
        }

        if (seconds is < 1 or > 600)
        {
            throw new McpException("waitSeconds must be a whole number of seconds from 1 to 600; call scratch_status again to keep waiting.");
        }

        if (stop)
        {
            throw new McpException("waitSeconds and stop: true cannot be combined: stop ends the run at once, so there is nothing to wait for.");
        }
    }

    /// <summary>The run's status file as it is; a stop is refused, since the run is not live in this server.</summary>
    /// <exception cref="McpException">No status file, one that is not a JSON object, or a stop.</exception>
    private JsonObject StatusFile(string projectDir, string runId, bool stop)
    {
        string path = ScratchBackgroundRun.StatusPath(projectDir, runId);
        if (!File.Exists(path))
        {
            throw new McpException(
                $"No scratch run {runId} on {projectDir}: looked for its status file {path}. Pass the runId run_scratches returned, "
                    + "with the same projectPath."
            );
        }

        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        JsonObject status =
            (JsonNode.Parse(stream) as JsonObject) ?? throw new McpException($"{path} is not a scratch run's status file: it holds no JSON object.");
        if (stop)
        {
            throw new McpException(NotLive(status, runId, path));
        }

        return status;
    }

    /// <summary>Why a stop of a run read from its status file is refused, whichever server's process id the file names.</summary>
    private string NotLive(JsonObject status, string runId, string path)
    {
        int? serverPid = status["serverPid"] is JsonValue pid && pid.TryGetValue(out int held) ? held : null;
        return $"scratch run {runId} is not live in this server ({sessions.ServerProcessId}); its status file {path} names process id "
            + $"{serverPid?.ToString(CultureInfo.InvariantCulture) ?? "(none)"}, and only a live run can be stopped.";
    }

    /// <summary>A capped result's spill file goes to the project's log folder, stamped now, its failures logged by the sessions' logger.</summary>
    private ScratchSpillPlace SpillPlace(string projectDir) => new(projectDir, DateTimeOffset.UtcNow, sessions.Logger);

    private static JsonObject WithLive(JsonObject status, bool live)
    {
        status["live"] = live;
        return status;
    }

    /// <summary>
    /// The checked call: the project, each scene with its pace, user arguments, engine arguments and ceiling, and the profile's
    /// patterns.
    /// </summary>
    /// <exception cref="McpException">
    /// The project, the profile, a scene, the pace, the user arguments, the engine arguments, the ceilings, the userData,
    /// prepare or options.steps is refused; nothing has launched.
    /// </exception>
    internal static ScratchPlan Plan(string projectPath, IReadOnlyList<string>? scenes, ScratchOptions options)
    {
        string projectDir = ProjectDir(projectPath);
        var profile = ProjectProfile.Load(projectDir);
        ScratchProfile scratch = profile.Scratch ?? ScratchProfile.None;
        bool listSteps = CheckListSteps(options);
        CheckPace(options.Pace);
        CheckTimeScale(options.TimeScale);
        CheckDetailChars(options.DetailChars);
        CheckParallel(options.Parallel);
        CheckOnly(options);
        CheckWatch(options.Watch);
        ScratchUserDataRequest? userData = profile.ScratchRunUserData(options.UserData);
        ScratchDetails details = ParseDetails(options.Details);
        bool prepare = RunOptions.ParsePrepare(options.Prepare);
        string prefix = SessionPrefix(options.Session, projectDir);
        List<string> userArgs = UserArgs(profile, scratch, options);
        List<string> engineArgs = EngineArgs(profile, scratch, options);
        List<string> resPaths = ResolveScenes(profile, scenes);
        ScratchCapture? capture = PlanCapture(options, resPaths, projectDir);
        Dictionary<string, SceneCeilings> ceilings = CeilingChoices(options.Ceilings, resPaths);
        CheckMemoryCeilings(options.MemoryCeilings, resPaths);
        (
            IReadOnlyList<ScratchStepToken>? steps,
            Dictionary<string, IReadOnlyList<ScratchStepToken>> stepsByScene,
            Dictionary<string, IReadOnlyList<IReadOnlyList<ScratchStepToken>>> batches
        ) = PlanSteps(options.Steps, resPaths);
        CheckCeilingCounts(ceilings, batches);
        List<ScratchScenePlan> plans = [];
        foreach (string resPath in resPaths)
        {
            string name = Path.GetFileNameWithoutExtension(resPath);
            ScratchScenePlan scene = ScenePlan(name, resPath, scratch, options, userArgs, engineArgs);
            plans.AddRange(ScenePlans(scene, batches.GetValueOrDefault(name), batch => CeilingFor(name, batch, ceilings, scratch, options)));
        }

        return new ScratchPlan(projectDir, plans, scratch.Patterns, prepare, details)
        {
            DetailChars = options.DetailChars ?? ScratchVerdict.DefaultDetailChars,
            Parallel = Math.Max(1, Math.Min(options.Parallel ?? scratch.Parallel, plans.Count)),
            Listed = scenes is not null,
            ListSteps = listSteps,
            LeaveUp = CheckLeaveUp(options, plans),
            SessionPrefix = prefix,
            KeepGoing = options.KeepGoing ?? false,
            Steps = steps,
            StepsByScene = stepsByScene,
            TimeScale = options.TimeScale ?? 1,
            WarningsRed = scratch.WarningsRed,
            Watch = options.Watch,
            Windowed = options.Windowed ?? false,
            Audible = PlanAudible(options),
            UserData = userData,
            Capture = capture,
        };
    }

    /// <summary>options.listSteps as the plan holds it; false when left out.</summary>
    /// <exception cref="McpException">
    /// options.listSteps is true with options.steps, options.capture, options.watch or options.background true; the first of
    /// them in that order is named.
    /// </exception>
    private static bool CheckListSteps(ScratchOptions options)
    {
        if (options.ListSteps is not true)
        {
            return false;
        }

        string? beside =
            options.Steps is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } ? "steps"
            : options.Capture is not null ? "capture"
            : options.Watch is not null ? "watch"
            : options.Background is true ? "background"
            : null;
        return beside is null ? true : throw new McpException($"options.listSteps plays no step, so it takes no options.{beside}");
    }

    /// <summary>options.leaveUp as the plan holds it; false when left out.</summary>
    /// <exception cref="McpException">
    /// options.leaveUp is true with options.listSteps or options.watch, or in a run of more than one scene or batch.
    /// </exception>
    private static bool CheckLeaveUp(ScratchOptions options, List<ScratchScenePlan> plans)
    {
        if (options.LeaveUp is not true)
        {
            return false;
        }

        if (options.ListSteps is true)
        {
            throw new McpException("options.leaveUp needs a played step, so it takes no options.listSteps");
        }

        if (options.Watch is not null)
        {
            throw new McpException(
                "options.leaveUp takes no options.watch, whose timeline ends at the game's quit; "
                    + "start a watch on the session once the run has returned"
            );
        }

        return plans.Count == 1
            ? true
            : throw new McpException(
                $"options.leaveUp leaves one game running, so the run must play one scene in one batch; this one plays {plans.Count}"
            );
    }

    /// <summary>options.audible as the plan holds it; false when left out.</summary>
    /// <exception cref="McpException">options.audible is true without options.windowed true.</exception>
    private static bool PlanAudible(ScratchOptions options) =>
        options.Audible is true && options.Windowed is not true ? throw new McpException(AudibleNeedsWindowedRefusal) : options.Audible ?? false;

    /// <summary>The option name every options.capture.steps refusal opens with.</summary>
    private const string CaptureStepsLabel = "options.capture.steps";

    /// <summary>The option name every options.steps token refusal opens with.</summary>
    private const string StepsLabel = "options.steps";

    /// <summary>
    /// options.capture as the plan holds it: the steps to shoot for every scene or per scene, and the folder to keep the shots and run logs in;
    /// null when left out, which shoots every played step.
    /// </summary>
    /// <exception cref="McpException">
    /// options.capture is given without options.windowed true, its screenshot is not true, its steps are not a list of step
    /// indices, names and ranges or a map of scene names to one, or its folder is empty or outside the .tmp folders.
    /// </exception>
    private static ScratchCapture? PlanCapture(ScratchOptions options, List<string> resPaths, string projectDir)
    {
        if (options.Capture is not { } capture)
        {
            return null;
        }

        if (options.Windowed is not true)
        {
            throw new McpException("options.capture needs options.windowed: true, since a headless scene draws no frames");
        }

        if (capture.Screenshot is not true)
        {
            throw new McpException("options.capture.screenshot must be true");
        }

        ScratchCapture planned = capture.Steps is { ValueKind: JsonValueKind.Object } map
            ? CaptureStepsByScene(map, resPaths)
            : new ScratchCapture(CaptureTokens(capture.Steps, CaptureStepsLabel));
        return planned with { Folder = CaptureFolderOf(capture.Folder, projectDir) };
    }

    /// <summary>
    /// options.capture.folder, which keeps the shots and run logs, resolved to its absolute path, held to the checkout's and the
    /// main checkout's .tmp folders as crop_screenshot's options.path is; null when left out. Refused when the folder, or a path above it, is a file.
    /// </summary>
    /// <exception cref="McpException">
    /// The folder is empty or whitespace, is or lies under a file, or a file in it would break the .tmp rule.
    /// </exception>
    private static string? CaptureFolderOf(string? folder, string projectDir)
    {
        if (folder is null)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(folder))
        {
            throw new McpException(
                "options.capture.folder is empty; name a folder under the checkout's .tmp/, such as .tmp/shots, or leave it out to keep the "
                    + "shots in the run's own folder"
            );
        }

        string resolved;
        try
        {
            OutputTarget probe = ScreenshotTarget.ResolveInTmp(
                OutputPlaces.Find(projectDir, Log.Ambient),
                Path.Combine(folder, "shot.png"),
                ScreenshotTarget.Extension,
                overwrite: true,
                ToolName
            );
            resolved = Path.GetDirectoryName(probe.FullPath)!;
        }
        catch (McpException e)
        {
            throw new McpException($"options.capture.folder {folder}: {e.Message}", e);
        }

        if (FileAtOrAbove(resolved) is { } file)
        {
            throw new McpException($"options.capture.folder {folder}: {file} is a file, not a folder");
        }

        return resolved;
    }

    /// <summary>The file <paramref name="folder"/> is, or the file it lies under; null when it is a folder or is not there yet.</summary>
    private static string? FileAtOrAbove(string folder)
    {
        for (string? path = folder; path is not null && !Directory.Exists(path); path = Path.GetDirectoryName(path))
        {
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    /// <summary>options.capture.steps as a map of scene names to their own steps, each scene's list checked as a lone token or array is.</summary>
    /// <exception cref="McpException">
    /// The map is empty, a key names no scene of the plan, or a value is null or no list of step indices, names and ranges.
    /// </exception>
    private static ScratchCapture CaptureStepsByScene(JsonElement map, List<string> resPaths)
    {
        List<string> names = [.. resPaths.Select(Path.GetFileNameWithoutExtension).Select(name => name!)];
        if (!map.EnumerateObject().Any())
        {
            throw new McpException(
                "options.capture.steps is an empty map; name a scene and its steps, or leave steps out to shoot every played step."
            );
        }

        Dictionary<string, IReadOnlyList<ScratchStepToken>> byScene = [];
        foreach (JsonProperty entry in map.EnumerateObject())
        {
            if (!names.Contains(entry.Name))
            {
                throw new McpException(
                    $"options.capture.steps scene '{entry.Name}' is not in the plan; its scenes are {string.Join(", ", names)}. Pass one of "
                        + "those; a scene the map leaves out has every played step shot."
                );
            }

            if (entry.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                throw new McpException(
                    $"options.capture.steps for {entry.Name} is null; list that scene's steps by index, name or range, or leave the scene out to "
                        + "shoot every played step."
                );
            }

            byScene[entry.Name] = CaptureTokens(entry.Value, $"options.capture.steps for {entry.Name}")!;
        }

        return new ScratchCapture(null) { StepsByScene = byScene };
    }

    /// <summary>options.capture.steps as tokens, each step once, under <paramref name="label"/>; null when left out.</summary>
    /// <exception cref="McpException">The steps are no array or lone token, they are empty, or a token is no step index, name or range.</exception>
    private static ScratchStepToken[]? CaptureTokens(JsonElement? steps, string label)
    {
        if (steps is not { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } given)
        {
            return null;
        }

        if (given.ValueKind is not (JsonValueKind.Array or JsonValueKind.String or JsonValueKind.Number))
        {
            throw new McpException(
                label == CaptureStepsLabel
                    ? $"{label} is a {Kind(given)}; it must be a step index, name or range, an array of them, or an object mapping a "
                        + "scene name to one or an array."
                    : $"{label} is a {Kind(given)}; it must be a step index, name or range, or an array of them."
            );
        }

        JsonElement[] elements = given.ValueKind == JsonValueKind.Array ? [.. given.EnumerateArray()] : [given];
        ScratchStepToken[] tokens = [.. elements.Select(element => CaptureToken(element, label)).Distinct()];
        return tokens.Length > 0
            ? tokens
            : throw new McpException(
                $"{label} is empty; list the steps to shoot by index, name or range (\"2-5\"), or leave it out to shoot every played step."
            );
    }

    /// <exception cref="McpException">
    /// The token is neither a whole number from 0 up nor a string, or a range whose start is after its end.
    /// </exception>
    private static ScratchStepToken CaptureToken(JsonElement element, string label) =>
        element.ValueKind switch
        {
            JsonValueKind.Number when element.TryGetInt32(out int index) && index >= 0 => new ScratchStepToken(
                index.ToString(CultureInfo.InvariantCulture),
                IsNumber: true
            ),
            JsonValueKind.String => ForwardRange(new ScratchStepToken(element.GetString()!, IsNumber: false), label),
            _ => throw new McpException(
                $"{label} token {element.GetRawText()} is not a step; a token is a step index, a whole number from 0 up, a step's exact "
                    + "name, or a range such as \"2-5\"."
            ),
        };

    /// <summary>Checks options.watch as the watch tool's start checks its arguments, a window left out standing for any.</summary>
    /// <exception cref="McpException">
    /// options.watch gives options.call, which the runner's steps replace, or the watch tool refuses it, with its message after
    /// "options.watch: ".
    /// </exception>
    private static void CheckWatch(ScratchWatchOptions? watch)
    {
        if (watch is null)
        {
            return;
        }

        if (watch.Options?.Call is not null)
        {
            throw new McpException("options.watch takes no options.call: the runner plays the steps");
        }

        try
        {
            RuntimeTools.BuildWatchParameters("start", watch.Tracks, watch.Window, watch.Options);
        }
        catch (McpException e)
        {
            throw new McpException($"options.watch: {e.Message}", e);
        }
    }

    /// <summary>
    /// options.steps as the plan holds it: a list's tokens, which every scene plays, or a map's tokens by scene, with the batches
    /// a scene's entry gives it; neither when it is left out or null.
    /// </summary>
    /// <exception cref="McpException">
    /// options.steps is neither an array nor an object, an array holds an array (batches are taken only per scene, in the map
    /// form), a map key names no scene of the plan, or a list is refused as <see cref="StepTokens"/> refuses one (in a map, named
    /// with its scene, and in a batch, with its scene and batch).
    /// </exception>
    private static (
        IReadOnlyList<ScratchStepToken>? Steps,
        Dictionary<string, IReadOnlyList<ScratchStepToken>> ByScene,
        Dictionary<string, IReadOnlyList<IReadOnlyList<ScratchStepToken>>> Batches
    ) PlanSteps(JsonElement? steps, List<string> resPaths)
    {
        if (steps is not { } given)
        {
            return (null, [], []);
        }

        return given.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => (null, [], []),
            JsonValueKind.Array => (StepTokens(ListElements(given)), [], []),
            JsonValueKind.Object => StepsByScene(given, resPaths),
            JsonValueKind.String or JsonValueKind.Number => (StepTokens([given]), [], []),
            _ => throw new McpException(
                $"steps is a {Kind(given)}; it must be a step index, name or range, an array of them, or an object mapping a scene name "
                    + "to one or an array."
            ),
        };
    }

    /// <summary>A top-level array of options.steps as its elements.</summary>
    /// <exception cref="McpException">An element is an array: batches are taken only per scene, in the map form.</exception>
    private static JsonElement[] ListElements(JsonElement given)
    {
        JsonElement[] elements = [.. given.EnumerateArray()];
        return elements.Any(element => element.ValueKind == JsonValueKind.Array)
            ? throw new McpException("steps: an array of batches is taken only per scene, in the map form {\"<Scene>\": [[...], [...]]}.")
            : elements;
    }

    /// <summary>options.details as the plan holds it: full for true or "full", compact for "compact", default when left out or false.</summary>
    /// <exception cref="McpException">options.details is any other value.</exception>
    private static ScratchDetails ParseDetails(JsonElement? details)
    {
        if (details is not { } given)
        {
            return ScratchDetails.Default;
        }

        return given.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.False => ScratchDetails.Default,
            JsonValueKind.True => ScratchDetails.Full,
            JsonValueKind.String when given.ValueEquals("full") => ScratchDetails.Full,
            JsonValueKind.String when given.ValueEquals("compact") => ScratchDetails.Compact,
            _ => throw new McpException($"details is {given.GetRawText()}; it must be true, \"full\" or \"compact\"."),
        };
    }

    /// <summary>A JSON value's kind as a refusal names it, in lower case: string, number, true, ...</summary>
    private static string Kind(JsonElement element) => element.ValueKind.ToString().ToLowerInvariant();

    /// <summary>A map form of options.steps as each scene's tokens, or the batches a scene's entry gives it.</summary>
    /// <exception cref="McpException">A key names no scene of the plan, or its value is no list of tokens or batches.</exception>
    private static (
        IReadOnlyList<ScratchStepToken>? Steps,
        Dictionary<string, IReadOnlyList<ScratchStepToken>> ByScene,
        Dictionary<string, IReadOnlyList<IReadOnlyList<ScratchStepToken>>> Batches
    ) StepsByScene(JsonElement map, List<string> resPaths)
    {
        List<string> names = [.. resPaths.Select(Path.GetFileNameWithoutExtension).Select(name => name!)];
        Dictionary<string, IReadOnlyList<ScratchStepToken>> byScene = [];
        Dictionary<string, IReadOnlyList<IReadOnlyList<ScratchStepToken>>> batches = [];
        foreach (JsonProperty entry in map.EnumerateObject())
        {
            if (!names.Contains(entry.Name))
            {
                throw new McpException(
                    $"options.steps scene '{entry.Name}' is not in the plan; its scenes are {string.Join(", ", names)}. Pass one of "
                        + "those; a scene the map leaves out plays every step."
                );
            }

            (IReadOnlyList<ScratchStepToken>? tokens, IReadOnlyList<IReadOnlyList<ScratchStepToken>>? sceneBatches) = SceneSteps(entry);
            if (tokens is null)
            {
                batches[entry.Name] = sceneBatches!;
            }
            else
            {
                byScene[entry.Name] = tokens;
            }
        }

        return (null, byScene, batches);
    }

    /// <summary>One entry of a map form of options.steps: its scene's tokens, or its batches, each played in a fresh game.</summary>
    /// <exception cref="McpException">
    /// The value is no array or lone token, it mixes arrays with tokens, or a list <see cref="StepTokens"/> refuses; named with its
    /// scene, and in a batch with its scene and batch.
    /// </exception>
    private static (IReadOnlyList<ScratchStepToken>? Tokens, IReadOnlyList<IReadOnlyList<ScratchStepToken>>? Batches) SceneSteps(JsonProperty entry)
    {
        if (entry.Value.ValueKind is not (JsonValueKind.Array or JsonValueKind.String or JsonValueKind.Number))
        {
            throw new McpException(
                $"steps for {entry.Name}: it is a {Kind(entry.Value)}; it must be a step index, name or range, or an array of them."
            );
        }

        if (entry.Value.ValueKind != JsonValueKind.Array)
        {
            return (TokensOf($"steps for {entry.Name}: ", [entry.Value]), null);
        }

        JsonElement[] elements = [.. entry.Value.EnumerateArray()];
        int arrays = elements.Count(element => element.ValueKind == JsonValueKind.Array);
        if (arrays == 0)
        {
            return (TokensOf($"steps for {entry.Name}: ", elements), null);
        }

        return arrays == elements.Length
            ? (null, SceneBatches(entry.Name, elements))
            : throw new McpException(
                $"steps for {entry.Name}: it mixes batches (arrays) with step tokens; give one list of tokens, or an array of batches, "
                    + "each a list of tokens."
            );
    }

    /// <summary>
    /// The plans a scene resolves to: its own, or one per batch options.steps gave it, each played in a fresh game and carrying its
    /// batch's place, count, tokens and own ceiling.
    /// </summary>
    private static IEnumerable<ScratchScenePlan> ScenePlans(
        ScratchScenePlan scene,
        IReadOnlyList<IReadOnlyList<ScratchStepToken>>? batches,
        Func<int?, ScratchCeiling?> ceilingFor
    )
    {
        if (batches is null)
        {
            yield return scene with
            {
                Ceiling = ceilingFor(null),
            };
            yield break;
        }

        for (int batch = 0; batch < batches.Count; batch++)
        {
            yield return scene with
            {
                Batch = batch,
                Batches = batches.Count,
                StepTokens = batches[batch],
                Ceiling = ceilingFor(batch),
            };
        }
    }

    /// <summary>The at most <see cref="MaxBatches"/> batches a scene's options.steps entry gives it, each read as a scene's list is.</summary>
    /// <exception cref="McpException">There are more than <see cref="MaxBatches"/>, one is empty, or a batch's tokens are refused.</exception>
    private static List<IReadOnlyList<ScratchStepToken>> SceneBatches(string scene, JsonElement[] elements)
    {
        if (elements.Length > MaxBatches)
        {
            throw new McpException($"steps for {scene}: {elements.Length} batches; at most {MaxBatches}.");
        }

        List<IReadOnlyList<ScratchStepToken>> batches = [];
        for (int batch = 0; batch < elements.Length; batch++)
        {
            JsonElement[] steps = [.. elements[batch].EnumerateArray()];
            if (steps.Length == 0)
            {
                throw new McpException($"steps for {scene}: batch {batch} is empty; each batch lists at least one step.");
            }

            batches.Add(TokensOf($"steps for {scene}, batch {batch}: ", steps));
        }

        return batches;
    }

    /// <summary>A scene's or a batch's steps as tokens, or why they are refused, prefixed with the scene and batch they belong to.</summary>
    /// <exception cref="McpException">The list is refused as <see cref="StepTokens"/> refuses one.</exception>
    private static IReadOnlyList<ScratchStepToken> TokensOf(string prefix, JsonElement[] elements)
    {
        try
        {
            return StepTokens(elements)!;
        }
        catch (McpException e)
        {
            throw new McpException(prefix + e.Message, e);
        }
    }

    /// <summary>options.steps as tokens, in the order given; null when left out.</summary>
    /// <exception cref="McpException">
    /// The list is empty, a token is neither a number nor a string, a number is not a whole number of 0 or more, a range runs
    /// backwards, or two tokens are the same.
    /// </exception>
    internal static IReadOnlyList<ScratchStepToken>? StepTokens(JsonElement[]? steps)
    {
        if (steps is null)
        {
            return null;
        }

        if (steps.Length == 0)
        {
            throw new McpException(
                "options.steps is empty; list the steps to play by index, name or range (\"2-5\"), or leave it out to play every step."
            );
        }

        List<ScratchStepToken> tokens = [];
        foreach (JsonElement element in steps)
        {
            ScratchStepToken token = StepToken(element);
            int same = tokens.FindIndex(other => string.Equals(other.Text, token.Text, StringComparison.Ordinal));
            if (same >= 0)
            {
                throw new McpException($"options.steps tokens {tokens[same]} and {token} are the same token; keep one.");
            }

            tokens.Add(token);
        }

        return tokens;
    }

    /// <exception cref="McpException">The token is neither a number nor a string, a bad index, or a backwards range.</exception>
    private static ScratchStepToken StepToken(JsonElement element) =>
        element.ValueKind switch
        {
            JsonValueKind.Number => new ScratchStepToken(StepIndex(element), IsNumber: true),
            JsonValueKind.String => ForwardRange(new ScratchStepToken(element.GetString()!, IsNumber: false), StepsLabel),
            _ => throw new McpException(
                $"options.steps token {element.GetRawText()} is neither a number nor a string; a token is a step index, a step's name, "
                    + "or a range such as \"2-5\"."
            ),
        };

    /// <summary>A number token's index, written plainly.</summary>
    /// <exception cref="McpException">The number is negative, not whole, or past the largest index.</exception>
    private static string StepIndex(JsonElement element) =>
        element.TryGetDouble(out double number) && number >= 0 && number <= int.MaxValue && number == Math.Floor(number)
            ? ((int)number).ToString(CultureInfo.InvariantCulture)
            : throw new McpException(
                $"options.steps token {element.GetRawText()} is not a step index; a number names a step by its index, a whole number from 0 up."
            );

    /// <exception cref="McpException">The token is a range whose start is after its end.</exception>
    private static ScratchStepToken ForwardRange(ScratchStepToken token, string label) =>
        token.IsRange(out string first, out string last)
        && BigInteger.Parse(first, CultureInfo.InvariantCulture) > BigInteger.Parse(last, CultureInfo.InvariantCulture)
            ? throw new McpException($"{label} token {token} is a range whose start is after its end; write it \"{last}-{first}\".")
            : token;

    /// <summary>The prefix the plan names its sessions with: options.session when given, else the project folder's name.</summary>
    /// <exception cref="McpException">The given name breaks the name rule.</exception>
    private static string SessionPrefix(string? session, string projectDir)
    {
        try
        {
            return SessionRegistry.NameFor(session, projectDir);
        }
        catch (SessionException e)
        {
            throw new McpException(e.Message, e);
        }
    }

    /// <summary>
    /// One scene's plan: options.pace else the profile's pace for the scene else the default, and the profile's reason for the
    /// pace and its step paces, kept only when the pace came from the profile rather than from options.pace, which paces every
    /// step; the profile pace's exit hold, which options.pace keeps; and options.timeScale, else 1, unless the profile's pace has
    /// "timeScale": 1, which keeps the scene at normal speed even beside options.pace; the memory ceiling options.memoryCeilings or the profile's
    /// scratch.memoryCeilings gives it, if either does; the setup steps the profile's scratch.setup declares for the
    /// scene; the patterns its scratch.expect and scratch.expectFor make the scene's output match a line of; and the engine
    /// arguments its game launches with.
    /// </summary>
    private static ScratchScenePlan ScenePlan(
        string name,
        string resPath,
        ScratchProfile scratch,
        ScratchOptions options,
        IReadOnlyList<string> userArgs,
        IReadOnlyList<string> engineArgs
    )
    {
        ScratchPace? entry = scratch.Pace.GetValueOrDefault(name);
        return new ScratchScenePlan(name, resPath, options.Pace ?? entry?.Seconds ?? DefaultPace, userArgs)
        {
            Known = scratch.Known.GetValueOrDefault(name),
            PaceReason = options.Pace is null ? entry?.Reason : null,
            StepPaces = StepPaces(entry, options),
            ExitHold = entry?.ExitHold,
            Guard = entry?.Guard,
            TimeScale = TimeScaleFor(entry, options),
            EngineArgs = engineArgs,
            MemoryCeiling = MemoryCeilingFor(name, scratch, options),
            Setup = SetupFor(name, scratch),
            Expect = ExpectFor(name, scratch),
        };
    }

    /// <summary>The scene's time scale: 1 when its profile pace has "timeScale": 1, else options.timeScale, else 1.</summary>
    private static double TimeScaleFor(ScratchPace? entry, ScratchOptions options) => entry is { NormalSpeed: true } ? 1 : options.TimeScale ?? 1;

    /// <summary>The setup steps the profile's scratch.setup declares for the scene; none when it declares none.</summary>
    private static ScratchSetup SetupFor(string name, ScratchProfile scratch) =>
        scratch.Setup.TryGetValue(name, out ScratchSetup? setup) ? setup : ScratchSetup.None;

    /// <summary>
    /// The patterns the scene's output must match a line of: the profile's scratch.expect, then its scratch.expectFor entry for
    /// the scene; empty when it sets neither.
    /// </summary>
    private static IReadOnlyList<ScratchPattern> ExpectFor(string name, ScratchProfile scratch) =>
        scratch.ExpectFor.TryGetValue(name, out IReadOnlyList<ScratchPattern>? own) ? [.. scratch.Expect, .. own] : scratch.Expect;

    /// <summary>
    /// One batch's own ceiling: the call's options.ceilings entry for the scene, which keeps its per-batch value for this batch,
    /// else the profile's scratch.ceilings for the mode the run plays in, else none, which derives it from the paces.
    /// </summary>
    private static ScratchCeiling? CeilingFor(
        string name,
        int? batch,
        Dictionary<string, SceneCeilings> choices,
        ScratchProfile scratch,
        ScratchOptions options
    )
    {
        if (choices.TryGetValue(name, out SceneCeilings? given))
        {
            return given.For(batch) is { } seconds ? new ScratchCeiling(seconds, ScratchCeiling.OptionsSource) : null;
        }

        return scratch.Ceilings.TryGetValue(name, out ProfileCeilings? profiled) && profiled.For(options.Windowed ?? false) is { } fromProfile
            ? new ScratchCeiling(fromProfile, ScratchCeiling.ProfileSource)
            : null;
    }

    /// <summary>
    /// The scene's own memory ceiling: options.memoryCeilings for it, else the profile's scratch.memoryCeilings, else none, which
    /// leaves its game unbounded.
    /// </summary>
    private static ScratchMemoryCeiling? MemoryCeilingFor(string name, ScratchProfile scratch, ScratchOptions options)
    {
        if (options.MemoryCeilings is { } ceilings && ceilings.TryGetValue(name, out double given))
        {
            return new ScratchMemoryCeiling(given, ScratchMemoryCeiling.OptionsSource);
        }

        return scratch.MemoryCeilings.TryGetValue(name, out double profiled)
            ? new ScratchMemoryCeiling(profiled, ScratchMemoryCeiling.ProfileSource)
            : null;
    }

    /// <summary>
    /// options.ceilings as each planned scene's choice: each key a planned scene, each value a number of seconds above 0 and at
    /// most 3600 for every batch, null for the derived ceiling, or an array with one entry per batch, each a number or null.
    /// </summary>
    /// <exception cref="McpException">A key names no scene of the plan, or a value is none of those.</exception>
    private static Dictionary<string, SceneCeilings> CeilingChoices(JsonElement? ceilings, List<string> resPaths)
    {
        Dictionary<string, SceneCeilings> choices = [];
        if (ceilings is not { } given || given.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return choices;
        }

        if (given.ValueKind != JsonValueKind.Object)
        {
            throw new McpException(
                $"ceilings is {KindPhrase(given)}; it must be an object mapping a scene name to a number of seconds, null, or an array of those."
            );
        }

        List<string> names = [.. resPaths.Select(Path.GetFileNameWithoutExtension).Select(name => name!)];
        foreach (JsonProperty entry in given.EnumerateObject())
        {
            if (!names.Contains(entry.Name))
            {
                throw new McpException(
                    $"options.ceilings scene '{entry.Name}' is not in the plan; its scenes are {string.Join(", ", names)}. Pass one of "
                        + "those, or leave the scene's ceiling to its paces."
                );
            }

            choices[entry.Name] = CeilingChoice(entry.Name, entry.Value);
        }

        return choices;
    }

    /// <summary>One options.ceilings value: a number of seconds, null for the derived ceiling, or an array of those.</summary>
    /// <exception cref="McpException">It is none of those, or a number is outside (0, 3600].</exception>
    private static SceneCeilings CeilingChoice(string scene, JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.Null => new SceneCeilings(null, null),
            JsonValueKind.Array => new SceneCeilings(null, [.. value.EnumerateArray().Select((entry, batch) => CeilingSeconds(scene, entry, batch))]),
            _ => new SceneCeilings(CeilingSeconds(scene, value, null), null),
        };

    /// <summary>One options.ceilings value: seconds above 0 and at most <see cref="ScratchProfile.MaxCeilingSeconds"/>, or null.</summary>
    /// <exception cref="McpException">It is neither, or a number is outside (0, 3600].</exception>
    private static double? CeilingSeconds(string scene, JsonElement value, int? batch)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double seconds) && ScratchProfile.IsCeiling(seconds))
        {
            return seconds;
        }

        throw RefusedCeiling(scene, value, batch);
    }

    /// <summary>The refusal of one options.ceilings value: the scene's key, and the batch's place when an array holds it.</summary>
    private static McpException RefusedCeiling(string scene, JsonElement value, int? batch)
    {
        string key = batch is { } place ? $"options.ceilings.{scene}[{place}]" : $"options.ceilings.{scene}";
        if (value.ValueKind == JsonValueKind.Number)
        {
            return new McpException(
                $"{key} must be a number of seconds above 0 and at most {ScratchProfile.MaxCeilingSeconds}; got {value.GetRawText()}."
            );
        }

        string allowed = batch is null
            ? $"a number of seconds above 0 and at most {ScratchProfile.MaxCeilingSeconds}, null for the derived ceiling, or an array of those"
            : $"a number of seconds above 0 and at most {ScratchProfile.MaxCeilingSeconds} or null";
        return new McpException($"{key} must be {allowed}; got {KindPhrase(value)}.");
    }

    /// <summary>A JSON value's kind as a noun phrase, "a boolean" or "an array", as <see cref="MatchMode"/> names it.</summary>
    private static string KindPhrase(JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.Number => "a number",
            JsonValueKind.String => "a string",
            JsonValueKind.True or JsonValueKind.False => "a boolean",
            JsonValueKind.Object => "an object",
            JsonValueKind.Array => "an array",
            _ => "null",
        };

    /// <summary>
    /// Checks each array of a scene's options.ceilings: as many values as the scene has batches, a scene played whole having one,
    /// so a one-value array sets it.
    /// </summary>
    /// <exception cref="McpException">An array's length is not the scene's batch count.</exception>
    private static void CheckCeilingCounts(
        Dictionary<string, SceneCeilings> choices,
        Dictionary<string, IReadOnlyList<IReadOnlyList<ScratchStepToken>>> batches
    )
    {
        foreach ((string scene, SceneCeilings choice) in choices)
        {
            if (choice.PerBatch is not { } values)
            {
                continue;
            }

            int count = batches.TryGetValue(scene, out IReadOnlyList<IReadOnlyList<ScratchStepToken>>? own) ? own.Count : 1;
            if (values.Count != count)
            {
                throw new McpException($"ceilings for {scene}: {values.Count} values for {count} batches.");
            }
        }
    }

    /// <summary>
    /// Checks options.memoryCeilings: each key a planned scene, each value a number of megabytes from 64 to 1048576.
    /// </summary>
    /// <exception cref="McpException">A key names no scene of the plan, or a value is outside [64, 1048576].</exception>
    private static void CheckMemoryCeilings(Dictionary<string, double>? ceilings, List<string> resPaths)
    {
        if (ceilings is null)
        {
            return;
        }

        List<string> names = [.. resPaths.Select(Path.GetFileNameWithoutExtension).Select(name => name!)];
        foreach ((string scene, double megabytes) in ceilings)
        {
            if (!names.Contains(scene))
            {
                throw new McpException(
                    $"options.memoryCeilings scene '{scene}' is not in the plan; its scenes are {string.Join(", ", names)}. Pass one "
                        + "of those, or leave the scene unbounded."
                );
            }

            if (!ScratchProfile.IsMemoryCeiling(megabytes))
            {
                throw new McpException(
                    $"options.memoryCeilings.{scene} must be a number of megabytes at least "
                        + $"{ScratchProfile.MinMemoryCeilingMegabytes} and at most {ScratchProfile.MaxMemoryCeilingMegabytes}; "
                        + $"got {megabytes.ToString(CultureInfo.InvariantCulture)}."
                );
            }
        }
    }

    /// <summary>
    /// The profile's step paces for the scene; when options.pace paces every step, only those that set a guard, each at that pace
    /// and optional, since options.pace does not change a step's guard.
    /// </summary>
    private static IReadOnlyDictionary<string, ScratchPace> StepPaces(ScratchPace? entry, ScratchOptions options) =>
        (entry, options.Pace) switch
        {
            (null, _) => ReadOnlyDictionary<string, ScratchPace>.Empty,
            (_, null) => entry.Steps,
            (_, double pace) => entry
                .Steps.Where(step => step.Value.Guard is not null)
                // Optional: under options.pace a guarded key sets no step's pace, so the "sets no step's pace" warning would be wrong.
                .ToDictionary(step => step.Key, step => new ScratchPace(pace, null) { Guard = step.Value.Guard, Optional = true }),
        };

    /// <summary>The scenes as res:// paths: those given, each checked, or every scene file (.tscn, .scn, .xscn) directly in
    /// scratch.folder by ordinal name.</summary>
    /// <exception cref="McpException">No scenes and no folder, an empty list, a name not in the folder, or a path that is not a scene.</exception>
    private static List<string> ResolveScenes(ProjectProfile profile, IReadOnlyList<string>? scenes)
    {
        if (scenes is { Count: 0 })
        {
            throw new McpException("scenes is empty; pass scene names or res:// paths, or leave scenes out to play every scene in scratch.folder.");
        }

        if (scenes is null)
        {
            string folder = ScratchFolder(profile);
            return [.. FolderScenes(profile.ProjectDir, folder).Select(file => ResPath(folder, file))];
        }

        return [.. scenes.Select(scene => ResolveScene(profile, scene))];
    }

    private static string ResolveScene(ProjectProfile profile, string scene)
    {
        if (scene.StartsWith("res://", StringComparison.Ordinal))
        {
            return PreviewTools.CheckScene(profile.ProjectDir, scene);
        }

        string folder =
            profile.Scratch?.Folder
            ?? throw new McpException(
                $"scene '{scene}' is a name, which run_scratches looks up in scratch.folder, and {profile.FilePath} sets none; pass its "
                    + "res:// path, or add scratch.folder."
            );
        List<string> files = FolderScenes(profile.ProjectDir, folder);
        string? match = files.FirstOrDefault(file => string.Equals(Path.GetFileNameWithoutExtension(file), scene, StringComparison.Ordinal));
        return match is not null
            ? ResPath(folder, match)
            : throw new McpException(
                $"scene '{scene}' is not in the scratch folder {FolderResPath(folder)}; its scenes are "
                    + $"{string.Join(", ", files.Select(Path.GetFileNameWithoutExtension))}. Pass one of those, or a res:// path."
            );
    }

    /// <exception cref="McpException">The profile has no scratch section, or the section no folder.</exception>
    private static string ScratchFolder(ProjectProfile profile)
    {
        if (profile.Scratch is null)
        {
            throw new McpException($"{profile.FilePath} has no scratch section; pass scenes, or add scratch.folder.");
        }

        return profile.Scratch.Folder
            ?? throw new McpException($"{profile.FilePath} (scratch): \"folder\" is not set; pass scenes, or add scratch.folder.");
    }

    /// <summary>The scene files (.tscn, .scn, .xscn) directly in the folder, in ordinal order of their names.</summary>
    /// <exception cref="McpException">
    /// The folder is outside the project, missing, differs in case from the disk, holds no scene, or holds two files of one scene name.
    /// </exception>
    private static List<string> FolderScenes(string projectDir, string folder)
    {
        string directory = Path.GetFullPath(Path.Combine(projectDir, StripRes(folder)));
        string inProject = Path.GetRelativePath(projectDir, directory);
        if (HeadlessTools.IsOutside(inProject) || !Directory.Exists(directory))
        {
            throw new McpException(
                $"scratch.folder \"{folder}\" is not a folder in the project: looked for {directory}. Set it to a folder relative to the "
                    + "project, e.g. \"Scratch\"."
            );
        }

        // Windows finds a case variant, and Godot would then fail to load the scenes by the path as it was typed.
        string onDisk = inProject == "." ? directory : HeadlessTools.OnDiskCase(projectDir, directory);
        if (!string.Equals(onDisk.TrimEnd(Path.DirectorySeparatorChar), directory.TrimEnd(Path.DirectorySeparatorChar), StringComparison.Ordinal))
        {
            throw new McpException(
                $"scratch.folder \"{folder}\" differs in case from the folder on disk, {HeadlessTools.ResOf(projectDir, onDisk)}; use the exact case."
            );
        }

        List<string> files =
        [
            .. Directory
                .EnumerateFiles(directory)
                .Select(file => Path.GetFileName(file))
                .OfType<string>()
                .Where(name => HeadlessTools.SceneExtensions.Contains(Path.GetExtension(name)!, StringComparer.Ordinal))
                .OrderBy(name => Path.GetFileNameWithoutExtension(name), StringComparer.Ordinal)
                .ThenBy(name => Path.GetExtension(name), StringComparer.Ordinal),
        ];
        IGrouping<string?, string>? shared = files
            .GroupBy(file => Path.GetFileNameWithoutExtension(file), StringComparer.Ordinal)
            .FirstOrDefault(group => group.Skip(1).Any());
        if (shared is not null)
        {
            List<string> group = [.. shared];
            string listed = group.Count == 2 ? $"{group[0]} and {group[1]}" : $"{string.Join(", ", group.Take(group.Count - 1))} and {group[^1]}";
            throw new McpException(
                $"scratch.folder {FolderResPath(folder)} holds {listed}, which share the scene name "
                    + $"{Path.GetFileNameWithoutExtension(group[0])}; keep one, or pass res:// paths."
            );
        }

        return files.Count > 0
            ? files
            : throw new McpException($"scratch.folder {FolderResPath(folder)} holds no scene (.tscn, .scn or .xscn): looked in {directory}.");
    }

    /// <exception cref="McpException">The pace is not above 0 and at most the longest wait.</exception>
    private static void CheckPace(double? pace)
    {
        if (pace is { } seconds && !ScratchProfile.IsPace(seconds))
        {
            throw new McpException($"options.pace is {seconds}; it must be a number of seconds above 0 and at most {ScratchProfile.MaxPaceSeconds}.");
        }
    }

    /// <exception cref="McpException">
    /// The time scale is below <see cref="MinTimeScale"/>, whose waits would overflow the deadlines, or above
    /// <see cref="RuntimeTools.MaxTimeScale"/>.
    /// </exception>
    private static void CheckTimeScale(double? timeScale)
    {
        if (timeScale is { } scale && scale is not (>= MinTimeScale and <= RuntimeTools.MaxTimeScale))
        {
            throw new McpException(
                $"options.timeScale must be at least {MinTimeScale.ToString(CultureInfo.InvariantCulture)} and at most "
                    + $"{RuntimeTools.MaxTimeScale.ToString(CultureInfo.InvariantCulture)}; got {scale.ToString(CultureInfo.InvariantCulture)}."
            );
        }
    }

    /// <exception cref="McpException">
    /// options.detailChars is below <see cref="MinDetailChars"/> or above <see cref="MaxDetailChars"/>.
    /// </exception>
    private static void CheckDetailChars(int? detailChars)
    {
        if (detailChars is { } chars && chars is not (>= MinDetailChars and <= MaxDetailChars))
        {
            throw new McpException(
                $"options.detailChars must be at least {MinDetailChars} and at most {MaxDetailChars}; "
                    + $"got {chars.ToString(CultureInfo.InvariantCulture)}."
            );
        }
    }

    /// <summary>The profile's scratch.userArgs, else its top-level userArgs, then options.userArgs.</summary>
    /// <exception cref="McpException">The user arguments hold --scratch-auto.</exception>
    private static List<string> UserArgs(ProjectProfile profile, ScratchProfile scratch, ScratchOptions options)
    {
        List<string> userArgs = [.. scratch.UserArgs ?? profile.UserArgs, .. options.UserArgs ?? []];
        return userArgs.Contains(ScratchAuto, StringComparer.Ordinal)
            ? throw new McpException(
                $"The user arguments hold {ScratchAuto}, which starts the scene's own step clock beside run_scratches' walk. Remove it "
                    + $"from options.userArgs or from {profile.FilePath}."
            )
            : userArgs;
    }

    /// <summary>
    /// The profile's scratch.engineArgs, then options.engineArgs, each refused when it holds a null entry, an argument naming a
    /// display or audio driver, an argument the runner sets itself, or a --resolution Godot cannot read.
    /// </summary>
    /// <exception cref="McpException">
    /// An argument is null, is or, trimmed, is --display-driver or --audio-driver, is or, trimmed, is -- or ++, or is or,
    /// trimmed, starts with --headless, --time-scale or --scratch-auto; or a --resolution has no value, its value is not
    /// WIDTHxHEIGHT, or a side is outside 1 to 16384.
    /// </exception>
    private static List<string> EngineArgs(ProjectProfile profile, ScratchProfile scratch, ScratchOptions options)
    {
        CheckEngineArgs(scratch.EngineArgs, profile.FilePath);
        CheckEngineArgs(options.EngineArgs, "options.engineArgs");
        return [.. scratch.EngineArgs ?? [], .. options.EngineArgs ?? []];
    }

    /// <summary>
    /// Refuses one source's engine arguments: a null entry, one naming a display or audio driver, one the runner sets itself,
    /// or a --resolution Godot cannot read. Each source is checked on its own, so a --resolution whose value sits in the other
    /// source has no value.
    /// </summary>
    /// <exception cref="McpException">
    /// An argument is null, names a driver, is a separator, or starts with an argument the runner sets; or a --resolution cannot
    /// be read.
    /// </exception>
    private static void CheckEngineArgs(IReadOnlyList<string>? engineArgs, string source)
    {
        if (engineArgs is null)
        {
            return;
        }

        if (engineArgs.Any(arg => arg is null))
        {
            throw new McpException($"engineArgs holds a null entry; it came from {source}.");
        }

        if (DriverEngineArg(engineArgs) is { } driverArg)
        {
            throw DriverArgRefusal(driverArg, source);
        }

        if (RefusedEngineArg(engineArgs) is { } arg)
        {
            throw EngineArgRefusal(arg, source);
        }

        try
        {
            _ = GodotCommandLine.RequestedWindowSize(engineArgs);
        }
        catch (SessionException error)
        {
            throw new McpException($"{error.Message} It came from {source}.");
        }
    }

    /// <summary>
    /// The first engine argument the runner cannot take, as it was given: -- or ++, or one that starts with an argument it sets
    /// itself, each compared as Godot trims it before parsing (main/main.cpp:1109).
    /// </summary>
    private static string? RefusedEngineArg(IReadOnlyList<string> engineArgs)
    {
        foreach (string arg in engineArgs)
        {
            string trimmed = arg.Trim();
            if (trimmed is UserArgsSeparator or AlternateUserArgsSeparator)
            {
                return arg;
            }

            if (RunnerEngineArgs.Any(flag => trimmed.StartsWith(flag, StringComparison.Ordinal)))
            {
                return arg;
            }
        }

        return null;
    }

    /// <summary>
    /// The first engine argument naming a display or audio driver, as it was given: Godot compares each whole, with no = form,
    /// and keeps the last one it reads (main/main.cpp:1234, :1287).
    /// </summary>
    private static string? DriverEngineArg(IReadOnlyList<string> engineArgs)
    {
        foreach (string arg in engineArgs)
        {
            if (arg.Trim() is DisplayDriverArg or AudioDriverArg)
            {
                return arg;
            }
        }

        return null;
    }

    /// <summary>The refusal of an engine argument, naming where it came from.</summary>
    private static McpException EngineArgRefusal(string arg, string source) =>
        new(
            $"run_scratches sets --headless and --time-scale itself and puts the scene's own arguments after --, so engineArgs "
                + $"cannot hold {arg}; it came from {source}."
        );

    /// <summary>The refusal of a display or audio driver argument, naming where it came from.</summary>
    private static McpException DriverArgRefusal(string arg, string source) =>
        new(
            $"run_scratches runs every scene headless, and Godot keeps the last driver argument it reads, so engineArgs cannot "
                + $"hold {arg}: the scene would open a window or play sound; it came from {source}."
        );

    /// <exception cref="McpException">options.only is neither "all" nor "red", or is given with background, which never reads it.</exception>
    private static void CheckOnly(ScratchOptions options)
    {
        _ = RedOnly(options.Only);
        if (options.Only is not null && (options.Background ?? false))
        {
            throw new McpException("options.only is not read by a background run; pass only to scratch_status, which returns the run's result");
        }
    }

    /// <summary>Whether only asks for the red steps alone: false for "all" or left out, true for "red".</summary>
    /// <exception cref="McpException">The value is neither "all" nor "red".</exception>
    private static bool RedOnly(string? only) =>
        only switch
        {
            null or ScratchView.All => false,
            ScratchView.Red => true,
            _ => throw new McpException($"only must be \"all\" or \"red\", not \"{only}\""),
        };

    /// <exception cref="McpException">The number of scenes at once is not from 1 to the most.</exception>
    private static void CheckParallel(int? parallel)
    {
        if (parallel is { } count && !ScratchProfile.IsParallel(count))
        {
            throw new McpException($"options.parallel is {count}; it must be a whole number from 1 to {ScratchProfile.MaxParallel}.");
        }
    }

    private static string ResPath(string folder, string fileName)
    {
        string relative = StripRes(folder).Replace('\\', '/').Trim('/');
        return relative.Length == 0 ? $"res://{fileName}" : $"res://{relative}/{fileName}";
    }

    private static string FolderResPath(string folder) => "res://" + StripRes(folder).Replace('\\', '/').Trim('/');

    private static string StripRes(string folder) => folder.StartsWith("res://", StringComparison.Ordinal) ? folder["res://".Length..] : folder;

    /// <exception cref="McpException">The path is empty or holds no project.godot.</exception>
    private static string ProjectDir(string projectPath)
    {
        try
        {
            return SessionRegistry.NormaliseProjectDir(projectPath);
        }
        catch (SessionException e)
        {
            throw new McpException(e.Message, e);
        }
    }
}

/// <summary>
/// One scene's options.ceilings entry: a number of seconds for every batch of it, null for the derived ceiling for every batch,
/// or one value per batch, each a number or null.
/// </summary>
internal sealed record SceneCeilings(double? EveryBatch, IReadOnlyList<double?>? PerBatch)
{
    /// <summary>One batch's ceiling in seconds; null derives it from the batch's played steps.</summary>
    public double? For(int? batch) => PerBatch is { } values ? values[batch ?? 0] : EveryBatch;
}

/// <summary>run_scratches' pace, time scale, user arguments, engine arguments, prepare, whether every scene lists its steps, how
/// many scenes play at once, the prefix for the scenes' session names, and whether a scene plays on past a failed step.</summary>
internal sealed record ScratchOptions(
    [property: Description(
        "Seconds of game time every step plays before the next, above 0 and at most 120, its scratch.pace steps entries "
            + "included; else the profile's scratch.pace for the step, else for the scene, else 0.5. A step whose scene gives a "
            + "GetStepUntil condition ignores its pace: it waits for its condition, and fails as hung once 15 s of load-adjusted time "
            + "pass without it."
    )]
        double? Pace = null,
    [property: Description(
        "Time scale the scenes' games run at, from 0.01 to 100 (default 1): each game launches with --time-scale, so a pace "
            + "of p s of game time takes p / timeScale s of wall time and the ceiling derived from the paces scales with it, while "
            + "a ceiling given by options.ceilings or the profile's scratch.ceilings is fixed seconds and does not; above 1 the "
            + "wait after the last step still lasts p s of wall time. A scene whose profile pace "
            + "entry has \"timeScale\": 1 runs at normal speed."
    )]
        double? TimeScale = null,
    [property: Description("User arguments appended after the profile's scratch.userArgs (else its top-level userArgs); --scratch-auto is refused.")]
        string[]? UserArgs = null,
    [property: Description(
        "Engine arguments placed before -- after the profile's scratch.engineArgs (the top-level engineArgs are not used), both "
            + "after the runner's own --headless and --time-scale; --, ++ and any argument starting with --headless, --time-scale "
            + "or --scratch-auto are refused."
    )]
        string[]? EngineArgs = null,
    [property: Description(
        "Per-scene ceilings of load-adjusted time, scene name to a number of seconds from that scene's first step, null, or an "
            + "array with one entry per batch of the scene: a number sets every batch, null derives each batch's ceiling from its own "
            + "played steps and beats the profile's, and an array sets the batches by their place, refused when its length is not the "
            + "scene's batch count. Each number is above 0 and at most 3600, fixed seconds that options.timeScale does not scale, "
            + "replacing the ceiling derived from the paces, lower or higher. An entry beats the profile's scratch.ceilings, whose own "
            + "entry is a number for both modes or {headless, windowed} and is read for the run's mode; a scene in neither keeps the "
            + "derived ceiling, and a name that is not a planned scene is refused."
    )]
        JsonElement? Ceilings = null,
    [property: Description(
        "{<scene>: megabytes}: stops a scene's game, killed, once its private memory passes that many megabytes (at least 64, at "
            + "most 1048576), checked about once a second while its steps play; beats the profile's scratch.memoryCeilings. Left "
            + "out, a scene has no memory bound."
    )]
        Dictionary<string, double>? MemoryCeilings = null,
    [property: Description(RunOptions.PrepareDescription)] string? Prepare = null,
    [property: Description(
        "true or \"full\" lists every scene's steps and gives every step, green or red, its full detail (error, errors, lines "
            + "with its [scratch] notes): 20 folded errors, 20 lines, 4000 characters. \"compact\" lists every scene's steps too, "
            + "a green step as one line: its index, ok, name, pace or until figures, its status and its [scratch] notes. Without "
            + "details, a red or killed scene still lists every step by its status line, and a failing step carries its error, its first 3 "
            + "errors and 5 lines in 1500 characters, each error message cut at 500. Errors are folded with a count, messages cut "
            + "at 2000 characters with full details."
    )]
        JsonElement? Details = null,
    [property: Description(
        "How many characters of a step's status line and of each of its lines the result keeps, 1 to 20000; else 500. Above 500 "
            + "the step's detail budget grows by the extra characters."
    )]
        int? DetailChars = null,
    [property: Description(
        "How many scenes play at once, 1 to 4; else the profile's scratch.parallel, else 1; never more than the scenes in the run. "
            + "With parallel above 1 and more than one scene, a red or killed scene is "
            + "played once more alone after the others."
    )]
        int? Parallel = null,
    [property: Description(
        "Prefix for the scratch runs' session names, in place of the project folder's: each scene runs as '<session>.scratch-<scene>'. "
            + "Give each worktree's agent its own, so parallel runs are told apart in list_sessions."
    )]
        string? Session = null,
    [property: Description(
        "true plays a scene's next step after one that failed on a pushed error or a matching line, but a step whose own call "
            + "failed (the game gone or stuck) still stops the scene; default false, the scene stops at its first failed step."
    )]
        bool? KeepGoing = null,
    [property: Description(
        "The steps to play, the others never run: an array of tokens (a lone token is a one-item list), each a step index counted "
            + "from 0 (3, or \"3\" spelled plainly), a step's exact name, or an inclusive range of indices (\"2-5\"); a string is read as "
            + "an index first, then a name, then a range. "
            + "The steps play in the order given, a range ascending, each step once at its first place, and one list applies to every "
            + "scene: a token naming no step of a scene turns that scene red before any step plays. A later step that depends on a "
            + "skipped one is the caller's choice. "
            + "An object {\"<Scene>\": [...]} in place of the list gives each scene it names its own list, a scene it leaves out "
            + "playing every step; a step its scene's GetStepHidden(i) marks hidden keeps its index and plays as any other. "
            + "Each scene adds the steps its profile's scratch.setup declares for it and for each selected step to this selection, "
            + "playing them first, ascending (one also selected plays at its given place); its result lists the selected indices as "
            + "selected, in the order given, and the added setup steps as setup."
            + " In the map form a scene's value may be an array of batches, each a list of tokens ({\"Fight\": [[0, \"2-4\"], "
            + "[\"6-9\"]]}): the scene plays once per batch, each in a fresh game, each its own result entry with batch and batches."
    )]
        JsonElement? Steps = null,
    [property: Description(
        "true boots each scene, reads its steps' names (hidden ones marked) and stops its game without playing a step: each "
            + "scene's result is verdict listed with its whole stepList. Refused with steps, capture, watch or background."
    )]
        bool? ListSteps = null,
    [property: Description(
        "true returns at once, once the plan is checked, with {runId, statusFile, logFile, scenes} (scenes the names in play "
            + "order), and the run plays on in the server, ended only by scratch_status {stop: true} or the server's exit, never by "
            + "the call's end. statusFile is <project>/.godot/godot-mcp/scratch-<runId>.json, the run's status rewritten whole at "
            + "each scene's start and end and each step's start; logFile is scratch-<runId>.log beside it, one line per event, each "
            + "starting 'godot-mcp scratch run <runId> ', the last the completion line, matching ^godot-mcp scratch run \\S+ "
            + "finished: (done with passed and the counts, stopped, interrupted, or failed with the error). Read the run with "
            + "scratch_status; open, read and close the files, never hold them open. While it runs, every run_scratches on the "
            + "project is refused. Default false."
    )]
        bool? Background = null,
    [property: Description(
        ScratchTools.OnlyDescription + " Refused with background, which never reads it: pass only to scratch_status, which returns the run's result."
    )]
        string? Only = null,
    [property: Description(
        "{tracks, window?, options?}, as the watch tool takes them, armed on every scene's session after its steps are read and "
            + "before its first step plays, and collected through the game's quit (its exit work's audio voices included; stopped "
            + "is quit, or shutdown with a warning when the final timeline does not come): the scene's result gains watch, the "
            + "timeline watch stop returns. window left out is {gameMs}: the played steps' paces and the wait after the last, in "
            + "game ms, at most 120000; a walk that outlasts the window ends the timeline early, as its stopped says. "
            + "options.call is refused: the runner plays the steps. A watch that does not start, as on a track naming a node the "
            + "scene lacks, is named in the scene's warnings and the scene plays on without it. A result past 20000 characters "
            + "leaves a scene's watch out as it leaves its details out (watchOmitted: true), the whole result in its full file."
    )]
        ScratchWatchOptions? Watch = null,
    [property: Description(
        "true plays each scene in a hidden, off-screen window instead of headless, so screenshots, capture_frames and watch work "
            + "on its session (name it in a background run); paces, untils and verdicts are the same."
    )]
        bool? Windowed = null,
    [property: Description(
        "true keeps each scene's game on the project's own audio driver instead of Godot's Dummy one, so it is heard and an "
            + "AudioEffectRecord capture mixes on the real driver's small blocks; for a windowed run only (refused without "
            + "options.windowed: true, since --headless forces the Dummy driver). Default false."
    )]
        bool? Audible = null,
    [property: Description(
        "{steps?, screenshot: true, folder?}: a screenshot at each named step's moment, for a windowed run only (refused without "
            + "options.windowed: true, since a headless scene draws no frames). steps takes options.steps' tokens, a step index "
            + "counted from 0, a step's exact name or an inclusive range (\"2-5\") (a lone token is a one-item list), for every scene, "
            + "or maps a scene's name to its own list ({\"<Scene>\": steps}, as "
            + "options.steps does; a scene the map leaves out has every played step shot, and a key that is no scene of the run is "
            + "refused); every played step when left out. A step its scene lacks turns the scene red before any step plays. "
            + "When the root's GetStepShotUntil(i) gives a step a condition, the step is shot on the first drawn frame "
            + "that holds it: within its pace for a paced step, before its until is met for a step with a GetStepUntil "
            + "condition; a condition that never holds leaves the step unshot with a warning. Otherwise a step with a "
            + "GetStepUntil condition is shot on the frame its until is met, and a paced step at the end of its pace. The run "
            + "goes on after each shot. Each shot is <project>/.godot/godot-mcp/scratch-<runId>/<scene>/<index>-<step>.png, or "
            + "<options.capture.folder>/<scene>/<index>-<step>.png when given (the step name made file-safe), listed as "
            + "screenshot, its absolute path, in the step's details entry, which a scene with a shot always lists; no preview "
            + "image. With options.capture.folder each scene's run log is copied to <options.capture.folder>/<scene>/ once its game "
            + "has stopped, and the scene's log names that copy. A shot that fails is a warning, never a red step."
    )]
        ScratchCaptureOptions? Capture = null,
    [property: Description(
        "Where each scene's game's user:// lives. \"real\" (the default): Godot's own folder, which every game of the project "
            + "shares. \"scratch\": a folder of each scene's own under the system temp folder, "
            + "<temp>/godot-mcp/userdata-<server pid>-<start ticks>-<session>-<hash>/, made by pointing the game's APPDATA (Linux: "
            + "XDG_DATA_HOME) at it and deleted when the scene's game ends. {\"seed\": \"<folder in the project>\"}: scratch, "
            + "with that folder copied into each scene's user:// first. godot-mcp.json's scratch.userData is used when this is "
            + "left out, else its top-level userData. Refused on macOS."
    )]
        JsonElement? UserData = null,
    [property: Description(
        "true leaves the scene's game running after its last played step (at least one), for a run of one scene in one batch, so "
            + "the other tools can drive the state the steps built: the scene's result says leftUp: true and names its session, "
            + "and stop_project ends it. The game stays up after a red step too, not after a kill or when it quit by itself. Its "
            + "exit is not judged: no exit code, leaks, quit lines or missing expect lines. The memory ceiling ends with the steps. "
            + "With capture.folder its log is not copied, since the game still writes it. Refused with listSteps or watch. "
            + "Default false."
    )]
        bool? LeaveUp = null
);

/// <summary>run_scratches' options.capture: the steps a windowed run takes a screenshot at.</summary>
internal sealed record ScratchCaptureOptions(
    [property: Description(
        "The steps to shoot, written as options.steps' tokens: a step index counted from 0, a step's exact name, or an inclusive "
            + "range of indices (\"2-5\") (a lone token is a one-item list), for every scene; or an object mapping a scene's name to "
            + "its own list, a scene left out having every played step shot. Every played step when left out."
    )]
        JsonElement? Steps = null,
    [property: Description("Must be true: a screenshot at each step's moment.")] bool? Screenshot = null,
    [property: Description(
        "A folder under the checkout's .tmp/ (a path starting .tmp/, such as .tmp/shots), or the main checkout's .tmp named by its "
            + "full path, to write the shots into instead of the run's own folder under .godot/godot-mcp, which later runs prune: "
            + "each shot is <folder>/<scene>/<index>-<step>.png, replacing a file of that name, and the folder is never pruned. "
            + "Each scene's run log is kept there too, under <folder>/<scene>/ and its own name. Use "
            + "one folder per run, since a later run replaces files of the same name and leaves the others. Held to the .tmp "
            + "folders as crop_screenshot's options.path is."
    )]
        string? Folder = null
);

/// <summary>run_scratches' options.watch: the watch every scene's session runs over its steps, as the watch tool's start takes it.</summary>
internal sealed record ScratchWatchOptions(
    [property: Description("As the watch tool's tracks; at least one track.")] WatchTracks? Tracks = null,
    [property: Description(
        "As the watch tool's window: exactly one of {frames} (1 to 7200) or {gameMs} (1 to 120000); left out, the played "
            + "steps' paces and the wait after the last, in game ms, at most 120000."
    )]
        WatchWindow? Window = null,
    [property: Description("As the watch tool's options, without call: {unit, budgetMs}.")] WatchOptions? Options = null
);
