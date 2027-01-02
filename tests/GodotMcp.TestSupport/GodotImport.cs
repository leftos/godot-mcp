using GodotMcp.Server.Session;
using Microsoft.Extensions.Logging.Abstractions;

namespace GodotMcp.TestSupport;

/// <summary>A Godot import run outside the server, and a copy of what it left in one project taken into another.</summary>
public static class GodotImport
{
    private const int FailureTailLines = 40;

    // ToolProcess's ceiling, which it stretches on a loaded machine.
    private static readonly TimeSpan Ceiling = TimeSpan.FromSeconds(60);

    /// <summary>Imports <paramref name="project"/> headless, the way the editor would; throws with the log's tail when that fails.</summary>
    public static async Task RunAsync(string project)
    {
        string log = project + ".import.log";
        ToolProcessRequest request = new(Installation.FindGodot(), ["--headless", "--path", project, "--import"], project, log, Ceiling);
        ToolProcessResult result = await ToolProcess.RunAsync(request, NullLogger.Instance, CancellationToken.None);
        if (result.ExitCode != 0)
        {
            string tail = string.Join('\n', File.ReadLines(log).TakeLast(FailureTailLines));
            throw new InvalidOperationException($"the Godot import of {project} exited {result.ExitCode} ({result.Killed}):\n{tail}");
        }
    }

    /// <summary>
    /// Copies every file of <paramref name="template"/>, an imported project, that <paramref name="project"/> lacks, times kept:
    /// the prep compares the import's files with the sources by time. Left out are the repository and <c>.godot/mono</c>, whose
    /// <c>obj</c> holds the template's own paths.
    /// </summary>
    public static void CopyState(string template, string project)
    {
        string[] leftOut = [".git" + Path.DirectorySeparatorChar, Path.Combine(".godot", "mono") + Path.DirectorySeparatorChar];
        foreach (string file in Directory.EnumerateFiles(template, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(template, file);
            string target = Path.Combine(project, relative);
            if (!File.Exists(target) && !leftOut.Any(folder => relative.StartsWith(folder, StringComparison.Ordinal)))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
        }
    }
}
