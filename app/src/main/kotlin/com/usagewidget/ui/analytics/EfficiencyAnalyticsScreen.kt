package com.usagewidget.ui.analytics

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.ArrowBack
import androidx.compose.material.icons.outlined.Info
import androidx.compose.material.icons.outlined.Refresh
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Tab
import androidx.compose.material3.TabRow
import androidx.compose.material3.TabRowDefaults
import androidx.compose.material3.TabRowDefaults.tabIndicatorOffset
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.usagewidget.data.AppSettings
import com.usagewidget.data.DailyTrendPoint
import com.usagewidget.data.DispatchPromptClient
import com.usagewidget.data.EfficiencyAnalyticsClient
import com.usagewidget.data.EfficiencyAnalyticsResponse
import com.usagewidget.data.HostEfficiencyRow
import com.usagewidget.data.RankedPromptItem
import com.usagewidget.data.RankedPromptsResponse
import com.usagewidget.widget.DispatchPromptWidgetPublisher
import kotlinx.coroutines.launch
import java.util.Locale

private val BgDark = Color(0xFF0F131A)
private val CardDark = Color(0xFF171D27)
private val InsetDark = Color(0xFF10151F)
private val TextPrimary = Color(0xFFE6EDF3)
private val TextMuted = Color(0xFF8B949E)
private val AccentBlue = Color(0xFF58A6FF)
private val AccentGreen = Color(0xFF3FB950)
private val AccentAmber = Color(0xFFE6B84C)
private val AccentRed = Color(0xFFF85149)

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun EfficiencyAnalyticsScreen(
    onBack: () -> Unit
) {
    val context = LocalContext.current
    val settings = remember { AppSettings.get(context) }
    val scope = rememberCoroutineScope()

    var activeTab by rememberSaveable { mutableIntStateOf(0) } // 0 = Overview, 1 = Prompt Analysis
    var rangeKey by rememberSaveable { mutableStateOf("all") }
    var hostKey by rememberSaveable { mutableStateOf("all") }
    var useLongLimits by remember { mutableStateOf(settings.dispatchPromptUseLongLimits) }

    // Overview state
    var overview by remember { mutableStateOf(EfficiencyAnalyticsClient.loadCached(context)) }
    var overviewLoading by remember { mutableStateOf(false) }

    // Prompt Analysis tab state
    var dispatchFilter by rememberSaveable { mutableStateOf("all") }
    var sortBy by rememberSaveable { mutableStateOf("score") }
    var sortOrder by rememberSaveable { mutableStateOf("best") }
    var ranked by remember { mutableStateOf(EfficiencyAnalyticsClient.loadCachedRanked(context)) }
    var rankedLoading by remember { mutableStateOf(false) }

    var errorMsg by remember { mutableStateOf<String?>(null) }
    var showMetricGuide by rememberSaveable { mutableStateOf(false) }

    fun reloadOverview() {
        scope.launch {
            overviewLoading = true
            errorMsg = null
            EfficiencyAnalyticsClient.fetch(context, range = rangeKey, host = hostKey)
                .onSuccess { overview = it }
                .onFailure { errorMsg = it.message ?: it.javaClass.simpleName }
            overviewLoading = false
        }
    }

    fun reloadRanked() {
        scope.launch {
            rankedLoading = true
            errorMsg = null
            EfficiencyAnalyticsClient.fetchRanked(
                context = context,
                range = rangeKey,
                host = hostKey,
                dispatchFilter = dispatchFilter,
                sortBy = sortBy,
                order = sortOrder,
                limit = 250
            )
                .onSuccess { ranked = it }
                .onFailure { errorMsg = it.message ?: it.javaClass.simpleName }
            rankedLoading = false
        }
    }

    LaunchedEffect(rangeKey, hostKey) {
        reloadOverview()
    }

    LaunchedEffect(activeTab, rangeKey, hostKey, dispatchFilter, sortBy, sortOrder) {
        if (activeTab == 1) {
            reloadRanked()
        }
    }

    Scaffold(
        containerColor = BgDark,
        topBar = {
            Column {
                TopAppBar(
                    title = { Text("Token Efficiency", fontSize = 17.sp, fontWeight = FontWeight.Bold) },
                    navigationIcon = {
                        IconButton(onClick = onBack) {
                            Icon(Icons.AutoMirrored.Outlined.ArrowBack, contentDescription = "Back", tint = TextPrimary)
                        }
                    },
                    actions = {
                        BasisSegmentedChip(
                            useLongLimits = useLongLimits,
                            onSelect = { nextLong ->
                                useLongLimits = nextLong
                                settings.dispatchPromptUseLongLimits = nextLong
                                DispatchPromptWidgetPublisher.pushBasisToggleSync(context, nextLong)
                            }
                        )
                        IconButton(onClick = { showMetricGuide = true }) {
                            Icon(Icons.Outlined.Info, contentDescription = "Metric guide", tint = TextMuted)
                        }
                        IconButton(
                            enabled = !(overviewLoading || rankedLoading),
                            onClick = {
                                reloadOverview()
                                if (activeTab == 1) reloadRanked()
                            }
                        ) {
                            Icon(Icons.Outlined.Refresh, contentDescription = "Refresh analytics", tint = AccentBlue)
                        }
                    },
                    colors = TopAppBarDefaults.topAppBarColors(
                        containerColor = CardDark,
                        titleContentColor = TextPrimary
                    )
                )
                TabRow(
                    selectedTabIndex = activeTab,
                    containerColor = CardDark,
                    contentColor = AccentBlue,
                    indicator = { positions ->
                        if (activeTab < positions.size) {
                            TabRowDefaults.SecondaryIndicator(
                                modifier = Modifier.tabIndicatorOffset(positions[activeTab]),
                                color = AccentBlue
                            )
                        }
                    }
                ) {
                    Tab(
                        selected = activeTab == 0,
                        onClick = { activeTab = 0 },
                        text = {
                            Text(
                                "Overview",
                                fontSize = 13.sp,
                                fontWeight = if (activeTab == 0) FontWeight.Bold else FontWeight.Normal,
                                color = if (activeTab == 0) AccentBlue else TextMuted
                            )
                        }
                    )
                    Tab(
                        selected = activeTab == 1,
                        onClick = { activeTab = 1 },
                        text = {
                            Text(
                                "Prompt Analysis",
                                fontSize = 13.sp,
                                fontWeight = if (activeTab == 1) FontWeight.Bold else FontWeight.Normal,
                                color = if (activeTab == 1) AccentBlue else TextMuted
                            )
                        }
                    )
                }
            }
        }
    ) { padding ->
        if (activeTab == 0) {
            OverviewTabContent(
                padding = padding,
                rangeKey = rangeKey,
                onRangeChange = { rangeKey = it },
                hostKey = hostKey,
                onHostChange = { hostKey = it },
                useLongLimits = useLongLimits,
                data = overview,
                loading = overviewLoading,
                errorMsg = errorMsg,
                onOpenMetricGuide = { showMetricGuide = true }
            )
        } else {
            PromptAnalysisTabContent(
                padding = padding,
                rangeKey = rangeKey,
                onRangeChange = { rangeKey = it },
                hostKey = hostKey,
                onHostChange = { hostKey = it },
                dispatchFilter = dispatchFilter,
                onDispatchFilterChange = { dispatchFilter = it },
                sortBy = sortBy,
                onSortByChange = { sortBy = it },
                sortOrder = sortOrder,
                onSortOrderChange = { sortOrder = it },
                useLongLimits = useLongLimits,
                ranked = ranked,
                loading = rankedLoading,
                errorMsg = errorMsg,
                onOpenMetricGuide = { showMetricGuide = true }
            )
        }
    }

    if (showMetricGuide) {
        MetricGuideDialog(onDismiss = { showMetricGuide = false })
    }
}

@Composable
private fun OverviewTabContent(
    padding: PaddingValues,
    rangeKey: String,
    onRangeChange: (String) -> Unit,
    hostKey: String,
    onHostChange: (String) -> Unit,
    useLongLimits: Boolean,
    data: EfficiencyAnalyticsResponse?,
    loading: Boolean,
    errorMsg: String?,
    onOpenMetricGuide: () -> Unit
) {
    Column(
        modifier = Modifier
            .fillMaxSize()
            .padding(padding)
            .verticalScroll(rememberScrollState())
            .padding(14.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        SharedFilterRows(
            rangeKey = rangeKey,
            onRangeChange = onRangeChange,
            hostKey = hostKey,
            onHostChange = onHostChange
        )

        errorMsg?.let { err -> ErrorBanner(err) }

        if (data == null) {
            EmptyStateCard(
                if (loading) "Loading efficiency metrics from BIGBOY..."
                else "Connect to Tailscale and tap Refresh to load analytics."
            )
            return
        }

        val basisUnit = if (useLongLimits) "Long %" else "5hr %"
        val d = data.direct
        val p = data.dispatch
        val dl = data.deltas

        // 1. Hero Verdict Card
        Card(
            colors = CardDefaults.cardColors(containerColor = CardDark),
            shape = RoundedCornerShape(12.dp),
            modifier = Modifier.fillMaxWidth()
        ) {
            Column(modifier = Modifier.padding(14.dp)) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text("Efficiency Summary", color = AccentBlue, fontSize = 13.sp, fontWeight = FontWeight.Bold)
                    Text(
                        text = "${p.count} ⚡ Dispatch · ${d.count} Direct",
                        color = TextMuted,
                        fontSize = 11.sp,
                        fontFamily = FontFamily.Monospace
                    )
                }
                Spacer(Modifier.height(6.dp))
                Text(
                    text = data.verdict.ifBlank { "Comparing Direct vs. Agent Dispatch efficiency." },
                    color = TextPrimary,
                    fontSize = 13.sp,
                    lineHeight = 18.sp
                )
                if (data.lowSampleWarning) {
                    Spacer(Modifier.height(6.dp))
                    Text(
                        text = "Early sample (n < 10 in one bucket) — accuracy improves as more dispatched prompts accrue.",
                        color = AccentAmber,
                        fontSize = 11.sp
                    )
                }
            }
        }

        // 2. Head-to-Head KPI Comparison Card
        Card(
            colors = CardDefaults.cardColors(containerColor = CardDark),
            shape = RoundedCornerShape(12.dp),
            modifier = Modifier.fillMaxWidth()
        ) {
            Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Text("Direct vs. ⚡ Dispatch ($basisUnit)", color = TextPrimary, fontSize = 14.sp, fontWeight = FontWeight.Bold)
                Text(
                    "Each row measures the same thing two ways: prompts you ran yourself (Direct) and prompts that " +
                        "handed work to Agent Dispatch. The longer bar is the larger number; ✓ marks the better side.",
                    color = TextMuted,
                    fontSize = 11.sp,
                    lineHeight = 15.sp
                )
                Row(horizontalArrangement = Arrangement.spacedBy(14.dp), verticalAlignment = Alignment.CenterVertically) {
                    LegendSwatch("Direct · ${d.count} prompts", AccentBlue)
                    LegendSwatch("⚡ Dispatch · ${p.count} prompts", AccentAmber)
                }

                KpiCompareRow(
                    title = "Quota per 1k output tokens",
                    subtitle = "How much $basisUnit quota each 1,000 tokens of answer cost",
                    directValue = d.pctPer1kOut(useLongLimits),
                    dispatchValue = p.pctPer1kOut(useLongLimits),
                    directText = fmtPct(d.pctPer1kOut(useLongLimits), 3),
                    dispatchText = fmtPct(p.pctPer1kOut(useLongLimits), 3),
                    deltaPct = dl.per1kOutDelta(useLongLimits),
                    lowerIsBetter = true
                )
                KpiCompareRow(
                    title = "Quota per deliverable",
                    subtitle = "$basisUnit per sub-task (avg ${fmtDec(d.avgSubTasks, 1)} Direct vs ${fmtDec(p.avgSubTasks, 1)} Dispatch per prompt)",
                    directValue = d.pctPerDeliverable(useLongLimits),
                    dispatchValue = p.pctPerDeliverable(useLongLimits),
                    directText = fmtPct(d.pctPerDeliverable(useLongLimits), 3),
                    dispatchText = fmtPct(p.pctPerDeliverable(useLongLimits), 3),
                    deltaPct = dl.perDeliverableDelta(useLongLimits),
                    lowerIsBetter = true
                )
                KpiCompareRow(
                    title = "Input tax",
                    subtitle = "Cache-weighted input tokens read per output token",
                    directValue = d.effectiveInputPerOutput,
                    dispatchValue = p.effectiveInputPerOutput,
                    directText = "${fmtDec(d.effectiveInputPerOutput, 1)}x",
                    dispatchText = "${fmtDec(p.effectiveInputPerOutput, 1)}x",
                    deltaPct = dl.effectiveInputPerOutputDeltaPct,
                    lowerIsBetter = true
                )
                KpiCompareRow(
                    title = "Output signal share",
                    subtitle = "Share of cost spent writing output instead of re-reading context",
                    directValue = d.signalPct,
                    dispatchValue = p.signalPct,
                    directText = "${fmtDec(d.signalPct, 1)}%",
                    dispatchText = "${fmtDec(p.signalPct, 1)}%",
                    deltaPct = dl.signalPctDeltaPct,
                    lowerIsBetter = false
                )
                KpiCompareRow(
                    title = "Quota per prompt",
                    subtitle = "Median $basisUnit of one prompt (average in brackets)",
                    directValue = d.medianPct(useLongLimits),
                    dispatchValue = p.medianPct(useLongLimits),
                    directText = "${fmtPct(d.medianPct(useLongLimits), 2)} (${fmtPct(d.meanPct(useLongLimits), 2)})",
                    dispatchText = "${fmtPct(p.medianPct(useLongLimits), 2)} (${fmtPct(p.meanPct(useLongLimits), 2)})",
                    deltaPct = dl.medianDelta(useLongLimits),
                    lowerIsBetter = true
                )
                KpiCompareRow(
                    title = "Runtime per prompt",
                    subtitle = "Median wall-clock time (average in brackets)",
                    directValue = d.medianDurationS,
                    dispatchValue = p.medianDurationS,
                    directText = "${fmtDur(d.medianDurationS)} (${fmtDur(d.avgDurationS)})",
                    dispatchText = "${fmtDur(p.medianDurationS)} (${fmtDur(p.avgDurationS)})",
                    deltaPct = null,
                    lowerIsBetter = true
                )
                KpiCompareRow(
                    title = "Time per deliverable",
                    subtitle = "Wall-clock time per sub-task",
                    directValue = d.secPerDeliverable,
                    dispatchValue = p.secPerDeliverable,
                    directText = fmtDur(d.secPerDeliverable),
                    dispatchText = fmtDur(p.secPerDeliverable),
                    deltaPct = dl.secPerDeliverableDeltaPct,
                    lowerIsBetter = true
                )
                KpiCompareRow(
                    title = "Cache hit rate",
                    subtitle = "Share of input served from the prompt cache",
                    directValue = d.cacheHitPct,
                    dispatchValue = p.cacheHitPct,
                    directText = "${fmtDec(d.cacheHitPct, 1)}%",
                    dispatchText = "${fmtDec(p.cacheHitPct, 1)}%",
                    deltaPct = null,
                    lowerIsBetter = false
                )
            }
        }

        // 3. Dispatch Diagnostics Card
        Card(
            colors = CardDefaults.cardColors(containerColor = CardDark),
            shape = RoundedCornerShape(12.dp),
            modifier = Modifier.fillMaxWidth()
        ) {
            Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("⚡ Agent Dispatch Diagnostics", color = AccentAmber, fontSize = 14.sp, fontWeight = FontWeight.Bold)
                Text(
                    text = "Orchestrator vs. Worker Token Split (target orchestrator < 30%)",
                    color = TextMuted,
                    fontSize = 11.sp
                )
                StackedSplitBar(
                    leftFrac = (p.orchestratorOverheadPct / 100.0).toFloat().coerceIn(0f, 1f),
                    leftLabel = "Orchestrator ${fmtDec(p.orchestratorOverheadPct, 0)}%",
                    rightLabel = "Workers ${fmtDec(p.workerSharePct, 0)}%"
                )
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    MiniStatTile(
                        label = "Primary Pool Offload",
                        value = "${fmtDec(p.primaryPoolOffloadPct, 1)}%",
                        sub = "Shifted off host pool",
                        color = AccentGreen,
                        modifier = Modifier.weight(1f)
                    )
                    MiniStatTile(
                        label = "Avg Fan-Out",
                        value = "${fmtDec(p.avgSubTasks, 2)}x",
                        sub = "${p.totalSubTasks} deliverables",
                        color = AccentBlue,
                        modifier = Modifier.weight(1f)
                    )
                    MiniStatTile(
                        label = "Parallel Speedup",
                        value = if (p.avgParallelSpeedup > 0.0) "${fmtDec(p.avgParallelSpeedup, 1)}x" else "—",
                        sub = "Workers ${fmtDur(p.avgWorkerDurationS)}",
                        color = AccentAmber,
                        modifier = Modifier.weight(1f)
                    )
                }
            }
        }

        // 4. Per-Host Apples-to-Apples Breakdown
        if (data.byHost.isNotEmpty()) {
            Card(
                colors = CardDefaults.cardColors(containerColor = CardDark),
                shape = RoundedCornerShape(12.dp),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("Per-Host Breakdown ($basisUnit / Deliv)", color = TextPrimary, fontSize = 14.sp, fontWeight = FontWeight.Bold)
                    data.byHost.forEach { row ->
                        HostRowCard(row = row, useLongLimits = useLongLimits)
                    }
                }
            }
        }

        // 5. Daily Trend Chart
        if (data.dailyTrend.isNotEmpty()) {
            Card(
                colors = CardDefaults.cardColors(containerColor = CardDark),
                shape = RoundedCornerShape(12.dp),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(modifier = Modifier.padding(14.dp)) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Text("Daily Trend ($basisUnit / 1k Out)", color = TextPrimary, fontSize = 14.sp, fontWeight = FontWeight.Bold)
                        Text("Blue=Direct · Amber=⚡", color = TextMuted, fontSize = 10.sp)
                    }
                    Spacer(Modifier.height(10.dp))
                    DailyComparisonChart(points = data.dailyTrend, useLongLimits = useLongLimits)
                }
            }
        }
        // 6. Plain-English Metric Guide Card (collapsible)
        MetricGuideInlineCard(onOpenFull = onOpenMetricGuide)
    }
}

@Composable
private fun PromptAnalysisTabContent(
    padding: PaddingValues,
    rangeKey: String,
    onRangeChange: (String) -> Unit,
    hostKey: String,
    onHostChange: (String) -> Unit,
    dispatchFilter: String,
    onDispatchFilterChange: (String) -> Unit,
    sortBy: String,
    onSortByChange: (String) -> Unit,
    sortOrder: String,
    onSortOrderChange: (String) -> Unit,
    useLongLimits: Boolean,
    ranked: RankedPromptsResponse?,
    loading: Boolean,
    errorMsg: String?,
    onOpenMetricGuide: () -> Unit
) {
    val prompts = ranked?.prompts.orEmpty()
    LazyColumn(
        modifier = Modifier
            .fillMaxSize()
            .padding(padding),
        contentPadding = PaddingValues(14.dp),
        verticalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        item {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                SharedFilterRows(
                    rangeKey = rangeKey,
                    onRangeChange = onRangeChange,
                    hostKey = hostKey,
                    onHostChange = onHostChange
                )

                // Dispatch filter + Best/Worst ordering toggle
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    listOf("all" to "All", "dispatch" to "⚡ Dispatch", "direct" to "Direct").forEach { (k, label) ->
                        FilterChip(label = label, selected = dispatchFilter == k, modifier = Modifier.weight(1f)) {
                            onDispatchFilterChange(k)
                        }
                    }
                }

                // Best First vs Worst First vs Chronological prominent selector
                val isChronological = sortBy == "date"
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    OrderToggleChip(
                        label = "↑ Best",
                        selected = !isChronological && sortOrder == "best",
                        selectedBg = Color(0xFF163020),
                        selectedFg = AccentGreen,
                        modifier = Modifier.weight(1f)
                    ) {
                        if (isChronological) onSortByChange("score")
                        onSortOrderChange("best")
                    }
                    OrderToggleChip(
                        label = "↓ Worst",
                        selected = !isChronological && sortOrder == "worst",
                        selectedBg = Color(0xFF331B1E),
                        selectedFg = AccentRed,
                        modifier = Modifier.weight(1f)
                    ) {
                        if (isChronological) onSortByChange("score")
                        onSortOrderChange("worst")
                    }
                    OrderToggleChip(
                        label = if (isChronological && sortOrder == "worst") "🕒 Oldest" else "🕒 Recent",
                        selected = isChronological,
                        selectedBg = Color(0xFF182942),
                        selectedFg = AccentBlue,
                        modifier = Modifier.weight(1f)
                    ) {
                        if (isChronological) {
                            onSortOrderChange(if (sortOrder == "best") "worst" else "best")
                        } else {
                            onSortByChange("date")
                            onSortOrderChange("best")
                        }
                    }
                }

                // Sort-by metric selector strip
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                    val sortOptions = listOf(
                        "score" to "Score",
                        "mpg" to "k/1%",
                        "tax" to "Tax",
                        "per_sub" to "%/sub",
                        "long" to "Long",
                        "duration" to "Time"
                    )
                    sortOptions.forEach { (k, label) ->
                        FilterChip(label = label, selected = sortBy == k, modifier = Modifier.weight(1f)) {
                            onSortByChange(k)
                        }
                    }
                }

                errorMsg?.let { ErrorBanner(it) }

                val totalLabel = if (loading && prompts.isEmpty()) {
                    "Ranking prompts..."
                } else if (isChronological) {
                    val dir = if (sortOrder == "best") "newest → oldest" else "oldest → newest"
                    "${ranked?.totalCount ?: prompts.size} saved prompts · chronological ($dir)"
                } else {
                    "${ranked?.totalCount ?: prompts.size} saved prompts · ordered ${if (sortOrder == "best") "most → least" else "least → most"} efficient by $sortBy"
                }
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text(
                        text = totalLabel,
                        color = TextMuted,
                        fontSize = 11.sp,
                        modifier = Modifier.weight(1f)
                    )
                    Text(
                        text = "ⓘ Metric Guide",
                        color = AccentBlue,
                        fontSize = 11.sp,
                        fontWeight = FontWeight.SemiBold,
                        modifier = Modifier
                            .clip(RoundedCornerShape(6.dp))
                            .background(Color(0xFF182942))
                            .clickable { onOpenMetricGuide() }
                            .padding(horizontal = 8.dp, vertical = 3.dp)
                    )
                }
            }
        }

        if (prompts.isEmpty()) {
            item {
                EmptyStateCard(
                    if (loading) "Analyzing all saved prompts from BIGBOY..."
                    else "No prompts match the current filters."
                )
            }
        } else {
            items(prompts, key = { it.promptId }) { item ->
                RankedPromptCard(
                    item = item,
                    sortBy = sortBy,
                    useLongLimits = useLongLimits
                )
            }
        }
    }
}

@Composable
private fun RankedPromptCard(
    item: RankedPromptItem,
    sortBy: String,
    useLongLimits: Boolean
) {
    var expanded by remember(item.promptId) { mutableStateOf(false) }

    val (tierLabel, tierFg, tierBg) = when (item.tier.lowercase(Locale.US)) {
        "top" -> Triple("TOP ${item.efficiencyScore.toInt()}", AccentGreen, Color(0xFF163020))
        "good" -> Triple("GOOD ${item.efficiencyScore.toInt()}", AccentBlue, Color(0xFF182942))
        "fair" -> Triple("FAIR ${item.efficiencyScore.toInt()}", AccentAmber, Color(0xFF302614))
        else -> Triple("POOR ${item.efficiencyScore.toInt()}", AccentRed, Color(0xFF331B1E))
    }

    val hostColor = when (item.source.lowercase(Locale.US)) {
        "codex" -> AccentGreen
        "antigravity" -> AccentBlue
        "claude" -> Color(0xFFE08A5B)
        else -> AccentAmber
    }
    val hostLabel = when (item.source.lowercase(Locale.US)) {
        "codex" -> "Codex"
        "antigravity" -> "Antigravity"
        "claude" -> "Claude Code"
        else -> "Dispatch"
    }

    Card(
        colors = CardDefaults.cardColors(containerColor = CardDark),
        shape = RoundedCornerShape(12.dp),
        modifier = Modifier
            .fillMaxWidth()
            .clickable { expanded = !expanded }
    ) {
        Column(modifier = Modifier.padding(12.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            // Top badge row: #Rank | Tier Score | Host | Dispatch | Date & Runtime
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Row(
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text(
                        text = "#${item.rank}",
                        color = TextPrimary,
                        fontSize = 12.sp,
                        fontWeight = FontWeight.Bold,
                        fontFamily = FontFamily.Monospace
                    )
                    Text(
                        text = tierLabel,
                        color = tierFg,
                        fontSize = 10.sp,
                        fontWeight = FontWeight.Bold,
                        fontFamily = FontFamily.Monospace,
                        modifier = Modifier
                            .clip(RoundedCornerShape(5.dp))
                            .background(tierBg)
                            .padding(horizontal = 6.dp, vertical = 2.dp)
                    )
                    Text(
                        text = hostLabel,
                        color = hostColor,
                        fontSize = 10.sp,
                        fontWeight = FontWeight.SemiBold,
                        modifier = Modifier
                            .clip(RoundedCornerShape(5.dp))
                            .background(InsetDark)
                            .padding(horizontal = 6.dp, vertical = 2.dp)
                    )
                    if (item.usedDispatch) {
                        Text(
                            text = "⚡ Dispatch",
                            color = AccentAmber,
                            fontSize = 10.sp,
                            fontWeight = FontWeight.Bold,
                            modifier = Modifier
                                .clip(RoundedCornerShape(5.dp))
                                .background(Color(0xFF2B2415))
                                .padding(horizontal = 6.dp, vertical = 2.dp)
                        )
                    }
                }
                val durStr = fmtDur(item.durationS ?: 0.0)
                Text(
                    text = durStr,
                    color = TextMuted,
                    fontSize = 10.sp,
                    fontFamily = FontFamily.Monospace
                )
            }

            // Full date & time timestamp
            Text(
                text = fmtFullTimestamp(item.createdAt, item.isoDate),
                color = TextMuted,
                fontSize = 10.sp,
                fontFamily = FontFamily.Monospace,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )

            // Model · thinking level · how long the conversation's cache had been cooling
            PromptContextChips(item)

            // Prompt title
            Text(
                text = item.title.ifBlank { item.promptId },
                color = TextPrimary,
                fontSize = 13.sp,
                fontWeight = FontWeight.Medium,
                maxLines = if (expanded) 6 else 2,
                overflow = TextOverflow.Ellipsis
            )

            // Compact 5-metric strip
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(8.dp))
                    .background(InsetDark)
                    .padding(horizontal = 8.dp, vertical = 6.dp),
                horizontalArrangement = Arrangement.SpaceBetween
            ) {
                MetricCell("k/1%", DispatchPromptClient.formatMpgValue(item.mpg), sortBy == "mpg")
                MetricCell("Tax", DispatchPromptClient.formatTaxValue(item.inputTax), sortBy == "tax")
                val subVal = if (useLongLimits) item.longPctPerDeliverable else item.fiveHPctPerDeliverable
                MetricCell("%/sub", if (subVal > 0) DispatchPromptClient.formatCompactValue(subVal) else "·", sortBy == "per_sub")
                val rawVal = if (useLongLimits) item.longPctUsed else item.fiveHPctUsed
                MetricCell(if (useLongLimits) "Long" else "5hr", if (rawVal > 0) DispatchPromptClient.formatCompactValue(rawVal) else "·", sortBy == "long")
                MetricCell("Time", fmtDur(item.durationS ?: 0.0), sortBy == "duration")
            }

            // Diagnostic Reason Summary ("Why it did well / poorly")
            if (item.reasonSummary.isNotBlank()) {
                val isGoodTier = item.tier == "top" || item.tier == "good"
                val reasonBg = if (isGoodTier) Color(0xFF12231B) else Color(0xFF281A18)
                val reasonColor = if (isGoodTier) Color(0xFF7EE787) else Color(0xFFFFA657)
                val iconPrefix = if (isGoodTier) "✓ " else "⚠ "
                Text(
                    text = "$iconPrefix${item.reasonSummary}",
                    color = reasonColor,
                    fontSize = 11.sp,
                    lineHeight = 15.sp,
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(7.dp))
                        .background(reasonBg)
                        .padding(horizontal = 8.dp, vertical = 6.dp)
                )
            }

            // Tap-to-expand full diagnostic breakdown
            if (expanded) {
                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(8.dp))
                        .background(InsetDark)
                        .padding(8.dp),
                    verticalArrangement = Arrangement.spacedBy(4.dp)
                ) {
                    Text(
                        text = "Tokens: in=${item.inputTokens} · cached=${item.cachedTokens} (${fmtDec(item.cacheHitPct, 0)}%) · out=${item.outputTokens} · sig=${fmtDec(item.signalPct, 0)}% · sub=${item.subCount}",
                        color = TextMuted,
                        fontSize = 10.sp,
                        fontFamily = FontFamily.Monospace
                    )
                    if (item.usedDispatch) {
                        val workerNote = item.workerDurationS?.let { " · workers ${fmtDur(it)}" } ?: ""
                        val spNote = item.parallelSpeedup?.let { " (${fmtDec(it, 1)}x speedup)" } ?: ""
                        Text(
                            text = "Dispatch: orchestrator ${fmtDec(item.orchestratorOverheadPct, 0)}% · offloaded ${fmtDec(item.offloadPct, 0)}%$workerNote$spNote",
                            color = AccentAmber,
                            fontSize = 10.sp,
                            fontFamily = FontFamily.Monospace
                        )
                    }
                    if (item.reasons.size > 1) {
                        item.reasons.forEach { r ->
                            Text("• $r", color = TextPrimary, fontSize = 11.sp)
                        }
                    }
                    if (item.models.isNotEmpty()) {
                        val modelSummary = item.models.joinToString("  |  ") { m ->
                            val pct = if (useLongLimits) m.longPctUsed else m.pctUsed
                            val label = m.modelName?.takeIf { it.isNotBlank() } ?: m.pool
                            val th = m.thinkingLevel?.takeIf {
                                it.isNotBlank() && !label.lowercase(Locale.US).endsWith("-$it") && !label.lowercase(Locale.US).endsWith("_$it")
                            }
                            val tag = if (th != null) "$label ($th)" else label
                            "$tag: ${String.format(Locale.US, "%.2f%%", pct)} (${m.outputTokens + m.thinkingTokens} out)"
                        }
                        Text(modelSummary, color = AccentBlue, fontSize = 10.sp, fontFamily = FontFamily.Monospace)
                    }
                }
            }
        }
    }
}

/** Thinking level to show next to [model], or null when absent or already part of the model id. */
private fun distinctThinking(model: String?, thinking: String?): String? {
    val th = thinking?.trim()?.takeIf { it.isNotEmpty() } ?: return null
    val m = model?.lowercase(Locale.US) ?: return th
    val t = th.lowercase(Locale.US)
    return if (m.endsWith("-$t") || m.endsWith("_$t")) null else th
}

@Composable
private fun PromptContextChips(item: RankedPromptItem) {
    val model = item.modelName?.trim()?.takeIf { it.isNotEmpty() }
    val thinking = distinctThinking(model, item.thinkingLevel)
    val idle = item.idleBeforeS
    val isFirst = idle == null && (item.convPromptIndex ?: 0) == 1
    if (model == null && thinking == null && idle == null && !isFirst) return

    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(6.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        if (model != null) {
            ContextChip(model, AccentBlue, Modifier.weight(1f, fill = false))
        }
        if (thinking != null) {
            ContextChip("think: $thinking", Color(0xFFD2A8FF))
        }
        if (idle != null) {
            // Prompt caches expire after ~5 min idle (up to 1 h on some tiers): green = warm, amber = maybe, red = cold
            val color = when {
                idle <= 5 * 60.0 -> AccentGreen
                idle <= 60 * 60.0 -> AccentAmber
                else -> AccentRed
            }
            ContextChip("idle ${fmtIdle(idle)}", color)
        } else if (isFirst) {
            ContextChip("new chat", TextMuted)
        }
    }
}

@Composable
private fun ContextChip(text: String, color: Color, modifier: Modifier = Modifier) {
    Text(
        text = text,
        color = color,
        fontSize = 10.sp,
        fontWeight = FontWeight.SemiBold,
        fontFamily = FontFamily.Monospace,
        maxLines = 1,
        overflow = TextOverflow.Ellipsis,
        modifier = modifier
            .clip(RoundedCornerShape(5.dp))
            .background(InsetDark)
            .padding(horizontal = 6.dp, vertical = 2.dp)
    )
}

/** Compact idle span: 42s, 7m 05s, 3h 12m, 2d 4h. */
internal fun fmtIdle(sec: Double): String {
    val s = Math.round(sec.coerceAtLeast(0.0))
    return when {
        s < 60L -> "${s}s"
        s < 3600L -> String.format(Locale.US, "%dm %02ds", s / 60L, s % 60L)
        s < 86_400L -> "${s / 3600L}h ${(s % 3600L) / 60L}m"
        else -> "${s / 86_400L}d ${(s % 86_400L) / 3600L}h"
    }
}

@Composable
private fun MetricCell(label: String, value: String, highlighted: Boolean) {
    Column(horizontalAlignment = Alignment.CenterHorizontally) {
        Text(label, color = if (highlighted) AccentBlue else TextMuted, fontSize = 9.sp, fontWeight = if (highlighted) FontWeight.Bold else FontWeight.Normal)
        Text(
            text = value,
            color = if (highlighted) Color(0xFF79C0FF) else TextPrimary,
            fontSize = 11.sp,
            fontWeight = FontWeight.Bold,
            fontFamily = FontFamily.Monospace
        )
    }
}

@Composable
private fun OrderToggleChip(
    label: String,
    selected: Boolean,
    selectedBg: Color,
    selectedFg: Color,
    modifier: Modifier = Modifier,
    onClick: () -> Unit
) {
    Box(
        contentAlignment = Alignment.Center,
        modifier = modifier
            .clip(RoundedCornerShape(8.dp))
            .background(if (selected) selectedBg else CardDark)
            .clickable(onClick = onClick)
            .padding(vertical = 8.dp, horizontal = 6.dp)
    ) {
        Text(
            text = label,
            color = if (selected) selectedFg else TextMuted,
            fontSize = 11.sp,
            fontWeight = if (selected) FontWeight.Bold else FontWeight.Normal,
            maxLines = 1
        )
    }
}

@Composable
private fun SharedFilterRows(
    rangeKey: String,
    onRangeChange: (String) -> Unit,
    hostKey: String,
    onHostChange: (String) -> Unit
) {
    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
        listOf("24h" to "24h", "7d" to "7d", "30d" to "30d", "all" to "All Time").forEach { (k, label) ->
            FilterChip(label = label, selected = rangeKey == k, modifier = Modifier.weight(1f)) {
                onRangeChange(k)
            }
        }
    }
    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
        listOf("all" to "All Hosts", "codex" to "Codex", "claude" to "Claude", "antigravity" to "Antigravity").forEach { (k, label) ->
            FilterChip(label = label, selected = hostKey == k, modifier = Modifier.weight(1f)) {
                onHostChange(k)
            }
        }
    }
}

@Composable
private fun ErrorBanner(err: String) {
    Card(
        colors = CardDefaults.cardColors(containerColor = Color(0xFF2D1619)),
        shape = RoundedCornerShape(10.dp),
        modifier = Modifier.fillMaxWidth()
    ) {
        Text(
            text = "Live fetch failed ($err) — showing cached data if available.",
            color = AccentRed,
            fontSize = 12.sp,
            modifier = Modifier.padding(12.dp)
        )
    }
}

@Composable
private fun EmptyStateCard(message: String) {
    Card(
        colors = CardDefaults.cardColors(containerColor = CardDark),
        shape = RoundedCornerShape(12.dp),
        modifier = Modifier.fillMaxWidth()
    ) {
        Text(
            text = message,
            color = TextMuted,
            fontSize = 13.sp,
            modifier = Modifier.padding(16.dp)
        )
    }
}

@Composable
private fun BasisSegmentedChip(useLongLimits: Boolean, onSelect: (Boolean) -> Unit) {
    Row(
        modifier = Modifier
            .clip(RoundedCornerShape(8.dp))
            .background(InsetDark)
            .padding(2.dp),
        horizontalArrangement = Arrangement.spacedBy(2.dp)
    ) {
        Text(
            text = "Long",
            color = if (useLongLimits) Color(0xFF79C0FF) else TextMuted,
            fontSize = 11.sp,
            fontWeight = if (useLongLimits) FontWeight.Bold else FontWeight.Normal,
            modifier = Modifier
                .clip(RoundedCornerShape(6.dp))
                .background(if (useLongLimits) Color(0xFF1E2D45) else Color.Transparent)
                .clickable { onSelect(true) }
                .padding(horizontal = 8.dp, vertical = 4.dp)
        )
        Text(
            text = "5hr",
            color = if (!useLongLimits) Color(0xFF56D364) else TextMuted,
            fontSize = 11.sp,
            fontWeight = if (!useLongLimits) FontWeight.Bold else FontWeight.Normal,
            modifier = Modifier
                .clip(RoundedCornerShape(6.dp))
                .background(if (!useLongLimits) Color(0xFF1A3026) else Color.Transparent)
                .clickable { onSelect(false) }
                .padding(horizontal = 8.dp, vertical = 4.dp)
        )
    }
}

@Composable
private fun FilterChip(label: String, selected: Boolean, modifier: Modifier = Modifier, onClick: () -> Unit) {
    Box(
        contentAlignment = Alignment.Center,
        modifier = modifier
            .clip(RoundedCornerShape(8.dp))
            .background(if (selected) Color(0xFF1E2D45) else CardDark)
            .clickable(onClick = onClick)
            .padding(vertical = 7.dp, horizontal = 4.dp)
    ) {
        Text(
            text = label,
            color = if (selected) Color(0xFF79C0FF) else TextMuted,
            fontSize = 11.sp,
            fontWeight = if (selected) FontWeight.Bold else FontWeight.Normal,
            maxLines = 1
        )
    }
}

@Composable
private fun LegendSwatch(label: String, color: Color) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        Box(
            Modifier
                .size(10.dp)
                .clip(RoundedCornerShape(2.dp))
                .background(color)
        )
        Spacer(Modifier.width(5.dp))
        Text(label, color = TextMuted, fontSize = 11.sp)
    }
}

/** Plain-language verdict of Dispatch relative to Direct, and whether that is good. */
private fun compareVerdict(
    directValue: Double,
    dispatchValue: Double,
    deltaPct: Double?,
    lowerIsBetter: Boolean
): Pair<String, Boolean?> {
    if (directValue <= 0.0 || dispatchValue <= 0.0) return "Not enough data to compare yet" to null
    val delta = deltaPct ?: ((dispatchValue - directValue) / directValue * 100.0)
    val rounded = Math.round(kotlin.math.abs(delta))
    if (rounded == 0L) return "⚡ Dispatch and Direct are about the same" to null
    val higher = delta > 0
    val better = if (lowerIsBetter) !higher else higher
    val word = if (higher) "higher" else "lower"
    return "⚡ Dispatch is $rounded% $word than Direct → ${if (better) "better" else "worse"}" to better
}

@Composable
private fun CompareBar(
    label: String,
    color: Color,
    fraction: Float,
    valueText: String,
    isBetter: Boolean
) {
    Row(modifier = Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        Text(label, color = color, fontSize = 11.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.width(72.dp))
        Box(
            modifier = Modifier
                .weight(1f)
                .height(10.dp)
                .clip(RoundedCornerShape(5.dp))
                .background(Color(0xFF1E2D45))
        ) {
            if (fraction > 0f) {
                Box(
                    Modifier
                        .fillMaxWidth(fraction.coerceIn(0.03f, 1f))
                        .height(10.dp)
                        .clip(RoundedCornerShape(5.dp))
                        .background(if (isBetter) color else color.copy(alpha = 0.45f))
                )
            }
        }
        Spacer(Modifier.width(8.dp))
        // Fixed width keeps both bar tracks the same length, so bar lengths compare directly.
        Text(
            text = (if (isBetter) "✓ " else "") + valueText,
            color = if (isBetter) TextPrimary else TextMuted,
            fontSize = 11.sp,
            fontFamily = FontFamily.Monospace,
            fontWeight = if (isBetter) FontWeight.Bold else FontWeight.Normal,
            textAlign = TextAlign.End,
            maxLines = 1,
            modifier = Modifier.width(124.dp)
        )
    }
}

@Composable
private fun KpiCompareRow(
    title: String,
    subtitle: String,
    directValue: Double,
    dispatchValue: Double,
    directText: String,
    dispatchText: String,
    deltaPct: Double?,
    lowerIsBetter: Boolean
) {
    val (verdict, dispatchBetter) = compareVerdict(directValue, dispatchValue, deltaPct, lowerIsBetter)
    val maxV = maxOf(directValue, dispatchValue).takeIf { it > 0.0 } ?: 1.0
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(8.dp))
            .background(InsetDark)
            .padding(10.dp),
        verticalArrangement = Arrangement.spacedBy(5.dp)
    ) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.Top
        ) {
            Column(modifier = Modifier.weight(1f)) {
                Text(title, color = TextPrimary, fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
                Text(subtitle, color = TextMuted, fontSize = 10.sp, lineHeight = 13.sp)
            }
            Spacer(Modifier.width(8.dp))
            Text(
                text = if (lowerIsBetter) "lower is better ↓" else "higher is better ↑",
                color = TextMuted,
                fontSize = 10.sp,
                modifier = Modifier
                    .clip(RoundedCornerShape(6.dp))
                    .background(Color(0xFF1E2D45))
                    .padding(horizontal = 6.dp, vertical = 2.dp)
            )
        }
        CompareBar(
            label = "Direct",
            color = AccentBlue,
            fraction = (directValue.coerceAtLeast(0.0) / maxV).toFloat(),
            valueText = directText,
            isBetter = dispatchBetter == false
        )
        CompareBar(
            label = "⚡ Dispatch",
            color = AccentAmber,
            fraction = (dispatchValue.coerceAtLeast(0.0) / maxV).toFloat(),
            valueText = dispatchText,
            isBetter = dispatchBetter == true
        )
        Text(
            text = verdict,
            color = when (dispatchBetter) {
                true -> AccentGreen
                false -> AccentRed
                null -> TextMuted
            },
            fontSize = 11.sp,
            fontWeight = FontWeight.SemiBold
        )
    }
}

@Composable
private fun StackedSplitBar(leftFrac: Float, leftLabel: String, rightLabel: String) {
    Column(modifier = Modifier.fillMaxWidth()) {
        Canvas(
            modifier = Modifier
                .fillMaxWidth()
                .height(14.dp)
                .clip(RoundedCornerShape(7.dp))
        ) {
            drawRect(color = Color(0xFF1E2D45), size = size)
            val leftW = size.width * leftFrac
            drawRoundRect(
                color = AccentAmber,
                topLeft = Offset.Zero,
                size = Size(leftW, size.height),
                cornerRadius = CornerRadius(6f, 6f)
            )
            if (leftW < size.width) {
                drawRect(
                    color = AccentGreen,
                    topLeft = Offset(leftW, 0f),
                    size = Size(size.width - leftW, size.height)
                )
            }
        }
        Spacer(Modifier.height(4.dp))
        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
            Text(leftLabel, color = AccentAmber, fontSize = 11.sp, fontWeight = FontWeight.SemiBold)
            Text(rightLabel, color = AccentGreen, fontSize = 11.sp, fontWeight = FontWeight.SemiBold)
        }
    }
}

@Composable
private fun MiniStatTile(label: String, value: String, sub: String, color: Color, modifier: Modifier = Modifier) {
    Column(
        modifier = modifier
            .clip(RoundedCornerShape(8.dp))
            .background(InsetDark)
            .padding(10.dp)
    ) {
        Text(label, color = TextMuted, fontSize = 10.sp)
        Spacer(Modifier.height(2.dp))
        Text(value, color = color, fontSize = 16.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Monospace)
        Text(sub, color = TextMuted, fontSize = 10.sp)
    }
}

@Composable
private fun HostRowCard(row: HostEfficiencyRow, useLongLimits: Boolean) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(8.dp))
            .background(InsetDark)
            .padding(10.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically
    ) {
        Column {
            Text(row.label, color = TextPrimary, fontSize = 13.sp, fontWeight = FontWeight.Bold)
            Text(
                text = "Orch overhead: ${fmtDec(row.dispatch.orchestratorOverheadPct, 0)}%",
                color = TextMuted,
                fontSize = 10.sp
            )
        }
        Column(horizontalAlignment = Alignment.End) {
            Text(
                text = "Direct (${row.direct.count}): ${fmtPct(row.direct.pctPerDeliverable(useLongLimits), 3)}",
                color = AccentBlue,
                fontSize = 11.sp,
                fontFamily = FontFamily.Monospace,
                fontWeight = FontWeight.Bold
            )
            Text(
                text = "⚡ Disp (${row.dispatch.count}): ${fmtPct(row.dispatch.pctPerDeliverable(useLongLimits), 3)}",
                color = AccentAmber,
                fontSize = 11.sp,
                fontFamily = FontFamily.Monospace,
                fontWeight = FontWeight.Bold
            )
        }
    }
}

@Composable
private fun DailyComparisonChart(points: List<DailyTrendPoint>, useLongLimits: Boolean) {
    val shown = points.takeLast(7)
    val maxVal = shown.maxOfOrNull { p ->
        val dv = if (useLongLimits) p.directLongPer1kOut else p.directFiveHPer1kOut
        val pv = if (useLongLimits) p.dispatchLongPer1kOut else p.dispatchFiveHPer1kOut
        maxOf(dv, pv)
    }?.coerceAtLeast(0.01) ?: 1.0

    Column(modifier = Modifier.fillMaxWidth()) {
        Canvas(
            modifier = Modifier
                .fillMaxWidth()
                .height(110.dp)
                .clip(RoundedCornerShape(8.dp))
                .background(InsetDark)
                .padding(horizontal = 8.dp, vertical = 10.dp)
        ) {
            val groupCount = shown.size.coerceAtLeast(1)
            val groupW = size.width / groupCount
            val barW = (groupW * 0.28f).coerceIn(6f, 24f)
            shown.forEachIndexed { idx, pt ->
                val dv = (if (useLongLimits) pt.directLongPer1kOut else pt.directFiveHPer1kOut).toFloat()
                val pv = (if (useLongLimits) pt.dispatchLongPer1kOut else pt.dispatchFiveHPer1kOut).toFloat()
                val center = groupW * idx + groupW / 2f
                val dH = (dv / maxVal.toFloat()) * size.height
                val pH = (pv / maxVal.toFloat()) * size.height
                if (dH > 0f) {
                    drawRoundRect(
                        color = AccentBlue,
                        topLeft = Offset(center - barW - 2f, size.height - dH),
                        size = Size(barW, dH),
                        cornerRadius = CornerRadius(4f, 4f)
                    )
                }
                if (pH > 0f) {
                    drawRoundRect(
                        color = AccentAmber,
                        topLeft = Offset(center + 2f, size.height - pH),
                        size = Size(barW, pH),
                        cornerRadius = CornerRadius(4f, 4f)
                    )
                }
            }
        }
        Spacer(Modifier.height(4.dp))
        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceEvenly) {
            shown.forEach { pt ->
                val shortDate = if (pt.date.length >= 10) pt.date.substring(5) else pt.date
                Text(shortDate, color = TextMuted, fontSize = 9.sp, fontFamily = FontFamily.Monospace)
            }
        }
    }
}

private fun fmtPct(v: Double, decimals: Int): String =
    if (v <= 0.0) "—" else String.format(Locale.US, "%.${decimals}f%%", v)

private fun fmtDec(v: Double, decimals: Int): String =
    String.format(Locale.US, "%.${decimals}f", v)

private fun fmtDur(sec: Double): String {
    if (sec <= 0.0) return "—"
    val totalSec = Math.round(sec)
    if (totalSec < 60L) return "${totalSec}s"
    val mins = totalSec / 60L
    val remSec = totalSec % 60L
    if (mins < 60L) return "${mins}m ${remSec}s"
    val hrs = mins / 60L
    val remMin = mins % 60L
    return "${hrs}h ${remMin}m"
}

private fun fmtFullTimestamp(createdAtSec: Double, fallbackIsoDate: String): String {
    if (createdAtSec <= 0.0) return fallbackIsoDate
    val millis = (createdAtSec * 1000.0).toLong()
    val fmt = java.text.SimpleDateFormat("MMM d, yyyy · h:mm:ss a", Locale.getDefault())
    return fmt.format(java.util.Date(millis))
}

private data class MetricGuideEntry(
    val name: String,
    val badge: String,
    val higherIsBetter: Boolean,
    val summary: String
)

private val METRIC_GUIDE_ENTRIES = listOf(
    MetricGuideEntry(
        name = "Efficiency Score (0–100)",
        badge = "↑ Higher is better",
        higherIsBetter = true,
        summary = "Overall grade ranking each prompt against all saved prompts: 40% Quota MPG, 30% Input Tax, 20% Quota per Deliverable, and 10% Speed per Deliverable (TOP ≥75, GOOD 50–74, FAIR 25–49, POOR <25)."
    ),
    MetricGuideEntry(
        name = "Quota MPG (k/1%)",
        badge = "↑ Higher is better",
        higherIsBetter = true,
        summary = "Miles-per-gallon for AI quota: how many thousand output tokens of actual work you got for each 1% of your long-term limit. Best apples-to-apples efficiency metric."
    ),
    MetricGuideEntry(
        name = "Input Tax (e.g. 12x)",
        badge = "↓ Lower is better",
        higherIsBetter = false,
        summary = "How many effective input tokens were re-read for every 1 token written (cached reads count at 10–15%). High tax (50x+) signals long chat-history bloat or unnecessary file pre-reading."
    ),
    MetricGuideEntry(
        name = "Output Signal Share (Sig%)",
        badge = "↑ Higher is better",
        higherIsBetter = true,
        summary = "Share of effective token cost spent generating actual output vs. re-reading context (output weighted 5× like billing). High Sig% (30%+) means crisp, lean turns; <10% means context noise drowned out output."
    ),
    MetricGuideEntry(
        name = "Quota per Deliverable (%/sub)",
        badge = "↓ Lower is better",
        higherIsBetter = false,
        summary = "Average quota burned per completed sub-task. Fairly compares a multi-task dispatched prompt against running several separate direct prompts."
    ),
    MetricGuideEntry(
        name = "Long % / 5hr %",
        badge = "↓ Lower is better",
        higherIsBetter = false,
        summary = "Raw share of your weekly/long-term limit (Long) or rolling 5-hour window (5hr) consumed by the prompt, before normalizing for output size."
    ),
    MetricGuideEntry(
        name = "Runtime (Time) & Speed/Deliv",
        badge = "↓ Lower is better",
        higherIsBetter = false,
        summary = "Wall-clock duration from sending the prompt to finishing, plus average seconds per completed sub-task."
    ),
    MetricGuideEntry(
        name = "Orchestrator Overhead (%)",
        badge = "↓ Lower is better",
        higherIsBetter = false,
        summary = "On dispatched prompts, the share of tokens spent by the host chat instead of workers. Target <30% by calling dispatch immediately without pre-reading repo files."
    ),
    MetricGuideEntry(
        name = "Primary Pool Offload (%)",
        badge = "↑ Higher is better",
        higherIsBetter = true,
        summary = "Share of long-limit quota shifted off your host model onto other pools (Gemini, Claude, Cursor, or zero-token Shell)."
    ),
    MetricGuideEntry(
        name = "Cache Hit Rate (%)",
        badge = "↑ Higher is better",
        higherIsBetter = true,
        summary = "Share of input tokens served cheaply from prompt cache rather than full-price fresh reads."
    ),
    MetricGuideEntry(
        name = "Idle Before Prompt",
        badge = "↓ Lower is better",
        higherIsBetter = false,
        summary = "Time between the conversation's last activity and this prompt, i.e. how long its prompt cache had been cooling. Green ≤5 min (cache warm), amber ≤1 h (may have expired), red >1 h (cold, full-price re-read). \"new chat\" = first prompt of a conversation."
    ),
    MetricGuideEntry(
        name = "Parallel Speedup (x)",
        badge = "↑ Higher is better",
        higherIsBetter = true,
        summary = "Total worker time divided by wall-clock time. 2.5x means parallel workers finished 2.5× faster than running sequentially."
    )
)

@Composable
private fun MetricGuideInlineCard(onOpenFull: () -> Unit) {
    var expanded by rememberSaveable { mutableStateOf(false) }
    Card(
        colors = CardDefaults.cardColors(containerColor = CardDark),
        shape = RoundedCornerShape(12.dp),
        modifier = Modifier
            .fillMaxWidth()
            .clickable { expanded = !expanded }
    ) {
        Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Text("ⓘ What Do These Metrics Mean?", color = AccentBlue, fontSize = 14.sp, fontWeight = FontWeight.Bold)
                Text(if (expanded) "Hide ▲" else "Show ▼", color = TextMuted, fontSize = 11.sp)
            }
            if (!expanded) {
                Text(
                    "Tap to read plain-English definitions of Score, k/1% (MPG), Input Tax, %/sub, Orchestrator Overhead, and more.",
                    color = TextMuted,
                    fontSize = 11.sp
                )
            } else {
                METRIC_GUIDE_ENTRIES.forEachIndexed { idx, entry ->
                    MetricGuideRow(entry)
                    if (idx < METRIC_GUIDE_ENTRIES.lastIndex) {
                        HorizontalDivider(color = InsetDark)
                    }
                }
                Text(
                    text = "Open full popup guide →",
                    color = AccentBlue,
                    fontSize = 11.sp,
                    fontWeight = FontWeight.SemiBold,
                    modifier = Modifier.clickable { onOpenFull() }
                )
            }
        }
    }
}

@Composable
private fun MetricGuideDialog(onDismiss: () -> Unit) {
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = CardDark,
        titleContentColor = TextPrimary,
        textContentColor = TextPrimary,
        title = {
            Text("Metric Guide", fontSize = 17.sp, fontWeight = FontWeight.Bold)
        },
        text = {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(10.dp)
            ) {
                METRIC_GUIDE_ENTRIES.forEachIndexed { idx, entry ->
                    MetricGuideRow(entry)
                    if (idx < METRIC_GUIDE_ENTRIES.lastIndex) {
                        HorizontalDivider(color = InsetDark)
                    }
                }
            }
        },
        confirmButton = {
            TextButton(onClick = onDismiss) {
                Text("Got it", color = AccentBlue, fontWeight = FontWeight.Bold)
            }
        }
    )
}

@Composable
private fun MetricGuideRow(entry: MetricGuideEntry) {
    val badgeFg = if (entry.higherIsBetter) AccentGreen else AccentAmber
    val badgeBg = if (entry.higherIsBetter) Color(0xFF163020) else Color(0xFF302614)
    Column(verticalArrangement = Arrangement.spacedBy(3.dp)) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically
        ) {
            Text(
                text = entry.name,
                color = TextPrimary,
                fontSize = 12.sp,
                fontWeight = FontWeight.Bold,
                modifier = Modifier.weight(1f)
            )
            Text(
                text = entry.badge,
                color = badgeFg,
                fontSize = 9.sp,
                fontWeight = FontWeight.SemiBold,
                modifier = Modifier
                    .clip(RoundedCornerShape(4.dp))
                    .background(badgeBg)
                    .padding(horizontal = 5.dp, vertical = 2.dp)
            )
        }
        Text(
            text = entry.summary,
            color = TextMuted,
            fontSize = 11.sp,
            lineHeight = 15.sp
        )
    }
}
