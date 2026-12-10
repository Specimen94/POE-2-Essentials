using System.Text.Json;

namespace PoE2Modpack.PriceCheck;

/// <summary>A mod line matched to trade stat ids. Ids are grouped by kind ("explicit", "rune", …); several ids per kind
/// usually mean a local and a global variant of the same stat.</summary>
public sealed record StatMatch(string Ref, int Better, bool Negate, int? OptionValue, bool IsOption,
                               IReadOnlyDictionary<string, IReadOnlyList<string>> Ids)
{
    public IReadOnlyList<string> IdsFor(ModKind kind)
    {
        var key = kind switch
        {
            ModKind.Implicit => "implicit", ModKind.Rune => "rune", ModKind.Enchant => "enchant", ModKind.Desecrated => "desecrated",
            ModKind.Fractured => "fractured", ModKind.Crafted => "crafted", ModKind.Pseudo => "pseudo", _ => "explicit"
        };
        if (Ids.TryGetValue(key, out var ids)) return ids;
        // Fall back to explicit ids, which share the stat hash with most other kinds.
        return key != "explicit" && Ids.TryGetValue("explicit", out var ex) ? ex.Select(i => key + i[(i.IndexOf('.'))..]).ToList() : Array.Empty<string>();
    }
}

/// <summary>Stat text → trade ids, loaded from the bundled Exiled Exchange 2 data (MIT, see data/trade/LICENSE-ExiledExchange2.txt).</summary>
public sealed class StatDatabase
{
    private readonly Dictionary<string, List<StatMatch>> _byText = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<string> BaseTypes { get; private set; } = Array.Empty<string>();
    /// <summary>Item name -> exchange id (currency, omens, uncut gems, ...).</summary>
    public IReadOnlyDictionary<string, string> TradeTags { get; private set; } = new Dictionary<string, string>();
    public string? FindTag(string name) => TradeTags.TryGetValue(name.Trim(), out var t) ? t : null;
    public int Count => _byText.Count;
    public IEnumerable<string> Texts => _byText.Keys;

    /// <summary>The data that ships with the app.</summary>
    public static string DataDir => Path.Combine(AppContext.BaseDirectory, "data", "trade");

    /// <summary>Where updated data is kept. Only the updater writes here, and only after the new data passed <see cref="StatDataGate"/>.</summary>
    public static string UpdatedDir => Path.Combine(Services.AppPaths.Root, "data", "trade");

    /// <summary>Number of lines that were used / skipped because they could not be understood.</summary>
    public int Rows { get; private set; }
    public int SkippedRows { get; private set; }

    /// <summary>True when this exact normalised stat text is known.</summary>
    public bool HasText(string normalised) => _byText.ContainsKey(normalised);

    /// <summary>All trade ids known for a stat text, in a fixed order, so two databases can be compared. Null when the text is unknown.</summary>
    public string? IdSignature(string normalised) =>
        _byText.TryGetValue(normalised, out var list)
            ? string.Join(";", list.SelectMany(m => m.Ids.SelectMany(kv => kv.Value.Select(id => id))).Distinct().OrderBy(x => x, StringComparer.Ordinal))
            : null;

    /// <summary>Loads updated data when there is some and it is usable, otherwise the data that ships with the app.</summary>
    public static StatDatabase Load()
    {
        if (File.Exists(Path.Combine(UpdatedDir, "stats.ndjson")))
        {
            try { var updated = Load(UpdatedDir); if (updated.Count > 0) return updated; }
            catch (Exception ex) { Services.AppLog.Write("pricecheck", "updated trade data unusable, using the bundled data: " + ex.Message); }
        }
        return Load(DataDir);
    }

    public static StatDatabase Load(string dir)
    {
        var db = new StatDatabase();
        var stats = Path.Combine(dir, "stats.ndjson");
        if (File.Exists(stats))
            foreach (var line in File.ReadLines(stats))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    // Newer data groups related stats as { "resolve": { "strat": ... }, "stats": [ ... ] }. Only the "trivial-merge" strategy
                    // (the same stat from several sources, ids simply combined) is understood. The others choose a stat depending on the
                    // item (for example "only for runes on body armour"), and picking one without that rule would give wrong ids, so they are not loaded.
                    if (root.ValueKind == JsonValueKind.Object && !root.TryGetProperty("ref", out _) && root.TryGetProperty("stats", out var group) && group.ValueKind == JsonValueKind.Array)
                    {
                        var strat = root.TryGetProperty("resolve", out var res) && res.ValueKind == JsonValueKind.Object && res.TryGetProperty("strat", out var st) ? st.GetString() : null;
                        if (strat == "trivial-merge") db.TryAddMerged(group);
                        else { db.UnsupportedGroups++; db.UnsupportedStrategies.Add(strat ?? "(none)"); }
                    }
                    else db.TryAddRow(root);
                }
                catch (JsonException) { db.SkippedRows++; }
            }
        var bases = Path.Combine(dir, "bases.json");
        if (File.Exists(bases))
            try { db.BaseTypes = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(bases)) ?? new(); } catch (JsonException) { }
        var tags = Path.Combine(dir, "trade_tags.json");
        if (File.Exists(tags))
            try { db.TradeTags = new Dictionary<string, string>(JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(tags)) ?? new(), StringComparer.OrdinalIgnoreCase); } catch (JsonException) { }
        return db;
    }

    /// <summary>Groups that were left out because their selection rule is not understood, and which rules those were.</summary>
    public int UnsupportedGroups { get; private set; }
    public SortedSet<string> UnsupportedStrategies { get; } = new();

    private void TryAddRow(JsonElement row, IReadOnlyDictionary<string, IReadOnlyList<string>>? ids = null)
    {
        try { AddRow(row, ids); Rows++; }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or JsonException) { SkippedRows++; }
    }

    private void TryAddMerged(JsonElement group)
    {
        var merged = new Dictionary<string, List<string>>();
        foreach (var inner in group.EnumerateArray())
            if (inner.TryGetProperty("trade", out var t) && t.TryGetProperty("ids", out var idEl) && idEl.ValueKind == JsonValueKind.Object)
                foreach (var p in idEl.EnumerateObject())
                {
                    if (!merged.TryGetValue(p.Name, out var list)) merged[p.Name] = list = new();
                    foreach (var x in p.Value.EnumerateArray()) if (x.GetString() is { } id && !list.Contains(id)) list.Add(id);
                }
        var ids = merged.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value);
        foreach (var inner in group.EnumerateArray()) TryAddRow(inner, ids);
    }

    private void AddRow(JsonElement row, IReadOnlyDictionary<string, IReadOnlyList<string>>? idsOverride = null)
    {
        var trade = row.GetProperty("trade");
        IReadOnlyDictionary<string, IReadOnlyList<string>> ids = idsOverride ?? new Dictionary<string, IReadOnlyList<string>>();
        if (idsOverride is null)
        {
            var own = new Dictionary<string, IReadOnlyList<string>>();
            if (trade.TryGetProperty("ids", out var idEl) && idEl.ValueKind == JsonValueKind.Object)
                foreach (var p in idEl.EnumerateObject()) own[p.Name] = p.Value.EnumerateArray().Select(x => x.GetString()!).ToList();
            ids = own;
        }
        if (ids.Count == 0) return;

        bool isOption = trade.TryGetProperty("option", out var o) && o.ValueKind == JsonValueKind.True;
        int better = row.TryGetProperty("better", out var b) ? b.GetInt32() : 1;
        var refText = row.GetProperty("ref").GetString() ?? "";

        foreach (var m in row.GetProperty("matchers").EnumerateArray())
        {
            var key = m.GetProperty("string").GetString()!.Replace("+#", "#").Trim();
            bool neg = m.TryGetProperty("negate", out var n) && n.ValueKind == JsonValueKind.True;
            int? val = m.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
            if (!_byText.TryGetValue(key, out var list)) _byText[key] = list = new();
            list.Add(new StatMatch(refText, better, neg, val, isOption, ids));
        }
    }

    public StatMatch? Find(ModLine mod)
    {
        if (!_byText.TryGetValue(mod.Normalised, out var list)) return null;
        // prefer a candidate that has ids for this mod's kind
        return list.FirstOrDefault(c => c.IdsFor(mod.Kind).Count > 0) ?? list[0];
    }

    public void Annotate(ParsedItem item) { foreach (var m in item.Mods) m.Match = Find(m); }
}
