using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GodotMcp.Server;

/// <summary>Every message the server logs; all of it goes to stderr.</summary>
internal static partial class Log
{
    /// <summary>The logger for code no caller hands one to: the load clock's sampler, the own-work job and the free-memory read.</summary>
    public static ILogger Ambient { get; set; } = NullLogger.Instance;

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Reading the machine's free memory failed with Win32 error {Error}; the scene's result carries no free-memory figure."
    )]
    public static partial void FreeMemoryReadFailed(ILogger logger, int error);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Reading {Path} for the machine's free memory failed; the scene's result carries no free-memory figure."
    )]
    public static partial void MemoryInfoReadFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Path} carries no {Key} line; the scene's result carries no free-memory figure.")]
    public static partial void MemoryInfoEntryMissing(ILogger logger, string path, string key);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Reading the machine's CPU times failed with Win32 error {Error}; the load clock runs at wall time until a read succeeds."
    )]
    public static partial void LoadSampleFailed(ILogger logger, int error);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Adding a process to {Job} failed with Win32 error {Error}; {Consequence}. Logged once.")]
    public static partial void OwnWorkAdoptFailed(ILogger logger, string job, int error, string consequence);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "The cancel of '{Command}' (request {Request}) went unanswered: {Reason}; the game ends it at its backstopMs."
    )]
    public static partial void CancelUnanswered(ILogger logger, string command, long request, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "batch_drive step {Index} ({Step}) failed with an unexpected exception.")]
    public static partial void BatchStepFailed(ILogger logger, Exception exception, int index, string step);

    [LoggerMessage(Level = LogLevel.Information, Message = "Bridge connection ended: {Reason}")]
    public static partial void BridgeConnectionEnded(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropped a {Length}-byte bridge frame without a numeric id.")]
    public static partial void DroppedFrameWithoutId(ILogger logger, int length);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropped a bridge errors frame: handling it failed.")]
    public static partial void ErrorsFrameDropped(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropped a bridge captured frame: handling it failed.")]
    public static partial void CapturedFrameDropped(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Dropped a {Length}-byte bridge watchFinal frame: no scene's watch awaits one.")]
    public static partial void DroppedWatchFinalFrame(ILogger logger, int length);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "The game in {ProjectDir} quit but its bridge connection was still open after {GraceMs} ms; closing it."
    )]
    public static partial void BridgeCloseGraceExpired(ILogger logger, string projectDir, double graceMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropped a bridge watchFinal frame: handling it failed.")]
    public static partial void WatchFinalFrameFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropped a bridge reply's frames {Read} to {Replied}: handling them failed.")]
    public static partial void ReplyFramesDropped(ILogger logger, long read, long replied, Exception exception);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Dropped the note that the bridge connection ended with a call in flight: handling it failed."
    )]
    public static partial void CallsInFlightDropped(ILogger logger, Exception exception);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The bridge connection of {Session} had not ended {Seconds} s after its game exited; "
            + "the recording is cut without its in-flight note."
    )]
    public static partial void BridgeEndWaitEnded(ILogger logger, string session, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropped the bridge's reply to request {Id}: it timed out or was never sent.")]
    public static partial void DroppedLateReply(ILogger logger, long id);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refused a bridge connection: {Reason}.")]
    public static partial void RefusedBridgeConnection(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "{ProjectDir} is not in a git repository; {FileName} is not added to any exclude file.")]
    public static partial void NotAGitRepository(ILogger logger, string projectDir, string fileName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "git could not be started, so {Directory} is treated as outside any repository.")]
    public static partial void GitUnavailable(ILogger logger, Exception exception, string directory);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "git in {Directory} did not finish {Clause}, so it was stopped with its process tree and counts as a git failure."
    )]
    public static partial void GitTimedOut(ILogger logger, string directory, string clause);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading git's output in {Directory} failed; it counts as a git failure.")]
    public static partial void GitOutputUnreadable(ILogger logger, Exception? exception, string directory);

    [LoggerMessage(Level = LogLevel.Information, Message = "Godot {Pid} runs {Project}; the bridge is connected.")]
    public static partial void RunStarted(ILogger logger, int pid, string project);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Checking process {ProcessId} for a debugger failed in {Call} with Win32 error {Error}; treating it as not debugged."
    )]
    public static partial void DebuggerCheckFailed(ILogger logger, int processId, string call, int error);

    [LoggerMessage(Level = LogLevel.Debug, Message = "The handshake wait ended without a bridge.")]
    public static partial void HandshakeAbandoned(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The bridge did not acknowledge shutdown; waiting for the exit anyway.")]
    public static partial void ShutdownNotAcknowledged(ILogger logger, Exception exception);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The bridge of {ProjectDir} did not answer welcome; the game will not quit by itself if this server dies."
    )]
    public static partial void WelcomeUnanswered(ILogger logger, Exception exception, string projectDir);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The bridge of {ProjectDir} did not answer welcome within {Seconds} s; it will mark the connection when it reads it."
    )]
    public static partial void WelcomeTimedOut(ILogger logger, string projectDir, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Godot for {Project} did not exit after {Grace} of shutdown; killing it.")]
    public static partial void ExitGraceExpired(ILogger logger, string project, string grace);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Killing Godot for {Project} failed; it may have exited already.")]
    public static partial void KillFailed(ILogger logger, Exception exception, string project);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Opening the game's own process {Pid} for {Project} failed; its stop and restart will report no gameExitCode."
    )]
    public static partial void GameHandleFailed(ILogger logger, Exception exception, int pid, string project);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Godot for {Project} was still running {Seconds} s after the kill.")]
    public static partial void StillRunningAfterKill(ILogger logger, string project, double seconds);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Godot (pid {Pid}) for {ProjectDir} was not killed again: the process list gave no process for it, though its open "
            + "handle shows it still runs; the stop only waits for it"
    )]
    public static partial void GameNotKilledAgain(ILogger logger, int pid, string projectDir);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The process session on {Project} ended: {Warning}")]
    public static partial void ProcessEndStillRunning(ILogger logger, string project, string warning);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Could not open process {Pid} of the process session's job on {Project} to wait for it: error {Error}."
    )]
    public static partial void ProcessMemberUnopened(ILogger logger, int pid, string project, int error);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Ending the job of the process session on {Project} failed: error {Error}; closing the job still ends its processes."
    )]
    public static partial void ProcessJobEndFailed(ILogger logger, string project, int error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ending the process session on {Project} failed; it is listed as stopped anyway.")]
    public static partial void ProcessEndFailed(ILogger logger, Exception exception, string project);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "The game for {Project} quit leaving {Processes} running; ending them with its console wrapper."
    )]
    public static partial void GameLeftProcessesRunning(ILogger logger, string project, string processes);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Reading the start time of process {Pid} failed; it is not listed as left running.")]
    public static partial void LeftRunningUnreadable(ILogger logger, Exception exception, int pid);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Reading the start time of process {Pid}, left running by the game, failed; a later stop will not wait for it."
    )]
    public static partial void LeftRunningNotRemembered(ILogger logger, Exception exception, int pid);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Reading the console wrapper's start time for {Project} failed; a later stop cannot tell game {Pid} from another process."
    )]
    public static partial void GameStartWindowUnreadable(ILogger logger, Exception exception, string project, int pid);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Listing processes to find process {Pid}, which a stopped session left, failed.")]
    public static partial void StoppedProcessUnlisted(ILogger logger, Exception exception, int pid);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Opening a full-access handle on process {Pid}, which a stopped session left, failed; the stop holds no handle on it."
    )]
    public static partial void StoppedProcessHandleFailed(ILogger logger, Exception exception, int pid);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Reading process {Pid}, which a stopped session left, failed; it is not taken for the process the session recorded."
    )]
    public static partial void StoppedProcessUnreadable(ILogger logger, Exception exception, int pid);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Opening the stopped game's process (pid {Pid}) was refused; it is reported as unopenable.")]
    public static partial void StoppedGameOpenRefused(ILogger logger, Exception exception, int pid);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Opening the stopped game's process (pid {Pid}) was refused, and another program holds the pid; it counts as gone."
    )]
    public static partial void StoppedGamePidTaken(ILogger logger, Exception exception, int pid);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Opening process {Pid}, which a stopped session's game left, was refused; it is reported as one the stop could not wait for."
    )]
    public static partial void StoppedLeftoverOpenRefused(ILogger logger, Exception exception, int pid);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Opening process {Pid}, which a stopped session's game left, was refused, and another program holds the pid; it counts as gone."
    )]
    public static partial void StoppedLeftoverPidTaken(ILogger logger, Exception exception, int pid);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Listing processes with {Call} failed with Win32 error {Error}; leftRunning may be incomplete.")]
    public static partial void ProcessListFailed(ILogger logger, string call, int error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Godot for {Project} exited; its override.cfg is removed.")]
    public static partial void OverrideRemovedAfterExit(ILogger logger, string project);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "A replaced Godot run on {Project} exited; the session runs a newer one, so its override.cfg stays."
    )]
    public static partial void ReplacedRunExited(ILogger logger, string project);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Stopping the output capture of the replaced Godot run on {Project} failed.")]
    public static partial void OutputCaptureStopFailed(ILogger logger, Exception exception, string project);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Writing the whole output of the run on {Project} to {Path} failed; get_debug_output keeps only the last 500 lines of each stream."
    )]
    public static partial void RunLogUnwritable(ILogger logger, Exception exception, string path, string project);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Writing a run's output to {Path} failed; the rest of its output is not written there, "
            + "and get_debug_output keeps only the last 500 lines of each stream."
    )]
    public static partial void RunLogWriteFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Closing the run output file {Path} failed; its last lines may be missing.")]
    public static partial void RunLogCloseFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Restarted {Project}: Godot {PreviousPid} was stopped and Godot {Pid} runs it now.")]
    public static partial void RunRestarted(ILogger logger, string project, int previousPid, int pid);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing the override.cfg of {Project} after Godot exited failed.")]
    public static partial void OverrideRemovalFailed(ILogger logger, Exception exception, string project);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing the {What} of {Project} after a failed start failed.")]
    public static partial void CleanupFailed(ILogger logger, Exception exception, string what, string project);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Godot for {Project} did not answer a ping within {Seconds} s of load-adjusted time{Backstop}; killing it without a shutdown."
    )]
    public static partial void StopFoundGameStuck(ILogger logger, string project, double seconds, string backstop);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The ping before stopping Godot for {Project} failed; shutting it down as usual.")]
    public static partial void StopPingFailed(ILogger logger, Exception exception, string project);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "'{Tool}' timed out on session {Session} after {Load}; the hang probe found the main thread {Outcome}. {ProcessState}"
    )]
    public static partial void RequestTimedOut(ILogger logger, string tool, string session, string load, string outcome, string processState);

    [LoggerMessage(Level = LogLevel.Information, Message = "Attached to a game on {Project}; the bridge is connected.")]
    public static partial void Attached(ILogger logger, string project);

    [LoggerMessage(Level = LogLevel.Information, Message = "Detached from the game on {Project}; it keeps running.")]
    public static partial void Detached(ILogger logger, string project);

    [LoggerMessage(Level = LogLevel.Information, Message = "Preparing {Project}: checking its C# build and its import.")]
    public static partial void PrepStarted(ILogger logger, string project);

    [LoggerMessage(Level = LogLevel.Information, Message = "Prepared {Project}: build {Build}, import {Import}.")]
    public static partial void PrepFinished(ILogger logger, string project, string build, string import);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Preparing {Project} failed; the game is not started.")]
    public static partial void PrepFailed(ILogger logger, Exception exception, string project);

    [LoggerMessage(Level = LogLevel.Information, Message = "Preparing {Project} was cancelled; the game is not started.")]
    public static partial void PrepCancelled(ILogger logger, Exception exception, string project);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading the prep wrapper's log {Path} failed; its gate verdict is left out.")]
    public static partial void PrepVerdictReadFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "The prep wrapper's marker scan failed the Godot import of {ProjectDir}, which exited 0; judging it by Godot's exit"
    )]
    public static partial void PrepMarkerScanJudged(ILogger logger, string projectDir);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Reading the prep wrapper's log {Path} failed; the import is judged by the wrapper's exit {ExitCode}."
    )]
    public static partial void PrepMarkerScanReadFailed(ILogger logger, Exception exception, string path, int exitCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deleting the headless run's file {Path} failed; it is left behind.")]
    public static partial void HeadlessFileDeleteFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Killing {File} and the processes it started failed; some of them may still run.")]
    public static partial void ToolKillFailed(ILogger logger, Exception exception, string file);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "{File} wrote no output and its process tree used no CPU for {Seconds} s; killing it and the processes it started as stalled."
    )]
    public static partial void ToolStalled(ILogger logger, string file, double seconds);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{File}'s process tree is not in a job of its own, so its CPU cannot be measured: the stall guard is off for this run; "
            + "its ceiling and backstop still apply."
    )]
    public static partial void StallGuardOff(ILogger logger, string file);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{File} was still running {Seconds} s after it was killed.")]
    public static partial void ToolStillRunningAfterKill(ILogger logger, string file, double seconds);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The game on {Project} was still running {Seconds} s after its run ended; its recording is cut anyway."
    )]
    public static partial void GameExitWaitEnded(ILogger logger, Exception exception, string project, double seconds);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The game on {Project} (pid {ProcessId}) could not be watched for its exit; its recording is cut anyway."
    )]
    public static partial void GameExitNotObserved(ILogger logger, Exception exception, string project, int processId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "The game on {Project} (pid {ProcessId}) had already exited when its recording was finished.")]
    public static partial void GameAlreadyExited(ILogger logger, Exception exception, string project, int processId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Started the warm headless host for {Project} (pid {ProcessId}).")]
    public static partial void HeadlessHostStarted(ILogger logger, string project, int processId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stopped the warm headless host for {Project} (pid {ProcessId}): {Reason}.")]
    public static partial void HeadlessHostStopped(ILogger logger, string project, int processId, string reason);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "The warm headless host for {Project} (pid {ProcessId}) ended while idle (its connection closed or it exited); it is dropped."
    )]
    public static partial void HeadlessHostDropped(ILogger logger, string project, int processId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "The warm headless host for {Project} did not answer its shutdown: {Reason}; it is killed.")]
    public static partial void HeadlessHostShutdownUnanswered(ILogger logger, string project, string reason);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The previous warm headless host for {Project} was still being let go of after {Seconds} s; the next one starts anyway."
    )]
    public static partial void HeadlessHostReleaseSlow(ILogger logger, string project, double seconds);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The warm headless host for {Project} was still being let go of {Seconds} s into the server's exit; the server exits anyway."
    )]
    public static partial void HeadlessHostReleaseUnfinishedAtExit(ILogger logger, string project, double seconds);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Opening the warm headless host's own Godot process {Pid} for {Project} failed; its kill waits for the console wrapper only."
    )]
    public static partial void HeadlessHostGameHandleFailed(ILogger logger, Exception exception, int pid, string project);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Finishing the real-time recording on {Project} failed; the session reports it as the recording's error and goes on."
    )]
    public static partial void RealtimeFinishFailed(ILogger logger, Exception exception, string project);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Writing the whole {Kind} result to {Path} failed; the capped result is returned without full and its cut says so."
    )]
    public static partial void ScratchSpillFailed(ILogger logger, Exception exception, string kind, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deleting the old {Kind} result {Path} failed; it is left and the rest are pruned.")]
    public static partial void ScratchSpillPruneFailed(ILogger logger, Exception exception, string kind, string path);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Listing the scratch run logs in {Path} failed; the folder is left as it was and the run goes on."
    )]
    public static partial void ScratchRunLogPruneFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deleting the old scratch run log {Path} failed; it is left and the rest are pruned.")]
    public static partial void ScratchRunLogDeleteFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Listing the scratch shot folders in {Path} failed; the folder is left as it was and the run goes on."
    )]
    public static partial void ScratchShotFolderListFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deleting the old scratch shot folder {Path} failed; it is left and the rest are pruned.")]
    public static partial void ScratchShotFolderPruneFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Creating the scratch run's shot folder {Path} failed; the run goes on and each shot fails as a warning."
    )]
    public static partial void ScratchShotFolderFailed(ILogger logger, Exception exception, string path);
}
