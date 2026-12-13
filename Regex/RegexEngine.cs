using System.Text;
using System.Text.RegularExpressions;

namespace PoE2Modpack.RegexTools;

/// <summary>Text is the main line with '#' for the rolled number. Extra = other lines shown with the same mod.
/// Kind: prefix | suffix | base.</summary>
public sealed record ModEntry(string Id, string Text, string Category, bool Verified,
    IReadOnlyList<string>? Extra = null, int? TierMin = null, int? TierMax = null, string Kind = "",
    IReadOnlyList<ModEntry>? Members = null)
{
    /// <summary>True for an entry that stands for several mods at once (such as "+# to Level of all Skills (any type)").</summary>
    public bool IsGroup => Members is { Count: > 0 };

    public IEnumerable<string> AllLines => Extra is null ? new[] { Text } : Extra.Prepend(Text);
}
/// <summary>A chosen mod. Min applies only to mods whose text contains '#'.</summary>
public sealed record Selection(ModEntry Mod, int? Min);
public sealed record BuildResult(IReadOnlyList<string> Chunks, IReadOnlyList<string> Warnings);

public enum MatchMode { Any, All }

/// <summary>
/// Original implementation: builds short in-game search strings for a set of chosen mods.
/// Self-tests every result with .NET Regex; the game's own engine may differ in edge cases.
/// </summary>
public static class RegexEngine
{
    public const int DefaultLimit = 250;   // unverified for PoE 2; confirm in game

    /// <summary>Generic item text a pattern must not match (property lines etc.). Wording is an assumption; verify in game.</summary>
    public static readonly string[] GenericNoise =
    {
        "Item Level", "Requires: Level", "Armour", "Evasion", "Energy Shield", "Quality", "Sockets", "Rarity",
        "Movement Speed", "Physical Damage", "Critical Hit Chance", "Attacks per Second", "Spirit"
    };

    // ---- numbers -----------------------------------------------------------
    /// <summary>Regex group matching any non-negative integer >= n (no leading zeros). Exhaustively tested.</summary>
    public static string AtLeast(int n)
    {
        var s = Math.Max(0, n).ToString();
        int len = s.Length;
        var alts = new List<string>();
        for (int i = 0; i < len; i++)
        {
            int d = s[i] - '0';
            if (d >= 9) continue;
            int lo = d + 1;
            string cls = lo == 9 ? "9" : $"[{lo}-9]";
            alts.Add(s[..i] + cls + string.Concat(Enumerable.Repeat("[0-9]", len - i - 1)));
        }
        alts.Add(s);
        alts.Add("[1-9]" + string.Concat(Enumerable.Repeat("[0-9]", len)) + "[0-9]*");
        return "(" + string.Join("|", alts) + ")";
    }

    // ---- text --------------------------------------------------------------
    public static string Escape(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s) { if ("\\.^$|?*+()[]{}".Contains(ch)) sb.Append('\\'); sb.Append(ch); }
        return sb.ToString();
    }

    private static string Concrete(string text, int v = 7) => text.Replace("#", v.ToString());
    private static readonly Regex NumberOrHash = new(@"-?\d+(?:\.\d+)?|#", RegexOptions.Compiled);
    /// <summary>Text with every number (or '#') masked, so "deal 6% reduced" and "deal #% reduced" count as the same mod text.</summary>
    private static string Mask(string text) => NumberOrHash.Replace(text, "#");
    private static string Literal(string s) => string.Join("[0-9]+", s.ToLowerInvariant().Split('#').Select(Escape));

    /// <summary>Shortest fragment (lowercased, never containing '#') that appears in none of <paramref name="others"/>.
    /// Pass 1: no spaces. Pass 2: inner spaces allowed (result needs quoting). Pass 3: end-of-line anchor ($).
    /// Pass 4: start-of-line anchor (^). Anchors are only offered where they are meaningful.</summary>
    private static string? ShortestUnique(string text, IReadOnlyList<string> others, bool allowStart, bool allowEnd)
    {
        var t = text.ToLowerInvariant();
        for (int pass = 0; pass < 2; pass++)
            for (int len = 3; len <= t.Length; len++)
                for (int i = 0; i + len <= t.Length; i++)
                {
                    var c = t.Substring(i, len);
                    if (c.Contains('#')) continue;
                    if (pass == 0 ? c.Contains(' ') : (c[0] == ' ' || c[^1] == ' ')) continue;
                    if (!others.Any(o => o.Contains(c))) return Escape(c);
                }
        if (allowEnd)
            for (int len = 3; len <= t.Length; len++)
            {
                var c = t[^len..];
                if (c.Contains('#') || c[0] == ' ') continue;
                if (!others.Any(o => o.EndsWith(c))) return Escape(c) + "$";
            }
        if (allowStart)
            for (int len = 3; len <= t.Length; len++)
            {
                var c = t[..len];
                if (c.Contains('#') || c[^1] == ' ') continue;
                if (!others.Any(o => o.StartsWith(c))) return "^" + Escape(c);
            }
        return null;
    }

    public static string Fragment(Selection sel, IReadOnlyList<ModEntry> pool, IReadOnlyList<string> noise, List<string> warnings)
    {
        if (sel.Mod.IsGroup) return GroupFragment(sel, pool, noise, warnings);
        var ownMask = Mask(sel.Mod.Text).ToLowerInvariant();
        var others = pool.Where(m => !ReferenceEquals(m, sel.Mod)).SelectMany(m => m.AllLines)
                         .Concat(noise).Where(l => Mask(l).ToLowerInvariant() != ownMask)   // same text with other numbers is not a conflict
                         .Select(l => Concrete(l).ToLowerInvariant()).ToList();
        var text = sel.Mod.Text;
        int hash = text.IndexOf('#');
        string frag;

        if (hash < 0 || sel.Min is null)
        {
            var f0 = ShortestUnique(text, others, true, true);
            if (f0 is null) warnings.Add($"No short unique pattern for \"{text}\"; using its full text, anchored to the whole line.");
            // Full text, anchored to the start and end of the line so longer lines that merely contain it do not match.
            frag = f0 ?? "^" + Literal(text) + "$";
        }
        else
        {
            string pre = text[..hash], post = text[(hash + 1)..];
            string num = AtLeast(sel.Min.Value);
            string guard = pre.Length > 0 ? Escape(pre[^1].ToString()) : "";
            if (pre.Length == 0) warnings.Add($"\"{text}\": number is first on the line, so e.g. >=5 could also match 15. Check manually.");

            if (post.Trim().Length > 0)
                frag = guard + num + ".*" + (ShortestUnique(post, others, false, true) ?? Literal(post.Trim()));
            else
                frag = (ShortestUnique(pre, others, true, false) ?? Literal(pre.Trim())) + ".*" + guard + num;
        }
        if (frag.EndsWith('$') && !frag.EndsWith("\\$") || frag.StartsWith('^'))
            warnings.Add("Some patterns use a line anchor (^ or $). Test them in game: lines with suffixes like (rune) may not match.");
        return frag;
    }

    // ---- groups ("any skill level") ----------------------------------------
    private const string SkillLevelMarker = "to level of all";

    /// <summary>One entry that stands for every skill-level mod ("+N to Level of all X Skills") in the pool, whatever the skill type and
    /// whether it is a prefix or a suffix (in 1.0 the spell ones are prefixes on weapons and suffixes on jewellery, and the game's text does
    /// not tell them apart). Null when the pool has fewer than two of them (a group would add nothing).</summary>
    public static ModEntry? SkillLevelGroup(IReadOnlyList<ModEntry> pool)
    {
        var members = pool.Where(m => m.Kind is "prefix" or "suffix" && m.AllLines.Any(l => l.Contains(SkillLevelMarker, StringComparison.OrdinalIgnoreCase))).ToList();
        if (members.Count < 2) return null;
        return new ModEntry("group:skill-levels", "+# to Level of all Skills (any type)", members[0].Category, true,
            new[] { "Matches any \"+# to Level of all … Skills\" modifier, whatever the skill type. The minimum applies to the level bonus." },
            null, null, "group", members);
    }

    /// <summary>The shortest text that appears in every line of every member and in no other line of the pool (or in the generic noise),
    /// so one short pattern covers the whole group. Falls back to one pattern per member when no such text exists.</summary>
    public static string GroupFragment(Selection sel, IReadOnlyList<ModEntry> pool, IReadOnlyList<string> noise, List<string> warnings)
    {
        var members = sel.Mod.Members!;
        var inside = members.SelectMany(m => m.AllLines.Select(l => Concrete(l, m.TierMax ?? 7).ToLowerInvariant())).ToList();
        var memberSet = new HashSet<ModEntry>(members, ReferenceEqualityComparer.Instance);
        var outside = pool.Where(m => !memberSet.Contains(m)).SelectMany(m => m.AllLines).Concat(noise).Select(l => Concrete(l).ToLowerInvariant()).ToList();

        // Prefer a distinctive piece of text (8+ characters): a 3-letter piece can be unique in our mod list and still hit other
        // item text in the game. Only if no such piece exists, accept a shorter one.
        string? common = null;
        var src = inside.OrderBy(l => l.Length).FirstOrDefault();
        if (src is not null)
            foreach (int minLen in new[] { 8, 3 })
                for (int pass = 0; pass < 2 && common is null; pass++)
                    for (int len = minLen; len <= src.Length && common is null; len++)
                        for (int i = 0; i + len <= src.Length; i++)
                        {
                            var c = src.Substring(i, len);
                            if (pass == 0 ? c.Contains(' ') : (c[0] == ' ' || c[^1] == ' ')) continue;
                            if (inside.All(l => l.Contains(c)) && !outside.Any(o => o.Contains(c))) { common = Escape(c); break; }
                        }

        if (common is null)
        {
            warnings.Add($"No single short pattern covers \"{sel.Mod.Text}\"; using one pattern per matching modifier instead, which is longer.");
            return string.Join("|", members.Select(m => Fragment(new Selection(m, null), pool, noise, warnings)).Distinct());
        }
        if (sel.Min is int min && min > 0)
        {
            if (inside.All(l => l.Length > 1 && l[0] == '+' && char.IsDigit(l[1]))) return @"\+" + AtLeast(min) + ".*" + common;
            warnings.Add($"\"{sel.Mod.Text}\": the minimum was ignored because not every matching line starts with +number.");
        }
        return common;
    }

    private static void SelfTestGroup(string f, Selection s, IReadOnlyList<ModEntry> pool, IReadOnlyList<string> noise, List<string> warnings)
    {
        try
        {
            var members = s.Mod.Members!;
            var rx = new Regex(f, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));
            var set = new HashSet<ModEntry>(members, ReferenceEqualityComparer.Instance);
            foreach (var m in members)
                foreach (var line in m.AllLines)
                {
                    var text = Concrete(line, m.TierMax ?? 7);
                    var lead = Regex.Match(text, @"^\+(\d+)");
                    bool expected = s.Min is not int min || (lead.Success && int.Parse(lead.Groups[1].Value) >= min);
                    if (rx.IsMatch(text) != expected)
                    { warnings.Add($"Self-test failed: pattern for \"{s.Mod.Text}\" {(expected ? "misses" : "wrongly matches")} \"{line}\"."); return; }
                }
            foreach (var o in pool.Where(m => !set.Contains(m)))
                if (o.AllLines.Any(l => rx.IsMatch(Concrete(l)))) { warnings.Add($"Pattern for \"{s.Mod.Text}\" also matches \"{o.Text}\"."); return; }
            if (noise.Any(n => rx.IsMatch(n))) warnings.Add($"Pattern for \"{s.Mod.Text}\" may also match generic item text.");
        }
        catch (ArgumentException ex) { warnings.Add($"Invalid pattern for \"{s.Mod.Text}\": {ex.Message}"); }
        catch (RegexMatchTimeoutException) { warnings.Add($"Pattern for \"{s.Mod.Text}\" is too slow to test."); }
    }

    // ---- fragments / terms ------------------------------------------------
    /// <summary>Builds one fragment per selection and self-tests each against the pool and the noise lines.</summary>
    public static IReadOnlyList<string> Fragments(IReadOnlyList<Selection> selections, IReadOnlyList<ModEntry> pool,
                                                  IReadOnlyList<string> noise, List<string> warnings)
    {
        var result = new List<string>();
        foreach (var s in selections)
        {
            var f = Fragment(s, pool, noise, warnings);
            result.Add(f);
            if (s.Mod.IsGroup) { SelfTestGroup(f, s, pool, noise, warnings); continue; }
            try
            {
                var rx = new Regex(f, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));
                int ok = s.Min ?? 50;
                var ownMask = Mask(s.Mod.Text);
                if (!rx.IsMatch(Concrete(s.Mod.Text, ok + 1)))
                    warnings.Add($"Self-test failed: pattern for \"{s.Mod.Text}\" does not match its own line.");
                if (s.Min is > 0 && rx.IsMatch(Concrete(s.Mod.Text, s.Min.Value - 1)))
                    warnings.Add($"Self-test failed: pattern for \"{s.Mod.Text}\" matches a value below the minimum.");
                foreach (var o in pool.Where(m => !ReferenceEquals(m, s.Mod)))
                    if (o.AllLines.Any(l => Mask(l) != ownMask && rx.IsMatch(Concrete(l))))
                        warnings.Add($"Pattern for \"{s.Mod.Text}\" also matches \"{o.Text}\".");
                if (noise.Any(n => rx.IsMatch(n)))
                    warnings.Add($"Pattern for \"{s.Mod.Text}\" may also match generic item text.");
            }
            catch (ArgumentException ex) { warnings.Add($"Invalid pattern for \"{s.Mod.Text}\": {ex.Message}"); }
        catch (RegexMatchTimeoutException) { warnings.Add($"Pattern for \"{s.Mod.Text}\" is too slow to test."); }
        }
        return result;
    }

    /// <summary>Any = a|b|c in one term. All = each fragment its own term. Exclude = "!a|b" (negation, unverified in game).</summary>
    public enum TermKind { Any, All, Exclude }
    public sealed record Term(IReadOnlyList<string> Fragments, TermKind Kind);

    private static string Quote(string s) => s.Contains(' ') ? "\"" + s + "\"" : s;

    private static string Render(IEnumerable<Term> terms) => string.Join(" ", terms.SelectMany(t => t.Kind switch
    {
        TermKind.All => t.Fragments.Select(Quote),
        TermKind.Exclude => new[] { Quote("!" + string.Join("|", t.Fragments)) },
        _ => new[] { Quote(string.Join("|", t.Fragments)) }
    }));

    /// <summary>Joins terms with spaces (AND). If too long, splits the biggest "Any" term into several searches.</summary>
    public static BuildResult Assemble(IReadOnlyList<Term> terms, IReadOnlyList<string> warnings, int limit = DefaultLimit)
    {
        var warns = warnings.ToList();
        terms = terms.Where(t => t.Fragments.Count > 0).ToList();
        if (terms.Count == 0) return new BuildResult(Array.Empty<string>(), warns);

        var whole = Render(terms);
        if (whole.Length <= limit) return new BuildResult(new[] { whole }, warns);

        int idx = -1, best = 1;
        for (int i = 0; i < terms.Count; i++)
            if (terms[i].Kind == TermKind.Any && terms[i].Fragments.Count > best) { idx = i; best = terms[i].Fragments.Count; }
        if (idx < 0)
        {
            warns.Add($"Result is {whole.Length} characters; the limit is about {limit}. Select fewer entries.");
            return new BuildResult(new[] { whole }, warns);
        }

        var chunks = new List<string>();
        var frags = terms[idx].Fragments;
        var cur = new List<string>();
        string Make(List<string> f) => Render(terms.Select((t, i) => i == idx ? new Term(f, TermKind.Any) : t));
        foreach (var f in frags)
        {
            if (cur.Count > 0 && Make(cur.Append(f).ToList()).Length > limit) { chunks.Add(Make(cur)); cur = new List<string>(); }
            cur.Add(f);
        }
        if (cur.Count > 0) chunks.Add(Make(cur));
        if (chunks.Any(c => c.Length > limit)) warns.Add($"Some searches still exceed {limit} characters. Select fewer entries.");
        else warns.Add($"Split into {chunks.Count} searches to stay under {limit} characters; use them one after another.");
        return new BuildResult(chunks, warns);
    }
}
