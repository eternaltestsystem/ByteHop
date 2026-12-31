using System;
using ByteHop.Core.Updates;
using Xunit;

namespace ByteHop.Core.Tests.Updates;

public class GitHubReleaseTests
{
    private const string Download = "https://github.com/eternaltestsystem/ByteHop/releases/download/v1.2.0/ByteHop.apk";

    private static string Release(string tag = "v1.2.0", string name = "ByteHop.apk", string url = Download,
        long size = 80_000_000, bool draft = false, bool prerelease = false) =>
        $$"""
          {
            "tag_name": "{{tag}}", "draft": {{(draft ? "true" : "false")}}, "prerelease": {{(prerelease ? "true" : "false")}},
            "assets": [
              { "name": "ByteHop.Desktop-win-x64-Setup.exe", "size": 50000000,
                "browser_download_url": "https://github.com/eternaltestsystem/ByteHop/releases/download/v1.2.0/ByteHop.Desktop-win-x64-Setup.exe" },
              { "name": "{{name}}", "size": {{size}}, "browser_download_url": "{{url}}" }
            ]
          }
          """;

    [Fact]
    public void The_newest_release_names_version_and_file()
    {
        var release = GitHubRelease.Parse(Release(), "ByteHop.apk");

        Assert.NotNull(release);
        Assert.Equal(new Version(1, 2, 0), release.Version);
        Assert.Equal(new Uri(Download), release.DownloadUrl);
        Assert.Equal(80_000_000, release.Size);
    }

    [Theory]
    [InlineData("https://evil.example/eternaltestsystem/ByteHop/releases/download/v1.2.0/ByteHop.apk")]
    [InlineData("http://github.com/eternaltestsystem/ByteHop/releases/download/v1.2.0/ByteHop.apk")]
    [InlineData("https://github.com/someone/ByteHop/releases/download/v1.2.0/ByteHop.apk")]
    [InlineData("https://github.com:8443/eternaltestsystem/ByteHop/releases/download/v1.2.0/ByteHop.apk")]
    [InlineData("https://user@github.com/eternaltestsystem/ByteHop/releases/download/v1.2.0/ByteHop.apk")]
    [InlineData("https://github.com/eternaltestsystem/ByteHop/archive/ByteHop.apk")]
    public void A_file_from_anywhere_else_is_not_downloaded(string url)
    {
        Assert.Null(GitHubRelease.Parse(Release(url: url), "ByteHop.apk"));
    }

    [Fact]
    public void Drafts_pre_releases_odd_tags_and_missing_or_huge_files_are_ignored()
    {
        Assert.Null(GitHubRelease.Parse(Release(draft: true), "ByteHop.apk"));
        Assert.Null(GitHubRelease.Parse(Release(prerelease: true), "ByteHop.apk"));
        Assert.Null(GitHubRelease.Parse(Release(tag: "nightly"), "ByteHop.apk"));
        Assert.Null(GitHubRelease.Parse(Release(tag: "v1.2.0-beta"), "ByteHop.apk"));
        Assert.Null(GitHubRelease.Parse(Release(name: "Other.apk"), "ByteHop.apk"));
        Assert.Null(GitHubRelease.Parse(Release(size: 0), "ByteHop.apk"));
        Assert.Null(GitHubRelease.Parse(Release(size: GitHubRelease.MaxSize + 1), "ByteHop.apk"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"tag_name\": 5}")]
    [InlineData("{\"tag_name\": \"v1.2.0\", \"assets\": {}}")]
    [InlineData("{\"tag_name\": \"v1.2.0\", \"assets\": [1, null, {\"name\": 3}]}")]
    public void A_broken_answer_is_no_release(string json)
    {
        Assert.Null(GitHubRelease.Parse(json, "ByteHop.apk"));
    }

    [Theory]
    [InlineData("1.0", false)] // build from the development environment
    [InlineData("1.0.0", false)]
    [InlineData("1.2.0", false)]
    [InlineData("1.3.0", false)]
    [InlineData("0.9.0", true)]
    [InlineData("1.1.9", true)]
    [InlineData(null, true)]
    [InlineData("unknown", true)]
    public void Only_a_higher_version_counts_as_newer(string? installed, bool newer)
    {
        var found = installed is "1.0" or "1.0.0" ? new Version(1, 0, 0) : new Version(1, 2, 0);
        Assert.Equal(newer, GitHubRelease.IsNewer(found, installed));
    }
}
