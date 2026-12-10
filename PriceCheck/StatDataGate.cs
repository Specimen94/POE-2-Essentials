using System.Text.Json;

namespace PoE2Modpack.PriceCheck;

public sealed record GateResult(bool Accepted, string Reason);

/// <summary>The checks a downloaded set of trade-stat data must pass before the app uses it. A wrong stat id does not fail loudly: it gives
/// plausible but wrong prices, so new data is installed only when it can be shown to keep working on lines the app is known to handle.</summary>
public static class StatDataGate
{
    /// <summary>Real item lines that must still be understood (taken from real item texts; see data/trade/golden-lines.json).</summary>
    public static IReadOnlyList<string> LoadGolden(string? dir = null)
    {
        var path = Path.Combine(dir ?? StatDatabase.DataDir, "golden-lines.json");
        try { return File.Exists(path) ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path)) ?? new() : new(); }
        catch (JsonException) { return new List<string>(); }
    }

    public static GateResult Evaluate(StatDatabase candidate, StatDatabase current, IReadOnlyList<string> golden)
    {
        if (golden.Count < 20) return new(false, "the built-in check lines are missing, so new data cannot be verified");
        if (candidate.Count == 0) return new(false, "no stats could be read from the download");
        if (candidate.UnsupportedGroups > 0)
            return new(false, $"{candidate.UnsupportedGroups} stat groups use selection rules ({string.Join(", ", candidate.UnsupportedStrategies)}) that this version of the app does not support yet; the next app update will");
        if (candidate.SkippedRows > Math.Max(5, candidate.Rows / 100)) return new(false, $"{candidate.SkippedRows} lines could not be read");
        if (candidate.Count < current.Count * 0.9) return new(false, $"much smaller than the current data ({candidate.Count} against {current.Count} stat texts)");
        if (candidate.BaseTypes.Count < current.BaseTypes.Count * 0.9) return new(false, "the list of item bases shrank by more than 10%");
        if (candidate.TradeTags.Count < current.TradeTags.Count * 0.9) return new(false, "the list of currency and gem tags shrank by more than 10%");

        var unresolved = golden.Where(g => !candidate.HasText(g)).ToList();
        if (unresolved.Count > 0) return new(false, $"{unresolved.Count} of {golden.Count} known item lines are no longer understood (for example \"{unresolved[0]}\")");

        int changed = golden.Count(g => candidate.IdSignature(g) != current.IdSignature(g));
        return new(true, changed == 0 ? "all check lines resolve to the same trade ids" : $"{changed} of {golden.Count} check lines now use different trade ids");
    }
}
