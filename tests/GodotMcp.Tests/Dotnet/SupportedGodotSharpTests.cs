using GodotMcp.Dotnet.Loader;

namespace GodotMcp.Tests.Dotnet;

/// <summary>
/// The GodotSharp versions the helper loads against: major 4 with minor 7 or 8, any build or revision, and every other
/// version refused by name.
/// </summary>
public sealed class SupportedGodotSharpTests
{
    [Theory]
    [InlineData("4.7.0.0")]
    [InlineData("4.7.2.0")]
    [InlineData("4.8.0.0")]
    [InlineData("4.8.1.0")]
    public void AnAcceptedVersionHasNoRefusal(string version) => Assert.Null(SupportedGodotSharp.Refusal(Version.Parse(version)));

    [Theory]
    [InlineData("4.6.0.0")]
    [InlineData("4.9.0.0")]
    [InlineData("3.7.0.0")]
    [InlineData("5.8.0.0")]
    public void AnUnsupportedVersionIsRefusedByName(string version) =>
        Assert.Equal($"GodotSharp {version} is loaded; this helper supports Godot 4.7 and 4.8", SupportedGodotSharp.Refusal(Version.Parse(version)));

    [Fact]
    public void AnUnknownVersionIsRefusedAsUnknown() =>
        Assert.Equal("GodotSharp of an unknown version is loaded; this helper supports Godot 4.7 and 4.8", SupportedGodotSharp.Refusal(null));
}
