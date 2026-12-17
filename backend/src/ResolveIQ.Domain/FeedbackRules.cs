namespace ResolveIQ.Domain;

public static class FeedbackRules
{
    public static IReadOnlyList<string> Validate(
        FeedbackOutcome outcome, string? rootCause, string? resolution, bool verifiedByHuman, IReadOnlyCollection<AttemptedStep>? attempts)
    {
        var errors = new List<string>();
        if (outcome == FeedbackOutcome.Worked)
        {
            if (string.IsNullOrWhiteSpace(rootCause)) errors.Add("A 'Worked' outcome requires a root cause.");
            if (string.IsNullOrWhiteSpace(resolution)) errors.Add("A 'Worked' outcome requires the resolution that was applied.");
            if (!verifiedByHuman) errors.Add("A 'Worked' outcome requires explicit human confirmation (verifiedByHuman = true).");
        }
        if (outcome == FeedbackOutcome.PartiallyWorked && string.IsNullOrWhiteSpace(resolution))
            errors.Add("A 'PartiallyWorked' outcome requires a description of what was applied.");
        if (outcome == FeedbackOutcome.Failed && string.IsNullOrWhiteSpace(resolution) && (attempts is null || attempts.Count == 0))
            errors.Add("A 'Failed' outcome requires the attempted resolution or at least one attempted step.");
        if (attempts is not null && attempts.Any(a => string.IsNullOrWhiteSpace(a.Description)))
            errors.Add("Attempted steps must have a description.");
        if (attempts is not null && attempts.Count > 25) errors.Add("At most 25 attempted steps are allowed.");
        foreach (var (name, value) in new[] { ("rootCause", rootCause), ("resolution", resolution) })
            if (value is { Length: > 4000 }) errors.Add($"{name} must be 4000 characters or fewer.");
        return errors;
    }

    public static bool IsVerifiedResolution(ResolutionFeedback f) =>
        f.Outcome == FeedbackOutcome.Worked && f.VerifiedByHuman &&
        !string.IsNullOrWhiteSpace(f.RootCause) && !string.IsNullOrWhiteSpace(f.Resolution);

    /// <summary>Only human-confirmed feedback is eligible to be written to experiential memory (with its true status).</summary>
    public static bool IsEligibleForMemory(ResolutionFeedback f) => f.VerifiedByHuman;

    public static MemoryRecordStatus MemoryStatusFor(ResolutionFeedback f) => f.Outcome switch
    {
        FeedbackOutcome.Worked when IsVerifiedResolution(f) => MemoryRecordStatus.Verified,
        FeedbackOutcome.Failed => MemoryRecordStatus.Failed,
        _ => MemoryRecordStatus.Unresolved,
    };

    public static IncidentStatus NextIncidentStatus(IncidentStatus current, FeedbackOutcome outcome) => outcome switch
    {
        FeedbackOutcome.Worked => IncidentStatus.Resolved,
        FeedbackOutcome.Failed when current == IncidentStatus.Resolved => IncidentStatus.Reopened,
        FeedbackOutcome.Failed => IncidentStatus.Unresolved,
        _ when current == IncidentStatus.Resolved => IncidentStatus.Reopened,
        _ => IncidentStatus.Investigating,
    };
}
