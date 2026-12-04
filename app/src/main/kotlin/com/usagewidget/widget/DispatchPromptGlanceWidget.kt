package com.usagewidget.widget

import android.app.PendingIntent
import android.appwidget.AppWidgetManager
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.util.Log
import android.view.View
import android.widget.RemoteViews
import com.usagewidget.R
import com.usagewidget.data.AppSettings
import com.usagewidget.data.DispatchPromptClient
import com.usagewidget.data.PrecomputedWidgetRow
import com.usagewidget.data.PromptTableMetric
import com.usagewidget.ui.dispatch.DispatchPromptDetailActivity
import com.usagewidget.ui.dispatch.DispatchPromptSettingsActivity

private val MODEL_KEYS = arrayOf("gemini", "codex", "claude", "grok", "cursor")

private val HEADER_CELL_IDS = intArrayOf(
    R.id.hdr_gem,
    R.id.hdr_cdx,
    R.id.hdr_cla,
    R.id.hdr_grk,
    R.id.hdr_cur
)

private val REGULAR_TOTAL_CELL_IDS = intArrayOf(
    R.id.tot_reg_gem,
    R.id.tot_reg_cdx,
    R.id.tot_reg_cla,
    R.id.tot_reg_grk,
    R.id.tot_reg_cur
)

private val DISPATCH_TOTAL_CELL_IDS = intArrayOf(
    R.id.tot_disp_gem,
    R.id.tot_disp_cdx,
    R.id.tot_disp_cla,
    R.id.tot_disp_grk,
    R.id.tot_disp_cur
)

private val MODEL_CELL_IDS = intArrayOf(
    R.id.row_gem,
    R.id.row_cdx,
    R.id.row_cla,
    R.id.row_grk,
    R.id.row_cur
)

private val MODEL_COLORS = intArrayOf(
    0xFF58A6FF.toInt(), // Gem
    0xFF3FB950.toInt(), // Cdx
    0xFFE6B84C.toInt(), // Cla
    0xFFBC8CFF.toInt(), // Grk
    0xFF39C5CF.toInt()  // Cur
)

private val METRIC_LIST_IDS = mapOf(
    PromptTableMetric.MPG to R.id.list_mpg,
    PromptTableMetric.TAX to R.id.list_tax,
    PromptTableMetric.PER_SUB to R.id.list_per_sub,
    PromptTableMetric.LONG to R.id.list_long,
    PromptTableMetric.FIVE_H to R.id.list_five_hour
)

private val METRIC_OPTION_SPECS = listOf(
    Pair(PromptTableMetric.MPG, "k/1% · Output / 1% Long (higher ↑)"),
    Pair(PromptTableMetric.TAX, "Tax · Input / Output Ratio (lower ↓)"),
    Pair(PromptTableMetric.PER_SUB, "%/sub · Long % / Deliverable (lower ↓)"),
    Pair(PromptTableMetric.LONG, "Long · Total Long Limit %"),
    Pair(PromptTableMetric.FIVE_H, "5hr · Total 5-Hour Limit %")
)

private const val COLOR_TEXT_PRIMARY = 0xFFE6EDF3.toInt()
private const val COLOR_TEXT_MUTED = 0xFF8B949E.toInt()
private const val COLOR_TEXT_DIM = 0xFF484F58.toInt()
private const val COLOR_AMBER = 0xFFE6B84C.toInt()
private const val COLOR_ACCENT_LONG = 0xFF79C0FF.toInt()
private const val COLOR_ACCENT_FIVE = 0xFF56D364.toInt()

/**
 * Builds and pushes native [RemoteViews] for [DispatchPromptWidgetReceiver].
 *
 * All 5 ordered metric ListViews (`list_mpg`, `list_tax`, `list_per_sub`, `list_long`,
 * `list_five_hour`) are pre-loaded in Pixel Launcher memory so opening the in-widget selector
 * and switching metrics only sends a tiny `partiallyUpdateAppWidget` visibility + totals delta (~1-2ms).
 */
object DispatchPromptWidgetPublisher {

    @Volatile private var pickerOpen: Boolean = false

    private fun widgetIds(context: Context): IntArray {
        val mgr = AppWidgetManager.getInstance(context)
        return mgr.getAppWidgetIds(ComponentName(context, DispatchPromptWidgetReceiver::class.java))
    }

    /** Toggle the in-widget metric selector overlay in ~1ms. */
    fun toggleMetricPickerSync(context: Context) {
        val app = context.applicationContext
        val ids = widgetIds(app)
        if (ids.isEmpty()) return
        val nextOpen = !pickerOpen
        pickerOpen = nextOpen
        val active = PromptTableMetric.fromKey(AppSettings.get(app).dispatchPromptMetric)
        val partial = RemoteViews(app.packageName, R.layout.widget_dispatch_prompts).apply {
            setViewVisibility(R.id.metric_picker_panel, if (nextOpen) View.VISIBLE else View.GONE)
            applyPickerHighlights(this, active, app)
        }
        AppWidgetManager.getInstance(app).partiallyUpdateAppWidget(ids, partial)
    }

    /** Instant (~1-2ms) metric switch via partial RemoteViews ListView visibility + frozen totals update. */
    fun pushMetricSelectionSync(context: Context, metric: PromptTableMetric) {
        val app = context.applicationContext
        val ids = widgetIds(app)
        if (ids.isEmpty()) return
        pickerOpen = false
        val settings = AppSettings.get(app)
        val precomputed = DispatchPromptClient.loadPrecomputed(app)
        val allMatching = filteredAllRows(precomputed.rows, settings)
        val hasRows = allMatching.isNotEmpty()

        val partial = RemoteViews(app.packageName, R.layout.widget_dispatch_prompts).apply {
            applyHeader(this, precomputed.node, settings, metric)
            applyFrozenTotals(this, allMatching, settings, metric)
            applyPickerHighlights(this, metric, app)
            setViewVisibility(R.id.metric_picker_panel, View.GONE)
            if (hasRows) {
                for ((m, listId) in METRIC_LIST_IDS) {
                    setViewVisibility(listId, if (m == metric) View.VISIBLE else View.GONE)
                }
                setViewVisibility(R.id.txt_empty, View.GONE)
            }
        }
        AppWidgetManager.getInstance(app).partiallyUpdateAppWidget(ids, partial)
    }

    /** Backwards-compatible Long/5h sync helper called from Detail/Analytics screens. */
    fun pushBasisToggleSync(context: Context, useLongLimits: Boolean) {
        val app = context.applicationContext
        val settings = AppSettings.get(app)
        val cur = PromptTableMetric.fromKey(settings.dispatchPromptMetric)
        val next = when {
            !useLongLimits -> PromptTableMetric.FIVE_H
            cur == PromptTableMetric.FIVE_H -> PromptTableMetric.LONG
            else -> cur
        }
        settings.dispatchPromptMetric = next.key
        pushMetricSelectionSync(app, next)
    }

    /** Immediate visual feedback when user taps refresh. */
    fun showSyncingStatusSync(context: Context) {
        val app = context.applicationContext
        val ids = widgetIds(app)
        if (ids.isEmpty()) return
        val partial = RemoteViews(app.packageName, R.layout.widget_dispatch_prompts).apply {
            setTextViewText(R.id.txt_subtitle, "Syncing latest prompts...")
        }
        AppWidgetManager.getInstance(app).partiallyUpdateAppWidget(ids, partial)
    }

    /** Full 5-metric pre-loaded RemoteViews push from RAM cache (called on update/settings/sync). */
    fun pushSync(context: Context, explicitIds: IntArray? = null) {
        val app = context.applicationContext
        val ids = explicitIds ?: widgetIds(app)
        if (ids.isEmpty()) return
        val t0 = System.nanoTime()
        pickerOpen = false
        val settings = AppSettings.get(app)
        val precomputed = DispatchPromptClient.loadPrecomputed(app)
        val allMatching = filteredAllRows(precomputed.rows, settings)
        // Cap pre-loaded rows at 25 when all 5 lists are packed in one RemoteViews to stay well under Binder limits
        val rows = allMatching.take(settings.dispatchPromptMaxRows.coerceAtMost(25))
        val activeMetric = PromptTableMetric.fromKey(settings.dispatchPromptMetric)
        val showOriginTag = settings.dispatchPromptShowOriginTag
        val hiddenModels = settings.dispatchPromptHiddenModels

        val rv = RemoteViews(app.packageName, R.layout.widget_dispatch_prompts)
        applyHeader(rv, precomputed.node, settings, activeMetric)
        applyColumnVisibility(rv, hiddenModels)
        applyFrozenTotals(rv, allMatching, settings, activeMetric)
        applyPickerHighlights(rv, activeMetric, app)
        rv.setViewVisibility(R.id.metric_picker_panel, View.GONE)

        // Wire header button PendingIntents
        val pickerIntent = Intent(app, DispatchPromptWidgetReceiver::class.java).apply {
            action = DispatchPromptWidgetReceiver.ACTION_TOGGLE_METRIC_PICKER
        }
        val pickerPi = PendingIntent.getBroadcast(
            app, 1001, pickerIntent, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )
        rv.setOnClickPendingIntent(R.id.btn_limit_basis, pickerPi)

        val refreshIntent = Intent(app, DispatchPromptWidgetReceiver::class.java).apply {
            action = DispatchPromptWidgetReceiver.ACTION_REFRESH
        }
        val refreshPi = PendingIntent.getBroadcast(
            app, 1002, refreshIntent, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )
        rv.setOnClickPendingIntent(R.id.btn_refresh, refreshPi)

        val settingsIntent = Intent(app, DispatchPromptSettingsActivity::class.java).apply {
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP)
        }
        val settingsPi = PendingIntent.getActivity(
            app, 1003, settingsIntent, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )
        rv.setOnClickPendingIntent(R.id.btn_settings, settingsPi)

        if (rows.isEmpty()) {
            rv.setViewVisibility(R.id.totals_row_regular, View.GONE)
            rv.setViewVisibility(R.id.totals_row_dispatch, View.GONE)
            for (listId in METRIC_LIST_IDS.values) {
                rv.setViewVisibility(listId, View.GONE)
            }
            rv.setViewVisibility(R.id.txt_empty, View.VISIBLE)
            val emptyMsg = if (settings.dispatchPromptSourceFilter != "all" || settings.dispatchPromptOnlyDispatched) {
                "No prompts match current filter. Tap ⚙ to adjust filters."
            } else {
                "No prompts synced yet. Tap ↻ while connected to Tailscale."
            }
            rv.setTextViewText(R.id.txt_empty, emptyMsg)
        } else {
            rv.setViewVisibility(R.id.totals_row_regular, View.VISIBLE)
            rv.setViewVisibility(R.id.totals_row_dispatch, View.VISIBLE)
            val detailTemplateIntent = Intent(app, DispatchPromptDetailActivity::class.java).apply {
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP)
            }
            val detailTemplatePi = PendingIntent.getActivity(
                app,
                1004,
                detailTemplateIntent,
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_MUTABLE
            )

            for ((metric, listId) in METRIC_LIST_IDS) {
                rv.setRemoteAdapter(
                    listId,
                    buildCollectionItems(app, rows, metric = metric, showOriginTag = showOriginTag, hiddenModels = hiddenModels)
                )
                rv.setPendingIntentTemplate(listId, detailTemplatePi)
                rv.setViewVisibility(listId, if (metric == activeMetric) View.VISIBLE else View.GONE)
            }
            rv.setViewVisibility(R.id.txt_empty, View.GONE)
        }

        val mgr = AppWidgetManager.getInstance(app)
        for (id in ids) {
            mgr.updateAppWidget(id, rv)
        }
        val elapsedMs = (System.nanoTime() - t0) / 1_000_000.0
        Log.i(
            DispatchPromptWidgetReceiver.TAG,
            "Full 5-metric push (${ids.size} widget(s), ${rows.size} rows, metric=${activeMetric.key}, hidden=$hiddenModels) in ${"%.2f".format(elapsedMs)} ms"
        )
    }

    suspend fun push(context: Context) {
        pushSync(context)
    }

    suspend fun refreshAndPush(context: Context) {
        val app = context.applicationContext
        val ids = widgetIds(app)
        if (ids.isEmpty()) return
        val settings = AppSettings.get(app)
        DispatchPromptClient.refresh(app, limit = settings.dispatchPromptMaxRows.coerceAtLeast(25))
        pushSync(app, ids)
    }

    private fun filteredAllRows(
        rows: List<PrecomputedWidgetRow>,
        settings: AppSettings
    ): List<PrecomputedWidgetRow> {
        val sourceFilter = settings.dispatchPromptSourceFilter
        val onlyDispatched = settings.dispatchPromptOnlyDispatched
        return rows.asSequence()
            .filter { row -> sourceFilter == "all" || row.source.equals(sourceFilter, ignoreCase = true) }
            .filter { row -> !onlyDispatched || row.usedDispatch }
            .toList()
    }

    private fun applyColumnVisibility(rv: RemoteViews, hiddenModels: Set<String>) {
        for (i in MODEL_KEYS.indices) {
            val vis = if (MODEL_KEYS[i] in hiddenModels) View.GONE else View.VISIBLE
            rv.setViewVisibility(HEADER_CELL_IDS[i], vis)
            rv.setViewVisibility(REGULAR_TOTAL_CELL_IDS[i], vis)
            rv.setViewVisibility(DISPATCH_TOTAL_CELL_IDS[i], vis)
        }
    }

    /**
     * Rebuilds the scrollable metric picker list (a ListView, since RemoteViews cannot host a
     * ScrollView) so every option stays reachable by scrolling even in a very small widget.
     */
    private fun applyPickerHighlights(rv: RemoteViews, active: PromptTableMetric, app: Context) {
        val builder = RemoteViews.RemoteCollectionItems.Builder()
            .setHasStableIds(true)
            .setViewTypeCount(1)
        for ((metric, label) in METRIC_OPTION_SPECS) {
            val isSelected = metric == active
            val item = RemoteViews(app.packageName, R.layout.widget_dispatch_metric_option)
            item.setTextViewText(R.id.opt_metric_label, if (isSelected) "✓ $label" else "   $label")
            item.setTextColor(R.id.opt_metric_label, if (isSelected) COLOR_ACCENT_LONG else COLOR_TEXT_PRIMARY)
            item.setInt(
                R.id.opt_metric_label,
                "setBackgroundResource",
                if (isSelected) R.drawable.bg_dispatch_chip_long else R.drawable.bg_dispatch_row
            )
            item.setOnClickFillInIntent(
                R.id.opt_metric_label,
                Intent().putExtra(DispatchPromptWidgetReceiver.EXTRA_METRIC, metric.key)
            )
            builder.addItem(metric.ordinal.toLong(), item)
        }
        rv.setRemoteAdapter(R.id.metric_picker_list, builder.build())
        val selIntent = Intent(app, DispatchPromptWidgetReceiver::class.java).apply {
            action = DispatchPromptWidgetReceiver.ACTION_SELECT_METRIC
        }
        rv.setPendingIntentTemplate(
            R.id.metric_picker_list,
            PendingIntent.getBroadcast(
                app, 1100, selIntent, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_MUTABLE
            )
        )
    }

    private fun applyFrozenTotals(
        rv: RemoteViews,
        rows: List<PrecomputedWidgetRow>,
        settings: AppSettings,
        metric: PromptTableMetric
    ) {
        val period = settings.dispatchPromptTotalsPeriod
        val nowSec = System.currentTimeMillis() / 1000.0
        val cutoffSec = when (period) {
            "5h" -> nowSec - 5.0 * 3600.0
            "24h" -> nowSec - 24.0 * 3600.0
            "7d" -> nowSec - 7.0 * 86400.0
            else -> 0.0
        }
        val inPeriod = if (cutoffSec > 0.0) rows.filter { it.createdAtSec >= cutoffSec } else rows
        val regularRows = inPeriod.filter { !it.usedDispatch }
        val dispatchRows = inPeriod.filter { it.usedDispatch }

        val periodPrefix = when (period) {
            "5h" -> "Last 5hr"
            "24h" -> "Last 24h"
            "7d" -> "Last 7d"
            else -> "All"
        }
        rv.setTextViewText(R.id.tot_reg_period_label, "$periodPrefix (${regularRows.size})")
        rv.setTextViewText(R.id.tot_disp_period_label, "$periodPrefix (${dispatchRows.size})")

        bindTotalsCells(rv, regularRows, REGULAR_TOTAL_CELL_IDS, metric)
        bindTotalsCells(rv, dispatchRows, DISPATCH_TOTAL_CELL_IDS, metric)
    }

    /** True weighted aggregate for each metric (ratio of sums, avoiding average-of-ratios distortion). */
    private fun bindTotalsCells(
        rv: RemoteViews,
        rows: List<PrecomputedWidgetRow>,
        cellIds: IntArray,
        metric: PromptTableMetric
    ) {
        val longSums = DoubleArray(MODEL_KEYS.size)
        val fiveSums = DoubleArray(MODEL_KEYS.size)
        val outSums = LongArray(MODEL_KEYS.size)
        val effInSums = DoubleArray(MODEL_KEYS.size)
        var totalSubs = 0
        for (r in rows) {
            totalSubs += r.subCount.coerceAtLeast(1)
            for (i in MODEL_KEYS.indices) {
                longSums[i] += r.longValues[i]
                fiveSums[i] += r.fiveHourValues[i]
                outSums[i] += r.outputTokens[i]
                effInSums[i] += r.effectiveInputTokens[i]
            }
        }
        for (i in cellIds.indices) {
            val text = when (metric) {
                PromptTableMetric.MPG -> {
                    if (longSums[i] > 0.0 && outSums[i] > 0L) {
                        DispatchPromptClient.formatMpgValue((outSums[i] / 1000.0) / longSums[i])
                    } else "·"
                }
                PromptTableMetric.TAX -> {
                    if (outSums[i] > 0L && effInSums[i] > 0.0) {
                        DispatchPromptClient.formatTaxValue(effInSums[i] / outSums[i].toDouble())
                    } else "·"
                }
                PromptTableMetric.PER_SUB -> {
                    if (longSums[i] > 0.0 && totalSubs > 0) {
                        DispatchPromptClient.formatCompactValue(longSums[i] / totalSubs.toDouble())
                    } else "·"
                }
                PromptTableMetric.LONG -> {
                    if (longSums[i] > 0.0) DispatchPromptClient.formatCompactValue(longSums[i]) else "·"
                }
                PromptTableMetric.FIVE_H -> {
                    if (fiveSums[i] > 0.0) DispatchPromptClient.formatCompactValue(fiveSums[i]) else "·"
                }
            }
            rv.setTextViewText(cellIds[i], text)
            rv.setTextColor(cellIds[i], if (text != "·") MODEL_COLORS[i] else COLOR_TEXT_MUTED)
        }
    }

    private fun applyHeader(
        rv: RemoteViews,
        node: String,
        settings: AppSettings,
        metric: PromptTableMetric
    ) {
        val filterTag = buildString {
            if (settings.dispatchPromptSourceFilter != "all") append(" · ${settings.dispatchPromptSourceFilter}")
            if (settings.dispatchPromptOnlyDispatched) append(" · ⚡only")
        }
        val err = settings.dispatchPromptsError
        val fetchedAtMs = settings.dispatchPromptsFetchedAtMs
        val sub = when {
            err != null -> "$node · offline ($err)"
            fetchedAtMs > 0L -> "$node · ${relativeAge(fetchedAtMs)}$filterTag"
            else -> "$node · tap ↻"
        }
        rv.setTextViewText(R.id.txt_subtitle, sub)
        rv.setTextViewText(R.id.btn_limit_basis, metric.chipLabel)
        val isFive = metric == PromptTableMetric.FIVE_H
        rv.setTextColor(R.id.btn_limit_basis, if (isFive) COLOR_ACCENT_FIVE else COLOR_ACCENT_LONG)
        rv.setInt(
            R.id.btn_limit_basis,
            "setBackgroundResource",
            if (isFive) R.drawable.bg_dispatch_chip_five else R.drawable.bg_dispatch_chip_long
        )
    }

    private fun buildCollectionItems(
        app: Context,
        rows: List<PrecomputedWidgetRow>,
        metric: PromptTableMetric,
        showOriginTag: Boolean,
        hiddenModels: Set<String>
    ): RemoteViews.RemoteCollectionItems {
        val builder = RemoteViews.RemoteCollectionItems.Builder()
            .setHasStableIds(true)
            .setViewTypeCount(1)
        val pkg = app.packageName
        for (row in rows) {
            val itemRv = RemoteViews(pkg, R.layout.widget_dispatch_prompt_row)
            itemRv.setTextViewText(R.id.row_date, if (showOriginTag) row.dateWithOriginStr else row.dateStr)
            itemRv.setTextViewText(R.id.row_time, row.timeStr)
            itemRv.setTextViewText(R.id.row_dispatch, if (row.usedDispatch) "⚡" else "·")
            itemRv.setTextColor(R.id.row_dispatch, if (row.usedDispatch) COLOR_AMBER else COLOR_TEXT_DIM)
            itemRv.setTextViewText(R.id.row_prompt, row.label)

            val cells = row.cellsFor(metric)
            for (i in MODEL_CELL_IDS.indices) {
                val cellId = MODEL_CELL_IDS[i]
                if (MODEL_KEYS[i] in hiddenModels) {
                    itemRv.setViewVisibility(cellId, View.GONE)
                } else {
                    itemRv.setViewVisibility(cellId, View.VISIBLE)
                    itemRv.setTextViewText(cellId, cells[i])
                    itemRv.setTextColor(cellId, if (row.hasUsage[i] && cells[i] != "·") MODEL_COLORS[i] else COLOR_TEXT_MUTED)
                }
            }

            val fillIn = Intent().putExtra(DispatchPromptDetailActivity.EXTRA_PROMPT_ID, row.stableId)
            itemRv.setOnClickFillInIntent(R.id.row_root, fillIn)
            builder.addItem(row.stableIdHash, itemRv)
        }
        return builder.build()
    }

    private fun relativeAge(epochMs: Long): String {
        val diffSec = ((System.currentTimeMillis() - epochMs) / 1000L).coerceAtLeast(0L)
        return when {
            diffSec < 60L -> "now"
            diffSec < 3600L -> "${diffSec / 60L}m ago"
            diffSec < 86400L -> "${diffSec / 3600L}h ago"
            else -> "${diffSec / 86400L}d ago"
        }
    }
}
