using System.Globalization;

namespace PoE2Modpack.PriceCheck;

/// <summary>
/// Sliding-window limiter that follows the "X-Rate-Limit-Ip" rules the trade site sends ("max:period:penalty,..."),
/// separately per kind of request (search / fetch / exchange). It allows short bursts (a search followed straight away by a fetch)
/// and only waits when a window would be exceeded. This replaces a flat delay that made every request wait about 6 seconds.
/// </summary>
public sealed class RateLimiter
{
    public sealed record Rule(int Max, int PeriodSeconds, int PenaltySeconds);

    private sealed class State
    {
        public List<Rule> Rules = new() { new Rule(4, 10, 0) };   // conservative until the server tells us the real rules
        public List<DateTimeOffset> Sent = new();
        public DateTimeOffset BlockedUntil = DateTimeOffset.MinValue;
    }

    private readonly Dictionary<string, State> _states = new();
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <summary>Requests to leave free in every window, for other tools or the browser on the same connection.</summary>
    public int Headroom { get; set; } = 1;

    public RateLimiter(Func<DateTimeOffset>? now = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _delay = delay ?? ((d, ct) => Task.Delay(d, ct));
    }

    private State Get(string kind) => _states.TryGetValue(kind, out var s) ? s : _states[kind] = new State();

    public static IReadOnlyList<Rule> ParseRules(string? header)
    {
        var rules = new List<Rule>();
        foreach (var part in (header ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = part.Split(':');
            if (p.Length >= 2 && int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var max)
                && int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var period) && max > 0 && period > 0)
                rules.Add(new Rule(max, period, p.Length > 2 && int.TryParse(p[2], out var pen) ? pen : 0));
        }
        return rules;
    }

    /// <summary>How long a request of this kind has to wait right now (zero if it may go immediately).</summary>
    public TimeSpan NextDelay(string kind)
    {
        var s = Get(kind); var now = _now();
        var longest = s.Rules.Count == 0 ? 0 : s.Rules.Max(r => r.PeriodSeconds);
        s.Sent.RemoveAll(t => (now - t).TotalSeconds >= longest);

        var wait = s.BlockedUntil > now ? s.BlockedUntil - now : TimeSpan.Zero;
        foreach (var r in s.Rules)
        {
            var window = s.Sent.Where(t => (now - t).TotalSeconds < r.PeriodSeconds).OrderBy(t => t).ToList();
            int allowed = Math.Max(1, r.Max - Headroom);
            if (window.Count >= allowed)
            {
                var free = window[window.Count - allowed] + TimeSpan.FromSeconds(r.PeriodSeconds) - now;
                if (free > wait) wait = free;
            }
        }
        return wait;
    }

    public async Task WaitAsync(string kind, CancellationToken ct = default)
    {
        for (int i = 0; i < 20; i++)
        {
            var d = NextDelay(kind);
            if (d <= TimeSpan.Zero) break;
            await _delay(d, ct);
        }
        Get(kind).Sent.Add(_now());
    }

    /// <summary>Update the rules from response headers (rules like "8:10:60,15:60:120"; state like "1:10:0,3:60:0").</summary>
    public void Learn(string kind, string? rulesHeader, string? stateHeader)
    {
        var s = Get(kind);
        var rules = ParseRules(rulesHeader);
        if (rules.Count > 0) s.Rules = rules.ToList();
        foreach (var part in (stateHeader ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = part.Split(':');
            if (p.Length >= 3 && int.TryParse(p[2], out var restricted) && restricted > 0)
                Block(kind, TimeSpan.FromSeconds(restricted));
        }
    }

    public void Block(string kind, TimeSpan duration)
    {
        var s = Get(kind); var until = _now() + duration;
        if (until > s.BlockedUntil) s.BlockedUntil = until;
    }
}
