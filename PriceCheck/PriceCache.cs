using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PoE2Modpack.PriceCheck;

public sealed record CachedSearch(string QueryId, int Total, List<Listing> Listings, List<ExchangeOffer> Offers, DateTimeOffset StoredAt);

/// <summary>Disk cache of search results so a repeated check of the same item and filters is instant.
/// Listings go stale (items sell, prices change), so entries expire after <see cref="Ttl"/> (default 10 hours).</summary>
public sealed class PriceCache
{
    private readonly string _dir;
    private readonly Func<DateTimeOffset> _now;
    public TimeSpan Ttl { get; set; } = TimeSpan.FromHours(10);
    public int MaxEntries { get; set; } = 400;

    public PriceCache(string dir, Func<DateTimeOffset>? now = null)
    {
        _dir = dir; _now = now ?? (() => DateTimeOffset.UtcNow);
        Directory.CreateDirectory(_dir);
    }

    public static string Key(string league, string payload)
    {
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(league + "|" + payload));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private string PathFor(string key) => Path.Combine(_dir, key + ".json");

    public CachedSearch? Get(string key)
    {
        try
        {
            var f = PathFor(key);
            if (!File.Exists(f)) return null;
            var c = JsonSerializer.Deserialize<CachedSearch>(File.ReadAllText(f));
            if (c is null || _now() - c.StoredAt > Ttl) return null;
            return c;
        }
        catch { return null; }
    }

    public void Put(string key, CachedSearch value)
    {
        try { File.WriteAllText(PathFor(key), JsonSerializer.Serialize(value)); } catch { /* cache is best effort */ }
    }

    /// <summary>Removes expired entries and trims to <see cref="MaxEntries"/>. Returns how many files were deleted.</summary>
    public int Cleanup()
    {
        int removed = 0;
        try
        {
            var files = new DirectoryInfo(_dir).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            for (int i = 0; i < files.Count; i++)
            {
                bool expired = _now() - new DateTimeOffset(files[i].LastWriteTimeUtc, TimeSpan.Zero) > Ttl;
                if (expired || i >= MaxEntries) { files[i].Delete(); removed++; }
            }
        }
        catch { }
        return removed;
    }

    public void Clear()
    {
        try { foreach (var f in Directory.GetFiles(_dir, "*.json")) File.Delete(f); } catch { }
    }
}
