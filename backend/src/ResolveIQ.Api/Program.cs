using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using ResolveIQ.Api.Controllers;
using ResolveIQ.Api.Infrastructure;
using ResolveIQ.Application;
using ResolveIQ.Application.Abstractions;
using ResolveIQ.Infrastructure;
using ResolveIQ.Infrastructure.Groq;
using ResolveIQ.Infrastructure.Hindsight;
using ResolveIQ.Infrastructure.Outbox;
using ResolveIQ.Infrastructure.Persistence;

var envFile = DotEnv.Load(Directory.GetCurrentDirectory(), AppContext.BaseDirectory);

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;

static bool Flag(string? v, bool fallback) =>
    string.IsNullOrWhiteSpace(v) ? fallback : v.Trim().ToLowerInvariant() is "1" or "true" or "yes" or "on";

var dataDir = cfg["RESOLVEIQ_DATA_DIR"] ?? Path.Combine(builder.Environment.ContentRootPath, "data");
Directory.CreateDirectory(dataDir);
var connectionString = cfg["RESOLVEIQ_DB"] ?? $"Data Source={Path.Combine(dataDir, "resolveiq.db")}";

var appOptions = new ResolveIqOptions
{
    MemoryEnabled = Flag(cfg["MEMORY_ENABLED"], true),
    DemoMode = Flag(cfg["DEMO_MODE"], true),
};
var hindsight = new HindsightOptions
{
    McpUrl = cfg["HINDSIGHT_MCP_URL"],
    ApiKey = cfg["HINDSIGHT_API_KEY"],
    OfflineStorePath = cfg["RESOLVEIQ_OFFLINE_MEMORY"] ?? Path.Combine(dataDir, "offline-memory.json"),
};
// LLM_PROVIDER=azure-openai selects Azure OpenAI; anything else (default) uses Groq.
var groq = string.Equals(cfg["LLM_PROVIDER"], GroqOptions.AzureProvider, StringComparison.OrdinalIgnoreCase)
    && !string.IsNullOrWhiteSpace(cfg["AZURE_OPENAI_ENDPOINT"]) && !string.IsNullOrWhiteSpace(cfg["AZURE_OPENAI_API_KEY"])
    ? GroqOptions.ForAzure(cfg["AZURE_OPENAI_ENDPOINT"]!, cfg["AZURE_OPENAI_API_KEY"]!, cfg["AZURE_OPENAI_DEPLOYMENT"], cfg["AZURE_OPENAI_API_VERSION"])
    : new GroqOptions
    {
        ApiKey = cfg["GROQ_API_KEY"],
        Model = string.IsNullOrWhiteSpace(cfg["GROQ_MODEL"]) ? "openai/gpt-oss-120b" : cfg["GROQ_MODEL"]!,
        BaseUrl = string.IsNullOrWhiteSpace(cfg["GROQ_BASE_URL"]) ? "https://api.groq.com/openai/v1" : cfg["GROQ_BASE_URL"]!,
    };
var outbox = new OutboxWorkerOptions { Enabled = Flag(cfg["OUTBOX_WORKER_ENABLED"], true) };

builder.Services.AddResolveIqInfrastructure(connectionString, appOptions, hindsight, groq, outbox);
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICorrelationContext, HttpCorrelationContext>();
builder.Services.AddSingleton(new DemoPaths(cfg["RESOLVEIQ_FIXTURES_DIR"], builder.Environment.ContentRootPath));

builder.Services.AddControllers().AddJsonOptions(o =>
{
    o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
});
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = c =>
{
    if (c.HttpContext.Items[HttpCorrelationContext.Header] is string id) c.ProblemDetails.Extensions["correlationId"] = id;
});
builder.Services.AddExceptionHandler<ProblemExceptionHandler>();
builder.Services.AddOpenApi();
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = 2 * 1024 * 1024);

var origins = (cfg["CORS_ORIGINS"] ?? "http://localhost:5173,http://127.0.0.1:5173").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod().WithExposedHeaders(HttpCorrelationContext.Header)));

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("analyze", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = Math.Max(1, int.TryParse(cfg["ANALYZE_RATE_LIMIT_PER_MINUTE"], out var n) ? n : 30), Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.Migrate();
}

var startupLog = app.Services.GetRequiredService<ILogger<Program>>();
startupLog.LogInformation("ResolveIQ starting: memory={MemoryMode} memoryEnabled={MemoryEnabled} llm={Llm} demoMode={Demo} envFile={EnvFile}",
    hindsight.IsLiveConfigured ? MemoryModes.Live : MemoryModes.OfflineSimulation, appOptions.MemoryEnabled,
    groq.IsConfigured ? $"{groq.Provider}:{groq.Model}" : "offline-heuristic", appOptions.DemoMode, envFile is null ? "(none)" : Path.GetFileName(envFile));

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors();
app.UseRateLimiter();

app.MapOpenApi();
app.UseSwaggerUI(o =>
{
    o.SwaggerEndpoint("/openapi/v1.json", "ResolveIQ API v1");
    o.RoutePrefix = "swagger";
});

app.MapControllers();
app.MapGet("/health", () => Results.Ok(new { status = "ok" })).ExcludeFromDescription();

app.Run();

public partial class Program;
