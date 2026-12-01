package com.usagewidget.providers.gemini

import com.usagewidget.domain.ProviderSnapshot
import com.usagewidget.domain.UsageMeter
import kotlinx.serialization.json.*
import java.time.Instant
import java.time.OffsetDateTime

object GeminiUsageParser {
    const val FIVE_HOURS = 18_000_000L
    const val WEEK = 604_800_000L
    /** Antigravity's own quota call refused this sign-in: it predates the aicode scope. Signing in again adds it. */
    const val REAUTH_NOTICE = "Sign in again for Gemini's own 5-hour and weekly bars"
    fun obj(raw: String?): JsonObject = runCatching { Json.parseToJsonElement(raw ?: "{}").jsonObject }.getOrDefault(JsonObject(emptyMap()))
    fun text(obj: JsonObject?, key: String): String? = (obj?.get(key) as? JsonPrimitive)?.contentOrNull?.takeIf { it.isNotBlank() }
    fun plan(root: JsonObject): String? {
        val paid = root["paidTier"] as? JsonObject
        return text(paid, "name") ?: when (text(paid, "id")) {
            "g1-pro-tier" -> "Pro"
            "g1-ultra-tier" -> "Ultra"
            "g1-ultra-lite-tier" -> "Ultra Lite"
            else -> text(root["currentTier"] as? JsonObject, "name")
        }
    }

    /**
     * Antigravity's own quota RPC (aicode GetUserQuotaSummary, JSON+protobuf), the source of the
     * Settings > Models & Usage page. It alone carries the Gemini 5-hour pool. Rewritten into the
     * Cloud Code summary shape so [merge] handles both. Group: [buckets, name, about]. Bucket:
     * [id, label, window, remainingFraction, _, [resetEpochSeconds], message].
     */
    fun aicodeSummary(raw: String?, nowMs: Long): String? {
        val root = runCatching { Json.parseToJsonElement(raw ?: return null) }.getOrNull() ?: return null
        fun bucket(e: JsonElement): JsonObject? {
            val a = e as? JsonArray ?: return null
            val id = (a.getOrNull(0) as? JsonPrimitive)?.takeIf { it.isString }?.content ?: return null
            val window = (a.getOrNull(2) as? JsonPrimitive)?.takeIf { it.isString }?.content
            val duration = when (window) {
                "5h" -> FIVE_HOURS
                "weekly" -> WEEK
                else -> return null
            }
            val fraction = (a.getOrNull(3) as? JsonPrimitive)?.takeIf { !it.isString }?.doubleOrNull ?: return null
            val resetSec = ((a.getOrNull(5) as? JsonArray)?.getOrNull(0) as? JsonPrimitive)?.content?.toLongOrNull()
            val reset = resetSec?.let(Instant::ofEpochSecond)
            return buildJsonObject {
                put("bucketId", id)
                put("window", window)
                put("remainingFraction", fraction)
                // Antigravity reports full pools with a reset one window from each request.
                // The quota is valid, but there is no fixed countdown until the pool is used.
                if (reset != null && !(fraction == 1.0 && isOneWindowAhead(reset.toEpochMilli(), nowMs, duration))) {
                    put("resetTime", reset.toString())
                }
            }
        }
        val groups = mutableListOf<JsonObject>()
        fun walk(e: JsonElement) {
            val a = e as? JsonArray ?: return
            val buckets = (a.getOrNull(0) as? JsonArray)?.mapNotNull { bucket(it) }
            val name = (a.getOrNull(1) as? JsonPrimitive)?.takeIf { it.isString }?.content
            if (!buckets.isNullOrEmpty() && name != null) {
                groups += buildJsonObject { put("displayName", name); put("buckets", JsonArray(buckets)) }
            } else {
                a.forEach { walk(it) }
            }
        }
        walk(root)
        return if (groups.isEmpty()) null else buildJsonObject { put("groups", JsonArray(groups)) }.toString()
    }

    /** Prefer Antigravity, then daily and production Cloud Code. The first usable bucket wins. */
    fun merge(
        vararg summaries: String?,
        nowMs: Long = System.currentTimeMillis(),
        antigravity: String? = null
    ): List<UsageMeter> {
        val meters = linkedMapOf<String, UsageMeter>()
        val sources = sequenceOf(aicodeSummary(antigravity, nowMs) to false) +
            summaries.asSequence().map { it to true }
        for ((raw, filterPlaceholders) in sources) {
            val root = obj(raw)
            val groups = (root["groups"] ?: (root["response"] as? JsonObject)?.get("groups") ?: root["quotaGroups"]) as? JsonArray ?: continue
            val argonBucketCount = groups.filterIsInstance<JsonObject>().filter {
                val name = text(it, "displayName") ?: text(it, "name") ?: ""
                name.contains("Gemini 4", true) && name.contains("Argon", true)
            }.sumOf { (it["buckets"] as? JsonArray)?.size ?: 0 }
            for (group in groups.filterIsInstance<JsonObject>()) {
                val buckets = group["buckets"] as? JsonArray ?: continue
                val name = text(group, "displayName") ?: text(group, "name") ?: ""
                val argon = name.contains("Gemini 4", true) && name.contains("Argon", true)
                if (argon && (argonBucketCount != 1 || meters.values.any { it.id == "gemini.argon-weekly" })) continue
                for (bucket in buckets.filterIsInstance<JsonObject>()) {
                    val id = text(bucket, "bucketId") ?: continue
                    if (id in meters) continue
                    if (argon && id in listOf("gemini-5h", "gemini-weekly", "3p-5h", "3p-weekly")) continue
                    val title = when (id) {
                        "gemini-5h" -> "Gemini 5-hour"
                        "gemini-weekly" -> "Gemini weekly"
                        "3p-5h" -> "Third-party (Claude/GPT) 5-hour"
                        "3p-weekly" -> "Third-party (Claude/GPT) weekly"
                        else -> if (argon && buckets.size == 1 && text(bucket, "window") == "weekly") "Gemini 4 Argon weekly" else null
                    } ?: continue
                    val duration = if (title == "Gemini 4 Argon weekly") WEEK else if (id.endsWith("5h")) FIVE_HOURS else WEEK
                    val meterId = if (title == "Gemini 4 Argon weekly") "gemini.argon-weekly" else "gemini.$id"
                    meter(bucket, meterId, title, duration, nowMs, filterPlaceholders)?.let { meters[id] = it }
                }
            }
        }
        return meters.values.sortedBy {
            when (it.id) {
                "gemini.gemini-5h" -> 0
                "gemini.gemini-weekly" -> 1
                "gemini.argon-weekly" -> 2
                "gemini.3p-5h" -> 3
                "gemini.3p-weekly" -> 4
                else -> if (it.title.contains("Argon")) 2 else 5
            }
        }
    }

    /**
     * Production answers pools it has no live counter for with a placeholder: completely full,
     * resetting exactly one window from the moment of the request. The reset moves every time it
     * is asked, so it says nothing. (A real untouched pool comes back with no reset time instead.)
     * Seen 2026-11-30 on cloudcode-pa for every Gemini bucket while Antigravity showed 86% used.
     */
    fun isPlaceholder(fraction: Double, resetMs: Long?, nowMs: Long): Boolean {
        if (fraction < 1.0 || resetMs == null) return false
        return isOneWindowAhead(resetMs, nowMs, FIVE_HOURS) || isOneWindowAhead(resetMs, nowMs, WEEK)
    }

    private fun isOneWindowAhead(resetMs: Long, nowMs: Long, durationMs: Long): Boolean =
        kotlin.math.abs(resetMs - nowMs - durationMs) <= PLACEHOLDER_SLACK_MS

    private const val PLACEHOLDER_SLACK_MS = 5 * 60_000L

    private fun meter(
        obj: JsonObject,
        id: String,
        title: String,
        duration: Long,
        nowMs: Long,
        filterPlaceholders: Boolean = true
    ): UsageMeter? {
        if ("disabled" in obj && ((obj["disabled"] as? JsonPrimitive)?.let { !it.isString && it.booleanOrNull == false } != true)) return null
        val value = obj["remainingFraction"] as? JsonPrimitive ?: return null
        val fraction = value.doubleOrNull?.takeIf { !value.isString && it.isFinite() && it in 0.0..1.0 } ?: return null
        val resetNode = obj["resetTime"]
        val hasNonNullReset = resetNode != null && resetNode !is JsonNull
        val resetText = text(obj, "resetTime")
        val reset = resetText?.let { raw ->
            runCatching { OffsetDateTime.parse(raw).toInstant().toEpochMilli() }.getOrNull()
                ?: runCatching { Instant.parse(raw).toEpochMilli() }.getOrNull()
        }
        if (hasNonNullReset && reset == null) return null
        if (filterPlaceholders && isPlaceholder(fraction, reset, nowMs)) return null
        return UsageMeter(id, title, usedPercent = (1 - fraction) * 100, remainingPercent = fraction * 100,
            resetsAtEpochMs = reset, windowStartEpochMs = reset?.minus(duration), windowLengthMs = duration)
    }

    /**
     * Per-model quotas report whichever Gemini limit binds first, with that limit's reset. A reset
     * more than five hours out can only be the weekly window, so the meter is named from it.
     */
    fun models(raw: String?, nowMs: Long = System.currentTimeMillis()): UsageMeter? {
        val models = obj(raw)["models"] as? JsonObject ?: return null
        return models.mapNotNull { (key, value) ->
            val model = value as? JsonObject ?: return@mapNotNull null
            val id = key.lowercase()
            val name = text(model, "displayName") ?: return@mapNotNull null
            val internalId = text(model, "model") ?: key
            if (internalId in setOf("MODEL_CHAT_20706", "MODEL_CHAT_23310", "MODEL_GOOGLE_GEMINI_2_5_FLASH", "MODEL_GOOGLE_GEMINI_2_5_FLASH_THINKING", "MODEL_GOOGLE_GEMINI_2_5_FLASH_LITE", "MODEL_GOOGLE_GEMINI_2_5_PRO", "MODEL_PLACEHOLDER_M19", "MODEL_PLACEHOLDER_M9", "MODEL_PLACEHOLDER_M12", "MODEL_PLACEHOLDER_M421")) return@mapNotNull null
            if ((!id.startsWith("gemini-") && !name.startsWith("Gemini", true)) || listOf("image", "argon", "2.5", "placeholder", "internal").any { id.contains(it) }
                || name.contains("image", true) || name.contains("Argon", true) || (model["isInternal"] as? JsonPrimitive)?.booleanOrNull == true) return@mapNotNull null
            val quota = model["quotaInfo"] as? JsonObject ?: return@mapNotNull null
            val resetMs = text(quota, "resetTime")?.let { raw -> runCatching { Instant.parse(raw).toEpochMilli() }.getOrNull() }
            if (resetMs != null && resetMs - nowMs > FIVE_HOURS + PLACEHOLDER_SLACK_MS) {
                meter(quota, "gemini.gemini-weekly", "Gemini weekly", WEEK, nowMs)
            } else {
                meter(quota, "gemini.gemini-5h", "Gemini 5-hour", FIVE_HOURS, nowMs)
            }
        }.maxByOrNull { it.usedPercent ?: 0.0 }
    }
}

data class GeminiResponse(val status: Int, val body: String)

class GeminiQuotaClient(
    private val now: () -> Long = System::currentTimeMillis,
    /** Antigravity's own quota RPC. Null when not wired (tests of the Cloud Code path). */
    private val aicode: (() -> GeminiResponse)? = null,
    private val post: (String, String, String, Int) -> GeminiResponse
) {
    /** True when the token works but predates the aicode scope: signing in again adds the 5-hour pool. */
    var needsAicodeScope = false
        private set
    var authRejected = false
        private set
    fun fetch(): ProviderSnapshot? {
        fun request(host: String, method: String, body: String, timeout: Int = 10): GeminiResponse =
            runCatching { post(host, method, body, timeout) }.getOrDefault(GeminiResponse(0, "{}"))
        // Antigravity's own numbers first. Its refusal never counts as a rejected token: sign-ins
        // made before the aicode scope was requested get 403 here and still work below.
        val own = aicode?.let { call -> runCatching { call() }.getOrDefault(GeminiResponse(0, "")) }
        needsAicodeScope = own?.status == 403
        val ownSummary = own?.takeIf { it.status in 200..299 }?.body
        val load = request(PRODUCTION, "loadCodeAssist", "{}", 5)
        val metadata = GeminiUsageParser.obj(load.body.takeIf { load.status in 200..299 })
        val project = GeminiUsageParser.text(metadata, "cloudaicompanionProject")
        val body = if (project == null) "{}" else buildJsonObject { put("project", project) }.toString()
        val hosts = listOf(DAILY, PRODUCTION)
        val responses = hosts.map { request(it, "retrieveUserQuotaSummary", body) }.toMutableList()
        val answered = responses.filter { it.status != 0 }
        if (project != null && answered.isNotEmpty() && answered.all { it.status in listOf(401, 403) }) {
            responses.indices.forEach { i -> if (responses[i].status in listOf(401, 403)) responses[i] = request(hosts[i], "retrieveUserQuotaSummary", "{}") }
        }
        authRejected = responses.any { it.status in listOf(401, 403) }
        val summaries = responses.map { response -> response.body.takeIf { response.status in 200..299 } }
        val meters = GeminiUsageParser.merge(
            *summaries.toTypedArray(), nowMs = now(), antigravity = ownSummary
        ).toMutableList()
        if (meters.none { it.id in listOf("gemini.gemini-5h", "gemini.gemini-weekly") }) {
            // Daily first: it carries the live per-model counters; production answers placeholders.
            for (host in listOf(DAILY, PRODUCTION)) {
                val fallback = request(host, "fetchAvailableModels", "{}")
                authRejected = authRejected || fallback.status in listOf(401, 403)
                val meter = if (fallback.status in 200..299) GeminiUsageParser.models(fallback.body, now()) else null
                if (meter != null) { meters.add(0, meter); break }
            }
        }
        return if (meters.isEmpty()) null else ProviderSnapshot("gemini", "Gemini (Antigravity)", "OK", source = "cloud-code", planLabel = GeminiUsageParser.plan(metadata), meters = meters,
            notice = if (needsAicodeScope) GeminiUsageParser.REAUTH_NOTICE else null)
    }
    companion object {
        const val DAILY = "https://daily-cloudcode-pa.googleapis.com"
        const val PRODUCTION = "https://cloudcode-pa.googleapis.com"
        const val AICODE_QUOTA = "https://aicode.googleapis.com/\$rpc/google.gca.aicode.v1alpha.JetskiRemoteAgentProxyService/GetUserQuotaSummary"
    }
}
