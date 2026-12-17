using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ResolveIQ.Application.Abstractions;
using ResolveIQ.Application.Dtos;
using ResolveIQ.Application.Memory;
using ResolveIQ.Domain;

namespace ResolveIQ.Application.Services;

/// <summary>
/// Recurring patterns are computed deterministically from SQLite. Hindsight reflect is optional, clearly labeled as
/// AI-generated, and its incident citations are validated against the local database.
/// </summary>
public sealed class InsightsService(
    IAppDbContext db,
    IHindsightMemoryService memory,
    ResolveIqOptions options,
    ILogger<InsightsService> logger)
{
    public const string ReflectQuestion =
        "Based only on retained ResolveIQ incident outcomes, which incident patterns recur, which fixes were verified to work, " +
        "and which attempted actions repeatedly failed? Cite incident IDs (INC-...) for every claim.";

    public async Task<InsightsResponse> GetRecurringAsync(bool includeReflection, CancellationToken ct)
    {
        var incidents = await db.Incidents.Include(i => i.Feedback).AsNoTracking().ToListAsync(ct);
        var patterns = incidents
            .GroupBy(i => (i.ErrorType, i.ErrorCode))
            .Select(g => new PatternGroupDto(
                $"{g.Key.ErrorType}|{g.Key.ErrorCode}", g.Key.ErrorType, g.Key.ErrorCode, g.Count(),
                g.OrderBy(i => i.CreatedAtUtc).Select(i =>
                {
                    var f = i.CurrentFeedback;
                    return new PatternIncidentDto(i.Reference, i.Id, f?.Outcome.ToString() ?? "No feedback",
                        f?.IsVerifiedResolution ?? false, f?.RootCause ?? string.Empty, f?.Resolution ?? string.Empty,
                        f?.AttemptedSteps.Where(a => a.Outcome is AttemptOutcome.Failed or AttemptOutcome.NotUseful).Select(a => a.Description).ToList() ?? [],
                        f?.Version ?? 0);
                }).ToList()))
            .Where(p => p.Count >= 2)
            .OrderByDescending(p => p.Count).ThenBy(p => p.Signature)
            .ToList();

        var reflection = new ReflectionDto(false, false, null, "AI-generated summary — not verified fact", [], [], memory.Mode, 0, null);
        if (includeReflection)
        {
            if (!options.MemoryEnabled)
            {
                reflection = reflection with { Requested = true, Error = "Memory is disabled by configuration." };
            }
            else
            {
                var r = await SafeReflect(ct);
                var refs = IncidentReferences.Extract(r.Text);
                var known = incidents.Select(i => i.Reference).ToHashSet();
                var unsupported = refs.Where(x => !known.Contains(x)).ToList();
                var text = r.Text;
                foreach (var u in unsupported) text = text.Replace(u, "[unverified reference]", StringComparison.OrdinalIgnoreCase);
                reflection = new ReflectionDto(true, r.Success, r.Success ? text : null, "AI-generated summary — not verified fact",
                    refs.Where(known.Contains).ToList(), unsupported, memory.Mode, r.LatencyMs, r.Error);
            }
        }
        return new InsightsResponse(patterns, reflection, DateTime.UtcNow);
    }

    private async Task<MemoryReflectResult> SafeReflect(CancellationToken ct)
    {
        try
        {
            return await memory.ReflectAsync(ReflectQuestion, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Reflect failed: {Message}", ex.Message);
            return new MemoryReflectResult(false, string.Empty, 0, ex.Message);
        }
    }
}
