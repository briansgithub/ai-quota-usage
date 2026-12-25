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
    /** Nothing happening: back off from 5 to 15 minutes. */
    IDLE,
    /** A coding agent is working (prompts at the dispatch hub) but the bars have not moved yet: every 3 minutes. */
    WARM,
    /** A bar went up recently: about as often as the bars move (1.5–5 minutes). */
    ACTIVE,
    /** The last fetch failed: 5, 10, 20, 30 minutes (429 starts at 15). */
    FAILING
}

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
 * about once per bar step (one percent of its fastest bar), never sooner than [FLOOR_MS] and never
 * later than [ACTIVE_MAX_MS]. When a coding agent starts working the provider is checked within a
 * minute and then every [WARM_MS] until a bar moves. With nothing happening it backs off to the
 * 15-minute baseline. Every interval gets ±20% random jitter plus up to 15 seconds.
 * Kept identical to Windows `AdaptiveRefresh`.
 */
object AdaptiveRefresh {
    const val FLOOR_MS = 90_000L
    const val WARM_MS = 3 * 60_000L
    const val ACTIVE_MAX_MS = 5 * 60_000L
    const val ACTIVE_WINDOW_MS = 15 * 60_000L
    const val IDLE_MIN_MS = 5 * 60_000L
    const val IDLE_MAX_MS = RefreshSchedule.INTERVAL_MS
    const val FAILURE_BASE_MS = 5 * 60_000L
    const val FAILURE_MAX_MS = 30 * 60_000L
    const val JITTER_FRACTION = 0.2
    const val JITTER_EXTRA_MS = 15_000L
    const val MIN_GAP_MS = 60_000L
    const val STEP_PERCENT = 1.0
    const val MIN_RISE_PERCENT = 0.5
    const val ONSET_DELAY_MS = 20_000L

    val ALL_PROVIDERS = listOf(ProviderId.CURSOR, ProviderId.OPENAI, ProviderId.GEMINI, ProviderId.CLAUDE, ProviderId.GEMINI_WEB, ProviderId.ALLMODELS)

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
            rise = max(rise, now - then)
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

    fun baseIntervalMs(c: ProviderCadence, nowMs: Long): Long = when (modeOf(c, nowMs)) {
        CadenceMode.FAILING -> {
            val start = if (c.rateLimited) IDLE_MAX_MS else FAILURE_BASE_MS
            min(FAILURE_MAX_MS, start shl min(c.failureStreak - 1, 6))
        }
        CadenceMode.ACTIVE -> if (c.percentPerMin <= 0) WARM_MS else
            (STEP_PERCENT / c.percentPerMin * 60_000.0).toLong().coerceIn(FLOOR_MS, ACTIVE_MAX_MS)
        CadenceMode.WARM -> WARM_MS
        CadenceMode.IDLE -> {
            val lastSign = max(c.lastRiseMs, c.lastActivityMs)
            if (lastSign <= 0) IDLE_MAX_MS else {
                val quiet = nowMs - lastSign
                when {
                    quiet < 30 * 60_000L -> IDLE_MIN_MS
                    quiet < 60 * 60_000L -> 2 * IDLE_MIN_MS
                    else -> IDLE_MAX_MS
                }
            }
        }
    }

    /** [baseMs] with ±[JITTER_FRACTION] and up to [JITTER_EXTRA_MS]; u1 and u2 in [0, 1). */
    fun jittered(baseMs: Long, u1: Double, u2: Double): Long {
        val scaled = baseMs * (1.0 + JITTER_FRACTION * (2.0 * u1 - 1.0)) + u2 * JITTER_EXTRA_MS
        return max(MIN_GAP_MS, scaled.toLong())
    }

    fun schedule(c: ProviderCadence, nowMs: Long, random: Random): ProviderCadence =
        c.copy(nextDueMs = nowMs + jittered(baseIntervalMs(c, nowMs), random.nextDouble(), random.nextDouble()))

    /** A coding agent for this provider was seen working at [atMs]; an idle provider is checked within a minute. */
    fun onActivity(c: ProviderCadence, atMs: Long, nowMs: Long, random: Random): ProviderCadence {
        if (atMs <= c.lastActivityMs) return c
        val wasIdle = modeOf(c, nowMs) == CadenceMode.IDLE
        val next = c.copy(lastActivityMs = atMs)
        if (!wasIdle) return next
        val soon = max(c.lastFetchMs + FLOOR_MS, nowMs + ONSET_DELAY_MS + (random.nextDouble() * ONSET_DELAY_MS).toLong())
        return next.copy(nextDueMs = if (c.nextDueMs <= 0) soon else min(c.nextDueMs, soon))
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
            result[p] = schedule(afterFetch(c, rise, outcome, if (updated) health.httpStatus else null, nowMs), nowMs, random)
        }
        return result
    }

    /** E.g. `Checking often: Claude ~1.5m, Codex ~3m`; null while all are idle. */
    fun describe(cadence: Map<ProviderId, ProviderCadence>, nowMs: Long): String? {
        val parts = cadence.entries
            .filter { modeOf(it.value, nowMs) == CadenceMode.ACTIVE || modeOf(it.value, nowMs) == CadenceMode.WARM }
            .sortedBy { baseIntervalMs(it.value, nowMs) }
            .map { "${SnapshotMerger.sectionsOf(it.key).first().title} ~${formatMinutes(baseIntervalMs(it.value, nowMs))}" }
        return if (parts.isEmpty()) null else "Checking often: " + parts.joinToString(", ")
    }

    fun formatMinutes(ms: Long): String {
        val halves = (ms / 30_000.0).roundToLong() / 2.0
        return (if (halves % 1.0 == 0.0) String.format(Locale.US, "%.0f", halves) else String.format(Locale.US, "%.1f", halves)) + "m"
    }

    private fun used(m: UsageMeter): Double? = m.usedPercent ?: m.remainingPercent?.let { 100.0 - it }
}
