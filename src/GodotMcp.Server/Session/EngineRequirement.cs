using System.Text.Json;
using System.Text.RegularExpressions;
using GodotMcp.Server.Tools;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;

namespace GodotMcp.Server.Session;

/// <summary>
/// Refuses starting a project on a Godot it does not ask for. godot-mcp.json's <c>"godot": "4.8"</c> asks for that major.minor
/// exactly; without it, the highest version in project.godot's <c>config/features</c> is the oldest Godot let through, since an
/// editor writes its own major.minor there at every save (<c>core/config/project_settings.cpp</c>). Patch versions are not compared.
/// </summary>
internal static partial class EngineRequirement
{
    /// <summary>Throws the <see cref="Refusal"/> of starting <paramref name="godotPath"/> on the project, if there is one.</summary>
    /// <exception cref="SessionException">The project asks for another Godot, or its godot-mcp.json's "godot" cannot be read.</exception>
    internal static void Require(string projectDir, string godotPath, Func<string, string?> versionOf, ILogger logger)
    {
        if (Refusal(projectDir, godotPath, versionOf, logger) is { } refusal)
        {
            throw new SessionException(refusal);
        }
    }

    /// <summary>
    /// <see cref="Require(string, string, Func{string, string?}, ILogger)"/> with the Godot a launch would start, which is looked up
    /// only when the project states a version.
    /// </summary>
    /// <exception cref="SessionException">The project asks for another Godot, its "godot" cannot be read, or Godot was not found.</exception>
    internal static void Require(string projectDir, Func<string, string?> versionOf, ILogger logger)
    {
        if ((Key(projectDir) ?? HighestFeature(ProjectFile(projectDir))) is not null)
        {
            Require(projectDir, Installation.FindGodot(), versionOf, logger);
        }
    }

    /// <summary>
    /// Why <paramref name="godotPath"/> may not be started on <paramref name="projectDir"/>, or null when it may. Its version is
    /// read with <paramref name="versionOf"/> only when the project states one; a version that is null or unparsable is logged as
    /// a warning and let through.
    /// </summary>
    /// <exception cref="SessionException">The godot-mcp.json's "godot" cannot be read, with the profile's own message.</exception>
    internal static string? Refusal(string projectDir, string godotPath, Func<string, string?> versionOf, ILogger logger)
    {
        MajorMinor? key = Key(projectDir);
        string projectFile = ProjectFile(projectDir);
        if ((key ?? HighestFeature(projectFile)) is not { } asked)
        {
            return null;
        }

        if (versionOf(godotPath) is not { } text || MajorMinor.Parse(text) is not { } server)
        {
            LogVersionUnreadable(logger, godotPath, asked);
            return null;
        }

        if (key is not null)
        {
            return server == asked ? null : KeyMessage(Path.Combine(projectDir, ProjectProfile.FileName), godotPath, asked, server);
        }

        return server.IsOlderThan(asked) ? FloorMessage(projectFile, godotPath, asked, server) : null;
    }

    /// <summary>
    /// The godot-mcp.json <c>godot</c> value, a string of exactly major.minor; anything else is refused by
    /// <paramref name="refuse"/> with the problem, which ends without a period.
    /// </summary>
    internal static MajorMinor ParseKey(JsonElement value, Func<string, McpException> refuse)
    {
        string text = value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
        return text.Count(character => character == '.') == 1 && MajorMinor.Parse(text) is { } version
            ? version
            : throw refuse($"\"godot\" is {value.GetRawText()}; expected a Godot version as \"major.minor\", such as \"4.8\"");
    }

    private static string ProjectFile(string projectDir) => Path.Combine(projectDir, "project.godot");

    private static MajorMinor? Key(string projectDir)
    {
        try
        {
            return ProjectProfile.LoadGodot(projectDir);
        }
        catch (McpException e)
        {
            throw new SessionException(e.Message, e);
        }
    }

    /// <summary>The highest version among the project's <c>config/features</c>; null when it lists none or there is no file.</summary>
    private static MajorMinor? HighestFeature(string projectFile)
    {
        string? features = File.Exists(projectFile) ? PrepScan.RawSetting(projectFile, "[application]", "config/features") : null;
        return features is null
            ? null
            : VersionEntry()
                .Matches(features)
                .Select(match => MajorMinor.Parse(match.Groups[1].Value))
                .Where(version => version is not null)
                .MaxBy(version => (version!.Value.Major, version.Value.Minor));
    }

    private static string KeyMessage(string profile, string godotPath, MajorMinor asked, MajorMinor server) =>
        $"{profile} asks for Godot {asked} (\"godot\"), and the server's Godot ({godotPath}) is {server}, so Godot was not started. "
        + $"Point GODOT_PATH at a Godot {asked} console executable, or change \"godot\".";

    private static string FloorMessage(string projectFile, string godotPath, MajorMinor asked, MajorMinor server) =>
        $"{projectFile} was last saved by Godot {asked} (config/features), and the server's Godot ({godotPath}) is {server}, which is "
        + $"older, so Godot was not started. Point GODOT_PATH at a Godot {asked} console executable, or name the version to run on as "
        + $"\"godot\": \"{server}\" in godot-mcp.json.";

    /// <summary>A quoted entry made only of digits and dots, such as <c>"4.8"</c>.</summary>
    [GeneratedRegex("\"([0-9.]+)\"")]
    private static partial Regex VersionEntry();

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Could not read the Godot version of {GodotPath}, so it was not checked against the Godot {Asked} the project asks for."
    )]
    private static partial void LogVersionUnreadable(ILogger logger, string godotPath, MajorMinor asked);
}
