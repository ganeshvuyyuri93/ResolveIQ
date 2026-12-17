using ResolveIQ.Domain;

namespace ResolveIQ.Application.Dtos;

public sealed class AnalyzeIncidentRequest
{
    public string? Title { get; set; }
    public string? Application { get; set; }
    public string? Environment { get; set; }
    public string? Platform { get; set; }
    public string? Component { get; set; }
    public DateTime? OccurredAtUtc { get; set; }
    public string? LogText { get; set; }
    public bool MemoryEnabled { get; set; } = true;

    /// <summary>Optional human reference such as INC-1043 (used by synthetic fixtures). Generated when omitted.</summary>
    public string? Reference { get; set; }

    public bool IsSynthetic { get; set; }
}

public sealed class AttemptedStepDto
{
    public string Description { get; set; } = string.Empty;
    public AttemptOutcome Outcome { get; set; } = AttemptOutcome.Unknown;
}

public sealed class FeedbackRequest
{
    public string? RootCause { get; set; }
    public string? Resolution { get; set; }
    public FeedbackOutcome Outcome { get; set; } = FeedbackOutcome.Unknown;
    public bool VerifiedByHuman { get; set; }
    public List<AttemptedStepDto> AttemptedSteps { get; set; } = [];
    public string? EnvironmentNotes { get; set; }
    public Guid? CorrectionOfFeedbackId { get; set; }
}

public sealed class ReanalyzeRequest
{
    public bool MemoryEnabled { get; set; } = true;
}

public sealed record FactDto(string Name, string Value);

public sealed record IncidentSummaryDto(
    Guid Id, string Reference, string Title, string Application, string Environment, string Component,
    string ErrorType, string ErrorCode, string Fingerprint, string Summary, IncidentStatus Status,
    MemorySyncStatus MemorySyncStatus, string? LatestOutcome, bool IsSynthetic, DateTime CreatedAtUtc);

public sealed record FeedbackDto(
    Guid Id, int Version, DateTime SubmittedAtUtc, string RootCause, string Resolution, FeedbackOutcome Outcome,
    bool VerifiedByHuman, IReadOnlyList<AttemptedStep> AttemptedSteps, string EnvironmentNotes,
    Guid? CorrectionOfFeedbackId, Guid? SupersededByFeedbackId, bool IsCurrent);

public sealed record InvestigationDto(
    Guid Id, Guid IncidentId, string Provider, string ModelId, string PromptVersion, bool MemoryEnabled,
    MemoryState MemoryState, string MemoryMode, string? MemoryError, DateTime CreatedAtUtc, long LatencyMs,
    long MemoryLatencyMs, bool Degraded, string? DegradedReason, int UnsupportedCitationsRemoved,
    AnalysisResult Result, IReadOnlyList<MemoryEvidence> Evidence);

public sealed record OutboxDto(Guid Id, int FeedbackVersion, OutboxStatus Status, int Attempts, string? LastError, DateTime NextAttemptAtUtc, DateTime? CompletedAtUtc);

public sealed record IncidentDetailDto(
    Guid Id, string Reference, string Title, string Application, string Environment, string Platform, string Component,
    DateTime? OccurredAtUtc, DateTime CreatedAtUtc, string SanitizedLog, string ErrorType, string ErrorCode,
    string Fingerprint, string StackFrameFamily, string RuntimeVersion, string Summary,
    IReadOnlyList<ExtractedSignature> Signatures, IReadOnlyList<string> UncertainFields, int RedactionCount,
    int SuspiciousInstructionCount, IReadOnlyList<string> Warnings, IncidentStatus Status, MemorySyncStatus MemorySyncStatus,
    bool IsSynthetic, IReadOnlyList<InvestigationDto> Investigations, IReadOnlyList<FeedbackDto> Feedback,
    IReadOnlyList<OutboxDto> MemoryWrites);

public sealed record AnalyzeResponse(IncidentDetailDto Incident, InvestigationDto Investigation);

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);

public sealed record ComparisonMetrics(
    string? TopHypothesis,
    IReadOnlyList<string> CitedIncidents,
    int RecalledCount,
    int UsedEvidenceCount,
    bool FailedFixRepeatedAsPrimary,
    long LatencyMs,
    MemoryState MemoryState,
    int UnsupportedCitationsRemoved);

public sealed record CompareResponse(
    IncidentDetailDto Incident, InvestigationDto MemoryOff, InvestigationDto MemoryOn,
    ComparisonMetrics OffMetrics, ComparisonMetrics OnMetrics, IReadOnlyList<string> KnownFailedAttempts);

public sealed record SimilarResponse(string Reference, MemoryState MemoryState, string MemoryMode, string? Error, long LatencyMs, IReadOnlyList<MemoryEvidence> Evidence);

public sealed record PatternIncidentDto(string Reference, Guid IncidentId, string Outcome, bool Verified, string RootCause, string Resolution, IReadOnlyList<string> FailedAttempts, int FeedbackVersion);

public sealed record PatternGroupDto(string Signature, string ErrorType, string ErrorCode, int Count, IReadOnlyList<PatternIncidentDto> Incidents);

public sealed record ReflectionDto(
    bool Requested, bool Available, string? Text, string Label, IReadOnlyList<string> CitedIncidents,
    IReadOnlyList<string> UnsupportedCitations, string MemoryMode, long LatencyMs, string? Error);

public sealed record InsightsResponse(IReadOnlyList<PatternGroupDto> Patterns, ReflectionDto Reflection, DateTime GeneratedAtUtc);
