using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ResolveIQ.Application.Abstractions;
using ResolveIQ.Application.Analysis;
using ResolveIQ.Application.Memory;

namespace ResolveIQ.Infrastructure.Hindsight;

/// <summary>
/// OFFLINE SIMULATION of Hindsight memory used when HINDSIGHT_MCP_URL / HINDSIGHT_API_KEY are not configured.
/// Stores narratives in a local JSON file and recalls by token overlap. It is NOT Hindsight and is labeled as such everywhere.
/// </summary>
public sealed class LocalFileMemoryService : IHindsightMemoryService
{
    private sealed record Entry(string DocumentId, string Text, List<string> Tags, Dictionary<string, string> Metadata, DateTime StoredAtUtc);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _path;
    private readonly Lock _gate = new();
    private List<Entry> _entries;

    public LocalFileMemoryService(string path)
    {
        _path = Path.GetFullPath(path);
        _entries = Load();
    }

    public string Mode => MemoryModes.OfflineSimulation;
    public string StorePath => _path;

    public Task<MemoryRecallResult> RecallAsync(MemoryQuery query, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        List<Entry> snapshot;
        lock (_gate) snapshot = [.. _entries];
        var items = snapshot
            .Select(e => (Entry: e, Score: TextSimilarity.Overlap(query.Query, e.Text)))
            .Where(x => x.Score >= 0.15)
            .OrderByDescending(x => x.Score)
            .Take(query.MaxResults)
            .Select(x => new RecalledMemory(x.Entry.Text, x.Entry.DocumentId, Math.Round(x.Score, 3),
                JsonSerializer.Serialize(new { id = x.Entry.DocumentId, tags = x.Entry.Tags, metadata = x.Entry.Metadata }, Json)))
            .ToList();
        return Task.FromResult(new MemoryRecallResult(true, items, sw.ElapsedMilliseconds, null));
    }

    public Task<MemoryRetainResult> RetainVerifiedOutcomeAsync(MemoryRetainRequest request, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        lock (_gate)
        {
            _entries.RemoveAll(e => e.DocumentId == request.DocumentId);
            _entries.Add(new Entry(request.DocumentId, request.Narrative, [.. request.Tags], new Dictionary<string, string>(request.Metadata), DateTime.UtcNow));
            Save();
        }
        return Task.FromResult(new MemoryRetainResult(true, request.DocumentId, false, null, sw.ElapsedMilliseconds));
    }

    public Task<MemoryReflectResult> ReflectAsync(string question, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        List<Entry> snapshot;
        lock (_gate) snapshot = [.. _entries];
        if (snapshot.Count == 0)
            return Task.FromResult(new MemoryReflectResult(true, "No retained incident outcomes yet.", sw.ElapsedMilliseconds, null));

        var sb = new StringBuilder("[Offline simulation — deterministic summary, not Hindsight reflect]\n");
        foreach (var g in snapshot.GroupBy(e => e.Tags.FirstOrDefault(t => t.StartsWith("error-type:")) ?? "error-type:unknown").OrderByDescending(g => g.Count()))
        {
            var refs = g.SelectMany(e => IncidentReferences.Extract(e.Text).Take(1)).Distinct().ToList();
            var verified = g.Where(e => e.Tags.Contains("status:verified")).SelectMany(e => IncidentReferences.Extract(e.Text).Take(1)).Distinct().ToList();
            sb.Append($"- {g.Key["error-type:".Length..]}: {g.Count()} retained outcome(s) ({string.Join(", ", refs)})");
            sb.AppendLine(verified.Count > 0 ? $"; verified fixes recorded for {string.Join(", ", verified)}." : "; no verified fix recorded.");
        }
        return Task.FromResult(new MemoryReflectResult(true, sb.ToString().Trim(), sw.ElapsedMilliseconds, null));
    }

    public Task<MemoryHealth> CheckHealthAsync(CancellationToken ct)
    {
        int count;
        lock (_gate) count = _entries.Count;
        return Task.FromResult(new MemoryHealth(Mode, false, true,
            $"Offline simulation ({count} stored narrative(s)). Set HINDSIGHT_MCP_URL and HINDSIGHT_API_KEY for live Hindsight.",
            ["retain", "recall", "reflect"],
            [new("retain", "local-file:retain", ["document_id", "content", "tags"], ["content"]),
             new("recall", "local-file:recall", ["query", "max_results"], ["query"]),
             new("reflect", "local-file:reflect", ["query"], ["query"])],
            null));
    }

    /// <summary>Clears the offline simulation store only (never touches a live Hindsight bank).</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _entries = [];
            Save();
        }
    }

    private List<Entry> Load()
    {
        try
        {
            return File.Exists(_path) ? JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(_path), Json) ?? [] : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_entries, Json));
        File.Move(tmp, _path, overwrite: true);
    }
}
