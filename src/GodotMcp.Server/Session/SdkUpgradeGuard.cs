using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;

namespace GodotMcp.Server.Session;

/// <summary>
/// Refuses a launch whose Godot would rewrite a C# project's .csproj: the C# editor plugin sets the project's
/// Godot.NET.Sdk to the editor's own version on every import and every editor open, and replaces a project file with no Sdk
/// attribute whole (<c>modules/mono/editor/GodotTools/GodotTools.ProjectEditor/ProjectUtils.cs</c>,
/// <c>UpgradeProjectIfNeeded</c>). The guard judges only the <c>{name}.csproj</c> beside project.godot that Godot opens
/// (<c>GodotSharpDirs.DetermineProjectLocation</c>): the name is <c>[dotnet] project/assembly_name</c>, else
/// <c>[application] config/name</c> as Godot's <c>Path::get_csharp_project_name</c> sanitises it.
/// </summary>
internal static partial class SdkUpgradeGuard
{
    /// <summary>What an import's refusal names as the action that would rewrite the project file.</summary>
    internal const string ImportAction = "an import";

    /// <summary>What an editor launch's refusal names as the action that would rewrite the project file.</summary>
    internal const string EditorAction = "opening the editor";

    private const string GodotSdk = "Godot.NET.Sdk";
    private const string MonoMarker = ".mono.";
    private const string DefaultProjectName = "UnnamedProject";

    // Path::get_csharp_project_name's invalid_chars (modules/mono/utils/path_utils.cpp).
    private static readonly char[] InvalidNameChars = [':', '*', '?', '"', '<', '>', '|', '/', '\\', ';', '\'', '=', ','];

    // Godot's reserved_assembly_names, which take a trailing underscore so they do not conflict with Godot assemblies.
    private static readonly HashSet<string> ReservedNames = new(["GodotSharp", "GodotSharpEditor", "Godot.SourceGenerators"], StringComparer.Ordinal);

    /// <summary>
    /// The product version of the Godot executable at <paramref name="godotPath"/>, such as
    /// <c>4.8.stable.mono.official</c>, read from the file without starting it; null when it has none or cannot be read.
    /// </summary>
    internal static string? ReadProductVersion(string godotPath)
    {
        try
        {
            string? version = FileVersionInfo.GetVersionInfo(godotPath).ProductVersion;
            return string.IsNullOrWhiteSpace(version) ? null : version;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Callers log the warning and let the launch go ahead.
            return null;
        }
    }

    /// <summary>
    /// The refusal of a launch of <paramref name="projectDir"/> that would rewrite its project file, or null when the launch
    /// may go ahead. Reads the server's version with <paramref name="versionOf"/> and logs a warning naming the executable
    /// when that version is null or unparsable; a readable version without the mono module logs nothing. Finds Godot itself
    /// only when the project has a .csproj Godot would open.
    /// </summary>
    internal static string? Check(string projectDir, Func<string, string?> versionOf, ILogger logger, string action) =>
        ProjectFile(projectDir) is null ? null : Check(projectDir, Installation.FindGodot(), versionOf, logger, action);

    /// <summary>
    /// <see cref="Check(string, Func{string, string?}, ILogger, string)"/> with the Godot executable already found.
    /// </summary>
    internal static string? Check(string projectDir, string godotPath, Func<string, string?> versionOf, ILogger logger, string action)
    {
        if (ProjectFile(projectDir) is null)
        {
            return null;
        }

        string? productVersion = versionOf(godotPath);
        WarnIfUnreadable(logger, godotPath, productVersion);
        return Refusal(projectDir, godotPath, productVersion, action, logger);
    }

    /// <summary>
    /// The refusal of launching <paramref name="godotPath"/> on <paramref name="projectDir"/> when its product version
    /// <paramref name="productVersion"/> is a C# build of another major.minor than the project's Godot.NET.Sdk, with
    /// <paramref name="action"/> named as what would rewrite the file; null when the launch may go ahead: no readable C#
    /// version, no project file Godot would open, a matching major.minor, or a project file that cannot be read. A project
    /// file or global.json that cannot be read or parsed is logged to <paramref name="logger"/>.
    /// </summary>
    internal static string? Refusal(string projectDir, string godotPath, string? productVersion, string action, ILogger logger)
    {
        if (ServerVersion(productVersion) is not { } server || ProjectFile(projectDir) is not { } csproj)
        {
            return null;
        }

        return RefusalFor(csproj, godotPath, server, action, logger);
    }

    private static string? RefusalFor(string csproj, string godotPath, MajorMinor server, string action, ILogger logger)
    {
        if (!TryReadSdkAttribute(csproj, logger, out string? sdk))
        {
            return null;
        }

        ProjectVersion? project = ProjectVersionOf(csproj, sdk, logger);
        if (project is { } same && same.Version == server)
        {
            return null;
        }

        return project is { } stated
            ? MismatchMessage(csproj, godotPath, server, stated, action)
            : MissingVersionMessage(csproj, godotPath, server, action);
    }

    /// <summary>
    /// The server's major.minor from a Godot product version, or null when the version is null, has no leading major.minor,
    /// or is not a mono build (no <c>.mono.</c> part: a build without the C# plugin, which rewrites nothing).
    /// </summary>
    private static MajorMinor? ServerVersion(string? productVersion) =>
        productVersion is not null && productVersion.Contains(MonoMarker, StringComparison.OrdinalIgnoreCase)
            ? MajorMinor.Parse(productVersion)
            : null;

    private static void WarnIfUnreadable(ILogger logger, string godotPath, string? productVersion)
    {
        if (productVersion is null || MajorMinor.Parse(productVersion) is null)
        {
            LogVersionUnreadable(logger, godotPath);
        }
    }

    /// <summary>Whether the csproj's root Project element could be read, and its Sdk attribute: null when it has none.</summary>
    private static bool TryReadSdkAttribute(string csproj, ILogger logger, out string? sdk)
    {
        try
        {
            sdk = XDocument.Load(csproj).Root?.Attribute("Sdk")?.Value;
            return true;
        }
        catch (XmlException e)
        {
            // Not readable XML: Godot's ProjectRootElement.Open throws and saves nothing, so the launch goes ahead.
            LogProjectFileNotXml(logger, e, csproj);
            sdk = null;
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LogProjectFileUnreadable(logger, e, csproj);
            sdk = null;
            return false;
        }
    }

    /// <summary>The project's Godot.NET.Sdk version as written and its major.minor; null when it states none or none parses.</summary>
    private static ProjectVersion? ProjectVersionOf(string csproj, string? sdkAttribute, ILogger logger)
    {
        string sdk = sdkAttribute?.Trim() ?? string.Empty;
        if (sdk.Length == 0)
        {
            return null;
        }

        string? text = VersionTextOf(sdk, Path.GetDirectoryName(csproj)!, logger);
        return text is not null && MajorMinor.Parse(text) is { } version ? new ProjectVersion(text, version) : null;
    }

    /// <summary>
    /// The version an Sdk attribute value states: <c>Godot.NET.Sdk/{version}</c>, or for the bare <c>Godot.NET.Sdk</c> the
    /// nearest global.json's <c>msbuild-sdks</c> entry for it; null for another Sdk or when none is found.
    /// </summary>
    private static string? VersionTextOf(string sdk, string projectDir, ILogger logger)
    {
        int slash = sdk.IndexOf('/');
        string name = (slash < 0 ? sdk : sdk[..slash]).Trim();
        if (!string.Equals(name, GodotSdk, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (slash < 0)
        {
            return GlobalJsonVersion(projectDir, logger);
        }

        string version = sdk[(slash + 1)..].Trim();
        return version.Length == 0 ? GlobalJsonVersion(projectDir, logger) : version;
    }

    /// <summary>
    /// The Godot.NET.Sdk version in the nearest global.json from <paramref name="projectDir"/> upward: only that file
    /// counts, and one that cannot be read or names no Godot.NET.Sdk version gives none.
    /// </summary>
    private static string? GlobalJsonVersion(string projectDir, ILogger logger)
    {
        for (DirectoryInfo? directory = new(projectDir); directory is not null; directory = directory.Parent)
        {
            string file = Path.Combine(directory.FullName, "global.json");
            if (File.Exists(file))
            {
                return ReadGlobalJsonVersion(file, logger);
            }
        }

        return null;
    }

    private static string? ReadGlobalJsonVersion(string file, ILogger logger)
    {
        try
        {
            using var document = JsonDocument.Parse(
                File.ReadAllText(file),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }
            );
            return SdkVersionIn(document.RootElement);
        }
        // A string holding an unpaired surrogate escape parses and throws InvalidOperationException only once it is read.
        catch (Exception e) when (e is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            LogGlobalJsonUnreadable(logger, e, file);
            return null;
        }
    }

    private static string? SdkVersionIn(JsonElement root)
    {
        if (
            root.ValueKind != JsonValueKind.Object
            || !TryLastProperty(root, "msbuild-sdks", out JsonElement sdks)
            || sdks.ValueKind != JsonValueKind.Object
        )
        {
            return null;
        }

        return TryLastProperty(sdks, GodotSdk, out JsonElement version) && version.ValueKind == JsonValueKind.String
            ? version.GetString()!.Trim()
            : null;
    }

    /// <summary>The last property of <paramref name="element"/> named <paramref name="name"/> without case, if any.</summary>
    private static bool TryLastProperty(JsonElement element, string name, out JsonElement value)
    {
        bool found = false;
        value = default;
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                found = true;
            }
        }

        return found;
    }

    /// <summary>The full path of the csproj beside project.godot that Godot opens; null when there is no such file.</summary>
    private static string? ProjectFile(string projectDir)
    {
        string path = Path.Combine(projectDir, ProjectName(projectDir) + ".csproj");
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// The assembly name Godot gives the project (GodotSharpDirs.DetermineProjectLocation and
    /// Path::get_csharp_project_name): <c>[dotnet] project/assembly_name</c>, else <c>[application] config/name</c>
    /// trimmed with the invalid filename characters and reserved names handled, else <c>UnnamedProject</c>.
    /// </summary>
    private static string ProjectName(string projectDir)
    {
        string projectFile = Path.Combine(projectDir, "project.godot");
        if (!File.Exists(projectFile))
        {
            return DefaultProjectName;
        }

        return Setting(projectFile, "[dotnet]", "project/assembly_name")
            ?? SanitizedProjectName(Setting(projectFile, "[application]", "config/name"));
    }

    /// <summary>
    /// One setting of project.godot as its text, Godot's escapes undone: a value starting with a quote is a Godot string
    /// (<see cref="QuotedString.Read"/>), any other value as written. Null when it is absent, empty, or a string Godot fails
    /// to parse.
    /// </summary>
    private static string? Setting(string projectFile, string section, string key)
    {
        string? raw = PrepScan.RawSetting(projectFile, section, key);
        string? value =
            raw is null ? null
            : raw.StartsWith('"') ? new QuotedString(raw).Read()
            : raw;
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static string SanitizedProjectName(string? configured)
    {
        string name = configured?.Trim() ?? DefaultProjectName;
        foreach (char invalid in InvalidNameChars)
        {
            name = name.Replace(invalid, '-');
        }

        if (name.Length == 0)
        {
            name = DefaultProjectName;
        }

        return ReservedNames.Contains(name) ? name + "_" : name;
    }

    private static string MismatchMessage(string csproj, string godotPath, MajorMinor server, ProjectVersion project, string action) =>
        $"{csproj} is on Godot.NET.Sdk {project.Text}, and the server's Godot ({godotPath}) is {server}: {action} would rewrite the "
        + $"project file for {server}, so Godot was not started. Point GODOT_PATH at a Godot {project.Version} console executable, "
        + $"or change the project's version on purpose by opening it once in the Godot {server} editor.";

    private static string MissingVersionMessage(string csproj, string godotPath, MajorMinor server, string action) =>
        $"{csproj} states no Godot.NET.Sdk version, and the server's Godot ({godotPath}) is {server}: {action} would rewrite the "
        + $"project file for {server}, so Godot was not started. Set the project's Sdk to Godot.NET.Sdk/{server}.0, or let Godot "
        + $"rewrite it on purpose by opening it once in the Godot {server} editor.";

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Could not read the Godot version of {GodotPath}, so the project's Godot.NET.Sdk version was not checked against it."
    )]
    private static partial void LogVersionUnreadable(ILogger logger, string godotPath);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read {ProjectFile}, so its Godot.NET.Sdk version was not checked.")]
    private static partial void LogProjectFileUnreadable(ILogger logger, Exception exception, string projectFile);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Could not read {ProjectFile}, so its Godot.NET.Sdk version was not checked.")]
    private static partial void LogProjectFileNotXml(ILogger logger, Exception exception, string projectFile);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read {GlobalJson}, so it gives no Godot.NET.Sdk version.")]
    private static partial void LogGlobalJsonUnreadable(ILogger logger, Exception exception, string globalJson);

    /// <summary>A parsed major.minor, written <c>{Major}.{Minor}</c>.</summary>
    private readonly record struct MajorMinor(int Major, int Minor)
    {
        /// <summary>The leading major.minor of a dotted version such as <c>4.7.2.stable.mono.official</c>, or null.</summary>
        public static MajorMinor? Parse(string text)
        {
            string[] parts = text.Split('.');
            return
                parts.Length >= 2
                && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int major)
                && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minor)
                ? new MajorMinor(major, minor)
                : null;
        }

        public override string ToString() => $"{Major}.{Minor}";
    }

    /// <summary>The project's Godot.NET.Sdk version as written and its parsed major.minor.</summary>
    private readonly record struct ProjectVersion(string Text, MajorMinor Version);
}
