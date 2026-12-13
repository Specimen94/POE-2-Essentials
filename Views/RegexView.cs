using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PoE2Modpack.RegexTools;
using PoE2Modpack.Services;
using Term = PoE2Modpack.RegexTools.RegexEngine.Term;
using TermKind = PoE2Modpack.RegexTools.RegexEngine.TermKind;

namespace PoE2Modpack.Views;

/// <summary>Native regex tab. Layout: page tabs, output bar (string, length, Copy, Reset), then panels per page.
/// The user copies the result into the game's search box (no automation). Mod data comes from RePoE (MIT).</summary>
public sealed class RegexView : Grid
{
    private static readonly string[] Pages = { "Vendor", "Waystones", "Tablets", "Relics", "Items" };

    private ModDatabase _db = ModDatabase.Load();
    private string _page = "Waystones";
    private Func<(List<Term> Terms, List<string> Warnings)> _collect = () => (new(), new());
    private readonly List<Action> _resets = new();
    private readonly Dictionary<string, Button> _tabButtons = new();

    private readonly Border _content = new();
    private readonly StackPanel _out = new();
    private readonly StackPanel _warn = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6) };
    private readonly Button _update = new() { Content = "Update data", Margin = new Thickness(8, 0, 0, 0) };
    private IReadOnlyList<string>? _forbidden;

    // Presets: every control on the current page registers how to read and restore its value under a key.
    private readonly Dictionary<string, (Func<string> Get, Func<string, int> Set)> _state = new();
    private readonly RegexPresetStore _presets = RegexPresetStore.Load();
    private readonly ComboBox _presetBox = new() { IsEditable = true, MinWidth = 260 };
    private bool _loading;              // true while a preset is being applied, so the result is built once at the end
    private bool _refreshingPresets;
    /// <summary>Called when newer game data has been downloaded in the background: use it now, keeping the page and its selections where possible.</summary>
    public void ReloadData()
    {
        _db = ModDatabase.Load(); _forbidden = null; _classCache.Clear();
        SelectPage(_page);
    }

    private readonly List<ModPanel> _panels = new();      // every panel on the current page, for the page-wide search
    private readonly TextBox _globalSearch = new() { MinWidth = 320 };

    private static Brush Res(string k) => (Brush)Application.Current.FindResource(k);

    public RegexView()
    {
        Margin = new Thickness(12);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());

        // row 0: page tabs
        var tabs = new DockPanel();
        DockPanel.SetDock(_update, Dock.Right);
        tabs.Children.Add(_update);
        var tabRow = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var p in Pages)
        {
            var b = new Button { Content = p, Margin = new Thickness(0, 0, 6, 0), MinWidth = 90 };
            b.Click += (_, _) => SelectPage(p);
            _tabButtons[p] = b; tabRow.Children.Add(b);
        }
        tabs.Children.Add(tabRow);
        var head = new StackPanel();
        head.Children.Add(tabs); head.Children.Add(BuildPresetRow()); head.Children.Add(BuildSearchRow());
        Children.Add(head);

        // row 1: status
        _status.Foreground = Res("DimTextBrush");
        SetRow(_status, 1); Children.Add(_status);

        // row 2: output bar
        var bar = new Border { Background = Res("PanelBrush"), BorderBrush = Res("LineBrush"), BorderThickness = new Thickness(1), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 8) };
        var barStack = new StackPanel();
        barStack.Children.Add(_out); barStack.Children.Add(_warn);
        bar.Child = barStack;
        SetRow(bar, 2); Children.Add(bar);

        // row 3: page content
        SetRow(_content, 3);
        Children.Add(_content);

        _update.Click += async (_, _) => await UpdateDataAsync();
        SelectPage(_page);
    }

    // ---- data / status ---------------------------------------------------------------
    private void SetStatus(string text, bool error = false)
    {
        _status.Text = text;
        _status.Foreground = error ? Res("BadBrush") : Res("DimTextBrush");
    }

    private async Task UpdateDataAsync()
    {
        _update.IsEnabled = false;
        SetStatus("Checking RePoE for newer game data…");
        try
        {
            var fresh = await RePoEImporter.UpdateAsync(_db.Version);
            if (fresh is null) SetStatus($"Already up to date (game data {_db.Version}).");
            else { _db = fresh; _forbidden = null; _classCache.Clear(); SelectPage(_page); }
        }
        catch (Exception ex) { SetStatus($"Update failed: {ex.Message}", error: true); }
        _update.IsEnabled = true;
    }

    private IReadOnlyList<string> Forbidden() => _forbidden ??= _db.Categories
        .SelectMany(kv => _db.Entries(kv.Key.StartsWith("Item:") ? kv.Key : kv.Key))
        .Where(e => e.Kind != "base").SelectMany(e => e.AllLines).Concat(RegexEngine.GenericNoise).Distinct().ToList();

    // ---- page switching --------------------------------------------------------------
    private void SelectPage(string page)
    {
        _page = page;
        _resets.Clear();
        _state.Clear();
        _panels.Clear();
        _globalSearch.Text = "";
        foreach (var (name, b) in _tabButtons)
        {
            b.Background = name == page ? new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)) : Res("PanelBrush");
            b.BorderBrush = name == page ? Brushes.White : Res("LineBrush");
        }
        _content.Child = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = page switch
            {
                "Vendor" => BuildVendor(),
                "Tablets" => BuildTablets(),
                "Relics" => BuildRelics(),
                "Items" => BuildItems(),
                _ => BuildWaystones()
            }
        };
        SetStatus($"Game data {_db.Version} · source: RePoE (MIT) · mod text © Grinding Gear Games."
                  + (_db.Categories.Count == 0 ? " No data found: click Update data (needs internet)." : ""));
        RefreshPresetList();
        Rebuild();
    }

    private ModPanel Track(ModPanel p)
    {
        p.Changed += Rebuild; _resets.Add(p.Clear);
        _state["panel:" + p.Title] = (p.GetState, p.SetState);
        _panels.Add(p);
        return p;
    }

    private static Border Box(string title, UIElement body, Thickness? margin = null)
    {
        var s = new StackPanel();
        s.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), Foreground = Res("DimTextBrush"), FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 8) });
        s.Children.Add(body);
        return new Border { Child = s, Background = Res("PanelBrush"), BorderBrush = Res("LineBrush"), BorderThickness = new Thickness(1), Padding = new Thickness(10), Margin = margin ?? new Thickness(0, 0, 8, 8) };
    }

    private CheckBox Check(string text, Action? onChange = null)
    {
        var c = new CheckBox { Content = text, Margin = new Thickness(0, 2, 0, 2) };
        c.Checked += (_, _) => { onChange?.Invoke(); Rebuild(); };
        c.Unchecked += (_, _) => { onChange?.Invoke(); Rebuild(); };
        _resets.Add(() => c.IsChecked = false);
        _state["check:" + text] = (() => c.IsChecked == true ? "1" : "0", v => { c.IsChecked = v == "1"; return 0; });
        return c;
    }

    private static Term T(IEnumerable<string> frags, MatchMode m) => new(frags.ToList(), m == MatchMode.All ? TermKind.All : TermKind.Any);

    private static Grid Columns(params (UIElement El, double Width)[] cols)
    {
        var g = new Grid();
        for (int i = 0; i < cols.Length; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(cols[i].Width, GridUnitType.Star) });
            Grid.SetColumn(cols[i].El, i); g.Children.Add(cols[i].El);
        }
        return g;
    }

    // ---- Waystones -------------------------------------------------------------------
    private UIElement BuildWaystones()
    {
        var pool = _db.Entries("Waystone");
        var want = Track(new ModPanel("I want these mods", pool, filter: true, modeToggle: true, maxListHeight: 520));
        var dont = Track(new ModPanel("I don't want any of these mods", pool, filter: true, maxListHeight: 520));
        var round = Check("Round minimums down to the nearest 10 (saves space)");

        _collect = () =>
        {
            var w = new List<string>(); var terms = new List<Term>();
            terms.Add(T(RegexEngine.Fragments(want.Selections(round.IsChecked == true), pool, Array.Empty<string>(), w), want.Mode));
            var ex = dont.Selections().Select(s => s with { Min = null }).ToList();
            terms.Add(new Term(RegexEngine.Fragments(ex, pool, Array.Empty<string>(), w), TermKind.Exclude));
            return (terms, w);
        };

        var root = new StackPanel();
        root.Children.Add(Box("Global settings", round));
        root.Children.Add(Columns((want, 1), (dont, 1)));
        return root;
    }

    // ---- Tablets ---------------------------------------------------------------------
    private UIElement BuildTablets()
    {
        var types = _db.Entries("TabletType");
        var mods = _db.Entries("Tablet");
        var all = types.Concat(mods).ToList();

        var typePanel = Track(new ModPanel("Tablet type", types));
        var include = Track(new ModPanel("Modifiers to include", mods, filter: true, modeToggle: true, allLabel: "All", maxListHeight: 520));
        var minUses = Check("Min. uses remaining");
        var usesBox = new TextBox { Text = "10", Width = 50, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 4) };
        usesBox.TextChanged += (_, _) => Rebuild();
        _state["text:uses"] = (() => usesBox.Text, v => { usesBox.Text = v; return 0; });
        var round = Check("Round minimums down to the nearest 10 (saves space)");

        _collect = () =>
        {
            var w = new List<string>(); var terms = new List<Term>();
            terms.Add(T(RegexEngine.Fragments(typePanel.Selections(), all, Array.Empty<string>(), w), MatchMode.Any));
            if (minUses.IsChecked == true && int.TryParse(usesBox.Text.Trim(), out var n) && n >= 0)
                terms.Add(new Term(new[] { RegexEngine.AtLeast(n) + " use" }, TermKind.Any));
            terms.Add(T(RegexEngine.Fragments(include.Selections(round.IsChecked == true), all, Array.Empty<string>(), w), include.Mode));
            return (terms, w);
        };

        var modifier = new StackPanel();
        modifier.Children.Add(minUses); modifier.Children.Add(usesBox); modifier.Children.Add(round);
        var top = Columns((typePanel, 1), (Box("Modifier", modifier), 1));
        var root = new StackPanel();
        root.Children.Add(top); root.Children.Add(include);
        return root;
    }

    // ---- Relics ----------------------------------------------------------------------
    private UIElement BuildRelics()
    {
        var pool = _db.Entries("Relic");
        var prefix = Track(new ModPanel("Prefix modifiers", pool.Where(e => e.Kind == "prefix").ToList(), filter: true, modeToggle: true, allLabel: "Both", maxListHeight: 560));
        var suffix = Track(new ModPanel("Suffix modifiers", pool.Where(e => e.Kind == "suffix").ToList(), filter: true, modeToggle: true, allLabel: "Both", maxListHeight: 560));

        _collect = () =>
        {
            var w = new List<string>(); var terms = new List<Term>();
            terms.Add(T(RegexEngine.Fragments(prefix.Selections(), pool, Array.Empty<string>(), w), prefix.Mode));
            terms.Add(T(RegexEngine.Fragments(suffix.Selections(), pool, Array.Empty<string>(), w), suffix.Mode));
            return (terms, w);
        };
        return Columns((prefix, 1), (suffix, 1));
    }

    // ---- Vendor ----------------------------------------------------------------------
    private static readonly (string Group, string[] Classes)[] ClassGroups =
    {
        ("Jewellery", new[] { "Amulet", "Ring", "Belt" }),
        ("1H weapons", new[] { "Wand", "Sceptre", "One Hand Sword", "One Hand Axe", "One Hand Mace", "Dagger", "Claw", "Flail", "Spear" }),
        ("2H weapons", new[] { "Bow", "Crossbow", "Warstaff", "Staff", "Two Hand Sword", "Two Hand Axe", "Two Hand Mace", "Talisman" }),
        ("Equipment", new[] { "Gloves", "Boots", "Body Armour", "Helmet" }),
        ("Offhand", new[] { "Quiver", "Focus", "CrestShield", "TowerShield", "Targe", "Buckler" })
    };
    private readonly Dictionary<string, ClassMatcher.Result> _classCache = new();

    private ClassMatcher.Result ClassResult(string cls)
    {
        if (_classCache.TryGetValue(cls, out var r)) return r;
        var mine = _db.Entries("Item:" + cls).Where(e => e.Kind == "base").Select(e => e.Text).ToList();
        return _classCache[cls] = ClassMatcher.Build(mine, _db.Bases, Forbidden());
    }

    private UIElement BuildVendor()
    {
        var pool = _db.Entries("Vendor");
        // The panels, and which modifier goes in which, come from data/regex-layout.json (see RegexLayout).
        var panels = RegexLayout.Load().Partition(pool)
            .Select(part => Track(new ModPanel(part.Rule.Title, part.Rule.SkillLevelGroup ? WithSkillLevelGroup(part.Entries, pool) : part.Entries, filter: true, maxListHeight: 360)))
            .ToArray();

        var any = new RadioButton { Content = "Any (OR)", IsChecked = true, GroupName = "vmode", Margin = new Thickness(0, 0, 10, 0) };
        var allRb = new RadioButton { Content = "All (AND)", GroupName = "vmode" };
        any.Checked += (_, _) => Rebuild(); allRb.Checked += (_, _) => Rebuild();
        _resets.Add(() => any.IsChecked = true);
        _state["vendor-mode"] = (() => allRb.IsChecked == true ? "All" : "Any", v => { if (v == "All") allRb.IsChecked = true; else any.IsChecked = true; return 0; });

        var classBoxes = new Dictionary<string, CheckBox>();
        var classUi = new StackPanel();
        foreach (var (group, classes) in ClassGroups)
        {
            classUi.Children.Add(new TextBlock { Text = group.ToUpperInvariant(), Foreground = Res("DimTextBrush"), Margin = new Thickness(0, 8, 0, 2) });
            foreach (var c in classes.Where(c => _db.Categories.ContainsKey("Item:" + c)))
            {
                var cb = Check(c);
                classBoxes[c] = cb; classUi.Children.Add(cb);
            }
        }

        // Item rarity is not a modifier: it is the "Rarity:" line of the item's text. This wording is taken from the game's copied item text
        // and has not been confirmed to be what the in-game search box sees.
        var rarityBoxes = new List<(char Initial, CheckBox Box)>();
        var rarityUi = new StackPanel();
        foreach (var (rname, initial) in new[] { ("Normal", 'n'), ("Magic", 'm'), ("Rare", 'r') })
        { var cb = Check(rname); rarityBoxes.Add((initial, cb)); rarityUi.Children.Add(cb); }
        rarityUi.Children.Add(new TextBlock { Text = "Uses the item's \"Rarity:\" line. Not yet confirmed in the game.", Foreground = Res("DimTextBrush"), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });

        _collect = () =>
        {
            var w = new List<string>(); var terms = new List<Term>();
            var sels = panels.SelectMany(p => p.Selections()).ToList();
            var noise = RegexEngine.GenericNoise.Concat(_db.Bases).ToList();
            terms.Add(T(RegexEngine.Fragments(sels, pool, noise, w), allRb.IsChecked == true ? MatchMode.All : MatchMode.Any));

            var picked = rarityBoxes.Where(r => r.Box.IsChecked == true).Select(r => r.Initial).ToList();
            if (picked.Count > 0) terms.Add(new Term(new List<string> { picked.Count == 1 ? $"rarity: {picked[0]}" : $"rarity: [{string.Concat(picked)}]" }, TermKind.Any));

            var classFrags = new List<string>();
            foreach (var (c, cb) in classBoxes.Where(kv => kv.Value.IsChecked == true))
            {
                var r = ClassResult(c);
                classFrags.Add(r.Pattern);
                if (r.Pattern.Length > 100) w.Add($"{c}: class pattern is {r.Pattern.Length} characters long. Consider the Items page and pick base types instead.");
                if (r.OtherBasesMatched > 0) w.Add($"{c}: class pattern also matches {r.OtherBasesMatched} base types of other classes.");
            }
            terms.Add(new Term(classFrags, TermKind.Any));
            return (terms, w);
        };

        var mode = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        mode.Children.Add(new TextBlock { Text = "Match modifiers:", Foreground = Res("DimTextBrush"), Margin = new Thickness(0, 0, 8, 0) });
        mode.Children.Add(any); mode.Children.Add(allRb);

        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 };
        foreach (var p in panels) grid.Children.Add(p);
        grid.Children.Add(Box("Item class", classUi));
        grid.Children.Add(Box("Item rarity", rarityUi));

        var root = new StackPanel();
        root.Children.Add(mode); root.Children.Add(grid);
        return root;
    }

    // ---- Items -----------------------------------------------------------------------
    private string _itemClass = "Boots";

    private UIElement BuildItems()
    {
        var classes = _db.ItemClasses.ToList();
        if (!classes.Contains(_itemClass) && classes.Count > 0) _itemClass = classes[0];
        var labelled = classes.Select(c => new ComboBoxItem { Content = ModDatabase.ClassLabel(c), Tag = c }).ToList();
        var combo = new ComboBox { MinWidth = 180, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8), ItemsSource = labelled, SelectedItem = labelled.FirstOrDefault(i => (string)i.Tag == _itemClass) };
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is ComboBoxItem { Tag: string s } && s != _itemClass) { _itemClass = s; SelectPage("Items"); } };

        var pool = _db.Entries("Item:" + _itemClass);
        var bases = Track(new ModPanel("Base types", pool.Where(e => e.Kind == "base").ToList(), filter: true, maxListHeight: 520));
        // The "any skill level" entry goes in the panel that holds most of this item class's skill-level modifiers.
        int levelPrefixes = pool.Count(e => e.Kind == "prefix" && e.AllLines.Any(l => l.Contains("to Level of all", StringComparison.OrdinalIgnoreCase)));
        int levelSuffixes = pool.Count(e => e.Kind == "suffix" && e.AllLines.Any(l => l.Contains("to Level of all", StringComparison.OrdinalIgnoreCase)));
        var prefixEntries = pool.Where(e => e.Kind == "prefix").ToList();
        var suffixEntries = pool.Where(e => e.Kind == "suffix").ToList();
        if (levelPrefixes > levelSuffixes) prefixEntries = WithSkillLevelGroup(prefixEntries, pool).ToList(); else suffixEntries = WithSkillLevelGroup(suffixEntries, pool).ToList();
        var prefix = Track(new ModPanel("Prefix modifiers", prefixEntries, filter: true, modeToggle: true, maxListHeight: 520));
        var suffix = Track(new ModPanel("Suffix modifiers", suffixEntries, filter: true, modeToggle: true, maxListHeight: 520));

        _collect = () =>
        {
            var w = new List<string>(); var terms = new List<Term>();
            var noise = RegexEngine.GenericNoise;
            terms.Add(T(RegexEngine.Fragments(bases.Selections(), pool, noise, w), MatchMode.Any));
            terms.Add(T(RegexEngine.Fragments(prefix.Selections(), pool, noise, w), prefix.Mode));
            terms.Add(T(RegexEngine.Fragments(suffix.Selections(), pool, noise, w), suffix.Mode));
            return (terms, w);
        };

        var root = new StackPanel();
        root.Children.Add(Box("Item class", combo));
        root.Children.Add(Columns((bases, 1), (prefix, 1), (suffix, 1)));
        return root;
    }

    /// <summary>Puts the "+# to Level of all Skills (any type)" entry first in a list of modifiers, when the pool has such mods.</summary>
    private static IReadOnlyList<ModEntry> WithSkillLevelGroup(IReadOnlyList<ModEntry> entries, IReadOnlyList<ModEntry> pool) =>
        RegexEngine.SkillLevelGroup(pool) is { } g ? entries.Prepend(g).ToList() : entries;

    // ---- page-wide search --------------------------------------------------------------
    private UIElement BuildSearchRow()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        _globalSearch.ToolTip = "Type words to look through every modifier on this page at once. Panels with no match are hidden (unless something in them is ticked).";
        _globalSearch.TextChanged += (_, _) => { foreach (var p in _panels) p.SetGlobalFilter(_globalSearch.Text); };
        var clear = new Button { Content = "Clear", Margin = new Thickness(6, 0, 0, 0) };
        clear.Click += (_, _) => _globalSearch.Text = "";
        row.Children.Add(new TextBlock { Text = "Search all modifiers on this page:", Foreground = Res("DimTextBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        row.Children.Add(_globalSearch); row.Children.Add(clear);
        return row;
    }

    // ---- presets ---------------------------------------------------------------------
    private UIElement BuildPresetRow()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var load = new Button { Content = "Load", Margin = new Thickness(6, 0, 0, 0), ToolTip = "Apply the preset named in the box" };
        var save = new Button { Content = "Save preset", Margin = new Thickness(6, 0, 0, 0), ToolTip = "Save the current selections of this page under the name in the box. A preset with the same name is replaced." };
        var del = new Button { Content = "Delete", Margin = new Thickness(6, 0, 0, 0), ToolTip = "Delete the preset named in the box" };
        _presetBox.ToolTip = "Pick a saved preset, or type a new name and press Save preset. Presets belong to the page they were saved on.";
        _presetBox.SelectionChanged += (_, _) => { if (!_refreshingPresets && _presetBox.SelectedItem is string name) LoadPreset(name); };
        load.Click += (_, _) => LoadPreset(_presetBox.Text);
        save.Click += (_, _) => SavePreset();
        del.Click += (_, _) => DeletePreset();
        row.Children.Add(new TextBlock { Text = "Presets:", Foreground = Res("DimTextBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        row.Children.Add(_presetBox); row.Children.Add(load); row.Children.Add(save); row.Children.Add(del);
        return row;
    }

    private void RefreshPresetList(string? select = null)
    {
        _refreshingPresets = true;
        try
        {
            _presetBox.ItemsSource = _presets.ForPage(_page).Select(p => p.Name).ToList();
            _presetBox.Text = select ?? "";
            if (select is not null) _presetBox.SelectedItem = select;
        }
        finally { _refreshingPresets = false; }
    }

    private void SavePreset()
    {
        var name = RegexPresetStore.CleanName(_presetBox.Text);
        if (name.Length == 0) { SetStatus("Type a name for the preset in the box first.", true); return; }
        var p = new RegexPreset { Name = name, Page = _page, DataVersion = _db.Version, SavedUtc = DateTime.UtcNow };
        foreach (var (key, handler) in _state) p.State[key] = handler.Get();
        if (_page == "Items") p.State["itemclass"] = _itemClass;
        bool replaced = _presets.Upsert(p);
        bool ok = _presets.Save();
        RefreshPresetList(name);
        SetStatus(ok ? $"{(replaced ? "Updated" : "Saved")} preset “{name}” for the {_page} page." : "Could not write the presets file (see app.log).", !ok);
    }

    private void LoadPreset(string? name)
    {
        var p = _presets.Find(_page, name);
        if (p is null) { SetStatus(string.IsNullOrWhiteSpace(name) ? "Pick a preset, or type the name of a saved one." : $"There is no preset called “{name!.Trim()}” on the {_page} page.", true); return; }

        if (_page == "Items" && p.State.TryGetValue("itemclass", out var cls) && cls != _itemClass && _db.ItemClasses.Contains(cls))
        { _itemClass = cls; SelectPage("Items"); }       // rebuilds the page for that item class first

        int skipped = 0, unknown = 0;
        _loading = true;
        try
        {
            foreach (var (key, value) in p.State)
            {
                if (key == "itemclass") continue;
                if (_state.TryGetValue(key, out var handler)) skipped += handler.Set(value); else unknown++;
            }
        }
        finally { _loading = false; }
        Rebuild();
        RefreshPresetList(p.Name);

        var msg = $"Loaded preset “{p.Name}”.";
        if (p.DataVersion.Length > 0 && p.DataVersion != _db.Version) msg += $" It was saved with game data {p.DataVersion}; the current data is {_db.Version}.";
        if (skipped > 0) msg += $" {skipped} saved {(skipped == 1 ? "entry is" : "entries are")} not in the current game data and {(skipped == 1 ? "was" : "were")} skipped.";
        if (unknown > 0) msg += $" {unknown} saved setting{(unknown == 1 ? "" : "s")} no longer exist{(unknown == 1 ? "s" : "")} on this page.";
        SetStatus(msg, skipped > 0 || unknown > 0);
    }

    private void DeletePreset()
    {
        var p = _presets.Find(_page, _presetBox.Text);
        if (p is null) { SetStatus("Pick, or type the name of, a saved preset to delete.", true); return; }
        if (MessageBox.Show($"Delete the preset “{p.Name}”?", "Presets", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _presets.Remove(_page, p.Name); _presets.Save();
        RefreshPresetList();
        SetStatus($"Deleted preset “{p.Name}”.");
    }

    // ---- output ----------------------------------------------------------------------
    private void Rebuild()
    {
        if (_loading || _content.Child is null) return;
        var (terms, warnings) = _collect();
        var res = RegexEngine.Assemble(terms, warnings.Distinct().ToList());

        _out.Children.Clear();
        if (res.Chunks.Count == 0)
            _out.Children.Add(new TextBlock { Text = "Select options below to build a search string.", Foreground = Res("DimTextBrush") });
        foreach (var chunk in res.Chunks)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var reset = new Button { Content = "Reset", Margin = new Thickness(6, 0, 0, 0) };
            var copy = new Button { Content = "Copy", Margin = new Thickness(6, 0, 0, 0) };
            var len = new TextBlock
            {
                Text = $"length: {chunk.Length} / {RegexEngine.DefaultLimit}", Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Foreground = chunk.Length > RegexEngine.DefaultLimit ? Res("BadBrush") : Res("DimTextBrush")
            };
            DockPanel.SetDock(reset, Dock.Right); DockPanel.SetDock(copy, Dock.Right); DockPanel.SetDock(len, Dock.Right);
            copy.Click += (_, _) => Clipboard.SetText(chunk);
            reset.Click += (_, _) => { foreach (var r in _resets.ToList()) r(); Rebuild(); };
            row.Children.Add(reset); row.Children.Add(copy); row.Children.Add(len);
            row.Children.Add(new TextBox { Text = chunk, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas") });
            _out.Children.Add(row);
        }
        _warn.Children.Clear();
        foreach (var wmsg in res.Warnings.Distinct())
            _warn.Children.Add(new TextBlock { Text = "• " + wmsg, TextWrapping = TextWrapping.Wrap, Foreground = Res("BadBrush"), Margin = new Thickness(0, 2, 0, 0) });
    }
}
