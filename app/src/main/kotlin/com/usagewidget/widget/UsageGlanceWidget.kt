package com.usagewidget.widget

import android.content.Context
import android.content.Intent
import android.util.Log
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.datastore.preferences.core.Preferences
import androidx.glance.GlanceId
import androidx.glance.GlanceModifier
import androidx.glance.GlanceTheme
import androidx.glance.Image
import androidx.glance.ImageProvider
import androidx.glance.LocalContext
import androidx.glance.LocalSize
import androidx.glance.currentState
import androidx.glance.action.clickable
import androidx.glance.appwidget.AndroidRemoteViews
import androidx.glance.appwidget.CircularProgressIndicator
import androidx.glance.appwidget.GlanceAppWidget
import androidx.glance.appwidget.SizeMode
import androidx.glance.appwidget.action.ActionCallback
import androidx.glance.appwidget.action.actionRunCallback
import androidx.glance.appwidget.action.actionStartActivity
import androidx.glance.appwidget.cornerRadius
import androidx.glance.appwidget.lazy.LazyColumn
import androidx.glance.appwidget.lazy.itemsIndexed
import androidx.glance.appwidget.provideContent
import androidx.glance.state.GlanceStateDefinition
import androidx.glance.state.PreferencesGlanceStateDefinition
import androidx.glance.background
import androidx.glance.color.ColorProvider
import androidx.glance.layout.Alignment
import androidx.glance.layout.Box
import androidx.glance.layout.ContentScale
import androidx.glance.layout.Column
import androidx.glance.layout.Row
import androidx.glance.layout.Spacer
import androidx.glance.layout.fillMaxSize
import androidx.glance.layout.fillMaxWidth
import androidx.glance.layout.height
import androidx.glance.layout.size
import androidx.glance.layout.padding
import androidx.glance.layout.wrapContentHeight
import androidx.glance.text.FontWeight
import androidx.glance.text.Text
import androidx.glance.text.TextStyle
import com.usagewidget.R
import com.usagewidget.MainActivity
import com.usagewidget.data.AppSettings
import com.usagewidget.data.UsageRepository
import com.usagewidget.domain.DisplayPreferences
import com.usagewidget.domain.LimitGrouping
import com.usagewidget.domain.ManualResets
import com.usagewidget.domain.NyTimeAgo
import com.usagewidget.domain.OnDemandDisplay
import com.usagewidget.domain.UsageRemaining
import com.usagewidget.domain.WidgetBars
import com.usagewidget.domain.PaceKind
import com.usagewidget.domain.PaceRates
import com.usagewidget.domain.PaceWindows
import com.usagewidget.domain.PacingPlanner
import com.usagewidget.domain.PacingPolicy
import com.usagewidget.domain.ProviderId
import com.usagewidget.domain.ProviderStatus
import com.usagewidget.domain.SoftwareSection
import com.usagewidget.domain.SoftwareSectionId
import com.usagewidget.domain.UsageMeter
import com.usagewidget.domain.UsageSections
import com.usagewidget.domain.UsageSnapshot
import com.usagewidget.refresh.UsageRefreshWorker
import com.usagewidget.util.NyTime

class UsageGlanceWidget : GlanceAppWidget() {
    override val stateDefinition: GlanceStateDefinition<*> = PreferencesGlanceStateDefinition

    override val sizeMode = SizeMode.Responsive(
        setOf(
            DpSize(180.dp, 110.dp),
            DpSize(250.dp, 180.dp),
            DpSize(300.dp, 260.dp),
            DpSize(300.dp, 360.dp)
        )
    )

    override suspend fun provideGlance(context: Context, id: GlanceId) {
        provideContent {
            val prefs = currentState<Preferences>()
            prefs[WidgetGlanceState.PUSHED_AT] // read so each push (settings change) recomposes
            val repository = UsageRepository.get(LocalContext.current)
            val snapshot = WidgetGlanceState.snapshotOf(prefs) ?: repository.snapshot.value
            val refreshing = WidgetGlanceState.showsSpinner(
                WidgetGlanceState.refreshingSince(prefs),
                System.currentTimeMillis(),
                repository.refreshing.value
            )
            GlanceTheme {
                WidgetContent(snapshot, refreshing)
            }
        }
    }
}

private val Chrome = ColorProvider(Color(0xFF141414), Color(0xFF141414))
private val Surface = ColorProvider(Color(0xFF1A1A1A), Color(0xFF1A1A1A))
private val TextOn = ColorProvider(Color(0xFFE8E8E8), Color(0xFFE8E8E8))
private val Muted = ColorProvider(Color(0xFF9A9A9A), Color(0xFF9A9A9A))
private val Warn = ColorProvider(Color(0xFFE08B6E), Color(0xFFE08B6E))
private val Amber = ColorProvider(Color(0xFFE6B84C), Color(0xFFE6B84C))
private val Orange = ColorProvider(Color(0xFFFF8A65), Color(0xFFFF8A65))
private val Bright = ColorProvider(Color(0xFFF5F5F5), Color(0xFFF5F5F5))

@Composable
private fun WidgetContent(snapshot: UsageSnapshot, refreshing: Boolean = false) {
    val context = LocalContext.current
    val size = LocalSize.current
    val compact = size.height < 160.dp
    val now = System.currentTimeMillis()
    val openApp = actionStartActivity(Intent(context, MainActivity::class.java))
    val openSettings = actionStartActivity(
        Intent(context, MainActivity::class.java).apply {
            putExtra(MainActivity.EXTRA_OPEN_SETTINGS, true)
            flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP
        }
    )
    val settings = AppSettings.get(context)
    val rows = widgetRowsFor(snapshot, settings.displayPreferences.value, settings.alertPreferencesValue().paceRates(), now)

    Column(
        modifier = GlanceModifier
            .fillMaxSize()
            .background(Chrome)
            .cornerRadius(20.dp)
            .padding(if (compact) 8.dp else 12.dp)
            .clickable(openApp)
    ) {
        Row(
            modifier = GlanceModifier.fillMaxWidth().wrapContentHeight(),
            verticalAlignment = Alignment.CenterVertically
        ) {
            Text(if (refreshing) "Refreshing…" else "Quota used", style = TextStyle(color = Muted, fontSize = 12.sp))
            Spacer(GlanceModifier.defaultWeight())
            // Both states are one Box with one child, so the header always has the same number of
            // views. Glance numbers views in order and the launcher only updates the list in
            // place (keeping its scroll position) while its view id is unchanged; a spinner that
            // added a view shifted the list's id, so every refresh rebuilt the list blank at the top.
            Box(GlanceModifier.size(32.dp), contentAlignment = Alignment.Center) {
                if (refreshing) {
                    // Indeterminate ProgressBar in the refresh button's place: the launcher animates
                    // it by itself, so it keeps spinning without further updates from the app.
                    CircularProgressIndicator(modifier = GlanceModifier.size(16.dp), color = Muted)
                } else {
                    Image(ImageProvider(R.drawable.ic_widget_refresh), "Refresh",
                        GlanceModifier.size(32.dp).clickable(actionRunCallback<RefreshAction>()).padding(7.dp))
                }
            }
            Image(ImageProvider(R.drawable.ic_widget_settings), "Widget settings",
                GlanceModifier.size(32.dp).clickable(openSettings).padding(7.dp))
        }
        Spacer(GlanceModifier.height(if (compact) 4.dp else 6.dp))
        LazyColumn(modifier = GlanceModifier.fillMaxWidth().defaultWeight()) {
            itemsIndexed(
                items = rows,
                itemId = { index, row -> row.stableId(index) }
            ) { _, row ->
                when (row) {
                    is WidgetRow.Heading -> GroupHeader(row.title, row.software)
                    is WidgetRow.Meter -> MeterGlanceRow(row, now, size.width)
                    is WidgetRow.Reset -> ResetCaption(row)
                    is WidgetRow.SignIn -> SignInRow(if (row.withSuffix) "${row.title} · Sign in" else row.title, row.providerId)
                    is WidgetRow.Message -> Text(row.text, style = TextStyle(color = Muted, fontSize = 12.sp))
                }
                Spacer(GlanceModifier.height(if (row is WidgetRow.Meter || compact) 3.dp else 5.dp))
            }
        }
    }
}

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
    data class Heading(val title: String, val software: Boolean = false) : WidgetRow()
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
        val meter: UsageMeter,
        val title: String,
        val stale: Boolean,
        val indented: Boolean,
        val slackMs: Long? = null,
        val windowsNeeded: Int? = null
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
    return widgetRows(sections, nowMs, display.groupByLimit, pacingSections = usage, rates = rates)
}

internal fun widgetRows(
    sections: List<SoftwareSection>,
    nowMs: Long = System.currentTimeMillis(),
    groupByLimit: Boolean = false,
    pacingSections: List<SoftwareSection> = sections,
    rates: PaceRates = PaceRates()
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
        for (group in LimitGrouping.group(visible, nowMs)) {
            val lengths = group.entries.flatMap { it.meters }.map(LimitGrouping::windowLengthMs).distinct()
            val window = when (lengths.singleOrNull()) {
                5L * 3_600_000 -> "5hr"
                24L * 3_600_000 -> "Daily"
                7L * 24 * 3_600_000 -> "Weekly"
                else -> null
            }
            if (group.entries.any { it.meters.isNotEmpty() }) add(WidgetRow.Heading(window ?: group.kind.title))
            for (entry in group.entries) {
                val section = sectionsById.getValue(entry.section.id)
                val creditMeter = creditMeterBySection[section.id]
                addSection(
                    section, entry.meters, window, entry.primary,
                    pacingByMeter = pacingByMeter,
                    creditMeterId = creditMeter,
                    showCredits = if (creditMeter == null) entry.primary else entry.meters.any { it.id == creditMeter }
                )
            }
        }
    } else {
        for ((section, filtered) in sections.zip(visible)) {
            addSection(
                section, filtered.meters, null, primary = true,
                pacingByMeter = pacingByMeter,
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
    pacingByMeter: Map<String, com.usagewidget.domain.PacingResult> = emptyMap(),
    creditMeterId: String?,
    showCredits: Boolean = true
) {
    val provider = section.id.title
    val names = meters.map { meter -> widgetMeterName(meter, provider, window) }
    val credits = if (showCredits) section.manualResets?.widgetCredits() else null
    val plan = if (primary) {
        section.meters.firstOrNull { it.id == "cursor.plan_reset" }?.resetsAtEpochMs?.takeUnless { at ->
            section.meters.any { (it.hasUsageBar || it.spentShortWindow) && it.resetsAtEpochMs == at }
        }
    } else null
    val headingCredits = credits.takeIf { creditMeterId == null && plan == null }
    val softwareHeading = meters.size > 1 || names.any { it.startsWith("3rd-party") } || meters.any { it.spentShortWindow } ||
        (meters.isEmpty() && plan != null) || headingCredits != null
    if (softwareHeading) {
        val heading = if (headingCredits == null) provider else "$provider $WIDGET_DELIMITER $headingCredits"
        add(WidgetRow.Heading(heading, software = true))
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
        val title = when {
            softwareHeading -> name.ifEmpty { if (section.id == SoftwareSectionId.GEMINI) "Google" else "All" }
            name.isEmpty() -> provider
            else -> "$provider $name"
        }
        val pace = pacingByMeter[meter.id]
        add(
            WidgetRow.Meter(
                meter, title, section.stale.isStale, softwareHeading,
                slackMs = pace?.slackMs,
                windowsNeeded = pace?.windowsNeeded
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
    else -> null
}

private fun SoftwareSection.weeklyMeterIds(): List<String> = when (id) {
    SoftwareSectionId.CODEX -> listOf("openai.weekly")
    SoftwareSectionId.CLAUDE -> listOf("claude.weekly")
    SoftwareSectionId.GEMINI -> listOf("gemini.gemini-weekly", "gemini.3p-weekly")
    else -> emptyList()
}

private fun SoftwareSection.fiveHourMeterId(): String? = when (id) {
    SoftwareSectionId.CODEX -> "openai.five_hour"
    SoftwareSectionId.CLAUDE -> "claude.five_hour"
    else -> null
}

private fun widgetMeterName(meter: UsageMeter, provider: String, window: String?): String {
    val label = WidgetBars.catalog.firstOrNull { it.meterId == meter.id }?.label ?: meter.title
    var name = label.replace("5-hour", "5hr", ignoreCase = true)
        .replace("Third-party", "3rd-party", ignoreCase = true)
        .removePrefix("$provider ").trim()
    if (window != null) {
        name = name.split(' ').filterNot { it.equals(window, ignoreCase = true) }.joinToString(" ")
        if (window == "5hr" && name == "Session") name = ""
    }
    return name
}

/** Quiet separator between values on one widget line (same as R.string.widget_delimiter). */
internal const val WIDGET_DELIMITER = "·"

private fun ManualResets.widgetCredits(): String? {
    val count = availableCreditCount
    if (count <= 0) return null
    val dates = availableExpiryTimes().map(NyTime::formatMonthDay)
    return if (dates.isEmpty()) "[$count]" else "[$count] ${dates.joinToString(", ")}"
}

@Composable
private fun GroupHeader(title: String, software: Boolean) {
    Text(
        text = title,
        modifier = GlanceModifier.padding(top = if (software) 1.dp else 4.dp),
        style = TextStyle(
            color = Bright,
            fontSize = if (software) 12.sp else 15.sp,
            fontWeight = FontWeight.Bold
        )
    )
}

@Composable
private fun ResetCaption(row: WidgetRow.Reset) {
    AndroidRemoteViews(
        remoteViews = ResetCountdown.remoteViews(LocalContext.current, row),
        modifier = GlanceModifier.fillMaxWidth().padding(start = if (row.indented) 8.dp else 0.dp)
    )
}

@Composable
private fun SignInRow(label: String, providerId: String) {
    val context = LocalContext.current
    val intent = Intent(context, MainActivity::class.java).apply {
        putExtra(MainActivity.EXTRA_SIGN_IN_PROVIDER, providerId)
        flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP
    }
    Row(
        modifier = GlanceModifier
            .fillMaxWidth()
            .background(Surface)
            .cornerRadius(10.dp)
            .padding(8.dp)
            .clickable(actionStartActivity(intent)),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Text(
            text = label,
            style = TextStyle(color = Warn, fontSize = 12.sp),
            modifier = GlanceModifier.defaultWeight()
        )
    }
}

@Composable
private fun MeterGlanceRow(row: WidgetRow.Meter, nowMs: Long, tileWidth: Dp) {
    val slack = row.slackMs
    val inlineSlack = tileWidth >= 250.dp
    Column(modifier = GlanceModifier.fillMaxWidth().padding(start = if (row.indented) 8.dp else 0.dp)) {
        Row(modifier = GlanceModifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Text(
                text = row.title,
                style = TextStyle(color = TextOn, fontSize = 13.sp),
                modifier = GlanceModifier.defaultWeight()
            )
            if (slack != null && inlineSlack) SlackLabel(slack, row.windowsNeeded, GlanceModifier.padding(end = 8.dp))
            Text(
                text = (if (row.stale) "~" else "") + "${row.meter.displayUsedPercent}%",
                style = TextStyle(color = if (row.stale) Amber else TextOn, fontSize = 13.sp)
            )
        }
        Spacer(GlanceModifier.height(2.dp))
        GlancePaceBar(row.meter, nowMs, tileWidth)
        if (slack != null && !inlineSlack) SlackLabel(slack, row.windowsNeeded, GlanceModifier.padding(top = 2.dp))
    }
}

@Composable
private fun SlackLabel(slackMs: Long, windowsNeeded: Int?, modifier: GlanceModifier) {
    val color = when {
        slackMs <= PacingPolicy.CRITICAL_SLACK_MS -> Orange
        slackMs <= PacingPolicy.TIGHT_SLACK_MS -> Amber
        else -> Muted
    }
    Text(PacingPlanner.formatSlackWithWindows(slackMs, windowsNeeded), modifier = modifier, style = TextStyle(color = color, fontSize = 11.sp))
}

@Composable
private fun GlancePaceBar(
    meter: UsageMeter,
    nowMs: Long,
    tileWidth: Dp
) {
    val context = LocalContext.current
    val density = context.resources.displayMetrics.density
    val widthPx = (tileWidth.value * density).toInt().coerceAtLeast(8)
    val heightPx = (7f * density).toInt().coerceAtLeast(4)
    val used = meter.usedAmount() ?: 0.0
    val expected = if (meter.isCapBar) null else PaceWindows.expectedUsedPercent(meter, nowMs)
    val bitmap = PaceBarBitmap.render(used, expected, widthPx, heightPx, meter)
    Image(
        provider = ImageProvider(bitmap),
        contentDescription = meter.usedLabel() ?: "usage",
        modifier = GlanceModifier.fillMaxWidth().height(7.dp),
        contentScale = ContentScale.FillBounds
    )
}

class RefreshAction : ActionCallback {
    override suspend fun onAction(
        context: Context,
        glanceId: GlanceId,
        parameters: androidx.glance.action.ActionParameters
    ) {
        UsageRefreshWorker.enqueueExpedited(context)
        // Spinner at once, before the worker starts; quick (a state write and a redraw).
        runCatching { WidgetPublisher.showRefreshing(context) }
            .onFailure { Log.w(WidgetPublisher.TAG, "widget spinner on tap failed", it) }
    }
}
