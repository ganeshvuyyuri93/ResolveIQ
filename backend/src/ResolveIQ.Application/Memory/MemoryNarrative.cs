using System.Text;
using System.Text.RegularExpressions;
using ResolveIQ.Domain;

namespace ResolveIQ.Application.Memory;

public static partial class IncidentReferences
{
    [GeneratedRegex(@"\bINC-[A-Z0-9]{3,12}(?:-R\d{1,3})?\b", RegexOptions.IgnoreCase)]
    private static partial Regex RefPattern();

    [GeneratedRegex(@"(?i)feedback[ _-]?version\s*[:=]?\s*""?(?<v>\d+)")]
    private static partial Regex VersionPattern();

    public static IReadOnlyList<string> Extract(string? text) =>
        string.IsNullOrEmpty(text) ? [] :
        RefPattern().Matches(text).Select(m => m.Value.ToUpperInvariant()).Distinct().ToList();

    public static int? ExtractFeedbackVersion(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var m = VersionPattern().Match(text);
        if (m.Success) return int.Parse(m.Groups["v"].Value);
        var d = Regex.Match(text, @"(?i)resolveiq[-_:]INC-[A-Z0-9-]+?[-_:]v(?<v>\d+)");
        return d.Success ? int.Parse(d.Groups["v"].Value) : null;
    }

    public static string DocumentId(string reference, int version) => $"resolveiq-{reference}-v{version}";
}

/// <summary>Stable, human-readable narrative retained in Hindsight after human feedback. Facts only.</summary>
public static class MemoryNarrativeBuilder
{
    public static string Build(Incident incident, ResolutionFeedback feedback, ResolutionFeedback? superseded)
    {
        var status = FeedbackRules.MemoryStatusFor(feedback).ToString().ToLowerInvariant();
        var sb = new StringBuilder();
        sb.AppendLine($"ResolveIQ incident: {incident.Reference}");
        sb.AppendLine($"Title: {incident.Title}");
        if (incident.IsSynthetic) sb.AppendLine("Data: synthetic demo incident");
        sb.AppendLine($"Application: {Or(incident.Application)}");
        sb.AppendLine($"Component: {Or(incident.Component)}");
        sb.AppendLine($"Environment: {Or(incident.Environment)}; Platform: {Or(incident.Platform)}");
        if (!string.IsNullOrEmpty(incident.RuntimeVersion)) sb.AppendLine($"Runtime: {incident.RuntimeVersion}");
        sb.AppendLine($"Fingerprint: {incident.Fingerprint}");
        sb.AppendLine($"Error type: {incident.ErrorType}; Error code: {Or(incident.ErrorCode)}");
        sb.AppendLine($"Observed: {incident.Summary}");
        if (feedback.AttemptedSteps.Count > 0)
            sb.AppendLine("Attempted: " + string.Join("; ", feedback.AttemptedSteps.Select(a => $"{a.Description} ({Describe(a.Outcome)})")) + ".");
        var label = status == "verified" ? "Verified" : "Reported";
        if (!string.IsNullOrWhiteSpace(feedback.RootCause)) sb.AppendLine($"{label} root cause: {feedback.RootCause}");
        if (!string.IsNullOrWhiteSpace(feedback.Resolution)) sb.AppendLine($"{label} resolution: {feedback.Resolution}");
        sb.AppendLine($"Outcome: {feedback.Outcome}; {(feedback.VerifiedByHuman ? "confirmed by engineer" : "not confirmed")}.");
        sb.AppendLine($"Status: {status}");
        if (!string.IsNullOrWhiteSpace(feedback.EnvironmentNotes)) sb.AppendLine($"Environment notes: {feedback.EnvironmentNotes}");
        if (superseded is not null)
            sb.AppendLine($"Correction: supersedes feedback version {superseded.Version} (previous root cause '{superseded.RootCause}' is superseded and must not be treated as current).");
        sb.AppendLine("Caveats: Do not assume the same fix applies on other framework versions or environments without checking.");
        sb.Append($"Feedback version: {feedback.Version}");
        return sb.ToString();
    }

    public static IReadOnlyList<string> Tags(Incident incident, ResolutionFeedback feedback)
    {
        var tags = new List<string>
        {
            "resolveiq",
            $"incident:{incident.Reference}",
            $"status:{FeedbackRules.MemoryStatusFor(feedback).ToString().ToLowerInvariant()}",
            $"error-type:{incident.ErrorType}",
        };
        if (!string.IsNullOrEmpty(incident.ErrorCode)) tags.Add($"error-code:{incident.ErrorCode}");
        if (!string.IsNullOrEmpty(incident.Component)) tags.Add($"component:{incident.Component}");
        if (incident.IsSynthetic) tags.Add("synthetic");
        return tags;
    }

    private static string Or(string s) => string.IsNullOrWhiteSpace(s) ? "not specified" : s;

    private static string Describe(AttemptOutcome o) => o switch
    {
        AttemptOutcome.Worked => "worked",
        AttemptOutcome.Failed => "did not fix",
        AttemptOutcome.Useful => "useful",
        AttemptOutcome.NotUseful => "not useful",
        _ => "outcome unknown",
    };
}
