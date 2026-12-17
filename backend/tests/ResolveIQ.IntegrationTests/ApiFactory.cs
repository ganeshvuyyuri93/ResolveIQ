using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ResolveIQ.Application.Abstractions;
using ResolveIQ.Application.Analysis;
using ResolveIQ.Domain;

namespace ResolveIQ.IntegrationTests;

/// <summary>In-memory stand-in for Hindsight that records every call; recall returns everything retained so the
/// application's own validation (not the fake) decides relevance.</summary>
public sealed class FakeMemory : IHindsightMemoryService
{
    private readonly Dictionary<string, MemoryRetainRequest> _docs = [];
    public int RecallCalls;
    public int RetainCalls;
    public bool FailRecall;
    public bool FailRetainTransient;

    public string Mode => "fake";
    public IReadOnlyCollection<MemoryRetainRequest> Documents => _docs.Values;

    public Task<MemoryRecallResult> RecallAsync(MemoryQuery query, CancellationToken ct)
    {
        Interlocked.Increment(ref RecallCalls);
        if (FailRecall) return Task.FromResult(MemoryRecallResult.Failed("Hindsight rate limit reached (429).", 5));
        var items = _docs.Values.Select(d => new RecalledMemory(d.Narrative, d.DocumentId, 0.8, "{}")).ToList();
        return Task.FromResult(new MemoryRecallResult(true, items, 3, null));
    }

    public Task<MemoryRetainResult> RetainVerifiedOutcomeAsync(MemoryRetainRequest request, CancellationToken ct)
    {
        Interlocked.Increment(ref RetainCalls);
        if (FailRetainTransient) return Task.FromResult(new MemoryRetainResult(false, null, true, "503 from fake", 1));
        _docs[request.DocumentId] = request;
        return Task.FromResult(new MemoryRetainResult(true, request.DocumentId, false, null, 1));
    }

    public Task<MemoryReflectResult> ReflectAsync(string question, CancellationToken ct) =>
        Task.FromResult(new MemoryReflectResult(true, "Recurring ADODB failures (INC-9999 and others).", 1, null));

    public Task<MemoryHealth> CheckHealthAsync(CancellationToken ct) =>
        Task.FromResult(new MemoryHealth("fake", true, true, null, ["retain", "recall", "reflect"], [], "https://fake/mcp/"));
}

/// <summary>LLM stand-in: deterministic heuristic output, or a configured provider failure.</summary>
public sealed class FakeLlm : ILlmAnalysisService
{
    public LlmFailureKind? FailWith;
    public int Calls;
    public string Provider => "fake-llm";
    public string ModelId => "fake-1";
    public bool IsConfigured => true;

    public Task<LlmAnalysisOutput> AnalyzeAsync(IncidentContext context, IReadOnlyList<MemoryEvidence> evidence, CancellationToken ct)
    {
        Interlocked.Increment(ref Calls);
        if (FailWith is { } k) throw new LlmProviderException(k, $"fake {k}");
        var o = HeuristicAnalyzer.AnalyzeOutput(context, evidence);
        return Task.FromResult(o with { Provider = Provider, ModelId = ModelId });
    }

    public Task<(bool Ok, string? Error)> ProbeAsync(CancellationToken ct) => Task.FromResult<(bool, string?)>((true, null));
}

public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public const string HindsightSecret = "hsk_integration_secret_value_123456";
    public const string GroqSecret = "gsk_integrationsecretvalue1234567890";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "resolveiq-it-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, string?> _settings;
    public FakeMemory Memory { get; } = new();
    public FakeLlm Llm { get; } = new();

    public ApiFactory(bool demoMode = true, bool memoryEnabled = true)
    {
        Directory.CreateDirectory(_dir);
        _settings = new()
        {
            ["RESOLVEIQ_DATA_DIR"] = _dir,
            ["RESOLVEIQ_DB"] = $"Data Source={Path.Combine(_dir, "it.db")};Pooling=False",
            ["OUTBOX_WORKER_ENABLED"] = "false",
            ["DEMO_MODE"] = demoMode.ToString(),
            ["MEMORY_ENABLED"] = memoryEnabled.ToString(),
            ["HINDSIGHT_MCP_URL"] = "https://hindsight.invalid/mcp/test-bank/?token=" + HindsightSecret,
            ["HINDSIGHT_API_KEY"] = HindsightSecret,
            ["GROQ_API_KEY"] = GroqSecret,
            ["LLM_PROVIDER"] = "groq",
            ["RESOLVEIQ_FIXTURES_DIR"] = FindFixtures(),
            ["ANALYZE_RATE_LIMIT_PER_MINUTE"] = "1000",
        };
    }

    private static string FindFixtures()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var c = Path.Combine(d.FullName, "demo", "fixtures");
            if (Directory.Exists(c)) return c;
        }
        return string.Empty;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        foreach (var (k, v) in _settings) builder.UseSetting(k, v);
        builder.ConfigureServices(s =>
        {
            s.RemoveAll<IHindsightMemoryService>();
            s.AddSingleton<IHindsightMemoryService>(Memory);
            s.RemoveAll<ILlmAnalysisService>();
            s.AddSingleton<ILlmAnalysisService>(Llm);
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

public static class Api
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static async Task<JsonElement> ReadJson(this HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        if (!r.IsSuccessStatusCode) throw new Xunit.Sdk.XunitException($"HTTP {(int)r.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    public static Task<HttpResponseMessage> Post(this HttpClient c, string url, object? body = null) =>
        c.PostAsJsonAsync(url, body ?? new { }, Json);

    public const string AdodbLog =
        "[ERR] Application startup failed\nSystem.IO.FileNotFoundException: Could not load file or assembly 'ADODB, Version=7.0.3300.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a' or one of its dependencies.\n" +
        "   at OrderService.Data.LegacyRecordsetAdapter..ctor(String name)\nRuntime=.NET Framework 4.8 password=Hunter2!";

    public const string DnsLog =
        "System.Net.Http.HttpRequestException: No such host is known. (payments-api.internal:443)\n   at CheckoutApi.Payments.PaymentsClient.AuthorizeAsync()";

    public static object Analyze(string reference, string log, bool memory = true, string component = "startup", string platform = "VM-A, .NET Framework 4.8") =>
        new { reference, title = reference + " failure", application = "OrderService", environment = "Production", platform, component, logText = log, memoryEnabled = memory, isSynthetic = true };

    public static object Worked(string rootCause, string resolution, params (string, string)[] steps) => new
    {
        outcome = "Worked", verifiedByHuman = true, rootCause, resolution,
        attemptedSteps = steps.Select(s => new { description = s.Item1, outcome = s.Item2 }).ToArray(),
    };
}
