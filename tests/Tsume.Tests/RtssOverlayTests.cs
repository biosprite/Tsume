using System.Text;
using System.Text.Json;
using Tsume.App.Platform.Rtss;

namespace Tsume.Tests;

public sealed class RtssOverlayTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Tsume.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing Tsume.slnx.");
    }

    [Fact]
    public void LineOverlay_DefaultsToTopCenterWithThinDimensions()
    {
        var (w, h) = RtssOverlayMetrics.GetSize(RtssOverlayLevel.Line);
        Assert.Equal((942, 48), (w, h));
        Assert.Equal(RtssOverlayAlignment.TopCenter, RtssOverlayMetrics.DefaultAlignment(RtssOverlayLevel.Line));

        var placement = new RtssSettings().GetPlacement(RtssOverlayLevel.Line);
        Assert.Equal(RtssOverlayAlignment.TopCenter, placement.Alignment);

        var (x, y) = RtssOverlayMetrics.ResolvePosition(RtssOverlayLevel.Line, placement, 1920, 1200);
        Assert.Equal((1920 - w) / 2, x);
        Assert.Equal(RtssOverlayMetrics.EdgeMargin, y);
    }

    [Fact]
    public void RtssSettings_RoundTripsLineLevelAndPlacementByName()
    {
        var settings = new RtssSettings { Level = RtssOverlayLevel.Line }
            .WithPlacement(RtssOverlayLevel.Line, new RtssOverlayPlacement(RtssOverlayAlignment.TopCenter));

        var json = JsonSerializer.Serialize(settings);
        Assert.Contains("\"Line\"", json, StringComparison.Ordinal);

        var restored = JsonSerializer.Deserialize<RtssSettings>(json);
        Assert.NotNull(restored);
        Assert.Equal(RtssOverlayLevel.Line, restored.Level);
        Assert.Equal(RtssOverlayAlignment.TopCenter, restored.GetPlacement(RtssOverlayLevel.Line).Alignment);
    }

    [Fact]
    public void GeneratedOvl_LineLevelHasNoRings_SmallerWatts_RamVram_FpsOnRight_AndFrametimeGraph()
    {
        var ovlPath = Path.Combine(FindRepoRoot(), "src", "Tsume.App", "Overlays", "Essential", "essential_tsume.ovl");
        var lines = File.ReadAllLines(ovlPath, Encoding.Latin1);

        var level5Layers = new List<Dictionary<string, string>>();
        Dictionary<string, string>? current = null;
        var inLayer = false;

        foreach (var line in lines)
        {
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                if (inLayer && current is not null && current.TryGetValue("VisibilitySource", out var vis)
                    && vis == "Tsume level 5 visible")
                {
                    level5Layers.Add(current);
                }

                inLayer = line.StartsWith("[Layer", StringComparison.Ordinal);
                current = inLayer ? new Dictionary<string, string>(StringComparer.Ordinal) : null;
                continue;
            }

            if (inLayer && current is not null)
            {
                var eq = line.IndexOf('=');
                if (eq > 0) current[line[..eq]] = line[(eq + 1)..];
            }
        }

        if (inLayer && current is not null && current.TryGetValue("VisibilitySource", out var lastVis)
            && lastVis == "Tsume level 5 visible")
        {
            level5Layers.Add(current);
        }

        Assert.NotEmpty(level5Layers);
        Assert.DoesNotContain(level5Layers, l => l["Text"].Contains("<AI=", StringComparison.Ordinal));
        Assert.DoesNotContain(level5Layers, l => l["Text"].Contains("Framerate 1 Low", StringComparison.Ordinal));

        Assert.Contains(level5Layers, l => l["Name"] == "Panel" && l["Text"].Contains("<I=942,48,", StringComparison.Ordinal));
        Assert.Contains(level5Layers, l => l["Name"] == "CPU label" && l.TryGetValue("Size", out var s) && s == "150");
        Assert.Contains(level5Layers, l => l["Name"] == "CPU power" && l.TryGetValue("Size", out var s) && s == "120");
        Assert.Contains(level5Layers, l => l["Name"] == "GPU power" && l.TryGetValue("Size", out var s) && s == "120");
        Assert.Contains(level5Layers, l => l["Name"] == "RAM" && l["Text"].Contains("%RAM usage% GB", StringComparison.Ordinal) && l.TryGetValue("Size", out var s) && s == "130");
        Assert.Contains(level5Layers, l => l["Name"] == "VRAM" && l["Text"].Contains("%GPU1 memory usage% GB", StringComparison.Ordinal) && l.TryGetValue("Size", out var s) && s == "130");
        Assert.Contains(level5Layers, l => l["Name"] == "Temperature" && l["Text"].Contains("%CPU temperature%", StringComparison.Ordinal));
        Assert.Contains(level5Layers, l => l["Name"] == "FPS" && l["Text"].Contains("%Framerate%", StringComparison.Ordinal));
        Assert.Contains(level5Layers, l => l["Name"] == "Frametime graph" && l["Text"].Contains("<G=Frametime,", StringComparison.Ordinal));

        // Verify RAM sits in the CPU section, VRAM in the GPU section, and FPS + graph on the right.
        static int ExtractPx(Dictionary<string, string> layer)
        {
            var text = layer["Text"];
            var start = text.IndexOf("%PX_", StringComparison.Ordinal) + 4;
            var end = text.IndexOf('%', start);
            return int.Parse(text[start..end], System.Globalization.CultureInfo.InvariantCulture);
        }

        var cpuX = ExtractPx(level5Layers.Single(l => l["Name"] == "CPU label"));
        var ramX = ExtractPx(level5Layers.Single(l => l["Name"] == "RAM label"));
        var gpuX = ExtractPx(level5Layers.Single(l => l["Name"] == "GPU label"));
        var vramX = ExtractPx(level5Layers.Single(l => l["Name"] == "VRAM label"));
        var tempX = ExtractPx(level5Layers.Single(l => l["Name"] == "Temperature"));
        var fpsX = ExtractPx(level5Layers.Single(l => l["Name"] == "FPS label"));
        var graphX = ExtractPx(level5Layers.Single(l => l["Name"] == "Frametime graph"));

        Assert.True(cpuX < ramX && ramX < gpuX && gpuX < vramX && vramX < tempX && tempX < fpsX && fpsX < graphX);
    }
}
