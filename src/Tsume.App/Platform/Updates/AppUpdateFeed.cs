using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Tsume.App.Platform.Updates;

/// <summary>
/// Queries GitHub's latest-release API for <c>biosprite/Tsume</c> with conditional <c>ETag</c> support,
/// strict URL allowlisting, SHA-256 digest extraction (API digest or companion <c>.sha256</c> asset),
/// and GitHub rate-limit header handling.
/// </summary>
public static class AppUpdateFeed
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/biosprite/Tsume/releases/latest";
    public const string ReleasesPageUrl = "https://github.com/biosprite/Tsume/releases";
    public const string AllowedDownloadPrefix = "https://github.com/biosprite/Tsume/releases/download/";
    public const string AllowedReleasePagePrefix = "https://github.com/biosprite/Tsume/releases/";

    /// <summary>Hard upper bound for an MSI installer download (512 MB).</summary>
    public const long MaxInstallerBytes = 512L * 1024 * 1024;

    /// <summary>Hard upper bound for a companion <c>.sha256</c> sidecar file.</summary>
    private const int MaxChecksumBytes = 4096;

    internal static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan MinRateLimitBackoff = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MaxRateLimitBackoff = TimeSpan.FromMinutes(60);

    public sealed record FetchResult(
        bool NotModified,
        AppRelease? Release,
        string? ETag);

    public static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        };

        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Tsume", AppVersion.Current.DisplayText));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }

    /// <summary>
    /// Checks <c>biosprite/Tsume/releases/latest</c>. When <paramref name="ifNoneMatch"/> is provided,
    /// GitHub returns <c>304 Not Modified</c> without counting against the unauthenticated API rate limit.
    /// </summary>
    public static async Task<FetchResult> FetchLatestAsync(
        HttpClient client,
        string? ifNoneMatch,
        TimeProvider clock,
        CancellationToken cancel)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            if (!string.IsNullOrWhiteSpace(ifNoneMatch)
                && EntityTagHeaderValue.TryParse(ifNoneMatch.Trim(), out var etagHeader))
            {
                request.Headers.IfNoneMatch.Add(etagHeader);
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(RequestTimeout);

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);

            var responseEtag = response.Headers.ETag?.ToString();

            if (response.StatusCode == HttpStatusCode.NotModified)
                return new FetchResult(NotModified: true, Release: null, ETag: responseEtag ?? ifNoneMatch);

            if (response.StatusCode == HttpStatusCode.NotFound)
                return new FetchResult(NotModified: false, Release: null, ETag: responseEtag);

            if (IsRateLimited(response))
            {
                var retryAt = ParseRetryAfter(response, clock.GetUtcNow());
                throw new AppUpdateException(AppUpdateError.RateLimited, $"HTTP {(int)response.StatusCode}")
                {
                    RetryAfterUtc = retryAt,
                };
            }

            if ((int)response.StatusCode >= 500)
                throw new AppUpdateException(AppUpdateError.ServerError, $"HTTP {(int)response.StatusCode}");

            if (!response.IsSuccessStatusCode)
                throw new AppUpdateException(AppUpdateError.ServerError, $"HTTP {(int)response.StatusCode}");

            var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            var parsed = ParseReleaseJson(body);

            if (parsed.Release is not null)
                return new FetchResult(NotModified: false, Release: parsed.Release, ETag: responseEtag);

            // If GitHub did not include an inline asset digest, fetch the companion .sha256 asset from the same release.
            if (parsed.PendingAsset is { } pending && parsed.ChecksumUrl is { } checksumUrl)
            {
                var sha256 = await FetchSidecarSha256Async(client, checksumUrl, pending.AssetName, cancel)
                    .ConfigureAwait(false);
                if (sha256 is not null)
                {
                    var verified = pending with { Sha256 = sha256 };
                    return new FetchResult(NotModified: false, Release: verified, ETag: responseEtag);
                }
            }

            throw new AppUpdateException(AppUpdateError.NoVerifiedInstaller);
        }
        catch (AppUpdateException)
        {
            throw;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException && !cancel.IsCancellationRequested)
        {
            throw new AppUpdateException(AppUpdateError.Offline, error.Message, error);
        }
    }

    internal readonly record struct ParsedRelease(AppRelease? Release, AppRelease? PendingAsset, string? ChecksumUrl);

    /// <summary>Parses a single GitHub release JSON payload into a verified <see cref="AppRelease"/> or a pending asset awaiting sidecar SHA-256.</summary>
    internal static ParsedRelease ParseReleaseJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new AppUpdateException(AppUpdateError.NoVerifiedInstaller, "Release payload is not an object.");

            if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
                throw new AppUpdateException(AppUpdateError.NoVerifiedInstaller, "Release is a draft.");

            if (root.TryGetProperty("prerelease", out var prerelease) && prerelease.ValueKind == JsonValueKind.True)
                throw new AppUpdateException(AppUpdateError.NoVerifiedInstaller, "Release is a prerelease.");

            var tag = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString()?.Trim() : null;
            if (string.IsNullOrWhiteSpace(tag) || !AppVersion.TryParse(tag, out var version))
                throw new AppUpdateException(AppUpdateError.NoVerifiedInstaller, $"Invalid tag '{tag}'.");

            var name = root.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String
                ? (nameProp.GetString()?.Trim() ?? "")
                : "";
            if (string.IsNullOrEmpty(name)) name = $"Tsume {version.DisplayTag}";

            string? releaseUrl = null;
            if (root.TryGetProperty("html_url", out var htmlUrlProp) && htmlUrlProp.ValueKind == JsonValueKind.String)
            {
                var candidateUrl = htmlUrlProp.GetString()?.Trim();
                if (IsAllowedReleasePageUrl(candidateUrl)) releaseUrl = candidateUrl;
            }

            DateTimeOffset? publishedAt = null;
            if (root.TryGetProperty("published_at", out var pubProp)
                && pubProp.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(pubProp.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedDate))
            {
                publishedAt = parsedDate;
            }

            if (!root.TryGetProperty("assets", out var assetsProp) || assetsProp.ValueKind != JsonValueKind.Array)
                throw new AppUpdateException(AppUpdateError.NoVerifiedInstaller, "Release has no assets.");

            string? msiName = null;
            string? msiUrl = null;
            long msiSize = 0;
            string? msiSha256 = null;
            var checksumUrls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var asset in assetsProp.EnumerateArray())
            {
                var assetName = asset.TryGetProperty("name", out var n) ? n.GetString()?.Trim() : null;
                var downloadUrl = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString()?.Trim() : null;
                if (string.IsNullOrEmpty(assetName) || string.IsNullOrEmpty(downloadUrl)) continue;
                if (!IsSafeAssetFileName(assetName)) continue;
                if (!IsAllowedDownloadUrl(downloadUrl)) continue;

                if (assetName.EndsWith(".msi.sha256", StringComparison.OrdinalIgnoreCase))
                {
                    checksumUrls[assetName] = downloadUrl;
                    continue;
                }

                if (msiName is not null || !IsX64MsiAsset(assetName)) continue;

                var size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var parsedSize) ? parsedSize : 0;
                if (size <= 0 || size > MaxInstallerBytes) continue;

                var digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String
                    ? d.GetString()
                    : null;

                msiName = assetName;
                msiUrl = downloadUrl;
                msiSize = size;
                msiSha256 = TryParseDigest(digest);
            }

            if (msiName is null || msiUrl is null)
                throw new AppUpdateException(AppUpdateError.NoVerifiedInstaller, "No x64 MSI asset found.");

            if (msiSha256 is not null)
            {
                return new ParsedRelease(
                    Release: new AppRelease(tag, version, name, msiName, msiUrl, msiSize, msiSha256, releaseUrl, publishedAt),
                    PendingAsset: null,
                    ChecksumUrl: null);
            }

            if (checksumUrls.TryGetValue(msiName + ".sha256", out var sidecarUrl))
            {
                return new ParsedRelease(
                    Release: null,
                    PendingAsset: new AppRelease(tag, version, name, msiName, msiUrl, msiSize, "", releaseUrl, publishedAt),
                    ChecksumUrl: sidecarUrl);
            }

            throw new AppUpdateException(AppUpdateError.NoVerifiedInstaller, "MSI asset has no published SHA-256 digest.");
        }
        catch (AppUpdateException)
        {
            throw;
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new AppUpdateException(AppUpdateError.NoVerifiedInstaller, error.Message, error);
        }
    }

    internal static bool IsAllowedDownloadUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url)
        && url.StartsWith(AllowedDownloadPrefix, StringComparison.Ordinal)
        && Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase);

    internal static bool IsAllowedReleasePageUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url)
        && url.StartsWith(AllowedReleasePagePrefix, StringComparison.Ordinal)
        && Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase);

    internal static bool IsSafeAssetFileName(string name) =>
        name.Length is > 0 and <= 128
        && !name.Contains('/')
        && !name.Contains('\\')
        && !name.Contains("..", StringComparison.Ordinal)
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static bool IsX64MsiAsset(string name) =>
        name.StartsWith("Tsume", StringComparison.OrdinalIgnoreCase)
        && name.EndsWith("-x64.msi", StringComparison.OrdinalIgnoreCase);

    internal static string? TryParseDigest(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest)) return null;
        const string prefix = "sha256:";
        if (!digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        return TryNormalizeSha256(digest[prefix.Length..]);
    }

    internal static string? ParseSidecarSha256(string content, string expectedAssetName)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;

        foreach (var rawLine in content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length < 64) continue;

            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;

            var hash = TryNormalizeSha256(parts[0]);
            if (hash is null) continue;

            // Format is either "<hash>" or "<hash>  <filename>" (optionally "*<filename>").
            if (parts.Length == 1) return hash;

            var file = parts[^1].TrimStart('*');
            if (file.Equals(expectedAssetName, StringComparison.OrdinalIgnoreCase))
                return hash;
        }

        return null;
    }

    internal static string? TryNormalizeSha256(string? candidate)
    {
        if (candidate is null) return null;
        var trimmed = candidate.Trim();
        if (trimmed.Length != 64) return null;

        foreach (var c in trimmed)
        {
            var hex = (c >= '0' && c <= '9')
                || (c >= 'a' && c <= 'f')
                || (c >= 'A' && c <= 'F');
            if (!hex) return null;
        }

        return trimmed.ToLowerInvariant();
    }

    private static async Task<string?> FetchSidecarSha256Async(
        HttpClient client,
        string url,
        string expectedAssetName,
        CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(RequestTimeout);

        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        if (response.Content.Headers.ContentLength is > MaxChecksumBytes) return null;

        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var buffer = new byte[MaxChecksumBytes + 1];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), timeout.Token)
                .ConfigureAwait(false);
            if (read == 0) break;
            total += read;
        }

        if (total == 0 || total > MaxChecksumBytes) return null;
        var text = System.Text.Encoding.UTF8.GetString(buffer, 0, total);
        return ParseSidecarSha256(text, expectedAssetName);
    }

    private static bool IsRateLimited(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests) return true;
        if (response.StatusCode != HttpStatusCode.Forbidden) return false;

        if (response.Headers.TryGetValues("X-RateLimit-Remaining", out var values)
            && values.Any(v => v.Trim() == "0"))
        {
            return true;
        }

        return response.Headers.RetryAfter is not null;
    }

    internal static DateTimeOffset ParseRetryAfter(HttpResponseMessage response, DateTimeOffset nowUtc)
    {
        DateTimeOffset? target = null;

        if (response.Headers.RetryAfter is { } retry)
        {
            if (retry.Delta is { } delta) target = nowUtc + delta;
            else if (retry.Date is { } date) target = date.ToUniversalTime();
        }
        else if (response.Headers.TryGetValues("X-RateLimit-Reset", out var values)
            && long.TryParse(values.FirstOrDefault()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var epoch))
        {
            target = DateTimeOffset.FromUnixTimeSeconds(epoch);
        }

        var earliest = nowUtc + MinRateLimitBackoff;
        var latest = nowUtc + MaxRateLimitBackoff;
        if (target is null || target < earliest) return earliest;
        return target > latest ? latest : target.Value;
    }
}
