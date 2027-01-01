using System.ComponentModel;
using System.Text.Json;
using GodotMcp.Server.Session;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace GodotMcp.Server.Tools;

/// <summary>Running and stopping a Godot project, attaching to one started elsewhere, and reading its output.</summary>
[McpServerToolType]
internal sealed class ProjectTools(SessionRegistry sessions)
{
    private const int MaxDebugLines = GodotRun.OutputCapacity;
    private const int MaxAttachWaitSeconds = 600;

    /// <summary>What run_project's and attach_project's descriptions say about the machine's own gamepads.</summary>
    internal const string RealPadsNote =
        "By default the machine's real gamepads stay live and feed the same actions and ui_* bindings as the gamepad tools' "
        + "injected pad; shutOutRealGamepads keeps them out.";

    /// <summary>What the shutOutRealGamepads option does, without its default.</summary>
    internal const string ShutOutEffect =
        "Keep the machine's real gamepads out of the game, so only the gamepad tools' injected pad reaches it: the bridge "
        + "marks the game unfocused, at startup and again after every real focus change, and Godot then drops real pad input. "
        + "Costs: the game's nodes receive application focus-out notifications (a game that pauses or mutes on focus loss "
        + "will), held injected keys are released on each real focus change, and held injected pad buttons and axes are sent "
        + "again after it, so their actions fire again.";

    /// <summary>The shutOutRealGamepads option, for run_project's and arm_project's options.</summary>
    internal const string ShutOutDescription = ShutOutEffect + " Default false.";

    /// <summary>What attach_project's and arm_project's quiet option does, without its default.</summary>
    internal const string AttachQuietEffect =
        "Park the game's window off-screen and unfocused and cap it at 60 fps, as run_project's quiet does, and mute it as "
        + "mute does. The window opens windowed and the project's application/config/project_settings_override file is not "
        + "read, as on a run. Only a launcher can hide a window fully, so it still shows for a moment as the game starts.";

    /// <summary>arm_project's quiet option.</summary>
    internal const string AttachQuietDescription = AttachQuietEffect + " Default false.";

    /// <summary>What run_project's, attach_project's and arm_project's mute option does, without its default.</summary>
    internal const string MuteEffect =
        "Silence the game by muting its Master audio bus through the bridge, for the whole session: the bus is muted again "
        + "whenever the game unmutes it. Independent of quiet, which silences the game unless options.audible keeps its real audio "
        + "driver.";

    /// <summary>What attach_project's quiet and shutOutRealGamepads are when left out.</summary>
    internal const string ArmedDefault = " Left out on an armed folder, the arm's value; else false.";

    /// <summary>The session parameter of every tool that addresses an existing session.</summary>
    internal const string SessionDescription =
        "The session's name, as run_project, run_editor or attach_project returned it. Pass it on every call: it may be omitted only "
        + "while one session is live, or only one exists, and another agent's game can start at any time.";

    /// <summary>The session parameter of run_project's options and attach_project, which name a new session.</summary>
    internal const string NewSessionDescription =
        "The new session's name, 1 to 64 characters of letters, digits, '.', '_' and '-'; the project folder's name when "
        + "left out. A live name is refused; a new name starts another session alongside the live ones.";

    /// <summary>What run_project's and attach_project's descriptions say about running several sessions.</summary>
    internal const string SessionsNote =
        " Several sessions can be live at once, on one project folder or several, each under its own name: a live name is "
        + "refused, a new name starts another session, and a name whose session has ended is reused. The other tools take "
        + "session to pick one: pass the returned session on every call, since another agent's game can start at any time "
        + "and a call without one is then refused; list_sessions lists them.";
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [McpServerTool(Name = "run_project", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description(
        "Runs a Godot project with the godot-mcp bridge injected through a temporary override.cfg (never project.godot), "
            + "and returns once the bridge has connected; stop_project ends the session. A godot-mcp.json beside project.godot "
            + "supplies launch defaults and presets (see options.preset). The result's window {width, height} is the game window's "
            + "size in pixels; a --resolution is given exactly, even one larger than the screen, and a window that still differs "
            + "from it adds a warning. The result's log is the file holding the game's whole output, stdout and stderr interleaved "
            + "as they arrive; get_debug_output pages the last 500 lines of each stream."
            + SessionsNote
            + " "
            + RealPadsNote
    )]
    public async Task<string> RunProjectAsync(
        [Description("The folder that holds the project's project.godot.")] string projectPath,
        [Description(
            "A scene to run instead of the main scene, e.g. res://levels/test.tscn; passed as --scene, so any extension a loader of "
                + "the project reads as a scene runs."
        )]
            string? scene = null,
        [Description("Arguments for the game, passed after --; the game reads them with OS.get_cmdline_user_args().")] string[]? userArgs = null,
        [Description(
            "Arguments for the engine, placed before --, e.g. [\"--resolution\", \"1280x720\"]. The last --resolution (after "
                + "godot-mcp.json's resolution) sets the window's exact size, 1 to 16384 pixels a side."
        )]
            string[]? engineArgs = null,
        [Description(
            "{quiet, audible, mute, shutOutRealGamepads, session, prepare, preset, record, dropIdle, repickHover, env, "
                + "projectSettings, userData}; when left "
                + "out, quiet is true unless godot-mcp.json sets it, audible is false, "
                + "mute and shutOutRealGamepads are false, prepare is auto (a stale C# assembly is built and "
                + "missing or outdated imports are run first; the result's prep says what was done), no preset is used, the session is named by "
                + "the preset's session, else after the project folder, record is false (with record, the result's recording.path "
                + "is the movie), dropIdle is false, repickHover is true, env gives the game no extra environment variables, and "
                + "projectSettings sets no project setting (when given, {\"section/key\": value} is written into the bridge's "
                + "override.cfg for the run, after project.godot, and sessions on one folder must give the same ones), and userData is "
                + "real (\"scratch\" gives the game a user:// of the session's own, deleted when the session ends; the result's "
                + "userDataDir names it)."
        )]
            RunOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        RunOptions chosen = options ?? new RunOptions();
        LaunchResult result = await RunAsync(() =>
        {
            ProfileLaunch launch = ProfileFor(projectPath).Merge(scene, userArgs ?? [], engineArgs ?? [], chosen);
            return sessions.LaunchAsync(launch.Request, launch.Session, cancellationToken);
        });
        return JsonSerializer.Serialize(result, Json);
    }

    [McpServerTool(Name = "run_editor", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description(
        "Opens a Godot project in the Godot editor with the godot-mcp bridge inside it, and returns once the editor has finished "
            + "its first scan and the bridge has connected. The runtime tools (get_ui_elements, click, hover, drag, scroll, "
            + "type_text, key, take_screenshot, wait_for, get_scene_tree with node, inspect_node, get_errors, get_debug_output, "
            + "run_script, call_method) then act on the editor's own windows; preview_scene and frame_control are refused. "
            + "The server writes nothing into the project (no override.cfg); the editor itself may, as any editor open does (a "
            + "project.godot it normalises, .uid files it adds). list_sessions names the session's "
            + "kind editor. stop_project closes it through the editor's own close request, and refuses while the editor has "
            + "unsaved scenes unless discard: true; restart_project does not restart it."
            + SessionsNote
    )]
    public async Task<string> RunEditorAsync(
        [Description("The folder that holds the project's project.godot.")] string projectPath,
        [Description("A scene to open in the editor beside the scenes it restores, e.g. res://main.tscn; passed as --scene.")] string? scene = null,
        [Description(
            "{quiet, session, prepare}; when left out, quiet is true, the session is named after the project folder, and prepare "
                + "is auto (a stale C# assembly is built and missing or outdated imports are run first; the result's prep says what "
                + "was done)."
        )]
            EditorOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        EditorOptions chosen = options ?? new EditorOptions();
        LaunchRequest request = new(
            projectPath,
            scene,
            EngineArgs: [],
            UserArgs: [],
            chosen.Quiet,
            ShutOutRealGamepads: false,
            chosen.ShouldPrepare()
        );
        LaunchResult result = await RunAsync(() => sessions.LaunchEditorAsync(request, chosen.Session, cancellationToken));
        return JsonSerializer.Serialize(result, Json);
    }

    [McpServerTool(Name = "attach_project", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description(
        "Attaches to a Godot game that run_project does not start (a second client, a --server run, a smoke script, the "
            + "editor's Play button). On a folder arm_project has armed, it joins a game already running there whose bridge "
            + "waits dormant: the only one, or the one options.pid names when several wait (the result's joinedPid says which). "
            + "Otherwise it injects the bridge through a temporary override.cfg plus a one-use attach file under "
            + ".godot/godot-mcp/, then blocks until a game started on the project connects, or waitSeconds pass. Only a game "
            + "that starts after the files are written attaches, so start the launch in the background, delayed a second or "
            + "two (e.g. Start-Sleep 2; godot --path <project>), just before this call, or launch within waitSeconds after it; "
            + "or arm the folder before the game starts. "
            + "The runtime tools then work as with run_project; get_debug_output does not (the game's own console has its "
            + "output). detach_project ends the session leaving the game running; stop_project ends it and quits the game. The result's window "
            + "{width, height} is the game window's size in pixels."
            + SessionsNote
            + " "
            + RealPadsNote
    )]
    public async Task<string> AttachProjectAsync(
        [Description("The folder that holds the project's project.godot.")] string projectPath,
        [Description("How long to wait for the game's bridge to connect, 1 to 600 seconds, load-adjusted.")] int waitSeconds = 60,
        [Description(
            "{quiet, mute, shutOutRealGamepads, session, pid}; when left out, quiet, mute and shutOutRealGamepads take the values the "
                + "folder was armed with, else false, the session is named after the project folder, and the only dormant game on the "
                + "folder is joined (with none, the attach waits for a launch)."
        )]
            AttachOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        if (waitSeconds is < 1 or > MaxAttachWaitSeconds)
        {
            throw new McpException($"waitSeconds must be 1 to {MaxAttachWaitSeconds}; got {waitSeconds}.");
        }

        AttachOptions chosen = options ?? new AttachOptions();
        AttachRequest request = new(
            projectPath,
            chosen.Session,
            TimeSpan.FromSeconds(waitSeconds),
            chosen.ShutOutRealGamepads,
            chosen.Quiet,
            chosen.Pid
        )
        {
            Mute = chosen.Mute,
        };
        AttachResult result = await RunAsync(() => sessions.AttachAsync(request, cancellationToken));
        return JsonSerializer.Serialize(result, Json);
    }

    [McpServerTool(Name = "arm_project", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description(
        "Arms a project folder so a game already running on it can be joined: every game started on the folder from now until "
            + "disarm_project (by a script, a launcher, the editor's Play button or by hand) carries a dormant bridge that "
            + "attach_project can join. A game already running before this call has no bridge and cannot be joined; relaunch it. "
            + "Writes the bridge's override.cfg and .godot/godot-mcp/armed.json; the override.cfg stays until disarm_project or "
            + "the server exits, through detaches and stops. Arming again with the same options changes nothing; other options "
            + "are refused until disarm_project, and so are a quiet or shutOutRealGamepads that differ from the live sessions' on "
            + "the folder. The "
            + "result's dormant lists the games waiting to be joined, each {pid, startedAt}."
    )]
    public async Task<string> ArmProjectAsync(
        [Description("The folder that holds the project's project.godot.")] string projectPath,
        [Description(
            "{quiet, mute, shutOutRealGamepads}, as attach_project's options take them; all false when left out. An attach on "
                + "the folder while it is armed must use the same quiet and shutOutRealGamepads; its mute may differ."
        )]
            ArmOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        ArmOptions chosen = options ?? new ArmOptions();
        ArmState result = await RunAsync(() =>
            sessions.ArmAsync(projectPath, new ArmSettings(chosen.Quiet, chosen.ShutOutRealGamepads, chosen.Mute), cancellationToken)
        );
        return JsonSerializer.Serialize(result, Json);
    }

    [McpServerTool(Name = "disarm_project", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description(
        "Disarms a folder arm_project armed: removes .godot/godot-mcp/armed.json (unless another server has armed the folder "
            + "too), and the override.cfg unless a live session uses the folder. Dormant games stop waiting and can no longer be "
            + "joined; attached sessions stay attached. overrideRemoved says whether the override.cfg was deleted."
    )]
    public async Task<string> DisarmProjectAsync([Description("The folder that holds the project's project.godot.")] string projectPath)
    {
        DisarmResult result = await RunAsync(() => Task.FromResult(sessions.Disarm(projectPath)));
        return JsonSerializer.Serialize(result, Json);
    }

    [McpServerTool(Name = "detach_project", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description(
        "Ends a session attach_project started: closes the connection and removes the injected override.cfg, unless another "
            + "live session uses the project folder or it is armed. The game keeps running; its bridge goes idle, or dormant "
            + "again on an armed folder, where attach_project can join it again. A real-time recording (record_mark) of the game "
            + "is ended at the detach and its clip finished before it returns, reported as recording {mode: realtime, clips: "
            + "[path], startedSeconds, warning?, error?} as stop_project reports it; one that ended on its own (maxSeconds) and "
            + "was not yet returned is reported the same way. recording is left out when no real-time recording ran, its clip "
            + "was already returned, or its start was still in flight. warning says when the override.cfg could not be removed "
            + "(another process holding it open), which does not fail the detach; stop_project with projectPath on the folder, "
            + "or the server's exit, removes it later. warning is left out when there is none."
    )]
    public async Task<string> DetachProjectAsync(
        [Description(SessionDescription)] string? session = null,
        CancellationToken cancellationToken = default
    )
    {
        DetachResult result = await RunAsync(() => sessions.DetachAsync(session, cancellationToken));
        return JsonSerializer.Serialize(result, Json);
    }

    [McpServerTool(Name = "stop_project", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description(
        "Stops a session run_project or attach_project started (asks the game to quit, kills it after 3 s, or after 30 s for a recording run, "
            + "whose quit finalises its movie) and removes the injected override.cfg, unless another live session uses the "
            + "project folder or it is armed. exitCode is the process the server started (on Windows the console wrapper); gameExitCode is the "
            + "game's own, null when unreadable or when the game had to be killed; alreadyExited is true when the run had ended "
            + "before the stop (the game quit, crashed or was killed from outside). killed is true only when the game itself had "
            + "not exited, and killReason then says why (it did not answer a ping, did not answer the quit request, or was still "
            + "shutting down when the time ran out); quitMs is how long a game that quit took to exit after the request, against "
            + "that 3 s grace. A game that quit but left processes it started running is not killed: those processes are ended "
            + "and listed in leftRunning as \"name (pid N)\" (those of an editor session that outlive its console wrapper are "
            + "only waited for and listed). "
            + "For a recording run the result's recording is {mode: movie, path} (the full "
            + "movie, kept when there were no marks), or {mode: movie, clips} (one file per record_mark start-stop pair, cut "
            + "with ffmpeg; the full movie is then deleted), plus error with path when the cut could not be made. In any other "
            + "session a real-time recording (record_mark) is ended at the stop, before the game is asked to quit, and its clip "
            + "finished: recording is {mode: realtime, clips: [path], startedSeconds (whole seconds from the launch or attach "
            + "to the recording's start), warning?}, or {mode: realtime, startedSeconds, error} when the clip could not be "
            + "finished, which does not fail the stop. One that ended on its own (maxSeconds, or the game quitting) is "
            + "returned by the next stop_project, unless record_mark stop took it first. A game a debugger is attached to is "
            + "stopped all the same, and "
            + "the result's warning says its debug session ended with it. An attached session's game is asked to quit and killed "
            + "after 3 s in the same way; its exitCode is null, gameExitCode is the game's own, and the session is gone afterwards. "
            + "detach_project leaves an attached game running instead. A process session (run_process) is terminated at once with "
            + "everything it started: its result is {session, projectPath, kind: \"process\", exitCode (null when it had to be "
            + "killed), killed, alreadyExited}, and it stays listed as stopped. Stopping a session also stops the warm headless host "
            + "on its folder (the Godot the headless tools keep running on a GDScript project) if it is idle, and "
            + "headlessHostStopped says whether one was stopped; a warm host busy with a headless call is left running. With "
            + "projectPath it stops that folder's warm headless host, waiting for a headless call running on it, and the session "
            + "running there, if one does (with session too, both must name the same folder). With projectPath and no session "
            + "running there, it also clears a dead server's leftover override.cfg and armed.json: each is removed only when "
            + "every godot-mcp server it names has exited, and an override.cfg without godot-mcp's marker is never touched. "
            + "The result is then {projectPath, headlessHostStopped, overrideRemoved?, armedRemoved?, warning?}, the warning "
            + "naming each file left in place and why; with nothing stopped or removed the call is refused with the same "
            + "reasons. A warm host holds its folder, so stop it this way before renaming or deleting the folder, as when "
            + "removing a worktree. Calling it again on the folder (with projectPath, or naming the stopped session) waits once "
            + "more for what a stop left running: a game it killed, which it kills again, and a process the quit game left, "
            + "which it never kills; one still running after that wait too is listed by pid in gameStillRunning, and the "
            + "warning says the folder stays in use until it is gone. A process the quit game left that Windows refuses to open is "
            + "listed there too, without being waited for. A killed game the run could not open is killed and "
            + "waited for then if a process with its pid started between the launch and its hello, and listed in "
            + "gameStillRunning when it still cannot be opened. An editor "
            + "session (run_editor) is closed through the editor's own close request and killed if it has not exited after "
            + "10 s; while the editor has unsaved scenes the stop is refused, naming them, unless discard is true, which kills "
            + "the editor at once with killReason \"discarded\". Every result but a process session's carries folder, read "
            + "after the stop: {clean (true when neither override.cfg nor armed.json is left in the folder), holders (the live "
            + "owners of the file left, each {file, pid, startedAt (UTC), serverVersion (left out when unknown), thisServer}; "
            + "empty when clean, or when what keeps the file is not a running owner)}."
    )]
    public async Task<string> StopProjectAsync(
        [Description(SessionDescription)] string? session = null,
        [Description(
            "The project folder to free: stops its warm headless host and the session running there, if one does. Leave it "
                + "out to stop a session by name."
        )]
            string? projectPath = null,
        [Description(
            "For an editor session: close it without saving its unsaved scenes, killing the editor. Default false, which refuses "
                + "the stop while the editor has unsaved scenes. Other sessions ignore it."
        )]
            bool discard = false,
        CancellationToken cancellationToken = default
    )
    {
        object result = projectPath is null
            ? await RunAsync(() => sessions.StopAnyAsync(session, discard, cancellationToken))
            : await RunAsync(() => sessions.StopFolderAsync(projectPath, session, discard, cancellationToken));
        return JsonSerializer.Serialize(result, Json);
    }

    [McpServerTool(Name = "restart_project", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description(
        "Relaunches a session run_project started, with the scene, arguments and options it was launched with, keeping the "
            + "session: its name, its errors (seq keeps counting) and its debug output, where a marker line separates the old "
            + "game's lines from the new one's, and its output file goes on into the new game's; the result's log names it. First, "
            + "while the old game still runs, a stale C# assembly is built and missing or "
            + "outdated "
            + "imports are run, as run_project does; a failed build or import is an error and leaves the old game running. Then "
            + "the old game is stopped as stop_project stops it (with its warning when a debugger was attached to it), and the "
            + "new one started. A session whose game has quit or been "
            + "stopped is started again. previousExitCode is the old run's process the server started (on Windows the console "
            + "wrapper), previousGameExitCode the old game's own (both left out when unknown, and previousGameExitCode also when "
            + "the old game had to be killed); previousAlreadyExited is true when "
            + "the old run had ended before the restart. previousKillReason, previousLeftRunning and previousQuitMs say how the old "
            + "game was stopped, as stop_project's killReason, leftRunning and quitMs do. The result's window {width, height} is "
            + "the relaunched game window's size, and a window that differs from --resolution adds to warning, as run_project's. "
            + "To change the scene or arguments, use "
            + "stop_project then run_project. A recording run "
            + "records the new game to a new file (recording.path); the old game's recording is finished as stop_project "
            + "finishes it and returned as previousRecording. A real-time recording (record_mark) of the old game is ended "
            + "before it is stopped and its clip returned as previousRecording {mode: realtime, clips: [path], startedSeconds, "
            + "warning?, error?}; the new game does not record until record_mark start. An attached session cannot be restarted. "
            + "On a process session (run_process), it stops the program and starts its stored command and arguments again; "
            + "options.prepare does not apply, and previousExitCode is left out when the kill-on-close job had to end the old process."
    )]
    public async Task<string> RestartProjectAsync(
        [Description(
            "{prepare}; when left out, prepare is auto (a stale C# assembly is built and missing or outdated imports are run first; the "
                + "result's prep says what was done)."
        )]
            RestartOptions? options = null,
        [Description(SessionDescription)] string? session = null,
        CancellationToken cancellationToken = default
    )
    {
        bool prepare = (options ?? new RestartOptions()).ShouldPrepare();
        object result = await RunAsync(() => sessions.RestartAsync(session, prepare, cancellationToken));
        return JsonSerializer.Serialize(result, Json);
    }

    [McpServerTool(Name = "get_debug_output", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description(
        "The newest stdout and stderr lines of a session's run (the current or the last one under its name), whether it is "
            + "still running, and its exit code. Lines are numbered from 1 across everything a stream has printed; "
            + "stdoutFirstLine and stderrFirstLine give the number of the first line returned, to pass as before for the lines "
            + "ahead of it (the server keeps the last 500 of each stream). A line longer than 1000 characters is cut, ending "
            + "\"… (+N chars)\". The result's log is the file holding the run's whole output, both streams interleaved as they "
            + "arrive, which does not roll off. An attached session has no captured output."
    )]
    public string GetDebugOutput(
        [Description("How many lines of each stream to return, 1 to 500.")] int limit = 100,
        [Description("Return the lines just before this line number (in each stream) instead of the newest.")] long? before = null,
        [Description(SessionDescription)] string? session = null
    )
    {
        if (before < 1)
        {
            throw new McpException($"before must be a line number, 1 or more; got {before}.");
        }

        try
        {
            DebugOutput output = sessions.GetDebugOutput(session, Math.Clamp(limit, 1, MaxDebugLines), before);
            return JsonSerializer.Serialize(output, Json);
        }
        catch (SessionException e)
        {
            throw new McpException(e.Message, e);
        }
    }

    [McpServerTool(Name = "list_sessions", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description(
        "Lists the server's live sessions, ordered by name: each one's name, project folder, kind (run, attach or process), "
            + "whether it is live, its processId (the process run_project started, on Windows the Godot_console wrapper that "
            + "stop_project ends; for a process session the program run_process started; null for an attached game) and its "
            + "gameProcessId (the game's own process, the one a debugger attaches to; null until the game's bridge has connected, "
            + "and always null for a process), plus for a recording run its recording: {mode: movie, path} while it "
            + "runs, and once it has ended, stopped or quit, what stop_project returns for it. A real-time recording (record_mark) "
            + "shows as {mode: realtime, path, startedSeconds} while it runs (none while its start is still in flight), and "
            + "once it has ended on its own as what stop_project will return for it, until a stop returns it. A session whose run has ended is kept, "
            + "until its name is reused (detach_project and stop_project remove an attached one), and is listed only with includeStopped. armed "
            + "lists the folders this server has armed (arm_project), ordered by path: each one's projectPath, quiet, "
            + "shutOutRealGamepads, mute and dormant, the games waiting there to be joined, each {pid, startedAt}. "
            + "headlessHosts lists the warm headless hosts, the Godot processes the headless tools keep running, one per "
            + "GDScript project folder, ordered by path: each one's projectPath, pid, startedAt (UTC), requests (the headless "
            + "calls it has taken) and idleSeconds since its last reply (0 while it runs one). A host idle for 5 minutes stops, "
            + "at most 4 run at once (a fifth folder stops the least recently used idle one), and stop_project with "
            + "projectPath stops one. With projectPath, holders says who holds that folder's override.cfg and armed.json, read "
            + "as a snapshot that waits on no lock: {projectPath, overrideCfg (absent, project's own, godot-mcp, in use (another "
            + "process holds it without sharing it, or it is empty while a write is under way) or unreadable (its read failed; "
            + "reason gives the error)), armedJson (absent, godot-mcp, in use or unreadable), owners (every entry of both files' "
            + "owners lines, each {file, pid, "
            + "startedAt (UTC), alive, thisServer, serverVersion (the installed version folder its executable runs from, left "
            + "out when unknown), readable}, an entry that does not read as an owner having no pid, counting as alive and "
            + "carrying its text as entry), sessions (this server's live sessions there), armed (whether this server armed it), "
            + "stopProjectWouldRemove (whether stop_project with that projectPath would remove a file: the owners judge it stale; "
            + "a handle another process holds open at stop time, or a busy owners list, still keeps it), reason (why it "
            + "would remove nothing, or which file it would keep and why; left out when it would remove every file there)}."
    )]
    public string ListSessions(
        [Description("Also list sessions whose run has stopped; they stay until their name is reused.")] bool includeStopped = false,
        [Description(
            "A project folder to report the holders of: who owns its override.cfg and armed.json, and whether stop_project with "
                + "this projectPath would remove them. Leave it out for no holders."
        )]
            string? projectPath = null
    )
    {
        try
        {
            FolderHoldersView? holders = projectPath is null ? null : sessions.Holders(projectPath);
            SessionList listed = new(sessions.List(includeStopped), sessions.ListArmed(), sessions.ListHeadlessHosts()) { Holders = holders };
            return JsonSerializer.Serialize(listed, Json);
        }
        catch (SessionException e)
        {
            throw new McpException(e.Message, e);
        }
    }

    /// <summary>
    /// The project's godot-mcp.json, loaded from the normalised folder. An empty path gets an empty profile, so the launch
    /// reports the empty path itself.
    /// </summary>
    private static ProjectProfile ProfileFor(string projectPath) =>
        string.IsNullOrWhiteSpace(projectPath) ? ProjectProfile.Empty(projectPath) : ProjectProfile.Load(ProjectPaths.Normalise(projectPath));

    private static async Task<T> RunAsync<T>(Func<Task<T>> operation)
    {
        try
        {
            return await operation();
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
}
