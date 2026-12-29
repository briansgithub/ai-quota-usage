using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Toolkit.Uwp.Notifications;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using UsageWidget;

namespace UsageWidget.App;

internal static class Paths
{
    public static string DataDir
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UsageWidget");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string CookiesPath => Path.Combine(DataDir, "cookies.bin");
    public static string SnapshotPath => Path.Combine(DataDir, "snapshot.json");
    public static string SettingsPath => Path.Combine(DataDir, "settings.json");
    public static string UsageHistoryPath => Path.Combine(DataDir, "usage_history.jsonl");
    public static string LogPath => Path.Combine(DataDir, "log.txt");
    public static string WebViewUserData => Path.Combine(DataDir, "webview");
    public static string TestNotificationFlag => Path.Combine(DataDir, "test-notification.flag");
}

internal static class WidgetLog
{
    private static readonly object Gate = new();
    public static bool Enabled { get; private set; }

    public static void Configure(bool settingsFlag)
    {
        var env = Environment.GetEnvironmentVariable("USAGEWIDGET_DEBUG");
        Enabled = settingsFlag || string.Equals(env, "1", StringComparison.OrdinalIgnoreCase)
                  || string.Equals(env, "true", StringComparison.OrdinalIgnoreCase);
    }

    public static void Write(string message)
    {
        if (!Enabled) return;
        try
        {
            var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}";
            lock (Gate) File.AppendAllText(Paths.LogPath, line);
        }
        catch { /* logging must never break the UI */ }
    }
}

internal sealed class DpapiCookieStore : ICookieStore
{
    private readonly MemoryCookieStore _memory = new();
    private readonly object _gate = new();

    public DpapiCookieStore()
    {
        Load();
    }

    public string? GetHeader(string host) { lock (_gate) return _memory.GetHeader(host); }
    public bool HasSession(ProviderId provider) { lock (_gate) return _memory.HasSession(provider); }

    public void SaveCookies(string host, string cookieHeader)
    {
        lock (_gate)
        {
            _memory.SaveCookies(host, cookieHeader);
            Persist();
        }
    }

    public void ApplySetCookieHeaders(string host, IEnumerable<string> setCookieHeaders)
    {
        lock (_gate)
        {
            _memory.ApplySetCookieHeaders(host, setCookieHeaders);
            Persist();
        }
    }

    public void Clear(ProviderId provider)
    {
        lock (_gate)
        {
            _memory.Clear(provider);
            Persist();
        }
    }

    public bool ImportRawCookies(ProviderId provider, string raw)
    {
        lock (_gate)
        {
            var ok = _memory.ImportRawCookies(provider, raw);
            Persist();
            return ok;
        }
    }

    public string? SnapshotJson()
    {
        try { return File.Exists(Paths.SnapshotPath) ? File.ReadAllText(Paths.SnapshotPath) : null; }
        catch { return null; }
    }

    public void SaveSnapshotJson(string json)
    {
        File.WriteAllText(Paths.SnapshotPath, json);
    }

    public Dictionary<string, string> DumpCookies()
    {
        lock (_gate)
        {
            var dump = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var host in CursorEndpoints.CookieHosts.Concat(OpenAiEndpoints.CookieHosts).Concat(ClaudeEndpoints.CookieHosts).Concat(GeminiWebEndpoints.CookieHosts).Concat(AllmodelsEndpoints.CookieHosts).Append(GeminiOAuth.StorageKey))
            {
                var header = _memory.GetHeader(host);
                if (!string.IsNullOrWhiteSpace(header))
                    dump[host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host] = header!;
            }
            return dump;
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(Paths.CookiesPath)) return;
            var protectedBytes = File.ReadAllBytes(Paths.CookiesPath);
            var json = Encoding.UTF8.GetString(ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser));
            var map = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new();
            foreach (var kv in map)
                _memory.SaveCookies(kv.Key, kv.Value);
        }
        catch { /* first run or corrupted */ }
    }

    private void Persist()
    {
        var dump = DumpCookies();
        var json = JsonSerializer.Serialize(dump);
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(json), null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(Paths.CookiesPath, bytes);
    }
}

internal static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "UsageWidget";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
        return key?.GetValue(ValueName) is string;
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            var exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
            if (!string.IsNullOrWhiteSpace(exe))
                key.SetValue(ValueName, $"\"{exe}\"");
        }
        else
        {
            key.DeleteValue(ValueName, false);
        }
    }
}

internal static class ToastService
{
    private const string AlertGroup = "alerts";
    private static volatile bool _stopped;

    public static void Stop()
    {
        _stopped = true;
        try { ToastNotificationManagerCompat.History.Clear(); }
        catch { /* unpackaged toast history may be unavailable */ }
    }

    /// <summary>
    /// Tags the toast with the alert's notification id (as Android does), so a newer alert in
    /// the same slot, such as a fresher 5-hour quota figure, replaces the older toast.
    /// </summary>
    public static void Show(AlertToPost alert) =>
        Show(alert.Title, alert.Body, alert.Section, alert.NotificationId.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Removes the toast in an alert slot from Action Center, e.g. once its 5-hour window resets.</summary>
    public static void Remove(int notificationId)
    {
        try { ToastNotificationManagerCompat.History.Remove(notificationId.ToString(System.Globalization.CultureInfo.InvariantCulture), AlertGroup); }
        catch { /* unpackaged toast history may be unavailable */ }
    }

    /// <summary>Shows a toast; with a <paramref name="section"/> it carries that service's logo.</summary>
    public static void Show(string title, string body, SoftwareSectionId? section = null, string? tag = null)
    {
        if (_stopped) return;
        try
        {
            var builder = new ToastContentBuilder()
                .AddText(title)
                .AddText(body);
            if (section is { } s && ToastIcons.PathFor(s) is { } logo)
                builder.AddAppLogoOverride(new Uri(logo), ToastGenericAppLogoCrop.Circle);
            if (tag is null)
                builder.Show();
            else
            {
                if (int.TryParse(tag, out var notificationId))
                    NotificationDismissSync.RecordPosted(notificationId);
                builder.Show(toast =>
                {
                    toast.Tag = tag;
                    toast.Group = AlertGroup;
                    toast.Dismissed += (_, args) =>
                    {
                        if (args.Reason == Windows.UI.Notifications.ToastDismissalReason.UserCanceled &&
                            int.TryParse(tag, out var dismissedId))
                            NotificationDismissSync.ReportDismissed(dismissedId);
                    };
                });
            }
        }
        catch
        {
            // Unpackaged toast COM can fail until a Start Menu shortcut exists.
        }
    }
}

internal sealed class WebViewHtmlExtractor : IHtmlExtractor
{
    private readonly Dispatcher _dispatcher;
    private readonly ICookieStore? _cookies;
    private readonly SemaphoreSlim _webViewGate = new(1, 1);

    public WebViewHtmlExtractor(Dispatcher dispatcher, ICookieStore? cookies = null)
    {
        _dispatcher = dispatcher;
        _cookies = cookies;
    }

    public async Task<string> ExtractPageTextAsync(ProviderId provider, CancellationToken cancellationToken = default)
    {
        await _webViewGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (provider == ProviderId.Claude)
                return await _dispatcher.InvokeAsync(() => ReadClaudeUsageJsonOnUi(cancellationToken)).Task.Unwrap().ConfigureAwait(false);
            if (provider == ProviderId.GeminiWeb)
                return await _dispatcher.InvokeAsync(() => ReadGeminiWebUsageOnUi(_cookies, cancellationToken)).Task.Unwrap().ConfigureAwait(false);
            if (provider == ProviderId.Allmodels)
                return await _dispatcher.InvokeAsync(() => ReadAllmodelsBillingOnUi(_cookies, cancellationToken)).Task.Unwrap().ConfigureAwait(false);
            if (provider == ProviderId.Cursor)
                return await _dispatcher.InvokeAsync(() => ExtractCursorPageOnUi(_cookies, cancellationToken)).Task.Unwrap().ConfigureAwait(false);
            return await _dispatcher.InvokeAsync(() => ExtractOnUi(OpenAiEndpoints.UsagePage, cancellationToken)).Task.Unwrap().ConfigureAwait(false);
        }
        finally
        {
            _webViewGate.Release();
        }
    }

    public async Task<bool> RenewCursorSessionAsync(CancellationToken cancellationToken = default)
    {
        await _webViewGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await _dispatcher.InvokeAsync(() => RenewCursorSessionOnUi(_cookies, cancellationToken)).Task.Unwrap().ConfigureAwait(false);
        }
        finally
        {
            _webViewGate.Release();
        }
    }

    private static async Task<bool> RenewCursorSessionOnUi(ICookieStore? cookies, CancellationToken cancellationToken)
    {
        var window = new Window
        {
            Width = 1,
            Height = 1,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            Opacity = 0,
            ShowActivated = false,
            Title = "Usage Widget extract"
        };
        var web = new WebView2();
        window.Content = web;
        window.Show();
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: Paths.WebViewUserData);
            await web.EnsureCoreWebView2Async(env);
            await WebViewCookieBridge.ClearSessionCookiesAsync(web, ProviderId.Cursor);
            web.CoreWebView2.Navigate(CursorEndpoints.LoginPage);
            var deadline = DateTime.UtcNow.AddSeconds(25);
            var loginPolls = 0;
            var consentClicks = 0;
            var lastConsentClick = DateTime.MinValue;
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(500, cancellationToken);
                var currentUrl = web.CoreWebView2.Source ?? "";
                if (CursorEndpoints.IsDashboardUrl(currentUrl) && await WebViewCookieBridge.WebViewHasSessionAsync(web, ProviderId.Cursor))
                {
                    if (cookies is not null)
                        await WebViewCookieBridge.CaptureAsync(web, cookies, ProviderId.Cursor);
                    return cookies is null || cookies.HasSession(ProviderId.Cursor);
                }
                if (CursorEndpoints.IsConsentUrl(currentUrl))
                {
                    loginPolls = 0;
                    if (consentClicks < 4 && (DateTime.UtcNow - lastConsentClick).TotalMilliseconds >= 2500)
                    {
                        try
                        {
                            var raw = await web.ExecuteScriptAsync(CursorEndpoints.ConsentSignInClickJs);
                            if (UnquoteJsString(raw) == "clicked")
                            {
                                lastConsentClick = DateTime.UtcNow;
                                consentClicks++;
                            }
                        }
                        catch { /* page still hydrating */ }
                    }
                    continue;
                }
                if (CursorEndpoints.IsInteractiveLoginUrl(currentUrl))
                {
                    loginPolls++;
                    if (loginPolls >= 2) return false;
                }
                else
                {
                    loginPolls = 0;
                }
            }
            return false;
        }
        catch { return false; }
        finally
        {
            window.Close();
        }
    }

    private static async Task<string> ExtractCursorPageOnUi(ICookieStore? cookies, CancellationToken cancellationToken)
    {
        var window = new Window
        {
            Width = 1,
            Height = 1,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            Opacity = 0,
            ShowActivated = false,
            Title = "Usage Widget extract"
        };
        var web = new WebView2();
        window.Content = web;
        window.Show();
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: Paths.WebViewUserData);
            await web.EnsureCoreWebView2Async(env);
            web.CoreWebView2.Navigate(CursorEndpoints.SpendingPage);
            var deadline = DateTime.UtcNow.AddSeconds(25);
            var loginPolls = 0;
            var dashboardPolls = 0;
            var consentClicks = 0;
            var lastConsentClick = DateTime.MinValue;
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(500, cancellationToken);
                var currentUrl = web.CoreWebView2.Source ?? "";
                if (CursorEndpoints.IsConsentUrl(currentUrl))
                {
                    loginPolls = 0;
                    dashboardPolls = 0;
                    if (consentClicks < 4 && (DateTime.UtcNow - lastConsentClick).TotalMilliseconds >= 2500)
                    {
                        try
                        {
                            var raw = await web.ExecuteScriptAsync(CursorEndpoints.ConsentSignInClickJs);
                            if (UnquoteJsString(raw) == "clicked")
                            {
                                lastConsentClick = DateTime.UtcNow;
                                consentClicks++;
                            }
                        }
                        catch { /* page still hydrating */ }
                    }
                    continue;
                }
                if (CursorEndpoints.IsInteractiveLoginUrl(currentUrl))
                {
                    loginPolls++;
                    if (loginPolls >= 2)
                        throw new SessionExpiredException(401, currentUrl);
                    continue;
                }
                loginPolls = 0;
                if (CursorEndpoints.IsDashboardUrl(currentUrl))
                {
                    dashboardPolls++;
                    if (cookies is not null && await WebViewCookieBridge.WebViewHasSessionAsync(web, ProviderId.Cursor))
                        await WebViewCookieBridge.CaptureAsync(web, cookies, ProviderId.Cursor);
                    try
                    {
                        var raw = await web.ExecuteScriptAsync("document.body ? document.body.innerText : ''");
                        var text = UnquoteJsString(raw);
                        if (text.Contains("% used", StringComparison.OrdinalIgnoreCase) || dashboardPolls >= 8)
                            return text;
                    }
                    catch { /* page still loading */ }
                }
            }
            throw new TimeoutException("Timed out reading Cursor usage page");
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task<string> ExtractOnUi(string url, CancellationToken cancellationToken)
    {
        var window = new Window
        {
            Width = 1,
            Height = 1,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            Opacity = 0,
            ShowActivated = false,
            Title = "Usage Widget extract"
        };
        var web = new WebView2();
        window.Content = web;
        window.Show();
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: Paths.WebViewUserData);
            await web.EnsureCoreWebView2Async(env);
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            web.NavigationCompleted += async (_, args) =>
            {
                if (!args.IsSuccess) return;
                try
                {
                    await Task.Delay(1200, cancellationToken);
                    var raw = await web.ExecuteScriptAsync("document.body ? document.body.innerText : ''");
                    tcs.TrySetResult(UnquoteJsString(raw));
                }
                catch (Exception ex) { tcs.TrySetException(ex); }
            };
            web.CoreWebView2.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            web.CoreWebView2.WebResourceRequested += (_, e) =>
            {
                e.Request.Headers.SetHeader("Cache-Control", "no-cache, no-store");
                e.Request.Headers.SetHeader("Pragma", "no-cache");
            };
            web.CoreWebView2.Navigate(url);
            using var reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            var completed = await Task.WhenAny(tcs.Task, Task.Delay(25_000, cancellationToken));
            if (completed != tcs.Task)
                throw new TimeoutException("Timed out reading usage page");
            return await tcs.Task;
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// claude.ai's JSON API sits behind Cloudflare, which can challenge plain HTTP clients.
    /// The signed-in WebView2 profile is a real browser, so read the same JSON documents
    /// there: organizations first (for the org uuid), then that org's usage.
    /// </summary>
    private static async Task<string> ReadClaudeUsageJsonOnUi(CancellationToken cancellationToken)
    {
        var window = new Window
        {
            Width = 1,
            Height = 1,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            Opacity = 0,
            ShowActivated = false,
            Title = "Usage Widget extract"
        };
        var web = new WebView2();
        window.Content = web;
        window.Show();
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: Paths.WebViewUserData);
            await web.EnsureCoreWebView2Async(env);
            string? lastActive = null;
            try
            {
                var cookies = await web.CoreWebView2.CookieManager.GetCookiesAsync(ClaudeEndpoints.Origin);
                lastActive = cookies.FirstOrDefault(c => c.Name == ClaudeEndpoints.LastActiveOrgCookie)?.Value?.Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(lastActive)) lastActive = Uri.UnescapeDataString(lastActive);
            }
            catch { /* optional */ }
            if (!string.IsNullOrWhiteSpace(lastActive))
            {
                try
                {
                    var direct = await ReadJsonDocumentAsync(web, ClaudeEndpoints.Usage(lastActive), cancellationToken);
                    if (ClaudeUsageClient.IsAuthErrorBody(direct)) return direct;
                    if (direct.Contains("five_hour", StringComparison.OrdinalIgnoreCase) || direct.Contains("seven_day", StringComparison.OrdinalIgnoreCase))
                        return direct;
                }
                catch { /* fall back to /api/organizations */ }
            }
            var orgs = await ReadJsonDocumentAsync(web, ClaudeEndpoints.Organizations, cancellationToken);
            if (ClaudeUsageClient.IsAuthErrorBody(orgs)) return orgs;
            var orgId = ClaudeUsageParser.ParseOrgId(orgs, lastActive);
            return await ReadJsonDocumentAsync(web, ClaudeEndpoints.Usage(orgId), cancellationToken);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// Navigates to a JSON URL and polls the body text until it is JSON (a Cloudflare
    /// interstitial reloads itself into the real document) or the timeout passes.
    /// </summary>
    private static async Task<string> ReadJsonDocumentAsync(WebView2 web, string url, CancellationToken cancellationToken)
    {
        web.CoreWebView2.Navigate(url);
        var deadline = DateTime.UtcNow.AddSeconds(20);
        var last = "";
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(500, cancellationToken);
            try
            {
                var raw = await web.ExecuteScriptAsync("document.body ? document.body.innerText : ''");
                last = UnquoteJsString(raw);
            }
            catch { continue; }
            if (HttpBodies.LooksLikeJson(last)) return last.Trim();
        }
        if (string.IsNullOrWhiteSpace(last))
            throw new TimeoutException("Timed out reading claude.ai usage");
        throw new ProviderHttpException(0, "claude.ai did not return JSON in the browser", url);
    }

    private const string GeminiWebExtractJs =
        "(function(){try{" +
        "var scripts=document.querySelectorAll('script[data-bg3-relay-preload]');" +
        "var out='';" +
        "for(var i=0;i<scripts.length;i++){" +
        "try{var o=JSON.parse(scripts[i].textContent||'');var ev=o.events||[];" +
        "for(var j=0;j<ev.length;j++){if(ev[j].id==='usage:0'&&ev[j].kind==='chunk'&&ev[j].chunk){out+=ev[j].chunk;}}}catch(e){}" +
        "}" +
        "if(out){out=out.trim();if(out[0]==='['&&out[out.length-1]!==']')out+=']';return out;}" +
        "var t=(document.body&&document.body.innerText||'').trim();" +
        "if(/Current\\s+usage/i.test(t)&&/%\\s*used/i.test(t))return t;" +
        "return '';" +
        "}catch(e){return '';}})()";

    private static async Task<string> ReadGeminiWebUsageOnUi(ICookieStore? cookies, CancellationToken cancellationToken)
    {
        var window = new Window
        {
            Width = 1,
            Height = 1,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            Opacity = 0,
            ShowActivated = false,
            Title = "Usage Widget extract"
        };
        var web = new WebView2();
        window.Content = web;
        window.Show();
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: Paths.WebViewUserData);
            await web.EnsureCoreWebView2Async(env);
            try { web.CoreWebView2.Profile.PreferredTrackingPreventionLevel = CoreWebView2TrackingPreventionLevel.None; }
            catch { /* older WebView2 runtime */ }
            web.CoreWebView2.Navigate(GeminiWebEndpoints.UsagePage);
            var deadline = DateTime.UtcNow.AddSeconds(25);
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(500, cancellationToken);
                var currentUrl = web.CoreWebView2.Source ?? "";
                if (HttpBodies.LooksLikeLoginUrl(currentUrl))
                    return GeminiWebUsageClient.SignedOutSentinel;
                try
                {
                    var raw = await web.ExecuteScriptAsync(GeminiWebExtractJs);
                    var value = UnquoteJsString(raw).Trim();
                    if (value.Length > 0)
                    {
                        if (cookies is not null)
                            await WebViewCookieBridge.CaptureAsync(web, cookies, ProviderId.GeminiWeb);
                        return value;
                    }
                }
                catch { /* page still loading */ }
            }
            throw new TimeoutException("Timed out reading gemini.google.com/usage");
        }
        finally
        {
            window.Close();
        }
    }

    private const string AllmodelsExtractJs =
        "(function(){try{" +
        "if(window.__uwAmResult)return window.__uwAmResult;" +
        "if(!window.__uwAmStarted){window.__uwAmStarted=true;" +
        "(async function(){try{" +
        "var bRes=await fetch('/api/me/balance',{credentials:'include',cache:'no-store'});" +
        "if(bRes.status===401||bRes.status===403){window.__uwAmResult='" + AllmodelsEndpoints.SignedOutSentinel + "';return;}" +
        "if(!bRes.ok)throw new Error('balance '+bRes.status);" +
        "var b=await bRes.json();" +
        "var pages=[];var seen={};var cur=null;" +
        "for(var p=0;p<20;p++){" +
        "var u='/api/me/billing/history?limit=100'+(cur?'&cursor='+encodeURIComponent(cur):'');" +
        "var hRes=await fetch(u,{credentials:'include',cache:'no-store'});" +
        "if(hRes.status===401||hRes.status===403){window.__uwAmResult='" + AllmodelsEndpoints.SignedOutSentinel + "';return;}" +
        "if(!hRes.ok)throw new Error('history '+hRes.status);" +
        "var h=await hRes.json();pages.push(h);" +
        "var nxt=h&&(h.nextCursor||h.next_cursor);" +
        "if(!nxt||seen[nxt])break;seen[nxt]=true;cur=nxt;" +
        "}" +
        "window.__uwAmResult=JSON.stringify({balance:b,historyPages:pages});" +
        "}catch(e){window.__uwAmFetchErr=true;}})();}" +
        "if(window.__uwAmFetchErr){" +
        "var t=(document.body&&document.body.innerText||'').trim();" +
        "if(/Credit\\s+balance/i.test(t)&&!/Loading\\s+balance/i.test(t)&&!/Loading\\s+transactions/i.test(t)&&!/Credit\\s+balance\\s+\\$00\\.00/i.test(t))return t;" +
        "}" +
        "return '';" +
        "}catch(e){return '';}})()";

    private static async Task<string> ReadAllmodelsBillingOnUi(ICookieStore? cookies, CancellationToken cancellationToken)
    {
        var window = new Window
        {
            Width = 1,
            Height = 1,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            Opacity = 0,
            ShowActivated = false,
            Title = "Usage Widget extract"
        };
        var web = new WebView2();
        window.Content = web;
        window.Show();
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: Paths.WebViewUserData);
            await web.EnsureCoreWebView2Async(env);
            web.CoreWebView2.Navigate(AllmodelsEndpoints.BillingPage);
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(500, cancellationToken);
                var currentUrl = web.CoreWebView2.Source ?? "";
                if (AllmodelsEndpoints.IsAuthRoute(currentUrl))
                    return AllmodelsEndpoints.SignedOutSentinel;
                try
                {
                    var raw = await web.ExecuteScriptAsync(AllmodelsExtractJs);
                    var value = UnquoteJsString(raw).Trim();
                    if (value.Length > 0)
                    {
                        if (cookies is not null && value != AllmodelsEndpoints.SignedOutSentinel)
                            await WebViewCookieBridge.CaptureAsync(web, cookies, ProviderId.Allmodels);
                        return value;
                    }
                }
                catch { /* page still loading */ }
            }
            throw new TimeoutException("Timed out reading dash.allmodels.io/billing");
        }
        finally
        {
            window.Close();
        }
    }

    internal static string UnquoteJsString(string raw)
    {
        if (string.IsNullOrEmpty(raw) || raw == "null") return "";
        try { return JsonSerializer.Deserialize<string>(raw) ?? raw.Trim('"'); }
        catch { return raw.Trim('"'); }
    }
}

internal static class WebViewCookieBridge
{
    public static bool IsSessionCookie(ProviderId provider, string name) => provider switch
    {
        ProviderId.Cursor => name.Equals(CursorEndpoints.SessionCookie, StringComparison.OrdinalIgnoreCase),
        ProviderId.Claude => name.Equals(ClaudeEndpoints.SessionCookie, StringComparison.OrdinalIgnoreCase),
        ProviderId.GeminiWeb => GeminiWebEndpoints.SessionCookieNames.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)),
        ProviderId.Allmodels => AllmodelsEndpoints.IsSessionCookieName(name),
        _ => name.StartsWith(OpenAiEndpoints.SessionCookiePrefix, StringComparison.OrdinalIgnoreCase)
    };

    public static async Task CaptureAsync(WebView2 web, ICookieStore store, ProviderId provider)
    {
        if (web.CoreWebView2 is null) return;
        foreach (var host in CookieUtil.HostsFor(provider))
        {
            var cookies = await web.CoreWebView2.CookieManager.GetCookiesAsync($"https://{host}");
            if (cookies.Count == 0) continue;
            var header = string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
            store.SaveCookies(host, header);
        }
    }

    public static async Task<bool> WebViewHasSessionAsync(WebView2 web, ProviderId provider)
    {
        if (web.CoreWebView2 is null) return false;
        foreach (var host in CookieUtil.HostsFor(provider))
        {
            var cookies = await web.CoreWebView2.CookieManager.GetCookiesAsync($"https://{host}");
            if (cookies.Any(c => IsSessionCookie(provider, c.Name) && !string.IsNullOrWhiteSpace(c.Value)))
                return true;
        }
        return false;
    }

    public static async Task ClearSessionCookiesAsync(WebView2 web, ProviderId provider)
    {
        if (web.CoreWebView2 is null) return;
        if (provider == ProviderId.GeminiWeb)
        {
            foreach (var uri in new[] { "https://gemini.google.com", "https://accounts.google.com", "https://www.google.com" })
            {
                var googleCookies = await web.CoreWebView2.CookieManager.GetCookiesAsync(uri);
                foreach (var cookie in googleCookies)
                    web.CoreWebView2.CookieManager.DeleteCookie(cookie);
            }
            return;
        }
        foreach (var host in CookieUtil.HostsFor(provider))
        {
            var cookies = await web.CoreWebView2.CookieManager.GetCookiesAsync($"https://{host}");
            foreach (var cookie in cookies.Where(c => IsSessionCookie(provider, c.Name)))
                web.CoreWebView2.CookieManager.DeleteCookie(cookie);
        }
    }

    public static async Task RestoreAsync(WebView2 web, ICookieStore store, ProviderId provider)
    {
        if (web.CoreWebView2 is null) return;
        foreach (var host in CookieUtil.HostsFor(provider))
        {
            var header = store.GetHeader(host);
            if (string.IsNullOrWhiteSpace(header)) continue;
            foreach (var kv in CookieUtil.CookieMap(header))
            {
                var cookie = web.CoreWebView2.CookieManager.CreateCookie(kv.Key, kv.Value, host.StartsWith("www.") ? host[4..] : host, "/");
                cookie.IsSecure = true;
                web.CoreWebView2.CookieManager.AddOrUpdateCookie(cookie);
            }
        }
        await Task.CompletedTask;
    }
}
