using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using ResolveIQ.Application.Abstractions;
using ResolveIQ.Application.Logs;
using ResolveIQ.Domain;
using ResolveIQ.Infrastructure.Groq;

namespace ResolveIQ.UnitTests;

public class GroqAdapterTests
{
    private const string ValidJson = """{"summary":"Missing ADODB, similar to INC-1042","hypotheses":[{"title":"Missing interop assembly","rationale":"r","confidenceLabel":"Medium"}],"diagnosticSteps":[{"description":"Check bin","expectedObservation":"x","safetyNote":"read-only"}],"relatedIncidentIds":["INC-1042"],"limitations":[],"needsMoreInformation":[]}""";

    private static HttpResponseMessage Completion(string content) =>
        StubHandler.Json(new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = content } }) }.ToJsonString());

    private static GroqLlmAnalysisService Service(StubHandler h, string? key = "gsk_testkeytestkeytestkey1234") =>
        new(new HttpClient(h), new GroqOptions { ApiKey = key, BaseUrl = "https://groq.test/openai/v1" }, new StaticCorrelationContext(), NullLogger<GroqLlmAnalysisService>.Instance);

    private static IncidentContext Ctx() =>
        new("INC-1043", "ADODB", "App", "Prod", "VM", Fingerprinter.Analyze("System.IO.FileNotFoundException: Could not load file or assembly 'ADODB'", "startup"), "log");

    private static readonly List<MemoryEvidence> Evidence = [new() { Reference = "INC-1042", UsedForGuidance = true }];

    [Fact]
    public async Task Success_uses_json_mode_and_keeps_allowed_citations()
    {
        var h = new StubHandler((_, _, _) => Completion(ValidJson));
        var r = await Service(h).AnalyzeAsync(Ctx(), Evidence, default);
        Assert.Equal("groq", r.Provider);
        Assert.Contains("INC-1042", r.Result.Summary);
        Assert.Equal(0, r.UnsupportedCitationsRemoved);
        var body = JsonNode.Parse(h.Calls[0].Body)!;
        Assert.Equal("json_object", body["response_format"]!["type"]!.GetValue<string>());
        Assert.Equal("openai/gpt-oss-120b", body["model"]!.GetValue<string>());
        Assert.EndsWith("/chat/completions", h.Calls[0].Request.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task Citations_not_in_validated_evidence_are_removed()
    {
        var h = new StubHandler((_, _, _) => Completion(ValidJson));
        var r = await Service(h).AnalyzeAsync(Ctx(), [], default);
        Assert.DoesNotContain("INC-1042", r.Result.Summary);
        Assert.True(r.UnsupportedCitationsRemoved >= 2);
    }

    [Fact]
    public async Task Invalid_output_triggers_exactly_one_repair()
    {
        var h = new StubHandler((_, _, i) => Completion(i == 0 ? "Sure! The answer is DNS." : ValidJson));
        var r = await Service(h).AnalyzeAsync(Ctx(), Evidence, default);
        Assert.Equal(2, h.Calls.Count);
        Assert.NotNull(r.Note);
    }

    [Fact]
    public async Task Invalid_output_twice_fails_as_invalid_output()
    {
        var h = new StubHandler((_, _, _) => Completion("nope"));
        var ex = await Assert.ThrowsAsync<LlmProviderException>(() => Service(h).AnalyzeAsync(Ctx(), Evidence, default));
        Assert.Equal(LlmFailureKind.InvalidOutput, ex.Kind);
        Assert.Equal(2, h.Calls.Count);
    }

    [Fact]
    public async Task Bad_request_retries_once_without_json_mode()
    {
        var h = new StubHandler((_, _, i) => i == 0 ? StubHandler.Status(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"json_validate_failed\"}}") : Completion(ValidJson));
        await Service(h).AnalyzeAsync(Ctx(), Evidence, default);
        Assert.Null(JsonNode.Parse(h.Calls[1].Body)!["response_format"]);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, LlmFailureKind.RateLimited)]
    [InlineData(HttpStatusCode.Unauthorized, LlmFailureKind.Unauthorized)]
    [InlineData(HttpStatusCode.ServiceUnavailable, LlmFailureKind.ServerError)]
    [InlineData(HttpStatusCode.Forbidden, LlmFailureKind.RateLimited)]
    public async Task Maps_provider_errors_without_leaking_key(HttpStatusCode status, LlmFailureKind kind)
    {
        var h = new StubHandler((_, _, _) => StubHandler.Status(status, "{\"error\":{\"message\":\"quota limit\"}}"));
        var ex = await Assert.ThrowsAsync<LlmProviderException>(() => Service(h).AnalyzeAsync(Ctx(), Evidence, default));
        Assert.Equal(kind, ex.Kind);
        Assert.DoesNotContain("gsk_", ex.Message);
    }

    [Theory]
    [InlineData("https://res.services.ai.azure.com", "gpt-4.1-mini", "https://res.services.ai.azure.com/openai/v1/chat/completions", "gpt-4.1-mini")]
    [InlineData("https://res.openai.azure.com/openai/deployments/dep1/chat/completions?api-version=2025-01-01-preview", null,
        "https://res.openai.azure.com/openai/deployments/dep1/chat/completions?api-version=2025-01-01-preview", "dep1")]
    public void Azure_endpoint_forms_resolve_to_chat_url(string endpoint, string? deployment, string expectedUrl, string expectedModel)
    {
        var o = GroqOptions.ForAzure(endpoint, "azkey", deployment, null);
        Assert.Equal(expectedUrl, o.ChatCompletionsUrl);
        Assert.Equal(expectedModel, o.Model);
        Assert.True(o.IsAzure);
    }

    [Fact]
    public async Task Azure_uses_api_key_header_not_bearer()
    {
        var h = new StubHandler((_, _, _) => Completion(ValidJson));
        var svc = new GroqLlmAnalysisService(new HttpClient(h), GroqOptions.ForAzure("https://res.services.ai.azure.com", "azkey123", "gpt-4.1-mini", null),
            new StaticCorrelationContext(), NullLogger<GroqLlmAnalysisService>.Instance);
        var r = await svc.AnalyzeAsync(Ctx(), Evidence, default);
        Assert.Equal("azure-openai", r.Provider);
        Assert.Equal("gpt-4.1-mini", JsonNode.Parse(h.Calls[0].Body)!["model"]!.GetValue<string>());
        Assert.Null(h.Calls[0].Request.Headers.Authorization);
        Assert.Equal("azkey123", h.Calls[0].Request.Headers.GetValues("api-key").Single());
    }

    [Fact]
    public async Task Not_configured_never_calls_provider()
    {
        var h = new StubHandler((_, _, _) => throw new InvalidOperationException("should not be called"));
        var ex = await Assert.ThrowsAsync<LlmProviderException>(() => Service(h, key: "your-groq-key").AnalyzeAsync(Ctx(), Evidence, default));
        Assert.Equal(LlmFailureKind.NotConfigured, ex.Kind);
        Assert.Empty(h.Calls);
    }
}
