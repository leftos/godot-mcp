using System.Diagnostics;
using GodotMcp.Server.Session;
using GodotMcp.TestSupport;

namespace GodotMcp.IntegrationTests.Fixtures;

/// <summary>Godot on a project as a user's script would start it, watched by a <see cref="HandStartedProcess"/>.</summary>
internal static class HandStartedGame
{
    private static readonly string[] GodotMcpVariables =
    [
        GodotCommandLine.PortVariable,
        GodotCommandLine.TokenVariable,
        GodotCommandLine.QuietVariable,
        GodotCommandLine.HiddenDesktopVariable,
    ];

    /// <summary>
    /// Starts the game with no GODOT_MCP_* variables, so its bridge can only find the folder's files. Dispose the watcher
    /// before killing what it handed to <paramref name="track"/>.
    /// </summary>
    /// <param name="projectDirectory">The project the game runs.</param>
    /// <param name="track">Takes each process started, for the caller to kill and wait for.</param>
    public static HandStartedProcess Start(string projectDirectory, Action<Process> track)
    {
        ProcessStartInfo startInfo = new(Installation.FindGodot())
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("--path");
        startInfo.ArgumentList.Add(projectDirectory);
        foreach (string variable in GodotMcpVariables)
        {
            startInfo.Environment.Remove(variable);
        }

        // Read here, on the test's own context: a restart is logged from the thread that saw the exit.
        ITestOutputHelper? output = TestContext.Current.TestOutputHelper;
        return HandStartedProcess.Start(startInfo, track, line => output?.WriteLine(line));
    }
}
