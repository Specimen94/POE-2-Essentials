using System.Text.RegularExpressions;

namespace PoE2Modpack.Theming;

/// <summary>Path of Building's text colours (taken from PoB's colour codes and checked against screenshots).</summary>
public static class PobPalette
{
    public const string Normal = "#C8C8C8", Magic = "#8888FF", Rare = "#FFFF77", Unique = "#AF6025", Relic = "#60C060",
        Gem = "#1AA29B", Currency = "#AA9E82", Crafted = "#B8DAF1", Custom = "#5CF0BB", Warning = "#FF9922",
        Positive = "#33FF77", Negative = "#DD0022", Corrupted = "#D20000",
        Strength = "#E05030", Dexterity = "#33FF77", Intelligence = "#7070FF",
        Life = "#E05030", Mana = "#7070FF", EnergyShield = "#88FFFF", Evasion = "#33FF77", Spirit = "#FFFF77",
        Fire = "#B97123", Cold = "#3F6DB3", Lightning = "#ADAA47", Chaos = "#D02090", Divine = "#F0DC8C";
}

/// <summary>Finds the words PoB colours (damage types, attributes, defences, rarities) so any text can be shown PoB-style.</summary>
public static class PobKeywords
{
    public sealed record Segment(string Text, string? Color);

    private static readonly (string Pattern, Func<string, string> Color)[] Rules =
    {
        (@"(?:Fire|Cold|Lightning|Chaos)(?:\s+Resistances?)?", m => m.Split(' ')[0].ToLowerInvariant() switch
            { "fire" => PobPalette.Fire, "cold" => PobPalette.Cold, "lightning" => PobPalette.Lightning, _ => PobPalette.Chaos }),
        (@"Energy Shield", _ => PobPalette.EnergyShield),
        (@"Evasion(?:\s+Rating)?", _ => PobPalette.Evasion),
        (@"Life", _ => PobPalette.Life),
        (@"Mana", _ => PobPalette.Mana),
        (@"Spirit", _ => PobPalette.Spirit),
        (@"Strength", _ => PobPalette.Strength),
        (@"Dexterity", _ => PobPalette.Dexterity),
        (@"Intelligence", _ => PobPalette.Intelligence),
        (@"Magic", _ => PobPalette.Magic),
        (@"Rare", _ => PobPalette.Rare),
        (@"Unique", _ => PobPalette.Unique),
        (@"Divine(?:\s+Orbs?)?", _ => PobPalette.Divine),
        (@"Corrupted", _ => PobPalette.Corrupted),
        (@"Crafted", _ => PobPalette.Crafted),
        (@"Gems?", _ => PobPalette.Gem),
    };

    private static readonly Regex All = new(
        @"\b(?:" + string.Join("|", Rules.Select((r, i) => $"(?<k{i}>{r.Pattern})")) + @")\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static IReadOnlyList<Segment> Split(string text)
    {
        var list = new List<Segment>();
        if (string.IsNullOrEmpty(text)) return list;
        int pos = 0;
        foreach (Match m in All.Matches(text))
        {
            if (m.Index > pos) list.Add(new Segment(text[pos..m.Index], null));
            string? color = null;
            for (int i = 0; i < Rules.Length; i++)
                if (m.Groups[$"k{i}"].Success) { color = Rules[i].Color(m.Value); break; }
            list.Add(new Segment(m.Value, color));
            pos = m.Index + m.Length;
        }
        if (pos < text.Length) list.Add(new Segment(text[pos..], null));
        return list;
    }
}
