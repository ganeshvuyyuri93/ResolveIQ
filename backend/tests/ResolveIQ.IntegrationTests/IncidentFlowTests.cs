using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using ResolveIQ.Domain;

namespace ResolveIQ.IntegrationTests;

public class IncidentFlowTests
{
    private static async Task<(Guid Id, JsonElement Investigation)> AnalyzeAsync(HttpClient c, object request)
    {
        var r = await c.Post("/api/incidents/analyze", request);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var json = await r.ReadJson();
        return (json.GetProperty("incident").GetProperty("id").GetGuid(), json.GetProperty("investigation"));
    }

    private static async Task SeedAdodbHistoryAsync(HttpClient c, string reference = "INC-1042")
    {
        var (id, _) = await AnalyzeAsync(c, Api.Analyze(reference, Api.AdodbLog, memory: false));
        (await c.Post($"/api/incidents/{id}/feedback", Api.Worked(
            "ADODB interop assembly missing from bin after dependency configuration change",
            "Corrected the ADODB reference configuration and redeployed",
            ("Restart the OrderService application pool", "Failed"),
            ("Enable Fusion assembly binding log", "Useful")))).EnsureSuccessStatusCode();
        await (await c.Post($"/api/incidents/{id}/memory/sync")).ReadJson();
    }

    [Fact]
    public async Task Full_flow_analyze_feedback_outbox_then_memory_improves_next_incident()
    {
        using var f = new ApiFactory();
        var c = f.CreateClient();

        var (id, first) = await AnalyzeAsync(c, Api.Analyze("INC-1042", Api.AdodbLog));
        Assert.Equal("NoRelevantMemory", first.GetProperty("memoryState").GetString());
        Assert.Equal("fake-llm", first.GetProperty("provider").GetString());

        var detail = await (await c.GetAsync($"/api/incidents/{id}")).ReadJson();
        Assert.DoesNotContain("Hunter2!", detail.GetProperty("sanitizedLog").GetString());
        Assert.True(detail.GetProperty("redactionCount").GetInt32() > 0);
        Assert.Equal("FileNotFoundException", detail.GetProperty("errorType").GetString());

        var fb = await (await c.Post($"/api/incidents/{id}/feedback", Api.Worked(
            "ADODB interop assembly missing from bin", "Corrected the ADODB reference and redeployed",
            ("Restart the OrderService application pool", "Failed")))).ReadJson();
        Assert.Equal("Pending", fb.GetProperty("memorySyncStatus").GetString());
        Assert.Equal(0, f.Memory.RetainCalls);

        var synced = await (await c.Post($"/api/incidents/{id}/memory/sync")).ReadJson();
        Assert.Equal("Synced", synced.GetProperty("memorySyncStatus").GetString());
        await c.Post($"/api/incidents/{id}/memory/sync");
        Assert.Equal(1, f.Memory.RetainCalls);
        Assert.Equal("resolveiq-INC-1042-v1", Assert.Single(f.Memory.Documents).DocumentId);

        var (_, second) = await AnalyzeAsync(c, Api.Analyze("INC-1043", Api.AdodbLog, platform: "VM-B, .NET Framework 4.7.2"));
        Assert.Equal("Used", second.GetProperty("memoryState").GetString());
        var related = second.GetProperty("result").GetProperty("relatedIncidents");
        Assert.Equal("INC-1042", related[0].GetProperty("reference").GetString());
        var firstStep = second.GetProperty("result").GetProperty("diagnosticSteps")[0].GetProperty("description").GetString()!;
        Assert.DoesNotContain("Restart", firstStep, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Memory_off_never_calls_recall()
    {
        using var f = new ApiFactory();
        var c = f.CreateClient();
        var (_, inv) = await AnalyzeAsync(c, Api.Analyze("INC-5001", Api.AdodbLog, memory: false));
        Assert.Equal("Disabled", inv.GetProperty("memoryState").GetString());
        Assert.Equal(0, f.Memory.RecallCalls);
    }

    [Fact]
    public async Task Memory_disabled_by_configuration_overrides_request()
    {
        using var f = new ApiFactory(memoryEnabled: false);
        var c = f.CreateClient();
        var (id, inv) = await AnalyzeAsync(c, Api.Analyze("INC-5002", Api.AdodbLog, memory: true));
        Assert.Equal("Disabled", inv.GetProperty("memoryState").GetString());
        (await c.Post($"/api/incidents/{id}/feedback", Api.Worked("rc", "fix"))).EnsureSuccessStatusCode();
        Assert.Equal(0, f.Memory.RecallCalls);
        Assert.Equal(0, f.Memory.RetainCalls);
    }

    [Fact]
    public async Task Llm_rate_limit_degrades_to_labeled_fallback()
    {
        using var f = new ApiFactory();
        f.Llm.FailWith = Application.Abstractions.LlmFailureKind.RateLimited;
        var c = f.CreateClient();
        var (_, inv) = await AnalyzeAsync(c, Api.Analyze("INC-5003", Api.AdodbLog));
        Assert.True(inv.GetProperty("degraded").GetBoolean());
        Assert.Contains("429", inv.GetProperty("degradedReason").GetString());
        Assert.Equal("offline-heuristic", inv.GetProperty("provider").GetString());
        Assert.NotEmpty(inv.GetProperty("result").GetProperty("hypotheses").EnumerateArray());
    }

    [Fact]
    public async Task Memory_unavailable_still_returns_analysis()
    {
        using var f = new ApiFactory();
        f.Memory.FailRecall = true;
        var c = f.CreateClient();
        var (_, inv) = await AnalyzeAsync(c, Api.Analyze("INC-5004", Api.AdodbLog));
        Assert.Equal("Unavailable", inv.GetProperty("memoryState").GetString());
        Assert.Contains("429", inv.GetProperty("memoryError").GetString());
        Assert.NotEmpty(inv.GetProperty("result").GetProperty("hypotheses").EnumerateArray());
    }

    [Fact]
    public async Task Transient_retain_failure_is_retried_without_duplicates()
    {
        using var f = new ApiFactory();
        var c = f.CreateClient();
        var (id, _) = await AnalyzeAsync(c, Api.Analyze("INC-5005", Api.AdodbLog));
        f.Memory.FailRetainTransient = true;
        await c.Post($"/api/incidents/{id}/feedback", Api.Worked("rc", "fix"));
        var d = await (await c.Post($"/api/incidents/{id}/memory/sync")).ReadJson();
        Assert.Equal("Pending", d.GetProperty("memoryWrites")[0].GetProperty("status").GetString());

        f.Memory.FailRetainTransient = false;
        d = await (await c.Post($"/api/incidents/{id}/memory/sync")).ReadJson();
        Assert.Equal("Synced", d.GetProperty("memorySyncStatus").GetString());
        await c.Post($"/api/incidents/{id}/memory/sync");
        Assert.Equal(2, f.Memory.RetainCalls);
        Assert.Single(f.Memory.Documents);
    }

    [Fact]
    public async Task Correction_supersedes_previous_feedback_and_memory_uses_current_version()
    {
        using var f = new ApiFactory();
        var c = f.CreateClient();
        const string replLog = "Microsoft.Data.SqlClient.SqlException (0x80131904): This database is not enabled for publication.\nError Number: 14013\n   at ReportingSync.Replication.PublicationManager.StartSnapshot()";
        var (id, _) = await AnalyzeAsync(c, Api.Analyze("INC-2041", replLog, component: "replication"));
        await c.Post($"/api/incidents/{id}/feedback", Api.Worked("Network latency", "Increased QueryTimeout", ("Increase the replication agent QueryTimeout", "Worked")));
        await c.Post($"/api/incidents/{id}/memory/sync");
        var d = await (await c.Post($"/api/incidents/{id}/feedback", Api.Worked("Publish option cleared by database restore", "Re-enabled publishing with sp_replicationdboption",
            ("Increase the replication agent QueryTimeout", "Failed")))).ReadJson();
        await c.Post($"/api/incidents/{id}/memory/sync");

        var feedback = d.GetProperty("feedback").EnumerateArray().ToList();
        Assert.Equal(2, feedback.Count);
        var v1 = feedback.Single(x => x.GetProperty("version").GetInt32() == 1);
        Assert.False(v1.GetProperty("isCurrent").GetBoolean());
        Assert.Equal(2, f.Memory.Documents.Count);

        var (_, probe) = await AnalyzeAsync(c, Api.Analyze("INC-2042", replLog, component: "replication"));
        var ev = probe.GetProperty("evidence").EnumerateArray().Single(e => e.GetProperty("reference").GetString() == "INC-2041");
        Assert.Equal("Publish option cleared by database restore", ev.GetProperty("rootCause").GetString());
        Assert.Equal(2, ev.GetProperty("currentFeedbackVersion").GetInt32());
        Assert.Contains("Increase the replication agent QueryTimeout", ev.GetProperty("failedAttempts").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task Negative_control_does_not_cite_unrelated_history()
    {
        using var f = new ApiFactory();
        var c = f.CreateClient();
        await SeedAdodbHistoryAsync(c);
        var (_, inv) = await AnalyzeAsync(c, Api.Analyze("INC-3041", Api.DnsLog, component: "payments-client", platform: "AKS .NET 8"));
        Assert.True(f.Memory.RecallCalls > 0);
        Assert.Equal("NoRelevantMemory", inv.GetProperty("memoryState").GetString());
        Assert.Empty(inv.GetProperty("result").GetProperty("relatedIncidents").EnumerateArray());
        Assert.DoesNotContain("INC-1042", inv.GetProperty("result").GetProperty("summary").GetString());
        Assert.All(inv.GetProperty("evidence").EnumerateArray(), e => Assert.False(e.GetProperty("usedForGuidance").GetBoolean()));
    }

    [Fact]
    public async Task Compare_reports_off_and_on_metrics()
    {
        using var f = new ApiFactory();
        var c = f.CreateClient();
        await SeedAdodbHistoryAsync(c);
        var cmp = await (await c.Post("/api/lab/compare", Api.Analyze("INC-1043", Api.AdodbLog))).ReadJson();
        Assert.Equal("Disabled", cmp.GetProperty("offMetrics").GetProperty("memoryState").GetString());
        Assert.Contains("INC-1042", cmp.GetProperty("onMetrics").GetProperty("citedIncidents").EnumerateArray().Select(x => x.GetString()));
        Assert.False(cmp.GetProperty("onMetrics").GetProperty("failedFixRepeatedAsPrimary").GetBoolean());
    }

    [Fact]
    public async Task Insights_group_recurring_and_flag_unsupported_reflect_citations()
    {
        using var f = new ApiFactory();
        var c = f.CreateClient();
        await SeedAdodbHistoryAsync(c, "INC-1042");
        await SeedAdodbHistoryAsync(c, "INC-1044");
        var r = await (await c.GetAsync("/api/insights/recurring?reflect=true")).ReadJson();
        var group = r.GetProperty("patterns")[0];
        Assert.Equal(2, group.GetProperty("count").GetInt32());
        var reflection = r.GetProperty("reflection");
        Assert.Contains("INC-9999", reflection.GetProperty("unsupportedCitations").EnumerateArray().Select(x => x.GetString()));
        Assert.DoesNotContain("INC-9999", reflection.GetProperty("text").GetString());
    }
}

public class ApiContractTests
{
    [Fact]
    public async Task Status_never_exposes_secrets()
    {
        using var f = new ApiFactory();
        var c = f.CreateClient();
        var text = await (await c.GetAsync("/api/system/status")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(ApiFactory.HindsightSecret, text);
        Assert.DoesNotContain(ApiFactory.GroqSecret, text);
        Assert.DoesNotContain("token=", text);
    }

    [Fact]
    public async Task Demo_endpoints_are_forbidden_when_demo_mode_is_off()
    {
        using var f = new ApiFactory(demoMode: false);
        var c = f.CreateClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await c.Post("/api/demo/seed")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.Post("/api/demo/reset")).StatusCode);
    }

    [Fact]
    public async Task Demo_seed_is_idempotent()
    {
        using var f = new ApiFactory();
        var c = f.CreateClient();
        var first = await (await c.Post("/api/demo/seed")).ReadJson();
        Assert.Contains("INC-1042", first.GetProperty("created").EnumerateArray().Select(x => x.GetString()));
        var second = await (await c.Post("/api/demo/seed")).ReadJson();
        Assert.Empty(second.GetProperty("created").EnumerateArray());
        Assert.Equal(3, f.Memory.RetainCalls);
    }

    [Fact]
    public async Task Invalid_feedback_returns_validation_problem()
    {
        using var f = new ApiFactory();
        var c = f.CreateClient();
        var created = await (await c.Post("/api/incidents/analyze", Api.Analyze("INC-6001", Api.AdodbLog, memory: false))).ReadJson();
        var id = created.GetProperty("incident").GetProperty("id").GetGuid();
        var r = await c.Post($"/api/incidents/{id}/feedback", new { outcome = "Worked", verifiedByHuman = false });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("root cause", await r.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await c.Post($"/api/incidents/{Guid.NewGuid()}/feedback", Api.Worked("a", "b"))).StatusCode);
    }

    [Fact]
    public async Task Upload_rejects_binary_and_accepts_log()
    {
        using var f = new ApiFactory();
        var c = f.CreateClient();

        using var bad = new MultipartFormDataContent { { new ByteArrayContent([0x4D, 0x5A, 0x00, 0x01]), "file", "evil.log" }, { new StringContent("x"), "title" } };
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsync("/api/incidents/upload", bad)).StatusCode);

        var file = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(Api.DnsLog));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        using var good = new MultipartFormDataContent { { file, "file", "incident.log" }, { new StringContent("DNS failure"), "title" }, { new StringContent("false"), "memoryEnabled" } };
        var r = await c.PostAsync("/api/incidents/upload", good);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        Assert.Equal("DnsResolution", (await r.ReadJson()).GetProperty("incident").GetProperty("errorType").GetString());
    }

    [Fact]
    public async Task Errors_include_correlation_id()
    {
        using var f = new ApiFactory();
        var c = f.CreateClient();
        var r = await c.GetAsync($"/api/incidents/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.True(r.Headers.Contains("X-Correlation-ID"));
        Assert.Contains("correlationId", await r.Content.ReadAsStringAsync());
    }
}
