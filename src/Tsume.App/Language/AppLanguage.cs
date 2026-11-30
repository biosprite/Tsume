using System.Globalization;

namespace Tsume.App.Language;

/// <summary>One selectable language in Tsume's language picker.</summary>
/// <param name="Code">BCP-47 language code (e.g. "en", "es"), or null to follow Windows' display language.</param>
/// <param name="NativeName">The language's own name (e.g. "English", "Español"), always readable regardless of current language.</param>
public sealed record LanguageEntry(string Code, string NativeName);

/// <summary>
/// Controls Tsume's active display language at startup and live at runtime.
/// Null means "System default" (follows Windows' display language, falling back to English).
/// </summary>
public static class AppLanguage
{
    private static readonly CultureInfo SystemUICulture = CultureInfo.CurrentUICulture;

    /// <summary>All explicitly selectable languages, in picker order.</summary>
    public static IReadOnlyList<LanguageEntry> Supported { get; } =
    [
        new("en", "English"),
        new("es", "Español"),
        new("ja", "日本語"),
    ];

    /// <summary>The saved language code ("en", "es", …), or null when following Windows.</summary>
    public static string? CurrentCode { get; private set; }

    /// <summary>The UI culture currently active for resource lookup.</summary>
    public static CultureInfo CurrentCulture { get; private set; } = SystemUICulture;

    /// <summary>
    /// Culture for formatting localized month and weekday names so they always match the active UI strings
    /// instead of mixing English and Spanish.
    /// </summary>
    public static CultureInfo DateCulture
    {
        get
        {
            var effective = EffectiveCode(CurrentCode);
            if (CurrentCode is null && SystemUICulture.TwoLetterISOLanguageName.Equals(effective, StringComparison.OrdinalIgnoreCase))
                return SystemUICulture;

            return CultureInfo.GetCultureInfo(effective);
        }
    }

    /// <summary>Raised after the active language changes so ViewModels and custom controls can refresh.</summary>
    public static event Action? Changed;

    /// <summary>
    /// Normalizes a saved or user-supplied language code to a supported code ("en", "es", …),
    /// or null when empty or unrecognized (system default).
    /// </summary>
    public static string? Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;

        var trimmed = code.Trim();
        foreach (var entry in Supported)
        {
            if (entry.Code.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                return entry.Code;
        }

        // Accept regional tags like "es-ES" or "es-MX" by matching the primary language subtag.
        var dash = trimmed.IndexOf('-');
        if (dash > 0)
        {
            var primary = trimmed[..dash];
            foreach (var entry in Supported)
            {
                if (entry.Code.Equals(primary, StringComparison.OrdinalIgnoreCase))
                    return entry.Code;
            }
        }

        return null;
    }

    /// <summary>Returns the supported language code that will actually be displayed for <paramref name="code"/>.</summary>
    public static string EffectiveCode(string? code)
    {
        if (Normalize(code) is { } explicitCode) return explicitCode;

        var systemPrimary = SystemUICulture.TwoLetterISOLanguageName;
        foreach (var entry in Supported)
        {
            if (entry.Code.Equals(systemPrimary, StringComparison.OrdinalIgnoreCase))
                return entry.Code;
        }

        return "en";
    }

    /// <summary>The native name of the language that Windows' display language resolves to (e.g. "English" or "Español").</summary>
    public static string SystemDefaultNativeName()
    {
        var effective = EffectiveCode(null);
        return Supported.First(e => e.Code == effective).NativeName;
    }

    /// <summary>Applies <paramref name="code"/> (or null for system default) immediately across the process.</summary>
    public static void Apply(string? code)
    {
        var normalized = Normalize(code);
        var culture = normalized is null ? SystemUICulture : CultureInfo.GetCultureInfo(normalized);

        CurrentCode = normalized;
        CurrentCulture = culture;

        CultureInfo.DefaultThreadCurrentUICulture = culture;
        Thread.CurrentThread.CurrentUICulture = culture;

        LocSource.Instance.Refresh();
        Changed?.Invoke();
    }
}
