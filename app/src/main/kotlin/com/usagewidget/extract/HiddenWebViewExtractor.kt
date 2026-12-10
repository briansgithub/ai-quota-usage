package com.usagewidget.extract

import android.annotation.SuppressLint
import android.content.Context
import android.os.Handler
import android.os.Looper
import android.webkit.CookieManager
import android.webkit.WebSettings
import android.webkit.WebView
import android.webkit.WebViewClient
import com.usagewidget.domain.ProviderId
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
import kotlinx.coroutines.withTimeout

class HiddenWebViewExtractor(private val appContext: Context) {

    suspend fun extractPageText(provider: ProviderId, timeoutMs: Long = 25_000L): String {
        return withTimeout(timeoutMs) {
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
    }

    /**
     * claude.ai's JSON API sits behind Cloudflare, which can challenge OkHttp. A WebView
     * with the signed-in cookie jar is a real browser, so read the same JSON documents
     * there: organizations first (for the org uuid), then that org's usage.
     */
    suspend fun readClaudeUsageJson(timeoutMs: Long = 40_000L): String = withTimeout(timeoutMs) {
        val orgs = readJsonDocument(ClaudeEndpoints.ORGANIZATIONS)
        if (ClaudeUsageParser.isAuthErrorBody(orgs)) return@withTimeout orgs
        val lastActive = CookieManager.getInstance().getCookie(ClaudeEndpoints.ORIGIN)
            ?.split(';')
            ?.map { it.trim() }
            ?.firstOrNull { it.startsWith(ClaudeEndpoints.LAST_ACTIVE_ORG_COOKIE + "=") }
            ?.substringAfter('=')
        val orgId = ClaudeUsageParser.parseOrgId(orgs, lastActive)
        readJsonDocument(ClaudeEndpoints.usage(orgId))
    }

    /**
     * Loads `gemini.google.com/usage` in a hidden WebView so Google's rotating cookies refresh,
     * then extracts the `usage:0` Relay preload JSON (or rendered page text as fallback).
     */
    suspend fun readGeminiWebUsage(timeoutMs: Long = 30_000L): String = withTimeout(timeoutMs) {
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
