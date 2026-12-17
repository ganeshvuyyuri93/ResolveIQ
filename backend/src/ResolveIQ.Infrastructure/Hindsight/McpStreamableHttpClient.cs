using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace ResolveIQ.Infrastructure.Hindsight;

public sealed class McpException(string message, int? httpStatus = null, bool transient = false, Exception? inner = null)
    : Exception(message, inner)
{
    public int? HttpStatus { get; } = httpStatus;
    public bool Transient { get; } = transient;
}

public sealed record McpTool(string Name, string? Description, JsonObject? InputSchema)
{
    public IReadOnlyList<string> Properties =>
        InputSchema?["properties"] is JsonObject p ? p.Select(kv => kv.Key).ToList() : [];

    public IReadOnlyList<string> Required =>
        InputSchema?["required"] is JsonArray r ? r.Select(n => n?.GetValue<string>() ?? string.Empty).Where(s => s.Length > 0).ToList() : [];
}

public sealed record McpToolResult(bool IsError, string Text, JsonNode? StructuredContent, string RawJson);

/// <summary>
/// Minimal MCP client for the Streamable HTTP transport (JSON-RPC 2.0 over POST, JSON or SSE responses).
/// Handles initialize/initialized, Mcp-Session-Id, tools/list pagination and tools/call. Never logs the API key.
/// </summary>
public sealed class McpStreamableHttpClient(HttpClient http, Uri endpoint, string apiKey, ILogger logger) : IDisposable
{
    public const string ProtocolVersion = "2025-06-18";
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private string? _sessionId;
    private string? _negotiatedVersion;
    private bool _initialized;
    private long _nextId;
    private IReadOnlyList<McpTool>? _toolsCache;

    public Uri Endpoint => endpoint;

    public async Task EnsureInitializedAsync(CancellationToken ct)
    {
        if (_initialized) return;
        await _initLock.WaitAsync(ct);
        try
        {
            if (_initialized) return;
            _sessionId = null;
            var result = await SendRequestAsync("initialize", new JsonObject
            {
                ["protocolVersion"] = ProtocolVersion,
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "ResolveIQ", ["version"] = "1.0.0" },
            }, ct, allowReinit: false);
            _negotiatedVersion = result?["protocolVersion"]?.GetValue<string>() ?? ProtocolVersion;
            await SendNotificationAsync("notifications/initialized", ct);
            _initialized = true;
            logger.LogInformation("MCP session initialized protocol={Protocol} session={HasSession}", _negotiatedVersion, _sessionId is not null);
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken ct, bool refresh = false)
    {
        if (_toolsCache is not null && !refresh) return _toolsCache;
        await EnsureInitializedAsync(ct);
        var tools = new List<McpTool>();
        string? cursor = null;
        for (var page = 0; page < 20; page++)
        {
            var p = new JsonObject();
            if (cursor is not null) p["cursor"] = cursor;
            var result = await SendRequestAsync("tools/list", p, ct);
            if (result?["tools"] is JsonArray arr)
                foreach (var t in arr.OfType<JsonObject>())
                    tools.Add(new McpTool(t["name"]?.GetValue<string>() ?? string.Empty, t["description"]?.GetValue<string>(),
                        t["inputSchema"]?.DeepClone() as JsonObject));
            cursor = result?["nextCursor"]?.GetValue<string>();
            if (string.IsNullOrEmpty(cursor)) break;
        }
        _toolsCache = tools;
        return tools;
    }

    public async Task<McpToolResult> CallToolAsync(string name, JsonObject arguments, CancellationToken ct)
    {
        await EnsureInitializedAsync(ct);
        var result = await SendRequestAsync("tools/call", new JsonObject { ["name"] = name, ["arguments"] = arguments }, ct)
                     ?? throw new McpException($"tools/call {name} returned no result.");
        var isError = result["isError"]?.GetValue<bool>() ?? false;
        var text = new StringBuilder();
        if (result["content"] is JsonArray content)
            foreach (var c in content.OfType<JsonObject>())
                if (c["type"]?.GetValue<string>() == "text") text.AppendLine(c["text"]?.GetValue<string>());
        return new McpToolResult(isError, text.ToString().Trim(), result["structuredContent"], result.ToJsonString());
    }

    private async Task<JsonNode?> SendRequestAsync(string method, JsonObject @params, CancellationToken ct, bool allowReinit = true)
    {
        var id = Interlocked.Increment(ref _nextId);
        var body = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = @params.DeepClone() };
        using var response = await PostAsync(body, ct);

        if (response.StatusCode == HttpStatusCode.NotFound && _sessionId is not null && allowReinit)
        {
            // Session expired on the server: re-initialize once and retry.
            logger.LogInformation("MCP session expired (404); re-initializing");
            _initialized = false;
            _toolsCache = null;
            await EnsureInitializedAsync(ct);
            return await SendRequestAsync(method, @params, ct, allowReinit: false);
        }

        await ThrowForStatusAsync(response, method, ct);
        if (response.Headers.TryGetValues("Mcp-Session-Id", out var sid)) _sessionId = sid.FirstOrDefault() ?? _sessionId;

        var message = await ReadResponseMessageAsync(response, id, ct)
                      ?? throw new McpException($"MCP {method}: no JSON-RPC response received.", transient: true);
        if (message["error"] is JsonObject err)
        {
            var code = err["code"]?.GetValue<int>() ?? 0;
            throw new McpException($"MCP {method} error {code}: {err["message"]?.GetValue<string>()}", transient: code == -32603);
        }
        return message["result"];
    }

    private async Task SendNotificationAsync(string method, CancellationToken ct)
    {
        var body = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        using var response = await PostAsync(body, ct);
        await ThrowForStatusAsync(response, method, ct);
    }

    private async Task<HttpResponseMessage> PostAsync(JsonObject body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        if (_sessionId is not null) req.Headers.TryAddWithoutValidation("Mcp-Session-Id", _sessionId);
        if (_negotiatedVersion is not null) req.Headers.TryAddWithoutValidation("MCP-Protocol-Version", _negotiatedVersion);
        try
        {
            return await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new McpException("MCP request timed out.", transient: true, inner: ex);
        }
        catch (HttpRequestException ex)
        {
            throw new McpException($"MCP endpoint unreachable: {ex.Message}", transient: true, inner: ex);
        }
    }

    private static async Task ThrowForStatusAsync(HttpResponseMessage response, string method, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        var status = (int)response.StatusCode;
        string detail;
        try { detail = (await response.Content.ReadAsStringAsync(ct)).Trim(); } catch { detail = string.Empty; }
        if (detail.Length > 300) detail = detail[..300];
        var message = status switch
        {
            401 => "Hindsight rejected the API key (401 Unauthorized).",
            402 => "Hindsight reports insufficient credits (402 Payment Required).",
            403 => "Hindsight denied access to this bank or tool (403 Forbidden).",
            404 => "Hindsight MCP endpoint or bank not found (404).",
            429 => "Hindsight rate limit reached (429).",
            >= 500 => $"Hindsight server error ({status}).",
            _ => $"Hindsight MCP {method} failed with HTTP {status}.",
        };
        throw new McpException($"{message} {detail}".Trim(), status, transient: status == 429 || status >= 500);
    }

    /// <summary>Reads either a single JSON body or an SSE stream and returns the message whose id matches.</summary>
    internal static async Task<JsonObject?> ReadResponseMessageAsync(HttpResponseMessage response, long id, CancellationToken ct)
    {
        var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
        if (response.StatusCode == HttpStatusCode.Accepted) return null;
        if (mediaType.Equals("text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var data = new StringBuilder();
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (line.Length == 0)
                {
                    if (TryMatch(data.ToString(), id) is { } match) return match;
                    data.Clear();
                    continue;
                }
                if (line.StartsWith("data:", StringComparison.Ordinal))
                    data.Append(line.AsSpan(5).TrimStart(' ')).Append('\n');
            }
            return TryMatch(data.ToString(), id);
        }

        var text = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(text)) return null;
        var node = JsonNode.Parse(text);
        if (node is JsonArray batch) return batch.OfType<JsonObject>().FirstOrDefault(m => IdMatches(m, id));
        return node as JsonObject;
    }

    private static JsonObject? TryMatch(string data, long id)
    {
        if (string.IsNullOrWhiteSpace(data)) return null;
        try
        {
            return JsonNode.Parse(data) is JsonObject o && IdMatches(o, id) ? o : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IdMatches(JsonObject o, long id) =>
        o["id"] is JsonValue v && (v.TryGetValue<long>(out var n) ? n == id : v.ToString() == id.ToString());

    public void Dispose() => _initLock.Dispose();
}
