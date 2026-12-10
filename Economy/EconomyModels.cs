namespace PoE2Modpack.Economy;

public enum CategoryKind { Exchange, Item }

/// <summary>One browsable category. Key is the "type" value of the poe.ninja API.</summary>
public sealed record CategoryDef(string Key, string Title, string Group, CategoryKind Kind);

public sealed record EconomyLeague(string Id, string Name);

public sealed record PriceLine(
    string Id, string Name, string Category, CategoryKind Kind,
    double Primary,                    // price of one unit, in the primary reference currency of the response
    double? VolumePrimary,             // traded volume, in primary currency (exchange categories)
    int? Listings,                     // current listings (item categories)
    double? Change7d,                  // percent over the sparkline window
    IReadOnlyList<double?> Spark,
    string? Icon, string? TradeId, string? DetailsId, string? BaseType, string? Variant, bool Corrupted);

public sealed record CategoryData(CategoryDef Def, string? PrimaryId, IReadOnlyList<PriceLine> Lines, DateTimeOffset FetchedAt, bool Stale);

public static class EconomyCategories
{
    public static readonly IReadOnlyList<CategoryDef> All = new CategoryDef[]
    {
        new("Currency", "Currency", "General", CategoryKind.Exchange),
        new("Fragments", "Fragments", "General", CategoryKind.Exchange),
        new("Abyss", "Abyssal Bones", "General", CategoryKind.Exchange),
        new("UncutGems", "Uncut Gems", "General", CategoryKind.Exchange),
        new("LineageSupportGems", "Lineage Gems", "General", CategoryKind.Exchange),
        new("Essences", "Essences", "General", CategoryKind.Exchange),
        new("SoulCores", "Soul Cores", "General", CategoryKind.Exchange),
        new("Idols", "Idols", "General", CategoryKind.Exchange),
        new("Runes", "Runes", "General", CategoryKind.Exchange),
        new("Ritual", "Omens", "General", CategoryKind.Exchange),
        new("Expedition", "Expedition", "General", CategoryKind.Exchange),
        new("Delirium", "Liquid Emotions", "General", CategoryKind.Exchange),
        new("Breach", "Catalysts", "General", CategoryKind.Exchange),
        new("Verisium", "Verisium", "General", CategoryKind.Exchange),
        new("UniqueWeapons", "Unique Weapons", "Equipment", CategoryKind.Item),
        new("UniqueArmours", "Unique Armour", "Equipment", CategoryKind.Item),
        new("UniqueAccessories", "Unique Accessories", "Equipment", CategoryKind.Item),
        new("UniqueFlasks", "Unique Flasks", "Equipment", CategoryKind.Item),
        new("UniqueCharms", "Unique Charms", "Equipment", CategoryKind.Item),
        new("UniqueJewels", "Unique Jewels", "Equipment", CategoryKind.Item),
        new("UniqueSanctumRelics", "Unique Relics", "Equipment", CategoryKind.Item),
        new("UniqueTablets", "Unique Tablets", "Atlas", CategoryKind.Item),
        new("PrecursorTablets", "Precursor Tablets", "Atlas", CategoryKind.Item),
    };

    public static CategoryDef? Find(string key) => All.FirstOrDefault(c => c.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
    public static IEnumerable<CategoryDef> Exchange => All.Where(c => c.Kind == CategoryKind.Exchange);
}
