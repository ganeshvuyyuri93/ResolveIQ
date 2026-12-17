using Microsoft.EntityFrameworkCore;
using ResolveIQ.Application.Abstractions;
using ResolveIQ.Application.Dtos;
using ResolveIQ.Domain;

namespace ResolveIQ.Application.Services;

public sealed class IncidentQueryService(IAppDbContext db)
{
    public async Task<PagedResult<IncidentSummaryDto>> ListAsync(
        string? search, IncidentStatus? status, string? errorType, string? component, string? outcome,
        int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.Incidents.Include(i => i.Feedback).AsNoTracking().AsQueryable();
        if (status is { } s) q = q.Where(i => i.Status == s);
        if (!string.IsNullOrWhiteSpace(errorType)) q = q.Where(i => i.ErrorType == errorType);
        if (!string.IsNullOrWhiteSpace(component)) q = q.Where(i => i.Component == component);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            q = q.Where(i => i.Reference.ToLower().Contains(term) || i.Title.ToLower().Contains(term) ||
                             i.ErrorCode.ToLower().Contains(term) || i.Summary.ToLower().Contains(term) ||
                             i.Application.ToLower().Contains(term) || i.Fingerprint.ToLower().Contains(term));
        }

        var all = await q.OrderByDescending(i => i.CreatedAtUtc).ToListAsync(ct);
        if (!string.IsNullOrWhiteSpace(outcome) && Enum.TryParse<FeedbackOutcome>(outcome, true, out var o))
            all = all.Where(i => i.CurrentFeedback?.Outcome == o).ToList();
        else if (string.Equals(outcome, "none", StringComparison.OrdinalIgnoreCase))
            all = all.Where(i => i.CurrentFeedback is null).ToList();

        var items = all.Skip((page - 1) * pageSize).Take(pageSize).Select(i => i.ToSummary()).ToList();
        return new PagedResult<IncidentSummaryDto>(items, page, pageSize, all.Count);
    }

    public async Task<IncidentDetailDto> GetAsync(Guid id, CancellationToken ct)
    {
        var incident = await db.Incidents.Include(i => i.Feedback).Include(i => i.Investigations).AsNoTracking()
                           .FirstOrDefaultAsync(i => i.Id == id, ct)
                       ?? throw new NotFoundException($"Incident {id} was not found.");
        var outbox = await db.MemoryOutbox.AsNoTracking().Where(o => o.IncidentId == id).ToListAsync(ct);
        return incident.ToDetail(outbox);
    }

    public async Task<Guid?> FindByReferenceAsync(string reference, CancellationToken ct)
    {
        var r = reference.Trim().ToUpperInvariant();
        return await db.Incidents.Where(i => i.Reference == r).Select(i => (Guid?)i.Id).FirstOrDefaultAsync(ct);
    }
}
