using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ResolveIQ.Application;
using ResolveIQ.Application.Abstractions;
using ResolveIQ.Application.Dtos;
using ResolveIQ.Application.Services;
using ResolveIQ.Infrastructure.Hindsight;
using ResolveIQ.Infrastructure.Persistence;

namespace ResolveIQ.Api.Controllers;

public sealed class DemoFixture
{
    public string Reference { get; set; } = string.Empty;
    /// <summary>"history" fixtures are seeded with feedback; "probe" fixtures are analyzed live during the demo.</summary>
    public string Role { get; set; } = "history";
    public string Description { get; set; } = string.Empty;
    public string? Title { get; set; }
    public string? Application { get; set; }
    public string? Environment { get; set; }
    public string? Platform { get; set; }
    public string? Component { get; set; }
    public DateTime? OccurredAtUtc { get; set; }
    public string LogText { get; set; } = string.Empty;
    public List<FeedbackRequest> Feedback { get; set; } = [];
    public Dictionary<string, JsonElement>? Expected { get; set; }
}

public sealed class DemoPaths(string? configured, string contentRoot)
{
    public string? FixturesDirectory => Resolve(configured, contentRoot);

    private static string? Resolve(string? configured, string contentRoot)
    {
        if (!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured)) return Path.GetFullPath(configured);
        for (var dir = new DirectoryInfo(contentRoot); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "demo", "fixtures");
            if (Directory.Exists(candidate)) return candidate;
        }
        return null;
    }

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public List<DemoFixture> LoadAll()
    {
        if (FixturesDirectory is null) return [];
        return Directory.GetFiles(FixturesDirectory, "incident-*.json").OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => JsonSerializer.Deserialize<DemoFixture>(File.ReadAllText(f), Json)!)
            .ToList();
    }
}

[ApiController]
[Route("api/demo")]
public sealed class DemoController(
    ResolveIqOptions options,
    DemoPaths paths,
    AppDbContext db,
    IHindsightMemoryService memory,
    IncidentInvestigationService investigations,
    FeedbackService feedback,
    MemoryOutboxProcessor outbox,
    ILogger<DemoController> logger) : ControllerBase
{
    [HttpGet("fixtures")]
    public List<DemoFixture> Fixtures()
    {
        EnsureDemo();
        return paths.LoadAll();
    }

    /// <summary>Seeds synthetic history incidents with feedback and delivers their memory writes. Idempotent by reference.</summary>
    [HttpPost("seed")]
    public async Task<object> Seed(CancellationToken ct)
    {
        EnsureDemo();
        var fixtures = paths.LoadAll().Where(f => f.Role == "history").ToList();
        if (fixtures.Count == 0) throw new NotFoundException("No demo fixtures found. Expected demo/fixtures/incident-*.json.");
        var created = new List<string>();
        var skipped = new List<string>();
        foreach (var f in fixtures)
        {
            var reference = f.Reference.ToUpperInvariant();
            if (await db.Incidents.AnyAsync(i => i.Reference == reference, ct)) { skipped.Add(reference); continue; }
            var incident = await investigations.CreateIncidentAsync(new AnalyzeIncidentRequest
            {
                Reference = reference, Title = f.Title, Application = f.Application, Environment = f.Environment,
                Platform = f.Platform, Component = f.Component, OccurredAtUtc = f.OccurredAtUtc, LogText = f.LogText, IsSynthetic = true,
            }, ct);
            await investigations.InvestigateAsync(incident, false, ct);
            foreach (var fb in f.Feedback)
            {
                await feedback.SubmitAsync(incident.Id, fb, ct);
                await outbox.ProcessDueAsync(ct, incident.Id);
            }
            created.Add(reference);
        }
        var sync = await db.MemoryOutbox.AsNoTracking().GroupBy(o => o.Status).Select(g => new { status = g.Key.ToString(), count = g.Count() }).ToListAsync(ct);
        logger.LogInformation("Demo seed created={Created} skipped={Skipped}", created.Count, skipped.Count);
        return new { created, skipped, memoryMode = memory.Mode, outbox = sync };
    }

    /// <summary>Deletes local demo data only. Never deletes or modifies the Hindsight memory bank.</summary>
    [HttpPost("reset")]
    public async Task<object> Reset(CancellationToken ct)
    {
        EnsureDemo();
        if (!IsLocalRequest()) throw new FeatureDisabledException("Demo reset is only allowed from localhost.");
        var counts = new
        {
            outbox = await db.MemoryOutbox.ExecuteDeleteAsync(ct),
            investigations = await db.Investigations.ExecuteDeleteAsync(ct),
            feedback = await db.Feedback.ExecuteDeleteAsync(ct),
            incidents = await db.Incidents.ExecuteDeleteAsync(ct),
        };
        var offlineCleared = false;
        if (memory is LocalFileMemoryService local) { local.Clear(); offlineCleared = true; }
        return new
        {
            deleted = counts,
            offlineMemoryCleared = offlineCleared,
            note = memory.Mode == MemoryModes.Live
                ? "Local database cleared. The live Hindsight bank was NOT modified; previously retained memories remain and are re-validated against local data."
                : "Local database and offline simulation memory cleared.",
        };
    }

    private void EnsureDemo()
    {
        if (!options.DemoMode) throw new FeatureDisabledException("Demo endpoints are disabled (DEMO_MODE=false).");
    }

    private bool IsLocalRequest()
    {
        var ip = HttpContext.Connection.RemoteIpAddress;
        return ip is null || System.Net.IPAddress.IsLoopback(ip);
    }
}
