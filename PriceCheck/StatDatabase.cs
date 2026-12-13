using System.Text.Json;

namespace PoE2Modpack.PriceCheck;

/// <summary>One test value of a stat group: nothing (the stat applies to any item), a category/rarity/name, or a category per mod kind.</summary>
public sealed record GroupTest(string? Text, IReadOnlyDictionary<string, string>? ByKind);

/// <summary>A set of alternative stats that share the same text, and the rule that picks one of them for a given item.
/// Strategies: select (item category, then rarity), filter (category, then the text itself), only-type (category per mod kind),
/// with-ref (item name or base).</summary>
public sealed class StatGroupInfo
{
    public string Strategy { get; init; } = "";
    /// <summary>One entry per member stat; null means "applies to any item".</summary>
    public IReadOnlyList<GroupTest?> Tests { get; init; } = Array.Empty<GroupTest?>();
    public IReadOnlyList<IReadOnlyDictionary<string, IReadOnlyList<string>>> MemberIds { get; init; } = Array.Empty<IReadOnlyDictionary<string, IReadOnlyList<string>>>();
}

/// <summary>A mod line matched to trade stat ids. Ids are grouped by kind ("explicit", "rune", …); several ids per kind
/// usually mean a local and a global variant of the same stat.</summary>
public sealed record StatMatch(string Ref, int Better, bool Negate, int? OptionValue, bool IsOption,
                               IReadOnlyDictionary<string, IReadOnlyList<string>> Ids)
{
    /// <summary>Set when this stat is one of several alternatives chosen by item (see <see cref="StatGroupInfo"/>).</summary>
    public StatGroupInfo? Group { get; init; }
    public int GroupIndex { get; init; }

    public static string KeyFor(ModKind kind) => kind switch
    {
        ModKind.Implicit => "implicit", ModKind.Rune => "rune", ModKind.Enchant => "enchant", ModKind.Desecrated => "desecrated",
        ModKind.Fractured => "fractured", ModKind.Crafted => "crafted", ModKind.Pseudo => "pseudo", _ => "explicit"
    };

    public IReadOnlyList<string> IdsFor(ModKind kind)
    {
        var key = KeyFor(kind);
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
                    // Newer data groups related stats as { "resolve": { "strat": ... }, "stats": [ ... ] }. "trivial-merge" combines the ids of
                    // the same stat from several sources. "select", "filter", "only-type" and "with-ref" keep the alternatives and choose one per
                    // item when a line is looked up (see Find). Any other strategy is not understood, and guessing would give wrong ids, so it is not loaded.
                    if (root.ValueKind == JsonValueKind.Object && !root.TryGetProperty("ref", out _) && root.TryGetProperty("stats", out var group) && group.ValueKind == JsonValueKind.Array)
                    {
                        var strat = root.TryGetProperty("resolve", out var res) && res.ValueKind == JsonValueKind.Object && res.TryGetProperty("strat", out var st) ? st.GetString() : null;
                        if (strat == "trivial-merge") db.TryAddMerged(group);
                        else if (strat is "select" or "filter" or "with-ref" or "only-type" && db.TryAddChoice(strat, res, group)) { }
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

    /// <summary>Loads a group whose members are alternatives chosen by item. False when the group is not in the shape this code expects.</summary>
    private bool TryAddChoice(string strat, JsonElement resolve, JsonElement group)
    {
        if (!resolve.TryGetProperty("test", out var testEl) || testEl.ValueKind != JsonValueKind.Array) return false;
        var members = group.EnumerateArray().ToList();
        var tests = new List<GroupTest?>();
        foreach (var t in testEl.EnumerateArray())
        {
            if (t.ValueKind == JsonValueKind.Null) tests.Add(null);
            else if (t.ValueKind == JsonValueKind.String) tests.Add(new GroupTest(t.GetString(), null));
            else if (t.ValueKind == JsonValueKind.Object)
                tests.Add(new GroupTest(null, t.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).ToDictionary(p => p.Name, p => p.Value.GetString()!)));
            else return false;
        }
        if (tests.Count != members.Count || members.Count == 0) return false;

        var memberIds = new List<IReadOnlyDictionary<string, IReadOnlyList<string>>>();
        foreach (var m in members)
        {
            var own = new Dictionary<string, IReadOnlyList<string>>();
            if (m.TryGetProperty("trade", out var tr) && tr.TryGetProperty("ids", out var idEl) && idEl.ValueKind == JsonValueKind.Object)
                foreach (var p in idEl.EnumerateObject()) own[p.Name] = p.Value.EnumerateArray().Select(x => x.GetString()!).ToList();
            memberIds.Add(own);
        }
        var info = new StatGroupInfo { Strategy = strat, Tests = tests, MemberIds = memberIds };
        for (int i = 0; i < members.Count; i++) TryAddRow(members[i], null, info, i);
        return true;
    }

    private void TryAddRow(JsonElement row, IReadOnlyDictionary<string, IReadOnlyList<string>>? ids, StatGroupInfo? group, int index)
    {
        try { AddRow(row, ids, group, index); Rows++; }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or JsonException) { SkippedRows++; }
    }

    private void AddRow(JsonElement row, IReadOnlyDictionary<string, IReadOnlyList<string>>? idsOverride = null, StatGroupInfo? group = null, int groupIndex = 0)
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
            list.Add(new StatMatch(refText, better, neg, val, isOption, ids) { Group = group, GroupIndex = groupIndex });
        }
    }

    /// <summary>The trade stat for a mod line. Where several stats share the text, the item (category, rarity, name) decides which one.
    /// Without an item context the stat that applies to any item is used, when there is one.</summary>
    public StatMatch? Find(ModLine mod, ItemContext? ctx = null)
    {
        if (!_byText.TryGetValue(mod.Normalised, out var list)) return null;
        var plain = list.Where(c => c.Group is null).ToList();
        var grouped = list.Where(c => c.Group is not null).ToList();
        if (grouped.Count > 0 && Resolve(grouped, mod.Kind, ctx) is { } chosen) return chosen;
        if (plain.Count == 0) return null;
        // prefer a candidate that has ids for this mod's kind
        return plain.FirstOrDefault(c => c.IdsFor(mod.Kind).Count > 0) ?? plain[0];
    }

    /// <summary>Picks one member of a stat group for an item. Returns null when the rule finds no member (the stat is then left out
    /// rather than given a wrong id).</summary>
    public static StatMatch? Resolve(IReadOnlyList<StatMatch> candidates, ModKind kind, ItemContext? ctx)
    {
        var group = candidates[0].Group!;
        var key = StatMatch.KeyFor(kind);
        int n = group.MemberIds.Count;
        // Members that have ids for this kind of mod. When none has (a kind the data does not list), the explicit ids stand in for it.
        var onTrade = Enumerable.Range(0, n).Where(i => group.MemberIds[i].ContainsKey(key)).ToList();
        if (onTrade.Count == 0) { key = "explicit"; onTrade = Enumerable.Range(0, n).Where(i => group.MemberIds[i].ContainsKey(key)).ToList(); }
        if (onTrade.Count == 0) return null;
        StatMatch? Member(int index) => candidates.FirstOrDefault(c => c.GroupIndex == index);
        if (onTrade.Count == 1) return Member(onTrade[0]);

        var tests = onTrade.Select(i => group.Tests[i]).ToList();
        bool CatIs(GroupTest? t) => t?.Text is { } text && ItemContext.CategoryMatches(ctx?.Category, text);
        int First(Func<GroupTest?, bool> pred) { for (int i = 0; i < tests.Count; i++) if (pred(tests[i])) return i; return -1; }

        switch (group.Strategy)
        {
            case "select":
            {
                int idx = First(CatIs);                                                                   // exact category first
                if (idx < 0 && ctx?.Rarity is { } r) idx = First(t => t?.Text is { } x && x == r);       // then rarity
                if (idx < 0) idx = First(t => t is null);                                                 // then "any item"
                return idx < 0 ? null : Member(onTrade[idx]);
            }
            case "filter":
            {
                var hits = Enumerable.Range(0, tests.Count).Where(i => CatIs(tests[i])).ToList();
                if (hits.Count == 0) hits = Enumerable.Range(0, tests.Count).Where(i => tests[i] is null).ToList();
                foreach (var i in hits) if (Member(onTrade[i]) is { } m) return m;                       // the member must carry this very text
                return null;
            }
            case "only-type":
            {
                int idx = First(t => t?.ByKind is { } d && d.TryGetValue(key, out var cat) && ItemContext.CategoryMatches(ctx?.Category, cat));
                if (idx < 0) idx = First(t => t is null);
                return idx < 0 ? null : Member(onTrade[idx]);
            }
            case "with-ref":
            {
                int idx = ctx?.RefName is { } rn ? First(t => t?.Text == rn) : -1;
                if (idx < 0) idx = First(t => t is null);
                return idx < 0 ? null : Member(onTrade[idx]);
            }
        }
        return null;
    }

    public void Annotate(ParsedItem item)
    {
        var ctx = ItemContext.From(item);
        foreach (var m in item.Mods) m.Match = Find(m, ctx);
    }
}
