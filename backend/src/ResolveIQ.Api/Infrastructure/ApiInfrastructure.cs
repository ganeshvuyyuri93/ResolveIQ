using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using ResolveIQ.Application;
using ResolveIQ.Application.Abstractions;

namespace ResolveIQ.Api.Infrastructure;

/// <summary>Loads KEY=VALUE pairs from a .env file without overriding variables already set in the process.</summary>
public static class DotEnv
{
    public static string? Load(params string[] startDirectories)
    {
        foreach (var start in startDirectories)
        {
            var dir = new DirectoryInfo(start);
            for (var depth = 0; dir is not null && depth < 5; depth++, dir = dir.Parent)
            {
                var file = Path.Combine(dir.FullName, ".env");
                if (!File.Exists(file)) continue;
                foreach (var raw in File.ReadAllLines(file))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith('#')) continue;
                    if (line.StartsWith("export ", StringComparison.Ordinal)) line = line[7..];
                    var eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    var key = line[..eq].Trim();
                    var value = line[(eq + 1)..].Trim().Trim('"', '\'');
                    if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
                        Environment.SetEnvironmentVariable(key, value);
                }
                return file;
            }
        }
        return null;
    }
}

public sealed class HttpCorrelationContext(IHttpContextAccessor accessor) : ICorrelationContext
{
    public const string Header = "X-Correlation-ID";
    public string CorrelationId =>
        accessor.HttpContext?.Items[Header] as string ?? "background";
}

public sealed class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var incoming = context.Request.Headers[HttpCorrelationContext.Header].ToString();
        var id = !string.IsNullOrWhiteSpace(incoming) && incoming.Length <= 64 && incoming.All(c => char.IsLetterOrDigit(c) || c is '-' or '_')
            ? incoming
            : Guid.NewGuid().ToString("N")[..16];
        context.Items[HttpCorrelationContext.Header] = id;
        // Set on start so the header survives the exception handler clearing response headers.
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HttpCorrelationContext.Header] = id;
            return Task.CompletedTask;
        });
        using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = id }))
            await next(context);
    }
}

public sealed class ProblemExceptionHandler(IProblemDetailsService problems, ILogger<ProblemExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        var (status, title, detail) = exception switch
        {
            ValidationException v => (400, "Validation failed", string.Join(" ", v.Errors)),
            NotFoundException n => (404, "Not found", n.Message),
            FeatureDisabledException f => (403, "Feature disabled", f.Message),
            BadHttpRequestException b => (b.StatusCode, "Bad request", b.Message),
            _ => (500, "Unexpected error", "An unexpected error occurred. Use the correlation ID to find details in the server logs."),
        };
        if (status >= 500) logger.LogError(exception, "Unhandled exception");
        context.Response.StatusCode = status;
        var pd = new ProblemDetails { Status = status, Title = title, Detail = detail, Instance = context.Request.Path };
        if (exception is ValidationException ve) pd.Extensions["errors"] = ve.Errors;
        return await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = pd, Exception = exception });
    }
}
