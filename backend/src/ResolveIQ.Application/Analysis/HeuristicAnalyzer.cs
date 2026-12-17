using ResolveIQ.Application.Abstractions;
using ResolveIQ.Domain;

namespace ResolveIQ.Application.Analysis;

/// <summary>
/// Deterministic, rule-based analysis used when no LLM is configured (offline mode) or as a safe fallback when the
/// provider fails. Guidance is derived from generic playbooks plus validated memory evidence — never demo-specific text.
/// </summary>
public static class HeuristicAnalyzer
{
    public const string ProviderName = "offline-heuristic";
    public const string ModelName = "rules-v1";
    public const string PromptVersion = "heuristic-v1";

    private sealed record Playbook(
        (string Title, string Rationale, ConfidenceLabel Confidence)[] Hypotheses,
        (string Description, string Expected, string Safety)[] Steps,
        string[] Needs);

    public static LlmAnalysisOutput AnalyzeOutput(IncidentContext ctx, IReadOnlyList<MemoryEvidence> evidence) =>
        new(Analyze(ctx, evidence), ProviderName, ModelName, PromptVersion, 0, "Deterministic offline analysis (no LLM).");

    public static AnalysisResult Analyze(IncidentContext ctx, IReadOnlyList<MemoryEvidence> evidence)
    {
        var a = ctx.Analysis;
        var playbook = Select(a, ctx.LogExcerpt + "\n" + ctx.Title);
        var subject = string.IsNullOrEmpty(a.ErrorCode) ? a.ErrorType : a.ErrorCode;
        string Fill(string s) => s.Replace("{code}", subject).Replace("{component}", a.Component);

        var result = new AnalysisResult();
        var used = evidence.Where(e => e.UsedForGuidance).OrderBy(e => e.Strength).ToList();

        // Memory-backed hypotheses first: verified resolutions from validated related incidents.
        foreach (var ev in used.Where(e => e.Verified))
        {
            var noDiff = ev.Differences.Count == 0;
            var confidence = ev.Strength == EvidenceStrength.Strong
                ? (noDiff ? ConfidenceLabel.High : ConfidenceLabel.Medium)
                : (noDiff ? ConfidenceLabel.Medium : ConfidenceLabel.Low);
            var h = new Hypothesis
            {
                Title = $"Same root cause as {ev.Reference}: {ev.RootCause}",
                Rationale = $"{ev.Reference} had a matching failure and its root cause was confirmed by an engineer. " +
                            $"Matches: {string.Join("; ", ev.MatchReasons)}." +
                            (noDiff ? string.Empty : $" Differences to rule out: {string.Join("; ", ev.Differences)}."),
                ConfidenceLabel = confidence,
                SupportingEvidence = [$"{ev.Reference}: verified root cause '{ev.RootCause}'", .. ev.MatchReasons.Select(r => $"{ev.Reference}: {r}")],
                CounterEvidence = [.. ev.Differences, "Root cause not yet verified for this incident"],
            };
            result.Hypotheses.Add(h);
            result.DiagnosticSteps.Add(new DiagnosticStep
            {
                Description = $"Check whether the verified resolution from {ev.Reference} applies here: {ev.Resolution}",
                ExpectedObservation = "The same condition that caused the earlier incident is present (or ruled out).",
                SafetyNote = "Confirm read-only first; apply any change through the normal deployment/change process.",
            });
            foreach (var useful in ev.UsefulAttempts)
                result.DiagnosticSteps.Add(new DiagnosticStep
                {
                    Description = $"{useful} (was useful in {ev.Reference})",
                    ExpectedObservation = "Evidence confirming or ruling out the recalled root cause.",
                    SafetyNote = TextSimilarity.IsChangeAction(useful)
                        ? "Changes the system — apply only through the normal deployment/change process after read-only checks."
                        : "Read-only diagnostic.",
                });
        }

        foreach (var ev in used.Where(e => !e.Verified && e.Outcome == nameof(FeedbackOutcome.Failed)))
            result.Limitations.Add($"In {ev.Reference} the approach '{ev.Resolution}' did not resolve the issue; root cause there remains unverified.");

        foreach (var (title, rationale, conf) in playbook.Hypotheses)
        {
            var h = new Hypothesis { Title = Fill(title), Rationale = Fill(rationale), ConfidenceLabel = conf };
            h.SupportingEvidence.Add($"Observed: {a.Summary}");
            if (used.Any(e => e.Verified)) h.ConfidenceLabel = ConfidenceLabel.Low;
            result.Hypotheses.Add(h);
        }

        foreach (var (desc, expected, safety) in playbook.Steps)
        {
            var d = Fill(desc);
            if (result.DiagnosticSteps.Any(s => TextSimilarity.Resembles(s.Description, d))) continue;
            result.DiagnosticSteps.Add(new DiagnosticStep { Description = d, ExpectedObservation = Fill(expected), SafetyNote = safety });
        }

        foreach (var ev in used)
            foreach (var failed in ev.FailedAttempts)
                result.Limitations.Add($"'{failed}' did not fix {ev.Reference}; it is not recommended as a primary action.");

        result.Limitations.Add("Root cause is not yet verified for this incident.");
        result.Limitations.Add("Generated by deterministic offline rules (no LLM). Treat as a starting checklist.");
        result.NeedsMoreInformation.AddRange(a.UncertainFields);
        result.NeedsMoreInformation.AddRange(playbook.Needs.Select(Fill));

        var related = used.Count == 0 ? string.Empty : $" Related verified experience: {string.Join(", ", used.Select(e => e.Reference))}.";
        result.Summary = $"{a.ErrorType}{(string.IsNullOrEmpty(a.ErrorCode) ? string.Empty : $" ({a.ErrorCode})")} in {a.Component}: {a.Summary}{related}";
        result.Hypotheses = result.Hypotheses.Take(5).ToList();
        return result;
    }

    private static Playbook Select(Logs.LogAnalysis a, string text)
    {
        var t = text.ToLowerInvariant();
        return a.ErrorType switch
        {
            "FileNotFoundException" or "FileLoadException" => AssemblyLoad,
            "SqlException" when a.ErrorCode == "SQL-REPLICATION" || t.Contains("replication") => Replication,
            "SqlException" when a.ErrorCode is "SQL-18456" or "SQL-LOGIN" => SqlLogin,
            "SqlException" when a.ErrorCode is "SQL-TIMEOUT" or "SQL--2" => Timeout,
            "SqlException" => SqlConnectivity,
            "ORA" => Oracle,
            "OGG" => GoldenGate,
            "DnsResolution" => Dns,
            "Http5xx" => Http5xx,
            "Timeout" => Timeout,
            _ when t.Contains("replication") => Replication,
            _ => Generic,
        };
    }

    private static readonly Playbook AssemblyLoad = new(
        [
            ("Missing or mismatched dependency '{code}' in the deployed output",
             "The runtime could not locate or load '{code}'. Typical causes are the file being absent from the deployment, a different version being deployed, or a binding redirect pointing at an unavailable version.", ConfidenceLabel.Medium),
            ("Platform/bitness or interop registration mismatch",
             "Interop assemblies can fail to load when process bitness or registration differs from what the build expected.", ConfidenceLabel.Low),
            ("Incomplete or interrupted deployment",
             "An interrupted copy can leave assemblies missing until the package is redeployed.", ConfidenceLabel.Low),
        ],
        [
            ("Inspect assembly binding (Fusion) logs for '{code}'", "Probed paths and the exact version/public key token requested", "Read-only diagnostic; disable verbose binding logging afterwards"),
            ("Compare the deployed bin folder with the build output for '{code}'", "A missing or different-version assembly is identified", "Read-only inspection"),
            ("Review binding redirects and platform target (x86/x64/AnyCPU) in configuration", "Version redirects or bitness mismatches are detected", "Read-only; change configuration only through normal deployment"),
            ("Restart the service after verifying dependencies", "Rules out transient file locks only; does not fix missing dependencies", "Low diagnostic value; coordinate restarts with service owners"),
        ],
        ["Runtime/framework version and process bitness", "How the application was deployed and whether it worked previously on this host"]);

    private static readonly Playbook Replication = new(
        [
            ("Replication prerequisite component or configuration missing",
             "Replication setup and agents fail when required feature components or distributor/publisher configuration are absent on the instance.", ConfidenceLabel.Medium),
            ("Replication agent account lacks required permissions",
             "Agents run under service accounts that need access to snapshot folders and databases.", ConfidenceLabel.Low),
            ("Connectivity or name resolution between replication partners",
             "Replication requires partners to reach each other by their server names.", ConfidenceLabel.Low),
        ],
        [
            ("Verify the replication feature/components are installed on the instance (installed features report)", "Replication components are listed as installed, or are missing", "Read-only"),
            ("Check distributor and publisher configuration state", "Distributor configured and publisher registered", "Read-only queries only"),
            ("Review replication agent job history and error details", "Specific agent failure message and time", "Read-only"),
            ("Re-run the failing replication setup step after confirming prerequisites", "Setup step completes", "Perform in a test environment first"),
        ],
        ["SQL Server edition and installed features", "Which replication step failed and the agent account used"]);

    private static readonly Playbook SqlConnectivity = new(
        [
            ("SQL Server instance unreachable from the application host", "Network-related errors usually indicate a wrong server/instance name, blocked port, stopped service or firewall rule.", ConfidenceLabel.Medium),
            ("Connection string points to the wrong server or instance", "Configuration drift between environments commonly changes server names.", ConfidenceLabel.Low),
        ],
        [
            ("Test TCP connectivity from the application host to the SQL Server port", "Port reachable or blocked", "Read-only network test"),
            ("Confirm the server/instance name in the (redacted) connection string matches the target environment", "Correct server and instance", "Never paste credentials into tickets"),
            ("Check SQL Server service and SQL Browser status on the database host", "Services running", "Read-only"),
        ],
        ["Exact SQL error number", "Whether other clients can connect to the same instance"]);

    private static readonly Playbook SqlLogin = new(
        [
            ("Login failed: credentials, disabled login or missing database permission", "Error 18456 indicates authentication or authorization failure; the server log state code narrows the cause.", ConfidenceLabel.Medium),
        ],
        [
            ("Read the SQL Server error log entry for the failed login (state code)", "State code identifies the reason (bad password, disabled login, missing DB)", "Read-only"),
            ("Verify the login exists, is enabled and maps to a user in the default database", "Login and user mapping are present", "Read-only queries"),
        ],
        ["Authentication mode (Windows/SQL) and the identity the app runs as"]);

    private static readonly Playbook Timeout = new(
        [
            ("Dependency latency or blocking causing timeouts", "Timeouts generally indicate slow dependencies, blocking or resource exhaustion rather than outright failures.", ConfidenceLabel.Medium),
            ("Connection pool exhaustion", "Leaked or long-held connections can exhaust the pool and surface as timeouts.", ConfidenceLabel.Low),
        ],
        [
            ("Measure dependency latency around the failure time", "Latency spike correlated with errors", "Read-only"),
            ("Check connection pool and active session metrics", "Pool saturation or blocking sessions identified", "Read-only"),
        ],
        ["Configured timeout values", "Traffic levels at the time of failure"]);

    private static readonly Playbook Oracle = new(
        [("Oracle error {code} raised by the database layer", "Consult the Oracle error reference for {code}; common causes include connectivity, privileges or object state.", ConfidenceLabel.Low)],
        [("Look up {code} in the Oracle error reference and capture the full error stack", "Documented cause and action for {code}", "Read-only")],
        ["Full Oracle error stack and the statement/operation being executed"]);

    private static readonly Playbook GoldenGate = new(
        [("GoldenGate process error {code}", "GoldenGate errors typically relate to parameter files, trail files or database connectivity.", ConfidenceLabel.Low)],
        [("Review the GoldenGate report file for the failing process around {code}", "Process, parameter and trail details for the error", "Read-only")],
        ["Which Extract/Replicat process failed and recent configuration changes"]);

    private static readonly Playbook Dns = new(
        [
            ("Hostname cannot be resolved by the host's DNS resolver", "The error indicates name resolution failed before any connection attempt was made.", ConfidenceLabel.Medium),
            ("DNS record missing or changed for the target host", "A removed or renamed record produces the same failure for every client.", ConfidenceLabel.Low),
            ("Hostname typo or environment-specific name in configuration", "Configuration may reference a name that only exists in another environment.", ConfidenceLabel.Low),
        ],
        [
            ("Resolve the failing hostname from the affected host (e.g. Resolve-DnsName / nslookup)", "Name resolves, or returns NXDOMAIN / timeout", "Read-only"),
            ("Check the DNS servers configured on the affected host", "Expected resolvers are configured and reachable", "Read-only"),
            ("Verify the record exists in the DNS zone and check hosts-file overrides", "Record present with expected value", "Read-only"),
        ],
        ["The exact hostname that failed to resolve", "Whether other hosts can resolve it"]);

    private static readonly Playbook Http5xx = new(
        [
            ("Upstream dependency returned {code}", "A 5xx response indicates the server side failed or was unavailable.", ConfidenceLabel.Medium),
            ("Application pool or upstream process stopped/recycling", "Gateways return 502/503 when the backend process is not available.", ConfidenceLabel.Low),
        ],
        [
            ("Check the upstream service health endpoint and its logs at the failure time", "Upstream error or outage identified", "Read-only"),
            ("Review recent deployments or configuration changes for the upstream service", "Change correlated with the failure", "Read-only"),
        ],
        ["Which upstream endpoint returned the error and its response body (redacted)"]);

    private static readonly Playbook Generic = new(
        [("Insufficient signal to determine a root cause", "No known error signature was recognized; more context is required.", ConfidenceLabel.Low)],
        [
            ("Capture the full exception including inner exceptions and stack trace", "Complete error chain", "Read-only"),
            ("Correlate the failure time with recent deployments and configuration changes", "Candidate change identified", "Read-only"),
        ],
        ["Full stack trace and the operation being performed"]);
}
