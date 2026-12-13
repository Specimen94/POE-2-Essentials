namespace PoE2Modpack.PriceCheck;

/// <summary>What the trade stat data needs to know about an item to pick between stats that share the same text
/// (for example "# to Spirit" on armour and on a ring use different trade ids).</summary>
public sealed record ItemContext(string? Category, string? Rarity, string? RefName)
{
    /// <summary>Category names used by the stat data. They follow the data, not the game's wording, so they are fixed strings.</summary>
    private static readonly Dictionary<string, string> ByClass = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Body Armours"] = "Body Armour", ["Helmets"] = "Helmet", ["Gloves"] = "Gloves", ["Boots"] = "Boots",
        ["Shields"] = "Shield", ["Tower Shields"] = "Tower Shield", ["Crest Shields"] = "Crest Shield", ["Targes"] = "Targe",
        ["Bucklers"] = "Buckler", ["Foci"] = "Focus", ["Amulets"] = "Amulet", ["Rings"] = "Ring", ["Belts"] = "Belt",
        ["Quivers"] = "Quiver", ["Claws"] = "Claw", ["Daggers"] = "Dagger", ["Wands"] = "Wand", ["Sceptres"] = "Sceptre",
        ["Staves"] = "Staff", ["Quarterstaves"] = "Warstaff", ["Bows"] = "Bow", ["Crossbows"] = "Crossbow", ["Spears"] = "Spear",
        ["Flails"] = "Flail", ["Talismans"] = "Talisman", ["Traps"] = "TrapTool", ["Fishing Rods"] = "Fishing Rod",
        ["One Hand Swords"] = "One Hand Sword", ["Two Hand Swords"] = "Two Hand Sword",
        ["One Hand Axes"] = "One Hand Axe", ["Two Hand Axes"] = "Two Hand Axe",
        ["One Hand Maces"] = "One Hand Mace", ["Two Hand Maces"] = "Two Hand Mace",
        ["Life Flasks"] = "Flask", ["Mana Flasks"] = "Flask", ["Charms"] = "Charm",
        ["Jewels"] = "Jewel", ["Abyss Jewels"] = "Abyss Jewel", ["Waystones"] = "Waystone", ["Tablet"] = "TowerAugment",
        ["Relics"] = "Relic", ["Small Relics"] = "Sanctum Relic", ["Medium Relics"] = "Sanctum Relic", ["Large Relics"] = "Sanctum Relic",
        ["Sanctified Relics"] = "Sanctum Relic", ["Skill Gems"] = "Skill Gem", ["Support Gems"] = "Support Gem",
        ["Uncut Skill Gems"] = "UncutSkillGem", ["Uncut Support Gems"] = "UncutSkillGem", ["Uncut Spirit Gems"] = "UncutSkillGem",
        ["Wombgifts"] = "BrequelFruit", ["Augment"] = "Augment", ["Currency"] = "Currency", ["Stackable Currency"] = "Currency"
    };

    private static readonly HashSet<string> OneHandedMelee = new() { "One Hand Axe", "One Hand Mace", "One Hand Sword", "Claw", "Dagger", "Rune Dagger", "Spear", "Flail" };
    private static readonly HashSet<string> TwoHandedMelee = new() { "Two Hand Axe", "Two Hand Mace", "Two Hand Sword", "Warstaff", "Talisman" };
    private static readonly HashSet<string> Weapons = new(OneHandedMelee.Concat(TwoHandedMelee).Concat(new[] { "Sceptre", "Wand", "Bow", "Crossbow", "TrapTool", "Staff", "Fishing Rod" }));
    private static readonly HashSet<string> Armours = new() { "Body Armour", "Boots", "Gloves", "Helmet", "Shield", "Focus", "Buckler", "Tower Shield", "Targe", "Crest Shield" };

    /// <summary>The category the stat data uses for a game item class line ("Body Armours" gives "Body Armour"), or null when unknown.</summary>
    public static string? CategoryForClass(string? itemClass, string? baseType = null)
    {
        if (string.IsNullOrWhiteSpace(itemClass) || !ByClass.TryGetValue(itemClass.Trim(), out var cat)) return null;
        if (cat == "TowerAugment" && baseType?.Contains("Overseer", StringComparison.OrdinalIgnoreCase) == true) return "Overseer Tablet";
        return cat;
    }

    public static ItemContext From(ParsedItem item) =>
        new(CategoryForClass(item.ItemClass, item.BaseType), string.IsNullOrEmpty(item.Rarity) ? null : item.Rarity,
            item.IsUnique && !string.IsNullOrEmpty(item.Name) ? item.Name : item.BaseType);

    /// <summary>Whether an item category satisfies a test value of the stat data. "WEAPON" and "ARMOUR" stand for groups of categories.</summary>
    public static bool CategoryMatches(string? actual, string expected)
    {
        if (actual is null) return false;
        return expected switch
        {
            "WEAPON" => Weapons.Contains(actual),
            "ARMOUR" => Armours.Contains(actual),
            _ => string.Equals(expected, actual, StringComparison.Ordinal)
        };
    }
}
