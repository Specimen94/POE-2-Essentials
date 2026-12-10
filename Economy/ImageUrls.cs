namespace PoE2Modpack.Economy;

public static class ImageUrls
{
    public const string Cdn = "https://web.poecdn.com";

    /// <summary>poe.ninja sometimes returns absolute icon URLs and sometimes relative ones ("/gen/image/..."). Returns an absolute URL or null.</summary>
    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return "https://" + s[7..];
        if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return s;
        if (s.StartsWith("//")) return "https:" + s;
        if (s.StartsWith('/')) return Cdn + s;
        if (s.StartsWith("gen/", StringComparison.OrdinalIgnoreCase) || s.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return Cdn + "/" + s;
        return null;
    }
}
