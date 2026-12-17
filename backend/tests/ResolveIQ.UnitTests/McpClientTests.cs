using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using ResolveIQ.Application.Abstractions;
using ResolveIQ.Infrastructure.Hindsight;

namespace ResolveIQ.UnitTests;

public class McpClientTests
{
    private static readonly Uri Endpoint = new("https://hindsight.example/mcp/bank-1/");

    private static string Result(JsonObject? body, long id) => new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = body }.ToJsonString();

    private static long IdOf(string body) => JsonNode.Parse(body)?["id"]?.GetValue<long>() ?? 0;
    private static string MethodOf(string body) => JsonNode.Parse(body)?["method"]?.GetValue<string>() ?? "";

    private static StubHandler Server(Func<string, string, HttpResponseMessage>? toolCall = null, bool sse = false) => new((req, body, _) =>
    {
        var method = MethodOf(body);
        var id = IdOf(body);
        HttpResponseMessage Reply(JsonObject r) => sse ? StubHandler.Sse(Result(r, id)) : StubHandler.Json(Result(r, id));
        return method switch
        {
            "initialize" => StubHandler.Json(Result(new JsonObject { ["protocolVersion"] = "2025-06-18" }, id), sessionId: "sess-123"),
            "notifications/initialized" => StubHandler.Status(HttpStatusCode.Accepted),
            "tools/list" => Reply(new JsonObject
            {
                ["tools"] = new JsonArray(
                    new JsonObject { ["name"] = "retain", ["inputSchema"] = new JsonObject { ["properties"] = new JsonObject { ["content"] = new JsonObject(), ["document_id"] = new JsonObject(), ["tags"] = new JsonObject() }, ["required"] = new JsonArray("content") } },
                    new JsonObject { ["name"] = "recall", ["inputSchema"] = new JsonObject { ["properties"] = new JsonObject { ["query"] = new JsonObject(), ["max_results"] = new JsonObject() } } },
                    new JsonObject { ["name"] = "delete_bank" }),
            }),
            "tools/call" => toolCall?.Invoke(body, id.ToString()) ?? Reply(new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "ResolveIQ incident: INC-1042\nFeedback version: 1" }),
            }),
            _ => StubHandler.Status(HttpStatusCode.BadRequest),
        };
    });

    private static McpStreamableHttpClient Client(StubHandler h) => new(new HttpClient(h), Endpoint, "test-key", NullLogger.Instance);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Initializes_once_and_sends_session_and_protocol_headers(bool sse)
    {
        var h = Server(sse: sse);
        using var c = Client(h);
        var tools = await c.ListToolsAsync(default);
        var call = await c.CallToolAsync("recall", new JsonObject { ["query"] = "adodb" }, default);

        Assert.Equal(3, tools.Count);
        Assert.Contains("INC-1042", call.Text);
        Assert.Equal(["initialize", "notifications/initialized", "tools/list", "tools/call"], h.Calls.Select(c => MethodOf(c.Body)));
        var last = h.Calls[^1].Request;
        Assert.Equal("sess-123", last.Headers.GetValues("Mcp-Session-Id").Single());
        Assert.Equal("2025-06-18", last.Headers.GetValues("MCP-Protocol-Version").Single());
        Assert.Equal("Bearer", last.Headers.Authorization?.Scheme);
        Assert.Contains("text/event-stream", last.Headers.Accept.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, false, "401")]
    [InlineData(HttpStatusCode.TooManyRequests, true, "429")]
    [InlineData(HttpStatusCode.BadGateway, true, "502")]
    public async Task Maps_http_errors(HttpStatusCode status, bool transient, string text)
    {
        var h = new StubHandler((_, _, _) => StubHandler.Status(status, "nope"));
        using var c = Client(h);
        var ex = await Assert.ThrowsAsync<McpException>(() => c.ListToolsAsync(default));
        Assert.Equal((int)status, ex.HttpStatus);
        Assert.Equal(transient, ex.Transient);
        Assert.Contains(text, ex.Message);
        Assert.DoesNotContain("test-key", ex.Message);
    }

    [Fact]
    public async Task Reinitializes_once_when_session_expires()
    {
        var expired = false;
        var inner = Server();
        var h = new StubHandler((req, body, i) =>
        {
            if (MethodOf(body) == "tools/call" && !expired) { expired = true; return StubHandler.Status(HttpStatusCode.NotFound); }
            return inner.Respond(req, body, i);
        });
        using var c = Client(h);
        var r = await c.CallToolAsync("recall", new JsonObject(), default);
        Assert.False(r.IsError);
        Assert.Equal(2, h.Calls.Count(x => MethodOf(x.Body) == "initialize"));
    }

    [Fact]
    public async Task Hindsight_service_uses_schema_mapping_and_never_calls_non_allowlisted_tools()
    {
        var h = Server();
        using var c = Client(h);
        var svc = new HindsightMcpMemoryService(c, new StaticCorrelationContext(), NullLogger<HindsightMcpMemoryService>.Instance);

        var recall = await svc.RecallAsync(new MemoryQuery("ADODB startup", 5, "INC-1043"), default);
        var retain = await svc.RetainVerifiedOutcomeAsync(new MemoryRetainRequest("resolveiq-INC-1042-v1", "narrative", ["status:verified"],
            new Dictionary<string, string> { ["reference"] = "INC-1042" }, "INC-1042"), default);

        Assert.True(recall.Success);
        Assert.Single(recall.Items);
        Assert.True(retain.Success);
        var calls = h.Calls.Where(x => MethodOf(x.Body) == "tools/call").Select(x => JsonNode.Parse(x.Body)!["params"]!).ToList();
        Assert.All(calls, p => Assert.Contains(p!["name"]!.GetValue<string>(), HindsightMcpMemoryService.AllowedOperations));
        Assert.Equal(5, calls[0]!["arguments"]!["max_results"]!.GetValue<int>());
        Assert.Equal("resolveiq-INC-1042-v1", calls[1]!["arguments"]!["document_id"]!.GetValue<string>());
        Assert.Equal("narrative", calls[1]!["arguments"]!["content"]!.GetValue<string>());
    }

    [Fact]
    public async Task Hindsight_recall_failure_returns_unavailable_result_instead_of_throwing()
    {
        var h = new StubHandler((_, _, _) => StubHandler.Status(HttpStatusCode.Unauthorized));
        using var c = Client(h);
        var svc = new HindsightMcpMemoryService(c, new StaticCorrelationContext(), NullLogger<HindsightMcpMemoryService>.Instance);
        var r = await svc.RecallAsync(new MemoryQuery("q", 5, null), default);
        Assert.False(r.Success);
        Assert.Contains("401", r.Error);
    }

    [Fact]
    public void Recall_arguments_follow_alternate_schema_names()
    {
        var tool = new McpTool("recall", null, JsonNode.Parse("""{"properties":{"question":{},"top_k":{}},"required":["question"]}""")!.AsObject());
        var args = HindsightMcpMemoryService.BuildRecallArguments(tool, new MemoryQuery("why", 3, null));
        Assert.Equal("why", args["question"]!.GetValue<string>());
        Assert.Equal(3, args["top_k"]!.GetValue<int>());
    }

    [Fact]
    public void Live_hindsight_schema_maps_nullable_tags_and_metadata_and_prefers_sync_retain()
    {
        // Property shapes copied from the live Hindsight MCP server (hindsight-mcp-server 1.3.0) tools/list.
        var schema = JsonNode.Parse("""
        {"type":"object","required":["content"],"properties":{
          "content":{"type":"string"},"context":{"default":"general","type":"string"},
          "timestamp":{"anyOf":[{"type":"string"},{"type":"null"}],"default":null},
          "tags":{"anyOf":[{"items":{"type":"string"},"type":"array"},{"type":"null"}],"default":null},
          "metadata":{"anyOf":[{"additionalProperties":{"type":"string"},"type":"object"},{"type":"null"}],"default":null},
          "document_id":{"anyOf":[{"type":"string"},{"type":"null"}],"default":null}}}
        """)!.AsObject();
        var tools = new List<McpTool> { new("retain", null, schema), new("sync_retain", null, schema.DeepClone().AsObject()), new("recall", null, null) };

        var tool = HindsightMcpMemoryService.FindTool(tools, "retain")!;
        var args = HindsightMcpMemoryService.BuildRetainArguments(tool, new MemoryRetainRequest("resolveiq-INC-1042-v2", "narrative",
            ["resolveiq", "status:verified"], new Dictionary<string, string> { ["incident_reference"] = "INC-1042" }, "INC-1042"));

        Assert.Equal("sync_retain", tool.Name);
        Assert.Equal("recall", HindsightMcpMemoryService.FindTool(tools, "recall")!.Name);
        Assert.IsType<JsonArray>(args["tags"]);
        Assert.Equal("INC-1042", args["metadata"]!["incident_reference"]!.GetValue<string>());
        Assert.Equal("resolveiq-INC-1042-v2", args["document_id"]!.GetValue<string>());
    }

    [Fact]
    public void Placeholder_configuration_is_not_live()
    {
        Assert.False(new HindsightOptions { McpUrl = "https://api.hindsight.vectorize.io/mcp/{bank_id}/", ApiKey = "abc" }.IsLiveConfigured);
        Assert.False(new HindsightOptions { McpUrl = "https://h.example/mcp/b/", ApiKey = "your-key-here" }.IsLiveConfigured);
        Assert.True(new HindsightOptions { McpUrl = "https://h.example/mcp/b/", ApiKey = "hsk_realistic" }.IsLiveConfigured);
        Assert.Equal("https://h.example/mcp/b/", new HindsightOptions { McpUrl = "https://h.example/mcp/b/?token=x" }.SafeEndpoint);
    }
}
