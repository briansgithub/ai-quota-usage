using UsageWidget;
using Xunit;

namespace UsageWidget.Tests;

public class PromptHistoryTest
{
    private const string Body = """
        {"node":"bigboy","total":3,"truncated":true,"entries":[
          {"prompt_id":"cc_a_0001","created_at":1796000000.5,"machine":"bigboy","source":"claude","title":"one",
           "model_name":"claude-opus-5-5","five_h_pct_used":1.25,"long_pct_used":0.2,"new_field":7},
          {"prompt_id":"","created_at":1796000001.0},
          {"prompt_id":"cx_b_0001","created_at":1796000100.0,"machine":null,"source":"codex"},
          "not an object"
        ]}
        """;

    private static string TempFile() =>
        Path.Combine(Path.GetTempPath(), "uw-prompt-test-" + Guid.NewGuid().ToString("N"), "prompt_history.jsonl");

    [Fact]
    public void ParsesEntriesAndKeepsRecordsVerbatim()
    {
        var page = PromptLedger.ParsePage(Body);
        Assert.Equal("bigboy", page.Node);
        Assert.Equal(3, page.Total);
        Assert.True(page.Truncated);
        Assert.Equal(new[] { "cc_a_0001", "cx_b_0001" }, page.Rows.Select(r => r.PromptId));
        var first = page.Rows[0];
        Assert.Equal(1796000000.5, first.CreatedAt);
        Assert.Equal("bigboy", first.Machine);
        Assert.Equal("claude-opus-5-5", first.Model);
        Assert.Equal(1.25, first.FiveHourPct);
        Assert.Contains("\"new_field\":7", first.Json);
        Assert.Null(page.Rows[1].Machine);
    }

    [Fact]
    public void WindowsAndPaging()
    {
        Assert.Equal(0.0, PromptLedger.SinceFor(null));
        Assert.Equal(1796000000.0 - 3 * 86_400, PromptLedger.SinceFor(1796000000.0));
        Assert.True(PromptLedger.NeedsFullSync(0, 5_000, forced: false));
        Assert.False(PromptLedger.NeedsFullSync(1_000, 1_000 + PromptLedger.FullSyncMs - 1, forced: false));
        Assert.True(PromptLedger.NeedsFullSync(1_000, 1_000 + PromptLedger.FullSyncMs, forced: false));
        Assert.True(PromptLedger.NeedsFullSync(1_000, 1_001, forced: true));

        var page = PromptLedger.ParsePage(Body);
        Assert.Equal(1796000100.0, PromptLedger.NextSince(page, 0.0));
        Assert.Null(PromptLedger.NextSince(page, 1796000100.0));
        Assert.Null(PromptLedger.NextSince(page with { Truncated = false }, 0.0));
        Assert.Equal("http://hub:8780/api/analytics/ledger?since=12.500&limit=5000", PromptLedger.LedgerUrl("http://hub:8780/ ", 12.5));
    }

    [Fact]
    public void FileUpsertsByIdAndReloads()
    {
        var path = TempFile();
        var file = new PromptHistoryFile(path);
        var rows = PromptLedger.ParsePage(Body).Rows;
        Assert.Equal(2, file.Upsert(rows));
        var changed = rows[0] with { Machine = "machine1", Json = "{\"prompt_id\":\"cc_a_0001\",\"created_at\":1796000000.5,\"machine\":\"machine1\"}" };
        file.Upsert(new[] { changed });

        var reloaded = new PromptHistoryFile(path);
        Assert.Equal(2, reloaded.Count);
        Assert.Equal(1796000100.0, reloaded.MaxCreatedAt);
        Assert.Equal(new[] { "cx_b_0001", "cc_a_0001" }, reloaded.Recent(5).Select(r => r.PromptId));
        Assert.Equal(new[] { "?", "machine1" }, reloaded.CountsByMachine().Select(kv => kv.Key).OrderBy(k => k));
        var lines = File.ReadAllLines(path);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("{\"prompt_id\":\"cc_a_0001\"", lines[0]); // oldest first
    }

    [Fact]
    public async Task SyncPagesThrottlesAndRecordsErrors()
    {
        var file = new PromptHistoryFile(TempFile());
        var urls = new List<string>();
        var pages = new Queue<string>(new[]
        {
            Body,
            """{"node":"bigboy","total":3,"truncated":false,"entries":[{"prompt_id":"cx_c_0001","created_at":1796000200.0}]}""",
        });
        var sync = new PromptHistorySync(file, (url, _) => { urls.Add(url); return Task.FromResult(pages.Dequeue()); });

        Assert.Equal(3, await sync.SyncAsync("http://hub", nowMs: 1_000_000, force: false));
        Assert.Contains("since=0.000", urls[0]);
        Assert.Contains("since=1796000100.000", urls[1]);
        Assert.Equal(3, file.Count);
        var meta = file.Meta();
        Assert.Equal(1_000_000, meta.LastFullSyncMs);
        Assert.Equal("bigboy", meta.Node);

        // Within the throttle window nothing is fetched
        Assert.Equal(0, await sync.SyncAsync("http://hub", nowMs: 1_000_000 + 60_000, force: false));
        Assert.Equal(2, urls.Count);

        var failing = new PromptHistorySync(file, (_, _) => throw new HttpRequestException("offline"));
        await Assert.ThrowsAsync<HttpRequestException>(() => failing.SyncAsync("http://hub", nowMs: 9_000_000, force: true));
        Assert.Equal("offline", file.Meta().LastError);
        Assert.Equal(3, file.Count);
    }
}
