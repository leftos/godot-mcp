using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace GodotMcp.Server.Session;

/// <summary>
/// The processes a game that quit left running: on Windows, those a Toolhelp snapshot lists with the game as their parent and
/// that started after it (a process id can be reused, so an older process naming the same parent id is not the game's);
/// elsewhere none.
/// </summary>
internal static partial class LeftBehind
{
    private const uint SnapProcess = 0x00000002;
    private const int NoMoreFiles = 18;
    private const int AccessDenied = 5;
    private const int MaxPath = 260;
    private static readonly nint InvalidHandle = -1;

    /// <summary>
    /// The game's child processes still running, each as <see cref="Describe"/> writes it (<see cref="FindProcesses"/>).
    /// </summary>
    /// <param name="game">The game's process, with its handle still open so its start time stays readable.</param>
    /// <param name="logger">Where a failed read is logged.</param>
    public static IReadOnlyList<string> Find(Process game, ILogger logger) => [.. FindProcesses(game, logger).Select(Describe)];

    /// <summary>
    /// The game's child processes still running, with their ids and image names. Call it before a console wrapper still
    /// running is ended, whose job ends those in it; one that has gone does not show them gone, since a game of Godot 4.8 starts
    /// every program but Godot itself outside that job. A list that cannot be read is logged at Debug and comes back empty.
    /// </summary>
    /// <param name="game">The game's process, with its handle still open so its start time stays readable.</param>
    /// <param name="logger">Where a failed read is logged.</param>
    public static IReadOnlyList<ListedProcess> FindProcesses(Process game, ILogger logger) => ListChildren(game, logger).Children;

    /// <summary>
    /// The game's child processes still running, as <see cref="FindProcesses"/> lists them, with the time read just before the
    /// listing was taken: a process that started after it is not one the listing saw.
    /// </summary>
    /// <param name="game">The game's process, with its handle still open so its start time stays readable.</param>
    /// <param name="logger">Where a failed read is logged.</param>
    public static ChildListing ListChildren(Process game, ILogger logger)
    {
        if (!OperatingSystem.IsWindows() || StartTimeOf(game, logger) is not { } gameStart)
        {
            return new ChildListing([], DateTime.UtcNow);
        }

        DateTime listedAt = DateTime.UtcNow;
        return new ChildListing([.. ChildrenOf(Snapshot(logger), game.Id).Where(child => StartedSince(child.Id, gameStart, logger))], listedAt);
    }

    /// <summary>
    /// Opens a handle on each process of <paramref name="listing"/> that still runs and started between <paramref name="game"/>'s
    /// start and the listing, its creation time read through the handle itself. A listed child that exited since the listing may
    /// have had its id taken by another process, which started after the listing and so is never opened; a child of the game
    /// started in the same instant as the listing may be missed with it. One that cannot be opened is logged at Debug and left
    /// out; one whose open Windows refused (access denied) is returned among the unopened, with the creation time its
    /// wait-rights probe read (null when that was refused too). The caller disposes every process
    /// returned; none is left open when this throws.
    /// </summary>
    /// <param name="game">The game's process, with its handle still open so its start time stays readable.</param>
    /// <param name="listing">The game's children, as <see cref="ListChildren"/> listed them.</param>
    /// <param name="logger">Where a failed open is logged.</param>
    public static OpenedChildren Open(Process game, ChildListing listing, ILogger logger) =>
        Open(game, listing, logger, (child, since, until) => OpenStartedBetween(child, since, until, logger));

    /// <inheritdoc cref="Open(Process, ChildListing, ILogger)"/>
    /// <param name="game">The game's process, with its handle still open so its start time stays readable.</param>
    /// <param name="listing">The game's children, as <see cref="ListChildren"/> listed them.</param>
    /// <param name="logger">Where a failed read of the game's start time is logged.</param>
    /// <param name="open">Opens one listed child from its listing entry, the game's start and the listing's time.</param>
    internal static OpenedChildren Open(Process game, ChildListing listing, ILogger logger, Func<ListedProcess, DateTime, DateTime, ChildOpen> open)
    {
        List<Process> opened = [];
        List<ListedProcess> unopened = [];
        if (listing.Children.Count == 0 || StartTimeOf(game, logger) is not { } gameStart)
        {
            return new OpenedChildren(opened, unopened);
        }

        try
        {
            foreach (ListedProcess child in listing.Children)
            {
                ChildOpen result = open(child, gameStart, listing.ListedAt);
                if (result.Process is { } process)
                {
                    opened.Add(process);
                }
                else if (result.Refused)
                {
                    unopened.Add(child with { Created = result.Created });
                }
            }
        }
        catch
        {
            foreach (Process process in opened)
            {
                process.Dispose();
            }

            throw;
        }

        return new OpenedChildren(opened, unopened);
    }

    /// <summary>The listed processes whose parent is <paramref name="parentId"/>.</summary>
    internal static IEnumerable<ListedProcess> ChildrenOf(IEnumerable<ListedProcess> processes, int parentId) =>
        processes.Where(process => process.ParentId == parentId);

    /// <summary>How leftRunning names a process: its image name and its id, as "ping.exe (pid 1234)".</summary>
    internal static string Describe(ListedProcess process) => $"{process.Name} (pid {process.Id})";

    /// <summary>
    /// The warning naming the processes a quit game left that were still running after a wait of <paramref name="after"/>, each
    /// of <paramref name="described"/> as <see cref="Describe"/> writes it; null when none is.
    /// </summary>
    internal static string? DescribeStillRunning(IReadOnlyList<string> described, string? after) =>
        described.Count switch
        {
            0 => null,
            1 => $"The game left {described[0]} running, and it was still running after {after}; "
                + "its project folder stays in use until it is gone.",
            _ => $"The game left {string.Join(", ", described)} running, and they were still running after {after}; "
                + "its project folder stays in use until they are gone.",
        };

    /// <summary>
    /// The warning naming the processes a quit game left that the stop could not open to wait for, each of
    /// <paramref name="described"/> as <see cref="Describe"/> writes it; null when there is none.
    /// </summary>
    internal static string? DescribeUnopened(IReadOnlyList<string> described) =>
        described.Count switch
        {
            0 => null,
            1 => $"The game left {described[0]} running, which the stop could not open to wait for; it may keep its project folder in use.",
            _ => $"The game left {string.Join(", ", described)} running, which the stop could not open to wait for; "
                + "they may keep its project folder in use.",
        };

    /// <summary>The game's creation time, in UTC; null, logged at Debug, when it cannot be read.</summary>
    private static DateTime? StartTimeOf(Process game, ILogger logger)
    {
        try
        {
            return game.StartTime.ToUniversalTime();
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            Log.LeftRunningUnreadable(logger, e, game.Id);
            return null;
        }
    }

    /// <summary>
    /// The process of <paramref name="child"/>, its handle opened and kept on it before its creation time is read, when it
    /// started at or after <paramref name="since"/> and no later than <paramref name="until"/>, and has not exited; no process
    /// otherwise, marked refused when Windows denied the open of its handle and the process is shown to be the listed child
    /// still running (<see cref="IsRefusedChild"/>).
    /// </summary>
    private static ChildOpen OpenStartedBetween(ListedProcess child, DateTime since, DateTime until, ILogger logger)
    {
        int processId = child.Id;
        Process? process = null;
        bool handleOpened = false;
        try
        {
            process = Process.GetProcessById(processId);
            // Reading Handle opens the process handle and keeps it on the object, so every later read and wait is of this process.
            _ = process.Handle;
            handleOpened = true;
            DateTime started = process.StartTime.ToUniversalTime();
            if (started < since || started > until || process.HasExited)
            {
                return new ChildOpen(null, Refused: false);
            }

            Process opened = process;
            process = null;
            return new ChildOpen(opened, Refused: false);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // Gone since the listing, or not ours to open: either way not a process the stop can wait for.
            Log.LeftRunningUnreadable(logger, e, processId);
            return RefusedOpen(child, since, until, e, handleOpened);
        }
        finally
        {
            process?.Dispose();
        }
    }

    /// <summary>
    /// What a refused open of <paramref name="child"/> found: refused with the creation time its wait-rights probe read when the
    /// handle was never opened and Windows denied it as <paramref name="error"/> with access denied and the process is shown to be
    /// the child still running (<see cref="IsRefusedChild"/>); not refused otherwise.
    /// </summary>
    private static ChildOpen RefusedOpen(ListedProcess child, DateTime since, DateTime until, Exception error, bool handleOpened)
    {
        if (handleOpened || error is not Win32Exception { NativeErrorCode: AccessDenied })
        {
            return new ChildOpen(null, Refused: false);
        }

        (bool refused, DateTime? created) = IsRefusedChild(child, since, until);
        return new ChildOpen(null, refused, created);
    }

    /// <summary>
    /// Whether the process holding <paramref name="child"/>'s pid, whose open Windows refused, is shown to be that child still
    /// running: a probe with wait rights sees it running and created between <paramref name="since"/> and
    /// <paramref name="until"/>; or, when the probe is refused too, the process list names it with the child's image name.
    /// </summary>
    /// <returns>
    /// Whether it is the child, and the creation time the probe read in local time as <see cref="Process.StartTime"/> gives it;
    /// null when the probe was refused too.
    /// </returns>
    private static (bool Refused, DateTime? Created) IsRefusedChild(ListedProcess child, DateTime since, DateTime until)
    {
        try
        {
            if (HeldProcess.Probe(child.Id, HeldProcess.WaitRights) is not { Running: true } probe)
            {
                return (false, null);
            }

            DateTime created = probe.Created.ToUniversalTime();
            return (created >= since && created <= until, probe.Created);
        }
        catch (UnauthorizedAccessException)
        {
            return (RunKill.ListedName(child.Id) is { } name && IsImage(name, child.Name), null);
        }
    }

    /// <summary>
    /// Whether <paramref name="listedName"/>, as the process list gives an image name without its ".exe" (as
    /// <see cref="Process.ProcessName"/> does), names the same image as <paramref name="imageName"/>, a Toolhelp listing's name,
    /// which carries ".exe": equal ignoring case, or equal once ".exe" is added to <paramref name="listedName"/>.
    /// </summary>
    internal static bool IsImage(string listedName, string imageName) =>
        string.Equals(listedName, imageName, StringComparison.OrdinalIgnoreCase)
        || string.Equals($"{listedName}.exe", imageName, StringComparison.OrdinalIgnoreCase);

    private static bool StartedSince(int processId, DateTime since, ILogger logger)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.StartTime.ToUniversalTime() >= since;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // Gone since the snapshot, or not ours to open: either way not a process the game left running.
            Log.LeftRunningUnreadable(logger, e, processId);
            return false;
        }
    }

    private static List<ListedProcess> Snapshot(ILogger logger)
    {
        nint snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot == InvalidHandle)
        {
            int error = Marshal.GetLastPInvokeError();
            Log.ProcessListFailed(logger, nameof(CreateToolhelp32Snapshot), error);
            return [];
        }

        try
        {
            List<ListedProcess> processes = [];
            ProcessEntry entry = new() { Size = (uint)Unsafe.SizeOf<ProcessEntry>() };
            for (bool more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
            {
                processes.Add(new ListedProcess(unchecked((int)entry.ProcessId), unchecked((int)entry.ParentProcessId), entry.Name));
            }

            int error = Marshal.GetLastPInvokeError();
            if (error != NoMoreFiles)
            {
                Log.ProcessListFailed(logger, nameof(Process32NextW), error);
            }

            return processes;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32FirstW(nint snapshot, ref ProcessEntry entry);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32NextW(nint snapshot, ref ProcessEntry entry);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    /// <summary>
    /// One process in a snapshot: its id, its parent's id, its image name, and, once a refused open read it, its creation time
    /// in local time.
    /// </summary>
    internal readonly record struct ListedProcess(int Id, int ParentId, string Name, DateTime? Created = null);

    /// <summary>
    /// A process a quit game left, kept for a later stop to wait for: one the exit handler of a game that quit by itself found,
    /// before any stop; one a stop is waiting for; or one still running after the stop's kill wait. It holds the process's id, its
    /// creation time as <see cref="Process.StartTime"/> read it through an open handle (local time, so it compares with a later
    /// read of the same process), null when it could not be opened and the wait-rights probe could not read the time either, and
    /// its image name.
    /// </summary>
    internal readonly record struct Remembered(int Id, DateTime? StartTime, string Name);

    /// <summary>
    /// The game's children a listing found, and the time, in UTC, read just before it was taken: every start time it is compared
    /// with is read in UTC too, so a clock change between them cannot move a process across it.
    /// </summary>
    internal readonly record struct ChildListing(IReadOnlyList<ListedProcess> Children, DateTime ListedAt);

    /// <summary>
    /// The listed children <see cref="Open(Process, ChildListing, ILogger)"/> opened, which the caller disposes, and those whose
    /// open Windows refused with access denied, which the stop could not wait for.
    /// </summary>
    internal readonly record struct OpenedChildren(List<Process> Processes, IReadOnlyList<ListedProcess> Unopened);

    /// <summary>
    /// One listed child's open: its process with its handle held, or none; <see cref="Refused"/> when Windows denied the open,
    /// and then <see cref="Created"/> the creation time the wait-rights probe read in local time, null when that was refused too.
    /// </summary>
    internal readonly record struct ChildOpen(Process? Process, bool Refused, DateTime? Created = null);

    /// <summary><c>PROCESSENTRY32W</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public nuint DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        public ExeFileBuffer ExeFile;

        public readonly string Name
        {
            get
            {
                ReadOnlySpan<char> chars = MemoryMarshal.Cast<ushort, char>((ReadOnlySpan<ushort>)ExeFile);
                int end = chars.IndexOf('\0');
                return new string(end < 0 ? chars : chars[..end]);
            }
        }
    }

    /// <summary><c>PROCESSENTRY32W.szExeFile</c>: <see cref="MaxPath"/> UTF-16 code units.</summary>
    [InlineArray(MaxPath)]
    private struct ExeFileBuffer
    {
        private ushort _first;
    }
}
