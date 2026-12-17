using PoE2Modpack.Services;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PoE2Modpack.Economy;
using PoE2Modpack.PriceCheck;

namespace PoE2Modpack.Views;

/// <summary>The price-check card for every supported item kind: equipment and tablets (mod filters, crafting-base mode),
/// waystones (tier and property filters), gems (level, quality) and currency (exchange offers).
/// Changing any filter restarts the search by itself; listings appear first and the estimate follows.</summary>
public sealed class PriceCheckPanel : StackPanel
{
    private readonly TradeClient _client;
    private readonly CurrencyRates _rates;
    private readonly StatDatabase _stats;
    private readonly EconomyService? _economy;
    private readonly PriceCache _cache;

    private ParsedItem? _item;
    private string? _headerIcon;
    private List<FilterRow> _rows = new();
    private List<PropertyRow> _props = new();
    private SearchMode _mode = SearchMode.Close;
    private bool _crafting;
    private bool _loading;
    private readonly TradeOptions _opt = new();
    private CancellationTokenSource? _cts;
    private string? _lastUrl;
    private readonly DispatcherTimer _auto = new() { Interval = TimeSpan.FromMilliseconds(650) };

    private readonly StackPanel _header = new(), _modsList = new(), _propsList = new(), _results = new();
    private readonly Border _ninjaBox = new(), _estimateBox = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Button _search = new() { Content = "Search again", Margin = new Thickness(0, 0, 6, 0), ToolTip = "Ignore the saved result and ask the trade site again" };
    private readonly Button _open = new() { Content = "Open on trade site", IsEnabled = false, ToolTip = "Open this search in the Trade tab" };
    private Border _resultsBlock = null!, _propsSection = null!, _gemSection = null!, _craftSection = null!, _modeSection = null!, _eqSection = null!, _itemSection = null!;
    private readonly StackPanel _eqList = new();
    private readonly TextBox _ilvl = Small(), _eqQuality = Small();
    private readonly ComboBox _corrupt = new() { MinWidth = 90, ItemsSource = new[] { "Any", "Yes", "No" }, SelectedIndex = 0 };
    private readonly StackPanel _modeBar = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
    private readonly StackPanel _filterBar = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
    private readonly CheckBox _collapseCb = new() { Content = "One listing per account", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), ToolTip = "Show only the cheapest listing of each seller, so one seller with many listings cannot set the price" };

    /// <summary>Raised after "Open on trade site" has sent the search to the Trade tab (the overlay hides itself then).</summary>
    public event Action? TradeOpened;
    private readonly RadioButton _rbExact = new() { Content = "Exact", Margin = new Thickness(0, 0, 12, 0) };
    private readonly RadioButton _rbClose = new() { Content = "Close (-10%)", IsChecked = true, Margin = new Thickness(0, 0, 12, 0) };
    private readonly RadioButton _rbBroad = new() { Content = "Broad (-25%)", Margin = new Thickness(0, 0, 12, 0) };
    private readonly RadioButton _rbCraft = new() { Content = "Crafting base" };
    private readonly CheckBox _baseCb = new() { Content = "Same base type", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _gemLevel = Small(), _gemQuality = Small(), _tierMin = Small(), _tierMax = Small(), _craftIlvl = Small();
    private readonly CheckBox _gemCorrupted = new() { Content = "Match corrupted state", IsChecked = true, Margin = new Thickness(0, 6, 0, 0) };
    private readonly ComboBox _craftRarity = new() { MinWidth = 120 };

    private static Brush Res(string k) => (Brush)Application.Current.FindResource(k);
    private static TextBox Small() => new() { Width = 56, Margin = new Thickness(4, 0, 8, 0) };
    private static TextBlock Lbl(string t) => new() { Text = t, VerticalAlignment = VerticalAlignment.Center };
    private static int? ParseInt(string s) => int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
    private static string Fmt(double? v) => v is { } d ? d.ToString("0.##", CultureInfo.InvariantCulture) : "";
    private static double? ParseD(string s) => double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    private static readonly (string Label, string? Value)[] Currencies =
        { ("Any currency", null), ("Exalted Orb", "exalted"), ("Divine Orb", "divine"), ("Chaos Orb", "chaos") };
    private static readonly (string Label, string Value)[] Statuses =
        { ("Instant buyout", "securable"), ("Online", "online"), ("Instant buyout + in person", "available"), ("Any", "any") };
    private static readonly (string Label, string? Value)[] Times =
        { ("Any time", null), ("1 hour", "1hour"), ("3 hours", "3hours"), ("12 hours", "12hours"), ("1 day", "1day"), ("3 days", "3days"), ("1 week", "1week"), ("2 weeks", "2weeks"), ("1 month", "1month") };
    private static readonly (string Label, string Value)[] CraftRarities =
        { ("Non-unique", "nonunique"), ("Normal", "normal"), ("Magic", "magic"), ("Rare", "rare") };

    public PriceCheckPanel(TradeClient client, CurrencyRates rates, StatDatabase stats, EconomyService? economy, PriceCache cache)
    {
        _client = client; _rates = rates; _stats = stats; _economy = economy; _cache = cache;
        Margin = new Thickness(10);

        _auto.Tick += async (_, _) => { _auto.Stop(); await SearchAsync(false); };

        // Order on screen: the item card (picture, name, modifiers), the search mode, the estimated value, then the listings with their
        // status / currency / time filters. The detailed filters follow underneath.
        BuildModeBar();
        Children.Add(_header);
        Children.Add(_modeBar);
        Children.Add(_estimateBox);
        Children.Add(_ninjaBox);
        Children.Add(_resultsBlock = BuildResultsBlock());
        Children.Add(_itemSection = Section("Item", BuildItemFilters()));
        Children.Add(_eqSection = Section("Item properties", _eqList));
        Children.Add(_gemSection = Section("Gem filters", BuildGemFilters()));
        Children.Add(_propsSection = Section("Waystone", BuildWaystoneFilters()));
        Children.Add(_craftSection = Section("Crafting base", BuildCraftingControls()));
        Children.Add(BuildOptions());
    }

    private static Border Section(string title, UIElement body)
    {
        var s = new StackPanel();
        s.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), Foreground = Res("DimTextBrush"), FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 6) });
        s.Children.Add(body);
        return new Border { Child = s, BorderBrush = Res("LineBrush"), BorderThickness = new Thickness(1), Background = Glass("PanelBrush"), Padding = new Thickness(8), Margin = new Thickness(0, 8, 0, 0) };
    }

    /// <summary>Restart the search shortly after the last change (so typing a number does not fire a search per keystroke).</summary>
    private void Changed()
    {
        if (_loading || _item is null) return;
        _auto.Stop(); _auto.Start();
    }

    // ---- building the static parts ------------------------------------------------------------
    private UIElement BuildGemFilters()
    {
        var p = new StackPanel();
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Lbl("Min level")); row.Children.Add(_gemLevel);
        row.Children.Add(Lbl("Min quality")); row.Children.Add(_gemQuality);
        p.Children.Add(row); p.Children.Add(_gemCorrupted);
        _gemLevel.TextChanged += (_, _) => { var v = ParseInt(_gemLevel.Text); if (v != _opt.MinGemLevel) { _opt.MinGemLevel = v; Changed(); } };
        _gemQuality.TextChanged += (_, _) => { var v = ParseInt(_gemQuality.Text); if (v != _opt.MinQuality) { _opt.MinQuality = v; Changed(); } };
        _gemCorrupted.Checked += (_, _) => { _opt.MatchCorrupted = true; Changed(); };
        _gemCorrupted.Unchecked += (_, _) => { _opt.MatchCorrupted = false; Changed(); };
        return p;
    }

    private UIElement BuildItemFilters()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Lbl("Min item level")); row.Children.Add(_ilvl);
        row.Children.Add(Lbl("Min quality")); row.Children.Add(_eqQuality);
        row.Children.Add(Lbl("Corrupted")); _corrupt.Margin = new Thickness(4, 0, 0, 0); row.Children.Add(_corrupt);
        _ilvl.TextChanged += (_, _) => { if (_crafting) return; var v = ParseInt(_ilvl.Text); if (v != _opt.MinItemLevel) { _opt.MinItemLevel = v; Changed(); } };
        _eqQuality.TextChanged += (_, _) => { var v = ParseInt(_eqQuality.Text); if (v != _opt.MinQuality) { _opt.MinQuality = v; Changed(); } };
        _corrupt.SelectionChanged += (_, _) => { if (_crafting) return; _opt.RequireCorrupted = _corrupt.SelectedIndex switch { 1 => true, 2 => false, _ => null }; Changed(); };
        return row;
    }

    private UIElement BuildWaystoneFilters()
    {
        var p = new StackPanel();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        row.Children.Add(Lbl("Tier from")); row.Children.Add(_tierMin);
        row.Children.Add(Lbl("to")); row.Children.Add(_tierMax);
        p.Children.Add(row); p.Children.Add(_propsList);
        _tierMin.TextChanged += (_, _) => { var v = ParseInt(_tierMin.Text); if (v != _opt.MinTier) { _opt.MinTier = v; Changed(); } };
        _tierMax.TextChanged += (_, _) => { var v = ParseInt(_tierMax.Text); if (v != _opt.MaxTier) { _opt.MaxTier = v; Changed(); } };
        return p;
    }

    private UIElement BuildCraftingControls()
    {
        var p = new StackPanel();
        p.Children.Add(new TextBlock
        {
            Text = "Finds the same base type that is clean enough to craft on: high item level, not corrupted, not mirrored, with at least as many open prefix and suffix slots as this item.",
            TextWrapping = TextWrapping.Wrap, Foreground = Res("DimTextBrush"), Margin = new Thickness(0, 0, 0, 6)
        });
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Lbl("Min item level")); row.Children.Add(_craftIlvl);
        row.Children.Add(Lbl("Rarity"));
        _craftRarity.ItemsSource = CraftRarities.Select(r => r.Label).ToList(); _craftRarity.SelectedIndex = 0;
        row.Children.Add(_craftRarity);
        p.Children.Add(row);
        _craftIlvl.TextChanged += (_, _) => { var v = ParseInt(_craftIlvl.Text); if (_crafting && v != _opt.MinItemLevel) { _opt.MinItemLevel = v; Changed(); } };
        _craftRarity.SelectionChanged += (_, _) => { if (_crafting) { _opt.Rarity = CraftRarities[Math.Max(0, _craftRarity.SelectedIndex)].Value; Changed(); } };
        return p;
    }

    /// <summary>The search mode, right under the item card (the radio buttons themselves are shown or hidden per item kind).</summary>
    private void BuildModeBar()
    {
        string group = "mode" + GetHashCode();
        foreach (var rb in new[] { _rbExact, _rbClose, _rbBroad, _rbCraft }) { rb.GroupName = group; _modeBar.Children.Add(rb); }
        _rbExact.Checked += (_, _) => SetMode(SearchMode.Exact, false);
        _rbClose.Checked += (_, _) => SetMode(SearchMode.Close, false);
        _rbBroad.Checked += (_, _) => SetMode(SearchMode.Broad, false);
        _rbCraft.Checked += (_, _) => SetMode(_mode, true);
    }

    /// <summary>Listings block: where the results come from and their count, the buttons, the status / currency / time drop-downs, then the table.</summary>
    private Border BuildResultsBlock()
    {
        var s = new StackPanel();
        var head = new DockPanel();
        _search.Content = "⟳"; _search.Margin = new Thickness(6, 0, 0, 0); _search.Padding = new Thickness(8, 0, 8, 0);
        _search.ToolTip = "Search again: ignore the saved result and ask the trade site again";
        _search.Click += async (_, _) => await SearchAsync(true);
        _open.Margin = new Thickness(6, 0, 0, 0); _open.Padding = new Thickness(8, 0, 8, 0);
        _open.Click += (_, _) =>
        {
            if (_lastUrl is null) return;
            // The search opens in a tab of the Trade tab. Only when that is not available does it go to the user's browser.
            if (TradeRouter.Open(_lastUrl)) { TradeOpened?.Invoke(); return; }
            if (WebPolicy.IsSafeExternalUrl(_lastUrl, out var openUri)) try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(openUri.AbsoluteUri) { UseShellExecute = true }); } catch { }
        };
        DockPanel.SetDock(_open, Dock.Right); DockPanel.SetDock(_search, Dock.Right);
        head.Children.Add(_open); head.Children.Add(_search);
        head.Children.Add(new TextBlock { Text = "Results from pathofexile.com/trade", Foreground = Res("DimTextBrush"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        s.Children.Add(head);

        var status = new ComboBox { ItemsSource = Statuses.Select(x => x.Label).ToList(), SelectedIndex = 0, MinWidth = 130, Margin = new Thickness(0, 0, 6, 0) };
        status.SelectionChanged += (_, _) => { _opt.Status = Statuses[Math.Max(0, status.SelectedIndex)].Value; Changed(); };
        var cur = new ComboBox { ItemsSource = Currencies.Select(c => c.Label).ToList(), SelectedIndex = 0, MinWidth = 110, Margin = new Thickness(0, 0, 6, 0) };
        cur.SelectionChanged += (_, _) => { _opt.Currency = Currencies[Math.Max(0, cur.SelectedIndex)].Value; Changed(); };
        var time = new ComboBox { ItemsSource = Times.Select(t => t.Label).ToList(), SelectedIndex = 0, MinWidth = 100 };
        time.SelectionChanged += (_, _) => { _opt.Indexed = Times[Math.Max(0, time.SelectedIndex)].Value; Changed(); };
        _filterBar.Children.Add(cur); _filterBar.Children.Add(status); _filterBar.Children.Add(time);
        s.Children.Add(_filterBar);

        _status.Margin = new Thickness(0, 6, 0, 0);
        s.Children.Add(_status);
        s.Children.Add(_results);
        return new Border { Child = s, BorderBrush = Res("LineBrush"), BorderThickness = new Thickness(1), Background = Glass("PanelBrush"), Padding = new Thickness(8), Margin = new Thickness(0, 8, 0, 0) };
    }

    private UIElement BuildOptions()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        _baseCb.Checked += (_, _) => { _opt.MatchBase = true; Changed(); };
        _baseCb.Unchecked += (_, _) => { _opt.MatchBase = false; Changed(); };
        _collapseCb.Checked += (_, _) => { _opt.CollapseAccounts = true; Changed(); };
        _collapseCb.Unchecked += (_, _) => { _opt.CollapseAccounts = false; Changed(); };
        panel.Children.Add(_baseCb); panel.Children.Add(_collapseCb);
        _modeSection = Section("Search options", panel);
        return _modeSection;
    }

    // ---- showing an item ----------------------------------------------------------------------
    public async Task ShowAsync(ParsedItem item, bool autoSearch = true)
    {
        _cts?.Cancel(); _auto.Stop();
        _loading = true;
        _item = item;
        _crafting = false; _mode = SearchMode.Close; _rbClose.IsChecked = true;
        _opt.MinItemLevel = null; _opt.Rarity = null; _opt.RequireCorrupted = null; _opt.RequireMirrored = null; _opt.MatchCorrupted = false;
        _opt.MinGemLevel = _opt.MaxGemLevel = _opt.MinQuality = _opt.MinTier = _opt.MaxTier = null;
        _opt.WaystoneCategory = false; _opt.MatchBase = true; _baseCb.IsChecked = true;
        _rows = new(); _props = new();
        _ilvl.Text = ""; _eqQuality.Text = ""; _corrupt.SelectedIndex = 0; _opt.CollapseAccounts = _collapseCb.IsChecked == true;
        _headerIcon = ResolveIcon(item);

        switch (item.Kind)
        {
            case ItemKind.Gem:
                _opt.MatchCorrupted = true; _gemCorrupted.IsChecked = true;
                _gemLevel.Text = item.GemLevel?.ToString() ?? ""; _gemQuality.Text = item.Quality is > 0 ? item.Quality.ToString() : "";
                _opt.MinGemLevel = item.GemLevel; _opt.MinQuality = item.Quality is > 0 ? item.Quality : null;
                break;
            case ItemKind.Waystone:
                _opt.WaystoneCategory = true;
                _tierMin.Text = _tierMax.Text = item.WaystoneTier?.ToString() ?? "";
                _opt.MinTier = _opt.MaxTier = item.WaystoneTier;
                _props = TradeQuery.WaystonePropertyRows(item, _mode);
                _rows = TradeQuery.DefaultRows(item, _mode);
                break;
            case ItemKind.Equipment or ItemKind.Tablet:
                _rows = TradeQuery.DefaultRows(item, _mode, _stats);
                _props = ItemProperties.Rows(item, _mode);
                if (ItemProperties.DefaultQuality(item) is { } dq) { _eqQuality.Text = dq.ToString(); _opt.MinQuality = dq; }
                break;
            case ItemKind.Other:
                break;
        }

        bool equip = item.Kind is ItemKind.Equipment or ItemKind.Tablet;
        _propsSection.Visibility = item.Kind == ItemKind.Waystone ? Visibility.Visible : Visibility.Collapsed;
        _itemSection.Visibility = item.Kind == ItemKind.Equipment ? Visibility.Visible : Visibility.Collapsed;
        _eqSection.Visibility = item.Kind == ItemKind.Equipment && _props.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _gemSection.Visibility = item.Kind == ItemKind.Gem ? Visibility.Visible : Visibility.Collapsed;
        _craftSection.Visibility = Visibility.Collapsed;
        _modeSection.Visibility = item.Kind == ItemKind.Currency ? Visibility.Collapsed : Visibility.Visible;
        _rbCraft.Visibility = equip ? Visibility.Visible : Visibility.Collapsed;
        _baseCb.Visibility = equip ? Visibility.Visible : Visibility.Collapsed;
        var showModes = item.Kind is ItemKind.Equipment or ItemKind.Tablet or ItemKind.Waystone ? Visibility.Visible : Visibility.Collapsed;
        _rbExact.Visibility = _rbClose.Visibility = _rbBroad.Visibility = showModes;
        _modeBar.Visibility = showModes == Visibility.Visible || equip ? Visibility.Visible : Visibility.Collapsed;

        _lastUrl = null; _open.IsEnabled = false;
        _results.Children.Clear(); _estimateBox.Child = null; _estimateBox.Margin = new Thickness(0);
        _status.Text = "";
        RenderHeader(); ShowNinja(item); RenderMods(); RenderProps();
        _loading = false;
        if (autoSearch) await SearchAsync(false);
    }

    /// <summary>Icon from poe.ninja data when the item is known there; listings fill it in later for everything else.</summary>
    private string? ResolveIcon(ParsedItem item)
    {
        PriceLine? line = _economy is null ? null
                        : item.TradeTag is not null ? _economy.Unit(item.TradeTag) ?? _economy.FindByName(item.Name)
                        : item.IsUnique ? _economy.FindByName(item.Name) : null;
        // poe.ninja's picture when it has one; otherwise the game's own artwork for the item or its base, so there is always an image first.
        return line?.Icon ?? ItemIcons.Default.Find(item);
    }

    private string? CurrencyIcon(string id) => _economy?.Unit(id)?.Icon;

    private void SetMode(SearchMode mode, bool crafting)
    {
        if (_item is null || _loading) return;
        bool wasCrafting = _crafting;
        _loading = true;
        _crafting = crafting; _mode = mode;
        if (crafting)
        {
            _rows = TradeQuery.CraftingRows(_item, _stats);
            _opt.Rarity = "nonunique"; _opt.RequireCorrupted = false; _opt.RequireMirrored = false;
            _opt.MinItemLevel = _item.ItemLevel; _craftIlvl.Text = _item.ItemLevel?.ToString() ?? "";
            _craftRarity.SelectedIndex = 0; _opt.MatchBase = true; _baseCb.IsChecked = true;
        }
        else if (wasCrafting)
        {
            _rows = TradeQuery.DefaultRows(_item, mode, _stats);
            _opt.Rarity = null; _opt.RequireCorrupted = null; _opt.RequireMirrored = null; _opt.MinItemLevel = null;
            _ilvl.Text = ""; _corrupt.SelectedIndex = 0;
        }
        else
        {
            foreach (var r in _rows.Where(r => r.Usable)) TradeQuery.ApplyMode(r, mode);
            if (_item.Kind is ItemKind.Equipment or ItemKind.Tablet) TradeQuery.SyncTicks(_rows, _item, mode);   // Exact ticks every line of a unique
            foreach (var p in _props) TradeQuery.ApplyMode(p, mode);
        }
        _craftSection.Visibility = crafting ? Visibility.Visible : Visibility.Collapsed;
        if (_item.Kind == ItemKind.Equipment) _itemSection.Visibility = crafting ? Visibility.Collapsed : Visibility.Visible;
        RenderMods(); RenderProps();
        _loading = false;
        Changed();
    }

    private static Brush RarityBrush(string rarity) => rarity switch
    {
        "Unique" => Res("UniqueBrush"), "Rare" => Res("RareBrush"), "Magic" => Res("MagicBrush"), _ => Res("NormalBrush")
    };

    private void RenderHeader()
    {
        _header.Children.Clear();
        var it = _item!;
        var box = new Border { BorderBrush = RarityBrush(it.Rarity), BorderThickness = new Thickness(1), Background = Glass("PanelBrush"), Padding = new Thickness(8) };
        var s = new StackPanel();

        // The item's picture first, large and centred, then its name.
        var icon = ItemIcon.Create(_headerIcon, it.Name, 96, zoom: false);
        icon.Margin = new Thickness(0, 0, 0, 6); icon.HorizontalAlignment = HorizontalAlignment.Center;
        s.Children.Add(icon);
        var names = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        names.Children.Add(new TextBlock { Text = it.Name, FontSize = 18, Foreground = RarityBrush(it.Rarity), HorizontalAlignment = HorizontalAlignment.Center });
        if (it.BaseType.Length > 0 && it.BaseType != it.Name) names.Children.Add(new TextBlock { Text = it.BaseType, Foreground = RarityBrush(it.Rarity), HorizontalAlignment = HorizontalAlignment.Center });
        s.Children.Add(names);

        var info = new List<string>();
        switch (it.Kind)
        {
            case ItemKind.Currency: info.Add(it.StackSize is { } st ? $"Stack of {st}" : "Currency"); break;
            case ItemKind.Gem: info.Add("Gem"); if (it.GemLevel is { } gl) info.Add($"Level {gl}"); if (it.Quality is { } gq) info.Add($"Quality {gq}%"); break;
            case ItemKind.Other: info.Add(string.IsNullOrEmpty(it.Rarity) ? "Item" : it.Rarity); if (it.StackSize is { } os) info.Add($"Stack of {os}"); break;
            case ItemKind.Waystone: info.Add(it.Rarity); if (it.WaystoneTier is { } wt) info.Add($"Tier {wt}"); break;
            default:
                info.Add(it.Rarity);
                if (it.ItemLevel is { } il) info.Add($"Item Level {il}");
                if (it.RequiredLevel is { } rl) info.Add($"Requires Level {rl}");
                if (it.Quality is { } q) info.Add($"Quality {q}%");
                break;
        }
        if (it.Corrupted) info.Add("Corrupted");
        var infoBlock = PobText.Block(string.Join("  ·  ", info), Res("DimTextBrush")); infoBlock.HorizontalAlignment = HorizontalAlignment.Center; infoBlock.Margin = new Thickness(0, 4, 0, 0);
        s.Children.Add(infoBlock);

        if (it.Kind is ItemKind.Equipment)
            foreach (var (k, v) in it.Properties.Where(p => p.Key is "Armour" or "Evasion Rating" or "Energy Shield" or "Physical Damage" or "Critical Hit Chance" or "Attacks per Second"))
            {
                var line = PobText.Block($"{k}: {v}"); line.HorizontalAlignment = HorizontalAlignment.Center; s.Children.Add(line);
            }
        if (it.Unidentified) s.Children.Add(new TextBlock { Text = it.IsUnique ? "Unidentified: the listings show every unique of this base type, not necessarily this one." : "Unidentified: searching unidentified items of this base type.", Foreground = Res("DimTextBrush"), FontSize = 11, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) });
        EmbedModList(s, it);
        if (it.Kind is ItemKind.Equipment or ItemKind.Tablet && !it.HasAdvancedInfo && it.Mods.Count > 0)
            s.Children.Add(new TextBlock { Text = "Tip: the Ctrl+Alt+C copy includes mod tiers and roll ranges (and enables open-slot filters).", Foreground = Res("DimTextBrush"), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) });
        box.Child = s;
        _header.Children.Add(box);
    }

    /// <summary>The filter list lives in the item card, right under the picture and name: one compact row per modifier.</summary>
    private void EmbedModList(StackPanel host, ParsedItem it)
    {
        (_modsList.Parent as Panel)?.Children.Remove(_modsList);   // the card is rebuilt, the list is kept
        if (it.Kind is not (ItemKind.Equipment or ItemKind.Tablet or ItemKind.Waystone) || (it.Mods.Count == 0 && _rows.Count == 0)) return;
        host.Children.Add(new Border { Height = 1, Background = Res("LineBrush"), Margin = new Thickness(0, 8, 0, 6) });
        host.Children.Add(_modsList);
        host.Children.Add(new TextBlock { Text = (it.Mods.Count == 1 ? "1 modifier" : $"{it.Mods.Count} modifiers") + "  ·  click a modifier to include it in the search", FontSize = 10.5, Foreground = Res("DimTextBrush"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0),
            ToolTip = "OPEN = empty prefix or suffix slots (items with room to craft on). RUN = a rune already in the sockets: include it to require that rune. SUM = combined totals." });
    }

    /// <summary>A background made from a theme colour with transparency, so the game shows faintly through the overlay.</summary>
    private static SolidColorBrush Glass(string key, byte alpha = 0xC4)
    {
        var c = ((SolidColorBrush)Res(key)).Color;
        var b = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B)); b.Freeze(); return b;
    }

    /// <summary>Reference price from poe.ninja (documented public data) for currency-like items and uniques.</summary>
    private void ShowNinja(ParsedItem item)
    {
        _ninjaBox.Child = null; _ninjaBox.Margin = new Thickness(0);
        if (_economy is null) return;
        PriceLine? line = null;
        if (item.TradeTag is not null) line = _economy.Unit(item.TradeTag) ?? _economy.FindByName(item.Name);
        else if (item.IsUnique) line = _economy.FindByName(item.Name);
        if (line is null) return;

        var s = new StackPanel();
        var text = $"poe.ninja: {line.Name} ≈ {_economy.Format(line)}" + (item.Kind == ItemKind.Currency ? " each" : "") + (line.Change7d is { } c ? $"   ({(c >= 0 ? "+" : "")}{c:0.#}% over 7 days)" : "");
        var main = PobText.Block(text, Res("RareBrush"), 13, null, true);
        s.Children.Add(main);
        if (item.StackSize is > 1 && item.Kind == ItemKind.Currency && _economy.In(line, "exalted") is { } ex)
            s.Children.Add(new TextBlock { Text = $"Your stack of {item.StackSize}: ≈ {ex * item.StackSize.Value:0.##} exalted", Foreground = Res("TextBrush") });
        if (item.IsUnique) s.Children.Add(new TextBlock { Text = "Unique prices vary with rolls and variants. Use the listings below for a closer match.", Foreground = Res("DimTextBrush"), FontSize = 11, TextWrapping = TextWrapping.Wrap });
        _ninjaBox.Child = s;
        _ninjaBox.Background = Glass("PanelBrush"); _ninjaBox.BorderBrush = Res("LineBrush"); _ninjaBox.BorderThickness = new Thickness(1);
        _ninjaBox.Padding = new Thickness(8); _ninjaBox.Margin = new Thickness(0, 8, 0, 0);
    }

    private void RenderProps()
    {
        _propsList.Children.Clear(); _eqList.Children.Clear();
        var target = _item?.Kind == ItemKind.Equipment ? _eqList : _propsList;
        foreach (var p in _props)
        {
            var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
            var cb = new CheckBox { Content = p.Label + "  (min)", IsChecked = p.Enabled };
            cb.Checked += (_, _) => { p.Enabled = true; Changed(); };
            cb.Unchecked += (_, _) => { p.Enabled = false; Changed(); };
            var tb = new TextBox { Text = Fmt(p.Min), Margin = new Thickness(4, 0, 0, 0) };
            tb.TextChanged += (_, _) => { var v = ParseD(tb.Text); if (v != p.Min) { p.Min = v; if (p.Enabled) Changed(); } };
            Grid.SetColumn(tb, 1);
            g.Children.Add(cb); g.Children.Add(tb);
            target.Children.Add(g);
        }
    }

    private static bool IsFixedRoll(ModLine m) => m.Kind != ModKind.Pseudo && (m.Values.Count == 0 || m.Values.All(v => v.RangeMin is not null && v.RangeMax == v.RangeMin));

    private void RenderMods()
    {
        _modsList.Children.Clear();
        if (_rows.Count == 0) { _modsList.Children.Add(new TextBlock { Text = "No modifiers found on this item.", Foreground = Res("DimTextBrush") }); return; }
        var on = Glass("RareBrush", 0x30);          // a dim highlight for lines included in the search
        var hover = Glass("PanelHoverBrush", 0x70);

        foreach (var row in _rows)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });  // tag next to the line: P1, S2, IMP, RUN ...
            g.ColumnDefinitions.Add(new ColumnDefinition());                               // text
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });     // min
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });     // max

            var kindTag = row.IsTotal ? "SUM" : row.Mod.Kind switch { ModKind.Pseudo => "OPEN", ModKind.Implicit => "IMP", ModKind.Rune => "RUN", ModKind.Desecrated => "DES", ModKind.Fractured => "FRA", ModKind.Crafted => "CRF", ModKind.Enchant => "ENC", _ => "" };
            string tag = row.Mod.Affix is { Length: > 0 } af && row.Mod.Tier is { } t ? $"{af[0]}{t}" : row.Mod.Tier is { } t2 ? $"T{t2}" : kindTag;
            var tagBlock = new TextBlock { Text = tag, FontSize = 11, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Foreground = row.Mod.Tier == 1 ? Res("GoodBrush") : Res("DimTextBrush") };
            g.Children.Add(tagBlock);

            var roll = row.Mod.RollQuality;
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0),
                ToolTip = !row.Usable ? "No trade filter exists for this line." : _item?.IsUnique == true && IsFixedRoll(row.Mod) ? "Fixed on every copy of this unique, so it does not narrow the search." : row.Mod.Tags };
            var baseBrush = !row.Usable || row.Mod.Kind is ModKind.Implicit or ModKind.Rune ? Res("DimTextBrush") : Res("TextBrush");
            PobText.Fill(text, row.Mod.Raw + (roll is { } rq ? $"   ({rq:P0})" : ""), baseBrush);
            Grid.SetColumn(text, 1); g.Children.Add(text);

            var boxes = new List<TextBox>();
            foreach (var (isMin, col) in new[] { (true, 2), (false, 3) })
            {
                var tb = new TextBox { Width = 46, Margin = new Thickness(4, 0, 0, 0), Text = Fmt(isMin ? row.Min : row.Max), ToolTip = isMin ? "Minimum" : "Maximum", VerticalAlignment = VerticalAlignment.Center };
                tb.MouseLeftButtonDown += (_, e) => e.Handled = true;   // clicking a box edits it; it does not include or drop the line
                tb.TextChanged += (_, _) =>
                {
                    var v = ParseD(tb.Text);
                    if (isMin ? v == row.Min : v == row.Max) return;
                    if (isMin) row.Min = v; else row.Max = v;
                    if (row.Enabled) Changed();
                };
                Grid.SetColumn(tb, col); g.Children.Add(tb); boxes.Add(tb);
            }

            var rowBorder = new Border { Child = g, Padding = new Thickness(0, 3, 4, 3), Margin = new Thickness(0, 1, 0, 1), Cursor = row.Usable ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow };
            void Refresh()
            {
                rowBorder.Background = row.Enabled && row.Usable ? on : Brushes.Transparent;
                var v = row.Enabled && row.Usable ? Visibility.Visible : Visibility.Collapsed;   // ranges only show for lines in the search, which keeps the list short
                foreach (var b in boxes) b.Visibility = v;
            }
            Refresh();
            rowBorder.MouseEnter += (_, _) => { if (row.Usable && !row.Enabled) rowBorder.Background = hover; };
            rowBorder.MouseLeave += (_, _) => Refresh();
            rowBorder.MouseLeftButtonDown += (_, e) =>
            {
                if (!row.Usable) return;
                row.Enabled = !row.Enabled; row.Touched = true; Refresh(); Changed(); e.Handled = true;
            };
            _modsList.Children.Add(rowBorder);
        }
    }

    // ---- searching ----------------------------------------------------------------------------
    /// <param name="force">Skip the saved result and ask the trade site again.</param>
    public async Task SearchAsync(bool force)
    {
        if (_item is null) return;
        _auto.Stop();
        if (!_client.Enabled)
        {
            _results.Children.Clear(); ShowEstimate(null);
            _status.Foreground = Res("DimTextBrush");
            _status.Text = "Live trade-site lookups are switched off. Turn them on in Settings to see listings.";
            return;
        }
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        _search.IsEnabled = false;
        _status.Foreground = Res("DimTextBrush"); _status.Text = "Searching the trade site…";
        try
        {
            if (_item.Kind == ItemKind.Currency) await SearchCurrencyAsync(cts.Token, force);
            else await SearchItemsAsync(cts.Token, force);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { AppLog.Write("pricecheck", "search failed: " + ex); _status.Foreground = Res("BadBrush"); _status.Text = ex.Message; }
        finally { if (_cts == cts) _search.IsEnabled = true; }
    }

    private static string Ago(DateTimeOffset? t)
    {
        if (t is null) return "";
        var d = DateTimeOffset.UtcNow - t.Value;
        return d.TotalMinutes < 60 ? $"{Math.Max(1, (int)d.TotalMinutes)}m" : d.TotalHours < 48 ? $"{(int)d.TotalHours}h" : d.TotalDays < 60 ? $"{(int)d.TotalDays}d" : $"{(int)(d.TotalDays / 30)}mo";
    }

    private async Task SearchItemsAsync(CancellationToken ct, bool force)
    {
        var body = TradeQuery.Build(_item!, _rows, _opt, _item!.Kind is ItemKind.Waystone or ItemKind.Equipment ? _props : null);
        var key = PriceCache.Key(_client.League, body.ToJsonString());

        if (!force && _cache.Get(key) is { Listings.Count: > 0 } hit)
        {
            SetLink(hit.QueryId, false);
            RenderListings(hit.Listings); UseListingIcon(hit.Listings);
            _status.Text = $"{hit.Total} listings · saved result from {Ago(hit.StoredAt)} ago (prices may have changed). Press “Search again” to refresh.";
            await EstimateAsync(hit.Listings, ct);
            return;
        }

        // Until our own search succeeds, "Open on trade site" lets the website run the same query itself. If our search fails, this
        // is how to tell whether the site accepts the filters (our request is wrong) or rejects them too (the filters are wrong).
        if (_client.TradeSiteQueryUrl(body) is { } fallback) { _lastUrl = fallback; _open.IsEnabled = true; }

        var search = await _client.SearchAsync(body, ct);
        ct.ThrowIfCancellationRequested();   // a newer item replaced this one while the request was in flight
        SetLink(search.QueryId, false);
        if (search.ResultIds.Count == 0)
        {
            _results.Children.Clear(); ShowEstimate(null);
            _status.Text = "No listings match these filters. Try Broad or untick some filters.";
            return;
        }

        // 1. the first ten listings, as fast as possible
        _status.Text = $"{search.Total} listings found. Loading prices…";
        var all = (await _client.FetchAsync(search.QueryId, search.ResultIds.Take(10), ct)).ToList();
        ct.ThrowIfCancellationRequested();
        RenderListings(all); UseListingIcon(all);
        _status.Text = $"{search.Total} listings · showing the cheapest {all.Count}…";

        // 2. ten more
        if (search.ResultIds.Count > 10)
        {
            all.AddRange(await _client.FetchAsync(search.QueryId, search.ResultIds.Skip(10).Take(10), ct));
            ct.ThrowIfCancellationRequested();
            RenderListings(all);
        }
        _cache.Put(key, new CachedSearch(search.QueryId, search.Total, all, new(), DateTimeOffset.UtcNow));
        _status.Text = $"{search.Total} listings · showing the cheapest {all.Count} · league {_client.League}";

        // 3. only now the estimate (it may need exchange rates)
        await EstimateAsync(all, ct);
    }

    private async Task SearchCurrencyAsync(CancellationToken ct, bool force)
    {
        var item = _item!;
        var have = item.TradeTag == "exalted" ? new[] { "divine", "chaos" } : new[] { "exalted", "divine" };
        var status = _opt.Status == "any" ? "any" : "online";   // instant buyout does not apply to the exchange
        var key = PriceCache.Key(_client.League, $"exchange|{item.TradeTag}|{string.Join(",", have)}|{status}");

        if (!force && _cache.Get(key) is { Offers.Count: > 0 } hit)
        {
            SetLink(hit.QueryId, true);
            RenderOffers(hit.Offers);
            _status.Text = $"{hit.Total} offers · saved result from {Ago(hit.StoredAt)} ago. Press “Search again” to refresh.";
            await EstimateOffersAsync(hit.Offers, ct);
            return;
        }

        var ex = await _client.ExchangeAsync(item.TradeTag!, have, status, null, ct);
        ct.ThrowIfCancellationRequested();
        SetLink(ex.QueryId, true);
        if (ex.Offers.Count == 0) { _results.Children.Clear(); ShowEstimate(null); _status.Text = "No offers found for this item."; return; }

        RenderOffers(ex.Offers);
        _cache.Put(key, new CachedSearch(ex.QueryId, ex.Total, new(), ex.Offers.ToList(), DateTimeOffset.UtcNow));
        _status.Text = $"{ex.Total} offers · league {_client.League}";
        await EstimateOffersAsync(ex.Offers, ct);
    }

    private void SetLink(string queryId, bool exchange)
    {
        _lastUrl = queryId.Length == 0 ? null : exchange ? _client.ExchangeSiteUrl(queryId) : _client.TradeSiteUrl(queryId);
        _open.IsEnabled = _lastUrl is not null;
    }

    private void UseListingIcon(IReadOnlyList<Listing> listings)
    {
        if (_headerIcon is not null) return;
        var url = listings.Select(l => l.IconUrl).FirstOrDefault(u => !string.IsNullOrEmpty(u));
        if (url is null) return;
        _headerIcon = url; RenderHeader();
    }

    private async Task EstimateAsync(IReadOnlyList<Listing> listings, CancellationToken ct)
    {
        var currencies = listings.Select(l => l.Currency).Where(c => c.Length > 0).Distinct().ToList();
        var quick = await _rates.GetAsync(currencies.Append("divine"), ct, allowNetwork: false);
        ct.ThrowIfCancellationRequested();
        ShowEstimate(Estimator.From(listings, quick.Count > 1 ? quick : null));
        var missing = currencies.Where(c => !quick.ContainsKey(c)).ToList();
        if (missing.Count == 0 || !_client.Enabled) return;
        var full = await _rates.GetAsync(currencies.Append("divine"), ct);
        ct.ThrowIfCancellationRequested();
        ShowEstimate(Estimator.From(listings, full));
    }

    private async Task EstimateOffersAsync(IReadOnlyList<ExchangeOffer> offers, CancellationToken ct)
    {
        var rates = await _rates.GetAsync(offers.Select(o => o.HaveCurrency).Append("divine"), ct);
        ct.ThrowIfCancellationRequested();
        ShowEstimate(Estimator.FromOffers(offers, rates), _item?.StackSize);
    }

    // ---- results ------------------------------------------------------------------------------
    private UIElement PriceCell(double amount, string currency)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = amount.ToString("0.##", CultureInfo.InvariantCulture), Foreground = Res("RareBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
        var url = CurrencyIcon(currency);
        if (url is not null) { var icon = ItemIcon.Create(url, currency, 18); icon.Margin = new Thickness(0, 0, 2, 0); icon.ToolTip = currency; sp.Children.Add(icon); }
        else sp.Children.Add(new TextBlock { Text = currency, Foreground = Res("DimTextBrush"), VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    private void ShowEstimate(Estimate? e, int? stack = null)
    {
        _estimateBox.Margin = new Thickness(0, 8, 0, 0);
        if (e is null) { _estimateBox.Child = null; _estimateBox.Margin = new Thickness(0); return; }
        var s = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        s.Children.Add(new TextBlock { Text = stack is > 1 ? "Estimated value per unit (median of offers)" : "Estimated value (median of listings)", Foreground = Res("DimTextBrush"), HorizontalAlignment = HorizontalAlignment.Center });

        var main = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        main.Children.Add(new TextBlock { Text = $"≈ {e.Median:0.##}", FontSize = 20, Foreground = Res("RareBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        AddUnit(main, e.Currency, 22);
        if (e.InDivine is { } d && d >= 0.1)
        {
            main.Children.Add(new TextBlock { Text = $"   ≈ {d:0.##}", FontSize = 14, Foreground = Res("TextBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            AddUnit(main, "divine", 18);
        }
        s.Children.Add(main);
        if (stack is > 1) s.Children.Add(new TextBlock { Text = $"Your stack of {stack}: ≈ {e.Median * stack.Value:0.##} {e.Currency}", HorizontalAlignment = HorizontalAlignment.Center });
        var detail = $"Range: {e.Low:0.##} – {e.High:0.##} {e.Currency} · Reliability: {e.Reliability} ({e.Count} listings)";
        if (e.Excluded > 0) detail += $" · {e.Excluded} left out (no exchange rate)";
        s.Children.Add(new TextBlock { Text = detail, Foreground = Res("DimTextBrush"), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        _estimateBox.Child = s;
        _estimateBox.Background = Glass("PanelBrush"); _estimateBox.BorderBrush = Res("LineBrush"); _estimateBox.BorderThickness = new Thickness(1); _estimateBox.Padding = new Thickness(8);
    }

    private void AddUnit(StackPanel host, string currency, double size)
    {
        var url = CurrencyIcon(currency);
        if (url is not null) { var icon = ItemIcon.Create(url, currency, size); icon.ToolTip = currency; host.Children.Add(icon); }
        else host.Children.Add(new TextBlock { Text = currency, Foreground = Res("DimTextBrush"), VerticalAlignment = VerticalAlignment.Center });
    }

    private static UIElement EyeIcon() => new System.Windows.Shapes.Path
    {
        Data = Geometry.Parse("M0,5 Q8,-3 16,5 Q8,13 0,5 Z M8,2.5 A2.5,2.5 0 1 0 8.01,2.5 Z"), Stroke = Res("DimTextBrush"), StrokeThickness = 1,
        Width = 16, Height = 10, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    /// <summary>The modifiers of one listed item, shown when the pointer rests on its row.</summary>
    private static UIElement? ModsTip(IReadOnlyList<ListingMod>? mods, string title)
    {
        if (mods is not { Count: > 0 }) return null;
        var p = new StackPanel { MaxWidth = 420 };
        p.Children.Add(new TextBlock { Text = title, Foreground = Res("RareBrush"), Margin = new Thickness(0, 0, 0, 4) });
        foreach (var m in mods)
            p.Children.Add(new TextBlock { Text = m.Text, TextWrapping = TextWrapping.Wrap, Foreground = m.Section is "implicit" or "rune" or "enchant" ? Res("DimTextBrush") : Res("TextBrush") });
        return p;
    }

    /// <summary>One table: a header row, then one hoverable row per entry. Each entry carries an optional preview shown on hover.</summary>
    private void RenderTable(string title, string[] headers, double[] widths, IEnumerable<(object[] Cells, UIElement? Tip)> rows)
    {
        _results.Children.Clear();
        var table = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        Grid MakeGrid()
        {
            var g = new Grid();
            foreach (var w in widths) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
            return g;
        }
        var head = MakeGrid(); head.Margin = new Thickness(4, 0, 4, 2);
        for (int c = 0; c < headers.Length; c++)
        {
            var h = new TextBlock { Text = headers[c], Foreground = Res("DimTextBrush"), FontWeight = FontWeights.Bold, Margin = new Thickness(2) };
            Grid.SetColumn(h, c); head.Children.Add(h);
        }
        table.Children.Add(head);
        table.Children.Add(new Border { Height = 1, Background = Res("LineBrush") });
        foreach (var (cells, tip) in rows)
        {
            var g = MakeGrid(); g.Margin = new Thickness(4, 0, 4, 0);
            for (int c = 0; c < cells.Length; c++)
            {
                UIElement el = cells[c] as UIElement ?? new TextBlock { Text = cells[c]?.ToString() ?? "", TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Res("TextBrush") };
                if (el is FrameworkElement fe) { fe.Margin = new Thickness(2, 3, 2, 3); fe.VerticalAlignment = VerticalAlignment.Center; }
                Grid.SetColumn(el, c); g.Children.Add(el);
            }
            var row = new Border { Child = g, Background = Brushes.Transparent, BorderBrush = Res("LineBrush"), BorderThickness = new Thickness(0, 0, 0, 1) };
            row.MouseEnter += (_, _) => row.Background = Res("BgBrush");
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            if (tip is not null)
            {
                row.ToolTip = new ToolTip { Content = tip };
                ToolTipService.SetInitialShowDelay(row, 150);
                ToolTipService.SetShowDuration(row, 60000);
            }
            table.Children.Add(row);
        }
        _results.Children.Add(table);
    }

    private UIElement SellerCell(Listing l)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
            Fill = l.Online ? (l.Afk ? Res("RareBrush") : Res("GoodBrush")) : Res("DimTextBrush"), ToolTip = l.Online ? (l.Afk ? "Away" : "Online") : "Offline" };
        sp.Children.Add(dot);
        sp.Children.Add(new TextBlock { Text = l.Account, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Res("TextBrush"), VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    private UIElement WhisperCell(Listing l)
    {
        var b = new Button { Content = "Copy", Padding = new Thickness(6, 0, 6, 0), IsEnabled = !string.IsNullOrEmpty(l.Whisper), ToolTip = "Copy the whisper message to the clipboard; paste it in the game chat" };
        b.Click += (_, _) => { try { Clipboard.SetText(l.Whisper!); b.Content = "Copied"; } catch { b.Content = "Failed"; } };
        return b;
    }

    private void RenderListings(IReadOnlyList<Listing> listings) =>
        RenderTable("Listings (cheapest first)", new[] { "", "Price", "iLvl", "Q%", "Account", "Listed", "" }, new[] { 26.0, 100, 40, 44, 0, 50, 64 },
            listings.Select(l => (new object[] { EyeIcon(), PriceCell(l.Amount, l.Currency), l.ItemLevel?.ToString() ?? "", l.Quality is { } q ? $"{q}%" : "", SellerCell(l), Ago(l.Indexed), WhisperCell(l) },
                                  ModsTip(l.Mods, $"{l.Account}  ·  {l.Amount:0.##} {l.Currency}"))));

    private void RenderOffers(IReadOnlyList<ExchangeOffer> offers) =>
        RenderTable("Offers (cheapest first)", new[] { "Price per 1", "Stock", "Account", "Listed" }, new[] { 150.0, 60, 0, 50 },
            offers.Take(15).Select(o => (new object[] { PriceCell(o.PricePerUnit, o.HaveCurrency), o.Stock.ToString(), o.Account, Ago(o.Indexed) }, (UIElement?)null)));
}
