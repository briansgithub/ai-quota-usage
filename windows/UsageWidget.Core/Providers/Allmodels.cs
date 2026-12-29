using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UsageWidget;

/// <summary>
/// Allmodels billing dashboard (<c>https://dash.allmodels.io/billing</c>).
/// Cookie-authenticated via Better Auth v1.7 same-origin session cookies.
///
/// - <c>GET /api/me/balance</c> -&gt; <c>{ credits, balanceUsd, ... }</c> (1 credit = $0.000001)
/// - <c>GET /api/me/billing/history?limit=100[&amp;cursor=...]</c> -&gt; <c>{ items: [{ amountCredits, ... }], nextCursor }</c>
///
/// Spend-cap progress bar is derived from:
///   recentTopup = most recent positive `topup` transaction amount (fallback: most recent positive entry)
///   used        = max(0, recentTopup - balanceUsd)
///   used%       = clamp(used / recentTopup * 100, 0, 100)
/// </summary>
public static class AllmodelsEndpoints
{
    public const string Origin = "https://dash.allmodels.io";
    public const string LoginPage = "https://dash.allmodels.io/login";
    public const string BillingPage = "https://dash.allmodels.io/billing";
    public const string Balance = "https://dash.allmodels.io/api/me/balance";
    public const string PrimarySessionCookie = "__Secure-better-auth.session_token";
    public const string SignedOutSentinel = "__ALLMODELS_SIGNED_OUT__";
    public const int MaxHistoryPages = 20;
    public static readonly string[] CookieHosts = { "dash.allmodels.io" };

    public static string History(string? cursor = null, int limit = 100)
    {
        var url = $"{Origin}/api/me/billing/history?limit={limit}";
        if (string.IsNullOrWhiteSpace(cursor)) return url;
        return $"{url}&cursor={Uri.EscapeDataString(cursor)}";
    }

    public static bool IsSessionCookieName(string name)
    {
        var lower = name.Trim().ToLowerInvariant();
        return lower == "__secure-better-auth.session_token" ||
               lower == "better-auth.session_token" ||
               lower == "__host-better-auth.session_token" ||
               lower == "session_token" ||
               lower.EndsWith(".session_token", StringComparison.Ordinal);
    }

    public static bool IsAuthRoute(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        var lower = url.ToLowerInvariant();
        return lower.Contains("/login", StringComparison.Ordinal) ||
               lower.Contains("/signup", StringComparison.Ordinal) ||
               lower.Contains("/sign-up", StringComparison.Ordinal) ||
               lower.Contains("/register", StringComparison.Ordinal) ||
               lower.Contains("/auth", StringComparison.Ordinal) ||
               lower.Contains("/verify", StringComparison.Ordinal) ||
               lower.Contains("/forgot-password", StringComparison.Ordinal) ||
               lower.Contains("/reset-password", StringComparison.Ordinal);
    }

    public static bool IsAuthenticatedDashboardUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        var lower = url.ToLowerInvariant();
        return lower.Contains("dash.allmodels.io", StringComparison.Ordinal) && !IsAuthRoute(lower);
    }
}

public static class AllmodelsMeterIds
{
    public const string Credits = "allmodels.credits";
    public const double CreditsPerUsd = 1_000_000.0;
}

public sealed record AllmodelsBalance(double BalanceUsd, double? Credits = null);

public sealed record AllmodelsTxnAmount(double Usd, long? CreatedAtMs);

public sealed record AllmodelsHistoryPage(
    AllmodelsTxnAmount? LatestTopup,
    AllmodelsTxnAmount? LatestPositive,
    int ItemCount,
    string? NextCursor);

public static class AllmodelsUsageParser
{
    private static readonly Regex BalanceHeadingRegex = new(
        @"Credit\s+balance\s+\$([0-9,]+(?:\.[0-9]+)?)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TopupLineAmountRegex = new(
        @"\btopup\b[^\r\n]*?\+\$([0-9,]+(?:\.[0-9]+)?)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PositiveAmountRegex = new(
        @"\+\$([0-9,]+(?:\.[0-9]+)?)",
        RegexOptions.Compiled);

    public static AllmodelsBalance ParseBalance(string raw)
    {
        var root = JsonNav.ParseObject(raw);
        var credits = root.Num("credits");
        var balanceUsd = root.Num("balanceUsd", "balance_usd")
            ?? (credits is { } c && double.IsFinite(c) ? c / AllmodelsMeterIds.CreditsPerUsd : null);
        if (balanceUsd is null || !double.IsFinite(balanceUsd.Value))
            throw new ArgumentException("Allmodels balance response is missing balanceUsd and credits");
        return new AllmodelsBalance(Math.Max(0.0, balanceUsd.Value), credits);
    }

    public static AllmodelsHistoryPage ParseHistoryPage(string raw)
    {
        var root = JsonNav.ParseObject(raw);
        var items = JsonNav.Field(root, "items").AsArr()
            ?? throw new ArgumentException("Allmodels billing history response is missing items");

        AllmodelsTxnAmount? latestTopup = null;
        AllmodelsTxnAmount? latestPositive = null;
        var count = 0;
        foreach (var node in items)
        {
            count++;
            var item = node.AsObj();
            if (item is null) continue;
            var amountCredits = item.Num("amountCredits", "amount_credits");
            double? usd = amountCredits is { } ac && double.IsFinite(ac)
                ? ac / AllmodelsMeterIds.CreditsPerUsd
                : item.Obj("metadata").Num("amountUsd", "amount_usd");
            if (usd is not { } v || !double.IsFinite(v) || v <= 0.0) continue;

            var createdAt = item.Long("createdAt", "created_at");
            var candidate = new AllmodelsTxnAmount(v, createdAt);
            latestPositive = PickNewer(latestPositive, candidate);
            var type = item.Str("type") ?? "";
            if (type.Equals("topup", StringComparison.OrdinalIgnoreCase) ||
                type.Equals("top_up", StringComparison.OrdinalIgnoreCase))
                latestTopup = PickNewer(latestTopup, candidate);
        }

        var next = root.Str("nextCursor", "next_cursor");
        return new AllmodelsHistoryPage(latestTopup, latestPositive, count, string.IsNullOrWhiteSpace(next) ? null : next);
    }

    public static ProviderSnapshot ParseApi(string balanceRaw, IReadOnlyList<string> historyPagesRaw, string source = "json")
    {
        var balance = ParseBalance(balanceRaw);
        var recentTopupUsd = ExtractRecentTopupUsd(historyPagesRaw);
        var diagnostic = UsageDump.AllmodelsPayload(balanceRaw, historyPagesRaw.Count > 0 ? historyPagesRaw[0] : null);
        return BuildSnapshot(balance.BalanceUsd, recentTopupUsd, source, diagnostic);
    }

    public static double ExtractRecentTopupUsd(IReadOnlyList<string> historyPagesRaw)
    {
        AllmodelsTxnAmount? latestTopup = null;
        AllmodelsTxnAmount? latestPositive = null;
        foreach (var rawPage in historyPagesRaw)
        {
            var page = ParseHistoryPage(rawPage);
            if (page.LatestTopup is not null) latestTopup = PickNewer(latestTopup, page.LatestTopup);
            if (page.LatestPositive is not null) latestPositive = PickNewer(latestPositive, page.LatestPositive);
        }
        return latestTopup?.Usd ?? latestPositive?.Usd ?? 0.0;
    }

    /// <summary>
    /// Parses the hidden WebView2 fallback payload: either a combined JSON object
    /// <c>{"balance": {...}, "historyPages": [{...}, ...]}</c> produced by in-page <c>fetch()</c>,
    /// or rendered <c>document.body.innerText</c> from <c>/billing</c>.
    /// </summary>
    public static ProviderSnapshot ParseWebViewPayload(string payload, string source = "webview")
    {
        var trimmed = (payload ?? "").Trim();
        if (HttpBodies.LooksLikeJson(trimmed))
        {
            try
            {
                var root = JsonNav.ParseObject(trimmed);
                var balanceObj = root.Obj("balance");
                if (balanceObj is not null)
                {
                    var balanceRaw = balanceObj.ToJsonString();
                    var pages = new List<string>();
                    if (JsonNav.Field(root, "historyPages").AsArr() is { } pagesArr)
                    {
                        foreach (var page in pagesArr)
                            if (page is not null) pages.Add(page.ToJsonString());
                    }
                    return ParseApi(balanceRaw, pages, source);
                }
            }
            catch { /* fall through to text parser */ }
        }
        return ParseBillingPageText(trimmed, source);
    }

    public static ProviderSnapshot ParseBillingPageText(string text, string source = "html")
    {
        if (text.Contains("Loading balance", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Loading transactions", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Allmodels billing page is still loading");

        var match = BalanceHeadingRegex.Match(text);
        if (!match.Success)
            throw new ArgumentException("Allmodels billing page is missing Credit balance");

        var balanceStr = match.Groups[1].Value;
        if (balanceStr == "00.00")
            throw new ArgumentException("Allmodels billing page is still showing skeleton balance");

        if (!TryParseUsd(balanceStr, out var balanceUsd))
            throw new ArgumentException("Could not parse Allmodels Credit balance");

        var historyIdx = text.IndexOf("Transaction history", StringComparison.OrdinalIgnoreCase);
        var historySection = historyIdx >= 0 ? text[historyIdx..] : "";
        var recentTopupUsd = 0.0;
        var topupMatch = TopupLineAmountRegex.Match(historySection);
        if (topupMatch.Success && TryParseUsd(topupMatch.Groups[1].Value, out var topupAmt) && topupAmt > 0.0)
        {
            recentTopupUsd = topupAmt;
        }
        else
        {
            foreach (Match m in PositiveAmountRegex.Matches(historySection))
            {
                if (TryParseUsd(m.Groups[1].Value, out var amt) && amt > 0.0)
                {
                    recentTopupUsd = amt;
                    break;
                }
            }
        }
        return BuildSnapshot(balanceUsd, recentTopupUsd, source, diagnosticJson: null);
    }

    public static ProviderSnapshot BuildSnapshot(
        double balanceUsd,
        double recentTopupUsd,
        string source = "json",
        string? diagnosticJson = null)
    {
        var safeBalance = double.IsFinite(balanceUsd) ? Math.Max(0.0, balanceUsd) : 0.0;
        var effectiveTopup = double.IsFinite(recentTopupUsd) && recentTopupUsd > 0.0
            ? recentTopupUsd
            : safeBalance > 0.0 ? safeBalance : 0.0;

        double usedUsd;
        double usedPercent;
        double remainingPercent;
        if (effectiveTopup <= 0.0)
        {
            usedUsd = 0.0;
            usedPercent = 100.0;
            remainingPercent = 0.0;
        }
        else
        {
            usedUsd = Math.Max(0.0, effectiveTopup - safeBalance);
            usedPercent = Math.Clamp(usedUsd / effectiveTopup * 100.0, 0.0, 100.0);
            remainingPercent = Percent.RemainingFromUsed(usedPercent) ?? Math.Clamp(100.0 - usedPercent, 0.0, 100.0);
        }

        var title = $"{FormatUsd(usedUsd)} / {FormatUsd(effectiveTopup)}";
        var meter = new UsageMeter(
            Id: AllmodelsMeterIds.Credits,
            Title: title,
            Subtitle: "Credit balance",
            UsedPercent: usedPercent,
            RemainingPercent: remainingPercent,
            BarKind: MeterBarKind.Cap);

        return new ProviderSnapshot(
            Id: ProviderId.Allmodels.Wire(),
            DisplayName: ProviderId.Allmodels.DisplayName(),
            Status: "OK",
            Source: source,
            Meters: new[] { meter },
            DiagnosticJson: diagnosticJson);
    }

    public static string FormatUsd(double dollars)
    {
        var safe = double.IsFinite(dollars) ? Math.Max(0.0, dollars) : 0.0;
        return "$" + safe.ToString("N2", CultureInfo.InvariantCulture);
    }

    private static AllmodelsTxnAmount PickNewer(AllmodelsTxnAmount? current, AllmodelsTxnAmount candidate)
    {
        if (current is null) return candidate;
        return current.CreatedAtMs is { } curAt && candidate.CreatedAtMs is { } candAt && candAt > curAt
            ? candidate
            : current;
    }

    private static bool TryParseUsd(string raw, out double value) =>
        double.TryParse(raw.Replace(",", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
        double.IsFinite(value);
}

public sealed class AllmodelsUsageClient
{
    public const long TopupCacheTtlMs = 30 * 60_000L;
    private const double BalanceIncreaseToleranceUsd = 0.005;

    private sealed record CachedTopup(string CookieKey, double RecentTopupUsd, double LastBalanceUsd, string? FirstHistoryPage, long CachedAtMs);

    private readonly AuthenticatedHttp _http;
    private readonly ICookieStore _cookies;
    private readonly object _cacheGate = new();
    private CachedTopup? _topupCache;

    public AllmodelsUsageClient(AuthenticatedHttp http, ICookieStore cookies)
    {
        _http = http;
        _cookies = cookies;
    }

    public ProviderResult Fetch(long nowMs)
    {
        if (!_cookies.HasSession(ProviderId.Allmodels))
            return new ProviderResult.NeedsSignIn("Sign in to Allmodels to load credit balance.");

        var host = AllmodelsEndpoints.CookieHosts[0];
        var cookieKey = _cookies.GetHeader(host) ?? "";
        var headers = new Dictionary<string, string>
        {
            ["Origin"] = AllmodelsEndpoints.Origin,
            ["Referer"] = AllmodelsEndpoints.BillingPage
        };
        try
        {
            var balanceRes = _http.GetJson(AllmodelsEndpoints.Balance, host, headers);
            var balance = AllmodelsUsageParser.ParseBalance(balanceRes.Body);

            ProviderSnapshot snapshot;
            if (TryGetCachedTopup(cookieKey, balance.BalanceUsd, nowMs, out var cached))
            {
                UpdateCachedBalance(cookieKey, balance.BalanceUsd);
                var diagnostic = UsageDump.AllmodelsPayload(balanceRes.Body, cached.FirstHistoryPage);
                snapshot = AllmodelsUsageParser.BuildSnapshot(balance.BalanceUsd, cached.RecentTopupUsd, source: "json", diagnosticJson: diagnostic);
            }
            else
            {
                var pages = new List<string>();
                var seenCursors = new HashSet<string>(StringComparer.Ordinal);
                string? cursor = null;
                for (var page = 0; page < AllmodelsEndpoints.MaxHistoryPages; page++)
                {
                    var historyRes = _http.GetJson(AllmodelsEndpoints.History(cursor, limit: 25), host, headers);
                    pages.Add(historyRes.Body);
                    var parsed = AllmodelsUsageParser.ParseHistoryPage(historyRes.Body);
                    if (parsed.LatestTopup is not null || string.IsNullOrWhiteSpace(parsed.NextCursor) || !seenCursors.Add(parsed.NextCursor))
                        break;
                    cursor = parsed.NextCursor;
                }
                var recentTopupUsd = AllmodelsUsageParser.ExtractRecentTopupUsd(pages);
                if (recentTopupUsd > 0.0)
                {
                    lock (_cacheGate)
                        _topupCache = new CachedTopup(cookieKey, recentTopupUsd, balance.BalanceUsd, pages.Count > 0 ? pages[0] : null, nowMs);
                }
                snapshot = AllmodelsUsageParser.ParseApi(balanceRes.Body, pages, source: "json");
            }

            return new ProviderResult.Success(
                snapshot,
                new[]
                {
                    FetchAttempt.Of(nowMs, SoftwareSectionId.Allmodels, FetchOutcome.Success,
                        httpStatus: balanceRes.Code, endpoint: AllmodelsEndpoints.Balance, source: "json")
                });
        }
        catch (SessionExpiredException expired)
        {
            lock (_cacheGate) _topupCache = null;
            return new ProviderResult.NeedsSignIn(
                "Allmodels session expired. Sign in again.",
                new[] { FetchErrorClassifier.Attempt(expired, SoftwareSectionId.Allmodels, AllmodelsEndpoints.Balance, nowMs, "json") });
        }
        catch (Exception ex)
        {
            return new ProviderResult.Failure(
                ex.Message ?? "Could not load Allmodels credit balance",
                Attempts: new[] { FetchErrorClassifier.Attempt(ex, SoftwareSectionId.Allmodels, AllmodelsEndpoints.Balance, nowMs, "json") });
        }
    }

    private bool TryGetCachedTopup(string cookieKey, double balanceUsd, long nowMs, out CachedTopup cached)
    {
        lock (_cacheGate)
        {
            if (_topupCache is { } c
                && string.Equals(c.CookieKey, cookieKey, StringComparison.Ordinal)
                && c.RecentTopupUsd > 0.0
                && nowMs >= c.CachedAtMs
                && nowMs - c.CachedAtMs < TopupCacheTtlMs
                && balanceUsd <= c.LastBalanceUsd + BalanceIncreaseToleranceUsd
                && balanceUsd <= c.RecentTopupUsd + BalanceIncreaseToleranceUsd)
            {
                cached = c;
                return true;
            }
        }
        cached = default!;
        return false;
    }

    private void UpdateCachedBalance(string cookieKey, double balanceUsd)
    {
        lock (_cacheGate)
        {
            if (_topupCache is { } c && string.Equals(c.CookieKey, cookieKey, StringComparison.Ordinal))
                _topupCache = c with { LastBalanceUsd = balanceUsd };
        }
    }

    public ProviderSnapshot SnapshotFromWebView(string payload) =>
        AllmodelsUsageParser.ParseWebViewPayload(payload, source: "webview");

    public FetchAttempt WebAttempt(long nowMs) =>
        FetchAttempt.Of(nowMs, SoftwareSectionId.Allmodels, FetchOutcome.Success,
            endpoint: AllmodelsEndpoints.BillingPage, source: "webview");
}
