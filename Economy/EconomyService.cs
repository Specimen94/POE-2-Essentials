using PoE2Modpack.Services;
using System.Globalization;

namespace PoE2Modpack.Economy;

/// <summary>Holds loaded categories and does the arithmetic: unit conversion, league exchange rates, movers and search.</summary>
public sealed class EconomyService
{
    private readonly NinjaClient _client;
    private readonly Dictionary<string, CategoryData> _data = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<EconomyLeague> Leagues { get; private set; } = Array.Empty<EconomyLeague>();
    public string League { get; set; } = "";
    public string? PrimaryId { get; private set; }
    public event Action? Changed;

    /// <summary>Minimum traded volume (in divine orbs) and listings for a line to count as a mover.</summary>
    public double MinMoverVolumeDivine { get; set; } = 1.0;
    public int MinMoverListings { get; set; } = 20;
    public double MaxMoverPercent { get; set; } = 200;

    public EconomyService(NinjaClient client) => _client = client;

    public IReadOnlyCollection<CategoryData> Loaded => _data.Values;
    public CategoryData? Get(string key) => _data.TryGetValue(key, out var d) ? d : null;
    public bool HasCurrencyRates => Unit("divine") is not null || PrimaryIs("divine");

    public async Task LoadLeaguesAsync(CancellationToken ct = default)
    {
        Leagues = await _client.GetLeaguesAsync(false, ct);
        AppLog.Write("economy", "leagues from poe.ninja: " + (Leagues.Count == 0 ? "(none)" : string.Join(", ", Leagues.Select(l => l.Id))));
        if (League.Length == 0 || Leagues.All(l => l.Id != League)) League = Leagues.FirstOrDefault()?.Id ?? League;
        Changed?.Invoke();
    }

    /// <summary>Makes sure a league is selected (used by tabs that need prices without opening the Economy tab first).</summary>
    public async Task EnsureLeagueAsync(string preferred, CancellationToken ct = default)
    {
        if (Leagues.Count > 0 && League.Length > 0) return;
        Leagues = await _client.GetLeaguesAsync(false, ct);
        var pick = Leagues.FirstOrDefault(l => l.Id == preferred) ?? Leagues.FirstOrDefault();
        if (pick is not null) League = pick.Id;
    }

    public async Task<CategoryData> LoadCategoryAsync(CategoryDef cat, bool force = false, CancellationToken ct = default)
    {
        if (League.Length == 0) throw new NinjaException("No league selected yet.");
        var r = await _client.GetCategoryAsync(League, cat, force, ct);
        CategoryData data;
        if (cat.Kind == CategoryKind.Exchange)
        {
            var p = NinjaParser.ParseExchange(r.Json, cat);
            if (cat.Key == "Currency" && p.Primary is not null) PrimaryId = p.Primary;
            data = new CategoryData(cat, p.Primary, p.Lines, r.FetchedAt, r.Stale);
            NoteMissingIcons(cat, r.Json, p.Lines);
        }
        else data = new CategoryData(cat, null, NinjaParser.ParseItems(r.Json, cat), r.FetchedAt, r.Stale);
        _data[cat.Key] = data;
        Changed?.Invoke();
        return data;
    }

    /// <summary>Loads every exchange category (about fourteen requests, spaced out, mostly served from the disk cache).</summary>
    public async Task LoadOverviewAsync(bool force = false, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        foreach (var c in EconomyCategories.Exchange)
        {
            progress?.Report($"Loading {c.Title}…");
            try { await LoadCategoryAsync(c, force, ct); }
            catch (NinjaException) when (_data.Count > 0) { /* keep going with what we have */ }
        }
    }

    private readonly HashSet<string> _iconNoted = new();

    /// <summary>If most currency lines have no icon, write the response's field names to the log so the cause is visible, not guessed.</summary>
    private void NoteMissingIcons(CategoryDef cat, System.Text.Json.Nodes.JsonNode json, IReadOnlyList<PriceLine> lines)
    {
        if (lines.Count == 0 || lines.Count(l => l.Icon is null) * 2 < lines.Count || !_iconNoted.Add(cat.Key)) return;
        try
        {
            var item = (json["items"] as System.Text.Json.Nodes.JsonArray)?.FirstOrDefault() as System.Text.Json.Nodes.JsonObject;
            var keys = item is null ? "(no items list)" : string.Join(",", item.Select(k => k.Key));
            var sample = item?.ToJsonString() ?? "";
            Services.AppLog.Write("ninja", $"{cat.Key}: {lines.Count(l => l.Icon is null)}/{lines.Count} lines without an icon. item keys: {keys}. sample: {(sample.Length > 400 ? sample[..400] : sample)}");
        }
        catch { }
    }

    public void Clear() { _data.Clear(); PrimaryId = null; Changed?.Invoke(); }

    // ---- units ---------------------------------------------------------------------------------
    private static bool Same(string? a, string? b) => a is not null && b is not null && a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private bool PrimaryIs(string unit) => Same(PrimaryId, unit);

    public IEnumerable<PriceLine> ExchangeLines => _data.Values.Where(d => d.Def.Kind == CategoryKind.Exchange).SelectMany(d => d.Lines);

    /// <summary>Finds a currency line by trade id, id or name ("divine", "Divine Orb").</summary>
    public PriceLine? Unit(string key) =>
        ExchangeLines.FirstOrDefault(l => Same(l.TradeId, key) || Same(l.Id, key)) ??
        ExchangeLines.FirstOrDefault(l => l.Name.StartsWith(key, StringComparison.OrdinalIgnoreCase));

    /// <summary>Value of one unit of <paramref name="unit"/> in primary currency (1 if it IS the primary currency).</summary>
    public double? UnitValue(string unit) => Unit(unit)?.Primary ?? (PrimaryIs(unit) ? 1.0 : null);

    /// <summary>How many <paramref name="unit"/> one unit of the line is worth.</summary>
    public double? In(PriceLine line, string unit) => UnitValue(unit) is { } u and > 0 ? line.Primary / u : null;

    /// <summary>Exalted orbs per one unit of the currency with this trade id (for the price checker).</summary>
    public double? ExaltedPer(string tradeId)
    {
        if (Same(tradeId, "exalted")) return 1;
        var l = Unit(tradeId);
        return l is null ? null : In(l, "exalted");
    }

    public double? Convert(double amount, PriceLine from, PriceLine to) => to.Primary > 0 ? amount * from.Primary / to.Primary : null;

    /// <summary>Human-friendly price: divine when worth at least 1, otherwise exalted, otherwise chaos.</summary>
    public string Format(PriceLine l)
    {
        string F(double v) => v >= 100 ? v.ToString("#,##0", CultureInfo.InvariantCulture) : v >= 10 ? v.ToString("0.#", CultureInfo.InvariantCulture) : v.ToString("0.##", CultureInfo.InvariantCulture);
        if (In(l, "divine") is { } d && d >= 1) return $"{F(d)} Divine";
        if (In(l, "exalted") is { } e && e >= 1) return $"{F(e)} Exalted";
        if (In(l, "chaos") is { } c) return $"{F(c)} Chaos";
        return $"{F(l.Primary)} {PrimaryId ?? "?"}";
    }

    // ---- overview ------------------------------------------------------------------------------
    public sealed record LeagueRate(double DivineInExalted, double? DivineInChaos, double? DivineInExaltedChange7d);

    public LeagueRate? Rate()
    {
        var div = UnitValue("divine"); var ex = UnitValue("exalted");
        if (div is not { } dv || ex is not { } ev || ev <= 0) return null;
        double? chaos = UnitValue("chaos") is { } cv and > 0 ? dv / cv : null;
        // Change of the ratio divine/exalted over the window: (1+cDiv)/(1+cEx) - 1; the primary currency has no change of its own.
        double cDiv = PrimaryIs("divine") ? 0 : (Unit("divine")?.Change7d ?? double.NaN) / 100;
        double cEx = PrimaryIs("exalted") ? 0 : (Unit("exalted")?.Change7d ?? double.NaN) / 100;
        double? change = double.IsNaN(cDiv) || double.IsNaN(cEx) || cEx <= -1 ? null : ((1 + cDiv) / (1 + cEx) - 1) * 100;
        return new LeagueRate(dv / ev, chaos, change);
    }

    private bool QualifiesAsMover(PriceLine l)
    {
        if (l.Change7d is not { } c || Math.Abs(c) > MaxMoverPercent) return false;
        if (l.Kind == CategoryKind.Item) return (l.Listings ?? 0) >= MinMoverListings;
        var volDiv = UnitValue("divine") is { } d and > 0 && l.VolumePrimary is { } v ? v / d : 0;
        return volDiv >= MinMoverVolumeDivine;
    }

    public IReadOnlyList<PriceLine> Risers(int n = 3) => _data.Values.SelectMany(d => d.Lines).Where(l => QualifiesAsMover(l) && l.Change7d > 0).OrderByDescending(l => l.Change7d).Take(n).ToList();
    public IReadOnlyList<PriceLine> Fallers(int n = 3) => _data.Values.SelectMany(d => d.Lines).Where(l => QualifiesAsMover(l) && l.Change7d < 0).OrderBy(l => l.Change7d).Take(n).ToList();

    public IReadOnlyList<PriceLine> MostTraded(int n = 3) =>
        ExchangeLines.Where(l => l.VolumePrimary is > 0 && l.Primary > 0).OrderByDescending(l => l.VolumePrimary).Take(n).ToList();

    /// <summary>Approximate units traded (volume in primary currency divided by the unit price).</summary>
    public static double UnitsTraded(PriceLine l) => l.VolumePrimary is { } v && l.Primary > 0 ? v / l.Primary : 0;

    public int PricedCount => _data.Values.Sum(d => d.Lines.Count);
    public int TradedCount => ExchangeLines.Count(l => l.VolumePrimary is > 0);

    public PriceLine? MostValuable => _data.Values.SelectMany(d => d.Lines).OrderByDescending(l => l.Primary).FirstOrDefault();

    public IReadOnlyList<PriceLine> Search(string query, int max = 80)
    {
        query = query.Trim();
        if (query.Length < 2) return Array.Empty<PriceLine>();
        return _data.Values.SelectMany(d => d.Lines)
            .Where(l => l.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || (l.BaseType?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
            .OrderByDescending(l => l.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase)).ThenByDescending(l => l.Primary).Take(max).ToList();
    }

    public PriceLine? FindByName(string name) =>
        _data.Values.SelectMany(d => d.Lines).Where(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).OrderByDescending(l => l.Listings ?? 0).FirstOrDefault();
}
