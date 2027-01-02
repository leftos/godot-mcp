using System.Globalization;

namespace GodotMcp.Server.Session;

/// <summary>A Godot version's major.minor, written <c>{Major}.{Minor}</c>.</summary>
internal readonly record struct MajorMinor(int Major, int Minor)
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

    /// <summary>Whether this version comes before <paramref name="other"/>, by major, then by minor as a number.</summary>
    public bool IsOlderThan(MajorMinor other) => (Major, Minor).CompareTo((other.Major, other.Minor)) < 0;

    public override string ToString() => $"{Major}.{Minor}";
}
