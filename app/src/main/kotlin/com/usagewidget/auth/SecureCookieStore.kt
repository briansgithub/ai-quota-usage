package com.usagewidget.auth

import android.content.Context
import android.content.SharedPreferences
import android.webkit.CookieManager
import android.webkit.WebStorage
import androidx.security.crypto.EncryptedSharedPreferences
import androidx.security.crypto.MasterKey
import com.usagewidget.domain.ProviderId
import com.usagewidget.providers.allmodels.AllmodelsEndpoints
import com.usagewidget.providers.cursor.CursorEndpoints
import com.usagewidget.providers.claude.ClaudeEndpoints
import com.usagewidget.providers.geminiweb.GeminiWebEndpoints
import com.usagewidget.providers.openai.OpenAiEndpoints
import java.util.concurrent.ConcurrentHashMap

/**
 * Session cookies, encrypted with an Android Keystore-backed master key.
 * Stored in app-private prefs and excluded from backup/device transfer.
 */
class SecureCookieStore private constructor(private val prefs: SharedPreferences) {

    private val memory = ConcurrentHashMap<String, String>()
    private val writeLock = Any()

    fun cookieHeader(host: String): String? {
        memory[host]?.let { return it }
        val stored = prefs.getString(cookieKey(host), null)
        if (!stored.isNullOrBlank()) {
            memory[host] = stored
        }
        return stored
    }

    fun hasSession(provider: ProviderId): Boolean {
        return when (provider) {
            ProviderId.GEMINI -> geminiTokens() != null
            ProviderId.CURSOR ->
                hostsFor(provider).any { header ->
                    cookieMap(header).keys.any { it.equals(CursorEndpoints.SESSION_COOKIE, true) }
                }
            ProviderId.OPENAI ->
                hostsFor(provider).any { header ->
                    cookieMap(header).keys.any {
                        it.startsWith(OpenAiEndpoints.SESSION_COOKIE_PREFIX, ignoreCase = true)
                    }
                }
            ProviderId.CLAUDE ->
                hostsFor(provider).any { header ->
                    cookieMap(header).any { (k, v) ->
                        k.equals(ClaudeEndpoints.SESSION_COOKIE, ignoreCase = true) && v.isNotBlank()
                    }
                }
            ProviderId.GEMINI_WEB ->
                hostsFor(provider).any { header ->
                    cookieMap(header).any { (k, v) ->
                        GeminiWebEndpoints.sessionCookieNames.any { it.equals(k, ignoreCase = true) } && v.isNotBlank()
                    }
                }
            ProviderId.ALLMODELS ->
                hostsFor(provider).any { header ->
                    cookieMap(header).any { (k, v) ->
                        AllmodelsEndpoints.isSessionCookieName(k) && v.isNotBlank()
                    }
                }
        }
    }

    fun importRawCookies(provider: ProviderId, raw: String): Boolean {
        val parsed = SessionPaste.parse(provider, raw)
        if (parsed.isEmpty()) return false
        val primaryHost = providerHosts(provider).first().removePrefix("www.")
        saveCookies(primaryHost, parsed.entries.joinToString("; ") { "${it.key}=${it.value}" }, replace = provider == ProviderId.GEMINI_WEB)
        val manager = CookieManager.getInstance()
        manager.setAcceptCookie(true)
        if (provider == ProviderId.GEMINI_WEB) {
            clearWebViewCookies(ProviderId.GEMINI_WEB)
        }
        for (host in providerHosts(provider)) {
            for ((name, value) in parsed) {
                val (url, header) = webViewSetCookieCommand(provider, host, name, value)
                manager.setCookie(url, header)
            }
        }
        manager.flush()
        return hasSession(provider)
    }

    fun saveCookies(host: String, cookieHeader: String, replace: Boolean = false) {
        val cleaned = cookieHeader.trim()
        if (cleaned.isEmpty()) return
        synchronized(writeLock) {
            val merged = if (replace) cleaned else mergeCookieHeaders(cookieHeader(host), cleaned)
            memory[host] = merged
            prefs.edit().putString(cookieKey(host), merged).apply()
        }
    }

    fun captureFromCookieManager(provider: ProviderId, replace: Boolean = false) {
        val manager = CookieManager.getInstance()
        for (host in providerHosts(provider)) {
            val header = manager.getCookie("https://$host") ?: continue
            if (header.isNotBlank()) {
                saveCookies(host.removePrefix("www."), header, replace = replace)
            }
        }
    }

    fun restoreIntoCookieManager() {
        val manager = CookieManager.getInstance()
        manager.setAcceptCookie(true)
        for (provider in ProviderId.entries) {
            if (!shouldRestoreIntoWebView(provider)) continue
            for (host in providerHosts(provider)) {
                val header = cookieHeader(host.removePrefix("www.")) ?: continue
                for ((name, value) in cookieMap(header)) {
                    manager.setCookie("https://$host", "$name=$value; Path=/; Secure")
                }
            }
        }
        manager.flush()
    }

    fun applySetCookieHeaders(host: String, setCookieHeaders: List<String>) {
        if (setCookieHeaders.isEmpty()) return
        synchronized(writeLock) {
            val current = cookieMap(cookieHeader(host))
            for (line in setCookieHeaders) {
                val pair = line.substringBefore(';')
                val name = pair.substringBefore('=').trim()
                val value = pair.substringAfter('=', "").trim()
                if (name.isNotEmpty()) {
                    current[name] = value
                }
            }
            val merged = current.entries.joinToString("; ") { "${it.key}=${it.value}" }
            memory[host] = merged
            prefs.edit().putString(cookieKey(host), merged).apply()
        }
    }

    fun geminiTokens(): String? = prefs.getString("gemini.oauth", null)

    fun saveGeminiTokens(json: String) { prefs.edit().putString("gemini.oauth", json).apply() }

    fun clear(provider: ProviderId) {
        synchronized(writeLock) {
            if (provider == ProviderId.GEMINI) prefs.edit().remove("gemini.oauth").apply()
            for (host in providerHosts(provider)) {
                val key = host.removePrefix("www.")
                memory.remove(key)
                prefs.edit().remove(cookieKey(key)).apply()
            }
        }
        clearWebViewCookies(provider)
    }

    /**
     * Clears WebView cookies for [provider] without disturbing other providers' sessions.
     * For [ProviderId.GEMINI_WEB], clears cookies across `gemini.google.com`, `accounts.google.com`,
     * `.google.com`, and Google WebStorage origins so stale or host-only duplicate cookies do not
     * trigger `accounts.google.com/CookieMismatch`.
     */
    fun clearWebViewCookies(provider: ProviderId) {
        val manager = CookieManager.getInstance()
        manager.setAcceptCookie(true)
        if (provider == ProviderId.GEMINI_WEB) {
            for ((host, path) in GOOGLE_WEBVIEW_COOKIE_TARGETS) {
                val url = if (path == "/") "https://$host" else "https://$host$path"
                val existing = manager.getCookie(url)
                if (!existing.isNullOrBlank()) {
                    for (name in cookieMap(existing).keys) {
                        for ((targetUrl, clearHeader) in cookieClearCommands(host, name, path, parentDomain = "google.com")) {
                            manager.setCookie(targetUrl, clearHeader)
                        }
                    }
                }
            }
            for (name in GOOGLE_ACCOUNTS_KNOWN_COOKIES) {
                for ((targetUrl, clearHeader) in cookieClearCommands("accounts.google.com", name, "/", parentDomain = "google.com")) {
                    manager.setCookie(targetUrl, clearHeader)
                }
            }
            for (name in GOOGLE_DOMAIN_KNOWN_COOKIES) {
                for ((targetUrl, clearHeader) in cookieClearCommands("gemini.google.com", name, "/", parentDomain = "google.com")) {
                    manager.setCookie(targetUrl, clearHeader)
                }
            }
            runCatching {
                val storage = WebStorage.getInstance()
                for (origin in GOOGLE_WEB_STORAGE_ORIGINS) {
                    storage.deleteOrigin(origin)
                }
            }
            manager.flush()
            return
        }
        for (host in providerHosts(provider)) {
            val existing = manager.getCookie("https://$host") ?: continue
            for (name in cookieMap(existing).keys) {
                for ((targetUrl, clearHeader) in cookieClearCommands(host, name)) {
                    manager.setCookie(targetUrl, clearHeader)
                }
            }
        }
        manager.flush()
    }

    fun snapshotJson(): String? = prefs.getString(KEY_SNAPSHOT, null)

    fun saveSnapshotJson(json: String) {
        prefs.edit().putString(KEY_SNAPSHOT, json).apply()
    }

    private fun hostsFor(provider: ProviderId): List<String> =
        providerHosts(provider).mapNotNull { cookieHeader(it.removePrefix("www.")) }

    private fun providerHosts(provider: ProviderId): List<String> = when (provider) {
        ProviderId.CURSOR -> CursorEndpoints.cookieHosts
        ProviderId.OPENAI -> OpenAiEndpoints.cookieHosts
        ProviderId.CLAUDE -> ClaudeEndpoints.cookieHosts
        ProviderId.GEMINI -> emptyList()
        ProviderId.GEMINI_WEB -> GeminiWebEndpoints.cookieHosts
        ProviderId.ALLMODELS -> AllmodelsEndpoints.cookieHosts
    }

    private fun cookieKey(host: String) = "cookie.$host"

    companion object {
        private const val PREFS_FILE = "usage_widget_secure"
        private const val KEY_SNAPSHOT = "snapshot.json"
        @Volatile private var instance: SecureCookieStore? = null

        fun get(context: Context): SecureCookieStore {
            instance?.let { return it }
            return synchronized(this) {
                instance ?: SecureCookieStore(createPrefs(context.applicationContext)).also { instance = it }
            }
        }

        private fun createPrefs(context: Context): SharedPreferences {
            val masterKey = MasterKey.Builder(context)
                .setKeyScheme(MasterKey.KeyScheme.AES256_GCM)
                .build()
            return EncryptedSharedPreferences.create(
                context,
                PREFS_FILE,
                masterKey,
                EncryptedSharedPreferences.PrefKeyEncryptionScheme.AES256_SIV,
                EncryptedSharedPreferences.PrefValueEncryptionScheme.AES256_GCM
            )
        }

        private const val COOKIE_EXPIRY = "Expires=Thu, 01 Jan 1970 00:00:00 GMT; Max-Age=0"

        private val GOOGLE_WEBVIEW_COOKIE_TARGETS = listOf(
            "gemini.google.com" to "/",
            "gemini.google.com" to "/usage",
            "accounts.google.com" to "/",
            "accounts.google.com" to "/ServiceLogin",
            "accounts.google.com" to "/v3/signin",
            "accounts.google.com" to "/CheckCookie",
            "accounts.google.com" to "/CookieMismatch",
            "accounts.google.com" to "/o/oauth2",
            "www.google.com" to "/",
            "google.com" to "/",
            "myaccount.google.com" to "/"
        )

        private val GOOGLE_ACCOUNTS_KNOWN_COOKIES = listOf(
            "__Host-GAPS",
            "GAPS",
            "LSID",
            "__Host-1PLSID",
            "__Host-3PLSID",
            "ACCOUNT_CHOOSER",
            "SMSV",
            "LSC"
        )

        private val GOOGLE_DOMAIN_KNOWN_COOKIES = listOf(
            "SID",
            "HSID",
            "SSID",
            "APISID",
            "SAPISID",
            "__Secure-1PSID",
            "__Secure-3PSID",
            "__Secure-1PAPISID",
            "__Secure-3PAPISID",
            "__Secure-1PSIDTS",
            "__Secure-3PSIDTS",
            "__Secure-1PSIDCC",
            "__Secure-3PSIDCC",
            "OSID",
            "__Secure-OSID",
            "NID",
            "AEC",
            "SOCS",
            "SIDCC",
            "1P_JAR",
            "CONSENT"
        )

        private val GOOGLE_HOST_ONLY_COOKIES = setOf("OSID", "__Secure-OSID")

        private val GOOGLE_WEB_STORAGE_ORIGINS = listOf(
            "https://accounts.google.com",
            "https://gemini.google.com",
            "https://www.google.com",
            "https://google.com"
        )

        /**
         * WebView persists its own Google cookie jar across app restarts with proper `.google.com`,
         * `accounts.google.com`, `SameSite`, and `HttpOnly` scopes. Replaying `gemini.google.com`
         * cookies as host-only entries on startup duplicates `.google.com` cookies and causes
         * `accounts.google.com/CookieMismatch`.
         */
        fun shouldRestoreIntoWebView(provider: ProviderId): Boolean =
            provider != ProviderId.GEMINI && provider != ProviderId.GEMINI_WEB

        fun webViewSetCookieCommand(
            provider: ProviderId,
            host: String,
            name: String,
            value: String
        ): Pair<String, String> {
            if (provider == ProviderId.GEMINI_WEB) {
                val isHostOnly = name.startsWith("__Host-", ignoreCase = true) ||
                    GOOGLE_HOST_ONLY_COOKIES.any { it.equals(name, ignoreCase = true) }
                return if (isHostOnly) {
                    "https://gemini.google.com" to "$name=$value; Path=/; Secure"
                } else {
                    "https://google.com" to "$name=$value; Domain=.google.com; Path=/; Secure"
                }
            }
            return "https://$host" to "$name=$value; Path=/; Secure"
        }

        /**
         * Builds RFC 6265bis-compliant deletion commands for `CookieManager.setCookie`.
         * Respects `__Host-` (must have `Secure`, `Path=/`, no `Domain`) and `__Secure-`
         * (must have `Secure`) so Chromium does not silently ignore cookie expiry.
         */
        fun cookieClearCommands(
            host: String,
            name: String,
            path: String = "/",
            parentDomain: String? = null
        ): List<Pair<String, String>> {
            val cleanHost = host.removePrefix("www.")
            val normalizedPath = path.ifBlank { "/" }
            if (name.startsWith("__Host-", ignoreCase = true)) {
                return listOf("https://$host" to "$name=; Path=/; $COOKIE_EXPIRY; Secure")
            }
            val commands = linkedSetOf<Pair<String, String>>()
            val secureOnly = name.startsWith("__Secure-", ignoreCase = true)
            fun add(targetUrl: String, domainAttr: String?, targetPath: String) {
                val domainPart = if (domainAttr != null) " Domain=$domainAttr;" else ""
                commands += targetUrl to "$name=;$domainPart Path=$targetPath; $COOKIE_EXPIRY; Secure"
                if (!secureOnly) {
                    commands += targetUrl to "$name=;$domainPart Path=$targetPath; $COOKIE_EXPIRY"
                }
            }
            add("https://$host", null, normalizedPath)
            if (normalizedPath != "/") {
                add("https://$host", null, "/")
            }
            add("https://$host", ".$cleanHost", "/")
            if (!parentDomain.isNullOrBlank() && !cleanHost.equals(parentDomain, ignoreCase = true)) {
                add("https://$parentDomain", ".$parentDomain", "/")
            }
            return commands.toList()
        }

        fun cookieMap(header: String?): MutableMap<String, String> {
            val out = linkedMapOf<String, String>()
            if (header.isNullOrBlank()) return out
            header.split(';').forEach { part ->
                val trimmed = part.trim()
                if (trimmed.isEmpty() || !trimmed.contains('=')) return@forEach
                val name = trimmed.substringBefore('=').trim()
                val value = trimmed.substringAfter('=').trim()
                if (name.isNotEmpty()) out[name] = value
            }
            return out
        }

        fun mergeCookieHeaders(existing: String?, incoming: String): String {
            val map = cookieMap(existing)
            map.putAll(cookieMap(incoming))
            return map.entries.joinToString("; ") { "${it.key}=${it.value}" }
        }
    }
}
