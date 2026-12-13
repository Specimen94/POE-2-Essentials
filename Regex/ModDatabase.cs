using System.Text.Json;
using System.Text.Json.Serialization;

namespace PoE2Modpack.RegexTools;

public sealed class ModDto
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    [JsonPropertyName("extra")] public List<string> Extra { get; set; } = new();
    [JsonPropertyName("kind")] public string Kind { get; set; } = "";
    [JsonPropertyName("min")] public int? Min { get; set; }
    [JsonPropertyName("max")] public int? Max { get; set; }
}

public sealed class ModDatabase
{
    [JsonPropertyName("source")] public string Source { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    /// <summary>Which revision of the conversion logic produced this file. Raised whenever the logic changes what ends up in the lists
    /// (revision 2: the Vendor list now includes Attack Speed and "all Attributes"), so an older downloaded copy never hides a better bundled one.</summary>
    [JsonPropertyName("generator")] public int Generator { get; set; }
    public const int CurrentGenerator = 3;
    [JsonPropertyName("bases")] public List<string> Bases { get; set; } = new();
    [JsonPropertyName("categories")] public Dictionary<string, List<ModDto>> Categories { get; set; } = new();

    public static string CachePath => Path.Combine(PoE2Modpack.Services.AppPaths.Sub("data"), "mods.json");
    public static string BundledPath => Path.Combine(AppContext.BaseDirectory, "data", "mods.json");

    /// <summary>The best available copy: the one produced by the newest conversion logic, then the one with the newest game version,
    /// and on a tie the downloaded copy.</summary>
    public static ModDatabase Load()
    {
        ModDatabase? best = null;
        foreach (var p in new[] { CachePath, BundledPath })
        {
            try
            {
                if (!File.Exists(p)) continue;
                var db = JsonSerializer.Deserialize<ModDatabase>(File.ReadAllText(p));
                if (db is null || db.Categories.Count == 0) continue;
                if (best is null || db.Outranks(best)) best = db;
            }
            catch { /* try next */ }
        }
        return best ?? new ModDatabase();
    }

    /// <summary>True when this data should be used instead of <paramref name="other"/> (strictly newer; a tie keeps the one already chosen).</summary>
    public bool Outranks(ModDatabase other)
    {
        if (Generator != other.Generator) return Generator > other.Generator;
        return Updater.GitHubReleases.TryParseVersion(Version, out var a) && Updater.GitHubReleases.TryParseVersion(other.Version, out var b) && a > b;
    }

    public void SaveToCache()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
        File.WriteAllText(CachePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = false }));
    }

    /// <summary>Readable name for an item class id from the data ("CrestShield" becomes "Crest Shield").</summary>
    public static string ClassLabel(string id) => System.Text.RegularExpressions.Regex.Replace(id, "(?<=[a-z])(?=[A-Z])", " ");

    public IEnumerable<string> ItemClasses => Categories.Keys.Where(k => k.StartsWith("Item:")).Select(k => k[5..]);

    public IReadOnlyList<ModEntry> Entries(string category) =>
        !Categories.TryGetValue(category, out var l) ? Array.Empty<ModEntry>()
        : l.Select(d => new ModEntry(d.Id, d.Text, category, true, d.Extra, d.Min, d.Max, d.Kind)).ToList();
}
