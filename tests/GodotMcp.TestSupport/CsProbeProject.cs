using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using GodotMcp.Server.Session;
using Microsoft.Extensions.Logging.Abstractions;

namespace GodotMcp.TestSupport;

/// <summary>
/// A copy of the CsProbe fixture, a Godot C# project, in a fresh git repository with everything committed, and its
/// assembly built the way the editor builds it before a run, into the ignored <c>.godot/mono/temp/bin/Debug/</c>.
/// </summary>
public sealed class CsProbeProject : IDisposable
{
    private const string ProjectName = "CsProbe";

    // A hang guard, which a passing build never reaches, not a bound it must beat: it counts wall time, and a build
    // that is quick alone outran two minutes on a machine other builds held. In a gated run the gate's STALLED line catches a hang too.
    private static readonly TimeSpan BuildHangGuard = TimeSpan.FromMinutes(15);

    // Set by a dotnet test or build run above this one; they would point the nested build at another MSBuild.
    private static readonly string[] InheritedMsBuildVariables = ["MSBuildExtensionsPath", "MSBuildSDKsPath", "MSBUILD_EXE_PATH"];

    // One built template per distinct set of extra sources, keyed by their names and contents, built once per test process.
    private static readonly ConcurrentDictionary<string, Lazy<string>> Templates = new(StringComparer.Ordinal);

    // One template per set of extra sources BuiltWith knows, imported as well, once per test process.
    private static readonly ConcurrentDictionary<string, Lazy<Task<string>>> ImportedTemplates = new(StringComparer.Ordinal);
    private static readonly Lazy<TempDirectory> TemplateRoot = new(CreateTemplateRoot);
    private static readonly Lazy<string> FixtureFolder = new(ResolveFixtureFolder);
    private static int _templateCount;

    private readonly TempDirectory _temp = new();

    public CsProbeProject()
        : this(build: true) { }

    private CsProbeProject(bool build)
    {
        Directory = CommittedCopy(_temp);
        if (build)
        {
            Build(Path.Combine(Directory, ProjectName + ".csproj"));
            RecordPrebuiltAssembly();
        }
    }

    private CsProbeProject(string template, IEnumerable<string> extraSources)
    {
        Directory = CommittedCopy(_temp);
        foreach (string fileName in extraSources)
        {
            File.Copy(Path.Combine(template, fileName), SourcePath(fileName));
        }

        string assemblyFolder = Path.GetDirectoryName(PrepScan.AssemblyPath(template, ProjectName))!;
        CopyTree(assemblyFolder, Path.Combine(Directory, Path.GetRelativePath(template, assemblyFolder)));
        RecordPrebuiltAssembly();
    }

    public string Directory { get; }

    /// <summary>Whether the server's prep has run a C# build in this copy: each one saves its diagnostics.</summary>
    public bool PrepHasBuilt => File.Exists(SavedBuild.PathIn(Directory));

    /// <summary>No extra sources: the fixture as it is, built.</summary>
    public static IReadOnlyDictionary<string, string> NoExtraSources => ReadOnlyDictionary<string, string>.Empty;

    /// <summary>A copy as a fresh checkout has it: committed, with no assembly built.</summary>
    public static CsProbeProject Unbuilt() => new(build: false);

    /// <summary>
    /// A committed copy with <paramref name="extraSources"/> (file name to content) added uncommitted beside the fixture's
    /// sources, and the assembly they build with already in place, so the prep finds it up to date. Each distinct set is built
    /// once per test process into a template; every copy takes the template's sources and assembly with their times kept,
    /// never its <c>obj</c>, whose files hold the template's own paths.
    /// </summary>
    public static CsProbeProject BuiltWith(IReadOnlyDictionary<string, string> extraSources)
    {
        string template = Templates.GetOrAdd(KeyOf(extraSources), _ => new Lazy<string>(() => BuildTemplate(extraSources))).Value;
        return new CsProbeProject(template, extraSources.Keys);
    }

    /// <summary>
    /// A copy as <see cref="BuiltWith"/> makes it, with what a Godot import of the built project leaves as well: the
    /// <c>.uid</c> files and <c>.godot/</c>'s class cache, uid cache and import state, times kept, so the prep finds no import
    /// due until a test adds a file that needs one. Each distinct set of sources is imported once per test process.
    /// </summary>
    public static async Task<CsProbeProject> ImportedWithAsync(IReadOnlyDictionary<string, string> extraSources, CancellationToken cancellation)
    {
        Lazy<Task<string>> imported = ImportedTemplates.GetOrAdd(
            KeyOf(extraSources),
            _ => new Lazy<Task<string>>(() => ImportTemplateAsync(extraSources))
        );
        string template = await imported.Value.WaitAsync(cancellation);
        CsProbeProject copy = BuiltWith(extraSources);
        GodotImport.CopyState(template, copy.Directory);
        return copy;
    }

    public string SourcePath(string fileName) => Path.Combine(Directory, fileName);

    /// <summary>Replaces a source file's text, leaving the change uncommitted.</summary>
    public void WriteSource(string fileName, string content) => File.WriteAllText(SourcePath(fileName), content);

    public void Dispose() => _temp.Dispose();

    /// <summary>
    /// Records the copy's assembly and sources as a green prep build records them (<see cref="PrepScan.WriteStamp"/>), so the
    /// prep finds an assembly built here outside it up to date, as it would one it built itself.
    /// </summary>
    private void RecordPrebuiltAssembly() =>
        PrepScan.WriteStamp(
            PrepScan.AssemblyPath(Directory, ProjectName),
            PrepScan.StampPath(Directory),
            Directory,
            PrepScan.Scan(Directory, NullLogger.Instance).BuildInputs
        );

    /// <summary>
    /// The folder the copies read: the checked-in fixture when the engine's Godot.NET.Sdk and framework already match its
    /// csproj, else the fixture copied once per test process under <see cref="TemplateRoot"/> with its csproj rewritten to
    /// the engine's. Godot is found on first use, so a test process that never copies CsProbe needs no Godot.
    /// </summary>
    private static string FixtureDirectory => FixtureFolder.Value;

    /// <summary>Copies the fixture's files and a committed repository into a CsProbe folder under <paramref name="temp"/>.</summary>
    private static string CommittedCopy(TempDirectory temp)
    {
        string directory = temp.Combine(ProjectName);
        CommittedFixture.CopyTo(FixtureDirectory, directory);
        return directory;
    }

    /// <summary>Copies the fixture's files into <paramref name="directory"/>, keeping their modification times.</summary>
    private static void CopyFixture(string directory) => CopyTopLevelFiles(FixtureDirectory, directory);

    /// <summary>
    /// The fixture folder a copy reads: the checked-in fixture when <see cref="EngineSdk.Adjust"/> leaves its csproj as
    /// committed, else a template folder under <see cref="TemplateRoot"/> with the adjusted csproj. Finding Godot on first
    /// use is why this runs only when a copy is made.
    /// </summary>
    private static string ResolveFixtureFolder()
    {
        string committed = Path.Combine(RepoPaths.Root, "tests", "fixtures", ProjectName);
        string csprojFile = Path.Combine(committed, ProjectName + ".csproj");
        string csproj = File.ReadAllText(csprojFile);
        string adjusted = EngineSdk.Adjust(csproj, SdkUpgradeGuard.ReadProductVersion(Installation.FindGodot()));
        return string.Equals(adjusted, csproj, StringComparison.Ordinal) ? committed : WriteAdjustedFixture(committed, csprojFile, adjusted);
    }

    /// <summary>
    /// Copies the committed fixture's top-level files, times kept, into a folder under <see cref="TemplateRoot"/>, replaces
    /// its csproj with <paramref name="adjusted"/> written with LF, and returns that folder.
    /// </summary>
    private static string WriteAdjustedFixture(string committed, string csprojFile, string adjusted)
    {
        string directory = TemplateRoot.Value.Combine("adjusted", ProjectName);
        CopyTopLevelFiles(committed, directory);
        string target = Path.Combine(directory, ProjectName + ".csproj");
        File.WriteAllText(target, adjusted.ReplaceLineEndings("\n"));
        File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(csprojFile));
        return directory;
    }

    /// <summary>Copies every top-level file of <paramref name="source"/> into <paramref name="destination"/>, keeping their times.</summary>
    private static void CopyTopLevelFiles(string source, string destination)
    {
        System.IO.Directory.CreateDirectory(destination);
        foreach (string file in System.IO.Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }
    }

    /// <summary>Copies every file under <paramref name="source"/> to the same place under <paramref name="destination"/>, times kept.</summary>
    private static void CopyTree(string source, string destination)
    {
        foreach (string file in System.IO.Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, file));
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    /// <summary>The fixture with <paramref name="extraSources"/> written beside it and built, in a folder of its own.</summary>
    private static string BuildTemplate(IReadOnlyDictionary<string, string> extraSources)
    {
        int number = Interlocked.Increment(ref _templateCount);
        string directory = TemplateRoot.Value.Combine(number.ToString(System.Globalization.CultureInfo.InvariantCulture), ProjectName);
        CopyFixture(directory);
        foreach ((string fileName, string content) in extraSources)
        {
            File.WriteAllText(Path.Combine(directory, fileName), content);
        }

        Build(Path.Combine(directory, ProjectName + ".csproj"));
        return directory;
    }

    /// <summary>
    /// A built copy of its own, deleted when the test process exits, imported after its build so that the class cache names the
    /// assembly's classes and is no older than it.
    /// </summary>
    private static async Task<string> ImportTemplateAsync(IReadOnlyDictionary<string, string> extraSources)
    {
        CsProbeProject template = BuiltWith(extraSources);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => template.Dispose();
        await GodotImport.RunAsync(template.Directory);
        return template.Directory;
    }

    private static string KeyOf(IReadOnlyDictionary<string, string> extraSources) =>
        string.Join('\0', extraSources.OrderBy(source => source.Key, StringComparer.Ordinal).Select(source => source.Key + '\0' + source.Value));

    /// <summary>The folder the templates live in, deleted when the test process exits.</summary>
    private static TempDirectory CreateTemplateRoot()
    {
        TempDirectory root = new();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => root.Dispose();
        return root;
    }

    /// <summary>
    /// Runs <c>dotnet build</c> on the project with its own stdin, closed at once, no reused MSBuild nodes and no shared
    /// compiler server, so nothing it starts outlives it; throws with the output's tail when it fails or outlives
    /// <see cref="BuildHangGuard"/>, as hung.
    /// </summary>
    private static void Build(string project)
    {
        ProcessStartInfo startInfo = new("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(project)!,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        string[] arguments =
        [
            "build",
            project,
            "-c",
            ProjectPrep.Configuration,
            "-p:GodotTargetPlatform=windows",
            "-p:UseSharedCompilation=false",
            "-nologo",
        ];
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (string name in InheritedMsBuildVariables)
        {
            startInfo.Environment.Remove(name);
        }

        startInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        using Process process = Process.Start(startInfo)!;
        process.StandardInput.Close();
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(BuildHangGuard))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            throw new TimeoutException($"dotnet build {project} hung: still running after {BuildHangGuard.TotalMinutes} min:\n{Tail(output, error)}");
        }

        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"dotnet build {project} exited {process.ExitCode}:\n{Tail(output, error)}");
        }
    }

    /// <summary>The last 40 lines of the build's stdout and stderr, once both have ended.</summary>
    private static string Tail(Task<string> output, Task<string> error) => string.Join('\n', (output.Result + error.Result).Split('\n').TakeLast(40));
}
