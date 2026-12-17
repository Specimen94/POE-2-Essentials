using PoE2Modpack.Economy;
using PoE2Modpack.Theming;
using System.Text.Json;
using System.Text.Json.Nodes;
using PoE2Modpack.PriceCheck;
using PoE2Modpack.RegexTools;
using PoE2Modpack.Services;
using PoE2Modpack.Updater;

var FixDir = Path.Combine(AppContext.BaseDirectory, "fixtures");
// Optional: set REPOE_DIR to a clone of github.com/repoe-fork/poe2 (its data folder) to also test the importer.
var RepoeDir = Environment.GetEnvironmentVariable("REPOE_DIR");
var DataDir = Path.Combine(AppContext.BaseDirectory, "data");

int fails = 0, checks = 0;
void Check(bool ok, string what) { checks++; if (!ok) { fails++; Console.WriteLine("  FAIL: " + what); } }

// ---------- 1. numeric patterns ----------
{
    int bad = 0;
    for (int n = 0; n <= 130; n++)
    {
        var rx = new System.Text.RegularExpressions.Regex("x" + RegexEngine.AtLeast(n) + "%");
        for (int v = 0; v < 1500; v++) if ((v >= n) != rx.IsMatch($"x{v}%")) bad++;
    }
    Check(bad == 0, $"AtLeast mismatches: {bad}");
    Console.WriteLine($"[1] AtLeast exhaustive: {(bad == 0 ? "ok" : "FAIL")}");
}

var db = StatDatabase.Load();
Console.WriteLine($"[2] stat lines loaded: {db.Count}, bases: {db.BaseTypes.Count}, trade tags: {db.TradeTags.Count}");
Check(db.Count > 1500 && db.BaseTypes.Count > 1000 && db.TradeTags.Count > 500, "data files loaded");

// ---------- 2. parse every fixture ----------
var kinds = new Dictionary<ItemKind, int>(); int unsup = 0, modsTotal = 0, modsMatched = 0;
var unmatched = new Dictionary<string, int>();
foreach (var f in Directory.GetFiles(FixDir, "*.txt").OrderBy(x => x))
{
    try
    {
        var it = ItemParser.Parse(File.ReadAllText(f), db);
        db.Annotate(it);
        kinds[it.Kind] = kinds.GetValueOrDefault(it.Kind) + 1;
        foreach (var m in it.Mods) { modsTotal++; if (m.Match is not null) modsMatched++; else unmatched[m.Normalised] = unmatched.GetValueOrDefault(m.Normalised) + 1; }
    }
    catch (UnsupportedItemException) { unsup++; }
    catch (Exception ex) { Check(false, $"{Path.GetFileName(f)} threw {ex.GetType().Name}: {ex.Message}"); }
}
Console.WriteLine($"[3] fixtures parsed by kind: {string.Join(", ", kinds.Select(k => $"{k.Key}={k.Value}"))}; unsupported={unsup}");
Console.WriteLine($"    mod lines matched to trade stats: {modsMatched}/{modsTotal}");
foreach (var u in unmatched.OrderByDescending(x => x.Value).Take(8)) Console.WriteLine($"      unmatched: {u.Key} x{u.Value}");
Check(modsTotal > 0 && modsMatched * 100 / modsTotal >= 85, "match rate >= 85%");

ParsedItem Load(string needle)
{
    foreach (var f in Directory.GetFiles(FixDir, "*.txt"))
    { var t = File.ReadAllText(f); if (t.Contains(needle)) { var it = ItemParser.Parse(t, db); db.Annotate(it); return it; } }
    throw new Exception("fixture not found: " + needle);
}

// ---------- 3f. unknown item names fall back to the base type ----------
{
    var withBoth = System.Text.Json.Nodes.JsonNode.Parse("{\"query\":{\"name\":\"Odd Name\",\"type\":\"Iron Ring\",\"status\":{\"option\":\"securable\"}},\"sort\":{\"price\":\"asc\"}}")!.AsObject();
    var dropped = TradeClient.WithoutItemName(withBoth);
    Check(dropped is not null && dropped["query"]!["name"] is null && dropped["query"]!["type"]!.GetValue<string>() == "Iron Ring" && withBoth["query"]!["name"] is not null, "an unknown item name is dropped, the base type kept, the original left alone");
    var nameOnly = System.Text.Json.Nodes.JsonNode.Parse("{\"query\":{\"name\":\"Odd Name\"}}")!.AsObject();
    Check(TradeClient.WithoutItemName(nameOnly) is null, "without a base type there is nothing to fall back on");
}

// ---------- 3e. trade pages expire after 48 hours unseen ----------
{
    var now = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
    Check(!TradeRouter.IsStale(null, now) && !TradeRouter.IsStale(now.AddHours(-47), now) && TradeRouter.IsStale(now.AddHours(-48), now) && TradeRouter.IsStale(now.AddDays(-5), now), "trade pages expire exactly after 48 hours without a visit; unknown counts as fresh");
}

// ---------- 3d. update defaults ----------
{
    Check(new Settings().UpdateRepo == "Specimen94/POE-2-Essentials" && GitHubReleases.IsValidRepo(Settings.DefaultUpdateRepo), "update checks point at the official project by default");
}

// ---------- 3b. stat groups: the item decides which stat a line means ----------
{
    ModLine Line(string text, ModKind k = ModKind.Explicit) => new() { Kind = k, Raw = text, Normalised = text };
    var body = new ItemContext("Body Armour", "Rare", "Soldier Cuirass");
    var ring = new ItemContext("Ring", "Rare", "Iron Ring");
    var armourLine = Line("#% increased Armour");
    Check(db.Find(armourLine, body)!.IdsFor(ModKind.Explicit).Single() == "explicit.stat_1062208444", "select: armour item uses the local armour stat");
    Check(db.Find(armourLine, ring)!.IdsFor(ModKind.Explicit).Single() == "explicit.stat_2866361420", "select: other items use the global stat");
    Check(db.Find(armourLine)!.IdsFor(ModKind.Explicit).Single() == "explicit.stat_2866361420", "select: without an item the any-item stat is used");
    var spirit = Line("# to Spirit", ModKind.Rune);
    var spiritBody = db.Find(spirit, body)!; var spiritRing = db.Find(spirit, ring)!;
    Check(spiritBody.IdsFor(ModKind.Rune).Single() == "rune.stat_2704225257" && spiritRing.IdsFor(ModKind.Rune).Single() == "rune.stat_3981240776", "only-type: a rune on body armour uses its own spirit stat, other items the general one");
    Check(ItemContext.CategoryForClass("Tower Shields") == "Tower Shield" && ItemContext.CategoryForClass("Foci") == "Focus" && ItemContext.CategoryForClass("Tablet", "Overseer Precursor Tablet") == "Overseer Tablet", "item classes map to stat categories");
    Check(ItemContext.CategoryMatches("Claw", "WEAPON") && ItemContext.CategoryMatches("Targe", "ARMOUR") && !ItemContext.CategoryMatches("Ring", "ARMOUR"), "WEAPON and ARMOUR stand for groups of categories");

    // a small data set of our own: every strategy, plus a merge
    var dir = Path.Combine(Path.GetTempPath(), "poe2e-stats-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
    string St(string text, string id, string kind = "explicit") => $"{{\"ref\":\"{text}\",\"better\":1,\"matchers\":[{{\"string\":\"{text}\"}}],\"trade\":{{\"ids\":{{\"{kind}\":[\"{kind}.{id}\"]}}}}}}";
    File.WriteAllText(Path.Combine(dir, "stats.ndjson"), string.Join("\n", new[]
    {
        "{\"resolve\":{\"strat\":\"select\",\"test\":[\"WEAPON\",\"Unique\",null]},\"stats\":[" + St("sel", "w") + "," + St("sel", "u") + "," + St("sel", "d") + "]}",
        "{\"resolve\":{\"strat\":\"with-ref\",\"test\":[\"Sandstorm Visage\",null]},\"stats\":[" + St("ref", "sv") + "," + St("ref", "any") + "]}",
        "{\"resolve\":{\"strat\":\"filter\",\"test\":[\"Jewel\",null]},\"stats\":[" + St("fj", "j") + "," + St("fo", "o") + "]}",
        "{\"resolve\":{\"strat\":\"trivial-merge\"},\"stats\":[" + St("mg", "a") + "," + St("mg", "b") + "]}"
    }) + "\n");
    var small = StatDatabase.Load(dir);
    string Id(string text, ItemContext? c) => string.Join(",", small.Find(Line(text), c)?.IdsFor(ModKind.Explicit) ?? new List<string>());
    Check(Id("sel", new ItemContext("Bow", "Rare", null)) == "explicit.w", "select: category group matches first");
    Check(Id("sel", new ItemContext("Ring", "Unique", null)) == "explicit.u", "select: rarity is the second choice");
    Check(Id("sel", new ItemContext("Ring", "Rare", null)) == "explicit.d", "select: any-item stat is the last choice");
    Check(Id("ref", new ItemContext("Helmet", "Unique", "Sandstorm Visage")) == "explicit.sv" && Id("ref", new ItemContext("Helmet", "Rare", "Iron Hat")) == "explicit.any", "with-ref: the item name picks the stat");
    Check(Id("fj", new ItemContext("Jewel", "Rare", null)) == "explicit.j" && Id("fo", new ItemContext("Jewel", "Rare", null)) is "" && Id("fo", new ItemContext("Ring", "Rare", null)) == "explicit.o", "filter: only the members for this item are used");
    Check(Id("mg", null) == "explicit.a,explicit.b", "trivial-merge: the ids are combined");
    Check(small.UnsupportedGroups == 0 && small.SkippedRows == 0, "all four choice strategies load");
    Directory.Delete(dir, true);
}

// ---------- 3c. Trade tab routing, item pictures, totals, property filters ----------
{
    Check(TradeRouter.IsTradeUrl("https://www.pathofexile.com/trade2/search/poe2/Standard/abc", out _) && TradeRouter.IsTradeUrl("https://pathofexile.com/trade2", out _)
          && TradeRouter.IsTradeUrl("https://www.pathofexile.com/trade2/exchange/poe2/Standard/x", out _), "trade pages are accepted by the Trade tab");
    Check(!TradeRouter.IsTradeUrl("http://www.pathofexile.com/trade2", out _) && !TradeRouter.IsTradeUrl("https://evilpathofexile.com/trade2", out _)
          && !TradeRouter.IsTradeUrl("https://www.pathofexile.com/account/login", out _) && !TradeRouter.IsTradeUrl("https://www.pathofexile.com/trade2evil", out _)
          && !TradeRouter.IsTradeUrl("file:///c:/x", out _) && !TradeRouter.IsTradeUrl("javascript:alert(1)", out _) && !TradeRouter.IsTradeUrl(null, out _), "other addresses are refused");
    var cleaned = TradeRouter.CleanTabs(new[] { "https://www.pathofexile.com/trade2/search/poe2/Std/a", "https://example.com/", "file:///x", "https://www.pathofexile.com/trade2" });
    Check(cleaned.Count == 2, "saved tab list keeps only trade pages");
    Check(TradeRouter.CleanTabs(Enumerable.Range(0, 40).Select(i => "https://www.pathofexile.com/trade2/search/poe2/Std/" + i)).Count == TradeRouter.MaxTabs, "saved tab list is capped");
    string? opened = null; TradeRouter.Handler = u => opened = u;
    Check(TradeRouter.Open("https://www.pathofexile.com/trade2/search/poe2/Std/q1") && opened!.EndsWith("/q1") && !TradeRouter.Open("https://example.com/trade2"), "Open sends trade pages to the registered tab only");
    TradeRouter.Handler = null;
    Check(!TradeRouter.Open("https://www.pathofexile.com/trade2"), "Open reports failure when no tab is registered");

    var icons = ItemIcons.Load(StatDatabase.DataDir);
    Check(icons is { Count: > 2000 }, "item picture map loads: " + icons?.Count);
    var bow = ItemParser.Parse(File.ReadAllText(Path.Combine(FixDir, "ee2_001.txt")), db); db.Annotate(bow);
    string? iconUrl = icons?.Find(bow);
    Check(iconUrl is not null && iconUrl.StartsWith("https://web.poecdn.com/") && WebPolicy.IsSafeImageUrl(iconUrl, out _), "an equipment item gets a picture from its name or base: " + bow.BaseType);
    Check(!ItemIcons.IsSafePath("../x.png") && !ItemIcons.IsSafePath("https://evil/x.png") && !ItemIcons.IsSafePath("/x") && ItemIcons.IsSafePath("gen/image/Wz/abc/Name.png"), "picture paths cannot leave the image host");
    var derived = ItemIcons.Derive("{\"name\":\"A\",\"icon\":\"https://web.poecdn.com/gen/a.png\"}\n{\"name\":\"B\",\"icon\":\"%NOT_FOUND%\"}\n{\"name\":\"C\",\"icon\":\"https://evil.example/c.png\"}\nnot json\n");
    Check(derived.Count == 1 && derived["A"] == "gen/a.png", "picture map derivation keeps only game-server pictures");

    ParsedItem Ring(params (string text, double value)[] mods)
    {
        var it = new ParsedItem { Rarity = "Rare", Name = "R", BaseType = "Iron Ring", ItemClass = "Rings" };
        foreach (var (t, v) in mods) it.Mods.Add(new ModLine { Kind = ModKind.Explicit, Raw = t, Normalised = t, Values = { new ModValue(v, null, null) } });
        return it;
    }
    var totals = PseudoStats.Compute(Ring(("#% to Fire Resistance", 20), ("#% to Cold Resistance", 25), ("#% to Chaos Resistance", 10), ("# to maximum Life", 50), ("# to maximum Mana", 30)));
    Check(totals.Any(t => t.StatText == "#% total Elemental Resistance" && t.Total == 45) && totals.Any(t => t.StatText == "#% total Resistance" && t.Total == 55), "resistance totals add up");
    Check(!totals.Any(t => t.StatText.Contains("Life")) && !totals.Any(t => t.StatText.Contains("Mana")), "one line is not a total");
    var all3 = PseudoStats.Compute(Ring(("#% to all Elemental Resistances", 10), ("#% to Fire Resistance", 5)));
    Check(all3.Single(t => t.StatText == "#% total Elemental Resistance").Total == 35, "all-elemental counts for three");
    var attrs = PseudoStats.Compute(Ring(("# to all Attributes", 10), ("# to Strength and Dexterity", 20), ("# to Intelligence", 5)));
    Check(attrs.Single(t => t.StatText == "# total to Attributes").Total == 75, "attribute totals add up");
    var rows = TradeQuery.DefaultRows(Ring(("#% to Fire Resistance", 20), ("#% to Cold Resistance", 25)), SearchMode.Close, db);
    var sum = rows.SingleOrDefault(r => r.IsTotal && r.Mod.Normalised == "#% total Elemental Resistance");
    Check(sum is { Usable: true, Enabled: false } && sum.Min == 40, "a total row is added with the data's pseudo stat, unticked, minimum from the search mode");
    sum!.Enabled = true;
    var tq = TradeQuery.Build(Ring(), new[] { sum }, new TradeOptions()).ToJsonString();
    Check(tq.Contains("pseudo.pseudo_total_elemental_resistance") && tq.Contains("\"min\":40"), "the pseudo filter reaches the query");

    var bowRows = ItemProperties.Rows(bow, SearchMode.Exact);
    Check(bowRows.Any(r => r.FilterId == "pdps") && bowRows.Any(r => r.FilterId == "aps") && bowRows.Any(r => r.FilterId == "crit") && bowRows.All(r => r.Group == "equipment_filters"), "weapon properties become rows: " + string.Join(",", bowRows.Select(r => r.FilterId)));
    var pdps = bowRows.First(r => r.FilterId == "pdps");
    Check(pdps.Min == pdps.Value && Math.Abs(pdps.Value - 150) < 1000, "exact mode starts at the item's own value");
    foreach (var r in bowRows) r.Enabled = true;
    var wq = TradeQuery.Build(bow, new List<FilterRow>(), new TradeOptions(), bowRows).ToJsonString();
    Check(wq.Contains("\"equipment_filters\"") && wq.Contains("\"pdps\"") && wq.Contains("\"collapse\":{\"option\":\"true\"}"), "property filters and account collapse reach the query");
    Check(!TradeQuery.Build(bow, new List<FilterRow>(), new TradeOptions { CollapseAccounts = false }).ToJsonString().Contains("collapse"), "account collapse can be switched off");
    var sock = new ParsedItem { Rarity = "Rare", Name = "S", BaseType = "X", Kind = ItemKind.Equipment }; sock.Properties.Add(new("Sockets", "S S S"));
    var sockRow = ItemProperties.Rows(sock, SearchMode.Broad).Single();
    Check(sockRow.FilterId == "rune_sockets" && sockRow.Min == 3, "socket counts are matched exactly even in broad mode");
    var armour = new ParsedItem { Rarity = "Rare", Name = "A", BaseType = "X", Kind = ItemKind.Equipment }; armour.Properties.Add(new("Armour", "1000 (augmented)"));
    Check(ItemProperties.Rows(armour, SearchMode.Close).Single().Min == 900, "defence minimum follows the search mode");
    var way = new ParsedItem { Kind = ItemKind.Waystone, Name = "W", BaseType = "W", Rarity = "Rare" }; way.Properties.Add(new("Pack Size", "+30%"));
    Check(TradeQuery.WaystonePropertyRows(way, SearchMode.Exact).Single().Min == 30, "waystone property rows still work");
    var lst = TradeClient.ParseListings(System.Text.Json.Nodes.JsonNode.Parse("{\"result\":[{\"id\":\"1\",\"listing\":{\"price\":{\"amount\":5,\"currency\":\"exalted\"},\"account\":{\"name\":\"Bob\",\"online\":{\"status\":\"afk\"}},\"whisper\":\"@Bob hi\"},\"item\":{}},{\"id\":\"2\",\"listing\":{\"price\":{\"amount\":6,\"currency\":\"chaos\"},\"account\":{\"name\":\"Al\"}},\"item\":{}}]}")!);
    Check(lst[0].Online && lst[0].Afk && lst[0].Whisper == "@Bob hi" && !lst[1].Online && lst[1].Whisper is null, "listing parsing keeps seller status and whisper text");
}

// ---------- 3. Hate Pelt (rare body armour, advanced copy) ----------
{
    var it = Load("Hate Pelt");
    Check(it.Name == "Hate Pelt" && it.BaseType == "Soldier Cuirass" && it.ItemLevel == 80 && it.Quality == 20, "Hate Pelt header");
    Check(it.Mods.Any(m => m.Tier == 1 && m.Affix == "Prefix" && m.Values.Count == 1 && m.Values[0].RangeMin == 101 && m.Values[0].RangeMax == 110), "tier/range parsed");
    Check(it.Mods.Any(m => m.Kind == ModKind.Desecrated), "desecrated detected");
    Check(it.Mods.Any(m => m.Kind == ModKind.Rune), "rune detected");
    var rows = TradeQuery.DefaultRows(it, SearchMode.Close);
    var body = TradeQuery.Build(it, rows, new TradeOptions());
    var json = body.ToJsonString();
    Check(json.Contains("\"type\":\"Soldier Cuirass\""), "type in query");
    // In the 1.0 data an armour line such as "% increased Armour" resolves to the one local stat (see the resolver checks in [3b]).
    Check(json.Contains("\"explicit.stat_1062208444\""), "armour lines use the local armour stat");
    Check(json.Contains("\"price\":\"asc\""), "sort by price");
    Console.WriteLine("[4] Hate Pelt query: " + (json.Length > 600 ? json[..600] + "…" : json));
}

// ---------- 4. crafting-base mode on an item with open slots ----------
{
    ParsedItem? rare = null;
    foreach (var f in Directory.GetFiles(FixDir, "*.txt"))
    {
        try { var x = ItemParser.Parse(File.ReadAllText(f), db); db.Annotate(x);
              if (x.Kind == ItemKind.Equipment && x.Rarity == "Rare" && x.HasAdvancedInfo && x.Mods.Count(m => m.Affix == "Prefix") < 3) { rare = x; break; } } catch { }
    }
    Check(rare is not null, "found a rare with open prefix");
    if (rare is not null)
    {
        var rows = TradeQuery.CraftingRows(rare, db);
        var pseudo = rows.Where(r => r.Mod.Kind == ModKind.Pseudo).ToList();
        Check(pseudo.Count > 0 && pseudo.All(r => r.Usable), "pseudo empty-affix rows are usable");
        var opt = new TradeOptions { Rarity = "nonunique", RequireCorrupted = false, RequireMirrored = false, MinItemLevel = rare.ItemLevel };
        var json = TradeQuery.Build(rare, rows, opt).ToJsonString();
        Check(json.Contains("pseudo.pseudo_number_of_empty_prefix_mods") && json.Contains("\"nonunique\"") && json.Contains("\"ilvl\""), "crafting query has pseudo id, rarity, ilvl");
        Check(json.Contains("\"corrupted\":{\"option\":\"false\"}"), "excludes corrupted");
        Console.WriteLine($"[5] Crafting base for {rare.Name}: {pseudo.Count} open-slot filters. Query: {json[..Math.Min(520, json.Length)]}…");
    }
}

// ---------- 5. waystone ----------
{
    var it = Load("Desolate Route");
    Check(it.Kind == ItemKind.Waystone && it.WaystoneTier == 14, "waystone tier 14");
    Check(it.NumberProperty("Pack Size") == 34 && it.NumberProperty("Revives Available") == 2, "waystone properties");
    Check(it.Mods.Any(m => m.Normalised.StartsWith("Area has patches of Shocked Ground")), "number-less waystone mod kept");
    var props = TradeQuery.WaystonePropertyRows(it, SearchMode.Close);
    foreach (var p in props.Where(p => p.FilterId is "map_packsize" or "map_revives")) p.Enabled = true;
    var json = TradeQuery.Build(it, TradeQuery.DefaultRows(it, SearchMode.Close), new TradeOptions { WaystoneCategory = true, MinTier = 14, MaxTier = 14 }, props).ToJsonString();
    Check(json.Contains("\"map.waystone\"") && json.Contains("\"map_tier\":{\"min\":14,\"max\":14}") && json.Contains("\"map_packsize\""), "waystone query");
    Check(!json.Contains("\"type\":\"Waystone"), "no type for waystones");
    Console.WriteLine($"[6] Waystone: tier {it.WaystoneTier}, {props.Count} property filters, {it.Mods.Count(m => m.Match is not null)}/{it.Mods.Count} mods matched");
}

// ---------- 6. tablet ----------
{
    var it = Load("Planar Challenge");
    Check(it.Kind == ItemKind.Tablet && it.BaseType == "Delirium Precursor Tablet", "tablet base");
    var json = TradeQuery.Build(it, TradeQuery.DefaultRows(it, SearchMode.Close), new TradeOptions()).ToJsonString();
    Check(json.Contains("\"type\":\"Delirium Precursor Tablet\""), "tablet type query");
    Console.WriteLine($"[7] Tablet: {it.Mods.Count(m => m.Match is not null)}/{it.Mods.Count} mods matched");
}

// ---------- 7. gem + currency ----------
{
    var gem = Load("Mirage Archer");
    Check(gem.Kind == ItemKind.Gem && gem.GemLevel == 14 && gem.Name == "Mirage Archer", "gem parsed");
    var json = TradeQuery.Build(gem, new List<FilterRow>(), new TradeOptions { MinGemLevel = gem.GemLevel, MatchCorrupted = true }).ToJsonString();
    Check(json.Contains("\"type\":\"Mirage Archer\"") && json.Contains("\"gem_level\":{\"min\":14}"), "gem query");

    var cur = ItemParser.Parse(File.ReadAllText(Path.Combine(FixDir, "cur_divine.txt")), db);
    Check(cur.Kind == ItemKind.Currency && cur.TradeTag == "divine" && cur.StackSize == 3, "currency divine");
    var uncut = Load("Uncut Skill Gem (Level 19)");
    Check(uncut.Kind == ItemKind.Currency && uncut.TradeTag == "uncut-skill-gem-19", "uncut gem tag");
    Console.WriteLine($"[8] Gem '{gem.Name}' lvl {gem.GemLevel}; currency tag {cur.TradeTag} stack {cur.StackSize}; uncut tag {uncut.TradeTag}");
}

// ---------- 8. exchange parsing, rates, estimates ----------
{
    var sample = JsonNode.Parse("""
    { "id":"abc", "total":3, "result": {
      "r1": {"listing":{"indexed":"2026-12-01T10:00:00Z","account":{"name":"A#1"},"offers":[{"exchange":{"currency":"exalted","amount":400},"item":{"amount":2,"stock":10}}]}},
      "r2": {"listing":{"indexed":"2026-12-01T10:00:00Z","account":{"name":"B#2"},"offers":[{"exchange":{"currency":"exalted","amount":210},"item":{"amount":1,"stock":5}}]}},
      "r3": {"listing":{"indexed":"2026-12-01T10:00:00Z","account":{"name":"C#3"},"offers":[{"exchange":{"currency":"exalted","amount":205},"item":{"amount":1,"stock":5}},{"exchange":{"currency":"chaos","amount":9},"item":{"amount":1,"stock":5}}]}}
    }}
    """)!;
    var ex = TradeClient.ParseExchange(sample);
    Check(ex.QueryId == "abc" && ex.Offers.Count == 2, "multi-offer listings skipped");
    Check(Math.Abs(ex.Offers[0].PricePerUnit - 200) < 1e-9, "cheapest offer is 200 per unit");
    var rate = CurrencyRates.FromOffers(ex.Offers);
    Check(rate is { } r && Math.Abs(r - 205) < 1e-9, "rate = median of cheapest offers");

    var listings = new List<Listing>
    {
        new("1", 1, "divine", "a", null, null, null), new("2", 250, "exalted", "b", null, null, null),
        new("3", 2, "divine", "c", null, null, null), new("4", 3, "weird-orb", "d", null, null, null)
    };
    var est = Estimator.From(listings, new Dictionary<string, double> { ["exalted"] = 1, ["divine"] = 200 });
    Check(est is { Currency: "exalted", Count: 3, Excluded: 1 } && Math.Abs(est.Median - 250) < 1e-9 && est.InDivine is { } d && Math.Abs(d - 1.25) < 1e-9, "estimate converts to exalted and excludes unknown currency");
    var fallback = Estimator.From(listings, null);
    Check(fallback is { Currency: "divine" }, "falls back to most common currency without rates");
    var listJson = JsonNode.Parse("""{"result":[{"id":"x","listing":{"indexed":"2026-12-01T10:00:00Z","account":{"name":"Z#9"},"price":{"amount":10,"currency":"exalted","type":"~price"}},"item":{"ilvl":81,"properties":[{"name":"Quality","values":[["+20%",1]]}]}}]}""")!;
    var l = TradeClient.ParseListings(listJson);
    Check(l.Count == 1 && l[0].Amount == 10 && l[0].ItemLevel == 81 && l[0].Quality == 20, "listing parsed");
    Console.WriteLine("[9] exchange parsing, rates, estimates ok");
}

// ---------- 9. importer vs shipped data ----------
if (RepoeDir is null || !File.Exists(Path.Combine(RepoeDir, "mods.json"))) Console.WriteLine("[10] importer parity: skipped (set REPOE_DIR to a RePoE poe2 data folder)");
else
{
    var imported = RePoEImporter.Transform(File.ReadAllText(Path.Combine(RepoeDir!, "mods.json")), File.ReadAllText(Path.Combine(RepoeDir!, "base_items.json")), "0.5.5.10");
    var shipped = JsonSerializer.Deserialize<ModDatabase>(File.ReadAllText(Path.Combine(DataDir, "mods.json")))!;
    bool same = imported.Categories.Count == shipped.Categories.Count;
    foreach (var (cat, list) in shipped.Categories)
    {
        var a = imported.Categories.GetValueOrDefault(cat);
        if (a is null || a.Count != list.Count) { same = false; Console.WriteLine($"  count differs in {cat}: C# {a?.Count} vs shipped {list.Count}"); continue; }
        var ta = a.Select(x => x.Text).OrderBy(x => x, StringComparer.Ordinal).ToList(); var tb = list.Select(x => x.Text).OrderBy(x => x, StringComparer.Ordinal).ToList();
        if (!ta.SequenceEqual(tb)) { same = false; Console.WriteLine($"  texts differ in {cat}: first diff {ta.Zip(tb).First(p => p.First != p.Second)}"); }
    }
    Check(same && imported.Bases.Count == shipped.Bases.Count, "C# importer output equals the shipped Python-generated data");
    Console.WriteLine($"[10] importer parity with shipped data: {(same ? "identical" : "DIFFERENT")}");
}

// ---------- 10. regex engine on real data ----------
{
    var dbm = JsonSerializer.Deserialize<ModDatabase>(File.ReadAllText(Path.Combine(DataDir, "mods.json")))!;
    int wrong = 0, total = 0, noShort = 0;
    foreach (var cat in dbm.Categories.Keys)
    {
        var pool = dbm.Entries(cat);
        var noise = cat == "Vendor" ? RegexEngine.GenericNoise.Concat(dbm.Bases).ToList() : cat.StartsWith("Item:") ? RegexEngine.GenericNoise.ToList() : new List<string>();
        foreach (var e in pool.Where(e => e.Kind != "base"))
        {
            var w = new List<string>();
            RegexEngine.Fragments(new[] { new Selection(e, null) }, pool, noise, w);
            total++;
            var bad = w.Where(x => x.Contains("also matches") || x.Contains("Self-test failed") || x.Contains("Invalid pattern")).ToList();
            wrong += bad.Count; if (bad.Count > 0 && wrong < 12) Console.WriteLine($"   [{cat}] {e.Text} -> {bad[0]}");
            noShort += w.Count(x => x.StartsWith("No short unique"));
        }
    }
    Check(wrong == 0, $"engine produced {wrong} wrong patterns");
    Console.WriteLine($"[11] engine on {total} real mods: wrong={wrong}, fell back to full text={noShort}");
}

// ---------- 11. economy data layer (synthetic poe.ninja responses shaped like the documented/community-described API) ----------
{
    const string currencyJson = """
    { "core": { "primary": "divine", "secondary": "exalted", "rates": { "exalted": 393.7, "chaos": 11.76 } },
      "lines": [
        { "id": "divine",  "primaryValue": 1.0,     "volumePrimaryValue": 900,  "maxVolumeCurrency": "exalted", "maxVolumeRate": 393.7, "sparkline": { "totalChange": 0, "data": [0,0,0,0,0,0,0] } },
        { "id": "exalted", "primaryValue": 0.00254, "volumePrimaryValue": 1200, "maxVolumeCurrency": "divine",  "maxVolumeRate": 0.00254, "sparkline": { "totalChange": 6.6, "data": [0,1,2,3,4,5,6.6] } },
        { "id": "chaos",   "primaryValue": 0.085,   "volumePrimaryValue": 300,  "maxVolumeCurrency": "divine",  "maxVolumeRate": 0.085,  "sparkline": { "totalChange": -2.0, "data": [0,-1,-2] } },
        { "id": "mirror",  "primaryValue": 9000,    "volumePrimaryValue": 0.2,  "sparkline": { "totalChange": 150, "data": [] } },
        { "id": "annul",   "primaryValue": 0.4,     "volumePrimaryValue": 50,   "sparkline": { "data": [10, 11, 12, null, 15] } },
        { "id": "thin",    "primaryValue": 0.01,    "volumePrimaryValue": 0.1,  "sparkline": { "totalChange": 180, "data": [] } },
        { "id": "crash",   "primaryValue": 0.01,    "volumePrimaryValue": 20,   "sparkline": { "totalChange": -99.6, "data": [] } }
      ],
      "items": [
        { "id": "divine",  "name": "Divine Orb",  "icon": "https://x/d.png", "tradeId": "divine" },
        { "id": "exalted", "name": "Exalted Orb", "icon": "https://x/e.png", "tradeId": "exalted" },
        { "id": "chaos",   "name": "Chaos Orb",   "icon": "https://x/c.png", "tradeId": "chaos" },
        { "id": "mirror",  "name": "Mirror of Kalandra", "tradeId": "mirror" },
        { "id": "annul",   "name": "Orb of Annulment", "tradeId": "annul" },
        { "id": "thin",    "name": "Thin Market Thing" },
        { "id": "crash",   "name": "Crashing Thing" }
      ] }
    """;
    const string uniquesJson = """
    { "lines": [
        { "id": 11, "itemId": "u1", "detailsId": "winters-bite", "name": "Winter's Bite", "baseType": "Frost Sceptre", "category": "weapon", "variant": null, "primaryValue": 20.0, "listingCount": 55, "corrupted": false, "icon": "https://x/w.png", "sparkLine": { "totalChange": 42.5, "data": [1,2,3] } },
        { "id": 12, "itemId": "u2", "detailsId": "few-listings", "name": "Rare Rumour", "baseType": "Ring", "primaryValue": 1.0, "listingCount": 3, "sparkLine": { "totalChange": 90, "data": [] } }
      ] }
    """;

    var dir = Path.Combine(Path.GetTempPath(), "ninja-test-" + Guid.NewGuid().ToString("N"));
    var clock = new DateTimeOffset(2026, 12, 6, 7, 0, 0, TimeSpan.Zero);
    var fake = new FakeNinja(currencyJson, uniquesJson);
    var client = new NinjaClient("test@example.com", dir, fake, () => clock) { Spacing = TimeSpan.Zero };
    var svc = new EconomyService(client) { League = "Test League" };

    var cur = EconomyCategories.Find("Currency")!;
    await svc.LoadCategoryAsync(cur);
    Check(fake.Requests.Count == 1 && fake.Requests[0].Contains("league=Test%20League") && fake.Requests[0].Contains("type=Currency") && fake.Requests[0].Contains("exchange/current/overview"), "request URL shape");
    Check(fake.UserAgents.All(u => u.Contains("PoE2Essentials") && u.Contains("test@example.com")), "descriptive User-Agent with contact");
    Check(svc.PrimaryId == "divine", "primary currency read from core.primary");

    await svc.LoadCategoryAsync(cur);   // within MaxAge: must not hit the network
    Check(fake.Requests.Count == 1, "fresh data is served from the disk cache with no request");

    clock = clock.AddMinutes(61);
    await svc.LoadCategoryAsync(cur);
    Check(fake.Requests.Count == 2 && fake.LastIfNoneMatch == "\"v1\"", "stale data revalidates with If-None-Match");

    clock = clock.AddMinutes(61); fake.FailNext = true;
    var stale = await svc.LoadCategoryAsync(cur);
    Check(stale.Stale && stale.Lines.Count == 7, "network failure falls back to cached data, marked stale");

    clock = clock.AddMinutes(1);
    await svc.LoadCategoryAsync(cur);                       // stale again -> revalidates (304) and refreshes the timestamp
    var before = fake.Requests.Count;
    clock = clock.AddMinutes(1);
    await svc.LoadCategoryAsync(cur, force: true);          // forced, but the copy is only 1 minute old
    Check(fake.Requests.Count == before, "forced refresh is ignored when the cached copy is under 5 minutes old");
    clock = clock.AddMinutes(10);
    await svc.LoadCategoryAsync(cur, force: true);
    Check(fake.Requests.Count == before + 1, "forced refresh goes to the network once the copy is older than 5 minutes");

    var rate = svc.Rate()!;
    Check(Math.Abs(rate.DivineInExalted - 393.7) < 0.1 && Math.Abs(rate.DivineInChaos!.Value - 11.76) < 0.01, "league exchange rate: divine in exalted and chaos");
    Check(rate.DivineInExaltedChange7d is { } ch && Math.Abs(ch - ((1 + 0.0) / (1 + 0.066) - 1) * 100) < 0.01, "7-day change of divine measured in exalted");
    Check(Math.Abs(svc.ExaltedPer("divine")!.Value - 393.7) < 0.1 && Math.Abs(svc.ExaltedPer("chaos")!.Value - 0.085 / 0.00254) < 0.01 && svc.ExaltedPer("exalted") == 1, "exalted per unit (used by the price checker)");
    var chaosLine = svc.Unit("chaos")!;
    Check(svc.Format(chaosLine) == "33.46 Exalted" || svc.Format(chaosLine).EndsWith("Exalted"), $"price formatting picks a sensible unit ({svc.Format(chaosLine)})");
    Check(svc.Format(svc.Unit("mirror")!).EndsWith("Divine") && svc.Format(svc.Unit("divine")!) == "1 Divine", "mirror and divine formatting");
    Check(Math.Abs(svc.Convert(10, svc.Unit("divine")!, svc.Unit("exalted")!)!.Value - 3937) < 1, "converter: 10 divine in exalted");

    var annul = svc.Unit("annul")!;
    Check(annul.Change7d is { } ac && Math.Abs(ac - 50) < 0.001 && annul.Spark.Count == 5 && annul.Spark[3] is null, "change computed from sparkline when totalChange is missing");

    await svc.LoadCategoryAsync(EconomyCategories.Find("UniqueWeapons")!);
    Check(fake.Requests.Last().Contains("stash/current/item/overview") && fake.Requests.Last().Contains("type=UniqueWeapons"), "item categories use the stash endpoint");
    var wb = svc.FindByName("winter's bite")!;
    Check(wb.Listings == 55 && wb.Change7d == 42.5 && wb.BaseType == "Frost Sceptre" && svc.Format(wb) == "20 Divine", "item line parsed (sparkLine spelling, listings)");

    var risers = svc.Risers(5).Select(l => l.Id).ToList(); var fallers = svc.Fallers(5).Select(l => l.Id).ToList();
    Check(risers.Contains("exalted") && risers.Contains("u1") && !risers.Contains("mirror") && !risers.Contains("thin") && !risers.Contains("u2"), $"risers exclude thin markets/few listings ({string.Join(",", risers)})");
    Check(fallers.FirstOrDefault() == "crash" && !risers.Contains("divine") && !risers.Contains("chaos") && !fallers.Contains("divine"), $"fallers/risers only contain real movers ({string.Join(",", fallers)})");
    Check(svc.MostTraded(2).Select(l => l.Id).SequenceEqual(new[] { "exalted", "divine" }) || svc.MostTraded(2)[0].Id == "exalted", "most traded by volume");
    Check(svc.Search("winter").Count == 1 && svc.Search("w").Count == 0, "search needs 2+ characters and spans loaded categories");
    Console.WriteLine($"[12] economy layer: rate 1 divine = {rate.DivineInExalted:0.#} exalted = {rate.DivineInChaos:0.##} chaos; risers {string.Join(",", risers)}; fallers {string.Join(",", fallers)}");
    try { Directory.Delete(dir, true); } catch { }
}


// ---------- 12. trade lookups switch and external rates ----------
{
    var tc = new TradeClient("") { Enabled = false };
    bool threw = false;
    try { await tc.SearchAsync(new System.Text.Json.Nodes.JsonObject()); } catch (TradeException) { threw = true; }
    Check(threw, "disabled trade client never sends a request");
    var cr = new CurrencyRates(tc) { External = id => id == "divine" ? 393.7 : id == "chaos" ? 33.5 : null };
    var got = await cr.GetAsync(new[] { "divine", "chaos", "exalted" });
    Check(got["divine"] == 393.7 && got["chaos"] == 33.5 && got["exalted"] == 1, "poe.ninja rates are used first, with no trade request");
    var gotUnknown = await cr.GetAsync(new[] { "mirror" });   // external has no answer, falls back to the (disabled) exchange: must not throw
    Check(!gotUnknown.ContainsKey("mirror"), "unknown currency without trade access is simply left out");
    Console.WriteLine("[13] trade switch and external rates ok");
}


// ---------- 13. hotkeys, keywords, images, limiter, cache, paths ----------
{
    Check(HotkeySpec.TryParse("Ctrl+Shift+E", out var m, out var vk, out _) && m == (HotkeySpec.Ctrl | HotkeySpec.Shift) && vk == 'E', "hotkey parse Ctrl+Shift+E");
    Check(HotkeySpec.Format(HotkeySpec.Ctrl | HotkeySpec.Alt, 0x7B) == "Ctrl+Alt+F12", "hotkey format F12");
    Check(HotkeySpec.Normalise("ctrl + d") == "Ctrl+D" && HotkeySpec.Normalise("alt+space") == "Alt+Space", "hotkey normalise");
    Check(HotkeySpec.Normalise("Ctrl+Shift") is null && HotkeySpec.Normalise("Ctrl+A+B") is null && HotkeySpec.Normalise("") is null && HotkeySpec.Normalise("Ctrl+Banana") is null, "invalid hotkeys rejected");
    foreach (var spec in new[] { "F1", "Ctrl+Num5", "Shift+Insert", "Win+Q", "Ctrl+Alt+Shift+/", "Alt+`" })
        Check(HotkeySpec.TryParse(spec, out var mm, out var vv, out _) && HotkeySpec.Format(mm, vv).Equals(spec, StringComparison.OrdinalIgnoreCase), "hotkey round trip " + spec);
    Check(HotkeySpec.IsModifierVk(0x11) && !HotkeySpec.IsModifierVk('A'), "modifier keys recognised");

    var seg = PobKeywords.Split("Adds 5 to 10 Fire Damage");
    Check(seg.Count == 3 && seg[1].Text == "Fire" && seg[1].Color == PobPalette.Fire, "keyword: Fire damage coloured");
    var res = PobKeywords.Split("+35% to Cold Resistance and Maximum Life");
    Check(res.Any(s => s.Text == "Cold Resistance" && s.Color == PobPalette.Cold) && res.Any(s => s.Text == "Life" && s.Color == PobPalette.Life), "keyword: resistance follows its element");
    Check(PobKeywords.Split("Rare Monsters").First().Color == PobPalette.Rare && PobKeywords.Split("Lifetime").Count == 1, "keyword: rarity words coloured, whole words only");
    Check(string.Concat(PobKeywords.Split("Energy Shield, Evasion Rating and Spirit").Select(s => s.Text)) == "Energy Shield, Evasion Rating and Spirit", "keyword split keeps all text");

    Check(ImageUrls.Normalize("/gen/image/abc/Chaos.png") == "https://web.poecdn.com/gen/image/abc/Chaos.png", "relative image path gets the CDN host");
    Check(ImageUrls.Normalize("https://web.poecdn.com/x.png") == "https://web.poecdn.com/x.png" && ImageUrls.Normalize("http://a/b.png") == "https://a/b.png" && ImageUrls.Normalize("//cdn/x.png") == "https://cdn/x.png" && ImageUrls.Normalize("gen/image/x") == "https://web.poecdn.com/gen/image/x", "image URL forms");
    Check(ImageUrls.Normalize("") is null && ImageUrls.Normalize(null) is null && ImageUrls.Normalize("not a url") is null, "junk image values give null");
    var exch = JsonNode.Parse("""{"core":{"primary":"divine"},"lines":[{"id":"a","primaryValue":1},{"id":"b","primaryValue":2},{"id":"c","primaryValue":3}],"items":[{"id":"a","name":"A","image":"/gen/image/a.png"},{"id":"b","name":"B","icon":"https://x/b.png"},{"id":"c","name":"C","iconUrl":"//x/c.png"}]}""")!;
    var parsed = NinjaParser.ParseExchange(exch, EconomyCategories.Find("Currency")!);
    Check(parsed.Lines[0].Icon == "https://web.poecdn.com/gen/image/a.png" && parsed.Lines[1].Icon == "https://x/b.png" && parsed.Lines[2].Icon == "https://x/c.png", "currency icons found under icon/image/iconUrl, relative or absolute");

    // rate limiter on a fake clock
    var t = new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);
    var rl = new RateLimiter(() => t, (d, _) => { t += d; return Task.CompletedTask; });
    var before = t;
    for (int i = 0; i < 3; i++) await rl.WaitAsync("search");
    Check(t == before, "burst within the window does not wait");
    await rl.WaitAsync("search");   // 4th request: default rule 4 per 10s with 1 spare = 3 allowed
    Check((t - before).TotalSeconds >= 10 - 0.001 && (t - before).TotalSeconds < 11, $"4th request waits for the window ({(t - before).TotalSeconds:0.0}s)");
    var t0 = t; await rl.WaitAsync("fetch");
    Check(t == t0, "fetch has its own budget, no wait after search");
    rl.Learn("search", "8:10:60,15:60:120", "1:10:0,1:60:0");
    t0 = t; for (int i = 0; i < 5; i++) await rl.WaitAsync("search");
    Check((t - t0).TotalSeconds < 1, "learned rules allow a bigger burst");
    rl.Block("fetch", TimeSpan.FromSeconds(30)); t0 = t; await rl.WaitAsync("fetch");
    Check((t - t0).TotalSeconds >= 30, "blocked kinds wait out the penalty");
    rl.Learn("exchange", "5:10:60", "5:10:20"); Check(rl.NextDelay("exchange").TotalSeconds >= 19, "restricted state from headers is honoured");
    Check(RateLimiter.ParseRules("8:10:60,15:60:120").Count == 2 && RateLimiter.ParseRules("junk").Count == 0, "rule header parsing");

    // price cache
    var cdir = Path.Combine(Path.GetTempPath(), "pc-" + Guid.NewGuid().ToString("N"));
    var ct = new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);
    var cache = new PriceCache(cdir, () => ct) { Ttl = TimeSpan.FromHours(10) };
    var key = PriceCache.Key("League A", "{\"q\":1}");
    Check(key != PriceCache.Key("League B", "{\"q\":1}") && key == PriceCache.Key("League A", "{\"q\":1}"), "cache key depends on league and query");
    cache.Put(key, new CachedSearch("qid", 12, new List<Listing> { new("1", 5, "exalted", "a#1", ct, 80, 20, "https://x/i.png") }, new List<ExchangeOffer>(), ct));
    var got = cache.Get(key);
    Check(got is { QueryId: "qid", Total: 12 } && got.Listings[0].IconUrl == "https://x/i.png" && got.Listings[0].Amount == 5, "cache round trip");
    ct = ct.AddHours(9); Check(cache.Get(key) is not null, "still fresh after 9 hours");
    ct = ct.AddHours(2); Check(cache.Get(key) is null, "expired after 11 hours");
    cache.Put(key, new CachedSearch("q2", 1, new(), new(), ct)); cache.Clear(); Check(cache.Get(key) is null, "clear empties the cache");
    try { Directory.Delete(cdir, true); } catch { }

    // folder migration and settings
    var local = Path.Combine(Path.GetTempPath(), "lad-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(Path.Combine(local, "PoE2Modpack")); File.WriteAllText(Path.Combine(local, "PoE2Modpack", "settings.json"), "{\"League\":\"Old League\"}");
    var root = AppPaths.Migrate(local);
    Check(root.EndsWith("PoE2Essentials") && File.Exists(Path.Combine(root, "settings.json")) && !Directory.Exists(Path.Combine(local, "PoE2Modpack")), "old data folder is moved to the new name");
    AppPaths.UseRoot(root);
    var st = Settings.Load(); Check(st.League == "Old League", "settings survive the migration");
    st.SummonHotkey = "Ctrl+Alt+Z"; st.SidebarCollapsed = true; st.PriceWindowWidth = 700; st.Save();
    Check(AppLifecycle.ParseWaitPid(new[] { "--wait-for-pid", "4321" }) == 4321 && AppLifecycle.ParseWaitPid(new[] { "x" }) is null && AppLifecycle.ParseWaitPid(new[] { "--wait-for-pid", "abc" }) is null && AppLifecycle.ParseWaitPid(new[] { "--wait-for-pid" }) is null, "restart argument parsing");
    var defaults = new Settings();
    Check(HotkeySpec.TryParse(defaults.RestartHotkey, out var rm, out var rv, out _) && HotkeySpec.TryParse(defaults.QuitAllHotkey, out var qm, out var qv, out _) && (rm, rv) != (qm, qv), "restart and close-all default hotkeys are valid and different");
var tcq = new TradeClient("") { League = "Test League" };
    var qbody = new System.Text.Json.Nodes.JsonObject { ["query"] = new System.Text.Json.Nodes.JsonObject { ["status"] = new System.Text.Json.Nodes.JsonObject { ["option"] = "any" } } };
    var qurl = tcq.TradeSiteQueryUrl(qbody);
    Check(qurl is not null && qurl.Contains("/trade2/search/poe2/Test%20League?q=%7B") && qurl.Contains("%22any%22"), "site link carries the league and the encoded query");
    Check(tcq.TradeSiteQueryUrl(new System.Text.Json.Nodes.JsonObject { ["x"] = new string('a', 3000) }) is null, "site link is dropped when too long to open");
        Check(new Settings().RunInTray, "tray is on by default"); Check(new TradeException("x") { Status = 400 }.Status == 400, "trade errors carry their HTTP status");
    var again = Settings.Load(); Check(again.SummonHotkey == "Ctrl+Alt+Z" && again.SidebarCollapsed && again.PriceWindowWidth == 700, "settings round trip");
    try { Directory.Delete(local, true); } catch { }
    Console.WriteLine("[14] hotkeys, keywords, images, limiter, cache, migration ok");
}


// ---------- 16. "any skill level" group pattern, on every page of the real data ----------
{
    var modsDb = JsonSerializer.Deserialize<ModDatabase>(File.ReadAllText(Path.Combine(DataDir, "mods.json")))!;
    int pools = 0, memberLines = 0;
    foreach (var cat in modsDb.Categories.Keys.Where(k => k == "Vendor" || k.StartsWith("Item:")))
    {
        var pool = modsDb.Entries(cat);
        var g = RegexEngine.SkillLevelGroup(pool);
        if (g is null) continue;
        pools++; memberLines += g.Members!.Sum(m => m.AllLines.Count());
        foreach (int? min in new int?[] { null, 1, 2, 3, 5 })
        {
            var w = new List<string>();
            var frags = RegexEngine.Fragments(new[] { new Selection(g, min) }, pool, RegexEngine.GenericNoise, w);
            Check(frags.Count == 1 && w.Count == 0, $"{cat}: any-skill-level pattern (min {min?.ToString() ?? "none"}) passes its own self-test" + (w.Count > 0 ? ": " + w[0] : ""));
        }
    }
    Check(pools >= 10, $"the group exists on {pools} pages of the real data");
    Console.WriteLine($"[16] any-skill-level group: {pools} pages, {memberLines} mod lines covered");

    var vendor = modsDb.Entries("Vendor");
    var vg = RegexEngine.SkillLevelGroup(vendor)!;
    var plain = RegexEngine.Fragments(new[] { new Selection(vg, null) }, vendor, RegexEngine.GenericNoise, new List<string>())[0];
    var rxAny = new System.Text.RegularExpressions.Regex(plain, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    Check(rxAny.IsMatch("+2 to Level of all Spell Skills") && rxAny.IsMatch("+1 to Level of all Minion Skills") && rxAny.IsMatch("+5 to Level of all Fire Spell Skills"), "any-skill-level matches different skill types");
    Check(!rxAny.IsMatch("+30% to Fire Resistance") && !rxAny.IsMatch("+# to maximum Life") && !rxAny.IsMatch("Requires: Level 70"), "any-skill-level ignores other lines");
    Check(plain.Length <= 12, $"any-skill-level pattern is short ({plain.Length} characters)");
    var min3 = RegexEngine.Fragments(new[] { new Selection(vg, 3) }, vendor, RegexEngine.GenericNoise, new List<string>())[0];
    var rx3 = new System.Text.RegularExpressions.Regex(min3, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    Check(rx3.IsMatch("+3 to Level of all Spell Skills") && rx3.IsMatch("+5 to Level of all Melee Skills") && !rx3.IsMatch("+2 to Level of all Spell Skills") && !rx3.IsMatch("+1 to Level of all Minion Skills"), "any-skill-level minimum is respected");
    Check(RegexEngine.SkillLevelGroup(modsDb.Entries("Waystone")) is null, "no group where there are no skill-level mods");
}

// ---------- 17. regex presets ----------
{
    var tmp = Path.Combine(Path.GetTempPath(), "poe2e-presets-" + Guid.NewGuid().ToString("N") + ".json");
    var st = new RegexPresetStore();
    Check(!st.Upsert(new RegexPreset { Name = "  Caster ring ", Page = "Vendor", State = { ["check:Ring"] = "1" }, DataVersion = "1" }), "a new preset is added");
    Check(st.Upsert(new RegexPreset { Name = "caster RING", Page = "Vendor", State = { ["check:Ring"] = "0" } }), "same name on the same page replaces it, ignoring case");
    st.Upsert(new RegexPreset { Name = "Caster ring", Page = "Items" });
    Check(st.Presets.Count == 2 && st.ForPage("Vendor").Count() == 1, "the same name can exist on another page");
    Check(st.Find("Vendor", "CASTER ring")?.State["check:Ring"] == "0", "lookup ignores case and spaces at the ends");
    Check(st.Save(tmp), "presets save");
    var back = RegexPresetStore.Load(tmp);
    Check(back.Presets.Count == 2 && back.Find("Items", "Caster ring") is not null && back.Find("Vendor", "caster ring")!.State["check:Ring"] == "0", "presets round trip through the file");
    Check(back.Remove("Vendor", "Caster ring") && !back.Remove("Vendor", "Caster ring") && back.Presets.Count == 1, "removing works once");
    Check(RegexPresetStore.Load(Path.Combine(Path.GetTempPath(), "does-not-exist-" + Guid.NewGuid().ToString("N") + ".json")).Presets.Count == 0, "a missing file gives an empty store");
    File.WriteAllText(tmp, "{ not json");
    Check(RegexPresetStore.Load(tmp).Presets.Count == 0, "a damaged file gives an empty store instead of an error");
    bool threw = false; try { new RegexPresetStore().Upsert(new RegexPreset { Name = "   ", Page = "Vendor" }); } catch (ArgumentException) { threw = true; }
    Check(threw && RegexPresetStore.CleanName(new string('x', 200)).Length == RegexPresetStore.MaxNameLength, "empty names are refused and long names are cut");
    try { File.Delete(tmp); } catch { }
    Console.WriteLine("[17] regex presets ok");
}

// ---------- 18. security rules ----------
{
    // Addresses that a web page can hand to the app must never reach the Windows shell unless they are plain web links.
    foreach (var bad in new[] { "file:///C:/Windows/System32/calc.exe", "ms-msdt:/id PCWDiagnostic", "javascript:alert(1)", @"\\server\share\a.exe", @"C:\Windows\notepad.exe",
                                "https://user:secret@evil.example/", "https://a.example/\nrm", "ftp://a.example/x", "data:text/html,<script>1</script>", "", "   ", "https://a.example/" + new string('a', 2100) })
        Check(!WebPolicy.IsSafeExternalUrl(bad, out _), "refused as an external address: " + (bad.Length > 40 ? bad[..40] + "…" : bad));
    Check(WebPolicy.IsSafeExternalUrl("https://poe.ninja/poe2/economy", out var okUri) && okUri.Host == "poe.ninja" && WebPolicy.IsSafeExternalUrl("http://example.com/", out _), "plain web links are allowed");

    var home = new Uri("https://www.filterblade.xyz/?game=Poe2");
    Check(WebPolicy.Navigation(new Uri("https://www.filterblade.xyz/x"), home, false) == NavDecision.Allow, "own site stays in the tab");
    Check(WebPolicy.Navigation(new Uri("https://filterblade.xyz/x"), home, false) == NavDecision.Allow && WebPolicy.Navigation(new Uri("https://api.filterblade.xyz/x"), home, false) == NavDecision.Allow, "own sub-domains stay in the tab");
    Check(WebPolicy.Navigation(new Uri("https://evilfilterblade.xyz/"), home, false) == NavDecision.OpenExternally, "a look-alike domain is not treated as the same site");
    Check(WebPolicy.Navigation(new Uri("https://filterblade.xyz.evil.example/"), home, false) == NavDecision.OpenExternally, "a domain that merely starts with the site's name is not the same site");
    Check(WebPolicy.Navigation(new Uri("https://example.org/"), home, false) == NavDecision.OpenExternally, "other sites open in the browser");
    Check(WebPolicy.Navigation(new Uri("https://accounts.example.org/login"), home, true) == NavDecision.Allow, "a tool that may sign in can reach any https site");
    Check(WebPolicy.Navigation(new Uri("http://www.filterblade.xyz/"), home, false) == NavDecision.OpenExternally && WebPolicy.Navigation(new Uri("http://example.org/"), home, true) == NavDecision.OpenExternally, "http is never loaded in a tab");
    foreach (var blocked in new[] { "file:///C:/x.html", "data:text/html,hi", "edge://settings", "about:srcdoc", "ms-settings:privacy", "ftp://example.org/", "https://user:pw@www.filterblade.xyz/" })
        Check(WebPolicy.Navigation(new Uri(blocked), home, true) == NavDecision.Block, "blocked in a tab: " + blocked);
    Check(WebPolicy.Navigation(new Uri("about:blank"), home, false) == NavDecision.Allow && WebPolicy.Navigation(new Uri("blob:https://www.filterblade.xyz/abc"), home, false) == NavDecision.Allow, "about:blank and the page's own blobs are allowed");

    foreach (var priv in new[] { "localhost", "127.0.0.1", "192.168.1.5", "10.0.0.2", "172.16.0.9", "169.254.1.1", "[::1]", "fe80::1", "2130706433", "printer.local", "nas.lan", "box.internal", "a.localhost" })
        Check(WebPolicy.IsPrivateOrLocalHost(priv), "private or local host: " + priv);
    Check(!WebPolicy.IsPrivateOrLocalHost("web.poecdn.com") && !WebPolicy.IsPrivateOrLocalHost("poe.ninja"), "public names are not private");
    Check(WebPolicy.IsSafeImageUrl("https://web.poecdn.com/gen/image/abc.png", out _) && !WebPolicy.IsSafeImageUrl("http://web.poecdn.com/a.png", out _) && !WebPolicy.IsSafeImageUrl("https://127.0.0.1/a.png", out _)
          && !WebPolicy.IsSafeImageUrl("https://192.168.0.1/router.png", out _) && !WebPolicy.IsSafeImageUrl("file:///C:/a.png", out _), "icons only come from public https addresses");

    Check(WebPolicy.NormalizeProxyBase("https://proxy.example.com/ninja/") == "https://proxy.example.com/ninja" && WebPolicy.NormalizeProxyBase("http://localhost:8080/") == "http://localhost:8080"
          && WebPolicy.NormalizeProxyBase("http://127.0.0.1:5000") == "http://127.0.0.1:5000", "a proxy address is accepted when https or on this computer");
    foreach (var badProxy in new[] { "http://192.168.1.2/", "http://example.com/", "https://u:p@x.example/", "https://x.example/?a=b", "ftp://x.example", "", "  ", "not a url" })
        Check(WebPolicy.NormalizeProxyBase(badProxy) is null, "proxy address refused: " + badProxy);

    var exe = Path.Combine(Path.GetTempPath(), "poe2e-" + Guid.NewGuid().ToString("N") + ".exe"); File.WriteAllText(exe, "x");
    var txt = Path.ChangeExtension(exe, ".txt"); File.WriteAllText(txt, "x");
    Check(WebPolicy.IsAcceptableProgramPath(exe) && !WebPolicy.IsAcceptableProgramPath(txt) && !WebPolicy.IsAcceptableProgramPath("pob.exe") && !WebPolicy.IsAcceptableProgramPath(@"\\server\share\pob.exe")
          && !WebPolicy.IsAcceptableProgramPath(Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N") + ".exe")), "only an existing local .exe can be started as Path of Building");
    try { File.Delete(exe); File.Delete(txt); } catch { }

    // A broken download must never replace good data.
    var shipped = JsonSerializer.Deserialize<ModDatabase>(File.ReadAllText(Path.Combine(DataDir, "mods.json")))!;
    Check(RePoEImporter.Problem(shipped) is null, "the bundled game data passes the update check");
    Check(RePoEImporter.Problem(new ModDatabase()) is not null, "an empty download is rejected");
    var gutted = JsonSerializer.Deserialize<ModDatabase>(File.ReadAllText(Path.Combine(DataDir, "mods.json")))!; gutted.Categories["Vendor"] = new();
    Check(RePoEImporter.Problem(gutted) is not null, "a download with an empty list is rejected");
    Console.WriteLine("[18] security rules ok");
}

// ---------- 19. downloads, archives and release pages ----------
{
    const string Repo = "PathOfBuildingCommunity/PathOfBuilding-PoE2";
    Check(GitHubReleases.IsValidRepo(Repo) && GitHubReleases.IsValidRepo("a/b.c-d") && !GitHubReleases.IsValidRepo("a/b/c") && !GitHubReleases.IsValidRepo("../x") && !GitHubReleases.IsValidRepo("a b/c") && !GitHubReleases.IsValidRepo("") && !GitHubReleases.IsValidRepo(null), "repository names are validated");
    Check(GitHubReleases.TagFromLocation(new Uri($"https://github.com/{Repo}/releases/tag/v0.24.0"), Repo) == "v0.24.0"
          && GitHubReleases.TagFromLocation(new Uri($"https://example.com/{Repo}/releases/tag/v0.24.0"), Repo) is null
          && GitHubReleases.TagFromLocation(new Uri("https://github.com/other/repo/releases/tag/v1"), Repo) is null
          && GitHubReleases.TagFromLocation(new Uri($"https://github.com/{Repo}/releases/tag/v1;calc"), Repo) is null
          && GitHubReleases.TagFromLocation(null, Repo) is null, "the release tag is read only from the expected address");
    var page = File.ReadAllText(Path.Combine(FixDir, "pob_expanded_assets.html"));
    var assets = GitHubReleases.ParseAssets(page, Repo, "v0.24.0");
    var portable = assets.FirstOrDefault(a => a.Name == "PathOfBuildingCommunity-PoE2-Portable.zip");
    Check(assets.Count == 2 && portable is not null && portable.Sha256 == "21cc9027d50ecdbca77bf6ff317aa9fc00f4f31ad49de81c39fb970ad207857a"
          && portable.Url == $"https://github.com/{Repo}/releases/download/v0.24.0/PathOfBuildingCommunity-PoE2-Portable.zip", "the real PoB release page gives the zip, its address and its checksum");
    Check(assets.Single(a => a.Name.EndsWith("Setup.exe")).Sha256 is { Length: 64 } && assets.All(a => a.Url.StartsWith("https://github.com/")), "each file has its own checksum; addresses are rebuilt, not copied from the page");
    Check(GitHubReleases.ParseAssets("<a href=\"/x/y/releases/download/v1/../../evil.exe\">", "x/y", "v1").Count == 0, "a file name with path tricks is ignored");
    Check(GitHubReleases.IsNewer("v0.24.0", "0.23.1") && !GitHubReleases.IsNewer("v0.23.1", "0.23.1") && !GitHubReleases.IsNewer("v0.2.0", "0.10.0") && GitHubReleases.IsNewer("1.0", "0.9.9") && !GitHubReleases.IsNewer("nightly", "1.0") && !GitHubReleases.IsNewer("v2", "garbage"), "version comparison");

    // --- zip: nothing may land outside the target folder ---
    var work = Path.Combine(Path.GetTempPath(), "poe2e-zip-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(work);
    string MakeZip(string file, params (string Name, int Size)[] entries)
    {
        var path = Path.Combine(work, file);
        using var fs = File.Create(path); using var za = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create);
        foreach (var (n, size) in entries) { var e = za.CreateEntry(n); using var w = e.Open(); w.Write(new byte[size]); }
        return path;
    }
    foreach (var evil in new[] { "../evil.txt", "a/../../evil.txt", "/abs/evil.txt", "C:/evil.txt", "C:\\evil.txt", "ok/file.txt:stream", "dir /x.txt", "a/b./c.txt", "..\\evil.txt" })
    {
        var dest = Path.Combine(work, "out-" + Guid.NewGuid().ToString("N"));
        bool refused = false; try { SafeZip.Extract(MakeZip("evil.zip", (evil, 10)), dest); } catch (InvalidDataException) { refused = true; }
        Check(refused && !File.Exists(Path.Combine(work, "evil.txt")) && !File.Exists(Path.Combine(Path.GetTempPath(), "evil.txt")), "archive entry refused: " + evil.Replace("\\", "\\"));
    }
    var good = Path.Combine(work, "good"); SafeZip.Extract(MakeZip("good.zip", ("Path of Building-PoE2.exe", 5), ("Data/a.txt", 3), ("Data/Sub/b.txt", 2)), good);
    Check(File.Exists(Path.Combine(good, "Path of Building-PoE2.exe")) && File.Exists(Path.Combine(good, "Data", "Sub", "b.txt")), "a normal archive unpacks");
    bool bomb = false; try { SafeZip.Extract(MakeZip("bomb.zip", ("a.bin", 5000), ("b.bin", 5000)), Path.Combine(work, "bomb"), maxTotalBytes: 6000); } catch (InvalidDataException) { bomb = true; }
    bool tooMany = false; try { SafeZip.Extract(MakeZip("many.zip", ("1.txt", 1), ("2.txt", 1), ("3.txt", 1)), Path.Combine(work, "many"), maxEntries: 2); } catch (InvalidDataException) { tooMany = true; }
    Check(bomb && tooMany, "an archive that expands too much, or has too many entries, is refused");

    // --- downloader ---
    var payload = System.Text.Encoding.UTF8.GetBytes(new string('x', 5000));
    var goodSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload));
    var calls = new List<string>();
    HttpResponseMessage Ok(byte[] b) => new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(b) };
    HttpResponseMessage Redirect(string to) { var r = new HttpResponseMessage(System.Net.HttpStatusCode.Found); r.Headers.Location = new Uri(to); return r; }
    SafeDownloader Dl(Func<HttpRequestMessage, HttpResponseMessage> f) => new(new HttpClient(new FakeHandler(r => { calls.Add(r.RequestUri!.ToString()); return f(r); })));
    var dest1 = Path.Combine(work, "dl1.bin");

    await Dl(r => r.RequestUri!.Host == "github.com" ? Redirect("https://release-assets.githubusercontent.com/blob/1?sig=abc") : Ok(payload)).DownloadFileAsync(new Uri("https://github.com/o/r/releases/download/v1/a.zip"), dest1, 1_000_000, goodSha, null, default);
    Check(File.Exists(dest1) && File.ReadAllBytes(dest1).Length == 5000 && !File.Exists(dest1 + ".part"), "a download from GitHub, redirected to its storage host, is kept when the checksum matches");
    Check(calls.Contains("https://release-assets.githubusercontent.com/blob/1?sig=abc"), "the redirect to GitHub's storage host was followed");

    async Task<string> Refused(Func<SafeDownloader> make, Uri url, string file, long max, string sha)
    {
        var d = Path.Combine(work, file);
        try { await make().DownloadFileAsync(url, d, max, sha, null, default); return "accepted"; }
        catch (InvalidOperationException) { return File.Exists(d) || File.Exists(d + ".part") ? "left a file" : "refused"; }
        catch (InvalidDataException) { return File.Exists(d) || File.Exists(d + ".part") ? "left a file" : "discarded"; }
        catch (ArgumentException) { return "bad argument"; }
    }
    Check(await Refused(() => Dl(_ => Ok(payload)), new Uri("https://github.com/o/r/x"), "wrong-hash.bin", 1_000_000, new string('0', 64)) == "discarded", "a file whose checksum does not match is discarded and leaves nothing behind");
    Check(await Refused(() => Dl(_ => Ok(payload)), new Uri("https://github.com/o/r/x"), "too-big.bin", 1000, goodSha) == "discarded", "a file larger than the limit is discarded");
    Check(await Refused(() => Dl(_ => Ok(payload)), new Uri("http://github.com/o/r/x"), "http.bin", 1_000_000, goodSha) == "refused", "http is refused");
    Check(await Refused(() => Dl(_ => Ok(payload)), new Uri("https://evil.example/x"), "host.bin", 1_000_000, goodSha) == "refused", "a host that is not on the list is refused");
    Check(await Refused(() => Dl(_ => Redirect("https://evil.example/payload.exe")), new Uri("https://github.com/o/r/x"), "redir.bin", 1_000_000, goodSha) == "refused", "a redirect to a host that is not on the list is refused");
    Check(await Refused(() => Dl(_ => Redirect("http://github.com/insecure")), new Uri("https://github.com/o/r/x"), "redir2.bin", 1_000_000, goodSha) == "refused", "a redirect down to http is refused");
    Check(await Refused(() => Dl(r => Redirect(r.RequestUri + "x")), new Uri("https://github.com/o/r/x"), "loop.bin", 1_000_000, goodSha) == "refused", "an endless redirect chain is cut off");
    foreach (var badHash in new[] { "", "abc", new string('z', 64), null! })
        Check(await Refused(() => Dl(_ => Ok(payload)), new Uri("https://github.com/o/r/x"), "nohash.bin", 1_000_000, badHash) == "bad argument", "a checksum is required: [" + badHash + "]");
    Check(await Dl(_ => Ok(payload)).GetStringAsync(new Uri("https://github.com/x"), 10_000, default) is { Length: 5000 }, "text downloads work");
    bool cap = false; try { await Dl(_ => Ok(payload)).GetStringAsync(new Uri("https://github.com/x"), 100, default); } catch (InvalidDataException) { cap = true; }
    Check(cap, "text downloads are size-limited");
    Check(await Dl(_ => Redirect($"https://github.com/{Repo}/releases/tag/v0.24.0")).GetRedirectTargetAsync(new Uri($"https://github.com/{Repo}/releases/latest"), default) is { } t && t.AbsolutePath.EndsWith("/tag/v0.24.0"), "a redirect target can be read without following it");
    try { Directory.Delete(work, true); } catch { }
    Console.WriteLine("[19] downloads, archives, release pages ok");
}

// ---------- 20. PoB installer, trade-data updater and update service, end to end against a fake GitHub ----------
{
    const string PobRepo = "PathOfBuildingCommunity/PathOfBuilding-PoE2";
    var root = Path.Combine(Path.GetTempPath(), "poe2e-upd-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
    AppPaths.UseRoot(root);

    byte[] ZipBytes(params (string Name, string Body)[] entries)
    {
        using var ms = new MemoryStream();
        using (var za = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
            foreach (var (n, b) in entries) { var e = za.CreateEntry(n); using var w = new StreamWriter(e.Open()); w.Write(b); }
        return ms.ToArray();
    }
    string Sha(byte[] b) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b)).ToLowerInvariant();
    HttpResponseMessage Found(string to) { var r = new HttpResponseMessage(System.Net.HttpStatusCode.Found); r.Headers.Location = new Uri(to); return r; }
    HttpResponseMessage Body(string text) => new(System.Net.HttpStatusCode.OK) { Content = new StringContent(text) };
    HttpResponseMessage Bytes(byte[] b) => new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(b) };

    // a fake GitHub that publishes PoB v9.9.9 with the given zip, claiming the given checksum
    SafeDownloader FakePobSite(byte[] zip, string claimedSha, List<string>? log = null) => new(new HttpClient(new FakeHandler(r =>
    {
        var url = r.RequestUri!.ToString(); log?.Add(url);
        if (url == $"https://github.com/{PobRepo}/releases/latest") return Found($"https://github.com/{PobRepo}/releases/tag/v9.9.9");
        if (url == $"https://github.com/{PobRepo}/releases/expanded_assets/v9.9.9")
            return Body($"<li><a href=\"/{PobRepo}/releases/download/v9.9.9/PathOfBuildingCommunity-PoE2-Portable.zip\">zip</a><span>sha256:{claimedSha}</span></li>");
        if (url.EndsWith("Portable.zip")) return Found("https://release-assets.githubusercontent.com/blob/pob?sig=1");
        if (url.StartsWith("https://release-assets.githubusercontent.com/blob/pob")) return Bytes(zip);
        return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
    })));

    var goodZip = ZipBytes(("Path of Building-PoE2.exe", "MZ"), ("Data/x.lua", "return 1"));
    var exeFound = await PobInstaller.InstallAsync(FakePobSite(goodZip, Sha(goodZip)), null, default);
    Check(exeFound == Path.Combine(PobInstaller.DefaultDir, "Path of Building-PoE2.exe") && File.Exists(exeFound) && File.Exists(Path.Combine(PobInstaller.DefaultDir, "Data", "x.lua")), "PoB is downloaded, verified and unpacked into the app's own folder");
    Check(!Directory.Exists(PobInstaller.DefaultDir + ".installing") && !Directory.EnumerateFiles(Path.Combine(root, "downloads")).Any(), "no half-installed or leftover files remain");
    var again = new List<string>();
    Check(await PobInstaller.InstallAsync(FakePobSite(goodZip, Sha(goodZip), again), null, default) == exeFound && again.Count == 0, "an existing install is left alone, with no network use");
    Check(PobInstaller.Locate(null) == exeFound && PobInstaller.Locate(@"C:\nope\x.exe") == exeFound, "the installed copy is found when no path is set, or the set path is unusable");

    Directory.Delete(PobInstaller.DefaultDir, true);
    async Task<bool> InstallFails(byte[] zip, string claimed) { try { await PobInstaller.InstallAsync(FakePobSite(zip, claimed), null, default); return false; } catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException) { return !Directory.Exists(PobInstaller.DefaultDir); } }
    Check(await InstallFails(goodZip, new string('0', 64)), "a download that does not match the published checksum installs nothing");
    var evilZip = ZipBytes(("Path of Building-PoE2.exe", "MZ"), ("../escape.txt", "x"));
    Check(await InstallFails(evilZip, Sha(evilZip)) && !File.Exists(Path.Combine(root, "tools", "escape.txt")) && !File.Exists(Path.Combine(root, "escape.txt")), "a verified archive that tries to write outside its folder installs nothing");
    var noExe = ZipBytes(("readme.txt", "hi"));
    Check(await InstallFails(noExe, Sha(noExe)), "an archive without the program installs nothing");
    var noSha = new SafeDownloader(new HttpClient(new FakeHandler(r => r.RequestUri!.AbsolutePath.EndsWith("/latest") ? Found($"https://github.com/{PobRepo}/releases/tag/v9.9.9")
        : r.RequestUri.AbsolutePath.Contains("expanded_assets") ? Body($"<a href=\"/{PobRepo}/releases/download/v9.9.9/PathOfBuildingCommunity-PoE2-Portable.zip\">z</a>") : Bytes(goodZip))));
    bool refusedNoSha = false; try { await PobInstaller.InstallAsync(noSha, null, default); } catch (InvalidOperationException) { refusedNoSha = true; }
    Check(refusedNoSha && !Directory.Exists(PobInstaller.DefaultDir), "a release without a published checksum is not installed");

    // --- trade data: identical data is accepted; data with unsupported selection rules is refused ---
    var bundled = StatDatabase.DataDir;
    string Raw(string f) => File.ReadAllText(Path.Combine(bundled, f));
    string ItemsFor(IEnumerable<string> bases, Dictionary<string, string> tags) =>
        string.Join("\n", bases.Select(b => System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?> { ["name"] = b, ["namespace"] = "ITEM", ["tradeTag"] = tags.GetValueOrDefault(b) }))) + "\n";
    var bundledBases = System.Text.Json.JsonSerializer.Deserialize<List<string>>(Raw("bases.json"))!;
    var bundledTags = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(Raw("trade_tags.json"))!;
    var tagsOnly = bundledTags.Keys.Where(k => !bundledBases.Contains(k)).Select(k => System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?> { ["name"] = k, ["tradeTag"] = bundledTags[k] }));
    var itemsText = ItemsFor(bundledBases, bundledTags) + string.Join("\n", tagsOnly) + "\n";
    var (derivedBases, derivedTags) = TradeDataUpdater.DeriveLists(itemsText);
    Check(derivedBases.SequenceEqual(bundledBases) && derivedTags.Count == bundledTags.Count && derivedTags.All(kv => bundledTags[kv.Key] == kv.Value), "the base and tag lists are derived from the item list exactly as the bundled ones were");

    SafeDownloader FakeTradeSite(string stats, string items) => new(new HttpClient(new FakeHandler(r => r.RequestUri!.AbsolutePath.EndsWith("stats.ndjson") ? Body(stats) : r.RequestUri.AbsolutePath.EndsWith("items.ndjson") ? Body(items) : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound))));
    var o1 = await TradeDataUpdater.UpdateAsync(FakeTradeSite(Raw("stats.ndjson"), itemsText), default);
    Check(o1.Kind == UpdateKind.Updated && File.Exists(Path.Combine(StatDatabase.UpdatedDir, "stats.ndjson")) && File.Exists(Path.Combine(StatDatabase.UpdatedDir, "LICENSE-ExiledExchange2.txt")), "new trade data that passes the checks is installed, with its licence notice: " + o1.Message);
    Check(StatDatabase.Load().Count == StatDatabase.Load(bundled).Count, "the app loads the updated data");
    var o2 = await TradeDataUpdater.UpdateAsync(FakeTradeSite(Raw("stats.ndjson"), itemsText), default);
    Check(o2.Kind == UpdateKind.Unchanged, "data already checked is not processed again");

    // the real shape of the newest upstream data: a group whose rule picks a stat by item type
    var selectGroup = "{\"resolve\":{\"strat\":\"percent-merge\",\"test\":[{\"rune\":\"Body Armour\"},null]},\"stats\":[{\"ref\":\"# to Spirit\",\"better\":1,\"matchers\":[{\"string\":\"# to Spirit\"}],\"trade\":{\"ids\":{\"explicit\":[\"explicit.stat_1\"]}},\"id\":\"a\"},{\"ref\":\"# to Spirit\",\"better\":1,\"matchers\":[{\"string\":\"# to Spirit\"}],\"trade\":{\"ids\":{\"explicit\":[\"explicit.stat_2\"]}},\"id\":\"b\"}]}";
    Directory.Delete(StatDatabase.UpdatedDir, true); File.Delete(Path.Combine(root, "trade-data-state.json"));
    var o3 = await TradeDataUpdater.UpdateAsync(FakeTradeSite(Raw("stats.ndjson") + "\n" + selectGroup + "\n", itemsText), default);
    Check(o3.Kind == UpdateKind.Rejected && o3.Message.Contains("percent-merge") && !Directory.Exists(StatDatabase.UpdatedDir), "data with a selection rule the app does not understand is refused and nothing is installed");
    var dbSel = StatDatabase.Load(bundled); 
    var trimmed = string.Join("\n", Raw("stats.ndjson").Split('\n').Take(500));
    File.Delete(Path.Combine(root, "trade-data-state.json"));
    var o4 = await TradeDataUpdater.UpdateAsync(FakeTradeSite(trimmed, itemsText), default);
    Check(o4.Kind == UpdateKind.Rejected && !Directory.Exists(StatDatabase.UpdatedDir), "data that has lost most of its stats is refused");
    File.Delete(Path.Combine(root, "trade-data-state.json"));
    var o5 = await TradeDataUpdater.UpdateAsync(FakeTradeSite("", ""), default);
    Check(o5.Kind == UpdateKind.Rejected, "an empty download is refused");
    var o6 = await TradeDataUpdater.UpdateAsync(new SafeDownloader(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError)))), default);
    Check(o6.Kind == UpdateKind.Failed, "a failing server is reported, not thrown");

    // the gate on the real, wrapped upstream layout (merge groups are understood, the others are not)
    var mergeGroup = selectGroup.Replace("percent-merge", "trivial-merge");
    var dir = Path.Combine(root, "merge"); Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "stats.ndjson"), mergeGroup + "\n{\"ref\":\"# to Spirit\",\"matchers\":[{\"string\":\"# to Strength\"}],\"trade\":{\"ids\":{\"explicit\":[\"explicit.stat_3\"]}}}\n{ not json\n{\"x\":1}\n");
    var merged = StatDatabase.Load(dir);
    Check(merged.UnsupportedGroups == 0 && merged.HasText("# to Spirit") && merged.IdSignature("# to Spirit") == "explicit.stat_1;explicit.stat_2" && merged.SkippedRows >= 2, "merge groups combine their ids; unreadable lines are skipped, not fatal");

    // --- update service: app check ---
    var settings = new Settings { UpdateRepo = "me/app", CheckAppUpdates = true, AutoUpdateData = false };
    var installerBytes = ZipBytes(("setup", "x"));
    SafeDownloader FakeAppSite(string tag, string assetsHtml) => new(new HttpClient(new FakeHandler(r =>
        r.RequestUri!.AbsolutePath.EndsWith("/releases/latest") ? Found($"https://github.com/me/app/releases/tag/{tag}")
        : r.RequestUri.AbsolutePath.Contains("expanded_assets") ? Body(assetsHtml) : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound))));
    var installerHtml = $"<a href=\"/me/app/releases/download/v99.0.0/PoE2Essentials-Setup-99.0.0.exe\">i</a> sha256:{Sha(installerBytes)}";
    var svcNew = new UpdateService(settings, FakeAppSite("v99.0.0", installerHtml));
    var rep = await svcNew.RunAsync();
    Check(rep.AppUpdate is { Tag: "v99.0.0", Installer.Name: "PoE2Essentials-Setup-99.0.0.exe" } && rep.App.Contains("99.0.0") && !svcNew.Due, "a newer app version is reported with its installer, and the next automatic check waits a day");
    // no checksum shown on the release page: the SHA256SUMS.txt attached to the same release is used
    var noDigestHtml = "<a href=\"/me/app/releases/download/v99.0.0/PoE2Essentials-Setup-99.0.0.exe\">i</a> <a href=\"/me/app/releases/download/v99.0.0/SHA256SUMS.txt\">s</a>";
    var sumsText = $"{Sha(installerBytes)}  PoE2Essentials-Setup-99.0.0.exe\n{new string('a', 64)}  PoE2Essentials-Portable-99.0.0.zip\n";
    var svcSums = new UpdateService(settings, new SafeDownloader(new HttpClient(new FakeHandler(r =>
        r.RequestUri!.AbsolutePath.EndsWith("/releases/latest") ? Found("https://github.com/me/app/releases/tag/v99.0.0")
        : r.RequestUri.AbsolutePath.Contains("expanded_assets") ? Body(noDigestHtml)
        : r.RequestUri.AbsolutePath.EndsWith("SHA256SUMS.txt") ? Body(sumsText) : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)))));
    Check((await svcSums.RunAsync()).AppUpdate?.Installer?.Sha256 == Sha(installerBytes), "without a checksum on the release page the release's SHA256SUMS.txt supplies it");
    var parsedSums = GitHubReleases.ParseChecksums(sumsText + "garbage line\n" + new string('b', 63) + "  short.exe\n" + new string('C', 64) + " *Star.exe\r\n");
    Check(parsedSums.Count == 3 && parsedSums["Star.exe"] == new string('c', 64) && !parsedSums.ContainsKey("short.exe"), "checksum files are read leniently and bad lines are ignored");
    var fakeExe = Path.Combine(root, "Setup.exe"); File.WriteAllText(fakeExe, "x");
    var inst = UpdateService.CreateInstallerStart(fakeExe);
    Check(inst is not null && inst.Arguments.Contains("/SILENT") && inst.UseShellExecute && UpdateService.CreateInstallerStart(Path.Combine(root, "missing.exe")) is null && UpdateService.CreateInstallerStart(@"\\\\host\\share\\a.exe") is null, "the installer is started silently, and only from an existing local exe");
    var svcSame = new UpdateService(new Settings { UpdateRepo = "me/app" }, FakeAppSite("v" + AppInfo.Version, ""));
    Check((await svcSame.RunAsync()).AppUpdate is null, "the same version is not reported as an update");
    Check((await new UpdateService(new Settings { UpdateRepo = "" }, FakeAppSite("v99", "")).RunAsync()).App.Contains("Not set up"), "without a repository the app check says how to set it up");
    Check((await new UpdateService(new Settings { UpdateRepo = "../../etc" }, FakeAppSite("v99", "")).RunAsync()).AppUpdate is null, "an invalid repository name is not used");
    var sv = new UpdateService(settings, new SafeDownloader(new HttpClient(new FakeHandler(r =>
        r.RequestUri!.AbsolutePath.EndsWith("/releases/latest") ? Found("https://github.com/me/app/releases/tag/v99.0.0") : r.RequestUri.AbsolutePath.Contains("expanded_assets") ? Body(installerHtml) : r.RequestUri.AbsolutePath.EndsWith(".exe") ? Bytes(installerBytes) : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)))));
    var path = await sv.DownloadInstallerAsync((await sv.RunAsync()).AppUpdate!, null, default);
    Check(File.Exists(path) && Sha(File.ReadAllBytes(path)) == Sha(installerBytes), "the installer of a newer version is downloaded and verified");
    var tamper = new UpdateService(settings, new SafeDownloader(new HttpClient(new FakeHandler(r =>
        r.RequestUri!.AbsolutePath.EndsWith("/releases/latest") ? Found("https://github.com/me/app/releases/tag/v99.0.0") : r.RequestUri.AbsolutePath.Contains("expanded_assets") ? Body(installerHtml) : Bytes(new byte[] { 1, 2, 3 })))));
    bool tamperRefused = false; try { await tamper.DownloadInstallerAsync((await tamper.RunAsync()).AppUpdate!, null, default); } catch (InvalidDataException) { tamperRefused = true; }
    Check(tamperRefused, "a tampered installer is refused");
    try { Directory.Delete(Path.Combine(Path.GetTempPath(), "PoE2Essentials-update"), true); Directory.Delete(root, true); } catch { }
    Console.WriteLine("[20] PoB installer, trade-data updater, update service ok");
}

// ---------- 21. data-driven Vendor layout ----------
{
    var layoutDb = JsonSerializer.Deserialize<ModDatabase>(File.ReadAllText(Path.Combine(DataDir, "mods.json")))!;
    var pool = layoutDb.Entries("Vendor");
    var layout = RegexLayout.Load(Path.Combine(DataDir, "regex-layout.json"));
    Check(layout.Problem() is null && layout.Vendor.Count == 4, "the bundled layout file is valid");
    var parts = layout.Partition(pool);

    // the old, hard-coded rules, as the reference
    bool Has(ModEntry e, string rx) => System.Text.RegularExpressions.Regex.IsMatch(e.Text, rx, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    var oSkills = pool.Where(e => Has(e, "level of")).ToList();
    var oResist = pool.Where(e => !oSkills.Contains(e) && Has(e, "resistance|movement speed")).ToList();
    var oOffence = pool.Where(e => !oSkills.Contains(e) && !oResist.Contains(e) && Has(e, "damage|attack speed|cast speed|critical")).ToList();
    var oRest = pool.Where(e => !oSkills.Contains(e) && !oResist.Contains(e) && !oOffence.Contains(e)).ToList();
    List<ModEntry> Part(string title) => parts.First(p => p.Rule.Title == title).Entries;
    Check(Part("Skill levels").SequenceEqual(oSkills) && Part("Resistances & movement").SequenceEqual(oResist) && Part("Offence").SequenceEqual(oOffence) && Part("Life, mana, attributes & more").SequenceEqual(oRest),
          "the data-driven layout splits the Vendor list exactly as the old fixed rules did");
    Check(parts.Select(p => p.Rule.Title).SequenceEqual(new[] { "Resistances & movement", "Offence", "Life, mana, attributes & more", "Skill levels" }) && parts.Sum(p => p.Entries.Count) == pool.Count, "panels keep their order and no modifier is lost");
    Check(Part("Offence").Any(e => e.Text == "#% increased Attack Speed") && Part("Life, mana, attributes & more").Any(e => e.Text == "+# to all Attributes"), "the entries added by the Vendor-filter fix appear in the right panels");

    // a game update that brings a new kind of modifier is handled by data alone
    var newMod = new ModEntry("x", "Gain # Rage on Hit", "Vendor", true);
    Check(layout.Partition(pool.Append(newMod).ToList()).First(p => p.Rule.Title == "Life, mana, attributes & more").Entries.Contains(newMod), "an unknown new modifier lands in the catch-all panel");
    var tmpLayout = Path.Combine(Path.GetTempPath(), "layout-" + Guid.NewGuid().ToString("N") + ".json");
    File.WriteAllText(tmpLayout, "{\"version\":1,\"vendor\":[{\"title\":\"Rage\",\"match\":\"rage\",\"priority\":0},{\"title\":\"Everything else\",\"match\":\".*\",\"priority\":9}]}");
    var custom = RegexLayout.Load(tmpLayout).Partition(pool.Append(newMod).ToList());
    Check(custom.Count == 2 && custom[0].Rule.Title == "Rage" && custom[0].Entries.Contains(newMod), "a changed layout file changes the panels without any code change");
    File.WriteAllText(tmpLayout, "{\"version\":1,\"vendor\":[{\"title\":\"Broken\",\"match\":\"(\"}]}");
    Check(RegexLayout.Load(tmpLayout).Vendor.Count == 4, "an invalid layout file is ignored in favour of the built-in layout");
    File.WriteAllText(tmpLayout, "not json at all");
    Check(RegexLayout.Load(tmpLayout, Path.Combine(DataDir, "regex-layout.json")).Vendor.Count == 4 && RegexLayout.Load(Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N"))).Vendor.Count == 4, "a damaged or missing layout file falls back safely");
    try { File.Delete(tmpLayout); } catch { }
    Console.WriteLine("[21] data-driven vendor layout ok");
}

// ---------- 22. open slots, unique Exact ticks, unidentified and other items, default quality ----------
{
    ParsedItem Rare(string text) { var x = ItemParser.Parse(text, db); db.Annotate(x); return x; }
    string Adv(string rarity, params string[] mods) =>
        "Item Class: Rings\nRarity: " + rarity + "\nDoom Loop\nSapphire Ring\n--------\nItem Level: 80\n--------\n" + string.Join("\n", mods) + "\n";
    var rare = Rare(Adv("Rare",
        "{ Prefix Modifier \"Glowing\" (Tier: 2) — Mana }\n+60(50-70) to maximum Mana",
        "{ Suffix Modifier \"of Ice\" (Tier: 1) — Cold, Resistance }\n+30(25-35)% to Cold Resistance",
        "{ Suffix Modifier \"of Fire\" (Tier: 2) — Fire, Resistance }\n+22(20-30)% to Fire Resistance"));
    var rows = TradeQuery.DefaultRows(rare, SearchMode.Close, db);
    var open = rows.Where(r => r.Mod.Kind == ModKind.Pseudo && !r.IsTotal).ToList();
    Check(open.Count == 2 && open.Any(r => r.Mod.Normalised.Contains("Prefix") && r.Min == 2) && open.Any(r => r.Mod.Normalised.Contains("Suffix") && r.Min == 1), "open prefix (2) and suffix (1) rows are offered in the normal modes");
    Check(open.All(r => !r.Enabled && r.Usable), "open-slot rows are usable but unticked by default");
    Check(!TradeQuery.Build(rare, rows, new TradeOptions()).ToJsonString().Contains("empty_"), "unticked open slots stay out of the query");
    open[0].Enabled = true;
    Check(TradeQuery.Build(rare, rows, new TradeOptions()).ToJsonString().Contains("pseudo.pseudo_number_of_empty_"), "a ticked open slot goes into the query");
    var full = Rare(Adv("Rare",
        "{ Prefix Modifier \"A\" (Tier: 1) — Mana }\n+60(50-70) to maximum Mana", "{ Prefix Modifier \"B\" (Tier: 1) — Life }\n+60(50-70) to maximum Life",
        "{ Prefix Modifier \"C\" (Tier: 1) — Life }\n+40(30-50) to maximum Life",
        "{ Suffix Modifier \"D\" (Tier: 1) — Resistance }\n+30(25-35)% to Cold Resistance", "{ Suffix Modifier \"E\" (Tier: 1) — Resistance }\n+22(20-30)% to Fire Resistance",
        "{ Suffix Modifier \"F\" (Tier: 1) — Resistance }\n+22(20-30)% to Lightning Resistance"));
    Check(!TradeQuery.DefaultRows(full, SearchMode.Close, db).Any(r => r.Mod.Kind == ModKind.Pseudo && r.Mod.Normalised.Contains("Empty") && !r.IsTotal), "a full rare has no open-slot rows");
    var magic = Rare(Adv("Magic", "{ Prefix Modifier \"Glowing\" (Tier: 2) — Mana }\n+60(50-70) to maximum Mana"));
    var mo = TradeQuery.DefaultRows(magic, SearchMode.Close, db).Where(r => r.Mod.Kind == ModKind.Pseudo && !r.IsTotal).ToList();
    Check(mo.Count == 1 && mo[0].Mod.Normalised.Contains("Suffix"), "a magic item with one prefix has one open suffix");
    var noAdv = Rare("Item Class: Rings\nRarity: Rare\nDoom Loop\nSapphire Ring\n--------\nItem Level: 80\n--------\n+30% to Cold Resistance\n");
    Check(!TradeQuery.DefaultRows(noAdv, SearchMode.Close, db).Any(r => r.Mod.Normalised.Contains("Empty")), "no open-slot rows without advanced info (prefix/suffix unknown)");
    var norm = Rare("Item Class: Rings\nRarity: Normal\nSapphire Ring\n--------\nItem Level: 80\n");
    Check(!TradeQuery.DefaultRows(norm, SearchMode.Close, db).Any(r => r.Mod.Normalised.Contains("Empty")), "a normal item has no open-slot rows");
    Check(TradeQuery.CraftingRows(rare, db).Count(r => r.Mod.Kind == ModKind.Pseudo && r.Enabled) == 2, "crafting base still ticks its open slots");

    // uniques: every usable line ticked in Exact
    var uq = Load("The Eternal Spark");
    var uClose = TradeQuery.DefaultRows(uq, SearchMode.Close, db);
    var uExact = TradeQuery.DefaultRows(uq, SearchMode.Exact, db);
    var usableMods = uExact.Where(r => r.Usable && !r.IsTotal).ToList();
    Check(usableMods.Count > 0 && usableMods.All(r => r.Enabled), "unique in Exact: every usable modifier is ticked");
    Check(uExact.Where(r => r.IsTotal).All(r => !r.Enabled), "unique in Exact: combined totals stay unticked");
    Check(usableMods.Where(r => r.Min is not null).All(r => r.Min == Math.Floor(r.Mod.Values[0].Value)), "unique in Exact: minimum is the exact roll");
    var synced = TradeQuery.DefaultRows(uq, SearchMode.Close, db);
    TradeQuery.SyncTicks(synced, uq, SearchMode.Exact);
    Check(synced.Where(r => r.Usable && !r.IsTotal).All(r => r.Enabled), "switching to Exact ticks every line of a unique");
    synced.First(r => r.Usable && !r.IsTotal).Enabled = false; synced.First(r => r.Usable && !r.IsTotal).Touched = true;
    TradeQuery.SyncTicks(synced, uq, SearchMode.Close); TradeQuery.SyncTicks(synced, uq, SearchMode.Exact);
    Check(!synced.First(r => r.Usable && !r.IsTotal).Enabled, "a line the person unticked stays unticked when the mode changes");
    TradeQuery.SyncTicks(synced, uq, SearchMode.Close);
    Check(synced.Where(r => r.Usable && !r.IsTotal && !r.Touched).Select(r => r.Enabled).SequenceEqual(uClose.Where(r => r.Usable && !r.IsTotal).Skip(1).Select(r => r.Enabled)), "leaving Exact restores the normal ticks");
    var rareLike = Rare(Adv("Rare", "{ Suffix Modifier \"of Ice\" (Tier: 4) — Cold }\n+30(25-35)% to Cold Resistance"));
    Check(!TradeQuery.DefaultRows(rareLike, SearchMode.Exact, db).First(r => r.Usable).Enabled, "Exact does not tick tier 4+ lines of non-uniques");

    // unidentified
    var unid = Rare("Item Class: Rings\nRarity: Rare\nSapphire Ring\n--------\nItem Level: 80\n--------\nUnidentified\n");
    Check(unid.Unidentified && unid.BaseType == "Sapphire Ring", "unidentified rare: the name line is the base type");
    var uj = TradeQuery.Build(unid, TradeQuery.DefaultRows(unid, SearchMode.Close, db), new TradeOptions()).ToJsonString();
    Check(uj.Contains("\"type\":\"Sapphire Ring\"") && uj.Contains("\"identified\":{\"option\":\"false\"}") && uj.Contains("\"rarity\":{\"option\":\"rare\"}") && !uj.Contains("\"name\""), "unidentified query: base type, rarity, identified=false, no name");
    var unidU = Rare("Item Class: Rings\nRarity: Unique\nSapphire Ring\n--------\nItem Level: 80\n--------\nUnidentified\n");
    Check(!TradeQuery.Build(unidU, TradeQuery.DefaultRows(unidU, SearchMode.Close, db), new TradeOptions()).ToJsonString().Contains("\"name\""), "unidentified unique is searched without a name");
    var unidTool = Rare("Item Class: Trap Tools\nRarity: Magic\nDeft Trap Tool\n--------\nItem Level: 40\n--------\nUnidentified\n");
    Check(unidTool.Kind == ItemKind.Equipment && unidTool.Unidentified && unidTool.BaseType.Length > 0, "an unidentified item of any class (trap tool) parses");

    // everything else can be checked
    var oddCur = ItemParser.Parse("Item Class: Stackable Currency\nRarity: Currency\nSome Brand New Orb\n--------\nStack Size: 3/20\n", db);
    Check(oddCur.Kind == ItemKind.Other && oddCur.StackSize == 3, "currency without an exchange listing is searched by name (kind Other)");
    var oj = TradeQuery.Build(oddCur, new List<FilterRow>(), new TradeOptions()).ToJsonString();
    Check(oj.Contains("\"type\":\"Some Brand New Orb\""), "kind Other: searched by its name as type");
    var quest = ItemParser.Parse("Item Class: Quest Items\nRarity: Quest\nAn Odd Key\n--------\nSomething.\n", db);
    Check(quest.Kind == ItemKind.Other, "an unknown rarity is searched by name");
    var relic = ItemParser.Parse("Item Class: Relics\nRarity: Rare\nOld Thing\nAmber Relic\n--------\nItem Level: 75\n", db);
    Check(relic.Kind == ItemKind.Equipment, "relics are no longer refused");

    // default quality
    ParsedItem Q(string cls, string rarity, int q) => new() { ItemClass = cls, Rarity = rarity, Quality = q, Kind = ItemKind.Equipment };
    Check(ItemProperties.DefaultQuality(Q("Body Armours", "Normal", 28)) == 28 && ItemProperties.DefaultQuality(Q("Body Armours", "Normal", 20)) is null, "quality counts only above 20");
    Check(ItemProperties.DefaultQuality(Q("Bows", "Rare", 28)) is null && ItemProperties.DefaultQuality(Q("Bows", "Unique", 28)) == 28, "quality is left out on rare items");
    Check(ItemProperties.DefaultQuality(Q("Charms", "Magic", 12)) == 12 && ItemProperties.DefaultQuality(Q("Charms", "Magic", 5)) is null, "charms count from 10");
    Check(ItemProperties.DefaultQuality(Q("Rings", "Unique", 28)) is null, "jewellery quality is ignored");
    Console.WriteLine("[22] open slots, unique Exact ticks, unidentified, other items, default quality ok");
}

// ---------- 23. PoB docking helpers ----------
{
    Check(PobDocking.ParseMode(null) == PobMode.Docked && PobDocking.ParseMode("") == PobMode.Docked && PobDocking.ParseMode("garbage") == PobMode.Docked, "PoB mode: empty or unknown means Docked");
    Check(PobDocking.ParseMode("Embedded") == PobMode.Embedded && PobDocking.ParseMode(" embedded ") == PobMode.Embedded && PobDocking.ParseMode("Docked") == PobMode.Docked, "PoB mode: parsing is case-insensitive and trimmed");
    Check(PobDocking.ToSetting(PobMode.Embedded) == "Embedded" && PobDocking.ParseMode(PobDocking.ToSetting(PobMode.Docked)) == PobMode.Docked, "PoB mode: setting round trip");
    Check(new Settings().PobEmbeddingMode == "Docked", "PoB mode: default setting is Docked");
    var r = PobDocking.ToScreenRect(100.4, 50.6, 800, 600, 1.5, 1.5);
    Check(r == (100, 51, 1200, 900), "rectangle: DPI 150% scales the size, the origin is already in pixels");
    Check(PobDocking.ToScreenRect(-1920, 0, 0, 0, 1, 1) is (-1920, 0, 1, 1), "rectangle: a second monitor to the left keeps negative coordinates; size never below 1");
    Check(!PobDocking.Differs((10, 10, 800, 600), (11, 9, 801, 600)) && PobDocking.Differs((10, 10, 800, 600), (10, 10, 700, 600)), "rectangle comparison tolerance");
    Console.WriteLine("[23] PoB docking helpers ok");
}

// ---------- 24. tolerant listing parsing ----------
{
    var odd = System.Text.Json.Nodes.JsonNode.Parse("""
    { "result": [
      { "id": "a", "listing": { "indexed": "2026-12-01T10:00:00Z", "price": { "amount": 5, "currency": "exalted" }, "account": { "name": "Bob", "online": { "status": "afk" } }, "whisper": "@Bob hi" },
        "item": { "ilvl": 80, "icon": "x", "properties": [ { "name": "Quality", "values": [ ["+28%", 1] ] } ],
                  "explicitMods": [ "+30% to [Resistances|Cold Resistance]", { "unexpected": "object" }, [ "array" ], 7 ],
                  "runeMods": { "not": "an array" }, "implicitMods": [ "Implicit line" ] } },
      { "id": "b", "listing": { "price": { "amount": "x", "currency": { "weird": 1 } }, "account": "plain string" }, "item": "not an object" },
      { "id": "c" }
    ] }
    """)!;
    IReadOnlyList<Listing> ls = Array.Empty<Listing>();
    bool threw = false;
    try { ls = TradeClient.ParseListings(odd); } catch { threw = true; }
    Check(!threw && ls.Count == 2, "listings with odd field shapes are parsed instead of failing the search");
    Check(ls[0].Quality == 28 && ls[0].Afk && ls[0].Account == "Bob" && ls[0].ItemLevel == 80, "normal listing fields still read");
    Check(ls[0].Mods is { Count: 2 } && ls[0].Mods!.Any(m => m.Section == "explicit" && m.Text == "+30% to Cold Resistance"), "listing modifiers: markup removed, odd entries skipped");
    Check(ls[0].Mods!.Any(m => m.Section == "implicit"), "listing modifiers keep their section");
    Console.WriteLine("[24] tolerant listing parsing ok");
}

// ---------- 15. sign-in detection ----------
{
    foreach (var u in new[] { "https://accounts.google.com/o/oauth2/v2/auth?x=1", "https://www.pathofexile.com/oauth/authorize?client_id=a", "https://www.pathofexile.com/login", "https://discord.com/oauth2/authorize?x", "https://www.patreon.com/oauth2/authorize", "https://github.com/login/oauth/authorize", "https://poe.ninja/login", "https://example.com/oauth/authorize?a=1", "https://login.live.com/oauth20_authorize.srf" })
        Check(SignInRules.IsSignIn(new Uri(u)), "sign-in page detected: " + u);
    foreach (var u in new[] { "https://poe.ninja/poe2/economy", "https://poe.ninja/poe2/builds", "https://poe2db.tw/us/Modifiers", "https://www.filterblade.xyz/?game=Poe2", "https://www.filterblade.xyz/", "https://www.pathofexile.com/trade2", "https://discord.com/invite/abc" })
        Check(!SignInRules.IsSignIn(new Uri(u)), "normal page left alone: " + u);
    Console.WriteLine("[15] sign-in rules ok");
}

Console.WriteLine($"\n{checks - fails}/{checks} checks passed" + (fails == 0 ? "" : $"  ({fails} FAILED)"));
return fails == 0 ? 0 : 1;


sealed class FakeNinja : HttpMessageHandler
{
    private readonly string _currency, _uniques;
    public List<string> Requests { get; } = new();
    public List<string> UserAgents { get; } = new();
    public string? LastIfNoneMatch { get; private set; }
    public bool FailNext { get; set; }
    public FakeNinja(string currency, string uniques) { _currency = currency; _uniques = uniques; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (FailNext) { FailNext = false; throw new HttpRequestException("offline"); }
        var url = request.RequestUri!.AbsoluteUri;
        Requests.Add(url); UserAgents.Add(request.Headers.UserAgent.ToString());
        LastIfNoneMatch = request.Headers.TryGetValues("If-None-Match", out var v) ? v.First() : null;
        if (LastIfNoneMatch == "\"v1\"") return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotModified));
        var body = url.Contains("stash/current") ? _uniques : url.Contains("/leagues") ? "[{\"id\":\"Test League\",\"name\":\"Test League\"}]" : _currency;
        var resp = new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) };
        resp.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"v1\"");
        return Task.FromResult(resp);
    }
}

sealed class FakeHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _f;
    public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> f) => _f = f;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(_f(request));
}
