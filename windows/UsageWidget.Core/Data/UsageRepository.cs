using System.Text.Json;
using System.Text.Json.Serialization;

namespace UsageWidget;

public sealed class UsageRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly ICookieStore _cookies;
    private readonly AuthenticatedHttp _http;
    private readonly CursorUsageClient _cursor;
    private readonly OpenAiUsageClient _openai;
    private readonly ClaudeUsageClient _claude;
    private readonly GeminiUsageClient _gemini;
    private readonly GeminiWebUsageClient _geminiWeb;
    private readonly AllmodelsUsageClient _allmodels;
    private readonly IHtmlExtractor _html;
    private readonly AppSettings? _settings;
    private readonly UsageHistoryFile? _history;
    private readonly object _gate = new();
    private UsageSnapshot _snapshot;
    private bool _refreshing;

    public UsageRepository(ICookieStore cookies, IHtmlExtractor? html = null, AuthenticatedHttp? http = null, AppSettings? settings = null, UsageHistoryFile? history = null)
    {
        _cookies = cookies;
        _settings = settings;
        _history = history;
        _http = http ?? new AuthenticatedHttp(cookies);
        _cursor = new CursorUsageClient(_http, cookies);
        _openai = new OpenAiUsageClient(_http, cookies);
        _claude = new ClaudeUsageClient(_http, cookies);
        _gemini = new GeminiUsageClient(cookies);
        _geminiWeb = new GeminiWebUsageClient(_http, cookies);
        _allmodels = new AllmodelsUsageClient(_http, cookies);
        _html = html ?? new NullHtmlExtractor();
        _snapshot = SanitizeSignedOut(LoadCached() ?? UsageSnapshot.Empty(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        if (_history is { IsEmpty: true })
        {
            try
            {
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var seed = UsageHistory.ExtractSamples(null, _snapshot, now);
                if (seed.Count > 0) _history.Record(seed, now);
            }
            catch { /* history seeding is best-effort */ }
        }
    }

    public event Action<UsageSnapshot>? SnapshotChanged;
    public event Action<bool>? RefreshingChanged;
    public event Action<UsageSnapshot, UsageSnapshot, long>? Refreshed;

    public UsageSnapshot Snapshot { get { lock (_gate) return _snapshot; } }
    public bool Refreshing { get { lock (_gate) return _refreshing; } }
    public bool HasSession(ProviderId provider) => _cookies.HasSession(provider);
    public bool HasActiveSession(ProviderId provider) => provider == ProviderId.Gemini
        ? !_gemini.IsDisabled && (_cookies.HasSession(ProviderId.Gemini) || _gemini.HasCredentials())
        : _cookies.HasSession(provider);
    public ICookieStore Cookies => _cookies;

    public void ConnectGemini() => _cookies.SaveCookies(GeminiOAuth.StorageKey, "disabled=0");

    /// <summary>Fetches every provider, or only <paramref name="only"/>; the others keep their last data.</summary>
    public UsageSnapshot Refresh(bool allowHtmlFallback = true, IReadOnlyCollection<ProviderId>? only = null)
    {
        lock (_gate)
        {
            _refreshing = true;
        }
        RefreshingChanged?.Invoke(true);
        UsageSnapshot latest;
        UsageSnapshot previous;
        long now;
        try
        {
            previous = SanitizeSignedOut(Snapshot);
            now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            bool Wanted(ProviderId p)
            {
                if (_settings is not null && WidgetBars.IsProviderHidden(p, _settings.HiddenWidgetBars, _settings.ShowCursorOnDemand, _settings.ShowGrokOnDemand))
                    return false;
                if (!HasActiveSession(p)) return false;
                return only is null || only.Contains(p);
            }
            var wantedProviders = new[] { ProviderId.Cursor, ProviderId.OpenAi, ProviderId.Gemini, ProviderId.Claude, ProviderId.GeminiWeb, ProviderId.Allmodels }
                .Where(Wanted)
                .ToList();
            var fetchedResults = wantedProviders.Count <= 1
                ? wantedProviders.Select(p => (Provider: p, Result: p == ProviderId.Gemini ? _gemini.Fetch(now) : FetchProvider(p, allowHtmlFallback, now))).ToArray()
                : Task.WhenAll(wantedProviders.Select(p => Task.Run(() =>
                    (Provider: p, Result: p == ProviderId.Gemini ? _gemini.Fetch(now) : FetchProvider(p, allowHtmlFallback, now)))))
                    .GetAwaiter().GetResult();
            var rounds = new List<SnapshotMerger.ProviderRound>();
            var expiredProviders = new List<ProviderId>();
            foreach (var (p, fetched) in fetchedResults)
            {
                if (fetched is ProviderResult.NeedsSignIn)
                {
                    _cookies.Clear(p);
                    expiredProviders.Add(p);
                }
                else
                {
                    var signedIn = p == ProviderId.Gemini || _cookies.HasSession(p);
                    rounds.Add(new SnapshotMerger.ProviderRound(p, fetched, signedIn));
                }
            }
            // Same merge order as before: Cursor, OpenAI, Claude, Gemini, Gemini Web, Allmodels.
            var order = new[] { ProviderId.Cursor, ProviderId.OpenAi, ProviderId.Claude, ProviderId.Gemini, ProviderId.GeminiWeb, ProviderId.Allmodels };
            var combined = rounds.Count > 0
                ? SnapshotMerger.Merge(previous, rounds.OrderBy(r => Array.IndexOf(order, r.Provider)).ToList(), now)
                : previous;
            foreach (var p in expiredProviders)
                combined = SnapshotMerger.ClearForSignOut(combined, p);
            Persist(combined);
            if (_history is not null)
            {
                try
                {
                    var samples = UsageHistory.ExtractSamples(previous, combined, now);
                    if (samples.Count > 0) _history.Record(samples, now);
                }
                catch { /* history is best-effort */ }
            }
            try { _settings?.RecordPaceSamples(previous, combined, now); }
            catch { /* learning is best-effort */ }
            lock (_gate) _snapshot = combined;
            SnapshotChanged?.Invoke(combined);
            Refreshed?.Invoke(previous, combined, now);
            latest = combined;
        }
        finally
        {
            lock (_gate) _refreshing = false;
            RefreshingChanged?.Invoke(false);
        }
        return latest;
    }

    public Task<UsageSnapshot> RefreshAsync(bool allowHtmlFallback = true, IReadOnlyCollection<ProviderId>? only = null) =>
        Task.Run(() => Refresh(allowHtmlFallback, only));

    public void SignOut(ProviderId provider)
    {
        _cookies.Clear(provider);
        var updated = SnapshotMerger.ClearForSignOut(Snapshot, provider);
        Persist(updated);
        lock (_gate) _snapshot = updated;
        SnapshotChanged?.Invoke(updated);
    }

    private UsageSnapshot SanitizeSignedOut(UsageSnapshot snapshot)
    {
        var current = snapshot;
        foreach (var p in new[] { ProviderId.Cursor, ProviderId.OpenAi, ProviderId.Claude, ProviderId.Gemini, ProviderId.GeminiWeb, ProviderId.Allmodels })
        {
            if (HasActiveSession(p)) continue;
            var sections = SnapshotMerger.SectionsOf(p);
            var needsClear = current.Provider(p)?.ProviderStatus != ProviderStatus.Unsigned ||
                sections.Any(s =>
                {
                    var h = current.Health(s);
                    return h.SignedIn || h.HasLastGood || h.OutcomeEnum.IsFailure();
                });
            if (needsClear)
                current = SnapshotMerger.ClearForSignOut(current, p);
        }
        return current;
    }

    public bool ImportCookies(ProviderId provider, string raw)
    {
        var ok = _cookies.ImportRawCookies(provider, raw);
        return ok;
    }

    private ProviderResult FetchProvider(ProviderId provider, bool allowHtmlFallback, long now)
    {
        var fetchCursorPlan = _settings is null || !WidgetBars.IsSectionHidden(SoftwareSectionId.Cursor, _settings.HiddenWidgetBars, _settings.ShowCursorOnDemand, _settings.ShowGrokOnDemand);
        var fetchCursorGrok = _settings is null || !WidgetBars.IsSectionHidden(SoftwareSectionId.GrokBot, _settings.HiddenWidgetBars, _settings.ShowCursorOnDemand, _settings.ShowGrokOnDemand);
        var result = provider switch
        {
            ProviderId.Cursor => _cursor.Fetch(now, fetchPlan: fetchCursorPlan, fetchGrok: fetchCursorGrok),
            ProviderId.Claude => _claude.Fetch(now),
            ProviderId.GeminiWeb => _geminiWeb.Fetch(now),
            ProviderId.Allmodels => _allmodels.Fetch(now),
            _ => _openai.Fetch(now)
        };
        if (provider == ProviderId.Cursor && result is ProviderResult.NeedsSignIn && _cookies.HasSession(ProviderId.Cursor))
        {
            // Cursor's xAI/SpaceXSI SSO stops at /oauth2/consent with a "Sign in" button when
            // WorkosCursorSessionToken expires even though the SSO cookie is still live.
            // Renew silently in a hidden WebView before clearing the session.
            bool renewed;
            try { renewed = _html.RenewCursorSessionAsync().GetAwaiter().GetResult(); }
            catch { renewed = false; }
            if (renewed && _cookies.HasSession(ProviderId.Cursor))
                result = _cursor.Fetch(now, fetchPlan: fetchCursorPlan, fetchGrok: fetchCursorGrok);
        }
        if (result is ProviderResult.Success or ProviderResult.NeedsSignIn) return result;
        if (result is ProviderResult.Failure failure && allowHtmlFallback && _cookies.HasSession(provider))
        {
            try
            {
                var text = _html.ExtractPageTextAsync(provider).GetAwaiter().GetResult();
                if (provider == ProviderId.Claude)
                {
                    if (ClaudeUsageClient.IsAuthErrorBody(text))
                        return new ProviderResult.NeedsSignIn("Claude session expired. Sign in again.",
                            failure.AttemptList.Append(FetchAttempt.Of(now, SoftwareSectionId.Claude, FetchOutcome.AuthExpired,
                                message: "claude.ai rejected the session", endpoint: ClaudeEndpoints.UsagePage, source: "webview")).ToList());
                    var claudeSnap = _claude.SnapshotFromWebJson(text, now);
                    return new ProviderResult.Success(claudeSnap, failure.AttemptList.Append(_claude.WebAttempt(now)).ToList());
                }
                if (provider == ProviderId.GeminiWeb)
                {
                    if (text == GeminiWebUsageClient.SignedOutSentinel)
                        return new ProviderResult.NeedsSignIn("Gemini Web session expired. Sign in again.",
                            failure.AttemptList.Append(FetchAttempt.Of(now, SoftwareSectionId.GeminiWeb, FetchOutcome.AuthExpired,
                                message: "gemini.google.com requires sign-in", endpoint: GeminiWebEndpoints.UsagePage, source: "webview")).ToList());
                    var geminiWebSnap = _geminiWeb.SnapshotFromWebPreload(text, now);
                    return new ProviderResult.Success(geminiWebSnap, failure.AttemptList.Append(_geminiWeb.WebAttempt(now)).ToList());
                }
                if (provider == ProviderId.Allmodels)
                {
                    if (text == AllmodelsEndpoints.SignedOutSentinel)
                        return new ProviderResult.NeedsSignIn("Allmodels session expired. Sign in again.",
                            failure.AttemptList.Append(FetchAttempt.Of(now, SoftwareSectionId.Allmodels, FetchOutcome.AuthExpired,
                                message: "dash.allmodels.io requires sign-in", endpoint: AllmodelsEndpoints.BillingPage, source: "webview")).ToList());
                    var allmodelsSnap = _allmodels.SnapshotFromWebView(text);
                    return new ProviderResult.Success(allmodelsSnap, failure.AttemptList.Append(_allmodels.WebAttempt(now)).ToList());
                }
                if (provider == ProviderId.Cursor)
                {
                    var snapshot = _cursor.SnapshotFromHtml(text, now);
                    return new ProviderResult.Success(snapshot, failure.AttemptList.Concat(_cursor.HtmlAttempts(now, snapshot)).ToList());
                }
                var openaiSnap = _openai.SnapshotFromHtml(text, now);
                return new ProviderResult.Success(openaiSnap, failure.AttemptList.Append(_openai.HtmlAttempt(now)).ToList());
            }
            catch (Exception htmlError)
            {
                var htmlAttempts = HtmlFallbackAttempts(provider, htmlError, now);
                return new ProviderResult.Failure(failure.Message, "html", failure.AttemptList.Concat(htmlAttempts).ToList(), failure.Snapshot);
            }
        }
        return result;
    }

    private static IReadOnlyList<FetchAttempt> HtmlFallbackAttempts(ProviderId provider, Exception error, long now) =>
        provider == ProviderId.Claude
            ? new[] { FetchErrorClassifier.Attempt(error, SoftwareSectionId.Claude, ClaudeEndpoints.UsagePage, now, "webview") }
        : provider == ProviderId.GeminiWeb
            ? new[] { FetchErrorClassifier.Attempt(error, SoftwareSectionId.GeminiWeb, GeminiWebEndpoints.UsagePage, now, "webview") }
        : provider == ProviderId.Allmodels
            ? new[] { FetchErrorClassifier.Attempt(error, SoftwareSectionId.Allmodels, AllmodelsEndpoints.BillingPage, now, "webview") }
        : provider == ProviderId.Cursor
            ? new[]
            {
                FetchErrorClassifier.Attempt(error, SoftwareSectionId.Cursor, CursorEndpoints.SpendingPage, now, "html"),
                FetchErrorClassifier.Attempt(error, SoftwareSectionId.GrokBot, CursorEndpoints.SpendingPage, now, "html")
            }
            : new[]
            {
                FetchErrorClassifier.Attempt(error, SoftwareSectionId.Codex, OpenAiEndpoints.UsagePage, now, "html")
            };

    private void Persist(UsageSnapshot snapshot)
    {
        try { _cookies.SaveSnapshotJson(JsonSerializer.Serialize(snapshot, JsonOptions)); }
        catch { /* ignore */ }
    }

    private UsageSnapshot? LoadCached()
    {
        var raw = _cookies.SnapshotJson();
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try { return JsonSerializer.Deserialize<UsageSnapshot>(raw, JsonOptions); }
        catch { return null; }
    }
}
