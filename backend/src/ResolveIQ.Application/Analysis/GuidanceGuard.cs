using ResolveIQ.Domain;

namespace ResolveIQ.Application.Analysis;

/// <summary>
/// Deterministic post-processing applied to every analysis (LLM or heuristic): demotes actions that previously failed in
/// validated incidents, links related incidents only from validated evidence, and records how memory influenced guidance.
/// </summary>
public static class GuidanceGuard
{
    public const int MaxSteps = 10;

    public static void Apply(AnalysisResult result, IReadOnlyList<MemoryEvidence> evidence)
    {
        var used = evidence.Where(e => e.UsedForGuidance).ToList();
        var failed = used.SelectMany(e => e.FailedAttempts.Select(f => (e.Reference, Attempt: f))).ToList();
        var demoted = new List<(string Reference, string Attempt)>();

        foreach (var step in result.DiagnosticSteps)
        {
            var match = failed.FirstOrDefault(f => TextSimilarity.Resembles(step.Description, f.Attempt));
            if (match.Reference is null) continue;
            step.PreviouslyFailedIn = match.Reference;
            if (!step.SafetyNote.Contains("did not fix", StringComparison.OrdinalIgnoreCase))
                step.SafetyNote = $"'{match.Attempt}' did not fix {match.Reference}; low priority. " + step.SafetyNote;
            demoted.Add(match);
        }

        result.DiagnosticSteps = result.DiagnosticSteps
            .Where(s => s.PreviouslyFailedIn is null)
            .Concat(result.DiagnosticSteps.Where(s => s.PreviouslyFailedIn is not null))
            .Take(MaxSteps)
            .ToList();
        for (var i = 0; i < result.DiagnosticSteps.Count; i++) result.DiagnosticSteps[i].Order = i + 1;

        result.RelatedIncidents = used.Select(e => new RelatedIncident
        {
            IncidentId = e.IncidentId,
            Reference = e.Reference,
            MatchReasons = e.MatchReasons,
            Differences = e.Differences,
            Outcome = e.Outcome ?? "Unknown",
            Verified = e.Verified,
            MemoryReference = e.MemoryId,
        }).ToList();

        foreach (var e in evidence)
        {
            if (!e.UsedForGuidance) { e.Influence = null; continue; }
            var parts = new List<string>();
            var hyp = result.Hypotheses.FirstOrDefault(h => Mentions(h.Title, e.Reference) || Mentions(h.Rationale, e.Reference) || h.SupportingEvidence.Any(s => Mentions(s, e.Reference)));
            if (hyp is not null) parts.Add($"Cited in hypothesis #{result.Hypotheses.IndexOf(hyp) + 1} \"{hyp.Title}\"");
            var step = result.DiagnosticSteps.FirstOrDefault(s => Mentions(s.Description, e.Reference));
            if (step is not null) parts.Add($"Shaped diagnostic step {step.Order}");
            foreach (var d in demoted.Where(d => d.Reference == e.Reference).Select(d => d.Attempt).Distinct())
                parts.Add($"Demoted previously failed action \"{d}\"");
            e.Influence = parts.Count > 0 ? string.Join("; ", parts) : "Provided as context to the analysis; not directly cited.";
        }
    }

    /// <summary>True when the first recommended step resembles any action known to have failed.</summary>
    public static bool FailedFixIsPrimary(AnalysisResult result, IEnumerable<string> knownFailedAttempts)
    {
        var first = result.DiagnosticSteps.OrderBy(s => s.Order).FirstOrDefault();
        if (first is null) return false;
        return first.PreviouslyFailedIn is not null || knownFailedAttempts.Any(f => TextSimilarity.Resembles(first.Description, f));
    }

    private static bool Mentions(string? text, string reference) =>
        text is not null && text.Contains(reference, StringComparison.OrdinalIgnoreCase);
}
