using PoE2Modpack.Services;

namespace PoE2Modpack.Updater;

public sealed record PobProgress(string Phase, double Fraction);

/// <summary>Finds Path of Building, and downloads it from its official GitHub release when it is not installed. The release is verified
/// against the SHA-256 that GitHub shows for it, and unpacked into the app's own folder under %LOCALAPPDATA%, which needs no administrator rights.
/// Path of Building updates itself from inside its own window after that, so this installs only; it never overwrites an existing install.</summary>
public static class PobInstaller
{
    public const string Repo = "PathOfBuildingCommunity/PathOfBuilding-PoE2";
    /// <summary>The program's file name has differed between packages, so both are accepted.</summary>
    public static readonly string[] ExeNames = { "Path of Building-PoE2.exe", "Path of Building.exe" };
    private const long MaxDownloadBytes = 1_200_000_000;      // the portable zip is about 400 MB
    private const long MaxUnpackedBytes = 2_500_000_000;
    private const long NeededFreeBytes = 1_600_000_000;

    public static string DefaultDir => Path.Combine(AppPaths.Root, "tools", "pob2");

    public static string? FindExe(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return null;
        foreach (var name in ExeNames)
        {
            var p = Path.Combine(dir, name);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>The program to start: the one chosen in Settings if it is usable, else one found in the app's own folders.</summary>
    public static string? Locate(string? configuredPath)
    {
        if (WebPolicy.IsAcceptableProgramPath(configuredPath)) return configuredPath;
        return FindExe(DefaultDir) ?? FindExe(Path.Combine(AppContext.BaseDirectory, "tools", "pob2"));
    }

    public static async Task<LatestRelease?> CheckLatestAsync(SafeDownloader http, CancellationToken ct) => await GitHubReleases.GetLatestAsync(http, Repo, ct);

    /// <summary>Picks the portable zip from a release and requires a checksum for it.</summary>
    public static ReleaseAsset ChooseAsset(LatestRelease release)
    {
        var asset = release.Assets.FirstOrDefault(a => a.Name.Contains("Portable", StringComparison.OrdinalIgnoreCase) && a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("The release has no portable download.");
        if (asset.Sha256 is null) throw new InvalidOperationException("GitHub shows no checksum for this download, so it cannot be verified. Download it yourself from the release page.");
        return asset;
    }

    /// <summary>Downloads, verifies and unpacks Path of Building. Returns the path of its program. Does nothing if it is already installed.</summary>
    public static async Task<string> InstallAsync(SafeDownloader http, IProgress<PobProgress>? progress, CancellationToken ct)
    {
        if (FindExe(DefaultDir) is { } existing) return existing;

        progress?.Report(new("Looking for the latest release…", 0));
        var release = await CheckLatestAsync(http, ct) ?? throw new InvalidOperationException("No release of Path of Building was found.");
        var asset = ChooseAsset(release);

        var root = AppPaths.Root;
        Directory.CreateDirectory(root);
        try { if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!).AvailableFreeSpace < NeededFreeBytes) throw new IOException("There is not enough free disk space (about 1.6 GB is needed while installing)."); }
        catch (ArgumentException) { /* drive not queryable: carry on */ }

        var zip = Path.Combine(root, "downloads", $"pob-{release.Tag}.zip");
        var staging = DefaultDir + ".installing";
        try
        {
            var dl = new Progress<DownloadProgress>(p => progress?.Report(new($"Downloading Path of Building {release.Tag}…", p.Total > 0 ? 0.9 * p.Done / p.Total : 0)));
            await http.DownloadFileAsync(new Uri(asset.Url), zip, MaxDownloadBytes, asset.Sha256!, dl, ct);

            progress?.Report(new("Unpacking…", 0.92));
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            await Task.Run(() => SafeZip.Extract(zip, staging, MaxUnpackedBytes), ct);
            if (FindExe(staging) is null) throw new InvalidDataException("The download does not contain Path of Building's program.");

            if (Directory.Exists(DefaultDir)) Directory.Delete(DefaultDir, true);        // only ever a partial install of ours (FindExe found nothing)
            Directory.CreateDirectory(Path.GetDirectoryName(DefaultDir)!);
            Directory.Move(staging, DefaultDir);
            progress?.Report(new("Done.", 1));
            AppLog.Write("pob", $"installed Path of Building {release.Tag}");
            return FindExe(DefaultDir)!;
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
            try { if (File.Exists(zip)) File.Delete(zip); } catch { }
        }
    }
}
