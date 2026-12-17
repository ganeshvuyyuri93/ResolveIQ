using ResolveIQ.Application.Dtos;
using ResolveIQ.Application.Logs;
using ResolveIQ.Domain;

namespace ResolveIQ.Application.Services;

public static class Mapping
{
    public static IncidentSummaryDto ToSummary(this Incident i) => new(
        i.Id, i.Reference, i.Title, i.Application, i.Environment, i.Component, i.ErrorType, i.ErrorCode, i.Fingerprint,
        i.Summary, i.Status, i.MemorySyncStatus, i.CurrentFeedback?.Outcome.ToString(), i.IsSynthetic, i.CreatedAtUtc);

    public static FeedbackDto ToDto(this ResolutionFeedback f) => new(
        f.Id, f.Version, f.SubmittedAtUtc, f.RootCause, f.Resolution, f.Outcome, f.VerifiedByHuman, f.AttemptedSteps,
        f.EnvironmentNotes, f.CorrectionOfFeedbackId, f.SupersededByFeedbackId, f.IsCurrent);

    public static InvestigationDto ToDto(this Investigation v) => new(
        v.Id, v.IncidentId, v.Provider, v.ModelId, v.PromptVersion, v.MemoryEnabled, v.MemoryState, v.MemoryMode,
        v.MemoryError, v.CreatedAtUtc, v.LatencyMs, v.MemoryLatencyMs, v.Degraded, v.DegradedReason,
        v.UnsupportedCitationsRemoved, v.Result, v.Evidence);

    public static IncidentDetailDto ToDetail(this Incident i, IEnumerable<MemoryOutboxItem>? outbox = null)
    {
        var warnings = new List<string> { LogSanitizer.RedactionWarning };
        if (i.SuspiciousInstructionCount > 0)
            warnings.Add($"Log contained {i.SuspiciousInstructionCount} instruction-like phrase(s); treated as data and ignored.");
        if (i.IsSynthetic) warnings.Add("Synthetic demo incident — not real production data.");
        return new IncidentDetailDto(
            i.Id, i.Reference, i.Title, i.Application, i.Environment, i.Platform, i.Component, i.OccurredAtUtc, i.CreatedAtUtc,
            i.RawLogStorage, i.ErrorType, i.ErrorCode, i.Fingerprint, i.StackFrameFamily, i.RuntimeVersion, i.Summary,
            i.Signatures, i.UncertainFields, i.RedactionCount, i.SuspiciousInstructionCount, warnings, i.Status,
            i.MemorySyncStatus, i.IsSynthetic,
            i.Investigations.OrderByDescending(v => v.CreatedAtUtc).Select(v => v.ToDto()).ToList(),
            i.Feedback.OrderByDescending(f => f.Version).Select(f => f.ToDto()).ToList(),
            (outbox ?? []).OrderByDescending(o => o.FeedbackVersion)
                .Select(o => new OutboxDto(o.Id, o.FeedbackVersion, o.Status, o.Attempts, o.LastError, o.NextAttemptAtUtc, o.CompletedAtUtc))
                .ToList());
    }
}
