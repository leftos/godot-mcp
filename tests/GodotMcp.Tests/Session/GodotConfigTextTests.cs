using GodotMcp.Server.Session;

namespace GodotMcp.Tests.Session;

/// <summary>The shared reader of Godot settings texts: sections, keys and values, with multi-line values kept whole.</summary>
public sealed class GodotConfigTextTests
{
    [Fact]
    public void ReadsPlainSettingsInTwoSections() =>
        Assert.Equal(
            [
                new ConfigEntry("[display]", "window/size/viewport_width", "1920"),
                new ConfigEntry("[display]", "window/size/viewport_height", "1080"),
                new ConfigEntry("[application]", "config/name", "\"Game\""),
            ],
            GodotConfigText.Read([
                "[display]",
                "",
                "window/size/viewport_width=1920",
                "window/size/viewport_height=1080",
                "",
                "[application]",
                "",
                "config/name=\"Game\"",
            ])
        );

    [Fact]
    public void TrimsSpacesAroundTheEqualsSign() =>
        Assert.Equal(
            [new ConfigEntry("[display]", "key", "value"), new ConfigEntry("[display]", "other", "two words")],
            GodotConfigText.Read(["[display]", "  key  =  value  ", "other\t=\ttwo words"])
        );

    [Fact]
    public void ReadsTextBeforeTheFirstSectionWithAnEmptySection() =>
        Assert.Equal(
            [new ConfigEntry("", "config_version", "5"), new ConfigEntry("[application]", "config/name", "\"Game\"")],
            GodotConfigText.Read(["config_version=5", "[application]", "config/name=\"Game\""])
        );

    [Fact]
    public void SkipsACommentLineHoldingAQuoteAndAnEqualsSign() =>
        Assert.Equal(
            [new ConfigEntry("[display]", "key", "value")],
            GodotConfigText.Read(["; note=\"not a setting\" and key=other", "[display]", "; \"quoted\" = value", "key=value"])
        );

    [Fact]
    public void ReadsAnEmptyTextAsNoEntries() => Assert.Empty(GodotConfigText.Read([]));

    [Fact]
    public void SkipsLinesThatAreNotSettings() =>
        Assert.Equal([new ConfigEntry("[display]", "key", "value")], GodotConfigText.Read(["[display]", "not a setting", "=value", "key=value"]));

    [Fact]
    public void ReadsAQuotedKeyHoldingAnEqualsSign()
    {
        string[] lines = ["[display]", "\"probe/a=b\"=1", "window/size/viewport_width=1600", "probe/text=\"first", "last\""];

        Assert.Equal(
            [
                new ConfigEntry("[display]", "\"probe/a=b\"", "1"),
                new ConfigEntry("[display]", "window/size/viewport_width", "1600"),
                new ConfigEntry("[display]", "probe/text", "\"first\nlast\""),
            ],
            GodotConfigText.Read(lines)
        );
    }

    [Fact]
    public void ReadsAQuotedKeyWithAnEscapedQuoteAndAnEqualsSign() =>
        Assert.Equal([new ConfigEntry("[display]", "\"a\\\"=b\"", "2")], GodotConfigText.Read(["[display]", "\"a\\\"=b\"=2"]));

    [Fact]
    public void SkipsAQuotedKeyThatNeverClosesAndReadsTheNextLine() =>
        Assert.Equal(
            [new ConfigEntry("[display]", "window/size/viewport_width", "1600")],
            GodotConfigText.Read(["[display]", "\"open=1", "window/size/viewport_width=1600"])
        );

    [Fact]
    public void SkipsAQuotedKeyWithNoEqualsAfterItsClosingQuote() =>
        Assert.Equal(
            [new ConfigEntry("[display]", "window/size/viewport_width", "1600")],
            GodotConfigText.Read(["[display]", "\"a=b\"", "window/size/viewport_width=1600"])
        );

    [Fact]
    public void ReadsAPlainKeyAtTheFirstEqualsSign() =>
        Assert.Equal([new ConfigEntry("[display]", "probe/a", "b=1")], GodotConfigText.Read(["[display]", "probe/a=b=1"]));

    [Fact]
    public void ReadsAStringOverSeveralLinesAsOneValue()
    {
        string[] lines =
        [
            "[application]",
            @"config/description=""First",
            "[tag]",
            "key=value",
            "; text",
            @"escaped \"" quote",
            @"escaped backslash \\""",
            @"config/name=""After""",
        ];
        string expectedValue = string.Join('\n', @"""First", "[tag]", "key=value", "; text", @"escaped \"" quote", @"escaped backslash \\""");

        Assert.Equal(
            [new ConfigEntry("[application]", "config/description", expectedValue), new ConfigEntry("[application]", "config/name", "\"After\"")],
            GodotConfigText.Read(lines)
        );
    }

    [Fact]
    public void ReadsAnObjectValueOverSeveralLines()
    {
        string[] lines =
        [
            "[display]",
            "probe/obj=Object(InputEventKey,",
            "\"resource_name\": \"\",",
            "\"physical_keycode\": 87,",
            "\"script\": null",
            ")",
            "window/size/viewport_width=1600",
        ];
        string expectedValue = string.Join(
            '\n',
            "Object(InputEventKey,",
            "\"resource_name\": \"\",",
            "\"physical_keycode\": 87,",
            "\"script\": null",
            ")"
        );

        Assert.Equal(
            [new ConfigEntry("[display]", "probe/obj", expectedValue), new ConfigEntry("[display]", "window/size/viewport_width", "1600")],
            GodotConfigText.Read(lines)
        );
    }

    [Fact]
    public void ReadsAnObjectValueOverSeveralLinesInsideAnArray()
    {
        string[] lines =
        [
            "[display]",
            "probe/arr=[Object(InputEventKey,",
            "\"resource_name\": \"\",",
            "\"script\": null",
            ")]",
            "window/size/viewport_width=1600",
        ];
        string expectedValue = string.Join('\n', "[Object(InputEventKey,", "\"resource_name\": \"\",", "\"script\": null", ")]");

        Assert.Equal(
            [new ConfigEntry("[display]", "probe/arr", expectedValue), new ConfigEntry("[display]", "window/size/viewport_width", "1600")],
            GodotConfigText.Read(lines)
        );
    }

    [Fact]
    public void KeepsATrailingCommentAndReadsTheNextSetting()
    {
        string[] lines = ["[filesystem]", "import/blender/enabled=false ; off \"quoted\" [bracket]", "import/blender/enabled.next=true"];

        Assert.Equal(
            [
                new ConfigEntry("[filesystem]", "import/blender/enabled", "false ; off \"quoted\" [bracket]"),
                new ConfigEntry("[filesystem]", "import/blender/enabled.next", "true"),
            ],
            GodotConfigText.Read(lines)
        );
    }

    [Theory]
    [InlineData("probe/text=\"never closed")]
    [InlineData("probe/obj=Object(InputEventKey,")]
    public void ReadsAnUnclosedValueAsItsFirstLineAndGoesOn(string setting)
    {
        int equals = setting.IndexOf('=', StringComparison.Ordinal);
        string[] lines = ["[display]", setting, "window/size/viewport_width=1600", "window/size/viewport_height=900"];

        Assert.Equal(
            [
                new ConfigEntry("[display]", setting[..equals], setting[(equals + 1)..]),
                new ConfigEntry("[display]", "window/size/viewport_width", "1600"),
                new ConfigEntry("[display]", "window/size/viewport_height", "900"),
            ],
            GodotConfigText.Read(lines)
        );
    }

    [Fact]
    public void ReadsLinesEndingInACarriageReturn()
    {
        string[] lines =
        [
            "[display]\r",
            "window/size/viewport_width=1600\r",
            "probe/text=\"first\r",
            "second\"\r",
            "window/size/viewport_height=900\r",
        ];

        Assert.Equal(
            [
                new ConfigEntry("[display]", "window/size/viewport_width", "1600"),
                new ConfigEntry("[display]", "probe/text", "\"first\nsecond\""),
                new ConfigEntry("[display]", "window/size/viewport_height", "900"),
            ],
            GodotConfigText.Read(lines)
        );
    }

    [Theory]
    [InlineData("")]
    [InlineData("\r")]
    public void KeepsFirstLineTrailingSpacesInAMultiLineValue(string ending)
    {
        string[] lines = [$"[application]{ending}", $"config/name=\"My Game  {ending}", $"and Demo\"{ending}"];

        Assert.Equal([new ConfigEntry("[application]", "config/name", "\"My Game  \nand Demo\"")], GodotConfigText.Read(lines));
    }
}
