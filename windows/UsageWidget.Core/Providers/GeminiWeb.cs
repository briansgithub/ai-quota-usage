using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UsageWidget;

/// <summary>
/// Google Gemini web usage limits (<c>https://gemini.google.com/usage</c>).
///
/// Undocumented Relay GraphQL endpoint:
/// - Primary: <c>GET /_/BardChatUi/graphql/schemas/GEMINI_WEB_GRAPHQL/executeQuery</c> (~3.8 KB JSON)
/// - Fallback + signature self-heal: <c>GET /usage</c> SSR <c>&lt;script type="application/json" data-bg3-relay-preload=""&gt;</c>
///
/// Auth is standard Google session cookies on <c>gemini.google.com</c> (<c>__Secure-1PSID</c>, <c>__Secure-3PSID</c>, <c>SID</c>, etc.).
/// No XSRF token, <c>SNlM0e</c>, or <c>SAPISIDHASH</c> is required for GET.
/// </summary>
public static class GeminiWebEndpoints
{
    public const string Origin = "https://gemini.google.com";
    public const string UsagePage = "https://gemini.google.com/usage";
    public const string LoginPage = "https://gemini.google.com/usage";
    public const string ExecuteQuery =
        "https://gemini.google.com/_/BardChatUi/graphql/schemas/GEMINI_WEB_GRAPHQL/executeQuery";
    public const string DefaultQuerySignature = "2/5lDNmBrHIZkSoin7wYb4bP/STTnKMgWgTsrorauoKeg=";
    public const string MinimalVariables = """{"includeUsageLimits":true,"g1Request":{},"workspaceRequest":{}}""";
    public const string PrimarySessionCookie = "__Secure-1PSID";
    public static readonly string[] SessionCookieNames = { "__Secure-1PSID", "__Secure-3PSID", "SID" };
    public static readonly string[] CookieHosts = { "gemini.google.com" };

    public static string ExecuteQueryUrl(string querySignature = DefaultQuerySignature) =>
        $"{ExecuteQuery}?query_signature={Uri.EscapeDataString(querySignature)}&variables={Uri.EscapeDataString(MinimalVariables)}";
}

public static class GeminiWebMeterIds
{
    public const string FiveHour = "gemini_web.five_hour";
    public const string Weekly = "gemini_web.weekly";
    public const long FiveHourMs = 5L * 60 * 60 * 1000;
    public const long WeekMs = 7L * 24 * 60 * 60 * 1000;
}

public static class GeminiWebUsageParser
{
    private static readonly Regex PreloadScriptRegex = new(
        @"<script\b[^>]*\bdata-bg3-relay-preload\b[^>]*>(.*?)</script>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex FiveHourTextRegex = new(
        @"Current\s+usage.*?(\d{1,3})\s*%\s*used(?:\s*Resets?\s*(?:at\s+)?([^\r\n]+))?",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex WeeklyTextRegex = new(
        @"Weekly\s+limit(?:\s*Resets?\s*([^\r\n]+))?.*?(\d{1,3})\s*%\s*used",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex TimeOnlyRegex = new(
        @"\b(\d{1,2})(?::(\d{2}))?\s*(AM|PM)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex MonthDayTimeRegex = new(
        @"\b(Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)[a-z]*\s+(\d{1,2})(?:\s+at)?\s+(\d{1,2})(?::(\d{2}))?\s*(AM|PM)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public sealed record PreloadExtract(string? QuerySignature, string? PayloadJson);

    public static string StripXssi(string raw)
    {
        var trimmed = raw.TrimStart();
        if (trimmed.StartsWith(")]}'", StringComparison.Ordinal))
        {
            var nl = trimmed.IndexOf('\n');
            return nl >= 0 ? trimmed[(nl + 1)..].TrimStart() : "";
        }
        return trimmed;
    }

    public static ProviderSnapshot ParseGraphQl(string raw, long fetchedAtMs, string source = "json")
    {
        var cleaned = StripXssi(raw);
        if (string.IsNullOrWhiteSpace(cleaned))
            throw new ArgumentException("Gemini Web response was empty");

        var root = JsonNode.Parse(cleaned)
            ?? throw new ArgumentException("Gemini Web response could not be parsed");
        var viewer = FindViewer(root)
            ?? throw new ArgumentException("Gemini Web response is missing viewer data");

        var status = viewer.Obj("status");
        var gates = status?.Obj("featureGates");
        if (gates?.Bool("canSeeUsageLimits") == false)
            throw new ArgumentException("Usage limits are not available for this Google account");

        var info = viewer.Obj("if_can_see_usage_limits")?.Obj("rpcs")?.Obj("getUsageInfo")
            ?? throw new ArgumentException("Gemini Web response is missing getUsageInfo");

        var pools = (info["pools"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
        UsageMeter? fiveHour = null;
        UsageMeter? weekly = null;

        foreach (var pool in pools)
        {
            var type = pool.Str("poolType");
            var fraction = pool.Num("percentageUsed");
            if (type is null || fraction is null || !double.IsFinite(fraction.Value)) continue;
            var usedPct = Math.Clamp(fraction.Value * 100.0, 0.0, 100.0);
            var resetMs = ParseReset(pool.Obj("gxu")?.Str("windowRefreshesAt"), fetchedAtMs);
            if (type == "GXU_FIVE_HOURLY")
            {
                fiveHour = new UsageMeter(
                    GeminiWebMeterIds.FiveHour,
                    "5-hour",
                    UsedPercent: usedPct,
                    RemainingPercent: Percent.RemainingFromUsed(usedPct),
                    ResetsAtEpochMs: resetMs,
                    WindowStartEpochMs: resetMs is { } r ? r - GeminiWebMeterIds.FiveHourMs : null,
                    WindowLengthMs: GeminiWebMeterIds.FiveHourMs);
            }
            else if (type == "GXU_WEEKLY")
            {
                weekly = new UsageMeter(
                    GeminiWebMeterIds.Weekly,
                    "Weekly",
                    UsedPercent: usedPct,
                    RemainingPercent: Percent.RemainingFromUsed(usedPct),
                    ResetsAtEpochMs: resetMs,
                    WindowStartEpochMs: resetMs is { } r ? r - GeminiWebMeterIds.WeekMs : null,
                    WindowLengthMs: GeminiWebMeterIds.WeekMs);
            }
        }

        var meters = new List<UsageMeter>();
        if (fiveHour is not null) meters.Add(fiveHour);
        if (weekly is not null) meters.Add(weekly);
        if (meters.Count == 0)
            throw new ArgumentException("Gemini Web response is missing 5-hour and weekly pools");

        var tier = info.Str("subscriptionTier");
        var isDasher = status?.Obj("accountAttributes")?.Bool("isDasherAccount") == true;
        var planLabel = PlanLabelFor(tier, isDasher);

        return new ProviderSnapshot(
            ProviderId.GeminiWeb.Wire(),
            ProviderId.GeminiWeb.DisplayName(),
            "OK",
            null,
            source,
            planLabel,
            meters,
            null,
            UsageDump.GeminiWebPayload(cleaned));
    }

    public static PreloadExtract ExtractPreloadFromHtml(string html)
    {
        string? signature = null;
        var chunks = new StringBuilder();
        var foundChunk = false;

        foreach (Match match in PreloadScriptRegex.Matches(html))
        {
            var content = match.Groups[1].Value.Trim();
            if (content.Length == 0) continue;
            JsonObject? obj;
            try { obj = JsonNode.Parse(content) as JsonObject; }
            catch { continue; }
            if (obj is null) continue;

            if (signature is null && obj["expected"] is JsonArray expected)
            {
                foreach (var item in expected.OfType<JsonObject>())
                {
                    if (item.Str("id") == "usage:0")
                    {
                        signature = item.Str("querySignature");
                        break;
                    }
                }
            }

            if (obj["events"] is JsonArray events)
            {
                foreach (var ev in events.OfType<JsonObject>())
                {
                    if (ev.Str("id") != "usage:0" || ev.Str("kind") != "chunk") continue;
                    var piece = ev.Str("chunk");
                    if (piece is null) continue;
                    chunks.Append(piece);
                    foundChunk = true;
                }
            }
        }

        string? payload = null;
        if (foundChunk)
        {
            var assembled = chunks.ToString().Trim();
            payload = assembled.StartsWith('[') && !assembled.EndsWith(']') ? assembled + "]" : assembled;
        }

        return new PreloadExtract(signature, payload);
    }

    public static bool IsSignedOutHtml(string html, string finalUrl = "") =>
        HttpBodies.LooksLikeLoginUrl(finalUrl) ||
        html.Contains("\"Lz8rbb\":false", StringComparison.OrdinalIgnoreCase);

    public static ProviderSnapshot ParsePageText(string text, long fetchedAtMs, string source = "html")
    {
        var meters = new List<UsageMeter>();
        var fiveMatch = FiveHourTextRegex.Match(text);
        if (fiveMatch.Success && double.TryParse(fiveMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var fivePct))
        {
            fivePct = Math.Clamp(fivePct, 0, 100);
            var resetMs = ParseHumanReset(fiveMatch.Groups[2].Value, fetchedAtMs);
            meters.Add(new UsageMeter(
                GeminiWebMeterIds.FiveHour,
                "5-hour",
                UsedPercent: fivePct,
                RemainingPercent: Percent.RemainingFromUsed(fivePct),
                ResetsAtEpochMs: resetMs,
                WindowStartEpochMs: resetMs is { } r ? r - GeminiWebMeterIds.FiveHourMs : null,
                WindowLengthMs: GeminiWebMeterIds.FiveHourMs));
        }

        var weekMatch = WeeklyTextRegex.Match(text);
        if (weekMatch.Success && double.TryParse(weekMatch.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var weekPct))
        {
            weekPct = Math.Clamp(weekPct, 0, 100);
            var resetMs = ParseHumanReset(weekMatch.Groups[1].Value, fetchedAtMs);
            meters.Add(new UsageMeter(
                GeminiWebMeterIds.Weekly,
                "Weekly",
                UsedPercent: weekPct,
                RemainingPercent: Percent.RemainingFromUsed(weekPct),
                ResetsAtEpochMs: resetMs,
                WindowStartEpochMs: resetMs is { } r ? r - GeminiWebMeterIds.WeekMs : null,
                WindowLengthMs: GeminiWebMeterIds.WeekMs));
        }

        if (meters.Count == 0)
            throw new ArgumentException("Could not find Gemini Web usage limits in page text");

        return new ProviderSnapshot(
            ProviderId.GeminiWeb.Wire(),
            ProviderId.GeminiWeb.DisplayName(),
            "OK",
            null,
            source,
            null,
            meters);
    }

    public static long? ParseReset(string? raw, long fetchedAtMs)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Equals("null", StringComparison.OrdinalIgnoreCase)) return null;
        if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
            return RoundToMinute(dto.ToUnixTimeMilliseconds());
        var parsed = NyTime.ParseTimestamp(raw, fetchedAtMs);
        return parsed is { } ms ? RoundToMinute(ms) : null;
    }

    public static long RoundToMinute(long ms) => (ms + 30_000L) / 60_000L * 60_000L;

    private static string? PlanLabelFor(string? tier, bool isDasher) => tier?.ToUpperInvariant() switch
    {
        "TIER1" => "Pro",
        "TIER2" or "TIER_NEON" => "Ultra",
        "TIER_HELIUM" => "Plus",
        _ => isDasher ? "Workspace" : null
    };

    private static JsonObject? FindViewer(JsonNode root)
    {
        if (root is JsonObject obj) return obj.Obj("data")?.Obj("viewer") ?? obj.Obj("viewer");
        if (root is JsonArray arr)
        {
            foreach (var item in arr.OfType<JsonObject>())
            {
                var viewer = item.Obj("data")?.Obj("viewer") ?? item.Obj("viewer");
                if (viewer is not null) return viewer;
            }
        }
        return null;
    }

    private static long? ParseHumanReset(string? raw, long nowMs)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var tz = TimeZoneInfo.Local;
        var now = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(nowMs), tz);

        var md = MonthDayTimeRegex.Match(raw);
        if (md.Success && TryParseMonth(md.Groups[1].Value, out var month) &&
            int.TryParse(md.Groups[2].Value, out var day) &&
            TryParseAmPm(md.Groups[3].Value, md.Groups[4].Value, md.Groups[5].Value, out var hour, out var min))
        {
            try
            {
                var local = new DateTime(now.Year, month, day, hour, min, 0, DateTimeKind.Unspecified);
                var candidate = new DateTimeOffset(local, tz.GetUtcOffset(local));
                if (candidate < now.AddHours(-12))
                {
                    local = new DateTime(now.Year + 1, month, day, hour, min, 0, DateTimeKind.Unspecified);
                    candidate = new DateTimeOffset(local, tz.GetUtcOffset(local));
                }
                return RoundToMinute(candidate.ToUnixTimeMilliseconds());
            }
            catch { return null; }
        }

        var t = TimeOnlyRegex.Match(raw);
        if (t.Success && TryParseAmPm(t.Groups[1].Value, t.Groups[2].Value, t.Groups[3].Value, out var h, out var m))
        {
            var local = new DateTime(now.Year, now.Month, now.Day, h, m, 0, DateTimeKind.Unspecified);
            var candidate = new DateTimeOffset(local, tz.GetUtcOffset(local));
            if (candidate < now.AddMinutes(-5))
            {
                local = local.AddDays(1);
                candidate = new DateTimeOffset(local, tz.GetUtcOffset(local));
            }
            return RoundToMinute(candidate.ToUnixTimeMilliseconds());
        }

        return null;
    }

    private static bool TryParseAmPm(string hourRaw, string minRaw, string amPm, out int hour24, out int minute)
    {
        hour24 = 0;
        minute = 0;
        if (!int.TryParse(hourRaw, out var h) || h < 1 || h > 12) return false;
        if (!string.IsNullOrEmpty(minRaw) && (!int.TryParse(minRaw, out minute) || minute < 0 || minute > 59)) return false;
        var isPm = amPm.Equals("PM", StringComparison.OrdinalIgnoreCase);
        hour24 = (!isPm && h == 12) ? 0 : (isPm && h != 12) ? h + 12 : h;
        return true;
    }

    private static bool TryParseMonth(string abbr, out int month)
    {
        month = abbr.ToLowerInvariant()[..Math.Min(3, abbr.Length)] switch
        {
            "jan" => 1, "feb" => 2, "mar" => 3, "apr" => 4, "may" => 5, "jun" => 6,
            "jul" => 7, "aug" => 8, "sep" => 9, "oct" => 10, "nov" => 11, "dec" => 12,
            _ => 0
        };
        return month > 0;
    }
}

public sealed class GeminiWebUsageClient
{
    public const string SignedOutSentinel = "__GEMINI_WEB_SIGNED_OUT__";

    private readonly AuthenticatedHttp _http;
    private readonly ICookieStore _cookies;
    private string _cachedSignature = GeminiWebEndpoints.DefaultQuerySignature;

    public GeminiWebUsageClient(AuthenticatedHttp http, ICookieStore cookies)
    {
        _http = http;
        _cookies = cookies;
    }

    public ProviderResult Fetch(long fetchedAtMs)
    {
        if (!_cookies.HasSession(ProviderId.GeminiWeb))
            return new ProviderResult.NeedsSignIn("Sign in to gemini.google.com to load Gemini Web usage.");

        var gqlUrl = GeminiWebEndpoints.ExecuteQueryUrl(Volatile.Read(ref _cachedSignature));
        var headers = new Dictionary<string, string>
        {
            ["Referer"] = GeminiWebEndpoints.UsagePage,
            ["Origin"] = GeminiWebEndpoints.Origin
        };

        Exception? gqlError = null;
        try
        {
            var res = _http.GetText(gqlUrl, "gemini.google.com", headers, accept: "application/json");
            var snap = GeminiWebUsageParser.ParseGraphQl(res.Body, fetchedAtMs, "json");
            return new ProviderResult.Success(
                snap,
                new[] { FetchAttempt.Of(fetchedAtMs, SoftwareSectionId.GeminiWeb, FetchOutcome.Success, endpoint: GeminiWebEndpoints.ExecuteQuery, source: "json") });
        }
        catch (SessionExpiredException ex) when (ex.Code == 401)
        {
            return new ProviderResult.NeedsSignIn("Gemini Web session expired. Sign in again.",
                new[] { FetchErrorClassifier.Attempt(ex, SoftwareSectionId.GeminiWeb, GeminiWebEndpoints.ExecuteQuery, fetchedAtMs) });
        }
        catch (Exception ex)
        {
            gqlError = ex;
        }

        // Fast GraphQL failed (e.g. rotated query_signature): fall back to SSR HTML preload on /usage.
        try
        {
            var page = _http.GetText(
                GeminiWebEndpoints.UsagePage,
                "gemini.google.com",
                new Dictionary<string, string> { ["Referer"] = GeminiWebEndpoints.Origin },
                accept: "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
            if (GeminiWebUsageParser.IsSignedOutHtml(page.Body, page.FinalUrl))
            {
                return new ProviderResult.NeedsSignIn("Gemini Web session expired. Sign in again.",
                    new[] { FetchAttempt.Of(fetchedAtMs, SoftwareSectionId.GeminiWeb, FetchOutcome.AuthExpired, page.Code, "gemini.google.com requires sign-in", GeminiWebEndpoints.UsagePage, "ssr") });
            }
            var preload = GeminiWebUsageParser.ExtractPreloadFromHtml(page.Body);
            if (!string.IsNullOrWhiteSpace(preload.QuerySignature))
                Volatile.Write(ref _cachedSignature, preload.QuerySignature);
            if (string.IsNullOrWhiteSpace(preload.PayloadJson))
                throw new ProviderHttpException(page.Code, "Gemini Web usage preload missing", page.FinalUrl);
            var snap = GeminiWebUsageParser.ParseGraphQl(preload.PayloadJson, fetchedAtMs, "ssr");
            return new ProviderResult.Success(
                snap,
                new[] { FetchAttempt.Of(fetchedAtMs, SoftwareSectionId.GeminiWeb, FetchOutcome.Success, endpoint: GeminiWebEndpoints.UsagePage, source: "ssr") });
        }
        catch (SessionExpiredException ex)
        {
            var attempt = FetchErrorClassifier.Attempt(ex, SoftwareSectionId.GeminiWeb, GeminiWebEndpoints.UsagePage, fetchedAtMs, "ssr");
            if (ex.Code == 401 || HttpBodies.LooksLikeLoginUrl(ex.Url))
                return new ProviderResult.NeedsSignIn("Gemini Web session expired. Sign in again.", new[] { attempt });
            return new ProviderResult.Failure(string.IsNullOrWhiteSpace(attempt.ShortReason) ? $"HTTP {ex.Code}" : attempt.ShortReason, "ssr", new[] { attempt });
        }
        catch (Exception ex)
        {
            var primary = gqlError ?? ex;
            var attempt = FetchErrorClassifier.Attempt(primary, SoftwareSectionId.GeminiWeb, GeminiWebEndpoints.UsagePage, fetchedAtMs);
            return new ProviderResult.Failure(string.IsNullOrWhiteSpace(attempt.ShortReason) ? primary.Message : attempt.ShortReason, "json", new[] { attempt });
        }
    }

    public ProviderSnapshot SnapshotFromWebPreload(string raw, long fetchedAtMs) =>
        HttpBodies.LooksLikeJson(GeminiWebUsageParser.StripXssi(raw))
            ? GeminiWebUsageParser.ParseGraphQl(raw, fetchedAtMs, "webview")
            : GeminiWebUsageParser.ParsePageText(raw, fetchedAtMs, "webview");

    public FetchAttempt WebAttempt(long fetchedAtMs) =>
        FetchAttempt.Of(fetchedAtMs, SoftwareSectionId.GeminiWeb, FetchOutcome.Success, endpoint: GeminiWebEndpoints.UsagePage, source: "webview");
}
