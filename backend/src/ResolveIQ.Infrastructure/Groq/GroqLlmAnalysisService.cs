using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using ResolveIQ.Application.Abstractions;
using ResolveIQ.Application.Analysis;
using ResolveIQ.Domain;

namespace ResolveIQ.Infrastructure.Groq;

public sealed class GroqOptions
{
    public const string GroqProvider = "groq";
    public const string AzureProvider = "azure-openai";

    public string Provider { get; set; } = GroqProvider;
    public string? ApiKey { get; set; }
    public string Model { get; set; } = "openai/gpt-oss-120b";
    public string BaseUrl { get; set; } = "https://api.groq.com/openai/v1";
    /// <summary>Azure classic (deployment-scoped) API version; null for OpenAI-style /v1 surfaces.</summary>
    public string? ApiVersion { get; set; }
    public int TimeoutSeconds { get; set; } = 45;
    public double Temperature { get; set; } = 0.2;
    public int MaxCompletionTokens { get; set; } = 4096;

    public bool IsAzure => Provider == AzureProvider;
    public bool IsDeploymentScoped => BaseUrl.Contains("/openai/deployments/", StringComparison.OrdinalIgnoreCase);
    public string DisplayName => IsAzure ? "Azure OpenAI" : "Groq";

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ApiKey) && !ApiKey.Contains("your", StringComparison.OrdinalIgnoreCase) &&
        !ApiKey.Contains('<') && !ApiKey.Contains("REPLACE", StringComparison.OrdinalIgnoreCase);

    public string ChatCompletionsUrl => IsDeploymentScoped
        ? $"{BaseUrl.TrimEnd('/')}/chat/completions?api-version={ApiVersion}"
        : $"{BaseUrl.TrimEnd('/')}/chat/completions";

    /// <summary>
    /// Builds Azure OpenAI options from an endpoint in any common portal form:
    /// resource root (https://x.openai.azure.com/), the /openai/v1 surface, or a full deployment
    /// chat-completions URL (…/openai/deployments/{name}/chat/completions?api-version=…).
    /// </summary>
    public static GroqOptions ForAzure(string endpoint, string apiKey, string? deployment, string? apiVersion)
    {
        var uri = new Uri(endpoint.Trim());
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        var version = !string.IsNullOrWhiteSpace(apiVersion) ? apiVersion : query["api-version"];
        var path = uri.AbsolutePath.TrimEnd('/');
        if (path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) path = path[..^"/chat/completions".Length];
        var root = uri.GetLeftPart(UriPartial.Authority);

        const string marker = "/openai/deployments/";
        var idx = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        string baseUrl, model;
        if (idx >= 0)
        {
            var urlDeployment = path[(idx + marker.Length)..].Split('/')[0];
            model = string.IsNullOrWhiteSpace(deployment) ? urlDeployment : deployment!;
            baseUrl = $"{root}{path[..idx]}{marker}{model}";
            version ??= "2024-10-21";
        }
        else
        {
            if (string.IsNullOrWhiteSpace(deployment))
                throw new InvalidOperationException("AZURE_OPENAI_DEPLOYMENT is required when AZURE_OPENAI_ENDPOINT does not include a deployment.");
            model = deployment!;
            baseUrl = path.Length == 0 ? $"{root}/openai/v1" : $"{root}{path}";
            version = null;
        }

        return new GroqOptions { Provider = AzureProvider, ApiKey = apiKey, Model = model, BaseUrl = baseUrl, ApiVersion = version };
    }
}

/// <summary>OpenAI-compatible chat-completions analysis (Groq by default, or Azure OpenAI) with strict JSON validation and one repair attempt.</summary>
public sealed class GroqLlmAnalysisService(HttpClient http, GroqOptions options, ICorrelationContext correlation, ILogger<GroqLlmAnalysisService> logger)
    : ILlmAnalysisService
{
    public string Provider => options.Provider;
    public string ModelId => options.Model;
    public bool IsConfigured => options.IsConfigured;

    public async Task<LlmAnalysisOutput> AnalyzeAsync(IncidentContext context, IReadOnlyList<MemoryEvidence> evidence, CancellationToken ct)
    {
        if (!IsConfigured) throw new LlmProviderException(LlmFailureKind.NotConfigured, $"{Name} API key is not configured.");
        var allowed = evidence.Where(e => e.UsedForGuidance).Select(e => e.Reference.ToUpperInvariant()).ToHashSet();
        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = PromptTemplates.System },
            new JsonObject { ["role"] = "user", ["content"] = PromptTemplates.BuildUserPrompt(context, evidence) },
        };

        var content = await CompleteAsync(messages, ct);
        try
        {
            var (result, removed) = LlmOutputParser.Parse(content, allowed);
            return new LlmAnalysisOutput(result, Provider, ModelId, PromptVersions, removed, null);
        }
        catch (LlmProviderException ex) when (ex.Kind == LlmFailureKind.InvalidOutput)
        {
            logger.LogWarning("LLM output invalid ({Error}); attempting one repair. correlation={CorrelationId}", ex.Message, correlation.CorrelationId);
            messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = Truncate(content, 6000) });
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = PromptTemplates.BuildRepairPrompt(ex.Message) });
            var repaired = await CompleteAsync(messages, ct);
            var (result, removed) = LlmOutputParser.Parse(repaired, allowed);
            return new LlmAnalysisOutput(result, Provider, ModelId, PromptVersions, removed, "Output repaired after one validation failure.");
        }
    }

    private const string PromptVersions = PromptTemplates.Version;

    public async Task<(bool Ok, string? Error)> ProbeAsync(CancellationToken ct)
    {
        if (!IsConfigured) return (false, $"{Name} API key is not configured.");
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, ProbeUrl);
            Authorize(req);
            using var resp = await http.SendAsync(req, ct);
            return resp.IsSuccessStatusCode ? (true, null) : (false, $"{Name} /models returned HTTP {(int)resp.StatusCode}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (false, $"{Name} unreachable: {ex.GetType().Name}");
        }
    }

    private async Task<string> CompleteAsync(JsonArray messages, CancellationToken ct)
    {
        try
        {
            return await SendAsync(messages, jsonMode: true, ct);
        }
        catch (LlmProviderException ex) when (ex.Kind == LlmFailureKind.BadRequest)
        {
            // Some models reject response_format or fail JSON-mode validation; retry once without it.
            logger.LogInformation("LLM rejected JSON mode ({Message}); retrying without response_format", ex.Message);
            return await SendAsync(messages, jsonMode: false, ct);
        }
    }

    private async Task<string> SendAsync(JsonArray messages, bool jsonMode, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = options.Model,
            ["messages"] = messages.DeepClone(),
            ["temperature"] = options.Temperature,
            ["max_completion_tokens"] = options.MaxCompletionTokens,
        };
        if (jsonMode) body["response_format"] = new JsonObject { ["type"] = "json_object" };

        using var req = new HttpRequestMessage(HttpMethod.Post, options.ChatCompletionsUrl)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        Authorize(req);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
        HttpResponseMessage resp;
        try
        {
            resp = await http.SendAsync(req, cts.Token);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new LlmProviderException(LlmFailureKind.Timeout, $"{Name} request timed out.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new LlmProviderException(LlmFailureKind.Network, $"{Name} unreachable: {ex.Message}", ex);
        }

        using (resp)
        {
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                var msg = ErrorMessage(text);
                var kind = resp.StatusCode switch
                {
                    // Azure returns 403 for quota/throttling states that are not credential problems.
                    HttpStatusCode.Forbidden when msg.Contains("quota", StringComparison.OrdinalIgnoreCase) => LlmFailureKind.RateLimited,
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => LlmFailureKind.Unauthorized,
                    HttpStatusCode.TooManyRequests => LlmFailureKind.RateLimited,
                    HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity => LlmFailureKind.BadRequest,
                    _ when (int)resp.StatusCode >= 500 => LlmFailureKind.ServerError,
                    _ => LlmFailureKind.BadRequest,
                };
                logger.LogWarning("LLM HTTP {Status} kind={Kind} correlation={CorrelationId}", (int)resp.StatusCode, kind, correlation.CorrelationId);
                throw new LlmProviderException(kind, $"{Name} HTTP {(int)resp.StatusCode}: {msg}");
            }

            JsonNode? node;
            try { node = JsonNode.Parse(text); }
            catch (System.Text.Json.JsonException) { throw new LlmProviderException(LlmFailureKind.InvalidOutput, $"{Name} returned a non-JSON envelope."); }
            var content = node?["choices"]?[0]?["message"]?["content"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(content))
                throw new LlmProviderException(LlmFailureKind.InvalidOutput, $"{Name} response contained no message content.");
            logger.LogInformation("LLM completion ok model={Model} promptTokens={Prompt} completionTokens={Completion} correlation={CorrelationId}",
                options.Model, node?["usage"]?["prompt_tokens"]?.ToString(), node?["usage"]?["completion_tokens"]?.ToString(), correlation.CorrelationId);
            return content;
        }
    }

    private string Name => options.DisplayName;

    private string ProbeUrl
    {
        get
        {
            if (!options.IsDeploymentScoped) return $"{options.BaseUrl.TrimEnd('/')}/models";
            var idx = options.BaseUrl.IndexOf("/openai/deployments/", StringComparison.OrdinalIgnoreCase);
            return $"{options.BaseUrl[..idx]}/openai/models?api-version={options.ApiVersion}";
        }
    }

    private void Authorize(HttpRequestMessage req)
    {
        if (options.IsAzure) req.Headers.Add("api-key", options.ApiKey);
        else req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
    }

    private static string ErrorMessage(string body)
    {
        try
        {
            var m = JsonNode.Parse(body)?["error"]?["message"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(m)) return Truncate(m, 300);
        }
        catch (System.Text.Json.JsonException) { }
        return Truncate(body, 300);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
