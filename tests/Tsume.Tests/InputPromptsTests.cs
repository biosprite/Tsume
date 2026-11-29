using Tsume.App.Input;
using Tsume.App.Theme;
using Tsume.Core.Controller;

namespace Tsume.Tests;

public sealed class InputPromptsTests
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
    public void AllBackButtonAndDedicatedActionKeys_HaveValidSvgPrompts()
    {
        var allKeys = BackButtonKey.All
            .Concat(DedicatedActionKeys.All)
            .GroupBy(k => k.Code)
            .Select(g => g.First())
            .ToList();

        var missingMappings = new List<string>();
        var brokenSvgs = new List<string>();

        foreach (var key in allKeys)
        {
            if (key.Code == BackButtonKey.UnboundCode)
            {
                Assert.Null(InputPrompts.GetForKey(key.Code));
                continue;
            }

            if (key.Code == DedicatedActionKeys.OemButtonCode)
            {
                Assert.True(InputPrompts.TryGetSpec(key.Code, out var oemSpec));
                Assert.Equal(InputPrompts.MsiClawM, oemSpec.ResourceKey);
                var oemGraphic = InputPrompts.Get(oemSpec.ResourceKey);
                Assert.NotNull(oemGraphic);
                Assert.Single(oemGraphic.Layers);
                Assert.True(oemGraphic.Layers[0].Geometry.IsFrozen);
                continue;
            }

            if (!InputPrompts.TryGetSpec(key.Code, out var spec) || string.IsNullOrWhiteSpace(spec.ResourceKey))
            {
                missingMappings.Add($"{key.Code} ({key.Name}, {key.Category})");
                continue;
            }

            var graphic = InputPrompts.Get(spec.ResourceKey);
            if (graphic is null || graphic.Width <= 0 || graphic.Height <= 0 || graphic.Layers.Count == 0)
            {
                brokenSvgs.Add($"{key.Code} ({key.Name}) -> {spec.ResourceKey}");
                continue;
            }

            foreach (var layer in graphic.Layers)
                Assert.True(layer.Geometry.IsFrozen, $"Geometry for {spec.ResourceKey} should be frozen.");
        }

        Assert.True(missingMappings.Count == 0, "Keys missing SVG mappings:\n" + string.Join('\n', missingMappings));
        Assert.True(brokenSvgs.Count == 0, "Keys with missing or invalid SVG resources:\n" + string.Join('\n', brokenSvgs));
    }

    [Fact]
    public void EmbeddedInputPromptSvgs_HaveNoUnusedAssets()
    {
        const string prefix = "Tsume.App.Assets.InputPrompts.";
        var embedded = typeof(InputPrompts).Assembly
            .GetManifestResourceNames()
            .Where(n => n.StartsWith(prefix, StringComparison.Ordinal) && n.EndsWith(".svg", StringComparison.Ordinal))
            .Select(n => n[prefix.Length..^4])
            .ToHashSet(StringComparer.Ordinal);

        var referenced = InputPrompts.AllKeySpecs.Values
            .Select(s => s.ResourceKey)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Cast<string>()
            .Concat(InputPrompts.AdditionalPromptResourceKeys)
            .ToHashSet(StringComparer.Ordinal);

        var unused = embedded.Except(referenced, StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var missing = referenced.Except(embedded, StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();

        Assert.True(missing.Count == 0, "Referenced SVGs missing from embedded resources:\n" + string.Join('\n', missing));
        Assert.True(unused.Count == 0, "Unused embedded SVGs:\n" + string.Join('\n', unused));
    }

    [Fact]
    public void TwoToneMouseAndDpadPrompts_ExposeHighlightLayers()
    {
        var leftClick = InputPrompts.GetForKey(200);
        Assert.NotNull(leftClick);
        Assert.True(leftClick.HasHighlight);
        Assert.Contains(leftClick.Layers, l => l.Role == PromptLayerRole.Primary);
        Assert.Contains(leftClick.Layers, l => l.Role == PromptLayerRole.Highlight);

        var dpadUp = InputPrompts.GetForKey(1);
        Assert.NotNull(dpadUp);
        Assert.True(dpadUp.HasHighlight);
        Assert.Contains(dpadUp.Layers, l => l.Role == PromptLayerRole.Primary);
        Assert.Contains(dpadUp.Layers, l => l.Role == PromptLayerRole.Highlight);
    }

    [Fact]
    public void CustomM1AndM2BackButtonPrompts_LoadAndMapCleanly()
    {
        Assert.Equal("Custom.back_button_m1", InputPrompts.ForBackButtonId("M1"));
        Assert.Equal("Custom.back_button_m2", InputPrompts.ForBackButtonId("M2"));
        Assert.Null(InputPrompts.ForBackButtonId("Unknown"));

        var m1 = InputPrompts.GetForKey(DedicatedActionKeys.BackLeftCode);
        var m2 = InputPrompts.GetForKey(DedicatedActionKeys.BackRightCode);

        Assert.NotNull(m1);
        Assert.NotNull(m2);
        Assert.Equal(64, m1.Width);
        Assert.Equal(64, m1.Height);
        Assert.Equal(64, m2.Width);
        Assert.Equal(64, m2.Height);
        Assert.Single(m1.Layers);
        Assert.Single(m2.Layers);
        Assert.True(m1.Layers[0].Geometry.IsFrozen);
        Assert.True(m2.Layers[0].Geometry.IsFrozen);
    }

    [Fact]
    public void OemButtonLogos_MapToMsiClawAndAcerPredatorCleanly()
    {
        var previous = InputPrompts.ActiveOemButtonPromptKey;
        try
        {
            InputPrompts.ActiveOemButtonPromptKey = InputPrompts.MsiClawM;
            var msiGraphic = InputPrompts.GetForKey(DedicatedActionKeys.OemButtonCode);
            Assert.NotNull(msiGraphic);
            Assert.Equal(64, msiGraphic.Width);
            Assert.Equal(64, msiGraphic.Height);
            Assert.Single(msiGraphic.Layers);
            Assert.True(msiGraphic.Layers[0].Geometry.IsFrozen);

            InputPrompts.ActiveOemButtonPromptKey = InputPrompts.AcerPredatorOem;
            var acerGraphic = InputPrompts.GetForKey(DedicatedActionKeys.OemButtonCode);
            Assert.NotNull(acerGraphic);
            Assert.Equal(64, acerGraphic.Width);
            Assert.Equal(64, acerGraphic.Height);
            Assert.Single(acerGraphic.Layers);
            Assert.True(acerGraphic.Layers[0].Geometry.IsFrozen);

            InputPrompts.ActiveOemButtonPromptKey = null;
            Assert.Null(InputPrompts.GetForKey(DedicatedActionKeys.OemButtonCode));
        }
        finally
        {
            InputPrompts.ActiveOemButtonPromptKey = previous;
        }

        var msiControls = new Tsume.Core.Devices.ControlsProfile
        {
            HasOemButton = true,
            OemSoftware = Tsume.Core.Devices.OemSoftwareKind.MsiCenter,
        };
        var acerControls = new Tsume.Core.Devices.ControlsProfile
        {
            HasOemButton = true,
            OemButtonLabel = "OEM button",
            OemSoftware = Tsume.Core.Devices.OemSoftwareKind.AcerPredatorSense,
        };

        Assert.Equal(InputPrompts.MsiClawM, Tsume.App.ViewModels.SystemButtonsViewModel.OemButtonPromptKeyFor(msiControls));
        Assert.Equal(InputPrompts.AcerPredatorOem, Tsume.App.ViewModels.SystemButtonsViewModel.OemButtonPromptKeyFor(acerControls));
    }

    [Fact]
    public void BackButtonPicker_ExcludesRemovedKeys_AndUnbindsOnLoad()
    {
        byte[] omittedCodes = [21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 156, 157];

        foreach (var code in omittedCodes)
        {
            Assert.True(BackButtonKey.IsRemovedKey(code));
            Assert.DoesNotContain(BackButtonKey.All, k => k.Code == code);
            Assert.DoesNotContain(DedicatedActionKeys.All, k => k.Code == code);
        }

        // Stick clicks, 4-way D-Pad, and F1–F12 remain selectable.
        Assert.Contains(BackButtonKey.All, k => k.Code == 7 && k.Name == "LS Click");
        Assert.Contains(BackButtonKey.All, k => k.Code == 8 && k.Name == "RS Click");
        Assert.Contains(BackButtonKey.All, k => k.Code == 1 && k.Name == "D-Pad Up");
        Assert.Contains(BackButtonKey.All, k => k.Code == 62 && k.Name == "F12");

        // Loading a previously bound stick direction or F22/F23 unbinds it and emits the cleaned binding to firmware.
        BackButtonBinding? emitted = null;
        var def = new Tsume.Core.Devices.BackButtonDefinition("M1", "M1", "Left rear paddle", 0);
        var editor = new Tsume.App.ViewModels.BackButtonEditor(def, BackButtonKey.All, BackButtonBinding.MaxKeys, (_, b) => emitted = b);

        editor.Load(new BackButtonBinding([21]));
        Assert.Empty(editor.BoundKeys);
        Assert.Single(editor.Slots);
        Assert.Equal(BackButtonKey.Unbound, editor.Slots[0].SelectedKey);
        Assert.NotNull(emitted);
        Assert.Empty(emitted.Keys);

        emitted = null;
        editor.Load(new BackButtonBinding([157, 156]));
        Assert.Empty(editor.BoundKeys);
        Assert.Single(editor.Slots);
        Assert.Equal(BackButtonKey.Unbound, editor.Slots[0].SelectedKey);
        Assert.NotNull(emitted);
        Assert.Empty(emitted.Keys);

        // Loading a chord mixing a valid key and a removed key keeps the valid key and emits the cleaned chord.
        emitted = null;
        editor.Load(new BackButtonBinding([116, 25]));
        Assert.Equal([116], editor.BoundKeys);
        Assert.Single(editor.Slots);
        Assert.Equal(116, editor.Slots[0].SelectedKey.Code);
        Assert.NotNull(emitted);
        Assert.Equal([116], emitted.Keys);

        // Loading a normal binding does not trigger an unnecessary write.
        emitted = null;
        editor.Load(new BackButtonBinding([9]));
        Assert.Equal([9], editor.BoundKeys);
        Assert.Null(emitted);
    }

    [Fact]
    public void KenneyLicenseFile_IsPresentWithAttribution()
    {
        var licensePath = Path.Combine(FindRepoRoot(), "src", "Tsume.App", "Assets", "InputPrompts", "LICENSE.txt");
        Assert.True(File.Exists(licensePath), $"Expected Kenney license file at {licensePath}");

        var text = File.ReadAllText(licensePath);
        Assert.Contains("Kenney", text, StringComparison.Ordinal);
        Assert.Contains("www.kenney.nl", text, StringComparison.Ordinal);
        Assert.Contains("CC0", text, StringComparison.Ordinal);
    }
}
