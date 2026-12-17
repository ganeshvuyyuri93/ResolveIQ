namespace ResolveIQ.Domain;

public class Investigation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid IncidentId { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string ModelId { get; set; } = string.Empty;
    public string PromptVersion { get; set; } = string.Empty;
    public bool MemoryEnabled { get; set; }
    public MemoryState MemoryState { get; set; }

    /// <summary>"live" (Hindsight MCP) or "offline-simulation"; empty when memory was disabled.</summary>
    public string MemoryMode { get; set; } = string.Empty;

    public string? MemoryError { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public long LatencyMs { get; set; }
    public long MemoryLatencyMs { get; set; }
    public bool Degraded { get; set; }
    public string? DegradedReason { get; set; }
    public int UnsupportedCitationsRemoved { get; set; }

    public AnalysisResult Result { get; set; } = new();
    public List<MemoryEvidence> Evidence { get; set; } = [];
}

public class AnalysisResult
{
    public string Summary { get; set; } = string.Empty;
    public List<Hypothesis> Hypotheses { get; set; } = [];
    public List<DiagnosticStep> DiagnosticSteps { get; set; } = [];
    public List<RelatedIncident> RelatedIncidents { get; set; } = [];
    public List<string> Limitations { get; set; } = [];
    public List<string> NeedsMoreInformation { get; set; } = [];
}

public class Hypothesis
{
    public string Title { get; set; } = string.Empty;
    public string Rationale { get; set; } = string.Empty;
    public ConfidenceLabel ConfidenceLabel { get; set; } = ConfidenceLabel.Low;
    public List<string> SupportingEvidence { get; set; } = [];
    public List<string> CounterEvidence { get; set; } = [];
}

public class DiagnosticStep
{
    public int Order { get; set; }
    public string Description { get; set; } = string.Empty;
    public string ExpectedObservation { get; set; } = string.Empty;
    public string SafetyNote { get; set; } = string.Empty;

    /// <summary>Set when this step resembles an attempt that previously failed in a cited incident.</summary>
    public string? PreviouslyFailedIn { get; set; }
}

public class RelatedIncident
{
    public Guid? IncidentId { get; set; }
    public string Reference { get; set; } = string.Empty;
    public List<string> MatchReasons { get; set; } = [];
    public List<string> Differences { get; set; } = [];
    public string Outcome { get; set; } = string.Empty;
    public bool Verified { get; set; }
    public string? MemoryReference { get; set; }
}

public class MemoryEvidence
{
    public string Reference { get; set; } = string.Empty;
    public Guid? IncidentId { get; set; }
    public string? MemoryId { get; set; }
    public string Snippet { get; set; } = string.Empty;
    public double? ProviderScore { get; set; }
    public ProvenanceStatus Provenance { get; set; }
    public string ProvenanceNote { get; set; } = string.Empty;
    public string? Outcome { get; set; }
    public bool Verified { get; set; }
    public int? CurrentFeedbackVersion { get; set; }
    public int? MemoryFeedbackVersion { get; set; }
    public string? RootCause { get; set; }
    public string? Resolution { get; set; }
    public List<string> FailedAttempts { get; set; } = [];
    public List<string> UsefulAttempts { get; set; } = [];
    public List<string> MatchReasons { get; set; } = [];
    public List<string> Differences { get; set; } = [];
    public EvidenceStrength Strength { get; set; }
    public bool UsedForGuidance { get; set; }
    public string? ExclusionReason { get; set; }
    public string? Influence { get; set; }
}
