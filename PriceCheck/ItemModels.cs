namespace PoE2Modpack.PriceCheck;

public enum ModKind { Implicit, Explicit, Rune, Enchant, Desecrated, Fractured, Crafted, Pseudo }

/// <summary>Other = anything that can be searched by its name alone: stackable items without an exchange listing, quest items, unknown rarities.</summary>
public enum ItemKind { Equipment, Currency, Gem, Waystone, Tablet, Other }

/// <summary>One number on a mod line: the rolled value and (advanced copy only) the possible range.</summary>
public sealed record ModValue(double Value, double? RangeMin, double? RangeMax);

public sealed class ModLine
{
    public ModKind Kind { get; init; } = ModKind.Explicit;
    public string Raw { get; init; } = "";
    /// <summary>Line with numbers replaced by '#' and '+' before '#' removed. Used to look up the stat.</summary>
    public string Normalised { get; init; } = "";
    public List<ModValue> Values { get; init; } = new();
    public int? Tier { get; init; }
    public string? Affix { get; init; }        // "Prefix" | "Suffix" | null
    public string? AffixName { get; init; }
    public string? Tags { get; init; }
    public StatMatch? Match { get; set; }
    /// <summary>0..1 position of the rolled value inside its range (advanced copy only).</summary>
    public double? RollQuality =>
        Values.Count > 0 && Values[0].RangeMin is { } lo && Values[0].RangeMax is { } hi && hi != lo
            ? Math.Clamp((Values[0].Value - lo) / (hi - lo), 0, 1) : null;
}

public sealed class ParsedItem
{
    public string RawText { get; init; } = "";
    public string ItemClass { get; set; } = "";
    public string Rarity { get; set; } = "";
    public string Name { get; set; } = "";
    public string BaseType { get; set; } = "";
    public int? ItemLevel { get; set; }
    public int? RequiredLevel { get; set; }
    public int? Quality { get; set; }
    public bool Corrupted { get; set; }
    public bool Mirrored { get; set; }
    public bool Unidentified { get; set; }
    public string? Note { get; set; }
    public List<KeyValuePair<string, string>> Properties { get; } = new();
    public List<ModLine> Mods { get; } = new();
    public bool HasAdvancedInfo => Mods.Any(m => m.Tier is not null || m.Affix is not null);
    public bool IsUnique => Rarity == "Unique";

    public ItemKind Kind { get; set; } = ItemKind.Equipment;
    /// <summary>Exchange id for stackable items (currency, omens, uncut gems), e.g. "divine".</summary>
    public string? TradeTag { get; set; }
    public int? StackSize { get; set; }
    public int? WaystoneTier { get; set; }
    public int? GemLevel { get; set; }

    /// <summary>First number in a property value such as "+34% (augmented)" -> 34.</summary>
    public double? NumberProperty(string key)
    {
        foreach (var (k, v) in Properties)
            if (k.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                var m = System.Text.RegularExpressions.Regex.Match(v, @"-?\d+(?:\.\d+)?");
                if (m.Success) return double.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture);
            }
        return null;
    }
}
