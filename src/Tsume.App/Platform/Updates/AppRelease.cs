namespace Tsume.App.Platform.Updates;

/// <summary>A verified GitHub release of Tsume carrying a Windows x64 MSI installer and a SHA-256 digest.</summary>
public sealed record AppRelease(
    string Tag,
    AppVersion Version,
    string Name,
    string AssetName,
    string DownloadUrl,
    long Size,
    string Sha256,
    string? ReleaseUrl,
    DateTimeOffset? PublishedAt);

/// <summary>A downloaded and hash-verified Tsume MSI sitting in the local updates folder, ready to install.</summary>
public sealed record DownloadedUpdate(
    AppRelease Release,
    string FilePath,
    DateTimeOffset DownloadedAtUtc);

/// <summary>Structured failure reasons reported by the update engine and translated by the UI.</summary>
public enum AppUpdateError
{
    Offline,
    RateLimited,
    ServerError,
    NoVerifiedInstaller,
    VerificationFailed,
    DiskFull,
    AnotherInstallRunning,
    InstallFailed,
}

/// <summary>Typed exception thrown inside the update feed and store layers.</summary>
public sealed class AppUpdateException(AppUpdateError kind, string? detail = null, Exception? inner = null)
    : Exception(detail ?? kind.ToString(), inner)
{
    public AppUpdateError Kind { get; } = kind;
    public DateTimeOffset? RetryAfterUtc { get; init; }
}

/// <summary>Finite state machine phases for the Tsume auto-updater.</summary>
public enum AppUpdatePhase
{
    Idle,
    Checking,
    UpToDate,
    Available,
    Downloading,
    ReadyToInstall,
    Installing,
    Error,
}

/// <summary>
/// Immutable snapshot of the updater's authoritative state. Subscribers always read the latest snapshot,
/// eliminating stale out-of-order UI updates across dispatcher ticks.
/// </summary>
public sealed record AppUpdateSnapshot(
    AppUpdatePhase Phase,
    AppVersion CurrentVersion,
    AppRelease? AvailableRelease,
    DownloadedUpdate? ReadyUpdate,
    long BytesDownloaded,
    long TotalBytes,
    DateTimeOffset? LastCheckedUtc,
    DateTimeOffset? RateLimitedUntilUtc,
    AppUpdateError? Error,
    string? ErrorDetail,
    bool WasCancelled)
{
    public bool HasUpdateAvailable =>
        (AvailableRelease is { } available && available.Version.IsNewerThan(CurrentVersion))
        || (ReadyUpdate is { } ready && ready.Release.Version.IsNewerThan(CurrentVersion));

    public AppRelease? TargetRelease => ReadyUpdate?.Release ?? AvailableRelease;

    public double DownloadFraction => TotalBytes > 0
        ? Math.Clamp(BytesDownloaded / (double)TotalBytes, 0, 1)
        : 0;
}

/// <summary>Result of launching the Windows Installer for a verified update package.</summary>
public enum InstallOutcomeKind
{
    Succeeded,
    Cancelled,
    AnotherInstallRunning,
    Failed,
}

public sealed record InstallOutcome(InstallOutcomeKind Kind, int? ExitCode = null, string? Detail = null);
