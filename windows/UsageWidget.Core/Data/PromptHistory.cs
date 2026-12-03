using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UsageWidget;

/// <summary>One prompt from the dispatch hub's ledger. <see cref="Json"/> is the hub's record verbatim.</summary>
public sealed record LedgerRow(
    string PromptId,
    double CreatedAt,
    string? Machine,
    string? Source,
    string? Title,
    string? Model,
    double FiveHourPct,
    double LongPct,
    string Json);

public sealed record LedgerPage(string Node, int Total, bool Truncated, IReadOnlyList<LedgerRow> Rows);

/// <summary>
/// Pure logic for keeping a full copy of the dispatch hub's prompt ledger (<c>/api/analytics/ledger</c>),
/// the same scheme as the Android app: recent rows (newest stored minus <see cref="OverlapSec"/>) on
/// every sync, the whole ledger once every <see cref="FullSyncMs"/> or when forced, because prompts
/// can reach the hub long after they were typed (another PC's logs arrive late).
/// </summary>
public static class PromptLedger
{
    public const double OverlapSec = 3 * 86_400.0;
    public const long FullSyncMs = 24 * 3_600_000L;
    public const int PageLimit = 5_000;
    public const int MaxPages = 20;
    public const string DefaultHubUrl = "http://100.99.98.52:8780";

    public static double SinceFor(double? maxStoredCreatedAt) =>
        maxStoredCreatedAt is { } max ? Math.Max(0.0, max - OverlapSec) : 0.0;

    public static bool NeedsFullSync(long lastFullSyncMs, long nowMs, bool forced) =>
        forced || lastFullSyncMs <= 0 || nowMs - lastFullSyncMs >= FullSyncMs;

    public static string LedgerUrl(string baseUrl, double since, int limit = PageLimit) =>
        $"{baseUrl.Trim().TrimEnd('/')}/api/analytics/ledger?since={since.ToString("F3", CultureInfo.InvariantCulture)}&limit={limit}";

    public static LedgerPage ParsePage(string body)
    {
        var root = JsonNode.Parse(body) as JsonObject ?? throw new FormatException("Ledger response is not an object");
        var rows = new List<LedgerRow>();
        if (root["entries"] is JsonArray entries)
        {
            foreach (var el in entries)
            {
                if (el is not JsonObject obj) continue;
                var row = RowFrom(obj);
                if (row is not null) rows.Add(row);
            }
        }
        return new LedgerPage(
            Str(root, "node") ?? "",
            Int(root, "total") ?? rows.Count,
            Bool(root, "truncated") ?? false,
            rows);
    }

    /// <summary>Parses one stored JSON Lines record; null when it has no prompt id.</summary>
    public static LedgerRow? ParseLine(string line)
    {
        try { return JsonNode.Parse(line) is JsonObject obj ? RowFrom(obj) : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>The <c>since</c> for the next page, or null when this page was the last one.</summary>
    public static double? NextSince(LedgerPage page, double currentSince)
    {
        if (!page.Truncated || page.Rows.Count == 0) return null;
        var last = page.Rows.Max(r => r.CreatedAt);
        // A page full of rows that share one timestamp would repeat forever; stop instead.
        return last > currentSince ? last : null;
    }

    private static LedgerRow? RowFrom(JsonObject obj)
    {
        var id = Str(obj, "prompt_id");
        if (string.IsNullOrWhiteSpace(id)) return null;
        return new LedgerRow(
            id,
            Num(obj, "created_at") ?? 0.0,
            Str(obj, "machine"),
            Str(obj, "source"),
            Str(obj, "title"),
            Str(obj, "model_name"),
            Num(obj, "five_h_pct_used") ?? 0.0,
            Num(obj, "long_pct_used") ?? 0.0,
            obj.ToJsonString());
    }

    private static string? Str(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static double? Num(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;

    private static int? Int(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    private static bool? Bool(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
}

public sealed record PromptHistoryMeta(long LastSyncMs = 0, long LastFullSyncMs = 0, string Node = "", string? LastError = null);

/// <summary>
/// Every prompt the hub has recorded (all PCs), kept as a JSON Lines file (oldest first, one hub
/// record per line) so it can be opened directly for analysis. A small sidecar holds sync state.
/// </summary>
public sealed class PromptHistoryFile
{
    private readonly string _path;
    private readonly string _metaPath;
    private readonly object _gate = new();
    private Dictionary<string, LedgerRow>? _rows;

    public PromptHistoryFile(string path)
    {
        _path = path;
        _metaPath = Path.ChangeExtension(path, ".meta.json");
    }

    public string FilePath => _path;

    public int Count { get { lock (_gate) return Rows().Count; } }

    public double? MaxCreatedAt
    {
        get { lock (_gate) { var r = Rows(); return r.Count == 0 ? null : r.Values.Max(x => x.CreatedAt); } }
    }

    /// <summary>Prompt counts per PC, largest first ("?" for rows the hub did not label).</summary>
    public IReadOnlyList<KeyValuePair<string, int>> CountsByMachine()
    {
        lock (_gate)
        {
            return Rows().Values
                .GroupBy(r => string.IsNullOrWhiteSpace(r.Machine) ? "?" : r.Machine!)
                .Select(g => new KeyValuePair<string, int>(g.Key, g.Count()))
                .OrderByDescending(kv => kv.Value)
                .ToList();
        }
    }

    public IReadOnlyList<LedgerRow> Recent(int count)
    {
        lock (_gate) return Rows().Values.OrderByDescending(r => r.CreatedAt).Take(count).ToList();
    }

    /// <summary>Adds or replaces rows by prompt id and rewrites the file. Returns the rows written.</summary>
    public int Upsert(IReadOnlyCollection<LedgerRow> rows)
    {
        if (rows.Count == 0) return 0;
        lock (_gate)
        {
            var all = Rows();
            foreach (var r in rows) all[r.PromptId] = r;
            var sb = new StringBuilder();
            foreach (var r in all.Values.OrderBy(x => x.CreatedAt).ThenBy(x => x.PromptId, StringComparer.Ordinal))
                sb.Append(r.Json).Append('\n');
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            File.Move(tmp, _path, overwrite: true);
            return rows.Count;
        }
    }

    public PromptHistoryMeta Meta()
    {
        try
        {
            return File.Exists(_metaPath)
                ? JsonSerializer.Deserialize<PromptHistoryMeta>(File.ReadAllText(_metaPath)) ?? new PromptHistoryMeta()
                : new PromptHistoryMeta();
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return new PromptHistoryMeta();
        }
    }

    public void SaveMeta(PromptHistoryMeta meta)
    {
        var dir = Path.GetDirectoryName(_metaPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(_metaPath, JsonSerializer.Serialize(meta));
    }

    private Dictionary<string, LedgerRow> Rows()
    {
        if (_rows is not null) return _rows;
        var rows = new Dictionary<string, LedgerRow>(StringComparer.Ordinal);
        if (File.Exists(_path))
        {
            foreach (var line in File.ReadLines(_path))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var row = PromptLedger.ParseLine(line);
                if (row is not null) rows[row.PromptId] = row;
            }
        }
        _rows = rows;
        return rows;
    }
}

/// <summary>Pulls new and recently changed prompts from the dispatch hub into a <see cref="PromptHistoryFile"/>.</summary>
public sealed class PromptHistorySync
{
    /// <summary>Background syncs (after each usage refresh) run at most this often.</summary>
    public const long MinIntervalMs = 10 * 60_000L;

    private readonly PromptHistoryFile _file;
    private readonly Func<string, CancellationToken, Task<string>> _get;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PromptHistorySync(PromptHistoryFile file, Func<string, CancellationToken, Task<string>> get)
    {
        _file = file;
        _get = get;
    }

    /// <summary>Rows written, 0 when throttled or already running. Throws on network or hub errors.</summary>
    public async Task<int> SyncAsync(string hubUrl, long nowMs, bool force, CancellationToken ct = default)
    {
        var meta = _file.Meta();
        if (!force && nowMs - meta.LastSyncMs < MinIntervalMs) return 0;
        if (string.IsNullOrWhiteSpace(hubUrl)) throw new InvalidOperationException("Dispatch hub URL not set");
        if (!await _gate.WaitAsync(0, ct)) return 0;
        try
        {
            var full = PromptLedger.NeedsFullSync(meta.LastFullSyncMs, nowMs, force);
            var since = full ? 0.0 : PromptLedger.SinceFor(_file.MaxCreatedAt);
            var written = 0;
            var node = meta.Node;
            try
            {
                for (var i = 0; i < PromptLedger.MaxPages; i++)
                {
                    var page = PromptLedger.ParsePage(await _get(PromptLedger.LedgerUrl(hubUrl, since), ct));
                    node = page.Node;
                    written += _file.Upsert(page.Rows);
                    if (PromptLedger.NextSince(page, since) is not { } next) break;
                    since = next;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _file.SaveMeta(meta with { LastError = ex.Message });
                throw;
            }
            _file.SaveMeta(new PromptHistoryMeta(nowMs, full ? nowMs : meta.LastFullSyncMs, node, null));
            return written;
        }
        finally
        {
            _gate.Release();
        }
    }
}
