using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tsume.Upscaling.Nightly;

/// <summary>
/// Asks GitHub for the newest nightly build of OptiScaler that actually contains updates.
/// Only the nightly channel is read: FSR 4's INT8 networks on Intel Arc are not in the numbered releases.
/// </summary>
public static partial class NightlyFeed
{
    private const string Releases = "https://api.github.com/repos/optiscaler/OptiScaler-nightly/releases?per_page=30";

    /// <summary>The only URL prefix a download is accepted from, whatever the release list says.</summary>
    private const string Downloads = "https://github.com/optiscaler/OptiScaler-nightly/releases/download/";

    public static async Task<NightlyBuild> NewestAsync(CancellationToken cancel = default)
    {
        var list = await RemoteStore.GetStringAsync(Releases, cancel).ConfigureAwait(false);
        return ParseNewest(list);
    }

    /// <summary>
    /// Selects the newest verified nightly that introduced changes, skipping rebuilds that have no updates
    /// since the preceding nightly (same source commit or "No changes..." release notes).
    /// </summary>
    internal static NightlyBuild ParseNewest(string releasesJson)
    {
        var candidates = new List<Candidate>();

        try
        {
            using var releases = JsonDocument.Parse(releasesJson);

            // Newest first. Collect every non-draft release that carries a build Tsume can verify.
            foreach (var release in releases.RootElement.EnumerateArray())
            {
                if (release.TryGetProperty("draft", out var draft) && draft.GetBoolean()) continue;

                var tag = release.GetProperty("tag_name").GetString();
                if (string.IsNullOrWhiteSpace(tag)) continue;

                var body = release.TryGetProperty("body", out var bodyProp) && bodyProp.ValueKind == JsonValueKind.String
                    ? bodyProp.GetString() ?? ""
                    : "";

                foreach (var asset in release.GetProperty("assets").EnumerateArray())
                {
                    if (!RemoteStore.TryReadVerifiedAsset(
                            asset,
                            Downloads,
                            name => name.StartsWith("OptiScaler", StringComparison.OrdinalIgnoreCase)
                                 && name.EndsWith(".7z", StringComparison.OrdinalIgnoreCase),
                            out var name, out var url, out var size, out var sha256))
                    {
                        continue;
                    }

                    var build = new NightlyBuild(tag, name, url, size, sha256);
                    candidates.Add(new Candidate(build, ReadCommit(body, build), HasNoChanges(body)));
                    break;
                }
            }
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new UpscalingException(Trouble.NoBuildPublished, error.Message, error);
        }

        if (candidates.Count == 0) throw new UpscalingException(Trouble.NoBuildPublished);

        // Walk back past consecutive no-update rebuilds to the build that originally introduced the current commit.
        // When both candidates carry a source commit SHA, trust the commit comparison so a failed intermediate
        // build (missing asset) cannot cause a newer commit to be skipped.
        var best = candidates[0];
        for (var i = 1; i < candidates.Count; i++)
        {
            var older = candidates[i];
            var skip = best.Commit.Length > 0 && older.Commit.Length > 0
                ? NightlyBuild.SameCommit(best.Commit, older.Commit)
                : best.HasNoChanges;

            if (!skip) break;
            best = older;
        }

        return best.Build;
    }

    private static string ReadCommit(string body, NightlyBuild build) =>
        LastSha().Match(body) is { Success: true } found
            ? found.Groups[1].Value.ToLowerInvariant()
            : build.Commit;

    private static bool HasNoChanges(string body) =>
        NoChangesHeader().IsMatch(body.TrimStart('\uFEFF', ' ', '\t', '\r', '\n'));

    [GeneratedRegex(@"<!--\s*last-sha:\s*([0-9a-fA-F]{7,40})\s*-->", RegexOptions.IgnoreCase)]
    private static partial Regex LastSha();

    [GeneratedRegex(@"^No\s+changes(?:\b|$)", RegexOptions.IgnoreCase)]
    private static partial Regex NoChangesHeader();

    private readonly record struct Candidate(NightlyBuild Build, string Commit, bool HasNoChanges);
}
