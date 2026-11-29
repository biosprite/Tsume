using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Windows.Media;
using System.Xml.Linq;
using Tsume.App.Input;
using Tsume.Core.Controller;

namespace Tsume.App.Theme;

public enum PromptLayerRole
{
    Primary,
    Highlight,
    Fixed,
}

public sealed record PromptLayer(Geometry Geometry, PromptLayerRole Role, Brush? FixedBrush = null);

public sealed record PromptGraphic(double Width, double Height, IReadOnlyList<PromptLayer> Layers, bool HasHighlight);

/// <summary>
/// Describes how a <see cref="BackButtonKey"/> code maps to a Kenney Input Prompts SVG asset,
/// with optional compact prefix/suffix disambiguators for summary pills (e.g. L/R modifiers or Numpad keys).
/// </summary>
public sealed record KeyPromptSpec(string? ResourceKey, string? SummaryPrefix = null, string? SummarySuffix = null);

/// <summary>
/// Loads and caches embedded Kenney Input Prompts (1.5A, CC0 1.0, www.kenney.nl) vector SVGs
/// and maps <see cref="BackButtonKey"/> codes to their corresponding prompt artwork.
/// </summary>
public static class InputPrompts
{
    public const string MsiClawM = "Custom.msi_claw_m";
    public const string AcerPredatorOem = "Custom.acer_predator_oem";

    private const string ResourcePrefix = "Tsume.App.Assets.InputPrompts.";
    private static readonly Assembly ResourceAssembly = typeof(InputPrompts).Assembly;
    private static readonly ConcurrentDictionary<string, PromptGraphic?> Cache = new(StringComparer.Ordinal);

    private static string? _activeOemButtonPromptKey = MsiClawM;

    /// <summary>Raised when the active device's OEM button logo changes (e.g. once helper identifies an Acer Predator).</summary>
    public static event Action? ActiveOemPromptChanged;

    /// <summary>
    /// Resource key rendered for <see cref="DedicatedActionKeys.OemButtonCode"/> based on the active device
    /// (MSI Claw M pill on MSI Claw devices, Predator pill on Acer Predator devices).
    /// </summary>
    public static string? ActiveOemButtonPromptKey
    {
        get => _activeOemButtonPromptKey;
        set
        {
            if (string.Equals(_activeOemButtonPromptKey, value, StringComparison.Ordinal)) return;
            _activeOemButtonPromptKey = value;
            ActiveOemPromptChanged?.Invoke();
        }
    }

    private static readonly Dictionary<byte, KeyPromptSpec> KeySpecs = new()
    {
        // Modifiers
        [116] = new("KeyboardMouse.keyboard_ctrl", SummaryPrefix: "L"),
        [104] = new("KeyboardMouse.keyboard_shift_icon", SummaryPrefix: "L"),
        [118] = new("KeyboardMouse.keyboard_alt", SummaryPrefix: "L"),
        [117] = new("KeyboardMouse.keyboard_win"),
        [121] = new("KeyboardMouse.keyboard_ctrl", SummaryPrefix: "R"),
        [115] = new("KeyboardMouse.keyboard_shift_icon", SummaryPrefix: "R"),
        [120] = new("KeyboardMouse.keyboard_alt", SummaryPrefix: "R"),

        // Common / Navigation & Editing
        [50]  = new("KeyboardMouse.keyboard_escape"),
        [103] = new("KeyboardMouse.keyboard_return"),
        [119] = new("KeyboardMouse.keyboard_space_icon"),
        [77]  = new("KeyboardMouse.keyboard_tab"),
        [76]  = new("KeyboardMouse.keyboard_backspace_icon"),
        [122] = new("KeyboardMouse.keyboard_insert"),
        [125] = new("KeyboardMouse.keyboard_delete"),
        [123] = new("KeyboardMouse.keyboard_home"),
        [126] = new("KeyboardMouse.keyboard_end"),
        [124] = new("KeyboardMouse.keyboard_page_up"),
        [127] = new("KeyboardMouse.keyboard_page_down"),
        [91]  = new("KeyboardMouse.keyboard_capslock_icon"),

        // Arrow keys
        [128] = new("KeyboardMouse.keyboard_arrow_up"),
        [129] = new("KeyboardMouse.keyboard_arrow_down"),
        [130] = new("KeyboardMouse.keyboard_arrow_left"),
        [131] = new("KeyboardMouse.keyboard_arrow_right"),

        // Letters A-Z
        [92]  = new("KeyboardMouse.keyboard_a"),
        [109] = new("KeyboardMouse.keyboard_b"),
        [107] = new("KeyboardMouse.keyboard_c"),
        [94]  = new("KeyboardMouse.keyboard_d"),
        [80]  = new("KeyboardMouse.keyboard_e"),
        [95]  = new("KeyboardMouse.keyboard_f"),
        [96]  = new("KeyboardMouse.keyboard_g"),
        [97]  = new("KeyboardMouse.keyboard_h"),
        [85]  = new("KeyboardMouse.keyboard_i"),
        [98]  = new("KeyboardMouse.keyboard_j"),
        [99]  = new("KeyboardMouse.keyboard_k"),
        [100] = new("KeyboardMouse.keyboard_l"),
        [111] = new("KeyboardMouse.keyboard_m"),
        [110] = new("KeyboardMouse.keyboard_n"),
        [86]  = new("KeyboardMouse.keyboard_o"),
        [87]  = new("KeyboardMouse.keyboard_p"),
        [78]  = new("KeyboardMouse.keyboard_q"),
        [81]  = new("KeyboardMouse.keyboard_r"),
        [93]  = new("KeyboardMouse.keyboard_s"),
        [82]  = new("KeyboardMouse.keyboard_t"),
        [84]  = new("KeyboardMouse.keyboard_u"),
        [108] = new("KeyboardMouse.keyboard_v"),
        [79]  = new("KeyboardMouse.keyboard_w"),
        [106] = new("KeyboardMouse.keyboard_x"),
        [83]  = new("KeyboardMouse.keyboard_y"),
        [105] = new("KeyboardMouse.keyboard_z"),

        // Number row 1-0
        [64]  = new("KeyboardMouse.keyboard_1"),
        [65]  = new("KeyboardMouse.keyboard_2"),
        [66]  = new("KeyboardMouse.keyboard_3"),
        [67]  = new("KeyboardMouse.keyboard_4"),
        [68]  = new("KeyboardMouse.keyboard_5"),
        [69]  = new("KeyboardMouse.keyboard_6"),
        [70]  = new("KeyboardMouse.keyboard_7"),
        [71]  = new("KeyboardMouse.keyboard_8"),
        [72]  = new("KeyboardMouse.keyboard_9"),
        [73]  = new("KeyboardMouse.keyboard_0"),

        // Function keys
        [51]  = new("KeyboardMouse.keyboard_f1"),
        [52]  = new("KeyboardMouse.keyboard_f2"),
        [53]  = new("KeyboardMouse.keyboard_f3"),
        [54]  = new("KeyboardMouse.keyboard_f4"),
        [55]  = new("KeyboardMouse.keyboard_f5"),
        [56]  = new("KeyboardMouse.keyboard_f6"),
        [57]  = new("KeyboardMouse.keyboard_f7"),
        [58]  = new("KeyboardMouse.keyboard_f8"),
        [59]  = new("KeyboardMouse.keyboard_f9"),
        [60]  = new("KeyboardMouse.keyboard_f10"),
        [61]  = new("KeyboardMouse.keyboard_f11"),
        [62]  = new("KeyboardMouse.keyboard_f12"),
        [157] = new("KeyboardMouse.keyboard_function", SummarySuffix: "22"),
        [156] = new("KeyboardMouse.keyboard_function", SummarySuffix: "23"),

        // Punctuation & symbols
        [63]  = new("KeyboardMouse.keyboard_tilde"),
        [74]  = new("KeyboardMouse.keyboard_minus"),
        [75]  = new("KeyboardMouse.keyboard_equals"),
        [88]  = new("KeyboardMouse.keyboard_bracket_open"),
        [89]  = new("KeyboardMouse.keyboard_bracket_close"),
        [90]  = new("KeyboardMouse.keyboard_slash_back"),
        [101] = new("KeyboardMouse.keyboard_semicolon"),
        [102] = new("KeyboardMouse.keyboard_apostrophe"),
        [112] = new("KeyboardMouse.keyboard_comma"),
        [113] = new("KeyboardMouse.keyboard_period"),
        [114] = new("KeyboardMouse.keyboard_slash_forward"),

        // Numpad
        [132] = new("KeyboardMouse.keyboard_numlock"),
        [139] = new("KeyboardMouse.keyboard_0", SummaryPrefix: "Num"),
        [140] = new("KeyboardMouse.keyboard_1", SummaryPrefix: "Num"),
        [141] = new("KeyboardMouse.keyboard_2", SummaryPrefix: "Num"),
        [142] = new("KeyboardMouse.keyboard_3", SummaryPrefix: "Num"),
        [143] = new("KeyboardMouse.keyboard_4", SummaryPrefix: "Num"),
        [144] = new("KeyboardMouse.keyboard_5", SummaryPrefix: "Num"),
        [145] = new("KeyboardMouse.keyboard_6", SummaryPrefix: "Num"),
        [146] = new("KeyboardMouse.keyboard_7", SummaryPrefix: "Num"),
        [147] = new("KeyboardMouse.keyboard_8", SummaryPrefix: "Num"),
        [148] = new("KeyboardMouse.keyboard_9", SummaryPrefix: "Num"),
        [133] = new("KeyboardMouse.keyboard_slash_forward", SummaryPrefix: "Num"),
        [134] = new("KeyboardMouse.keyboard_asterisk", SummaryPrefix: "Num"),
        [135] = new("KeyboardMouse.keyboard_minus", SummaryPrefix: "Num"),
        [136] = new("KeyboardMouse.keyboard_numpad_plus", SummaryPrefix: "Num"),
        [137] = new("KeyboardMouse.keyboard_period", SummaryPrefix: "Num"),
        [138] = new("KeyboardMouse.keyboard_numpad_enter", SummaryPrefix: "Num"),

        // Media keys
        [149] = new("KeyboardMouse.keyboard", SummarySuffix: "Play"),
        [150] = new("KeyboardMouse.keyboard", SummarySuffix: "Stop"),
        [151] = new("KeyboardMouse.keyboard", SummarySuffix: "Next"),
        [152] = new("KeyboardMouse.keyboard", SummarySuffix: "Prev"),
        [153] = new("KeyboardMouse.keyboard", SummarySuffix: "Vol+"),
        [154] = new("KeyboardMouse.keyboard", SummarySuffix: "Vol-"),
        [155] = new("KeyboardMouse.keyboard", SummarySuffix: "Mute"),

        // Mouse
        [200] = new("KeyboardMouse.mouse_left"),
        [202] = new("KeyboardMouse.mouse_right"),
        [201] = new("KeyboardMouse.mouse_scroll"),
        [203] = new("KeyboardMouse.mouse_side_back"),
        [204] = new("KeyboardMouse.mouse_side_forward"),
        [205] = new("KeyboardMouse.mouse_scroll_up"),
        [206] = new("KeyboardMouse.mouse_scroll_down"),

        // Xbox Series gamepad
        [9]   = new("Xbox.xbox_button_a"),
        [10]  = new("Xbox.xbox_button_b"),
        [11]  = new("Xbox.xbox_button_x"),
        [12]  = new("Xbox.xbox_button_y"),
        [5]   = new("Xbox.xbox_lb"),
        [6]   = new("Xbox.xbox_rb"),
        [19]  = new("Xbox.xbox_lt"),
        [20]  = new("Xbox.xbox_rt"),
        [7]   = new("Xbox.xbox_ls"),
        [8]   = new("Xbox.xbox_rs"),
        [14]  = new("Xbox.xbox_button_view"),
        [15]  = new("Xbox.xbox_button_menu"),
        [13]  = new("Xbox.xbox_guide"),
        [16]  = new("Xbox.xbox_button_share"),
        [17]  = new("Custom.back_button_m1"),
        [18]  = new("Custom.back_button_m2"),
        [1]   = new("Xbox.xbox_dpad_up"),
        [2]   = new("Xbox.xbox_dpad_down"),
        [3]   = new("Xbox.xbox_dpad_left"),
        [4]   = new("Xbox.xbox_dpad_right"),
        [29]  = new("Xbox.xbox_dpad", SummarySuffix: "↖"),
        [30]  = new("Xbox.xbox_dpad", SummarySuffix: "↗"),
        [31]  = new("Xbox.xbox_dpad", SummarySuffix: "↙"),
        [32]  = new("Xbox.xbox_dpad", SummarySuffix: "↘"),
        [21]  = new("Xbox.xbox_stick_l_up"),
        [22]  = new("Xbox.xbox_stick_l_down"),
        [23]  = new("Xbox.xbox_stick_l_left"),
        [24]  = new("Xbox.xbox_stick_l_right"),
        [33]  = new("Xbox.xbox_stick_l", SummarySuffix: "↖"),
        [34]  = new("Xbox.xbox_stick_l", SummarySuffix: "↗"),
        [35]  = new("Xbox.xbox_stick_l", SummarySuffix: "↙"),
        [36]  = new("Xbox.xbox_stick_l", SummarySuffix: "↘"),
        [25]  = new("Xbox.xbox_stick_r_up"),
        [26]  = new("Xbox.xbox_stick_r_down"),
        [27]  = new("Xbox.xbox_stick_r_left"),
        [28]  = new("Xbox.xbox_stick_r_right"),
        [37]  = new("Xbox.xbox_stick_r", SummarySuffix: "↖"),
        [38]  = new("Xbox.xbox_stick_r", SummarySuffix: "↗"),
        [39]  = new("Xbox.xbox_stick_r", SummarySuffix: "↙"),
        [40]  = new("Xbox.xbox_stick_r", SummarySuffix: "↘"),

        // Dedicated OEM hardware button (resolves dynamically via ActiveOemButtonPromptKey)
        [DedicatedActionKeys.OemButtonCode] = new(MsiClawM),
    };

    public static bool TryGetSpec(byte code, out KeyPromptSpec spec)
    {
        if (code == DedicatedActionKeys.OemButtonCode)
        {
            spec = new KeyPromptSpec(ActiveOemButtonPromptKey);
            return true;
        }

        return KeySpecs.TryGetValue(code, out spec!);
    }

    public static PromptGraphic? GetForKey(byte code) =>
        TryGetSpec(code, out var spec) && spec.ResourceKey is { } key ? Get(key) : null;

    public static string? ForBackButtonId(string? id) => id?.ToUpperInvariant() switch
    {
        "M1" => "Custom.back_button_m1",
        "M2" => "Custom.back_button_m2",
        _    => null,
    };

    public static PromptGraphic? Get(string? resourceKey)
    {
        if (string.IsNullOrWhiteSpace(resourceKey)) return null;
        return Cache.GetOrAdd(resourceKey, LoadGraphic);
    }

    internal static IReadOnlyDictionary<byte, KeyPromptSpec> AllKeySpecs => KeySpecs;

    internal static IReadOnlyList<string> AdditionalPromptResourceKeys { get; } = [AcerPredatorOem];

    private static PromptGraphic? LoadGraphic(string resourceKey)
    {
        var manifestName = $"{ResourcePrefix}{resourceKey}.svg";
        using var stream = ResourceAssembly.GetManifestResourceStream(manifestName);
        if (stream is null) return null;

        var doc = XDocument.Load(stream);
        var root = doc.Root;
        if (root is null) return null;

        var width = ParseDimension(root.Attribute("width")?.Value, 64.0);
        var height = ParseDimension(root.Attribute("height")?.Value, 64.0);

        var layers = new List<PromptLayer>(2);
        var hasHighlight = false;

        foreach (var path in root.Descendants().Where(e => e.Name.LocalName == "path"))
        {
            var data = path.Attribute("d")?.Value;
            if (string.IsNullOrWhiteSpace(data)) continue;

            // SVG defaults to fill-rule: nonzero, whereas WPF Geometry.Parse defaults to EvenOdd unless prefixed with F1.
            var geometry = Geometry.Parse("F1 " + data);
            if (geometry.CanFreeze) geometry.Freeze();

            var fill = path.Attribute("fill")?.Value?.Trim();
            if (string.Equals(fill, "#FFFFFF", StringComparison.OrdinalIgnoreCase)
                || string.Equals(fill, "#FFF", StringComparison.OrdinalIgnoreCase)
                || string.Equals(fill, "white", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrEmpty(fill))
            {
                layers.Add(new PromptLayer(geometry, PromptLayerRole.Primary));
            }
            else if (string.Equals(fill, "#E73246", StringComparison.OrdinalIgnoreCase))
            {
                hasHighlight = true;
                layers.Add(new PromptLayer(geometry, PromptLayerRole.Highlight));
            }
            else
            {
                Brush? fixedBrush = null;
                try
                {
                    if (ColorConverter.ConvertFromString(fill) is Color color)
                    {
                        var solid = new SolidColorBrush(color);
                        solid.Freeze();
                        fixedBrush = solid;
                    }
                }
                catch (FormatException)
                {
                    // Fall back to primary foreground if an unexpected color literal appears.
                }

                layers.Add(fixedBrush is not null
                    ? new PromptLayer(geometry, PromptLayerRole.Fixed, fixedBrush)
                    : new PromptLayer(geometry, PromptLayerRole.Primary));
            }
        }

        return layers.Count > 0 ? new PromptGraphic(width, height, layers, hasHighlight) : null;
    }

    private static double ParseDimension(string? raw, double fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var trimmed = raw.EndsWith("px", StringComparison.OrdinalIgnoreCase) ? raw[..^2] : raw;
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : fallback;
    }
}
