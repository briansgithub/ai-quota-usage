using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Microsoft.Toolkit.Uwp.Notifications;
using UsageWidget;

namespace UsageWidget.App;

/// <summary>
/// Shares notification dismissals through the dispatch hub so a swipe on the phone
/// or a PC clears the same alert on every device.
/// </summary>
internal static class NotificationDismissSync
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };
    private static readonly object Gate = new();
    private static readonly Dictionary<int, long> PostedAt = new();
    private static long _since;
    private static int _applying;
    private static bool _loaded;
    public static string? HubUrl { get; set; }

    public static void RecordPosted(int notificationId)
    {
        lock (Gate)
        {
            EnsureLoaded();
            PostedAt[notificationId] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Save();
        }
    }

    public static void ReportDismissed(int notificationId)
    {
        if (Volatile.Read(ref _applying) != 0) return;
        _ = Task.Run(() => PostDismiss(notificationId));
    }

    public static void ApplyRemote()
    {
        try { PullAndClear(); }
        catch { /* hub offline: try again on the next poll */ }
    }

    internal static bool ShouldClear(long postedAtMs, long dismissedAtMs) =>
        postedAtMs > 0 && dismissedAtMs >= postedAtMs;

    private static void PostDismiss(int notificationId)
    {
        var baseUrl = ResolvedHub();
        if (baseUrl is null) return;
        try
        {
            var json = JsonSerializer.Serialize(new { id = notificationId, device = Environment.MachineName });
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = Http.PostAsync(baseUrl + "/api/usage/notification-dismissals", content).GetAwaiter().GetResult();
        }
        catch { /* hub offline */ }
    }

    private static void PullAndClear()
    {
        var baseUrl = ResolvedHub();
        if (baseUrl is null) return;
        long since;
        lock (Gate)
        {
            EnsureLoaded();
            RememberVisible();
            since = _since;
        }
        using var response = Http.GetAsync(baseUrl + "/api/usage/notification-dismissals?since=" + since).GetAwaiter().GetResult();
        if (!response.IsSuccessStatusCode) return;
        using var doc = JsonDocument.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return;
        var newest = since;
        var hubNow = doc.RootElement.TryGetProperty("now", out var nowEl) ? nowEl.GetInt64() : 0;
        var offset = hubNow > 0 ? hubNow - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : 0;
        foreach (var item in items.EnumerateArray())
        {
            if (!item.TryGetProperty("id", out var idEl) || !item.TryGetProperty("at", out var atEl)) continue;
            var id = idEl.GetInt32();
            var at = atEl.GetInt64();
            if (at > newest) newest = at;
            long posted;
            lock (Gate) PostedAt.TryGetValue(id, out posted);
            if (!ShouldClear(posted + offset, at)) continue;
            Interlocked.Exchange(ref _applying, 1);
            try { ToastService.Remove(id); }
            finally { Interlocked.Exchange(ref _applying, 0); }
            lock (Gate) PostedAt.Remove(id);
        }
        lock (Gate)
        {
            if (newest > _since) _since = newest;
            Save();
        }
    }

    private static string? ResolvedHub()
    {
        var url = HubUrl;
        return string.IsNullOrWhiteSpace(url) ? null : url.Trim().TrimEnd('/');
    }

    /// <summary>
    /// Toasts already in Action Center after a restart have no in-memory post time.
    /// Treat them as posted at the epoch so a later dismiss still clears them.
    /// </summary>
    private static void RememberVisible()
    {
        try
        {
            foreach (var toast in ToastNotificationManagerCompat.History.GetHistory())
            {
                if (!int.TryParse(toast.Tag, out var id) || id <= 0) continue;
                if (!PostedAt.ContainsKey(id))
                    PostedAt[id] = 1;
            }
        }
        catch { /* unpackaged toast history may be unavailable */ }
    }

    private static string StatePath => Path.Combine(Paths.DataDir, "notification_dismiss_sync.json");

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(StatePath)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(StatePath));
            if (doc.RootElement.TryGetProperty("since", out var sinceEl))
                _since = sinceEl.GetInt64();
            if (!doc.RootElement.TryGetProperty("posted", out var postedEl) || postedEl.ValueKind != JsonValueKind.Object)
                return;
            foreach (var prop in postedEl.EnumerateObject())
            {
                if (int.TryParse(prop.Name, out var id) && prop.Value.TryGetInt64(out var at) && at > 0)
                    PostedAt[id] = at;
            }
        }
        catch { /* corrupt state: start empty and rewrite on the next save */ }
    }

    private static void Save()
    {
        try
        {
            var posted = new Dictionary<string, long>();
            foreach (var pair in PostedAt)
                posted[pair.Key.ToString(System.Globalization.CultureInfo.InvariantCulture)] = pair.Value;
            var json = JsonSerializer.Serialize(new { since = _since, posted });
            var tmp = StatePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Copy(tmp, StatePath, overwrite: true);
            File.Delete(tmp);
        }
        catch { /* best-effort persistence */ }
    }
}
