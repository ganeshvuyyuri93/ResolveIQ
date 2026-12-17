using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ResolveIQ.Application.Abstractions;
using ResolveIQ.Application.Dtos;
using ResolveIQ.Application.Logs;
using ResolveIQ.Application.Memory;
using ResolveIQ.Domain;

namespace ResolveIQ.Application.Services;

public sealed class FeedbackService(
    IAppDbContext db,
    ResolveIqOptions options,
    ICorrelationContext correlation,
    ILogger<FeedbackService> logger)
{
    /// <summary>
    /// Appends a new feedback version (never overwrites), supersedes the previous current version, and enqueues an
    /// idempotent memory write when the feedback is human-confirmed. Memory is never written synchronously here.
    /// </summary>
    public async Task<IncidentDetailDto> SubmitAsync(Guid incidentId, FeedbackRequest request, CancellationToken ct)
    {
        var attempts = (request.AttemptedSteps ?? [])
            .Select(a => new AttemptedStep(LogSanitizer.RedactText(a.Description).Trim(), a.Outcome))
            .ToList();
        var errors = FeedbackRules.Validate(request.Outcome, request.RootCause, request.Resolution, request.VerifiedByHuman, attempts).ToList();
        if (request.EnvironmentNotes is { Length: > 2000 }) errors.Add("environmentNotes must be 2000 characters or fewer.");
        if (errors.Count > 0) throw new ValidationException(errors);

        var incident = await db.Incidents.Include(i => i.Feedback).FirstOrDefaultAsync(i => i.Id == incidentId, ct)
                       ?? throw new NotFoundException($"Incident {incidentId} was not found.");
        var previous = incident.CurrentFeedback;
        if (request.CorrectionOfFeedbackId is { } corrId && incident.Feedback.All(f => f.Id != corrId))
            throw new ValidationException(["correctionOfFeedbackId does not belong to this incident."]);

        var feedback = new ResolutionFeedback
        {
            IncidentId = incident.Id,
            Version = incident.Feedback.Count == 0 ? 1 : incident.Feedback.Max(f => f.Version) + 1,
            RootCause = LogSanitizer.RedactText(request.RootCause).Trim(),
            Resolution = LogSanitizer.RedactText(request.Resolution).Trim(),
            Outcome = request.Outcome,
            VerifiedByHuman = request.VerifiedByHuman,
            AttemptedSteps = attempts,
            EnvironmentNotes = LogSanitizer.RedactText(request.EnvironmentNotes).Trim(),
            CorrectionOfFeedbackId = request.CorrectionOfFeedbackId ?? previous?.Id,
        };
        db.Feedback.Add(feedback);
        if (previous is not null) previous.SupersededByFeedbackId = feedback.Id;
        incident.Feedback.Add(feedback);

        incident.Status = FeedbackRules.NextIncidentStatus(incident.Status, feedback.Outcome);
        incident.UpdatedAtUtc = DateTime.UtcNow;

        var olderPending = await db.MemoryOutbox
            .Where(o => o.IncidentId == incident.Id && o.Status == OutboxStatus.Pending)
            .ToListAsync(ct);
        foreach (var o in olderPending)
        {
            o.Status = OutboxStatus.Skipped;
            o.LastError = $"Superseded by feedback version {feedback.Version} before it was written.";
            o.CompletedAtUtc = DateTime.UtcNow;
        }

        if (FeedbackRules.IsEligibleForMemory(feedback) && options.MemoryEnabled)
        {
            var narrative = MemoryNarrativeBuilder.Build(incident, feedback, previous);
            var key = $"{incident.Id}:v{feedback.Version}:retain";
            if (!await db.MemoryOutbox.AnyAsync(o => o.IdempotencyKey == key, ct))
            {
                db.MemoryOutbox.Add(new MemoryOutboxItem
                {
                    IncidentId = incident.Id,
                    FeedbackId = feedback.Id,
                    FeedbackVersion = feedback.Version,
                    IdempotencyKey = key,
                    Payload = narrative,
                    PayloadHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(narrative))).ToLowerInvariant(),
                    Tags = MemoryNarrativeBuilder.Tags(incident, feedback).ToList(),
                });
            }
            incident.MemorySyncStatus = MemorySyncStatus.Pending;
        }
        else
        {
            incident.MemorySyncStatus = MemorySyncStatus.NotEligible;
        }

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Feedback v{Version} for {Reference} outcome={Outcome} verified={Verified} memorySync={Sync} correlation={CorrelationId}",
            feedback.Version, incident.Reference, feedback.Outcome, feedback.VerifiedByHuman, incident.MemorySyncStatus, correlation.CorrelationId);

        var detail = await db.Incidents.Include(i => i.Feedback).Include(i => i.Investigations).AsNoTracking().FirstAsync(i => i.Id == incidentId, ct);
        var outbox = await db.MemoryOutbox.AsNoTracking().Where(o => o.IncidentId == incidentId).ToListAsync(ct);
        return detail.ToDetail(outbox);
    }
}
