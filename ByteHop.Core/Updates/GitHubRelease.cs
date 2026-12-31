using System;
using System.Text.Json;

namespace ByteHop.Core.Updates;

/// <summary>A published release of ByteHop with the file to download for this platform.</summary>
/// <param name="Version">For example 1.2.0.</param>
/// <param name="DownloadUrl">Always a release file of <see cref="GitHubRelease.Repository"/>.</param>
/// <param name="Size">In bytes, as GitHub states it.</param>
public sealed record GitHubRelease(Version Version, Uri DownloadUrl, long Size)
{
    /// <summary>The public repository the releases come from.</summary>
    public const string Repository = "eternaltestsystem/ByteHop";

    /// <summary>Where GitHub answers with the newest release that is neither a draft nor a pre-release.</summary>
    public static readonly Uri LatestUrl = new($"https://api.github.com/repos/{Repository}/releases/latest");

    /// <summary>Larger downloads are refused: the APK is far below that.</summary>
    public const long MaxSize = 512L * 1024 * 1024;

    /// <summary>
    /// Reads the answer of <see cref="LatestUrl"/>. Null when it is not a usable release: no version in the
    /// tag, a draft or pre-release, no file named <paramref name="assetName"/>, or a file that would come from
    /// somewhere else than the releases of the repository.
    /// </summary>
    public static GitHubRelease? Parse(string json, string assetName)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || IsTrue(root, "draft") || IsTrue(root, "prerelease")
                || !root.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String
                || TryParseVersion(tag.GetString()) is not { } version
                || !root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object
                    || !asset.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String
                    || name.GetString() != assetName
                    || !asset.TryGetProperty("browser_download_url", out var url) || url.ValueKind != JsonValueKind.String
                    || !Uri.TryCreate(url.GetString(), UriKind.Absolute, out var uri) || !IsReleaseFile(uri))
                {
                    continue;
                }

                var size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var bytes) ? bytes : 0;
                return size is > 0 and <= MaxSize ? new GitHubRelease(version, uri, size) : null;
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// "v1.2.0", "1.2.0" and "1.2" become 1.2.0; missing parts count as 0, so the "1.0" of a build from the
    /// development environment is the same as release 1.0.0 and not older.
    /// </summary>
    public static Version? TryParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var trimmed = text.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        if (!Version.TryParse(trimmed, out var v) || trimmed.Contains('-') || trimmed.Contains('+'))
        {
            return null;
        }

        return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
    }

    /// <summary>Whether <paramref name="found"/> is newer than the installed <paramref name="current"/>.</summary>
    public static bool IsNewer(Version found, string? current) =>
        TryParseVersion(current) is not { } installed || found > installed;

    /// <summary>Only https downloads from the releases of the repository on github.com.</summary>
    private static bool IsReleaseFile(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        && uri.IsDefaultPort
        && string.IsNullOrEmpty(uri.UserInfo)
        && uri.AbsolutePath.StartsWith($"/{Repository}/releases/download/", StringComparison.Ordinal);

    private static bool IsTrue(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;
}
