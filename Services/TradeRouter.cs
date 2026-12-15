namespace PoE2Modpack.Services;

/// <summary>Sends "open this on the trade site" requests to the Trade tab (set by the main window), and decides which addresses
/// the Trade tab accepts. Kept free of UI code so the rules can be tested.</summary>
public static class TradeRouter
{
    public const string HomeUrl = "https://www.pathofexile.com/trade2";
    public const int MaxTabs = 12;
    /// <summary>If the Trade tab has not been opened for this long, its saved pages are closed.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(48);

    /// <summary>True when the Trade tab was last visited at least <see cref="StaleAfter"/> ago. Unknown (null) counts as fresh.</summary>
    public static bool IsStale(DateTime? lastSeenUtc, DateTime nowUtc) => lastSeenUtc is { } t && nowUtc - t >= StaleAfter;

    /// <summary>Set by the main window. Opens the address in a new tab of the Trade tab and brings the app forward.</summary>
    public static Action<string>? Handler { get; set; }

    /// <summary>True for an https address on pathofexile.com whose path is a trade page (/trade or /trade2). Anything else is not
    /// loaded in the Trade tab: other sites go to the user's browser.</summary>
    public static bool IsTradeUrl(string? url, out Uri uri)
    {
        uri = null!;
        if (!WebPolicy.IsSafeExternalUrl(url, out var u) || u.Scheme != Uri.UriSchemeHttps) return false;
        if (!WebPolicy.SameSite(u.Host, "www.pathofexile.com")) return false;
        var path = u.AbsolutePath.TrimEnd('/');
        if (path != "/trade" && path != "/trade2" && !path.StartsWith("/trade/") && !path.StartsWith("/trade2/")) return false;
        uri = u;
        return true;
    }

    /// <summary>Opens an address in the Trade tab. False (and nothing happens) when the address is not a trade page or no tab is
    /// registered; the caller can then fall back to the browser.</summary>
    public static bool Open(string? url)
    {
        if (Handler is null || !IsTradeUrl(url, out var u)) return false;
        Handler(u.AbsoluteUri);
        return true;
    }

    /// <summary>The saved tab addresses that are still acceptable, at most <see cref="MaxTabs"/>, without duplicates of the home page.</summary>
    public static List<string> CleanTabs(IEnumerable<string>? saved)
    {
        var list = new List<string>();
        foreach (var s in saved ?? Array.Empty<string>())
        {
            if (list.Count >= MaxTabs) break;
            if (IsTradeUrl(s, out var u)) list.Add(u.AbsoluteUri);
        }
        return list;
    }
}
