using System.IO;
using UsageWidget;

namespace UsageWidget.App;

/// <summary>
/// Notices when a coding agent is working, so the widget can check that provider's quota more often:
/// Claude Code transcripts (<c>~/.claude/projects</c>), Codex sessions (<c>~/.codex/sessions</c>) and
/// Antigravity transcripts (<c>~/.gemini/antigravity</c>), plus the same three folders mirrored from
/// other PCs under <c>~/AgentLogs/&lt;pc&gt;/</c> (claude-projects, codex-sessions, antigravity), because
/// another PC on the same account spends the same quota. Uses file system notifications only; it
/// never reads the files.
/// </summary>
internal sealed class AgentActivityWatcher : IDisposable
{
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly Dictionary<ProviderId, long> _last = new();
    private readonly object _gate = new();

    public AgentActivityWatcher()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Watch(ProviderId.Claude, Path.Combine(home, ".claude", "projects"), "*.jsonl");
        Watch(ProviderId.OpenAi, Path.Combine(home, ".codex", "sessions"), "*.jsonl");
        Watch(ProviderId.Gemini, Path.Combine(home, ".gemini", "antigravity"), "transcript.jsonl", "conversation_summaries.db", "conversation_summaries.db-wal");
        Watch(ProviderId.Cursor, Path.Combine(home, ".cursor", "ai-tracking"), "*.db", "*.db-wal", "*.db-journal");
        Watch(ProviderId.Cursor, Path.Combine(home, ".cursor", "chats"), "*");
        var mirrors = Path.Combine(home, "AgentLogs");
        if (Directory.Exists(mirrors))
        {
            foreach (var pc in SafeDirs(mirrors))
            {
                Watch(ProviderId.Claude, Path.Combine(pc, "claude-projects"), "*.jsonl");
                Watch(ProviderId.OpenAi, Path.Combine(pc, "codex-sessions"), "*.jsonl");
                Watch(ProviderId.Gemini, Path.Combine(pc, "antigravity"), "transcript.jsonl", "conversation_summaries.db", "conversation_summaries.db-wal");
            }
        }
        WidgetLog.Write($"activity watcher: {_watchers.Count} folders");
    }

    /// <summary>Last time an agent for <paramref name="provider"/> wrote its logs (epoch ms), or 0.</summary>
    public long LastActivityMs(ProviderId provider)
    {
        lock (_gate) return _last.TryGetValue(provider, out var at) ? at : 0;
    }

    private void Watch(ProviderId provider, string dir, params string[] filters)
    {
        if (!Directory.Exists(dir)) return;
        try
        {
            var w = new FileSystemWatcher(dir)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024
            };
            foreach (var f in filters) w.Filters.Add(f);
            void Mark(object? _, EventArgs __)
            {
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                lock (_gate) _last[provider] = now;
            }
            w.Changed += Mark;
            w.Created += Mark;
            w.Renamed += Mark;
            // A buffer overflow means a burst of writes: that is activity too.
            w.Error += Mark;
            w.EnableRaisingEvents = true;
            _watchers.Add(w);
        }
        catch (Exception ex)
        {
            WidgetLog.Write($"activity watcher: cannot watch {dir}: {ex.Message}");
        }
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.GetDirectories(dir); }
        catch { return Array.Empty<string>(); }
    }

    public void Dispose()
    {
        foreach (var w in _watchers) w.Dispose();
        _watchers.Clear();
    }
}
