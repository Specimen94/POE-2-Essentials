using System.Text.Json;

namespace PoE2Modpack.PriceCheck;

/// <summary>Item artwork by item or base name, so the price check can show the item's picture before any search has returned.
/// The map comes from the same upstream item list as the trade data (name to a path on the game's image server).</summary>
public sealed class ItemIcons
{
    public const string ImageHost = "https://web.poecdn.com/";
    public const string FileName = "item_icons.json";
    private static readonly Lazy<ItemIcons> _default = new(() => Load());
    public static ItemIcons Default => _default.Value;

    private readonly Dictionary<string, string> _paths;
    public int Count => _paths.Count;
    public ItemIcons(Dictionary<string, string> paths) => _paths = paths;

    public static ItemIcons Load()
    {
        foreach (var dir in new[] { StatDatabase.UpdatedDir, StatDatabase.DataDir })
            if (Load(dir) is { Count: > 0 } found) return found;
        return new ItemIcons(new());
    }

    public static ItemIcons? Load(string dir)
    {
        try
        {
            var file = Path.Combine(dir, FileName);
            if (!File.Exists(file)) return null;
            var raw = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file));
            return raw is null ? null : new ItemIcons(raw.Where(kv => IsSafePath(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A path on the image host: no scheme, no parent folders, plain characters only. A data file cannot point the app elsewhere.</summary>
    public static bool IsSafePath(string? path) =>
        !string.IsNullOrEmpty(path) && path.Length < 600 && !path.StartsWith('/') && !path.Contains("..") && !path.Contains("://")
        && path.All(c => char.IsLetterOrDigit(c) || c is '/' or '.' or '_' or '-' or '=' or '+');

    public string? Url(string? name) => name is not null && _paths.TryGetValue(name, out var p) ? ImageHost + p : null;

    /// <summary>The picture for an item: its own for uniques, gems and currency, otherwise its base type's.</summary>
    public string? Find(ParsedItem item) =>
        (item.IsUnique || item.Kind is ItemKind.Gem or ItemKind.Currency or ItemKind.Other ? Url(item.Name) ?? Url(item.BaseType) : Url(item.BaseType) ?? Url(item.Name));

    /// <summary>Builds the name-to-path map from the upstream item list (one JSON object per line). The first entry of a name wins.</summary>
    public static Dictionary<string, string> Derive(string itemsNdjson)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in itemsNdjson.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String) continue;
                if (!r.TryGetProperty("icon", out var ic) || ic.ValueKind != JsonValueKind.String) continue;
                var icon = ic.GetString()!;
                if (!icon.StartsWith(ImageHost, StringComparison.Ordinal)) continue;
                var path = icon[ImageHost.Length..];
                if (IsSafePath(path)) map.TryAdd(n.GetString()!, path);
            }
            catch (JsonException) { }
        }
        return map;
    }
}
