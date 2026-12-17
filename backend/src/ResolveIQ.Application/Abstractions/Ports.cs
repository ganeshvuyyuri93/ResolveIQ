using Microsoft.EntityFrameworkCore;
using ResolveIQ.Application.Logs;
using ResolveIQ.Domain;

namespace ResolveIQ.Application.Abstractions;

public interface IAppDbContext
{
    DbSet<Incident> Incidents { get; }
    DbSet<Investigation> Investigations { get; }
    DbSet<ResolutionFeedback> Feedback { get; }
    DbSet<MemoryOutboxItem> MemoryOutbox { get; }
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>Ambient correlation ID for structured logs and provider audit lines.</summary>
public interface ICorrelationContext
{
    string CorrelationId { get; }
}

public sealed class StaticCorrelationContext(string id = "none") : ICorrelationContext
{
    public string CorrelationId { get; } = id;
}

// ---------------- Memory port ----------------

public static class MemoryModes
{
    public const string Live = "live";
    public const string OfflineSimulation = "offline-simulation";
}

public sealed record MemoryQuery(string Query, int MaxResults, string? IncidentReference);

public sealed record RecalledMemory(string Text, string? Id, double? Score, string RawJson);

public sealed record MemoryRecallResult(bool Success, IReadOnlyList<RecalledMemory> Items, long LatencyMs, string? Error)
{
    public static MemoryRecallResult Failed(string error, long latencyMs) => new(false, [], latencyMs, error);
}

public sealed record MemoryRetainRequest(
    string DocumentId, string Narrative, IReadOnlyList<string> Tags, IReadOnlyDictionary<string, string> Metadata, string IncidentReference);

public sealed record MemoryRetainResult(bool Success, string? MemoryId, bool Transient, string? Error, long LatencyMs);

public sealed record MemoryReflectResult(bool Success, string Text, long LatencyMs, string? Error);

public sealed record MemoryToolSummary(string Operation, string ToolName, IReadOnlyList<string> Parameters, IReadOnlyList<string> RequiredParameters);

public sealed record MemoryHealth(
    string Mode, bool Configured, bool Connected, string? Error, IReadOnlyList<string> AvailableTools, IReadOnlyList<MemoryToolSummary> Mapping, string? Endpoint);

public interface IHindsightMemoryService
{
    /// <summary>"live" or "offline-simulation".</summary>
    string Mode { get; }
    Task<MemoryRecallResult> RecallAsync(MemoryQuery query, CancellationToken ct);
    Task<MemoryRetainResult> RetainVerifiedOutcomeAsync(MemoryRetainRequest request, CancellationToken ct);
    Task<MemoryReflectResult> ReflectAsync(string question, CancellationToken ct);
    Task<MemoryHealth> CheckHealthAsync(CancellationToken ct);
}

// ---------------- LLM port ----------------

public sealed record IncidentContext(
    string Reference,
    string Title,
    string Application,
    string Environment,
    string Platform,
    LogAnalysis Analysis,
    string LogExcerpt);

public sealed record LlmAnalysisOutput(AnalysisResult Result, string Provider, string ModelId, string PromptVersion, int UnsupportedCitationsRemoved, string? Note);

public enum LlmFailureKind { NotConfigured, Unauthorized, RateLimited, ServerError, Timeout, InvalidOutput, BadRequest, Network }

public sealed class LlmProviderException(LlmFailureKind kind, string message, Exception? inner = null) : Exception(message, inner)
{
    public LlmFailureKind Kind { get; } = kind;
}

public interface ILlmAnalysisService
{
    string Provider { get; }
    string ModelId { get; }
    bool IsConfigured { get; }
    Task<LlmAnalysisOutput> AnalyzeAsync(IncidentContext context, IReadOnlyList<MemoryEvidence> evidence, CancellationToken ct);
    Task<(bool Ok, string? Error)> ProbeAsync(CancellationToken ct);
}
