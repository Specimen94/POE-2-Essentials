namespace PoE2Modpack.Services;

/// <summary>Decides which page loads count as "signing in". Those are never shown inside the app: they open in the user's own
/// browser, so passwords are only ever typed there.</summary>
public static class SignInRules
{
    private static readonly HashSet<string> IdentityHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "accounts.google.com", "login.live.com", "login.microsoftonline.com", "appleid.apple.com", "id.twitch.tv", "api.twitter.com", "id.atlassian.com"
    };

    public static bool IsSignIn(Uri uri)
    {
        var host = uri.Host.ToLowerInvariant();
        var path = uri.AbsolutePath.ToLowerInvariant().TrimEnd('/');
        if (IdentityHosts.Contains(host)) return true;
        if (host.EndsWith("discord.com") && (path.StartsWith("/oauth2") || path.StartsWith("/login"))) return true;
        if (host.EndsWith("patreon.com") && (path.Contains("/oauth2") || path.StartsWith("/login"))) return true;
        if (host == "github.com" && (path.StartsWith("/login") || path.StartsWith("/sessions"))) return true;
        if (host.EndsWith("pathofexile.com") && (path.StartsWith("/oauth") || path.StartsWith("/login"))) return true;
        return path.Contains("/oauth/authorize") || path.Contains("/oauth2/authorize") || path.EndsWith("/login") || path.EndsWith("/signin")
               || path.EndsWith("/sign-in") || path.StartsWith("/login/");
    }
}
