using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using PoE2Modpack.Services;
using PoE2Modpack.Updater;

namespace PoE2Modpack.Views;

/// <summary>A website shown inside the app (PoE2DB, poe.ninja, FilterBlade). Created only when first opened.
/// Sites whose manifest sets "allow_sign_in" (poe.ninja, FilterBlade) sign in inside the app, and the session is kept in the app's own
/// browser profile. For every other site, sign-in pages are sent to the user's own browser.</summary>
public sealed class WebToolView : Grid
{
    private static Task<CoreWebView2Environment>? _environment;   // one shared browser engine for every web tab

    private readonly WebView2 _web = new();
    private readonly ToolManifest _tool;
    private readonly TextBlock _banner = new() { Margin = new Thickness(8, 4, 8, 4), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _address = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBox _addr = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 2, 4, 2), Padding = new Thickness(4, 2, 4, 2) };
    private readonly bool _tabbed;
    private string? _pendingUrl;
    private bool _started;

    /// <summary>The page's title changed (used for the label of a browser-style tab).</summary>
    public event Action<string>? TitleChanged;
    /// <summary>The page wants to open a link in a new window. Only raised in tabbed mode, for pages of the tool's own site.</summary>
    public event Action<string>? NewTabRequested;
    /// <summary>The address of the page now shown (or the one it will start with).</summary>
    public string CurrentUrl => _web.Source?.ToString() ?? _pendingUrl ?? _tool.Source.Url!;

    private static Brush Res(string k) => (Brush)Application.Current.FindResource(k);

    public WebToolView(ToolManifest tool, string? startUrl = null, bool tabbed = false)
    {
        _tool = tool; _tabbed = tabbed; _pendingUrl = startUrl;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());

        var bar = new DockPanel { Background = Res("PanelBrush"), Margin = new Thickness(0, 0, 0, 1) };
        Button B(string text, string tip, Action act) { var b = new Button { Content = text, ToolTip = tip, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(2), MinWidth = 34 }; b.Click += (_, _) => act(); return b; }
        var back = B("◀", "Back", () => { if (_web.CanGoBack) _web.GoBack(); });
        var fwd = B("▶", "Forward", () => { if (_web.CanGoForward) _web.GoForward(); });
        var reload = B("⟳", "Reload", () => _web.Reload());
        var external = B("Open in browser", _tool.AllowSignIn ? "Open this page in your normal browser" : "Open this page in your normal browser (use this to sign in)", () => OpenExternal(_web.Source?.ToString() ?? _tool.Source.Url!));
        DockPanel.SetDock(external, Dock.Right);
        bar.Children.Add(external);
        foreach (var b in new[] { back, fwd, reload }) { DockPanel.SetDock(b, Dock.Left); bar.Children.Add(b); }
        _address.Foreground = Res("DimTextBrush");
        if (_tabbed)
        {
            // In a browser-style tab the address can be typed. Only pages of the tool's own site are loaded here.
            _addr.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { GoTo(_addr.Text); e.Handled = true; } };
            bar.Children.Add(_addr);
        }
        else bar.Children.Add(_address);
        Children.Add(bar);

        _banner.Foreground = Res("RareBrush");
        SetRow(_banner, 1); Children.Add(_banner);
        SetRow(_web, 2); Children.Add(_web);

        // A WebView2 only finishes starting once it is on screen, so a tab that is created hidden starts when it is first shown.
        Loaded += async (_, _) => { if (IsVisible) await StartAsync(); };
        IsVisibleChanged += async (_, e) =>
        {
            if (e.NewValue is true) { if (IsLoaded) await StartAsync(); ResumeIfSuspended(); }
            else if (!_tabbed) _ = SuspendLaterAsync();
        };
    }

    private bool _suspended;

    /// <summary>A page in a tab that has been out of sight for a while is put to sleep (no timers, no animation, memory trimmed), which keeps
    /// the app light when several heavy sites are open. It wakes up the moment the tab is shown. Pages of the Trade tab are never
    /// suspended, because live searches there should keep running.</summary>
    private async Task SuspendLaterAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(10));
        if (IsVisible || _suspended || _web.CoreWebView2 is null) return;
        try { _suspended = await _web.CoreWebView2.TrySuspendAsync(); } catch (Exception ex) { AppLog.Write("web", "suspend failed: " + ex.Message); }
    }

    private void ResumeIfSuspended()
    {
        if (!_suspended) return;
        _suspended = false;
        try { _web.CoreWebView2?.Resume(); } catch (Exception ex) { AppLog.Write("web", "resume failed: " + ex.Message); }
    }

    /// <summary>Opens an address in this page. Before the page has started it becomes the first page shown.</summary>
    public void Navigate(string url)
    {
        if (!_started || _web.CoreWebView2 is null) { _pendingUrl = url; return; }
        try { _web.CoreWebView2.Navigate(url); } catch (Exception ex) { AppLog.Write("web", "navigate failed: " + ex.Message); }
    }

    private void GoTo(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        if (!text.Contains("://")) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) { ShowBanner("Only https addresses can be opened."); return; }
        if (!WebPolicy.SameSite(u.Host, new Uri(_tool.Source.Url!).Host)) { OpenExternal(u.AbsoluteUri); ShowBanner("That site is not part of this tab, so it opened in your browser."); return; }
        _banner.Visibility = Visibility.Collapsed;
        Navigate(u.AbsoluteUri);
    }

    /// <summary>Releases the browser control. Call when the tab is closed.</summary>
    public void Shutdown() { try { _web.Dispose(); } catch { } }

    private async Task StartAsync()
    {
        if (_started) return;
        _started = true;
        try
        {
            _environment ??= CoreWebView2Environment.CreateAsync(null, AppPaths.WebView);
            await _web.EnsureCoreWebView2Async(await _environment);
        }
        catch (Exception ex)
        {
            ShowBanner($"The WebView2 runtime is unavailable: {ex.Message}");
            AppLog.Write("web", ex.ToString());
            return;
        }

        var core = _web.CoreWebView2;
        Harden(core);
        core.NewWindowRequested += OnNewWindowRequested;
        core.NavigationStarting += (_, e) =>
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)) { e.Cancel = true; return; }
            if (!_tool.AllowSignIn && SignInRules.IsSignIn(uri))
            {
                e.Cancel = true;
                OpenExternal(e.Uri);
                ShowBanner("Sign-in opened in your browser. Accounts are never used inside this app, so signed-in features of this site are not available here. Use “Open in browser” for those.");
                return;
            }
            Decide(e, uri);
        };
        core.SourceChanged += (_, _) => { var src = _web.Source?.ToString() ?? ""; _address.Text = src; if (!_addr.IsKeyboardFocusWithin) _addr.Text = src; };
        core.DocumentTitleChanged += (_, _) => TitleChanged?.Invoke(core.DocumentTitle ?? "");

        if (_tool.Theme is { Mode: "css-inject", Css: { } cssRel })
        {
            var cssPath = Path.Combine(AppContext.BaseDirectory, cssRel);
            if (File.Exists(cssPath))
            {
                var css = JsonSerializer.Serialize(File.ReadAllText(cssPath));
                await core.AddScriptToExecuteOnDocumentCreatedAsync(
                    "document.addEventListener('DOMContentLoaded',()=>{const s=document.createElement('style');" +
                    $"s.id='essentials-skin';s.textContent={css};document.head.appendChild(s);}});");
            }
        }
        _web.Source = new Uri(_pendingUrl ?? _tool.Source.Url!);
    }

    /// <summary>Pop-ups. For sites that may sign in here, the pop-up opens in a small window of our own that shares the same browser
    /// profile (so the sign-in finishes inside the app and the site's page is told about it). Everything else opens in the normal browser.</summary>
    private async void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (_tabbed)
        {
            // Links that want a new window become tabs of our own (pages of the same site) or open in the user's browser.
            e.Handled = true;
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var nu) && nu.Scheme == Uri.UriSchemeHttps)
            {
                if (WebPolicy.SameSite(nu.Host, new Uri(_tool.Source.Url!).Host)) NewTabRequested?.Invoke(nu.AbsoluteUri);
                else OpenExternal(nu.AbsoluteUri);
            }
            return;
        }
        if (!_tool.AllowSignIn) { e.Handled = true; OpenExternal(e.Uri); return; }
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && e.Uri != "about:blank"))
        { e.Handled = true; return; }

        var deferral = e.GetDeferral();
        Window? win = null;
        try
        {
            AppLog.Write("web", "opening a sign-in pop-up: " + e.Uri);
            var popup = new WebView2();
            win = new Window
            {
                Title = _tool.Name, Content = popup, Width = 520, Height = 720, Owner = Window.GetWindow(this),
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Res("BgBrush")
            };
            // The window must be on screen first: a WebView2 control does not finish starting until it is in a shown window.
            // Starting it before showing it waits forever, and the site's page waits with it, which looks like a freeze.
            win.Show();
            var init = popup.EnsureCoreWebView2Async(await _environment!);
            if (await Task.WhenAny(init, Task.Delay(8000)) != init) throw new TimeoutException("the pop-up browser did not start within 8 seconds");
            await init;
            var w = win;
            Harden(popup.CoreWebView2);
            popup.CoreWebView2.NavigationStarting += (_, ne) => { if (Uri.TryCreate(ne.Uri, UriKind.Absolute, out var pu)) Decide(ne, pu); else ne.Cancel = true; };
            popup.CoreWebView2.WindowCloseRequested += (_, _) => w.Close();
            e.NewWindow = popup.CoreWebView2;
            e.Handled = true;
            win.Closed += (_, _) => popup.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Write("web", "sign-in pop-up failed: " + ex.Message);
            try { win?.Close(); } catch { }
            e.Handled = true;
            // Stay inside the app (and its saved session) rather than sending the sign-in to another browser.
            try { _web.CoreWebView2.Navigate(e.Uri); } catch { OpenExternal(e.Uri); }
        }
        finally { deferral.Complete(); }
    }

    /// <summary>Gives a page only what it needs: no host objects, no messages to the app, and no developer tools in release builds.
    /// Saving passwords and form data stays off.</summary>
    private static void Harden(CoreWebView2 core)
    {
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = false;
#if !DEBUG
        core.Settings.AreDevToolsEnabled = false;
#endif
    }

    /// <summary>Applies <see cref="WebPolicy.Navigation"/> to a navigation: other sites go to the user's browser, odd schemes are dropped.</summary>
    private void Decide(CoreWebView2NavigationStartingEventArgs e, Uri uri)
    {
        var home = Uri.TryCreate(_tool.Source.Url, UriKind.Absolute, out var h) ? h : uri;
        switch (WebPolicy.Navigation(uri, home, _tool.AllowSignIn && !_tabbed))
        {
            case NavDecision.OpenExternally: e.Cancel = true; OpenExternal(e.Uri); break;
            case NavDecision.Block: e.Cancel = true; AppLog.Write("web", $"blocked a navigation to a \"{uri.Scheme}:\" address"); break;
        }
    }

    /// <summary>Opens a web address in the user's browser. Only plain http/https addresses are passed on: an address that comes from a web page
    /// must never reach the Windows shell as a file path or a custom protocol, which could start a program.</summary>
    private static void OpenExternal(string url)
    {
        if (!WebPolicy.IsSafeExternalUrl(url, out var uri)) { AppLog.Write("web", "refused to open a non-web address"); return; }
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) { AppLog.Write("web", "could not open browser: " + ex.Message); }
    }

    private void ShowBanner(string text) { _banner.Text = text; _banner.Visibility = Visibility.Visible; }
}
