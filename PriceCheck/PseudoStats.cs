using System.Globalization;
using System.Text.RegularExpressions;

namespace PoE2Modpack.PriceCheck;

/// <summary>A combined value the trade site can filter on, worked out from several lines of an item (for example the three
/// elemental resistances added together).</summary>
public sealed record PseudoTotal(string Label, string StatText, double Total, int Lines);

/// <summary>Adds up related mod lines into the totals the trade site offers as "pseudo" stats. Which lines count towards which
/// total is written out below from the game's wording; it is a best reading of how the site totals them and is not checked against
/// the live site.</summary>
public static class PseudoStats
{
    // normalised line text -> (elemental resistances granted, chaos resistance granted)
    private static readonly Dictionary<string, (int Ele, int Chaos)> Resistances = new(StringComparer.OrdinalIgnoreCase)
    {
        ["#% to Fire Resistance"] = (1, 0), ["#% to Cold Resistance"] = (1, 0), ["#% to Lightning Resistance"] = (1, 0),
        ["#% to all Elemental Resistances"] = (3, 0), ["#% to All Resistances"] = (3, 1), ["#% to Chaos Resistance"] = (0, 1),
        ["#% to Fire and Cold Resistances"] = (2, 0), ["#% to Fire and Lightning Resistances"] = (2, 0), ["#% to Cold and Lightning Resistances"] = (2, 0),
        ["#% to Fire and Chaos Resistances"] = (1, 1), ["#% to Cold and Chaos Resistances"] = (1, 1), ["#% to Lightning and Chaos Resistances"] = (1, 1)
    };

    private static readonly Dictionary<string, int> Attributes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["# to Strength"] = 1, ["# to Dexterity"] = 1, ["# to Intelligence"] = 1, ["# to all Attributes"] = 3,
        ["# to Strength and Dexterity"] = 2, ["# to Strength and Intelligence"] = 2, ["# to Dexterity and Intelligence"] = 2
    };

    private static bool Counts(ModLine m) => m.Kind is ModKind.Explicit or ModKind.Fractured or ModKind.Crafted or ModKind.Desecrated or ModKind.Implicit && m.Values.Count > 0;

    public static List<PseudoTotal> Compute(ParsedItem item)
    {
        var result = new List<PseudoTotal>();
        double ele = 0, all = 0; int eleLines = 0, allLines = 0;
        double attrs = 0; int attrLines = 0;
        double life = 0, mana = 0; int lifeLines = 0, manaLines = 0;

        foreach (var m in item.Mods.Where(Counts))
        {
            double v = m.Values[0].Value;
            var key = m.Normalised;
            if (Resistances.TryGetValue(key, out var r))
            {
                if (r.Ele > 0) { ele += v * r.Ele; eleLines++; }
                all += v * (r.Ele + r.Chaos); allLines++;
            }
            else if (Attributes.TryGetValue(key, out var a)) { attrs += v * a; attrLines++; }
            else if (key.Equals("# to maximum Life", StringComparison.OrdinalIgnoreCase)) { life += v; lifeLines++; }
            else if (key.Equals("# to maximum Mana", StringComparison.OrdinalIgnoreCase)) { mana += v; manaLines++; }
        }

        // A total is only worth a filter of its own when it combines at least two lines; one line is already filtered by itself.
        if (eleLines >= 2 || (eleLines == 1 && allLines >= 2)) result.Add(new("Total elemental resistance", "#% total Elemental Resistance", ele, eleLines));
        if (allLines >= 2) result.Add(new("Total resistance (with chaos)", "#% total Resistance", all, allLines));
        if (attrLines >= 2) result.Add(new("Total attributes", "# total to Attributes", attrs, attrLines));
        if (lifeLines >= 2) result.Add(new("Total maximum life", "# total maximum Life", life, lifeLines));
        if (manaLines >= 2) result.Add(new("Total maximum mana", "# total maximum Mana", mana, manaLines));
        return result;
    }
}

/// <summary>Filters for the numbers printed on the item itself (defences, weapon damage, sockets), as opposed to its modifiers.</summary>
public static class ItemProperties
{
    private static readonly Regex Range = new(@"(-?\d+(?:\.\d+)?)\s*-\s*(-?\d+(?:\.\d+)?)", RegexOptions.Compiled);

    private static double Avg(string value) =>
        Range.Matches(value).Sum(m => (double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)) / 2);

    private static string? Prop(ParsedItem item, string key) => item.Properties.FirstOrDefault(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;

    private static readonly string[] NoUsefulQuality = { "Ring", "Amulet", "Belt", "Jewel", "Waystone", "Tablet", "Relic", "Gem", "Currency", "Rune", "Soul Core", "Talisman", "Omen", "Essence" };

    /// <summary>The quality to search for by default: only quality above 20 ("exceptional") is a selling point, on weapons, armour, flasks and charms,
    /// and not on rare items (their price rests on the modifiers). Charms with 10 or more count too. Null = leave quality out of the search.</summary>
    public static int? DefaultQuality(ParsedItem item)
    {
        if (item.Kind != ItemKind.Equipment || item.Quality is not { } q) return null;
        if (NoUsefulQuality.Any(w => item.ItemClass.Contains(w, StringComparison.OrdinalIgnoreCase))) return null;
        if (item.ItemClass.Contains("Charm", StringComparison.OrdinalIgnoreCase)) return q >= 10 ? q : null;
        return q > 20 && item.Rarity != "Rare" ? q : null;
    }

    public static List<PropertyRow> Rows(ParsedItem item, SearchMode mode)
    {
        var rows = new List<PropertyRow>();
        if (item.Kind != ItemKind.Equipment) return rows;
        void Add(string label, string id, double v, int decimals = 0, bool slack = true)
        {
            if (v <= 0) return;
            var row = new PropertyRow { Label = $"{label}: {v.ToString("0.##", CultureInfo.InvariantCulture)}", FilterId = id, Value = v, Group = "equipment_filters", Decimals = decimals, UseSlack = slack };
            TradeQuery.ApplyMode(row, mode);
            rows.Add(row);
        }

        if (item.NumberProperty("Armour") is { } ar) Add("Armour", "ar", ar);
        if (item.NumberProperty("Evasion Rating") is { } ev) Add("Evasion", "ev", ev);
        if (item.NumberProperty("Energy Shield") is { } es) Add("Energy shield", "es", es);
        if (item.NumberProperty("Block Chance") is { } bl) Add("Block chance", "block", bl);
        if (item.NumberProperty("Spirit") is { } sp) Add("Spirit", "spirit", sp);

        if (item.NumberProperty("Attacks per Second") is { } aps && aps > 0)
        {
            double phys = Prop(item, "Physical Damage") is { } pd ? Avg(pd) : 0;
            double elem = (Prop(item, "Elemental Damage") is { } ed ? Avg(ed) : 0)
                          + new[] { "Fire Damage", "Cold Damage", "Lightning Damage" }.Sum(k => Prop(item, k) is { } x ? Avg(x) : 0);
            Add("Physical DPS", "pdps", Math.Round(phys * aps, 1), 1);
            Add("Elemental DPS", "edps", Math.Round(elem * aps, 1), 1);
            Add("Total DPS", "dps", Math.Round((phys + elem) * aps, 1), 1);
            if (item.NumberProperty("Critical Hit Chance") is { } crit) Add("Crit chance", "crit", crit, 2);
            Add("Attacks per second", "aps", aps, 2);
        }

        if (Prop(item, "Sockets") is { } sockets)
        {
            int n = sockets.Split(' ', StringSplitOptions.RemoveEmptyEntries).Count(t => t.Length == 1 && char.IsLetter(t[0]));
            Add("Rune sockets (total)", "rune_sockets", n, 0, slack: false);
        }
        return rows;
    }
}
