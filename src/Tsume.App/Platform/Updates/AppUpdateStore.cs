using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Tsume.Core;

namespace Tsume.App.Platform.Updates;

/// <summary>
/// Persists check metadata (ETag, timestamps, rate-limit backoff) and safely downloads/verifies Tsume MSI installers
/// under <c>%LOCALAPPDATA%\Tsume\Updates</c>. Downloads always stream to a unique <c>.part</c> file, verify MSI magic
/// bytes, exact size, and SHA-256 digest before atomically promoting into place, and clean up partial files on any error.
/// </summary>
public sealed class AppUpdateStore
{
    private const string CacheFileName = "cache.json";
    private const string ReadyFileName = "ready.json";

    /// <summary>Standard OLE Compound File header shared by all Windows Installer (.msi) packages.</summary>
    internal static readonly byte[] MsiMagicHeader = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    internal static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(20);
    internal static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _directory;
    private readonly Lock _fileGate = new();

    public AppUpdateStore(string? directory = null)
    {
        _directory = directory ?? Path.Combine(DataFolder.Path, "Updates");
    }

    public string DirectoryPath => _directory;

    public sealed record CheckCache(
        DateTimeOffset? LastCheckedUtc,
        DateTimeOffset? LastFailedUtc,
        DateTimeOffset? RateLimitedUntilUtc,
        string? ETag,
        AppRelease? CachedRelease);

    public CheckCache LoadCache()
    {
        lock (_fileGate)
        {
            var path = Path.Combine(_directory, CacheFileName);
            try
            {
                if (!File.Exists(path)) return new CheckCache(null, null, null, null, null);
                return JsonSerializer.Deserialize<CheckCache>(File.ReadAllText(path), JsonOptions)
                    ?? new CheckCache(null, null, null, null, null);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                return new CheckCache(null, null, null, null, null);
            }
        }
    }

    public void SaveCache(CheckCache cache)
    {
        lock (_fileGate)
        {
            try
            {
                Directory.CreateDirectory(_directory);
                WriteAtomicText(Path.Combine(_directory, CacheFileName), JsonSerializer.Serialize(cache, JsonOptions));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Failing to persist cache metadata is non-fatal.
            }
        }
    }

    /// <summary>
    /// Returns an already-downloaded installer if its record exists, its version is newer than
    /// <paramref name="currentVersion"/>, and its file is present with matching length.
    /// Full SHA-256 verification is always re-run right before executing <c>msiexec.exe</c>.
    /// </summary>
    public DownloadedUpdate? LoadReady(AppVersion currentVersion)
    {
        lock (_fileGate)
        {
            var path = Path.Combine(_directory, ReadyFileName);
            try
            {
                if (!File.Exists(path)) return null;
                var record = JsonSerializer.Deserialize<ReadyRecord>(File.ReadAllText(path), JsonOptions);
                if (record?.Release is null) return null;

                var release = record.Release;
                if (!release.Version.IsNewerThan(currentVersion)) return null;
                if (!AppUpdateFeed.IsSafeAssetFileName(release.AssetName)) return null;
                if (AppUpdateFeed.TryNormalizeSha256(release.Sha256) is null) return null;

                var msiPath = SafeChildPath(release.AssetName);
                if (!File.Exists(msiPath)) return null;

                var info = new FileInfo(msiPath);
                if (info.Length <= 0 || (release.Size > 0 && info.Length != release.Size)) return null;

                return new DownloadedUpdate(release, msiPath, record.DownloadedAtUtc);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }
    }

    public void ClearReady()
    {
        lock (_fileGate)
        {
            TryDeleteFile(Path.Combine(_directory, ReadyFileName));
        }
    }

    /// <summary>
    /// Removes stale <c>.part</c>/<c>.tmp</c> files left by interrupted runs, and deletes any downloaded
    /// <c>.msi</c> files whose version is no longer newer than <paramref name="currentVersion"/>.
    /// </summary>
    public void Cleanup(AppVersion currentVersion)
    {
        lock (_fileGate)
        {
            if (!Directory.Exists(_directory)) return;

            var keepMsi = LoadReady(currentVersion)?.FilePath;

            try
            {
                foreach (var file in Directory.EnumerateFiles(_directory))
                {
                    var name = Path.GetFileName(file);
                    if (name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                    {
                        TryDeleteFile(file);
                        continue;
                    }

                    if (name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(file, keepMsi, StringComparison.OrdinalIgnoreCase))
                    {
                        TryDeleteFile(file);
                    }
                }

                if (keepMsi is null)
                    TryDeleteFile(Path.Combine(_directory, ReadyFileName));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Downloads <paramref name="release"/> to a unique temporary <c>.part</c> file, checks MSI header bytes,
    /// byte count, and streaming SHA-256 digest, then atomically promotes the file and writes <c>ready.json</c>.
    /// </summary>
    public async Task<DownloadedUpdate> DownloadAsync(
        HttpClient client,
        AppRelease release,
        TimeProvider clock,
        Action<long, long>? onProgress,
        CancellationToken cancel)
    {
        if (!AppUpdateFeed.IsAllowedDownloadUrl(release.DownloadUrl))
            throw new AppUpdateException(AppUpdateError.NoVerifiedInstaller, "Download URL is not allowed.");
        if (!AppUpdateFeed.IsSafeAssetFileName(release.AssetName))
            throw new AppUpdateException(AppUpdateError.NoVerifiedInstaller, "Unsafe asset filename.");

        var expectedSha256 = AppUpdateFeed.TryNormalizeSha256(release.Sha256)
            ?? throw new AppUpdateException(AppUpdateError.NoVerifiedInstaller, "Missing SHA-256 digest.");

        Directory.CreateDirectory(_directory);

        var finalPath = SafeChildPath(release.AssetName);

        // If the exact file is already on disk and passes full SHA-256 + header verification, reuse it.
        if (File.Exists(finalPath) && await VerifyInstallerFileAsync(finalPath, expectedSha256, release.Size, cancel).ConfigureAwait(false))
        {
            var reused = new DownloadedUpdate(release, finalPath, clock.GetUtcNow());
            WriteReadyRecord(reused);
            return reused;
        }

        var partPath = Path.Combine(_directory, $"{release.AssetName}.{Guid.NewGuid():N}.part");

        try
        {
            using var headersTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            headersTimeout.CancelAfter(HeaderTimeout);

            using var response = await client
                .GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, headersTimeout.Token)
                .ConfigureAwait(false);

            if ((int)response.StatusCode >= 500)
                throw new AppUpdateException(AppUpdateError.ServerError, $"HTTP {(int)response.StatusCode}");
            if (!response.IsSuccessStatusCode)
                throw new AppUpdateException(AppUpdateError.Offline, $"HTTP {(int)response.StatusCode}");

            var contentLength = response.Content.Headers.ContentLength;
            if (contentLength is > AppUpdateFeed.MaxInstallerBytes)
                throw new AppUpdateException(AppUpdateError.VerificationFailed, "Installer exceeds maximum allowed size.");
            if (release.Size > 0 && contentLength is > 0 && contentLength.Value != release.Size)
                throw new AppUpdateException(AppUpdateError.VerificationFailed, "Content-Length mismatch.");

            var totalBytes = contentLength is > 0 ? contentLength.Value : release.Size;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            long downloaded = 0;
            var headerBytes = new byte[MsiMagicHeader.Length];
            var headerCollected = 0;

            await using (var from = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false))
            await using (var to = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 17, useAsync: true))
            {
                var buffer = new byte[1 << 17];

                while (true)
                {
                    using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    stall.CancelAfter(StallTimeout);

                    var read = await from.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
                    if (read == 0) break;

                    downloaded += read;
                    if (downloaded > AppUpdateFeed.MaxInstallerBytes)
                        throw new AppUpdateException(AppUpdateError.VerificationFailed, "Download exceeded maximum allowed size.");

                    if (headerCollected < headerBytes.Length)
                    {
                        var take = Math.Min(read, headerBytes.Length - headerCollected);
                        Buffer.BlockCopy(buffer, 0, headerBytes, headerCollected, take);
                        headerCollected += take;

                        if (headerCollected == headerBytes.Length && !headerBytes.AsSpan().SequenceEqual(MsiMagicHeader))
                            throw new AppUpdateException(AppUpdateError.VerificationFailed, "Downloaded file is not a valid MSI package.");
                    }

                    hash.AppendData(buffer, 0, read);
                    await to.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
                    onProgress?.Invoke(downloaded, totalBytes);
                }

                await to.FlushAsync(cancel).ConfigureAwait(false);
            }

            if (downloaded == 0 || headerCollected < headerBytes.Length)
                throw new AppUpdateException(AppUpdateError.VerificationFailed, "Downloaded file is empty or truncated.");

            if (release.Size > 0 && downloaded != release.Size)
                throw new AppUpdateException(AppUpdateError.VerificationFailed, $"Expected {release.Size} bytes, got {downloaded}.");

            var actualSha256 = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (!CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.ASCII.GetBytes(actualSha256),
                    System.Text.Encoding.ASCII.GetBytes(expectedSha256)))
            {
                throw new AppUpdateException(AppUpdateError.VerificationFailed, "SHA-256 mismatch.");
            }

            cancel.ThrowIfCancellationRequested();

            lock (_fileGate)
            {
                File.Move(partPath, finalPath, overwrite: true);
                DeleteOtherMsisLocked(finalPath);
            }

            var ready = new DownloadedUpdate(release, finalPath, clock.GetUtcNow());
            WriteReadyRecord(ready);
            return ready;
        }
        catch (AppUpdateException)
        {
            throw;
        }
        catch (IOException error) when (IsDiskFull(error))
        {
            throw new AppUpdateException(AppUpdateError.DiskFull, error.Message, error);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException && !cancel.IsCancellationRequested)
        {
            throw new AppUpdateException(AppUpdateError.Offline, error.Message, error);
        }
        finally
        {
            TryDeleteFile(partPath);
        }
    }

    /// <summary>
    /// Re-verifies an existing MSI on disk (existence, size, OLE MSI header, and full SHA-256 digest)
    /// right before launching Windows Installer to prevent TOCTOU tampering or corruption.
    /// </summary>
    public static async Task<bool> VerifyInstallerFileAsync(
        string filePath,
        string expectedSha256,
        long expectedSize,
        CancellationToken cancel)
    {
        var normalized = AppUpdateFeed.TryNormalizeSha256(expectedSha256);
        if (normalized is null || !File.Exists(filePath)) return false;

        try
        {
            await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 17, useAsync: true);
            if (stream.Length <= MsiMagicHeader.Length || stream.Length > AppUpdateFeed.MaxInstallerBytes)
                return false;
            if (expectedSize > 0 && stream.Length != expectedSize)
                return false;

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[1 << 17];
            var first = true;

            while (true)
            {
                var read = await stream.ReadAsync(buffer, cancel).ConfigureAwait(false);
                if (read == 0) break;

                if (first)
                {
                    first = false;
                    if (read < MsiMagicHeader.Length || !buffer.AsSpan(0, MsiMagicHeader.Length).SequenceEqual(MsiMagicHeader))
                        return false;
                }

                hash.AppendData(buffer, 0, read);
            }

            var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            return CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(actual),
                System.Text.Encoding.ASCII.GetBytes(normalized));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void WriteReadyRecord(DownloadedUpdate ready)
    {
        lock (_fileGate)
        {
            var record = new ReadyRecord(ready.Release, ready.DownloadedAtUtc);
            WriteAtomicText(Path.Combine(_directory, ReadyFileName), JsonSerializer.Serialize(record, JsonOptions));
        }
    }

    private void DeleteOtherMsisLocked(string keepPath)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(_directory, "*.msi"))
            {
                if (!string.Equals(file, keepPath, StringComparison.OrdinalIgnoreCase))
                    TryDeleteFile(file);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private string SafeChildPath(string fileName)
    {
        var root = Path.GetFullPath(_directory);
        var combined = Path.GetFullPath(Path.Combine(root, fileName));
        if (!combined.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new AppUpdateException(AppUpdateError.NoVerifiedInstaller, "Resolved path escapes updates directory.");
        return combined;
    }

    private static void WriteAtomicText(string targetPath, string content)
    {
        var temp = targetPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, content);
            File.Move(temp, targetPath, overwrite: true);
        }
        finally
        {
            TryDeleteFile(temp);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static bool IsDiskFull(IOException error) =>
        (error.HResult & 0xFFFF) is 0x70 or 0x27;

    private sealed record ReadyRecord(AppRelease Release, DateTimeOffset DownloadedAtUtc);
}
