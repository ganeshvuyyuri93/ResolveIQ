using ResolveIQ.Application.Abstractions;
using ResolveIQ.Application.Analysis;
using ResolveIQ.Domain;

namespace ResolveIQ.UnitTests;

public class FeedbackRulesTests
{
    [Fact]
    public void Worked_requires_root_cause_resolution_and_human_confirmation()
    {
        var errors = FeedbackRules.Validate(FeedbackOutcome.Worked, "", "", false, []);
        Assert.Equal(3, errors.Count);
        Assert.Empty(FeedbackRules.Validate(FeedbackOutcome.Worked, "rc", "fix", true, []));
    }

    [Fact]
    public void Failed_requires_attempt_and_is_never_a_verified_resolution()
    {
        Assert.NotEmpty(FeedbackRules.Validate(FeedbackOutcome.Failed, null, null, true, []));
        var f = new ResolutionFeedback { Outcome = FeedbackOutcome.Failed, VerifiedByHuman = true, RootCause = "x", Resolution = "restart" };
        Assert.False(FeedbackRules.IsVerifiedResolution(f));
        Assert.Equal(MemoryRecordStatus.Failed, FeedbackRules.MemoryStatusFor(f));
        Assert.True(FeedbackRules.IsEligibleForMemory(f));
    }

    [Fact]
    public void Unverified_feedback_is_not_eligible_for_memory()
    {
        Assert.False(FeedbackRules.IsEligibleForMemory(new ResolutionFeedback { Outcome = FeedbackOutcome.Worked, VerifiedByHuman = false }));
    }

    [Fact]
    public void Superseded_feedback_is_not_current()
    {
        var f = new ResolutionFeedback { Outcome = FeedbackOutcome.Worked, VerifiedByHuman = true, RootCause = "a", Resolution = "b", SupersededByFeedbackId = Guid.NewGuid() };
        Assert.False(f.IsVerifiedResolution);
    }
}

public class LlmOutputParserTests
{
    private static readonly IReadOnlySet<string> Allowed = new HashSet<string> { "INC-1042" };

    [Fact]
    public void Parses_fenced_json_and_strips_unknown_incident_references()
    {
        const string content = """
            ```json
            {"summary":"Like INC-1042 and INC-9999","hypotheses":[{"title":"Missing ADODB","rationale":"seen in INC-9999","confidenceLabel":"high",
             "supportingEvidence":["INC-1042 verified","INC-7777 only"],"counterEvidence":[]}],
             "diagnosticSteps":[{"description":"Check bin","expectedObservation":"x","safetyNote":"read-only"}],
             "relatedIncidentIds":["INC-1042","INC-5555"],"limitations":[],"needsMoreInformation":[]}
            ```
            """;
        var (r, removed) = LlmOutputParser.Parse(content, Allowed);
        Assert.Contains("INC-1042", r.Summary);
        Assert.DoesNotContain("INC-9999", r.Summary + r.Hypotheses[0].Rationale);
        Assert.Equal(ConfidenceLabel.High, r.Hypotheses[0].ConfidenceLabel);
        Assert.Single(r.Hypotheses[0].SupportingEvidence);
        Assert.Equal(4, removed);
        Assert.Equal(1, r.DiagnosticSteps[0].Order);
    }

    [Theory]
    [InlineData("")]
    [InlineData("I think it's DNS.")]
    [InlineData("{\"summary\":\"x\"}")]
    [InlineData("{\"summary\":\"\",\"hypotheses\":[{\"title\":\"a\"}]}")]
    [InlineData("{\"summary\":\"x\",\"hypotheses\":[{\"title\":\"a\"]}")]
    public void Rejects_invalid_output(string content)
    {
        var ex = Assert.Throws<LlmProviderException>(() => LlmOutputParser.Parse(content, Allowed));
        Assert.Equal(LlmFailureKind.InvalidOutput, ex.Kind);
    }

    [Fact]
    public void Caps_hypotheses_at_five()
    {
        var hyps = string.Join(',', Enumerable.Range(1, 8).Select(i => $"{{\"title\":\"h{i}\"}}"));
        var (r, _) = LlmOutputParser.Parse($"{{\"summary\":\"s\",\"hypotheses\":[{hyps}]}}", Allowed);
        Assert.Equal(5, r.Hypotheses.Count);
    }
}

public class GuidanceGuardTests
{
    private static MemoryEvidence Used(string reference, params string[] failed) => new()
    {
        Reference = reference, UsedForGuidance = true, Verified = true, Outcome = "Worked", FailedAttempts = [.. failed],
    };

    [Fact]
    public void Demotes_previously_failed_restart_below_other_steps()
    {
        var result = new AnalysisResult
        {
            Hypotheses = [new Hypothesis { Title = "Missing ADODB like INC-1042" }],
            DiagnosticSteps =
            [
                new DiagnosticStep { Order = 1, Description = "Restart the service after verifying dependencies" },
                new DiagnosticStep { Order = 2, Description = "Compare the bin folder with build output" },
            ],
        };
        var evidence = new List<MemoryEvidence> { Used("INC-1042", "Restart the OrderService application pool / service") };

        GuidanceGuard.Apply(result, evidence);

        Assert.Equal("Compare the bin folder with build output", result.DiagnosticSteps[0].Description);
        Assert.Equal("INC-1042", result.DiagnosticSteps[1].PreviouslyFailedIn);
        Assert.Equal(2, result.DiagnosticSteps[1].Order);
        Assert.False(GuidanceGuard.FailedFixIsPrimary(result, evidence[0].FailedAttempts));
        Assert.Contains("Demoted previously failed action", evidence[0].Influence);
        Assert.Single(result.RelatedIncidents);
    }

    [Fact]
    public void Unused_evidence_never_becomes_a_related_incident_or_demotes()
    {
        var result = new AnalysisResult { DiagnosticSteps = [new DiagnosticStep { Order = 1, Description = "Restart the pod" }] };
        var weak = new MemoryEvidence { Reference = "INC-2041", UsedForGuidance = false, FailedAttempts = ["Restart the pod"] };
        GuidanceGuard.Apply(result, [weak]);
        Assert.Null(result.DiagnosticSteps[0].PreviouslyFailedIn);
        Assert.Empty(result.RelatedIncidents);
        Assert.Null(weak.Influence);
        Assert.True(GuidanceGuard.FailedFixIsPrimary(result, ["restart the pod now"]));
    }

    [Theory]
    [InlineData("Restart the service after verifying dependencies", "Restart the OrderService application pool", true)]
    [InlineData("Check DNS resolution for the host", "Restart the OrderService application pool", false)]
    [InlineData("Increase replication agent QueryTimeout to 1800", "Increase the replication agent QueryTimeout", true)]
    public void Resemblance(string a, string b, bool expected) => Assert.Equal(expected, TextSimilarity.Resembles(a, b));
}
