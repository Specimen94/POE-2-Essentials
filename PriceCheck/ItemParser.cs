using System.Globalization;
using System.Text.RegularExpressions;

namespace PoE2Modpack.PriceCheck;

public sealed class UnsupportedItemException : Exception { public UnsupportedItemException(string m) : base(m) { } }

/// <summary>Parses the text the game puts on the clipboard (Ctrl+C, or the advanced Ctrl+Alt+C with tiers and ranges).
/// Written from scratch against the documented format; mod lines are matched to trade stats by <see cref="StatDatabase"/>.</summary>
public static class ItemParser
{
    // Nothing is refused by class any more: items the app has no special handling for are searched by name (ItemKind.Other).
    private static readonly string[] Unsupported = Array.Empty<string>();

    private const string Num = @"-?\d+(?:\.\d+)?";
    private static readonly Regex Ranged = new($@"({Num})\(({Num})-({Num})\)", RegexOptions.Compiled);
    private static readonly Regex Plain = new(Num, RegexOptions.Compiled);
    private static readonly Regex Annotation = new(@"\s+\((rune|desecrated|implicit|crafted|fractured|enchant|augmented|unmet)\)\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Header = new(
        @"^\{\s*(?<kind>[A-Za-z ]*?Modifier)(?:\s+""(?<name>[^""]*)"")?(?:\s+\(Tier:\s*(?<tier>\d+)\))?(?:\s+[—-]\s*(?<tags>.*?))?\s*\}$", RegexOptions.Compiled);
    private static readonly Regex Prop = new(@"^(?<k>[A-Za-z][A-Za-z ]*?):\s*(?<v>.+)$", RegexOptions.Compiled);
    private static readonly Regex UnscalableSuffix = new(@"\s+—\s+Unscalable Value\s*$", RegexOptions.Compiled);
    private static readonly Regex WaystoneTier = new(@"Waystone \(Tier (\d+)\)", RegexOptions.Compiled);

    private static readonly HashSet<string> PropertyKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Quality", "Armour", "Evasion Rating", "Energy Shield", "Ward", "Block chance", "Requires", "Sockets", "Item Level",
        "Note", "Physical Damage", "Elemental Damage", "Fire Damage", "Cold Damage", "Lightning Damage", "Chaos Damage",
        "Critical Hit Chance", "Attacks per Second", "Reload Time", "Spirit", "Stack Size", "Limited to", "Area Level", "Level",
        "Revives Available", "Pack Size", "Magic Monsters", "Rare Monsters", "Waystone Drop Chance", "Item Rarity",
        "Monster Effectiveness", "Monster Rarity", "Reservation", "Cost", "Cooldown Time"
    };

    public static ParsedItem Parse(string text, StatDatabase db)
    {
        text = text.Replace("\r\n", "\n").Trim();
        if (!text.StartsWith("Item Class:") && !text.StartsWith("Rarity:"))
            throw new UnsupportedItemException("Clipboard does not contain item text (expected it to start with \"Item Class:\").");

        var sections = Regex.Split(text, @"\n-{4,}\n").Select(s => s.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).ToList()).ToList();
        var head = sections[0];
        var item = new ParsedItem { RawText = text };
        foreach (var l in head)
        {
            if (l.StartsWith("Item Class:")) item.ItemClass = l[11..].Trim();
            else if (l.StartsWith("Rarity:")) item.Rarity = l[7..].Trim();
        }
        var names = head.Where(l => !l.StartsWith("Item Class:") && !l.StartsWith("Rarity:")).ToList();
        if (names.Count == 0) throw new UnsupportedItemException("Could not find the item name.");

        if (Unsupported.Any(u => item.ItemClass.Contains(u, StringComparison.OrdinalIgnoreCase)))
            throw new UnsupportedItemException($"\"{item.ItemClass}\" are not supported yet.");

        // ---- decide what kind of item this is ----
        var tag = db.FindTag(names[^1]) ?? db.FindTag(names[0]);
        bool stackable = item.Rarity is "Currency" || item.ItemClass.Contains("Currency", StringComparison.OrdinalIgnoreCase)
                         || (tag is not null && item.Rarity is not ("Rare" or "Unique" or "Magic" or "Gem"));
        if (stackable)
        {
            item.Name = item.BaseType = names[^1];
            // With an exchange listing: bulk-exchange prices. Without one (not every stackable item is traded in bulk): an ordinary search by name.
            if (tag is null) item.Kind = ItemKind.Other;
            else { item.Kind = ItemKind.Currency; item.TradeTag = tag; }
        }
        else if (item.Rarity == "Gem" || item.ItemClass.Contains("Gem", StringComparison.OrdinalIgnoreCase))
        {
            item.Kind = ItemKind.Gem; item.Name = item.BaseType = names[0];
        }
        else
        {
            if (item.Rarity is not ("Normal" or "Magic" or "Rare" or "Unique"))
            {
                // Quest items and any rarity this app does not know: search by the name on the item.
                item.Kind = ItemKind.Other; item.Name = item.BaseType = names[^1];
            }
            else if (item.ItemClass.Contains("Waystone", StringComparison.OrdinalIgnoreCase))
            {
                item.Kind = ItemKind.Waystone;
                var tier = WaystoneTier.Match(string.Join("\n", names));
                if (tier.Success) item.WaystoneTier = int.Parse(tier.Groups[1].Value);
                item.Name = names[0]; item.BaseType = names[^1];
            }
            else
            {
                if (item.ItemClass.Contains("Tablet", StringComparison.OrdinalIgnoreCase)) item.Kind = ItemKind.Tablet;
                ResolveNames(item, names, db.BaseTypes);
            }
        }

        // ---- sections after the header ----
        bool wantMods = item.Kind is ItemKind.Equipment or ItemKind.Tablet or ItemKind.Waystone;
        ModKind? headerModKind = null; string? affix = null, affixName = null, tags = null; int? tierNo = null; bool underHeader = false;
        for (int s = 1; s < sections.Count; s++)
        {
            foreach (var line in sections[s])
            {
                var h = Header.Match(line);
                if (h.Success)
                {
                    var kind = h.Groups["kind"].Value;
                    affix = kind.Contains("Prefix") ? "Prefix" : kind.Contains("Suffix") ? "Suffix" : null;
                    affixName = h.Groups["name"].Success ? h.Groups["name"].Value : null;
                    tierNo = h.Groups["tier"].Success ? int.Parse(h.Groups["tier"].Value) : null;
                    tags = h.Groups["tags"].Success ? h.Groups["tags"].Value : null;
                    headerModKind = KindFromHeader(kind);
                    underHeader = true;
                    continue;
                }

                if (TryProperty(item, line)) { underHeader = false; continue; }
                if (line is "Corrupted") { item.Corrupted = true; continue; }
                if (line is "Mirrored") { item.Mirrored = true; continue; }
                if (line is "Unidentified") { item.Unidentified = true; continue; }
                if (line.StartsWith("Note:")) { item.Note = line[5..].Trim(); continue; }
                if (!wantMods) continue;
                // Lines under a modifier header are always mods (even without numbers, e.g. "Monsters are Armoured");
                // in the basic copy format there are no headers, so only lines containing a number count.
                if (!underHeader && !Regex.IsMatch(line, @"\d")) continue;

                item.Mods.Add(MakeMod(line, headerModKind, affix, affixName, tierNo, tags));
            }
            headerModKind = null; affix = null; affixName = null; tierNo = null; tags = null; underHeader = false;
        }

        if (item.Kind == ItemKind.Gem) item.GemLevel = (int?)item.NumberProperty("Level");
        if (item.Unidentified && item.Kind is ItemKind.Equipment or ItemKind.Tablet) FixUnidentified(item);
        if (item.Kind is ItemKind.Currency or ItemKind.Other) item.StackSize = (int?)item.NumberProperty("Stack Size");
        return item;
    }

    /// <summary>An unidentified item shows only its base type on the name line. Use it as the base type (so the search has one), and treat
    /// numbered lines without a modifier header as implicits: an unidentified item has no explicit modifiers to match.</summary>
    private static void FixUnidentified(ParsedItem item)
    {
        if (item.BaseType.Length == 0) item.BaseType = item.Name;
        for (int i = 0; i < item.Mods.Count; i++)
        {
            var m = item.Mods[i];
            if (m.Kind == ModKind.Explicit && m.Tier is null && m.Affix is null)
                item.Mods[i] = new ModLine { Kind = ModKind.Implicit, Raw = m.Raw, Normalised = m.Normalised, Values = m.Values, Tags = m.Tags };
        }
    }

    private static void ResolveNames(ParsedItem item, List<string> names, IReadOnlyList<string> baseTypes)
    {
        switch (item.Rarity)
        {
            case "Rare" or "Unique":
                item.Name = names.ElementAtOrDefault(0) ?? "";
                item.BaseType = names.ElementAtOrDefault(1) ?? "";
                break;
            case "Magic":
                item.Name = names.ElementAtOrDefault(0) ?? "";
                item.BaseType = baseTypes.Where(b => item.Name.Contains(b, StringComparison.OrdinalIgnoreCase))
                                         .OrderByDescending(b => b.Length).FirstOrDefault() ?? "";
                break;
            default:   // Normal
                item.Name = item.BaseType = names.ElementAtOrDefault(0) ?? "";
                break;
        }
    }

    private static ModKind? KindFromHeader(string kind) =>
        kind.Contains("Implicit") ? ModKind.Implicit :
        kind.Contains("Desecrated") ? ModKind.Desecrated :
        kind.Contains("Fractured") ? ModKind.Fractured :
        kind.Contains("Crafted") ? ModKind.Crafted : ModKind.Explicit;

    private static bool TryProperty(ParsedItem item, string line)
    {
        var m = Prop.Match(line);
        if (!m.Success || !PropertyKeys.Contains(m.Groups["k"].Value.Trim())) return false;
        var k = m.Groups["k"].Value.Trim(); var v = m.Groups["v"].Value.Trim();
        item.Properties.Add(new(k, v));
        var first = Regex.Match(v, @"\d+");
        switch (k)
        {
            case "Item Level" when first.Success: item.ItemLevel = int.Parse(first.Value); break;
            case "Quality" when first.Success: item.Quality = int.Parse(first.Value); break;
            case "Requires":
                var lvl = Regex.Match(v, @"Level\s+(\d+)");
                if (lvl.Success) item.RequiredLevel = int.Parse(lvl.Groups[1].Value);
                break;
        }
        return true;
    }

    private static ModLine MakeMod(string line, ModKind? headerKind, string? affix, string? affixName, int? tier, string? tags)
    {
        var kind = headerKind ?? ModKind.Explicit;
        line = UnscalableSuffix.Replace(line, "");   // the advanced copy appends " — Unscalable Value" to some lines
        var ann = Annotation.Match(line);
        if (ann.Success)
        {
            kind = ann.Groups[1].Value.ToLowerInvariant() switch
            {
                "rune" => ModKind.Rune, "desecrated" => ModKind.Desecrated, "implicit" => ModKind.Implicit,
                "crafted" => ModKind.Crafted, "fractured" => ModKind.Fractured, "enchant" => ModKind.Enchant, _ => kind
            };
            line = Annotation.Replace(line, "");
        }

        var values = new List<ModValue>();
        var norm = Ranged.Replace(line, m =>
        {
            values.Add(new ModValue(D(m.Groups[1].Value), D(m.Groups[2].Value), D(m.Groups[3].Value)));
            return "#";
        });
        norm = Plain.Replace(norm, m => { values.Add(new ModValue(D(m.Value), null, null)); return "#"; });
        norm = norm.Replace("+#", "#").Trim();

        return new ModLine { Kind = kind, Raw = line, Normalised = norm, Values = values, Tier = tier, Affix = affix, AffixName = affixName, Tags = tags };
    }

    private static double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);
}
