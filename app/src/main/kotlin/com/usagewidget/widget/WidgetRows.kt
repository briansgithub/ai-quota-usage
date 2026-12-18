package com.usagewidget.widget

import com.usagewidget.domain.DisplayPreferences
import com.usagewidget.domain.LimitGrouping
import com.usagewidget.domain.LimitKind
import com.usagewidget.domain.ManualResets
import com.usagewidget.domain.NyTimeAgo
import com.usagewidget.domain.OnDemandDisplay
import com.usagewidget.domain.PaceKind
import com.usagewidget.domain.PaceRates
import com.usagewidget.domain.PaceWindows
import com.usagewidget.domain.UsableHours
import com.usagewidget.domain.PacingPlanner
import com.usagewidget.domain.ProviderId
import com.usagewidget.domain.ProviderStatus
import com.usagewidget.domain.SoftwareSection
import com.usagewidget.domain.SoftwareSectionId
import com.usagewidget.domain.UsageMeter
import com.usagewidget.domain.UsageRemaining
import com.usagewidget.domain.UsageSections
import com.usagewidget.domain.UsageSnapshot
import com.usagewidget.domain.WidgetBars
import com.usagewidget.util.NyTime

internal fun updatedAgoLabel(
    snapshot: UsageSnapshot,
    sections: List<SoftwareSection>,
    nowMs: Long,
    compact: Boolean
): String {
    val lastSuccess = sections.maxOf { it.health.lastSuccessEpochMs }
    val epoch = when {
        lastSuccess > 0L -> lastSuccess
        snapshot.fetchedAtEpochMs > 0L -> snapshot.fetchedAtEpochMs
        else -> 0L
    }
    if (epoch <= 0L) return if (compact) "—" else "updated —"
    val ago = NyTimeAgo.format(epoch, nowMs)
    return if (compact) ago else "updated $ago"
}

internal sealed class WidgetRow {
    data class Heading(
        val title: String,
        val software: Boolean = false,
        val section: SoftwareSectionId? = null,
        val accessibilityLabel: String? = null
    ) : WidgetRow()
    data class Reset(
        val at: Long,
        val label: String? = null,
        val indented: Boolean = false,
        val credits: String? = null
    ) : WidgetRow() {
        val title: String
            get() = listOfNotNull(label, NyTime.formatResetTime(at)).joinToString(" ")
    }
    data class Meter(
        val section: SoftwareSectionId,
        val meter: UsageMeter,
        val title: String,
        val stale: Boolean,
        val indented: Boolean,
        val slackMs: Long? = null,
        val windowsNeeded: Int? = null,
        /** Even-pace marker position; null for spending caps and unknown windows. */
        val expectedUsedPercent: Double? = null
    ) : WidgetRow()
    data class SignIn(val title: String, val providerId: String, val withSuffix: Boolean = true) : WidgetRow()
    data class Message(val text: String) : WidgetRow()

    fun stableId(index: Int): Long = when (this) {
        is Heading -> 100L + index
        is Reset -> 500L + index
        is Meter -> 200L + meter.id.hashCode()
        is SignIn -> 300L + title.hashCode()
        is Message -> 400L + index
    }
}

/**
 * Everything the widget lists, from [snapshot] and the display settings: on-demand toggles,
 * per-bar visibility, software order, the usage-left filter, then [widgetRows] layout. The
 * in-app preview calls this too, so it always matches the home-screen widget.
 */
internal fun widgetRowsFor(
    snapshot: UsageSnapshot,
    display: DisplayPreferences,
    rates: PaceRates,
    nowMs: Long = System.currentTimeMillis()
): List<WidgetRow> {
    val usage = UsageSections.from(snapshot, nowMs)
    val sections = UsageRemaining.apply(
        WidgetBars.apply(
            OnDemandDisplay.apply(
                usage,
                showCursor = display.showCursorOnDemand,
                showGrok = display.showGrokOnDemand
            ),
            display.hiddenWidgetBars,
            display.widgetSectionOrder
        ),
        enabled = display.onlyUsageRemaining,
        dropSpentCards = true,
        keepResetTimes = display.keepResetTimes
    )
    return widgetRows(
        sections, nowMs, display.groupByLimit, pacingSections = usage, rates = rates,
        shortLimitsFirst = display.shortLimitsFirst
    )
}

internal fun widgetRows(
    sections: List<SoftwareSection>,
    nowMs: Long = System.currentTimeMillis(),
    groupByLimit: Boolean = false,
    pacingSections: List<SoftwareSection> = sections,
    rates: PaceRates = PaceRates(),
    shortLimitsFirst: Boolean = false
): List<WidgetRow> = buildList {
    val visible = sections.map { section -> section.copy(meters = section.meters.filter { it.hasUsageBar || it.spentShortWindow }) }
    val pacingByMeter = pacingSections.flatMap { section ->
        section.weeklyMeterIds().mapNotNull { weeklyId ->
            val pacing = PacingPlanner.forWeeklyMeter(section, weeklyId, nowMs, rates)
                ?.takeIf { it.kind == PaceKind.FIVE_AND_WEEKLY } ?: return@mapNotNull null
            weeklyId to pacing
        }
    }.toMap()
    if (groupByLimit) {
        val creditMeterBySection = visible.associate { it.id to it.creditMeterId() }
        val sectionsById = sections.associateBy { it.id }
        for (group in LimitGrouping.group(visible, nowMs, shortLimitsFirst, rates.usableHours)) {
            val groupMeters = group.entries.flatMap { it.meters }
            val lengths = groupMeters.map(LimitGrouping::windowLengthMs).distinct()
            val window = when (lengths.singleOrNull()) {
                5L * 3_600_000 -> "5hr"
                24L * 3_600_000 -> "Daily"
                7L * 24 * 3_600_000 -> "Weekly"
                else -> null
            }
            if (groupMeters.isNotEmpty()) {
                val heading = when {
                    group.kind == LimitKind.SHORT && window == "Daily" ->
                        WidgetRow.Heading("Daily", accessibilityLabel = "Daily limits")
                    group.kind == LimitKind.SHORT -> {
                        val anyActive = groupMeters.any { LimitGrouping.isShortWindowActive(it, nowMs) }
                        WidgetRow.Heading(
                            title = if (anyActive) EMOJI_ACTIVE_FIVE_HOUR else EMOJI_IDLE_FIVE_HOUR,
                            accessibilityLabel = if (anyActive) "5-hour limits (active)" else "5-hour limits"
                        )
                    }
                    group.kind == LimitKind.LONG ->
                        WidgetRow.Heading(EMOJI_LONG_LIMIT, accessibilityLabel = "Long limits")
                    else ->
                        WidgetRow.Heading(group.kind.title, accessibilityLabel = group.kind.title)
                }
                add(heading)
            }
            for (entry in group.entries) {
                val section = sectionsById.getValue(entry.section.id)
                val creditMeter = creditMeterBySection[section.id]
                addSection(
                    section, entry.meters, window, entry.primary,
                    groupKind = group.kind,
                    pacingByMeter = pacingByMeter,
                    nowMs = nowMs,
                    hours = rates.usableHours,
                    creditMeterId = creditMeter,
                    showCredits = if (creditMeter == null) entry.primary else entry.meters.any { it.id == creditMeter }
                )
            }
        }
    } else {
        for ((section, filtered) in sections.zip(visible)) {
            addSection(
                section, filtered.meters, null, primary = true,
                groupKind = null,
                pacingByMeter = pacingByMeter,
                nowMs = nowMs,
                hours = rates.usableHours,
                creditMeterId = filtered.creditMeterId()
            )
        }
    }

    val signInProviders = mutableSetOf<ProviderId>()
    for (section in visible) {
        when {
            section.status == ProviderStatus.UNSIGNED || section.status == ProviderStatus.NEEDS_SIGN_IN -> {
                if (signInProviders.add(section.signInProvider)) {
                    val title = if (section.signInProvider == ProviderId.CURSOR) "Cursor" else section.id.title
                    add(WidgetRow.SignIn(title, section.signInProvider.wireName))
                }
            }
            section.notice != null && section.status == ProviderStatus.OK ->
                add(WidgetRow.SignIn(section.notice, section.signInProvider.wireName, withSuffix = false))
            section.meters.isEmpty() && section.status == ProviderStatus.ERROR ->
                add(WidgetRow.Message("${section.id.title} unavailable"))
            section.meters.isEmpty() && section.status == ProviderStatus.LOADING ->
                add(WidgetRow.Message("${section.id.title} loading"))
        }
    }
    if (isEmpty()) add(WidgetRow.Message("No visible limits"))
}

private fun MutableList<WidgetRow>.addSection(
    section: SoftwareSection,
    meters: List<UsageMeter>,
    window: String?,
    primary: Boolean,
    groupKind: LimitKind?,
    pacingByMeter: Map<String, com.usagewidget.domain.PacingResult> = emptyMap(),
    nowMs: Long,
    hours: UsableHours,
    creditMeterId: String?,
    showCredits: Boolean = true
) {
    val provider = section.id.title
    val names = meters.map { meter -> widgetMeterName(meter, provider, window, groupKind) }
    val credits = if (showCredits) section.manualResets?.widgetCredits() else null
    val plan = if (primary) {
        section.meters.firstOrNull { it.id == "cursor.plan_reset" }?.resetsAtEpochMs?.takeUnless { at ->
            section.meters.any { (it.hasUsageBar || it.spentShortWindow) && it.resetsAtEpochMs == at }
        }
    } else null
    val headingCredits = credits.takeIf { creditMeterId == null && plan == null }
    val softwareHeading = meters.any { it.spentShortWindow } ||
        (meters.isEmpty() && plan != null) || headingCredits != null
    if (softwareHeading) {
        add(
            WidgetRow.Heading(
                title = headingCredits ?: "",
                software = true,
                section = section.id,
                accessibilityLabel = if (headingCredits == null) provider else "$provider $WIDGET_DELIMITER $headingCredits"
            )
        )
    }

    var creditsForCaption: String? = null
    meters.forEachIndexed { index, meter ->
        val name = names[index]
        if (meter.id == creditMeterId) creditsForCaption = credits
        if (meter.spentShortWindow) {
            // Spent 5-hour window with "only usage remaining": no bar, just when it frees up.
            meter.resetsAtEpochMs?.let {
                add(WidgetRow.Reset(it, label = name.ifEmpty { null }, indented = true, credits = creditsForCaption))
            }
            creditsForCaption = null
            return@forEachIndexed
        }
        val isShort = !meter.isCapBar && LimitGrouping.classify(meter) == LimitKind.SHORT
        val title = when {
            isShort -> {
                val emoji = if (LimitGrouping.isShortWindowActive(meter, nowMs)) EMOJI_ACTIVE_FIVE_HOUR else EMOJI_IDLE_FIVE_HOUR
                listOfNotNull(name.ifEmpty { null }, emoji).joinToString(" ")
            }
            groupKind == null && !meter.isCapBar -> {
                listOfNotNull(EMOJI_LONG_LIMIT, name.ifEmpty { null }).joinToString(" ")
            }
            else -> name
        }
        val pace = pacingByMeter[meter.id]
        add(
            WidgetRow.Meter(
                section.id, meter, title, section.stale.isStale, softwareHeading,
                slackMs = pace?.slackMs,
                windowsNeeded = pace?.windowsNeeded,
                expectedUsedPercent = if (meter.isCapBar) null else PaceWindows.expectedUsedPercent(meter, nowMs, hours)
            )
        )
        val reset = meter.resetsAtEpochMs
        // Put one caption beneath a run of bars with the same reset, in pace order.
        if (reset != null && reset != meters.getOrNull(index + 1)?.takeUnless { it.spentShortWindow }?.resetsAtEpochMs) {
            add(WidgetRow.Reset(reset, indented = softwareHeading, credits = creditsForCaption))
            creditsForCaption = null
        }
    }
    if (plan != null) {
        add(WidgetRow.Reset(plan, label = "Plan", indented = softwareHeading, credits = credits.takeIf { creditMeterId == null }))
    }
}

private fun SoftwareSection.creditMeterId(): String? =
    listOfNotNull(weeklyMeterId(), fiveHourMeterId()).firstOrNull { id ->
        meters.any { it.id == id && it.resetsAtEpochMs != null }
    }

private fun SoftwareSection.weeklyMeterId(): String? = when (id) {
    SoftwareSectionId.CODEX -> "openai.weekly"
    SoftwareSectionId.CLAUDE -> "claude.weekly"
    SoftwareSectionId.GEMINI_WEB -> "gemini_web.weekly"
    else -> null
}

private fun SoftwareSection.weeklyMeterIds(): List<String> = when (id) {
    SoftwareSectionId.CODEX -> listOf("openai.weekly")
    SoftwareSectionId.CLAUDE -> listOf("claude.weekly")
    SoftwareSectionId.GEMINI -> listOf("gemini.gemini-weekly", "gemini.3p-weekly")
    SoftwareSectionId.GEMINI_WEB -> listOf("gemini_web.weekly")
    else -> emptyList()
}

private fun SoftwareSection.fiveHourMeterId(): String? = when (id) {
    SoftwareSectionId.CODEX -> "openai.five_hour"
    SoftwareSectionId.CLAUDE -> "claude.five_hour"
    SoftwareSectionId.GEMINI_WEB -> "gemini_web.five_hour"
    else -> null
}

private fun widgetMeterName(
    meter: UsageMeter,
    provider: String,
    window: String?,
    groupKind: LimitKind?
): String {
    val label = WidgetBars.catalog.firstOrNull { it.meterId == meter.id }?.label ?: meter.title
    var name = label.replace("5-hour", "5hr", ignoreCase = true)
        .replace("Third-party", "3rd-party", ignoreCase = true)
        .replace("Other models", "Other", ignoreCase = true)
        .removePrefix("$provider ").trim()
    val stripWindow = window ?: when (groupKind) {
        LimitKind.SHORT -> "5hr"
        LimitKind.LONG -> "Weekly"
        else -> when {
            meter.isCapBar -> null
            LimitGrouping.classify(meter) == LimitKind.SHORT -> "5hr"
            else -> "Weekly"
        }
    }
    if (stripWindow != null) {
        name = name.split(' ').filterNot { it.equals(stripWindow, ignoreCase = true) }.joinToString(" ")
        if (stripWindow == "5hr" && name == "Session") name = ""
    }
    return name.trim()
}

/** Quiet separator between values on one widget line (same as R.string.widget_delimiter). */
internal const val WIDGET_DELIMITER = "·"
internal const val EMOJI_ACTIVE_FIVE_HOUR = "⏱️"
internal const val EMOJI_IDLE_FIVE_HOUR = "🕔"
internal const val EMOJI_LONG_LIMIT = "📅"

private fun ManualResets.widgetCredits(): String? {
    val count = availableCreditCount
    if (count <= 0) return null
    val dates = availableExpiryTimes().map(NyTime::formatMonthDay)
    return if (dates.isEmpty()) "[$count]" else "[$count] ${dates.joinToString(", ")}"
}
