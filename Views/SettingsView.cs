using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PoE2Modpack.Economy;
using PoE2Modpack.Services;
using PoE2Modpack.Updater;

namespace PoE2Modpack.Views;

/// <summary>Settings: hotkeys (click a box and press the keys), window behaviour, price-check options and data folders.
/// Every change is saved immediately.</summary>
public sealed class SettingsView : ScrollViewer
{
    private readonly AppServices _app;
    private Settings S => _app.Settings;

    private static Brush Res(string k) => (Brush)Application.Current.FindResource(k);

    public SettingsView(AppServices app)
    {
        _app = app;
        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock { Text = "Settings", FontSize = 22, Foreground = Res("RareBrush"), Margin = new Thickness(0, 0, 0, 8) });
        root.Children.Add(HotkeysCard());
        root.Children.Add(WindowCard());
        root.Children.Add(PriceCheckCard());
        root.Children.Add(UpdatesCard());
        root.Children.Add(DataCard());
        root.Children.Add(AboutCard());
        Content = root;
    }

    private static Border Card(string title, params UIElement[] children)
    {
        var s = new StackPanel();
        s.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), Foreground = Res("DimTextBrush"), FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 8) });
        foreach (var c in children) s.Children.Add(c);
        return new Border { Child = s, Background = Res("PanelBrush"), BorderBrush = Res("LineBrush"), BorderThickness = new Thickness(1), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 10) };
    }

    private static TextBlock Note(string text) => new() { Text = text, Foreground = Res("DimTextBrush"), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };

    private static UIElement Row(string label, params UIElement[] controls)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        p.Children.Add(new TextBlock { Text = label, Width = 230, VerticalAlignment = VerticalAlignment.Center });
        foreach (var c in controls) p.Children.Add(c);
        return p;
    }

    // ---- hotkeys -------------------------------------------------------------------------------
    private UIElement HotkeysCard()
    {
        var error = new TextBlock { Foreground = Res("BadBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };

        UIElement HotkeyRow(string label, string current, string fallback, Func<string, string?> apply)
        {
            var box = new HotkeyBox(current);
            var last = current;
            box.ValueChanged += spec =>
            {
                var err = apply(spec);
                if (err is null) { last = spec; error.Visibility = Visibility.Collapsed; }
                else { box.Set(last, false); error.Text = err; error.Visibility = Visibility.Visible; }
            };
            var reset = new Button { Content = "Reset", Margin = new Thickness(8, 0, 0, 0) };
            reset.Click += (_, _) => box.Set(fallback, true);
            return Row(label, box, reset);
        }

        return Card("Hotkeys",
            HotkeyRow("Price check (while the game is focused)", S.PriceCheckHotkey, "Ctrl+D", _app.ApplyPriceHotkey),
            HotkeyRow("Show / hide this app (anywhere)", S.SummonHotkey, "Ctrl+Shift+E", _app.ApplySummonHotkey),
            HotkeyRow("Restart this app (anywhere)", S.RestartHotkey, "Ctrl+Alt+Shift+R", _app.ApplyRestartHotkey),
            HotkeyRow("Close every copy of this app (anywhere)", S.QuitAllHotkey, "Ctrl+Alt+Shift+Q", _app.ApplyQuitAllHotkey),
            error,
            Note("Click a box, then press the keys you want. Esc cancels, Backspace clears. The price-check hotkey is only active while the game window is in front, so it never steals the key from other programs. " +
                 "The show / hide hotkey brings this app above a borderless-fullscreen game; exclusive fullscreen can't be drawn over. " +
                 "Restart closes this app, including its Path of Building, and starts a fresh copy. Close every copy ends all running copies of this app, including ones hidden in the tray."));
    }

    // ---- window --------------------------------------------------------------------------------
    private UIElement WindowCard()
    {
        var pin = new CheckBox { Content = "Keep this app on top of other windows (the pin next to the minimise button)", IsChecked = _app.IsPinned(), Margin = new Thickness(0, 2, 0, 2) };
        bool updating = false;
        pin.Checked += (_, _) => { if (!updating) _app.SetPinned(true); };
        pin.Unchecked += (_, _) => { if (!updating) _app.SetPinned(false); };
        _app.PinnedChanged += p => { updating = true; pin.IsChecked = p; updating = false; };
        var tray = new CheckBox { Content = "Keep running in the system tray when closed or minimised", IsChecked = _app.Settings.RunInTray, Margin = new Thickness(0, 2, 0, 2) };
        tray.Checked += (_, _) => _app.SetTrayEnabled(true);
        tray.Unchecked += (_, _) => _app.SetTrayEnabled(false);
        var pobLabel = new TextBlock { Text = "Path of Building tab:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var pobMode = new ComboBox { ItemsSource = new[] { PobDocking.DockedName, PobDocking.EmbeddedName }, MinWidth = 160 };
        pobMode.SelectedIndex = PobDocking.ParseMode(_app.Settings.PobEmbeddingMode) == PobMode.Embedded ? 1 : 0;
        pobMode.SelectionChanged += (_, _) =>
        {
            var m = pobMode.SelectedIndex == 1 ? PobMode.Embedded : PobMode.Docked;
            if (PobDocking.ToSetting(m) == _app.Settings.PobEmbeddingMode) return;
            _app.Settings.PobEmbeddingMode = PobDocking.ToSetting(m); _app.Settings.Save();
            AppLog.Write("pob", $"embedding mode set to {PobDocking.Label(m)} (applies the next time the app starts)");
        };
        var pobRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 2) };
        pobRow.Children.Add(pobLabel); pobRow.Children.Add(pobMode);
        return Card("Window", pin, tray, pobRow,
            Note("Path of Building: \"Docked window\" keeps Path of Building in its own window (its own keyboard input) and places it exactly over the tab; a busy Path of Building cannot slow the app down. " +
                 "\"Embedded\" is the older method that makes its window part of this app. Takes effect after restarting the app (restart hotkey in the Hotkeys card). Both are logged under [pob] in app.log. "),
            Note("With the tray on, the close and minimise buttons hide the app instead of ending it. Open it again by clicking the tray icon or with the show / hide hotkey; " +
                 "it appears on the desktop and monitor you are using. Right-click the tray icon and choose Exit to quit. The window size, position and sidebar state are remembered automatically."));
    }

    // ---- price check ---------------------------------------------------------------------------
    private UIElement PriceCheckCard()
    {
        var league = new ComboBox { IsEditable = true, Text = S.League, MinWidth = 240, Margin = new Thickness(0, 0, 6, 0) };
        void SetLeague() { var l = league.Text.Trim(); if (l.Length == 0 || l == S.League) return; S.League = l; S.Save(); _app.PriceCheck.ApplySettings(); }
        league.LostFocus += (_, _) => SetLeague();
        league.SelectionChanged += (_, _) => { if (league.SelectedItem is string s) { league.Text = s; SetLeague(); } };
        var status = new TextBlock { Foreground = Res("DimTextBrush"), Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
        var load = new Button { Content = "Load leagues" };
        load.Click += async (_, _) =>
        {
            try
            {
                var ls = await _app.PriceCheck.Client.GetLeaguesAsync();
                league.ItemsSource = ls;
                status.Foreground = Res("DimTextBrush"); status.Text = $"{ls.Count} leagues loaded.";
            }
            catch (Exception ex) { status.Foreground = Res("BadBrush"); status.Text = ex.Message; }
        };

        var live = new CheckBox { Content = "Live trade-site lookups (listings and exchange offers)", IsChecked = S.LiveTradeLookups, Margin = new Thickness(0, 10, 0, 0) };
        live.Checked += (_, _) => { S.LiveTradeLookups = true; S.Save(); _app.PriceCheck.ApplySettings(); };
        live.Unchecked += (_, _) => { S.LiveTradeLookups = false; S.Save(); _app.PriceCheck.ApplySettings(); };

        var hours = new TextBox { Text = S.PriceCacheHours.ToString(CultureInfo.InvariantCulture), Width = 50, Margin = new Thickness(0, 0, 6, 0) };
        hours.TextChanged += (_, _) =>
        {
            if (int.TryParse(hours.Text.Trim(), out var h) && h is >= 1 and <= 48) { S.PriceCacheHours = h; S.Save(); _app.PriceCheck.ApplySettings(); }
        };
        var clear = new Button { Content = "Clear saved price results" };
        clear.Click += (_, _) => { _app.PriceCheck.Cache.Clear(); status.Foreground = Res("DimTextBrush"); status.Text = "Saved price results cleared."; };

        var transparent = new CheckBox { Content = "See-through price check window (applies after restarting the app)", IsChecked = S.PriceWindowTransparent };
        transparent.Checked += (_, _) => { S.PriceWindowTransparent = true; S.Save(); };
        transparent.Unchecked += (_, _) => { S.PriceWindowTransparent = false; S.Save(); };
        var contact = new TextBox { Text = S.ContactEmail, Width = 260 };
        contact.LostFocus += (_, _) => { S.ContactEmail = contact.Text.Trim(); S.Save(); };

        return Card("Price check",
            Row("Trade league", league, load),
            status,
            live,
            Note("Listings come from the pathofexile.com trade site's search endpoints. Those endpoints are not part of GGG's documented developer API, and GGG's developer terms say only documented resources are supported. " +
                 "Other price checkers use them and requests here are rate-limited and user-triggered, but this is your call: switch this off to use poe.ninja reference prices only."),
            Row("", transparent),
            Row("Reuse a result for (hours)", hours, new TextBlock { Text = "8 to 12 works well. Prices change, so older saved results are ignored.", Foreground = Res("DimTextBrush"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center }),
            Row("", clear),
            Row("Contact (optional)", contact),
            Note("The contact is sent in the User-Agent header so site operators can reach you if your copy ever misbehaves."));
    }

    // ---- data ----------------------------------------------------------------------------------
    private UIElement UpdatesCard()
    {
        var repo = new TextBox { Text = S.UpdateRepo, Width = 300, ToolTip = "The GitHub project that publishes releases of this app, written owner/name" };
        var status = new TextBlock { Foreground = Res("DimTextBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

        var checkApp = new CheckBox { Content = "Look for a new version of this app (it never installs one by itself)", IsChecked = S.CheckAppUpdates, Margin = new Thickness(0, 2, 0, 2) };
        checkApp.Checked += (_, _) => { S.CheckAppUpdates = true; S.Save(); }; checkApp.Unchecked += (_, _) => { S.CheckAppUpdates = false; S.Save(); };
        var autoData = new CheckBox { Content = "Update game data (Regex tab) and trade data (price check) automatically, at most once a day, only when the new data passes the checks", IsChecked = S.AutoUpdateData, Margin = new Thickness(0, 2, 0, 2) };
        autoData.Checked += (_, _) => { S.AutoUpdateData = true; S.Save(); }; autoData.Unchecked += (_, _) => { S.AutoUpdateData = false; S.Save(); };

        Button B(string text, Action act) { var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 0) }; b.Click += (_, _) => act(); return b; }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var check = B("Check now", () => { });
        var install = B("Download and install the update", () => { }); install.Visibility = Visibility.Collapsed;
        var page = B("Open the release page", () => { }); page.Visibility = Visibility.Collapsed;
        buttons.Children.Add(check); buttons.Children.Add(install); buttons.Children.Add(page);

        void Show(UpdateReport? r)
        {
            status.Text = r is null ? "Not checked yet." : $"Last checked {r.CheckedUtc.ToLocalTime():g}\n{r.App}\n{r.GameData}\n{r.TradeData}";
            install.Visibility = r?.AppUpdate?.Installer?.Sha256 is not null ? Visibility.Visible : Visibility.Collapsed;
            page.Visibility = r?.AppUpdate is not null ? Visibility.Visible : Visibility.Collapsed;
        }
        Show(_app.Updates.Last);
        _app.Updates.Completed += r => Dispatcher.BeginInvoke(new Action(() => Show(r)));

        repo.LostFocus += (_, _) =>
        {
            var t = repo.Text.Trim();
            if (t.Length == 0 || GitHubReleases.IsValidRepo(t)) { S.UpdateRepo = t; S.Save(); }
            else status.Text = "The GitHub project name must look like owner/name.";
        };
        check.Click += async (_, _) =>
        {
            check.IsEnabled = false; status.Text = "Checking…";
            try { Show(await _app.Updates.RunAsync()); }
            catch (Exception ex) { status.Text = "The check failed: " + ex.Message; }
            finally { check.IsEnabled = true; }
        };
        page.Click += (_, _) =>
        {
            if (_app.Updates.Last?.AppUpdate is { } u && WebPolicy.IsSafeExternalUrl(u.PageUrl, out var uri))
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); } catch { }
        };
        install.Click += async (_, _) => { install.IsEnabled = false; try { await _app.InstallUpdate(); } finally { install.IsEnabled = true; } };

        return Card("Updates", checkApp, Row("GitHub project of this app (built in; change only for a fork)", repo), autoData, buttons, status,
            Note("Game and trade data come from GitHub projects (RePoE and Exiled Exchange 2), not from the official game API, which has no such lists. " +
                 "New data is used only if it passes checks against known item lines; otherwise the data already in use stays. A new version of the app is never installed without your confirmation (use the Update button in the title bar or here), " +
                 "and its installer is checked against the SHA-256 checksum GitHub shows for it."));
    }

    private UIElement DataCard()
    {
        var proxy = new TextBox { Text = S.NinjaBaseUrl, Width = 360 };
        var msg = new TextBlock { Foreground = Res("DimTextBrush"), Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        proxy.LostFocus += (_, _) =>
        {
            var t = proxy.Text.Trim();
            if (t.Length > 0 && WebPolicy.NormalizeProxyBase(t) is null) { msg.Text = "That proxy address is not accepted. Use https://… (or http://localhost… for a proxy on this computer). The default poe.ninja address stays in use."; return; }
            S.NinjaBaseUrl = t; S.Save();
        };

        Button B(string text, Action act) { var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 0) }; b.Click += (_, _) => act(); return b; }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        buttons.Children.Add(B("Clear image cache", () => { ImageCache.ClearDisk(); msg.Text = "Image cache cleared."; }));
        buttons.Children.Add(B("Clear price data", () =>
        {
            try { foreach (var f in Directory.GetFiles(AppPaths.Ninja)) File.Delete(f); _app.Economy.Clear(); msg.Text = "Saved poe.ninja data cleared. It will be downloaded again when needed."; }
            catch (Exception ex) { msg.Text = ex.Message; }
        }));
        buttons.Children.Add(B("Sign out of all sites", () =>
        {
            if (MessageBox.Show("This deletes the saved sign-ins and site data of the poe.ninja and FilterBlade tabs and restarts the app. Continue?",
                                "Sign out", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            AppLifecycle.RequestWebDataReset();
            _app.Restart();
        }));
        buttons.Children.Add(B("Open data folder", () => { try { Process.Start(new ProcessStartInfo(AppPaths.Root) { UseShellExecute = true }); } catch { } }));

        return Card("Data",
            Row("poe.ninja proxy URL (optional)", proxy),
            Note("Leave empty to use poe.ninja directly (restart the app after changing it). poe.ninja suggests that apps with many users go through their own caching server; point this at yours."),
            buttons, msg);
    }

    private static UIElement AboutCard()
    {
        var version = typeof(SettingsView).Assembly.GetName().Version?.ToString(3) ?? "0.2";
        return Card("About",
            new TextBlock { Text = $"PoE 2 Essentials {version}", Foreground = Res("TextBrush"), FontSize = 14 },
            Note("Prices: poe.ninja public economy API. Mod and item data: RePoE (MIT) and Exiled Exchange 2 stat data (MIT). Path of Building (MIT), PoE2DB, poe.ninja and FilterBlade are shown as websites or run unmodified; they belong to their authors."),
            Note("This product isn't affiliated with or endorsed by Grinding Gear Games in any way. Game content and images are property of Grinding Gear Games."));
    }
}
