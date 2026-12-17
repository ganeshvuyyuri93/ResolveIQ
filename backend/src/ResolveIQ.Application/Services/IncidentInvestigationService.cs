using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ResolveIQ.Application.Abstractions;
using ResolveIQ.Application.Analysis;
using ResolveIQ.Application.Dtos;
using ResolveIQ.Application.Logs;
using ResolveIQ.Application.Memory;
using ResolveIQ.Domain;

namespace ResolveIQ.Application.Services;

public sealed partial class IncidentInvestigationService(
    IAppDbContext db,
    IHindsightMemoryService memory,
    ILlmAnalysisService llm,
    ResolveIqOptions options,
    ICorrelationContext correlation,
    ILogger<IncidentInvestigationService> logger)
{
    public async Task<AnalyzeResponse> AnalyzeAsync(AnalyzeIncidentRequest request, CancellationToken ct)
    {
        var incident = await CreateIncidentAsync(request, ct);
        var investigation = await InvestigateAsync(incident, request.MemoryEnabled, ct);
        return new AnalyzeResponse(await DetailAsync(incident.Id, ct), investigation.ToDto());
    }

    public async Task<AnalyzeResponse> ReanalyzeAsync(Guid incidentId, bool memoryEnabled, CancellationToken ct)
    {
        var incident = await LoadAsync(incidentId, ct);
        var investigation = await InvestigateAsync(incident, memoryEnabled, ct);
        return new AnalyzeResponse(await DetailAsync(incident.Id, ct), investigation.ToDto());
    }

    /// <summary>Runs the same incident with memory OFF and then ON, returning side-by-side metrics.</summary>
    public async Task<CompareResponse> CompareAsync(Guid incidentId, CancellationToken ct)
    {
        var incident = await LoadAsync(incidentId, ct);
        var off = await InvestigateAsync(incident, false, ct);
        var on = await InvestigateAsync(incident, true, ct);
        var failed = on.Evidence.Where(e => e.UsedForGuidance).SelectMany(e => e.FailedAttempts).Distinct().ToList();
        return new CompareResponse(await DetailAsync(incident.Id, ct), off.ToDto(), on.ToDto(),
            Metrics(off, failed), Metrics(on, failed), failed);
    }

    public async Task<CompareResponse> CreateAndCompareAsync(AnalyzeIncidentRequest request, CancellationToken ct)
    {
        var incident = await CreateIncidentAsync(request, ct);
        return await CompareAsync(incident.Id, ct);
    }

    public async Task<SimilarResponse> GetSimilarAsync(Guid incidentId, CancellationToken ct)
    {
        var incident = await LoadAsync(incidentId, ct);
        if (!options.MemoryEnabled)
            return new SimilarResponse(incident.Reference, MemoryState.Disabled, memory.Mode, "Memory is disabled by configuration (MEMORY_ENABLED=false).", 0, []);
        var (state, evidence, error, latency) = await RecallEvidenceAsync(incident, ct);
        return new SimilarResponse(incident.Reference, state, memory.Mode, error, latency, evidence);
    }

    public static ComparisonMetrics Metrics(Investigation v, IReadOnlyList<string> knownFailed) => new(
        v.Result.Hypotheses.FirstOrDefault()?.Title,
        v.Result.RelatedIncidents.Select(r => r.Reference).ToList(),
        v.Evidence.Count,
        v.Evidence.Count(e => e.UsedForGuidance),
        GuidanceGuard.FailedFixIsPrimary(v.Result, knownFailed),
        v.LatencyMs,
        v.MemoryState,
        v.UnsupportedCitationsRemoved);

    public async Task<Incident> CreateIncidentAsync(AnalyzeIncidentRequest request, CancellationToken ct)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(request.LogText)) errors.Add("Log text is required.");
        else if (LogFileValidator.ValidatePastedText(request.LogText) is { } sizeError) errors.Add(sizeError);
        foreach (var (name, value, max) in new[]
                 {
                     ("title", request.Title, 200), ("application", request.Application, 100), ("environment", request.Environment, 50),
                     ("platform", request.Platform, 100), ("component", request.Component, 100),
                 })
            if (value is { Length: var l } && l > max) errors.Add($"{name} must be {max} characters or fewer.");
        if (errors.Count > 0) throw new ValidationException(errors);

        var sanitized = LogSanitizer.Sanitize(request.LogText);
        var title = LogSanitizer.RedactText(request.Title).Trim();
        var analysis = Fingerprinter.Analyze(sanitized.Text, request.Component, title);
        var incident = new Incident
        {
            Reference = await AllocateReferenceAsync(request.Reference, ct),
            Title = string.IsNullOrWhiteSpace(title) ? Truncate(analysis.Summary, 120) : title,
            Application = LogSanitizer.RedactText(request.Application).Trim(),
            Environment = LogSanitizer.RedactText(request.Environment).Trim(),
            Platform = LogSanitizer.RedactText(request.Platform).Trim(),
            Component = analysis.Component,
            OccurredAtUtc = request.OccurredAtUtc?.ToUniversalTime(),
            RawLogStorage = sanitized.Text,
            ErrorType = analysis.ErrorType,
            ErrorCode = analysis.ErrorCode,
            Fingerprint = analysis.Fingerprint,
            StackFrameFamily = analysis.StackFrameFamily,
            RuntimeVersion = analysis.RuntimeVersion,
            Summary = analysis.Summary,
            Signatures = analysis.Signatures.ToList(),
            UncertainFields = analysis.UncertainFields.ToList(),
            RedactionCount = sanitized.RedactionCount,
            SuspiciousInstructionCount = sanitized.SuspiciousInstructionCount,
            IsSynthetic = request.IsSynthetic,
        };
        db.Incidents.Add(incident);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Incident {Reference} created fingerprint={Fingerprint} redactions={Redactions} correlation={CorrelationId}",
            incident.Reference, incident.Fingerprint, incident.RedactionCount, correlation.CorrelationId);
        return incident;
    }

    public async Task<Investigation> InvestigateAsync(Incident incident, bool memoryRequested, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var analysis = Fingerprinter.Analyze(incident.RawLogStorage, incident.Component, incident.Title);
        var ctx = new IncidentContext(incident.Reference, incident.Title, incident.Application, incident.Environment,
            incident.Platform, analysis, LogSanitizer.BuildExcerpt(incident.RawLogStorage));

        var investigation = new Investigation { IncidentId = incident.Id, MemoryEnabled = memoryRequested && options.MemoryEnabled };
        List<MemoryEvidence> evidence = [];
        if (investigation.MemoryEnabled)
        {
            var (state, ev, error, latency) = await RecallEvidenceAsync(incident, ct);
            investigation.MemoryState = state;
            investigation.MemoryError = error;
            investigation.MemoryLatencyMs = latency;
            investigation.MemoryMode = memory.Mode;
            evidence = ev;
        }
        else
        {
            investigation.MemoryState = MemoryState.Disabled;
            if (memoryRequested && !options.MemoryEnabled)
                investigation.MemoryError = "Memory is disabled by configuration (MEMORY_ENABLED=false).";
        }

        LlmAnalysisOutput output;
        if (llm.IsConfigured)
        {
            try
            {
                output = await llm.AnalyzeAsync(ctx, evidence, ct);
            }
            catch (LlmProviderException ex)
            {
                logger.LogWarning("LLM provider {Provider} failed kind={Kind}: {Message}; using deterministic fallback. correlation={CorrelationId}",
                    llm.Provider, ex.Kind, ex.Message, correlation.CorrelationId);
                output = HeuristicAnalyzer.AnalyzeOutput(ctx, evidence);
                investigation.Degraded = true;
                investigation.DegradedReason = ex.Kind switch
                {
                    LlmFailureKind.RateLimited => "LLM provider rate limit reached (HTTP 429). Showing deterministic fallback analysis.",
                    LlmFailureKind.Unauthorized => "LLM provider rejected the credentials. Showing deterministic fallback analysis.",
                    LlmFailureKind.Timeout => "LLM provider timed out. Showing deterministic fallback analysis.",
                    LlmFailureKind.InvalidOutput => "LLM output failed validation after one repair attempt. Showing deterministic fallback analysis.",
                    _ => $"LLM provider unavailable ({ex.Kind}). Showing deterministic fallback analysis.",
                };
            }
        }
        else
        {
            output = HeuristicAnalyzer.AnalyzeOutput(ctx, evidence);
        }

        var result = output.Result;
        GuidanceGuard.Apply(result, evidence);
        if (investigation.MemoryState == MemoryState.Unavailable)
            result.Limitations.Insert(0, "Hindsight memory was unavailable; this analysis did not use historical incidents.");
        if (investigation.MemoryState == MemoryState.Disabled)
            result.Limitations.Insert(0, "Memory was OFF for this run; no historical incidents were consulted.");
        if (investigation.Degraded && investigation.DegradedReason is not null)
            result.Limitations.Insert(0, investigation.DegradedReason);

        investigation.Provider = output.Provider;
        investigation.ModelId = output.ModelId;
        investigation.PromptVersion = output.PromptVersion;
        investigation.UnsupportedCitationsRemoved = output.UnsupportedCitationsRemoved;
        investigation.Result = result;
        investigation.Evidence = evidence;
        investigation.LatencyMs = sw.ElapsedMilliseconds;

        db.Investigations.Add(investigation);
        if (incident.Status == IncidentStatus.New) incident.Status = IncidentStatus.Investigating;
        incident.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        logger.LogInformation(
            "Investigation {InvestigationId} incident={Reference} provider={Provider} memory={MemoryState} evidence={Evidence} used={Used} degraded={Degraded} latencyMs={Latency} correlation={CorrelationId}",
            investigation.Id, incident.Reference, investigation.Provider, investigation.MemoryState, evidence.Count,
            evidence.Count(e => e.UsedForGuidance), investigation.Degraded, investigation.LatencyMs, correlation.CorrelationId);
        return investigation;
    }

    private async Task<(MemoryState State, List<MemoryEvidence> Evidence, string? Error, long LatencyMs)> RecallEvidenceAsync(Incident incident, CancellationToken ct)
    {
        var query = BuildRecallQuery(incident);
        MemoryRecallResult recall;
        try
        {
            recall = await memory.RecallAsync(new MemoryQuery(query, options.RecallMaxResults, incident.Reference), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            recall = MemoryRecallResult.Failed(ex.Message, 0);
        }
        if (!recall.Success)
            return (MemoryState.Unavailable, [], recall.Error ?? "Memory recall failed.", recall.LatencyMs);

        var evidence = await new MemoryEvidenceBuilder(db).BuildAsync(incident, recall.Items, ct);
        var state = evidence.Any(e => e.UsedForGuidance) ? MemoryState.Used : MemoryState.NoRelevantMemory;
        return (state, evidence, null, recall.LatencyMs);
    }

    public static string BuildRecallQuery(Incident i)
    {
        var parts = new List<string> { "Past incidents and verified resolutions similar to:" };
        if (!string.IsNullOrWhiteSpace(i.ErrorType)) parts.Add($"error type {i.ErrorType}");
        if (!string.IsNullOrWhiteSpace(i.ErrorCode)) parts.Add($"error code {i.ErrorCode}");
        if (!string.IsNullOrWhiteSpace(i.Component)) parts.Add($"component {i.Component}");
        if (!string.IsNullOrWhiteSpace(i.StackFrameFamily)) parts.Add($"stack {i.StackFrameFamily}");
        parts.Add(Truncate(i.Summary, 300));
        return string.Join("; ", parts);
    }

    private async Task<string> AllocateReferenceAsync(string? requested, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            var r = requested.Trim().ToUpperInvariant();
            if (!ReferenceRegex().IsMatch(r))
                throw new ValidationException(["reference must look like INC-1234 (3-12 letters/digits after 'INC-')."]);
            if (!await db.Incidents.AnyAsync(i => i.Reference == r, ct)) return r;
            for (var n = 2; n < 100; n++)
            {
                var candidate = $"{r}-R{n}";
                if (!await db.Incidents.AnyAsync(i => i.Reference == candidate, ct)) return candidate;
            }
        }
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        while (true)
        {
            var id = "INC-" + new string(Enumerable.Range(0, 6).Select(_ => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray());
            if (!await db.Incidents.AnyAsync(i => i.Reference == id, ct)) return id;
        }
    }

    private async Task<Incident> LoadAsync(Guid id, CancellationToken ct) =>
        await db.Incidents.Include(i => i.Feedback).FirstOrDefaultAsync(i => i.Id == id, ct)
        ?? throw new NotFoundException($"Incident {id} was not found.");

    private async Task<IncidentDetailDto> DetailAsync(Guid id, CancellationToken ct)
    {
        var incident = await db.Incidents.Include(i => i.Feedback).Include(i => i.Investigations).AsNoTracking()
            .FirstAsync(i => i.Id == id, ct);
        var outbox = await db.MemoryOutbox.AsNoTracking().Where(o => o.IncidentId == id).ToListAsync(ct);
        return incident.ToDetail(outbox);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    [GeneratedRegex("^INC-[A-Z0-9]{3,12}$")]
    private static partial Regex ReferenceRegex();
}
