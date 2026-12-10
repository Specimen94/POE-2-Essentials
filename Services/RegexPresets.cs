using System.Text.Json;

namespace PoE2Modpack.Services;

/// <summary>One saved set of selections for one page of the Regex tab. State maps a control's key to its saved value;
/// the page decides what the keys mean, so a preset keeps working when the page gains controls.</summary>
public sealed class RegexPreset
{
    public string Name { get; set; } = "";
    public string Page { get; set; } = "";
    public Dictionary<string, string> State { get; set; } = new();
    /// <summary>The game-data version the preset was saved with, so a later load can say when it may be out of date.</summary>
    public string DataVersion { get; set; } = "";
    public DateTime SavedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Saved Regex-tab presets, kept in one JSON file next to the settings. Names are unique per page, ignoring case.</summary>
public sealed class RegexPresetStore
{
    public const int MaxNameLength = 60;
    public List<RegexPreset> Presets { get; set; } = new();

    public static string DefaultPath => Path.Combine(AppPaths.Root, "regex-presets.json");

    public static RegexPresetStore Load(string? path = null)
    {
        try
        {
            path ??= DefaultPath;
            if (File.Exists(path)) return JsonSerializer.Deserialize<RegexPresetStore>(File.ReadAllText(path)) ?? new();
        }
        catch (Exception ex) { AppLog.Write("regex", "could not read the presets file: " + ex.Message); }
        return new();
    }

    public bool Save(string? path = null)
    {
        try
        {
            path ??= DefaultPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            return true;
        }
        catch (Exception ex) { AppLog.Write("regex", "could not save the presets file: " + ex.Message); return false; }
    }

    public static string CleanName(string? name)
    {
        var n = (name ?? "").Trim();
        return n.Length > MaxNameLength ? n[..MaxNameLength].TrimEnd() : n;
    }

    public IEnumerable<RegexPreset> ForPage(string page) =>
        Presets.Where(p => p.Page == page).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase);

    public RegexPreset? Find(string page, string? name) =>
        Presets.FirstOrDefault(p => p.Page == page && string.Equals(p.Name, CleanName(name), StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Adds the preset, or replaces the one with the same name on the same page. Returns true when it replaced one.</summary>
    public bool Upsert(RegexPreset preset)
    {
        preset.Name = CleanName(preset.Name);
        if (preset.Name.Length == 0) throw new ArgumentException("A preset needs a name.");
        var old = Find(preset.Page, preset.Name);
        if (old is not null) Presets.Remove(old);
        Presets.Add(preset);
        return old is not null;
    }

    public bool Remove(string page, string? name)
    {
        var p = Find(page, name);
        return p is not null && Presets.Remove(p);
    }
}
