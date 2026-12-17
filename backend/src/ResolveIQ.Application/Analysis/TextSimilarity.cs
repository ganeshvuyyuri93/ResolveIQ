using System.Text.RegularExpressions;

namespace ResolveIQ.Application.Analysis;

public static partial class TextSimilarity
{
    private static readonly HashSet<string> Stop =
    [
        "the", "and", "for", "with", "from", "this", "that", "after", "before", "into", "then", "service", "check",
        "verify", "inspect", "review", "previously", "useful", "not", "was", "were", "are", "its", "any", "all", "only",
    ];

    [GeneratedRegex(@"[a-z0-9]+")]
    private static partial Regex Word();

    public static HashSet<string> Tokens(string? s) =>
        string.IsNullOrWhiteSpace(s) ? [] :
        Word().Matches(s.ToLowerInvariant()).Select(m => Stem(m.Value)).Where(t => t.Length > 2 && !Stop.Contains(t)).ToHashSet();

    /// <summary>Overlap coefficient on content tokens: |A∩B| / min(|A|,|B|).</summary>
    public static double Overlap(string? a, string? b)
    {
        var ta = Tokens(a);
        var tb = Tokens(b);
        if (ta.Count == 0 || tb.Count == 0) return 0;
        return ta.Intersect(tb).Count() / (double)Math.Min(ta.Count, tb.Count);
    }

    public static bool Resembles(string? candidate, string? reference) =>
        Overlap(candidate, reference) >= 0.6 || SameRemedialAction(candidate, reference);

    private static readonly HashSet<string> RemedialVerbs =
        ["restart", "reboot", "recycle", "reinstall", "rollback", "roll", "reset", "flush", "clear", "kill", "bounce"];

    /// <summary>True when both texts lead with the same blunt remedial verb (e.g. "Restart ..."), which is
    /// how a previously failed fix most often reappears in new guidance with different wording.</summary>
    private static bool SameRemedialAction(string? a, string? b)
    {
        var va = LeadingVerb(a);
        return va is not null && RemedialVerbs.Contains(va) && va == LeadingVerb(b);
    }

    private static string? LeadingVerb(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null : Word().Matches(s.ToLowerInvariant()).Select(m => m.Value).FirstOrDefault();

    [GeneratedRegex(@"(?i)\b(redeploy|deploy|correct|change|install|reinstall|update|upgrade|set|modify|edit|restart|recycle|reboot|re-?enable|enable publishing|re-?create|apply|rebuild)\b")]
    private static partial Regex ChangeVerb();

    public static bool IsChangeAction(string? s) => !string.IsNullOrWhiteSpace(s) && ChangeVerb().IsMatch(s);

    private static string Stem(string w)
    {
        foreach (var suffix in new[] { "ing", "ed", "es", "s" })
            if (w.Length > suffix.Length + 3 && w.EndsWith(suffix, StringComparison.Ordinal)) return w[..^suffix.Length];
        return w;
    }
}
