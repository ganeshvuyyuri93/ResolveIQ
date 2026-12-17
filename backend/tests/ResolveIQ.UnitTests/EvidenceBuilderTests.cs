using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ResolveIQ.Application.Abstractions;
using ResolveIQ.Application.Memory;
using ResolveIQ.Domain;
using ResolveIQ.Infrastructure.Persistence;

namespace ResolveIQ.UnitTests;

public sealed class EvidenceBuilderTests : IDisposable
{
    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    private readonly AppDbContext _db;

    public EvidenceBuilderTests()
    {
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }

    private static Incident NewIncident(string reference, string type = "FileNotFoundException", string code = "ADODB", string component = "startup") => new()
    {
        Reference = reference, Title = reference, Application = "App", Component = component, ErrorType = type, ErrorCode = code,
        Fingerprint = $"{type}|{code}|{component}", Platform = ".NET Framework 4.8", RuntimeVersion = ".NET Framework 4.8",
    };

    private static RecalledMemory Mem(string reference, int version) =>
        new($"ResolveIQ incident: {reference}\nFeedback version: {version}\nRoot cause: old", $"resolveiq-{reference}-v{version}", 0.9, "{}");

    [Fact]
    public async Task Superseded_memory_is_replaced_by_current_local_feedback()
    {
        var past = NewIncident("INC-2041", "SqlException", "SQL-14013", "replication");
        var v1 = new ResolutionFeedback { Version = 1, Outcome = FeedbackOutcome.Worked, VerifiedByHuman = true, RootCause = "network latency", Resolution = "timeout" };
        var v2 = new ResolutionFeedback { Version = 2, Outcome = FeedbackOutcome.Worked, VerifiedByHuman = true, RootCause = "publish option cleared by restore", Resolution = "sp_replicationdboption",
            AttemptedSteps = [new AttemptedStep("Increase the QueryTimeout", AttemptOutcome.Failed)] };
        v1.SupersededByFeedbackId = v2.Id;
        past.Feedback.AddRange([v1, v2]);
        _db.Incidents.Add(past);
        await _db.SaveChangesAsync();

        var current = NewIncident("INC-2050", "SqlException", "SQL-14013", "replication");
        var ev = await new MemoryEvidenceBuilder(_db).BuildAsync(current, [Mem("INC-2041", 1)], default);

        var e = Assert.Single(ev);
        Assert.Equal(ProvenanceStatus.Superseded, e.Provenance);
        Assert.Equal("publish option cleared by restore", e.RootCause);
        Assert.Equal(2, e.CurrentFeedbackVersion);
        Assert.True(e.UsedForGuidance);
        Assert.Contains("Increase the QueryTimeout", e.FailedAttempts);
    }

    [Fact]
    public async Task Weak_unverified_unknown_and_self_references_are_not_used()
    {
        var dns = NewIncident("INC-3000", "DnsResolution", "DNS", "network");
        dns.Feedback.Add(new ResolutionFeedback { Outcome = FeedbackOutcome.Worked, VerifiedByHuman = true, RootCause = "a", Resolution = "b" });
        var unverified = NewIncident("INC-3001");
        unverified.Feedback.Add(new ResolutionFeedback { Outcome = FeedbackOutcome.Worked, VerifiedByHuman = false, RootCause = "a", Resolution = "b" });
        _db.Incidents.AddRange(dns, unverified);
        await _db.SaveChangesAsync();

        var current = NewIncident("INC-3999");
        var items = new[] { Mem("INC-3000", 1), Mem("INC-3001", 1), Mem("INC-8888", 1), Mem("INC-3999", 1), new RecalledMemory("some generic memory", "m1", 0.2, "{}") };
        var ev = await new MemoryEvidenceBuilder(_db).BuildAsync(current, items, default);

        Assert.All(ev, e => Assert.False(e.UsedForGuidance));
        Assert.DoesNotContain(ev, e => e.Reference == "INC-3999");
        Assert.Equal(EvidenceStrength.Weak, ev.Single(e => e.Reference == "INC-3000").Strength);
        Assert.Equal(ProvenanceStatus.LocalUnverified, ev.Single(e => e.Reference == "INC-3001").Provenance);
        Assert.Equal(ProvenanceStatus.NotFoundLocally, ev.Single(e => e.Reference == "INC-8888").Provenance);
        Assert.Contains(ev, e => e.Reference == "(unattributed memory)");
    }

    [Fact]
    public void Same_exception_type_with_a_different_signature_is_weak()
    {
        var adodb = NewIncident("INC-1042");
        var log4net = NewIncident("INC-6002", code: "log4net");
        var adodbAgain = NewIncident("INC-1043", component: "other");

        Assert.Equal(EvidenceStrength.Weak, MemoryEvidenceBuilder.Compare(log4net, adodb).Strength);
        Assert.Equal(EvidenceStrength.Strong, MemoryEvidenceBuilder.Compare(adodbAgain, adodb).Strength);
    }
}
