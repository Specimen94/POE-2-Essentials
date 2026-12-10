using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PoE2Modpack.Economy;

public sealed record FetchResult(JsonNode Json, DateTimeOffset FetchedAt, bool Stale);
public sealed class NinjaException : Exception { public NinjaException(string m) : base(m) { } }

/// <summary>
/// Client for poe.ninja's documented public economy API. Follows their usage guidelines: descriptive User-Agent with a contact,
/// conditional requests (ETag) and a disk cache so data that changes roughly hourly is not re-downloaded, one request at a time
/// with spacing, and a stale-cache fallback instead of retry storms. BaseUrl can point at your own caching proxy
/// (which poe.ninja recommends for apps with many users).
/// </summary>
public sealed class NinjaClient
{
    private readonly HttpClient _http;
    private readonly string _cacheDir;
    private readonly Func<DateTimeOffset> _now;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset _notBefore = DateTimeOffset.MinValue;

    public string BaseUrl { get; set; } = "https://poe.ninja";
    /// <summary>Data younger than this is served from disk without any request.</summary>
    public TimeSpan MaxAge { get; set; } = TimeSpan.FromMinutes(55);
    /// <summary>A forced refresh is ignored if the cached copy is younger than this.</summary>
    public TimeSpan ForceMinAge { get; set; } = TimeSpan.FromMinutes(5);
    public TimeSpan Spacing { get; set; } = TimeSpan.FromSeconds(1.2);

    public NinjaClient(string contact, string cacheDir, HttpMessageHandler? handler = null, Func<DateTimeOffset>? now = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(30);
        var ua = string.IsNullOrWhiteSpace(contact) ? "PoE2Essentials/0.1" : $"PoE2Essentials/0.1 (contact: {contact})";
        try { _http.DefaultRequestHeaders.UserAgent.ParseAdd(ua); } catch (FormatException) { _http.DefaultRequestHeaders.UserAgent.ParseAdd("PoE2Essentials/0.1"); }
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        _cacheDir = cacheDir;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        Directory.CreateDirectory(_cacheDir);
    }

    private sealed record Meta(string? ETag, DateTimeOffset FetchedAt);

    private static string Safe(string s) => string.Concat(s.Select(c => char.IsLetterOrDigit(c) ? c : '_'));

    private (JsonNode? Json, Meta? Meta) ReadCache(string name)
    {
        try
        {
            var f = Path.Combine(_cacheDir, name + ".json"); var m = Path.Combine(_cacheDir, name + ".meta");
            if (!File.Exists(f) || !File.Exists(m)) return (null, null);
            var meta = JsonSerializer.Deserialize<Meta>(File.ReadAllText(m));
            return (JsonNode.Parse(File.ReadAllText(f)), meta);
        }
        catch { return (null, null); }
    }

    private void WriteCache(string name, string body, Meta meta)
    {
        try
        {
            File.WriteAllText(Path.Combine(_cacheDir, name + ".json"), body);
            File.WriteAllText(Path.Combine(_cacheDir, name + ".meta"), JsonSerializer.Serialize(meta));
        }
        catch { /* cache is best effort */ }
    }

    private async Task<FetchResult> GetAsync(string cacheName, string url, bool force, TimeSpan maxAge, CancellationToken ct)
    {
        var (cached, meta) = ReadCache(cacheName);
        if (cached is not null && meta is not null)
        {
            var age = _now() - meta.FetchedAt;
            if (age < (force ? ForceMinAge : maxAge)) return new FetchResult(cached, meta.FetchedAt, false);
        }

        await _gate.WaitAsync(ct);
        try
        {
            var wait = _notBefore - _now();
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (cached is not null && meta?.ETag is { Length: > 0 } etag) req.Headers.TryAddWithoutValidation("If-None-Match", etag);

            HttpResponseMessage resp;
            try { resp = await _http.SendAsync(req, ct); }
            catch (HttpRequestException ex) when (cached is not null && meta is not null) { _ = ex; return new FetchResult(cached, meta.FetchedAt, true); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested && cached is not null && meta is not null) { return new FetchResult(cached, meta.FetchedAt, true); }

            using (resp)
            {
                _notBefore = _now() + Spacing;
                if (resp.StatusCode == HttpStatusCode.NotModified && cached is not null && meta is not null)
                {
                    var fresh = new Meta(meta.ETag, _now());
                    WriteCache(cacheName, cached.ToJsonString(), fresh);
                    return new FetchResult(cached, fresh.FetchedAt, false);
                }
                if (resp.StatusCode == (HttpStatusCode)429)
                {
                    int retry = resp.Headers.RetryAfter?.Delta?.Seconds ?? 60;
                    _notBefore = _now() + TimeSpan.FromSeconds(retry + 1);
                    if (cached is not null && meta is not null) return new FetchResult(cached, meta.FetchedAt, true);
                    throw new NinjaException($"poe.ninja asked us to slow down. Try again in about {retry} seconds.");
                }
                if (!resp.IsSuccessStatusCode)
                {
                    if (cached is not null && meta is not null) return new FetchResult(cached, meta.FetchedAt, true);
                    throw new NinjaException($"poe.ninja returned {(int)resp.StatusCode} for {url}");
                }
                var body = await resp.Content.ReadAsStringAsync(ct);
                var json = JsonNode.Parse(body) ?? throw new NinjaException("poe.ninja returned an empty response.");
                var nm = new Meta(resp.Headers.ETag?.ToString(), _now());
                WriteCache(cacheName, body, nm);
                return new FetchResult(json, nm.FetchedAt, false);
            }
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<EconomyLeague>> GetLeaguesAsync(bool force = false, CancellationToken ct = default)
    {
        var r = await GetAsync("leagues", $"{BaseUrl}/poe2/api/economy/leagues", force, TimeSpan.FromHours(6), ct);
        return NinjaParser.ParseLeagues(r.Json);
    }

    public Task<FetchResult> GetCategoryAsync(string league, CategoryDef cat, bool force = false, CancellationToken ct = default)
    {
        var path = cat.Kind == CategoryKind.Exchange ? "exchange/current/overview" : "stash/current/item/overview";
        var url = $"{BaseUrl}/poe2/api/economy/{path}?league={Uri.EscapeDataString(league)}&type={Uri.EscapeDataString(cat.Key)}";
        return GetAsync(Safe(league) + "__" + cat.Key, url, force, MaxAge, ct);
    }
}
