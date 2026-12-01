using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tsume.App.Platform.Updates;

namespace Tsume.Tests;

public sealed class AppUpdateTests : IDisposable
{
    private const string DownloadPrefix = "https://github.com/biosprite/Tsume/releases/download/";
    private readonly string _tempDir;

    public AppUpdateTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "TsumeUpdateTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
    }

    [Theory]
    [InlineData("v1.3", 1, 3, 0, 0, "v1.3")]
    [InlineData("1.3.0", 1, 3, 0, 0, "v1.3")]
    [InlineData("v1.3.1", 1, 3, 1, 0, "v1.3.1")]
    [InlineData("1.3.1+abcdef", 1, 3, 1, 0, "v1.3.1")]
    [InlineData("1.3.1.57", 1, 3, 1, 57, "v1.3.1.57")]
    public void AppVersion_TryParse_ParsesValidVersions(string raw, int major, int minor, int patch, int build, string displayTag)
    {
        Assert.True(AppVersion.TryParse(raw, out var parsed));
        Assert.Equal(new AppVersion(major, minor, patch, build), parsed);
        Assert.Equal(displayTag, parsed.DisplayTag);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("v1.4.0-beta.1")]
    [InlineData("1.2.3.4.5")]
    [InlineData("v1.x")]
    public void AppVersion_TryParse_RejectsInvalidOrPrerelease(string? raw)
    {
        Assert.False(AppVersion.TryParse(raw, out _));
    }

    [Fact]
    public void AppVersion_Comparison_HandlesTestBuildsAndReleases()
    {
        var v13 = new AppVersion(1, 3, 0, 0);
        var v131 = new AppVersion(1, 3, 1, 0);
        var v131Test = new AppVersion(1, 3, 1, 5);
        var v132 = new AppVersion(1, 3, 2, 0);

        Assert.True(v131.IsNewerThan(v13));
        Assert.False(v131.IsNewerThan(v131));
        Assert.False(v131.IsNewerThan(v131Test));   // test build of 1.3.1 should not prompt downgrade to 1.3.1
        Assert.True(v132.IsNewerThan(v131Test));    // next release IS newer than test build of 1.3.1
    }

    [Fact]
    public async Task Feed_ResolvesSidecarSha256_WhenInlineDigestMissingAndMsiListedFirst()
    {
        var msiBytes = MakeFakeMsi(2048);
        var sha = Sha256Hex(msiBytes);
        var tag = "v1.4.0";
        var asset = "Tsume-1.4.0-x64.msi";

        var json = JsonSerializer.Serialize(new
        {
            tag_name = tag,
            name = "Tsume v1.4.0",
            draft = false,
            prerelease = false,
            html_url = $"https://github.com/biosprite/Tsume/releases/tag/{tag}",
            published_at = "2026-12-01T10:00:00Z",
            assets = new object[]
            {
                new
                {
                    name = asset,
                    browser_download_url = $"{DownloadPrefix}{tag}/{asset}",
                    size = (long)msiBytes.Length,
                },
                new
                {
                    name = asset + ".sha256",
                    browser_download_url = $"{DownloadPrefix}{tag}/{asset}.sha256",
                    size = 90L,
                },
            },
        });

        using var handler = new StubHttpHandler((req, _) =>
        {
            if (req.RequestUri!.AbsoluteUri == AppUpdateFeed.LatestReleaseApiUrl)
                return Task.FromResult(JsonResponse(json, etag: "\"etag-1\""));
            if (req.RequestUri.AbsoluteUri == $"{DownloadPrefix}{tag}/{asset}.sha256")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{sha}  {asset}\n", Encoding.UTF8),
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        using var client = new HttpClient(handler);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-01T12:00:00Z"));

        var result = await AppUpdateFeed.FetchLatestAsync(client, null, clock, CancellationToken.None);

        Assert.False(result.NotModified);
        Assert.NotNull(result.Release);
        Assert.Equal(sha, result.Release!.Sha256);
        Assert.Equal("\"etag-1\"", result.ETag);
    }

    [Fact]
    public void Feed_RejectsUntrustedUrlDraftPrereleaseAndMissingHash()
    {
        var sha = new string('a', 64);

        // Draft
        Assert.Throws<AppUpdateException>(() => AppUpdateFeed.ParseReleaseJson(
            ReleaseJson("v1.4.0", "Tsume-1.4.0-x64.msi", 1024, sha, draft: true)));

        // Prerelease
        Assert.Throws<AppUpdateException>(() => AppUpdateFeed.ParseReleaseJson(
            ReleaseJson("v1.4.0", "Tsume-1.4.0-x64.msi", 1024, sha, prerelease: true)));

        // Evil host
        Assert.Throws<AppUpdateException>(() => AppUpdateFeed.ParseReleaseJson(
            ReleaseJson("v1.4.0", "Tsume-1.4.0-x64.msi", 1024, sha, urlOverride: "https://evil.example/Tsume-1.4.0-x64.msi")));

        // No digest & no sidecar
        Assert.Throws<AppUpdateException>(() => AppUpdateFeed.ParseReleaseJson(
            ReleaseJson("v1.4.0", "Tsume-1.4.0-x64.msi", 1024, null)));
    }

    [Fact]
    public async Task Service_CoalescesConcurrentChecks_EnforcesManualCooldown_AndUsesEtag304()
    {
        var msiBytes = MakeFakeMsi(4096);
        var sha = Sha256Hex(msiBytes);
        var apiCalls = 0;
        var seenIfNoneMatch = new List<string?>();
        var releaseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var handler = new StubHttpHandler(async (req, ct) =>
        {
            var call = Interlocked.Increment(ref apiCalls);
            seenIfNoneMatch.Add(req.Headers.IfNoneMatch.FirstOrDefault()?.ToString());
            if (call == 1)
            {
                await releaseGate.Task.WaitAsync(ct);
                return JsonResponse(ReleaseJson("v1.4.0", "Tsume-1.4.0-x64.msi", msiBytes.Length, sha), etag: "\"v140\"");
            }

            return new HttpResponseMessage(HttpStatusCode.NotModified)
            {
                Headers = { ETag = new EntityTagHeaderValue("\"v140\"") },
            };
        });

        using var client = new HttpClient(handler);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-01T12:00:00Z"));
        var store = new AppUpdateStore(_tempDir);
        using var service = new AppUpdateService(store, new AppVersion(1, 3, 1, 0), client, clock);

        // 10 simultaneous manual checks must coalesce into a single HTTP request.
        var tasks = Enumerable.Range(0, 10).Select(_ => service.CheckAsync(manual: true)).ToArray();
        releaseGate.SetResult();
        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, apiCalls);
        Assert.All(results, s =>
        {
            Assert.Equal(AppUpdatePhase.Available, s.Phase);
            Assert.Equal(new AppVersion(1, 4, 0, 0), s.AvailableRelease?.Version);
        });

        // Another manual check 10 seconds later is absorbed by the 30s cooldown (0 HTTP calls).
        clock.Advance(TimeSpan.FromSeconds(10));
        var cooled = await service.CheckAsync(manual: true);
        Assert.Equal(1, apiCalls);
        Assert.Equal(AppUpdatePhase.Available, cooled.Phase);

        // After 31 seconds total, the next manual check sends If-None-Match and handles 304 Not Modified cleanly.
        clock.Advance(TimeSpan.FromSeconds(25));
        var rechecked = await service.CheckAsync(manual: true);
        Assert.Equal(2, apiCalls);
        Assert.Equal("\"v140\"", seenIfNoneMatch[1]);
        Assert.Equal(AppUpdatePhase.Available, rechecked.Phase);
        Assert.Equal(new AppVersion(1, 4, 0, 0), rechecked.AvailableRelease?.Version);
    }

    [Fact]
    public async Task Service_AutoCheckIntervalPersistsAcrossRestarts()
    {
        var apiCalls = 0;
        var msiBytes = MakeFakeMsi(1024);
        var sha = Sha256Hex(msiBytes);

        using var handler = new StubHttpHandler((_, _) =>
        {
            Interlocked.Increment(ref apiCalls);
            return Task.FromResult(JsonResponse(ReleaseJson("v1.3.1", "Tsume-1.3.1-x64.msi", msiBytes.Length, sha), etag: "\"v131\""));
        });
        using var client = new HttpClient(handler);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-01T12:00:00Z"));
        var store = new AppUpdateStore(_tempDir);

        using (var first = new AppUpdateService(store, new AppVersion(1, 3, 1, 0), client, clock))
        {
            var snap = await first.CheckAsync(manual: false);
            Assert.Equal(AppUpdatePhase.UpToDate, snap.Phase);
            Assert.Equal(1, apiCalls);
        }

        // Simulate restarting Tsume 1 hour later: auto-check must NOT spam GitHub.
        clock.Advance(TimeSpan.FromHours(1));
        using (var second = new AppUpdateService(new AppUpdateStore(_tempDir), new AppVersion(1, 3, 1, 0), client, clock))
        {
            await second.CheckAsync(manual: false);
            Assert.Equal(1, apiCalls);

            // After 6 hours total, auto-check is allowed again.
            clock.Advance(TimeSpan.FromHours(5) + TimeSpan.FromMinutes(1));
            await second.CheckAsync(manual: false);
            Assert.Equal(2, apiCalls);
        }
    }

    [Fact]
    public async Task Service_RespectsGitHubRateLimitWindow()
    {
        var apiCalls = 0;
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-01T12:00:00Z"));

        using var handler = new StubHttpHandler((_, _) =>
        {
            var call = Interlocked.Increment(ref apiCalls);
            if (call == 1)
            {
                var limited = new HttpResponseMessage(HttpStatusCode.Forbidden);
                limited.Headers.Add("X-RateLimit-Remaining", "0");
                limited.Headers.Add("X-RateLimit-Reset", (clock.GetUtcNow() + TimeSpan.FromMinutes(10)).ToUnixTimeSeconds().ToString());
                return Task.FromResult(limited);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var client = new HttpClient(handler);
        using var service = new AppUpdateService(new AppUpdateStore(_tempDir), new AppVersion(1, 3, 1, 0), client, clock);

        var first = await service.CheckAsync(manual: true);
        Assert.Equal(AppUpdateError.RateLimited, first.Error);
        Assert.Equal(1, apiCalls);

        // Retrying 5 minutes later must NOT hit GitHub.
        clock.Advance(TimeSpan.FromMinutes(5));
        var second = await service.CheckAsync(manual: true);
        Assert.Equal(AppUpdateError.RateLimited, second.Error);
        Assert.Equal(1, apiCalls);

        // After the 10-minute reset passes, requests are allowed again.
        clock.Advance(TimeSpan.FromMinutes(6));
        var third = await service.CheckAsync(manual: true);
        Assert.Equal(2, apiCalls);
        Assert.Equal(AppUpdatePhase.UpToDate, third.Phase);
    }

    [Fact]
    public async Task Service_DownloadVerifiesSha256_CoalescesAndDoesNotRaceWithCheck()
    {
        var msiBytes = MakeFakeMsi(16384);
        var sha = Sha256Hex(msiBytes);
        var apiCalls = 0;
        var downloadCalls = 0;
        var downloadGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var handler = new StubHttpHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsoluteUri == AppUpdateFeed.LatestReleaseApiUrl)
            {
                Interlocked.Increment(ref apiCalls);
                return JsonResponse(ReleaseJson("v1.4.0", "Tsume-1.4.0-x64.msi", msiBytes.Length, sha));
            }

            Interlocked.Increment(ref downloadCalls);
            await downloadGate.Task.WaitAsync(ct);
            return BinaryResponse(msiBytes);
        });

        using var client = new HttpClient(handler);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-01T12:00:00Z"));
        using var service = new AppUpdateService(new AppUpdateStore(_tempDir), new AppVersion(1, 3, 1, 0), client, clock);

        await service.CheckAsync(manual: true);
        Assert.Equal(1, apiCalls);

        // Launch multiple concurrent downloads AND a check while downloading.
        var dl1 = service.DownloadAsync();
        var dl2 = service.DownloadAsync();
        clock.Advance(TimeSpan.FromMinutes(10));
        var checkDuringDl = await service.CheckAsync(manual: true);

        Assert.Equal(AppUpdatePhase.Downloading, checkDuringDl.Phase);
        Assert.Equal(1, apiCalls);   // check did not run during download

        downloadGate.SetResult();
        var results = await Task.WhenAll(dl1, dl2);

        Assert.Equal(1, downloadCalls);
        Assert.All(results, s =>
        {
            Assert.Equal(AppUpdatePhase.ReadyToInstall, s.Phase);
            Assert.NotNull(s.ReadyUpdate);
            Assert.True(File.Exists(s.ReadyUpdate!.FilePath));
        });
        Assert.Empty(Directory.GetFiles(_tempDir, "*.part"));
    }

    [Fact]
    public async Task Service_HandlesCorruptAndFailedDownloadsGracefullyAndAllowsRetry()
    {
        var goodMsi = MakeFakeMsi(8192);
        var sha = Sha256Hex(goodMsi);
        var badMsi = MakeFakeMsi(8192, seed: 99);   // valid MSI header, wrong hash
        var attempt = 0;

        using var handler = new StubHttpHandler((req, _) =>
        {
            if (req.RequestUri!.AbsoluteUri == AppUpdateFeed.LatestReleaseApiUrl)
                return Task.FromResult(JsonResponse(ReleaseJson("v1.4.0", "Tsume-1.4.0-x64.msi", goodMsi.Length, sha)));

            attempt++;
            return attempt switch
            {
                1 => Task.FromException<HttpResponseMessage>(new HttpRequestException("Network dropped")),
                2 => Task.FromResult(BinaryResponse(badMsi)),
                3 => Task.FromResult(BinaryResponse(Encoding.UTF8.GetBytes("<html>Not an MSI</html>" + new string(' ', goodMsi.Length - 23)))),
                _ => Task.FromResult(BinaryResponse(goodMsi)),
            };
        });

        using var client = new HttpClient(handler);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-01T12:00:00Z"));
        using var service = new AppUpdateService(new AppUpdateStore(_tempDir), new AppVersion(1, 3, 1, 0), client, clock);

        await service.CheckAsync(manual: true);

        // Attempt 1: network drop -> returns to Available with Offline error, no .part left behind.
        var fail1 = await service.DownloadAsync();
        Assert.Equal(AppUpdatePhase.Available, fail1.Phase);
        Assert.Equal(AppUpdateError.Offline, fail1.Error);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.part"));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.msi"));

        // Attempt 2: SHA-256 mismatch -> returns to Available with VerificationFailed, no .part or .msi left behind.
        var fail2 = await service.DownloadAsync();
        Assert.Equal(AppUpdatePhase.Available, fail2.Phase);
        Assert.Equal(AppUpdateError.VerificationFailed, fail2.Error);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.part"));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.msi"));

        // Attempt 3: non-MSI payload -> rejected immediately with VerificationFailed.
        var fail3 = await service.DownloadAsync();
        Assert.Equal(AppUpdatePhase.Available, fail3.Phase);
        Assert.Equal(AppUpdateError.VerificationFailed, fail3.Error);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.part"));

        // Attempt 4: clean retry succeeds!
        var ok = await service.DownloadAsync();
        Assert.Equal(AppUpdatePhase.ReadyToInstall, ok.Phase);
        Assert.Null(ok.Error);
        Assert.True(File.Exists(ok.ReadyUpdate!.FilePath));
    }

    [Fact]
    public async Task Service_CancelDownload_DeletesPartFileAndRestoresAvailable()
    {
        var msiBytes = MakeFakeMsi(4096);
        var sha = Sha256Hex(msiBytes);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var handler = new StubHttpHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsoluteUri == AppUpdateFeed.LatestReleaseApiUrl)
                return JsonResponse(ReleaseJson("v1.4.0", "Tsume-1.4.0-x64.msi", msiBytes.Length, sha));

            started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return BinaryResponse(msiBytes);
        });

        using var client = new HttpClient(handler);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-01T12:00:00Z"));
        using var service = new AppUpdateService(new AppUpdateStore(_tempDir), new AppVersion(1, 3, 1, 0), client, clock);

        await service.CheckAsync(manual: true);

        var dlTask = service.DownloadAsync();
        await started.Task;
        service.CancelActive();
        var cancelled = await dlTask;

        Assert.Equal(AppUpdatePhase.Available, cancelled.Phase);
        Assert.True(cancelled.WasCancelled);
        Assert.Null(cancelled.Error);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.part"));
    }

    [Fact]
    public async Task Service_Install_ReverifiesBeforeLaunch_CoalescesDoubleClick_AndHandlesUacCancel()
    {
        var msiBytes = MakeFakeMsi(4096);
        var sha = Sha256Hex(msiBytes);
        var launchCount = 0;
        var launchGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var handler = new StubHttpHandler((req, _) =>
        {
            if (req.RequestUri!.AbsoluteUri == AppUpdateFeed.LatestReleaseApiUrl)
                return Task.FromResult(JsonResponse(ReleaseJson("v1.4.0", "Tsume-1.4.0-x64.msi", msiBytes.Length, sha)));
            return Task.FromResult(BinaryResponse(msiBytes));
        });

        using var client = new HttpClient(handler);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-01T12:00:00Z"));
        using var service = new AppUpdateService(
            new AppUpdateStore(_tempDir),
            new AppVersion(1, 3, 1, 0),
            client,
            clock,
            installLauncher: async (_, ct) =>
            {
                Interlocked.Increment(ref launchCount);
                await launchGate.Task.WaitAsync(ct);
                return new InstallOutcome(InstallOutcomeKind.Cancelled);
            });

        await service.CheckAsync(manual: true);
        var ready = await service.DownloadAsync();
        Assert.Equal(AppUpdatePhase.ReadyToInstall, ready.Phase);

        // Two simultaneous Install clicks must invoke launcher only once; UAC cancel keeps MSI ready.
        var i1 = service.InstallAsync();
        var i2 = service.InstallAsync();
        launchGate.SetResult();
        var outcomes = await Task.WhenAll(i1, i2);

        Assert.Equal(1, launchCount);
        Assert.All(outcomes, s =>
        {
            Assert.Equal(AppUpdatePhase.ReadyToInstall, s.Phase);
            Assert.True(s.WasCancelled);
        });

        // Tamper with the staged MSI on disk: Install must detect corruption and refuse to launch.
        var tampered = File.ReadAllBytes(ready.ReadyUpdate!.FilePath);
        tampered[^1] ^= 0xFF;
        File.WriteAllBytes(ready.ReadyUpdate.FilePath, tampered);

        var afterTamper = await service.InstallAsync();
        Assert.Equal(1, launchCount);   // NOT launched!
        Assert.Equal(AppUpdatePhase.Available, afterTamper.Phase);
        Assert.Equal(AppUpdateError.VerificationFailed, afterTamper.Error);
    }

    [Fact]
    public void Store_Cleanup_RemovesStalePartsAndObsoleteMsisAfterUpgrade()
    {
        var store = new AppUpdateStore(_tempDir);
        var oldMsi = Path.Combine(_tempDir, "Tsume-1.3.0-x64.msi");
        var stalePart = Path.Combine(_tempDir, "Tsume-1.4.0-x64.msi.deadbeef.part");
        File.WriteAllBytes(oldMsi, MakeFakeMsi(512));
        File.WriteAllBytes(stalePart, [1, 2, 3]);

        store.Cleanup(new AppVersion(1, 3, 1, 0));

        Assert.False(File.Exists(oldMsi));
        Assert.False(File.Exists(stalePart));
    }

    private static byte[] MakeFakeMsi(int size, byte seed = 42)
    {
        var data = new byte[size];
        Buffer.BlockCopy(AppUpdateStore.MsiMagicHeader, 0, data, 0, AppUpdateStore.MsiMagicHeader.Length);
        for (var i = AppUpdateStore.MsiMagicHeader.Length; i < size; i++)
            data[i] = unchecked((byte)(seed + i * 31));
        return data;
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string ReleaseJson(
        string tag,
        string assetName,
        long size,
        string? sha256,
        bool draft = false,
        bool prerelease = false,
        string? urlOverride = null) =>
        JsonSerializer.Serialize(new
        {
            tag_name = tag,
            name = $"Tsume {tag}",
            draft,
            prerelease,
            html_url = $"https://github.com/biosprite/Tsume/releases/tag/{tag}",
            published_at = "2026-12-01T10:00:00Z",
            assets = new object[]
            {
                new
                {
                    name = assetName,
                    browser_download_url = urlOverride ?? $"{DownloadPrefix}{tag}/{assetName}",
                    size,
                    digest = sha256 is null ? null : $"sha256:{sha256}",
                },
            },
        });

    private static HttpResponseMessage JsonResponse(string json, string? etag = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (etag is not null) response.Headers.ETag = new EntityTagHeaderValue(etag);
        return response;
    }

    private static HttpResponseMessage BinaryResponse(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentLength = bytes.Length;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }

    private sealed class FakeClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
    }
}
