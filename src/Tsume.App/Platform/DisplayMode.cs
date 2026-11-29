using Tsume.App.Platform.Interop;
using static Tsume.App.Platform.Interop.User32;

namespace Tsume.App.Platform;

/// <summary>A display resolution in pixels.</summary>
public readonly record struct DisplayResolution(int Width, int Height)
{
    public bool IsValid => Width > 0 && Height > 0;
    public long PixelCount => (long)Width * Height;
    public double AspectRatio => Height > 0 ? (double)Width / Height : 0;
}

/// <summary>
/// Refresh rate and resolution of the primary display: the real signal rate (<see cref="DisplaySignal"/>),
/// falling back to the desktop rate only when the panel's timings cannot be read.
/// </summary>
public static class DisplayMode
{
    private const double AspectTolerance = 0.03;
    private const double Ratio16By10 = 16.0 / 10.0;
    private const double Ratio16By9 = 16.0 / 9.0;

    /// <summary>Common gaming resolutions for 16:10 handheld panels (e.g. 8" 1920×1200 and 8.8" 2560×1600).</summary>
    private static readonly DisplayResolution[] Common16By10 =
    [
        new(1280, 800),
        new(1440, 900),
        new(1680, 1050),
        new(1920, 1200),
        new(2560, 1600),
    ];

    /// <summary>Common gaming resolutions for 16:9 handheld panels (e.g. 7" 1920×1080) and external 16:9 displays.</summary>
    private static readonly DisplayResolution[] Common16By9 =
    [
        new(1280, 720),
        new(1600, 900),
        new(1920, 1080),
        new(2560, 1440),
        new(3840, 2160),
    ];

    public static int CurrentRefreshRate() => DisplaySignal.CurrentRate() ?? DesktopRate();

    public static DisplayResolution CurrentResolution() =>
        Current() is { } mode ? new DisplayResolution((int)mode.PelsWidth, (int)mode.PelsHeight) : default;

    /// <summary>Highest resolution the primary display offers in its current orientation.</summary>
    public static DisplayResolution NativeResolution()
    {
        var all = AllDesktopResolutions();
        return FindNativeResolution(all);
    }

    /// <summary>
    /// Curated gaming resolutions offered by the primary display, lowest first, matched to the display's
    /// native aspect ratio (16:10 for 8" screens, 16:9 for 7" screens).
    /// </summary>
    public static IReadOnlyList<DisplayResolution> AvailableResolutions() =>
        SelectCommonResolutions(AllDesktopResolutions());

    /// <summary>
    /// Filters the driver's supported modes down to common gaming resolutions matching the panel's native
    /// aspect ratio, ordered from lowest to highest. Always includes the native resolution.
    /// </summary>
    public static IReadOnlyList<DisplayResolution> SelectCommonResolutions(
        IReadOnlyCollection<DisplayResolution> supported)
    {
        var valid = supported.Where(r => r.IsValid).Distinct().ToList();
        if (valid.Count == 0) return [];

        var native = FindNativeResolution(valid);
        var nativeRatio = native.AspectRatio;
        var isLandscape = native.Width >= native.Height;

        var sameOrientation = valid
            .Where(r => (r.Width >= r.Height) == isLandscape && r.PixelCount <= native.PixelCount)
            .ToHashSet();

        List<DisplayResolution> picked;
        if (Math.Abs(nativeRatio - Ratio16By10) <= AspectTolerance)
        {
            picked = [.. Common16By10.Where(sameOrientation.Contains)];
        }
        else if (Math.Abs(nativeRatio - Ratio16By9) <= AspectTolerance)
        {
            picked = [.. Common16By9.Where(sameOrientation.Contains)];
        }
        else
        {
            picked =
            [
                .. sameOrientation.Where(r =>
                    Math.Abs(r.AspectRatio - nativeRatio) <= AspectTolerance
                    && Math.Min(r.Width, r.Height) >= 720),
            ];
        }

        if (!picked.Contains(native))
            picked.Add(native);

        picked.Sort((a, b) =>
        {
            var byPixels = a.PixelCount.CompareTo(b.PixelCount);
            return byPixels != 0 ? byPixels : a.Width.CompareTo(b.Width);
        });

        return picked;
    }

    /// <summary>Steps to the next resolution above <paramref name="current"/>, wrapping back to the lowest.</summary>
    public static DisplayResolution NextResolution(
        DisplayResolution current,
        IReadOnlyList<DisplayResolution> available)
    {
        if (available.Count == 0) return current;
        if (available.Count == 1) return available[0];

        foreach (var candidate in available)
        {
            if (candidate.PixelCount > current.PixelCount)
                return candidate;
        }

        return available[0];
    }

    public static bool SetResolution(DisplayResolution resolution)
    {
        var primary = PrimaryDeviceName();
        if (!resolution.IsValid || Current(primary) is not { } now) return false;
        if (now.PelsWidth == (uint)resolution.Width && now.PelsHeight == (uint)resolution.Height)
            return true;

        var targetRate = CurrentRefreshRate();
        DEVMODE? best = null;
        var mode = DEVMODE.Create();

        for (var index = 0; EnumDisplaySettings(primary, index, ref mode); index++)
        {
            if (mode.PelsWidth != (uint)resolution.Width
                || mode.PelsHeight != (uint)resolution.Height
                || mode.BitsPerPel != now.BitsPerPel)
            {
                continue;
            }

            if (mode.DisplayFrequency == now.DisplayFrequency || (targetRate > 0 && mode.DisplayFrequency == (uint)targetRate))
            {
                best = mode;
                break;
            }

            if (best is null || mode.DisplayFrequency > best.Value.DisplayFrequency)
                best = mode;
        }

        if (best is not { } chosen) return false;

        chosen.Fields = DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY;
        return ChangeDisplaySettingsEx(primary, ref chosen, 0, CDS_UPDATEREGISTRY, 0) == DISP_CHANGE_SUCCESSFUL;
    }

    /// <summary>VRR frame-rate cap using the Reflex ceiling (<c>Hz - Hz² / 3600</c>), or 0 if below <paramref name="minFps"/>.</summary>
    public static int VrrFrameRateLimit(int refreshHz, int minFps = 15, int maxFps = 240)
    {
        if (refreshHz < minFps) return 0;
        var cap = (int)Math.Floor(refreshHz - refreshHz * (double)refreshHz / 3600.0);
        return Math.Clamp(cap, minFps, maxFps);
    }

    /// <summary>VRR frame-rate cap matching OptiScaler's calculator (0.3 ms margin; 0.1 FPS for XeLL, whole FPS for Anti-Lag 2).</summary>
    public static double OptiScalerVrrFrameRateLimit(
        int refreshHz,
        bool roundToWholeFps = false,
        double minFps = 15,
        double maxFps = 240)
    {
        if (refreshHz < minFps) return 0;
        const double marginMs = 0.3;
        var cap = Math.Round(10000.0 / (1000.0 / refreshHz + marginMs), MidpointRounding.AwayFromZero) / 10.0;
        if (roundToWholeFps)
            cap = Math.Round(cap, MidpointRounding.AwayFromZero);
        return Math.Clamp(cap, minFps, maxFps);
    }

    /// <summary>Every refresh rate the display offers at its current resolution, lowest first.</summary>
    public static IReadOnlyList<int> AvailableRefreshRates() =>
        DisplaySignal.Rates() is { Count: > 1 } real ? real : DesktopRates();

    public static bool SetRefreshRate(int hertz) =>
        DisplaySignal.Rates().Contains(hertz) ? DisplaySignal.SetRate(hertz) : SetDesktopRate(hertz);

    private static int DesktopRate() => Current() is { } mode ? (int)mode.DisplayFrequency : 0;

    private static IReadOnlyList<int> DesktopRates()
    {
        var primary = PrimaryDeviceName();
        if (Current(primary) is not { } now) return [];

        var rates = new SortedSet<int>();
        var mode = DEVMODE.Create();

        for (var index = 0; EnumDisplaySettings(primary, index, ref mode); index++)
        {
            if (mode.PelsWidth == now.PelsWidth && mode.PelsHeight == now.PelsHeight && mode.BitsPerPel == now.BitsPerPel)
                rates.Add((int)mode.DisplayFrequency);
        }

        return [.. rates];
    }

    private static bool SetDesktopRate(int hertz)
    {
        var primary = PrimaryDeviceName();
        if (Current(primary) is not { } mode) return false;

        mode.DisplayFrequency = (uint)hertz;
        mode.Fields = DM_DISPLAYFREQUENCY;

        return ChangeDisplaySettingsEx(primary, ref mode, 0, CDS_UPDATEREGISTRY, 0) == DISP_CHANGE_SUCCESSFUL;
    }

    private static List<DisplayResolution> AllDesktopResolutions()
    {
        var primary = PrimaryDeviceName();
        if (Current(primary) is not { } now) return [];

        var isLandscape = now.PelsWidth >= now.PelsHeight;
        var resolutions = new HashSet<DisplayResolution>();
        var mode = DEVMODE.Create();

        for (var index = 0; EnumDisplaySettings(primary, index, ref mode); index++)
        {
            if (mode.BitsPerPel != now.BitsPerPel) continue;
            if ((mode.PelsWidth >= mode.PelsHeight) != isLandscape) continue;
            if (mode.PelsWidth > 0 && mode.PelsHeight > 0)
                resolutions.Add(new DisplayResolution((int)mode.PelsWidth, (int)mode.PelsHeight));
        }

        return [.. resolutions];
    }

    private static DisplayResolution FindNativeResolution(IReadOnlyCollection<DisplayResolution> resolutions)
    {
        DisplayResolution best = default;
        foreach (var resolution in resolutions)
        {
            if (!resolution.IsValid) continue;
            if (resolution.PixelCount > best.PixelCount
                || (resolution.PixelCount == best.PixelCount && resolution.Width > best.Width))
            {
                best = resolution;
            }
        }
        return best;
    }

    /// <summary>
    /// Resolves the Windows GDI device name (e.g. <c>\\.\DISPLAY1</c>) of the primary display so multi-monitor
    /// setups only query and modify the primary display. Falls back to <c>null</c> (primary) if unavailable.
    /// </summary>
    private static string? PrimaryDeviceName()
    {
        var device = DISPLAY_DEVICE.Create();
        const uint primaryAttached = DISPLAY_DEVICE_ATTACHED_TO_DESKTOP | DISPLAY_DEVICE_PRIMARY_DEVICE;

        for (uint index = 0; EnumDisplayDevices(null, index, ref device, 0); index++)
        {
            if ((device.StateFlags & primaryAttached) == primaryAttached
                && !string.IsNullOrWhiteSpace(device.DeviceName))
            {
                return device.DeviceName;
            }
            device = DISPLAY_DEVICE.Create();
        }

        return null;
    }

    private static DEVMODE? Current() => Current(PrimaryDeviceName());

    private static DEVMODE? Current(string? deviceName)
    {
        var mode = DEVMODE.Create();
        return EnumDisplaySettings(deviceName, ENUM_CURRENT_SETTINGS, ref mode) ? mode : null;
    }
}
