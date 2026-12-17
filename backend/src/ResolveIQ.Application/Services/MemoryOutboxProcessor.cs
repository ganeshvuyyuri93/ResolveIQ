using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ResolveIQ.Application.Abstractions;
using ResolveIQ.Application.Memory;
using ResolveIQ.Domain;

namespace ResolveIQ.Application.Services;

/// <summary>Delivers pending memory writes with bounded exponential backoff. Safe to run repeatedly.</summary>
public sealed class MemoryOutboxProcessor(
    IAppDbContext db,
    IHindsightMemoryService memory,
    ResolveIqOptions options,
    ILogger<MemoryOutboxProcessor> logger)
{
    public async Task<int> ProcessDueAsync(CancellationToken ct, Guid? incidentId = null, DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        var query = db.MemoryOutbox.Where(o => o.Status == OutboxStatus.Pending && o.NextAttemptAtUtc <= now);
        if (incidentId is { } id) query = query.Where(o => o.IncidentId == id);
        var due = await query.OrderBy(o => o.CreatedAtUtc).Take(20).ToListAsync(ct);

        var processed = 0;
        foreach (var item in due)
        {
            ct.ThrowIfCancellationRequested();
            await DeliverAsync(item, now, ct);
            processed++;
        }
        return processed;
    }

    /// <summary>Moves failed items for an incident back to Pending and makes pending items in backoff due now,
    /// so an explicit user sync retries immediately. Document IDs are stable, so this stays idempotent.</summary>
    public async Task<int> RetryFailedAsync(Guid incidentId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var waiting = await db.MemoryOutbox.Where(o => o.IncidentId == incidentId && o.Status == OutboxStatus.Pending && o.NextAttemptAtUtc > now).ToListAsync(ct);
        foreach (var item in waiting) item.NextAttemptAtUtc = now;
        var failed = await db.MemoryOutbox.Where(o => o.IncidentId == incidentId && o.Status == OutboxStatus.Failed).ToListAsync(ct);
        var incident = await db.Incidents.Include(i => i.Feedback).FirstOrDefaultAsync(i => i.Id == incidentId, ct)
                       ?? throw new NotFoundException($"Incident {incidentId} was not found.");
        var currentVersion = incident.CurrentFeedback?.Version;
        var retried = 0;
        foreach (var item in failed.Where(f => f.FeedbackVersion == currentVersion))
        {
            item.Status = OutboxStatus.Pending;
            item.Attempts = 0;
            item.NextAttemptAtUtc = DateTime.UtcNow;
            item.LastError = null;
            retried++;
        }
        if (retried > 0) incident.MemorySyncStatus = MemorySyncStatus.Pending;
        await db.SaveChangesAsync(ct);
        return retried;
    }

    private async Task DeliverAsync(MemoryOutboxItem item, DateTime now, CancellationToken ct)
    {
        var incident = await db.Incidents.Include(i => i.Feedback).FirstAsync(i => i.Id == item.IncidentId, ct);
        var current = incident.CurrentFeedback;
        if (current is null || current.Id != item.FeedbackId)
        {
            item.Status = OutboxStatus.Skipped;
            item.LastError = "Feedback was superseded before delivery.";
            item.CompletedAtUtc = now;
            await db.SaveChangesAsync(ct);
            return;
        }

        item.Attempts++;
        MemoryRetainResult result;
        try
        {
            var metadata = new Dictionary<string, string>
            {
                ["incident_reference"] = incident.Reference,
                ["feedback_version"] = item.FeedbackVersion.ToString(),
                ["outcome"] = current.Outcome.ToString(),
                ["idempotency_key"] = item.IdempotencyKey,
                ["payload_sha256"] = item.PayloadHash,
            };
            result = await memory.RetainVerifiedOutcomeAsync(
                new MemoryRetainRequest(IncidentReferences.DocumentId(incident.Reference, item.FeedbackVersion), item.Payload, item.Tags, metadata, incident.Reference), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result = new MemoryRetainResult(false, null, true, ex.Message, 0);
        }

        if (result.Success)
        {
            item.Status = OutboxStatus.Succeeded;
            item.MemoryId = result.MemoryId;
            item.CompletedAtUtc = DateTime.UtcNow;
            item.LastError = null;
            incident.MemorySyncStatus = MemorySyncStatus.Synced;
            logger.LogInformation("Memory retain succeeded for {Reference} v{Version} memoryId={MemoryId} latencyMs={Latency}",
                incident.Reference, item.FeedbackVersion, result.MemoryId, result.LatencyMs);
        }
        else if (result.Transient && item.Attempts < options.OutboxMaxAttempts)
        {
            var delay = Math.Min(options.OutboxMaxDelaySeconds, options.OutboxBaseDelaySeconds * Math.Pow(2, item.Attempts - 1));
            item.NextAttemptAtUtc = now.AddSeconds(delay);
            item.LastError = Sanitize(result.Error);
            incident.MemorySyncStatus = MemorySyncStatus.Pending;
            logger.LogWarning("Memory retain transient failure for {Reference} attempt {Attempt}; retry in {Delay}s: {Error}",
                incident.Reference, item.Attempts, delay, item.LastError);
        }
        else
        {
            item.Status = OutboxStatus.Failed;
            item.LastError = Sanitize(result.Error);
            item.CompletedAtUtc = DateTime.UtcNow;
            incident.MemorySyncStatus = MemorySyncStatus.Failed;
            logger.LogWarning("Memory retain failed permanently for {Reference} after {Attempts} attempt(s): {Error}",
                incident.Reference, item.Attempts, item.LastError);
        }
        await db.SaveChangesAsync(ct);
    }

    private static string Sanitize(string? error)
    {
        var e = Logs.LogSanitizer.RedactText(error ?? "Unknown error");
        return e.Length > 500 ? e[..500] : e;
    }
}
