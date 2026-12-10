using System.Collections.Concurrent;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PoE2Modpack.Services;

namespace PoE2Modpack.Views;

/// <summary>Downloads item icons once, keeps them on disk and in memory, and decodes them off the UI thread.
/// Every icon in the app goes through here, so scrolling long lists never waits on the network.</summary>
public static class ImageCache
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly ConcurrentDictionary<string, Task<BitmapSource?>> Memory = new();
    private static readonly SemaphoreSlim Gate = new(4);

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("PoE2Essentials/0.2");
        return c;
    }

    public static Task<BitmapSource?> GetAsync(string url, int decodeWidth)
    {
        var key = url + "@" + decodeWidth;
        var task = Memory.GetOrAdd(key, _ => LoadAsync(url, decodeWidth));
        // A failed load is forgotten so a later attempt (for example once the network is back) can try again.
        _ = task.ContinueWith(t => { if (t.IsFaulted || t.Result is null) Memory.TryRemove(key, out _); }, TaskScheduler.Default);
        return task;
    }

    private static async Task<BitmapSource?> LoadAsync(string url, int width)
    {
        try
        {
            var file = Path.Combine(AppPaths.Images, Hash(url) + ".img");
            byte[] bytes;
            if (File.Exists(file)) bytes = await File.ReadAllBytesAsync(file).ConfigureAwait(false);
            else
            {
                await Gate.WaitAsync().ConfigureAwait(false);
                try { bytes = await DownloadAsync(url).ConfigureAwait(false); }
                finally { Gate.Release(); }
                try { await File.WriteAllBytesAsync(file, bytes).ConfigureAwait(false); } catch { }
            }
            return await Task.Run(() => Decode(bytes, width)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Write("img", $"{url}: {ex.Message}");
            return null;
        }
    }

    private const long MaxImageBytes = 2_000_000;

    /// <summary>Downloads an icon, but only from a public https address and only up to a size limit, so a data file cannot make the app
    /// contact the local network or fetch something huge.</summary>
    private static async Task<byte[]> DownloadAsync(string url)
    {
        if (!WebPolicy.IsSafeImageUrl(url, out var uri)) throw new InvalidOperationException("not a public https image address");
        using var resp = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        if (resp.Content.Headers.ContentLength is > MaxImageBytes) throw new InvalidOperationException("image is too large");
        await using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int n;
        while ((n = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            ms.Write(buffer, 0, n);
            if (ms.Length > MaxImageBytes) throw new InvalidOperationException("image is too large");
        }
        return ms.ToArray();
    }

    private static BitmapSource? Decode(byte[] bytes, int width)
    {
        using var ms = new MemoryStream(bytes);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.DecodePixelWidth = Math.Max(16, width);
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private static string Hash(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    public static void ClearDisk()
    {
        try { foreach (var f in Directory.GetFiles(AppPaths.Images)) File.Delete(f); } catch { }
        Memory.Clear();
    }
}

/// <summary>Icon control used everywhere: a letter tile while the image loads (or when there is none), then the image.
/// Hovering magnifies it next to the icon.</summary>
public static class ItemIcon
{
    public static FrameworkElement Create(string? url, string name, double size = 24, bool zoom = true)
    {
        var grid = new Grid { Width = size, Height = size, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent };
        var letter = name.FirstOrDefault(char.IsLetterOrDigit);
        var tile = new Border
        {
            Background = (Brush)Application.Current.FindResource("PanelHoverBrush"),
            BorderBrush = (Brush)Application.Current.FindResource("LineBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3),
            Child = new TextBlock { Text = letter == default ? "?" : char.ToUpperInvariant(letter).ToString(), FontSize = Math.Max(9, size * 0.5), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Application.Current.FindResource("DimTextBrush") }
        };
        var img = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        grid.Children.Add(tile); grid.Children.Add(img);
        if (string.IsNullOrEmpty(url)) return grid;

        _ = LoadInto(img, tile, url, (int)(size * 2));
        if (zoom) ImageZoom.Attach(grid, url);
        return grid;
    }

    private static async Task LoadInto(Image img, Border tile, string url, int width)
    {
        var src = await ImageCache.GetAsync(url, width);
        if (src is null) return;
        img.Source = src; tile.Visibility = Visibility.Collapsed;
    }
}

/// <summary>Hover magnifier. The enlarged image appears to the left of the icon (or the right when there is no room),
/// never over the text that describes it, and ignores the mouse so it can't flicker.</summary>
public static class ImageZoom
{
    private static Popup? _popup;
    private static Image? _big;
    private static int _version;

    public static void Attach(FrameworkElement target, string url, double size = 176)
    {
        target.MouseEnter += async (_, _) =>
        {
            int v = ++_version;
            var src = await ImageCache.GetAsync(url, (int)(size * 2));
            if (src is null || v != _version || !target.IsMouseOver) return;
            Ensure();
            _big!.Source = src; _big.Width = _big.Height = size;
            _popup!.PlacementTarget = target;
            _popup.Placement = PlacementMode.Left;
            _popup.HorizontalOffset = -6;
            _popup.VerticalOffset = (target.ActualHeight - size - 12) / 2;
            _popup.IsOpen = true;
        };
        target.MouseLeave += (_, _) => Hide();
        target.Unloaded += (_, _) => Hide();
    }

    private static void Hide() { _version++; if (_popup is not null) _popup.IsOpen = false; }

    private static void Ensure()
    {
        if (_popup is not null) return;
        _big = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(_big, BitmapScalingMode.HighQuality);
        var frame = new Border
        {
            Child = _big, Padding = new Thickness(6), IsHitTestVisible = false,
            Background = (Brush)Application.Current.FindResource("PanelBrush"), BorderBrush = (Brush)Application.Current.FindResource("LineBrush"), BorderThickness = new Thickness(1)
        };
        _popup = new Popup { Child = frame, AllowsTransparency = true, StaysOpen = true, Focusable = false, PopupAnimation = PopupAnimation.None };
    }
}
