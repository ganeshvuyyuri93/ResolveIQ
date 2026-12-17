using System.Text.Json;
using ResolveIQ.Application.Abstractions;
using ResolveIQ.Application.Memory;
using ResolveIQ.Domain;

namespace ResolveIQ.Application.Analysis;

/// <summary>Strict local validation of LLM JSON. Unknown incident citations are stripped and counted.</summary>
public static class LlmOutputParser
{
    private const int MaxText = 1200;

    public static (AnalysisResult Result, int UnsupportedCitationsRemoved) Parse(string? content, IReadOnlySet<string> allowedRefs)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new LlmProviderException(LlmFailureKind.InvalidOutput, "Empty response content.");

        var json = ExtractJsonObject(content)
                   ?? throw new LlmProviderException(LlmFailureKind.InvalidOutput, "Response did not contain a JSON object.");
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException ex) { throw new LlmProviderException(LlmFailureKind.InvalidOutput, $"Malformed JSON: {ex.Message}"); }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new LlmProviderException(LlmFailureKind.InvalidOutput, "Top-level JSON value must be an object.");

            var removed = 0;
            string Clean(string? s)
            {
                s ??= string.Empty;
                foreach (var r in IncidentReferences.Extract(s).Where(r => !allowedRefs.Contains(r)))
                {
                    s = s.Replace(r, "[unsupported reference removed]", StringComparison.OrdinalIgnoreCase);
                    removed++;
                }
                s = s.Trim();
                return s.Length > MaxText ? s[..MaxText] + "…" : s;
            }
            List<string> CleanList(JsonElement el, string name)
            {
                var list = new List<string>();
                if (!el.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
                foreach (var item in arr.EnumerateArray().Take(10))
                {
                    if (item.ValueKind != JsonValueKind.String) continue;
                    var raw = item.GetString() ?? string.Empty;
                    var refs = IncidentReferences.Extract(raw);
                    if (refs.Count > 0 && refs.All(r => !allowedRefs.Contains(r))) { removed += refs.Count; continue; }
                    var c = Clean(raw);
                    if (c.Length > 0) list.Add(c);
                }
                return list;
            }

            var summary = Str(root, "summary");
            if (string.IsNullOrWhiteSpace(summary))
                throw new LlmProviderException(LlmFailureKind.InvalidOutput, "Missing required field 'summary'.");
            if (!root.TryGetProperty("hypotheses", out var hyps) || hyps.ValueKind != JsonValueKind.Array || hyps.GetArrayLength() == 0)
                throw new LlmProviderException(LlmFailureKind.InvalidOutput, "Missing required non-empty array 'hypotheses'.");

            var result = new AnalysisResult { Summary = Clean(summary) };
            foreach (var h in hyps.EnumerateArray().Take(5))
            {
                if (h.ValueKind != JsonValueKind.Object) continue;
                var title = Clean(Str(h, "title"));
                if (title.Length == 0) continue;
                result.Hypotheses.Add(new Hypothesis
                {
                    Title = title,
                    Rationale = Clean(Str(h, "rationale")),
                    ConfidenceLabel = Enum.TryParse<ConfidenceLabel>(Str(h, "confidenceLabel"), true, out var c) ? c : ConfidenceLabel.Low,
                    SupportingEvidence = CleanList(h, "supportingEvidence"),
                    CounterEvidence = CleanList(h, "counterEvidence"),
                });
            }
            if (result.Hypotheses.Count == 0)
                throw new LlmProviderException(LlmFailureKind.InvalidOutput, "No valid hypotheses with titles.");

            if (root.TryGetProperty("diagnosticSteps", out var steps) && steps.ValueKind == JsonValueKind.Array)
            {
                var order = 1;
                foreach (var s in steps.EnumerateArray().Take(GuidanceGuard.MaxSteps))
                {
                    if (s.ValueKind != JsonValueKind.Object) continue;
                    var desc = Clean(Str(s, "description"));
                    if (desc.Length == 0) continue;
                    result.DiagnosticSteps.Add(new DiagnosticStep
                    {
                        Order = order++,
                        Description = desc,
                        ExpectedObservation = Clean(Str(s, "expectedObservation")),
                        SafetyNote = Clean(Str(s, "safetyNote")),
                    });
                }
            }

            if (root.TryGetProperty("relatedIncidentIds", out var rel) && rel.ValueKind == JsonValueKind.Array)
                foreach (var r in rel.EnumerateArray())
                    if (r.ValueKind == JsonValueKind.String && !allowedRefs.Contains((r.GetString() ?? string.Empty).ToUpperInvariant()))
                        removed++;

            result.Limitations = CleanList(root, "limitations");
            result.NeedsMoreInformation = CleanList(root, "needsMoreInformation");
            return (result, removed);
        }
    }

    public static string? ExtractJsonObject(string content)
    {
        var s = content.Trim();
        if (s.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNl = s.IndexOf('\n');
            s = firstNl >= 0 ? s[(firstNl + 1)..] : s;
            var fence = s.LastIndexOf("```", StringComparison.Ordinal);
            if (fence >= 0) s = s[..fence];
        }
        var start = s.IndexOf('{');
        var end = s.LastIndexOf('}');
        return start >= 0 && end > start ? s[start..(end + 1)] : null;
    }

    private static string Str(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? string.Empty,
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.ToString(),
            _ => string.Empty,
        } : string.Empty;
}
