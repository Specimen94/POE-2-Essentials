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
    private bool _started;

    private static Brush Res(string k) => (Brush)Application.Current.FindResource(k);

    public WebToolView(ToolManifest tool)
    {
        _tool = tool;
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
        bar.Children.Add(_address);
        Children.Add(bar);

        _banner.Foreground = Res("RareBrush");
        SetRow(_banner, 1); Children.Add(_banner);
        SetRow(_web, 2); Children.Add(_web);

        Loaded += async (_, _) => await StartAsync();
    }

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
        core.SourceChanged += (_, _) => _address.Text = _web.Source?.ToString() ?? "";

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
        _web.Source = new Uri(_tool.Source.Url!);
    }

    /// <summary>Pop-ups. For sites that may sign in here, the pop-up opens in a small window of our own that shares the same browser
    /// profile (so the sign-in finishes inside the app and the site's page is told about it). Everything else opens in the normal browser.</summary>
    private async void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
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
        switch (WebPolicy.Navigation(uri, home, _tool.AllowSignIn))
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
