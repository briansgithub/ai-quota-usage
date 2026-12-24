package com.usagewidget.providers.cursor

import java.net.URI

/**
 * Undocumented Cursor dashboard endpoints.
 *
 * These are the same cookie-authenticated JSON routes the spending page uses.
 * They are not a public API and can change without notice. Keep parsing lenient
 * and errors isolated to this module.
 *
 * Verified against community reverse-engineering (OpenUsage, CodexBar, Pulse)
 * and against a Nov 5 2026 spending-page snapshot (percentages + reset copy).
 * Live HTTP was not executed here (no session cookies in the repo).
 */
object CursorEndpoints {
    const val ORIGIN = "https://cursor.com"
    const val SPENDING_PAGE = "https://cursor.com/dashboard/spending"
    const val LOGIN_PAGE = "https://cursor.com/dashboard/spending"
    const val USAGE_SUMMARY = "https://cursor.com/api/usage-summary"
    const val AUTH_ME = "https://cursor.com/api/auth/me"
    const val SAND_USAGE = "https://cursor.com/api/dashboard/get-sand-usage-status"
    const val SESSION_COOKIE = "WorkosCursorSessionToken"

    val cookieHosts = listOf("cursor.com", "www.cursor.com")

    /**
     * Clicks the primary "Sign in" confirmation button on Cursor's xAI / SpaceXSI
     * OAuth2 consent page (`accounts.spacexsi.com/oauth2/consent`) while ignoring
     * "Cancel", "Sign out", and "Sign in with another account".
     */
    const val CONSENT_SIGN_IN_CLICK_JS =
        "(function(){try{" +
            "var els=document.querySelectorAll('button, a, [role=\"button\"], input[type=\"submit\"]');" +
            "for(var i=0;i<els.length;i++){" +
                "var el=els[i];" +
                "if(el.disabled||el.getAttribute('aria-disabled')==='true')continue;" +
                "var r=el.getBoundingClientRect();" +
                "if(r.width<=0||r.height<=0)continue;" +
                "var t=(el.innerText||el.textContent||el.value||'').replace(/\\s+/g,' ').trim().toLowerCase();" +
                "if(t==='sign in'){el.click();return 'clicked';}" +
            "}" +
            "return 'waiting';" +
        "}catch(e){return 'error';}})()"

    fun isConsentUrl(url: String?): Boolean {
        val (host, path) = parseHostAndPath(url) ?: return false
        val trustedHost = host == "accounts.spacexsi.com" ||
            host.endsWith(".spacexsi.com") ||
            host == "accounts.x.ai" ||
            host.endsWith(".x.ai") ||
            host == "cursor.com" ||
            host.endsWith(".cursor.com") ||
            host.endsWith(".cursor.sh")
        return trustedHost && (path == "/oauth2/consent" || path.startsWith("/oauth2/consent/"))
    }

    fun isInteractiveLoginUrl(url: String?): Boolean {
        val (host, path) = parseHostAndPath(url) ?: return false
        if ((host == "accounts.spacexsi.com" || host.endsWith(".spacexsi.com") ||
                host == "accounts.x.ai" || host.endsWith(".x.ai")) &&
            (path == "/sign-in" || path.startsWith("/sign-in/") || path == "/login" || path.startsWith("/login/"))
        ) {
            return true
        }
        if (host == "authenticator.cursor.sh") return true
        if (host == "accounts.google.com") return true
        if (host == "github.com" && (path.startsWith("/login") || path.startsWith("/sessions"))) return true
        return false
    }

    fun isDashboardUrl(url: String?): Boolean {
        val (host, path) = parseHostAndPath(url) ?: return false
        val isCursorHost = host == "cursor.com" || host == "www.cursor.com"
        return isCursorHost && (path == "/dashboard" || path.startsWith("/dashboard/") ||
            path == "/settings" || path.startsWith("/settings/"))
    }

    private fun parseHostAndPath(url: String?): Pair<String, String>? {
        if (url.isNullOrBlank()) return null
        val uri = runCatching { URI(url) }.getOrNull() ?: return null
        val host = uri.host?.lowercase() ?: return null
        val path = (uri.path ?: "").lowercase()
        return host to path
    }
}
