using System.Globalization;
using System.Text.RegularExpressions;

namespace GodotMcp.TestSupport;

/// <summary>
/// The Godot.NET.Sdk version and TargetFramework the Godot an integration test run uses writes into a C# project: the
/// leading major.minor.patch of its product version, and net10.0 from Godot 4.8 on (net8.0 before it), as each version's
/// ProjectGenerator.cs writes them.
/// </summary>
public static class EngineSdk
{
    private const int NetTenMajor = 4;
    private const int NetTenMinor = 8;

    private static readonly Regex SdkRegex = new(@"Godot\.NET\.Sdk/[^<>""'\s]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex FrameworkRegex = new("<TargetFramework>[^<]*</TargetFramework>", RegexOptions.CultureInvariant);
    private static readonly Regex LeadingVersionRegex = new(@"^([0-9]+)\.([0-9]+)(?:\.([0-9]+))?", RegexOptions.CultureInvariant);

    /// <summary>
    /// <paramref name="csproj"/> with its <c>Godot.NET.Sdk/&lt;version&gt;</c> set to the engine's and its
    /// <c>TargetFramework</c> to the engine's framework, everything else untouched. The engine is the leading
    /// major.minor.patch of <paramref name="productVersion"/>, padded to three parts; a null version or one with no
    /// leading major.minor returns the text unchanged. Throws <see cref="InvalidOperationException"/> when the text
    /// holds no Godot.NET.Sdk version or no TargetFramework element.
    /// </summary>
    public static string Adjust(string csproj, string? productVersion)
    {
        ArgumentNullException.ThrowIfNull(csproj);
        if (EngineVersion.Parse(productVersion) is not { } engine)
        {
            return csproj;
        }

        if (!SdkRegex.IsMatch(csproj))
        {
            throw new InvalidOperationException("The project file names no Godot.NET.Sdk/<version> Sdk.");
        }

        string withSdk = SdkRegex.Replace(csproj, $"Godot.NET.Sdk/{engine.SdkVersion}");
        if (!FrameworkRegex.IsMatch(withSdk))
        {
            throw new InvalidOperationException("The project file has no TargetFramework element.");
        }

        return FrameworkRegex.Replace(withSdk, $"<TargetFramework>{engine.Framework}</TargetFramework>");
    }

    /// <summary>The engine's Godot.NET.Sdk version and TargetFramework, parsed from a Godot product version.</summary>
    private readonly record struct EngineVersion(string SdkVersion, string Framework)
    {
        /// <summary>
        /// The engine from the leading major.minor[.patch] of <paramref name="productVersion"/> such as
        /// <c>4.8.stable.mono.official</c>; null when it is null or has no leading major.minor.
        /// </summary>
        public static EngineVersion? Parse(string? productVersion)
        {
            Match match = LeadingVersionRegex.Match(productVersion ?? string.Empty);
            if (!match.Success || !Read(match.Groups[1].Value, out int major) || !Read(match.Groups[2].Value, out int minor))
            {
                return null;
            }

            int patch = 0;
            if (match.Groups[3].Success && !Read(match.Groups[3].Value, out patch))
            {
                return null;
            }

            return new EngineVersion($"{major}.{minor}.{patch}", FrameworkOf(major, minor));
        }

        private static string FrameworkOf(int major, int minor) =>
            major > NetTenMajor || (major == NetTenMajor && minor >= NetTenMinor) ? "net10.0" : "net8.0";

        private static bool Read(string digits, out int value) => int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }
}
