using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Tsume.App.Language;
using Tsume.Upscaling;

namespace Tsume.Tests;

public sealed partial class StringsParityTests
{
    [GeneratedRegex(@"\{(\d+)(?:[,:][^}]*)?\}")]
    private static partial Regex FormatPlaceholderRegex();

    [GeneratedRegex(@"Find\(\""([A-Za-z0-9_]+)\""\)")]
    private static partial Regex ExplicitFindKeyRegex();

    [GeneratedRegex(@"\{lang:Loc\s+([A-Za-z0-9_]+)\}")]
    private static partial Regex XamlLocKeyRegex();

    [GeneratedRegex(@"\{x:Static\s+lang:Strings\.")]
    private static partial Regex StaticXamlStringsRegex();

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

    private static Dictionary<string, string> LoadResxEntries(string resxPath, out List<string> duplicateKeys)
    {
        var doc = XDocument.Load(resxPath);
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        duplicateKeys = [];

        foreach (var data in doc.Root!.Elements("data"))
        {
            var name = data.Attribute("name")?.Value;
            var value = data.Element("value")?.Value ?? string.Empty;
            if (string.IsNullOrEmpty(name)) continue;

            if (!entries.TryAdd(name, value))
                duplicateKeys.Add(name);
        }

        return entries;
    }

    [Fact]
    public void StringsCsAndStringsResx_AreInFullParityWithMatchingPlaceholders()
    {
        var root = FindRepoRoot();
        var resxPath = Path.Combine(root, "src", "Tsume.App", "Language", "Strings.resx");
        var csPath = Path.Combine(root, "src", "Tsume.App", "Language", "Strings.cs");

        var resx = LoadResxEntries(resxPath, out var duplicateKeys);
        Assert.Empty(duplicateKeys);

        var csSource = File.ReadAllText(csPath);
        var stringsType = typeof(Strings);

        var referencedKeys = new HashSet<string>(StringComparer.Ordinal);
        var missingInResx = new List<string>();
        var placeholderMismatches = new List<string>();

        // 1. Every public static property on Strings must exist in Strings.resx and have no format placeholders.
        foreach (var prop in stringsType.GetProperties(BindingFlags.Public | BindingFlags.Static))
        {
            referencedKeys.Add(prop.Name);
            if (!resx.TryGetValue(prop.Name, out var value))
            {
                missingInResx.Add($"Property Strings.{prop.Name}");
                continue;
            }

            var placeholders = DistinctPlaceholderIndices(value);
            if (placeholders.Count > 0)
            {
                placeholderMismatches.Add(
                    $"Property Strings.{prop.Name} has format placeholder(s) in Strings.resx: '{value}'");
            }
        }

        // 2. Every public static method (excluding helpers Explain/FormatSize) maps to a key of the same name
        //    and its placeholder count must match the method's parameter count.
        var nonKeyMethods = new HashSet<string>(StringComparer.Ordinal) { nameof(Strings.Explain), nameof(Strings.FormatSize) };
        foreach (var method in stringsType.GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            if (method.IsSpecialName || nonKeyMethods.Contains(method.Name))
                continue;

            referencedKeys.Add(method.Name);
            if (!resx.TryGetValue(method.Name, out var value))
            {
                missingInResx.Add($"Method Strings.{method.Name}");
                continue;
            }

            var expectedArgs = method.GetParameters().Length;
            var placeholders = DistinctPlaceholderIndices(value);
            var maxIndex = placeholders.Count == 0 ? -1 : placeholders.Max();

            if (placeholders.Count != expectedArgs || maxIndex != expectedArgs - 1)
            {
                placeholderMismatches.Add(
                    $"Method Strings.{method.Name}({expectedArgs} args) expects placeholders {{0}}..{{{expectedArgs - 1}}}, " +
                    $"but Strings.resx has '{value}'");
            }
        }

        // 3. Every explicit Find("Key") call in Strings.cs must exist in Strings.resx.
        foreach (Match match in ExplicitFindKeyRegex().Matches(csSource))
        {
            var key = match.Groups[1].Value;
            referencedKeys.Add(key);
            if (!resx.ContainsKey(key))
                missingInResx.Add($"Explicit Find(\"{key}\")");
        }

        // 4. Every Trouble enum value must have a matching Trouble<Name> key in Strings.resx.
        foreach (var troubleName in Enum.GetNames<Trouble>())
        {
            var key = "Trouble" + troubleName;
            referencedKeys.Add(key);
            if (!resx.ContainsKey(key))
                missingInResx.Add($"Trouble.{troubleName} -> {key}");
        }

        // 5. Every key in Strings.resx must be referenced by Strings.cs or Trouble enum.
        var orphanedInResx = resx.Keys
            .Where(k => !referencedKeys.Contains(k))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        Assert.True(missingInResx.Count == 0, "Missing in Strings.resx:\n" + string.Join('\n', missingInResx));
        Assert.True(placeholderMismatches.Count == 0, "Placeholder mismatches:\n" + string.Join('\n', placeholderMismatches));
        Assert.True(orphanedInResx.Count == 0, "Orphaned keys in Strings.resx:\n" + string.Join('\n', orphanedInResx));
    }

    [Fact]
    public void SatelliteResxFiles_HaveFullKeyAndPlaceholderParityWithEnglish()
    {
        var root = FindRepoRoot();
        var langDir = Path.Combine(root, "src", "Tsume.App", "Language");
        var baseResx = LoadResxEntries(Path.Combine(langDir, "Strings.resx"), out var baseDuplicates);
        Assert.Empty(baseDuplicates);

        var satellites = Directory.GetFiles(langDir, "Strings.*.resx");
        Assert.Contains(satellites, path => Path.GetFileName(path).Equals("Strings.de.resx", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(satellites, path => Path.GetFileName(path).Equals("Strings.el.resx", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(satellites, path => Path.GetFileName(path).Equals("Strings.es.resx", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(satellites, path => Path.GetFileName(path).Equals("Strings.fr.resx", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(satellites, path => Path.GetFileName(path).Equals("Strings.it.resx", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(satellites, path => Path.GetFileName(path).Equals("Strings.ja.resx", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(satellites, path => Path.GetFileName(path).Equals("Strings.ko.resx", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(satellites, path => Path.GetFileName(path).Equals("Strings.pl.resx", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(satellites, path => Path.GetFileName(path).Equals("Strings.pt-BR.resx", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(satellites, path => Path.GetFileName(path).Equals("Strings.ru.resx", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(satellites, path => Path.GetFileName(path).Equals("Strings.tr.resx", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(satellites, path => Path.GetFileName(path).Equals("Strings.uk.resx", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(satellites, path => Path.GetFileName(path).Equals("Strings.zh-Hans.resx", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(satellites, path => Path.GetFileName(path).Equals("Strings.zh-Hant.resx", StringComparison.OrdinalIgnoreCase));

        foreach (var supported in AppLanguage.Supported.Where(entry => !entry.Code.Equals("en", StringComparison.OrdinalIgnoreCase)))
        {
            var expectedFile = $"Strings.{supported.Code}.resx";
            Assert.Contains(satellites, path => Path.GetFileName(path).Equals(expectedFile, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var satellitePath in satellites)
        {
            var fileName = Path.GetFileName(satellitePath);
            var entries = LoadResxEntries(satellitePath, out var duplicates);
            Assert.True(duplicates.Count == 0, $"{fileName} has duplicate keys:\n" + string.Join('\n', duplicates));

            var missing = baseResx.Keys.Except(entries.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList();
            var extra = entries.Keys.Except(baseResx.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList();
            var blank = entries.Where(kv => string.IsNullOrWhiteSpace(kv.Value)).Select(kv => kv.Key).ToList();
            var placeholderDiffs = new List<string>();

            foreach (var (key, baseValue) in baseResx)
            {
                if (!entries.TryGetValue(key, out var translatedValue)) continue;
                var expected = DistinctPlaceholderIndices(baseValue);
                var actual = DistinctPlaceholderIndices(translatedValue);
                if (!expected.SetEquals(actual))
                {
                    placeholderDiffs.Add($"{key}: base '{baseValue}' vs {fileName} '{translatedValue}'");
                }
            }

            Assert.True(missing.Count == 0, $"{fileName} is missing keys:\n" + string.Join('\n', missing));
            Assert.True(extra.Count == 0, $"{fileName} has extra keys:\n" + string.Join('\n', extra));
            Assert.True(blank.Count == 0, $"{fileName} has empty values:\n" + string.Join('\n', blank));
            Assert.True(placeholderDiffs.Count == 0, $"{fileName} placeholder mismatches:\n" + string.Join('\n', placeholderDiffs));
        }
    }

    [Fact]
    public void XamlFiles_UseValidLiveLocKeysAndNoStaticStrings()
    {
        var root = FindRepoRoot();
        var appDir = Path.Combine(root, "src", "Tsume.App");
        var resx = LoadResxEntries(Path.Combine(appDir, "Language", "Strings.resx"), out _);

        var unknownKeys = new List<string>();
        var staticUsages = new List<string>();

        foreach (var xamlPath in Directory.EnumerateFiles(appDir, "*.xaml", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(xamlPath);
            var relative = Path.GetRelativePath(appDir, xamlPath);

            foreach (Match match in XamlLocKeyRegex().Matches(text))
            {
                var key = match.Groups[1].Value;
                if (!resx.TryGetValue(key, out var value))
                    unknownKeys.Add($"{relative}: unknown key '{key}'");
                else if (DistinctPlaceholderIndices(value).Count > 0)
                    unknownKeys.Add($"{relative}: key '{key}' has placeholders and cannot be bound directly");
            }

            if (StaticXamlStringsRegex().IsMatch(text))
                staticUsages.Add(relative);
        }

        Assert.True(unknownKeys.Count == 0, "Invalid {lang:Loc} keys:\n" + string.Join('\n', unknownKeys));
        Assert.True(staticUsages.Count == 0, "XAML files still using static {x:Static lang:Strings.*}:\n" + string.Join('\n', staticUsages));
    }

    [Fact]
    public void AppLanguage_SwitchesLiveBetweenSupportedLanguages()
    {
        Assert.Null(AppLanguage.Normalize(null));
        Assert.Null(AppLanguage.Normalize(""));
        Assert.Null(AppLanguage.Normalize("zz"));
        Assert.Equal("en", AppLanguage.Normalize("en"));
        Assert.Equal("en", AppLanguage.Normalize("en-US"));
        Assert.Equal("de", AppLanguage.Normalize("de"));
        Assert.Equal("de", AppLanguage.Normalize("de-DE"));
        Assert.Equal("de", AppLanguage.Normalize("de-AT"));
        Assert.Equal("de", AppLanguage.Normalize("de-CH"));
        Assert.Equal("el", AppLanguage.Normalize("el"));
        Assert.Equal("el", AppLanguage.Normalize("el-GR"));
        Assert.Equal("el", AppLanguage.Normalize("el-CY"));
        Assert.Equal("es", AppLanguage.Normalize("es"));
        Assert.Equal("es", AppLanguage.Normalize("es-MX"));
        Assert.Equal("fr", AppLanguage.Normalize("fr"));
        Assert.Equal("fr", AppLanguage.Normalize("fr-FR"));
        Assert.Equal("fr", AppLanguage.Normalize("fr-CA"));
        Assert.Equal("it", AppLanguage.Normalize("it"));
        Assert.Equal("it", AppLanguage.Normalize("it-IT"));
        Assert.Equal("it", AppLanguage.Normalize("it-CH"));
        Assert.Equal("ja", AppLanguage.Normalize("ja"));
        Assert.Equal("ja", AppLanguage.Normalize("ja-JP"));
        Assert.Equal("ko", AppLanguage.Normalize("ko"));
        Assert.Equal("ko", AppLanguage.Normalize("ko-KR"));
        Assert.Equal("pl", AppLanguage.Normalize("pl"));
        Assert.Equal("pl", AppLanguage.Normalize("pl-PL"));
        Assert.Equal("pt-BR", AppLanguage.Normalize("pt-BR"));
        Assert.Equal("pt-BR", AppLanguage.Normalize("pt-br"));
        Assert.Null(AppLanguage.Normalize("pt-PT"));
        Assert.Equal("ru", AppLanguage.Normalize("ru"));
        Assert.Equal("ru", AppLanguage.Normalize("ru-RU"));
        Assert.Equal("ru", AppLanguage.Normalize("ru-KZ"));
        Assert.Equal("tr", AppLanguage.Normalize("tr"));
        Assert.Equal("tr", AppLanguage.Normalize("tr-TR"));
        Assert.Equal("tr", AppLanguage.Normalize("tr-CY"));
        Assert.Equal("uk", AppLanguage.Normalize("uk"));
        Assert.Equal("uk", AppLanguage.Normalize("uk-UA"));
        Assert.Equal("zh-Hans", AppLanguage.Normalize("zh-Hans"));
        Assert.Equal("zh-Hans", AppLanguage.Normalize("zh-CN"));
        Assert.Equal("zh-Hans", AppLanguage.Normalize("zh-SG"));
        Assert.Equal("zh-Hans", AppLanguage.Normalize("zh-Hans-CN"));
        Assert.Equal("zh-Hant", AppLanguage.Normalize("zh-Hant"));
        Assert.Equal("zh-Hant", AppLanguage.Normalize("zh-TW"));
        Assert.Equal("zh-Hant", AppLanguage.Normalize("zh-HK"));
        Assert.Equal("zh-Hant", AppLanguage.Normalize("zh-MO"));
        Assert.Equal("zh-Hant", AppLanguage.Normalize("zh-Hant-TW"));

        var locNotified = 0;
        var appChanged = 0;
        void OnLocChanged(object? s, System.ComponentModel.PropertyChangedEventArgs e) => locNotified++;
        void OnAppChanged() => appChanged++;

        LocSource.Instance.PropertyChanged += OnLocChanged;
        AppLanguage.Changed += OnAppChanged;
        try
        {
            AppLanguage.Apply("de");
            Assert.Equal("de", AppLanguage.CurrentCode);
            Assert.Equal("Einstellungen", Strings.Settings);
            Assert.Equal("App-Sprache", Strings.AppLanguage);
            Assert.Equal("OptiScaler", Strings.OptiScaler);
            Assert.Equal("Einstellungen", LocSource.Instance["Settings"]);
            Assert.Contains("DLSS", Strings.SpoofNvidiaDetail, StringComparison.Ordinal);
            var deFanChip = Tsume.App.Controls.FanCurveEditor.HintChip.WithButtonA(Strings.FanEditPrompt);
            Assert.Equal("Drücke", deFanChip.Prefix);
            Assert.Equal(Tsume.App.Theme.Glyphs.ButtonA, deFanChip.Glyph);
            Assert.Equal("zum Bearbeiten", deFanChip.Suffix);
            Assert.Equal("1 aktiv", Strings.DedicatedActionsActiveChip(1));
            Assert.Equal("2 aktiv", Strings.DedicatedActionsActiveChip(2));
            Assert.Equal("1 aktiv: Tsume öffnen", Strings.DedicatedActionsActiveSummary(1, "Tsume öffnen"));
            Assert.Equal("2 aktiv: Tsume öffnen, Screenshot", Strings.DedicatedActionsActiveSummary(2, "Tsume öffnen, Screenshot"));
            Assert.Equal("Sonntag, 29. November", new DateTime(2026, 11, 29).ToString(Strings.HeaderDate, AppLanguage.DateCulture));
            Assert.Equal("29.11.2026", new DateTime(2026, 11, 29).ToString(Strings.ShortDate, AppLanguage.DateCulture));

            AppLanguage.Apply("el");
            Assert.Equal("el", AppLanguage.CurrentCode);
            Assert.Equal("Ρυθμίσεις", Strings.Settings);
            Assert.Equal("Γλώσσα εφαρμογής", Strings.AppLanguage);
            Assert.Equal("OptiScaler", Strings.OptiScaler);
            Assert.Equal("Ρυθμίσεις", LocSource.Instance["Settings"]);
            Assert.Contains("DLSS", Strings.SpoofNvidiaDetail, StringComparison.Ordinal);
            var elFanChip = Tsume.App.Controls.FanCurveEditor.HintChip.WithButtonA(Strings.FanEditPrompt);
            Assert.Equal("Πατήστε", elFanChip.Prefix);
            Assert.Equal(Tsume.App.Theme.Glyphs.ButtonA, elFanChip.Glyph);
            Assert.Equal("για επεξεργασία", elFanChip.Suffix);
            Assert.Equal("1 ενεργή", Strings.DedicatedActionsActiveChip(1));
            Assert.Equal("2 ενεργές", Strings.DedicatedActionsActiveChip(2));
            Assert.Equal("1 ενεργή: Άνοιγμα Tsume", Strings.DedicatedActionsActiveSummary(1, "Άνοιγμα Tsume"));
            Assert.Equal("2 ενεργές: Άνοιγμα Tsume, Στιγμιότυπο", Strings.DedicatedActionsActiveSummary(2, "Άνοιγμα Tsume, Στιγμιότυπο"));
            Assert.Equal("29/11/2026", new DateTime(2026, 11, 29).ToString(Strings.ShortDate, AppLanguage.DateCulture));
            Assert.Equal("Κυριακή, 29 Νοεμβρίου", new DateTime(2026, 11, 29).ToString(Strings.HeaderDate, AppLanguage.DateCulture));

            AppLanguage.Apply("es");
            Assert.Equal("es", AppLanguage.CurrentCode);
            Assert.Equal("Ajustes", Strings.Settings);
            Assert.Equal("Idioma de la app", Strings.AppLanguage);
            Assert.Equal("OptiScaler", Strings.OptiScaler);
            Assert.Equal("Ajustes", LocSource.Instance["Settings"]);
            Assert.Contains("DLSS", Strings.SpoofNvidiaDetail, StringComparison.Ordinal);
            Assert.Contains(" A ", Strings.FanEditPrompt, StringComparison.Ordinal);
            Assert.Equal("1 activa", Strings.DedicatedActionsActiveChip(1));
            Assert.Equal("2 activas", Strings.DedicatedActionsActiveChip(2));
            Assert.Equal("1 activa: Abrir Tsume", Strings.DedicatedActionsActiveSummary(1, "Abrir Tsume"));
            Assert.Equal("2 activas: Abrir Tsume, Captura", Strings.DedicatedActionsActiveSummary(2, "Abrir Tsume, Captura"));

            AppLanguage.Apply("fr");
            Assert.Equal("fr", AppLanguage.CurrentCode);
            Assert.Equal("Paramètres", Strings.Settings);
            Assert.Equal("Langue de l'application", Strings.AppLanguage);
            Assert.Equal("OptiScaler", Strings.OptiScaler);
            Assert.Equal("Paramètres", LocSource.Instance["Settings"]);
            Assert.Contains("DLSS", Strings.SpoofNvidiaDetail, StringComparison.Ordinal);
            var frFanChip = Tsume.App.Controls.FanCurveEditor.HintChip.WithButtonA(Strings.FanEditPrompt);
            Assert.Equal("Appuyez sur", frFanChip.Prefix);
            Assert.Equal(Tsume.App.Theme.Glyphs.ButtonA, frFanChip.Glyph);
            Assert.Equal("pour modifier", frFanChip.Suffix);
            Assert.Equal("1 active", Strings.DedicatedActionsActiveChip(1));
            Assert.Equal("2 actives", Strings.DedicatedActionsActiveChip(2));
            Assert.Equal("1 active : Ouvrir Tsume", Strings.DedicatedActionsActiveSummary(1, "Ouvrir Tsume"));
            Assert.Equal("2 actives : Ouvrir Tsume, Capture", Strings.DedicatedActionsActiveSummary(2, "Ouvrir Tsume, Capture"));
            Assert.Equal("dimanche 29 novembre", new DateTime(2026, 11, 29).ToString(Strings.HeaderDate, AppLanguage.DateCulture));
            Assert.Equal("29 nov. 26", new DateTime(2026, 11, 29).ToString(Strings.ShortDate, AppLanguage.DateCulture));

            AppLanguage.Apply("it");
            Assert.Equal("it", AppLanguage.CurrentCode);
            Assert.Equal("Impostazioni", Strings.Settings);
            Assert.Equal("Lingua dell'app", Strings.AppLanguage);
            Assert.Equal("OptiScaler", Strings.OptiScaler);
            Assert.Equal("Impostazioni", LocSource.Instance["Settings"]);
            Assert.Contains("DLSS", Strings.SpoofNvidiaDetail, StringComparison.Ordinal);
            var itFanChip = Tsume.App.Controls.FanCurveEditor.HintChip.WithButtonA(Strings.FanEditPrompt);
            Assert.Equal("Premi", itFanChip.Prefix);
            Assert.Equal(Tsume.App.Theme.Glyphs.ButtonA, itFanChip.Glyph);
            Assert.Equal("per modificare", itFanChip.Suffix);
            Assert.Equal("1 attiva", Strings.DedicatedActionsActiveChip(1));
            Assert.Equal("2 attive", Strings.DedicatedActionsActiveChip(2));
            Assert.Equal("1 attiva: Apri Tsume", Strings.DedicatedActionsActiveSummary(1, "Apri Tsume"));
            Assert.Equal("2 attive: Apri Tsume, Screenshot", Strings.DedicatedActionsActiveSummary(2, "Apri Tsume, Screenshot"));
            Assert.Equal("29/11/2026", new DateTime(2026, 11, 29).ToString(Strings.ShortDate, AppLanguage.DateCulture));
            Assert.Equal("domenica 29 novembre", new DateTime(2026, 11, 29).ToString(Strings.HeaderDate, AppLanguage.DateCulture));

            AppLanguage.Apply("ja");
            Assert.Equal("ja", AppLanguage.CurrentCode);
            Assert.Equal("設定", Strings.Settings);
            Assert.Equal("アプリの言語", Strings.AppLanguage);
            Assert.Equal("OptiScaler", Strings.OptiScaler);
            Assert.Equal("設定", LocSource.Instance["Settings"]);
            Assert.Contains("DLSS", Strings.SpoofNvidiaDetail, StringComparison.Ordinal);
            var jaFanChip = Tsume.App.Controls.FanCurveEditor.HintChip.WithButtonA(Strings.FanEditPrompt);
            Assert.Equal("", jaFanChip.Prefix);
            Assert.Equal(Tsume.App.Theme.Glyphs.ButtonA, jaFanChip.Glyph);
            Assert.Equal("で編集", jaFanChip.Suffix);
            Assert.Equal("1 件有効", Strings.DedicatedActionsActiveChip(1));
            Assert.Equal("2 件有効", Strings.DedicatedActionsActiveChip(2));
            Assert.Equal("1 件有効: Tsume を開く", Strings.DedicatedActionsActiveSummary(1, "Tsume を開く"));
            Assert.Equal("2 件有効: Tsume を開く, スクショ", Strings.DedicatedActionsActiveSummary(2, "Tsume を開く, スクショ"));
            Assert.Equal("2026/11/29", new DateTime(2026, 11, 29).ToString(Strings.ShortDate, AppLanguage.DateCulture));
            Assert.Equal("11月29日 (日)", new DateTime(2026, 11, 29).ToString(Strings.HeaderDate, AppLanguage.DateCulture));

            AppLanguage.Apply("ko");
            Assert.Equal("ko", AppLanguage.CurrentCode);
            Assert.Equal("설정", Strings.Settings);
            Assert.Equal("앱 언어", Strings.AppLanguage);
            Assert.Equal("OptiScaler", Strings.OptiScaler);
            Assert.Equal("설정", LocSource.Instance["Settings"]);
            Assert.Contains("DLSS", Strings.SpoofNvidiaDetail, StringComparison.Ordinal);
            var koFanChip = Tsume.App.Controls.FanCurveEditor.HintChip.WithButtonA(Strings.FanEditPrompt);
            Assert.Equal("", koFanChip.Prefix);
            Assert.Equal(Tsume.App.Theme.Glyphs.ButtonA, koFanChip.Glyph);
            Assert.Equal("눌러서 편집", koFanChip.Suffix);
            Assert.Equal("1개 활성", Strings.DedicatedActionsActiveChip(1));
            Assert.Equal("2개 활성", Strings.DedicatedActionsActiveChip(2));
            Assert.Equal("1개 활성: Tsume 열기", Strings.DedicatedActionsActiveSummary(1, "Tsume 열기"));
            Assert.Equal("2개 활성: Tsume 열기, 스크린샷", Strings.DedicatedActionsActiveSummary(2, "Tsume 열기, 스크린샷"));
            Assert.Equal("2026.11.29", new DateTime(2026, 11, 29).ToString(Strings.ShortDate, AppLanguage.DateCulture));
            Assert.Equal("11월 29일 (일)", new DateTime(2026, 11, 29).ToString(Strings.HeaderDate, AppLanguage.DateCulture));

            AppLanguage.Apply("pl");
            Assert.Equal("pl", AppLanguage.CurrentCode);
            Assert.Equal("Ustawienia", Strings.Settings);
            Assert.Equal("Język aplikacji", Strings.AppLanguage);
            Assert.Equal("OptiScaler", Strings.OptiScaler);
            Assert.Equal("Ustawienia", LocSource.Instance["Settings"]);
            Assert.Contains("DLSS", Strings.SpoofNvidiaDetail, StringComparison.Ordinal);
            var plFanChip = Tsume.App.Controls.FanCurveEditor.HintChip.WithButtonA(Strings.FanEditPrompt);
            Assert.Equal("Użyj", plFanChip.Prefix);
            Assert.Equal(Tsume.App.Theme.Glyphs.ButtonA, plFanChip.Glyph);
            Assert.Equal("do edycji", plFanChip.Suffix);
            Assert.Equal("Aktywne: 1", Strings.DedicatedActionsActiveChip(1));
            Assert.Equal("Aktywne: 2", Strings.DedicatedActionsActiveChip(2));
            Assert.Equal("Aktywne (1): Otwórz Tsume", Strings.DedicatedActionsActiveSummary(1, "Otwórz Tsume"));
            Assert.Equal("Aktywne (2): Otwórz Tsume, Zrzut ekranu", Strings.DedicatedActionsActiveSummary(2, "Otwórz Tsume, Zrzut ekranu"));
            Assert.Equal("29.11.2026", new DateTime(2026, 11, 29).ToString(Strings.ShortDate, AppLanguage.DateCulture));
            Assert.Equal("niedziela, 29 listopada", new DateTime(2026, 11, 29).ToString(Strings.HeaderDate, AppLanguage.DateCulture));

            AppLanguage.Apply("pt-BR");
            Assert.Equal("pt-BR", AppLanguage.CurrentCode);
            Assert.Equal("Configurações", Strings.Settings);
            Assert.Equal("Idioma do app", Strings.AppLanguage);
            Assert.Equal("OptiScaler", Strings.OptiScaler);
            Assert.Equal("Configurações", LocSource.Instance["Settings"]);
            Assert.Contains("DLSS", Strings.SpoofNvidiaDetail, StringComparison.Ordinal);
            var ptBrFanChip = Tsume.App.Controls.FanCurveEditor.HintChip.WithButtonA(Strings.FanEditPrompt);
            Assert.Equal("Pressione", ptBrFanChip.Prefix);
            Assert.Equal(Tsume.App.Theme.Glyphs.ButtonA, ptBrFanChip.Glyph);
            Assert.Equal("para editar", ptBrFanChip.Suffix);
            Assert.Equal("1 ativa", Strings.DedicatedActionsActiveChip(1));
            Assert.Equal("2 ativas", Strings.DedicatedActionsActiveChip(2));
            Assert.Equal("1 ativa: Abrir Tsume", Strings.DedicatedActionsActiveSummary(1, "Abrir Tsume"));
            Assert.Equal("2 ativas: Abrir Tsume, Captura", Strings.DedicatedActionsActiveSummary(2, "Abrir Tsume, Captura"));
            Assert.Equal("29/11/2026", new DateTime(2026, 11, 29).ToString(Strings.ShortDate, AppLanguage.DateCulture));
            Assert.Equal("domingo, 29 de novembro", new DateTime(2026, 11, 29).ToString(Strings.HeaderDate, AppLanguage.DateCulture));

            AppLanguage.Apply("ru");
            Assert.Equal("ru", AppLanguage.CurrentCode);
            Assert.Equal("Настройки", Strings.Settings);
            Assert.Equal("Язык приложения", Strings.AppLanguage);
            Assert.Equal("OptiScaler", Strings.OptiScaler);
            Assert.Equal("Настройки", LocSource.Instance["Settings"]);
            Assert.Contains("DLSS", Strings.SpoofNvidiaDetail, StringComparison.Ordinal);
            var ruFanChip = Tsume.App.Controls.FanCurveEditor.HintChip.WithButtonA(Strings.FanEditPrompt);
            Assert.Equal("Нажмите", ruFanChip.Prefix);
            Assert.Equal(Tsume.App.Theme.Glyphs.ButtonA, ruFanChip.Glyph);
            Assert.Equal("для правки", ruFanChip.Suffix);
            Assert.Equal("Активно: 1", Strings.DedicatedActionsActiveChip(1));
            Assert.Equal("Активно: 2", Strings.DedicatedActionsActiveChip(2));
            Assert.Equal("Активно (1): Открыть Tsume", Strings.DedicatedActionsActiveSummary(1, "Открыть Tsume"));
            Assert.Equal("Активно (2): Открыть Tsume, Снимок экрана", Strings.DedicatedActionsActiveSummary(2, "Открыть Tsume, Снимок экрана"));
            Assert.Equal("29.11.2026", new DateTime(2026, 11, 29).ToString(Strings.ShortDate, AppLanguage.DateCulture));
            Assert.Equal("воскресенье, 29 ноября", new DateTime(2026, 11, 29).ToString(Strings.HeaderDate, AppLanguage.DateCulture));

            AppLanguage.Apply("tr");
            Assert.Equal("tr", AppLanguage.CurrentCode);
            Assert.Equal("Ayarlar", Strings.Settings);
            Assert.Equal("Uygulama dili", Strings.AppLanguage);
            Assert.Equal("OptiScaler", Strings.OptiScaler);
            Assert.Equal("Ayarlar", LocSource.Instance["Settings"]);
            Assert.Contains("DLSS", Strings.SpoofNvidiaDetail, StringComparison.Ordinal);
            var trFanChip = Tsume.App.Controls.FanCurveEditor.HintChip.WithButtonA(Strings.FanEditPrompt);
            Assert.Equal("", trFanChip.Prefix);
            Assert.Equal(Tsume.App.Theme.Glyphs.ButtonA, trFanChip.Glyph);
            Assert.Equal("ile düzenle", trFanChip.Suffix);
            Assert.Equal("1 etkin", Strings.DedicatedActionsActiveChip(1));
            Assert.Equal("2 etkin", Strings.DedicatedActionsActiveChip(2));
            Assert.Equal("1 etkin: Tsume'yi aç", Strings.DedicatedActionsActiveSummary(1, "Tsume'yi aç"));
            Assert.Equal("2 etkin: Tsume'yi aç, Ekran görüntüsü", Strings.DedicatedActionsActiveSummary(2, "Tsume'yi aç, Ekran görüntüsü"));
            Assert.Equal("29.11.2026", new DateTime(2026, 11, 29).ToString(Strings.ShortDate, AppLanguage.DateCulture));
            Assert.Equal("29 Kasım Pazar", new DateTime(2026, 11, 29).ToString(Strings.HeaderDate, AppLanguage.DateCulture));

            AppLanguage.Apply("uk");
            Assert.Equal("uk", AppLanguage.CurrentCode);
            Assert.Equal("Налаштування", Strings.Settings);
            Assert.Equal("Мова застосунку", Strings.AppLanguage);
            Assert.Equal("OptiScaler", Strings.OptiScaler);
            Assert.Equal("Налаштування", LocSource.Instance["Settings"]);
            Assert.Contains("DLSS", Strings.SpoofNvidiaDetail, StringComparison.Ordinal);
            var ukFanChip = Tsume.App.Controls.FanCurveEditor.HintChip.WithButtonA(Strings.FanEditPrompt);
            Assert.Equal("Натисніть", ukFanChip.Prefix);
            Assert.Equal(Tsume.App.Theme.Glyphs.ButtonA, ukFanChip.Glyph);
            Assert.Equal("для редагування", ukFanChip.Suffix);
            Assert.Equal("Активно: 1", Strings.DedicatedActionsActiveChip(1));
            Assert.Equal("Активно: 2", Strings.DedicatedActionsActiveChip(2));
            Assert.Equal("Активно (1): Відкрити Tsume", Strings.DedicatedActionsActiveSummary(1, "Відкрити Tsume"));
            Assert.Equal("Активно (2): Відкрити Tsume, Знімок екрана", Strings.DedicatedActionsActiveSummary(2, "Відкрити Tsume, Знімок екрана"));
            Assert.Equal("29.11.2026", new DateTime(2026, 11, 29).ToString(Strings.ShortDate, AppLanguage.DateCulture));
            Assert.Equal("неділя, 29 листопада", new DateTime(2026, 11, 29).ToString(Strings.HeaderDate, AppLanguage.DateCulture));

            AppLanguage.Apply("zh-Hans");
            Assert.Equal("zh-Hans", AppLanguage.CurrentCode);
            Assert.Equal("设置", Strings.Settings);
            Assert.Equal("应用语言", Strings.AppLanguage);
            Assert.Equal("OptiScaler", Strings.OptiScaler);
            Assert.Equal("设置", LocSource.Instance["Settings"]);
            Assert.Contains("DLSS", Strings.SpoofNvidiaDetail, StringComparison.Ordinal);
            var zhHansFanChip = Tsume.App.Controls.FanCurveEditor.HintChip.WithButtonA(Strings.FanEditPrompt);
            Assert.Equal("按", zhHansFanChip.Prefix);
            Assert.Equal(Tsume.App.Theme.Glyphs.ButtonA, zhHansFanChip.Glyph);
            Assert.Equal("编辑", zhHansFanChip.Suffix);
            Assert.Equal("已启用 1 项", Strings.DedicatedActionsActiveChip(1));
            Assert.Equal("已启用 2 项", Strings.DedicatedActionsActiveChip(2));
            Assert.Equal("已启用 1 项：打开 Tsume", Strings.DedicatedActionsActiveSummary(1, "打开 Tsume"));
            Assert.Equal("已启用 2 项：打开 Tsume, 截图", Strings.DedicatedActionsActiveSummary(2, "打开 Tsume, 截图"));
            Assert.Equal("2026/11/29", new DateTime(2026, 11, 29).ToString(Strings.ShortDate, AppLanguage.DateCulture));
            Assert.Equal("11月29日 (周日)", new DateTime(2026, 11, 29).ToString(Strings.HeaderDate, AppLanguage.DateCulture));

            AppLanguage.Apply("zh-Hant");
            Assert.Equal("zh-Hant", AppLanguage.CurrentCode);
            Assert.Equal("設定", Strings.Settings);
            Assert.Equal("應用程式語言", Strings.AppLanguage);
            Assert.Equal("OptiScaler", Strings.OptiScaler);
            Assert.Equal("設定", LocSource.Instance["Settings"]);
            Assert.Contains("DLSS", Strings.SpoofNvidiaDetail, StringComparison.Ordinal);
            var zhHantFanChip = Tsume.App.Controls.FanCurveEditor.HintChip.WithButtonA(Strings.FanEditPrompt);
            Assert.Equal("按", zhHantFanChip.Prefix);
            Assert.Equal(Tsume.App.Theme.Glyphs.ButtonA, zhHantFanChip.Glyph);
            Assert.Equal("編輯", zhHantFanChip.Suffix);
            Assert.Equal("已啟用 1 項", Strings.DedicatedActionsActiveChip(1));
            Assert.Equal("已啟用 2 項", Strings.DedicatedActionsActiveChip(2));
            Assert.Equal("已啟用 1 項：開啟 Tsume", Strings.DedicatedActionsActiveSummary(1, "開啟 Tsume"));
            Assert.Equal("已啟用 2 項：開啟 Tsume, 螢幕截圖", Strings.DedicatedActionsActiveSummary(2, "開啟 Tsume, 螢幕截圖"));
            Assert.Equal("2026/11/29", new DateTime(2026, 11, 29).ToString(Strings.ShortDate, AppLanguage.DateCulture));
            Assert.Equal("11月29日 (週日)", new DateTime(2026, 11, 29).ToString(Strings.HeaderDate, AppLanguage.DateCulture));

            AppLanguage.Apply("en");
            Assert.Equal("en", AppLanguage.CurrentCode);
            Assert.Equal("Settings", Strings.Settings);
            Assert.Equal("App Language", Strings.AppLanguage);
            Assert.Equal("Settings", LocSource.Instance["Settings"]);
            Assert.Equal("1 active", Strings.DedicatedActionsActiveChip(1));
            Assert.Equal("2 active", Strings.DedicatedActionsActiveChip(2));
            Assert.Equal("1 active: Open Tsume", Strings.DedicatedActionsActiveSummary(1, "Open Tsume"));

            Assert.True(locNotified >= 15);
            Assert.True(appChanged >= 15);
        }
        finally
        {
            LocSource.Instance.PropertyChanged -= OnLocChanged;
            AppLanguage.Changed -= OnAppChanged;
            AppLanguage.Apply(null);
        }
    }

    private static HashSet<int> DistinctPlaceholderIndices(string text)
    {
        // Strip escaped braces {{ and }} before scanning for placeholders.
        var unescaped = text.Replace("{{", "", StringComparison.Ordinal).Replace("}}", "", StringComparison.Ordinal);
        var indices = new HashSet<int>();
        foreach (Match match in FormatPlaceholderRegex().Matches(unescaped))
        {
            if (int.TryParse(match.Groups[1].Value, out var index))
                indices.Add(index);
        }
        return indices;
    }
}
