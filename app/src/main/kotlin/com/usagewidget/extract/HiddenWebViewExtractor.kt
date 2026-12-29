package com.usagewidget.extract

import android.annotation.SuppressLint
import android.content.Context
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.webkit.CookieManager
import android.webkit.WebResourceRequest
import android.webkit.WebSettings
import android.webkit.WebView
import android.webkit.WebViewClient
import com.usagewidget.auth.SecureCookieStore
import com.usagewidget.domain.ProviderId
import com.usagewidget.providers.allmodels.AllmodelsEndpoints
import com.usagewidget.providers.cursor.CursorEndpoints
import com.usagewidget.providers.claude.ClaudeEndpoints
import com.usagewidget.providers.claude.ClaudeUsageParser
import com.usagewidget.providers.geminiweb.GeminiWebEndpoints
import com.usagewidget.providers.openai.OpenAiEndpoints
import com.usagewidget.util.HttpBodies
import com.usagewidget.ui.login.applyLoginSettings
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withTimeout

class HiddenWebViewExtractor(private val appContext: Context) {
    private val webViewMutex = Mutex()

    suspend fun extractPageText(provider: ProviderId, timeoutMs: Long = 25_000L): String = webViewMutex.withLock {
        if (provider == ProviderId.CURSOR) {
            return@withLock extractCursorPageText(timeoutMs)
        }
        return@withLock withTimeout(timeoutMs) {
            suspendCancellableCoroutine { cont ->
                Handler(Looper.getMainLooper()).post {
                    val webView = createWebView()
                    val finish = {
                        Handler(Looper.getMainLooper()).post {
                            webView.stopLoading()
                            webView.destroy()
                        }
                    }
                    cont.invokeOnCancellation { finish() }
                    webView.webViewClient = object : WebViewClient() {
                        private var done = false
                        override fun onPageFinished(view: WebView, url: String) {
                            if (done) return
                            view.postDelayed({
                                if (done) return@postDelayed
                                view.evaluateJavascript(INNER_TEXT_JS) { raw ->
                                    if (done) return@evaluateJavascript
                                    done = true
                                    val text = decodeJsString(raw)
                                    finish()
                                    if (cont.isActive) cont.resume(text)
                                }
                            }, 2500)
                        }
                    }
                    webView.loadUrl(pageUrl(provider))
                }
            }
        }
    }

    /**
     * Silently renews an expired Cursor `WorkosCursorSessionToken` when the WebView still holds
     * a live SSO session (e.g. `accounts.spacexsi.com`), auto-clicking the OAuth2 consent
     * "Sign in" button (`accounts.spacexsi.com/oauth2/consent`) so the user doesn't have to.
     * Returns `true` only if a fresh `WorkosCursorSessionToken` was captured into [cookies].
     */
    suspend fun renewCursorSession(
        cookies: SecureCookieStore,
        timeoutMs: Long = 25_000L
    ): Boolean = webViewMutex.withLock {
        runCatching {
        withTimeout(timeoutMs) {
            suspendCancellableCoroutine { cont ->
                val main = Handler(Looper.getMainLooper())
                main.post {
                    clearStaleCursorSessionCookie()
                    val webView = createWebView()
                    var done = false
                    var loginPolls = 0
                    var consentClicks = 0
                    var lastConsentClickAt = 0L
                    val finish = {
                        main.post {
                            webView.stopLoading()
                            webView.destroy()
                        }
                    }
                    cont.invokeOnCancellation { done = true; finish() }
                    lateinit var poll: Runnable
                    poll = Runnable {
                        if (done) return@Runnable
                        val url = webView.url.orEmpty()
                        if (CursorEndpoints.isDashboardUrl(url) && hasCursorSessionInCookieManager()) {
                            CookieManager.getInstance().flush()
                            cookies.captureFromCookieManager(ProviderId.CURSOR)
                            done = true
                            finish()
                            if (cont.isActive) cont.resume(cookies.hasSession(ProviderId.CURSOR))
                            return@Runnable
                        }
                        if (CursorEndpoints.isConsentUrl(url)) {
                            loginPolls = 0
                            val now = SystemClock.elapsedRealtime()
                            if (consentClicks < MAX_CONSENT_CLICKS && now - lastConsentClickAt >= CONSENT_CLICK_INTERVAL_MS) {
                                webView.evaluateJavascript(CursorEndpoints.CONSENT_SIGN_IN_CLICK_JS) { raw ->
                                    if (done) return@evaluateJavascript
                                    if (decodeJsString(raw) == "clicked") {
                                        lastConsentClickAt = SystemClock.elapsedRealtime()
                                        consentClicks++
                                    }
                                }
                            }
                            main.postDelayed(poll, 500)
                            return@Runnable
                        }
                        if (CursorEndpoints.isInteractiveLoginUrl(url)) {
                            loginPolls++
                            if (loginPolls >= 2) {
                                done = true
                                finish()
                                if (cont.isActive) cont.resume(false)
                                return@Runnable
                            }
                        } else {
                            loginPolls = 0
                        }
                        main.postDelayed(poll, 500)
                    }
                    webView.webViewClient = object : WebViewClient() {
                        override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
                            val u = request.url.toString()
                            return !(u.startsWith("http://") || u.startsWith("https://"))
                        }
                    }
                    webView.loadUrl(CursorEndpoints.LOGIN_PAGE)
                    main.postDelayed(poll, 800)
                }
            }
        }
    }.getOrDefault(false)
    }

    private suspend fun extractCursorPageText(timeoutMs: Long): String = withTimeout(timeoutMs) {
        suspendCancellableCoroutine { cont ->
            val main = Handler(Looper.getMainLooper())
            main.post {
                val webView = createWebView()
                var done = false
                var loginPolls = 0
                var dashboardPolls = 0
                var consentClicks = 0
                var lastConsentClickAt = 0L
                val finish = {
                    main.post {
                        webView.stopLoading()
                        webView.destroy()
                    }
                }
                cont.invokeOnCancellation { done = true; finish() }
                lateinit var poll: Runnable
                poll = Runnable {
                    if (done) return@Runnable
                    val url = webView.url.orEmpty()
                    if (CursorEndpoints.isConsentUrl(url)) {
                        loginPolls = 0
                        dashboardPolls = 0
                        val now = SystemClock.elapsedRealtime()
                        if (consentClicks < MAX_CONSENT_CLICKS && now - lastConsentClickAt >= CONSENT_CLICK_INTERVAL_MS) {
                            webView.evaluateJavascript(CursorEndpoints.CONSENT_SIGN_IN_CLICK_JS) { raw ->
                                if (done) return@evaluateJavascript
                                if (decodeJsString(raw) == "clicked") {
                                    lastConsentClickAt = SystemClock.elapsedRealtime()
                                    consentClicks++
                                }
                            }
                        }
                        main.postDelayed(poll, 500)
                        return@Runnable
                    }
                    if (CursorEndpoints.isInteractiveLoginUrl(url)) {
                        loginPolls++
                        if (loginPolls >= 2) {
                            done = true
                            finish()
                            if (cont.isActive) {
                                cont.resumeWithException(IllegalStateException("Cursor requires sign-in"))
                            }
                            return@Runnable
                        }
                        main.postDelayed(poll, 500)
                        return@Runnable
                    }
                    loginPolls = 0
                    if (CursorEndpoints.isDashboardUrl(url)) {
                        dashboardPolls++
                        webView.evaluateJavascript(INNER_TEXT_JS) { raw ->
                            if (done) return@evaluateJavascript
                            val text = decodeJsString(raw)
                            val ready = text.contains("% used", ignoreCase = true) || dashboardPolls >= 8
                            if (ready) {
                                done = true
                                finish()
                                if (cont.isActive) cont.resume(text)
                            } else {
                                main.postDelayed(poll, 500)
                            }
                        }
                        return@Runnable
                    }
                    main.postDelayed(poll, 500)
                }
                webView.webViewClient = object : WebViewClient() {
                    override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
                        val u = request.url.toString()
                        return !(u.startsWith("http://") || u.startsWith("https://"))
                    }
                }
                webView.loadUrl(CursorEndpoints.SPENDING_PAGE)
                main.postDelayed(poll, 1000)
            }
        }
    }

    private fun clearStaleCursorSessionCookie() {
        val manager = CookieManager.getInstance()
        manager.setAcceptCookie(true)
        for (host in CursorEndpoints.cookieHosts) {
            val cleanHost = host.removePrefix("www.")
            manager.setCookie("https://$host", "${CursorEndpoints.SESSION_COOKIE}=; Path=/; Max-Age=0; Secure")
            manager.setCookie("https://$host", "${CursorEndpoints.SESSION_COOKIE}=; Domain=.$cleanHost; Path=/; Max-Age=0; Secure")
        }
        manager.flush()
    }

    private fun hasCursorSessionInCookieManager(): Boolean {
        val manager = CookieManager.getInstance()
        return CursorEndpoints.cookieHosts.any { host ->
            val header = manager.getCookie("https://$host")
            SecureCookieStore.cookieMap(header).any { (k, v) ->
                k.equals(CursorEndpoints.SESSION_COOKIE, ignoreCase = true) && v.isNotBlank()
            }
        }
    }

    @SuppressLint("SetJavaScriptEnabled")
    private fun createWebView(): WebView {
        CookieManager.getInstance().setAcceptCookie(true)
        val webView = WebView(appContext)
        applyLoginSettings(webView)
        webView.settings.cacheMode = WebSettings.LOAD_NO_CACHE
        CookieManager.getInstance().setAcceptThirdPartyCookies(webView, true)
        webView.layout(0, 0, 1, 1)
        return webView
    }

    private fun pageUrl(provider: ProviderId): String = when (provider) {
        ProviderId.CURSOR -> CursorEndpoints.SPENDING_PAGE
        ProviderId.OPENAI -> OpenAiEndpoints.USAGE_PAGE
        // Claude is read as JSON via [readClaudeUsageJson]; the page is only a fallback.
        ProviderId.CLAUDE -> ClaudeEndpoints.USAGE_PAGE
        ProviderId.GEMINI -> error("Gemini uses Cloud Code")
        ProviderId.GEMINI_WEB -> GeminiWebEndpoints.USAGE_PAGE
        ProviderId.ALLMODELS -> AllmodelsEndpoints.BILLING_PAGE
    }

    /**
     * claude.ai's JSON API sits behind Cloudflare, which can challenge OkHttp. A WebView
     * with the signed-in cookie jar is a real browser, so read the same JSON documents
     * there: try `lastActiveOrg` directly first, falling back to `/api/organizations`.
     */
    suspend fun readClaudeUsageJson(timeoutMs: Long = 40_000L): String = webViewMutex.withLock {
        withTimeout(timeoutMs) {
            val lastActive = CookieManager.getInstance().getCookie(ClaudeEndpoints.ORIGIN)
                ?.split(';')
                ?.map { it.trim() }
                ?.firstOrNull { it.startsWith(ClaudeEndpoints.LAST_ACTIVE_ORG_COOKIE + "=") }
                ?.substringAfter('=')
                ?.trim()?.trim('"')
                ?.let { runCatching { java.net.URLDecoder.decode(it, "UTF-8") }.getOrDefault(it) }
                ?.takeIf { it.isNotBlank() }
            if (lastActive != null) {
                val direct = runCatching { readJsonDocument(ClaudeEndpoints.usage(lastActive)) }.getOrNull()
                if (direct != null) {
                    if (ClaudeUsageParser.isAuthErrorBody(direct)) return@withTimeout direct
                    if (direct.contains("five_hour", ignoreCase = true) || direct.contains("seven_day", ignoreCase = true)) {
                        return@withTimeout direct
                    }
                }
            }
            val orgs = readJsonDocument(ClaudeEndpoints.ORGANIZATIONS)
            if (ClaudeUsageParser.isAuthErrorBody(orgs)) return@withTimeout orgs
            val orgId = ClaudeUsageParser.parseOrgId(orgs, lastActive)
            readJsonDocument(ClaudeEndpoints.usage(orgId))
        }
    }

    /**
     * Loads `gemini.google.com/usage` in a hidden WebView so Google's rotating cookies refresh,
     * then extracts the `usage:0` Relay preload JSON (or rendered page text as fallback).
     */
    suspend fun readGeminiWebUsage(timeoutMs: Long = 30_000L): String = webViewMutex.withLock {
        withTimeout(timeoutMs) {
        suspendCancellableCoroutine { cont ->
            val main = Handler(Looper.getMainLooper())
            main.post {
                val webView = createWebView()
                var done = false
                var polls = 0
                val finish = {
                    main.post {
                        webView.stopLoading()
                        webView.destroy()
                    }
                }
                cont.invokeOnCancellation { done = true; finish() }
                lateinit var poll: Runnable
                poll = Runnable {
                    if (done) return@Runnable
                    val url = webView.url.orEmpty()
                    if (HttpBodies.looksLikeLoginUrl(url)) {
                        done = true
                        finish()
                        if (cont.isActive) cont.resume(GEMINI_WEB_SIGNED_OUT)
                        return@Runnable
                    }
                    webView.evaluateJavascript(GEMINI_WEB_EXTRACT_JS) { raw ->
                        if (done) return@evaluateJavascript
                        val value = decodeJsString(raw).trim()
                        polls++
                        if (value.isNotEmpty() || polls >= 36) {
                            done = true
                            finish()
                            if (cont.isActive) {
                                if (value.isNotEmpty()) cont.resume(value)
                                else cont.resumeWithException(IllegalStateException("gemini.google.com/usage did not return usage data"))
                            }
                        } else {
                            main.postDelayed(poll, 500)
                        }
                    }
                }
                webView.webViewClient = WebViewClient()
                webView.loadUrl(GeminiWebEndpoints.USAGE_PAGE)
                main.postDelayed(poll, 1200)
            }
        }
    }
    }

    /**
     * Loads `dash.allmodels.io/billing` in a hidden WebView (bypassing any Cloudflare
     * interstitial on OkHttp) and fetches `/api/me/balance` + paginated `/api/me/billing/history`
     * from the page's same-origin context, falling back to rendered `innerText` if needed.
     */
    suspend fun readAllmodelsBilling(timeoutMs: Long = 35_000L): String = webViewMutex.withLock {
        withTimeout(timeoutMs) {
        suspendCancellableCoroutine { cont ->
            val main = Handler(Looper.getMainLooper())
            main.post {
                val webView = createWebView()
                var done = false
                var polls = 0
                val finish = {
                    main.post {
                        webView.stopLoading()
                        webView.destroy()
                    }
                }
                cont.invokeOnCancellation { done = true; finish() }
                lateinit var poll: Runnable
                poll = Runnable {
                    if (done) return@Runnable
                    val url = webView.url.orEmpty()
                    if (AllmodelsEndpoints.isAuthRoute(url)) {
                        done = true
                        finish()
                        if (cont.isActive) cont.resume(AllmodelsEndpoints.SIGNED_OUT_SENTINEL)
                        return@Runnable
                    }
                    webView.evaluateJavascript(ALLMODELS_EXTRACT_JS) { raw ->
                        if (done) return@evaluateJavascript
                        val value = decodeJsString(raw).trim()
                        polls++
                        if (value.isNotEmpty() || polls >= 44) {
                            done = true
                            finish()
                            if (cont.isActive) {
                                if (value.isNotEmpty()) cont.resume(value)
                                else cont.resumeWithException(IllegalStateException("dash.allmodels.io/billing did not return billing data"))
                            }
                        } else {
                            main.postDelayed(poll, 500)
                        }
                    }
                }
                webView.webViewClient = WebViewClient()
                webView.loadUrl(AllmodelsEndpoints.BILLING_PAGE)
                main.postDelayed(poll, 1200)
            }
        }
    }
    }

    /**
     * Loads a JSON URL and polls the body text until it is JSON (a Cloudflare interstitial
     * reloads itself into the real document) or about 20 seconds pass.
     */
    private suspend fun readJsonDocument(url: String): String =
        suspendCancellableCoroutine { cont ->
            val main = Handler(Looper.getMainLooper())
            main.post {
                val webView = createWebView()
                var done = false
                var polls = 0
                var last = ""
                val finish = {
                    main.post {
                        webView.stopLoading()
                        webView.destroy()
                    }
                }
                cont.invokeOnCancellation { done = true; finish() }
                lateinit var poll: Runnable
                poll = Runnable {
                    if (done) return@Runnable
                    webView.evaluateJavascript(INNER_TEXT_JS) { raw ->
                        if (done) return@evaluateJavascript
                        last = decodeJsString(raw).trim()
                        polls++
                        if (HttpBodies.looksLikeJson(last) || polls >= 40) {
                            done = true
                            finish()
                            if (cont.isActive) {
                                if (HttpBodies.looksLikeJson(last)) cont.resume(last)
                                else cont.resumeWithException(IllegalStateException("claude.ai did not return JSON in the browser"))
                            }
                        } else {
                            main.postDelayed(poll, 500)
                        }
                    }
                }
                webView.webViewClient = WebViewClient()
                webView.loadUrl(url)
                main.postDelayed(poll, 800)
            }
        }

    companion object {
        const val GEMINI_WEB_SIGNED_OUT = "__GEMINI_WEB_SIGNED_OUT__"
        private const val MAX_CONSENT_CLICKS = 4
        private const val CONSENT_CLICK_INTERVAL_MS = 2500L
        private const val INNER_TEXT_JS =
            "(function(){return document.body ? document.body.innerText : '';})()"
        private const val GEMINI_WEB_EXTRACT_JS =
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
            "}catch(e){return '';}})()"
        private const val ALLMODELS_EXTRACT_JS =
            "(function(){try{" +
                "if(window.__uwAmResult)return window.__uwAmResult;" +
                "if(!window.__uwAmStarted){window.__uwAmStarted=true;" +
                "(async function(){try{" +
                    "var bRes=await fetch('/api/me/balance',{credentials:'include',cache:'no-store'});" +
                    "if(bRes.status===401||bRes.status===403){window.__uwAmResult='${AllmodelsEndpoints.SIGNED_OUT_SENTINEL}';return;}" +
                    "if(!bRes.ok)throw new Error('balance '+bRes.status);" +
                    "var b=await bRes.json();" +
                    "var pages=[];var seen={};var cur=null;" +
                    "for(var p=0;p<20;p++){" +
                        "var u='/api/me/billing/history?limit=100'+(cur?'&cursor='+encodeURIComponent(cur):'');" +
                        "var hRes=await fetch(u,{credentials:'include',cache:'no-store'});" +
                        "if(hRes.status===401||hRes.status===403){window.__uwAmResult='${AllmodelsEndpoints.SIGNED_OUT_SENTINEL}';return;}" +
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
            "}catch(e){return '';}})()"

        fun decodeJsString(raw: String?): String {
            if (raw.isNullOrBlank() || raw == "null") return ""
            val unquoted = if (raw.length >= 2 && raw.startsWith("\"") && raw.endsWith("\"")) {
                raw.substring(1, raw.length - 1)
            } else {
                raw
            }
            return unquoted
                .replace("\\n", "\n")
                .replace("\\t", "\t")
                .replace("\\\"", "\"")
                .replace("\\'", "'")
                .replace("\\\\", "\\")
        }
    }
}
