using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using PoE2Modpack.RegexTools;

namespace PoE2Modpack.Services;

/// <summary>Downloads game data from RePoE (MIT, github.com/repoe-fork/poe2) and turns it into search-ready mods.
/// Mirrors scripts/make_seed.py. Game text belongs to Grinding Gear Games.</summary>
public static class RePoEImporter
{
    private const string Base = "https://raw.githubusercontent.com/repoe-fork/poe2/master/";
    private static readonly Regex Piped = new(@"\[[^\]|]*\|([^\]]*)\]", RegexOptions.Compiled);
    private static readonly Regex Plain = new(@"\[([^\]]*)\]", RegexOptions.Compiled);
    private static readonly Regex Range = new(@"\(-?[\d.]+-{1,2}-?[\d.]+\)", RegexOptions.Compiled);
    private static readonly Regex TabletTypeRx = new(@"^TowerAdd.*ToMapsImplicit$", RegexOptions.Compiled);
    private static readonly Regex TrailingDigits = new(@"\d+$", RegexOptions.Compiled);
    private static readonly Regex VendorRx = new(
        @"resistance|movement speed|maximum life|maximum mana|strength|dexterity|intelligence|all attributes|spirit|level of|rarity of items|attack speed|cast speed|damage",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly string[] Equip =
    {
        "Body Armour","Helmet","Gloves","Boots","CrestShield","TowerShield","Targe","Buckler","Focus","Ring","Amulet","Belt","Quiver",
        "One Hand Sword","Two Hand Sword","One Hand Axe","Two Hand Axe","One Hand Mace","Two Hand Mace","Spear","Dagger","Claw",
        "Warstaff","Flail","Wand","Staff","Sceptre","Bow","Crossbow","Talisman"
    };

    /// <summary>Returns null if already up to date.</summary>
    public static async Task<ModDatabase?> UpdateAsync(string? currentVersion)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(180) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PoE2Essentials/0.1 (local app)");
        var version = (await http.GetStringAsync(Base + "version.txt")).Trim();
        if (!VersionRx.IsMatch(version)) throw new InvalidDataException("The data source returned an unexpected version string.");
        if (version == currentVersion) return null;
        var modsJson = await http.GetStringAsync(Base + "data/mods.json");
        var basesJson = await http.GetStringAsync(Base + "data/base_items.json");
        var db = await Task.Run(() => Transform(modsJson, basesJson, version));
        // Never replace good local data with an empty or broken download (for example after the source changes its format).
        var problem = Problem(db);
        if (problem is not null) throw new InvalidDataException("The downloaded game data was rejected: " + problem);
        db.SaveToCache();
        return db;
    }

    private static readonly Regex VersionRx = new(@"^[0-9A-Za-z][0-9A-Za-z._-]{0,31}$", RegexOptions.Compiled);

    /// <summary>Null when the data looks usable; otherwise why it does not. The thresholds are far below the real sizes (see the bundled data).</summary>
    public static string? Problem(ModDatabase db)
    {
        foreach (var need in new[] { "Waystone", "Tablet", "Vendor" })
            if (!db.Categories.TryGetValue(need, out var c) || c.Count == 0) return $"the \"{need}\" list is empty";
        if (db.Categories.Count(kv => kv.Key.StartsWith("Item:") && kv.Value.Count > 0) < 10) return "fewer than 10 item classes have modifiers";
        return null;
    }

    private static string Clean(string s) => Range.Replace(Plain.Replace(Piped.Replace(s, "$1"), "$1"), "#").Trim();

    private static string? CategoryOf(string domain, HashSet<string> tags) => domain switch
    {
        "area" when tags.Any(t => t.StartsWith("map_key")) => "Waystone",
        "tablet" => "Tablet",
        "sanctum_relic" => "Relic",
        _ => null
    };

    /// <summary>Merges a mod into the store by its main line; extra lines are unioned; tier range is min/max of the first stat.</summary>
    private static void Merge(Dictionary<string, ModDto> store, string modId, string gen, string rawText, JsonElement v)
    {
        var lines = rawText.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(Clean).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0) return;
        if (!store.TryGetValue(lines[0], out var e))
            store[lines[0]] = e = new ModDto { Id = TrailingDigits.Replace(modId, ""), Text = lines[0], Kind = gen };
        foreach (var l in lines.Skip(1)) if (!e.Extra.Contains(l)) e.Extra.Add(l);

        if (lines[0].Contains('#') && v.TryGetProperty("stats", out var st) && st.GetArrayLength() > 0)
        {
            var s0 = st[0];
            int lo = (int)Math.Floor(s0.GetProperty("min").GetDouble());
            int hi = (int)Math.Floor(s0.GetProperty("max").GetDouble());
            e.Min = e.Min is null ? lo : Math.Min(e.Min.Value, lo);
            e.Max = e.Max is null ? hi : Math.Max(e.Max.Value, hi);
        }
    }

    private static int Weight(JsonElement v, HashSet<string> tagSet)
    {
        foreach (var w in v.GetProperty("spawn_weights").EnumerateArray())
        {
            var tag = w.GetProperty("tag").GetString()!;
            if (tag == "default" || tagSet.Contains(tag)) return w.GetProperty("weight").GetInt32();
        }
        return 0;
    }

    public static ModDatabase Transform(string modsJson, string basesJson, string version)
    {
        var cats = new Dictionary<string, Dictionary<string, ModDto>> { ["Waystone"] = new(), ["Tablet"] = new(), ["Relic"] = new(), ["TabletType"] = new() };
        var itemMods = new List<(string Id, string Gen, string Text, JsonElement V)>();

        using var doc = JsonDocument.Parse(modsJson);
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            var v = prop.Value;
            var gen = v.GetProperty("generation_type").GetString();
            if (!v.TryGetProperty("text", out var tEl) || tEl.ValueKind != JsonValueKind.String) continue;
            var domain = v.GetProperty("domain").GetString()!;
            if (domain == "tablet" && TabletTypeRx.IsMatch(prop.Name))
            {
                Merge(cats["TabletType"], prop.Name, gen!, tEl.GetString()!, v);
                continue;
            }
            if (gen is not ("prefix" or "suffix")) continue;

            if (domain == "item")
            {
                bool essence = v.TryGetProperty("is_essence_only", out var ess) && ess.ValueKind == JsonValueKind.True;
                if (!essence) itemMods.Add((prop.Name, gen!, tEl.GetString()!, v));
                continue;
            }

            var tags = new HashSet<string>();
            if (v.TryGetProperty("spawn_weights", out var sw))
                foreach (var w in sw.EnumerateArray())
                    if (w.GetProperty("weight").GetInt32() > 0) tags.Add(w.GetProperty("tag").GetString()!);
            var cat = CategoryOf(domain, tags);
            if (cat is not null) Merge(cats[cat], prop.Name, gen!, tEl.GetString()!, v);
        }

        // ---- Items (per class) and Vendor ----
        var tagSets = Equip.ToDictionary(c => c, _ => new List<HashSet<string>>());
        var baseNames = Equip.ToDictionary(c => c, _ => new SortedSet<string>());
        using var bdoc = JsonDocument.Parse(basesJson);
        foreach (var b in bdoc.RootElement.EnumerateObject())
        {
            var bv = b.Value;
            var cls = bv.GetProperty("item_class").GetString();
            if (cls is null || !tagSets.ContainsKey(cls)) continue;
            if (bv.GetProperty("release_state").GetString() != "released" || bv.GetProperty("domain").GetString() != "item") continue;
            var tags = bv.TryGetProperty("tags", out var tg) ? tg.EnumerateArray().Select(x => x.GetString()!).ToHashSet() : new();
            if (!tagSets[cls].Any(s => s.SetEquals(tags))) tagSets[cls].Add(tags);
            baseNames[cls].Add(bv.GetProperty("name").GetString()!);
        }

        var vendor = new Dictionary<string, ModDto>();
        foreach (var c in Equip)
        {
            var store = new Dictionary<string, ModDto>();
            foreach (var (id, gen, text, v) in itemMods)
                if (tagSets[c].Any(ts => Weight(v, ts) > 0))
                {
                    Merge(store, id, gen, text, v);
                    if (VendorRx.IsMatch(string.Join(' ', text.Split('\n').Select(Clean)))) Merge(vendor, id, gen, text, v);   // the cleaned text: raw text has markup such as [Attack|Attack] Speed
                }
            var list = store.Values.ToList();
            list.AddRange(baseNames[c].Select(n => new ModDto { Id = "base:" + n, Text = n, Kind = "base" }));
            cats["Item:" + c] = list.ToDictionary(x => x.Id + "|" + x.Text + "|" + x.Kind);
        }
        cats["Vendor"] = vendor;

        return new ModDatabase
        {
            Source = "RePoE (MIT) https://github.com/repoe-fork/poe2; game text (c) Grinding Gear Games",
            Version = version,
            Generator = ModDatabase.CurrentGenerator,
            Bases = baseNames.Values.SelectMany(x => x).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList(),
            Categories = cats.ToDictionary(k => k.Key, k => k.Value.Values.ToList())
        };
    }
}
