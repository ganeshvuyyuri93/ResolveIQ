namespace ResolveIQ.Domain;

public enum IncidentStatus { New, Investigating, Resolved, Unresolved, Reopened }

public enum MemorySyncStatus { NotEligible, Pending, Synced, Failed }

public enum ConfidenceLabel { Low, Medium, High }

public enum FeedbackOutcome { Worked, Failed, PartiallyWorked, Unknown }

public enum AttemptOutcome { Worked, Failed, Useful, NotUseful, Unknown }

public enum OutboxStatus { Pending, Succeeded, Failed, Skipped }

/// <summary>Status label written into memory narratives so recall consumers can tell verified facts from failures.</summary>
public enum MemoryRecordStatus { Verified, Failed, Superseded, Unresolved }

public enum MemoryState { Disabled, Used, NoRelevantMemory, Unavailable }

public enum EvidenceStrength { Strong, Moderate, Weak }

public enum ProvenanceStatus { LocalVerified, LocalUnverified, Superseded, NotFoundLocally }
