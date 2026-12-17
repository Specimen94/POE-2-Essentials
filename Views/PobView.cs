using System.Windows;
using System.Windows.Controls;
using PoE2Modpack.Hosting;
using PoE2Modpack.Services;
using PoE2Modpack.Updater;

namespace PoE2Modpack.Views;

/// <summary>Path of Building hosted via window reparenting, with a "Focus PoB" fallback button.</summary>
public sealed class PobView : Grid
{
    private readonly Settings _settings;
    private readonly IPobHost _host;
    private readonly TextBlock _status = new() { Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _focus = new() { Content = "Focus PoB", Margin = new Thickness(4) };
    private readonly Button _browse = new() { Content = "Locate PoB…", Margin = new Thickness(4) };
    private readonly Button _relaunch = new() { Content = "Relaunch", Margin = new Thickness(4) };
    private readonly Button _install = new() { Content = "Download Path of Building", Margin = new Thickness(4), Visibility = Visibility.Collapsed };
    private CancellationTokenSource? _installCts;

    public PobView(Settings settings)
    {
        _settings = settings;
        // Docked window (default): the program keeps its own window and input queue and is kept over this tab. Embedded: the older reparenting method.
        var mode = PobDocking.ParseMode(settings.PobEmbeddingMode);
        _host = mode == PobMode.Embedded ? new ExternalWindowHost("Path of Building") : new DockedWindowHost("Path of Building");
        AppLog.Write("pob", $"embedding mode: {PobDocking.Label(mode)}");
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());

        var bar = new DockPanel { Background = (System.Windows.Media.Brush)Application.Current.FindResource("PanelBrush") };
        DockPanel.SetDock(_install, Dock.Right); DockPanel.SetDock(_browse, Dock.Right); DockPanel.SetDock(_relaunch, Dock.Right); DockPanel.SetDock(_focus, Dock.Right);
        bar.Children.Add(_install); bar.Children.Add(_browse); bar.Children.Add(_relaunch); bar.Children.Add(_focus); bar.Children.Add(_status);
        Children.Add(bar);
        SetRow(_host.Element, 1);
        Children.Add(_host.Element);

        _host.StatusChanged += s => _status.Text = s;
        _host.HostReady += async () => await StartAsync();
        _focus.Click += (_, _) => _host.FocusChild();
        _relaunch.Click += async (_, _) => { await _host.RestartAsync(); await StartAsync(); };
        _install.Click += async (_, _) => await InstallAsync();
        _browse.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Path of Building|*.exe", Title = "Locate Path of Building.exe" };
            if (dlg.ShowDialog() == true) { _settings.PobExePath = dlg.FileName; _settings.Save(); _install.Visibility = Visibility.Collapsed; }
        };
    }

    /// <summary>Starts Path of Building if it can be found; otherwise offers to download it.</summary>
    private async Task StartAsync()
    {
        var exe = PobInstaller.Locate(_settings.PobExePath);
        if (exe is null)
        {
            _install.Visibility = Visibility.Visible;
            _status.Text = "Path of Building was not found. Download it, or use Locate PoB… if it is already installed.";
            return;
        }
        _install.Visibility = Visibility.Collapsed;
        await _host.LaunchAsync(exe);
    }

    private async Task InstallAsync()
    {
        if (MessageBox.Show("Download Path of Building (PoE 2) from its official GitHub release?\n\n" +
                            "It is about 400 MB. The download is checked against the SHA-256 checksum GitHub shows for it, and is installed in " + PobInstaller.DefaultDir +
                            " (no administrator rights needed). Path of Building updates itself from its own window after that.",
                            "Download Path of Building", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _install.IsEnabled = false;
        _installCts = new CancellationTokenSource();
        try
        {
            using var http = SafeDownloader.CreateClient(AppInfo.UserAgent);
            var progress = new Progress<PobProgress>(p => _status.Text = $"{p.Phase} {p.Fraction:P0}");
            var exe = await PobInstaller.InstallAsync(new SafeDownloader(http), progress, _installCts.Token);
            _settings.PobExePath = exe; _settings.Save();
            _install.Visibility = Visibility.Collapsed;
            await StartAsync();
        }
        catch (OperationCanceledException) { _status.Text = "Download cancelled."; }
        catch (Exception ex) { AppLog.Write("pob", "install failed: " + ex.Message); _status.Text = "Could not install Path of Building: " + ex.Message; }
        finally { _install.IsEnabled = true; }
    }

    /// <summary>Called when the tab becomes active (keyboard focus handoff per section 5.2).</summary>
    /// <summary>Call just before this tab is hidden (see <see cref="ExternalWindowHost.PrepareHide"/>).</summary>
    public void PrepareHide() => _host.PrepareHide();

    /// <summary>True while Path of Building's own window has the keyboard focus (in docked mode it is a separate window, so the main window is not "active" then).</summary>
    public bool IsForeground => _host.IsForeground;

    public void OnActivated() => Dispatcher.BeginInvoke(() => _host.Nudge(), System.Windows.Threading.DispatcherPriority.Input);

    /// <summary>Airspace workaround: hide the native child while a WPF overlay needs to cover its rectangle.</summary>
    public void SetAirspaceHidden(bool hidden)
    {
        _host.SetAirspaceHidden(hidden);
    }

    public void Shutdown() { _installCts?.Cancel(); _host.Shutdown(); }
}
