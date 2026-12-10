namespace PoE2Modpack.Services;

/// <summary>All per-user folders live under %LOCALAPPDATA%\PoE2Essentials. The old PoE2Modpack folder is moved there once.</summary>
public static class AppPaths
{
    public const string AppFolder = "PoE2Essentials";
    private const string OldFolder = "PoE2Modpack";
    private static string? _root;

    public static string Root => _root ??= Initialise();

    /// <summary>Tests only: use a temporary root.</summary>
    public static void UseRoot(string root) { Directory.CreateDirectory(root); _root = root; }

    private static string Initialise() => Migrate(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>Returns (and creates) the app folder under the given local-app-data folder, moving the old folder there first if needed.</summary>
    public static string Migrate(string localAppData)
    {
        var now = Path.Combine(localAppData, AppFolder);
        var old = Path.Combine(localAppData, OldFolder);
        try { if (!Directory.Exists(now) && Directory.Exists(old)) Directory.Move(old, now); }
        catch { /* keep going with a fresh folder */ }
        Directory.CreateDirectory(now);
        return now;
    }

    public static string Sub(params string[] parts)
    {
        var p = Path.Combine(new[] { Root }.Concat(parts).ToArray());
        Directory.CreateDirectory(p);
        return p;
    }

    public static string Ninja => Sub("cache", "ninja");
    public static string Images => Sub("cache", "img");
    public static string TradeCache => Sub("cache", "trade");
    public static string Logs => Sub("logs");
    public static string WebView => Sub("webview");
}

/// <summary>Tiny append-only log for diagnosing things that only go wrong on a real machine (PoB embedding, image fields...).</summary>
public static class AppLog
{
    private static readonly object Gate = new();
    public static void Write(string area, string message)
    {
        try
        {
            lock (Gate)
            {
                var file = Path.Combine(AppPaths.Logs, "app.log");
                if (File.Exists(file) && new FileInfo(file).Length > 256 * 1024) File.WriteAllText(file, "");
                File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{area}] {message}{Environment.NewLine}");
            }
        }
        catch { /* logging must never break the app */ }
    }
}
