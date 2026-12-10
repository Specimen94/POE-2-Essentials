using System.Text.Json;
using System.Text.Json.Serialization;

namespace PoE2Modpack.Updater;

// Mirrors section 7.1 of the design document. Phase 2 will add the polling/swap/rollback service.
public sealed record ToolManifest(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("source")] SourceSpec Source,
    [property: JsonPropertyName("install_dir")] string InstallDir,
    [property: JsonPropertyName("launch")] LaunchSpec Launch,
    [property: JsonPropertyName("theme")] ThemeSpec Theme,
    [property: JsonPropertyName("checksum")] string? Checksum)
{
    /// <summary>When true, the site's sign-in pages (and sign-in pop-ups) open inside the app and the session is kept in the app's own
    /// browser profile. When false (the default) sign-in pages are sent to the user's normal browser.</summary>
    [JsonPropertyName("allow_sign_in")] public bool AllowSignIn { get; init; }

    public static IReadOnlyList<ToolManifest> LoadAll(string dir)
    {
        if (!Directory.Exists(dir)) return Array.Empty<ToolManifest>();
        var list = new List<ToolManifest>();
        foreach (var f in Directory.EnumerateFiles(dir, "*.json"))
        {
            try { var m = JsonSerializer.Deserialize<ToolManifest>(File.ReadAllText(f)); if (m != null) list.Add(m); }
            catch (JsonException) { /* skip bad manifest; Phase 2 will surface this in the UI */ }
        }
        return list;
    }
}

public sealed record SourceSpec(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("repo")] string? Repo,
    [property: JsonPropertyName("asset_pattern")] string? AssetPattern,
    [property: JsonPropertyName("url")] string? Url);

public sealed record LaunchSpec(
    [property: JsonPropertyName("exe")] string? Exe,
    [property: JsonPropertyName("host_mode")] string HostMode);   // embed | window | background | web

public sealed record ThemeSpec(
    [property: JsonPropertyName("verified_version")] string? VerifiedVersion,
    [property: JsonPropertyName("mode")] string Mode,            // none | css-inject | native
    [property: JsonPropertyName("css")] string? Css,
    [property: JsonPropertyName("anchor_selector")] string? AnchorSelector);
