using System.Text.Json;
using Tsume.Upscaling;
using Tsume.Upscaling.Nightly;

namespace Tsume.Tests;

public sealed class NightlyFeedTests
{
    private const string DownloadPrefix = "https://github.com/optiscaler/OptiScaler-nightly/releases/download/";

    [Fact]
    public void ParseNewest_PicksNewestWhenItHasUpdates()
    {
        var json = ReleasesJson(
            Release("nightly-20261128", "OptiScaler_v10.0.0-pre1_20261128_5685a918.7z",
                "\uFEFF### Changes Since the Last Nightly\n\n- [5685a918] Clamp color inf values\n\n<!-- last-sha: 5685a918a1e404d4146d9492725db5500050af57 -->"),
            Release("nightly-20261127", "OptiScaler_v10.0.0-pre1_20261127_a1e0e193.7z",
                "\uFEFFNo changes since the last nightly.\n\n<!-- last-sha: a1e0e19335c1da2366d12ee2fdb9276daec7d080 -->"),
            Release("nightly-20261125", "OptiScaler_v10.0.0-pre1_20261125_a1e0e193.7z",
                "\uFEFF### Changes Since the Last Nightly\n\n- [a1e0e193] Fix VK dll\n\n<!-- last-sha: a1e0e19335c1da2366d12ee2fdb9276daec7d080 -->"));

        var picked = NightlyFeed.ParseNewest(json);

        Assert.Equal("nightly-20261128", picked.Tag);
        Assert.Equal("5685a918", picked.Commit);
    }

    [Fact]
    public void ParseNewest_SkipsConsecutiveNoChangeNightliesWithSameCommit()
    {
        var json = ReleasesJson(
            Release("nightly-20261127", "OptiScaler_v10.0.0-pre1_20261127_a1e0e193.7z",
                "\uFEFFNo changes since the last nightly.\n\n<!-- last-sha: a1e0e19335c1da2366d12ee2fdb9276daec7d080 -->"),
            Release("nightly-20261126", "OptiScaler_v10.0.0-pre1_20261126_a1e0e193.7z",
                "\uFEFFNo changes since the last nightly.\n\n<!-- last-sha: a1e0e19335c1da2366d12ee2fdb9276daec7d080 -->"),
            Release("nightly-20261125", "OptiScaler_v10.0.0-pre1_20261125_a1e0e193.7z",
                "\uFEFF### Changes Since the Last Nightly\n\n- [a1e0e193] Fix VK dll\n\n<!-- last-sha: a1e0e19335c1da2366d12ee2fdb9276daec7d080 -->"),
            Release("nightly-20261124", "OptiScaler_v10.0.0-pre1_20261124_14f8e39a.7z",
                "\uFEFF### Changes Since the Last Nightly\n\n- [14f8e39a] Fix XeLL\n\n<!-- last-sha: 14f8e39ad706a0bac865744a0a7174718d42b7e4 -->"));

        var picked = NightlyFeed.ParseNewest(json);

        Assert.Equal("nightly-20261125", picked.Tag);
        Assert.Equal("a1e0e193", picked.Commit);
    }

    [Fact]
    public void ParseNewest_SkipsLegacyNoChangeNightliesWithoutCommitSha()
    {
        var json = ReleasesJson(
            Release("nightly-20261103", "OptiScaler_v10.0.0-pre1_20261103.7z", "\uFEFFNo changes in the last 24 hours."),
            Release("nightly-20261102", "OptiScaler_v10.0.0-pre1_20261102.7z", "\uFEFFNo changes in the last 24 hours."),
            Release("nightly-20261101", "OptiScaler_v10.0.0-pre1_20261101.7z", "\uFEFF### Changes in the Last 24 Hours\n\n- Fix"),
            Release("nightly-20261031", "OptiScaler_v10.0.0-pre1_20261031.7z", "\uFEFFNo changes in the last 24 hours."));

        var picked = NightlyFeed.ParseNewest(json);

        Assert.Equal("nightly-20261101", picked.Tag);
        Assert.Equal("", picked.Commit);
    }

    [Fact]
    public void ParseNewest_KeepsNoChangeNightlyWhenEarlierBuildWithNewCommitHadNoAsset()
    {
        var json = ReleasesJson(
            Release("nightly-20261127", "OptiScaler_v10.0.0-pre1_20261127_a1e0e193.7z",
                "\uFEFFNo changes since the last nightly.\n\n<!-- last-sha: a1e0e19335c1da2366d12ee2fdb9276daec7d080 -->"),
            ReleaseWithoutAssets("nightly-20261126",
                "\uFEFF### Changes Since the Last Nightly\n\n- [a1e0e193] Fix\n\n<!-- last-sha: a1e0e19335c1da2366d12ee2fdb9276daec7d080 -->"),
            Release("nightly-20261125", "OptiScaler_v10.0.0-pre1_20261125_14f8e39a.7z",
                "\uFEFF### Changes Since the Last Nightly\n\n- [14f8e39a] Earlier\n\n<!-- last-sha: 14f8e39ad706a0bac865744a0a7174718d42b7e4 -->"));

        var picked = NightlyFeed.ParseNewest(json);

        Assert.Equal("nightly-20261127", picked.Tag);
    }

    [Fact]
    public void ParseNewest_IgnoresDraftsAndUnverifiedAssets()
    {
        var json = ReleasesJson(
            Release("nightly-20261128", "OptiScaler_v10.0.0-pre1_20261128_5685a918.7z",
                "### Changes Since the Last Nightly", draft: true),
            Release("nightly-20261127", "OptiScaler_v10.0.0-pre1_20261127_a1e0e193.7z",
                "### Changes Since the Last Nightly", includeDigest: false),
            Release("nightly-20261126", "OptiScaler_v10.0.0-pre1_20261126_a1e0e193.7z",
                "No changes since the last nightly.\n\n<!-- last-sha: a1e0e19335c1da2366d12ee2fdb9276daec7d080 -->"),
            Release("nightly-20261125", "OptiScaler_v10.0.0-pre1_20261125_a1e0e193.7z",
                "### Changes Since the Last Nightly\n\n<!-- last-sha: a1e0e19335c1da2366d12ee2fdb9276daec7d080 -->"));

        var picked = NightlyFeed.ParseNewest(json);

        Assert.Equal("nightly-20261125", picked.Tag);
    }

    [Fact]
    public void ParseNewest_FallsBackInsteadOfThrowingWhenAllReleasesHaveNoChanges()
    {
        var json = ReleasesJson(
            Release("nightly-20261127", "OptiScaler_v10.0.0-pre1_20261127_a1e0e193.7z",
                "No changes since the last nightly.\n\n<!-- last-sha: a1e0e19335c1da2366d12ee2fdb9276daec7d080 -->"),
            Release("nightly-20261126", "OptiScaler_v10.0.0-pre1_20261126_a1e0e193.7z",
                "No changes since the last nightly.\n\n<!-- last-sha: a1e0e19335c1da2366d12ee2fdb9276daec7d080 -->"));

        var picked = NightlyFeed.ParseNewest(json);

        Assert.Equal("nightly-20261126", picked.Tag);
    }

    [Fact]
    public void ParseNewest_DoesNotSkipEmptyOrNullBodyWithoutCommitSha()
    {
        var json = ReleasesJson(
            Release("nightly-20261128", "OptiScaler_v10.0.0-pre1_20261128.7z", null),
            Release("nightly-20261127", "OptiScaler_v10.0.0-pre1_20261127.7z", "### Changes"));

        var picked = NightlyFeed.ParseNewest(json);

        Assert.Equal("nightly-20261128", picked.Tag);
    }

    [Fact]
    public void ParseNewest_ThrowsNoBuildPublishedWhenNoVerifiedAssetsExist()
    {
        var json = ReleasesJson(ReleaseWithoutAssets("nightly-20261128", "### Changes"));

        var error = Assert.Throws<UpscalingException>(() => NightlyFeed.ParseNewest(json));

        Assert.Equal(Trouble.NoBuildPublished, error.Trouble);
    }

    [Theory]
    [InlineData("OptiScaler_v10.0.0-pre1_20261128_5685a918.7z", "5685a918")]
    [InlineData("OptiScaler_v10.0.0-pre1_20261128_A1E0E193.7z", "a1e0e193")]
    [InlineData("OptiScaler_v10.0.0-pre1_20261116.7z", "")]
    public void NightlyBuild_Commit_ParsesTrailingCommitHash(string assetName, string expectedCommit)
    {
        var build = Build("nightly-20261128", assetName);
        Assert.Equal(expectedCommit, build.Commit);
    }

    [Fact]
    public void NightlyBuild_IsUpToDateWith_HandlesSameTagSameCommitAndNewerDownloadedBuild()
    {
        var nov24 = Build("nightly-20261124", "OptiScaler_v10.0.0-pre1_20261124_14f8e39a.7z");
        var nov25 = Build("nightly-20261125", "OptiScaler_v10.0.0-pre1_20261125_a1e0e193.7z");
        var nov27SameCommit = Build("nightly-20261127", "OptiScaler_v10.0.0-pre1_20261127_a1e0e193.7z");
        var nov28 = Build("nightly-20261128", "OptiScaler_v10.0.0-pre1_20261128_5685a918.7z");
        var nov28Hotfix = Build("nightly-20261128-2", "OptiScaler_v10.0.0-pre1_20261128_deadbeef.7z");

        Assert.True(nov25.IsUpToDateWith(nov25));
        Assert.True(nov27SameCommit.IsUpToDateWith(nov25));
        Assert.True(nov25.IsUpToDateWith(nov27SameCommit));
        Assert.False(nov24.IsUpToDateWith(nov25));
        Assert.False(nov27SameCommit.IsUpToDateWith(nov28));
        Assert.False(nov28.IsUpToDateWith(nov28Hotfix));

        // Legacy builds without commit hashes in the filename: a previously downloaded no-change build
        // should not offer to downgrade back to the earlier build that introduced the changes.
        var legacyNov01 = Build("nightly-20261101", "OptiScaler_v10.0.0-pre1_20261101.7z");
        var legacyNov03 = Build("nightly-20261103", "OptiScaler_v10.0.0-pre1_20261103.7z");
        Assert.True(legacyNov03.IsUpToDateWith(legacyNov01));
        Assert.False(legacyNov01.IsUpToDateWith(legacyNov03));
    }

    private static NightlyBuild Build(string tag, string assetName) =>
        new(tag, assetName, $"{DownloadPrefix}{tag}/{assetName}", 72_000_000, new string('a', 64));

    private static string ReleasesJson(params object[] releases) => JsonSerializer.Serialize(releases);

    private static object Release(
        string tag,
        string assetName,
        string? body,
        bool draft = false,
        bool includeDigest = true) => new
    {
        tag_name = tag,
        draft,
        body,
        assets = new object[]
        {
            new
            {
                name = assetName,
                browser_download_url = $"{DownloadPrefix}{tag}/{assetName}",
                size = 72_000_000L,
                digest = includeDigest ? "sha256:" + new string('a', 64) : null,
            },
        },
    };

    private static object ReleaseWithoutAssets(string tag, string? body) => new
    {
        tag_name = tag,
        draft = false,
        body,
        assets = Array.Empty<object>(),
    };
}
