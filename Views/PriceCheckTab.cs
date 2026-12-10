using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PoE2Modpack.Services;

namespace PoE2Modpack.Views;

/// <summary>The Price Check tab: how it works, whether the game is detected, and a box to test with pasted item text.
/// Hotkey, league and trade options live in Settings.</summary>
public sealed class PriceCheckTab : ScrollViewer
{
    private readonly AppServices _app;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _game = new() { Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBox _paste = new() { AcceptsReturn = true, MinHeight = 180, TextWrapping = TextWrapping.NoWrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Consolas") };

    private static Brush Res(string k) => (Brush)Application.Current.FindResource(k);

    public PriceCheckTab(AppServices app)
    {
        _app = app;
        _app.PriceCheck.Status += OnStatus;
        _app.Hotkeys.GameActiveChanged += a => _game.Text = GameText(a);
        Unloaded += (_, _) => { };

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock { Text = "Price Check", FontSize = 20, Foreground = Res("RareBrush") });
        root.Children.Add(new TextBlock
        {
            Text = "Hover an item in game and press the hotkey. The overlay shows filters, the cheapest listings, and an estimate. Change the hotkey, league and trade options in Settings.",
            TextWrapping = TextWrapping.Wrap, Foreground = Res("DimTextBrush"), Margin = new Thickness(0, 4, 0, 12)
        });

        var hk = _app.Settings.PriceCheckHotkey;
        root.Children.Add(PobText.Block($"Hotkey: {(string.IsNullOrEmpty(hk) ? "not set" : hk)}   ·   League: {_app.Settings.League}", Res("TextBrush")));
        _game.Foreground = Res("DimTextBrush"); _game.Text = GameText(_app.Hotkeys.GameActive);
        root.Children.Add(_game);

        root.Children.Add(new TextBlock { Text = "TEST WITH PASTED ITEM TEXT", Foreground = Res("DimTextBrush"), FontWeight = FontWeights.Bold, Margin = new Thickness(0, 18, 0, 4) });
        root.Children.Add(new TextBlock { Text = "In game, hover an item and press Ctrl+Alt+C, then paste here. This works without the game running.", Foreground = Res("DimTextBrush"), Margin = new Thickness(0, 0, 0, 4) });
        root.Children.Add(_paste);
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var fromClip = new Button { Content = "Paste from clipboard", Margin = new Thickness(0, 0, 6, 0) };
        fromClip.Click += (_, _) => { try { _paste.Text = Clipboard.GetText(); } catch { OnStatus("Could not read the clipboard.", true); } };
        var check = new Button { Content = "Check item" };
        check.Click += async (_, _) => await _app.PriceCheck.CheckTextAsync(_paste.Text, nearCursor: false);
        btns.Children.Add(fromClip); btns.Children.Add(check);
        root.Children.Add(btns);
        root.Children.Add(_status);

        root.Children.Add(new TextBlock
        {
            Text = "Supported: equipment, tablets, waystones, gems and currency. Overlays only work over windowed or borderless fullscreen. " +
                   "The app sends one Ctrl+Alt+C per hotkey press, reads no game memory, and automates nothing. Stat data: Exiled Exchange 2 (MIT).",
            TextWrapping = TextWrapping.Wrap, Foreground = Res("DimTextBrush"), FontSize = 11, Margin = new Thickness(0, 16, 0, 0)
        });
        root.Children.Add(new TextBlock { Text = "This product isn't affiliated with or endorsed by Grinding Gear Games in any way.", Foreground = Res("DimTextBrush"), FontSize = 11, Margin = new Thickness(0, 6, 0, 0) });
        Content = root;
    }

    private static string GameText(bool active) => active
        ? "Game window detected: the hotkey is active."
        : "Game window not in focus: the hotkey is inactive (so it won't interfere with other apps).";

    private void OnStatus(string message, bool error)
    {
        Dispatcher.Invoke(() => { _status.Foreground = error ? Res("BadBrush") : Res("DimTextBrush"); _status.Text = message; });
    }
}
