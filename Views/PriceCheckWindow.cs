using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using PoE2Modpack.Economy;
using PoE2Modpack.PriceCheck;
using PoE2Modpack.Services;

namespace PoE2Modpack.Views;

/// <summary>Always-on-top overlay that shows the price check next to the cursor without taking focus from the game.
/// It can be resized like any window, and the size is remembered.</summary>
public sealed class PriceCheckWindow : Window
{
    private readonly PriceCheckPanel _panel;
    private readonly Settings _settings;
    private readonly TextBlock _title = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _closing;
    private readonly List<ParsedItem> _history = new();   // the last items checked, newest last
    private int _at = -1;
    private readonly Button _prev = new() { Content = "◀", ToolTip = "Previous item checked", Padding = new Thickness(8, 2, 8, 2), BorderThickness = new Thickness(0), IsEnabled = false };
    private readonly Button _next = new() { Content = "▶", ToolTip = "Next item checked", Padding = new Thickness(8, 2, 8, 2), BorderThickness = new Thickness(0), IsEnabled = false };

    public PriceCheckWindow(TradeClient client, CurrencyRates rates, StatDatabase stats, EconomyService? economy, PriceCache cache, Settings settings)
    {
        _settings = settings;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize; Topmost = true; ShowInTaskbar = false; ShowActivated = false;
        MinWidth = 420; MinHeight = 300;
        var wa = SystemParameters.WorkArea;
        Width = Math.Clamp(settings.PriceWindowWidth, MinWidth, wa.Width);
        Height = Math.Clamp(settings.PriceWindowHeight, MinHeight, wa.Height);
        // A see-through window needs AllowsTransparency, which can only be set before the window is first shown.
        AllowsTransparency = settings.PriceWindowTransparent;
        Background = settings.PriceWindowTransparent ? Dim("BgBrush", 0xC8) : (Brush)Application.Current.FindResource("BgBrush");
        BorderBrush = (Brush)Application.Current.FindResource("LineBrush"); BorderThickness = new Thickness(1);
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 28, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0) });

        _panel = new PriceCheckPanel(client, rates, stats, economy, cache);
        _panel.TradeOpened += () => Hide();   // the search is now open in the Trade tab; get out of its way
        var close = new Button { Content = "✕", Padding = new Thickness(10, 2, 10, 2), BorderThickness = new Thickness(0) };
        WindowChrome.SetIsHitTestVisibleInChrome(close, true);
        close.Click += (_, _) => Hide();
        var bar = new DockPanel { Background = settings.PriceWindowTransparent ? Dim("PanelBrush", 0xD8) : (Brush)Application.Current.FindResource("PanelBrush"), Height = 28 };
        DockPanel.SetDock(close, Dock.Right); bar.Children.Add(close);
        // Right-docked items stack leftwards in the order added: close, then next, then previous reads ◀ ▶ ✕ from the left.
        foreach (var b in new[] { _next, _prev }) { WindowChrome.SetIsHitTestVisibleInChrome(b, true); DockPanel.SetDock(b, Dock.Right); bar.Children.Add(b); }
        _prev.Click += async (_, _) => await GoAsync(-1);
        _next.Click += async (_, _) => await GoAsync(1);
        bar.Children.Add(_title);

        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top); root.Children.Add(bar);
        root.Children.Add(new ScrollViewer { Content = _panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;

        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Hide(); };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); _settings.PriceWindowWidth = ActualWidth; _settings.PriceWindowHeight = ActualHeight; _settings.Save(); };
        SizeChanged += (_, _) => { if (IsVisible && WindowState == WindowState.Normal) { _saveTimer.Stop(); _saveTimer.Start(); } };
    }

    private static Brush Dim(string key, byte alpha)
    {
        var c = ((SolidColorBrush)Application.Current.FindResource(key)).Color;
        var b = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B)); b.Freeze(); return b;
    }

    public async Task ShowItemAsync(ParsedItem item, string league, bool nearCursor)
    {
        _title.Text = $"Price check · {league}";
        if (nearCursor && GameInput.GetCursorPos(out var p) && Application.Current.MainWindow is { } main)
        {
            var dpi = VisualTreeHelper.GetDpi(main);
            double x = p.X / dpi.DpiScaleX, y = p.Y / dpi.DpiScaleY;
            var wa = SystemParameters.WorkArea;
            Left = Math.Clamp(x - Width / 2, wa.Left, Math.Max(wa.Left, wa.Right - Width));
            Top = Math.Clamp(y - 40, wa.Top, Math.Max(wa.Top, wa.Bottom - Height));
        }
        else if (!IsVisible) WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (!IsVisible) Show();
        _history.Add(item); if (_history.Count > 10) _history.RemoveAt(0);
        _at = _history.Count - 1; UpdateNav();
        await _panel.ShowAsync(item);
    }

    private void UpdateNav() { _prev.IsEnabled = _at > 0; _next.IsEnabled = _at >= 0 && _at < _history.Count - 1; }

    /// <summary>Steps through the recent checks without searching the game again (filters go back to their defaults).</summary>
    private async Task GoAsync(int step)
    {
        int to = _at + step;
        if (to < 0 || to >= _history.Count) return;
        _at = to; UpdateNav();
        await _panel.ShowAsync(_history[to]);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_closing) { e.Cancel = true; Hide(); return; }   // closing the overlay only hides it, the size and state are kept
        base.OnClosing(e);
    }

    public void Shutdown() { _closing = true; Close(); }
}
