package com.usagewidget.auth

import com.usagewidget.domain.ProviderId
import com.usagewidget.providers.geminiweb.GeminiWebEndpoints
import com.usagewidget.ui.login.landedOnProviderHome
import com.usagewidget.ui.login.loginStartUrl
import com.usagewidget.ui.login.looksLikeGoogleCookieMismatch
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class SecureCookieStoreTest {

    @Test
    fun skipsWebViewRestoreForGeminiWebAndOAuth() {
        assertFalse(SecureCookieStore.shouldRestoreIntoWebView(ProviderId.GEMINI_WEB))
        assertFalse(SecureCookieStore.shouldRestoreIntoWebView(ProviderId.GEMINI))
        assertTrue(SecureCookieStore.shouldRestoreIntoWebView(ProviderId.CURSOR))
        assertTrue(SecureCookieStore.shouldRestoreIntoWebView(ProviderId.OPENAI))
        assertTrue(SecureCookieStore.shouldRestoreIntoWebView(ProviderId.CLAUDE))
        assertTrue(SecureCookieStore.shouldRestoreIntoWebView(ProviderId.ALLMODELS))
    }

    @Test
    fun scopesImportedGeminiWebCookiesProperly() {
        val (psidUrl, psidHeader) = SecureCookieStore.webViewSetCookieCommand(
            ProviderId.GEMINI_WEB,
            "gemini.google.com",
            "__Secure-1PSID",
            "tok"
        )
        assertEquals("https://google.com", psidUrl)
        assertTrue(psidHeader.contains("Domain=.google.com"))
        assertTrue(psidHeader.contains("Secure"))

        val (osidUrl, osidHeader) = SecureCookieStore.webViewSetCookieCommand(
            ProviderId.GEMINI_WEB,
            "gemini.google.com",
            "__Secure-OSID",
            "osid-tok"
        )
        assertEquals("https://gemini.google.com", osidUrl)
        assertFalse(osidHeader.contains("Domain="))
        assertTrue(osidHeader.contains("Secure"))

        val (hostUrl, hostHeader) = SecureCookieStore.webViewSetCookieCommand(
            ProviderId.GEMINI_WEB,
            "gemini.google.com",
            "__Host-GAPS",
            "gaps-tok"
        )
        assertEquals("https://gemini.google.com", hostUrl)
        assertFalse(hostHeader.contains("Domain="))
        assertTrue(hostHeader.contains("Path=/"))
        assertTrue(hostHeader.contains("Secure"))
    }

    @Test
    fun hostPrefixCookieClearObeysRfc6265Bis() {
        val cmds = SecureCookieStore.cookieClearCommands(
            host = "accounts.google.com",
            name = "__Host-GAPS",
            path = "/v3/signin",
            parentDomain = "google.com"
        )
        assertEquals(1, cmds.size)
        val (url, header) = cmds.single()
        assertEquals("https://accounts.google.com", url)
        assertTrue(header.contains("Path=/"))
        assertTrue(header.contains("Max-Age=0"))
        assertTrue(header.contains("Secure"))
        assertFalse(header.contains("Domain="))
    }

    @Test
    fun securePrefixCookieClearAlwaysIncludesSecureAndParentDomain() {
        val cmds = SecureCookieStore.cookieClearCommands(
            host = "gemini.google.com",
            name = "__Secure-1PSID",
            path = "/",
            parentDomain = "google.com"
        )
        assertTrue(cmds.isNotEmpty())
        assertTrue(cmds.all { (_, header) -> header.contains("Secure") && header.contains("Max-Age=0") })
        assertTrue(cmds.any { (url, header) -> url == "https://gemini.google.com" && !header.contains("Domain=") })
        assertTrue(cmds.any { (url, header) -> url == "https://google.com" && header.contains("Domain=.google.com") })
    }

    @Test
    fun regularCookieClearCoversPathHostAndParentDomain() {
        val cmds = SecureCookieStore.cookieClearCommands(
            host = "accounts.google.com",
            name = "SID",
            path = "/ServiceLogin",
            parentDomain = "google.com"
        )
        assertTrue(cmds.any { (url, header) -> url == "https://accounts.google.com" && header.contains("Path=/ServiceLogin") })
        assertTrue(cmds.any { (url, header) -> url == "https://accounts.google.com" && header.contains("Path=/;") })
        assertTrue(cmds.any { (url, header) -> url == "https://google.com" && header.contains("Domain=.google.com") && header.contains("Secure") })
    }

    @Test
    fun geminiWebLoginStartUrlAndMismatchDetection() {
        assertEquals(GeminiWebEndpoints.SIGN_IN_PAGE, loginStartUrl(ProviderId.GEMINI_WEB))
        assertTrue(loginStartUrl(ProviderId.GEMINI_WEB).startsWith("https://accounts.google.com/ServiceLogin?continue="))

        assertTrue(looksLikeGoogleCookieMismatch("https://accounts.google.com/CookieMismatch"))
        assertTrue(looksLikeGoogleCookieMismatch("https://accounts.google.com/CookieMismatch?hl=en"))
        assertFalse(looksLikeGoogleCookieMismatch("https://accounts.google.com/ServiceLogin"))
        assertFalse(looksLikeGoogleCookieMismatch("https://gemini.google.com/usage"))

        assertTrue(landedOnProviderHome(ProviderId.GEMINI_WEB, "https://gemini.google.com/usage"))
        assertFalse(landedOnProviderHome(ProviderId.GEMINI_WEB, GeminiWebEndpoints.SIGN_IN_PAGE))
        assertFalse(landedOnProviderHome(ProviderId.GEMINI_WEB, "https://accounts.google.com/CookieMismatch"))
    }
}
