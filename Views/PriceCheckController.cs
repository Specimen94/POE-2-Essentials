using System.Windows;
using PoE2Modpack.Economy;
using PoE2Modpack.PriceCheck;
using PoE2Modpack.Services;

namespace PoE2Modpack.Views;

/// <summary>Runs the price checker: owns the trade client, caches, stat data and the overlay window.
/// Created at start-up (so the hotkey works from the first second); the heavy stat data loads in the background.</summary>
public sealed class PriceCheckController
{
    private readonly Settings _settings;
    private readonly Task<StatDatabase> _statsTask = Task.Run(StatDatabase.Load);
    private PriceCheckWindow? _window;
    private bool _warmed;
    private CancellationTokenSource? _gameCheck;   // the newest hotkey press; an older one still copying or parsing is abandoned
    private int _generation;                       // bumped by every check so an older one can tell it has been replaced

    public EconomyService Economy { get; }
    public TradeClient Client { get; }
    public CurrencyRates Rates { get; }
    public PriceCache Cache { get; }

    /// <summary>Message, isError. Shown by the Price Check tab.</summary>
    public event Action<string, bool>? Status;

    public PriceCheckController(Settings settings, EconomyService economy)
    {
        _settings = settings; Economy = economy;
        Client = new TradeClient(settings.ContactEmail) { League = settings.League, Enabled = settings.LiveTradeLookups };
        Rates = new CurrencyRates(Client) { External = id => economy.ExaltedPer(id) };   // poe.ninja first, the trade exchange only as a fallback
        Cache = new PriceCache(AppPaths.TradeCache) { Ttl = TimeSpan.FromHours(Math.Clamp(settings.PriceCacheHours, 1, 48)) };
        _ = Task.Run(() => Cache.Cleanup());
    }

    public void ApplySettings()
    {
        Client.League = _settings.League;
        Client.Enabled = _settings.LiveTradeLookups;
        Cache.Ttl = TimeSpan.FromHours(Math.Clamp(_settings.PriceCacheHours, 1, 48));
    }

    private void Report(string message, bool error) => Status?.Invoke(message, error);

    /// <summary>A new check always wins: pressing the hotkey again while an earlier check is still running abandons the earlier one
    /// (its copy, its search and its unfinished results) and shows the new item instead.</summary>
    public async Task CheckFromGameAsync()
    {
        _gameCheck?.Cancel();
        var cts = _gameCheck = new CancellationTokenSource();
        int gen = Interlocked.Increment(ref _generation);
        try
        {
            var text = await GameInput.CopyItemTextAsync(cts.Token);
            if (gen != _generation) return;
            if (text is null) { Report("Nothing was copied. Is an item under the cursor?", true); return; }
            await CheckTextAsync(text, true, gen);
        }
        catch (OperationCanceledException) { /* replaced by a newer check */ }
    }

    public Task CheckTextAsync(string text, bool nearCursor) => CheckTextAsync(text, nearCursor, Interlocked.Increment(ref _generation));

    private async Task CheckTextAsync(string text, bool nearCursor, int gen)
    {
        try
        {
            var stats = await _statsTask;
            if (gen != _generation) return;
            var item = ItemParser.Parse(text, stats);
            stats.Annotate(item);
            _window ??= new PriceCheckWindow(Client, Rates, stats, Economy, Cache, _settings);
            Report(item.Mods.Count == 0 ? $"{item.Name}: {item.Kind}" : $"{item.Name}: {item.Mods.Count(m => m.Match is not null)} of {item.Mods.Count} mod lines matched to trade filters.", false);
            await _window.ShowItemAsync(item, Client.League, nearCursor);
        }
        catch (UnsupportedItemException ex) { if (gen == _generation) Report(ex.Message, true); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { AppLog.Write("pricecheck", ex.ToString()); if (gen == _generation) Report("Could not check this item: " + ex.Message, true); }
    }

    /// <summary>Loads poe.ninja reference prices in the background so the hotkey never waits for the network.</summary>
    public async Task WarmEconomyAsync()
    {
        if (_warmed) return;
        _warmed = true;
        try
        {
            await Economy.EnsureLeagueAsync(_settings.EconomyLeague);
            foreach (var c in EconomyCategories.All.Where(c => c.Key == "Currency" || (c.Kind == CategoryKind.Item && c.Group == "Equipment")))
                if (Economy.Get(c.Key) is null) await Economy.LoadCategoryAsync(c);
        }
        catch (Exception ex) { _warmed = false; AppLog.Write("pricecheck", "warm-up failed: " + ex.Message); }
    }

    public void Shutdown() => _window?.Shutdown();
}
