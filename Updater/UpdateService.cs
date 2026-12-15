using System.Text.RegularExpressions;
using PoE2Modpack.RegexTools;
using PoE2Modpack.Services;

namespace PoE2Modpack.Updater;

public sealed record AppUpdate(string Tag, string PageUrl, ReleaseAsset? Installer);

/// <summary>What the last check found, as sentences ready to show.</summary>
public sealed class UpdateReport
{
    public string App { get; set; } = "";
    public string GameData { get; set; } = "";
    public string TradeData { get; set; } = "";
    public AppUpdate? AppUpdate { get; set; }
    public bool GameDataUpdated { get; set; }
    public bool TradeDataUpdated { get; set; }
    public DateTime CheckedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Runs the three update jobs: a newer version of this app (tells you, never installs by itself), the game data of the Regex tab, and
/// the trade-stat data of the price checker (both installed automatically, and only when the new data passes its checks). At most one run at a time,
/// and an automatic run happens at most once a day.</summary>
public sealed class UpdateService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);
    private readonly Settings _settings;
    private readonly SafeDownloader _http;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public UpdateService(Settings settings, SafeDownloader http) { _settings = settings; _http = http; }

    public UpdateReport? Last { get; private set; }
    public event Action<UpdateReport>? Completed;

    public bool Due => (_settings.CheckAppUpdates || _settings.AutoUpdateData)
                       && (_settings.LastUpdateCheckUtc is not { } last || DateTime.UtcNow - last >= Interval);

    public async Task<UpdateReport> RunAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var r = new UpdateReport();
            await CheckAppAsync(r, ct);

            if (_settings.AutoUpdateData)
            {
                try
                {
                    var current = await Task.Run(ModDatabase.Load, ct);
                    var updated = await RePoEImporter.UpdateAsync(current.Version);
                    r.GameDataUpdated = updated is not null;
                    r.GameData = updated is null ? $"Game data {current.Version} is up to date." : $"Game data updated to {updated.Version}.";
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { r.GameData = "Could not check for game data: " + ex.Message; AppLog.Write("update", "game data: " + ex.Message); }

                var trade = await TradeDataUpdater.UpdateAsync(_http, ct);
                r.TradeData = trade.Message; r.TradeDataUpdated = trade.Kind == UpdateKind.Updated;
            }
            else { r.GameData = "Automatic data updates are off."; r.TradeData = "Automatic data updates are off."; }

            _settings.LastUpdateCheckUtc = DateTime.UtcNow; _settings.Save();
            r.CheckedUtc = DateTime.UtcNow;
            Last = r;
            Completed?.Invoke(r);
            return r;
        }
        finally { _gate.Release(); }
    }

    private async Task CheckAppAsync(UpdateReport r, CancellationToken ct)
    {
        if (!_settings.CheckAppUpdates) { r.App = "Checking for new versions of the app is off."; return; }
        if (string.IsNullOrWhiteSpace(_settings.UpdateRepo)) { r.App = "Not set up yet: enter the GitHub project that publishes this app (owner/name) to check for new versions."; return; }
        if (!GitHubReleases.IsValidRepo(_settings.UpdateRepo.Trim())) { r.App = "The GitHub project name must look like owner/name."; return; }
        try
        {
            var release = await GitHubReleases.GetLatestAsync(_http, _settings.UpdateRepo.Trim(), ct);
            if (release is null) { r.App = "No releases have been published yet."; return; }
            if (!GitHubReleases.IsNewer(release.Tag, AppInfo.Version)) { r.App = $"You have the latest version ({AppInfo.Version})."; return; }
            var installer = release.Assets.FirstOrDefault(a => Regex.IsMatch(a.Name, AppInfo.InstallerPattern, RegexOptions.IgnoreCase));
            if (installer is not null && installer.Sha256 is null) installer = await WithChecksumFileAsync(installer, release, ct);
            r.AppUpdate = new AppUpdate(release.Tag, release.PageUrl, installer);
            r.App = $"Version {release.Tag} is available (you have {AppInfo.Version})." + (installer?.Sha256 is null ? " Open the release page to download it." : "");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { r.App = "Could not check for a new version: " + ex.Message; AppLog.Write("update", "app: " + ex.Message); }
    }

    /// <summary>GitHub normally shows a SHA-256 for every release file. When it does not, use the SHA256SUMS.txt that the release workflow
    /// attaches to the same release. The download is still refused unless the file matches the checksum.</summary>
    private async Task<ReleaseAsset> WithChecksumFileAsync(ReleaseAsset installer, LatestRelease release, CancellationToken ct)
    {
        var sums = release.Assets.FirstOrDefault(a => a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));
        if (sums is null) return installer;
        try
        {
            var text = await _http.GetStringAsync(new Uri(sums.Url), 100_000, ct);
            return GitHubReleases.ParseChecksums(text).TryGetValue(installer.Name, out var hash) ? installer with { Sha256 = hash } : installer;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { AppLog.Write("update", "checksum file: " + ex.Message); return installer; }
    }

    /// <summary>How to start a downloaded installer so the update needs no clicking: a silent install that closes this app, replaces the
    /// files and starts the new version (the installer script restarts the app after a silent install). Null if the path is not an
    /// existing local .exe.</summary>
    public static System.Diagnostics.ProcessStartInfo? CreateInstallerStart(string path) =>
        WebPolicy.IsAcceptableProgramPath(path)
            ? new System.Diagnostics.ProcessStartInfo(path, "/SILENT /NORESTART /CLOSEAPPLICATIONS") { UseShellExecute = true }
            : null;

    /// <summary>Downloads the installer of a newer version into a temporary folder and returns its path, only if it matches the checksum GitHub shows for it.</summary>
    public async Task<string> DownloadInstallerAsync(AppUpdate update, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        if (update.Installer?.Sha256 is not { } sha) throw new InvalidOperationException("This release has no installer with a published checksum.");
        var path = Path.Combine(Path.GetTempPath(), "PoE2Essentials-update", update.Installer.Name);
        await _http.DownloadFileAsync(new Uri(update.Installer.Url), path, 400_000_000, sha, progress, ct);
        return path;
    }
}
