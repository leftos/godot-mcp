using System.Text.RegularExpressions;
using GodotMcp.TestSupport;

namespace GodotMcp.IntegrationTests.Fixtures;

/// <summary>
/// A PNG with its import, for a test that needs one a project already has: imported once per test process in an InputProbe
/// template under the temp root, which no test writes to, deleted when the process exits.
/// </summary>
internal static partial class ImportedIcon
{
    /// <summary>A 1 x 1 PNG, so an import has something to import.</summary>
    public const string OnePixelPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

    private const string Source = "icon.png";
    private const string Sidecar = Source + ".import";

    private static readonly Lazy<Task<Template>> Imported = new(ImportAsync);

    /// <summary>
    /// Gives <paramref name="project"/>, an InputProbe copy, the icon and everything its import left, <c>.godot/</c> included, so
    /// the prep finds it imported.
    /// </summary>
    public static async Task CopyImportedAsync(string project, CancellationToken cancellation)
    {
        Template template = await Imported.Value.WaitAsync(cancellation);
        GodotImport.CopyState(template.Directory, project);
    }

    /// <summary>
    /// Gives <paramref name="project"/> the icon and its sidecar but not the file the sidecar names, as a checkout whose
    /// <c>.godot/</c> was deleted has them; returns where that file goes.
    /// </summary>
    public static async Task<string> CopyWithoutImportedFileAsync(string project, CancellationToken cancellation)
    {
        Template template = await Imported.Value.WaitAsync(cancellation);
        foreach (string file in new[] { Source, Sidecar })
        {
            File.Copy(Path.Combine(template.Directory, file), Path.Combine(project, file));
        }

        return Path.Combine(project, template.ImportedFile);
    }

    private static async Task<Template> ImportAsync()
    {
        ProbeProject probe = new();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => probe.Dispose();
        await File.WriteAllBytesAsync(Path.Combine(probe.Directory, Source), Convert.FromBase64String(OnePixelPng));
        await GodotImport.RunAsync(probe.Directory);
        string sidecar = await File.ReadAllTextAsync(Path.Combine(probe.Directory, Sidecar));
        Match dest = DestFile().Match(sidecar);
        Assert.True(dest.Success, $"no dest_files in {Sidecar}:\n{sidecar}");
        string importedFile = dest.Groups[1].Value;
        Assert.True(File.Exists(Path.Combine(probe.Directory, importedFile)), $"{importedFile} was not imported");
        return new Template(probe.Directory, importedFile);
    }

    [GeneratedRegex("dest_files=\\[\"res://([^\"]+)\"")]
    private static partial Regex DestFile();

    /// <summary>The imported template's folder, and the file the icon's import wrote, relative to the project.</summary>
    private sealed record Template(string Directory, string ImportedFile);
}
