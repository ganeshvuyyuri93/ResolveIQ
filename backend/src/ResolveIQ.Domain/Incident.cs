namespace ResolveIQ.Domain;

public class Incident
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Human-friendly identifier (e.g. INC-1042) used in memory narratives and citations.</summary>
    public string Reference { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;
    public string Application { get; set; } = string.Empty;
    public string Environment { get; set; } = string.Empty;
    public string Platform { get; set; } = string.Empty;
    public string Component { get; set; } = string.Empty;
    public DateTime? OccurredAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Sanitized (redacted, normalized, truncated) log text only. Raw logs are never stored.</summary>
    public string RawLogStorage { get; set; } = string.Empty;

    public string ErrorType { get; set; } = string.Empty;
    public string ErrorCode { get; set; } = string.Empty;
    public string Fingerprint { get; set; } = string.Empty;
    public string StackFrameFamily { get; set; } = string.Empty;
    public string RuntimeVersion { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public List<ExtractedSignature> Signatures { get; set; } = [];
    public List<string> UncertainFields { get; set; } = [];
    public int RedactionCount { get; set; }
    public int SuspiciousInstructionCount { get; set; }

    public IncidentStatus Status { get; set; } = IncidentStatus.New;
    public MemorySyncStatus MemorySyncStatus { get; set; } = MemorySyncStatus.NotEligible;
    public bool IsSynthetic { get; set; }

    public List<Investigation> Investigations { get; set; } = [];
    public List<ResolutionFeedback> Feedback { get; set; } = [];

    public ResolutionFeedback? CurrentFeedback =>
        Feedback.Where(f => f.IsCurrent).OrderByDescending(f => f.Version).FirstOrDefault();
}

public record ExtractedSignature(string Kind, string Code, string? Subject, string Line);
