using GodotMcp.TestSupport;

namespace GodotMcp.Tests.TestSupport;

/// <summary>
/// The rule that rewrites a C# project's csproj to the Godot the tests run on: the engine's Godot.NET.Sdk version and
/// TargetFramework, everything else left untouched, and an InvalidOperationException naming the element that is missing.
/// </summary>
public sealed class EngineSdkTests
{
    private static string FixtureCsproj => File.ReadAllText(Path.Combine(RepoPaths.Root, "tests", "fixtures", "CsProbe", "CsProbe.csproj"));

    [Fact]
    public void TheFixturesOwnVersionChangesNothing()
    {
        string csproj = FixtureCsproj;

        Assert.Equal(csproj, EngineSdk.Adjust(csproj, "4.7.2.stable.mono.official"));
    }

    [Fact]
    public void A48VersionRewritesTheSdkAndTheFrameworkOnly()
    {
        string csproj = FixtureCsproj;

        string adjusted = EngineSdk.Adjust(csproj, "4.8.stable.mono.official");

        Assert.Equal(Expected(csproj, "4.8.0", "net10.0"), adjusted);
        Assert.Contains("Godot.NET.Sdk/4.8.0", adjusted, StringComparison.Ordinal);
        Assert.Contains("<TargetFramework>net10.0</TargetFramework>", adjusted, StringComparison.Ordinal);
    }

    [Fact]
    public void APatchVersionKeepsItsThreeParts()
    {
        string csproj = FixtureCsproj;

        string adjusted = EngineSdk.Adjust(csproj, "4.8.1.stable.mono.official");

        Assert.Equal(Expected(csproj, "4.8.1", "net10.0"), adjusted);
    }

    [Fact]
    public void ATwoDigitMinorIsNotCutToItsFirstDigit()
    {
        string csproj = FixtureCsproj;

        string adjusted = EngineSdk.Adjust(csproj, "4.10.stable.mono.official");

        Assert.Equal(Expected(csproj, "4.10.0", "net10.0"), adjusted);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-version")]
    public void ANullOrUnparsableVersionChangesNothing(string? productVersion)
    {
        string csproj = FixtureCsproj;

        Assert.Equal(csproj, EngineSdk.Adjust(csproj, productVersion));
    }

    [Fact]
    public void ACsprojWithoutTheGodotSdkThrowsNamingIt()
    {
        const string csproj =
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net8.0</TargetFramework>\n  </PropertyGroup>\n</Project>\n";

        InvalidOperationException missing = Assert.Throws<InvalidOperationException>(() => EngineSdk.Adjust(csproj, "4.8.stable.mono.official"));

        Assert.Equal("The project file names no Godot.NET.Sdk/<version> Sdk.", missing.Message);
    }

    [Fact]
    public void ACsprojWithoutATargetFrameworkThrowsNamingIt()
    {
        const string csproj = "<Project Sdk=\"Godot.NET.Sdk/4.7.2\" />\n";

        InvalidOperationException missing = Assert.Throws<InvalidOperationException>(() => EngineSdk.Adjust(csproj, "4.8.stable.mono.official"));

        Assert.Equal("The project file has no TargetFramework element.", missing.Message);
    }

    private static string Expected(string csproj, string sdkVersion, string framework) =>
        csproj
            .Replace("Godot.NET.Sdk/4.7.2", $"Godot.NET.Sdk/{sdkVersion}", StringComparison.Ordinal)
            .Replace("<TargetFramework>net8.0</TargetFramework>", $"<TargetFramework>{framework}</TargetFramework>", StringComparison.Ordinal);
}
