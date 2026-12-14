using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PoE2Modpack.PriceCheck;
using PoE2Modpack.Services;

namespace PoE2Modpack.Updater;

public enum UpdateKind { Updated, Unchanged, Rejected, Failed }
public sealed record UpdateOutcome(UpdateKind Kind, string Message);

/// <summary>Keeps the price checker's stat data (which trade-site id belongs to which item line) current. The data comes from the
/// Exiled Exchange 2 project on GitHub (MIT licence, notice kept with the data), because the official trade API publishes no such list
/// in its documentation. New data is installed only if it passes <see cref="StatDataGate"/>; otherwise the data that is already in use stays.</summary>
public sealed class TradeDataUpdater
{
    public const string BaseUrl = "https://raw.githubusercontent.com/Kvan7/Exiled-Exchange-2/dev/renderer/public/data/en/";
    private const long MaxFileBytes = 12_000_000;

    private sealed class State { public string Hash { get; set; } = ""; public string AppVersion { get; set; } = ""; public bool Accepted { get; set; } public string Reason { get; set; } = ""; public DateTime CheckedUtc { get; set; } }

    private static string StatePath => Path.Combine(AppPaths.Root, "trade-data-state.json");

    private static State LoadState()
    {
        try { return File.Exists(StatePath) ? JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath)) ?? new() : new(); } catch { return new(); }
    }
    private static void SaveState(State s) { try { File.WriteAllText(StatePath, JsonSerializer.Serialize(s)); } catch { } }

    public static async Task<UpdateOutcome> UpdateAsync(SafeDownloader http, CancellationToken ct)
    {
        try
        {
            var state = LoadState();
            // A new version of the app may bring newer bundled data than a copy downloaded earlier: start again from the bundled data.
            if (state.AppVersion != AppInfo.Version)
            {
                try { if (Directory.Exists(StatDatabase.UpdatedDir)) Directory.Delete(StatDatabase.UpdatedDir, true); } catch { }
                state = new State { AppVersion = AppInfo.Version };
            }

            var stats = await http.GetStringAsync(new Uri(BaseUrl + "stats.ndjson"), MaxFileBytes, ct);
            var items = await http.GetStringAsync(new Uri(BaseUrl + "items.ndjson"), MaxFileBytes, ct);
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stats + "\n--\n" + items)));
            if (state.Hash == hash) return new(UpdateKind.Unchanged, state.Accepted ? "Already using the latest trade data." : "The newest trade data was checked before and is not usable yet: " + state.Reason);

            var staging = StatDatabase.UpdatedDir + ".candidate";
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            Directory.CreateDirectory(staging);
            try
            {
                File.WriteAllText(Path.Combine(staging, "stats.ndjson"), stats);
                var (bases, tags) = DeriveLists(items);
                File.WriteAllText(Path.Combine(staging, "bases.json"), JsonSerializer.Serialize(bases));
                File.WriteAllText(Path.Combine(staging, "trade_tags.json"), JsonSerializer.Serialize(tags));
                File.WriteAllText(Path.Combine(staging, PoE2Modpack.PriceCheck.ItemIcons.FileName), JsonSerializer.Serialize(PoE2Modpack.PriceCheck.ItemIcons.Derive(items)));
                foreach (var keep in new[] { "golden-lines.json", "LICENSE-ExiledExchange2.txt" })
                    if (File.Exists(Path.Combine(StatDatabase.DataDir, keep))) File.Copy(Path.Combine(StatDatabase.DataDir, keep), Path.Combine(staging, keep), true);

                var gate = StatDataGate.Evaluate(StatDatabase.Load(staging), StatDatabase.Load(), StatDataGate.LoadGolden());
                state.Hash = hash; state.Accepted = gate.Accepted; state.Reason = gate.Reason; state.CheckedUtc = DateTime.UtcNow;
                SaveState(state);
                if (!gate.Accepted)
                {
                    AppLog.Write("update", "new trade data not used: " + gate.Reason);
                    return new(UpdateKind.Rejected, "Newer trade data exists but was not used: " + gate.Reason + ".");
                }
                var old = StatDatabase.UpdatedDir + ".old";
                if (Directory.Exists(old)) Directory.Delete(old, true);
                if (Directory.Exists(StatDatabase.UpdatedDir)) Directory.Move(StatDatabase.UpdatedDir, old);
                Directory.CreateDirectory(Path.GetDirectoryName(StatDatabase.UpdatedDir)!);
                Directory.Move(staging, StatDatabase.UpdatedDir);
                try { if (Directory.Exists(old)) Directory.Delete(old, true); } catch { }
                AppLog.Write("update", "trade data updated: " + gate.Reason);
                return new(UpdateKind.Updated, "Trade data updated (" + gate.Reason + "). It is used from the next price check after restarting the app.");
            }
            finally { try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { } }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppLog.Write("update", "trade data check failed: " + ex.Message);
            return new(UpdateKind.Failed, "Could not check for trade data: " + ex.Message);
        }
    }

    /// <summary>The item base list and the currency/gem tag list, derived from the project's item list exactly as the bundled copies were.</summary>
    public static (List<string> Bases, Dictionary<string, string> Tags) DeriveLists(string itemsNdjson)
    {
        var bases = new List<string>(); var seen = new HashSet<string>();
        var tags = new Dictionary<string, string>();
        foreach (var line in itemsNdjson.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String) continue;
                var name = n.GetString()!;
                if (r.TryGetProperty("namespace", out var ns) && ns.GetString() == "ITEM" && seen.Add(name)) bases.Add(name);
                if (r.TryGetProperty("tradeTag", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() is { Length: > 0 } tag) tags[name] = tag;
            }
            catch (JsonException) { }
        }
        return (bases, tags);
    }
}
