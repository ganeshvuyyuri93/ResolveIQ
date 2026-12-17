using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using ResolveIQ.Application.Abstractions;

namespace ResolveIQ.Infrastructure.Hindsight;

public sealed class HindsightOptions
{
    public string? McpUrl { get; set; }
    public string? ApiKey { get; set; }
    public int TimeoutSeconds { get; set; } = 30;
    public string OfflineStorePath { get; set; } = "data/offline-memory.json";

    public bool IsLiveConfigured =>
        Uri.TryCreate(McpUrl, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" &&
        !string.IsNullOrWhiteSpace(ApiKey) && !IsPlaceholder(ApiKey) && !IsPlaceholder(McpUrl);

    private static bool IsPlaceholder(string? v) =>
        v is null || v.Contains("your", StringComparison.OrdinalIgnoreCase) || v.Contains('<') || v.Contains("changeme", StringComparison.OrdinalIgnoreCase) ||
        v.Contains("{bank", StringComparison.OrdinalIgnoreCase) || v.Contains("REPLACE", StringComparison.OrdinalIgnoreCase);

    /// <summary>Endpoint without credentials or query string, safe for status output.</summary>
    public string? SafeEndpoint =>
        Uri.TryCreate(McpUrl, UriKind.Absolute, out var u) ? $"{u.Scheme}://{u.Host}{u.AbsolutePath}" : null;
}

/// <summary>
/// Live Hindsight memory over MCP. Only the allowlisted tools retain, recall and reflect are ever invoked; argument
/// names are mapped from each tool's discovered input schema rather than guessed. The retain operation uses the
/// blocking <c>sync_retain</c> variant when the server exposes it.
/// </summary>
public sealed class HindsightMcpMemoryService(
    McpStreamableHttpClient client,
    ICorrelationContext correlation,
    ILogger<HindsightMcpMemoryService> logger) : IHindsightMemoryService
{
    public static readonly string[] AllowedOperations = ["retain", "recall", "reflect"];
    private static readonly string[] ContentKeys = ["content", "text", "memory", "input", "data"];
    private static readonly string[] QueryKeys = ["query", "question", "q", "text", "prompt", "input"];
    private static readonly string[] MaxKeys = ["max_results", "limit", "top_k", "k", "max_memories", "n"];
    private static readonly string[] DocIdKeys = ["document_id", "documentId", "doc_id"];

    public string Mode => MemoryModes.Live;

    public async Task<MemoryRecallResult> RecallAsync(MemoryQuery query, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var tool = await ResolveToolAsync("recall", ct);
            var args = BuildRecallArguments(tool, query);
            var result = await client.CallToolAsync(tool.Name, args, ct);
            Log("recall", tool.Name, sw.ElapsedMilliseconds, !result.IsError);
            if (result.IsError) return MemoryRecallResult.Failed($"Hindsight recall returned an error: {Trim(result.Text)}", sw.ElapsedMilliseconds);
            return new MemoryRecallResult(true, NormalizeRecall(result).Take(query.MaxResults * 2).ToList(), sw.ElapsedMilliseconds, null);
        }
        catch (McpException ex)
        {
            Log("recall", "recall", sw.ElapsedMilliseconds, false, ex.Message);
            return MemoryRecallResult.Failed(ex.Message, sw.ElapsedMilliseconds);
        }
    }

    public async Task<MemoryRetainResult> RetainVerifiedOutcomeAsync(MemoryRetainRequest request, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var tool = await ResolveToolAsync("retain", ct);
            var args = BuildRetainArguments(tool, request);
            var result = await client.CallToolAsync(tool.Name, args, ct);
            Log("retain", tool.Name, sw.ElapsedMilliseconds, !result.IsError);
            if (result.IsError)
            {
                var transient = result.Text.Contains("rate", StringComparison.OrdinalIgnoreCase) ||
                                result.Text.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
                                result.Text.Contains("temporar", StringComparison.OrdinalIgnoreCase);
                return new MemoryRetainResult(false, null, transient, $"Hindsight retain returned an error: {Trim(result.Text)}", sw.ElapsedMilliseconds);
            }
            return new MemoryRetainResult(true, ExtractId(result) ?? request.DocumentId, false, null, sw.ElapsedMilliseconds);
        }
        catch (McpException ex)
        {
            Log("retain", "retain", sw.ElapsedMilliseconds, false, ex.Message);
            return new MemoryRetainResult(false, null, ex.Transient, ex.Message, sw.ElapsedMilliseconds);
        }
    }

    public async Task<MemoryReflectResult> ReflectAsync(string question, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var tool = await ResolveToolAsync("reflect", ct);
            var args = new JsonObject();
            var key = PickKey(tool, QueryKeys) ?? FirstRequiredString(tool) ?? "query";
            args[key] = question;
            var result = await client.CallToolAsync(tool.Name, args, ct);
            Log("reflect", tool.Name, sw.ElapsedMilliseconds, !result.IsError);
            if (result.IsError) return new MemoryReflectResult(false, string.Empty, sw.ElapsedMilliseconds, $"Hindsight reflect returned an error: {Trim(result.Text)}");
            return new MemoryReflectResult(true, ExtractReflectText(result), sw.ElapsedMilliseconds, null);
        }
        catch (McpException ex)
        {
            Log("reflect", "reflect", sw.ElapsedMilliseconds, false, ex.Message);
            return new MemoryReflectResult(false, string.Empty, sw.ElapsedMilliseconds, ex.Message);
        }
    }

    public async Task<MemoryHealth> CheckHealthAsync(CancellationToken ct)
    {
        try
        {
            var tools = await client.ListToolsAsync(ct, refresh: true);
            var mapping = AllowedOperations
                .Select(op => FindTool(tools, op) is { } t ? new MemoryToolSummary(op, t.Name, t.Properties, t.Required) : new MemoryToolSummary(op, "(missing)", [], []))
                .ToList();
            var missing = mapping.Where(m => m.ToolName == "(missing)").Select(m => m.Operation).ToList();
            return new MemoryHealth(Mode, true, missing.Count == 0,
                missing.Count == 0 ? null : $"Required MCP tools not found: {string.Join(", ", missing)}",
                tools.Select(t => t.Name).OrderBy(n => n).ToList(), mapping, client.Endpoint.GetLeftPart(UriPartial.Path));
        }
        catch (McpException ex)
        {
            return new MemoryHealth(Mode, true, false, ex.Message, [], [], client.Endpoint.GetLeftPart(UriPartial.Path));
        }
    }

    // ---------- argument mapping (public for tests) ----------

    public static JsonObject BuildRetainArguments(McpTool tool, MemoryRetainRequest r)
    {
        var props = tool.InputSchema?["properties"] as JsonObject;
        var args = new JsonObject();
        if (props is null || props.Count == 0)
        {
            args["content"] = r.Narrative;
            return args;
        }
        var contentKey = PickKey(tool, ContentKeys) ?? FirstRequiredString(tool)
                         ?? throw new McpException($"Cannot map retain content: tool '{tool.Name}' schema has no content-like parameter.");
        args[contentKey] = r.Narrative;
        if (PickKey(tool, DocIdKeys) is { } docKey) args[docKey] = r.DocumentId;
        if (props.ContainsKey("context")) args["context"] = $"ResolveIQ human-confirmed incident outcome for {r.IncidentReference}";
        if (props.ContainsKey("tags")) args["tags"] = IsType(props["tags"], "string") ? string.Join(",", r.Tags) : new JsonArray(r.Tags.Select(t => (JsonNode)JsonValue.Create(t)!).ToArray());
        if (props.ContainsKey("metadata") && IsType(props["metadata"], "object"))
        {
            var meta = new JsonObject();
            foreach (var (k, v) in r.Metadata) meta[k] = v;
            args["metadata"] = meta;
        }
        if (props.ContainsKey("timestamp")) args["timestamp"] = DateTime.UtcNow.ToString("O");
        return args;
    }

    public static JsonObject BuildRecallArguments(McpTool tool, MemoryQuery q)
    {
        var props = tool.InputSchema?["properties"] as JsonObject;
        var args = new JsonObject();
        var queryKey = props is null || props.Count == 0 ? "query" : PickKey(tool, QueryKeys) ?? FirstRequiredString(tool) ?? "query";
        args[queryKey] = q.Query;
        if (PickKey(tool, MaxKeys) is { } maxKey) args[maxKey] = q.MaxResults;
        return args;
    }

    public static IReadOnlyList<RecalledMemory> NormalizeRecall(McpToolResult result)
    {
        var node = result.StructuredContent ?? TryParse(result.Text);
        if (node is null)
            return string.IsNullOrWhiteSpace(result.Text) ? [] : [new RecalledMemory(result.Text, null, null, result.Text)];

        var array = node as JsonArray;
        if (array is null && node is JsonObject obj)
            foreach (var k in new[] { "results", "memories", "items", "facts", "data", "matches" })
                if (obj[k] is JsonArray a) { array = a; break; }
        if (array is null) return [new RecalledMemory(Text(node) ?? node.ToJsonString(), Id(node), Score(node), node.ToJsonString())];

        var items = new List<RecalledMemory>();
        foreach (var el in array)
        {
            if (el is null) continue;
            var text = Text(el) ?? el.ToJsonString();
            items.Add(new RecalledMemory(text, Id(el), Score(el), el.ToJsonString()));
        }
        return items;
    }

    /// <summary>
    /// Blocking variants preferred over the plain tool. Hindsight's <c>retain</c> is asynchronous; <c>sync_retain</c>
    /// returns only once the memory is stored and recallable, so "Remembered" in the UI is truthful.
    /// </summary>
    private static readonly Dictionary<string, string[]> PreferredToolNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["retain"] = ["sync_retain"],
    };

    public static McpTool? FindTool(IReadOnlyList<McpTool> tools, string operation) =>
        PreferredToolNames.GetValueOrDefault(operation, [])
            .Select(p => tools.FirstOrDefault(t => t.Name.Equals(p, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(t => t is not null) ??
        tools.FirstOrDefault(t => t.Name.Equals(operation, StringComparison.OrdinalIgnoreCase)) ??
        tools.FirstOrDefault(t => t.Name.EndsWith("_" + operation, StringComparison.OrdinalIgnoreCase) ||
                                  t.Name.EndsWith("." + operation, StringComparison.OrdinalIgnoreCase));

    private async Task<McpTool> ResolveToolAsync(string operation, CancellationToken ct)
    {
        if (!AllowedOperations.Contains(operation)) throw new McpException($"Operation '{operation}' is not allowlisted.");
        var tools = await client.ListToolsAsync(ct);
        return FindTool(tools, operation) ?? throw new McpException($"Hindsight MCP server does not expose a '{operation}' tool.");
    }

    private static string? PickKey(McpTool tool, IEnumerable<string> candidates)
    {
        var props = tool.Properties;
        return candidates.FirstOrDefault(c => props.Contains(c, StringComparer.Ordinal)) ??
               candidates.Select(c => props.FirstOrDefault(p => p.Equals(c, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(p => p is not null);
    }

    private static string? FirstRequiredString(McpTool tool)
    {
        var props = tool.InputSchema?["properties"] as JsonObject;
        return tool.Required.FirstOrDefault(r => props?[r] is null || IsType(props[r], "string"));
    }

    private static bool IsType(JsonNode? schema, string type) =>
        schema?["type"] switch
        {
            JsonValue v => v.ToString() == type,
            JsonArray a => a.Any(x => x?.ToString() == type),
            // Nullable parameters are commonly declared as anyOf/oneOf: [{ "type": T }, { "type": "null" }].
            _ => new[] { "anyOf", "oneOf" }.Any(k => schema?[k] is JsonArray alts && alts.Any(alt => IsType(alt, type))),
        };

    private static JsonNode? TryParse(string text)
    {
        var t = text.Trim();
        if (!(t.StartsWith('{') || t.StartsWith('['))) return null;
        try { return JsonNode.Parse(t); } catch (JsonException) { return null; }
    }

    private static string? Text(JsonNode n) => n switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonObject o => new[] { "text", "content", "memory", "fact", "narrative", "summary" }
            .Select(k => o[k] is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : null).FirstOrDefault(s => s is not null),
        _ => null,
    };

    private static string? Id(JsonNode n) => n is JsonObject o
        ? new[] { "id", "memory_id", "memoryId", "document_id", "documentId", "uuid" }
            .Select(k => o[k]?.ToString()).FirstOrDefault(s => !string.IsNullOrEmpty(s))
        : null;

    private static double? Score(JsonNode n) => n is JsonObject o
        ? new[] { "score", "relevance", "similarity", "rank_score" }
            .Select(k => o[k] is JsonValue v && v.TryGetValue<double>(out var d) ? d : (double?)null).FirstOrDefault(d => d is not null)
        : null;

    private static string? ExtractId(McpToolResult result)
    {
        var node = result.StructuredContent ?? TryParse(result.Text);
        if (node is null) return null;
        if (Id(node) is { } id) return id;
        foreach (var k in new[] { "memory", "result", "data", "operation_id" })
            if (node is JsonObject o && o[k] is { } inner)
                return inner is JsonValue ? inner.ToString() : Id(inner);
        return null;
    }

    private static string ExtractReflectText(McpToolResult result)
    {
        var node = result.StructuredContent ?? TryParse(result.Text);
        if (node is JsonObject o)
            foreach (var k in new[] { "text", "answer", "response", "reflection", "content" })
                if (o[k] is JsonValue v && v.TryGetValue<string>(out var s)) return s;
        return result.Text;
    }

    private static string Trim(string s) => s.Length > 300 ? s[..300] : s;

    private void Log(string op, string tool, long ms, bool ok, string? error = null) =>
        logger.LogInformation("Hindsight op={Operation} tool={Tool} ok={Ok} latencyMs={Latency} correlation={CorrelationId} error={Error}",
            op, tool, ok, ms, correlation.CorrelationId, error);
}
