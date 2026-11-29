using Tsume.App.Platform;

namespace Tsume.Tests;

public sealed class DisplayModeTests
{
    [Fact]
    public void SelectCommonResolutions_8Inch16By10Panel_ReturnsOnlyCommon16By10GamingModes()
    {
        // Full mode list exposed on an 8" 1920x1200 handheld (e.g. MSI Claw 8 / Acer Predator Atlas 8).
        DisplayResolution[] driverModes =
        [
            new(640, 480),
            new(800, 600),
            new(1024, 768),
            new(1152, 864),
            new(1280, 600),
            new(1280, 720),
            new(1280, 768),
            new(1280, 800),
            new(1280, 960),
            new(1280, 1024),
            new(1360, 768),
            new(1366, 768),
            new(1400, 1050),
            new(1440, 900),
            new(1600, 900),
            new(1600, 1200),
            new(1680, 1050),
            new(1920, 1080),
            new(1920, 1200),
        ];

        var selected = DisplayMode.SelectCommonResolutions(driverModes);

        Assert.Equal(
            [
                new DisplayResolution(1280, 800),
                new DisplayResolution(1440, 900),
                new DisplayResolution(1680, 1050),
                new DisplayResolution(1920, 1200),
            ],
            selected);
    }

    [Fact]
    public void SelectCommonResolutions_7Inch16By9Panel_ReturnsOnlyCommon16By9GamingModes()
    {
        // Full mode list exposed on a 7" 1920x1080 handheld (e.g. MSI Claw 7 AI+ / Claw A1M).
        DisplayResolution[] driverModes =
        [
            new(640, 480),
            new(800, 600),
            new(1024, 768),
            new(1280, 720),
            new(1280, 768),
            new(1280, 800),
            new(1360, 768),
            new(1366, 768),
            new(1440, 900),
            new(1600, 900),
            new(1680, 1050),
            new(1920, 1080),
        ];

        var selected = DisplayMode.SelectCommonResolutions(driverModes);

        Assert.Equal(
            [
                new DisplayResolution(1280, 720),
                new DisplayResolution(1600, 900),
                new DisplayResolution(1920, 1080),
            ],
            selected);
    }

    [Fact]
    public void SelectCommonResolutions_Larger16By10Panel_Includes1600pWhenSupported()
    {
        DisplayResolution[] driverModes =
        [
            new(800, 600),
            new(1280, 800),
            new(1440, 900),
            new(1680, 1050),
            new(1920, 1080),
            new(1920, 1200),
            new(2560, 1600),
        ];

        var selected = DisplayMode.SelectCommonResolutions(driverModes);

        Assert.Equal(
            [
                new DisplayResolution(1280, 800),
                new DisplayResolution(1440, 900),
                new DisplayResolution(1680, 1050),
                new DisplayResolution(1920, 1200),
                new DisplayResolution(2560, 1600),
            ],
            selected);
    }

    [Fact]
    public void SelectCommonResolutions_NonStandardAspectRatio_IncludesNativeAndSameAspectAtLeast720p()
    {
        DisplayResolution[] driverModes =
        [
            new(640, 480),
            new(1280, 720),
            new(1500, 1000),
            new(2256, 1504),
        ];

        var selected = DisplayMode.SelectCommonResolutions(driverModes);

        Assert.Equal(
            [
                new DisplayResolution(1500, 1000),
                new DisplayResolution(2256, 1504),
            ],
            selected);
    }

    [Fact]
    public void NextResolution_CyclesAscendingAndWrapsToLowest()
    {
        DisplayResolution[] available =
        [
            new(1280, 800),
            new(1440, 900),
            new(1680, 1050),
            new(1920, 1200),
        ];

        Assert.Equal(new(1440, 900), DisplayMode.NextResolution(new(1280, 800), available));
        Assert.Equal(new(1680, 1050), DisplayMode.NextResolution(new(1440, 900), available));
        Assert.Equal(new(1920, 1200), DisplayMode.NextResolution(new(1680, 1050), available));
        Assert.Equal(new(1280, 800), DisplayMode.NextResolution(new(1920, 1200), available));
    }

    [Fact]
    public void NextResolution_FromNonCuratedMode_StepsToNextLargerCuratedMode()
    {
        DisplayResolution[] available =
        [
            new(1280, 800),
            new(1440, 900),
            new(1680, 1050),
            new(1920, 1200),
        ];

        // 1920x1080 (2.07M px) sits between 1680x1050 (1.76M px) and 1920x1200 (2.30M px).
        Assert.Equal(new(1920, 1200), DisplayMode.NextResolution(new(1920, 1080), available));
    }
}
