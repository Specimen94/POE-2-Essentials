using System.Text.Json.Nodes;

namespace PoE2Modpack.PriceCheck;

public enum SearchMode { Exact, Close, Broad }

/// <summary>One editable stat filter shown under the item.</summary>
public sealed class FilterRow
{
    public required ModLine Mod { get; init; }
    public bool Enabled { get; set; }
    /// <summary>The person ticked or unticked this row themselves; changing the search mode then leaves it alone.</summary>
    public bool Touched { get; set; }
    public double? Min { get; set; }
    public double? Max { get; set; }
    /// <summary>A combined value (for example total resistance) rather than one line of the item.</summary>
    public bool IsTotal { get; init; }
    public bool Usable => Mod.Match is { } m && m.IdsFor(Mod.Kind).Count > 0;
}

public sealed class TradeOptions
{
    public string Status { get; set; } = "securable";   // securable (instant buyout) | online | available | any
    public string? Currency { get; set; }               // trade price option, e.g. "exalted"
    public string? Indexed { get; set; }                // e.g. "1week"
    public bool MatchBase { get; set; } = true;
    public int? MinItemLevel { get; set; }
    public bool MatchCorrupted { get; set; }
    /// <summary>Show one listing per seller account, so one seller with many listings cannot set the price.</summary>
    public bool CollapseAccounts { get; set; } = true;

    // crafting-base mode
    public string? Rarity { get; set; }       // "nonunique" | "normal" | "magic" | "rare"
    public bool? RequireCorrupted { get; set; }   // false = exclude corrupted
    public bool? RequireMirrored { get; set; }    // false = exclude mirrored

    // gems
    public int? MinGemLevel { get; set; }
    public int? MaxGemLevel { get; set; }
    public int? MinQuality { get; set; }

    // waystones
    public bool WaystoneCategory { get; set; }
    public int? MinTier { get; set; }
    public int? MaxTier { get; set; }
}

/// <summary>A property filter: a waystone's pack size, an armour's defence, a weapon's damage per second. FilterId is the key under
/// the filter group named by <see cref="Group"/> (map_filters or equipment_filters).</summary>
public sealed class PropertyRow
{
    public required string Label { get; init; }
    public required string FilterId { get; init; }
    public double Value { get; init; }
    public bool Enabled { get; set; }
    public double? Min { get; set; }
    public string Group { get; init; } = "map_filters";
    /// <summary>Decimal places kept in the minimum (0 for whole numbers).</summary>
    public int Decimals { get; init; }
    /// <summary>False for values that must match exactly, such as socket counts.</summary>
    public bool UseSlack { get; init; } = true;
}

/// <summary>Builds the JSON body for POST /api/trade2/search/{league}. Written from the public API shape.</summary>
public static class TradeQuery
{
    public static double Slack(SearchMode m) => m switch { SearchMode.Exact => 0, SearchMode.Close => 0.10, _ => 0.25 };

    /// <summary>The item's own lines, followed (when the stat data is given) by combined totals such as total resistance, unticked.</summary>
    public static List<FilterRow> DefaultRows(ParsedItem item, SearchMode mode, StatDatabase? db)
    {
        var rows = DefaultRows(item, mode);
        if (db is null) return rows;
        // Open prefix / suffix slots: offered in every mode but never ticked by themselves (tick them to ask for items with that much room to craft).
        rows.AddRange(OpenSlotRows(item, db, tickWhenFound: false));
        foreach (var t in PseudoStats.Compute(item))
        {
            var mod = new ModLine { Kind = ModKind.Pseudo, Raw = $"{t.Label}: {t.Total.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}  (from {t.Lines} lines)", Normalised = t.StatText, Values = { new ModValue(t.Total, null, null) } };
            mod.Match = db.Find(mod);
            if (mod.Match is null) continue;
            var row = new FilterRow { Mod = mod, IsTotal = true };
            ApplyMode(row, mode);
            rows.Add(row);
        }
        return rows;
    }

    public static List<FilterRow> DefaultRows(ParsedItem item, SearchMode mode)
    {
        var rows = new List<FilterRow>();
        foreach (var mod in item.Mods)
        {
            var row = new FilterRow { Mod = mod };
            if (row.Usable)
            {
                row.Enabled = DefaultTick(item, mod, mode);
                ApplyMode(row, mode);
            }
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>Whether a line is ticked when the item is first shown. Real affixes are preselected; implicits and runes stay off unless ticked,
    /// except on a unique in Exact mode, where every usable line is ticked, and on an unidentified unique, whose implicit is all there is to go by.</summary>
    public static bool DefaultTick(ParsedItem item, ModLine mod, SearchMode mode)
    {
        if (item.IsUnique && mode == SearchMode.Exact) return true;
        if (item.IsUnique && item.Unidentified && mod.Kind == ModKind.Implicit) return true;
        return mod.Kind is ModKind.Explicit or ModKind.Desecrated or ModKind.Fractured or ModKind.Crafted
               && (mod.Tier is null || mod.Tier <= 3);
    }

    /// <summary>After the search mode changed: re-applies the default ticks to every line the person has not touched themselves.
    /// This is what ticks all lines of a unique when Exact is chosen, and puts them back when another mode is chosen.</summary>
    public static void SyncTicks(IEnumerable<FilterRow> rows, ParsedItem item, SearchMode mode)
    {
        foreach (var r in rows)
            if (r.Usable && !r.IsTotal && !r.Touched && r.Mod.Kind != ModKind.Pseudo) r.Enabled = DefaultTick(item, r.Mod, mode);
    }

    /// <summary>Recomputes min/max from the rolled value. Lower-is-better stats get a max instead of a min.</summary>
    public static void ApplyMode(FilterRow row, SearchMode mode)
    {
        var match = row.Mod.Match;
        if (match is null || match.IsOption || row.Mod.Values.Count == 0) { row.Min = row.Max = null; return; }
        double v = row.Mod.Values[0].Value;
        if (match.Negate) v = -v;
        double slack = Slack(mode) * Math.Abs(v);
        if (match.Better >= 0) { row.Min = Math.Floor(v - slack); row.Max = null; }
        else { row.Max = Math.Ceiling(v + slack); row.Min = null; }
    }

    /// <summary>Sets the minimum of a property row from its value and the search mode (rounded down, so the item itself always matches).</summary>
    public static void ApplyMode(PropertyRow p, SearchMode mode)
    {
        double raw = p.Value - (p.UseSlack ? Slack(mode) * Math.Abs(p.Value) : 0);
        double scale = Math.Pow(10, p.Decimals);
        p.Min = Math.Floor(raw * scale + 1e-9) / scale;
    }

    public static readonly (string Property, string FilterId)[] WaystoneProperties =
    {
        ("Revives Available", "map_revives"), ("Pack Size", "map_packsize"), ("Magic Monsters", "map_magic_monsters"),
        ("Rare Monsters", "map_rare_monsters"), ("Waystone Drop Chance", "map_bonus"), ("Item Rarity", "map_iir")
    };

    public static List<PropertyRow> WaystonePropertyRows(ParsedItem item, SearchMode mode)
    {
        var rows = new List<PropertyRow>();
        foreach (var (prop, id) in WaystoneProperties)
            if (item.NumberProperty(prop) is { } v)
                { var row = new PropertyRow { Label = $"{prop}: {v:0.##}", FilterId = id, Value = v }; ApplyMode(row, mode); rows.Add(row); }
        return rows;
    }

    /// <summary>Rows for the open (empty) prefix and suffix slots of a magic or rare item: the minimum is the number of open slots.
    /// Needs the advanced copy (it says which line is a prefix and which a suffix).</summary>
    public static List<FilterRow> OpenSlotRows(ParsedItem item, StatDatabase db, bool tickWhenFound)
    {
        var rows = new List<FilterRow>();
        int? maxAffix = item.Rarity switch { "Rare" => 3, "Magic" => 1, _ => null };
        if (maxAffix is not { } max || !item.HasAdvancedInfo) return rows;
        foreach (var (affix, text) in new[] { ("Prefix", "# Empty Prefix Modifiers"), ("Suffix", "# Empty Suffix Modifiers") })
        {
            int used = item.Mods.Count(m => m.Affix == affix);
            int open = Math.Max(0, max - used);
            if (open == 0) continue;
            var mod = new ModLine { Kind = ModKind.Pseudo, Raw = $"{open} open {affix.ToLowerInvariant()} slot{(open > 1 ? "s" : "")}", Normalised = text, Values = { new ModValue(open, null, null) } };
            mod.Match = db.Find(mod);
            rows.Add(new FilterRow { Mod = mod, Enabled = tickWhenFound && mod.Match is not null, Min = open });
        }
        return rows;
    }

    /// <summary>Crafting-base mode: look for the same base with a high enough item level and as many open affixes as this item has.
    /// Existing mods stay available but unticked.</summary>
    public static List<FilterRow> CraftingRows(ParsedItem item, StatDatabase db)
    {
        var rows = OpenSlotRows(item, db, tickWhenFound: true);
        foreach (var mod in item.Mods)
        {
            var row = new FilterRow { Mod = mod };
            if (row.Usable) ApplyMode(row, SearchMode.Close);
            rows.Add(row);
        }
        return rows;
    }

    private static JsonObject Filter(FilterRow r)
    {
        var match = r.Mod.Match!;
        var ids = match.IdsFor(r.Mod.Kind);
        JsonObject Make(string id)
        {
            var f = new JsonObject { ["id"] = id, ["disabled"] = false };
            if (match.IsOption && match.OptionValue is { } opt) f["value"] = new JsonObject { ["option"] = opt };
            else
            {
                var val = new JsonObject();
                if (r.Min is { } mn) val["min"] = mn;
                if (r.Max is { } mx) val["max"] = mx;
                if (val.Count > 0) f["value"] = val;
            }
            return f;
        }
        return new JsonObject { ["ids"] = new JsonArray(ids.Select(i => (JsonNode)Make(i)).ToArray()) };
    }

    public static JsonObject Build(ParsedItem item, IEnumerable<FilterRow> rows, TradeOptions opt, IEnumerable<PropertyRow>? props = null)
    {
        var andFilters = new JsonArray();
        var groups = new JsonArray();
        foreach (var r in rows.Where(r => r.Enabled && r.Usable))
        {
            var ids = (JsonArray)Filter(r)["ids"]!;
            if (ids.Count == 1) andFilters.Add(ids[0]!.DeepClone());
            else
                // local and global variants of one stat: require at least one of them to match
                groups.Add(new JsonObject { ["type"] = "count", ["value"] = new JsonObject { ["min"] = 1 }, ["filters"] = ids.DeepClone() });
        }

        var stats = new JsonArray { new JsonObject { ["type"] = "and", ["filters"] = andFilters } };
        foreach (var g in groups) stats.Add(g!.DeepClone());

        var filters = new JsonObject();
        var typeFilters = new JsonObject();
        if (opt.MinItemLevel is { } il) typeFilters["ilvl"] = new JsonObject { ["min"] = il };
        if (opt.MinQuality is { } q) typeFilters["quality"] = new JsonObject { ["min"] = q };
        if (item.Unidentified && string.IsNullOrEmpty(opt.Rarity) && item.Rarity is "Normal" or "Magic" or "Rare" or "Unique")
            typeFilters["rarity"] = new JsonObject { ["option"] = item.Rarity.ToLowerInvariant() };
        if (opt.WaystoneCategory) typeFilters["category"] = new JsonObject { ["option"] = "map.waystone" };
        if (!string.IsNullOrEmpty(opt.Rarity)) typeFilters["rarity"] = new JsonObject { ["option"] = opt.Rarity };
        if (typeFilters.Count > 0) filters["type_filters"] = new JsonObject { ["filters"] = typeFilters };

        var trade = new JsonObject();
        if (!string.IsNullOrEmpty(opt.Currency)) trade["price"] = new JsonObject { ["option"] = opt.Currency };
        if (!string.IsNullOrEmpty(opt.Indexed)) trade["indexed"] = new JsonObject { ["option"] = opt.Indexed };
        if (opt.CollapseAccounts) trade["collapse"] = new JsonObject { ["option"] = "true" };
        if (trade.Count > 0) filters["trade_filters"] = new JsonObject { ["filters"] = trade };

        var misc = new JsonObject();
        if (opt.RequireCorrupted is { } rc) misc["corrupted"] = new JsonObject { ["option"] = rc ? "true" : "false" };
        else if (opt.MatchCorrupted) misc["corrupted"] = new JsonObject { ["option"] = item.Corrupted ? "true" : "false" };
        if (item.Unidentified) misc["identified"] = new JsonObject { ["option"] = "false" };
        if (opt.RequireMirrored is { } rm) misc["mirrored"] = new JsonObject { ["option"] = rm ? "true" : "false" };
        if (opt.MinGemLevel is not null || opt.MaxGemLevel is not null)
        {
            var gl = new JsonObject();
            if (opt.MinGemLevel is { } a) gl["min"] = a;
            if (opt.MaxGemLevel is { } b) gl["max"] = b;
            misc["gem_level"] = gl;
        }
        if (misc.Count > 0) filters["misc_filters"] = new JsonObject { ["filters"] = misc };

        var map = new JsonObject();
        if (opt.MinTier is not null || opt.MaxTier is not null)
        {
            var tier = new JsonObject();
            if (opt.MinTier is { } a) tier["min"] = a;
            if (opt.MaxTier is { } b) tier["max"] = b;
            map["map_tier"] = tier;
        }
        foreach (var g in (props ?? Enumerable.Empty<PropertyRow>()).Where(p => p.Enabled && p.Min is not null).GroupBy(p => p.Group))
        {
            var target = g.Key == "map_filters" ? map : new JsonObject();
            foreach (var p in g) target[p.FilterId] = new JsonObject { ["min"] = p.Min!.Value };
            if (g.Key != "map_filters") filters[g.Key] = new JsonObject { ["filters"] = target };
        }
        if (map.Count > 0) filters["map_filters"] = new JsonObject { ["filters"] = map };

        var query = new JsonObject { ["status"] = new JsonObject { ["option"] = opt.Status }, ["stats"] = stats, ["filters"] = filters };
        if (item.IsUnique && item.Name.Length > 0 && !item.Unidentified) query["name"] = item.Name;
        if (item.Kind == ItemKind.Gem) query["type"] = item.BaseType;
        else if (item.Kind != ItemKind.Waystone && (item.IsUnique || opt.MatchBase) && item.BaseType.Length > 0) query["type"] = item.BaseType;

        return new JsonObject { ["query"] = query, ["sort"] = new JsonObject { ["price"] = "asc" } };
    }
}
