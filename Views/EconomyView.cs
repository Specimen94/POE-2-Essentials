using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using PoE2Modpack.Economy;
using PoE2Modpack.Services;

namespace PoE2Modpack.Views;

/// <summary>Economy tab: league exchange rate, weekly movers, category price tables with 7-day sparklines, search and a currency converter.
/// Data comes from poe.ninja's documented economy API (see Economy/NinjaClient.cs). Tables are virtualized: only the rows on screen exist.</summary>
public sealed class EconomyView : Grid
{
    private readonly Settings _settings;
    private readonly EconomyService _svc;

    private readonly ComboBox _league = new() { MinWidth = 200 };
    private readonly TextBox _search = new() { Width = 260, Margin = new Thickness(0, 0, 8, 0), ToolTip = "Search loaded categories (2+ characters)" };
    private readonly Button _refresh = new() { Content = "Refresh", Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _nav = new();
    private readonly Border _content = new() { Padding = new Thickness(16, 8, 8, 8) };
    private readonly Dictionary<string, Button> _navButtons = new();
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(350) };

    private string _page = "overview";
    private string _sortKey = "price";
    private bool _sortDesc = true;
    private string _filter = "";
    private PriceLine? _selected;
    private bool _showConverter;
    private bool _loadingLeagues;
    private bool _initialised;

    // table state (category and search pages)
    private VirtualList? _list;
    private TextBlock? _countText;
    private Border? _detailHost;
    private List<PriceLine> _view = new();

    private static Brush Res(string k) => (Brush)Application.Current.FindResource(k);

    public EconomyView(Settings settings, EconomyService svc)
    {
        _settings = settings; _svc = svc;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        ColumnDefinitions.Add(new ColumnDefinition());

        var top = new DockPanel { Margin = new Thickness(8, 8, 8, 0) };
        var title = new TextBlock { Text = "Economy", FontSize = 20, Foreground = Res("RareBrush"), Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(_refresh, Dock.Right); DockPanel.SetDock(_league, Dock.Right);
        top.Children.Add(_refresh); top.Children.Add(_league); top.Children.Add(title); top.Children.Add(_search);
        SetColumnSpan(top, 2); Children.Add(top);

        _status.Foreground = Res("DimTextBrush"); _status.Margin = new Thickness(8, 4, 8, 4);
        SetRow(_status, 1); SetColumnSpan(_status, 2); Children.Add(_status);

        BuildNav();
        var navBox = new Border { Child = new ScrollViewer { Content = _nav, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, BorderBrush = Res("LineBrush"), BorderThickness = new Thickness(0, 0, 1, 0), Margin = new Thickness(8, 0, 0, 0) };
        SetRow(navBox, 2); Children.Add(navBox);
        SetRow(_content, 2); SetColumn(_content, 1); Children.Add(_content);

        _league.SelectionChanged += async (_, _) => await OnLeagueChangedAsync();
        _refresh.Click += async (_, _) => await RefreshAsync();
        _search.TextChanged += (_, _) => { _debounce.Stop(); _debounce.Start(); };
        _debounce.Tick += (_, _) => { _debounce.Stop(); OnSearch(); };
        Loaded += async (_, _) => { if (_initialised) return; _initialised = true; await InitAsync(); };
        Highlight();
    }

    // ---- navigation ----------------------------------------------------------------------------
    private void BuildNav()
    {
        void Nav(string key, string text)
        {
            var b = new Button { Content = text, HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 8, 2), Padding = new Thickness(10, 5, 10, 5) };
            b.Click += async (_, _) => await OpenAsync(key);
            _navButtons[key] = b; _nav.Children.Add(b);
        }
        Nav("overview", "Overview");
        foreach (var group in EconomyCategories.All.GroupBy(c => c.Group))
        {
            _nav.Children.Add(new TextBlock { Text = group.Key.ToUpperInvariant(), Foreground = Res("DimTextBrush"), FontWeight = FontWeights.Bold, Margin = new Thickness(4, 14, 0, 4) });
            foreach (var c in group) Nav(c.Key, c.Title);
        }
    }

    private void Highlight()
    {
        foreach (var (key, b) in _navButtons)
        {
            bool on = key == _page;
            b.Background = on ? new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)) : Res("PanelBrush");
            b.BorderBrush = on ? Brushes.White : Res("LineBrush");
        }
    }

    private async Task OpenAsync(string key)
    {
        _page = key; _selected = null; _filter = ""; _search.Text = "";
        Highlight(); Render();
        if (key == "overview") { if (_svc.Get("Currency") is null) await LoadOverviewAsync(false); return; }
        var def = EconomyCategories.Find(key)!;
        if (_svc.Get(key) is null) await LoadCategoryAsync(def, false);
    }

    // ---- loading -------------------------------------------------------------------------------
    private void SetStatus(string text, bool error = false) { _status.Text = text; _status.Foreground = error ? Res("BadBrush") : Res("DimTextBrush"); }

    private async Task InitAsync()
    {
        try
        {
            SetStatus("Loading leagues…");
            await _svc.LoadLeaguesAsync();
            _loadingLeagues = true;
            _league.ItemsSource = _svc.Leagues.Select(l => l.Name).ToList();
            var wanted = _svc.Leagues.FirstOrDefault(l => l.Id == _settings.EconomyLeague) ?? _svc.Leagues.FirstOrDefault();
            if (wanted is not null) { _svc.League = wanted.Id; _league.SelectedItem = wanted.Name; }
            _loadingLeagues = false;
            await LoadOverviewAsync(false);
        }
        catch (Exception ex) { _loadingLeagues = false; SetStatus(ex.Message, true); Render(); }
    }

    private async Task OnLeagueChangedAsync()
    {
        if (_loadingLeagues || _league.SelectedIndex < 0 || _league.SelectedIndex >= _svc.Leagues.Count) return;
        var id = _svc.Leagues[_league.SelectedIndex].Id;
        if (id == _svc.League) return;
        _svc.League = id; _settings.EconomyLeague = id; _settings.Save();
        _svc.Clear(); _selected = null;
        Render();
        await LoadOverviewAsync(false);
        if (_page != "overview" && _page != "search" && EconomyCategories.Find(_page) is { } d) await LoadCategoryAsync(d, false);
    }

    private async Task LoadOverviewAsync(bool force)
    {
        try
        {
            SetStatus("Loading prices… the first load takes a little while because requests are spaced out politely.");
            await _svc.LoadOverviewAsync(force, new Progress<string>(s => SetStatus(s)));
            SetStatus(_svc.Loaded.Any(d => d.Stale) ? "Showing saved prices (poe.ninja could not be reached just now)." : $"Prices loaded · {_svc.PricedCount:N0} items · poe.ninja refreshes about hourly.");
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
        Render();
    }

    private async Task LoadCategoryAsync(CategoryDef def, bool force)
    {
        try
        {
            SetStatus($"Loading {def.Title}…");
            var d = await _svc.LoadCategoryAsync(def, force);
            SetStatus(d.Stale ? "Showing saved prices (poe.ninja could not be reached just now)." : $"{def.Title}: {d.Lines.Count:N0} items.");
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
        if (_page == def.Key) Render();
    }

    private async Task RefreshAsync()
    {
        _refresh.IsEnabled = false;
        try
        {
            if (_page == "overview" || _page == "search") await LoadOverviewAsync(true);
            else if (EconomyCategories.Find(_page) is { } def) await LoadCategoryAsync(def, true);
        }
        finally { _refresh.IsEnabled = true; }
    }

    private void OnSearch()
    {
        var q = _search.Text.Trim();
        if (q.Length < 2) { if (_page == "search") { _page = "overview"; Highlight(); Render(); } return; }
        _page = "search"; _filter = q; _selected = null; Highlight(); Render();
    }

    // ---- small UI helpers ----------------------------------------------------------------------
    private static TextBlock T(string text, Brush? fg = null, double size = 13, FontWeight? weight = null, bool wrap = false) =>
        new() { Text = text, Foreground = fg ?? Res("TextBrush"), FontSize = size, FontWeight = weight ?? FontWeights.Normal, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap };

    private static Border Card(string? title, UIElement body, Thickness? margin = null)
    {
        var s = new StackPanel();
        if (title is not null) s.Children.Add(new TextBlock { Text = title, Foreground = Res("DimTextBrush"), FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 8) });
        s.Children.Add(body);
        return new Border { Child = s, Background = Res("PanelBrush"), BorderBrush = Res("LineBrush"), BorderThickness = new Thickness(1), Padding = new Thickness(12), Margin = margin ?? new Thickness(0, 0, 8, 8) };
    }

    private static Brush ChangeBrush(double? c) => c is null ? Res("DimTextBrush") : c > 0 ? Res("GoodBrush") : c < 0 ? Res("BadBrush") : Res("DimTextBrush");
    private static string Pct(double? c) => c is null ? "–" : $"{(c >= 0 ? "+" : "")}{c:0.#}%";

    /// <summary>Tiny line chart. Points are normalised to a 100x100 box and stretched to the given size.</summary>
    private static UIElement Spark(IReadOnlyList<double?> data, double w, double h, Brush stroke)
    {
        var pts = new PointCollection();
        var known = data.Select((v, i) => (v, i)).Where(p => p.v is not null).Select(p => (v: p.v!.Value, p.i)).ToList();
        if (known.Count >= 2)
        {
            double min = known.Min(p => p.v), max = known.Max(p => p.v), span = max - min;
            int n = data.Count;
            foreach (var (v, i) in known) pts.Add(new Point(n > 1 ? i * 100.0 / (n - 1) : 0, span > 0 ? 100 - (v - min) / span * 100 : 50));
        }
        else { pts.Add(new Point(0, 50)); pts.Add(new Point(100, 50)); }
        return new Polyline { Points = pts, Stroke = stroke, StrokeThickness = 1.5, Stretch = Stretch.Fill, Width = w, Height = h, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2) };
    }

    private string LeagueName => _svc.Leagues.FirstOrDefault(l => l.Id == _svc.League)?.Name ?? _svc.League;

    private static string AsOf(DateTimeOffset t)
    {
        var age = DateTimeOffset.UtcNow - t;
        string ago = age.TotalMinutes < 1 ? "just now" : age.TotalMinutes < 60 ? $"{(int)age.TotalMinutes}m ago" : $"{(int)age.TotalHours}h ago";
        return $"Prices as of {t.UtcDateTime.ToString("MMM d, h:mm tt", CultureInfo.InvariantCulture)} UTC · {ago} · updates about hourly";
    }

    private static TextBlock Price(string text, double size = 13) => PobText.Block(text, Res("RareBrush"), size, FontWeights.SemiBold);

    // ---- pages ---------------------------------------------------------------------------------
    private void Render()
    {
        _list = null; _countText = null; _detailHost = null;
        _content.Child = _page switch
        {
            "overview" => BuildOverview(),
            "search" => BuildTablePage($"Search results for “{_filter}”", null, false),
            _ => BuildTablePage(EconomyCategories.Find(_page)?.Title ?? _page, _svc.Get(_page), true)
        };
    }

    private UIElement Footer()
    {
        var f = new StackPanel { Margin = new Thickness(0, 24, 0, 0) };
        f.Children.Add(T("Prices come from poe.ninja's public economy API. This product isn't affiliated with or endorsed by Grinding Gear Games or poe.ninja.", Res("DimTextBrush"), 11, null, true));
        return f;
    }

    private UIElement BuildOverview()
    {
        var root = new StackPanel();   // fills the whole page; a width cap here used to leave the right half of a wide window empty
        root.Children.Add(T($"POE 2 prices for {LeagueName}", Res("RareBrush"), 24));
        root.Children.Add(T("Current values, seven-day movement and trade activity from the Currency Exchange and trade listings. Open any item to see its price history.", Res("DimTextBrush"), 13, null, true));

        var cur = _svc.Get("Currency");
        if (cur is null) { root.Children.Add(T(_status.Text, Res("DimTextBrush"), 13, null, true)); root.Children.Add(Footer()); return new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; }

        var rate = _svc.Rate();
        var rateBody = new StackPanel();
        if (rate is null) rateBody.Children.Add(T("Exchange rates are not available yet.", Res("DimTextBrush")));
        else
        {
            var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            UIElement Big(string value, string unitId, string caption, string? extra = null, Brush? extraBrush = null)
            {
                var s = new StackPanel { Margin = new Thickness(0, 0, 18, 0) };
                var line = new StackPanel { Orientation = Orientation.Horizontal };
                line.Children.Add(T(value, Res("TextBrush"), 28, FontWeights.Bold));
                var icon = ItemIcon.Create(_svc.Unit(unitId)?.Icon, caption, 34); icon.Margin = new Thickness(8, 0, 0, 0);
                line.Children.Add(icon);
                s.Children.Add(line);
                var cap = new StackPanel { Orientation = Orientation.Horizontal };
                cap.Children.Add(PobText.Block(caption, Res("DimTextBrush")));
                if (extra is not null) cap.Children.Add(T("  " + extra, extraBrush, 13));
                s.Children.Add(cap);
                return s;
            }
            UIElement Eq() => new TextBlock { Text = "=", FontSize = 24, Foreground = Res("DimTextBrush"), Margin = new Thickness(0, 4, 18, 0) };
            row.Children.Add(Big("1", "divine", "Divine Orb"));
            row.Children.Add(Eq());
            row.Children.Add(Big(rate.DivineInExalted.ToString("#,##0.#", CultureInfo.InvariantCulture), "exalted", "Exalted Orbs", rate.DivineInExaltedChange7d is not null ? $"{Pct(rate.DivineInExaltedChange7d)} 7d" : null, ChangeBrush(rate.DivineInExaltedChange7d)));
            if (rate.DivineInChaos is { } chaos) { row.Children.Add(Eq()); row.Children.Add(Big(chaos.ToString("0.##", CultureInfo.InvariantCulture), "chaos", "Chaos Orbs")); }
            rateBody.Children.Add(row);
        }
        var foot = new DockPanel();
        var conv = new Button { Content = _showConverter ? "Hide converter" : "Convert any currency  →" };
        conv.Click += (_, _) => { _showConverter = !_showConverter; Render(); };
        DockPanel.SetDock(conv, Dock.Right);
        foot.Children.Add(conv);
        foot.Children.Add(T(AsOf(cur.FetchedAt) + (cur.Stale ? " · saved copy" : ""), Res("DimTextBrush"), 11));
        rateBody.Children.Add(foot);
        root.Children.Add(Card("LEAGUE EXCHANGE RATE", rateBody, new Thickness(0, 12, 0, 8)));
        if (_showConverter) root.Children.Add(BuildConverter());

        var head = new DockPanel { Margin = new Thickness(0, 12, 0, 6) };
        var counts = T($"{_svc.PricedCount:N0} priced · {_svc.TradedCount:N0} traded recently", Res("DimTextBrush"), 11);
        DockPanel.SetDock(counts, Dock.Right); head.Children.Add(counts);
        head.Children.Add(T("This week across the league", Res("TextBrush"), 16, FontWeights.Bold));
        root.Children.Add(head);

        var grid = new UniformGrid { Columns = 3 };
        grid.Children.Add(MoverCard("BIGGEST RISERS", _svc.Risers(), l => Pct(l.Change7d), l => ChangeBrush(l.Change7d)));
        grid.Children.Add(MoverCard("BIGGEST FALLERS", _svc.Fallers(), l => Pct(l.Change7d), l => ChangeBrush(l.Change7d)));
        grid.Children.Add(MoverCard("MOST TRADED RECENTLY", _svc.MostTraded(), l => EconomyService.UnitsTraded(l).ToString("#,##0", CultureInfo.InvariantCulture), _ => Res("TextBrush")));
        root.Children.Add(grid);
        var mv = _svc.MostValuable;
        root.Children.Add(T($"Risers and fallers need at least {_svc.MinMoverListings} listings (or {_svc.MinMoverVolumeDivine:0.#} Divine of volume on the exchange) and leave out thin markets. Moves over {_svc.MaxMoverPercent:0}% are not shown here."
                            + (mv is not null ? $" Most valuable item loaded: {mv.Name} at {_svc.Format(mv)}." : ""), Res("DimTextBrush"), 11, null, true));

        var tipsTitle = T("Before you trade", Res("TextBrush"), 16, FontWeights.Bold); tipsTitle.Margin = new Thickness(0, 20, 0, 6);
        root.Children.Add(tipsTitle);
        var tips = new UniformGrid { Columns = 3 };
        tips.Children.Add(Card("Match the exact item", T("Names, rolls and corruption change prices a lot. Compare like with like.", Res("DimTextBrush"), 13, null, true)));
        tips.Children.Add(Card("Check how much trades", T("A big move on little activity is often noise. Thin markets are left out of risers and fallers.", Res("DimTextBrush"), 13, null, true)));
        tips.Children.Add(Card("Confirm live listings", T("Use these prices as a reference, then check the trade site before you buy or sell.", Res("DimTextBrush"), 13, null, true)));
        root.Children.Add(tips);

        var how = new Expander { Header = "How prices are calculated", Foreground = Res("TextBrush"), Margin = new Thickness(0, 12, 0, 0) };
        how.Content = T("Currency-type items (currency, fragments, runes and so on) are priced by poe.ninja from Currency Exchange activity; unique items and tablets from trade listings. "
                        + "Values are quoted in the league's primary currency, then shown here in Divine, Exalted or Chaos using the current exchange values. "
                        + "The 7-day change is the change across the sparkline window poe.ninja provides. The data refreshes about hourly, so this tab only re-downloads when its saved copy is older than that.",
                        Res("DimTextBrush"), 12, null, true);
        root.Children.Add(how);
        root.Children.Add(Footer());
        return new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private UIElement MoverCard(string title, IReadOnlyList<PriceLine> lines, Func<PriceLine, string> right, Func<PriceLine, Brush> brush)
    {
        var body = new StackPanel();
        if (lines.Count == 0) body.Children.Add(T("Nothing to show yet.", Res("DimTextBrush")));
        foreach (var l in lines)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4), Cursor = System.Windows.Input.Cursors.Hand, Background = Brushes.Transparent };
            var r = T(right(l), brush(l), 13, FontWeights.SemiBold); DockPanel.SetDock(r, Dock.Right);
            row.Children.Add(r); row.Children.Add(ItemIcon.Create(l.Icon, l.Name, 24));
            var name = T(l.Name); name.TextTrimming = TextTrimming.CharacterEllipsis; row.Children.Add(name);
            var line = l;
            row.MouseLeftButtonUp += async (_, _) => { await OpenAsync(line.Category); _selected = line; Render(); };
            body.Children.Add(row);
        }
        return Card(title, body);
    }

    private UIElement BuildConverter()
    {
        var lines = _svc.Get("Currency")?.Lines.OrderByDescending(l => l.Primary).ToList() ?? new List<PriceLine>();
        var body = new StackPanel();
        if (lines.Count < 2) { body.Children.Add(T("Currency prices are not loaded yet.", Res("DimTextBrush"))); return Card("CONVERT ANY CURRENCY", body, new Thickness(0, 0, 0, 8)); }

        var amount = new TextBox { Text = "1", Width = 90, Margin = new Thickness(0, 0, 8, 0) };
        var from = new ComboBox { ItemsSource = lines.Select(l => l.Name).ToList(), MinWidth = 180, Margin = new Thickness(0, 0, 8, 0) };
        var to = new ComboBox { ItemsSource = lines.Select(l => l.Name).ToList(), MinWidth = 180, Margin = new Thickness(8, 0, 8, 0) };
        var result = T("", Res("RareBrush"), 18, FontWeights.Bold);
        var divIdx = lines.FindIndex(l => l.TradeId == "divine" || l.Name.StartsWith("Divine", StringComparison.OrdinalIgnoreCase));
        var exIdx = lines.FindIndex(l => l.TradeId == "exalted" || l.Name.StartsWith("Exalted", StringComparison.OrdinalIgnoreCase));
        from.SelectedIndex = Math.Max(0, divIdx); to.SelectedIndex = exIdx >= 0 ? exIdx : 1;

        void Calc()
        {
            if (from.SelectedIndex < 0 || to.SelectedIndex < 0 || !double.TryParse(amount.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var a)) { result.Text = ""; return; }
            var v = _svc.Convert(a, lines[from.SelectedIndex], lines[to.SelectedIndex]);
            result.Text = v is { } x ? $"= {(x >= 100 ? x.ToString("#,##0", CultureInfo.InvariantCulture) : x.ToString("0.####", CultureInfo.InvariantCulture))} {lines[to.SelectedIndex].Name}" : "";
        }
        amount.TextChanged += (_, _) => Calc(); from.SelectionChanged += (_, _) => Calc(); to.SelectionChanged += (_, _) => Calc();
        var row = new WrapPanel();
        row.Children.Add(amount); row.Children.Add(from); row.Children.Add(T("in", Res("DimTextBrush"))); row.Children.Add(to);
        body.Children.Add(row);
        result.Margin = new Thickness(0, 8, 0, 0); body.Children.Add(result);
        Calc();
        return Card("CONVERT ANY CURRENCY", body, new Thickness(0, 0, 0, 8));
    }

    // ---- category / search tables (virtualized) ------------------------------------------------
    // Icon is fixed; every other column takes a share of the width, so the table fills the window and the Name column gets the most.
    // The header and every row use the same definitions, so they line up at any window size.
    private static readonly (double Width, bool Star, double Min)[] Cols =
    {
        (38, false, 38), (3, true, 150), (1.3, true, 140), (0.8, true, 80), (1.2, true, 100), (1.1, true, 120)
    };

    private static Grid MakeGrid()
    {
        var g = new Grid();
        foreach (var (width, star, min) in Cols)
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = star ? new GridLength(width, GridUnitType.Star) : new GridLength(width), MinWidth = min });
        return g;
    }

    private UIElement BuildTablePage(string title, CategoryData? data, bool isCategory)
    {
        var page = new Grid();   // stretches with the window (a left-aligned, width-capped grid shrank the Name column to nothing)
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition());

        var top = new StackPanel();
        top.Children.Add(T(title, Res("RareBrush"), 24));
        if (isCategory && data is null) { top.Children.Add(T(_status.Text, Res("DimTextBrush"), 13, null, true)); page.Children.Add(top); return page; }

        _countText = T("", Res("DimTextBrush"), 12);
        top.Children.Add(_countText);
        top.Children.Add(TableHeader(isCategory));
        _detailHost = new Border();
        if (_selected is not null && (!isCategory || _selected.Category == _page)) _detailHost.Child = BuildDetail(_selected);
        top.Children.Add(_detailHost);
        page.Children.Add(top);

        _list = new VirtualList { RowHeight = 40, Build = i => Row(_view[i], !isCategory) };
        SetRow(_list, 1); page.Children.Add(_list);
        RefreshRows(isCategory ? data!.Lines : _svc.Search(_filter));
        return page;
    }

    private UIElement TableHeader(bool sortable)
    {
        var bar = new StackPanel { Margin = new Thickness(0, 8, 0, 4) };
        if (sortable)
        {
            var filter = new TextBox { Text = _filter, Width = 260, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6), ToolTip = "Filter this category" };
            filter.TextChanged += (_, _) => { _filter = filter.Text.Trim(); if (_svc.Get(_page) is { } d) RefreshRows(d.Lines); };
            bar.Children.Add(filter);
        }
        var g = MakeGrid();
        string[] names = { "", "Name", "Price", "7 days", "Trend", "Activity" };
        string[] keys = { "", "name", "price", "change", "", "activity" };
        for (int i = 1; i < names.Length; i++)
        {
            UIElement el;
            if (sortable && keys[i] != "")
            {
                var key = keys[i];
                var b = new Button { Content = names[i] + (_sortKey == key ? (_sortDesc ? " ▼" : " ▲") : ""), HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(0, 0, 4, 0) };
                b.Click += (_, _) => { if (_sortKey == key) _sortDesc = !_sortDesc; else { _sortKey = key; _sortDesc = key != "name"; } Render(); };
                el = b;
            }
            else el = T(names[i], Res("DimTextBrush"), 12, FontWeights.Bold);
            Grid.SetColumn(el, i); g.Children.Add(el);
        }
        g.Margin = new Thickness(0, 0, SystemParameters.VerticalScrollBarWidth, 0);   // the list always shows its scroll bar, so rows are this much narrower
        bar.Children.Add(g);
        return bar;
    }

    /// <summary>Filter + sort in memory, then tell the virtual list how many rows there are. Cheap even for hundreds of items.</summary>
    private void RefreshRows(IReadOnlyList<PriceLine> all)
    {
        if (_list is null) return;
        IEnumerable<PriceLine> q = all;
        if (_page != "search" && _filter.Length > 0)
            q = q.Where(l => l.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase) || (l.BaseType?.Contains(_filter, StringComparison.OrdinalIgnoreCase) ?? false));
        Func<PriceLine, double> key = _sortKey switch
        {
            "change" => l => l.Change7d ?? double.MinValue,
            "activity" => l => l.VolumePrimary ?? l.Listings ?? 0,
            _ => l => l.Primary
        };
        _view = _page == "search" ? q.ToList()
              : _sortKey == "name" ? (_sortDesc ? q.OrderByDescending(l => l.Name) : q.OrderBy(l => l.Name)).ToList()
              : (_sortDesc ? q.OrderByDescending(key) : q.OrderBy(key)).ToList();
        _list.SetCount(_view.Count);
        if (_countText is not null)
            _countText.Text = _page == "search" ? $"{_view.Count} matches in the {_svc.Loaded.Count} categories loaded so far. Open a category to include it in searches." : $"{_view.Count:N0} items";
    }

    private FrameworkElement Row(PriceLine l, bool showCategory)
    {
        var g = MakeGrid();
        var border = new Border
        {
            Child = g, Padding = new Thickness(2, 3, 2, 3), Cursor = System.Windows.Input.Cursors.Hand, BorderBrush = Res("LineBrush"), BorderThickness = new Thickness(0, 0, 0, 1),
            Background = ReferenceEquals(l, _selected) ? Res("PanelHoverBrush") : Brushes.Transparent
        };
        border.MouseEnter += (_, _) => border.Background = Res("PanelHoverBrush");
        border.MouseLeave += (_, _) => border.Background = ReferenceEquals(l, _selected) ? Res("PanelHoverBrush") : Brushes.Transparent;

        var icon = ItemIcon.Create(l.Icon, l.Name, 28); Grid.SetColumn(icon, 0); g.Children.Add(icon);

        var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var nameText = T(l.Name, l.Kind == CategoryKind.Item ? Res("UniqueBrush") : null, 13); nameText.TextTrimming = TextTrimming.CharacterEllipsis;
        name.Children.Add(nameText);
        var sub = new List<string>();
        if (l.BaseType is { Length: > 0 }) sub.Add(l.BaseType);
        if (l.Variant is { Length: > 0 }) sub.Add(l.Variant);
        if (l.Corrupted) sub.Add("corrupted");
        if (showCategory) sub.Add(EconomyCategories.Find(l.Category)?.Title ?? l.Category);
        if (sub.Count > 0) { var s = T(string.Join(" · ", sub), Res("DimTextBrush"), 11); s.TextTrimming = TextTrimming.CharacterEllipsis; name.Children.Add(s); }
        Grid.SetColumn(name, 1); g.Children.Add(name);

        var price = Price(_svc.Format(l)); price.VerticalAlignment = VerticalAlignment.Center;
        price.ToolTip = string.Join("\n", new[] { "divine", "exalted", "chaos" }.Select(u => _svc.In(l, u) is { } v ? $"{v:0.####} {u}" : null).Where(s => s is not null));
        Grid.SetColumn(price, 2); g.Children.Add(price);

        var ch = T(Pct(l.Change7d), ChangeBrush(l.Change7d), 13); ch.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(ch, 3); g.Children.Add(ch);

        var sp = Spark(l.Spark, double.NaN, 22, ChangeBrush(l.Change7d)); sp.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 2, 14, 2)); Grid.SetColumn(sp, 4); g.Children.Add(sp);

        var act = T(l.Kind == CategoryKind.Exchange ? $"{EconomyService.UnitsTraded(l):#,##0} traded" : $"{l.Listings:N0} listings", Res("DimTextBrush"), 12);
        act.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(act, 5); g.Children.Add(act);

        border.MouseLeftButtonUp += async (_, _) =>
        {
            if (_page == "search") { await OpenAsync(l.Category); _selected = l; Render(); return; }
            _selected = l;
            if (_detailHost is not null) _detailHost.Child = BuildDetail(l);
            _list?.Rebuild();
        };
        return border;
    }

    private UIElement BuildDetail(PriceLine l)
    {
        var body = new StackPanel();
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        top.Children.Add(ItemIcon.Create(l.Icon, l.Name, 44));
        var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        t.Children.Add(T(l.Name, l.Kind == CategoryKind.Item ? Res("UniqueBrush") : Res("TextBrush"), 18));
        if (l.BaseType is { Length: > 0 }) t.Children.Add(T(l.BaseType, Res("DimTextBrush"), 12));
        top.Children.Add(t);
        body.Children.Add(top);

        var units = new List<string>();
        foreach (var (u, label) in new[] { ("divine", "Divine"), ("exalted", "Exalted"), ("chaos", "Chaos") })
            if (_svc.In(l, u) is { } v) units.Add($"{(v >= 100 ? v.ToString("#,##0", CultureInfo.InvariantCulture) : v.ToString("0.####", CultureInfo.InvariantCulture))} {label}");
        var unitsText = Price(string.Join("   =   ", units), 16); unitsText.Margin = new Thickness(0, 8, 0, 4);
        body.Children.Add(unitsText);

        var chart = new Grid { Margin = new Thickness(0, 4, 0, 0) };        // the history line takes all the width the figures beside it leave
        chart.ColumnDefinitions.Add(new ColumnDefinition());
        chart.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        chart.Children.Add(Spark(l.Spark, double.NaN, 80, ChangeBrush(l.Change7d)));
        var stats = new StackPanel { Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(stats, 1);
        stats.Children.Add(T($"7-day change: {Pct(l.Change7d)}", ChangeBrush(l.Change7d)));
        var known = l.Spark.Where(x => x is not null).Select(x => x!.Value).ToList();
        if (known.Count > 1) stats.Children.Add(T($"{known.Count} samples in window", Res("DimTextBrush"), 12));
        stats.Children.Add(T(l.Kind == CategoryKind.Exchange ? $"≈ {EconomyService.UnitsTraded(l):#,##0} units traded" : $"{l.Listings:N0} listings behind this price", Res("DimTextBrush"), 12));
        chart.Children.Add(stats);
        body.Children.Add(chart);
        var note = T("Thin markets are noisy. Check the trade site before you buy or sell.", Res("DimTextBrush"), 11); note.Margin = new Thickness(0, 8, 0, 0);
        body.Children.Add(note);
        return Card("PRICE HISTORY", body, new Thickness(0, 4, 0, 8));
    }
}
