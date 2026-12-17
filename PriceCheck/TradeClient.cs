using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using PoE2Modpack.Services;

namespace PoE2Modpack.PriceCheck;

public sealed record Listing(string Id, double Amount, string Currency, string Account, DateTimeOffset? Indexed, int? ItemLevel, int? Quality, string? IconUrl = null, bool Online = false, bool Afk = false, string? Whisper = null, IReadOnlyList<ListingMod>? Mods = null);
/// <summary>One modifier line of a listed item, for the hover preview. Section: implicit, rune, enchant or explicit.</summary>
public sealed record ListingMod(string Section, string Text);
public sealed record ExchangeOffer(string HaveCurrency, double HaveAmount, double ItemAmount, int Stock, string Account, DateTimeOffset? Indexed)
{
    /// <summary>How much of the "have" currency you pay for one unit of the wanted item.</summary>
    public double PricePerUnit => ItemAmount > 0 ? HaveAmount / ItemAmount : double.NaN;
}
public sealed record ExchangeResult(string QueryId, int Total, IReadOnlyList<ExchangeOffer> Offers);
public sealed record SearchResult(string QueryId, int Total, IReadOnlyList<string> ResultIds);
public sealed class TradeException : Exception
{
    public TradeException(string m) : base(m) { }
    /// <summary>HTTP status of the failed request, or 0 when the failure was not an HTTP error.</summary>
    public int Status { get; init; }
    /// <summary>The start of the server's response body, kept for the log.</summary>
    public string? Body { get; init; }
}

/// <summary>
/// Minimal client for the official trade API. Identifies itself with a User-Agent, serialises requests and
/// slows itself down from the X-Rate-Limit headers; on HTTP 429 it surfaces the wait time instead of hammering the server.
/// </summary>
public sealed class TradeClient
{
    public const string Host = "https://www.pathofexile.com";
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly RateLimiter _limiter;

    public string League { get; set; } = "Standard";
    /// <summary>When false, no request is ever sent to pathofexile.com. The trade endpoints are not part of GGG's documented API.</summary>
    public bool Enabled { get; set; } = true;

    public TradeClient(string contact, RateLimiter? limiter = null)
    {
        _limiter = limiter ?? new RateLimiter();
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var ua = string.IsNullOrWhiteSpace(contact) ? "PoE2Essentials/0.1" : $"PoE2Essentials/0.1 (contact: {contact})";
        try { _http.DefaultRequestHeaders.UserAgent.ParseAdd(ua); }
        catch (FormatException) { _http.DefaultRequestHeaders.UserAgent.ParseAdd("PoE2Essentials/0.1"); }
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    /// <summary>A link that makes the trade website run this query itself (it accepts the query as a "q" parameter). Used when our own search failed,
    /// so the person can see what the site says about the same filters. Returns null when the link would be too long for the system to open.</summary>
    public string? TradeSiteQueryUrl(JsonObject body)
    {
        var url = $"{Host}/trade2/search/poe2/{Uri.EscapeDataString(League)}?q={Uri.EscapeDataString(body.ToJsonString())}";
        return url.Length <= 1900 ? url : null;
    }

    public string TradeSiteUrl(string queryId) => $"{Host}/trade2/search/poe2/{Uri.EscapeDataString(League)}/{queryId}";

    private async Task<JsonNode> SendAsync(string kind, Func<HttpRequestMessage> make, CancellationToken ct)
    {
        if (!Enabled) throw new TradeException("Live trade-site lookups are switched off (Settings).");
        await _gate.WaitAsync(ct);
        try
        {
            await _limiter.WaitAsync(kind, ct);
            using var resp = await _http.SendAsync(make(), ct);
            _limiter.Learn(kind, Header(resp, "X-Rate-Limit-Ip"), Header(resp, "X-Rate-Limit-Ip-State"));

            if (resp.StatusCode == (HttpStatusCode)429)
            {
                int retry = 10;
                if (resp.Headers.TryGetValues("Retry-After", out var ra) && int.TryParse(ra.FirstOrDefault(), out var r)) retry = r;
                _limiter.Block(kind, TimeSpan.FromSeconds(retry + 1));
                throw new TradeException($"Rate limited by the trade site. Try again in about {retry} seconds.");
            }
            var body = await resp.Content.ReadAsStringAsync(ct);
            JsonNode? json = null;
            try { json = JsonNode.Parse(body); } catch { }
            if (!resp.IsSuccessStatusCode)
            {
                var msg = json?["error"]?["message"]?.GetValue<string>() ?? resp.ReasonPhrase ?? "request failed";
                var snippet = body.Length > 600 ? body[..600] : body;
                AppLog.Write("trade", $"{kind} request failed with {(int)resp.StatusCode}: {snippet}");
                throw new TradeException($"Trade site error {(int)resp.StatusCode}: {msg}") { Status = (int)resp.StatusCode, Body = snippet };
            }
            return json ?? throw new TradeException("Unexpected empty response from the trade site.");
        }
        finally { _gate.Release(); }
    }

    private static string? Header(HttpResponseMessage r, string name) => r.Headers.TryGetValues(name, out var v) ? string.Join(",", v) : null;

    public async Task<IReadOnlyList<string>> GetLeaguesAsync(CancellationToken ct = default)
    {
        var json = await SendAsync("data", () => new HttpRequestMessage(HttpMethod.Get, $"{Host}/api/trade2/data/leagues"), ct);
        return json["result"]?.AsArray().Select(n => n?["id"]?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList() ?? new();
    }

    public string ExchangeSiteUrl(string queryId) => $"{Host}/trade2/exchange/poe2/{Uri.EscapeDataString(League)}/{queryId}";

    /// <summary>Bulk exchange search (currency, omens, uncut gems...). One request returns the offers directly.</summary>
    public async Task<ExchangeResult> ExchangeAsync(string wantTag, IReadOnlyList<string> have, string status = "online", int? minimum = null, CancellationToken ct = default)
    {
        var query = new JsonObject
        {
            ["status"] = new JsonObject { ["option"] = status },
            ["have"] = new JsonArray(have.Select(h => (JsonNode)JsonValue.Create(h)!).ToArray()),
            ["want"] = new JsonArray((JsonNode)JsonValue.Create(wantTag)!)
        };
        if (minimum is > 0) query["minimum"] = minimum;
        var body = new JsonObject { ["engine"] = "new", ["query"] = query, ["sort"] = new JsonObject { ["have"] = "asc" } };

        var json = await SendAsync("exchange", () => new HttpRequestMessage(HttpMethod.Post, $"{Host}/api/trade2/exchange/{Uri.EscapeDataString(League)}")
        {
            Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json")
        }, ct);

        return ParseExchange(json);
    }

    /// <summary>Parses an exchange response. Only single-offer listings are simple prices; the rest are skipped.</summary>
    public static ExchangeResult ParseExchange(JsonNode json)
    {
        var offers = new List<ExchangeOffer>();
        if (json["result"] is JsonObject results)
            foreach (var (_, node) in results)
            {
                var listing = node?["listing"];
                var arr = listing?["offers"]?.AsArray();
                if (listing is null || arr is null || arr.Count != 1) continue;
                var o = arr[0]!;
                DateTimeOffset? indexed = DateTimeOffset.TryParse(listing["indexed"]?.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
                offers.Add(new ExchangeOffer(
                    o["exchange"]?["currency"]?.GetValue<string>() ?? "", o["exchange"]?["amount"]?.GetValue<double>() ?? 0,
                    o["item"]?["amount"]?.GetValue<double>() ?? 0, (int)(o["item"]?["stock"]?.GetValue<double>() ?? 0),
                    listing["account"]?["name"]?.GetValue<string>() ?? "", indexed));
            }
        return new ExchangeResult(json["id"]?.GetValue<string>() ?? "", json["total"]?.GetValue<int>() ?? offers.Count,
                                  offers.Where(o => o.ItemAmount > 0).OrderBy(o => o.PricePerUnit).ToList());
    }

    private int _diagnoses;   // the self-check below runs at most a few times per session so it can never hammer the site

    private Task<JsonNode> PostSearchAsync(JsonObject body, CancellationToken ct) =>
        SendAsync("search", () => new HttpRequestMessage(HttpMethod.Post, $"{Host}/api/trade2/search/{Uri.EscapeDataString(League)}")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        }, ct);

    public async Task<SearchResult> SearchAsync(JsonObject body, CancellationToken ct = default)
    {
        JsonNode json;
        try
        {
            try { json = await PostSearchAsync(body, ct); }
            catch (TradeException ex) when (ex.Status == 400 && ex.Body?.Contains("Unknown item name", StringComparison.OrdinalIgnoreCase) == true && body["query"]?["name"] is { } unknownName)
            {
                // The site does not know this item name (its name list can lag behind a patch, and some names in item text are not
                // searchable). With a base type to fall back on, search by that instead of failing; without one there is nothing sensible to search.
                var fallback = WithoutItemName(body);
                AppLog.Write("trade", $"the trade site does not know the item name {unknownName}; " + (fallback is null ? "no base type to fall back on" : "searching by base type instead"));
                if (fallback is null) throw new TradeException($"The trade site does not recognise the item name {unknownName}, and the item has no base type to search by instead.") { Status = 400, Body = ex.Body };
                json = await PostSearchAsync(fallback, ct);
            }
        }
        catch (TradeException ex) when (ex.Status == 400 && _diagnoses < 3)
        {
            _diagnoses++;
            string why;
            try { why = await DiagnoseAsync(body, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception e2) { why = "(self-check failed: " + e2.Message + ")"; }
            throw new TradeException(ex.Message + ". " + why) { Status = ex.Status, Body = ex.Body };
        }
        var ids = json["result"]?.AsArray().Select(n => n!.GetValue<string>()).ToList() ?? new();
        return new SearchResult(json["id"]?.GetValue<string>() ?? "", json["total"]?.GetValue<int>() ?? ids.Count, ids);
    }

    /// <summary>A copy of a search without its item name, keeping the base type; null when there is no name to drop or no base type to keep.</summary>
    public static JsonObject? WithoutItemName(JsonObject body)
    {
        if (body["query"] is not JsonObject q || q["name"] is null || q["type"] is null) return null;
        var copy = (JsonObject)body.DeepClone();
        ((JsonObject)copy["query"]!).Remove("name");
        return copy;
    }

    /// <summary>Called when the trade site answers 400 to a search. Logs the exact request, checks the league against the site's own list,
    /// then re-sends the same query with one part changed at a time, to show which part the site rejects.</summary>
    private async Task<string> DiagnoseAsync(JsonObject body, CancellationToken ct)
    {
        AppLog.Write("trade", $"diagnosing a 400. League \"{League}\". Request: {body.ToJsonString()}");
        try
        {
            var leagues = await GetLeaguesAsync(ct);
            AppLog.Write("trade", "leagues on the trade site: " + string.Join(", ", leagues));
            if (leagues.Count > 0 && !leagues.Contains(League, StringComparer.OrdinalIgnoreCase))
                return $"The league \"{League}\" is not on the trade site's list. Choose one of: {string.Join(", ", leagues.Take(8))} (Settings, Trade league).";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { AppLog.Write("trade", "league check failed: " + ex.Message); }

        JsonObject Variant(Action<JsonObject> edit) { var b = (JsonObject)body.DeepClone(); edit((JsonObject)b["query"]!); return b; }
        var tests = new List<(string Label, JsonObject Body)>
        {
            ("status set to any", Variant(q => q["status"] = new JsonObject { ["option"] = "any" })),
            ("without stat filters", Variant(q => q["stats"] = new JsonArray { new JsonObject { ["type"] = "and", ["filters"] = new JsonArray() } })),
            ("without item name and base", Variant(q => { q.Remove("name"); q.Remove("type"); })),
            ("status only", new JsonObject { ["query"] = new JsonObject { ["status"] = new JsonObject { ["option"] = "any" } }, ["sort"] = new JsonObject { ["price"] = "asc" } })
        };
        var parts = new List<string>();
        foreach (var (label, b) in tests)
        {
            try { await SendAsync("search", () => new HttpRequestMessage(HttpMethod.Post, $"{Host}/api/trade2/search/{Uri.EscapeDataString(League)}") { Content = new StringContent(b.ToJsonString(), Encoding.UTF8, "application/json") }, ct); parts.Add($"{label}: accepted"); }
            catch (TradeException ex) when (ex.Status == 400) { parts.Add($"{label}: rejected"); }
            catch (TradeException ex) { parts.Add($"{label}: {ex.Message}"); break; }
        }
        var summary = "Self-check, same query with one change: " + string.Join("; ", parts) + ". Details are in app.log.";
        AppLog.Write("trade", summary);
        return summary;
    }

    /// <summary>The fetch endpoint takes at most 10 ids per request.</summary>
    public async Task<IReadOnlyList<Listing>> FetchAsync(string queryId, IEnumerable<string> ids, CancellationToken ct = default)
    {
        var all = new List<Listing>();
        foreach (var chunk in ids.Chunk(10))
        {
            var url = $"{Host}/api/trade2/fetch/{string.Join(",", chunk)}?query={queryId}";
            var json = await SendAsync("fetch", () => new HttpRequestMessage(HttpMethod.Get, url), ct);
            all.AddRange(ParseListings(json));
        }
        return all;
    }

    private static readonly System.Text.RegularExpressions.Regex Markup = new(@"\[(?:[^\]|]*\|)?([^\]]*)\]", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>The trade site wraps some words as [Key|Shown text]; keep only what the game shows.</summary>
    public static string CleanMarkup(string s) => Markup.Replace(s, "$1");

    // The trade site's answers are read tolerantly: a field that is missing or has an unexpected shape (an object where a string was
    // expected) is skipped instead of failing the whole search.
    private static JsonNode? Child(JsonNode? n, string key) => n is JsonObject o && o.TryGetPropertyValue(key, out var v) ? v : null;
    private static JsonNode? At(JsonNode? n, int i) => n is JsonArray a && i >= 0 && i < a.Count ? a[i] : null;
    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    private static double? Num(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;

    private static List<ListingMod> ReadMods(JsonNode? item)
    {
        var mods = new List<ListingMod>();
        foreach (var (field, section) in new[] { ("implicitMods", "implicit"), ("enchantMods", "enchant"), ("runeMods", "rune"), ("fracturedMods", "explicit"), ("explicitMods", "explicit"), ("desecratedMods", "explicit"), ("craftedMods", "explicit") })
            if (Child(item, field) is JsonArray arr)
                foreach (var m in arr)
                    if (Str(m) is { Length: > 0 } t) mods.Add(new ListingMod(section, CleanMarkup(t)));
        return mods;
    }

    public static IReadOnlyList<Listing> ParseListings(JsonNode json)
    {
        var all = new List<Listing>();
        foreach (var n in Child(json, "result") as JsonArray ?? new JsonArray())
        {
            var listing = Child(n, "listing"); var item = Child(n, "item");
            var price = Child(listing, "price");
            if (n is null || price is null) continue;
            DateTimeOffset? indexed = DateTimeOffset.TryParse(Str(Child(listing, "indexed")), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
            int? quality = null;
            foreach (var prop in Child(item, "properties") as JsonArray ?? new JsonArray())
                if (Str(Child(prop, "name")) == "Quality")
                {
                    var q = Str(At(At(Child(prop, "values"), 0), 0)) ?? "";
                    var digits = new string(q.Where(char.IsDigit).ToArray());
                    if (digits.Length > 0 && digits.Length < 9) quality = int.Parse(digits);
                }
            var account = Child(listing, "account"); var online = Child(account, "online");
            all.Add(new Listing(Str(Child(n, "id")) ?? "", Num(Child(price, "amount")) ?? 0, Str(Child(price, "currency")) ?? "",
                Str(Child(account, "name")) ?? "", indexed, (int?)Num(Child(item, "ilvl")), quality, Str(Child(item, "icon")),
                online is not null, Str(Child(online, "status")) == "afk", Str(Child(listing, "whisper")), ReadMods(item)));
        }
        return all;
    }
}

public sealed record Estimate(double Median, string Currency, double Low, double High, string Reliability, int Count, double? InDivine = null, int Excluded = 0);

/// <summary>Exalted-orb value of other currencies, measured from the official exchange and cached for a while.
/// One exchange request per currency. Also usable later by the Economy tab.</summary>
public sealed class CurrencyRates
{
    private readonly TradeClient _client;
    private readonly Dictionary<string, (double Value, DateTime At)> _cache = new();
    public TimeSpan MaxAge { get; set; } = TimeSpan.FromMinutes(15);
    public int MaxLookups { get; set; } = 4;
    /// <summary>Preferred source of rates (poe.ninja via the Economy tab). Returns exalted per unit, or null if unknown.</summary>
    public Func<string, double?>? External { get; set; }

    public CurrencyRates(TradeClient client) => _client = client;

    private string Key(string id) => _client.League + "|" + id;

    /// <summary>Exalted orbs per 1 unit of each currency. Unknown currencies are simply missing from the result.</summary>
    public async Task<IReadOnlyDictionary<string, double>> GetAsync(IEnumerable<string> ids, CancellationToken ct = default, bool allowNetwork = true)
    {
        var result = new Dictionary<string, double> { ["exalted"] = 1 };
        int lookups = 0;
        foreach (var id in ids.Distinct().Where(i => i.Length > 0 && i != "exalted"))
        {
            if (External?.Invoke(id) is { } known and > 0) { result[id] = known; continue; }
            if (_cache.TryGetValue(Key(id), out var c) && DateTime.UtcNow - c.At < MaxAge) { result[id] = c.Value; continue; }
            if (!allowNetwork || lookups >= MaxLookups) continue;
            lookups++;
            try
            {
                var ex = await _client.ExchangeAsync(id, new[] { "exalted" }, "online", null, ct);
                var v = FromOffers(ex.Offers);
                if (v is not null) { _cache[Key(id)] = (v.Value, DateTime.UtcNow); result[id] = v.Value; }
            }
            catch (TradeException) { break; }   // rate limited: use what we have
        }
        return result;
    }

    /// <summary>Median price of the cheapest few offers paid in exalted orbs.</summary>
    public static double? FromOffers(IEnumerable<ExchangeOffer> offers)
    {
        var p = offers.Where(o => o.HaveCurrency == "exalted" && o.PricePerUnit > 0).Select(o => o.PricePerUnit).OrderBy(x => x).Take(5).ToList();
        if (p.Count == 0) return null;
        return p.Count % 2 == 1 ? p[p.Count / 2] : (p[p.Count / 2 - 1] + p[p.Count / 2]) / 2;
    }
}

/// <summary>Simple, transparent estimate: median of listed prices, converted to exalted orbs when rates are known.
/// A plain heuristic, not a machine-learning model.</summary>
public static class Estimator
{
    private static double Median(List<double> sorted) =>
        sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;

    private static string Reliability(List<double> sorted)
    {
        double spread = sorted[^1] / Math.Max(sorted[0], 0.0001);
        return sorted.Count >= 8 && spread < 4 ? "Good" : sorted.Count >= 4 && spread < 10 ? "Moderate" : "Low";
    }

    public static Estimate? From(IReadOnlyList<Listing> listings, IReadOnlyDictionary<string, double>? exaltedPer = null)
    {
        var priced = listings.Where(l => l.Amount > 0 && l.Currency.Length > 0).ToList();
        if (priced.Count == 0) return null;

        if (exaltedPer is { Count: > 0 })
        {
            var conv = priced.Where(l => exaltedPer.ContainsKey(l.Currency)).Select(l => l.Amount * exaltedPer[l.Currency]).OrderBy(x => x).ToList();
            if (conv.Count > 0)
            {
                var med = Median(conv);
                double? div = exaltedPer.TryGetValue("divine", out var dr) && dr > 0 ? med / dr : null;
                return new Estimate(med, "exalted", conv[0], conv[^1], Reliability(conv), conv.Count, div, priced.Count - conv.Count);
            }
        }
        // No usable rates: fall back to the most common currency.
        var cur = priced.GroupBy(l => l.Currency).OrderByDescending(g => g.Count()).First();
        var prices = cur.Select(l => l.Amount).OrderBy(x => x).ToList();
        return new Estimate(Median(prices), cur.Key, prices[0], prices[^1], Reliability(prices), prices.Count, null, priced.Count - prices.Count);
    }

    /// <summary>Estimate for stackable items: price of ONE unit in exalted orbs from exchange offers.</summary>
    public static Estimate? FromOffers(IReadOnlyList<ExchangeOffer> offers, IReadOnlyDictionary<string, double> exaltedPer)
    {
        var conv = offers.Where(o => o.PricePerUnit > 0 && exaltedPer.ContainsKey(o.HaveCurrency))
                         .Select(o => o.PricePerUnit * exaltedPer[o.HaveCurrency]).OrderBy(x => x).ToList();
        if (conv.Count == 0) return null;
        var med = Median(conv.Take(10).ToList());
        double? div = exaltedPer.TryGetValue("divine", out var dr) && dr > 0 ? med / dr : null;
        return new Estimate(med, "exalted", conv[0], conv[Math.Min(9, conv.Count - 1)], Reliability(conv.Take(10).ToList()), Math.Min(10, conv.Count), div, offers.Count - conv.Count);
    }
}
