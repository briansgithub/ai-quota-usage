package com.usagewidget.widget

import android.app.PendingIntent
import android.appwidget.AppWidgetManager
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.os.Bundle
import android.util.TypedValue
import android.view.View
import android.widget.RemoteViews
import com.usagewidget.MainActivity
import com.usagewidget.R
import com.usagewidget.data.AppSettings
import com.usagewidget.domain.PacingPlanner
import com.usagewidget.domain.PacingPolicy
import com.usagewidget.domain.UsageSnapshot
import com.usagewidget.refresh.NotificationIcons

/**
 * Builds the usage widget as plain RemoteViews. The header and the list are views of one static
 * layout ([R.layout.widget_usage]), so each update is reapplied onto the views already on the
 * home screen: values and bars change in place and the list keeps its scroll position. (Glance
 * built the same screen from nested RemoteViews, which the Pixel launcher inflated afresh on
 * every update, blanking the list and scrolling it back to the top.)
 */
object UsageWidgetViews {
    const val ACTION_REFRESH = "com.usagewidget.action.WIDGET_REFRESH"
    const val ACTION_TOGGLE_GROUP_BY_LIMIT = "com.usagewidget.action.WIDGET_TOGGLE_GROUP_BY_LIMIT"

    private const val TEXT_ON = 0xFFE8E8E8.toInt()
    private const val MUTED = 0xFF9A9A9A.toInt()
    private const val AMBER = 0xFFE6B84C.toInt()
    private const val ORANGE = 0xFFFF8A65.toInt()

    /**
     * Every row layout the list can show. The count must never shrink between updates: the
     * launcher keeps the list's adapter (and its scroll position) only while it stays the same.
     */
    private const val VIEW_TYPE_COUNT = 5

    fun ids(context: Context): IntArray =
        AppWidgetManager.getInstance(context)
            .getAppWidgetIds(ComponentName(context, UsageWidgetReceiver::class.java))

    /** Tile size in dp as (width, height) in portrait, with a sensible default before the launcher reports it. */
    private fun sizeDp(options: Bundle?): Pair<Int, Int> {
        val width = options?.getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_WIDTH) ?: 0
        val height = options?.getInt(AppWidgetManager.OPTION_APPWIDGET_MAX_HEIGHT) ?: 0
        return (if (width > 0) width else 300) to (if (height > 0) height else 260)
    }

    fun build(
        context: Context,
        snapshot: UsageSnapshot,
        refreshing: Boolean,
        options: Bundle?,
        nowMs: Long = System.currentTimeMillis()
    ): RemoteViews {
        val (widthDp, heightDp) = sizeDp(options)
        val compact = heightDp < 160
        val density = context.resources.displayMetrics.density
        val settings = AppSettings.get(context)
        val rows = widgetRowsFor(snapshot, settings.displayPreferences.value, settings.alertPreferencesValue().paceRates(), nowMs)

        val views = RemoteViews(context.packageName, R.layout.widget_usage)
        val pad = ((if (compact) 8 else 12) * density).toInt()
        views.setViewPadding(R.id.usage_root, pad, pad, pad, pad)
        views.setViewLayoutMargin(R.id.usage_list, RemoteViews.MARGIN_TOP, if (compact) 4f else 6f, TypedValue.COMPLEX_UNIT_DIP)
        views.setTextViewText(R.id.usage_title, if (refreshing) "Refreshing…" else "Quota used")
        val groupByLimit = settings.displayPreferences.value.groupByLimit
        views.setImageViewResource(
            R.id.usage_group_by_limit,
            if (groupByLimit) R.drawable.ic_widget_group_by_limit_on else R.drawable.ic_widget_group_by_limit_off
        )
        views.setContentDescription(
            R.id.usage_group_by_limit,
            if (groupByLimit) "Group by limit length: on" else "Group by limit length: off"
        )
        // Same view in both states, only the icon changes. A tap while refreshing is harmless:
        // the refresh work is KEEP.
        views.setImageViewResource(R.id.usage_refresh, if (refreshing) R.drawable.ic_widget_refreshing else R.drawable.ic_widget_refresh)
        views.setContentDescription(R.id.usage_refresh, if (refreshing) "Refreshing" else "Refresh")

        views.setOnClickPendingIntent(R.id.usage_root, openApp(context))
        views.setOnClickPendingIntent(R.id.usage_group_by_limit, toggleGroupByLimit(context))
        views.setOnClickPendingIntent(R.id.usage_refresh, refresh(context))
        views.setOnClickPendingIntent(R.id.usage_settings, openSettings(context))
        views.setPendingIntentTemplate(R.id.usage_list, rowTemplate(context))

        val hasAnyOther = rows.any { it is WidgetRow.Meter && it.isOtherPool }
        val grouped = rows.any { (it is WidgetRow.Meter && it.statusFirst) || (it is WidgetRow.Heading && it.software && it.statusFirst) }
        val items = RemoteViews.RemoteCollectionItems.Builder()
            .setHasStableIds(true)
            .setViewTypeCount(VIEW_TYPE_COUNT)
        rows.forEachIndexed { index, row ->
            val prev = rows.getOrNull(index - 1)
            items.addItem(row.stableId(index), rowViews(context, index, row, prev, hasAnyOther, grouped, nowMs, widthDp, compact, density))
        }
        views.setRemoteAdapter(R.id.usage_list, items.build())
        return views
    }

    private fun rowViews(
        context: Context,
        index: Int,
        row: WidgetRow,
        prev: WidgetRow?,
        hasAnyOther: Boolean,
        grouped: Boolean,
        nowMs: Long,
        widthDp: Int,
        compact: Boolean,
        density: Float
    ): RemoteViews {
        val bottom = ((if (row is WidgetRow.Meter || compact) 4 else 5) * density).toInt()
        val barStartDp = (if (grouped) 12 else 35) + (if (hasAnyOther) 23 else 0)
        val resetStart = (barStartDp * density).toInt()
        val pkg = context.packageName
        return when (row) {
            is WidgetRow.Heading -> RemoteViews(pkg, R.layout.widget_usage_heading).apply {
                val topDp = when {
                    !row.software -> if (index > 0) 14 else 2
                    prev != null && prev !is WidgetRow.Heading -> 3
                    else -> 2
                }
                setViewVisibility(R.id.heading_status_icon, View.GONE)
                if (row.section != null) {
                    setViewVisibility(R.id.heading_logo, View.VISIBLE)
                    setImageViewResource(R.id.heading_logo, NotificationIcons.brandDrawable(row.section))
                    setContentDescription(R.id.heading_logo, brandTooltip(row.section))
                } else {
                    setViewVisibility(R.id.heading_logo, View.GONE)
                }
                setViewVisibility(R.id.heading_text, if (row.title.isEmpty()) View.GONE else View.VISIBLE)
                setTextViewText(R.id.heading_text, row.title)
                setTextViewTextSize(R.id.heading_text, TypedValue.COMPLEX_UNIT_SP, if (row.software) 12f else 14f)
                setContentDescription(R.id.heading_root, row.accessibilityLabel ?: row.title)
                val headingBottom = if (row.software) (2 * density).toInt() else bottom
                setViewPadding(R.id.heading_root, 0, (topDp * density).toInt(), 0, headingBottom)
                setOnClickFillInIntent(R.id.heading_root, Intent())
            }
            is WidgetRow.Meter -> meterViews(context, row, hasAnyOther, barStartDp, nowMs, widthDp, density).apply {
                setViewPadding(R.id.meter_root, (12 * density).toInt(), 0, 0, bottom)
                setOnClickFillInIntent(R.id.meter_root, Intent())
            }
            is WidgetRow.Reset -> ResetCountdown.remoteViews(context, row).apply {
                setViewPadding(R.id.reset_root, resetStart, 0, 0, bottom)
                setOnClickFillInIntent(R.id.reset_root, Intent())
            }
            is WidgetRow.SignIn -> RemoteViews(pkg, R.layout.widget_usage_sign_in).apply {
                setTextViewText(R.id.sign_in_text, if (row.withSuffix) "${row.title} · Sign in" else row.title)
                setViewPadding(R.id.sign_in_root, 0, 0, 0, bottom)
                setOnClickFillInIntent(
                    R.id.sign_in_text,
                    Intent()
                        .putExtra(MainActivity.EXTRA_SIGN_IN_PROVIDER, row.providerId)
                        .addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP)
                )
            }
            is WidgetRow.Message -> RemoteViews(pkg, R.layout.widget_usage_message).apply {
                setTextViewText(R.id.message_text, row.text)
                setViewPadding(R.id.message_text, 0, 0, 0, bottom)
                setOnClickFillInIntent(R.id.message_text, Intent())
            }
        }
    }

    private fun meterViews(
        context: Context,
        row: WidgetRow.Meter,
        hasAnyOther: Boolean,
        barStartDp: Int,
        nowMs: Long,
        widthDp: Int,
        density: Float
    ): RemoteViews {
        val views = RemoteViews(context.packageName, R.layout.widget_usage_meter)
        views.setViewVisibility(R.id.meter_rail_inner, View.GONE)

        if (!row.statusFirst) {
            val statusRes = if (row.showStatusIcon) NotificationIcons.statusDrawable(row.statusIcon) else null
            if (statusRes != null) {
                views.setViewVisibility(R.id.meter_rail_outer, View.VISIBLE)
                views.setImageViewResource(R.id.meter_rail_outer, statusRes)
                views.setContentDescription(R.id.meter_rail_outer, statusIconTooltip(row.statusIcon))
            } else {
                views.setViewVisibility(R.id.meter_rail_outer, View.INVISIBLE)
                views.setContentDescription(R.id.meter_rail_outer, null)
            }
        } else {
            views.setViewVisibility(R.id.meter_rail_outer, View.GONE)
        }

        if (row.isOtherPool) {
            views.setViewVisibility(R.id.meter_other_icon, View.VISIBLE)
            views.setImageViewResource(R.id.meter_other_icon, NotificationIcons.OTHER_MODELS_ICON)
            views.setContentDescription(R.id.meter_other_icon, row.otherTooltip)
        } else if (hasAnyOther) {
            views.setViewVisibility(R.id.meter_other_icon, View.INVISIBLE)
            views.setContentDescription(R.id.meter_other_icon, null)
        } else {
            views.setViewVisibility(R.id.meter_other_icon, View.GONE)
        }

        val metaStartPx = ((barStartDp - 12) * density).toInt()
        if (row.title.isNotEmpty()) {
            views.setViewVisibility(R.id.meter_title, View.VISIBLE)
            views.setViewPadding(R.id.meter_title, metaStartPx, (1 * density).toInt(), 0, 0)
            views.setTextViewText(R.id.meter_title, row.title)
        } else {
            views.setViewVisibility(R.id.meter_title, View.GONE)
        }
        views.setTextViewText(R.id.meter_percent, (if (row.stale) "~" else "") + "${row.meter.displayUsedPercent}%")
        views.setTextColor(R.id.meter_percent, if (row.stale) AMBER else TEXT_ON)

        val slack = row.slackMs
        views.setViewVisibility(R.id.meter_slack_below, if (slack != null) View.VISIBLE else View.GONE)
        if (slack != null) {
            views.setViewPadding(R.id.meter_slack_below, metaStartPx, (1 * density).toInt(), 0, 0)
            views.setTextViewText(R.id.meter_slack_below, PacingPlanner.formatSlackWithWindows(slack, row.windowsNeeded))
            views.setTextColor(
                R.id.meter_slack_below,
                when {
                    slack <= PacingPolicy.CRITICAL_SLACK_MS -> ORANGE
                    slack <= PacingPolicy.TIGHT_SLACK_MS -> AMBER
                    else -> MUTED
                }
            )
        }

        val meter = row.meter
        val reservedDp = 24 + barStartDp + 41
        val barWidthDp = (widthDp - reservedDp).coerceAtLeast(60)
        val widthPx = (barWidthDp * density).toInt().coerceAtLeast(8)
        val heightPx = (9f * density).toInt().coerceAtLeast(4)
        val expected = row.expectedUsedPercent
        views.setImageViewBitmap(R.id.meter_bar, PaceBarBitmap.render(meter.usedAmount() ?: 0.0, expected, widthPx, heightPx, meter))
        views.setContentDescription(R.id.meter_bar, row.barTooltip.ifEmpty { meter.usedLabel() ?: "usage" })
        return views
    }

    private fun openApp(context: Context): PendingIntent =
        PendingIntent.getActivity(
            context,
            REQUEST_OPEN_APP,
            Intent(context, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )

    private fun openSettings(context: Context): PendingIntent =
        PendingIntent.getActivity(
            context,
            REQUEST_OPEN_SETTINGS,
            Intent(context, MainActivity::class.java)
                .putExtra(MainActivity.EXTRA_OPEN_SETTINGS, true)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )

    private fun toggleGroupByLimit(context: Context): PendingIntent =
        PendingIntent.getBroadcast(
            context,
            REQUEST_TOGGLE_GROUP_BY_LIMIT,
            Intent(context, UsageWidgetReceiver::class.java).setAction(ACTION_TOGGLE_GROUP_BY_LIMIT),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )

    private fun refresh(context: Context): PendingIntent =
        PendingIntent.getBroadcast(
            context,
            REQUEST_REFRESH,
            Intent(context, UsageWidgetReceiver::class.java).setAction(ACTION_REFRESH),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )

    /** Rows open the app; a sign-in row's fill-in adds the provider to sign in to. */
    private fun rowTemplate(context: Context): PendingIntent =
        PendingIntent.getActivity(
            context,
            REQUEST_ROW,
            Intent(context, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
            PendingIntent.FLAG_MUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )

    private const val REQUEST_OPEN_APP = 7_100
    private const val REQUEST_OPEN_SETTINGS = 7_101
    private const val REQUEST_REFRESH = 7_102
    private const val REQUEST_ROW = 7_103
    private const val REQUEST_TOGGLE_GROUP_BY_LIMIT = 7_104
}
