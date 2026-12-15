using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PoE2Modpack.Services;
using PoE2Modpack.Updater;

namespace PoE2Modpack.Views;

/// <summary>The Trade tab: the official trade site in browser-style tabs. Every page is a <see cref="WebToolView"/> (own back/forward/reload
/// and address box), and all of them share the app's one browser profile, so a pathofexile.com sign-in is kept for every tab.
/// Open pages are remembered between runs. Only trade pages of pathofexile.com load here; other addresses go to the user's browser.</summary>
public sealed class TradeBrowserView : Grid
{
    private sealed class TabPage
    {
        public required WebToolView View { get; init; }
        public required Border Tab { get; init; }
        public required TextBlock Title { get; init; }
    }

    private readonly ToolManifest _tool;
    private readonly Settings _settings;
    private readonly List<TabPage> _pages = new();
    private readonly StackPanel _strip = new() { Orientation = Orientation.Horizontal };
    private readonly Grid _host = new();
    private TabPage? _current;

    private static Brush Res(string k) => (Brush)Application.Current.FindResource(k);

    public TradeBrowserView(ToolManifest tool, Settings settings)
    {
        _tool = tool; _settings = settings;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());

        var add = new Button { Content = "+", ToolTip = "New trade search tab", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(4, 3, 4, 3), FontSize = 15 };
        add.Click += (_, _) => OpenTab(TradeRouter.HomeUrl);
        var bar = new DockPanel { Background = Res("BgBrush") };
        DockPanel.SetDock(add, Dock.Right); bar.Children.Add(add);
        bar.Children.Add(new ScrollViewer { Content = _strip, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Children.Add(bar);
        SetRow(_host, 1); Children.Add(_host);

        // Not visited for 48 hours: start over with one fresh page instead of restoring old searches.
        if (TradeRouter.IsStale(settings.TradeLastSeenUtc, DateTime.UtcNow)) { AppLog.Write("trade", "not opened for 48 hours; saved trade pages dropped"); settings.TradeTabs = new(); settings.TradeTabIndex = 0; }
        settings.TradeLastSeenUtc = DateTime.UtcNow;
        var saved = TradeRouter.CleanTabs(settings.TradeTabs);
        if (saved.Count == 0) saved.Add(TradeRouter.HomeUrl);
        foreach (var url in saved) AddPage(url);
        Show(_pages[Math.Clamp(settings.TradeTabIndex, 0, _pages.Count - 1)]);
    }

    /// <summary>Opens a trade page in a new tab and shows it. Addresses that are not trade pages are ignored.</summary>
    public void Open(string url) { if (TradeRouter.IsTradeUrl(url, out var u)) OpenTab(u.AbsoluteUri); }

    private void OpenTab(string url)
    {
        if (_pages.Count >= TradeRouter.MaxTabs) { Show(_pages[^1]); _pages[^1].View.Navigate(url); return; }
        Show(AddPage(url));
        Persist();
    }

    private TabPage AddPage(string url)
    {
        var view = new WebToolView(_tool, url, tabbed: true) { Visibility = Visibility.Collapsed };
        var title = new TextBlock { Text = "Trade", MaxWidth = 170, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var close = new Button { Content = "✕", FontSize = 10, Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(6, 0, 0, 0), BorderThickness = new Thickness(0), Background = Brushes.Transparent, ToolTip = "Close this tab" };
        var inner = new DockPanel();
        DockPanel.SetDock(close, Dock.Right); inner.Children.Add(close); inner.Children.Add(title);
        var tab = new Border { Child = inner, Padding = new Thickness(10, 5, 6, 5), Margin = new Thickness(0, 3, 2, 0), BorderThickness = new Thickness(1, 1, 1, 0), BorderBrush = Res("LineBrush"), Cursor = Cursors.Hand };
        var page = new TabPage { View = view, Tab = tab, Title = title };

        tab.MouseLeftButtonDown += (_, _) => Show(page);
        tab.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) CloseTab(page); };
        close.Click += (_, e) => { e.Handled = true; CloseTab(page); };
        view.NewTabRequested += u => OpenTab(u);
        view.TitleChanged += t =>
        {
            t = t.Replace(" - Path of Exile 2", "").Replace(" - Path of Exile", "").Trim();
            title.Text = t.Length == 0 ? "Trade" : t; title.ToolTip = t;
            Persist();
        };

        _pages.Add(page);
        _strip.Children.Add(tab);
        _host.Children.Add(view);
        return page;
    }

    private void Show(TabPage page)
    {
        _current = page;
        foreach (var p in _pages)
        {
            bool on = p == page;
            p.View.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            p.Tab.Background = on ? Res("PanelHoverBrush") : Res("PanelBrush");
            p.Title.Foreground = on ? Res("RareBrush") : Res("DimTextBrush");
        }
        Persist();
    }

    private void CloseTab(TabPage page)
    {
        int index = _pages.IndexOf(page);
        if (index < 0) return;
        _pages.RemoveAt(index);
        _strip.Children.Remove(page.Tab); _host.Children.Remove(page.View);
        page.View.Shutdown();
        if (_pages.Count == 0) { Show(AddPage(TradeRouter.HomeUrl)); return; }
        if (_current == page) Show(_pages[Math.Min(index, _pages.Count - 1)]); else Persist();
    }

    /// <summary>Closes every page and leaves one fresh trade page. Used when the tab has not been visited for 48 hours.</summary>
    public void CloseAll()
    {
        foreach (var p in _pages.ToList()) { _strip.Children.Remove(p.Tab); _host.Children.Remove(p.View); p.View.Shutdown(); }
        _pages.Clear(); _current = null;
        Show(AddPage(TradeRouter.HomeUrl));
        AppLog.Write("trade", "not opened for 48 hours; all trade pages closed");
    }

    private void Persist()
    {
        _settings.TradeTabs = TradeRouter.CleanTabs(_pages.Select(p => p.View.CurrentUrl));
        _settings.TradeTabIndex = Math.Max(0, _current is null ? 0 : _pages.IndexOf(_current));
        _settings.Save();
    }
}
