package com.usagewidget.ui.dashboard

import com.usagewidget.refresh.AdaptiveRefreshScheduler
import com.usagewidget.domain.AdaptiveRefresh
import androidx.compose.ui.platform.LocalContext
import androidx.compose.foundation.Image
import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.ShowChart
import androidx.compose.material.icons.outlined.Analytics
import androidx.compose.material.icons.outlined.KeyboardArrowDown
import androidx.compose.material.icons.outlined.KeyboardArrowUp
import androidx.compose.material.icons.outlined.NotificationsNone
import androidx.compose.material.icons.outlined.OpenInFull
import androidx.compose.material.icons.outlined.Refresh
import androidx.compose.material.icons.outlined.Settings
import androidx.compose.material.icons.outlined.Warning
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.PlainTooltip
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TooltipBox
import androidx.compose.material3.TooltipDefaults
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.material3.pulltorefresh.PullToRefreshDefaults
import androidx.compose.material3.pulltorefresh.rememberPullToRefreshState
import androidx.compose.material3.rememberTooltipState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.repeatOnLifecycle
import com.usagewidget.R
import com.usagewidget.domain.DisplayPreferences
import com.usagewidget.domain.NyTimeAgo
import com.usagewidget.domain.PaceRates
import com.usagewidget.domain.PacingPlanner
import com.usagewidget.domain.PacingPolicy
import com.usagewidget.domain.ProviderId
import com.usagewidget.domain.ProviderStatus
import com.usagewidget.domain.ResetEmphasis
import com.usagewidget.domain.ResetUrgency
import com.usagewidget.domain.SoftwareSection
import com.usagewidget.domain.SoftwareSectionId
import com.usagewidget.domain.StaleSeverity
import com.usagewidget.domain.UsageSections
import com.usagewidget.domain.UsageSnapshot
import com.usagewidget.refresh.NotificationIcons
import com.usagewidget.ui.history.UsageHistoryPanel
import com.usagewidget.ui.settings.DisplaySettings
import com.usagewidget.ui.theme.CursorBar
import com.usagewidget.ui.theme.CursorChrome
import com.usagewidget.ui.theme.CursorMuted
import com.usagewidget.ui.theme.CursorSurface
import com.usagewidget.ui.theme.CursorText
import com.usagewidget.ui.theme.StaleAmber
import com.usagewidget.ui.theme.StaleAmberBg
import com.usagewidget.ui.theme.StaleRed
import com.usagewidget.ui.theme.StaleRedBg
import com.usagewidget.util.NyTime
import com.usagewidget.widget.PaceBarBitmap
import com.usagewidget.widget.ResetCountdown
import com.usagewidget.widget.WIDGET_DELIMITER
import com.usagewidget.widget.WidgetRow
import com.usagewidget.widget.brandTooltip
import com.usagewidget.widget.statusIconTooltip
import com.usagewidget.widget.widgetRowsFor
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/**
 * The dashboard keeps widget settings alongside a preview using the same rows
 * ([widgetRowsFor]) and bar renderer ([PaceBarBitmap]) as the home screen.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun DashboardScreen(
    viewModel: DashboardViewModel,
    onSignIn: (ProviderId) -> Unit,
    onOpenHistory: () -> Unit,
    onOpenAnalytics: () -> Unit,
    onOpenDiagnostics: () -> Unit,
    settingsOpen: Boolean,
    onSettingsChange: (Boolean) -> Unit
) {
    val snapshot by viewModel.snapshot.collectAsStateWithLifecycle()
    val refreshing by viewModel.refreshing.collectAsStateWithLifecycle()
    val nextRefreshAt by viewModel.nextRefreshAtEpochMs.collectAsStateWithLifecycle()
    val alerts by viewModel.alertPreferences.collectAsStateWithLifecycle()
    val display by viewModel.displayPreferences.collectAsStateWithLifecycle()
    val historyRevision by viewModel.historyRevision.collectAsStateWithLifecycle()
    val scroll = rememberScrollState()
    val scope = rememberCoroutineScope()
    var settingsExpanded by rememberSaveable { mutableStateOf(false) }
    val pullToRefreshState = rememberPullToRefreshState()
    LaunchedEffect(settingsOpen) {
        if (settingsOpen) {
            settingsExpanded = true
            scroll.scrollTo(0)
            onSettingsChange(false)
        }
    }

    Scaffold(
        containerColor = CursorChrome,
        topBar = {
            TopAppBar(
                title = { Text("Usage") },
                actions = {
                    RefreshAction(refreshing = refreshing, onRefresh = viewModel::refresh)
                    IconButton(onClick = onOpenHistory) {
                        Icon(Icons.AutoMirrored.Outlined.ShowChart, contentDescription = "Usage over time graph")
                    }
                    IconButton(onClick = onOpenAnalytics) {
                        Icon(Icons.Outlined.Analytics, contentDescription = "Token efficiency analytics")
                    }
                    IconButton(onClick = {
                        settingsExpanded = true
                        scope.launch { scroll.animateScrollTo(0) }
                    }) {
                        Icon(Icons.Outlined.Settings, contentDescription = stringResource(R.string.open_widget_settings))
                    }
                    IconButton(onClick = onOpenDiagnostics) {
                        Icon(Icons.Outlined.NotificationsNone, contentDescription = "Alerts and diagnostics")
                    }
                },
                colors = TopAppBarDefaults.topAppBarColors(
                    containerColor = CursorChrome,
                    titleContentColor = CursorText,
                    actionIconContentColor = CursorText
                )
            )
        }
    ) { padding ->
        PullToRefreshBox(
            isRefreshing = refreshing,
            onRefresh = { if (!refreshing) viewModel.refresh() },
            state = pullToRefreshState,
            indicator = {
                if (!refreshing) {
                    PullToRefreshDefaults.Indicator(
                        state = pullToRefreshState,
                        isRefreshing = false,
                        modifier = Modifier.align(Alignment.TopCenter)
                    )
                }
            },
            modifier = Modifier
                .fillMaxSize()
                .padding(padding)
        ) {
            val now = System.currentTimeMillis()
            val sections = UsageSections.from(snapshot, now)
            Column(
                modifier = Modifier
                    .fillMaxSize()
                    .verticalScroll(scroll)
                    .padding(16.dp),
                verticalArrangement = Arrangement.spacedBy(12.dp)
            ) {
                Card {
                    WidgetSettingsHeader(
                        expanded = settingsExpanded,
                        onClick = { settingsExpanded = !settingsExpanded }
                    )
                    if (settingsExpanded) {
                        DisplaySettings(
                            display = display,
                            onShowCursorOnDemand = viewModel::setShowCursorOnDemand,
                            onShowGrokOnDemand = viewModel::setShowGrokOnDemand,
                            onOnlyUsageRemaining = viewModel::setOnlyUsageRemaining,
                            onKeepResetTimes = viewModel::setKeepResetTimes,
                            onGroupByLimit = viewModel::setGroupByLimit,
                            onShortLimitsFirst = viewModel::setShortLimitsFirst,
                            excludeOvernightHours = alerts.excludeOvernightHours,
                            onExcludeOvernightHours = viewModel::setExcludeOvernightHours,
                            onWidgetBar = viewModel::setWidgetBarVisible,
                            onMoveWidgetSection = viewModel::moveWidgetSection
                        )
                    }
                }
                StatusLines(snapshot, sections, nextRefreshAt, now)
                Text(
                    "WIDGET PREVIEW",
                    color = CursorBar,
                    style = MaterialTheme.typography.labelMedium,
                    fontWeight = FontWeight.SemiBold,
                    letterSpacing = 0.8.sp
                )
                WidgetPreview(
                    snapshot = snapshot,
                    display = display,
                    rates = alerts.paceRates(),
                    onSignIn = { wire -> ProviderId.entries.firstOrNull { it.wireName == wire }?.let(onSignIn) }
                )
                Card {
                    UsageHistoryPanel(
                        pointsLoader = viewModel::historyPoints,
                        revision = historyRevision,
                        nowMs = now,
                        chartHeight = 200.dp,
                        showSummaryTable = false,
                        headerAction = {
                            IconButton(
                                onClick = onOpenHistory,
                                modifier = Modifier.size(28.dp)
                            ) {
                                Icon(
                                    Icons.Outlined.OpenInFull,
                                    contentDescription = "Expand usage graph",
                                    tint = CursorMuted,
                                    modifier = Modifier.size(16.dp)
                                )
                            }
                        }
                    )
                }
                Card {
                    Accounts(sections, onSignIn = onSignIn, onSignOut = viewModel::signOut)
                    TextButton(onClick = onOpenDiagnostics) { Text("Alerts and diagnostics") }
                }
                Text(
                    text = "Numbers come from each site’s own usage page using your sign-in cookie. Endpoints are undocumented and can break.",
                    style = MaterialTheme.typography.bodySmall,
                    color = CursorMuted
                )
                Spacer(Modifier.height(24.dp))
            }
        }
    }
}

@Composable
private fun WidgetSettingsHeader(expanded: Boolean, onClick: () -> Unit) {
    val expansion = stringResource(if (expanded) R.string.widget_settings_expanded else R.string.widget_settings_collapsed)
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .heightIn(min = 48.dp)
            .semantics { stateDescription = expansion }
            .clickable(role = Role.Button, onClick = onClick),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Text(
            stringResource(R.string.widget_settings),
            modifier = Modifier.weight(1f),
            style = MaterialTheme.typography.titleLarge,
            color = CursorText
        )
        Icon(
            if (expanded) Icons.Outlined.KeyboardArrowUp else Icons.Outlined.KeyboardArrowDown,
            contentDescription = null,
            tint = CursorText
        )
    }
}

@Composable
private fun RefreshAction(refreshing: Boolean, onRefresh: () -> Unit) {
    if (refreshing) {
        val label = stringResource(R.string.refreshing_usage)
        Box(modifier = Modifier.size(48.dp), contentAlignment = Alignment.Center) {
            CircularProgressIndicator(
                modifier = Modifier.size(24.dp).semantics {
                    contentDescription = label
                    liveRegion = LiveRegionMode.Polite
                },
                color = CursorBar,
                strokeWidth = 2.dp
            )
        }
    } else {
        IconButton(onClick = onRefresh) {
            Icon(Icons.Outlined.Refresh, contentDescription = stringResource(R.string.refresh))
        }
    }
}

@Composable
private fun Card(content: @Composable () -> Unit) {
    Column(
        Modifier.fillMaxWidth().clip(RoundedCornerShape(16.dp)).background(CursorSurface).padding(16.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp)
    ) { content() }
}

/** One row per sign-in (Grok Bot shares Cursor's), with the buttons the old cards had. */
@Composable
private fun Accounts(
    sections: List<SoftwareSection>,
    onSignIn: (ProviderId) -> Unit,
    onSignOut: (ProviderId) -> Unit
) {
    val byProvider = sections.filter { it.id != SoftwareSectionId.GROK_BOT }.associateBy { it.signInProvider }
    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        Text(
            "ACCOUNTS",
            color = CursorBar,
            style = MaterialTheme.typography.labelMedium,
            fontWeight = FontWeight.SemiBold,
            letterSpacing = 0.8.sp
        )
        byProvider.forEach { (provider, section) ->
            val signedIn = section.status != ProviderStatus.UNSIGNED && section.status != ProviderStatus.NEEDS_SIGN_IN
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Column(Modifier.weight(1f)) {
                    Text(accountName(provider), color = CursorText, style = MaterialTheme.typography.titleSmall)
                    Text(
                        accountStatus(section),
                        color = if (section.status == ProviderStatus.OK) CursorMuted else StaleAmber,
                        style = MaterialTheme.typography.bodySmall,
                        maxLines = 1
                    )
                }
                OutlinedButton(onClick = { onSignIn(provider) }, modifier = Modifier.heightIn(min = 36.dp)) {
                    Text(if (signedIn) "Re-auth" else "Sign in")
                }
                if (signedIn) {
                    OutlinedButton(onClick = { onSignOut(provider) }, modifier = Modifier.heightIn(min = 36.dp)) {
                        Text("Sign out")
                    }
                }
            }
        }
    }
}

private fun accountName(provider: ProviderId): String = when (provider) {
    ProviderId.CURSOR -> "Cursor + Grok Bot"
    ProviderId.OPENAI -> "Codex (ChatGPT)"
    ProviderId.CLAUDE -> "Claude"
    ProviderId.GEMINI -> "Gemini (Antigravity)"
    ProviderId.GEMINI_WEB -> "Gemini (Web)"
}

private fun accountStatus(section: SoftwareSection): String = when (section.status) {
    ProviderStatus.OK -> listOfNotNull("Signed in", section.subtitle, section.notice).joinToString(" · ")
    ProviderStatus.UNSIGNED -> "Not signed in"
    ProviderStatus.NEEDS_SIGN_IN -> "Sign-in expired"
    ProviderStatus.LOADING -> "Loading…"
    ProviderStatus.ERROR -> section.error ?: "Could not load usage"
}

@Composable
private fun StatusLines(snapshot: UsageSnapshot, sections: List<SoftwareSection>, nextRefreshAt: Long, now: Long) {
    val stale = sections.filter {
        it.stale.isStale &&
            it.health.signedIn &&
            it.status != ProviderStatus.UNSIGNED &&
            it.status != ProviderStatus.NEEDS_SIGN_IN
    }
    if (stale.isNotEmpty()) {
        val worst = stale.maxBy { if (it.stale.severity == StaleSeverity.RED) 1 else 0 }
        val red = worst.stale.severity == StaleSeverity.RED
        Row(
            Modifier.fillMaxWidth().clip(RoundedCornerShape(12.dp))
                .background(if (red) StaleRedBg else StaleAmberBg).padding(12.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            val tint = if (red) StaleRed else StaleAmber
            Icon(Icons.Outlined.Warning, contentDescription = null, tint = tint)
            Text(
                "Stale data on ${worst.id.title}" + (worst.stale.shortReason?.let { " · $it" } ?: ""),
                color = tint,
                style = MaterialTheme.typography.bodyMedium
            )
        }
    }
    Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
        Text(
            if (snapshot.fetchedAtEpochMs <= 0L) "Not updated yet"
            else "Updated ${NyTimeAgo.format(snapshot.fetchedAtEpochMs, now)} · ${NyTime.formatAbsolute(snapshot.fetchedAtEpochMs)}",
            style = MaterialTheme.typography.bodySmall,
            color = CursorMuted
        )
        NextRefreshLabel(nextRefreshAt)
        val context = LocalContext.current
        val cadenceNote = remember(nextRefreshAt, now / 60_000L) {
            val active = AdaptiveRefreshScheduler.signedInProviders(context).toSet()
            AdaptiveRefresh.describe(AdaptiveRefreshScheduler.cadence(context).filterKeys { it in active }, now)
        }
        if (cadenceNote != null) {
            Text(cadenceNote, style = MaterialTheme.typography.bodySmall, color = CursorMuted.copy(alpha = 0.45f))
        }
    }
}

private val WidgetChrome = Color(0xFF141414)
private val WidgetSurface = Color(0xFF1A1A1A)
private val WidgetText = Color(0xFFE8E8E8)
private val WidgetMuted = Color(0xFF9A9A9A)
private val WidgetDelimiter = Color(0xFF5C5C5C)
private val WidgetWarn = Color(0xFFE08B6E)
private val WidgetAmber = Color(0xFFE6B84C)
private val WidgetOrange = Color(0xFFFF8A65)
private val WidgetBright = Color(0xFFF5F5F5)

/** Compose mirror of the home-screen widget rows built by [com.usagewidget.widget.UsageWidgetViews]. */
@Composable
private fun WidgetPreview(
    snapshot: UsageSnapshot,
    display: DisplayPreferences,
    rates: PaceRates,
    onSignIn: (String) -> Unit
) {
    val clock = remember { mutableLongStateOf(System.currentTimeMillis()) }
    val rows = remember(snapshot, display, rates, clock.longValue) {
        widgetRowsFor(snapshot, display, rates, clock.longValue)
    }
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val resets = rows.filterIsInstance<WidgetRow.Reset>().map { it.at }
    LaunchedEffect(lifecycle, snapshot, resets) {
        lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
            while (true) {
                val now = System.currentTimeMillis()
                clock.longValue = now
                val next = ResetCountdown.nextTransition(resets.asSequence(), now) ?: break
                delay(next - now)
            }
        }
    }
    Column(
        Modifier.fillMaxWidth().clip(RoundedCornerShape(20.dp)).background(WidgetChrome).padding(12.dp)
    ) {
        Text("Quota used", color = WidgetMuted, fontSize = 12.sp)
        Spacer(Modifier.height(6.dp))
        val hasAnyOther = rows.any { it is WidgetRow.Meter && it.isOtherPool }
        val barStartDp = if (hasAnyOther) 69.dp else 46.dp
        rows.forEachIndexed { index, row ->
            when (row) {
                is WidgetRow.Heading -> {
                    val topPad = when {
                        row.software -> 2.dp
                        index > 0 -> 14.dp
                        else -> 2.dp
                    }
                    Row(
                        modifier = Modifier
                            .padding(top = topPad)
                            .semantics {
                                (row.accessibilityLabel ?: row.title).takeIf { it.isNotEmpty() }?.let {
                                    contentDescription = it
                                }
                            },
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        row.section?.let { section ->
                            Image(
                                painter = painterResource(NotificationIcons.brandDrawable(section)),
                                contentDescription = section.title,
                                modifier = Modifier.size(18.dp)
                            )
                            if (row.title.isNotEmpty()) Spacer(Modifier.width(6.dp))
                        }
                        if (row.title.isNotEmpty()) {
                            Text(
                                row.title,
                                color = WidgetBright,
                                fontSize = if (row.software) 12.sp else 14.sp,
                                fontWeight = FontWeight.Bold
                            )
                        }
                    }
                }
                is WidgetRow.Meter -> {
                    val prev = rows.getOrNull(index - 1)
                    val extraTop = prev != null && prev !is WidgetRow.Heading && row.statusFirst && row.showStatusIcon
                    PreviewMeter(row, hasAnyOther, barStartDp, extraTop)
                }
                is WidgetRow.Reset -> PreviewReset(row, clock.longValue, barStartDp)
                is WidgetRow.SignIn -> Text(
                    if (row.withSuffix) "${row.title} · Sign in" else row.title,
                    modifier = Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(WidgetSurface)
                        .clickable { onSignIn(row.providerId) }.padding(8.dp),
                    color = WidgetWarn,
                    fontSize = 12.sp
                )
                is WidgetRow.Message -> Text(row.text, color = WidgetMuted, fontSize = 12.sp)
            }
            Spacer(Modifier.height(if (row is WidgetRow.Meter) 4.dp else 5.dp))
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun PreviewHelpTip(
    tip: String?,
    modifier: Modifier = Modifier,
    content: @Composable () -> Unit
) {
    if (tip.isNullOrEmpty()) {
        Box(modifier) { content() }
    } else {
        TooltipBox(
            positionProvider = TooltipDefaults.rememberPlainTooltipPositionProvider(),
            tooltip = {
                PlainTooltip(
                    containerColor = WidgetChrome,
                    contentColor = WidgetText
                ) {
                    Text(tip, fontSize = 11.sp)
                }
            },
            state = rememberTooltipState(),
            modifier = modifier
        ) {
            content()
        }
    }
}

@Composable
private fun PreviewMeter(
    row: WidgetRow.Meter,
    hasAnyOther: Boolean,
    barStartDp: androidx.compose.ui.unit.Dp,
    extraTop: Boolean = false
) {
    val brandRes = if (row.showBrandIcon) NotificationIcons.brandDrawable(row.section) else null
    val statusRes = if (row.showStatusIcon) NotificationIcons.statusDrawable(row.statusIcon) else null
    val outerRes = if (row.statusFirst) statusRes else brandRes
    val innerRes = if (row.statusFirst) brandRes else statusRes
    val outerTip = if (row.statusFirst) statusIconTooltip(row.statusIcon) else brandTooltip(row.section)
    val innerTip = if (row.statusFirst) brandTooltip(row.section) else statusIconTooltip(row.statusIcon)

    Column(
        Modifier
            .fillMaxWidth()
            .padding(top = if (extraTop) 4.dp else 0.dp)
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            if (outerRes != null) {
                PreviewHelpTip(outerTip) {
                    Image(
                        painter = painterResource(outerRes),
                        contentDescription = outerTip,
                        modifier = Modifier.size(18.dp)
                    )
                }
                Spacer(Modifier.width(5.dp))
            } else {
                Spacer(Modifier.width(23.dp))
            }
            if (innerRes != null) {
                PreviewHelpTip(innerTip) {
                    Image(
                        painter = painterResource(innerRes),
                        contentDescription = innerTip,
                        modifier = Modifier.size(18.dp)
                    )
                }
                Spacer(Modifier.width(5.dp))
            } else {
                Spacer(Modifier.width(23.dp))
            }
            if (row.isOtherPool) {
                PreviewHelpTip(row.otherTooltip) {
                    Image(
                        painter = painterResource(NotificationIcons.OTHER_MODELS_ICON),
                        contentDescription = row.otherTooltip,
                        modifier = Modifier.size(18.dp)
                    )
                }
                Spacer(Modifier.width(5.dp))
            } else if (hasAnyOther) {
                Spacer(Modifier.width(23.dp))
            }
            PreviewHelpTip(row.barTooltip.ifEmpty { row.meter.usedLabel() }, modifier = Modifier.weight(1f)) {
                BoxWithConstraints(Modifier.fillMaxWidth().height(9.dp)) {
                    val density = LocalDensity.current
                    val widthPx = with(density) { maxWidth.roundToPx() }.coerceAtLeast(8)
                    val heightPx = with(density) { 9.dp.roundToPx() }.coerceAtLeast(4)
                    val meter = row.meter
                    val used = meter.usedAmount() ?: 0.0
                    val expected = row.expectedUsedPercent
                    val bitmap = remember(meter, expected, widthPx, heightPx) {
                        PaceBarBitmap.render(used, expected, widthPx, heightPx, meter).asImageBitmap()
                    }
                    Image(
                        bitmap,
                        contentDescription = row.barTooltip.ifEmpty { meter.usedLabel() },
                        modifier = Modifier.fillMaxSize(),
                        contentScale = ContentScale.FillBounds
                    )
                }
            }
            Spacer(Modifier.width(5.dp))
            Text(
                (if (row.stale) "~" else "") + "${row.meter.displayUsedPercent}%",
                color = if (row.stale) WidgetAmber else WidgetText,
                fontSize = 12.sp,
                maxLines = 1,
                textAlign = TextAlign.End,
                modifier = Modifier.width(36.dp)
            )
        }
        if (row.title.isNotEmpty()) {
            Text(
                row.title,
                color = WidgetMuted,
                fontSize = 10.5.sp,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.padding(start = barStartDp, top = 1.dp)
            )
        }
        row.slackMs?.let { slack ->
            val color = when {
                slack <= PacingPolicy.CRITICAL_SLACK_MS -> WidgetOrange
                slack <= PacingPolicy.TIGHT_SLACK_MS -> WidgetAmber
                else -> WidgetMuted
            }
            Text(
                PacingPlanner.formatSlackWithWindows(slack, row.windowsNeeded),
                color = color,
                fontSize = 11.sp,
                modifier = Modifier.padding(start = barStartDp, top = 1.dp)
            )
        }
    }
}

@Composable
private fun PreviewReset(row: WidgetRow.Reset, now: Long, barStartDp: androidx.compose.ui.unit.Dp) {
    val duration = ResetCountdown.remainingLabel(row.at, now) ?: stringResource(R.string.widget_reset_due)
    val urgency = ResetEmphasis.of(row.at, now)
    val tint = when (urgency) {
        ResetUrgency.RELAXED -> WidgetText
        ResetUrgency.SOON -> WidgetBright
        ResetUrgency.NEAR -> WidgetAmber
        ResetUrgency.IMMINENT -> WidgetOrange
    }
    Text(
        buildAnnotatedString {
            withStyle(SpanStyle(color = WidgetMuted, fontSize = 11.sp)) { append(row.title) }
            withStyle(SpanStyle(color = WidgetDelimiter, fontSize = 11.sp)) { append(" $WIDGET_DELIMITER ") }
            withStyle(
                SpanStyle(
                    color = tint,
                    fontSize = if (urgency == ResetUrgency.IMMINENT) 12.sp else 11.sp,
                    fontWeight = if (urgency == ResetUrgency.RELAXED) FontWeight.Normal else FontWeight.Bold
                )
            ) { append(duration) }
            row.credits?.let { credits ->
                withStyle(SpanStyle(color = WidgetDelimiter, fontSize = 11.sp)) { append(" $WIDGET_DELIMITER ") }
                withStyle(SpanStyle(color = WidgetMuted, fontSize = 11.sp)) { append(credits) }
            }
        },
        maxLines = 1,
        modifier = Modifier.padding(start = barStartDp)
    )
}

@Composable
private fun NextRefreshLabel(nextEpochMs: Long) {
    if (nextEpochMs <= 0L) return
    var now by remember { mutableLongStateOf(System.currentTimeMillis()) }
    LaunchedEffect(nextEpochMs) {
        while (true) {
            now = System.currentTimeMillis()
            val next = ResetCountdown.nextLabelChange(nextEpochMs, now) ?: break
            delay(next - now)
        }
    }
    val remaining = ResetCountdown.remainingLabel(nextEpochMs, now) ?: stringResource(R.string.widget_reset_due)
    Text(
        text = stringResource(R.string.next_refresh_countdown, remaining),
        style = MaterialTheme.typography.bodySmall,
        color = CursorMuted.copy(alpha = 0.45f)
    )
}
