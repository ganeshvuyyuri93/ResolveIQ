using System.Text.RegularExpressions;
using ResolveIQ.Domain;

namespace ResolveIQ.Application.Logs;

public sealed record LogFact(string Name, string Value);

public sealed record LogAnalysis(
    string ErrorType,
    string ErrorCode,
    string Component,
    string StackFrameFamily,
    string RuntimeVersion,
    string Fingerprint,
    string Summary,
    IReadOnlyList<ExtractedSignature> Signatures,
    IReadOnlyList<LogFact> Facts,
    IReadOnlyList<string> UncertainFields);

/// <summary>Rule-based signature extraction and stable fingerprinting. Ignores line numbers, timestamps, IDs and secrets.</summary>
public static partial class Fingerprinter
{
    private sealed record Rule(string Kind, int Priority, Regex Pattern, Func<Match, string> Code, Func<Match, string?> Subject);

    private const RegexOptions Opts = RegexOptions.Compiled | RegexOptions.CultureInvariant;

    private static readonly Rule[] Rules =
    [
        new("FileNotFoundException", 10, new Regex(@"(System\.IO\.)?FileNotFoundException[^\n]*", Opts),
            m => AssemblyOrFile(m.Value), m => AssemblyOrFile(m.Value)),
        new("FileLoadException", 10, new Regex(@"(System\.IO\.)?FileLoadException[^\n]*", Opts),
            m => AssemblyOrFile(m.Value), m => AssemblyOrFile(m.Value)),
        new("ORA", 9, new Regex(@"\bORA-(?<n>\d{5})\b[^\n]*", Opts), m => "ORA-" + m.Groups["n"].Value, _ => null),
        new("OGG", 9, new Regex(@"\bOGG-(?<n>\d{5})\b[^\n]*", Opts), m => "OGG-" + m.Groups["n"].Value, _ => null),
        new("SqlException", 9, new Regex(@"(System\.Data\.SqlClient\.|Microsoft\.Data\.SqlClient\.)?SqlException[^\n]*", Opts),
            _ => string.Empty, _ => null),
        new("DnsResolution", 8,
            new Regex(@"(?i)(No such host is known|Name or service not known|getaddrinfo (ENOTFOUND|failed)|NXDOMAIN|could not resolve host|DNS (resolution|lookup) failed|SocketException \(11001\))", Opts),
            _ => "DNS", _ => null),
        new("Http5xx", 7,
            new Regex(@"(?i)(\bHTTP(/\d(\.\d)?)?\s*(?<code>5\d\d)\b|status code[:\s]+(?<code>5\d\d)\b|\b(?<code>5\d\d)\s+(Internal Server Error|Bad Gateway|Service Unavailable|Gateway Time-?out))", Opts),
            m => "HTTP-" + m.Groups["code"].Value, _ => null),
        new("Timeout", 6, new Regex(@"(?i)(TimeoutException|timed out|timeout expired|operation has timed out)", Opts),
            _ => "TIMEOUT", _ => null),
        new("Exception", 1, new Regex(@"\b(?<type>(?:[A-Z][A-Za-z0-9]*\.)*[A-Z][A-Za-z0-9]*Exception)\b", Opts),
            _ => string.Empty, _ => null),
    ];

    [GeneratedRegex(@"Could not load file or assembly '(?<asm>[^',]+)")]
    private static partial Regex AssemblyName();

    [GeneratedRegex(@"(?i)(?:Error Number|Number|Error)\s*[:=]\s*(?<n>\d{1,6})")]
    private static partial Regex SqlNumber();

    [GeneratedRegex(@"(?m)^\s*at\s+(?<frame>[A-Za-z_][\w`]*(\.[A-Za-z_<][\w`<>]*)+)")]
    private static partial Regex StackFrame();

    [GeneratedRegex(@"(?i)\.NET Framework\s*v?(?<v>\d\.\d+(\.\d+)?)|\.NET\s+(Core\s+)?(?<v2>\d{1,2}\.\d+(\.\d+)?)|\bnet(?<v3>4\d{1,2})\b|\bv(?<v4>4\.0\.30319)\b")]
    private static partial Regex Runtime();

    public static LogAnalysis Analyze(string? sanitizedLog, string? component, string? title = null)
    {
        var text = sanitizedLog ?? string.Empty;
        var corpus = string.IsNullOrWhiteSpace(text) ? title ?? string.Empty : text;
        var signatures = new List<(int Priority, ExtractedSignature Sig, int Index)>();

        foreach (var rule in Rules)
        {
            foreach (Match m in rule.Pattern.Matches(corpus))
            {
                var code = rule.Code(m);
                var kind = rule.Kind;
                if (rule.Kind == "SqlException")
                {
                    var window = corpus.Substring(m.Index, Math.Min(800, corpus.Length - m.Index));
                    var num = SqlNumber().Match(window);
                    code = num.Success ? "SQL-" + num.Groups["n"].Value : InferSqlCode(window);
                }
                if (rule.Kind == "Exception")
                {
                    kind = ShortType(m.Groups["type"].Value);
                    if (kind is "FileNotFoundException" or "FileLoadException" or "SqlException" or "TimeoutException") continue;
                }
                var sig = new ExtractedSignature(kind, NormalizeCode(code), rule.Subject(m), Truncate(LineAt(corpus, m.Index).Trim(), 300));
                if (!signatures.Any(s => s.Sig.Kind == sig.Kind && s.Sig.Code == sig.Code))
                    signatures.Add((rule.Priority, sig, m.Index));
                if (signatures.Count >= 12) break;
            }
        }

        var primary = signatures.OrderByDescending(s => s.Priority).ThenBy(s => s.Index).Select(s => s.Sig).FirstOrDefault();
        var errorType = primary?.Kind ?? "Unknown";
        var errorCode = primary?.Code ?? string.Empty;

        var frames = StackFrame().Matches(text).Select(m => m.Groups["frame"].Value).ToList();
        var frameFamily = FrameFamily(frames);
        var normalizedComponent = NormalizeComponent(component, corpus);
        var runtime = DetectRuntime(corpus);

        var parts = new List<string> { errorType, string.IsNullOrEmpty(errorCode) ? "-" : errorCode, normalizedComponent };
        if (!string.IsNullOrEmpty(frameFamily)) parts.Add(frameFamily);
        var fingerprint = string.Join('|', parts);

        var facts = new List<LogFact> { new("ErrorType", errorType) };
        if (!string.IsNullOrEmpty(errorCode)) facts.Add(new("ErrorCode", errorCode));
        if (primary?.Subject is { Length: > 0 } subject) facts.Add(new("Subject", subject));
        if (!string.IsNullOrEmpty(frameFamily)) facts.Add(new("StackFrameFamily", frameFamily));
        if (!string.IsNullOrEmpty(runtime)) facts.Add(new("RuntimeVersion", runtime));
        facts.Add(new("Component", normalizedComponent));

        var uncertain = new List<string>();
        if (primary is null) uncertain.Add("No known error signature recognized.");
        if (frames.Count == 0) uncertain.Add("Stack trace not present in the submitted log.");
        if (string.IsNullOrEmpty(runtime)) uncertain.Add("Runtime/framework version not detected.");
        if (string.IsNullOrWhiteSpace(component)) uncertain.Add($"Component not supplied; inferred as '{normalizedComponent}'.");
        if (string.IsNullOrWhiteSpace(text)) uncertain.Add("No log text supplied; analysis is based on the title only.");

        var summary = primary is null
            ? Truncate(FirstMeaningfulLine(corpus) ?? "No recognizable error signature", 200)
            : Truncate(primary.Line, 200);

        return new LogAnalysis(errorType, errorCode, normalizedComponent, frameFamily, runtime, fingerprint, summary,
            signatures.Select(s => s.Sig).ToList(), facts, uncertain);
    }

    public static string NormalizeComponent(string? component, string text)
    {
        if (!string.IsNullOrWhiteSpace(component))
            return Regex.Replace(component.Trim().ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
        if (Regex.IsMatch(text, @"(?i)\b(startup|Program\.Main|HostBuilder|Application_Start|service (failed to )?start)")) return "startup";
        if (Regex.IsMatch(text, @"(?i)\breplication\b")) return "replication";
        if (Regex.IsMatch(text, @"(?i)\b(sql|database)\b")) return "database";
        if (Regex.IsMatch(text, @"(?i)\b(dns|host)\b")) return "network";
        if (Regex.IsMatch(text, @"(?i)\bdeploy")) return "deployment";
        return "unknown";
    }

    private static string AssemblyOrFile(string line)
    {
        var m = AssemblyName().Match(line);
        if (m.Success) return m.Groups["asm"].Value.Trim();
        var f = Regex.Match(line, @"(?i)file\s+'(?<f>[^']+)'");
        return f.Success ? Path.GetFileName(f.Groups["f"].Value.Replace('\\', '/')) : string.Empty;
    }

    private static string InferSqlCode(string window)
    {
        if (Regex.IsMatch(window, @"(?i)network-related or instance-specific")) return "SQL-CONNECTIVITY";
        if (Regex.IsMatch(window, @"(?i)login failed")) return "SQL-LOGIN";
        if (Regex.IsMatch(window, @"(?i)replication|distributor|publisher")) return "SQL-REPLICATION";
        if (Regex.IsMatch(window, @"(?i)timeout")) return "SQL-TIMEOUT";
        return string.Empty;
    }

    private static string NormalizeCode(string code)
    {
        code = Regex.Replace(code, @"(?i),?\s*Version=.*$", string.Empty).Trim();
        return Regex.Replace(code, @"(?i)\.(dll|exe)$", string.Empty);
    }

    private static string FrameFamily(List<string> frames)
    {
        var app = frames.FirstOrDefault(f => !f.StartsWith("System.", StringComparison.Ordinal) && !f.StartsWith("Microsoft.", StringComparison.Ordinal))
                  ?? frames.FirstOrDefault();
        if (app is null) return string.Empty;
        var clean = Regex.Replace(app, @"[`<>].*$", string.Empty);
        var parts = clean.Split('.', StringSplitOptions.RemoveEmptyEntries);
        return string.Join('.', parts.Take(2));
    }

    private static string DetectRuntime(string text)
    {
        var m = Runtime().Match(text);
        if (!m.Success) return string.Empty;
        if (m.Groups["v"].Success) return ".NET Framework " + m.Groups["v"].Value;
        if (m.Groups["v2"].Success) return ".NET " + m.Groups["v2"].Value;
        if (m.Groups["v3"].Success) return ".NET Framework " + string.Join('.', m.Groups["v3"].Value.ToCharArray());
        return ".NET Framework 4.x (CLR v4.0.30319)";
    }

    private static string ShortType(string type) => type.Contains('.') ? type[(type.LastIndexOf('.') + 1)..] : type;

    private static string LineAt(string text, int index)
    {
        var start = index == 0 ? 0 : text.LastIndexOf('\n', index - 1) + 1;
        var end = text.IndexOf('\n', index);
        return text[start..(end < 0 ? text.Length : end)];
    }

    private static string? FirstMeaningfulLine(string text) =>
        text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 3);

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
