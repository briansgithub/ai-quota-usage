using System.Net;
using System.Text;
using UsageWidget;
using Xunit;

namespace UsageWidget.Tests;

public class ProviderCachingTest
{
    private const long T0 = 1_800_000_000_000;

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Requests { get; } = new();

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.AbsolutePath);
            return respond(request);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Send(request, cancellationToken));
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public void AllmodelsCachesTopupWhileBalanceDropsAndRefetchesWhenBalanceIncreases()
    {
        var cookies = new MemoryCookieStore();
        cookies.SaveCookies("dash.allmodels.io", "__Secure-better-auth.session_token=tok1");
        var balance = 9.50;
        var topup = 10_000_000; // $10
        var handler = new StubHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/me/balance")
                return Json($$"""{"balanceUsd": {{balance.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}""");
            return Json($$"""{"items": [{"type": "topup", "amountCredits": {{topup}}, "createdAt": 1000}], "nextCursor": null}""");
        });
        using var http = new AuthenticatedHttp(cookies, handler);
        var client = new AllmodelsUsageClient(http, cookies);

        var r1 = Assert.IsType<ProviderResult.Success>(client.Fetch(T0));
        Assert.Equal("$0.50 / $10.00", r1.Snapshot.MeterList[0].Title);
        Assert.Equal(new[] { "/api/me/balance", "/api/me/billing/history" }, handler.Requests);

        // Balance drops 30s later: only /api/me/balance is called (history cached!)
        handler.Requests.Clear();
        balance = 9.00;
        var r2 = Assert.IsType<ProviderResult.Success>(client.Fetch(T0 + 30_000));
        Assert.Equal("$1.00 / $10.00", r2.Snapshot.MeterList[0].Title);
        Assert.Equal(new[] { "/api/me/balance" }, handler.Requests);

        // User tops up (+$20): balance increases -> history immediately re-fetched!
        handler.Requests.Clear();
        balance = 29.00;
        topup = 20_000_000;
        var r3 = Assert.IsType<ProviderResult.Success>(client.Fetch(T0 + 60_000));
        Assert.Equal("$0.00 / $20.00", r3.Snapshot.MeterList[0].Title);
        Assert.Equal(new[] { "/api/me/balance", "/api/me/billing/history" }, handler.Requests);
    }

    [Fact]
    public void OpenAiCachesSessionAndResetDetailsAndRetriesOnCached401()
    {
        var cookies = new MemoryCookieStore();
        cookies.SaveCookies("chatgpt.com", "__Secure-next-auth.session-token=tok1");
        var sessionToken = "tok-v1";
        var rejectV1Once = false;
        var usageBody = Fixture.Load("openai-wham-usage.json");
        var handler = new StubHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/auth/session")
                return Json($$"""{"accessToken": "{{sessionToken}}", "accountId": "acct_1"}""");
            if (path == "/backend-api/wham/usage")
            {
                if (rejectV1Once && req.Headers.Authorization?.Parameter == "tok-v1")
                    return Json("""{"detail":"unauthorized"}""", HttpStatusCode.Unauthorized);
                return Json(usageBody);
            }
            return Json("""{"available_count": 0, "credits": []}""");
        });
        using var http = new AuthenticatedHttp(cookies, handler);
        var client = new OpenAiUsageClient(http, cookies);

        // First fetch: session + usage + reset-credits
        Assert.IsType<ProviderResult.Success>(client.Fetch(T0));
        Assert.Equal(new[] { "/api/auth/session", "/backend-api/wham/usage", "/backend-api/wham/rate-limit-reset-credits" }, handler.Requests);

        // 30s later: both session and reset-credits are cached -> ONLY 1 request!
        handler.Requests.Clear();
        Assert.IsType<ProviderResult.Success>(client.Fetch(T0 + 30_000));
        Assert.Equal(new[] { "/backend-api/wham/usage" }, handler.Requests);

        // 65s later: reset-credits TTL (60s) elapsed, session still cached -> 2 requests
        handler.Requests.Clear();
        Assert.IsType<ProviderResult.Success>(client.Fetch(T0 + 65_000));
        Assert.Equal(new[] { "/backend-api/wham/usage", "/backend-api/wham/rate-limit-reset-credits" }, handler.Requests);

        // Cached bearer token rejected with 401 -> refreshes session and retries usage transparently
        handler.Requests.Clear();
        rejectV1Once = true;
        sessionToken = "tok-v2";
        Assert.IsType<ProviderResult.Success>(client.Fetch(T0 + 95_000));
        Assert.Equal(new[] { "/backend-api/wham/usage", "/api/auth/session", "/backend-api/wham/usage" }, handler.Requests);
    }

    [Fact]
    public void ClaudeCachesOrgIdAndRetriesOrganizationsOn404()
    {
        var cookies = new MemoryCookieStore();
        cookies.SaveCookies("claude.ai", "sessionKey=sk-ant-1");
        var orgsBody = Fixture.Load("claude-organizations.json");
        var usageBody = Fixture.Load("claude-usage.json");
        var failOldOrg = false;
        var handler = new StubHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/organizations") return Json(orgsBody);
            if (failOldOrg)
            {
                failOldOrg = false;
                return Json("""{"error":"not found"}""", HttpStatusCode.NotFound);
            }
            return Json(usageBody);
        });
        using var http = new AuthenticatedHttp(cookies, handler);
        var client = new ClaudeUsageClient(http, cookies);

        Assert.IsType<ProviderResult.Success>(client.Fetch(T0));
        Assert.Equal(new[] { "/api/organizations", "/api/organizations/22222222-2222-2222-2222-222222222222/usage" }, handler.Requests);

        // Second fetch 60s later skips /api/organizations
        handler.Requests.Clear();
        Assert.IsType<ProviderResult.Success>(client.Fetch(T0 + 60_000));
        Assert.Equal(new[] { "/api/organizations/22222222-2222-2222-2222-222222222222/usage" }, handler.Requests);

        // Cached org returns 404 -> re-queries /api/organizations and retries usage
        handler.Requests.Clear();
        failOldOrg = true;
        Assert.IsType<ProviderResult.Success>(client.Fetch(T0 + 120_000));
        Assert.Equal(new[]
        {
            "/api/organizations/22222222-2222-2222-2222-222222222222/usage",
            "/api/organizations",
            "/api/organizations/22222222-2222-2222-2222-222222222222/usage"
        }, handler.Requests);
    }

    [Fact]
    public void GeminiQuotaClientUsesCachedLoadCodeAssistWhenProvided()
    {
        var methods = new List<string>();
        string? saved = null;
        var plan = Fixture.Load("gemini-plan.json");
        var daily = Fixture.Load("gemini-daily.json");

        var first = new GeminiQuotaClient((host, method, body, timeout) =>
        {
            methods.Add(method);
            return new(200, method == "loadCodeAssist" ? plan : daily);
        }, onLoadCodeAssist: body => saved = body);
        var snap1 = first.Fetch();
        Assert.NotNull(snap1);
        Assert.Equal("Ultra", snap1!.PlanLabel);
        Assert.Contains("loadCodeAssist", methods);
        Assert.Equal(plan, saved);

        methods.Clear();
        var second = new GeminiQuotaClient((host, method, body, timeout) =>
        {
            methods.Add(method);
            return new(200, daily);
        }, cachedLoadCodeAssistJson: saved);
        var snap2 = second.Fetch();
        Assert.NotNull(snap2);
        Assert.Equal("Ultra", snap2!.PlanLabel);
        Assert.DoesNotContain("loadCodeAssist", methods);
    }
}
