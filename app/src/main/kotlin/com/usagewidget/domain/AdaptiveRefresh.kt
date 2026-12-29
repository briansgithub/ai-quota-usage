package com.usagewidget.domain

import kotlinx.serialization.Serializable
import java.util.Locale
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToLong
import kotlin.random.Random

/** How often one provider is being checked right now. */
enum class CadenceMode {
    /** Nothing happening: back off along the provider's idle curve. */
    IDLE,
    /** A coding agent is working (prompts at the dispatch hub) but the bars have not moved yet. */
    WARM,
    /** A bar went up recently: about as often as the bars move. */
    ACTIVE,
    /** The last fetch failed: 5, 10, 20, 30 minutes (429 starts at 15). */
    FAILING
}

/**
 * Per-provider refresh bounds grounded in how each service's own usage page behaves:
 * fast when bars are moving or an agent is working, yet gentler than leaving the site open
 * (or respecting its frontend `staleTime` / Cloudflare sensitivity when idle).
 */
data class CadenceProfile(
    val floorMs: Long,
    val minGapMs: Long,
    val warmMs: Long,
    val activeMaxMs: Long,
    val idleMinMs: Long,
    val idleMidMs: Long,
    val idleMaxMs: Long,
    val onsetDelayMs: Long
)

/** Refresh state of one provider, saved in settings between worker runs. */
@Serializable
data class ProviderCadence(
    val lastFetchMs: Long = 0,
    /** Last fetch where one of the provider's bars went up. */
    val lastRiseMs: Long = 0,
    /** How fast the fastest bar is moving, in percent per minute (smoothed). */
    val percentPerMin: Double = 0.0,
    /** Last time a coding agent for this provider was seen working. */
    val lastActivityMs: Long = 0,
    val failureStreak: Int = 0,
    val rateLimited: Boolean = false,
    val nextDueMs: Long = 0
)

/**
 * Activity-driven refresh schedule, per provider. While a provider's quota is moving it is checked
 * about once per bar step (one percent of its fastest bar), clamped to that provider's
 * [CadenceProfile.floorMs]..[CadenceProfile.activeMaxMs]. When a coding agent starts working an
 * idle provider is checked within seconds and then every [CadenceProfile.warmMs] until a bar
 * moves; slow active checks are also pulled in when new activity arrives. With nothing happening it
 * backs off along the provider's idle curve. Every interval gets ±20% random jitter plus a small
 * random offset. Kept identical to Windows `AdaptiveRefresh`.
 */
object AdaptiveRefresh {
    const val ACTIVE_WINDOW_MS = 15 * 60_000L
    const val FAILURE_BASE_MS = 5 * 60_000L
    const val RATE_LIMIT_BASE_MS = RefreshSchedule.INTERVAL_MS
    const val FAILURE_MAX_MS = 30 * 60_000L
    const val JITTER_FRACTION = 0.2
    const val JITTER_EXTRA_MS = 15_000L
    const val STEP_PERCENT = 1.0
    const val MIN_RISE_PERCENT = 0.5
    const val CAP_MIN_RISE_PERCENT = 0.05

    val OPEN_AI_PROFILE = CadenceProfile(
        floorMs = 30_000L, minGapMs = 25_000L, warmMs = 45_000L, activeMaxMs = 2 * 60_000L,
        idleMinMs = 2 * 60_000L, idleMidMs = 4 * 60_000L, idleMaxMs = 5 * 60_000L, onsetDelayMs = 10_000L
    )
    val GEMINI_PROFILE = CadenceProfile(
        floorMs = 30_000L, minGapMs = 25_000L, warmMs = 45_000L, activeMaxMs = 2 * 60_000L,
        idleMinMs = 2 * 60_000L, idleMidMs = 4 * 60_000L, idleMaxMs = 6 * 60_000L, onsetDelayMs = 10_000L
    )
    val ALLMODELS_PROFILE = CadenceProfile(
        floorMs = 30_000L, minGapMs = 25_000L, warmMs = 60_000L, activeMaxMs = 2 * 60_000L,
        idleMinMs = 2 * 60_000L, idleMidMs = 4 * 60_000L, idleMaxMs = 5 * 60_000L, onsetDelayMs = 10_000L
    )
    val CURSOR_PROFILE = CadenceProfile(
        floorMs = 60_000L, minGapMs = 45_000L, warmMs = 90_000L, activeMaxMs = 150_000L,
        idleMinMs = 3 * 60_000L, idleMidMs = 5 * 60_000L, idleMaxMs = 6 * 60_000L, onsetDelayMs = 15_000L
    )
    val GEMINI_WEB_PROFILE = CadenceProfile(
        floorMs = 60_000L, minGapMs = 45_000L, warmMs = 2 * 60_000L, activeMaxMs = 3 * 60_000L,
        idleMinMs = 3 * 60_000L, idleMidMs = 5 * 60_000L, idleMaxMs = 6 * 60_000L, onsetDelayMs = 15_000L
    )
    val CLAUDE_PROFILE = CadenceProfile(
        floorMs = 60_000L, minGapMs = 50_000L, warmMs = 90_000L, activeMaxMs = 3 * 60_000L,
        idleMinMs = 5 * 60_000L, idleMidMs = 8 * 60_000L, idleMaxMs = 10 * 60_000L, onsetDelayMs = 15_000L
    )

    val ALL_PROVIDERS = listOf(ProviderId.CURSOR, ProviderId.OPENAI, ProviderId.GEMINI, ProviderId.CLAUDE, ProviderId.GEMINI_WEB, ProviderId.ALLMODELS)

    fun profileFor(provider: ProviderId): CadenceProfile = when (provider) {
        ProviderId.OPENAI -> OPEN_AI_PROFILE
        ProviderId.GEMINI -> GEMINI_PROFILE
        ProviderId.ALLMODELS -> ALLMODELS_PROFILE
        ProviderId.CURSOR -> CURSOR_PROFILE
        ProviderId.GEMINI_WEB -> GEMINI_WEB_PROFILE
        ProviderId.CLAUDE -> CLAUDE_PROFILE
    }

    /** The largest increase of any of the provider's bars between two fetches; 0 for none or a reset. */
    fun barRise(before: ProviderSnapshot?, after: ProviderSnapshot?): Double {
        if (before == null || after == null) return 0.0
        var rise = 0.0
        for (meter in after.meters) {
            val now = used(meter) ?: continue
            val old = before.meters.firstOrNull { it.id == meter.id } ?: continue
            val then = used(old) ?: continue
            val a = old.resetsAtEpochMs
            val b = meter.resetsAtEpochMs
            if (a != null && b != null && abs(a - b) > 10 * 60_000L) continue
            val delta = now - then
            if (delta <= 0.0) continue
            rise = when {
                meter.isCapBar -> {
                    if (delta >= CAP_MIN_RISE_PERCENT || meter.title != old.title) max(rise, max(delta, STEP_PERCENT))
                    else rise
                }
                kotlin.math.round(now) > kotlin.math.round(then) -> max(rise, max(delta, MIN_RISE_PERCENT))
                else -> max(rise, delta)
            }
        }
        return rise
    }

    fun modeOf(c: ProviderCadence, nowMs: Long): CadenceMode = when {
        c.failureStreak > 0 -> CadenceMode.FAILING
        c.lastRiseMs > 0 && nowMs - c.lastRiseMs <= ACTIVE_WINDOW_MS -> CadenceMode.ACTIVE
        c.lastActivityMs > 0 && nowMs - c.lastActivityMs <= ACTIVE_WINDOW_MS -> CadenceMode.WARM
        else -> CadenceMode.IDLE
    }

    fun afterFetch(c: ProviderCadence, rise: Double, outcome: FetchOutcome, httpStatus: Int?, nowMs: Long): ProviderCadence {
        if (outcome.isFailure) {
            return c.copy(
                lastFetchMs = nowMs,
                failureStreak = c.failureStreak + 1,
                rateLimited = outcome == FetchOutcome.HTTP && httpStatus == 429
            )
        }
        var rate = c.percentPerMin
        var lastRise = c.lastRiseMs
        if (rise >= MIN_RISE_PERCENT && c.lastFetchMs > 0 && nowMs > c.lastFetchMs) {
            val observed = rise / ((nowMs - c.lastFetchMs) / 60_000.0)
            rate = if (lastRise > 0 && nowMs - lastRise <= ACTIVE_WINDOW_MS && rate > 0) 0.5 * rate + 0.5 * observed else observed
            lastRise = nowMs
        } else if (rise >= MIN_RISE_PERCENT) {
            lastRise = nowMs
        } else if (lastRise > 0 && rate > 0 && nowMs > lastRise) {
            rate = min(rate, STEP_PERCENT / ((nowMs - lastRise) / 60_000.0))
        }
        return c.copy(lastFetchMs = nowMs, lastRiseMs = lastRise, percentPerMin = rate, failureStreak = 0, rateLimited = false)
    }

    fun baseIntervalMs(provider: ProviderId, c: ProviderCadence, nowMs: Long): Long =
        baseIntervalMs(profileFor(provider), c, nowMs)

    fun baseIntervalMs(profile: CadenceProfile, c: ProviderCadence, nowMs: Long): Long = when (modeOf(c, nowMs)) {
        CadenceMode.FAILING -> {
            val start = if (c.rateLimited) RATE_LIMIT_BASE_MS else FAILURE_BASE_MS
            min(FAILURE_MAX_MS, start shl min(c.failureStreak - 1, 6))
        }
        CadenceMode.ACTIVE -> if (c.percentPerMin <= 0) profile.warmMs else
            (STEP_PERCENT / c.percentPerMin * 60_000.0).toLong().coerceIn(profile.floorMs, profile.activeMaxMs)
        CadenceMode.WARM -> profile.warmMs
        CadenceMode.IDLE -> {
            val lastSign = max(c.lastRiseMs, c.lastActivityMs)
            if (lastSign <= 0) profile.idleMaxMs else {
                val quiet = nowMs - lastSign
                when {
                    quiet < 30 * 60_000L -> profile.idleMinMs
                    quiet < 60 * 60_000L -> profile.idleMidMs
                    else -> profile.idleMaxMs
                }
            }
        }
    }

    /** [baseMs] with ±[JITTER_FRACTION] and up to `min(JITTER_EXTRA_MS, baseMs / 4)`; u1 and u2 in [0, 1). */
    fun jittered(baseMs: Long, u1: Double, u2: Double, minGapMs: Long): Long {
        val extraMs = min(JITTER_EXTRA_MS, max(0L, baseMs / 4))
        val scaled = baseMs * (1.0 + JITTER_FRACTION * (2.0 * u1 - 1.0)) + u2 * extraMs
        return max(minGapMs, scaled.toLong())
    }

    fun schedule(provider: ProviderId, c: ProviderCadence, nowMs: Long, random: Random): ProviderCadence {
        val profile = profileFor(provider)
        val baseMs = baseIntervalMs(profile, c, nowMs)
        return c.copy(nextDueMs = nowMs + jittered(baseMs, random.nextDouble(), random.nextDouble(), profile.minGapMs))
    }

    /**
     * A coding agent for [provider] was seen working at [atMs]. Never overrides failure/429
     * backoff. If idle, the next check moves up to the provider's onset window; if already Warm or
     * slow-Active with [ProviderCadence.nextDueMs] farther out than [CadenceProfile.warmMs], pulls
     * it in so fresh bursts are caught quickly.
     */
    fun onActivity(provider: ProviderId, c: ProviderCadence, atMs: Long, nowMs: Long, random: Random): ProviderCadence {
        if (atMs <= c.lastActivityMs) return c
        val profile = profileFor(provider)
        val mode = modeOf(c, nowMs)
        val next = c.copy(lastActivityMs = atMs)
        if (mode == CadenceMode.FAILING) return next
        if (mode == CadenceMode.IDLE) {
            val soon = max(
                c.lastFetchMs + profile.floorMs,
                nowMs + profile.onsetDelayMs + (random.nextDouble() * profile.onsetDelayMs).toLong()
            )
            return next.copy(nextDueMs = if (c.nextDueMs <= 0) soon else min(c.nextDueMs, soon))
        }
        val warmCap = max(
            c.lastFetchMs + profile.floorMs,
            nowMs + jittered(profile.warmMs, random.nextDouble(), random.nextDouble(), profile.minGapMs)
        )
        return if (c.nextDueMs <= 0 || c.nextDueMs > warmCap) next.copy(nextDueMs = warmCap) else next
    }

    /** Feeds one round's results into the cadences of the providers it fetched and schedules each one's next check. */
    fun afterRound(
        cadence: Map<ProviderId, ProviderCadence>,
        before: UsageSnapshot,
        after: UsageSnapshot,
        fetched: Collection<ProviderId>,
        roundStartMs: Long,
        nowMs: Long,
        random: Random
    ): Map<ProviderId, ProviderCadence> {
        val result = cadence.toMutableMap()
        for (p in fetched) {
            val c = result[p] ?: ProviderCadence()
            val health = after.health(SnapshotMerger.sectionsOf(p).first())
            val updated = health.lastAttemptEpochMs >= roundStartMs
            val outcome = if (updated) health.outcomeEnum else FetchOutcome.NETWORK
            val rise = if (updated && outcome == FetchOutcome.SUCCESS) barRise(before.provider(p), after.provider(p)) else 0.0
            result[p] = schedule(p, afterFetch(c, rise, outcome, if (updated) health.httpStatus else null, nowMs), nowMs, random)
        }
        return result
    }

    /** E.g. `Checking often: Codex ~30s, Claude ~1.5m`; null while all are idle. */
    fun describe(cadence: Map<ProviderId, ProviderCadence>, nowMs: Long): String? {
        val parts = cadence.entries
            .filter { modeOf(it.value, nowMs) == CadenceMode.ACTIVE || modeOf(it.value, nowMs) == CadenceMode.WARM }
            .sortedBy { baseIntervalMs(it.key, it.value, nowMs) }
            .map { "${SnapshotMerger.sectionsOf(it.key).first().title} ~${formatInterval(baseIntervalMs(it.key, it.value, nowMs))}" }
        return if (parts.isEmpty()) null else "Checking often: " + parts.joinToString(", ")
    }

    fun formatInterval(ms: Long): String =
        if (ms < 60_000L) "${max(1L, (ms / 1_000.0).roundToLong())}s" else formatMinutes(ms)

    fun formatMinutes(ms: Long): String {
        val halves = (ms / 30_000.0).roundToLong() / 2.0
        return (if (halves % 1.0 == 0.0) String.format(Locale.US, "%.0f", halves) else String.format(Locale.US, "%.1f", halves)) + "m"
    }

    private fun used(m: UsageMeter): Double? = m.usedPercent ?: m.remainingPercent?.let { 100.0 - it }
}
