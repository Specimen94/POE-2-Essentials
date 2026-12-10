using System.Net;

namespace PoE2Modpack.Services;

public enum NavDecision { Allow, OpenExternally, Block }

/// <summary>The rules for what the app will open, download or connect to when the address comes from outside (a web page, a data file,
/// a setting). Kept free of UI code so every rule can be tested with hostile input.</summary>
public static class WebPolicy
{
    private const int MaxUrlLength = 2000;

    /// <summary>True for a plain web address that is safe to hand to the user's browser: absolute, http or https, no embedded
    /// user name or password, no control characters. Anything else (file:, ms-msdt:, javascript:, a program path) is refused, because
    /// passing it to the Windows shell could start a program.</summary>
    public static bool IsSafeExternalUrl(string? url, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(url) || url.Length > MaxUrlLength || url.Any(char.IsControl)) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u)) return false;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return false;
        if (u.UserInfo.Length > 0 || string.IsNullOrEmpty(u.Host)) return false;
        uri = u;
        return true;
    }

    /// <summary>What to do when a tab wants to navigate to <paramref name="target"/>. Pages of the tool's own site stay in the tab; other
    /// sites open in the user's browser, unless the tool may sign in here, in which case any https site is allowed (the sign-in providers
    /// are not known in advance). Anything that is not https is never loaded in a tab.</summary>
    public static NavDecision Navigation(Uri target, Uri home, bool allowAnyHttpsHost)
    {
        switch (target.Scheme)
        {
            case "about": return target.AbsoluteUri == "about:blank" ? NavDecision.Allow : NavDecision.Block;
            case "blob": return NavDecision.Allow;                                   // created by the page itself
            case "http": return IsSafeExternalUrl(target.AbsoluteUri, out _) ? NavDecision.OpenExternally : NavDecision.Block;
            case "https": break;
            default: return NavDecision.Block;                                       // file:, data:, edge:, custom protocols
        }
        if (target.UserInfo.Length > 0) return NavDecision.Block;
        if (allowAnyHttpsHost || SameSite(target.Host, home.Host)) return NavDecision.Allow;
        return IsSafeExternalUrl(target.AbsoluteUri, out _) ? NavDecision.OpenExternally : NavDecision.Block;
    }

    /// <summary>The same site, or a sub-domain of it: "www.filterblade.xyz" and "filterblade.xyz" are the same; "evilfilterblade.xyz" is not.</summary>
    public static bool SameSite(string host, string homeHost)
    {
        host = host.ToLowerInvariant(); homeHost = homeHost.ToLowerInvariant();
        var labels = homeHost.Split('.');
        var registrable = labels.Length > 2 ? string.Join('.', labels[^2..]) : homeHost;
        return host == registrable || host.EndsWith("." + registrable, StringComparison.Ordinal);
    }

    /// <summary>True for a host that is not a public name: an IP address of any kind, "localhost", or a local-network suffix.</summary>
    public static bool IsPrivateOrLocalHost(string host)
    {
        host = host.Trim().Trim('[', ']').ToLowerInvariant();
        if (host.Length == 0 || host == "localhost" || host.EndsWith(".localhost") || host.EndsWith(".local") || host.EndsWith(".internal") || host.EndsWith(".lan") || host.EndsWith(".home.arpa")) return true;
        return IPAddress.TryParse(host, out _) || host.All(c => char.IsDigit(c) || c == '.');   // IP literals, including odd forms such as "2130706433"
    }

    /// <summary>An icon may only come from a public https site, so a data file cannot make the app contact the user's own network.</summary>
    public static bool IsSafeImageUrl(string? url, out Uri uri)
    {
        uri = null!;
        if (!IsSafeExternalUrl(url, out var u) || u.Scheme != Uri.UriSchemeHttps || IsPrivateOrLocalHost(u.Host)) return false;
        uri = u;
        return true;
    }

    /// <summary>A caching-proxy address typed into Settings: https anywhere, or http only on this computer. Returns the address without a
    /// trailing slash, or null if it is not acceptable.</summary>
    public static string? NormalizeProxyBase(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl) || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out var u)) return null;
        if (u.UserInfo.Length > 0 || string.IsNullOrEmpty(u.Host) || u.Query.Length > 0 || u.Fragment.Length > 0) return null;
        bool loopback = u.IsLoopback;
        if (u.Scheme == Uri.UriSchemeHttps || (u.Scheme == Uri.UriSchemeHttp && loopback)) return u.GetLeftPart(UriPartial.Path).TrimEnd('/');
        return null;
    }

    /// <summary>A program the user picked to be started: an existing local .exe, not on a network share.</summary>
    public static bool IsAcceptableProgramPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl)) return false;
        try
        {
            if (!Path.IsPathRooted(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            return string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path);
        }
        catch (ArgumentException) { return false; }
    }
}
