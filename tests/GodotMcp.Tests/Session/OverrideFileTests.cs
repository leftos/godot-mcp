using System.Diagnostics;
using System.Globalization;
using GodotMcp.Server.Session;
using GodotMcp.TestSupport;

namespace GodotMcp.Tests.Session;

public sealed class OverrideFileTests : IDisposable
{
    private const string UserOverride = "[application]\nconfig/name=\"Mine\"\n";

    private const string TextValue48 =
        "Object(InputEventKey,\n\"resource_name\": \"first\n[node name=\\\"Fake\\\"]\n"
        + "window/size/viewport_width=1\nlast\",\n\"script\": null\n)";

    /// <summary>An owner that has exited: this process's id with a start time it never had.</summary>
    private static readonly OverrideOwner Dead = new(Environment.ProcessId, OverrideOwner.Current.StartTicks - 1);

    private readonly TempDirectory _project = new();

    public void Dispose() => _project.Dispose();

    [Fact]
    public void WriteCreatesAMarkedAutoloadForTheBridge()
    {
        string bridge = _project.Combine("tools", "bridge.gd");

        OverrideFile.Write(_project.Path, Run(bridge));

        string[] lines = File.ReadAllLines(OverrideFile.PathIn(_project.Path));
        Assert.Equal(OverrideFile.Marker, lines[0]);
        Assert.Contains("[autoload]", lines);
        Assert.Contains($"GodotMcpBridge=\"*{bridge.Replace('\\', '/')}\"", lines);
    }

    [Fact]
    public void WriteKeepsJoypadsOnFocusLossByDefault() => AssertJoypadSetting(shutOutRealGamepads: false, "false");

    [Fact]
    public void WriteIgnoresUnfocusedJoypadsWhenShuttingOutRealGamepads() => AssertJoypadSetting(shutOutRealGamepads: true, "true");

    [Fact]
    public void WriteCreatesTheWindowUnfocusedAndOffScreenWhenQuiet()
    {
        OverrideFile.Write(_project.Path, Run(_project.Combine("bridge.gd")) with { Quiet = true });

        string[] lines = File.ReadAllLines(OverrideFile.PathIn(_project.Path));
        int section = Array.IndexOf(lines, "[display]");
        Assert.True(section > 0, string.Join('\n', lines));
        Assert.Equal(
            [
                "",
                "window/size/no_focus=true",
                "window/size/initial_position_type=0",
                "window/size/initial_position=Vector2i(-9999, -9999)",
                "window/size/mode=0",
            ],
            lines[(section + 1)..]
        );
        int application = Array.IndexOf(lines, "[application]");
        Assert.True(application > Array.IndexOf(lines, "[autoload]"), string.Join('\n', lines));
        Assert.Equal(["", "config/project_settings_override=\"\"", "", "[input_devices]"], lines[(application + 1)..(application + 5)]);
    }

    [Fact]
    public void WriteCreatesTheWindowUnfocusedAndMinimizedInPlaceWhenUnfocusedAndNotQuiet()
    {
        OverrideFile.Write(_project.Path, Run(_project.Combine("bridge.gd")) with { Unfocused = true });

        string[] lines = File.ReadAllLines(OverrideFile.PathIn(_project.Path));
        int section = Array.IndexOf(lines, "[display]");
        Assert.True(section > 0, string.Join('\n', lines));
        Assert.Equal(["", "window/size/no_focus=true", "window/size/mode=1"], lines[(section + 1)..]);
    }

    [Fact]
    public void WriteStartsARunWindowedWhenNeitherQuietNorUnfocused()
    {
        OverrideFile.Write(_project.Path, Run(_project.Combine("bridge.gd")));

        string[] lines = File.ReadAllLines(OverrideFile.PathIn(_project.Path));
        int section = Array.IndexOf(lines, "[display]");
        Assert.True(section > 0, string.Join('\n', lines));
        Assert.Equal(["", "window/size/mode=0"], lines[(section + 1)..]);
        Assert.Contains("config/project_settings_override=\"\"", lines);
    }

    [Fact]
    public void WriteCarriesTheProjectsFeatureVariantsOfAQuietWindow()
    {
        string project = ProjectGodot(TaggedProjectGodot());

        OverrideFile.Write(project, Run(_project.Combine("bridge.gd")) with { Quiet = true });

        string[] lines = File.ReadAllLines(OverrideFile.PathIn(project));
        int section = Array.IndexOf(lines, "[display]");
        Assert.True(section > 0, string.Join('\n', lines));
        Assert.Equal(
            [
                "",
                "window/size/no_focus=true",
                "window/size/no_focus.linux=true",
                "window/size/no_focus.windows=true",
                "window/size/initial_position_type=0",
                "window/size/initial_position_type.windows=0",
                "window/size/initial_position=Vector2i(-9999, -9999)",
                "window/size/mode=0",
            ],
            lines[(section + 1)..]
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WriteCarriesTheProjectsFeatureVariantsOfThePadFlag(bool shutOutRealGamepads)
    {
        string project = ProjectGodot(TaggedProjectGodot());
        string flag = shutOutRealGamepads ? "true" : "false";

        OverrideFile.Write(project, Run(_project.Combine("bridge.gd")) with { ShutOutRealGamepads = shutOutRealGamepads });

        string[] lines = File.ReadAllLines(OverrideFile.PathIn(project));
        int section = Array.IndexOf(lines, "[input_devices]");
        Assert.True(section > 0, string.Join('\n', lines));
        Assert.Equal(
            ["", $"{OverrideFile.IgnoreJoypadOnUnfocusedSetting}={flag}", $"{OverrideFile.IgnoreJoypadOnUnfocusedSetting}.windows={flag}", ""],
            lines[(section + 1)..Array.IndexOf(lines, "[display]")]
        );
    }

    [Fact]
    public void WriteCarriesTheProjectsPadFlagVariantAfterAMultiLineValue()
    {
        string project = ProjectGodot($"[input_devices]\n\nprobe/obj={TextValue48}\n{OverrideFile.IgnoreJoypadOnUnfocusedSetting}.windows=false\n");

        OverrideFile.Write(project, Run(_project.Combine("bridge.gd")));

        string[] lines = File.ReadAllLines(OverrideFile.PathIn(project));
        Assert.Contains($"{OverrideFile.IgnoreJoypadOnUnfocusedSetting}.windows=false", lines);
    }

    [Fact]
    public void WriteNeverCarriesASettingItDoesNotWrite()
    {
        string project = ProjectGodot(TaggedProjectGodot());

        OverrideFile.Write(project, Run(_project.Combine("bridge.gd")) with { Quiet = true });

        Assert.DoesNotContain("some/other/setting", File.ReadAllText(OverrideFile.PathIn(project)), StringComparison.Ordinal);
    }

    [Fact]
    public void WriteCarriesNoDisplayVariantsOfSettingsItDoesNotWrite()
    {
        string project = ProjectGodot(TaggedProjectGodot());

        OverrideFile.Write(project, Run(_project.Combine("bridge.gd")));

        string[] lines = File.ReadAllLines(OverrideFile.PathIn(project));
        int section = Array.IndexOf(lines, "[display]");
        Assert.True(section > 0, string.Join('\n', lines));
        Assert.Equal(["", "window/size/mode=0"], lines[(section + 1)..]);
        Assert.Contains($"{OverrideFile.IgnoreJoypadOnUnfocusedSetting}.windows=false", lines);
    }

    [Fact]
    public void WriteLeavesAProjectWithoutItsOwnFeatureVariantsAsToday()
    {
        string project = ProjectGodot(
            "[application]\n\nconfig/name=\"Theirs\"\n\n[display]\n\nwindow/size/viewport_width=800\nsome/other/setting.windows=1\n"
        );

        OverrideFile.Write(project, Run(_project.Combine("bridge.gd")) with { Quiet = true });

        string[] lines = File.ReadAllLines(OverrideFile.PathIn(project));
        int section = Array.IndexOf(lines, "[display]");
        Assert.True(section > 0, string.Join('\n', lines));
        Assert.Equal(
            [
                "",
                "window/size/no_focus=true",
                "window/size/initial_position_type=0",
                "window/size/initial_position=Vector2i(-9999, -9999)",
                "window/size/mode=0",
            ],
            lines[(section + 1)..]
        );
    }

    [Fact]
    public void WriteCarriesTheProjectsFeatureVariantsOfTheWindowModeAndTheOverrideName()
    {
        string project = ProjectGodot(
            "[application]\n\nconfig/project_settings_override.windows=\"user://window.cfg\"\n\n[display]\n\nwindow/size/mode.windows=3\n"
        );

        OverrideFile.Write(project, Run(_project.Combine("bridge.gd")));

        string[] lines = File.ReadAllLines(OverrideFile.PathIn(project));
        int application = Array.IndexOf(lines, "[application]");
        Assert.True(application > 0, string.Join('\n', lines));
        Assert.Equal(
            ["", "config/project_settings_override=\"\"", "config/project_settings_override.windows=\"\"", ""],
            lines[(application + 1)..(application + 5)]
        );
        Assert.Equal(["", "window/size/mode=0", "window/size/mode.windows=0"], lines[(Array.IndexOf(lines, "[display]") + 1)..]);
    }

    [Fact]
    public void AFileWithFeatureVariantsReadsTheSameValues()
    {
        string project = ProjectGodot(TaggedProjectGodot());
        string bridge = _project.Combine("bridge.gd");

        OverrideFile.Write(project, Run(bridge) with { Quiet = true });

        Assert.True(OverrideFile.SetsForThisServer(Text(), Run(bridge) with { Quiet = true }));
        Assert.False(OverrideFile.SetsForThisServer(Text(), Run(bridge)));
    }

    [Fact]
    public void AFeatureVariantLineAloneIsNotABridgeValue()
    {
        string bridge = _project.Combine("bridge.gd").Replace('\\', '/');
        File.WriteAllText(
            OverrideFile.PathIn(_project.Path),
            $"{OverrideFile.Marker}\n{OverrideFile.OwnersPrefix}{OverrideOwner.Current}\n[autoload]\n\n{OverrideFile.AutoloadName}=\"*{bridge}\"\n\n"
                + $"[input_devices]\n\n{OverrideFile.IgnoreJoypadOnUnfocusedSetting}=false\n\n"
                + $"[display]\n\n{OverrideFile.NoFocusSetting}.windows=true\n"
        );

        Assert.True(OverrideFile.SetsForThisServer(Text(), Run(bridge) with { KeepsPlayerStart = true }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriteLeavesAUserStartedGamesWindowAndSettingsFileAsTheyWere(bool unfocused)
    {
        OverrideRequest request = Run(_project.Combine("bridge.gd")) with { Unfocused = unfocused, KeepsPlayerStart = true };

        OverrideFile.Write(_project.Path, request);

        string[] lines = File.ReadAllLines(OverrideFile.PathIn(_project.Path));
        int section = Array.IndexOf(lines, "[display]");
        string[] display = section < 0 ? [] : lines[(section + 1)..];
        Assert.Equal(unfocused ? ["", "window/size/no_focus=true", "window/size/mode=1"] : [], display);
        Assert.DoesNotContain("[application]", lines);
        Assert.True(OverrideFile.SetsForThisServer(Text(), request));
    }

    [Fact]
    public void AFileWithoutTheWindowedStartLinesIsNotThisServersForARun()
    {
        OverrideRequest run = Run(_project.Combine("bridge.gd"));
        OverrideFile.Write(_project.Path, run with { KeepsPlayerStart = true });

        Assert.False(OverrideFile.SetsForThisServer(Text(), run));
    }

    private void AssertJoypadSetting(bool shutOutRealGamepads, string expected)
    {
        OverrideFile.Write(_project.Path, Run(_project.Combine("bridge.gd")) with { ShutOutRealGamepads = shutOutRealGamepads });

        string[] lines = File.ReadAllLines(OverrideFile.PathIn(_project.Path));
        int section = Array.IndexOf(lines, "[input_devices]");
        int setting = Array.IndexOf(lines, $"joypads/ignore_joypad_on_unfocused_application={expected}");
        Assert.Equal(OverrideFile.Marker, lines[0]);
        Assert.True(section > 0, string.Join('\n', lines));
        Assert.True(setting > section, string.Join('\n', lines));
        Assert.DoesNotContain(lines[(section + 1)..setting], line => line.StartsWith('['));
    }

    [Fact]
    public void WriteRefusesAnUnmarkedFileAndLeavesItByteIdentical()
    {
        string path = OverrideFile.PathIn(_project.Path);
        File.WriteAllText(path, UserOverride);
        byte[] before = File.ReadAllBytes(path);

        SessionException refused = Assert.Throws<SessionException>(() => OverrideFile.Write(_project.Path, Run(_project.Combine("bridge.gd"))));

        Assert.Contains(path, refused.Message, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void WriteReplacesAStaleMarkedFile()
    {
        string path = OverrideFile.PathIn(_project.Path);
        File.WriteAllText(path, $"{OverrideFile.Marker}\n[autoload]\n\nGodotMcpBridge=\"*D:/gone/old_bridge.gd\"\n");
        string bridge = _project.Combine("new_bridge.gd");

        OverrideFile.Write(_project.Path, Run(bridge));

        string content = File.ReadAllText(path);
        Assert.DoesNotContain("old_bridge.gd", content, StringComparison.Ordinal);
        Assert.Contains(bridge.Replace('\\', '/'), content, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseDeletesAMarkedFile()
    {
        OverrideFile.Write(_project.Path, Run(_project.Combine("bridge.gd")));

        Assert.True(OverrideFile.Release(_project.Path));
        Assert.False(File.Exists(OverrideFile.PathIn(_project.Path)));
    }

    [Fact]
    public void ReleaseLeavesAnUnmarkedFileByteIdentical()
    {
        string path = OverrideFile.PathIn(_project.Path);
        File.WriteAllText(path, UserOverride);
        byte[] before = File.ReadAllBytes(path);

        Assert.False(OverrideFile.Release(_project.Path));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void ReleaseWithoutAFileDoesNothing() => Assert.False(OverrideFile.Release(_project.Path));

    [Fact]
    public void RemoveIfStaleDeletesAMarkedFileWhoseOwnersHaveExited()
    {
        WriteMarked($"{OverrideFile.OwnersPrefix}{Dead}\n");

        Assert.Equal(new LeftoverRemoval(LeftoverState.Removed), OverrideFile.RemoveIfStale(_project.Path));
        Assert.False(File.Exists(OverrideFile.PathIn(_project.Path)));
    }

    [Fact]
    public void RemoveIfStaleDeletesAMarkedFileWithoutAnOwnersLine()
    {
        WriteMarked("");

        Assert.Equal(new LeftoverRemoval(LeftoverState.Removed), OverrideFile.RemoveIfStale(_project.Path));
        Assert.False(File.Exists(OverrideFile.PathIn(_project.Path)));
    }

    [Fact]
    public void RemoveIfStaleKeepsAMarkedFileALiveOwnerNames()
    {
        Process foreign = RegistryHarness.StartStandInGame();
        try
        {
            WriteMarked($"{OverrideFile.OwnersPrefix}{Dead},{new OverrideOwner(foreign.Id, foreign.StartTime.ToUniversalTime().Ticks)}\n");

            LeftoverRemoval removal = OverrideFile.RemoveIfStale(_project.Path);

            Assert.Equal(new LeftoverRemoval(LeftoverState.LiveOwner, foreign.Id.ToString(CultureInfo.InvariantCulture)), removal);
            Assert.True(File.Exists(OverrideFile.PathIn(_project.Path)));
        }
        finally
        {
            RegistryHarness.EndStandInGame(foreign);
        }
    }

    [Fact]
    public void RemoveIfStaleKeepsAMarkedFileWithAnOwnerItCannotRead()
    {
        WriteMarked($"{OverrideFile.OwnersPrefix}{Dead},v2:host/1234\n");

        Assert.Equal(new LeftoverRemoval(LeftoverState.UnreadableOwner, "v2:host/1234"), OverrideFile.RemoveIfStale(_project.Path));
        Assert.True(File.Exists(OverrideFile.PathIn(_project.Path)));
    }

    [Fact]
    public void RemoveIfStaleLeavesAnUnmarkedFileByteIdentical()
    {
        string path = OverrideFile.PathIn(_project.Path);
        File.WriteAllText(path, UserOverride);
        byte[] before = File.ReadAllBytes(path);

        Assert.Equal(new LeftoverRemoval(LeftoverState.NotOurs), OverrideFile.RemoveIfStale(_project.Path));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void RemoveIfStaleKeepsAFileAnotherHandleHoldsOpen()
    {
        WriteMarked($"{OverrideFile.OwnersPrefix}{Dead}\n");
        string path = OverrideFile.PathIn(_project.Path);

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            Assert.Equal(new LeftoverRemoval(LeftoverState.InUse), OverrideFile.RemoveIfStale(_project.Path));
        }

        Assert.True(File.Exists(path));
    }

    [Fact]
    public void RemoveIfStaleLeavesAFileWrittenWhileItWasJudged()
    {
        WriteMarked($"{OverrideFile.OwnersPrefix}{Dead}\n");
        string path = OverrideFile.PathIn(_project.Path);
        OverrideOwner otherDead = new(Environment.ProcessId, OverrideOwner.Current.StartTicks - 2);
        long judgedLength = new FileInfo(path).Length;

        LeftoverRemoval removal = LeftoverFile.RemoveIfStale(
            path,
            text =>
            {
                File.WriteAllText(path, text.Replace(Dead.ToString(), otherDead.ToString(), StringComparison.Ordinal));
                return null;
            }
        );

        Assert.Equal(new LeftoverRemoval(LeftoverState.Changed), removal);
        Assert.Equal(judgedLength, new FileInfo(path).Length);
        Assert.Contains(otherDead.ToString(), File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void RemoveIfStaleDeletesWhileItsHandleRefusesAWrite()
    {
        WriteMarked($"{OverrideFile.OwnersPrefix}{Dead}\n");
        string path = OverrideFile.PathIn(_project.Path);
        bool writeRefused = false;

        LeftoverRemoval removal = LeftoverFile.RemoveIfStale(
            path,
            _ => null,
            () =>
            {
                Assert.Throws<IOException>(() => File.WriteAllText(path, "a peer's write\n"));
                writeRefused = true;
            }
        );

        Assert.Equal(new LeftoverRemoval(LeftoverState.Removed), removal);
        Assert.True(writeRefused, "the delete ran while its handle was open");
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void RemoveIfStaleLetsAnotherReaderOpenAFileItKeepsWhileItJudges()
    {
        WriteMarked($"{OverrideFile.OwnersPrefix}{OverrideOwner.Current}\n");
        string path = OverrideFile.PathIn(_project.Path);

        LeftoverRemoval removal = LeftoverFile.RemoveIfStale(
            path,
            _ =>
            {
                using FileStream reader = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return LeftoverFile.KeepReason([OverrideOwner.Current.ToString()]);
            }
        );

        Assert.Equal(new LeftoverRemoval(LeftoverState.OwnedHere), removal);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void RemoveIfStaleWithoutAFileFindsNothing() =>
        Assert.Equal(new LeftoverRemoval(LeftoverState.Absent), OverrideFile.RemoveIfStale(_project.Path));

    [Fact]
    public void AFileThisServerWroteSetsTheSameValuesAndNoOtherOnes()
    {
        string bridge = _project.Combine("bridge.gd");
        OverrideFile.Write(_project.Path, Run(bridge) with { Quiet = true });

        Assert.True(OverrideFile.SetsForThisServer(Text(), Run(bridge) with { Quiet = true }));
        Assert.False(OverrideFile.SetsForThisServer(Text(), Run(bridge) with { ShutOutRealGamepads = true, Quiet = true }));
        Assert.False(OverrideFile.SetsForThisServer(Text(), Run(bridge)));
        Assert.False(OverrideFile.SetsForThisServer(Text(), Run(_project.Combine("other.gd")) with { Quiet = true }));
    }

    [Fact]
    public void AnUnfocusedFileSetsNoValuesOfAFocusedWrite()
    {
        string bridge = _project.Combine("bridge.gd");
        OverrideFile.Write(_project.Path, Run(bridge) with { Unfocused = true });

        Assert.True(OverrideFile.SetsForThisServer(Text(), Run(bridge) with { Unfocused = true }));
        Assert.False(OverrideFile.SetsForThisServer(Text(), Run(bridge)));
    }

    [Fact]
    public void AFileThatDoesNotListThisServerIsNotItsWhateverItSets()
    {
        string bridge = _project.Combine("bridge.gd");
        OverrideFile.Write(_project.Path, Run(bridge));
        string path = OverrideFile.PathIn(_project.Path);
        string[] lines = File.ReadAllLines(path);
        lines[1] = $"{OverrideFile.OwnersPrefix}{Dead}";
        File.WriteAllText(path, string.Join('\n', lines) + "\n");

        Assert.False(OverrideFile.SetsForThisServer(Text(), Run(bridge)));
    }

    [Fact]
    public void AnUnmarkedFileSetsNothingAndAMissingOneHasNoText()
    {
        string bridge = _project.Combine("bridge.gd");
        string? missing = OverrideFile.ReadText(_project.Path);
        File.WriteAllText(OverrideFile.PathIn(_project.Path), UserOverride);

        Assert.Null(missing);
        Assert.False(OverrideFile.IsMarked(Text()));
        Assert.False(OverrideFile.SetsForThisServer(Text(), Run(bridge)));
    }

    [Fact]
    public void WriteAppendsProjectSettingsAfterTheBridgesLines()
    {
        string bridge = _project.Combine("bridge.gd");
        const string settings = "; godot-mcp project settings\n\n[gmcp]\n\nvalue=\"Seen\"\n";

        OverrideFile.Write(_project.Path, Run(bridge) with { ProjectSettings = settings });

        string text = File.ReadAllText(OverrideFile.PathIn(_project.Path));
        string autoload = $"{OverrideFile.AutoloadName}=\"*{bridge.Replace('\\', '/')}\"";
        Assert.Contains(autoload, text, StringComparison.Ordinal);
        Assert.Contains(ProjectSettingsText.BlockMarker, text, StringComparison.Ordinal);
        Assert.True(text.IndexOf(autoload, StringComparison.Ordinal) < text.IndexOf(ProjectSettingsText.BlockMarker, StringComparison.Ordinal));
        Assert.EndsWith(settings, text, StringComparison.Ordinal);
    }

    [Fact]
    public void AProjectSettingNamedLikeABridgeFlagIsNotReadAsOne()
    {
        string bridge = _project.Combine("bridge.gd");
        const string settings = "; godot-mcp project settings\n\n[foo]\n\nwindow/size/initial_position=1\n";

        OverrideFile.Write(_project.Path, Run(bridge) with { ProjectSettings = settings });

        Assert.True(OverrideFile.SetsForThisServer(Text(), Run(bridge) with { ProjectSettings = settings }));
        Assert.False(OverrideFile.SetsForThisServer(Text(), Run(bridge) with { Quiet = true, ProjectSettings = settings }));
    }

    [Fact]
    public void ASharedFileWithOtherProjectSettingsIsRefusedNamingThem()
    {
        Process foreign = RegistryHarness.StartStandInGame();
        try
        {
            string bridge = _project.Combine("bridge.gd");
            const string theirs = "; godot-mcp project settings\n\n[gmcp]\n\nvalue=\"Theirs\"\n";
            const string ours = "; godot-mcp project settings\n\n[gmcp]\n\nvalue=\"Ours\"\n";
            OverrideOwner owner = new(foreign.Id, foreign.StartTime.ToUniversalTime().Ticks);
            File.WriteAllText(
                OverrideFile.PathIn(_project.Path),
                $"{OverrideFile.Marker}\n{OverrideFile.OwnersPrefix}{owner}\n[autoload]\n\nGodotMcpBridge=\"*{bridge.Replace('\\', '/')}\"\n\n"
                    + $"[input_devices]\n\n{OverrideFile.IgnoreJoypadOnUnfocusedSetting}=false\n\n{theirs}"
            );

            SessionException refused = Assert.Throws<SessionException>(() =>
                OverrideFile.Write(_project.Path, Run(bridge) with { ProjectSettings = ours })
            );

            Assert.Equal(
                $"{_project.Path}'s override.cfg is in use by another godot-mcp server (pid {foreign.Id}) with quiet=false, "
                    + "shutOutRealGamepads=false and projectSettings=gmcp/value=\"Theirs\"; start this session with the same values, or "
                    + "end that server's sessions on the folder first.",
                refused.Message
            );
        }
        finally
        {
            RegistryHarness.EndStandInGame(foreign);
        }
    }

    [Fact]
    public void ReleaseDeletesTheFileWithItsSettings()
    {
        OverrideFile.Write(
            _project.Path,
            Run(_project.Combine("bridge.gd")) with
            {
                ProjectSettings = "; godot-mcp project settings\n\n[gmcp]\n\nvalue=\"Seen\"\n",
            }
        );

        Assert.True(OverrideFile.Release(_project.Path));
        Assert.False(File.Exists(OverrideFile.PathIn(_project.Path)));
    }

    /// <summary>A run's request with everything off: neither quiet nor unfocused, no pad shut-out, no project settings.</summary>
    internal static OverrideRequest Run(string bridge) => new(bridge, false, false, false, false, "");

    /// <summary>The project's override.cfg, which the test has written.</summary>
    private string Text() => OverrideFile.ReadText(_project.Path)!;

    /// <summary>The project.godot the feature-variant tests read: the bridge's settings feature-tagged, and one of another setting's.</summary>
    private static string TaggedProjectGodot() =>
        "[display]\n\n"
        + $"{OverrideFile.NoFocusSetting}.windows=false\n"
        + $"{OverrideFile.NoFocusSetting}.linux=false\n"
        + $"{OverrideFile.InitialPositionTypeSetting}.windows=0\n"
        + "some/other/setting.windows=1\n"
        + $"\n[input_devices]\n\n{OverrideFile.IgnoreJoypadOnUnfocusedSetting}.windows=false\n";

    /// <summary>Gives the test's project folder a project.godot holding <paramref name="content"/> and returns the folder.</summary>
    private string ProjectGodot(string content)
    {
        File.WriteAllText(Path.Combine(_project.Path, "project.godot"), content);
        return _project.Path;
    }

    /// <summary>Writes a marked file whose owners line is <paramref name="ownersLine"/> (empty for none) and a bridge autoload.</summary>
    private void WriteMarked(string ownersLine) =>
        File.WriteAllText(
            OverrideFile.PathIn(_project.Path),
            $"{OverrideFile.Marker}\n{ownersLine}[autoload]\n\nGodotMcpBridge=\"*D:/gone/bridge.gd\"\n"
        );
}
