using System.ComponentModel;
using System.Diagnostics;
using GodotMcp.Server.Session;

namespace GodotMcp.TestSupport;

/// <summary>
/// A program a test starts itself, standing in for a user, watched through <see cref="Process.Exited"/> until disposed: its
/// first start is repeated once when it exits with <see cref="GodotSession.BootCrashExitCode"/>, and any other exit faults
/// <see cref="Gone"/>, so a wait on something only that program can bring fails at once. Disposing it kills nothing.
/// </summary>
public sealed class HandStartedProcess : IDisposable
{
    private const string EngineBanner = "Godot Engine v";
    private const int MostStarts = 2;
    private readonly Lock _gate = new();
    private readonly ProcessStartInfo _startInfo;
    private readonly Action<Process> _track;
    private readonly Action<string> _log;
    private readonly TaskCompletionSource _bannered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _gone = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _starts;
    private bool _disposed;

    private HandStartedProcess(ProcessStartInfo startInfo, Action<Process> track, Action<string> log)
    {
        _startInfo = startInfo;
        _track = track;
        _log = log;
    }

    /// <summary>Completes once whichever process was started has printed the engine's banner.</summary>
    public Task Bannered => _bannered.Task;

    /// <summary>Never completes but by faulting, once the program is gone for good while still watched.</summary>
    public Task Gone => _gone.Task;

    /// <summary>
    /// Starts the program and watches it. Every process started goes to <paramref name="track"/>, whose owner kills it and
    /// waits for it, after disposing this watcher.
    /// </summary>
    /// <param name="startInfo">The program and its arguments, with all three standard streams redirected.</param>
    /// <param name="track">Takes each process as it is started.</param>
    /// <param name="log">Takes the line saying the program was started again.</param>
    public static HandStartedProcess Start(ProcessStartInfo startInfo, Action<Process> track, Action<string> log)
    {
        HandStartedProcess watched = new(startInfo, track, log);
        lock (watched._gate)
        {
            watched.StartOne();
        }

        return watched;
    }

    /// <summary>Whether a program that exited with this code after this many starts is started again.</summary>
    public static bool StartsAgain(int exitCode, int starts) => exitCode == GodotSession.BootCrashExitCode && starts < MostStarts;

    /// <summary>The waited task's result, or the failure of <see cref="Gone"/> when that comes first.</summary>
    public async Task<T> OrGoneAsync<T>(Task<T> waited)
    {
        await OrGoneAsync((Task)waited);
        return await waited;
    }

    /// <summary>Waits for the task, or fails with <see cref="Gone"/>'s failure when that comes first.</summary>
    public async Task OrGoneAsync(Task waited)
    {
        Task first = await Task.WhenAny(waited, Gone);
        await first;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }
    }

    // Called under the gate, so the exit of a process that ends at once is handled only after it has reached the tracker.
    private void StartOne()
    {
        Process process = new() { StartInfo = _startInfo, EnableRaisingEvents = true };
        process.Exited += (_, _) => OnExited(process);
        process.OutputDataReceived += (_, line) => OnOutput(line.Data);
        if (!process.Start())
        {
            throw new InvalidOperationException($"{_startInfo.FileName} did not start.");
        }

        _starts++;
        _track(process);
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    private void OnOutput(string? line)
    {
        if (line?.Contains(EngineBanner, StringComparison.Ordinal) == true)
        {
            _bannered.TrySetResult();
        }
    }

    private void OnExited(Process process)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            string exited = $"the hand-started {Path.GetFileName(_startInfo.FileName)} (pid {process.Id}) exited with 0x{process.ExitCode:X}";
            if (!StartsAgain(process.ExitCode, _starts))
            {
                _gone.TrySetException(new InvalidOperationException(exited));
                return;
            }

            _log($"{exited}, Godot's crash at boot; starting it once more.");
            StartAgain();
        }
    }

    // A failed start here is on the thread that raised the exit, where an exception would end the test host.
    private void StartAgain()
    {
        try
        {
            StartOne();
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            _gone.TrySetException(e);
        }
    }
}
