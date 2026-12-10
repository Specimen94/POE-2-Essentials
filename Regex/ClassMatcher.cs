using System.Text.RegularExpressions;

namespace PoE2Modpack.RegexTools;

/// <summary>Builds a short pattern matching every base type of one item class (e.g. "gloves|bracers|mitts|…")
/// by greedily choosing words that appear in no forbidden text. Simple classes are short; big ones are long.</summary>
public static class ClassMatcher
{
    public sealed record Result(string Pattern, int OtherBasesMatched);

    public static Result Build(IReadOnlyList<string> mine, IReadOnlyList<string> otherBases, IReadOnlyList<string> forbiddenLines)
    {
        var mineSet = new HashSet<string>(mine);
        var other = otherBases.Where(b => !mineSet.Contains(b)).Select(b => b.ToLowerInvariant()).ToList();
        var forbidden = forbiddenLines.Select(l => l.Replace("#", "7").ToLowerInvariant()).Concat(other).ToList();

        var words = mine.SelectMany(b => b.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.ToLowerInvariant()).Distinct())
                        .Where(w => w.Length >= 3).Distinct()
                        .Where(w => !forbidden.Any(f => f.Contains(w))).ToList();

        var uncovered = mine.Select(b => b.ToLowerInvariant()).Distinct().ToList();
        var frags = new List<string>();
        while (uncovered.Count > 0)
        {
            string? best = null; int bestN = 0;
            foreach (var w in words)
            {
                int n = uncovered.Count(b => b.Contains(w));
                if (n > bestN) { best = w; bestN = n; }
            }
            if (best is null) { frags.Add(RegexEngine.Escape(uncovered[0])); uncovered.RemoveAt(0); continue; }
            frags.Add(RegexEngine.Escape(best));
            var b2 = best;
            uncovered = uncovered.Where(b => !b.Contains(b2)).ToList();
        }
        var pattern = string.Join("|", frags);
        var rx = new Regex(pattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));
        return new Result(pattern, other.Count(o => rx.IsMatch(o)));
    }
}
