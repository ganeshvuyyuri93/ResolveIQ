using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using ResolveIQ.Application;
using ResolveIQ.Application.Dtos;
using ResolveIQ.Application.Logs;
using ResolveIQ.Application.Services;
using ResolveIQ.Domain;

namespace ResolveIQ.Api.Controllers;

[ApiController]
[Route("api/incidents")]
public sealed class IncidentsController(
    IncidentInvestigationService investigations,
    IncidentQueryService queries,
    FeedbackService feedback,
    MemoryOutboxProcessor outbox) : ControllerBase
{
    /// <summary>Create an incident from pasted log text and run an investigation.</summary>
    [HttpPost("analyze")]
    [EnableRateLimiting("analyze")]
    [ProducesResponseType<AnalyzeResponse>(StatusCodes.Status201Created)]
    public async Task<ActionResult<AnalyzeResponse>> Analyze([FromBody] AnalyzeIncidentRequest request, CancellationToken ct)
    {
        var result = await investigations.AnalyzeAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = result.Incident.Id }, result);
    }

    /// <summary>Upload a .log/.txt file (max 1 MiB, UTF-8) and run an investigation.</summary>
    [HttpPost("upload")]
    [EnableRateLimiting("analyze")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    [Consumes("multipart/form-data")]
    [ProducesResponseType<AnalyzeResponse>(StatusCodes.Status201Created)]
    public async Task<ActionResult<AnalyzeResponse>> Upload(
        IFormFile? file, [FromForm] string? title, [FromForm] string? application, [FromForm] string? environment,
        [FromForm] string? platform, [FromForm] string? component, [FromForm] bool memoryEnabled = true,
        [FromForm] string? reference = null, [FromForm] bool isSynthetic = false, CancellationToken ct = default)
    {
        if (file is null) throw new ValidationException("A file is required.");
        if (file.Length > LogFileValidator.MaxBytes) throw new ValidationException("The uploaded file exceeds the 1 MiB limit.");
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        var (ok, text, error) = LogFileValidator.Validate(file.FileName, ms.ToArray());
        if (!ok) throw new ValidationException(error!);
        var result = await investigations.AnalyzeAsync(new AnalyzeIncidentRequest
        {
            Title = title, Application = application, Environment = environment, Platform = platform, Component = component,
            LogText = text, MemoryEnabled = memoryEnabled, Reference = reference, IsSynthetic = isSynthetic,
        }, ct);
        return CreatedAtAction(nameof(Get), new { id = result.Incident.Id }, result);
    }

    [HttpGet]
    public Task<PagedResult<IncidentSummaryDto>> List(
        [FromQuery] string? search, [FromQuery] IncidentStatus? status, [FromQuery] string? errorType,
        [FromQuery] string? component, [FromQuery] string? outcome, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        CancellationToken ct = default) =>
        queries.ListAsync(search, status, errorType, component, outcome, page, pageSize, ct);

    [HttpGet("{id:guid}")]
    public Task<IncidentDetailDto> Get(Guid id, CancellationToken ct) => queries.GetAsync(id, ct);

    [HttpGet("by-reference/{reference}")]
    public async Task<IncidentDetailDto> GetByReference(string reference, CancellationToken ct)
    {
        var id = await queries.FindByReferenceAsync(reference, ct) ?? throw new NotFoundException($"Incident {reference} was not found.");
        return await queries.GetAsync(id, ct);
    }

    /// <summary>Append human resolution feedback. Verified feedback is queued for Hindsight retain via the outbox.</summary>
    [HttpPost("{id:guid}/feedback")]
    public Task<IncidentDetailDto> Feedback(Guid id, [FromBody] FeedbackRequest request, CancellationToken ct) =>
        feedback.SubmitAsync(id, request, ct);

    [HttpPost("{id:guid}/reanalyze")]
    [EnableRateLimiting("analyze")]
    public Task<AnalyzeResponse> Reanalyze(Guid id, [FromBody] ReanalyzeRequest? request, CancellationToken ct) =>
        investigations.ReanalyzeAsync(id, request?.MemoryEnabled ?? true, ct);

    /// <summary>Run the same incident with memory OFF and then ON and return both results with metrics.</summary>
    [HttpPost("{id:guid}/compare")]
    [EnableRateLimiting("analyze")]
    public Task<CompareResponse> Compare(Guid id, CancellationToken ct) => investigations.CompareAsync(id, ct);

    [HttpGet("{id:guid}/similar")]
    public Task<SimilarResponse> Similar(Guid id, CancellationToken ct) => investigations.GetSimilarAsync(id, ct);

    /// <summary>Retry failed memory writes for the current feedback version and deliver pending writes now.</summary>
    [HttpPost("{id:guid}/memory/sync")]
    public async Task<IncidentDetailDto> SyncMemory(Guid id, CancellationToken ct)
    {
        await outbox.RetryFailedAsync(id, ct);
        await outbox.ProcessDueAsync(ct, id);
        return await queries.GetAsync(id, ct);
    }
}
