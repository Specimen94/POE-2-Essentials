using System.Globalization;
using System.Text.Json.Nodes;

namespace PoE2Modpack.Economy;

/// <summary>Reads poe.ninja economy responses. Deliberately tolerant: the API has no stability guarantee, so unknown or
/// missing fields are skipped rather than failing the whole category.</summary>
public static class NinjaParser
{
    public sealed record ExchangeParse(string? Primary, IReadOnlyList<PriceLine> Lines);

    private static string? Str(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<string>(out var s)) return s;
        if (v.TryGetValue<double>(out var d)) return d.ToString(CultureInfo.InvariantCulture);
        return null;
    }

    private static double? Num(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var p)) return p;
        return null;
    }

    private static readonly string[] IconKeys = { "icon", "image", "iconUrl", "imageUrl", "img", "art" };

    /// <summary>The icon of an item or currency, whatever the field is called and whether the URL is absolute or relative.</summary>
    public static string? IconOf(JsonNode? meta)
    {
        if (meta is null) return null;
        foreach (var k in IconKeys)
            if (ImageUrls.Normalize(Str(meta[k])) is { } url) return url;
        return null;
    }

    public static IReadOnlyList<EconomyLeague> ParseLeagues(JsonNode? json)
    {
        var arr = json as JsonArray ?? json?["leagues"] as JsonArray ?? json?["result"] as JsonArray;
        var list = new List<EconomyLeague>();
        foreach (var n in arr ?? new JsonArray())
        {
            if (n is JsonValue) { var s = Str(n); if (!string.IsNullOrEmpty(s)) list.Add(new EconomyLeague(s, s)); continue; }
            var id = Str(n?["id"]) ?? Str(n?["name"]);
            if (!string.IsNullOrEmpty(id)) list.Add(new EconomyLeague(id, Str(n?["name"]) ?? id));
        }
        return list;
    }

    /// <summary>Sparkline: {"totalChange": -6.2, "data": [..]}. The change is taken from the response when present,
    /// otherwise computed from the first and last known sample.</summary>
    private static (double? Change, IReadOnlyList<double?> Data) Spark(JsonNode? n)
    {
        if (n is null) return (null, Array.Empty<double?>());
        var data = new List<double?>();
        foreach (var p in (n["data"] ?? (n as JsonArray)) is JsonArray a ? a : new JsonArray()) data.Add(Num(p));
        var change = Num(n["totalChange"]);
        if (change is null)
        {
            var known = data.Where(x => x is not null).Select(x => x!.Value).ToList();
            if (known.Count >= 2 && known[0] != 0) change = (known[^1] - known[0]) / Math.Abs(known[0]) * 100;
        }
        return (change, data);
    }

    public static ExchangeParse ParseExchange(JsonNode json, CategoryDef cat)
    {
        var meta = new Dictionary<string, JsonNode>();
        foreach (var it in json["items"] as JsonArray ?? new JsonArray())
        {
            var id = Str(it?["id"]);
            if (id is not null && it is not null) meta[id] = it;
        }
        var lines = new List<PriceLine>();
        foreach (var l in json["lines"] as JsonArray ?? new JsonArray())
        {
            var id = Str(l?["id"]);
            var price = Num(l?["primaryValue"]);
            if (id is null || price is null || l is null) continue;
            meta.TryGetValue(id, out var m);
            var (change, data) = Spark(l["sparkline"] ?? l["sparkLine"]);
            lines.Add(new PriceLine(id, Str(m?["name"]) ?? id, cat.Key, CategoryKind.Exchange, price.Value, Num(l["volumePrimaryValue"]), null,
                change, data, IconOf(m), Str(m?["tradeId"]), Str(m?["detailsId"]), null, null, false));
        }
        return new ExchangeParse(Str(json["core"]?["primary"]), lines);
    }

    public static IReadOnlyList<PriceLine> ParseItems(JsonNode json, CategoryDef cat)
    {
        var lines = new List<PriceLine>();
        var arr = json["lines"] as JsonArray ?? new JsonArray();
        foreach (var l in arr)
        {
            var name = Str(l?["name"]);
            var price = Num(l?["primaryValue"]);
            if (l is null || name is null || price is null) continue;
            var (change, data) = Spark(l["sparkLine"] ?? l["sparkline"]);
            var id = Str(l["itemId"]) ?? Str(l["id"]) ?? name + "|" + Str(l["variant"]);
            lines.Add(new PriceLine(id, name, cat.Key, CategoryKind.Item, price.Value, null, (int?)Num(l["listingCount"]),
                change, data, IconOf(l), null, Str(l["detailsId"]), Str(l["baseType"]), Str(l["variant"]), (l["corrupted"] is JsonValue cv && cv.TryGetValue<bool>(out var cb) && cb)));
        }
        return lines;
    }
}
