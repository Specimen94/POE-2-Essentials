using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using PoE2Modpack.Services;

namespace PoE2Modpack.RegexTools;

/// <summary>One panel of the Vendor page. A modifier goes to the matching panel with the lowest priority; panels are shown in list order.</summary>
public sealed class PanelRule
{
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    /// <summary>A pattern (case-insensitive) tested against the modifier's text.</summary>
    [JsonPropertyName("match")] public string Match { get; set; } = ".*";
    [JsonPropertyName("priority")] public int Priority { get; set; } = 50;
    /// <summary>Start this panel with the "+# to Level of all Skills (any type)" entry.</summary>
    [JsonPropertyName("skillLevelGroup")] public bool SkillLevelGroup { get; set; }
}

/// <summary>How the Vendor page splits its modifiers into panels, read from data/regex-layout.json so a change in the game (a new kind of
/// modifier) can be answered by editing data. A modifier that fits no panel goes to a catch-all panel, so none can go missing.</summary>
public sealed class RegexLayout
{
    private const int MaxPanels = 12;
    [JsonPropertyName("version")] public int Version { get; set; } = 1;
    [JsonPropertyName("vendor")] public List<PanelRule> Vendor { get; set; } = new();

    public static string CachePath => Path.Combine(AppPaths.Sub("data"), "regex-layout.json");
    public static string BundledPath => Path.Combine(AppContext.BaseDirectory, "data", "regex-layout.json");

    /// <summary>The built-in layout, used when no file is usable.</summary>
    public static RegexLayout Default => new()
    {
        Vendor =
        {
            new PanelRule { Title = "Resistances & movement", Match = "resistance|movement speed", Priority = 1 },
            new PanelRule { Title = "Offence", Match = "damage|attack speed|cast speed|critical", Priority = 2 },
            new PanelRule { Title = "Life, mana, attributes & more", Match = ".*", Priority = 99 },
            new PanelRule { Title = "Skill levels", Match = "level of", Priority = 0, SkillLevelGroup = true },
        }
    };

    /// <summary>The first usable file: a downloaded copy, then the bundled one, then the built-in layout.</summary>
    public static RegexLayout Load(params string[]? paths)
    {
        foreach (var p in paths is { Length: > 0 } ? paths : new[] { CachePath, BundledPath })
        {
            try
            {
                if (!File.Exists(p)) continue;
                var layout = JsonSerializer.Deserialize<RegexLayout>(File.ReadAllText(p));
                if (layout is not null && layout.Problem() is null) return layout;
                AppLog.Write("regex", $"layout file {Path.GetFileName(p)} not used: {layout?.Problem() ?? "unreadable"}");
            }
            catch (Exception ex) when (ex is JsonException or IOException) { AppLog.Write("regex", "layout file not used: " + ex.Message); }
        }
        return Default;
    }

    /// <summary>Null when the layout can be used; otherwise why not.</summary>
    public string? Problem()
    {
        if (Vendor.Count == 0) return "no panels";
        if (Vendor.Count > MaxPanels) return "too many panels";
        foreach (var r in Vendor)
        {
            if (string.IsNullOrWhiteSpace(r.Title) || r.Title.Length > 60) return "a panel has no usable title";
            try { _ = new Regex(r.Match, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)).IsMatch("test"); }
            catch (ArgumentException) { return $"the pattern of \"{r.Title}\" is not valid"; }
        }
        if (Vendor.Select(r => r.Title).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Vendor.Count) return "two panels have the same title";
        return null;
    }

    /// <summary>Splits modifiers into the panels, in display order. Panels that end up empty are left out. A modifier that matches no panel
    /// is put in the last panel, so that none disappears.</summary>
    public List<(PanelRule Rule, List<ModEntry> Entries)> Partition(IReadOnlyList<ModEntry> pool)
    {
        var rx = Vendor.Select(r => new Regex(r.Match, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1))).ToList();
        var buckets = Vendor.Select(_ => new List<ModEntry>()).ToList();
        var byPriority = Enumerable.Range(0, Vendor.Count).OrderBy(i => Vendor[i].Priority).ThenBy(i => i).ToList();
        foreach (var e in pool)
        {
            int target = byPriority.FirstOrDefault(i => rx[i].IsMatch(e.Text), -1);
            buckets[target >= 0 ? target : Vendor.Count - 1].Add(e);
        }
        return Vendor.Select((r, i) => (r, buckets[i])).Where(t => t.Item2.Count > 0).ToList();
    }
}
