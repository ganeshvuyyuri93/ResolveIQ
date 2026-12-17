namespace ResolveIQ.Domain;

public class ResolutionFeedback
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid IncidentId { get; set; }
    public int Version { get; set; } = 1;
    public DateTime SubmittedAtUtc { get; set; } = DateTime.UtcNow;
    public string RootCause { get; set; } = string.Empty;
    public string Resolution { get; set; } = string.Empty;
    public FeedbackOutcome Outcome { get; set; } = FeedbackOutcome.Unknown;
    public bool VerifiedByHuman { get; set; }
    public List<AttemptedStep> AttemptedSteps { get; set; } = [];
    public string EnvironmentNotes { get; set; } = string.Empty;
    public Guid? CorrectionOfFeedbackId { get; set; }
    public Guid? SupersededByFeedbackId { get; set; }

    public bool IsCurrent => SupersededByFeedbackId is null;

    /// <summary>True only for a human-confirmed working resolution with the required facts.</summary>
    public bool IsVerifiedResolution => IsCurrent && FeedbackRules.IsVerifiedResolution(this);
}

public record AttemptedStep(string Description, AttemptOutcome Outcome);

public class MemoryOutboxItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid IncidentId { get; set; }
    public Guid FeedbackId { get; set; }
    public int FeedbackVersion { get; set; }
    public string Operation { get; set; } = "retain";

    /// <summary>Incident ID + feedback version + operation. Unique; prevents duplicate logical memory writes.</summary>
    public string IdempotencyKey { get; set; } = string.Empty;

    public string Payload { get; set; } = string.Empty;
    public string PayloadHash { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = [];
    public OutboxStatus Status { get; set; } = OutboxStatus.Pending;
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public string? MemoryId { get; set; }
    public DateTime NextAttemptAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAtUtc { get; set; }
}
