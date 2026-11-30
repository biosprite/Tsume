using System.Globalization;
using System.Windows;
using System.Windows.Markup;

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
        new("de", "Deutsch"),
        new("el", "Ελληνικά"),
        new("es", "Español"),
        new("fr", "Français"),
        new("it", "Italiano"),
        new("ja", "日本語"),
        new("ko", "한국어"),
        new("pl", "Polski"),
        new("pt-BR", "Português (Brasil)"),
        new("ru", "Русский"),
        new("tr", "Türkçe"),
        new("uk", "Українська"),
        new("zh-Hans", "简体中文"),
        new("zh-Hant", "繁體中文"),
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
            if (CurrentCode is null && string.Equals(MatchCulture(SystemUICulture), effective, StringComparison.OrdinalIgnoreCase))
                return SystemUICulture;

            return CultureInfo.GetCultureInfo(effective);
        }
    }

    /// <summary>Raised after the active language changes so ViewModels and custom controls can refresh.</summary>
    public static event Action? Changed;

    /// <summary>
    /// Normalizes a saved or user-supplied language code to a supported code ("en", "es", "zh-Hant", …),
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

        // Walk the culture fallback chain so regional tags match their supported script/language
        // (e.g. "es-MX" -> "es", "zh-CN" / "zh-SG" -> "zh-Hans", "zh-TW" / "zh-HK" / "zh-MO" -> "zh-Hant").
        try
        {
            return MatchCulture(CultureInfo.GetCultureInfo(trimmed));
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Returns the supported language code that will actually be displayed for <paramref name="code"/>.</summary>
    public static string EffectiveCode(string? code) =>
        Normalize(code) ?? MatchCulture(SystemUICulture) ?? "en";

    private static string? MatchCulture(CultureInfo culture)
    {
        for (var current = culture; !string.IsNullOrEmpty(current.Name); current = current.Parent)
        {
            foreach (var entry in Supported)
            {
                if (entry.Code.Equals(current.Name, StringComparison.OrdinalIgnoreCase))
                    return entry.Code;
            }

            if (ReferenceEquals(current, current.Parent)) break;
        }

        return null;
    }

    /// <summary>The native name of the language that Windows' display language resolves to (e.g. "English" or "Español").</summary>
    public static string SystemDefaultNativeName()
    {
        var effective = EffectiveCode(null);
        return Supported.First(e => e.Code == effective).NativeName;
    }

    /// <summary>
    /// WPF XML language matching the active UI language so CJK font fallback selects the proper
    /// script typeface (e.g. Microsoft YaHei for zh-Hans, Microsoft JhengHei for zh-Hant, Meiryo for ja, Malgun Gothic for ko) instead of defaulting to en-US.
    /// </summary>
    public static XmlLanguage CurrentXmlLanguage => XmlLanguage.GetLanguage(EffectiveCode(CurrentCode));

    /// <summary>Applies <paramref name="code"/> (or null for system default) immediately across the process.</summary>
    public static void Apply(string? code)
    {
        var normalized = Normalize(code);
        var culture = normalized is null ? SystemUICulture : CultureInfo.GetCultureInfo(normalized);

        CurrentCode = normalized;
        CurrentCulture = culture;

        CultureInfo.DefaultThreadCurrentUICulture = culture;
        Thread.CurrentThread.CurrentUICulture = culture;

        if (Application.Current is { } app)
        {
            var xmlLanguage = CurrentXmlLanguage;
            foreach (Window window in app.Windows)
            {
                if (window.Dispatcher.CheckAccess())
                    window.Language = xmlLanguage;
                else
                    window.Dispatcher.BeginInvoke(() => window.Language = xmlLanguage);
            }
        }

        LocSource.Instance.Refresh();
        Changed?.Invoke();
    }
}
