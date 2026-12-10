using System.Net.Http;
using System.Net;
using System.Security.Cryptography;

namespace PoE2Modpack.Updater;

public sealed record DownloadProgress(long Done, long Total);

/// <summary>Every download the app makes of programs or data goes through here: https only, from a short list of hosts, with every redirect
/// checked (a release download redirects to GitHub's storage host), a size limit, and a required SHA-256 check for files.
/// The HttpClient given must not follow redirects by itself (see <see cref="CreateClient"/>).</summary>
public sealed class SafeDownloader
{
    public static readonly string[] GitHubHosts =
    {
        "github.com", "raw.githubusercontent.com", "objects.githubusercontent.com",
        "release-assets.githubusercontent.com", "github-releases.githubusercontent.com"
    };

    private readonly HttpClient _http;
    private readonly HashSet<string> _hosts;
    private const int MaxRedirects = 5;

    public SafeDownloader(HttpClient http, IEnumerable<string>? allowedHosts = null)
    {
        _http = http;
        _hosts = new HashSet<string>(allowedHosts ?? GitHubHosts, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>An HttpClient suitable for this class: no automatic redirects, a descriptive User-Agent and a timeout.</summary>
    public static HttpClient CreateClient(string userAgent) =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(20) })
        {
            Timeout = TimeSpan.FromMinutes(30),
            DefaultRequestHeaders = { { "User-Agent", userAgent } }
        };

    private void CheckUrl(Uri url)
    {
        if (url.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException("Refusing a download that is not https.");
        if (url.UserInfo.Length > 0 || !_hosts.Contains(url.Host)) throw new InvalidOperationException($"Refusing a download from \"{url.Host}\", which is not on the list of allowed hosts.");
    }

    /// <summary>GET that follows redirects itself, checking each hop. The caller disposes the response.</summary>
    public async Task<HttpResponseMessage> GetAsync(Uri url, CancellationToken ct, HttpCompletionOption option = HttpCompletionOption.ResponseHeadersRead)
    {
        for (int hop = 0; ; hop++)
        {
            CheckUrl(url);
            var resp = await _http.GetAsync(url, option, ct).ConfigureAwait(false);
            if (resp.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                var next = resp.Headers.Location;
                resp.Dispose();
                if (next is null || hop >= MaxRedirects) throw new InvalidOperationException("Too many or invalid redirects.");
                url = next.IsAbsoluteUri ? next : new Uri(url, next);
                continue;
            }
            return resp;
        }
    }

    /// <summary>Where a URL redirects to (one hop, not followed), or null if it does not redirect. Used to learn a release's tag.</summary>
    public async Task<Uri?> GetRedirectTargetAsync(Uri url, CancellationToken ct)
    {
        CheckUrl(url);
        using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if ((int)resp.StatusCode is >= 300 and < 400 && resp.Headers.Location is { } loc) return loc.IsAbsoluteUri ? loc : new Uri(url, loc);
        return null;
    }

    public async Task<string> GetStringAsync(Uri url, long maxBytes, CancellationToken ct)
    {
        using var resp = await GetAsync(url, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        if (resp.Content.Headers.ContentLength is { } len && len > maxBytes) throw new InvalidDataException("The response is larger than allowed.");
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buf = new byte[32 * 1024]; int n;
        while ((n = await stream.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            ms.Write(buf, 0, n);
            if (ms.Length > maxBytes) throw new InvalidDataException("The response is larger than allowed.");
        }
        return System.Text.Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    /// <summary>Downloads a file and keeps it only if its SHA-256 equals <paramref name="expectedSha256"/>. A file that is too large or
    /// does not match is deleted. The expected hash is required: an unverified program download is not offered.</summary>
    public async Task DownloadFileAsync(Uri url, string destination, long maxBytes, string expectedSha256, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256) || expectedSha256.Length != 64 || !expectedSha256.All(Uri.IsHexDigit))
            throw new ArgumentException("A SHA-256 checksum (64 hex characters) is required.", nameof(expectedSha256));
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var part = destination + ".part";
        try
        {
            using var resp = await GetAsync(url, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? -1;
            if (total > maxBytes) throw new InvalidDataException("The file is larger than allowed.");
            using var sha = SHA256.Create();
            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buf = new byte[81920]; long done = 0; int n; long lastReport = 0;
                while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    done += n;
                    if (done > maxBytes) throw new InvalidDataException("The file is larger than allowed.");
                    sha.TransformBlock(buf, 0, n, null, 0);
                    await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    if (done - lastReport >= 512 * 1024) { lastReport = done; progress?.Report(new DownloadProgress(done, total)); }
                }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                progress?.Report(new DownloadProgress(done, total));
            }
            var actual = Convert.ToHexString(sha.Hash!);
            if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The downloaded file does not match its published checksum, so it was discarded.");
            File.Move(part, destination, overwrite: true);
        }
        catch
        {
            try { File.Delete(part); } catch { }
            throw;
        }
    }
}
