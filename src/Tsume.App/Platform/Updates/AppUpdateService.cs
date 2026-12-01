using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using Tsume.Core.Diagnostics;

namespace Tsume.App.Platform.Updates;

/// <summary>
/// Race-free, spam-resistant auto-updater for Tsume releases from <c>biosprite/Tsume</c>.
/// Guarantees single-flight check and download operations, persisted auto-check throttling and manual cooldowns,
/// conditional <c>ETag</c> checks, GitHub rate-limit backoff, atomic verified staging, and immutable snapshots.
/// </summary>
public sealed class AppUpdateService : IDisposable
{
    public static readonly TimeSpan AutoCheckStartupDelay = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan AutoCheckInterval = TimeSpan.FromHours(6);
    public static readonly TimeSpan AutoFailureBackoff = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan ManualCheckCooldown = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan ManualFailureCooldown = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ProgressEmitInterval = TimeSpan.FromMilliseconds(100);

    private static readonly Journal Errors = new("errors");

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly AppUpdateStore _store;
    private readonly AppVersion _currentVersion;
    private readonly TimeProvider _clock;
    private readonly Func<string, CancellationToken, Task<InstallOutcome>> _installLauncher;

    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _disposeCts = new();

    private AppUpdateSnapshot _snapshot;
    private AppUpdateStore.CheckCache _cache;
    private long _activeOpId;
    private CancellationTokenSource? _activeOpCts;
    private Task<AppUpdateSnapshot>? _inFlightCheck;
    private Task<AppUpdateSnapshot>? _inFlightDownload;
    private Task<AppUpdateSnapshot>? _inFlightInstall;
    private Timer? _autoTimer;
    private bool _autoCheckEnabled;
    private bool _disposed;

    public AppUpdateService(
        AppUpdateStore? store = null,
        AppVersion? currentVersion = null,
        HttpClient? httpClient = null,
        TimeProvider? clock = null,
        Func<string, CancellationToken, Task<InstallOutcome>>? installLauncher = null)
    {
        _store = store ?? new AppUpdateStore();
        _currentVersion = currentVersion ?? AppVersion.Current;
        _http = httpClient ?? AppUpdateFeed.CreateHttpClient();
        _ownsHttp = httpClient is null;
        _clock = clock ?? TimeProvider.System;
        _installLauncher = installLauncher ?? LaunchMsiInstallerAsync;

        _store.Cleanup(_currentVersion);
        _cache = _store.LoadCache();

        var ready = _store.LoadReady(_currentVersion);
        var cachedAvailable = _cache.CachedRelease is { } cached && cached.Version.IsNewerThan(_currentVersion)
            ? cached
            : null;

        if (ready is not null)
        {
            _snapshot = new AppUpdateSnapshot(
                AppUpdatePhase.ReadyToInstall,
                _currentVersion,
                ready.Release,
                ready,
                ready.Release.Size,
                ready.Release.Size,
                _cache.LastCheckedUtc,
                _cache.RateLimitedUntilUtc,
                Error: null,
                ErrorDetail: null,
                WasCancelled: false);
        }
        else if (cachedAvailable is not null)
        {
            _snapshot = new AppUpdateSnapshot(
                AppUpdatePhase.Available,
                _currentVersion,
                cachedAvailable,
                ReadyUpdate: null,
                0,
                cachedAvailable.Size,
                _cache.LastCheckedUtc,
                _cache.RateLimitedUntilUtc,
                Error: null,
                ErrorDetail: null,
                WasCancelled: false);
        }
        else
        {
            _snapshot = new AppUpdateSnapshot(
                AppUpdatePhase.Idle,
                _currentVersion,
                AvailableRelease: null,
                ReadyUpdate: null,
                0,
                0,
                _cache.LastCheckedUtc,
                _cache.RateLimitedUntilUtc,
                Error: null,
                ErrorDetail: null,
                WasCancelled: false);
        }
    }

    /// <summary>Current authoritative state snapshot.</summary>
    public AppUpdateSnapshot Snapshot
    {
        get { lock (_gate) return _snapshot; }
    }

    /// <summary>Raised whenever <see cref="Snapshot"/> changes. Always invoked outside internal locks.</summary>
    public event Action<AppUpdateSnapshot>? StateChanged;

    /// <summary>Enables or disables periodic background update checks (persisted 6-hour interval across restarts).</summary>
    public void SetAutoCheckEnabled(bool enabled)
    {
        lock (_gate)
        {
            if (_disposed || _autoCheckEnabled == enabled) return;
            _autoCheckEnabled = enabled;

            if (enabled)
            {
                _autoTimer?.Dispose();
                _autoTimer = new Timer(OnAutoTimerTick, null, AutoCheckStartupDelay, AutoCheckInterval);
            }
            else
            {
                _autoTimer?.Dispose();
                _autoTimer = null;
            }
        }
    }

    private void OnAutoTimerTick(object? state)
    {
        lock (_gate)
        {
            if (_disposed || !_autoCheckEnabled) return;
        }

        _ = CheckAsync(manual: false);
    }

    /// <summary>
    /// Checks GitHub for the latest Tsume release. Concurrent calls coalesce onto the in-flight check,
    /// active downloads/installs are never clobbered, and cooldown/rate-limit windows prevent spam requests.
    /// </summary>
    public Task<AppUpdateSnapshot> CheckAsync(bool manual)
    {
        Task<AppUpdateSnapshot>? existing = null;
        AppUpdateSnapshot? immediate = null;
        AppUpdateSnapshot? notifySnapshot = null;
        long opId = 0;
        CancellationTokenSource? opCts = null;
        string? etag = null;

        lock (_gate)
        {
            if (_disposed) return Task.FromResult(_snapshot);

            // Never clobber an active download or install.
            if (_snapshot.Phase is AppUpdatePhase.Downloading or AppUpdatePhase.Installing)
                return Task.FromResult(_snapshot);

            // Coalesce concurrent check calls onto the single in-flight request.
            if (_inFlightCheck is { IsCompleted: false } running)
            {
                existing = running;
            }
            else
            {
                var now = _clock.GetUtcNow();

                // Background checks skip when an update is already staged and ready to install.
                if (!manual && _snapshot.Phase == AppUpdatePhase.ReadyToInstall)
                    return Task.FromResult(_snapshot);

                // Respect persisted GitHub rate-limit backoff window.
                if (_cache.RateLimitedUntilUtc is { } retryAt && now < retryAt)
                {
                    if (manual)
                    {
                        var fallbackPhase = _snapshot.ReadyUpdate is not null ? AppUpdatePhase.ReadyToInstall
                            : _snapshot.AvailableRelease is not null ? AppUpdatePhase.Available
                            : AppUpdatePhase.Error;
                        _snapshot = _snapshot with
                        {
                            Phase = fallbackPhase,
                            RateLimitedUntilUtc = retryAt,
                            Error = AppUpdateError.RateLimited,
                            ErrorDetail = null,
                            WasCancelled = false,
                        };
                        notifySnapshot = _snapshot;
                    }

                    immediate = _snapshot;
                }
                // Automatic check throttling (persisted across restarts).
                else if (!manual)
                {
                    if (_cache.LastCheckedUtc is { } lastOk && now - lastOk < AutoCheckInterval)
                        immediate = _snapshot;
                    else if (_cache.LastFailedUtc is { } lastFail && now - lastFail < AutoFailureBackoff)
                        immediate = _snapshot;
                }
                // Manual check anti-spam cooldown (30s after success, 5s after failure).
                else
                {
                    if (_cache.LastCheckedUtc is { } lastOk && now - lastOk < ManualCheckCooldown)
                    {
                        var phase = _snapshot.ReadyUpdate is not null ? AppUpdatePhase.ReadyToInstall
                            : _snapshot.AvailableRelease is not null ? AppUpdatePhase.Available
                            : AppUpdatePhase.UpToDate;
                        _snapshot = _snapshot with
                        {
                            Phase = phase,
                            Error = null,
                            ErrorDetail = null,
                            WasCancelled = false,
                        };
                        notifySnapshot = _snapshot;
                        immediate = _snapshot;
                    }
                    else if (_cache.LastFailedUtc is { } lastFail && now - lastFail < ManualFailureCooldown)
                    {
                        immediate = _snapshot;
                    }
                }

                if (immediate is null)
                {
                    opId = ++_activeOpId;
                    opCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
                    _activeOpCts = opCts;

                    // Only send ETag when we actually hold the cached release matching it (or already confirmed no release).
                    etag = _cache.CachedRelease is not null ? _cache.ETag : null;

                    if (manual)
                    {
                        _snapshot = _snapshot with
                        {
                            Phase = AppUpdatePhase.Checking,
                            Error = null,
                            ErrorDetail = null,
                            WasCancelled = false,
                        };
                        notifySnapshot = _snapshot;
                    }

                    var task = RunCheckCoreAsync(opId, manual, etag, opCts);
                    _inFlightCheck = task;
                    existing = task;
                }
            }
        }

        if (notifySnapshot is not null) RaiseStateChanged(notifySnapshot);
        return existing ?? Task.FromResult(immediate!);
    }

    /// <summary>
    /// Downloads and verifies the currently available Tsume release. Concurrent calls coalesce onto the active download.
    /// </summary>
    public Task<AppUpdateSnapshot> DownloadAsync()
    {
        Task<AppUpdateSnapshot>? existing = null;
        AppUpdateSnapshot? notifySnapshot = null;

        lock (_gate)
        {
            if (_disposed) return Task.FromResult(_snapshot);

            if (_inFlightDownload is { IsCompleted: false } running)
            {
                existing = running;
            }
            else if (_snapshot.Phase is AppUpdatePhase.Installing or AppUpdatePhase.ReadyToInstall)
            {
                return Task.FromResult(_snapshot);
            }
            else if (_snapshot.AvailableRelease is not { } release || !release.Version.IsNewerThan(_currentVersion))
            {
                return Task.FromResult(_snapshot);
            }
            else
            {
                // Cancel any lingering check before starting a download so they never race.
                try { _activeOpCts?.Cancel(); } catch (ObjectDisposedException) { }
                _inFlightCheck = null;

                var opId = ++_activeOpId;
                var opCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
                _activeOpCts = opCts;

                _snapshot = _snapshot with
                {
                    Phase = AppUpdatePhase.Downloading,
                    BytesDownloaded = 0,
                    TotalBytes = release.Size,
                    Error = null,
                    ErrorDetail = null,
                    WasCancelled = false,
                };
                notifySnapshot = _snapshot;

                var task = RunDownloadCoreAsync(opId, release, opCts);
                _inFlightDownload = task;
                existing = task;
            }
        }

        if (notifySnapshot is not null) RaiseStateChanged(notifySnapshot);
        return existing!;
    }

    /// <summary>
    /// Re-verifies the downloaded MSI on disk, optionally runs <paramref name="beforeLaunch"/> (e.g. dismissing
    /// the overlay so UAC appears cleanly), and launches Windows Installer.
    /// </summary>
    public Task<AppUpdateSnapshot> InstallAsync(Func<Task>? beforeLaunch = null)
    {
        Task<AppUpdateSnapshot>? existing = null;
        AppUpdateSnapshot? notifySnapshot = null;

        lock (_gate)
        {
            if (_disposed) return Task.FromResult(_snapshot);

            if (_inFlightInstall is { IsCompleted: false } running)
            {
                existing = running;
            }
            else if (_snapshot.Phase == AppUpdatePhase.Downloading || _snapshot.ReadyUpdate is not { } ready)
            {
                return Task.FromResult(_snapshot);
            }
            else
            {
                try { _activeOpCts?.Cancel(); } catch (ObjectDisposedException) { }
                _inFlightCheck = null;
                _inFlightDownload = null;

                var opId = ++_activeOpId;
                var opCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
                _activeOpCts = opCts;

                _snapshot = _snapshot with
                {
                    Phase = AppUpdatePhase.Installing,
                    Error = null,
                    ErrorDetail = null,
                    WasCancelled = false,
                };
                notifySnapshot = _snapshot;

                var task = RunInstallCoreAsync(opId, ready, beforeLaunch, opCts);
                _inFlightInstall = task;
                existing = task;
            }
        }

        if (notifySnapshot is not null) RaiseStateChanged(notifySnapshot);
        return existing!;
    }

    /// <summary>Cancels an in-flight check or download cleanly without corrupting state.</summary>
    public void CancelActive()
    {
        CancellationTokenSource? toCancel = null;
        lock (_gate)
        {
            if (_snapshot.Phase is AppUpdatePhase.Checking or AppUpdatePhase.Downloading)
                toCancel = _activeOpCts;
        }

        try { toCancel?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private async Task<AppUpdateSnapshot> RunCheckCoreAsync(
        long opId,
        bool manual,
        string? etag,
        CancellationTokenSource opCts)
    {
        try
        {
            var result = await AppUpdateFeed.FetchLatestAsync(_http, etag, _clock, opCts.Token).ConfigureAwait(false);
            var now = _clock.GetUtcNow();

            AppUpdateSnapshot updated;
            lock (_gate)
            {
                if (_disposed || _activeOpId != opId) return _snapshot;

                var release = result.NotModified ? _cache.CachedRelease : result.Release;
                _cache = new AppUpdateStore.CheckCache(
                    LastCheckedUtc: now,
                    LastFailedUtc: null,
                    RateLimitedUntilUtc: null,
                    ETag: result.ETag ?? _cache.ETag,
                    CachedRelease: release);
                _store.SaveCache(_cache);

                updated = ApplyResolvedReleaseLocked(release, now);
            }

            RaiseStateChanged(updated);
            return updated;
        }
        catch (OperationCanceledException) when (opCts.IsCancellationRequested && !_disposeCts.IsCancellationRequested)
        {
            AppUpdateSnapshot updated;
            lock (_gate)
            {
                if (_disposed || _activeOpId != opId) return _snapshot;

                var restorePhase = _snapshot.ReadyUpdate is not null ? AppUpdatePhase.ReadyToInstall
                    : _snapshot.AvailableRelease is not null ? AppUpdatePhase.Available
                    : AppUpdatePhase.Idle;

                _snapshot = _snapshot with
                {
                    Phase = restorePhase,
                    Error = null,
                    ErrorDetail = null,
                    WasCancelled = true,
                };
                updated = _snapshot;
            }

            RaiseStateChanged(updated);
            return updated;
        }
        catch (AppUpdateException error)
        {
            var now = _clock.GetUtcNow();
            AppUpdateSnapshot? updated = null;

            lock (_gate)
            {
                if (_disposed || _activeOpId != opId) return _snapshot;

                var retryAt = error.Kind == AppUpdateError.RateLimited ? error.RetryAfterUtc : _cache.RateLimitedUntilUtc;
                _cache = _cache with
                {
                    LastFailedUtc = now,
                    RateLimitedUntilUtc = retryAt,
                };
                _store.SaveCache(_cache);

                // Silent background checks keep existing state calm on transient network failure.
                if (manual || error.Kind == AppUpdateError.RateLimited)
                {
                    var fallbackPhase = _snapshot.ReadyUpdate is not null ? AppUpdatePhase.ReadyToInstall
                        : _snapshot.AvailableRelease is not null ? AppUpdatePhase.Available
                        : AppUpdatePhase.Error;

                    _snapshot = _snapshot with
                    {
                        Phase = fallbackPhase,
                        RateLimitedUntilUtc = retryAt,
                        Error = error.Kind,
                        ErrorDetail = error.Message,
                        WasCancelled = false,
                    };
                    updated = _snapshot;
                }
            }

            if (updated is not null) RaiseStateChanged(updated);
            return Snapshot;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_activeOpCts, opCts)) _activeOpCts = null;
                if (_activeOpId == opId) _inFlightCheck = null;
            }
            opCts.Dispose();
        }
    }

    private AppUpdateSnapshot ApplyResolvedReleaseLocked(AppRelease? release, DateTimeOffset checkedAtUtc)
    {
        if (release is not null && release.Version.IsNewerThan(_currentVersion))
        {
            // Keep ReadyToInstall if the exact release is already downloaded and matches SHA-256.
            var existingReady = _snapshot.ReadyUpdate ?? _store.LoadReady(_currentVersion);
            if (existingReady is not null
                && existingReady.Release.Version == release.Version
                && string.Equals(existingReady.Release.Sha256, release.Sha256, StringComparison.OrdinalIgnoreCase)
                && File.Exists(existingReady.FilePath))
            {
                _snapshot = new AppUpdateSnapshot(
                    AppUpdatePhase.ReadyToInstall,
                    _currentVersion,
                    release,
                    existingReady with { Release = release },
                    release.Size,
                    release.Size,
                    checkedAtUtc,
                    RateLimitedUntilUtc: null,
                    Error: null,
                    ErrorDetail: null,
                    WasCancelled: false);
                return _snapshot;
            }

            _snapshot = new AppUpdateSnapshot(
                AppUpdatePhase.Available,
                _currentVersion,
                release,
                ReadyUpdate: null,
                0,
                release.Size,
                checkedAtUtc,
                RateLimitedUntilUtc: null,
                Error: null,
                ErrorDetail: null,
                WasCancelled: false);
            return _snapshot;
        }

        _store.ClearReady();
        _snapshot = new AppUpdateSnapshot(
            AppUpdatePhase.UpToDate,
            _currentVersion,
            AvailableRelease: null,
            ReadyUpdate: null,
            0,
            0,
            checkedAtUtc,
            RateLimitedUntilUtc: null,
            Error: null,
            ErrorDetail: null,
            WasCancelled: false);
        return _snapshot;
    }

    private async Task<AppUpdateSnapshot> RunDownloadCoreAsync(
        long opId,
        AppRelease release,
        CancellationTokenSource opCts)
    {
        var lastReportTick = 0L;
        var lastReportedPercent = -1;

        void OnProgress(long done, long total)
        {
            var nowTick = _clock.GetTimestamp();
            var percent = total > 0 ? (int)Math.Clamp(done * 100 / total, 0, 100) : 0;
            var elapsed = _clock.GetElapsedTime(lastReportTick, nowTick);
            if (lastReportTick != 0 && elapsed < ProgressEmitInterval && percent == lastReportedPercent && done < total)
                return;

            AppUpdateSnapshot? updated = null;
            lock (_gate)
            {
                if (_disposed || _activeOpId != opId || opCts.IsCancellationRequested || _snapshot.Phase != AppUpdatePhase.Downloading)
                    return;

                lastReportTick = nowTick;
                lastReportedPercent = percent;
                _snapshot = _snapshot with
                {
                    BytesDownloaded = done,
                    TotalBytes = total > 0 ? total : _snapshot.TotalBytes,
                };
                updated = _snapshot;
            }

            if (updated is not null) RaiseStateChanged(updated);
        }

        try
        {
            var ready = await _store.DownloadAsync(_http, release, _clock, OnProgress, opCts.Token).ConfigureAwait(false);

            AppUpdateSnapshot updated;
            lock (_gate)
            {
                if (_disposed || _activeOpId != opId) return _snapshot;

                _snapshot = _snapshot with
                {
                    Phase = AppUpdatePhase.ReadyToInstall,
                    AvailableRelease = release,
                    ReadyUpdate = ready,
                    BytesDownloaded = release.Size,
                    TotalBytes = release.Size,
                    Error = null,
                    ErrorDetail = null,
                    WasCancelled = false,
                };
                updated = _snapshot;
            }

            RaiseStateChanged(updated);
            return updated;
        }
        catch (OperationCanceledException) when (opCts.IsCancellationRequested && !_disposeCts.IsCancellationRequested)
        {
            AppUpdateSnapshot updated;
            lock (_gate)
            {
                if (_disposed || _activeOpId != opId) return _snapshot;

                _snapshot = _snapshot with
                {
                    Phase = AppUpdatePhase.Available,
                    BytesDownloaded = 0,
                    Error = null,
                    ErrorDetail = null,
                    WasCancelled = true,
                };
                updated = _snapshot;
            }

            RaiseStateChanged(updated);
            return updated;
        }
        catch (AppUpdateException error)
        {
            AppUpdateSnapshot updated;
            lock (_gate)
            {
                if (_disposed || _activeOpId != opId) return _snapshot;

                _snapshot = _snapshot with
                {
                    Phase = AppUpdatePhase.Available,
                    BytesDownloaded = 0,
                    Error = error.Kind,
                    ErrorDetail = error.Message,
                    WasCancelled = false,
                };
                updated = _snapshot;
            }

            RaiseStateChanged(updated);
            return updated;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_activeOpCts, opCts)) _activeOpCts = null;
                if (_activeOpId == opId) _inFlightDownload = null;
            }
            opCts.Dispose();
        }
    }

    private async Task<AppUpdateSnapshot> RunInstallCoreAsync(
        long opId,
        DownloadedUpdate ready,
        Func<Task>? beforeLaunch,
        CancellationTokenSource opCts)
    {
        try
        {
            // Re-verify the staged MSI right before elevation so a modified or corrupted file is never launched.
            var valid = await AppUpdateStore.VerifyInstallerFileAsync(
                ready.FilePath, ready.Release.Sha256, ready.Release.Size, opCts.Token).ConfigureAwait(false);

            if (!valid)
            {
                _store.ClearReady();
                AppUpdateSnapshot corruptSnapshot;
                lock (_gate)
                {
                    if (_disposed || _activeOpId != opId) return _snapshot;
                    _snapshot = _snapshot with
                    {
                        Phase = AppUpdatePhase.Available,
                        ReadyUpdate = null,
                        BytesDownloaded = 0,
                        Error = AppUpdateError.VerificationFailed,
                        ErrorDetail = null,
                        WasCancelled = false,
                    };
                    corruptSnapshot = _snapshot;
                }

                RaiseStateChanged(corruptSnapshot);
                return corruptSnapshot;
            }

            if (beforeLaunch is not null)
                await beforeLaunch().ConfigureAwait(false);

            var outcome = await _installLauncher(ready.FilePath, opCts.Token).ConfigureAwait(false);

            AppUpdateSnapshot updated;
            lock (_gate)
            {
                if (_disposed || _activeOpId != opId) return _snapshot;

                _snapshot = outcome.Kind switch
                {
                    InstallOutcomeKind.Succeeded => _snapshot with
                    {
                        Phase = AppUpdatePhase.UpToDate,
                        Error = null,
                        ErrorDetail = null,
                        WasCancelled = false,
                    },
                    InstallOutcomeKind.Cancelled => _snapshot with
                    {
                        Phase = AppUpdatePhase.ReadyToInstall,
                        Error = null,
                        ErrorDetail = null,
                        WasCancelled = true,
                    },
                    InstallOutcomeKind.AnotherInstallRunning => _snapshot with
                    {
                        Phase = AppUpdatePhase.ReadyToInstall,
                        Error = AppUpdateError.AnotherInstallRunning,
                        ErrorDetail = null,
                        WasCancelled = false,
                    },
                    _ => _snapshot with
                    {
                        Phase = AppUpdatePhase.ReadyToInstall,
                        Error = AppUpdateError.InstallFailed,
                        ErrorDetail = outcome.Detail ?? (outcome.ExitCode is { } code ? $"Code {code}" : null),
                        WasCancelled = false,
                    },
                };
                updated = _snapshot;
            }

            RaiseStateChanged(updated);
            return updated;
        }
        catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested)
        {
            return Snapshot;
        }
        catch (Exception error)
        {
            Errors.Write($"App update install failed: {error}");
            AppUpdateSnapshot updated;
            lock (_gate)
            {
                if (_disposed || _activeOpId != opId) return _snapshot;
                _snapshot = _snapshot with
                {
                    Phase = AppUpdatePhase.ReadyToInstall,
                    Error = AppUpdateError.InstallFailed,
                    ErrorDetail = error.Message,
                    WasCancelled = false,
                };
                updated = _snapshot;
            }

            RaiseStateChanged(updated);
            return updated;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_activeOpCts, opCts)) _activeOpCts = null;
                if (_activeOpId == opId) _inFlightInstall = null;
            }
            opCts.Dispose();
        }
    }

    /// <summary>
    /// Starts Windows Installer elevated with <c>/passive /norestart</c> from a dedicated STA thread (required by
    /// <c>ShellExecuteEx</c> for UAC elevation without blocking the UI thread). During an in-place upgrade,
    /// <c>Package.wxs</c> closes the running <c>Tsume.exe</c> cleanly before replacing files and restarts <c>TsumeHelper</c>.
    /// </summary>
    private static async Task<InstallOutcome> LaunchMsiInstallerAsync(string msiPath, CancellationToken cancel)
    {
        var msiexec = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
        var logPath = Path.Combine(Path.GetDirectoryName(msiPath)!, "install.log");
        var start = new ProcessStartInfo(msiexec)
        {
            Arguments = $"/i \"{msiPath}\" /passive /norestart /l*v \"{logPath}\"",
            UseShellExecute = true,
            Verb = "runas",
        };

        Process? process;
        try
        {
            process = await StartElevatedOnStaAsync(start).ConfigureAwait(false);
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            // ERROR_CANCELLED: user declined the UAC prompt.
            return new InstallOutcome(InstallOutcomeKind.Cancelled);
        }
        catch (Win32Exception error)
        {
            Errors.Write($"Launching msiexec failed (Win32 {error.NativeErrorCode}): {error.Message}");
            return new InstallOutcome(InstallOutcomeKind.Failed, error.NativeErrorCode, error.Message);
        }

        if (process is null)
            return new InstallOutcome(InstallOutcomeKind.Failed, Detail: "Could not start Windows Installer.");

        using (process)
        {
            await process.WaitForExitAsync(cancel).ConfigureAwait(false);
            if (process.ExitCode is not (0 or 3010 or 1602))
                Errors.Write($"msiexec exited with code {process.ExitCode}; log at {logPath}");

            return process.ExitCode switch
            {
                0 or 3010 => new InstallOutcome(InstallOutcomeKind.Succeeded, process.ExitCode),
                1602 => new InstallOutcome(InstallOutcomeKind.Cancelled, process.ExitCode),
                1618 => new InstallOutcome(InstallOutcomeKind.AnotherInstallRunning, process.ExitCode),
                _ => new InstallOutcome(InstallOutcomeKind.Failed, process.ExitCode),
            };
        }
    }

    private static Task<Process?> StartElevatedOnStaAsync(ProcessStartInfo startInfo)
    {
        var tcs = new TaskCompletionSource<Process?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { tcs.SetResult(Process.Start(startInfo)); }
            catch (Exception error) { tcs.SetException(error); }
        })
        {
            IsBackground = true,
            Name = "TsumeUpdateShellExecute",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    private void RaiseStateChanged(AppUpdateSnapshot snapshot) => StateChanged?.Invoke(snapshot);

    public void Dispose()
    {
        CancellationTokenSource? opCts;
        Timer? timer;

        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _autoCheckEnabled = false;
            timer = _autoTimer;
            _autoTimer = null;
            opCts = _activeOpCts;
        }

        timer?.Dispose();
        try { _disposeCts.Cancel(); } catch (ObjectDisposedException) { }
        try { opCts?.Cancel(); } catch (ObjectDisposedException) { }
        _disposeCts.Dispose();
        if (_ownsHttp) _http.Dispose();
    }
}
