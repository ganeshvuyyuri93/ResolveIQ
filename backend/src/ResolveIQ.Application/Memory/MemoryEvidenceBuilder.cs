using Microsoft.EntityFrameworkCore;
using ResolveIQ.Application.Abstractions;
using ResolveIQ.Domain;

namespace ResolveIQ.Application.Memory;

/// <summary>
/// Validates recalled memories against SQLite (the source of truth). Memory is a retrieval signal; the current,
/// non-superseded, human-confirmed feedback in the local database supplies the facts shown as verified.
/// </summary>
public sealed class MemoryEvidenceBuilder(IAppDbContext db)
{
    public const int MaxEvidence = 5;

    public async Task<List<MemoryEvidence>> BuildAsync(Incident current, IReadOnlyList<RecalledMemory> items, CancellationToken ct)
    {
        var currentRef = current.Reference.ToUpperInvariant();
        var perItem = items
            .Select(i => (Item: i, Refs: IncidentReferences.Extract(i.Text + "\n" + i.RawJson).Where(r => r != currentRef).ToList(),
                          SelfOnly: IncidentReferences.Extract(i.Text + "\n" + i.RawJson).All(r => r == currentRef) &&
                                    IncidentReferences.Extract(i.Text + "\n" + i.RawJson).Count > 0))
            .ToList();

        var refs = perItem.SelectMany(p => p.Refs).Distinct().ToList();
        var locals = refs.Count == 0
            ? []
            : await db.Incidents.Include(i => i.Feedback).Where(i => refs.Contains(i.Reference)).ToListAsync(ct);

        var evidence = new List<MemoryEvidence>();
        foreach (var reference in refs)
        {
            var hits = perItem.Where(p => p.Refs.Contains(reference)).Select(p => p.Item).ToList();
            var local = locals.FirstOrDefault(l => l.Reference == reference);
            evidence.Add(BuildForReference(current, reference, hits, local));
        }

        foreach (var orphan in perItem.Where(p => p.Refs.Count == 0 && !p.SelfOnly).Take(2))
        {
            evidence.Add(new MemoryEvidence
            {
                Reference = "(unattributed memory)",
                MemoryId = orphan.Item.Id,
                Snippet = Truncate(orphan.Item.Text, 500),
                ProviderScore = orphan.Item.Score,
                Provenance = ProvenanceStatus.NotFoundLocally,
                ProvenanceNote = "Memory does not reference a ResolveIQ incident; provenance cannot be verified.",
                Strength = EvidenceStrength.Weak,
                UsedForGuidance = false,
                ExclusionReason = "Unattributed memory — shown for transparency only, not used.",
            });
        }

        return evidence
            .OrderByDescending(e => e.UsedForGuidance)
            .ThenBy(e => e.Strength)
            .ThenByDescending(e => e.Verified)
            .Take(MaxEvidence)
            .ToList();
    }

    private static MemoryEvidence BuildForReference(Incident current, string reference, List<RecalledMemory> hits, Incident? local)
    {
        var memVersions = hits.Select(h => IncidentReferences.ExtractFeedbackVersion(h.Text + "\n" + h.RawJson)).Where(v => v.HasValue).Select(v => v!.Value).ToList();
        var ev = new MemoryEvidence
        {
            Reference = reference,
            MemoryId = hits.Select(h => h.Id).FirstOrDefault(id => !string.IsNullOrEmpty(id)),
            Snippet = Truncate(hits[0].Text, 600),
            ProviderScore = hits.Select(h => h.Score).FirstOrDefault(s => s.HasValue),
            MemoryFeedbackVersion = memVersions.Count > 0 ? memVersions.Max() : null,
        };

        if (local is null)
        {
            ev.Provenance = ProvenanceStatus.NotFoundLocally;
            ev.ProvenanceNote = "Referenced incident is not in the local database; provenance unverified.";
            ev.Strength = EvidenceStrength.Weak;
            ev.ExclusionReason = "Provenance could not be validated against a local incident record.";
            return ev;
        }

        ev.IncidentId = local.Id;
        var (reasons, differences, strength) = Compare(current, local);
        ev.MatchReasons = reasons;
        ev.Differences = differences;
        ev.Strength = strength;

        var fb = local.CurrentFeedback;
        if (fb is null || !fb.VerifiedByHuman)
        {
            ev.Provenance = ProvenanceStatus.LocalUnverified;
            ev.ProvenanceNote = fb is null ? "No human feedback recorded for this incident." : "Current feedback is not human-confirmed.";
            ev.Outcome = fb?.Outcome.ToString();
            ev.ExclusionReason = "Not human-verified — not used as evidence.";
            return ev;
        }

        ev.CurrentFeedbackVersion = fb.Version;
        ev.Outcome = fb.Outcome.ToString();
        ev.Verified = fb.IsVerifiedResolution;
        ev.RootCause = fb.RootCause;
        ev.Resolution = fb.Resolution;
        ev.FailedAttempts = fb.AttemptedSteps.Where(a => a.Outcome is AttemptOutcome.Failed or AttemptOutcome.NotUseful).Select(a => a.Description).ToList();
        if (fb.Outcome == FeedbackOutcome.Failed && !string.IsNullOrWhiteSpace(fb.Resolution)) ev.FailedAttempts.Add(fb.Resolution);
        ev.UsefulAttempts = fb.AttemptedSteps.Where(a => a.Outcome is AttemptOutcome.Useful or AttemptOutcome.Worked).Select(a => a.Description).ToList();

        var stale = ev.MemoryFeedbackVersion is { } mv && mv < fb.Version && !memVersions.Contains(fb.Version);
        ev.Provenance = stale ? ProvenanceStatus.Superseded : ProvenanceStatus.LocalVerified;
        ev.ProvenanceNote = stale
            ? $"Recalled memory reflects superseded feedback v{ev.MemoryFeedbackVersion}; showing the current human-confirmed record v{fb.Version} from the local database."
            : $"Validated against local incident record (feedback v{fb.Version}, human-confirmed).";

        if (strength == EvidenceStrength.Weak)
        {
            ev.ExclusionReason = reasons.Count == 0
                ? "Weak similarity: no matching error signature — shown for transparency, not used."
                : $"Weak similarity ({string.Join(", ", reasons)}) — shown for transparency, not used.";
            return ev;
        }

        ev.UsedForGuidance = true;
        return ev;
    }

    public static (List<string> Reasons, List<string> Differences, EvidenceStrength Strength) Compare(Incident a, Incident b)
    {
        var reasons = new List<string>();
        var diffs = new List<string>();
        bool Eq(string x, string y) => !string.IsNullOrWhiteSpace(x) && string.Equals(x.Trim(), y.Trim(), StringComparison.OrdinalIgnoreCase);

        var sameFp = Eq(a.Fingerprint, b.Fingerprint);
        var sameType = a.ErrorType != "Unknown" && Eq(a.ErrorType, b.ErrorType);
        var sameCode = Eq(a.ErrorCode, b.ErrorCode);
        var sameComp = Eq(a.Component, b.Component);
        var sameFrame = Eq(a.StackFrameFamily, b.StackFrameFamily);

        if (sameFp) reasons.Add("Identical fingerprint");
        if (sameType) reasons.Add($"Same error type ({a.ErrorType})");
        if (sameCode) reasons.Add($"Same error code/subject ({a.ErrorCode})");
        if (sameComp) reasons.Add($"Same component ({a.Component})");
        if (sameFrame) reasons.Add($"Same stack-frame family ({a.StackFrameFamily})");
        if (Eq(a.Application, b.Application)) reasons.Add($"Same application ({a.Application})");
        if (Eq(a.Platform, b.Platform)) reasons.Add($"Same platform ({a.Platform})");

        if (!string.IsNullOrWhiteSpace(a.Environment) && !string.IsNullOrWhiteSpace(b.Environment) && !Eq(a.Environment, b.Environment))
            diffs.Add($"Environment: '{a.Environment}' vs '{b.Environment}'");
        if (!string.IsNullOrWhiteSpace(a.Application) && !string.IsNullOrWhiteSpace(b.Application) && !Eq(a.Application, b.Application))
            diffs.Add($"Application: '{a.Application}' vs '{b.Application}'");
        if (!string.IsNullOrWhiteSpace(a.Platform) && !string.IsNullOrWhiteSpace(b.Platform) && !Eq(a.Platform, b.Platform))
            diffs.Add($"Platform: '{a.Platform}' vs '{b.Platform}'");
        if (!string.IsNullOrWhiteSpace(a.RuntimeVersion) && !string.IsNullOrWhiteSpace(b.RuntimeVersion) && !Eq(a.RuntimeVersion, b.RuntimeVersion))
            diffs.Add($"Runtime: {a.RuntimeVersion} vs {b.RuntimeVersion}");
        else if (string.IsNullOrWhiteSpace(a.RuntimeVersion) && !string.IsNullOrWhiteSpace(b.RuntimeVersion))
            diffs.Add($"Runtime version unknown for this incident (prior incident: {b.RuntimeVersion})");
        if (!sameCode && !string.IsNullOrWhiteSpace(a.ErrorCode) && !string.IsNullOrWhiteSpace(b.ErrorCode))
            diffs.Add($"Error code: {a.ErrorCode} vs {b.ErrorCode}");
        if (!sameComp && !string.IsNullOrWhiteSpace(a.Component) && !string.IsNullOrWhiteSpace(b.Component))
            diffs.Add($"Component: {a.Component} vs {b.Component}");

        // Two different concrete signatures (e.g. a different missing assembly or ORA code) are different failures,
        // even when the exception type and component match.
        var codeConflict = !sameCode && !string.IsNullOrWhiteSpace(a.ErrorCode) && !string.IsNullOrWhiteSpace(b.ErrorCode);
        var strength = sameFp || (sameType && sameCode) ? EvidenceStrength.Strong
            : codeConflict ? EvidenceStrength.Weak
            : (sameType && (sameComp || sameFrame)) || sameCode ? EvidenceStrength.Moderate
            : EvidenceStrength.Weak;
        return (reasons, diffs, strength);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
