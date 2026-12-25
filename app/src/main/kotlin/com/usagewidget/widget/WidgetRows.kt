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

internal enum class WidgetStatusIcon {
    NONE,
    FIVE_HOUR,
    LONG_CALENDAR
}

internal sealed class WidgetRow {
    data class Heading(
        val title: String,
        val software: Boolean = false,
        val section: SoftwareSectionId? = null,
        val accessibilityLabel: String? = null,
        val statusIcon: WidgetStatusIcon = WidgetStatusIcon.NONE,
        val statusFirst: Boolean = false,
        val showStatusIcon: Boolean = false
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
        val expectedUsedPercent: Double? = null,
        val statusIcon: WidgetStatusIcon = WidgetStatusIcon.NONE,
        val statusFirst: Boolean = false,
        val showBrandIcon: Boolean = true,
        val showStatusIcon: Boolean = true,
        val isOtherPool: Boolean = false,
        val barTooltip: String = "",
        val otherTooltip: String? = null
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
        val creditMeterBySection = visible.associate { it.id to it.creditMeterId(nowMs) }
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
                    group.kind == LimitKind.SHORT ->
                        WidgetRow.Heading(HEADING_FIVE_HOUR_LIMITS, accessibilityLabel = HEADING_FIVE_HOUR_LIMITS)
                    group.kind == LimitKind.LONG ->
                        WidgetRow.Heading(HEADING_LONG_LIMITS, accessibilityLabel = HEADING_LONG_LIMITS)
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
                creditMeterId = filtered.creditMeterId(nowMs)
            )
        }
    }

    consolidateIconRails(this, groupByLimit)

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
    val softwareHeading = meters.isNotEmpty() || plan != null || headingCredits != null
    if (softwareHeading) {
        add(
            WidgetRow.Heading(
                title = headingCredits ?: "",
                software = true,
                section = section.id,
                accessibilityLabel = if (headingCredits == null) provider else "$provider $WIDGET_DELIMITER $headingCredits",
                statusFirst = groupKind != null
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
        val isActiveShort = isShort && LimitGrouping.isShortWindowActive(meter, nowMs)
        val statusIcon = when {
            groupKind != null -> WidgetStatusIcon.NONE
            isShort -> WidgetStatusIcon.FIVE_HOUR
            !meter.isCapBar -> WidgetStatusIcon.LONG_CALENDAR
            else -> WidgetStatusIcon.NONE
        }
        val otherPool = isOtherPoolMeter(meter.id)
        val displayTitle = when {
            otherPool -> ""
            meter.id == "cursor.models" -> ""
            else -> name
        }
        val pace = pacingByMeter[meter.id]
        val effectiveReset = effectiveResetAt(meter, nowMs)
        add(
            WidgetRow.Meter(
                section.id, meter, displayTitle, section.stale.isStale, softwareHeading,
                slackMs = pace?.slackMs,
                windowsNeeded = pace?.windowsNeeded,
                expectedUsedPercent = if (meter.isCapBar) null else PaceWindows.expectedUsedPercent(meter, nowMs, hours),
                statusIcon = statusIcon,
                statusFirst = groupKind != null,
                isOtherPool = otherPool,
                barTooltip = buildBarTooltip(section.id, meter, section.stale.isStale, isShort, isActiveShort, effectiveReset, pace),
                otherTooltip = if (otherPool) otherPoolTooltip(meter.id) else null
            )
        )
        // Put one caption beneath a run of bars with the same reset, in pace order.
        val nextReset = meters.getOrNull(index + 1)?.takeUnless { it.spentShortWindow }?.let { effectiveResetAt(it, nowMs) }
        if (effectiveReset != null && effectiveReset != nextReset) {
            add(WidgetRow.Reset(effectiveReset, indented = softwareHeading, credits = creditsForCaption))
            creditsForCaption = null
        }
    }
    if (plan != null) {
        add(WidgetRow.Reset(plan, label = "Plan", indented = softwareHeading, credits = credits.takeIf { creditMeterId == null }))
    }
}

private fun effectiveResetAt(meter: UsageMeter, nowMs: Long): Long? {
    val reset = meter.resetsAtEpochMs ?: return null
    if (!meter.isCapBar && LimitGrouping.classify(meter) == LimitKind.SHORT && !LimitGrouping.isShortWindowActive(meter, nowMs)) {
        return null
    }
    return reset
}

private fun SoftwareSection.creditMeterId(nowMs: Long): String? =
    listOfNotNull(weeklyMeterId(), fiveHourMeterId()).firstOrNull { id ->
        meters.any { it.id == id && effectiveResetAt(it, nowMs) != null }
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
    if (meter.id == com.usagewidget.providers.allmodels.AllmodelsMeterIds.CREDITS && meter.title.isNotBlank()) {
        return meter.title
    }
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
internal const val HEADING_FIVE_HOUR_LIMITS = "5hr Limits"
internal const val HEADING_LONG_LIMITS = "Long Limits"

internal fun isOtherPoolMeter(meterId: String): Boolean =
    meterId == "cursor.other" || meterId == "gemini.3p-5h" || meterId == "gemini.3p-weekly"

internal fun otherPoolTooltip(meterId: String): String = when (meterId) {
    "cursor.other" -> "Other models (non-Cursor)"
    else -> "3rd-party models (Claude / GPT)"
}

internal fun brandTooltip(section: SoftwareSectionId): String = when (section) {
    SoftwareSectionId.CURSOR -> "Cursor"
    SoftwareSectionId.GROK_BOT -> "Grok Bot (xAI)"
    SoftwareSectionId.CODEX -> "Codex (OpenAI)"
    SoftwareSectionId.CLAUDE -> "Claude (Anthropic)"
    SoftwareSectionId.GEMINI -> "Gemini (Antigravity)"
    SoftwareSectionId.GEMINI_WEB -> "Gemini (Web)"
    SoftwareSectionId.ALLMODELS -> "Allmodels"
}

internal fun statusIconTooltip(icon: WidgetStatusIcon): String? = when (icon) {
    WidgetStatusIcon.FIVE_HOUR -> "5-hour session"
    WidgetStatusIcon.LONG_CALENDAR -> "Long limit (weekly / monthly)"
    WidgetStatusIcon.NONE -> null
}

private fun buildBarTooltip(
    section: SoftwareSectionId,
    meter: UsageMeter,
    stale: Boolean,
    isShort: Boolean,
    isActiveShort: Boolean,
    effectiveReset: Long?,
    pace: com.usagewidget.domain.PacingResult?
): String {
    val pool = when (meter.id) {
        "cursor.models" -> "Cursor Models"
        "cursor.other" -> "Cursor Other models"
        "cursor.on_demand" -> "Cursor On-demand"
        "cursor.grok_bot" -> "Grok Bot Weekly"
        "cursor.grok_on_demand" -> "Grok Bot On-demand"
        "openai.five_hour" -> "Codex 5-hour"
        "openai.weekly" -> "Codex Weekly"
        "openai.thirty_day" -> "Codex 30-day"
        "openai.code_review" -> "Codex Code review"
        "claude.five_hour" -> "Claude 5-hour"
        "claude.weekly" -> "Claude Weekly"
        "claude.weekly_sonnet" -> "Claude Sonnet Weekly"
        "claude.weekly_opus" -> "Claude Opus Weekly"
        "gemini.gemini-5h" -> "Antigravity Gemini 5-hour"
        "gemini.gemini-weekly" -> "Antigravity Gemini Weekly"
        "gemini.3p-5h" -> "Antigravity 3rd-party 5-hour"
        "gemini.3p-weekly" -> "Antigravity 3rd-party Weekly"
        "gemini.argon-weekly" -> "Antigravity Argon Weekly"
        "gemini_web.five_hour" -> "Gemini Web 5-hour"
        "gemini_web.weekly" -> "Gemini Web Weekly"
        "allmodels.credits" -> listOf("Allmodels", meter.title).filter { it.isNotBlank() }.joinToString(" $WIDGET_DELIMITER ")
        else -> listOf(section.title, meter.title).filter { it.isNotBlank() }.joinToString(" ")
    }
    val parts = mutableListOf(pool)
    meter.displayUsedPercent?.let { pct ->
        parts += (if (stale) "~" else "") + "$pct% used"
    }
    if (isShort) {
        parts += if (isActiveShort) "Active" else "Idle"
    }
    pace?.let { parts += PacingPlanner.formatSlackWithWindows(it.slackMs, it.windowsNeeded) }
    effectiveReset?.let { parts += "Resets ${NyTime.formatResetTime(it)}" }
    return parts.joinToString(" $WIDGET_DELIMITER ")
}

private fun consolidateIconRails(rows: MutableList<WidgetRow>, groupByLimit: Boolean) {
    var lastBrand: SoftwareSectionId? = null
    var pendingHeadingIndex: Int? = null
    var i = 0
    while (i < rows.size) {
        when (val row = rows[i]) {
            is WidgetRow.Heading -> {
                if (!row.software) {
                    lastBrand = null
                    pendingHeadingIndex = null
                } else {
                    pendingHeadingIndex = i
                    if (!groupByLimit) {
                        lastBrand = row.section
                    }
                }
            }
            is WidgetRow.Meter -> {
                if (groupByLimit) {
                    val showBrand = row.section != lastBrand
                    lastBrand = row.section
                    val hIdx = pendingHeadingIndex
                    if (hIdx != null) {
                        val h = rows[hIdx] as WidgetRow.Heading
                        if (!showBrand && h.title.isEmpty()) {
                            rows.removeAt(hIdx)
                            i--
                        } else {
                            rows[hIdx] = h.copy(
                                statusIcon = WidgetStatusIcon.NONE,
                                statusFirst = true,
                                showStatusIcon = false
                            )
                        }
                        pendingHeadingIndex = null
                    }
                    rows[i] = row.copy(statusFirst = true, showStatusIcon = false, showBrandIcon = false)
                } else {
                    lastBrand = row.section
                    pendingHeadingIndex = null
                    val showStatus = row.statusIcon != WidgetStatusIcon.NONE
                    rows[i] = row.copy(statusFirst = false, showBrandIcon = false, showStatusIcon = showStatus)
                }
            }
            is WidgetRow.Reset -> {
                val hIdx = pendingHeadingIndex
                if (groupByLimit && hIdx != null) {
                    val h = rows[hIdx] as WidgetRow.Heading
                    rows[hIdx] = h.copy(statusFirst = true, statusIcon = WidgetStatusIcon.NONE, showStatusIcon = false)
                    pendingHeadingIndex = null
                }
            }
            else -> {}
        }
        i++
    }
}

private fun ManualResets.widgetCredits(): String? {
    val count = availableCreditCount
    if (count <= 0) return null
    val dates = availableExpiryTimes().map(NyTime::formatMonthDay)
    return if (dates.isEmpty()) "[$count]" else "[$count] ${dates.joinToString(", ")}"
}
