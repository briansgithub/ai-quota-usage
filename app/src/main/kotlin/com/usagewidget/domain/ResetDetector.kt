package com.usagewidget.domain

enum class RestoredKind { FIVE_HOUR, WEEKLY }

enum class RestoredReason { RESET_TIME_PASSED, REMAINING_JUMP }

data class RestoredUsageEvent(
    val meterId: String,
    val group: String,
    val title: String,
    val kind: RestoredKind,
    val serviceLabel: String,
    val previousResetAt: Long?,
    val newRemaining: Double?,
    val previousRemaining: Double?,
    val reason: RestoredReason,
    val dedupeKey: String
)

data class GlobalResetEvent(
    val providerId: String,
    val meterId: String,
    val meterTitle: String,
    val scheduledResetAt: Long,
    val previousRemaining: Double,
    val newRemaining: Double,
    val dedupeKey: String
)

data class ManualResetGrantedEvent(
    val providerId: String,
    val addedCount: Int,
    val totalAvailable: Int,
    val creditTitle: String?,
    val expiresAtEpochMs: Long?,
    val dedupeKey: String
)

/**
 * Detects a 5-hour or weekly limit coming back from consecutive snapshots.
 *
 * A reset is a previous `resetsAt` that was still in the future at the last fetch
 * and has now passed, or remaining % jumping by at least [JUMP_THRESHOLD] points.
 * Cursor Models / plan reset collapse to one Cursor-plan event so the monthly
 * cycle does not fire three times. `cursor.other` is skipped for the same reason.
 */
object ResetDetector {
    const val JUMP_THRESHOLD = 15.0
    const val SCHEDULED_RESET_TOLERANCE_MS = 5L * 60 * 1000
    const val FULL_REMAINING_THRESHOLD = 99.5

    private val groups = listOf(
        "codex.five_hour",
        "codex.weekly",
        "claude.five_hour",
        "claude.weekly",
        "gemini_web.five_hour",
        "gemini_web.weekly",
        "grok.weekly",
        "cursor.plan"
    )

    fun detect(
        previous: UsageSnapshot,
        current: UsageSnapshot,
        nowMs: Long
    ): List<RestoredUsageEvent> {
        val prevMeters = flatten(previous)
        val currMeters = flatten(current)
        if (prevMeters.isEmpty() || currMeters.isEmpty()) return emptyList()

        val events = mutableListOf<RestoredUsageEvent>()
        for (group in groups) {
            val ids = meterIdsFor(group)
            val prev = ids.mapNotNull { prevMeters[it] }
            val curr = ids.mapNotNull { currMeters[it] }
            if (prev.isEmpty() || curr.isEmpty()) continue

            val resetPassed = prev.any { meter ->
                val resetAt = meter.resetsAtEpochMs ?: return@any false
                resetAt > previous.fetchedAtEpochMs && resetAt <= nowMs
            }
            val jumpedPair = ids.firstNotNullOfOrNull { id ->
                val before = remainingOf(prevMeters[id]) ?: return@firstNotNullOfOrNull null
                val after = remainingOf(currMeters[id]) ?: return@firstNotNullOfOrNull null
                if (after - before >= JUMP_THRESHOLD) Triple(id, before, after) else null
            }
            if (!resetPassed && jumpedPair == null) continue

            val representative = curr.first()
            val prevReset = prev.mapNotNull { it.resetsAtEpochMs }.minOrNull()
            val currReset = curr.mapNotNull { it.resetsAtEpochMs }.minOrNull()
            val cycleId = prevReset ?: currReset ?: hourBucket(nowMs)
            val remaining = jumpedPair?.third ?: remainingOf(representative)
            val previousRemaining = jumpedPair?.second ?: remainingOf(prev.first())
            events += RestoredUsageEvent(
                meterId = representative.id,
                group = group,
                title = titleFor(group),
                kind = kindFor(group),
                serviceLabel = serviceFor(group),
                previousResetAt = prevReset,
                newRemaining = remaining,
                previousRemaining = previousRemaining,
                reason = if (resetPassed) RestoredReason.RESET_TIME_PASSED else RestoredReason.REMAINING_JUMP,
                dedupeKey = "restored:$group:$cycleId"
            )
        }
        return events
    }

    fun notifyGroup(meterId: String): String? = when (meterId) {
        "openai.five_hour" -> "codex.five_hour"
        "openai.weekly" -> "codex.weekly"
        "claude.five_hour" -> "claude.five_hour"
        "claude.weekly" -> "claude.weekly"
        "gemini_web.five_hour" -> "gemini_web.five_hour"
        "gemini_web.weekly" -> "gemini_web.weekly"
        "cursor.grok_bot" -> "grok.weekly"
        "cursor.models", "cursor.plan_reset" -> "cursor.plan"
        else -> null
    }

    private fun meterIdsFor(group: String): List<String> = when (group) {
        "codex.five_hour" -> listOf("openai.five_hour")
        "codex.weekly" -> listOf("openai.weekly")
        "claude.five_hour" -> listOf("claude.five_hour")
        "claude.weekly" -> listOf("claude.weekly")
        "gemini_web.five_hour" -> listOf("gemini_web.five_hour")
        "gemini_web.weekly" -> listOf("gemini_web.weekly")
        "grok.weekly" -> listOf("cursor.grok_bot")
        "cursor.plan" -> listOf("cursor.models", "cursor.plan_reset")
        else -> emptyList()
    }

    private fun titleFor(group: String): String = when (group) {
        "codex.five_hour" -> "Codex 5-hour usage is back"
        "codex.weekly" -> "Codex weekly usage is back"
        "claude.five_hour" -> "Claude session usage is back"
        "claude.weekly" -> "Claude weekly usage is back"
        "gemini_web.five_hour" -> "Gemini Web 5-hour usage is back"
        "gemini_web.weekly" -> "Gemini Web weekly usage is back"
        "grok.weekly" -> "Grok Bot weekly usage is back"
        "cursor.plan" -> "Cursor usage is back"
        else -> "Usage is back"
    }

    private fun serviceFor(group: String): String = when (group) {
        "codex.five_hour", "codex.weekly" -> "Codex"
        "claude.five_hour", "claude.weekly" -> "Claude"
        "gemini_web.five_hour", "gemini_web.weekly" -> "Gemini Web"
        "grok.weekly" -> "Grok Bot"
        "cursor.plan" -> "Cursor"
        else -> "Usage"
    }

    private fun kindFor(group: String): RestoredKind =
        if (group == "codex.five_hour" || group == "claude.five_hour" || group == "gemini_web.five_hour") RestoredKind.FIVE_HOUR else RestoredKind.WEEKLY

    private fun flatten(snapshot: UsageSnapshot): Map<String, UsageMeter> {
        val out = linkedMapOf<String, UsageMeter>()
        snapshot.providers.forEach { provider ->
            provider.meters.forEach { meter -> out[meter.id] = meter }
        }
        return out
    }

    private fun remainingOf(meter: UsageMeter?): Double? = meter?.remainingAmount()

    private fun hourBucket(nowMs: Long): Long = nowMs / 3_600_000L * 3_600_000L

    fun detectGlobalResets(
        previous: UsageSnapshot,
        current: UsageSnapshot,
        nowMs: Long
    ): List<GlobalResetEvent> {
        val prevById = previous.providers.associateBy { it.id }
        val events = mutableListOf<GlobalResetEvent>()
        for (currProvider in current.providers) {
            val prevProvider = prevById[currProvider.id] ?: continue
            val prevAvailable = prevProvider.manualResets?.availableCreditCount ?: 0
            val currAvailable = currProvider.manualResets?.availableCreditCount ?: 0
            // Spending a banked manual reset credit restores usage early by user action, not a global reset.
            if (prevAvailable > currAvailable) continue

            val prevMeters = prevProvider.meters.associateBy { it.id }
            val prevPlanReset = prevMeters["cursor.plan_reset"]?.resetsAtEpochMs
            for (currMeter in currProvider.meters) {
                if (!currMeter.hasUsageBar || currMeter.isCapBar) continue
                val prevMeter = prevMeters[currMeter.id] ?: continue
                val prevRemaining = remainingOf(prevMeter) ?: continue
                val currRemaining = remainingOf(currMeter) ?: continue
                if (prevRemaining >= FULL_REMAINING_THRESHOLD || currRemaining < FULL_REMAINING_THRESHOLD) continue
                val prevReset = (prevMeter.resetsAtEpochMs
                    ?: if (currProvider.id == "cursor" && currMeter.id != "cursor.grok_bot") prevPlanReset else null)
                    ?: continue
                if (nowMs >= prevReset - SCHEDULED_RESET_TOLERANCE_MS) continue
                events += GlobalResetEvent(
                    providerId = currProvider.id,
                    meterId = currMeter.id,
                    meterTitle = currMeter.title,
                    scheduledResetAt = prevReset,
                    previousRemaining = prevRemaining,
                    newRemaining = currRemaining,
                    dedupeKey = "global-reset:${currMeter.id}:$prevReset"
                )
            }
        }
        return events
    }

    fun detectNewManualResets(
        previous: UsageSnapshot,
        current: UsageSnapshot,
        nowMs: Long
    ): List<ManualResetGrantedEvent> {
        val prevById = previous.providers.associateBy { it.id }
        val events = mutableListOf<ManualResetGrantedEvent>()
        for (currProvider in current.providers) {
            val currManuals = currProvider.manualResets ?: continue
            val currCount = currManuals.availableCreditCount
            if (currCount <= 0) continue
            val prevProvider = prevById[currProvider.id] ?: continue
            if (prevProvider.meters.isEmpty() && prevProvider.manualResets == null) continue

            val prevManuals = prevProvider.manualResets
            val prevCount = prevManuals?.availableCreditCount ?: 0
            val prevCredits = prevManuals?.credits.orEmpty().filter { it.isAvailable }
            val currCredits = currManuals.credits.filter { it.isAvailable }

            val remainingPrev = mutableMapOf<Pair<Long?, String>, Int>()
            prevCredits.forEach { credit ->
                val key = credit.expiresAtEpochMs to (credit.resetType ?: "")
                remainingPrev[key] = (remainingPrev[key] ?: 0) + 1
            }
            val newCredits = mutableListOf<ManualResetCredit>()
            currCredits.forEach { credit ->
                val key = credit.expiresAtEpochMs to (credit.resetType ?: "")
                val existing = remainingPrev[key] ?: 0
                if (existing > 0) remainingPrev[key] = existing - 1 else newCredits += credit
            }

            val countDelta = (currCount - prevCount).coerceAtLeast(0)
            val added = maxOf(
                countDelta,
                if (prevCredits.isNotEmpty() && currCredits.isNotEmpty()) newCredits.size else 0
            )
            if (added <= 0) continue

            val sample = newCredits.firstOrNull() ?: currCredits.maxByOrNull { it.expiresAtEpochMs ?: Long.MIN_VALUE }
            val expiriesKey = newCredits.mapNotNull { it.expiresAtEpochMs }.sorted().joinToString(",")
            val keySuffix = expiriesKey.ifEmpty { "$currCount:${sample?.expiresAtEpochMs ?: hourBucket(nowMs)}" }
            events += ManualResetGrantedEvent(
                providerId = currProvider.id,
                addedCount = added,
                totalAvailable = currCount,
                creditTitle = sample?.title,
                expiresAtEpochMs = sample?.expiresAtEpochMs,
                dedupeKey = "manual-reset-granted:${currProvider.id}:$keySuffix"
            )
        }
        return events
    }
}
