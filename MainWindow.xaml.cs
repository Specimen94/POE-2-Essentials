using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using PoE2Modpack.Economy;
using PoE2Modpack.Hosting;
using PoE2Modpack.Services;
using PoE2Modpack.Updater;
using PoE2Modpack.Views;

namespace PoE2Modpack;

public partial class MainWindow : Window
{
    private sealed record TabDef(string Key, string Title, string Mono, Func<UIElement> Create, bool Bottom = false);

    private readonly Settings _settings = Settings.Load();
    private readonly AppServices _app;
    private readonly List<TabDef> _tabs;
    private readonly Dictionary<string, UIElement> _views = new();
    private readonly Dictionary<string, Button> _navButtons = new();
    private readonly Dictionary<string, TextBlock> _navMono = new();
    private readonly IReadOnlyDictionary<string, ToolManifest> _manifests;
    private PobView? _pob;
    private string _current = "";
    private bool _collapsed;
    private bool _pinned;
    private bool _summoned;
    private RegexView? _regex;
    private TrayIcon? _tray;
    private bool _exiting;                              // true only when the user really wants to quit (tray menu, or Windows shutting down)
    private WindowState _lastState = WindowState.Normal;   // what to come back to after being minimised into the tray

    public MainWindow()
    {
        InitializeComponent();

        _manifests = ToolManifest.LoadAll(Path.Combine(AppContext.BaseDirectory, "tools")).ToDictionary(m => m.Id);

        var ninja = new NinjaClient(_settings.ContactEmail, AppPaths.Ninja)
        {
            BaseUrl = WebPolicy.NormalizeProxyBase(_settings.NinjaBaseUrl) ?? "https://poe.ninja"
        };
        var economy = new EconomyService(ninja) { League = _settings.EconomyLeague };
        _app = new AppServices
        {
            Settings = _settings, Economy = economy,
            Hotkeys = new HotkeyManager(_settings.GameWindowTitle),
            Updates = new UpdateService(_settings, new SafeDownloader(SafeDownloader.CreateClient(AppInfo.UserAgent))),
            PriceCheck = new PriceCheckController(_settings, economy)
        };
        TradeRouter.Handler = url => Dispatcher.BeginInvoke(new Action(() => OpenTrade(url)));
        _app.InstallUpdate = InstallUpdateAsync;
        StartTradeExpiry();
        _app.Summon = Summon;
        _app.Restart = RestartApp;
        _app.QuitAll = QuitAllCopies;
        _app.Exit = ExitForReal;
        _app.Updates.Completed += r => Dispatcher.BeginInvoke(new Action(() => OnUpdatesCompleted(r)));
        _app.SetPinned = SetPinned;
        _app.IsPinned = () => _pinned;
        _app.SetTrayEnabled = SetTrayEnabled;
        Application.Current.SessionEnding += (_, _) => _exiting = true;

        _tabs = new List<TabDef>
        {
            new("economy", "Economy", "EC", () => new EconomyView(_settings, economy)),
            new("poe2db", "PoE2DB", "DB", () => Web("poe2db")),
            new("regex", "PoE 2 Regex", ".*", () => _regex = new RegexView()),
            new("pob", "Path of Building", "PB", () => _pob = new PobView(_settings)),
            new("ninja", "poe.ninja", "NJ", () => Web("poeninja")),
            new("price", "Price Check", "PC", () => new PriceCheckTab(_app)),
            new("trade", "Trade", "TR", () => Trade()),
            new("filterblade", "FilterBlade", "FB", () => Web("filterblade")),
            new("settings", "Settings", "⚙", () => new SettingsView(_app), Bottom: true),
        };

        _collapsed = _settings.SidebarCollapsed;
        RestoreWindow();
        BuildSidebar();
        SetPinned(_settings.AlwaysOnTop);
        _app.InstallHotkeys();

        Select(_tabs.Any(t => t.Key == _settings.LastTab) ? _settings.LastTab : "economy");
        Loaded += async (_, _) => await _app.PriceCheck.WarmEconomyAsync();
        if (_settings.RunInTray) EnsureTray();
        _ = RunUpdatesLaterAsync();
    }

    private void TouchTrade() { _settings.TradeLastSeenUtc = DateTime.UtcNow; _settings.Save(); }

    private System.Windows.Threading.DispatcherTimer? _tradeExpiry;

    /// <summary>Every half hour: while the Trade tab is the one in front it stays "visited"; if it has been out of sight for 48 hours
    /// all its pages are closed (and a copy that was never opened this run drops its saved pages).</summary>
    private void StartTradeExpiry()
    {
        void Check()
        {
            if (_current == "trade") { TouchTrade(); return; }
            if (!TradeRouter.IsStale(_settings.TradeLastSeenUtc, DateTime.UtcNow)) return;
            if (_views.TryGetValue("trade", out var v) && v is TradeBrowserView tb) tb.CloseAll();
            _settings.TradeTabs = new(); _settings.TradeTabIndex = 0; _settings.TradeLastSeenUtc = DateTime.UtcNow; _settings.Save();
        }
        _tradeExpiry = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        _tradeExpiry.Tick += (_, _) => Check();
        _tradeExpiry.Start();
        Check();
    }

    private UIElement Trade() =>
        _manifests.TryGetValue("trade", out var m) ? new TradeBrowserView(m, _settings)
        : new TextBlock { Text = "Missing tool manifest: tools/trade.json", Foreground = (Brush)FindResource("BadBrush"), Margin = new Thickness(16) };

    /// <summary>Brings the app forward, switches to the Trade tab and opens the address in a new tab there.</summary>
    private void OpenTrade(string url)
    {
        BringToCurrentContext(useCursor: false);
        Select("trade");
        (_views.TryGetValue("trade", out var v) ? v as TradeBrowserView : null)?.Open(url);
    }

    private UIElement Web(string id) =>
        _manifests.TryGetValue(id, out var m) ? new WebToolView(m)
        : new TextBlock { Text = $"Missing tool manifest: tools/{id}.json", Foreground = (Brush)FindResource("BadBrush"), Margin = new Thickness(16) };

    // ---- sidebar -------------------------------------------------------------------------------
    private void BuildSidebar()
    {
        SidebarHeader.Children.Clear(); NavHost.Children.Clear(); BottomNav.Children.Clear(); _navButtons.Clear(); _navMono.Clear();

        var logo = new Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/logo-64.png")), Width = 30, Height = 30 };
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        var toggle = new Button { Content = _collapsed ? "»" : "«", ToolTip = _collapsed ? "Expand the sidebar" : "Shrink the sidebar to small boxes", Padding = new Thickness(8, 2, 8, 2), Width = _collapsed ? double.NaN : 30 };
        toggle.Click += (_, _) => { _collapsed = !_collapsed; _settings.SidebarCollapsed = _collapsed; _settings.Save(); BuildSidebar(); };

        if (_collapsed)
        {
            logo.HorizontalAlignment = HorizontalAlignment.Center; logo.Margin = new Thickness(0, 0, 0, 6);
            SidebarHeader.Children.Add(logo); SidebarHeader.Children.Add(toggle);
        }
        else
        {
            var row = new DockPanel();
            DockPanel.SetDock(toggle, Dock.Right);
            row.Children.Add(toggle); row.Children.Add(logo);
            row.Children.Add(new TextBlock { Text = "PoE 2 Essentials", Foreground = (Brush)FindResource("RareBrush"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            SidebarHeader.Children.Add(row);
        }

        foreach (var t in _tabs) (t.Bottom ? BottomNav : NavHost).Children.Add(MakeNav(t));
        SidebarColumn.Width = new GridLength(_collapsed ? 62 : 210);
        Highlight();
    }

    private Button MakeNav(TabDef t)
    {
        var mono = new TextBlock { Text = t.Mono, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
        var box = new Border { Width = 32, Height = 28, BorderBrush = (Brush)FindResource("LineBrush"), BorderThickness = new Thickness(1), Child = mono, Background = (Brush)FindResource("BgBrush") };
        var content = new DockPanel();
        content.Children.Add(box);
        if (!_collapsed) content.Children.Add(new TextBlock { Text = t.Title, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });

        var b = new Button
        {
            Content = content, Tag = t.Key, Margin = new Thickness(6, 3, 6, 3), Padding = new Thickness(_collapsed ? 4 : 8, 5, 8, 5),
            HorizontalContentAlignment = _collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Left, ToolTip = t.Title
        };
        b.Click += (_, _) => Select(t.Key);
        _navButtons[t.Key] = b; _navMono[t.Key] = mono;
        return b;
    }

    private void Highlight()
    {
        foreach (var (key, b) in _navButtons)
        {
            bool on = key == _current;
            b.Background = on ? new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)) : (Brush)FindResource("PanelBrush");
            b.BorderBrush = on ? Brushes.White : (Brush)FindResource("LineBrush");
            _navMono[key].Foreground = on ? (Brush)FindResource("RareBrush") : (Brush)FindResource("DimTextBrush");
        }
    }

    // ---- tabs (created the first time they are opened) ----------------------------------------
    private void Select(string key)
    {
        var def = _tabs.First(t => t.Key == key);
        if (!_views.TryGetValue(key, out var view))
        {
            view = def.Create();
            view.Visibility = Visibility.Collapsed;
            ContentHost.Children.Add(view);
            _views[key] = view;
        }
        foreach (var (k, v) in _views) v.Visibility = k == key ? Visibility.Visible : Visibility.Collapsed;
        if (_current == "pob" && key != "pob") _pob?.PrepareHide();   // queue the hide for Path of Building before the tab goes away
        if (_current == "trade" || key == "trade") TouchTrade();     // entering or leaving the Trade tab counts as a visit
        _current = key; _settings.LastTab = key;
        StatusText.Text = def.Title;
        Highlight();
        if (key == "pob") _pob?.OnActivated();
    }

    // ---- title bar buttons -------------------------------------------------------------------
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();   // with the tray enabled, Window_Closing turns this into "hide to tray"
    private void Pin_Click(object sender, RoutedEventArgs e) => SetPinned(!_pinned);

    private void SetPinned(bool pinned)
    {
        _pinned = pinned;
        Topmost = _pinned || _summoned;
        PinIcon.Fill = _pinned ? (Brush)FindResource("RareBrush") : Brushes.Transparent;
        PinIcon.Stroke = _pinned ? (Brush)FindResource("RareBrush") : new SolidColorBrush(Color.FromRgb(0xB4, 0xB4, 0xB4));
        PinButton.ToolTip = _pinned ? "Pinned on top. Click to unpin" : "Keep on top of other windows";
        _settings.AlwaysOnTop = _pinned; _settings.Save();
        _app?.RaisePinnedChanged(_pinned);
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Minimized) _lastState = WindowState;
        else if (_tray is not null && _settings.RunInTray && !_exiting) Dispatcher.BeginInvoke(new Action(HideToTray));   // minimise = out of the taskbar, into the tray
        bool max = WindowState == WindowState.Maximized;
        // A window without the standard frame overshoots the screen when maximised, so pull it back in.
        RootBorder.Margin = max ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        MaxIcon.Data = Geometry.Parse(max ? "M2,0 H10 V8 M0,2 H8 V10 H0 Z" : "M0,0 H10 V10 H0 Z");
        MaxButton.ToolTip = max ? "Restore" : "Maximise";
    }

    // ---- show / hide hotkey ------------------------------------------------------------------
    /// <summary>First press: bring the app to wherever the user is (this desktop, this monitor), above a borderless-fullscreen game.
    /// Second press: minimise it (into the tray when the tray is enabled).</summary>
    private void Summon()
    {
        if (IsVisible && (IsActive || _pob?.IsForeground == true) && WindowState != WindowState.Minimized) { WindowState = WindowState.Minimized; return; }
        BringToCurrentContext(useCursor: false);
    }

    /// <summary>Shows the window on the virtual desktop the user is on and on the monitor they are using, then puts it in front.
    /// The monitor is taken from the window that is in front (the game) or, for a tray click, from the mouse cursor.</summary>
    private void BringToCurrentContext(bool useCursor)
    {
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        var front = NativeMethods.GetForegroundWindow();
        if (front == hwnd) front = IntPtr.Zero;

        // Move to the current desktop before showing: showing a window that lives on another desktop would switch to that desktop.
        bool onDesktop = WindowPlacement.MoveToCurrentDesktop(hwnd, front);
        if (!IsVisible) Show();
        if (!onDesktop) WindowPlacement.MoveToCurrentDesktop(hwnd, front);

        if (WindowState == WindowState.Minimized) WindowState = _lastState == WindowState.Minimized ? WindowState.Normal : _lastState;

        var monitor = WindowPlacement.TargetMonitor(hwnd, front, useCursor);
        if (monitor != IntPtr.Zero)
        {
            bool wasMax = WindowState == WindowState.Maximized;
            if (wasMax) WindowState = WindowState.Normal;
            WindowPlacement.MoveToMonitor(hwnd, monitor);
            if (wasMax) WindowState = WindowState.Maximized;
        }

        _summoned = true; Topmost = true;
        Activate();
        NativeMethods.ForceForeground(hwnd);
    }

    /// <summary>Starts a fresh copy (which waits for this one to finish exiting), then really exits, including Path of Building.</summary>
    private void RestartApp()
    {
        if (!AppLifecycle.StartReplacement()) { AppLog.Write("lifecycle", "restart cancelled: the new copy could not be started"); return; }
        ExitForReal();
    }

    /// <summary>Ends every other running copy of this app, then exits this one.</summary>
    private async void QuitAllCopies()
    {
        try { await Task.Run(AppLifecycle.CloseOtherInstances); }
        catch (Exception ex) { AppLog.Write("lifecycle", "closing the other copies failed: " + ex.Message); }
        ExitForReal();
    }

    private void ExitForReal()
    {
        if (_current == "trade") TouchTrade();
        _exiting = true;
        Close();
        Application.Current.Shutdown();
    }

    // ---- automatic updates ----------------------------------------------------------------
    /// <summary>A while after start-up (so it never slows the start), check for updates if a day has passed since the last check.</summary>
    private async Task RunUpdatesLaterAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30));
            if (_app.Updates.Due) await _app.Updates.RunAsync();
        }
        catch (Exception ex) { AppLog.Write("update", "background check failed: " + ex.Message); }
    }

    private void OnUpdatesCompleted(UpdateReport r)
    {
        if (r.GameDataUpdated) _regex?.ReloadData();
        // one button in the title bar: click it to update
        UpdateButton.Visibility = r.AppUpdate is null ? Visibility.Collapsed : Visibility.Visible;
        if (r.AppUpdate is { } u) UpdateButton.Content = $"Update to {u.Tag}";
    }

    private async void Update_Click(object sender, RoutedEventArgs e) => await InstallUpdateAsync();

    private bool _installing;

    /// <summary>The whole update in one go: ask, download, check the checksum, then close this app and let the installer replace the
    /// files and start the new version. Settings and data are kept. Without a verified installer, the release page is opened instead.</summary>
    private async Task InstallUpdateAsync()
    {
        if (_installing || _app.Updates.Last?.AppUpdate is not { } u) return;
        if (u.Installer?.Sha256 is null)
        {
            if (WebPolicy.IsSafeExternalUrl(u.PageUrl, out var page)) try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true }); } catch { }
            return;
        }
        if (MessageBox.Show(this, $"Install version {u.Tag} now?\n\nThe update is downloaded and checked against its published checksum. Then this app closes, updates and starts again. Your settings are kept.",
                            "Update", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _installing = true; UpdateButton.IsEnabled = false;
        try
        {
            var progress = new Progress<DownloadProgress>(p => StatusText.Text = p.Total > 0 ? $"Downloading {u.Tag}… {100.0 * p.Done / p.Total:F0}%" : "Downloading the update…");
            var path = await _app.Updates.DownloadInstallerAsync(u, progress, CancellationToken.None);
            var start = UpdateService.CreateInstallerStart(path);
            if (start is null) { StatusText.Text = "The downloaded installer was not in the expected place."; return; }
            StatusText.Text = "Starting the installer…";
            System.Diagnostics.Process.Start(start);
            _app.Exit();
        }
        catch (Exception ex)
        {
            StatusText.Text = "The update could not be installed: " + ex.Message;
            AppLog.Write("update", "install failed: " + ex.Message);
        }
        finally { _installing = false; UpdateButton.IsEnabled = true; }
    }

    // ---- system tray -------------------------------------------------------------------------
    private void EnsureTray()
    {
        if (_tray is not null) return;
        try
        {
            _tray = new TrayIcon("PoE 2 Essentials");
            // The tray raises these from inside its own window procedure, so act on them a moment later, not inside it.
            _tray.Open += () => Dispatcher.BeginInvoke(new Action(() => BringToCurrentContext(useCursor: true)));
            _tray.ExitRequested += () => Dispatcher.BeginInvoke(new Action(() => { _exiting = true; Close(); }));
        }
        catch (Exception ex) { AppLog.Write("tray", "tray icon unavailable: " + ex.Message); _tray = null; }
    }

    private void SetTrayEnabled(bool on)
    {
        _settings.RunInTray = on; _settings.Save();
        if (on) EnsureTray();
        else { _tray?.Dispose(); _tray = null; }
    }

    private void HideToTray()
    {
        if (!IsVisible) return;
        SaveBounds();
        if (_current == "pob") _pob?.PrepareHide();
        Hide();
    }

    /// <summary>When the user clicks back into the game, stop forcing the window on top (unless it is pinned).</summary>
    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (!_summoned) return;
        _summoned = false;
        Topmost = _pinned;
    }

    // ---- remember size and position ----------------------------------------------------------
    private void RestoreWindow()
    {
        var vw = SystemParameters.VirtualScreenWidth; var vh = SystemParameters.VirtualScreenHeight;
        Width = Math.Clamp(_settings.MainWidth, MinWidth, vw); Height = Math.Clamp(_settings.MainHeight, MinHeight, vh);
        if (_settings.MainLeft is { } l && _settings.MainTop is { } t
            && l > SystemParameters.VirtualScreenLeft - 50 && t > SystemParameters.VirtualScreenTop - 50
            && l < SystemParameters.VirtualScreenLeft + vw - 100 && t < SystemParameters.VirtualScreenTop + vh - 100)
        { WindowStartupLocation = WindowStartupLocation.Manual; Left = l; Top = t; }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (_settings.MainMaximized) WindowState = WindowState.Maximized;
    }

    private void SaveBounds()
    {
        var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        _settings.MainLeft = b.Left; _settings.MainTop = b.Top; _settings.MainWidth = b.Width; _settings.MainHeight = b.Height;
        _settings.MainMaximized = WindowState == WindowState.Maximized || (WindowState == WindowState.Minimized && _lastState == WindowState.Maximized);
        _settings.Save();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // With the tray enabled, closing only hides the window; "Exit" in the tray menu really quits.
        if (_tray is not null && _settings.RunInTray && !_exiting) { e.Cancel = true; HideToTray(); return; }

        SaveBounds();
        _tray?.Dispose(); _tray = null;
        _app.Hotkeys.Dispose();
        _app.PriceCheck.Shutdown();
        _pob?.Shutdown();
    }
}
