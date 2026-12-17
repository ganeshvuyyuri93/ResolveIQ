using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ResolveIQ.Application;
using ResolveIQ.Application.Abstractions;
using ResolveIQ.Application.Dtos;
using ResolveIQ.Application.Services;
using ResolveIQ.Domain;
using ResolveIQ.Infrastructure.Groq;
using ResolveIQ.Infrastructure.Hindsight;
using ResolveIQ.Infrastructure.Persistence;

namespace ResolveIQ.Api.Controllers;

[ApiController]
[Route("api/insights")]
public sealed class InsightsController(InsightsService insights) : ControllerBase
{
    /// <summary>Deterministic recurring patterns from SQLite, plus optional AI-generated Hindsight reflection.</summary>
    [HttpGet("recurring")]
    public Task<InsightsResponse> Recurring([FromQuery] bool reflect = false, CancellationToken ct = default) =>
        insights.GetRecurringAsync(reflect, ct);
}

[ApiController]
[Route("api/system")]
public sealed class SystemController(
    IHindsightMemoryService memory,
    ILlmAnalysisService llm,
    ResolveIqOptions options,
    HindsightOptions hindsight,
    GroqOptions groq,
    AppDbContext db) : ControllerBase
{
    /// <summary>Configuration and connectivity status. Never returns secrets.</summary>
    [HttpGet("status")]
    public async Task<object> Status([FromQuery] bool probe = false, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        MemoryHealth health;
        try { health = await memory.CheckHealthAsync(cts.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            health = new MemoryHealth(memory.Mode, hindsight.IsLiveConfigured, false, "Health check timed out.", [], [], hindsight.SafeEndpoint);
        }

        (bool Ok, string? Error)? llmProbe = probe && llm.IsConfigured ? await llm.ProbeAsync(ct) : null;
        var outbox = await db.MemoryOutbox.AsNoTracking().GroupBy(o => o.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        return new
        {
            application = "ResolveIQ",
            version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(),
            demoMode = options.DemoMode,
            memory = new
            {
                enabled = options.MemoryEnabled,
                mode = memory.Mode,
                label = memory.Mode == MemoryModes.Live ? "Live Hindsight (MCP)" : "Offline simulation — not Hindsight",
                configured = hindsight.IsLiveConfigured,
                connected = health.Connected,
                endpoint = health.Endpoint,
                error = health.Error,
                availableTools = health.AvailableTools,
                toolMapping = health.Mapping,
            },
            llm = new
            {
                configured = llm.IsConfigured,
                provider = llm.IsConfigured ? llm.Provider : "offline-heuristic",
                model = llm.IsConfigured ? llm.ModelId : "rules-v1",
                configuredModel = groq.Model,
                label = llm.IsConfigured ? $"{groq.DisplayName} ({groq.Model})" : "Offline deterministic heuristics — no LLM",
                probe = llmProbe is null ? null : new { ok = llmProbe.Value.Ok, error = llmProbe.Value.Error },
            },
            database = new
            {
                provider = "SQLite",
                incidents = await db.Incidents.CountAsync(ct),
                investigations = await db.Investigations.CountAsync(ct),
                feedback = await db.Feedback.CountAsync(ct),
            },
            outbox = Enum.GetValues<OutboxStatus>().ToDictionary(s => s.ToString(), s => outbox.FirstOrDefault(o => o.Key == s)?.Count ?? 0),
            serverTimeUtc = DateTime.UtcNow,
        };
    }
}

[ApiController]
[Route("api/lab")]
public sealed class LabController(IncidentInvestigationService investigations) : ControllerBase
{
    /// <summary>Create an incident and run it with memory OFF and ON for a side-by-side comparison.</summary>
    [HttpPost("compare")]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("analyze")]
    public Task<CompareResponse> Compare([FromBody] AnalyzeIncidentRequest request, CancellationToken ct) =>
        investigations.CreateAndCompareAsync(request, ct);
}
