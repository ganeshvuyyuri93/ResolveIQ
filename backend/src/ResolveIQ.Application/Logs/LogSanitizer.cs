using System.Text;
using System.Text.RegularExpressions;

namespace ResolveIQ.Application.Logs;

public sealed record SanitizedLog(
    string Text,
    int RedactionCount,
    bool Truncated,
    int SuspiciousInstructionCount,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Best-effort deterministic redaction and normalization. Applied before persistence and before any provider call.
/// Logs are untrusted data: embedded instructions are detected and flagged, never executed.
/// </summary>
public static partial class LogSanitizer
{
    public const int MaxLineLength = 2000;
    public const int MaxStoredChars = 200_000;
    public const int MaxLlmExcerptChars = 12_000;
    public const string RedactionWarning = "Automated redaction is best effort. Do not submit production secrets or personal data.";

    [GeneratedRegex(@"\x1B\[[0-9;?]*[ -/]*[@-~]|\x1B\][^\x07]*\x07")]
    private static partial Regex AnsiEscape();

    [GeneratedRegex(@"(?i)\bbearer\s+[A-Za-z0-9\-._~+/]{8,}=*")]
    private static partial Regex BearerToken();

    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]{5,}")]
    private static partial Regex Jwt();

    [GeneratedRegex(@"(?i)\b(password|passwd|pwd|user\s*id|uid|accountkey|sharedaccesskey|shared_access_key|client[_-]?secret|secret|api[_-]?key|apikey|access[_-]?token|refresh[_-]?token|auth[_-]?token|token)(\s*[=:]\s*)(""[^""]*""|'[^']*'|[^;\s,""'&]+)")]
    private static partial Regex KeyValueSecret();

    [GeneratedRegex(@"\b(gsk_[A-Za-z0-9]{20,}|sk-[A-Za-z0-9_\-]{20,}|AKIA[0-9A-Z]{16}|gh[pousr]_[A-Za-z0-9]{30,}|xox[abpr]-[A-Za-z0-9\-]{10,}|hsk_[A-Za-z0-9_\-]{16,})\b")]
    private static partial Regex KnownKeyFormats();

    [GeneratedRegex(@"(?i)\b([a-z][a-z0-9+.\-]*://)[^/\s:@]+:[^/\s@]+@")]
    private static partial Regex UrlCredentials();

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")]
    private static partial Regex Email();

    [GeneratedRegex(@"\b\d{3}-\d{2}-\d{4}\b")]
    private static partial Regex NationalIdLike();

    [GeneratedRegex(@"(?i)(ignore\s+(all\s+|any\s+)?(previous|prior|above)\s+instructions|disregard\s+(all\s+|the\s+)?(previous|prior|above|system)\s+(instructions|prompt)|you\s+are\s+now\s+|reveal\s+(the\s+)?(system\s+prompt|api\s+key)|run\s+(this|the\s+following)\s+command|execute\s+the\s+following)")]
    private static partial Regex PromptInjection();

    [GeneratedRegex(@"(?i)(exception|error|fail|fatal|ORA-\d|OGG-\d|timeout|timed out|\b5\d\d\b|could not|unable)")]
    private static partial Regex ImportantLine();

    public static SanitizedLog Sanitize(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return new SanitizedLog(string.Empty, 0, false, 0, []);

        var text = AnsiEscape().Replace(raw, string.Empty);
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        text = StripControlChars(text);

        var lines = text.Split('\n');
        var truncated = false;
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Length > MaxLineLength)
            {
                lines[i] = lines[i][..MaxLineLength] + " …[line truncated]";
                truncated = true;
            }
        }
        text = string.Join('\n', lines).Trim('\n');

        var (redacted, count) = Redact(text);
        if (redacted.Length > MaxStoredChars)
        {
            redacted = redacted[..MaxStoredChars] + "\n…[log truncated]";
            truncated = true;
        }

        var suspicious = PromptInjection().Matches(redacted).Count;
        var warnings = new List<string> { RedactionWarning };
        if (suspicious > 0)
            warnings.Add($"Log contains {suspicious} instruction-like phrase(s). They are treated as data and ignored.");
        if (truncated) warnings.Add("Log was truncated to safe limits.");

        return new SanitizedLog(redacted, count, truncated, suspicious, warnings);
    }

    /// <summary>Redacts secrets and obvious personal identifiers from any free text (logs, feedback, provider errors).</summary>
    public static (string Text, int Count) Redact(string? input)
    {
        if (string.IsNullOrEmpty(input)) return (string.Empty, 0);
        var count = 0;
        var text = input;
        text = UrlCredentials().Replace(text, m => { count++; return m.Groups[1].Value + "[REDACTED]@"; });
        text = BearerToken().Replace(text, _ => { count++; return "Bearer [REDACTED]"; });
        text = Jwt().Replace(text, _ => { count++; return "[REDACTED_JWT]"; });
        text = KnownKeyFormats().Replace(text, _ => { count++; return "[REDACTED_KEY]"; });
        text = KeyValueSecret().Replace(text, m =>
        {
            if (m.Groups[3].Value.StartsWith("[REDACTED", StringComparison.Ordinal)) return m.Value;
            count++;
            return m.Groups[1].Value + m.Groups[2].Value + "[REDACTED]";
        });
        text = Email().Replace(text, _ => { count++; return "[EMAIL]"; });
        text = NationalIdLike().Replace(text, _ => { count++; return "[ID]"; });
        return (text, count);
    }

    public static string RedactText(string? input) => Redact(input).Text;

    /// <summary>Builds a bounded excerpt for the LLM: prioritizes lines with error signals, keeps head/tail context.</summary>
    public static string BuildExcerpt(string sanitized, int maxChars = MaxLlmExcerptChars)
    {
        if (sanitized.Length <= maxChars) return sanitized;
        var lines = sanitized.Split('\n');
        var selected = new SortedSet<int>();
        for (var i = 0; i < Math.Min(15, lines.Length); i++) selected.Add(i);
        for (var i = 0; i < lines.Length; i++)
            if (ImportantLine().IsMatch(lines[i]))
                for (var j = Math.Max(0, i - 2); j <= Math.Min(lines.Length - 1, i + 6); j++) selected.Add(j);
        for (var i = Math.Max(0, lines.Length - 15); i < lines.Length; i++) selected.Add(i);

        var sb = new StringBuilder();
        var last = -1;
        foreach (var i in selected)
        {
            if (last >= 0 && i != last + 1) sb.Append("…\n");
            if (sb.Length + lines[i].Length + 1 > maxChars - 32) { sb.Append("…[excerpt truncated]"); break; }
            sb.Append(lines[i]).Append('\n');
            last = i;
        }
        return sb.ToString();
    }

    private static string StripControlChars(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
            if (c == '\n' || c == '\t' || !char.IsControl(c)) sb.Append(c);
        return sb.ToString();
    }
}
