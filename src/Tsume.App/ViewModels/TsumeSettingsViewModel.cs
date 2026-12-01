using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Tsume.App.Language;
using Tsume.App.Mvvm;
using Tsume.App.Platform.Updates;

namespace Tsume.App.ViewModels;

/// <summary>
/// The Tsume page under Customization in Settings: App Colors, App Language, and Tsume auto-updates.
/// </summary>
public sealed class TsumeSettingsViewModel : LayerViewModel, IDisposable
{
    private readonly SavedState _state;
    private readonly Func<Task> _dismiss;
    private readonly AppUpdateService _updater;
    private readonly Dispatcher? _dispatcher;
    private LanguageOption _selectedLanguage;
    private AppUpdateSnapshot _snapshot;
    private AppUpdatePhase _lastUiPhase;

    public TsumeSettingsViewModel(
        SavedState state,
        Func<Task> dismiss,
        AppUpdateService? updater = null)
    {
        _state = state;
        _dismiss = dismiss;
        _updater = updater ?? new AppUpdateService();
        _dispatcher = Application.Current?.Dispatcher;
        _snapshot = _updater.Snapshot;
        _lastUiPhase = _snapshot.Phase;

        Customization = new CustomizationViewModel(state);

        LanguageOptions =
        [
            new LanguageOption(null, () => Strings.LanguageSystemDefault, AppLanguage.SystemDefaultNativeName),
            .. AppLanguage.Supported.Select(entry => new LanguageOption(entry.Code, () => entry.NativeName, () => "")),
        ];
        var savedCode = AppLanguage.Normalize(state.Language);
        _selectedLanguage = LanguageOptions.FirstOrDefault(option =>
            string.Equals(option.Code, savedCode, StringComparison.OrdinalIgnoreCase)) ?? LanguageOptions[0];

        _autoCheckForUpdates = state.AutoCheckForUpdates;

        ToggleAutoCheck = new Command(() => AutoCheckForUpdates = !AutoCheckForUpdates);
        CheckForUpdates = new Command(() => _ = _updater.CheckAsync(manual: true));
        DownloadUpdate = new Command(() => _ = _updater.DownloadAsync());
        InstallUpdate = new Command(() => _ = _updater.InstallAsync(beforeLaunch: DismissOnUiThreadAsync));
        CancelUpdate = new Command(() => _updater.CancelActive());
        OpenReleasePage = new AsyncCommand(OpenReleasePageAsync);

        _updater.StateChanged += OnUpdaterStateChanged;
    }

    /// <summary>Raised when action buttons on the page change so keyboard/controller focus stays intact.</summary>
    public event Action? Settled;

    public CustomizationViewModel Customization { get; }

    public IReadOnlyList<LanguageOption> LanguageOptions { get; }

    public LanguageOption SelectedLanguage
    {
        get => _selectedLanguage;
        set
        {
            if (value is null || ReferenceEquals(_selectedLanguage, value)) return;
            _selectedLanguage = value;
            Notify();

            _state.Language = value.Code;
            _state.Save();
            AppLanguage.Apply(value.Code);
        }
    }

    private bool _autoCheckForUpdates;

    public bool AutoCheckForUpdates
    {
        get => _autoCheckForUpdates;
        set
        {
            if (!Set(ref _autoCheckForUpdates, value)) return;
            _state.AutoCheckForUpdates = value;
            _state.Save();
            _updater.SetAutoCheckEnabled(value);
        }
    }

    public ICommand ToggleAutoCheck { get; }
    public ICommand CheckForUpdates { get; }
    public ICommand DownloadUpdate { get; }
    public ICommand InstallUpdate { get; }
    public ICommand CancelUpdate { get; }
    public ICommand OpenReleasePage { get; }

    /// <summary>Starts periodic background update checks if enabled in saved preferences.</summary>
    public void StartBackgroundUpdates() => _updater.SetAutoCheckEnabled(_autoCheckForUpdates);

    public bool HasUpdateAvailable => _snapshot.HasUpdateAvailable;

    /// <summary>Summary shown on the Tsume tile inside Settings.</summary>
    public string SettingsTileDetail => _snapshot.HasUpdateAvailable && _snapshot.TargetRelease is { } release
        ? Strings.UpdateAvailableShort(release.Version.DisplayTag)
        : Strings.TsumeSettingsDetail;

    public string CurrentVersionText => $"Tsume {_snapshot.CurrentVersion.DisplayTag}";

    public string VersionBadgeText => _snapshot.Phase switch
    {
        AppUpdatePhase.UpToDate => Strings.UpdateUpToDateBadge,
        AppUpdatePhase.Available => Strings.UpdateAvailableBadge,
        AppUpdatePhase.Downloading => Strings.UpdateDownloadingBadge,
        AppUpdatePhase.ReadyToInstall => Strings.UpdateReadyBadge,
        AppUpdatePhase.Installing => Strings.UpdateInstallingBadge,
        _ => "",
    };

    public Visibility VersionBadgeNeutralVisibility =>
        _snapshot.Phase == AppUpdatePhase.UpToDate ? Visibility.Visible : Visibility.Collapsed;

    public Visibility VersionBadgeAccentVisibility =>
        _snapshot.Phase is AppUpdatePhase.Available or AppUpdatePhase.Downloading or AppUpdatePhase.ReadyToInstall or AppUpdatePhase.Installing
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string LastCheckedLine
    {
        get
        {
            if (_snapshot.LastCheckedUtc is not { } checkedAt) return Strings.UpdateNeverChecked;
            var local = checkedAt.ToLocalTime();
            return Strings.UpdateLastChecked(
                local.ToString(Strings.ShortDate, AppLanguage.DateCulture),
                local.ToString("t", AppLanguage.DateCulture));
        }
    }

    public bool IsChecking => _snapshot.Phase == AppUpdatePhase.Checking;
    public bool IsDownloading => _snapshot.Phase == AppUpdatePhase.Downloading;
    public bool IsInstalling => _snapshot.Phase == AppUpdatePhase.Installing;

    public Visibility CheckingVisibility => IsChecking ? Visibility.Visible : Visibility.Collapsed;

    public Visibility UpdateCardVisibility =>
        _snapshot.TargetRelease is not null
        && _snapshot.Phase is AppUpdatePhase.Available or AppUpdatePhase.Downloading or AppUpdatePhase.ReadyToInstall or AppUpdatePhase.Installing
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string UpdateCardHeading => _snapshot.Phase switch
    {
        AppUpdatePhase.Downloading => Strings.UpdateDownloadingHeading,
        AppUpdatePhase.ReadyToInstall => Strings.UpdateReadyHeading,
        AppUpdatePhase.Installing => Strings.UpdateInstallingHeading,
        _ => Strings.UpdateAvailableHeading,
    };

    public string UpdateVersionLine => _snapshot.TargetRelease is { } release
        ? $"Tsume {release.Version.DisplayTag}"
        : "";

    public string UpdateMetaLine
    {
        get
        {
            if (_snapshot.TargetRelease is not { } release) return "";
            var size = release.Size > 0 ? Strings.FormatSize(release.Size) : "";
            var date = release.PublishedAt is { } published
                ? published.ToLocalTime().ToString(Strings.ShortDate, AppLanguage.DateCulture)
                : "";
            return (size.Length > 0, date.Length > 0) switch
            {
                (true, true) => $"{size} · {date}",
                (true, false) => size,
                (false, true) => date,
                _ => "",
            };
        }
    }

    public Visibility UpdateMetaVisibility => UpdateMetaLine.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility DownloadingVisibility => IsDownloading ? Visibility.Visible : Visibility.Collapsed;
    public Visibility InstallingVisibility => IsInstalling ? Visibility.Visible : Visibility.Collapsed;

    public double DownloadProgressPercent => _snapshot.DownloadFraction * 100.0;

    public string DownloadProgressText
    {
        get
        {
            if (!IsDownloading) return "";
            var pct = (int)Math.Round(_snapshot.DownloadFraction * 100);
            if (_snapshot.TotalBytes > 0)
            {
                return Strings.UpdateDownloadProgressSized(
                    pct,
                    Strings.FormatSize(_snapshot.BytesDownloaded),
                    Strings.FormatSize(_snapshot.TotalBytes));
            }
            return Strings.UpdateDownloadProgress(pct);
        }
    }

    public Visibility CheckButtonVisibility =>
        _snapshot.Phase is AppUpdatePhase.Idle or AppUpdatePhase.UpToDate or AppUpdatePhase.Error
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility CancelCheckVisibility => IsChecking ? Visibility.Visible : Visibility.Collapsed;

    public Visibility DownloadButtonsVisibility =>
        _snapshot.Phase == AppUpdatePhase.Available ? Visibility.Visible : Visibility.Collapsed;

    public Visibility CancelDownloadVisibility => IsDownloading ? Visibility.Visible : Visibility.Collapsed;

    public Visibility InstallButtonsVisibility =>
        _snapshot.Phase == AppUpdatePhase.ReadyToInstall ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ErrorCardVisibility =>
        !string.IsNullOrEmpty(ErrorMessage) ? Visibility.Visible : Visibility.Collapsed;

    public string ErrorMessage => _snapshot.Error switch
    {
        AppUpdateError.Offline => Strings.UpdateErrorOffline,
        AppUpdateError.RateLimited => FormatRateLimited(),
        AppUpdateError.ServerError => Strings.UpdateErrorServer,
        AppUpdateError.NoVerifiedInstaller => Strings.UpdateErrorNoInstaller,
        AppUpdateError.VerificationFailed => Strings.UpdateErrorVerificationFailed,
        AppUpdateError.DiskFull => Strings.UpdateErrorDiskFull,
        AppUpdateError.AnotherInstallRunning => Strings.UpdateErrorAnotherInstall,
        AppUpdateError.InstallFailed => Strings.UpdateErrorInstallFailed,
        _ => "",
    };

    public string UpdateStatus
    {
        get
        {
            if (_snapshot.WasCancelled)
            {
                return _snapshot.Phase switch
                {
                    AppUpdatePhase.Available => Strings.DownloadCancelled,
                    AppUpdatePhase.ReadyToInstall => Strings.UpdateInstallCancelled,
                    _ => Strings.CheckCancelled,
                };
            }

            if (_snapshot.Phase == AppUpdatePhase.UpToDate)
                return Strings.UpdateUpToDateStatus;

            if (_snapshot.Phase == AppUpdatePhase.ReadyToInstall)
                return Strings.UpdateReadyNote;

            return "";
        }
    }

    private string FormatRateLimited()
    {
        if (_snapshot.RateLimitedUntilUtc is { } retryAt)
        {
            var remaining = retryAt - DateTimeOffset.UtcNow;
            var minutes = Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes));
            return Strings.UpdateErrorRateLimitedMinutes(minutes);
        }

        return Strings.UpdateErrorRateLimited;
    }

    private void OnUpdaterStateChanged(AppUpdateSnapshot _)
    {
        if (_dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(ApplyLatestSnapshot);
            return;
        }

        ApplyLatestSnapshot();
    }

    private void ApplyLatestSnapshot()
    {
        // Always read the newest authoritative snapshot rather than an older queued event payload.
        var latest = _updater.Snapshot;
        var phaseChanged = latest.Phase != _lastUiPhase;
        _snapshot = latest;
        _lastUiPhase = latest.Phase;

        Notify("");
        if (phaseChanged) Settled?.Invoke();
    }

    private Task DismissOnUiThreadAsync()
    {
        if (_dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            return dispatcher.InvokeAsync(_dismiss).Task.Unwrap();

        return _dismiss();
    }

    private async Task OpenReleasePageAsync()
    {
        var candidate = _snapshot.TargetRelease?.ReleaseUrl;
        var url = AppUpdateFeed.IsAllowedReleasePageUrl(candidate)
            ? candidate!
            : AppUpdateFeed.ReleasesPageUrl;

        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }

        await _dismiss();
    }

    public void RefreshLanguage()
    {
        foreach (var option in LanguageOptions) option.RefreshLanguage();
        Customization.RefreshLanguage();
        Notify("");
    }

    public void Dispose()
    {
        _updater.StateChanged -= OnUpdaterStateChanged;
        _updater.Dispose();
    }
}
