namespace GodotMcp.Dotnet.Loader;

/// <summary>
/// Decides whether the game's loaded <c>GodotSharp</c> is one this helper runs against: major 4, minor 7 or 8, any build
/// or revision. Several minors are safe because the helper is compiled against the oldest accepted GodotSharp, and an
/// assembly built against an older GodotSharp binds to a newer one, never the other way round.
/// </summary>
internal static class SupportedGodotSharp
{
    private const int Major = 4;
    private const int MinMinor = 7;
    private const int MaxMinor = 8;

    /// <summary>
    /// Null when the version is accepted; otherwise a one-line refusal naming the version, or saying it is unknown.
    /// </summary>
    internal static string? Refusal(Version? version)
    {
        if (version is null)
        {
            return "GodotSharp of an unknown version is loaded; this helper supports Godot 4.7 and 4.8";
        }

        if (version.Major == Major && version.Minor is >= MinMinor and <= MaxMinor)
        {
            return null;
        }

        return $"GodotSharp {version} is loaded; this helper supports Godot 4.7 and 4.8";
    }
}
