using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UsageWidget;

public static class GeminiUsageParser
{
    public const long FiveHours = 18_000_000;
    public const long Week = 604_800_000;
    /// <summary>Antigravity's own quota call refused this sign-in: it predates the aicode scope. Signing in again adds it.</summary>
    public const string ReauthNotice = "Sign in again for Gemini's own 5-hour and weekly bars";
    public static JsonObject Object(string? raw)
    {
        try { return JsonNode.Parse(raw ?? "{}") as JsonObject ?? new(); }
        catch { return new(); }
    }

    public static string? Plan(JsonObject root) => root.Obj("paidTier")?.Str("name")
        ?? (root.Obj("paidTier")?.Str("id") switch
        {
            "g1-pro-tier" => "Pro", "g1-ultra-tier" => "Ultra", "g1-ultra-lite-tier" => "Ultra Lite", _ => null
        }) ?? root.Obj("currentTier")?.Str("name");

    private const long PlaceholderSlackMs = 5 * 60_000;
    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>
    /// Production answers pools it has no live counter for with a placeholder: completely full,
    /// resetting exactly one window from the moment of the request (the reset moves on every ask).
    /// A real untouched pool comes back with no reset time instead. Seen 2026-11-30 on cloudcode-pa
    /// for every Gemini bucket while Antigravity showed 86% used.
    /// </summary>
    public static bool IsPlaceholder(double fraction, long? resetMs, long nowMs) =>
        fraction >= 1.0 && resetMs is { } reset && new[] { FiveHours, Week }.Any(w => Math.Abs(reset - nowMs - w) <= PlaceholderSlackMs);

    /// <summary>
    /// Antigravity's own quota RPC (aicode GetUserQuotaSummary, JSON+protobuf), the source of its
    /// Settings &gt; Models &amp; Usage page and the only one with the Gemini 5-hour pool. Rewritten into
    /// the Cloud Code summary shape so <see cref="Merge(long, string?[])"/> handles both.
    /// Group: [buckets, name, about]. Bucket: [id, label, window, remainingFraction, _, [resetEpochSeconds], message].
    /// </summary>
    public static string? AicodeSummary(string? raw)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(raw ?? ""); } catch { return null; }
        static string? Text(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;
        static JsonObject? Bucket(JsonNode? node)
        {
            if (node is not JsonArray a || a.Count < 4) return null;
            var id = Text(a[0]);
            var window = Text(a[2]);
            if (id is null || window is not ("5h" or "weekly")) return null;
            if (a[3] is not JsonValue v || v.GetValueKind() != JsonValueKind.Number || !v.TryGetValue<double>(out var fraction)) return null;
            var bucket = new JsonObject { ["bucketId"] = id, ["window"] = window, ["remainingFraction"] = fraction, ["own"] = true };
            if (a.Count > 7 && a[7] is JsonValue dis && (dis.TryGetValue<bool>(out var disBool) && disBool || dis.TryGetValue<long>(out var disInt) && disInt == 1))
                bucket["disabled"] = true;
            if (a.Count > 5 && a[5] is JsonArray reset && reset.Count > 0 && long.TryParse(Text(reset[0]) ?? reset[0]?.ToString(), out var seconds))
                bucket["resetTime"] = DateTimeOffset.FromUnixTimeSeconds(seconds).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            return bucket;
        }
        var groups = new JsonArray();
        void Walk(JsonNode? node)
        {
            if (node is not JsonArray a) return;
            var buckets = a.Count > 0 && a[0] is JsonArray list ? list.Select(Bucket).OfType<JsonObject>().ToList() : new();
            var name = a.Count > 1 ? Text(a[1]) : null;
            if (buckets.Count > 0 && name is not null)
                groups.Add(new JsonObject { ["displayName"] = name, ["buckets"] = new JsonArray(buckets.Cast<JsonNode?>().ToArray()) });
            else
                foreach (var child in a) Walk(child);
        }
        Walk(root);
        return groups.Count == 0 ? null : new JsonObject { ["groups"] = groups }.ToJsonString();
    }

    public static List<UsageMeter> Merge(params string?[] summaries) => Merge(NowMs(), summaries);

    // Inputs are ordered Antigravity, daily, then production. Keep the first usable exact bucket ID.
    public static List<UsageMeter> Merge(long nowMs, params string?[] summaries)
    {
        var meters = new Dictionary<string, UsageMeter>(StringComparer.Ordinal);
        foreach (var raw in summaries)
        {
            var root = Object(raw);
            var groups = root["groups"] as JsonArray ?? root.Obj("response")?["groups"] as JsonArray ?? root["quotaGroups"] as JsonArray ?? new();
            var argonBucketCount = groups.OfType<JsonObject>().Where(g =>
                (g.Str("displayName", "name") ?? "").Contains("Gemini 4", StringComparison.OrdinalIgnoreCase)
                && (g.Str("displayName", "name") ?? "").Contains("Argon", StringComparison.OrdinalIgnoreCase))
                .Sum(g => (g["buckets"] as JsonArray)?.Count ?? 0);
            foreach (var group in groups.OfType<JsonObject>())
            {
                var buckets = group["buckets"] as JsonArray ?? new();
                var name = group.Str("displayName", "name") ?? "";
                var argon = name.Contains("Gemini 4", StringComparison.OrdinalIgnoreCase) && name.Contains("Argon", StringComparison.OrdinalIgnoreCase);
                if (argon && (argonBucketCount != 1 || meters.Values.Any(m => m.Id == "gemini.argon-weekly"))) continue;
                foreach (var bucket in buckets.OfType<JsonObject>())
                {
                    var id = bucket.Str("bucketId");
                    if (id is null || meters.ContainsKey(id)) continue;
                    if (argon && (id is "gemini-5h" or "gemini-weekly" or "3p-5h" or "3p-weekly")) continue;
                    var label = id switch
                    {
                        "gemini-5h" => "Gemini 5-hour", "gemini-weekly" => "Gemini weekly",
                        "3p-5h" => "Third-party (Claude/GPT) 5-hour", "3p-weekly" => "Third-party (Claude/GPT) weekly",
                        _ => argon && buckets.Count == 1 && bucket.Str("window") == "weekly" ? "Gemini 4 Argon weekly" : null
                    };
                    if (label is null) continue;
                    var duration = label == "Gemini 4 Argon weekly" ? Week : id.EndsWith("5h", StringComparison.Ordinal) ? FiveHours : Week;
                    var meter = Meter(bucket, label == "Gemini 4 Argon weekly" ? "gemini.argon-weekly" : "gemini." + id, label, duration, nowMs);
                    if (meter is not null) meters.Add(id, meter);
                }
            }
        }
        return meters.Values.OrderBy(m => m.Id switch
        {
            "gemini.gemini-5h" => 0,
            "gemini.gemini-weekly" => 1,
            "gemini.argon-weekly" => 2,
            "gemini.3p-5h" => 3,
            "gemini.3p-weekly" => 4,
            _ => m.Title.Contains("Argon") ? 2 : 5
        }).ToList();
    }

    private static UsageMeter? Meter(JsonObject obj, string id, string title, long duration, long nowMs)
    {
        if (obj.ContainsKey("disabled") && (obj["disabled"] is not JsonValue d || !d.TryGetValue<bool>(out var disabled) || disabled)) return null;
        if (obj["remainingFraction"] is not JsonValue v || !v.TryGetValue<double>(out var fraction) || !double.IsFinite(fraction) || fraction < 0 || fraction > 1) return null;
        var hasNonNullReset = obj.TryGetPropertyValue("resetTime", out var resetNode) && resetNode is not null && resetNode.GetValueKind() != JsonValueKind.Null;
        long? reset = DateTimeOffset.TryParse(obj.Str("resetTime"), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at) ? at.ToUnixTimeMilliseconds() : null;
        if (hasNonNullReset && reset is null) return null;
        // Production's full-and-one-window-out answer is a made-up placeholder: drop it. Antigravity's
        // own quota (aicode, "own") answers the same way for a pool nobody has touched, and that is the
        // truth (100% left): keep the bar but not the reset, which only slides with every request.
        var placeholder = IsPlaceholder(fraction, reset, nowMs);
        var own = obj["own"] is JsonValue o && o.TryGetValue<bool>(out var isOwn) && isOwn;
        if (placeholder && !own) return null;
        var resetAt = placeholder ? null : reset;
        return new UsageMeter(id, title, UsedPercent: (1 - fraction) * 100, RemainingPercent: fraction * 100,
            ResetsAtEpochMs: resetAt, WindowStartEpochMs: resetAt - duration, WindowLengthMs: duration);
    }

    public static UsageMeter? Models(string? raw) => Models(raw, NowMs());

    // Per-model quotas report whichever Gemini limit binds first, with its reset. A reset more than
    // five hours out can only be the weekly window, so the meter is named from it.
    public static UsageMeter? Models(string? raw, long nowMs)
    {
        var models = Object(raw)["models"] as JsonObject ?? new();
        return models.Where(kv =>
        {
            var id = kv.Key.ToLowerInvariant();
            var obj = kv.Value as JsonObject;
            var name = obj?.Str("displayName");
            var internalId = obj?.Str("model") ?? kv.Key;
            if (internalId is "MODEL_CHAT_20706" or "MODEL_CHAT_23310" or "MODEL_GOOGLE_GEMINI_2_5_FLASH" or "MODEL_GOOGLE_GEMINI_2_5_FLASH_THINKING" or "MODEL_GOOGLE_GEMINI_2_5_FLASH_LITE" or "MODEL_GOOGLE_GEMINI_2_5_PRO" or "MODEL_PLACEHOLDER_M19" or "MODEL_PLACEHOLDER_M9" or "MODEL_PLACEHOLDER_M12" or "MODEL_PLACEHOLDER_M421") return false;
            return (id.StartsWith("gemini-") || name?.StartsWith("Gemini", StringComparison.OrdinalIgnoreCase) == true) && !new[] { "image", "argon", "2.5", "placeholder", "internal" }.Any(id.Contains)
                && !string.IsNullOrWhiteSpace(name) && !name.Contains("image", StringComparison.OrdinalIgnoreCase) && !name.Contains("Argon", StringComparison.OrdinalIgnoreCase)
                && obj?.Bool("isInternal") != true;
        }).Select(kv => kv.Value is JsonObject obj && obj["quotaInfo"] is JsonObject quota
            ? ModelMeter(quota, nowMs) : null)
            .Where(m => m is not null).OrderByDescending(m => m!.UsedPercent).FirstOrDefault();
    }

    private static UsageMeter? ModelMeter(JsonObject quota, long nowMs)
    {
        long? reset = DateTimeOffset.TryParse(quota.Str("resetTime"), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at) ? at.ToUnixTimeMilliseconds() : null;
        return reset is { } r && r - nowMs > FiveHours + PlaceholderSlackMs
            ? Meter(quota, "gemini.gemini-weekly", "Gemini weekly", Week, nowMs)
            : Meter(quota, "gemini.gemini-5h", "Gemini 5-hour", FiveHours, nowMs);
    }
}

public sealed record GeminiResponse(int Status, string Body);

// Injectable transport keeps host retries and degraded responses covered without network tests.
public sealed class GeminiQuotaClient(Func<string, string, string, int, GeminiResponse> post,
    Func<GeminiResponse>? aicode = null, Func<long>? now = null,
    string? cachedLoadCodeAssistJson = null, Action<string>? onLoadCodeAssist = null)
{
    public const string Daily = "https://daily-cloudcode-pa.googleapis.com";
    public const string Production = "https://cloudcode-pa.googleapis.com";
    public const string AicodeQuota = "https://aicode.googleapis.com/$rpc/google.gca.aicode.v1alpha.JetskiRemoteAgentProxyService/GetUserQuotaSummary";
    public bool AuthRejected { get; private set; }
    /// <summary>True when the token works but lacks the aicode scope, so the Gemini 5-hour pool is unavailable.</summary>
    public bool NeedsAicodeScope { get; private set; }
    public ProviderSnapshot? Fetch()
    {
        GeminiResponse Request(string host, string method, string body, int timeout = 10)
        {
            try { return post(host, method, body, timeout); }
            catch { return new(0, "{}"); }
        }
        var nowMs = now?.Invoke() ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        // Antigravity's own numbers first. Its refusal never counts as a rejected token: tokens
        // without the aicode scope get 403 here and still work through Cloud Code below.
        GeminiResponse? own = null;
        if (aicode is not null)
        {
            try { own = aicode(); }
            catch { own = new(0, ""); }
        }
        NeedsAicodeScope = own?.Status == 403;
        var ownSummary = own is { Status: >= 200 and < 300 } ? GeminiUsageParser.AicodeSummary(own.Body) : null;
        string? metadataRaw = cachedLoadCodeAssistJson;
        if (metadataRaw is null)
        {
            var load = Request(Production, "loadCodeAssist", "{}", 5);
            if (load.Status is >= 200 and < 300)
            {
                metadataRaw = load.Body;
                onLoadCodeAssist?.Invoke(load.Body);
            }
        }
        var metadata = GeminiUsageParser.Object(metadataRaw);
        var project = metadata.Str("cloudaicompanionProject");
        var body = project is null ? "{}" : new JsonObject { ["project"] = project }.ToJsonString();
        var hosts = new[] { Daily, Production };
        var responses = hosts.Select(h => Request(h, "retrieveUserQuotaSummary", body)).ToArray();
        var answered = responses.Where(r => r.Status != 0).ToArray();
        if (project is not null && answered.Length > 0 && answered.All(r => r.Status is 401 or 403))
            for (var i = 0; i < responses.Length; i++)
                if (responses[i].Status is 401 or 403) responses[i] = Request(hosts[i], "retrieveUserQuotaSummary", "{}");
        AuthRejected = responses.Any(r => r.Status is 401 or 403);
        var meters = GeminiUsageParser.Merge(nowMs, new[] { ownSummary }.Concat(responses.Select(r => r.Status is >= 200 and < 300 ? r.Body : null)).ToArray());
        if (!meters.Any(m => m.Id is "gemini.gemini-5h" or "gemini.gemini-weekly"))
        {
            // Daily first: it carries the live per-model counters; production answers placeholders.
            foreach (var host in new[] { Daily, Production })
            {
                var fallback = Request(host, "fetchAvailableModels", "{}");
                AuthRejected |= fallback.Status is 401 or 403;
                if (fallback.Status is >= 200 and < 300 && GeminiUsageParser.Models(fallback.Body, nowMs) is { } meter)
                { meters.Insert(0, meter); break; }
            }
        }
        return meters.Count == 0 ? null : new ProviderSnapshot("gemini", "Gemini (Antigravity)", "OK", Source: "cloud-code", PlanLabel: GeminiUsageParser.Plan(metadata), Meters: meters,
            Notice: NeedsAicodeScope ? GeminiUsageParser.ReauthNotice : null);
    }
}
