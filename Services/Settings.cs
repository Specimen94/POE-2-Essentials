using System.Text.Json;

namespace PoE2Modpack.Services;

public sealed class Settings
{
    // tools
    public string PobExePath { get; set; } = "";
    /// <summary>How Path of Building is shown in its tab: "Docked" (its own window kept over the tab; default) or "Embedded" (reparented child window).
    /// Read when the PoB tab is first opened, so a change applies after restarting the app.</summary>
    public string PobEmbeddingMode { get; set; } = "Docked";

    // price check
    public string League { get; set; } = "Standard";
    public string PriceCheckHotkey { get; set; } = "Ctrl+D";
    public string ContactEmail { get; set; } = "";
    public string GameWindowTitle { get; set; } = "Path of Exile 2";
    /// <summary>Allow the price checker to query the pathofexile.com trade site (not part of GGG's documented API).</summary>
    public bool LiveTradeLookups { get; set; } = true;
    /// <summary>How long a price-check result is reused before searching again (hours).</summary>
    public int PriceCacheHours { get; set; } = 10;
    public double PriceWindowWidth { get; set; } = 580;
    public double PriceWindowHeight { get; set; } = 760;
    /// <summary>The price-check overlay has a faintly see-through background. Read when the window is created, so a change applies after restarting the app.</summary>
    public bool PriceWindowTransparent { get; set; } = true;

    // economy
    public string EconomyLeague { get; set; } = "";
    /// <summary>Optional: URL of your own caching proxy for poe.ninja data. Empty = https://poe.ninja.</summary>
    public string NinjaBaseUrl { get; set; } = "";

    // app window
    public string SummonHotkey { get; set; } = "Ctrl+Shift+E";
    /// <summary>Restarts this app. Works anywhere. Four keys by default so it is hard to press by accident.</summary>
    public string RestartHotkey { get; set; } = "Ctrl+Alt+Shift+R";
    /// <summary>Closes every running copy of this app. Works anywhere.</summary>
    public string QuitAllHotkey { get; set; } = "Ctrl+Alt+Shift+Q";
    public bool AlwaysOnTop { get; set; }
    public bool SidebarCollapsed { get; set; }

    // ---- updates ----
    /// <summary>GitHub project (owner/name) that publishes releases of this app. Empty until set; update checks for the app are off while it is empty.</summary>
    /// <summary>The official project that publishes releases of this app. Used when the setting is empty, so update checks work with no setup.</summary>
    public const string DefaultUpdateRepo = "Specimen94/POE-2-Essentials";
    public string UpdateRepo { get; set; } = DefaultUpdateRepo;
    /// <summary>Look for a newer version of this app (never installs by itself: it tells you and offers a verified download).</summary>
    public bool CheckAppUpdates { get; set; } = true;
    /// <summary>Refresh game data (Regex tab) and trade-stat data (price check) in the background, at most once a day, when the new data passes the checks.</summary>
    public bool AutoUpdateData { get; set; } = true;
    public DateTime? LastUpdateCheckUtc { get; set; }
    /// <summary>Closing or minimising hides the app in the system tray instead of ending it.</summary>
    public bool RunInTray { get; set; } = true;
    public string LastTab { get; set; } = "economy";
    /// <summary>The pages open in the Trade tab, restored the next time the app starts.</summary>
    public List<string> TradeTabs { get; set; } = new();
    public int TradeTabIndex { get; set; }
    /// <summary>When the Trade tab was last open (entered or left). After 48 hours without a visit its pages are closed.</summary>
    public DateTime? TradeLastSeenUtc { get; set; }
    public double MainWidth { get; set; } = 1400;
    public double MainHeight { get; set; } = 860;
    public double? MainLeft { get; set; }
    public double? MainTop { get; set; }
    public bool MainMaximized { get; set; }

    private static string FilePath => Path.Combine(AppPaths.Root, "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) is { } loaded)
            {
                // Copies saved before the official project was built in have it empty: fill it in so updates just work.
                if (string.IsNullOrWhiteSpace(loaded.UpdateRepo)) loaded.UpdateRepo = DefaultUpdateRepo;
                return loaded;
            }
        }
        catch { }
        return Defaults();
    }

    private static Settings Defaults() => new();

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception ex) { AppLog.Write("settings", "save failed: " + ex.Message); }
    }
}
