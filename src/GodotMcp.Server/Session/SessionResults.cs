using System.Text.Json.Serialization;
using GodotMcp.Server.Tools;
using Microsoft.Extensions.Logging;

namespace GodotMcp.Server.Session;

/// <summary>
/// A run that launched and whose bridge said hello, the Godot it launched, what the prep did before it, and the file it
/// records to.
/// </summary>
internal sealed record LaunchResult(string Session, string ProjectPath, int ProcessId, bool Quiet, PrepResult Prep, string Godot)
{
    /// <summary>The server's version, to quote when filing an issue.</summary>
    public string Version { get; init; } = ServerVersion.Value;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RecordingResult? Recording { get; init; }

    /// <summary>The game window's size in pixels, as the bridge's hello reported it; left out when the hello carried none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WindowSize? Window { get; init; }

    /// <summary>
    /// Set when the window's size differs from the one --resolution asked for, and when run_editor's open changed files in the
    /// project.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Warning { get; init; }

    /// <summary>The file holding the game's whole output, both streams interleaved; left out when it could not be opened.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Log { get; init; }

    /// <summary>
    /// A scratch run's user data folder, what the game's <c>OS.get_user_data_dir()</c> returns, inside the session's
    /// <c>&lt;system temp&gt;/godot-mcp/userdata-&lt;server pid&gt;-&lt;start ticks&gt;-&lt;session&gt;-&lt;hash&gt;</c> folder; left
    /// out for a run on the real one.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UserDataDir { get; init; }
}

/// <summary>A game window's size in pixels: the client area, without the title bar and borders.</summary>
internal sealed record WindowSize(int Width, int Height)
{
    public override string ToString() => $"{Width}x{Height}";
}

/// <summary>
/// A session's recording, by its <see cref="Mode"/>. A Movie Maker run's (movie): <see cref="Path"/> is the full movie while it
/// is kept (during the run, and after it when there were no marks or the cut failed), <see cref="Clips"/> the files cut from the
/// marks, <see cref="Error"/> why the cut did not finish. A real-time recording's (realtime): <see cref="Path"/> while it runs,
/// with the <see cref="Destination"/> its clip is moved to, then <see cref="Clips"/>, the one .mp4 it finished as (at its
/// destination once moved there), or <see cref="Error"/> when it could not be finished, and the <see cref="Warning"/> its clip
/// carries; <see cref="StartedSeconds"/> is when it started, in whole seconds from the game's launch or attach. A clip that
/// could not be moved to its destination stays in recordings/, which the warning names.
/// </summary>
internal sealed record RecordingResult
{
    public required string Mode { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Path { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Destination { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Clips { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? StartedSeconds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Warning { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; init; }
}

/// <summary>
/// What run_project's prep did: <see cref="Build"/> is up-to-date, built, no-csproj or skipped, or failed for a headless run's
/// prep, which reports a red build instead of refusing (<see cref="ProjectPrep.RunReportingBuildAsync"/>); <see cref="Import"/> is
/// not-needed, done or skipped (both skipped under prepare "never"); the times and log paths are set for a step that ran.
/// </summary>
internal sealed record PrepResult
{
    /// <summary>What a launch with prepare "never" reports.</summary>
    public static PrepResult Skipped { get; } = new() { Build = "skipped", Import = "skipped" };

    /// <summary>
    /// What a launch with prepare "never" reports, with a note on the C# assembly it will load when that is missing or older
    /// than the project's build inputs.
    /// </summary>
    public static PrepResult SkippedFor(string projectDir, ILogger logger) => Skipped with { Note = PrepScan.StaleAssemblyNote(projectDir, logger) };

    public required string Build { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? BuildMs { get; init; }

    /// <summary>
    /// The build's log, <c>.godot/godot-mcp/build.log</c> in the project; left out when no build ran, and the next build
    /// overwrites it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BuildLog { get; init; }

    /// <summary>
    /// The last <c>gate: </c> line of the prep wrapper's log for the build, verbatim: whether it passed, failed or was
    /// stopped, and under which ceiling; left out when the build ran through no prepWrapper, or the wrapper left none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BuildGate { get; init; }

    public required string Import { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ImportMs { get; init; }

    /// <summary>
    /// The import's log, <c>.godot/godot-mcp/import.log</c> in the project; left out when no import ran, and the next import
    /// overwrites it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ImportLog { get; init; }

    /// <summary>
    /// The last <c>gate: </c> line of the prep wrapper's log for the import, verbatim, and the second pass's when the import
    /// ran twice; left out when the import ran through no prepWrapper, or the wrapper left none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ImportGate { get; init; }

    /// <summary>
    /// The .uid and .import files the import created or changed in the project, as res:// paths, sorted; left out when it
    /// changed none or no import ran.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? FilesWritten { get; init; }

    /// <summary>
    /// The .uid and .import files the import deleted from the project, as res:// paths, sorted; left out when it deleted none
    /// or no import ran.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? FilesRemoved { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; init; }
}

/// <summary>
/// A restarted run: the new process, the Godot it launched, the one it replaced and that one's exit code (the wrapper's on
/// Windows; left out while unknown), and what the prep did before the relaunch.
/// </summary>
internal sealed record RestartResult(
    string Session,
    string ProjectPath,
    int ProcessId,
    int PreviousProcessId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? PreviousExitCode,
    PrepResult Prep,
    string Godot
)
{
    /// <summary>The server's version, to quote when filing an issue.</summary>
    public string Version { get; init; } = ServerVersion.Value;

    /// <summary>Whether the replaced run had already ended when the restart began.</summary>
    public required bool PreviousAlreadyExited { get; init; }

    /// <summary>The replaced game's own exit code; left out without a handle on it, or when it could not be read.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public required int? PreviousGameExitCode { get; init; }

    /// <summary>Why the replaced game had to be killed; left out when it quit.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PreviousKillReason { get; init; }

    /// <summary>
    /// The file the new game's output goes on into, the old game's lines and then the marker line before its own; left out
    /// when it could not be opened.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Log { get; init; }

    /// <summary>
    /// How long the replaced game took to exit after the quit request, in wall milliseconds; left out when it was killed or had
    /// already exited. Against the grace (3 s, 30 s for a recording run), it shows a quit coming close to a kill.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PreviousQuitMs { get; init; }

    /// <summary>
    /// The processes the replaced game started and left running when it quit, as "name (pid N)"; a run's were ended, an
    /// editor's that outlived its console wrapper only waited for. Left out when there were none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? PreviousLeftRunning { get; init; }

    /// <summary>The file the new game records to.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RecordingResult? Recording { get; init; }

    /// <summary>The game window's size in pixels, as the bridge's hello reported it; left out when the hello carried none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WindowSize? Window { get; init; }

    /// <summary>
    /// How the replaced game's recording ended: a Movie Maker run's full file or clips, or the clip of the real-time recording
    /// the restart ended.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RecordingResult? PreviousRecording { get; init; }

    /// <summary>
    /// Set when a debugger was attached to the replaced game, whose debug session ended with it, and when the relaunched
    /// window's size differs from the one --resolution asked for; the debugger warning comes first.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Warning { get; init; }
}

/// <summary>
/// How a run or an attached game ended: its exit code (the process the server started, the wrapper's on Windows; null for an
/// attached game, which the server did not start), whether it had to be killed, whether the server's override.cfg was deleted,
/// and for a recording run its full file or its clips.
/// </summary>
internal sealed record StopResult(string Session, string ProjectPath, int? ExitCode, bool Killed, bool OverrideRemoved)
{
    /// <summary>Whether the run had already ended when the stop began: the game quit, crashed or was killed from outside.</summary>
    public required bool AlreadyExited { get; init; }

    /// <summary>
    /// The game's own exit code; null without a handle on it, when it could not be read, or when the game had to be killed,
    /// since the code read after a kill is not the game's own.
    /// </summary>
    public required int? GameExitCode { get; init; }

    /// <summary>Why the game had to be killed; left out when it quit.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? KillReason { get; init; }

    /// <summary>
    /// How long the game took to exit after the quit request, in wall milliseconds; left out when it was killed or had already
    /// exited. Against the grace (3 s, 30 s for a recording run), it shows a quit coming close to a kill.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? QuitMs { get; init; }

    /// <summary>
    /// The processes the game started and left running when it quit, as "name (pid N)"; a run's were ended, an editor's that
    /// outlived its console wrapper only waited for. Left out when there were none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? LeftRunning { get; init; }

    /// <summary>
    /// A Movie Maker run's full file or clips, or the clip of the real-time recording the stop ended or the game's quit left;
    /// left out when there was none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RecordingResult? Recording { get; init; }

    /// <summary>
    /// Set when a debugger was attached to the game, whose debug session ended with it, or when the server held no handle on an
    /// attached game's process, so it could not have killed a game that did not quit, or when the server's override.cfg could
    /// not be removed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Warning { get; init; }

    /// <inheritdoc cref="HostStopResult.GameStillRunning"/>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<int>? GameStillRunning { get; init; }

    /// <summary>Whether the stop also stopped the warm headless host on the session's folder.</summary>
    public bool HeadlessHostStopped { get; init; }

    /// <inheritdoc cref="HostStopResult.Folder"/>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FolderState? Folder { get; init; }
}

/// <summary>
/// How stop_project ended a process session: its exit code when it had already exited (null when the kill-on-close job had
/// to end it, since that code is not the process's own), whether it was running and so killed, and whether it had already
/// exited. The kind is always "process".
/// </summary>
internal sealed record ProcessStopResult(string Session, string ProjectPath, string Kind, int? ExitCode, bool Killed, bool AlreadyExited)
{
    /// <summary>
    /// Set when a process of the session's job was still running as the stop's wait for its end ran out, naming its pid: the
    /// files it holds stay in use until it is gone.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Warning { get; init; }
}

/// <summary>
/// How restart_project restarted a process session: the new process, the one it replaced and that one's exit code (null when
/// the kill-on-close job had to end it, since that code is not the process's own), the command started again, its log, the
/// ready line it met when it waits on one, and the prep it ran again before the relaunch.
/// </summary>
internal sealed record ProcessRestartResult(
    string Session,
    string ProjectPath,
    string Process,
    int ProcessId,
    int PreviousProcessId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? PreviousExitCode,
    IReadOnlyList<string> Command,
    string Log,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ReadyResult? Ready = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProcessPrepResult? Prep = null
)
{
    /// <summary>
    /// The stop of the replaced process's warning, as stop_project reports it: set when a process of its job was still running
    /// as the stop's wait for its end ran out, naming its pid.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Warning { get; init; }
}

/// <summary>
/// A process's prep: the command it ran, its exit code, how long it took in milliseconds, the log its output went to, and the
/// prep wrapper's verdict when it ran through one.
/// </summary>
internal sealed record ProcessPrepResult(IReadOnlyList<string> Command, int Exit, long Ms, string Log)
{
    /// <summary>
    /// The last <c>gate: </c> line of the prep wrapper's log for this prep, verbatim; left out when it ran through no
    /// prepWrapper, or the wrapper left none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Gate { get; init; }
}

/// <summary>
/// What stop_project returns when its projectPath had no session running there: whether it stopped a warm headless host, and
/// whether it removed a dead server's leftover override.cfg and armed.json.
/// </summary>
internal sealed record HostStopResult(string ProjectPath, bool HeadlessHostStopped)
{
    /// <summary>Whether a stale marked override.cfg was removed; left out when false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OverrideRemoved { get; init; }

    /// <summary>Whether a stale armed.json was removed; left out when false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ArmedRemoved { get; init; }

    /// <summary>
    /// Why a file was left in place, one clause a file joined with "; ", preceded by the sentence naming each game in
    /// <see cref="GameStillRunning"/> when there is one; left out when there is neither.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? Warning { get; init; }

    /// <summary>
    /// The pids of the games a stop killed that this call waited for once more and that were still running when its wait
    /// ended, so their project folder stays in use until they are gone; left out when there was none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<int>? GameStillRunning { get; init; }

    /// <summary>
    /// How the stop left the folder, read after it (<see cref="FolderHolders.After"/>); left out of a result built by a caller
    /// that does not read it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FolderState? Folder { get; init; }
}

/// <summary>A game attach_project reached: its bridge said hello, and whether it was told to park its window.</summary>
internal sealed record AttachResult(string Session, string ProjectPath, bool Quiet)
{
    /// <summary>The server's version, to quote when filing an issue.</summary>
    public string Version { get; init; } = ServerVersion.Value;

    /// <summary>The game window's size in pixels, as the bridge's hello reported it; left out when the hello carried none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WindowSize? Window { get; init; }

    /// <summary>The process id of the dormant game the attach joined; left out when it waited for a game launched after the call.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? JoinedPid { get; init; }
}

/// <summary>
/// How detach_project left the project: the game still runs; whether the server's override.cfg was deleted, and the real-time
/// recording the detach ended.
/// </summary>
internal sealed record DetachResult(string Session, string ProjectPath, bool OverrideRemoved)
{
    /// <summary>
    /// The real-time recording the detach ended, or one that ended on its own, its clip finished; left out when there was none,
    /// its clip was already returned, or its start was still in flight.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RecordingResult? Recording { get; init; }

    /// <summary>Set when the server's override.cfg could not be removed, naming why; left out otherwise.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Warning { get; init; }
}

/// <summary>An armed folder, as arm_project and list_sessions report it: its settings and the dormant games waiting on it.</summary>
internal sealed record ArmState(string ProjectPath, bool Quiet, bool ShutOutRealGamepads, bool Mute, IReadOnlyList<DormantGame> Dormant);

/// <summary>How disarm_project left the project: whether the server's override.cfg was deleted.</summary>
internal sealed record DisarmResult(string ProjectPath, bool OverrideRemoved);

/// <summary>
/// A warm headless host, as list_sessions reports it: its folder, its process, when it started (UTC), how many headless
/// requests it has taken, and the whole seconds since its last reply (0 while it runs one).
/// </summary>
internal sealed record HeadlessHostInfo(string ProjectPath, int Pid, DateTimeOffset StartedAt, int Requests, int IdleSeconds);

/// <summary>
/// What list_sessions returns: the sessions it was asked for, ordered by name, this server's armed folders, and its warm
/// headless hosts, ordered by folder.
/// </summary>
internal sealed record SessionList(IReadOnlyList<SessionInfo> Sessions, IReadOnlyList<ArmState> Armed, IReadOnlyList<HeadlessHostInfo> HeadlessHosts)
{
    /// <summary>Who holds the folder list_sessions was given as projectPath; left out when it was given none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FolderHoldersView? Holders { get; init; }
}

/// <summary>
/// Who holds a folder's override.cfg and armed.json, as list_sessions with projectPath reports it (<see cref="FolderHolders.Inspect"/>):
/// each file's state, every entry of their owners lines, this server's live sessions on the folder and whether it armed it,
/// and whether stop_project with this projectPath would remove a file, with the reason when it would keep one. "Would
/// remove" means the owners judge the file stale; a handle another process holds open at stop time, or a busy owners list,
/// still keeps it.
/// </summary>
internal sealed record FolderHoldersView(
    string ProjectPath,
    string OverrideCfg,
    string ArmedJson,
    IReadOnlyList<HolderEntry> Owners,
    IReadOnlyList<string> Sessions,
    bool Armed,
    bool StopProjectWouldRemove
)
{
    /// <summary>
    /// Why stop_project would remove nothing, or which file it would keep and why, the clauses joined with "; "; left out when it
    /// would remove every file there is.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; init; }
}

/// <summary>
/// One entry of a file's owners line: the file, the owner's pid and start time (UTC), whether it still runs, whether it is this
/// server, its server version when its executable runs from an installed version folder, and whether the entry reads as an
/// owner at all. An entry that does not has no pid or start time, counts as running (stop_project keeps its file), and carries
/// its text as <see cref="Entry"/>.
/// </summary>
internal sealed record HolderEntry(
    string File,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Pid,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? StartedAt,
    bool Alive,
    bool ThisServer,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ServerVersion,
    bool Readable
)
{
    /// <summary>The entry's text when it does not read as an owner; left out otherwise.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Entry { get; init; }
}

/// <summary>
/// How stop_project left the folder: clean when neither override.cfg nor armed.json is left in it, else the live owners of the
/// file left (none when nothing that reads as a running owner keeps it).
/// </summary>
internal sealed record FolderState(bool Clean, IReadOnlyList<FolderHolder> Holders)
{
    /// <summary>A folder with neither file left.</summary>
    public static FolderState NothingLeft { get; } = new(true, []);

    public bool Equals(FolderState? other) => other is not null && Clean == other.Clean && Holders.SequenceEqual(other.Holders);

    public override int GetHashCode() => HashCode.Combine(Clean, Holders.Count);
}

/// <summary>
/// A live owner of a file stop_project left: the file, its pid, start time (UTC), server version when known, and whether it is
/// this server.
/// </summary>
internal sealed record FolderHolder(
    string File,
    int Pid,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? StartedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ServerVersion,
    bool ThisServer
);

/// <summary>
/// The latest run's state and a page of each stream: its lines, and the number of the first of them (null when there are
/// none), to pass as before for the page ahead of it.
/// </summary>
internal sealed record DebugOutput
{
    public string? Session { get; init; }

    public string? ProjectPath { get; init; }

    public bool Running { get; init; }

    public int? ExitCode { get; init; }

    public IReadOnlyList<string> Stdout { get; init; } = [];

    public IReadOnlyList<string> Stderr { get; init; } = [];

    public long? StdoutFirstLine { get; init; }

    public long? StderrFirstLine { get; init; }

    public long StdoutTotalLines { get; init; }

    public long StderrTotalLines { get; init; }

    /// <summary>
    /// The file holding the run's whole output, both streams interleaved as they arrived, of which the streams above are the
    /// newest page; left out when there is no run yet, when its file could not be opened, and for a process session, whose own
    /// <c>log</c> names its file.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Log { get; init; }
}
