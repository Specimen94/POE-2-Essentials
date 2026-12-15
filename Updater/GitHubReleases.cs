using System.Net;
using System.Text.RegularExpressions;

namespace PoE2Modpack.Updater;

public sealed record ReleaseAsset(string Name, string Url, string? Sha256);
public sealed record LatestRelease(string Repo, string Tag, string PageUrl, IReadOnlyList<ReleaseAsset> Assets);

/// <summary>Finds the latest release of a GitHub project and its files, from the public release pages. The GitHub API is not used: without
/// a login it allows only 60 requests an hour per address, which people behind a shared connection would soon hit.</summary>
public static class GitHubReleases
{
    private static readonly Regex RepoRx = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,99}/[A-Za-z0-9._-]{1,100}$", RegexOptions.Compiled);
    private static readonly Regex TagRx = new(@"^[A-Za-z0-9][A-Za-z0-9._+-]{0,63}$", RegexOptions.Compiled);
    private static readonly Regex AssetNameRx = new(@"^[A-Za-z0-9][A-Za-z0-9._+() -]{0,149}$", RegexOptions.Compiled);
    private static readonly Regex Sha256Rx = new(@"sha256:([0-9a-fA-F]{64})", RegexOptions.Compiled);

    public static bool IsValidRepo(string? repo) => repo is not null && RepoRx.IsMatch(repo);

    /// <summary>The tag in the address /owner/repo/releases/tag/TAG that /releases/latest redirects to, or null if it is not that.</summary>
    public static string? TagFromLocation(Uri? location, string repo)
    {
        if (location is null || location.Host != "github.com") return null;
        var prefix = $"/{repo}/releases/tag/";
        if (!location.AbsolutePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var tag = Uri.UnescapeDataString(location.AbsolutePath[prefix.Length..]);
        return TagRx.IsMatch(tag) ? tag : null;
    }

    /// <summary>The downloadable files of a release page ("expanded assets") with the SHA-256 GitHub shows for each. The download address is
    /// rebuilt from the repo, tag and file name, not taken from the page.</summary>
    public static IReadOnlyList<ReleaseAsset> ParseAssets(string html, string repo, string tag)
    {
        var link = new Regex($@"href=""/{Regex.Escape(repo)}/releases/download/{Regex.Escape(tag)}/([^""]+)""", RegexOptions.IgnoreCase);
        var matches = link.Matches(html).Cast<Match>().ToList();
        var result = new List<ReleaseAsset>();
        for (int i = 0; i < matches.Count; i++)
        {
            var name = WebUtility.HtmlDecode(Uri.UnescapeDataString(WebUtility.HtmlDecode(matches[i].Groups[1].Value)));
            if (!AssetNameRx.IsMatch(name) || result.Any(a => a.Name == name)) continue;
            int start = matches[i].Index + matches[i].Length;
            int end = i + 1 < matches.Count ? matches[i + 1].Index : html.Length;
            var sha = Sha256Rx.Match(html, start, Math.Max(0, end - start));
            result.Add(new ReleaseAsset(name, $"https://github.com/{repo}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(name)}", sha.Success ? sha.Groups[1].Value.ToLowerInvariant() : null));
        }
        return result;
    }

    public static async Task<LatestRelease?> GetLatestAsync(SafeDownloader http, string repo, CancellationToken ct)
    {
        if (!IsValidRepo(repo)) throw new ArgumentException("Not a valid GitHub repository name (expected owner/name).", nameof(repo));
        var loc = await http.GetRedirectTargetAsync(new Uri($"https://github.com/{repo}/releases/latest"), ct).ConfigureAwait(false);
        var tag = TagFromLocation(loc, repo);
        if (tag is null) return null;                                    // no releases yet
        var html = await http.GetStringAsync(new Uri($"https://github.com/{repo}/releases/expanded_assets/{Uri.EscapeDataString(tag)}"), 2_000_000, ct).ConfigureAwait(false);
        return new LatestRelease(repo, tag, $"https://github.com/{repo}/releases/tag/{Uri.EscapeDataString(tag)}", ParseAssets(html, repo, tag));
    }

    /// <summary>Reads "v1.2.3", "1.2.3-beta" or "release-1.2" as a version. Only the first run of numbers separated by dots counts.</summary>
    public static bool TryParseVersion(string? text, out Version version)
    {
        version = new Version(0, 0);
        if (text is null) return false;
        var m = Regex.Match(text, @"(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:\.(\d+))?");
        if (!m.Success) return false;
        int Part(int g) => m.Groups[g].Success && int.TryParse(m.Groups[g].Value, out var v) ? v : 0;
        version = new Version(Part(1), Part(2), Part(3), Part(4));
        return true;
    }

    /// <summary>Reads a SHA256SUMS.txt ("&lt;64 hex digits&gt;  &lt;file name&gt;" per line, as written by sha256sum or the release workflow).
    /// Lines that are not in that shape are ignored. Names are compared case-insensitively.</summary>
    public static Dictionary<string, string> ParseChecksums(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split('\n'))
        {
            var m = Regex.Match(raw.Trim(), @"^([0-9a-fA-F]{64})\s+\*?(\S.*)$");
            if (m.Success) map[m.Groups[2].Value.Trim()] = m.Groups[1].Value.ToLowerInvariant();
        }
        return map;
    }

    public static bool IsNewer(string latestTag, string currentVersion) =>
        TryParseVersion(latestTag, out var latest) && TryParseVersion(currentVersion, out var current) && latest > current;
}
